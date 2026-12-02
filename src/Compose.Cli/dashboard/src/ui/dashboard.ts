////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/dashboard.ts
//
//  Abstract:
//      Shared browser UI utilities for the Compose dashboard.
//

import { DashboardApiError,dashboardBackendAvailabilityEventName,getJson,postActionJson,scopedApiPath } from "../infrastructure/api";
import { state } from "../state";
import type { CanvasRuntimeSnapshot } from "../../shared/runtime_types";
import { el } from "./dom";
import { icon } from "./icons";
import { refreshOverlayScrollbars } from "./scrollbars";
/** Behavior toggles for a value input bound to a settings path. */
interface PathValueInputOptions {
  resetScroll?: boolean;
  preventHorizontalWheel?: boolean;
  displayValue?: string;
}

/**
 * Browser UI utilities shared by dashboard views.
 *
 * These helpers intentionally avoid view state: they manage generic controls,
 * tooltips, copy buttons, and scroll affordances that multiple pages reuse.
 */

export const inlineDetailMediaQuery: Pick<MediaQueryList, "matches" | "addEventListener"> =
  typeof window === "undefined"
    ? { matches: false, addEventListener: () => undefined }
    : window.matchMedia("(max-width: 1120px), (max-height: 760px)");
/** Defines the inline detail container threshold. */
export const inlineDetailContainerThreshold = 1040;

export function dashboardCanvasRestartDisabledReason(
  runtime: CanvasRuntimeSnapshot | null): string {
  if (runtime?.inFlight) return "A Compose connection operation is already in progress";
  if (runtime?.restartReason) return "";
  return "No backend restart is required";
}

/** Configures one button or link to use the shared dashboard tooltip. */
export function configureDashboardActionTooltip(
  control: HTMLElement,
  label: string,
  placement: "above" | "below" | "side" = "below"): void {
  control.removeAttribute("title");
  control.dataset.dashboardButtonTooltip = "";
  control.dataset.tooltip = label;
  control.dataset.tooltipPlacement = placement;
  control.setAttribute("aria-label", label);
}

/** Defines the dashboard tooltip. */
let dashboardTooltip: HTMLElement | null = null;
/** Prevents pointer tooltips from reopening for content moving beneath a stationary cursor. */
let pointerTooltipsSuppressed = false;
/** Defines the inline detail container matches. */
let inlineDetailContainerMatches = false;
/** Observes control-bar widths so shared controls can pack without orphan rows. */
let controlBarResizeObserver: ResizeObserver | null = null;
/** Observes restored and dynamically rendered control-bar children. */
let controlBarMutationObserver: MutationObserver | null = null;
/** Control bars currently managed by the shared responsive layout. */
const responsiveControlBars = new Set<HTMLElement>();
/** Pending shared control-bar layout frame. */
let controlBarLayoutFrame = 0;
/** Measures full search placeholders for responsive fallback copy. */
let controlBarSearchMeasureContext: CanvasRenderingContext2D | null = null;
/** Whether shared panel-head collapse behavior is installed. */
let panelHeadCollapseInstalled = false;

/** Installs click-to-collapse behavior for every standard dashboard panel head. */
export function installDashboardPanelHeadCollapse(
  onCollapse: (panel: HTMLElement) => void = () => undefined): void {
  if (panelHeadCollapseInstalled) return;
  panelHeadCollapseInstalled = true;
  document.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    const head = target?.closest<HTMLElement>(
      ".panel > .panel-head.dashboard-panel-head");
    if (!head) return;
    const panel = head.parentElement;
    if (!panel?.classList.contains("panel")) return;
    const interactive = dashboardPanelHeadInteractiveTarget(target, head);
    if (interactive) {
      if (panel.classList.contains("dashboard-panel-collapsed")
          && interactive.matches(
              "button.dashboard-summary-pill, button.dashboard-compact-tag")) {
        expandDashboardPanel(panel);
      }
      return;
    }
    const collapsed = panel.classList.toggle("dashboard-panel-collapsed");
    if (collapsed) onCollapse(panel);
    refreshOverlayScrollbars();
  }, true);
}

/** Expands a collapsed dashboard panel and updates its scrollbars. */
export function expandDashboardPanel(panel: HTMLElement | null): void {
  if (!panel?.classList.contains("dashboard-panel-collapsed")) return;
  panel.classList.remove("dashboard-panel-collapsed");
  refreshOverlayScrollbars();
}

/** Returns the embedded control owning a panel-head click, when present. */
function dashboardPanelHeadInteractiveTarget(
  target: Element | null,
  head: HTMLElement): Element | null {
  const interactive = target?.closest(
    "a, button, input, select, textarea, summary, [role='button'], [data-tooltip], [contenteditable='true'], .dashboard-summary-pill, .dashboard-change-summary-badge, .dashboard-compact-tag");
  return interactive && head.contains(interactive) ? interactive : null;
}

/** Installs intrinsic responsive packing for every dashboard control bar. */
export function installResponsiveControlBars(): void {
  if (controlBarMutationObserver) return;
  controlBarResizeObserver = new ResizeObserver(scheduleResponsiveControlBarLayout);
  controlBarMutationObserver = new MutationObserver(records => {
    if (records.some(isResponsiveControlBarMutation)) refreshResponsiveControlBars();
  });
  controlBarMutationObserver.observe(document.body, {
    attributes: true,
    attributeOldValue: true,
    attributeFilter: ["class", "hidden"],
    childList: true,
    subtree: true,
  });
  refreshResponsiveControlBars();
}

/** Returns whether a DOM mutation can add, remove, or reflow a responsive control bar. */
function isResponsiveControlBarMutation(record: MutationRecord): boolean {
  if (record.type === "childList") {
    if (record.target instanceof Element
        && record.target.closest(".dashboard-control-bar")) {
      return true;
    }
    return [...record.addedNodes, ...record.removedNodes].some(node =>
      node instanceof Element
      && (node.matches(".dashboard-control-bar")
        || node.querySelector(".dashboard-control-bar")));
  }
  if (!(record.target instanceof Element)) return false;
  if (record.target.closest(".dashboard-control-bar")) return true;
  return record.attributeName === "class"
    && record.oldValue?.split(/\s+/).includes("dashboard-control-bar") === true;
}

/** Synchronizes the shared responsive controller with current control bars. */
function refreshResponsiveControlBars(): void {
  const current = new Set(document.querySelectorAll<HTMLElement>(".dashboard-control-bar"));
  for (const bar of responsiveControlBars) {
    if (current.has(bar)) continue;
    controlBarResizeObserver?.unobserve(bar);
    responsiveControlBars.delete(bar);
  }
  for (const bar of current) {
    if (responsiveControlBars.has(bar)) continue;
    responsiveControlBars.add(bar);
    controlBarResizeObserver?.observe(bar);
  }
  scheduleResponsiveControlBarLayout();
}

/** Schedules one batched control-bar measurement pass. */
function scheduleResponsiveControlBarLayout(): void {
  if (controlBarLayoutFrame) return;
  controlBarLayoutFrame = requestAnimationFrame(() => {
    controlBarLayoutFrame = 0;
    for (const bar of responsiveControlBars) layoutResponsiveControlBar(bar);
  });
}

/** Chooses an elastic search width that minimizes rows, orphans, and unused row space. */
function layoutResponsiveControlBar(bar: HTMLElement): void {
  if (!bar.isConnected || bar.clientWidth <= 0) return;
  const search = [...bar.children]
    .find(child => child instanceof HTMLInputElement && child.classList.contains("dashboard-search")) as HTMLInputElement | undefined;
  const visibleChildren = [...bar.children]
    .filter((child): child is HTMLElement =>
      child instanceof HTMLElement
      && !child.hidden
      && getComputedStyle(child).display !== "none");
  if (!search || search.hidden) {
    bar.style.removeProperty("--dashboard-control-search-width");
    return;
  }
  const controls = visibleChildren.filter(child => child !== search);
  const available = bar.clientWidth;
  const style = getComputedStyle(bar);
  const gap = Number.parseFloat(style.columnGap || style.gap) || 0;
  bar.style.setProperty("--dashboard-control-search-width", "1px");
  const widths = controls.map(control =>
    Math.min(
      available,
      Math.ceil(Math.max(control.getBoundingClientRect().width, control.scrollWidth))));
  const minimumSearchWidth = Math.min(160, available);
  let bestWidth = available;
  let bestScore = Number.POSITIVE_INFINITY;
  let prefixWidth = 0;
  for (let count = 0; count <= widths.length; count++) {
    if (count > 0) prefixWidth += gap + widths[count - 1];
    const searchWidth = available - prefixWidth - 1;
    if (searchWidth < minimumSearchWidth) continue;
    const rows = packControlBarRows(widths.slice(count), available, gap);
    const totalRows = 1 + rows.length;
    const orphanRows = rows.filter(row => row.count === 1).length;
    const unusedSpace = rows.reduce((total, row) => total + (available - row.width) ** 2, 0);
    const score = totalRows * 1e12 + orphanRows * 1e9 + unusedSpace;
    if (score >= bestScore) continue;
    bestScore = score;
    bestWidth = Math.floor(searchWidth);
  }
  const value = `${Math.max(1, bestWidth)}px`;
  if (bar.style.getPropertyValue("--dashboard-control-search-width") !== value) {
    bar.style.setProperty("--dashboard-control-search-width", value);
  }
  syncResponsiveSearchPlaceholder(search);
}

