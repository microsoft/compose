import { el } from "../ui/dom";
import { selectDropdownLayout } from "../state/event";
import { eventFilterLabel } from "../events";
import { icon,iconBadge } from "../ui/icons";
import { statusTone,toneClass } from "../ui/presentation";
import { state } from "../state";
import { routeHash } from "../routes";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import type { DashboardPageData,DashboardView,LooseRecord } from "../types";
import { configureDashboardActionTooltip,dashboardSelectionCheck,hideDashboardTooltip,installResponsiveControlBars,showOverflowTooltip } from "../ui/dashboard";
import { dashboardViewDefinitions } from "./view_definitions";

/** Sizing constraints shared by dropdown button and menu width computation. */
interface SelectDropdownWidthConfig {
  fitButtonToContent?: boolean;
  minButtonWidth?: number;
  maxButtonWidth?: number;
  extraMenuWidth?: number;
}

/** Rendering and interaction options for a multi-select dropdown control. */
interface SelectDropdownConfig extends SelectDropdownWidthConfig {
  fitMenuToContent?: boolean;
  buttonLabel?: (selected: readonly string[] | undefined) => string;
  disabled?: boolean;
  disabledTooltip?: string;
}

/** Rendering options for a simple toggle-item dropdown control. */
interface ToggleDropdownConfig {
  buttonClass?: string;
  /** Selects the trigger style without changing its accessible label. */
  buttonVariant?: "icon-button" | "summary-pill";
  /** Descriptive trigger tooltip; defaults to the menu label. */
  buttonTooltip?: string;
  iconName?: string;
  actionItems?: boolean;
}
/** Shared toggle or action entry, with optional disabled and descriptive tooltips. */
export type ToggleDropdownOption = [string, string, boolean, (checked: boolean) => void, string?, string?];
/** Shared text measurement context for dropdowns rendered before their panel becomes visible. */
let selectDropdownMeasureContext: CanvasRenderingContext2D | null = null;

/** Defines the dashboard load fallback message. */
export const dashboardLoadFallbackMessage =
  "Unable to load transform data, check the health status page for more details.";

/** Creates the shared add action used by editable chip lists. */
export function dashboardAddChip(label: string, tone: "info" | "warning" | "error" = "info"): HTMLButtonElement {
  const add = el("button", `scope-chip scope-chip-add ${tone}`);
  add.type = "button";
  add.title = label;
  add.setAttribute("aria-label", label);
  const outline = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  outline.classList.add("scope-chip-add-outline");
  outline.setAttribute("aria-hidden", "true");
  outline.setAttribute("focusable", "false");
  const border = document.createElementNS("http://www.w3.org/2000/svg", "rect");
  border.setAttribute("x", "0.5");
  border.setAttribute("y", "0.5");
  border.setAttribute("rx", "6.5");
  // 24 complete dash/gap pairs keep the join and opposite sides balanced.
  border.setAttribute("pathLength", "96");
  outline.append(border);
  add.append(outline, icon(tone === "info" ? "plus" : "minus"));
  return add;
}

/** Creates one collapsed dashboard disclosure with shared structure and styling. */
export function dashboardDisclosure(
  label: string,
  content: HTMLElement,
  sectionClass = "",
  bodyClass = ""): HTMLDetailsElement {
  const details = el("details", `dashboard-disclosure${sectionClass ? ` ${sectionClass}` : ""}`);
  const header = el("summary", "dashboard-disclosure-summary");
  header.append(
    iconBadge("chevron-right", "dashboard-disclosure-chevron"),
    el("span", "dashboard-disclosure-label", label),
  );
  const body = el("div", `dashboard-disclosure-body${bodyClass ? ` ${bodyClass}` : ""}`);
  body.append(content);
  details.append(header, body);
  return details;
}

/** Creates one middle-level layered card matching the review hierarchy. */
export function dashboardLayeredCard(
  label: string,
  content: HTMLElement,
  sectionClass = "",
  bodyClass = ""): HTMLDetailsElement {
  const details = el("details", `dashboard-layered-card${sectionClass ? ` ${sectionClass}` : ""}`);
  const summary = el("summary", "dashboard-layered-card-summary");
  summary.append(
    dashboardRowChevron(false),
    el("span", "dashboard-layered-card-title", label),
  );
  const body = el(
    "div",
    `dashboard-layered-body dashboard-layered-card-body${bodyClass ? ` ${bodyClass}` : ""}`);
  body.append(content);
  details.append(summary, body);
  return details;
}

/** Renders one shared flat shimmer inside an unresolved body. */
export function renderDashboardLayeredRowPendingBody(
  ariaLabel: string): HTMLElement {
  const body = el(
    "div",
    "dashboard-layered-body dashboard-layered-card-body dashboard-layered-pending-body");
  body.setAttribute("role", "status");
  body.setAttribute("aria-busy", "true");
  body.setAttribute("aria-label", ariaLabel);
  const row = el(
    "div",
    "dashboard-layered-row-summary dashboard-layered-pending-row");
  row.setAttribute("aria-hidden", "true");
  row.append(el("span", "dashboard-layered-pending-line"));
  body.append(row);
  return body;
}

/** Creates one accessible dashboard information tooltip trigger. */
export function dashboardInfoDot(label: string, tooltip: string): HTMLElement {
  const info = el("span", "info-dot", "i");
  info.tabIndex = 0;
  info.setAttribute("role", "img");
  info.setAttribute("aria-label", label);
  info.dataset.tooltip = tooltip;
  return info;
}

/** Reports whether presentation may hide the workspace-derived implicit default target. */
export function shouldHideSingleTarget(
  implicitTarget?: boolean): boolean {
  const implicit = implicitTarget ?? state.statusResource?.data?.implicitTarget;
  return implicit === true;
}
/** Hides one redundant selector only for the workspace-derived implicit default target. */
export function syncTransformTargetFilterVisibility(
  target: string | HTMLElement,
  reset?: () => void,
  implicitTarget?: boolean): boolean {
  const hidden = shouldHideSingleTarget(implicitTarget);
  if (hidden) reset?.();
  const node = typeof target === "string"
    ? document.getElementById(target)
    : target;
  if (node) {
    node.hidden = hidden;
    const controls = node.parentElement;
    if (controls?.classList.contains("dashboard-controls")) {
      controls.style.removeProperty("--dashboard-control-count");
      controls.classList.toggle("dashboard-controls-single-target", hidden);
    }
  }
  return hidden;
}

