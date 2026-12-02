////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      agent_options.ts
//
//  Abstract:
//      Reusable Copilot model and reasoning preferences for dashboard actions.
//

import { dashboardBackendAvailabilityEventName, getJson, scopedApiPath } from "./infrastructure/api";
import { state } from "./state";
import {
  dashboardChoiceControl,
  type DashboardChoiceControl,
  type DashboardChoiceOption,
} from "./ui/dashboard";
import { el } from "./ui/dom";
import { icon } from "./ui/icons";
import type {
  DashboardAgentModel,
  DashboardAgentOptions,
  DashboardAgentOptionsSelection,
} from "./types";

/** Controls and value projection for one dashboard execution preference editor. */
export interface DashboardAgentOptionControls {
  /** Controls to render in a dashboard action dialog. */
  controls: HTMLElement[];
  /** Returns the current action selection. */
  selection(): DashboardAgentOptionsSelection;
  setUnavailable(message: string | null): void;
}

/** Presentation options for reusable dashboard agent controls. */
export interface DashboardAgentOptionControlConfig {
  /** Uses compact menu rows intended for dialogs. */
  compact?: boolean;
  /** Hides visible captions while preserving accessible names. */
  hideLabels?: boolean;
  /** Keeps an unavailable Reasoning selector visible with a Default value. */
  showUnavailableReasoning?: boolean;
  /** Uses standard dashboard selector buttons instead of dialog controls. */
  standardButtons?: boolean;
  /** Adds segmented Model and Reasoning captions to standard selectors. */
  segmentedLabels?: boolean;
}

/** Loads scoped iteration preferences or an explicitly supplied global model endpoint. */
export async function loadDashboardAgentOptions(
  path = scopedApiPath("agent-options"), signal?: AbortSignal): Promise<DashboardAgentOptions> {
  return getJson<DashboardAgentOptions>(path, signal);
}

/** Owns shared asynchronous model controls, availability, and dialog lifetime. */
export function createDashboardAgentOptionsEditor(path = scopedApiPath("agent-options")) {
  const element = el("div", "iteration-config-modal-content");
  const row = el("div", "iteration-preference-row");
  element.append(row);
  const retry = el("button", "dashboard-button dashboard-icon-button");
  retry.type = "button";
  retry.title = "Retry loading model options";
  retry.setAttribute("aria-label", retry.title);
  retry.append(icon("refresh"));
  retry.hidden = true;
  const request = new AbortController();
  let controls = createDashboardAgentOptionControls({
    operation: "agent.options",
    status: "loading",
    model: "",
    models: [{
      id: "",
      displayName: "Not available",
      supportsReasoningEffort: false,
      supportedReasoningEfforts: [],
    }],
  }, { showUnavailableReasoning: true });
  let unavailableReason = "Loading model options";
  let loaded = false;
  let loading = false;
  let disposed = false;
  let backendAvailable = !state.backendUnavailableReason;
  controls.setUnavailable(unavailableReason);
  row.append(...controls.controls, retry);
  /** Loads models without discarding dialog inputs or applying responses after closure. */
  async function load(): Promise<void> {
    if (disposed || loading) return;
    loading = true;
    retry.hidden = true;
    unavailableReason = "Loading model options";
    controls.setUnavailable(unavailableReason);
    element.dispatchEvent(new Event("change", { bubbles: true }));
    try {
      const options = await loadDashboardAgentOptions(path, request.signal);
      if (disposed) return;
      for (const control of controls.controls) control.dispatchEvent(new Event("dashboard-choice-dispose"));
      controls = createDashboardAgentOptionControls(options, { showUnavailableReasoning: true });
      loaded = true;
      unavailableReason = options.status === "ready" ? ""
        : options.message || (options.status === "loading" ? "Loading model options" : "Not available");
      controls.setUnavailable(unavailableReason || null);
      row.replaceChildren(...controls.controls, retry);
    }
    catch (error) {
      if (disposed) return;
      unavailableReason = error instanceof Error && error.message ? error.message : "Not available";
      controls.setUnavailable(unavailableReason);
      console.warn("Failed to load dashboard model options.", error);
    }
    finally {
      loading = false;
      if (!disposed) {
        retry.hidden = !unavailableReason;
        retry.disabled = Boolean(state.backendUnavailableReason);
        element.dispatchEvent(new Event("change", { bubbles: true }));
      }
    }
  }
  const retryLoad = () => { void load(); };
  const availabilityChanged = () => {
    const available = !state.backendUnavailableReason;
    const recovered = available && !backendAvailable;
    backendAvailable = available;
    retry.disabled = !available;
    if (recovered && unavailableReason) void load();
  };
  retry.addEventListener("click", retryLoad);
  return {
    element,
    start: () => {
      if (disposed) return;
      backendAvailable = !state.backendUnavailableReason;
      document.addEventListener(dashboardBackendAvailabilityEventName, availabilityChanged);
      void load();
    },
    canConfirm: () => !disposed && !loading && loaded,
    disabledReason: () => unavailableReason,
    /** Returns loaded model preferences once the editor is ready. */
    selection(): DashboardAgentOptionsSelection {
      if (!loaded || disposed || loading) throw new Error(unavailableReason || "Not available");
      return controls.selection();
    },
    dispose: () => {
      disposed = true;
      request.abort();
      document.removeEventListener(dashboardBackendAvailabilityEventName, availabilityChanged);
      retry.removeEventListener("click", retryLoad);
      for (const control of controls.controls) control.dispatchEvent(new Event("dashboard-choice-dispose"));
    },
  };
}