/** Uses compact placeholder copy only while the full search hint does not fit. */
function syncResponsiveSearchPlaceholder(search: HTMLInputElement): void {
  const fullPlaceholder = search.dataset.dashboardFullPlaceholder ?? search.placeholder;
  search.dataset.dashboardFullPlaceholder = fullPlaceholder;
  controlBarSearchMeasureContext ??= document.createElement("canvas").getContext("2d");
  if (!controlBarSearchMeasureContext) return;
  const style = getComputedStyle(search);
  controlBarSearchMeasureContext.font = style.font;
  const innerWidth = search.clientWidth
    - (Number.parseFloat(style.paddingLeft) || 0)
    - (Number.parseFloat(style.paddingRight) || 0);
  const fullWidth = controlBarSearchMeasureContext.measureText(fullPlaceholder).width;
  search.placeholder = fullWidth <= innerWidth ? fullPlaceholder : "Search...";
}

/** Packs fixed-width controls into rows for one candidate search width. */
function packControlBarRows(
  widths: number[],
  available: number,
  gap: number): Array<{ count: number; width: number }> {
  const rows: Array<{ count: number; width: number }> = [];
  let row = { count: 0, width: 0 };
  for (const width of widths) {
    const nextWidth = row.count ? row.width + gap + width : width;
    if (row.count && nextWidth > available) {
      rows.push(row);
      row = { count: 1, width };
    }
    else {
      row = { count: row.count + 1, width: nextWidth };
    }
  }
  if (row.count) rows.push(row);
  return rows;
}

/** Configures one dashboard-native confirmation dialog. */
export interface DashboardConfirmationOptions {
  /** Dialog title. */
  title: string;
  /** Dialog explanation. */
  detail: string;
  /** Confirmation button label. */
  confirmLabel: string;
  /** Optional dismissal label; defaults to Back. */
  cancelLabel?: string;
  /** Dialog return value that confirms the action. */
  confirmValue: string;
  /** Optional heading icon. */
  iconName?: string;
  /** Optional confirmation tone. */
  tone?: "danger" | "primary" | "warning";
  /** Optional controls rendered before the action buttons. */
  controls?: HTMLElement[];
  /** Optional action-specific content rendered before controls and buttons. */
  content?: HTMLElement[];
  /** Optional layout variant layered onto the shared confirmation dialog. */
  variant?: "default" | "divided" | "content";
  /** Whether to hide the secondary cancel action. */
  hideCancel?: boolean;
  /** Optional live predicate controlling whether confirmation is currently valid. */
  canConfirm?: () => boolean;
  /** Optional explanation shown while confirmation is disabled. */
  confirmDisabledReason?: () => string;
  /** Validates editable fields on confirmation before closing the dialog. */
  validateConfirm?: () => boolean;
  /** Submits the action before closing and preserves the form after failures. */
  submit?: () => Promise<void>;
  /** Action-specific title used when submission fails. */
  failureTitle?: string;
}

/** Shared action fields and resources, independent of their page or dialog host. */
export interface DashboardActionForm<T> {
  options: DashboardConfirmationOptions;
  start(): void;
  result(): T | null;
  dispose(): void;
}

/** Shares validation, busy state, and retryable submission between pages and dialogs. */
export function bindDashboardActionSubmission(
  form: HTMLFormElement,
  content: HTMLElement,
  controls: HTMLElement,
  button: HTMLButtonElement,
  options: DashboardConfirmationOptions,
  onConfirm: () => void,
  dismissButtons: HTMLButtonElement[] = []) {
  let submitting = false;
  let disposed = false;
  const eventHost = form.closest("dialog") ?? form;
  const clearTooltip = () => {
    button.removeAttribute("title");
    delete button.dataset.dashboardButtonTooltip;
    delete button.dataset.tooltip;
    delete button.dataset.tooltipPlacement;
  };
  const update = () => {
    const unavailable = options.submit ? state.backendUnavailableReason : null;
    button.disabled = submitting || Boolean(unavailable) || (options.canConfirm ? !options.canConfirm() : false);
    clearTooltip();
    const reason = button.disabled
      ? submitting ? "Wait until this request finishes" : unavailable || options.confirmDisabledReason?.() || ""
      : "";
    if (reason) {
      button.dataset.dashboardButtonTooltip = "";
      button.dataset.tooltip = reason;
      button.dataset.tooltipPlacement = "below";
    }
  };
  const updateBusy = () => {
    content.inert = submitting;
    controls.inert = submitting;
    for (const dismiss of dismissButtons) dismiss.disabled = submitting;
    eventHost.setAttribute("aria-busy", String(submitting));
    update();
  };
  const confirm = async () => {
    update();
    if (disposed || button.disabled || !(options.validateConfirm?.() ?? true)) return;
    if (!options.submit) {
      onConfirm();
      return;
    }
    submitting = true;
    updateBusy();
    try {
      await options.submit();
      if (!disposed) onConfirm();
    }
    catch (error) {
      if (disposed) return;
      const message = error instanceof Error ? error.message : "Could not complete the request.";
      const unexpectedServerError = error instanceof DashboardApiError && error.status >= 500 && !error.code;
      showDashboardActionError(
        options.failureTitle ?? `Could not ${options.confirmLabel.toLowerCase()}`,
        unexpectedServerError
          ? "An internal error stopped the request. Your entries are unchanged."
          : message,
        unexpectedServerError ? `HTTP ${message}` : undefined);
    }
    finally {
      if (!disposed) {
        submitting = false;
        updateBusy();
      }
    }
  };
  const submit = (event: SubmitEvent) => { event.preventDefault(); };
  eventHost.addEventListener("input", update);
  eventHost.addEventListener("change", update);
  document.addEventListener(dashboardBackendAvailabilityEventName, update);
  form.addEventListener("submit", submit);
  button.addEventListener("click", confirm);
  updateBusy();
  return {
    submitting: () => submitting,
    dispose: () => {
      disposed = true;
      content.inert = false;
      controls.inert = false;
      for (const dismiss of dismissButtons) dismiss.disabled = false;
      eventHost.removeAttribute("aria-busy");
      eventHost.removeEventListener("input", update);
      eventHost.removeEventListener("change", update);
      document.removeEventListener(dashboardBackendAvailabilityEventName, update);
      form.removeEventListener("submit", submit);
      button.removeEventListener("click", confirm);
      button.disabled = false;
      clearTooltip();
    },
  };
}

/** One option in a reusable dashboard choice control. */
export interface DashboardChoiceOption {
  /** Submitted option value. */
  value: string;
  /** User-facing option label. */
  label: string;
  /** Whether the option cannot be selected. */
  disabled?: boolean;
}

/** Choice text, tooltip, and optional semantic color for a segmented control. */
interface DashboardSegmentedOption extends DashboardChoiceOption {
  tooltip: string;
  tone?: "success" | "danger";
}

/** Creates a shared radio-backed toggle for mutually exclusive choices. */
export function dashboardSegmentedControl(
  name: string,
  label: string,
  options: readonly DashboardSegmentedOption[],
  selectedValue: string,
  onChange: (value: string) => void): HTMLElement {
  const choices = el("div", "dashboard-segmented-control");
  choices.setAttribute("role", "radiogroup");
  choices.setAttribute("aria-label", label);
  for (const choice of options) {
    const option = el("label", "dashboard-segmented-option");
    option.dataset.dashboardControlTooltip = "";
    option.dataset.tooltip = choice.tooltip;
    option.dataset.tooltipPlacement = "below";
    if (choice.tone) option.dataset.tone = choice.tone;
    const radio = el("input", "dashboard-segmented-radio");
    radio.type = "radio";
    radio.name = name;
    radio.value = choice.value;
    radio.checked = selectedValue === choice.value;
    radio.disabled = choice.disabled ?? false;
    radio.setAttribute("aria-description", choice.tooltip);
    radio.addEventListener("change", () => {
      if (radio.checked) onChange(choice.value);
    });
    option.append(radio, el("span", "", choice.label));
    choices.append(option);
  }
  return choices;
}

/** Reusable dashboard choice control that can update its options in place. */
export interface DashboardChoiceControl {
  /** Root control element. */
  element: HTMLElement;
  /** Returns the selected value. */
  value(): string;
  /** Replaces options and restores the preferred selection. */
  setOptions(options: DashboardChoiceOption[], selectedValue?: string): void;
  /** Enables or disables the selector. */
  setDisabled(disabled: boolean): void;
  /** Shows or hides the complete choice control. */
  setHidden(hidden: boolean): void;
  /** Closes the option menu. */
  close(): void;
}

/** Optional sizing and density for a reusable dashboard choice control. */
export interface DashboardChoiceConfig {
  /** Fits the closed control to its longest option. */
  fitButtonToOptions?: boolean;
  /** Minimum closed-control width. */
  minWidth?: number;
  /** Maximum closed-control width. */
  maxWidth?: number;
  /** Maximum opened-menu height. */
  maxMenuHeight?: number;
  /** Uses compact option typography and rows. */
  compact?: boolean;
  /** Hides the visible field caption while retaining an accessible name. */
  hideLabel?: boolean;
  /** Accessible field name when it differs from the visible caption. */
  ariaLabel?: string;
  /** Uses the standard dashboard selector button without dialog-specific chrome. */
  standardButton?: boolean;
  /** Adds a compact segmented caption to a standard dashboard selector. */
  segmentedLabel?: boolean;
  /** Optional icon shown before the selected value. */
  leadingIcon?: string;
}