/** Keeps dashboard page controls visible but inert while content cannot be loaded. */
export function renderUnavailableDashboardControls(
  view: DashboardView,
  tooltip: string,
  selectors: string[] = []): void {
  const section = document.getElementById(`view-${view}`);
  if (!section) return;
  const roots = selectors.length
    ? selectors
        .map(selector => section.querySelector<HTMLElement>(selector))
        .filter((root): root is HTMLElement => root !== null)
    : [section];
  for (const control of dashboardViewDefinitions[view]?.unavailableControls ?? []) {
    const host = document.getElementById(control.id);
    if (!host || !roots.some(root => root.contains(host))) continue;
    if (!host?.querySelector(".dashboard-select-button")) {
      if (control.iconName) {
        renderToggleDropdown(control.id, [], {
          iconName: control.iconName,
          buttonClass: "dashboard-icon-select-button",
          buttonTooltip: control.label,
        });
      }
      else renderSelectDropdown(control.id, control.name, [["all", control.label]], "all");
    }
  }
  for (const root of roots) {
    for (const control of root.querySelectorAll<HTMLInputElement | HTMLButtonElement | HTMLSelectElement | HTMLTextAreaElement>(
      ".dashboard-control-bar input, .dashboard-control-bar button, .dashboard-control-bar select, .dashboard-control-bar textarea")) {
      control.disabled = true;
      control.title = tooltip;
      control.dataset.dashboardAvailabilityTooltip = "";
      control.dataset.dashboardControlTooltip = "";
      control.dataset.tooltip = tooltip;
    }
    for (const host of root.querySelectorAll<HTMLElement>(".dashboard-control-bar .dashboard-select")) {
      host.dataset.dashboardAvailabilityTooltip = "";
      host.dataset.dashboardControlTooltip = "";
      host.dataset.tooltip = tooltip;
    }
  }
  installResponsiveControlBars();
}

/** Applies page-owned loading, empty, or error presentation while retaining panel headings. */
export function renderDashboardPageAvailability(
  view: DashboardView,
  messages: string[],
  tone: "loading" | "empty" | "error" = "empty",
): void {
  renderDashboardAvailability(
    view,
    dashboardViewDefinitions[view]?.availabilityPanels ?? [],
    messages,
    tone,
    true);
}

/** Applies loading, empty, or error presentation without disturbing sibling panels. */
export function renderDashboardPanelAvailability(
  view: DashboardView,
  selectors: string[],
  messages: string[],
  tone: "loading" | "empty" | "error" = "empty",
  retainContent = false,
): void {
  renderDashboardAvailability(view, selectors, messages, tone, false, retainContent);
  if (tone !== "empty") {
    renderUnavailableDashboardControls(
      view,
      tone === "loading" ? "Disabled during loading" : "Disabled while data is unavailable",
      selectors);
  }
}

/** Clears compact state messages from selected panels without disturbing sibling panels. */
export function clearDashboardPanelAvailability(
  view: DashboardView,
  selectors: string[]): void {
  const section = document.getElementById(`view-${view}`);
  if (!section) return;
  for (const selector of selectors) {
    const panel = section.querySelector<HTMLElement>(selector);
    if (!panel) continue;
    panel.classList.remove("dashboard-panel-availability-active", "dashboard-panel-refreshing");
    panel.removeAttribute("aria-busy");
    restoreDashboardRefreshingContent(panel);
    clearDashboardAvailabilityControlTooltips(panel);
    restoreDashboardAvailableSearchControls(panel);
    for (const message of panel.querySelectorAll(":scope > .dashboard-panel-availability-message")) {
      message.remove();
    }
  }
}

/** Applies busy state for loading or an explicit message for stable unavailable states. */
function renderDashboardAvailability(
  view: DashboardView,
  selectors: string[],
  messages: string[],
  tone: "loading" | "empty" | "error",
  pageWide: boolean,
  retainContent = false,
): void {
  const section = document.getElementById(`view-${view}`);
  if (!section) return;
  if (pageWide) clearDashboardPageAvailability(view);
  else clearDashboardPanelAvailability(view, selectors);
  if (pageWide) {
    section.classList.add("dashboard-view-availability");
    section.dataset.dashboardAvailability = tone;
  }
  selectors.forEach((selector, index) => {
    const panel = section.querySelector<HTMLElement>(selector);
    if (!panel) return;
    panel.classList.add("dashboard-panel-availability-active");
    panel.setAttribute("aria-busy", String(tone === "loading"));
    if (retainContent) {
      panel.classList.add("dashboard-panel-refreshing");
      for (const child of panel.children) {
        if (!(child instanceof HTMLElement) || child.matches(".panel-head") || child.inert) continue;
        child.inert = true;
        child.dataset.dashboardRefreshInert = "";
      }
    }
    if (tone === "loading") return;
    const body = el("div", `dashboard-panel-availability-message ${tone}`);
    if (tone === "error") body.setAttribute("role", "alert");
    body.append(el("p", "empty", messages[index] ?? messages[0] ?? dashboardLoadFallbackMessage));
    panel.append(body);
  });
}

/** Restores interactions after retained panel content becomes available. */
function restoreDashboardRefreshingContent(panel: HTMLElement): void {
  for (const child of panel.querySelectorAll<HTMLElement>(":scope > [data-dashboard-refresh-inert]")) {
    child.inert = false;
    delete child.dataset.dashboardRefreshInert;
  }
}

/** Clears tooltip metadata owned by a prior loading or unavailable state. */
function clearDashboardAvailabilityControlTooltips(root: ParentNode): void {
  for (const control of root.querySelectorAll<HTMLElement>(
    "[data-dashboard-availability-tooltip]")) {
    if (control.title === control.dataset.tooltip) {
      control.removeAttribute("title");
    }
    delete control.dataset.dashboardAvailabilityTooltip;
    delete control.dataset.dashboardControlTooltip;
    delete control.dataset.tooltip;
  }
}

/** Restores persistent search inputs after an intermediate page state clears. */
function restoreDashboardAvailableSearchControls(root: ParentNode): void {
  for (const search of root.querySelectorAll<HTMLInputElement>(".dashboard-control-bar .dashboard-search")) {
    search.disabled = false;
    search.readOnly = false;
    search.removeAttribute("title");
    delete search.dataset.dashboardAvailabilityTooltip;
    delete search.dataset.dashboardControlTooltip;
    delete search.dataset.tooltip;
  }
}

