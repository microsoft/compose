////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/home.ts
//
//  Abstract:
//      Embedded transform creation and change review.
//

import { bindDashboardActionSubmission, type DashboardActionForm } from "../ui/dashboard";
import { el, registerDomDisposer } from "../ui/dom";
import { icon } from "../ui/icons";
import { createDashboardTransformContractForm } from "./review_contract";
import { createDashboardReviewStartForm } from "./review_start";
import { dashboardSummaryTextPill } from "./view_shared";
import type { DashboardHomeHealthStatus } from "./health";
import { canvasRestartMessage, type CanvasRuntimeSnapshot } from "../../shared/runtime_types";

type StartMode = "create" | "review";

/**
 * Mounts shared action forms and owns their drafts.
 * @param backendAvailable Defers form startup until the backend is available.
 */
export function createDashboardHome(
  onCreated: (workspaceId: string, transformId: string, view: "transform" | "progress") => Promise<void>,
  onExistingPickerChange: () => void,
  onOpenHealth: () => void,
  onRestartRuntime: () => void,
  backendAvailable = true) {
  const element = el("div", "content dashboard-home");
  const content = el("div", "dashboard-home-content");
  element.setAttribute("aria-busy", "true");
  content.inert = true;
  const heading = el("header", "dashboard-home-heading");
  const title = el("h1", "", "What would you like to do?");
  heading.append(title);
  const choices = el("div", "dashboard-home-choices");
  choices.setAttribute("role", "radiogroup");
  choices.setAttribute("aria-label", "Choose how to start");
  const host = el("div", "dashboard-home-form-host");
  host.id = "dashboard-home-form-host";
  host.hidden = true;
  const existingTransforms = el("div", "dashboard-home-existing");
  existingTransforms.hidden = true;
  const selectorHost = el("div", "dashboard-home-selector-host");
  const pickerHost = el("div", "dashboard-home-form-host");
  pickerHost.id = "dashboard-home-existing-picker-host";
  pickerHost.hidden = true;
  const existingDescription = el("p", "subtle dashboard-home-existing-label",
    "or select an existing transform or review");
  const healthShortcut = dashboardSummaryTextPill("x-circle", "", "error", "View health status", null, () => {
    if (runtimeStatus?.restartReason && !runtimeStatus.inFlight) onRestartRuntime();
    else onOpenHealth();
  });
  healthShortcut.classList.add("dashboard-home-health-shortcut");
  healthShortcut.hidden = true;
  existingTransforms.append(existingDescription, selectorHost);
  content.append(heading, choices, host, existingTransforms, pickerHost, healthShortcut);
  element.append(content);
  let currentForm: ReturnType<typeof createForm> | null = null;
  let currentMode: StartMode | null = null;
  let selectionRevision = 0;
  let disposed = false;
  const healthStatus = document.querySelector<HTMLElement>(".dashboard-sidebar-status");
  let layoutReady = !healthStatus;
  let awaitingInitialRoute = false;
  let hasTransforms = false;
  let healthIssue: DashboardHomeHealthStatus | null = null;
  let runtimeStatus: CanvasRuntimeSnapshot | null = null;
  function updateExistingRow(): void {
    existingDescription.style.visibility = healthIssue?.blocking ? "hidden" : "";
    selectorHost.style.visibility = healthIssue?.blocking ? "hidden" : "";
    const connecting = Boolean(runtimeStatus?.inFlight);
    const restartReason = runtimeStatus?.restartReason;
    const runtimeAction = connecting || Boolean(restartReason);
    let text = healthIssue?.message ?? "";
    let tooltip = "View health status";
    if (connecting) {
      text = "Connecting to Compose";
      tooltip = text;
    }
    else if (restartReason) {
      text = "Restart the Compose backend";
      tooltip = canvasRestartMessage(restartReason);
    }
    healthShortcut.hidden = !healthIssue && !runtimeAction;
    healthShortcut.classList.toggle("dashboard-home-runtime-action", runtimeAction);
    healthShortcut.classList.remove("error", "warning", "info");
    healthShortcut.classList.add(runtimeAction ? restartReason && !connecting ? "warning" : "info"
      : healthIssue?.tone ?? "error");
    healthShortcut.querySelector(".dashboard-summary-pill-icon")!.replaceChildren(
      icon(runtimeAction ? "restart"
        : healthIssue?.tone === "warning" ? "metric-alert" : "x-circle"));
    const label = healthShortcut.querySelector(".dashboard-summary-pill-text")!;
    label.textContent = text;
    (healthShortcut as HTMLButtonElement).disabled = connecting;
    healthShortcut.dataset.tooltip = tooltip;
    healthShortcut.setAttribute("aria-label", `${text}; ${tooltip}`);
    existingTransforms.hidden = !hasTransforms;
    if (!hasTransforms || healthIssue?.blocking) closeExistingPicker();
    updateShortcutPosition();
    updateReady();
  }
  function updateShortcutPosition(): void {
    if (!content.isConnected) return;
    const selectionHidden = existingTransforms.hidden || selectorHost.style.visibility === "hidden";
    if (!host.hidden || !pickerHost.hidden || !selectionHidden) {
      healthShortcut.style.removeProperty("top");
      return;
    }
    const gap = parseFloat(getComputedStyle(content).rowGap);
    healthShortcut.style.top = `${choices.getBoundingClientRect().bottom - content.getBoundingClientRect().top + gap}px`;
  }
  function updateReady(): void {
    const ready = layoutReady && !awaitingInitialRoute;
    element.toggleAttribute("data-dashboard-ready", ready);
    element.setAttribute("aria-busy", String(!ready));
    content.inert = !ready;
  }
  const layoutResizeObserver = new ResizeObserver(() => {
    if (healthStatus) {
      element.style.setProperty("--dashboard-home-health-inset",
        `${healthStatus.closest(".dashboard-topbar") ? 0
          : Math.max(0, Math.ceil(window.innerHeight - healthStatus.getBoundingClientRect().top))}px`);
      layoutReady = true;
    }
    const style = getComputedStyle(element);
    const gap = parseFloat(getComputedStyle(content).rowGap);
    const descriptionInset = existingTransforms.hidden || healthIssue?.blocking ? 0
      : existingTransforms.getBoundingClientRect().bottom - existingDescription.getBoundingClientRect().bottom;
    pickerHost.style.marginTop = `${-descriptionInset}px`;
    let fixedHeight = 0;
    let gaps = 0;
    for (const child of [heading, choices, existingTransforms]) {
      if (child.hidden) continue;
      fixedHeight += child.getBoundingClientRect().height;
      gaps++;
    }
    const available = element.getBoundingClientRect().height
      - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom)
      - fixedHeight - gap * gaps + descriptionInset;
    pickerHost.style.maxHeight = `${Math.max(0, available * .9)}px`;
    updateShortcutPosition();
    updateReady();
  });
  for (const node of [element, heading, choices, existingTransforms, existingDescription]) {
    layoutResizeObserver.observe(node, { box: "border-box" });
  }
  if (healthStatus) {
    layoutResizeObserver.observe(healthStatus, { box: "border-box" });
    if (healthStatus.parentElement) layoutResizeObserver.observe(healthStatus.parentElement);
  }
  /** Owns one form's deferred startup, draft, submission, and cleanup. */
  function createForm(selected: StartMode) {
    let formDisposed = false;
    let started = false;
    const action: DashboardActionForm<{ workspaceId: string; transformId: string }> = selected === "create"
      ? createDashboardTransformContractForm({ operation: "create" }, () => !disposed && !formDisposed)
      : createDashboardReviewStartForm();
    const form = el("form",
      "dashboard-confirm-dialog dashboard-confirm-dialog-has-options dashboard-confirm-dialog-divided dashboard-home-form");
    form.id = "dashboard-home-form";
    form.setAttribute("aria-labelledby", `dashboard-home-${selected}-label`);
    form.setAttribute("aria-describedby", "dashboard-home-form-detail");
    const card = el("div", "dashboard-confirm-dialog-card");
    const detail = el("p", "dashboard-confirm-dialog-detail", action.options.detail);
    detail.id = "dashboard-home-form-detail";
    const content = el("div", "dashboard-confirm-dialog-content");
    content.append(detail, ...(action.options.content ?? []));
    const footer = el("div", "dashboard-confirm-dialog-actions");
    const controls = el("div", "dashboard-confirm-dialog-options");
    controls.append(...(action.options.controls ?? []));
    const buttons = el("div", "dashboard-confirm-dialog-buttons");
    const confirm = el("button", "dashboard-button dashboard-dialog-button primary", action.options.confirmLabel);
    confirm.type = "button";
    buttons.append(confirm);
    footer.append(controls, buttons);
    card.append(content, footer);
    form.append(card);
    const submission = bindDashboardActionSubmission(
      form, content, controls, confirm, {
        ...action.options,
        canConfirm: () => action.result() !== null || (action.options.canConfirm?.() ?? true),
        validateConfirm: () => action.result() !== null || (action.options.validateConfirm?.() ?? true),
        submit: async () => {
          choices.inert = true;
          existingTransforms.inert = true;
          try {
            if (!action.result()) await action.options.submit?.();
            if (disposed || formDisposed) return;
            const result = action.result();
            if (!result) throw new Error("The request did not return a saved transform.");
            confirm.textContent = selected === "create" ? "Open transform" : "Open review";
            await onCreated(result.workspaceId, result.transformId, selected === "create" ? "transform" : "progress");
          }
          finally {
            choices.inert = false;
            existingTransforms.inert = false;
          }
        },
      }, () => {});
    return {
      element: form,
      start: () => {
        if (started || !backendAvailable) return;
        started = true;
        action.start();
      },
      dispose: () => {
        formDisposed = true;
        submission.dispose();
        action.dispose();
        for (const control of form.querySelectorAll("[data-dashboard-choice-control]")) {
          control.dispatchEvent(new Event("dashboard-choice-dispose"));
        }
      },
    };
  }
  /** Switches visible forms and disposes the previous draft. */
  function select(selected: StartMode | null): void {
    if (disposed || choices.inert || !backendAvailable) return;
    selectionRevision++;
    closeExistingPicker();
    for (const input of choices.querySelectorAll<HTMLInputElement>("input")) input.checked = input.value === selected;
    currentForm?.dispose();
    currentForm = null;
    currentMode = selected;
    host.replaceChildren();
    if (selected === null) {
      host.hidden = true;
      return;
    }
    const form = createForm(selected);
    currentForm = form;
    host.append(form.element);
    host.hidden = false;
    form.element.inert = !backendAvailable;
    form.start();
  }
  /** Closes the existing transform and review picker. */
  function closeExistingPicker(): void {
    if (pickerHost.hidden) return;
    selectionRevision++;
    pickerHost.hidden = true;
    pickerHost.replaceChildren();
    onExistingPickerChange();
  }
  for (const choice of [
    { mode: "create" as const, label: "Create new transform", description: "Specify the changes to apply consistently across one or more codebases.", icon: "plus" },
    { mode: "review" as const, label: "Review existing changes", description: "Understand and iterate on existing changes across one or more codebases.", icon: "lens-check" },
  ]) {
    const card = el("label", "dashboard-home-choice");
    const radio = el("input", "dashboard-home-choice-radio");
    radio.type = "radio";
    radio.name = "dashboard-start-mode";
    radio.value = choice.mode;
    radio.disabled = !backendAvailable;
    radio.setAttribute("aria-controls", host.id);
    const copy = el("span", "dashboard-home-choice-copy");
    const label = el("strong", "", choice.label);
    label.id = `dashboard-home-${choice.mode}-label`;
    copy.append(label, el("span", "subtle", choice.description));
    card.append(radio, icon(choice.icon), copy);
    radio.addEventListener("click", () => {
      select(currentMode === choice.mode ? null : choice.mode);
    });
    choices.append(card);
  }
  registerDomDisposer(element, () => {
    disposed = true;
    layoutResizeObserver.disconnect();
    currentForm?.dispose();
    currentForm = null;
  });
  return {
    element,
    selectorHost,
    selectionRevision: () => selectionRevision,
    setBackendAvailable: (available: boolean, connecting = false) => {
      backendAvailable = available;
      const pendingConnection = !available && connecting;
      element.toggleAttribute("data-dashboard-connecting", pendingConnection);
      for (const radio of choices.querySelectorAll<HTMLInputElement>("input")) radio.disabled = !available;
      for (const card of choices.querySelectorAll<HTMLElement>(".dashboard-home-choice")) {
        if (pendingConnection) {
          card.tabIndex = 0;
          card.setAttribute("aria-disabled", "true");
          card.dataset.dashboardControlTooltip = "";
          card.dataset.tooltip = "Unavailable while connecting to the Compose CLI";
          card.dataset.tooltipPlacement = "below";
        }
        else {
          card.removeAttribute("tabindex");
          card.removeAttribute("aria-disabled");
          delete card.dataset.dashboardControlTooltip;
          delete card.dataset.tooltip;
          delete card.dataset.tooltipPlacement;
        }
      }
      if (currentForm) currentForm.element.inert = !available;
      if (available) currentForm?.start();
      pickerHost.inert = !available;
    },
    setHealthStatus: (status: DashboardHomeHealthStatus | null) => {
      healthIssue = status;
      updateExistingRow();
    },
    setRuntimeStatus: (status: CanvasRuntimeSnapshot | null) => {
      runtimeStatus = status;
      updateExistingRow();
    },
    existingPickerOpen: () => !pickerHost.hidden,
    setAwaitingInitialRoute: (awaiting: boolean) => {
      awaitingInitialRoute = awaiting;
      updateReady();
    },
    closeExistingPicker,
    openExistingPicker: (picker: HTMLElement) => {
      if (disposed || choices.inert || !backendAvailable || existingTransforms.hidden) return;
      select(null);
      pickerHost.append(picker);
      pickerHost.hidden = false;
      onExistingPickerChange();
    },
    setHasTransforms: (available: boolean) => {
      hasTransforms = available;
      updateExistingRow();
    },
  };
}