/** Creates a decorative selection checkmark. */
export function dashboardSelectionCheck(checked = false): HTMLSpanElement {
  const check = el("span", "dashboard-select-check", checked ? "✓" : "");
  check.setAttribute("aria-hidden", "true");
  return check;
}

/** Creates a compact labeled choice control for dialogs and future dashboard actions. */
export function dashboardChoiceControl(
  label: string,
  options: DashboardChoiceOption[],
  selectedValue: string,
  onChange?: (value: string) => void,
  config: DashboardChoiceConfig = {}): DashboardChoiceControl {
  const standardButton = config.standardButton ?? false;
  const segmentedLabel = standardButton && Boolean(config.segmentedLabel);
  const host = el(
    "div",
    standardButton
      ? "dashboard-select"
      : "dashboard-choice-control dashboard-select");
  host.dataset.dashboardChoiceControl = "";
  host.classList.toggle("dashboard-choice-control-compact", !standardButton && Boolean(config.compact));
  host.classList.toggle("dashboard-choice-control-label-hidden", !standardButton && Boolean(config.hideLabel));
  const caption = el(
    "span",
    segmentedLabel ? "dashboard-select-choice-label" : "dashboard-choice-label",
    label);
  const valueLabel = el(
    "span",
    standardButton
      ? `dashboard-select-label${segmentedLabel ? " dashboard-select-choice-value" : ""}`
      : "dashboard-select-label dashboard-choice-value");
  const button = el(
    "button",
    standardButton
      ? `dashboard-select-button${segmentedLabel ? " dashboard-select-button-segmented" : ""}`
      : "dashboard-select-button dashboard-choice-button");
  button.type = "button";
  button.setAttribute("aria-haspopup", "listbox");
  button.setAttribute("aria-expanded", "false");
  const accessibleLabel = config.ariaLabel ?? label;
  button.append(
    ...(config.leadingIcon ? [icon(config.leadingIcon)] : []),
    ...(!config.hideLabel || segmentedLabel ? [caption] : []),
    valueLabel,
    icon("chevron-down", "dashboard-select-chevron"));
  const menu = el(
    "div",
    standardButton
      ? "dashboard-select-menu dashboard-select-menu-panel"
      : "dashboard-select-menu dashboard-select-menu-panel dashboard-choice-menu");
  menu.hidden = true;
  menu.setAttribute("role", "listbox");
  menu.setAttribute("aria-label", `Choose ${accessibleLabel.toLowerCase()}`);
  host.append(button, menu);
  let currentOptions: DashboardChoiceOption[] = [];
  let currentValue = "";
  const fitButtonWidth = () => {
    if (!config.fitButtonToOptions) return;
    const context = document.createElement("canvas").getContext("2d");
    if (!context) return;
    context.font = standardButton
      ? '13px Inter, ui-sans-serif, system-ui, -apple-system, "Segoe UI", sans-serif'
      : '11px Inter, ui-sans-serif, system-ui, -apple-system, "Segoe UI", sans-serif';
    const optionWidth = Math.max(
      0,
      ...currentOptions.map(option => context.measureText(option.label).width));
    context.font = '600 11px Inter, ui-sans-serif, system-ui, -apple-system, "Segoe UI", sans-serif';
    const labelWidth = !config.hideLabel || segmentedLabel
      ? context.measureText(label).width
      : 0;
    const minWidth = config.minWidth ?? 120;
    const maxWidth = config.maxWidth ?? 300;
    const chromeWidth = standardButton ? 70 : config.hideLabel ? 36 : 54;
    const width = Math.ceil(Math.max(minWidth, Math.min(maxWidth, labelWidth + optionWidth + chromeWidth)));
    if (standardButton) {
      host.dataset.dashboardDropdownWidth = "content";
      menu.dataset.dashboardDropdownFit = "content";
      host.style.setProperty("--dashboard-select-width", `${width}px`);
    }
    else {
      host.style.width = `${width}px`;
      host.style.flexBasis = `${width}px`;
    }
  };
  const close = () => {
    host.classList.remove("open");
    menu.hidden = true;
    menu.removeAttribute("style");
    button.setAttribute("aria-expanded", "false");
  };
  const positionMenu = () => {
    const rect = button.getBoundingClientRect();
    const viewportPadding = 16;
    const configuredWidth = Number.parseFloat(
      getComputedStyle(host).getPropertyValue("--dashboard-select-width"));
    const preferredWidth = config.fitButtonToOptions
      ? Math.max(host.offsetWidth, Number.isFinite(configuredWidth) ? configuredWidth : 0)
      : host.offsetWidth > 180 ? 300 : 180;
    const width = Math.min(
      window.innerWidth - viewportPadding * 2,
      Math.max(rect.width, preferredWidth));
    const maxMenuHeight = config.maxMenuHeight ?? 260;
    const spaceBelow = window.innerHeight - rect.bottom - viewportPadding - 6;
    const spaceAbove = rect.top - viewportPadding - 6;
    const availableHeight = Math.max(80, Math.min(maxMenuHeight, Math.max(spaceBelow, spaceAbove)));
    menu.style.position = "fixed";
    menu.style.right = "auto";
    menu.style.width = `${width}px`;
    menu.style.minWidth = "0";
    menu.style.maxWidth = `${width}px`;
    menu.style.maxHeight = `${availableHeight}px`;
    menu.style.left = `${Math.max(
      viewportPadding,
      Math.min(rect.left, window.innerWidth - width - viewportPadding))}px`;
    const menuHeight = Math.min(menu.scrollHeight, availableHeight);
    const top = spaceBelow >= menuHeight || spaceBelow >= spaceAbove
      ? rect.bottom + 6
      : Math.max(viewportPadding, rect.top - menuHeight - 6);
    menu.style.top = `${top}px`;
  };
  const selectValue = (value: string, notify: boolean) => {
    currentValue = currentOptions.some(option => option.value === value)
      ? value
      : currentOptions[0]?.value ?? "";
    valueLabel.textContent = currentOptions.find(option => option.value === currentValue)?.label ?? "";
    button.setAttribute("aria-label", `Choose ${accessibleLabel.toLowerCase()}: ${valueLabel.textContent}`);
    for (const option of menu.querySelectorAll<HTMLElement>(".dashboard-select-option")) {
      const selected = option.dataset.dashboardChoiceValue === currentValue;
      option.setAttribute("aria-selected", String(selected));
      const check = option.querySelector<HTMLElement>(".dashboard-select-check");
      if (check) check.textContent = selected ? "✓" : "";
    }
    if (notify) onChange?.(currentValue);
  };
  const setOptions = (nextOptions: DashboardChoiceOption[], nextValue = currentValue) => {
    currentOptions = [...nextOptions];
    menu.replaceChildren(...currentOptions.map(option => {
      const node = el("button", "dashboard-select-option");
      node.type = "button";
      node.dataset.dashboardChoiceValue = option.value;
      node.disabled = Boolean(option.disabled);
      node.setAttribute("role", "option");
      node.append(
        dashboardSelectionCheck(),
        el("span", "dashboard-select-option-label", option.label));
      node.addEventListener("click", event => {
        event.stopPropagation();
        selectValue(option.value, true);
        close();
      });
      return node;
    }));
    fitButtonWidth();
    selectValue(nextValue, false);
  };
  setOptions(options, selectedValue);
  button.addEventListener("click", event => {
    event.stopPropagation();
    const opening = menu.hidden;
    close();
    if (opening && !button.disabled) {
      closeOtherDashboardSelects(host);
      host.classList.add("open");
      menu.hidden = false;
      positionMenu();
      refreshOverlayScrollbars();
      button.setAttribute("aria-expanded", "true");
    }
  });
  host.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.stopPropagation();
      close();
      button.focus();
    }
  });
  const closeOnOutsideClick = (event: MouseEvent) => {
    if (!(event.target instanceof Node) || !host.contains(event.target)) close();
  };
  document.addEventListener("click", closeOnOutsideClick);
  host.addEventListener(
    "dashboard-choice-dispose",
    () => document.removeEventListener("click", closeOnOutsideClick),
    { once: true });
  return {
    element: host,
    value: () => currentValue,
    setOptions,
    setDisabled: disabled => {
      button.disabled = disabled;
      if (disabled) close();
    },
    setHidden: hidden => {
      host.hidden = hidden;
      if (hidden) close();
    },
    close,
  };
}

/** Closes dashboard selectors except the optional selector being opened. */
function closeOtherDashboardSelects(activeHost: HTMLElement | null = null): void {
  hideDashboardTooltip();
  for (const host of document.querySelectorAll<HTMLElement>(".dashboard-select.open")) {
    if (host === activeHost) continue;
    host.classList.remove("open");
    const menu = host.querySelector<HTMLElement>(".dashboard-select-menu");
    const button = host.querySelector<HTMLElement>(".dashboard-select-button");
    if (menu?.matches(":popover-open")) menu.hidePopover();
    if (menu) menu.hidden = true;
    button?.setAttribute("aria-expanded", "false");
  }
}