/** Restores normal panel content after a compact page-state presentation. */
export function clearDashboardPageAvailability(view: DashboardView): void {
  const section = document.getElementById(`view-${view}`);
  if (!section) return;
  section.classList.remove("dashboard-view-availability");
  delete section.dataset.dashboardAvailability;
  clearDashboardAvailabilityControlTooltips(section);
  restoreDashboardAvailableSearchControls(section);
  for (const panel of section.querySelectorAll<HTMLElement>(".dashboard-panel-availability-active")) {
    panel.classList.remove("dashboard-panel-availability-active", "dashboard-panel-refreshing");
    panel.removeAttribute("aria-busy");
    restoreDashboardRefreshingContent(panel);
  }
  for (const message of section.querySelectorAll(".dashboard-panel-availability-message")) {
    message.remove();
  }
}
/** Returns latest timestamp for the active View Shared view. */
export function latestTimestamp(values) {
  const timestamps = values
    .map(value => value ? new Date(value).getTime() : NaN)
    .filter(value => Number.isFinite(value));
  return timestamps.length ? new Date(Math.max(...timestamps)).toISOString() : null;
}
/** Returns a static, linked, or selectable dashboard summary pill. */
export function dashboardSummaryPill(
  iconName,
  label,
  value,
  tone,
  description = null,
  href = null,
  onClick = null,
  pressed = false) {
  const badge = el(
    onClick ? "button" : href ? "a" : "span",
    `dashboard-summary-pill ${toneClass(tone)}${onClick ? " dashboard-summary-filter" : ""}`);
  if (href && !onClick) (badge as HTMLAnchorElement).href = href;
  if (onClick) {
    (badge as HTMLButtonElement).type = "button";
    badge.setAttribute("aria-pressed", String(pressed));
    badge.addEventListener("click", onClick);
    if (description) {
      badge.dataset.dashboardButtonTooltip = "";
      badge.dataset.tooltip = description;
      badge.dataset.tooltipPlacement = "below";
    }
  }
  badge.setAttribute("aria-label", `${value} ${label}${description ? `, ${description}` : ""}`);
  if (iconName) badge.append(iconBadge(iconName, "dashboard-summary-pill-icon"));
  badge.append(
    el("strong", "dashboard-summary-pill-value", String(value ?? "-")),
    el("span", "dashboard-summary-pill-label", label),
  );
  return badge;
}

/** Returns a summary pill with one regular, non-dim text label. */
export function dashboardSummaryTextPill(
  iconName,
  text,
  tone,
  description = null,
  href = null,
  onClick = null) {
  const badge = el(
    onClick ? "button" : href ? "a" : "span",
    `dashboard-summary-pill ${toneClass(tone)}${onClick || href ? " dashboard-summary-filter" : ""}`);
  if (href) (badge as HTMLAnchorElement).href = href;
  if (onClick) {
    (badge as HTMLButtonElement).type = "button";
    badge.addEventListener("click", onClick);
  }
  if ((onClick || href) && description) {
    badge.dataset.dashboardButtonTooltip = "";
    badge.dataset.tooltip = description;
    badge.dataset.tooltipPlacement = "below";
  }
  badge.setAttribute("aria-label", `${text}${description ? `, ${description}` : ""}`);
  if (iconName) badge.append(iconBadge(iconName, "dashboard-summary-pill-icon"));
  badge.append(el("span", "dashboard-summary-pill-text", text));
  return badge;
}

/** Creates shared Progress navigation or an in-page action for active iterations. */
export function dashboardIterationInProgressAction(onClick: (() => void) | null = null): HTMLElement {
  const tooltip = "An iteration is currently running";
  return dashboardSummaryTextPill(
    "iteration", "iteration in progress", "info", tooltip, onClick ? null : routeHash("progress"), onClick);
}

/** Creates Review navigation only when the iteration is idle and reviewable content exists. */
export function dashboardReviewChangesAction(): HTMLElement | null {
  const status = state.statusResource?.data;
  if (status?.content.review !== true || transformIterationRunning(status)) return null;
  const description = "Review changes from last iteration";
  return dashboardSummaryTextPill(
    "check-circle", "review changes", "success", description, routeHash("review"));
}

/** Updates one shared summary pill without exposing its internal markup to callers. */
export function updateDashboardSummaryPill(
  pill: HTMLElement | null,
  label: string,
  value: unknown): void {
  if (!pill) return;
  const valueNode = pill.querySelector(".dashboard-summary-pill-value");
  const labelNode = pill.querySelector(".dashboard-summary-pill-label");
  const displayedValue = String(value ?? "-");
  if (valueNode) valueNode.textContent = displayedValue;
  if (labelNode) labelNode.textContent = label;
  pill.setAttribute("aria-label", `${displayedValue} ${label}`);
}

/** Synchronizes one disclosure identity with page-owned expansion state. */
export function setDashboardDisclosureExpanded(
  expandedKeys: Set<string>,
  key: string,
  expanded: boolean): void {
  if (expanded) expandedKeys.add(key);
  else expandedKeys.delete(key);
}

/** Synchronizes one collapse-all control with a shared expanded-row count. */
export function syncDashboardCollapseButton(
  button: HTMLButtonElement | null,
  count: number,
  singular: string,
  plural = `${singular}s`,
  emptyLabel = `Collapse expanded ${plural}`): void {
  if (!button) return;
  button.disabled = count === 0;
  const label = count
    ? `Collapse ${count} expanded ${count === 1 ? singular : plural}`
    : emptyLabel;
  button.title = label;
  button.setAttribute("aria-label", label);
}

/** Configures one shared icon-only back control for contextual subpages. */
export function configureDashboardContextualBackButton(
  button: HTMLButtonElement,
  label: string): void {
  button.classList.add("dashboard-contextual-back");
  button.title = label;
  button.setAttribute("aria-label", label);
  button.replaceChildren(icon("chevron-left"));
}