/** Creates reusable Model and Reasoning controls from one preference snapshot. */
export function createDashboardAgentOptionControls(
  options: DashboardAgentOptions,
  config: DashboardAgentOptionControlConfig = {}): DashboardAgentOptionControls {
  const models = options.models?.length
    ? options.models
    : [fallbackAutoModel()];
  let selectedModel = models.some(model => model.id === options.model)
    ? options.model
    : models[0].id;
  let selectedReasoning = options.reasoningEffort
    ?? models.find(model => model.id === selectedModel)?.defaultReasoningEffort
    ?? "";
  let reasoningControl: DashboardChoiceControl;
  const modelControl = dashboardChoiceControl(
    "Model",
    models.map(model => ({
      value: model.id,
      label: modelOptionLabel(model, options.status),
    })),
    selectedModel,
    value => {
      selectedModel = value;
      selectedReasoning = models.find(model => model.id === selectedModel)?.defaultReasoningEffort ?? "";
      updateReasoningControl(
        reasoningControl,
        selectedModel,
        selectedReasoning,
        models,
        config.showUnavailableReasoning ?? false);
    },
    {
      fitButtonToOptions: true,
      minWidth: 170,
      maxWidth: 240,
      maxMenuHeight: 280,
      compact: config.compact ?? true,
      hideLabel: config.hideLabels ?? false,
      ariaLabel: "Model",
      standardButton: config.standardButtons ?? false,
      segmentedLabel: config.segmentedLabels ?? false,
    });
  reasoningControl = dashboardChoiceControl(
    "Reasoning Effort",
    reasoningOptions(models.find(model => model.id === selectedModel)),
    selectedReasoning,
    value => { selectedReasoning = value; },
    {
      fitButtonToOptions: true,
      minWidth: 160,
      maxWidth: 200,
      maxMenuHeight: 220,
      compact: config.compact ?? true,
      hideLabel: config.hideLabels ?? false,
      ariaLabel: "Reasoning Effort",
      standardButton: config.standardButtons ?? false,
      segmentedLabel: config.segmentedLabels ?? false,
    });
  updateReasoningControl(
    reasoningControl,
    selectedModel,
    selectedReasoning,
    models,
    config.showUnavailableReasoning ?? false);
  if (options.message) modelControl.element.title = options.message;
  return {
    controls: [modelControl.element, reasoningControl.element],
    setUnavailable: message => {
      for (const control of [modelControl, reasoningControl]) {
        const host = control.element;
        if (message) {
          control.setDisabled(true);
          control.setHidden(false);
          host.removeAttribute("title");
          host.dataset.dashboardControlTooltip = "";
          host.dataset.tooltip = message;
          host.dataset.tooltipPlacement = "below";
          host.tabIndex = 0;
          host.setAttribute("aria-disabled", "true");
        }
        else {
          delete host.dataset.dashboardControlTooltip;
          delete host.dataset.tooltip;
          delete host.dataset.tooltipPlacement;
          host.removeAttribute("tabindex");
          host.removeAttribute("aria-disabled");
        }
      }
      if (!message) {
        modelControl.setDisabled(false);
        updateReasoningControl(reasoningControl, selectedModel, selectedReasoning, models,
          config.showUnavailableReasoning ?? false);
      }
    },
    selection: () => ({
      model: modelControl.value(),
      reasoningEffort: reasoningControl.value() || undefined,
    }),
  };
}

/** Updates reasoning choices for the selected model. */
function updateReasoningControl(
  control: DashboardChoiceControl,
  modelId: string,
  selectedValue: string,
  models: DashboardAgentModel[],
  showUnavailable: boolean): void {
  const options = reasoningOptions(models.find(model => model.id === modelId));
  const available = options.length > 0;
  control.setOptions(
    available ? options : [{ value: "", label: "Default" }],
    available ? selectedValue : "");
  control.setDisabled(options.length <= 1);
  control.setHidden(!available && !showUnavailable);
  if (!available && showUnavailable) {
    control.element.dataset.dashboardControlTooltip = "";
    control.element.dataset.tooltip = "Not available";
    control.element.dataset.tooltipPlacement = "below";
    control.element.tabIndex = 0;
    control.element.setAttribute("aria-disabled", "true");
  }
  else {
    delete control.element.dataset.dashboardControlTooltip;
    delete control.element.dataset.tooltip;
    delete control.element.dataset.tooltipPlacement;
    control.element.removeAttribute("tabindex");
    control.element.removeAttribute("aria-disabled");
  }
}

/** Builds sendable reasoning choices for one model. */
function reasoningOptions(model?: DashboardAgentModel): DashboardChoiceOption[] {
  return (model?.supportedReasoningEfforts ?? [])
    .filter(value => ["none", "low", "medium", "high", "xhigh"].includes(value))
    .map(value => ({
      value,
      label: titleCase(value),
    }));
}

/** Builds a model label with advertised billing information. */
function modelOptionLabel(model: DashboardAgentModel, status: string): string {
  if (model.id === "auto") {
    if (status === "loading") return "Auto · loading models…";
    if (status === "error") return "Auto · models unavailable";
    return "Auto";
  }
  const cost = model.billingMultiplier == null
    ? ""
    : ` · ${formatMultiplier(model.billingMultiplier)}× premium`;
  return `${model.displayName}${cost}`;
}

/** Formats a compact billing multiplier. */
function formatMultiplier(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0+$/, "").replace(/\.$/, "");
}

/** Uppercases the first character of a reasoning token. */
function titleCase(value: string): string {
  return value ? `${value[0].toUpperCase()}${value.slice(1)}` : value;
}

/** Returns the fallback Auto model used before discovery completes. */
function fallbackAutoModel(): DashboardAgentModel {
  return {
    id: "auto",
    displayName: "Auto",
    supportsReasoningEffort: false,
    supportedReasoningEfforts: [],
  };
}