/** Creates the shared nested editor shell; callers own fields, confirmation, and persistence. */
export function createDashboardEditorDialog(
  title: string,
  iconName: string,
  existing: boolean,
  tone: "primary" | "warning" = "primary") {
  const dialog = el("dialog", "dashboard-confirm-dialog dashboard-confirm-dialog-divided dashboard-editor-dialog");
  dialog.setAttribute("aria-label", title);
  const card = el("div", "dashboard-confirm-dialog-card");
  const head = el("div", "dashboard-confirm-dialog-head");
  const emblem = el("span", `dashboard-confirm-dialog-icon ${tone}`);
  emblem.append(icon(iconName));
  const close = el("button", "dashboard-confirm-dialog-close");
  close.type = "button";
  close.setAttribute("aria-label", "Close editor");
  close.append(icon("x"));
  head.append(emblem, el("h2", "", title), close);
  const content = el("div", "dashboard-confirm-dialog-content dashboard-editor-content");
  const actions = el("div", "dashboard-confirm-dialog-actions");
  const remove = el("button", "dashboard-button dashboard-dialog-button danger", "Remove");
  remove.type = "button";
  remove.hidden = !existing;
  const buttons = el("div", "dashboard-confirm-dialog-buttons");
  const cancel = el("button", "dashboard-button dashboard-dialog-button", "Back");
  cancel.type = "button";
  const accept = el("button", "dashboard-button dashboard-dialog-button primary", "Confirm");
  accept.type = "button";
  buttons.append(cancel, accept);
  actions.append(remove, buttons);
  card.append(head, content, actions);
  dialog.append(card);
  cancel.addEventListener("click", () => dialog.close("cancel"));
  remove.addEventListener("click", () => dialog.close("remove"));
  dialog.addEventListener("keydown", event => {
    if (event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    dialog.close("cancel");
  });
  requireDashboardDialogAction(dialog, true);
  return { dialog, content, close, remove, accept };
}

/** Opens a modal and owns its result, cancellation, and one-time disposal. */
export function showDashboardDialog<T>(
  dialog: HTMLDialogElement,
  options: {
    signal?: AbortSignal;
    focus: HTMLElement;
    readResult: () => T;
    dispose: () => void;
    onOpen?: () => void;
  }): Promise<T> {
  return new Promise((resolve, reject) => {
    let disposed = false;
    const abort = () => dialog.close("cancel");
    const cleanup = () => {
      if (disposed) return;
      disposed = true;
      options.signal?.removeEventListener("abort", abort);
      dialog.removeEventListener("close", finish);
      try {
        options.dispose();
      }
      finally {
        dialog.remove();
      }
    };
    const finish = () => {
      try {
        let result: T;
        try {
          result = options.readResult();
        }
        finally {
          cleanup();
        }
        resolve(result);
      }
      catch (error) {
        reject(error);
      }
    };
    dialog.addEventListener("close", finish, { once: true });
    options.signal?.addEventListener("abort", abort, { once: true });
    document.body.append(dialog);
    try {
      closeOtherDashboardSelects();
      dialog.showModal();
      options.focus.focus({ preventScroll: true });
      if (options.signal?.aborted) abort();
      else options.onOpen?.();
    }
    catch (error) {
      cleanup();
      reject(error);
    }
  });
}

/** Marks invalid fields, briefly flashing and focusing them only on confirmation. */
export function validateDashboardRequiredFields(
  fields: readonly (HTMLInputElement | HTMLTextAreaElement)[],
  flash = false): boolean {
  const missing = fields.filter(field => (field.required && !field.value.trim()) || !field.validity.valid);
  const animate = flash && !window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  for (const field of fields) {
    const invalid = missing.includes(field);
    if (invalid) field.setAttribute("aria-invalid", "true");
    else field.removeAttribute("aria-invalid");
    const surface = field.closest<HTMLElement>("[data-dashboard-field-surface]") ?? field;
    for (const animation of surface.getAnimations()) {
      if (animation.id === "dashboard-required") animation.cancel();
    }
    if (invalid && animate) {
      surface.animate([
        {},
        { borderColor: "var(--color-danger)", boxShadow: "0 0 0 2px var(--color-danger)", offset: .3 },
        {},
      ], { id: "dashboard-required", duration: 400, easing: "ease-out" });
    }
  }
  if (flash && missing.length) {
    missing[0].focus({ preventScroll: true });
    missing[0].scrollIntoView({ block: "nearest" });
  }
  return missing.length === 0;
}

/** Applies shared dismissal behavior to a dashboard dialog. */
export function requireDashboardDialogAction(
  dialog: HTMLDialogElement,
  allowKeyboardCancel = false): void {
  const preventCancel = (event: Event) => event.preventDefault();
  const closeButton = dialog.querySelector<HTMLButtonElement>(
    ".dashboard-confirm-dialog-close");
  const close = () => {
    if (dialog.getAttribute("aria-busy") !== "true") dialog.close("cancel");
  };
  const closeOnBackdrop = (event: MouseEvent) => {
    const card = dialog.querySelector<HTMLElement>(".dashboard-confirm-dialog-card");
    if (card && event.composedPath().includes(card)) return;
    close();
  };
  const cleanup = () => {
    if (!allowKeyboardCancel) dialog.removeEventListener("cancel", preventCancel);
    dialog.removeEventListener("click", closeOnBackdrop);
    closeButton?.removeEventListener("click", close);
  };
  if (!allowKeyboardCancel) dialog.addEventListener("cancel", preventCancel);
  dialog.addEventListener("click", closeOnBackdrop);
  closeButton?.addEventListener("click", close);
  dialog.addEventListener("close", cleanup, { once: true });
}

/** Bounding edges of one rendered line of dialog text. */
interface DashboardDialogTextLine {
  top: number;
  left: number;
  right: number;
}

/** Fitness measurements used to pick the best dialog width for readable text wrapping. */
interface DashboardDialogLayoutScore {
  lineImbalance: number;
  unusedWidthRatio: number;
  idealWidthDistance: number;
  maximumViolation: number;
  totalViolation: number;
}

/** Target character-count range for comfortably readable dialog text lines. */
const dashboardDialogReadingCharacters = {
  minimum: 42,
  ideal: 58,
  maximum: 72,
} as const;
/** Maximum acceptable imbalance ratio between dialog text line lengths. */
const dashboardDialogLineImbalanceTolerance = .1;
/** Maximum acceptable ratio of unused dialog width before a narrower fit is preferred. */
const dashboardDialogUnusedWidthTolerance = .12;

/** Measures the actual rendered word distribution for one plain-text dialog element. */
function dashboardDialogTextLines(element: HTMLElement): DashboardDialogTextLine[] {
  const textNode = element.firstChild;
  const text = textNode?.textContent ?? "";
  if (!textNode || !text.trim()) return [];
  const range = document.createRange();
  const lines: DashboardDialogTextLine[] = [];
  for (const match of text.matchAll(/\S+/gu)) {
    const start = match.index;
    range.setStart(textNode, start);
    range.setEnd(textNode, start + match[0].length);
    for (const rect of range.getClientRects()) {
      if (rect.width <= 0 || rect.height <= 0) continue;
      let line = lines.find(item => Math.abs(item.top - rect.top) <= 1);
      if (!line) {
        line = {
          top: rect.top,
          left: rect.left,
          right: rect.right,
        };
        lines.push(line);
      }
      line.left = Math.min(line.left, rect.left);
      line.right = Math.max(line.right, rect.right);
    }
  }
  range.detach();
  return lines.sort((left, right) => left.top - right.top);
}

/** Returns whether the dialog title and visible action buttons remain on one line. */
function dashboardDialogChromeFits(
  title: HTMLElement,
  buttons: readonly HTMLButtonElement[]): boolean {
  const titleStyle = getComputedStyle(title);
  const titleLineHeight = Number.parseFloat(titleStyle.lineHeight)
    || (Number.parseFloat(titleStyle.fontSize) || 15) * 1.2;
  if (title.getBoundingClientRect().height > titleLineHeight * 1.5) return false;
  const visibleButtons = buttons.filter(button => !button.hidden);
  if (visibleButtons.length < 2) return true;
  const firstTop = visibleButtons[0].getBoundingClientRect().top;
  return visibleButtons.every(button =>
    Math.abs(button.getBoundingClientRect().top - firstTop) <= 1);
}

/** Measures one CSS character unit using the active detail typography. */
function dashboardDialogCharacterWidth(element: HTMLElement): number {
  const style = getComputedStyle(element);
  const canvas = document.createElement("canvas");
  const context = canvas.getContext("2d");
  if (!context) return Math.max(1, Number.parseFloat(style.fontSize) * .5);
  context.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
  return Math.max(1, context.measureText("0").width);
}

/** Scores one rendered detail layout against the shared dialog wrapping policy. */
function dashboardDialogLayoutScore(
  width: number,
  idealWidth: number,
  widthRange: number,
  detailWidth: number,
  lines: readonly DashboardDialogTextLine[]): DashboardDialogLayoutScore {
  if (!lines.length) {
    return {
      lineImbalance: 0,
      unusedWidthRatio: 0,
      idealWidthDistance: Math.abs(width - idealWidth) / widthRange,
      maximumViolation: 0,
      totalViolation: 0,
    };
  }
  const lineWidths = lines.map(line => line.right - line.left);
  const lineMean = lineWidths.reduce((sum, value) => sum + value, 0)
    / Math.max(1, lineWidths.length);
  const lineVariance = lineWidths.reduce(
    (sum, value) => sum + Math.pow((value - lineMean) / Math.max(1, lineMean), 2),
    0) / Math.max(1, lineWidths.length);
  const longestLine = Math.max(...lineWidths);
  const unusedWidthRatio = Math.max(0, detailWidth - longestLine) / Math.max(1, detailWidth);
  const lineImbalance = Math.sqrt(lineVariance);
  const lineViolation = Math.max(
    0,
    lineImbalance - dashboardDialogLineImbalanceTolerance)
    / dashboardDialogLineImbalanceTolerance;
  const unusedWidthViolation = Math.max(
    0,
    unusedWidthRatio - dashboardDialogUnusedWidthTolerance)
    / dashboardDialogUnusedWidthTolerance;
  return {
    lineImbalance,
    unusedWidthRatio,
    idealWidthDistance: Math.abs(width - idealWidth) / widthRange,
    maximumViolation: Math.max(lineViolation, unusedWidthViolation),
    totalViolation: lineViolation + unusedWidthViolation,
  };
}

/** Returns whether one measured layout is preferable to the current selection. */
function isBetterDashboardDialogLayout(
  candidate: DashboardDialogLayoutScore,
  current: DashboardDialogLayoutScore): boolean {
  if (candidate.maximumViolation !== current.maximumViolation) {
    return candidate.maximumViolation < current.maximumViolation;
  }
  if (candidate.totalViolation !== current.totalViolation) {
    return candidate.totalViolation < current.totalViolation;
  }
  if (candidate.idealWidthDistance !== current.idealWidthDistance) {
    return candidate.idealWidthDistance < current.idealWidthDistance;
  }
  if (candidate.lineImbalance !== current.lineImbalance) {
    return candidate.lineImbalance < current.lineImbalance;
  }
  return candidate.unusedWidthRatio < current.unusedWidthRatio;
}

/** Chooses the best measured confirmation width within responsive reading bounds. */
function layoutDashboardConfirmationDialog(
  dialog: HTMLDialogElement,
  title: HTMLElement,
  detail: HTMLElement,
  buttons: readonly HTMLButtonElement[]): void {
  if (dialog.classList.contains("dashboard-confirm-dialog-has-options")
      || dialog.classList.contains("dashboard-confirm-dialog-iteration")
      || dialog.classList.contains("dashboard-confirm-dialog-content-viewer")
      || detail.hidden
      || !detail.textContent?.trim()) {
    dialog.style.removeProperty("--dashboard-confirm-dialog-width");
    return;
  }
  const viewportLimit = Math.max(1, Math.floor(Math.min(
    window.innerWidth * .8,
    window.innerWidth - 32)));
  dialog.style.setProperty("--dashboard-confirm-dialog-width", `${viewportLimit}px`);
  const horizontalInset = Math.max(
    0,
    dialog.getBoundingClientRect().width - detail.getBoundingClientRect().width);
  const characterWidth = dashboardDialogCharacterWidth(detail);
  const maximumWidth = Math.min(
    viewportLimit,
    Math.ceil(characterWidth * dashboardDialogReadingCharacters.maximum + horizontalInset));
  const minimumWidth = Math.min(
    maximumWidth,
    Math.ceil(characterWidth * dashboardDialogReadingCharacters.minimum + horizontalInset));
  const idealWidth = Math.min(
    maximumWidth,
    Math.max(
      minimumWidth,
      Math.ceil(characterWidth * dashboardDialogReadingCharacters.ideal + horizontalInset)));
  const widthRange = Math.max(1, maximumWidth - minimumWidth);
  const widthStep = Math.max(2, Math.round(characterWidth / 2));
  const candidateWidths = new Set([minimumWidth, idealWidth, maximumWidth]);
  for (let width = minimumWidth; width <= maximumWidth; width += widthStep) {
    candidateWidths.add(width);
  }
  let selectedWidth = maximumWidth;
  let selectedScore: DashboardDialogLayoutScore | null = null;
  for (const width of [...candidateWidths].sort((left, right) => left - right)) {
    dialog.style.setProperty("--dashboard-confirm-dialog-width", `${width}px`);
    if (!dashboardDialogChromeFits(title, buttons)) continue;
    const detailWidth = detail.getBoundingClientRect().width;
    const score = dashboardDialogLayoutScore(
      width,
      idealWidth,
      widthRange,
      detailWidth,
      dashboardDialogTextLines(detail));
    if (selectedScore && !isBetterDashboardDialogLayout(score, selectedScore)) continue;
    selectedWidth = width;
    selectedScore = score;
  }
  dialog.style.setProperty("--dashboard-confirm-dialog-width", `${selectedWidth}px`);
}

/** Creates a compact switch using the shared dashboard toggle styling. */
export function dashboardSwitch(
  label: string,
  checked: boolean,
  onToggle: (checked: boolean) => void,
  tooltip?: (checked: boolean) => string): HTMLButtonElement {
  const toggle = el("button", "dashboard-dialog-mode-toggle");
  toggle.type = "button";
  toggle.setAttribute("role", "switch");
  toggle.setAttribute("aria-checked", String(checked));
  toggle.setAttribute("aria-label", label);
  const track = el("span", "dashboard-dialog-mode-toggle-track");
  if (tooltip) {
    track.dataset.dashboardControlTooltip = "";
    track.dataset.tooltip = tooltip(checked);
    track.dataset.tooltipPlacement = "below";
  }
  track.append(el("span", "dashboard-dialog-mode-toggle-knob"));
  toggle.append(el("span", "", label), track);
  toggle.addEventListener("click", () => {
    checked = toggle.getAttribute("aria-checked") !== "true";
    toggle.setAttribute("aria-checked", String(checked));
    if (tooltip) {
      track.dataset.tooltip = tooltip(checked);
    }
    onToggle(checked);
  });
  return toggle;
}

/** Creates a shared overlay status, warning, or error message. */
export function dashboardOverlayMessage(text = "", tone: "neutral" | "warning" | "error" = "neutral"): HTMLElement {
  const message = el("p", "dashboard-overlay-message");
  setDashboardOverlayMessage(message, text, tone);
  return message;
}

/** Updates overlay text and keeps error icons, tone, and announcements consistent. */
export function setDashboardOverlayMessage(
  message: HTMLElement, text: string, tone: "neutral" | "warning" | "error" = "neutral",
  showWarningIcon = false): void {
  message.classList.toggle("warning", tone === "warning");
  message.classList.toggle("error", tone === "error");
  message.setAttribute("role", tone === "error" ? "alert" : "status");
  if (tone === "error") message.replaceChildren(icon("alert-circle"), el("span", "", text));
  else if (tone === "warning" && showWarningIcon) message.replaceChildren(icon("metric-alert"), el("span", "", text));
  else message.textContent = text;
  message.hidden = !text.trim();
}

/** Creates the shared advanced-options switch used by dashboard dialogs. */
export function dashboardAdvancedOptions(onToggle: (visible: boolean) => void): HTMLButtonElement {
  const toggle = dashboardSwitch("Advanced options", false, visible => {
    toggle.setAttribute("aria-label", visible ? "Hide advanced options" : "Show advanced options");
    onToggle(visible);
    window.dispatchEvent(new Event("resize"));
    requestAnimationFrame(() =>
      toggle.closest<HTMLElement>("dialog[open]")?.focus({ preventScroll: true }));
  });
  toggle.setAttribute("aria-label", "Show advanced options");
  return toggle;
}

/** Creates one shared required or selectable context card. */
export function dashboardContextOption(
  label: string,
  status: string,
  included: boolean,
  onChange?: (included: boolean) => void,
  available = true): HTMLElement {
  included = included && available;
  const locked = !onChange || !available;
  const row = el(locked ? "div" : "label",
    `dashboard-overlay-option-card ${locked ? "locked" : "selectable"} ${included ? "included" : "excluded"}`);
  if (!available) row.setAttribute("aria-disabled", "true");
  if (locked) {
    const indicator = el("span", "dashboard-overlay-required-check");
    indicator.append(icon(included ? "check" : "minus"));
    indicator.setAttribute("aria-hidden", "true");
    row.append(indicator);
  }
  else {
    const toggle = el("input", "dashboard-overlay-toggle");
    toggle.type = "checkbox";
    toggle.checked = included;
    const update = () => {
      row.classList.toggle("included", toggle.checked);
      row.classList.toggle("excluded", !toggle.checked);
      toggle.setAttribute("aria-label", `${toggle.checked ? "Exclude" : "Include"} ${label.toLowerCase()}`);
    };
    update();
    toggle.addEventListener("change", () => {
      update();
      onChange?.(toggle.checked);
    });
    row.append(toggle);
  }
  const copy = el("span", "dashboard-overlay-option-copy");
  copy.append(el("strong", "dashboard-overlay-option-name", label),
    el("span", "dashboard-overlay-option-status", status));
  row.append(copy);
  return row;
}

/** Opens the shared confirmation dialog with action-specific content. */
export function confirmDashboardAction(options: DashboardConfirmationOptions): Promise<boolean> {
  const template = document.getElementById("dashboard-confirm-dialog");
  const nested = template instanceof HTMLDialogElement && template.open;
  const dialog = nested ? template.cloneNode(true) : template;
  if (!(dialog instanceof HTMLDialogElement)) return Promise.resolve(false);
  if (nested) {
    // Keep the active form intact when a submission opens an error popup.
    const id = `dashboard-confirm-dialog-${crypto.randomUUID()}`;
    dialog.id = id;
    dialog.removeAttribute("open");
    for (const element of dialog.querySelectorAll<HTMLElement>("[id]")) {
      element.id = element.id.replace("dashboard-confirm-dialog", id);
    }
    dialog.setAttribute("aria-labelledby", `${id}-title`);
    dialog.setAttribute("aria-describedby", `${id}-detail`);
  }
  const iconHost = dialog.querySelector<HTMLElement>(".dashboard-confirm-dialog-icon");
  const title = dialog.querySelector<HTMLElement>(`#${dialog.id}-title`);
  const detail = dialog.querySelector<HTMLElement>(`#${dialog.id}-detail`);
  const cancelButton = dialog.querySelector<HTMLButtonElement>(`#${dialog.id}-cancel`);
  const confirmButton = dialog.querySelector<HTMLButtonElement>(`#${dialog.id}-confirm`);
  const form = dialog.querySelector<HTMLFormElement>("form.dashboard-confirm-dialog-card");
  const contentHost = dialog.querySelector<HTMLElement>(`#${dialog.id}-content`);
  const controlsHost = dialog.querySelector<HTMLElement>(`#${dialog.id}-options`);
  if (!(iconHost instanceof HTMLElement)
      || !(title instanceof HTMLElement)
      || !(detail instanceof HTMLElement)
      || !(contentHost instanceof HTMLElement)
      || !(controlsHost instanceof HTMLElement)
      || !(form instanceof HTMLFormElement)
      || !(cancelButton instanceof HTMLButtonElement)
      || !(confirmButton instanceof HTMLButtonElement)) {
    return Promise.resolve(false);
  }
  title.textContent = options.title;
  detail.textContent = options.detail;
  detail.hidden = !options.detail.trim();
  iconHost.hidden = !options.iconName;
  iconHost.replaceChildren(...(options.iconName ? [icon(options.iconName)] : []));
  if (options.iconName) iconHost.dataset.icon = options.iconName;
  else delete iconHost.dataset.icon;
  iconHost.classList.remove("danger", "primary", "warning");
  confirmButton.classList.remove("danger", "primary", "warning");
  if (options.tone) {
    iconHost.classList.add(options.tone);
    confirmButton.classList.add(options.tone);
  }
  cancelButton.textContent = options.cancelLabel ?? "Back";
  cancelButton.hidden = options.variant === "content" || options.hideCancel === true;
  confirmButton.textContent = options.confirmLabel;
  confirmButton.value = options.confirmValue;
  contentHost.replaceChildren(...(options.content ?? []));
  contentHost.hidden = !options.content?.some(content => !content.hidden);
  controlsHost.replaceChildren(...(options.controls ?? []));
  controlsHost.hidden = !options.controls?.length;
  dialog.classList.toggle(
    "dashboard-confirm-dialog-has-options",
    Boolean(options.controls?.length || options.content?.length));
  dialog.classList.toggle(
    "dashboard-confirm-dialog-divided",
    options.variant === "divided");
  dialog.classList.remove("dashboard-confirm-dialog-iteration");
  dialog.classList.toggle(
    "dashboard-confirm-dialog-content-viewer",
    options.variant === "content");
  dialog.returnValue = "";
  return new Promise(resolve => {
    let layoutFrame = 0;
    const closeButton = dialog.querySelector<HTMLButtonElement>(".dashboard-confirm-dialog-close");
    const layoutDialog = () => {
      if (layoutFrame) return;
      layoutFrame = window.requestAnimationFrame(() => {
        layoutFrame = 0;
        layoutDashboardConfirmationDialog(dialog, title, detail, [cancelButton, confirmButton]);
      });
    };
    const submission = bindDashboardActionSubmission(
      form, contentHost, controlsHost, confirmButton, options,
      () => dialog.close(options.confirmValue),
      closeButton ? [cancelButton, closeButton] : [cancelButton]);
    const cancel = () => { if (!submission.submitting()) dialog.close("cancel"); };
    const cleanupValidation = () => {
      submission.dispose();
      cancelButton.removeEventListener("click", cancel);
      window.removeEventListener("resize", layoutDialog);
      if (layoutFrame) window.cancelAnimationFrame(layoutFrame);
    };
    window.addEventListener("resize", layoutDialog);
    cancelButton.addEventListener("click", cancel);
    dialog.addEventListener(
      "close",
      () => {
        cleanupValidation();
        for (const control of dialog.querySelectorAll<HTMLElement>("[data-dashboard-choice-control]")) {
          control.dispatchEvent(new Event("dashboard-choice-dispose"));
        }
        contentHost.replaceChildren();
        contentHost.hidden = true;
        controlsHost.replaceChildren();
        controlsHost.hidden = true;
        detail.textContent = "";
        if (nested) dialog.remove();
        resolve(dialog.returnValue === options.confirmValue);
      },
      { once: true });
    requireDashboardDialogAction(dialog, options.variant === "content");
    closeOtherDashboardSelects();
    if (nested) document.body.append(dialog);
    dialog.showModal();
    layoutDialog();
    dialog.tabIndex = -1;
    dialog.focus({ preventScroll: true });
  });
}

/** Shows a dashboard-native action failure. */
export function showDashboardActionError(title: string, message: unknown, technicalDetails?: string): void {
  const content: HTMLElement[] = [];
  if (technicalDetails) {
    content.push(el("pre", "dashboard-action-error-details", technicalDetails));
  }
  void confirmDashboardAction({
    title,
    detail: String(message),
    content,
    iconName: "alert-circle",
    tone: "danger",
    variant: "divided",
    confirmLabel: "Close",
    confirmValue: "close",
    hideCancel: true,
  });
}

/** Displays complete read-only text in the shared dashboard overlay. */
export async function showDashboardTextOverlay(
  title: string,
  path: string,
  content: string): Promise<void> {
  const dialog = document.getElementById("dashboard-confirm-dialog");
  if (dialog instanceof HTMLDialogElement) {
    dialog.style.setProperty(
      "--dashboard-content-preview-width",
      `${dashboardTextOverlayWidth(path, content)}px`);
  }
  const preview = el(
    "pre",
    "dashboard-content-preview dashboard-overlay-scroll-host",
    content);
  const pathRow = el("div", "dashboard-content-preview-path-row");
  pathRow.append(
    pathValueInput(path, "dashboard-value dashboard-content-preview-path", {
      resetScroll: true,
      preventHorizontalWheel: true,
    }),
    copyValueButton(
      path,
      `${title.toLowerCase()} content path`,
      "inline-copy-button dashboard-value-copy dashboard-content-preview-copy"));
  try {
    const closed = confirmDashboardAction({
      title,
      detail: "",
      confirmLabel: "Close",
      confirmValue: "close",
      content: [pathRow, preview],
      variant: "content",
    });
    requestAnimationFrame(refreshOverlayScrollbars);
    await closed;
  }
  finally {
    preview.textContent = "";
    pathRow.replaceChildren();
    if (dialog instanceof HTMLDialogElement) {
      dialog.style.removeProperty("--dashboard-content-preview-width");
    }
  }
}

/** Returns a button that lazily previews text from one dashboard endpoint. */
export function previewDashboardTextButton(
  requestPath: string,
  displayPath: string,
  label: string,
  actionLabel = `${label.toLowerCase()} content`): HTMLButtonElement {
  const button = el(
    "button",
    "inline-copy-button dashboard-value-copy dashboard-content-artifact-action") as HTMLButtonElement;
  button.type = "button";
  button.title = `View ${actionLabel}`;
  button.setAttribute("aria-label", button.title);
  button.append(icon("maximize"));
  button.addEventListener("click", async event => {
    event.preventDefault();
    event.stopPropagation();
    button.disabled = true;
    try {
      const artifact = await getJson<{ content: string }>(requestPath);
      await showDashboardTextOverlay(label, displayPath, artifact.content);
    }
    catch (error) {
      console.warn(`Failed to load ${actionLabel}.`, error);
      button.dataset.tooltip = `Unable to load ${actionLabel}`;
    }
    finally {
      button.disabled = false;
    }
  });
  return button;
}

/** Returns a button that previews one validated transform-owned text file. */
export function previewDashboardStoredTextButton(
  path: string,
  displayPath: string,
  label: string,
  kind?: string,
  actionLabel?: string): HTMLButtonElement {
  const kindQuery = kind
    ? `&kind=${encodeURIComponent(kind)}`
    : "";
  return previewDashboardTextButton(
    scopedApiPath(`content/read?path=${encodeURIComponent(path)}${kindQuery}`),
    displayPath,
    label,
    actionLabel);
}

/** Calculates a bounded prompt overlay width from content and footer metadata. */
function dashboardTextOverlayWidth(path: string, content: string): number {
  const longestLine = String(content ?? "")
    .split("\n")
    .reduce((length, line) => Math.max(length, [...line].length), 0);
  const contentWidth = Math.min(960, Math.max(0, longestLine + 4) * 7.25);
  const pathWidth = Math.min(900, (Math.min(String(path ?? "").length, 110) + 2) * 6.2 + 126);
  const viewportWidth = Math.max(320, window.innerWidth * .9);
  return Math.min(viewportWidth, Math.max(440, contentWidth, pathWidth));
}

/** Updates inline detail container match for the active dashboard view. */
export function setInlineDetailContainerMatch(matches: boolean): boolean {
  const previous = useInlineDetailLayout();
  inlineDetailContainerMatches = matches;
  const next = useInlineDetailLayout();
  document.documentElement.classList.toggle("inline-detail-layout", next);
  return previous !== next;
}

/** Returns refresh inline detail layout class for the active Ui view. */
export function refreshInlineDetailLayoutClass(): boolean {
  const next = useInlineDetailLayout();
  const previous = document.documentElement.classList.contains("inline-detail-layout");
  document.documentElement.classList.toggle("inline-detail-layout", next);
  return previous !== next;
}

/** Returns use inline detail layout for the active Ui view. */
export function useInlineDetailLayout(): boolean {
  return inlineDetailMediaQuery.matches || inlineDetailContainerMatches;
}

/** Returns path value input for the active Ui view. */
export function pathValueInput(path: string, className: string, options: PathValueInputOptions = {}): HTMLInputElement {
  const resetScroll = options.resetScroll ?? true;
  const preventHorizontalWheel = options.preventHorizontalWheel ?? true;
  const value = el("input", className);
  value.type = "text";
  value.readOnly = true;
  value.value = options.displayValue ?? path;
  value.addEventListener("keydown", event => {
    // WebKit can treat Backspace in a read-only input as browser Back.
    if (value.readOnly && event.key === "Backspace") event.preventDefault();
  });
  value.addEventListener("beforeinput", event => {
    // Embedded macOS browsers can leak arrow keys as text control characters.
    if (!event.isComposing && event.inputType === "insertText"
        && event.data && /^[\u001c-\u001f]+$/.test(event.data)) event.preventDefault();
  });
  value.addEventListener("wheel", event => {
    if (preventHorizontalWheel && Math.abs(event.deltaX) > Math.abs(event.deltaY)) event.preventDefault();
  }, { passive: false });
  if (resetScroll) {
    value.addEventListener("pointerup", () => {
      window.setTimeout(() => { value.scrollLeft = 0; }, 300);
    });
    value.addEventListener("blur", () => { value.scrollLeft = 0; });
  }
  return value;
}

/** Copies value button to the browser clipboard. */
export function copyValueButton(value: string, label: string, className = "inline-copy-button"): HTMLButtonElement {
  const button = el("button", "dashboard-copy-button");
  button.type = "button";
  button.className = className;
  button.title = `Copy ${label}`;
  button.setAttribute("aria-label", `Copy ${label}`);
  button.append(icon("copy"));
  if (!navigator.clipboard?.writeText) {
    button.disabled = true;
    return button;
  }
  button.addEventListener("click", async event => {
    event.preventDefault();
    event.stopPropagation();
    try {
      await navigator.clipboard.writeText(value);
      button.classList.remove("copy-failed");
      button.classList.add("copied");
      button.replaceChildren(icon("check-circle"));
      window.setTimeout(() => {
        button.classList.remove("copied");
        button.replaceChildren(icon("copy"));
      }, 1200);
    } catch (error) {
      console.warn(`Failed to copy dashboard ${label}.`, error);
      button.classList.add("copy-failed");
      button.title = "Copy failed";
    }
  });
  return button;
}

/** Creates an icon button for one validated dashboard open action. */
export function dashboardOpenButton(
  requestPath: string,
  action: string,
  title: string,
  logLabel: string): HTMLButtonElement {
  const button = el("button", "inline-copy-button dashboard-value-copy dashboard-open-action");
  button.type = "button";
  button.title = title;
  button.setAttribute("aria-label", title);
  button.append(icon("external-link"));
  button.addEventListener("click", async event => {
    event.preventDefault();
    event.stopPropagation();
    try {
      await postActionJson(requestPath, action);
      button.classList.remove("copy-failed");
    }
    catch (error) {
      console.warn(`Failed to open dashboard ${logLabel}.`, error);
      button.classList.add("copy-failed");
      button.title = "Open failed";
    }
  });
  return button;
}

/** Creates an open button for one server-resolved dashboard path kind. */
export function openDashboardPathButton(
  kind: string,
  label: string,
  selectorId?: string): HTMLButtonElement {
  const selector = selectorId ? `&selector=${encodeURIComponent(selectorId)}` : "";
  return dashboardOpenButton(
    scopedApiPath(`path/open?kind=${encodeURIComponent(kind)}${selector}`),
    "open-path",
    `Open ${label}`,
    label);
}

/** Creates an open button for one server-resolved global runtime path. */
export function openDashboardRuntimePathButton(
  kind: string,
  label: string): HTMLButtonElement {
  return dashboardOpenButton(
    `/api/path/open?kind=${encodeURIComponent(kind)}`,
    "open-path",
    `Open ${label}`,
    label);
}

/** Installs info tooltips for active page interactions. */
export function installInfoTooltips(): void {
  if (dashboardTooltip) return;
  dashboardTooltip = el("div", "dashboard-tooltip");
  dashboardTooltip.popover = "manual";
  dashboardTooltip.setAttribute("role", "tooltip");
  document.body.append(dashboardTooltip);
  let keyboardFocus = true;
  document.addEventListener("pointerdown", () => {
    keyboardFocus = false;
    pointerTooltipsSuppressed = true;
    hideDashboardTooltip();
  }, true);
  document.addEventListener("keydown", event => {
    keyboardFocus = true;
    if (event.key === "Escape") hideDashboardTooltip();
  }, true);
  document.addEventListener("beforetoggle", event => {
    if (event.target !== dashboardTooltip) hideDashboardTooltip();
  }, true);
  document.addEventListener("close", hideDashboardTooltip, true);
  document.addEventListener("mouseover", event => {
    if (pointerTooltipsSuppressed) return;
    const trigger = infoTooltipTrigger(event.target);
    if (trigger) showDashboardTooltip(trigger, dashboardTooltipPlacement(trigger));
  });
  document.addEventListener("pointermove", event => {
    const wasSuppressed = pointerTooltipsSuppressed;
    pointerTooltipsSuppressed = false;
    if (!wasSuppressed) return;
    const trigger = infoTooltipTrigger(event.target);
    if (trigger) {
      showDashboardTooltip(trigger, dashboardTooltipPlacement(trigger));
      return;
    }
    const overflowTrigger = event.target instanceof Element
      ? event.target.closest<HTMLElement>("[data-dashboard-overflow-tooltip]")
      : null;
    if (overflowTrigger) {
      showOverflowTooltip(
        overflowTrigger,
        overflowTrigger.querySelector<HTMLElement>(
          ".dashboard-select-option-label, .changes-tree-label"));
    }
  }, { passive: true });
  document.addEventListener("focusin", event => {
    if (!keyboardFocus) return;
    const trigger = infoTooltipTrigger(event.target);
    if (trigger) showDashboardTooltip(trigger, dashboardTooltipPlacement(trigger));
  });
  document.addEventListener("mouseout", event => {
    const trigger = infoTooltipTrigger(event.target);
    if (!trigger) return;
    if (event.relatedTarget instanceof Node && trigger.contains(event.relatedTarget)) return;
    hideDashboardTooltip();
  });
  document.addEventListener("focusout", event => {
    if (infoTooltipTrigger(event.target)) hideDashboardTooltip();
  });
  window.addEventListener("scroll", () => {
    pointerTooltipsSuppressed = true;
    hideDashboardTooltip();
  }, true);
  window.addEventListener("resize", hideDashboardTooltip);
}

/** Shows a dashboard tooltip only when its measured label overflows. */
export function showOverflowTooltip(
  trigger: HTMLElement,
  label = trigger.querySelector<HTMLElement>(".dashboard-select-option-label"),
  input: "pointer" | "focus" = "pointer"): boolean {
  if (input === "pointer" && pointerTooltipsSuppressed) return false;
  if (!label || label.scrollWidth <= label.clientWidth + 1) {
    hideDashboardTooltip();
    return false;
  }
  showDashboardTooltip(trigger, "above");
  return true;
}

/** Returns hide dashboard tooltip for the active Ui view. */
export function hideDashboardTooltip(): void {
  dashboardTooltip?.classList.remove("visible");
  if (dashboardTooltip?.matches(":popover-open")) dashboardTooltip.hidePopover();
}

/** Returns show dashboard tooltip for the active Ui view. */
function showDashboardTooltip(
  trigger: HTMLElement,
  placement: "above" | "below" | "side" = "side"): void {
  if (!dashboardTooltip) return;
  const tooltip = dashboardTooltip;
  const host = trigger.closest<HTMLElement>("dialog[open], [popover]:popover-open") ?? document.body;
  if (tooltip.parentElement !== host) host.append(tooltip);
  const content = trigger.dataset.tooltip ?? "";
  const issueItems = dashboardIssueTooltipItems(trigger);
  const patternItems = dashboardPatternTooltipItems(trigger);
  const factItems = dashboardFactTooltipItems(trigger);
  const tooltipLead = trigger.dataset.tooltipLead;
  if (trigger.hasAttribute("data-tooltip-error")) {
    tooltip.replaceChildren(
      icon("metric-alert", "dashboard-tooltip-error-icon"),
      el("span", "dashboard-tooltip-error-text", content));
  }
  else if (tooltipLead) {
    const tone = trigger.dataset.tooltipTone === "insight"
      ? "insight"
      : "warning";
    tooltip.replaceChildren(
      el(
        "span",
        `dashboard-tooltip-lead ${tone}`,
        tooltipLead),
      document.createTextNode(` · ${content}`));
  }
  else if (issueItems.length) {
    const children: Node[] = [];
    for (const [index, item] of issueItems.entries()) {
      if (index) children.push(document.createTextNode("; "));
      children.push(
        el(
          "span",
          "dashboard-tooltip-issue-code",
          item.code),
        document.createTextNode(` · ${item.status} · ${item.detail}`));
    }
    tooltip.replaceChildren(...children);
  }
  else if (patternItems.length) {
    const children: Node[] = [];
    for (const [index, item] of patternItems.entries()) {
      if (index) children.push(document.createTextNode("; "));
      children.push(
        el(
          "span",
          "dashboard-tooltip-pattern-id",
          item.id),
        document.createTextNode(` · ${item.status} · ${item.detail}`));
    }
    tooltip.replaceChildren(...children);
  }
  else if (factItems.length) {
    const children: Node[] = [];
    for (const [index, item] of factItems.entries()) {
      if (index) children.push(document.createTextNode("; "));
      children.push(
        el(
          "span",
          `dashboard-tooltip-fact-action ${item.kind}`,
          item.action),
        document.createTextNode(` ${item.atom} · ${item.provenance}`));
    }
    tooltip.replaceChildren(...children);
  }
  else if (trigger.dataset.tooltipAdded !== undefined
      && trigger.dataset.tooltipRemoved !== undefined) {
    tooltip.replaceChildren(
      document.createTextNode(`${content} `),
      el(
        "span",
        "dashboard-change-summary-added",
        `+${trigger.dataset.tooltipAdded}`),
      document.createTextNode(" "),
      el(
        "span",
        "dashboard-change-summary-removed",
        `−${trigger.dataset.tooltipRemoved}`));
  }
  else {
    const textNode = tooltip.childNodes.length === 1 && tooltip.firstChild instanceof Text
      ? tooltip.firstChild
      : null;
    if (textNode) textNode.data = content;
    else tooltip.replaceChildren(document.createTextNode(content));
  }
  tooltip.style.width = "max-content";
  tooltip.classList.add("visible");
  tooltip.style.left = "0";
  tooltip.style.top = "0";
  if (!tooltip.matches(":popover-open")) tooltip.showPopover();
  fitDashboardTooltipWidth(tooltip);
  const triggerRect = trigger.getBoundingClientRect();
  const headerSelector = trigger.closest(".dashboard-topbar")
    ?.querySelector<HTMLElement>("#dashboard-context-select > button");
  const verticalAnchor = headerSelector?.getClientRects().length
    ? headerSelector.getBoundingClientRect() : triggerRect;
  const tooltipRect = tooltip.getBoundingClientRect();
  const gap = 8;
  let left: number;
  let top: number;
  if (placement === "above") {
    left = triggerRect.left + (triggerRect.width - tooltipRect.width) / 2;
    top = triggerRect.top - tooltipRect.height - gap;
    if (top < gap) top = triggerRect.bottom + gap;
  }
  else if (placement === "below") {
    left = triggerRect.left + (triggerRect.width - tooltipRect.width) / 2;
    top = verticalAnchor.bottom + gap;
    if (top + tooltipRect.height > window.innerHeight - gap) {
      top = verticalAnchor.top - tooltipRect.height - gap;
    }
  }
  else {
    left = triggerRect.right + gap;
    top = triggerRect.top + (triggerRect.height - tooltipRect.height) / 2;
    if (left + tooltipRect.width > window.innerWidth - gap) {
      left = triggerRect.left - tooltipRect.width - gap;
    }
  }
  left = Math.max(gap, Math.min(left, window.innerWidth - tooltipRect.width - gap));
  top = Math.max(gap, Math.min(top, window.innerHeight - tooltipRect.height - gap));
  tooltip.style.left = `${left}px`;
  tooltip.style.top = `${top}px`;
}

/** Returns structured atomic fact entries attached to one tooltip trigger. */
function dashboardFactTooltipItems(
  trigger: HTMLElement): Array<{
    action: string;
    atom: string;
    provenance: string;
    kind: string;
  }> {
  const value = trigger.dataset.tooltipFacts;
  if (!value) return [];
  const items = JSON.parse(value) as Array<{
    action?: unknown;
    atom?: unknown;
    provenance?: unknown;
    kind?: unknown;
  }>;
  return items.map(item => ({
    action: String(item.action ?? "changed"),
    atom: String(item.atom ?? "source"),
    provenance: String(item.provenance ?? "source diff fallback"),
    kind: String(item.kind ?? "replace"),
  }));
}

/** Returns structured pattern entries attached to one tooltip trigger. */
function dashboardPatternTooltipItems(
  trigger: HTMLElement): Array<{ id: string; status: string; detail: string }> {
  const value = trigger.dataset.tooltipPatterns;
  if (!value) return [];
  const items = JSON.parse(value) as Array<{
    id?: unknown;
    status?: unknown;
    detail?: unknown;
  }>;
  return items.map(item => ({
    id: String(item.id ?? "pattern"),
    status: String(item.status ?? "unverified"),
    detail: String(item.detail ?? "attribution unverified"),
  }));
}

/** Returns structured issue entries attached to one tooltip trigger. */
function dashboardIssueTooltipItems(
  trigger: HTMLElement): Array<{ code: string; status: string; detail: string }> {
  const value = trigger.dataset.tooltipIssues;
  if (!value) return [];
  const items = JSON.parse(value) as Array<{
    code?: unknown;
    status?: unknown;
    detail?: unknown;
  }>;
  return items.map(item => ({
    code: String(item.code ?? "issue"),
    status: String(item.status ?? "unresolved"),
    detail: String(item.detail ?? "issue remains"),
  }));
}

/** Returns the preferred placement for one dashboard tooltip trigger. */
function dashboardTooltipPlacement(
  trigger: HTMLElement): "above" | "below" | "side" {
  return trigger.dataset.tooltipPlacement === "below"
    ? "below"
    : trigger.dataset.tooltipPlacement === "above"
      ? "above"
      : "side";
}

/** Shrinks a tooltip while preserving line count and preferring longer upper lines. */
function fitDashboardTooltipWidth(tooltip: HTMLElement): void {
  const initialWidth = tooltip.getBoundingClientRect().width;
  const initialLineCount = dashboardTooltipLineCount(tooltip);
  let lower = Math.min(32, initialWidth);
  let upper = initialWidth;
  while (upper - lower > 1) {
    const candidate = (lower + upper) / 2;
    tooltip.style.width = `${candidate}px`;
    if (dashboardTooltipLineCount(tooltip) <= initialLineCount) upper = candidate;
    else lower = candidate;
  }
  const minimumWidth = upper;
  let preferredWidth = initialWidth;
  tooltip.style.width = `${initialWidth}px`;
  if (dashboardTooltipHasDescendingLines(tooltip)) {
    lower = minimumWidth;
    upper = initialWidth;
    while (upper - lower > 1) {
      const candidate = (lower + upper) / 2;
      tooltip.style.width = `${candidate}px`;
      if (dashboardTooltipLineCount(tooltip) <= initialLineCount
          && dashboardTooltipHasDescendingLines(tooltip)) {
        preferredWidth = candidate;
        upper = candidate;
      }
      else {
        lower = candidate;
      }
    }
  }
  else {
    preferredWidth = minimumWidth;
  }
  tooltip.style.width = `${Math.ceil(preferredWidth)}px`;
}

/** Counts rendered tooltip lines from text fragment rectangles. */
function dashboardTooltipLineCount(tooltip: HTMLElement): number {
  return dashboardTooltipLineWidths(tooltip).length;
}

/** Measures rendered tooltip line widths, including mixed text and styled spans. */
function dashboardTooltipLineWidths(tooltip: HTMLElement): number[] {
  const range = document.createRange();
  range.selectNodeContents(tooltip.querySelector(".dashboard-tooltip-error-text") ?? tooltip);
  const lines = new Map<number, { left: number; right: number }>();
  for (const rect of range.getClientRects()) {
    const top = Math.round(rect.top);
    const line = lines.get(top);
    if (line) {
      line.left = Math.min(line.left, rect.left);
      line.right = Math.max(line.right, rect.right);
    }
    else {
      lines.set(top, { left: rect.left, right: rect.right });
    }
  }
  const widths = [...lines.entries()]
    .sort(([left], [right]) => left - right)
    .map(([, line]) => line.right - line.left);
  return widths.length ? widths : [tooltip.getBoundingClientRect().width];
}

/** Reports whether tooltip lines are no wider than the line above them. */
function dashboardTooltipHasDescendingLines(tooltip: HTMLElement): boolean {
  const widths = dashboardTooltipLineWidths(tooltip);
  return widths.every((width, index) =>
    index === 0 || width <= widths[index - 1] + 1);
}

/** Returns info tooltip trigger for the active Ui view. */
function infoTooltipTrigger(target: EventTarget | null): HTMLElement | null {
  if (!(target instanceof Element)) return null;
  const trigger = target.closest<HTMLElement>(".info-dot[data-tooltip], .diff-evidence-marker[data-tooltip], .diff-line-region[data-tooltip], .diff-change-fact[data-tooltip], .health-copilot-cli-status[data-tooltip], .health-schema-status-icon[data-tooltip], .contract-execution-capability-chip[data-tooltip], .dashboard-leaf-badge[data-tooltip]");
  if (trigger) return trigger;
  const control = target.closest<HTMLElement>("[data-dashboard-control-tooltip][data-tooltip]");
  if (control) return control;
  const action = target.closest<HTMLElement>(
    "button[title], button[data-dashboard-button-tooltip], a[data-dashboard-button-tooltip]");
  if (!action) return null;
  if (action.title) {
    action.dataset.tooltip = action.title;
    if (!action.getAttribute("aria-label") && !action.textContent?.trim()) {
      action.setAttribute("aria-label", action.title);
    }
    action.removeAttribute("title");
  }
  if (!action.dataset.tooltip) return null;
  action.dataset.dashboardButtonTooltip = "";
  action.dataset.tooltipPlacement ||= "below";
  return action;
}