/** Creates one shared icon-only back control for a contextual subpage. */
export function dashboardContextualBackButton(
  label: string,
  onClick: () => void): HTMLButtonElement {
  const button = el(
    "button",
    "dashboard-button dashboard-icon-button dashboard-contextual-back") as HTMLButtonElement;
  button.type = "button";
  configureDashboardContextualBackButton(button, label);
  button.addEventListener("click", onClick);
  return button;
}
/** Returns count label for the active View Shared view. */
export function countLabel(count, singular, plural = `${singular}s`) {
  return `${count} ${count === 1 ? singular : plural}`;
}
/** Returns showing count label for the active View Shared view. */
export function showingCountLabel(visible, total, singular, plural = `${singular}s`) {
  return `Showing ${visible} of ${total} ${total === 1 ? singular : plural}`;
}
/** Shows paging and page-size controls only when the current result set needs them. */
export function syncPagingControlVisibility(
  container: HTMLElement | null,
  pageCount,
  itemCount = null,
  pageSizeOptions = []): void {
  if (!container) return;
  const pagingHidden = Number(pageCount) <= 1;
  for (const control of container.querySelectorAll<HTMLElement>("[data-dashboard-paging-control]")) {
    control.hidden = pagingHidden;
  }
  const sizes = pageSizeOptions
    .map(Number)
    .filter(size => Number.isFinite(size) && size > 0);
  const minimumPageSize = sizes.length ? Math.min(...sizes) : null;
  const pageSizeHidden = itemCount != null
    && minimumPageSize != null
    && Number(itemCount) <= minimumPageSize;
  for (const control of container.querySelectorAll<HTMLElement>("[data-dashboard-page-size-control]")) {
    control.hidden = pageSizeHidden;
  }
}
/** Returns compact filter dropdown config for the active View Shared view. */
export function compactFilterDropdownConfig(maxButtonWidth) {
  return {
    fitButtonToContent: true,
    fitMenuToContent: true,
    maxButtonWidth,
  };
}
/** Renders select dropdown in the active dashboard view. */
export function renderSelectDropdown(
  id: string,
  name: string,
  options: string[][],
  selectedValue: string,
  config: SelectDropdownConfig = {}) {
  const host = document.getElementById(id);
  if (!host) return;
  const wasOpen = isSelectDropdownOpen(id);
  const selected = options.find(([value]) => value === selectedValue) ?? options[0];
  const label = config.buttonLabel?.(selected) ?? selected?.[1] ?? eventFilterLabel(selectedValue);
  const accessibleLabel = host.getAttribute("aria-label") ?? `Filter events by ${name}`;
  const listId = `${id}-menu`;
  const button = el("button", "dashboard-select-button");
  button.type = "button";
  button.dataset.dashboardSelectToggle = id;
  button.setAttribute("aria-haspopup", "listbox");
  button.setAttribute("aria-expanded", "false");
  button.setAttribute("aria-controls", listId);
  button.setAttribute("aria-label", `${accessibleLabel}: ${label}`);
  button.append(el("span", "dashboard-select-label", label), icon("chevron-down", "dashboard-select-chevron"));
  button.disabled = Boolean(config.disabled);
  const disabledTooltip = String(config.disabledTooltip ?? "").trim();
  if (button.disabled && disabledTooltip) {
    button.title = disabledTooltip;
    host.dataset.dashboardControlTooltip = "";
    host.dataset.tooltip = disabledTooltip;
  }
  else {
    delete host.dataset.dashboardControlTooltip;
    delete host.dataset.tooltip;
  }
  const menu = el("div", "dashboard-select-menu dashboard-select-menu-panel");
  menu.id = listId;
  menu.hidden = true;
  if (config.fitMenuToContent) menu.dataset.dashboardDropdownFit = "content";
  menu.setAttribute("role", "listbox");
  menu.setAttribute("aria-label", accessibleLabel);
  menu.addEventListener("wheel", handleSelectDropdownMenuWheel, { passive: false });
  menu.addEventListener("scroll", handleSelectDropdownMenuScroll, { passive: true });
  menu.append(...options.map(([value, optionLabel]) => {
    const option = el("button", "dashboard-select-option");
    option.type = "button";
    option.dataset.dashboardFilterName = name;
    option.dataset.dashboardFilterValue = value;
    option.dataset.dashboardOverflowTooltip = "";
    option.dataset.tooltip = optionLabel;
    option.setAttribute("role", "option");
    option.setAttribute("aria-selected", String(value === selectedValue));
    option.append(dashboardSelectionCheck(value === selectedValue), el("span", "dashboard-select-option-label", optionLabel));
    option.addEventListener("mouseenter", () => showOverflowTooltip(option));
    option.addEventListener("focus", () => showOverflowTooltip(option, undefined, "focus"));
    option.addEventListener("mouseleave", hideDashboardTooltip);
    option.addEventListener("blur", hideDashboardTooltip);
    return option;
  }));
  host.replaceChildren(button, menu);
  applySelectDropdownPreferredWidth(host, menu, config);
  reopenSelectDropdownIfNeeded(id, wasOpen);
}
/** Renders checkable options or one-shot actions using the shared dashboard dropdown shell. */
export function renderToggleDropdown(
  id: string,
  options: ToggleDropdownOption[],
  config: ToggleDropdownConfig = {}) {
  const host = document.getElementById(id);
  if (!host) return;
  const wasOpen = isSelectDropdownOpen(id);
  const listId = `${id}-menu`;
  const label = host.getAttribute("aria-label") ?? "Options";
  const useSummaryPill = config.buttonVariant === "summary-pill";
  const button = el("button", useSummaryPill
    ? "dashboard-summary-pill neutral dashboard-summary-filter"
    : "dashboard-select-button dashboard-icon-button");
  if (config.buttonClass) button.classList.add(...String(config.buttonClass).split(/\s+/).filter(Boolean));
  button.type = "button";
  button.dataset.dashboardSelectToggle = id;
  button.dataset.tooltip = config.buttonTooltip ?? label;
  button.dataset.dashboardButtonTooltip = "";
  button.dataset.tooltipPlacement = "below";
  button.setAttribute("aria-haspopup", "menu");
  button.setAttribute("aria-expanded", "false");
  button.setAttribute("aria-controls", listId);
  button.setAttribute("aria-label", label);
  if (useSummaryPill) {
    button.append(iconBadge(config.iconName ?? "sliders", "dashboard-summary-pill-icon"));
  }
  else button.append(icon(config.iconName ?? "sliders"));
  const actionItems = Boolean(config.actionItems);
  const menu = el("div", "dashboard-select-menu dashboard-select-menu-panel");
  menu.id = listId;
  menu.hidden = true;
  menu.dataset.dashboardDropdownFit = "content";
  menu.setAttribute("role", "menu");
  menu.setAttribute("aria-label", label);
  menu.append(...options.map(([value, optionLabel, checked, onChange, disabledReason, tooltip]) => {
    const option = el("button", "dashboard-select-option");
    option.type = "button";
    option.dataset.dashboardToggleOption = value;
    option.dataset.dashboardOverflowTooltip = "";
    option.dataset.tooltip = disabledReason || tooltip || optionLabel;
    option.setAttribute("role", actionItems ? "menuitem" : "menuitemcheckbox");
    if (!actionItems) option.setAttribute("aria-checked", String(checked));
    if (actionItems) {
      option.classList.add("dashboard-action-option");
      option.classList.toggle("unavailable", Boolean(disabledReason));
      option.setAttribute("aria-disabled", String(Boolean(disabledReason)));
      option.append(el("span", "dashboard-select-option-label", optionLabel));
    }
    else {
      option.disabled = Boolean(disabledReason);
      option.append(
        dashboardSelectionCheck(checked),
        el("span", "dashboard-select-option-label", optionLabel));
    }
    option.addEventListener("click", event => {
      event.preventDefault();
      event.stopPropagation();
      if (actionItems) closeSelectDropdowns();
      onChange(!checked);
    });
    const description = disabledReason || tooltip;
    if (description) {
      configureDashboardActionTooltip(option, description, "above");
    }
    else {
      option.addEventListener("mouseenter", () => showOverflowTooltip(option));
      option.addEventListener("focus", () => showOverflowTooltip(option, undefined, "focus"));
    }
    if (actionItems) option.setAttribute("aria-label", optionLabel);
    option.addEventListener("mouseleave", hideDashboardTooltip);
    option.addEventListener("blur", hideDashboardTooltip);
    return option;
  }));
  host.replaceChildren(button, menu);
  applySelectDropdownPreferredWidth(host, menu, {
    fitButtonToContent: !useSummaryPill,
    minButtonWidth: 34,
    maxButtonWidth: 34,
  });
  reopenSelectDropdownIfNeeded(id, wasOpen);
}
/** Applies select dropdown preferred width to active page state. */
export function applySelectDropdownPreferredWidth(
  host: HTMLElement,
  menu: HTMLElement,
  config: SelectDropdownWidthConfig) {
  if (!config.fitButtonToContent) {
    host.removeAttribute("data-dashboard-dropdown-width");
    host.style.removeProperty("--dashboard-select-width");
    return;
  }
  const width = measureRenderedSelectDropdownWidth(menu, config);
  const minWidth = Number(config.minButtonWidth) || 96;
  const maxWidth = Math.min(Number(config.maxButtonWidth) || 220, Math.max(1, window.innerWidth - 32));
  host.dataset.dashboardDropdownWidth = "content";
  host.style.setProperty("--dashboard-select-width", `${Math.max(minWidth, Math.min(maxWidth, width))}px`);
}
/** Measures rendered select dropdown width for dashboard layout. */
export function measureRenderedSelectDropdownWidth(
  menu: HTMLElement,
  config: SelectDropdownWidthConfig): number {
  const hidden = menu.hidden;
  const previousVisibility = menu.style.visibility;
  const previousWidth = menu.style.width;
  const previousMinWidth = menu.style.minWidth;
  const previousMaxWidth = menu.style.maxWidth;
  menu.hidden = false;
  menu.style.visibility = "hidden";
  menu.style.width = "max-content";
  menu.style.minWidth = "0px";
  menu.style.maxWidth = "none";
  const measured = menu.classList.contains("dashboard-context-menu")
    ? menu.getBoundingClientRect().width
    : measureSelectDropdownWidth(menu, false);
  menu.hidden = hidden;
  menu.style.visibility = previousVisibility;
  menu.style.width = previousWidth;
  menu.style.minWidth = previousMinWidth;
  menu.style.maxWidth = previousMaxWidth;
  return Math.ceil(measured + (Number(config.extraMenuWidth) || 0));
}
/** Builds the shared dashboard-row disclosure chevron. */
export function dashboardRowChevron(expanded) {
  const node = el("span", "dashboard-row-toggle");
  node.setAttribute("aria-hidden", "true");
  node.append(icon("chevron-right"));
  if (expanded) node.classList.add("expanded");
  return node;
}
/** Builds one reusable collapsible panel for dashboard overlay content. */
export function dashboardOverlayPanel(
  label: string,
  body: HTMLElement,
  badge?: HTMLElement,
  className = "",
  open = true): HTMLDetailsElement {
  const panel = el(
    "details",
    `panel-subsection dashboard-overlay-panel ${className}`.trim()) as HTMLDetailsElement;
  panel.open = open;
  const summary = el(
    "summary",
    "panel-subsection-head dashboard-overlay-panel-summary");
  summary.append(
    dashboardRowChevron(false),
    el("p", "panel-subsection-description", label));
  if (badge) summary.append(badge);
  panel.append(summary, body);
  return panel;
}
/** Builds one reusable fixed field for dashboard overlay content. */
export function dashboardOverlayField(
  label: string,
  body: HTMLElement): HTMLElement {
  const field = el("section", "dashboard-overlay-field");
  if (label) field.append(el("h3", "dashboard-overlay-field-label", label));
  field.append(body);
  return field;
}
/** Rectangle allotted to one tile by the gap-filling packing layout. */
interface DashboardPackedRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** One tile's natural dimensions measured before packed placement. */
interface DashboardPackedTile {
  element: HTMLElement;
  index: number;
  width: number;
  height: number;
}

