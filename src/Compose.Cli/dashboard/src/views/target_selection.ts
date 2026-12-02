////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/target_selection.ts
//
//  Abstract:
//      Target selection shared by iteration configuration and existing-change review.
//

import { DashboardApiError } from "../infrastructure/api";
import { dashboardChoiceControl, dashboardOverlayMessage, setDashboardOverlayMessage } from "../ui/dashboard";
import { el } from "../ui/dom";
import { uniqueValues } from "../ui/format";
import { icon } from "../ui/icons";
import { reviewErrorCodes } from "./review_decisions";
import { dashboardOverlayPanel } from "./view_shared";

type TargetSelectorKind = "name" | "label" | "regex";

/** Server preview of a target selector within the current catalog. */
export interface TargetSelectorResolution {
  targetSelector: string;
  availableTargetCount: number;
  targetIds: string[];
}

/** Inputs for a target picker independent of a saved transform or review. */
interface TargetSelectionOptions {
  title: string;
  targetIds: string[];
  resolveSelector: (selector: string) => Promise<TargetSelectorResolution>;
  /** Feedback-required targets start selected and cannot be deselected. */
  requiredTargetIds?: string[];
  selectedTargetIds?: string[];
}

/** Creates the shared searchable target panel, with exact selection and optional required targets. */
export function createTargetSelectionEditor(options: TargetSelectionOptions) {
  const eligible = uniqueValues(options.targetIds);
  let required = new Set(options.requiredTargetIds ?? []);
  const initialSelection = options.selectedTargetIds ?? options.requiredTargetIds ?? eligible;
  const excluded = new Set(eligible.filter(id => !initialSelection.includes(id)));
  let appliedSelector = "all";
  let activeFilterIds: Set<string> | null = null;
  let selectorKind: TargetSelectorKind = "name";
  let searchQuery = "";
  let generation = 0;
  let disposed = false;
  const selectedTargetIds = () => eligible.filter(id => required.has(id) || !excluded.has(id));
  const toolbar = el("div", "dashboard-overlay-toolbar iteration-target-toolbar");
  const query = el("div", "iteration-target-query");
  const selectorOptions = [
    { value: "name", label: "Name" },
    { value: "label", label: "Label" },
    { value: "regex", label: "Regex" },
  ];
  const filterChoice = dashboardChoiceControl("Target criteria", selectorOptions, selectorKind, value => {
    generation++;
    selectorKind = value as TargetSelectorKind;
    queryInput.value = "";
    searchQuery = "";
    setDashboardOverlayMessage(result, "");
    render();
    queryInput.focus();
  }, {
    standardButton: true,
    hideLabel: true,
    ariaLabel: "Select targets by criteria",
    leadingIcon: "lens",
  });
  const filterControl = filterChoice.element;
  filterControl.classList.add("iteration-target-filter");
  const filterButton = filterControl.querySelector<HTMLButtonElement>(".dashboard-select-button")!;
  const filterLabel = filterControl.querySelector<HTMLElement>(".dashboard-select-label")!;
  const filterMenu = filterControl.querySelector<HTMLElement>(".dashboard-select-menu")!;
  filterButton.classList.add("iteration-target-filter-button");
  filterLabel.classList.add("iteration-target-filter-label");
  filterMenu.classList.add("iteration-target-filter-menu");
  filterMenu.setAttribute("aria-label", "Select targets by criteria");
  const queryInput = el("input", "iteration-target-query-input");
  queryInput.type = "search";
  queryInput.setAttribute("aria-label", "Search targets");
  query.append(filterControl, queryInput);
  const result = dashboardOverlayMessage();
  toolbar.append(query);
  const activeFilterRow = el("div", "dashboard-overlay-active-filter-row");
  const activeFilter = el("button", "chip dashboard-filter-chip dashboard-overlay-active-filter");
  activeFilter.type = "button";
  const activeFilterText = el("span", "dashboard-filter-chip-text");
  activeFilter.append(activeFilterText, icon("x", "dashboard-filter-chip-close"));
  activeFilterRow.append(activeFilter);
  const badges = el("span", "dashboard-overlay-panel-badges");
  const selectionBadge = el("span", "count-badge iteration-target-panel-selection-badge");
  badges.append(selectionBadge);
  const body = el("div", "dashboard-overlay-panel-body");
  const results = el("div", "dashboard-overlay-results");
  const selectedChips = el("div", "scope-chips");
  const divider = el("div", "dashboard-overlay-results-divider");
  const availableChips = el("div", "scope-chips");
  const legend = el("div", "dashboard-overlay-legend");
  if (options.requiredTargetIds) {
    legend.append(el("span", "dashboard-overlay-legend-key required", "Required by feedback"));
  }
  legend.append(
    el("span", "dashboard-overlay-legend-key selected", "Selected"),
    el("span", "dashboard-overlay-legend-key unselected", "Unselected"));
  results.append(selectedChips, divider, availableChips, result);
  body.append(toolbar, activeFilterRow, results, legend);
  const element = dashboardOverlayPanel(options.title, body, badges, "", false);
  function notify(): void {
    element.dispatchEvent(new Event("change", { bubbles: true }));
  }
  function resetQuery(): void {
    generation++;
    selectorKind = "name";
    filterChoice.setOptions(selectorOptions, selectorKind);
    filterChoice.close();
    queryInput.value = "";
    searchQuery = "";
    setDashboardOverlayMessage(result, "");
  }
  function clearFilter(): void {
    resetQuery();
    appliedSelector = "all";
    activeFilterIds = null;
  }
  function selectorDisplay(selector: string): string {
    for (const [prefix, label] of [["name-filter:", "Name"], ["name:", "Name"], ["label:", "Label"], ["regex:", "Regex"]]) {
      if (selector.startsWith(prefix)) return `${label}: ${selector.slice(prefix.length)}`;
    }
    return selector;
  }
  function render(): void {
    const selected = selectedTargetIds();
    selectionBadge.textContent = `${selected.length} of ${eligible.length} selected`;
    selectionBadge.classList.toggle("warning", selected.length === 0 && eligible.length > 0);
    const search = selectorKind === "name" ? searchQuery.trim().toLowerCase() : "";
    const filtered = search.length > 0 || activeFilterIds !== null;
    const panelTargets = eligible.filter(id =>
      (!search || id.toLowerCase().includes(search)) && (activeFilterIds?.has(id) ?? true));
    if (filtered) {
      setDashboardOverlayMessage(result, panelTargets.length === 0 ? "No targets matched this search." : "");
    }
    const panelSelected = panelTargets.filter(id => required.has(id) || !excluded.has(id));
    const optional = panelTargets.filter(id => !required.has(id));
    const available = optional.filter(id => excluded.has(id));
    selectedChips.replaceChildren(...panelSelected.map(id => {
      if (required.has(id)) return el("code", "scope-chip iteration-target-selected-chip required", id);
      const chip = el("button", "scope-chip iteration-target-selected-chip additional");
      chip.type = "button";
      chip.title = `Deselect target ${id}`;
      chip.setAttribute("aria-label", chip.title);
      chip.append(el("span", "iteration-target-chip-name", id));
      chip.addEventListener("click", () => {
        excluded.add(id);
        render();
        notify();
      });
      return chip;
    }));
    const allSelected = optional.length > 0 && available.length === 0;
    const bulkLabel = allSelected
      ? filtered ? "Deselect matches" : "Deselect all"
      : filtered ? "Select matches" : "Select all";
    const bulkAction = el("button", "scope-chip iteration-target-bulk-action");
    bulkAction.type = "button";
    bulkAction.title = `${allSelected ? "Deselect" : "Select"} ${optional.length} optional target${optional.length === 1 ? "" : "s"}${filtered ? " matching this filter" : ""}`;
    bulkAction.setAttribute("aria-label", bulkAction.title);
    bulkAction.append(icon(allSelected ? "x" : "check"), el("span", "", bulkLabel));
    bulkAction.addEventListener("click", () => {
      for (const id of optional) {
        if (allSelected) excluded.add(id);
        else excluded.delete(id);
      }
      render();
      notify();
    });
    availableChips.replaceChildren(...(optional.length > 0 ? [bulkAction, ...available.map(id => {
      const chip = el("button", "scope-chip iteration-target-option-chip");
      chip.type = "button";
      chip.title = `Add target ${id}`;
      chip.setAttribute("aria-label", chip.title);
      chip.append(el("span", "iteration-target-chip-name", id));
      chip.addEventListener("click", () => {
        excluded.delete(id);
        render();
        notify();
      });
      return chip;
    })] : []));
    availableChips.hidden = optional.length === 0;
    divider.hidden = panelSelected.length === 0 || optional.length === 0;
    activeFilterRow.hidden = activeFilterIds === null;
    activeFilterText.textContent = activeFilterIds === null ? "" : selectorDisplay(appliedSelector);
    activeFilter.setAttribute("aria-label", activeFilterIds === null
      ? "Clear target filter" : `Clear target filter ${appliedSelector}`);
    const kindLabel = selectorOptions.find(option => option.value === selectorKind)!.label;
    filterLabel.textContent = kindLabel;
    filterButton.title = `Search targets by ${kindLabel.toLowerCase()}`;
    filterButton.setAttribute("aria-label", filterButton.title);
    queryInput.placeholder = `Search targets by ${kindLabel.toLowerCase()}…`;
  }
  async function applySelector(): Promise<void> {
    const value = queryInput.value.trim();
    if (!value) return;
    const current = ++generation;
    setDashboardOverlayMessage(result, "Resolving…");
    try {
      const resolution = await options.resolveSelector(`${selectorKind}:${value}`);
      if (disposed || current !== generation) return;
      appliedSelector = resolution.targetSelector;
      activeFilterIds = new Set(resolution.targetIds);
      queryInput.value = "";
      searchQuery = "";
      setDashboardOverlayMessage(result, "");
      render();
    }
    catch (error) {
      if (disposed || current !== generation) return;
      const invalidRegex = error instanceof DashboardApiError
        && error.code === reviewErrorCodes.targetSelectorInvalidRegex;
      setDashboardOverlayMessage(result, invalidRegex ? "Enter a valid regular expression."
        : error instanceof Error ? error.message : "Couldn't apply target filter.", "error");
    }
  }
  activeFilter.addEventListener("click", () => {
    clearFilter();
    render();
    queryInput.focus();
  });
  queryInput.addEventListener("input", () => {
    generation++;
    setDashboardOverlayMessage(result, "");
    if (selectorKind !== "name") return;
    if (queryInput.value && activeFilterIds !== null) {
      activeFilterIds = null;
      appliedSelector = "all";
    }
    searchQuery = queryInput.value;
    render();
  });
  queryInput.addEventListener("keydown", event => {
    if (event.key === "Enter") {
      event.preventDefault();
      event.stopPropagation();
      if (selectorKind === "name") {
        const value = queryInput.value.trim();
        if (!value) return;
        generation++;
        appliedSelector = `name-filter:${value}`;
        activeFilterIds = new Set(eligible.filter(id => id.toLowerCase().includes(value.toLowerCase())));
        queryInput.value = "";
        searchQuery = "";
        setDashboardOverlayMessage(result, "");
        render();
      }
      else void applySelector();
    }
    else if (selectorKind !== "name" && event.key === "Escape") {
      event.preventDefault();
      resetQuery();
      render();
    }
  });
  element.addEventListener("toggle", render);
  filterControl.addEventListener("dashboard-choice-dispose", () => {
    disposed = true;
    generation++;
  }, { once: true });
  render();
  return {
    element,
    selectedTargetIds,
    setRequiredTargetIds: (ids: string[]) => {
      const next = new Set(ids);
      const changed = required.size !== next.size || [...required].some(id => !next.has(id));
      for (const id of required) {
        if (!next.has(id)) excluded.add(id);
      }
      for (const id of next) excluded.delete(id);
      required = next;
      if (changed) clearFilter();
      render();
    },
    dispose: () => filterControl.dispatchEvent(new Event("dashboard-choice-dispose")),
  };
}