/** Whether the shared resize/mutation listeners for packed tile containers are installed. */
let dashboardPackedTilesBound = false;

/** Enables natural-size, gap-filling placement for one reusable tile container. */
export function installDashboardPackedTiles(container: HTMLElement): void {
  container.classList.add("dashboard-packed-tiles");
  bindDashboardPackedTiles();
  scheduleDashboardPackedTiles(container);
}

/** Installs shared repacking triggers once for every dashboard tile container. */
function bindDashboardPackedTiles(): void {
  if (dashboardPackedTilesBound) return;
  dashboardPackedTilesBound = true;
  window.addEventListener("resize", repackConnectedDashboardTiles);
  document.addEventListener("toggle", event => {
    const details = event.target;
    if (!(details instanceof HTMLDetailsElement) || !details.open) return;
    for (const container of details.querySelectorAll<HTMLElement>(
      ".dashboard-packed-tiles")) {
      scheduleDashboardPackedTiles(container);
    }
  }, true);
  void document.fonts?.ready.then(repackConnectedDashboardTiles);
}

/** Repacks every currently connected reusable tile container. */
function repackConnectedDashboardTiles(): void {
  for (const container of document.querySelectorAll<HTMLElement>(
    ".dashboard-packed-tiles")) {
    scheduleDashboardPackedTiles(container);
  }
}

/** Defers packing until layout and disclosure visibility are settled. */
function scheduleDashboardPackedTiles(container: HTMLElement): void {
  if (container.dataset.dashboardPackedPending === "true") return;
  container.dataset.dashboardPackedPending = "true";
  window.requestAnimationFrame(() => window.requestAnimationFrame(() => {
    delete container.dataset.dashboardPackedPending;
    packDashboardTiles(container);
  }));
}

/** Packs measured natural-size tiles into the earliest available top-left gaps. */
function packDashboardTiles(container: HTMLElement): void {
  if (!container.isConnected || container.getClientRects().length === 0) return;
  const elements = [...container.children]
    .filter((child): child is HTMLElement => child instanceof HTMLElement);
  container.classList.remove("dashboard-packed-tiles-ready");
  container.style.removeProperty("height");
  for (const element of elements) {
    element.style.removeProperty("left");
    element.style.removeProperty("top");
    element.style.removeProperty("width");
  }
  if (elements.length < 2) return;
  const containerStyle = window.getComputedStyle(container);
  const paddingLeft = Number.parseFloat(containerStyle.paddingLeft) || 0;
  const paddingRight = Number.parseFloat(containerStyle.paddingRight) || 0;
  const paddingTop = Number.parseFloat(containerStyle.paddingTop) || 0;
  const paddingBottom = Number.parseFloat(containerStyle.paddingBottom) || 0;
  const contentWidth = container.clientWidth - paddingLeft - paddingRight;
  if (contentWidth <= 0) return;
  const tiles: DashboardPackedTile[] = elements.map((element, index) => {
    const bounds = element.getBoundingClientRect();
    return {
      element,
      index,
      width: Math.min(bounds.width, contentWidth),
      height: bounds.height,
    };
  });
  if (tiles.some(tile => tile.width <= 0 || tile.height <= 0)) return;
  const gap = Number.parseFloat(containerStyle.columnGap)
    || Number.parseFloat(containerStyle.gap)
    || 8;
  const binWidth = contentWidth + gap;
  const binHeight = tiles.reduce(
    (height, tile) => height + tile.height + gap,
    gap);
  let freeRects: DashboardPackedRect[] = [{
    x: 0,
    y: 0,
    width: binWidth,
    height: binHeight,
  }];
  const placements = new Map<HTMLElement, DashboardPackedRect>();
  const ordered = [...tiles].sort((left, right) =>
    (right.width * right.height) - (left.width * left.height)
    || right.height - left.height
    || left.index - right.index);
  for (const tile of ordered) {
    const packedWidth = tile.width + gap;
    const packedHeight = tile.height + gap;
    const destination = [...freeRects]
      .filter(rect =>
        packedWidth <= rect.width + .5
        && packedHeight <= rect.height + .5)
      .sort((left, right) =>
        left.y - right.y
        || left.x - right.x
        || (left.width * left.height) - (right.width * right.height))[0];
    if (!destination) return;
    const occupied = {
      x: destination.x,
      y: destination.y,
      width: packedWidth,
      height: packedHeight,
    };
    placements.set(tile.element, {
      x: occupied.x,
      y: occupied.y,
      width: tile.width,
      height: tile.height,
    });
    freeRects = splitDashboardPackedRects(freeRects, occupied);
  }
  let contentHeight = 0;
  for (const tile of tiles) {
    const placement = placements.get(tile.element);
    if (!placement) return;
    tile.element.style.width = `${placement.width}px`;
    tile.element.style.left = `${paddingLeft + placement.x}px`;
    tile.element.style.top = `${paddingTop + placement.y}px`;
    contentHeight = Math.max(
      contentHeight,
      placement.y + placement.height);
  }
  container.style.height =
    `${Math.ceil(paddingTop + contentHeight + paddingBottom)}px`;
  container.classList.add("dashboard-packed-tiles-ready");
}

/** Splits free packing rectangles around one newly occupied rectangle. */
function splitDashboardPackedRects(
  freeRects: DashboardPackedRect[],
  occupied: DashboardPackedRect): DashboardPackedRect[] {
  const next: DashboardPackedRect[] = [];
  for (const free of freeRects) {
    if (!dashboardPackedRectsIntersect(free, occupied)) {
      next.push(free);
      continue;
    }
    const freeRight = free.x + free.width;
    const freeBottom = free.y + free.height;
    const occupiedRight = occupied.x + occupied.width;
    const occupiedBottom = occupied.y + occupied.height;
    if (occupied.x > free.x) {
      next.push({
        x: free.x,
        y: free.y,
        width: occupied.x - free.x,
        height: free.height,
      });
    }
    if (occupiedRight < freeRight) {
      next.push({
        x: occupiedRight,
        y: free.y,
        width: freeRight - occupiedRight,
        height: free.height,
      });
    }
    if (occupied.y > free.y) {
      next.push({
        x: free.x,
        y: free.y,
        width: free.width,
        height: occupied.y - free.y,
      });
    }
    if (occupiedBottom < freeBottom) {
      next.push({
        x: free.x,
        y: occupiedBottom,
        width: free.width,
        height: freeBottom - occupiedBottom,
      });
    }
  }
  return next.filter((rect, index) =>
    rect.width > .5
    && rect.height > .5
    && !next.some((candidate, candidateIndex) =>
      candidateIndex !== index
      && dashboardPackedRectContains(candidate, rect)));
}

/** Reports whether two packing rectangles overlap. */
function dashboardPackedRectsIntersect(
  left: DashboardPackedRect,
  right: DashboardPackedRect): boolean {
  return left.x < right.x + right.width
    && left.x + left.width > right.x
    && left.y < right.y + right.height
    && left.y + left.height > right.y;
}

/** Reports whether one packing rectangle fully contains another. */
function dashboardPackedRectContains(
  outer: DashboardPackedRect,
  inner: DashboardPackedRect): boolean {
  return outer.x <= inner.x
    && outer.y <= inner.y
    && outer.x + outer.width >= inner.x + inner.width
    && outer.y + outer.height >= inner.y + inner.height;
}
/** Converts a title label into sentence-case display text. */
export function lowerInitialLabel(value) {
  const textValue = String(value ?? "");
  return textValue ? textValue[0].toLowerCase() + textValue.slice(1) : null;
}
/** Returns open select dropdown for the active View Shared view. */
export function openSelectDropdown(id, focusMode = null) {
  const host = document.getElementById(id);
  if (!host) return;
  closeSelectDropdowns(id);
  const menu = host.querySelector<HTMLElement>(".dashboard-select-menu");
  const button = host.querySelector<HTMLElement>("[data-dashboard-select-toggle]");
  if (!menu || !button) return;
  host.classList.add("open");
  menu.hidden = false;
  if (menu.popover && !menu.matches(":popover-open")) menu.showPopover();
  for (const label of menu.querySelectorAll<HTMLElement>(".dashboard-context-scroll-label")) {
    label.scrollLeft = 0;
  }
  button.setAttribute("aria-expanded", "true");
  positionSelectDropdown(host, menu);
  requestAnimationFrame(() => {
    if (focusMode && menu.isConnected && !menu.hidden) {
      focusSelectDropdownOption(menu, focusMode);
    }
  });
}
/** Returns true when a dropdown is currently expanded. */
export function isSelectDropdownOpen(id) {
  const host = document.getElementById(id);
  const menu = host?.querySelector<HTMLElement>(".dashboard-select-menu");
  return Boolean(host?.classList.contains("open") && menu && !menu.hidden);
}
/** Reopens a dropdown that was replaced during dashboard refresh. */
export function reopenSelectDropdownIfNeeded(id, wasOpen, focusMode = null) {
  if (!wasOpen) return;
  const host = document.getElementById(id);
  const button = host?.querySelector<HTMLButtonElement>("[data-dashboard-select-toggle]");
  if (!host || button?.disabled) return;
  openSelectDropdown(id, focusMode);
}
/** Returns position open select dropdowns for the active View Shared view. */
export function positionOpenSelectDropdowns() {
  for (const menu of document.querySelectorAll<HTMLElement>(".dashboard-select-menu-panel:not([hidden])")) {
    const host = menu.closest<HTMLElement>(".dashboard-select");
    if (host) positionSelectDropdown(host, menu);
  }
}
/** Returns position select dropdown for the active View Shared view. */
export function positionSelectDropdown(host: HTMLElement, menu: HTMLElement) {
  if (!menu.classList.contains("dashboard-select-menu-panel") || menu.hidden) return;
  const scrollTop = menu.scrollTop;
  const scrollLeft = menu.scrollLeft;
  const labels = [...menu.querySelectorAll<HTMLElement>(".dashboard-context-scroll-label")]
    .map(label => ({ label, left: label.scrollLeft }));
  const hostRect = host.getBoundingClientRect();
  const bounds = selectDropdownBounds(host);
  const compactWidth = compactSelectDropdownWidth(host, menu);
  const measuredWidth = measureRenderedSelectDropdownWidth(menu, {});
  const contentWidth = Math.max(compactWidth, measuredWidth);
  const layout = menu.dataset.dashboardDropdownFit === "content"
      ? selectContentDropdownLayout(hostRect, bounds, contentWidth)
      : selectDropdownLayout(hostRect, bounds, measuredWidth);
  const verticalLayout = selectDropdownVerticalLayout(hostRect, menu);
  const viewportLeft = hostRect.left + cssPixel(layout.left);
  menu.style.position = "fixed";
  menu.style.right = "auto";
  menu.style.left = `${Math.round(viewportLeft)}px`;
  menu.style.top = verticalLayout.top;
  menu.style.bottom = "auto";
  menu.style.width = layout.width;
  menu.style.minWidth = layout.minWidth;
  menu.style.maxWidth = layout.maxWidth;
  menu.style.maxHeight = verticalLayout.maxHeight;
  menu.scrollTop = scrollTop;
  menu.scrollLeft = scrollLeft;
  for (const { label, left } of labels) {
    label.scrollLeft = left;
    updateContextLabelOverflow(label);
  }
}
/** Computes a dropdown layout that fits the option content rather than the trigger width. */
export function selectContentDropdownLayout(hostRect, bounds, measuredMenuWidth) {
  const availableWidth = Math.max(1, bounds.right - bounds.left);
  const width = Math.min(Math.max(1, measuredMenuWidth), availableWidth);
  const viewportLeft = Math.min(Math.max(hostRect.left, bounds.left), bounds.right - width);
  return {
    left: `${Math.round(viewportLeft - hostRect.left)}px`,
    width: `${Math.ceil(width)}px`,
    minWidth: "0px",
    maxWidth: `${Math.ceil(availableWidth)}px`,
  };
}
/** Returns compact select dropdown width for the active View Shared view. */
export function compactSelectDropdownWidth(host: HTMLElement, menu: HTMLElement | null = null) {
  const configuredWidth = menu
    ? getComputedStyle(menu).getPropertyValue("--dashboard-select-width")
    : "";
  const hostConfiguredWidth = getComputedStyle(host).getPropertyValue("--dashboard-select-width");
  const parsedWidth = cssPixel(configuredWidth) || cssPixel(hostConfiguredWidth);
  return parsedWidth > 0 ? parsedWidth : Math.max(1, host.getBoundingClientRect().width);
}
/** Selects dropdown vertical layout and synchronizes active page state. */
export function selectDropdownVerticalLayout(hostRect, menu: HTMLElement) {
  const viewportInset = 16;
  const gap = 6;
  const cssLimit = Math.min(320, window.innerHeight * 0.52);
  const measuredHeight = measureRenderedSelectDropdownHeight(menu);
  const availableBelow = Math.max(1, window.innerHeight - hostRect.bottom - viewportInset - gap);
  const availableAbove = Math.max(1, hostRect.top - viewportInset - gap);
  const desiredHeight = Math.min(cssLimit, measuredHeight);
  const placeAbove = availableBelow < desiredHeight && availableAbove > availableBelow;
  const availableHeight = placeAbove ? availableAbove : availableBelow;
  const maxHeight = Math.max(1, Math.floor(Math.min(cssLimit, measuredHeight, availableHeight)));
  const top = placeAbove
    ? Math.max(viewportInset, hostRect.top - gap - maxHeight)
    : Math.min(hostRect.bottom + gap, window.innerHeight - viewportInset - maxHeight);
  return {
    top: `${Math.round(top)}px`,
    maxHeight: `${maxHeight}px`,
  };
}
/** Measures rendered select dropdown height for dashboard layout. */
export function measureRenderedSelectDropdownHeight(menu: HTMLElement) {
  const measured = Math.ceil(Math.max(
    menu.scrollHeight,
    menu.getBoundingClientRect().height,
    1));
  return Math.max(1, measured);
}
/** Selects dropdown bounds and synchronizes active page state. */
export function selectDropdownBounds(host: HTMLElement) {
  const viewportInset = 16;
  const panel = host.closest<HTMLElement>(".event-stream-panel, .evidence-ledger-panel, .diff-view, .panel");
  const panelRect = panel?.getBoundingClientRect();
  const left = Math.max(viewportInset, panelRect?.left ?? viewportInset);
  const right = Math.min(window.innerWidth - viewportInset, panelRect?.right ?? window.innerWidth - viewportInset);
  return right > left ? { left, right } : { left: viewportInset, right: window.innerWidth - viewportInset };
}
/** Measures select dropdown width for dashboard layout. */
export function measureSelectDropdownWidth(menu: HTMLElement, includeCurrentWidth = true) {
  const menuStyle = getComputedStyle(menu);
  const menuPadding = cssPixel(menuStyle.paddingLeft) + cssPixel(menuStyle.paddingRight);
  const menuBorder = cssPixel(menuStyle.borderLeftWidth) + cssPixel(menuStyle.borderRightWidth);
  const optionWidths = [...menu.querySelectorAll<HTMLElement>(".dashboard-select-option")].map(option => {
    const label = option.querySelector<HTMLElement>(".dashboard-select-option-label");
    const indicator = option.querySelector<HTMLElement>(".dashboard-select-check");
    const optionStyle = getComputedStyle(option);
    const indicatorWidth = indicator
      ? Math.max(18, indicator.scrollWidth, indicator.offsetWidth)
        + cssPixel(optionStyle.columnGap || optionStyle.gap)
      : 0;
    return indicatorWidth
      + Math.max(label?.scrollWidth ?? 0, measureElementTextWidth(label))
      + cssPixel(optionStyle.paddingLeft)
      + cssPixel(optionStyle.paddingRight);
  });
  const indicatorBuffer = menu.querySelector(".dashboard-select-check") ? 14 : 0;
  return Math.ceil(
    Math.max(includeCurrentWidth ? menu.offsetWidth : 0, ...optionWidths, 0)
    + menuPadding
    + menuBorder
    + indicatorBuffer);
}
/** Measures text even when an ancestor is temporarily hidden during initial rendering. */
function measureElementTextWidth(element: HTMLElement | null): number {
  if (!element) return 0;
  selectDropdownMeasureContext ??= document.createElement("canvas").getContext("2d");
  if (!selectDropdownMeasureContext) return 0;
  selectDropdownMeasureContext.font = getComputedStyle(element).font;
  return Math.ceil(selectDropdownMeasureContext.measureText(element.textContent ?? "").width);
}
/** Returns css pixel for the active View Shared view. */
export function cssPixel(value) {
  const parsed = Number.parseFloat(value);
  return Number.isFinite(parsed) ? parsed : 0;
}
/** Closes select dropdowns and clears its active state. */
export function closeSelectDropdowns(exceptId = null) {
  hideDashboardTooltip();
  for (const host of document.querySelectorAll(".dashboard-select")) {
    if (exceptId && host.id === exceptId) continue;
    const menu = host.querySelector<HTMLElement>(".dashboard-select-menu");
    if (!menu) continue;
    host.classList.remove("open");
    if (menu?.matches(":popover-open")) menu.hidePopover();
    menu?.setAttribute("hidden", "");
    host.querySelector("[data-dashboard-select-toggle]")?.setAttribute("aria-expanded", "false");
  }
}
/** Timestamp until which dropdown-owned scroll events must not close the menu. */
export let dashboardDropdownInternalScrollUntil = 0;
/** Keeps fast wheel and trackpad scrolling contained inside open dropdown menus. */
export function handleSelectDropdownMenuWheel(event: WheelEvent) {
  const menu = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
  if (!menu) return;
  if (menu.classList.contains("dashboard-context-menu")
    && (event.shiftKey || Math.abs(event.deltaX) > Math.abs(event.deltaY))) {
    event.preventDefault();
    event.stopPropagation();
    const label = event.target instanceof Element
      ? event.target.closest<HTMLElement>(".dashboard-context-scroll-label")
      : null;
    if (label) {
      const delta = event.deltaX || event.deltaY;
      label.scrollLeft += event.deltaMode === WheelEvent.DOM_DELTA_LINE
        ? delta * 16
        : event.deltaMode === WheelEvent.DOM_DELTA_PAGE
          ? delta * label.clientWidth
          : delta;
    }
    handleSelectDropdownMenuScroll();
    return;
  }
  const scrollHost = menu.closest<HTMLElement>(".dashboard-context-picker .dashboard-confirm-dialog-content") ?? menu;
  const deltaY = event.deltaMode === WheelEvent.DOM_DELTA_LINE
    ? event.deltaY * 16
    : event.deltaMode === WheelEvent.DOM_DELTA_PAGE
      ? event.deltaY * Math.max(1, scrollHost.clientHeight)
      : event.deltaY;
  if (deltaY !== 0) {
    event.preventDefault();
    event.stopPropagation();
    scrollHost.scrollTop += deltaY;
    handleSelectDropdownMenuScroll();
  }
}
/** Updates the dropdown scroll affordance without repositioning the menu while the user scrolls it. */
export function handleSelectDropdownMenuScroll(event?: Event) {
  dashboardDropdownInternalScrollUntil = performance.now() + 350;
  const label = event?.target;
  if (label instanceof HTMLElement && label.classList.contains("dashboard-context-scroll-label")) {
    updateContextLabelOverflow(label);
  }
}
/** Shows edge fades only where a context label has hidden text. */
function updateContextLabelOverflow(label: HTMLElement): void {
  label.classList.toggle("can-scroll-start", label.scrollLeft > 1);
  label.classList.toggle("can-scroll-end", label.scrollLeft + label.clientWidth < label.scrollWidth - 1);
}
/** Returns focus select dropdown option for the active View Shared view. */
export function focusSelectDropdownOption(menu, mode) {
  const options = [...menu.querySelectorAll(
    "[data-dashboard-filter-name], [data-dashboard-select-name], [data-dashboard-toggle-option]")];
  if (!options.length) return;
  const selected = options.find(option =>
    option.getAttribute("aria-selected") === "true"
    || option.getAttribute("aria-checked") === "true");
  const target = mode === "last" ? options.at(-1) : selected ?? options[0];
  if (!(target instanceof HTMLElement)) return;
  target.focus({ preventScroll: true });
  if (target.offsetTop < menu.scrollTop) {
    menu.scrollTop = target.offsetTop;
  }
  else if (target.offsetTop + target.offsetHeight > menu.scrollTop + menu.clientHeight) {
    menu.scrollTop = target.offsetTop + target.offsetHeight - menu.clientHeight;
  }
}
/** Returns whether a dashboard fact value represents missing data. */
export function isMissingDashboardFactValue(value) {
  const textValue = String(value ?? "").trim();
  return !textValue || textValue === "-" || textValue === "—" || textValue.toUpperCase() === "N/A";
}
/** Normalizes missing fact values to one muted N/A node. */
export function normalizeDashboardFactValue(value) {
  if (value instanceof Node) {
    if (value instanceof HTMLElement
      && value.classList.contains("muted")
      && isMissingDashboardFactValue(value.textContent)) {
      value.textContent = "N/A";
    }
    return value;
  }
  return isMissingDashboardFactValue(value)
    ? el("span", "muted", "N/A")
    : document.createTextNode(String(value));
}
/** Returns detail facts for the active View Shared view. */
export function detailFacts(items) {
  const list = el("dl", "dashboard-facts");
  for (const [label, value] of items) {
    const item = el("div", "dashboard-fact");
    const dd = el("dd");
    dd.append(normalizeDashboardFactValue(value));
    item.append(el("dt", "", label), dd);
    list.append(item);
  }
  return list;
}
/** Returns detail links for the active View Shared view. */
export function detailLinks(items) {
  const row = el("nav", "detail-links");
  row.setAttribute("aria-label", "Target related views");
  for (const item of items) {
    const link = Array.isArray(item)
      ? { icon: item[0], label: item[1], href: item[2] }
      : item;
    const node = link.onClick ? el("button") : el("a");
    if (link.onClick) {
      node.type = "button";
      node.addEventListener("click", event => {
        event.preventDefault();
        event.stopPropagation();
        link.onClick();
      });
    } else {
      (node as HTMLAnchorElement).href = link.href;
    }
    node.append(iconBadge(link.icon, `detail-link-icon detail-link-icon-${link.icon}`), el("span", "", link.label), icon("chevron-right"));
    row.append(node);
  }
  return row;
}
/** Returns status for the active View Shared view. */
export function status(value, tone = null) {
  return el("span", `status ${toneClass(tone ?? statusTone(value))}`, value ?? "unknown");
}
/** Updates hidden for the active dashboard view. */
export function setHidden(id, hidden) {
  const node = document.getElementById(id);
  if (node) node.hidden = hidden;
}
/** Returns empty for the active View Shared view. */
export function empty(message) {
  return el("p", "empty", message);
}
/** Returns div for the active View Shared view. */
export function div(children) {
  const node = el("div");
  node.append(...children.filter(Boolean));
  return node;
}
/** Returns the selected workspace. */
export function selectedWorkspace() {
  return state.workspaces.find(item => item.workspace?.workspaceId === state.selectedWorkspaceId) ?? null;
}
/** Returns the selected workspace directory. */
export function selectedWorkspaceDirectory() {
  return selectedWorkspace()?.workspace?.workspaceDirectory
    ?? null;
}
/** Returns the selected transform. */
export function selectedTransform() {
  return selectedWorkspace()?.transforms?.find(item => item.id === state.selectedTransformId) ?? null;
}
/** Returns the active page payload without retaining an aggregate snapshot. */
export function activePageData<T extends DashboardPageData = DashboardPageData>(): T | null {
  return state.activePage?.data as T | null ?? null;
}
/** Builds renderer input from the active page resource. */
export function activePageModel(): LooseRecord | null {
  return activePageData() as LooseRecord | null;
}
/** Provides inline overflow detection with a small rounding tolerance. */
export function isOverflowingInline(element) {
  return element.scrollWidth > element.clientWidth + 1;
}
/** Binds one restored static control once. */
export function bindControl(id: string, eventName: string, listener: EventListener): void {
  const node = document.getElementById(id) as HTMLElement | null;
  if (!node || node.dataset.dashboardBound === "true") return;
  node.dataset.dashboardBound = "true";
  node.addEventListener(eventName, listener);
}
