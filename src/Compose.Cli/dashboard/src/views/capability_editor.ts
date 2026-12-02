////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/capability_editor.ts
//
//  Abstract:
//      Workspace-scoped capability selection. Callers own discovery and persistence.
//

import type { TransformContractExecution, TransformReviewCapabilities } from "../types";
import { configureDashboardActionTooltip, createDashboardEditorDialog, dashboardOverlayMessage, setDashboardOverlayMessage, showDashboardDialog } from "../ui/dashboard";
import { el } from "../ui/dom";
import { icon } from "../ui/icons";
import { dashboardAddChip, dashboardOverlayField, dashboardOverlayPanel } from "./view_shared";

/** Creates workspace-scoped capability pickers while retaining unavailable selections. */
export function createContractCapabilitiesEditor(
  initial: TransformContractExecution | null | undefined,
  discover: (directory: string, signal: AbortSignal) => Promise<TransformReviewCapabilities>) {
  const selected: TransformContractExecution = {
    skills: [...initial?.skills ?? []],
    subagents: [...initial?.subagents ?? []],
    mcpServers: [...initial?.mcpServers ?? []],
  };
  const groups = [
    { key: "skills" as const, label: "Skills", singular: "skill", plural: "skills", iconName: "sparkles" },
    { key: "subagents" as const, label: "Subagents", singular: "subagent", plural: "subagents", iconName: "bot" },
    { key: "mcpServers" as const, label: "MCP servers", singular: "MCP server", plural: "MCP servers", iconName: "mcp" },
  ].map(group => ({ ...group, chips: el("div", "scope-chips"), add: dashboardAddChip(`Add ${group.singular}`) }));
  const badge = el("span", "count-badge info");
  const body = el("div", "dashboard-overlay-panel-body");
  const results = el("div", "dashboard-overlay-results dashboard-editor-content");
  for (const group of groups) {
    group.add.setAttribute("aria-haspopup", "dialog");
    results.append(dashboardOverlayField(group.label, group.chips));
  }
  const description = "Capabilities the transform agent may use. Selecting them does not run or install anything.";
  const message = dashboardOverlayMessage();
  results.append(message);
  const legend = el("div", "dashboard-overlay-legend");
  const legendMessage = dashboardOverlayMessage();
  legend.append(legendMessage);
  body.append(results, legend);
  const panel = dashboardOverlayPanel("Capabilities", body, badge, "contract-capability-editor", false);
  let workspace: string | null = null;
  let available: TransformReviewCapabilities | null = null;
  let loading = false;
  let editing = false;
  let disposed = false;
  let error: string | null = null;
  let request: AbortController | null = null;
  let picker: AbortController | null = null;
  const count = () => groups.reduce((total, group) => total + selected[group.key].length, 0);
  const contains = (names: readonly string[], name: string) => names.some(value => value.toLowerCase() === name.toLowerCase());
  const unavailable = () => {
    const current = available;
    return current !== null && groups.some(group =>
      selected[group.key].some(name => !contains(current[group.key], name)));
  };
  const disabledReason = () => editing ? "Confirm or cancel the capability picker."
    : loading ? "Checking capabilities for the selected workspace."
      : !workspace ? "Choose a valid workspace before selecting capabilities."
        : error ?? (unavailable() ? "Remove unavailable capabilities or choose a workspace where they are available."
          : "Refresh capabilities before creating the transform.");
  /** Refreshes selected chips, workspace warnings, and authoring readiness. */
  function render(): void {
    const selectedCount = count();
    badge.textContent = `${selectedCount} ${selectedCount === 1 ? "capability" : "capabilities"}`;
    badge.hidden = selectedCount === 0;
    for (const group of groups) {
      group.chips.replaceChildren(group.add);
      for (const name of selected[group.key]) {
        const missing = available !== null && !contains(available[group.key], name);
        const chip = el("button", `scope-chip scope-chip-editable ${missing ? "warning" : "info"}`);
        chip.type = "button";
        chip.disabled = editing;
        chip.title = missing ? `Unavailable in this workspace. Remove ${group.singular}` : `Remove ${group.singular}`;
        chip.setAttribute("aria-label", `${chip.title}: ${name}`);
        chip.append(el("code", "scope-chip-label", name));
        chip.addEventListener("click", () => {
          selected[group.key].splice(selected[group.key].indexOf(name), 1);
          render();
          group.add.focus({ preventScroll: true });
        });
        group.chips.append(chip);
      }
      group.add.disabled = editing || loading || !workspace;
    }
    const messageText = loading ? ""
      : error ?? (unavailable() ? disabledReason() : available?.warnings.join(" ")
        || (available && !groups.some(group => available?.[group.key].length)
          ? "No capabilities are available in this workspace." : ""));
    setDashboardOverlayMessage(message, messageText,
      !loading && error ? "error" : !loading && (unavailable() || available?.warnings.length) ? "warning" : "neutral");
    setDashboardOverlayMessage(legendMessage,
      workspace ? description : "Choose a valid workspace to load capabilities.",
      workspace ? "neutral" : "warning");
    results.setAttribute("aria-busy", String(loading));
    body.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  /** Discovers current-workspace capabilities with linked picker cancellation. */
  async function load(signal?: AbortSignal): Promise<TransformReviewCapabilities | null> {
    if (!workspace || disposed || signal?.aborted) return null;
    request?.abort();
    const current = new AbortController();
    const abort = () => current.abort();
    signal?.addEventListener("abort", abort, { once: true });
    request = current;
    available = null;
    error = null;
    loading = true;
    render();
    try {
      const result = await discover(workspace, current.signal);
      if (disposed || current.signal.aborted) return null;
      available = result;
      return result;
    }
    catch (reason) {
      if (disposed || current.signal.aborted) return null;
      error = reason instanceof Error ? reason.message : "Could not discover capabilities.";
      return null;
    }
    finally {
      signal?.removeEventListener("abort", abort);
      if (!disposed && request === current) {
        request = null;
        loading = false;
        render();
      }
    }
  }
  /** Applies confirmed picker choices only while their workspace remains current. */
  async function edit(group: typeof groups[number]): Promise<void> {
    if (!workspace || editing || loading || disposed) return;
    const directory = workspace;
    const abort = new AbortController();
    picker = abort;
    editing = true;
    render();
    try {
      const result = await showCapabilityPicker(
        group.plural,
        group.iconName,
        available?.[group.key] ?? null,
        selected[group.key],
        async signal => {
          const result = await load(signal);
          if (!result) throw new Error(error ?? "Could not discover capabilities.");
          return result[group.key];
        },
        abort.signal);
      if (disposed || abort.signal.aborted || workspace !== directory || result === null) return;
      selected[group.key] = result;
    }
    catch (reason) {
      if (disposed || abort.signal.aborted) return;
      error = reason instanceof Error ? reason.message : "Could not open the capability picker.";
    }
    finally {
      editing = false;
      if (!disposed) {
        render();
        group.add.focus({ preventScroll: true });
      }
    }
  }
  for (const group of groups) group.add.addEventListener("click", () => { void edit(group); });
  panel.addEventListener("toggle", () => {
    if (panel.open && !available && !loading && !error) void load();
  });
  render();
  return {
    element: panel,
    setWorkspace(directory: string | null): void {
      if (disposed || workspace === directory) return;
      request?.abort();
      picker?.abort();
      workspace = directory;
      available = null;
      loading = false;
      error = null;
      render();
      if (directory && (panel.open || count() > 0)) void load();
    },
    canConfirm: () => !editing && (count() === 0 || (!loading && available !== null && !unavailable())),
    disabledReason,
    value: (): TransformContractExecution | null => count() === 0 ? null : {
      skills: [...selected.skills], subagents: [...selected.subagents], mcpServers: [...selected.mcpServers],
    },
    dispose(): void {
      disposed = true;
      request?.abort();
      picker?.abort();
    },
  };
}

/** Selects capability names while preserving unavailable choices and refresh errors. */
function showCapabilityPicker(
  label: string,
  iconName: string,
  choices: readonly string[] | null,
  selected: readonly string[],
  loadChoices: (signal: AbortSignal) => Promise<readonly string[]>,
  signal: AbortSignal): Promise<string[] | null> {
  if (signal.aborted) return Promise.resolve(null);
  const { dialog, content, accept } = createDashboardEditorDialog(`Select ${label}`, iconName, false);
  dialog.classList.add("capability-picker-dialog");
  const toolbar = el("div", "dashboard-overlay-toolbar");
  const searchHost = el("div", "dashboard-overlay-search");
  const search = el("input", "dashboard-overlay-search-input");
  search.type = "search";
  search.placeholder = `Search ${label}`;
  search.setAttribute("aria-label", search.placeholder);
  searchHost.append(search);
  const refresh = el("button", "dashboard-button dashboard-icon-button dashboard-overlay-icon-button");
  refresh.type = "button";
  refresh.append(icon("refresh"));
  configureDashboardActionTooltip(refresh, `Refresh ${label}`);
  toolbar.append(searchHost, refresh);
  const entries = el("div", "dashboard-overlay-panel dashboard-picker-entries");
  entries.setAttribute("role", "group");
  entries.setAttribute("aria-label", `Available ${label}`);
  const message = dashboardOverlayMessage();
  content.append(toolbar, entries, message);
  const chosen = new Map(selected.map(name => [name.toLowerCase(), name]));
  const request = new AbortController();
  let loading = false;
  let closed = false;
  let error: string | null = null;
  /** Filters available choices without dropping pending or unavailable selections. */
  function render(): void {
    entries.replaceChildren();
    const query = search.value.trim().toLowerCase();
    for (const name of choices ?? []) {
      if (!name.toLowerCase().includes(query)) continue;
      const key = name.toLowerCase();
      const button = el("button", "dashboard-select-option");
      button.type = "button";
      button.disabled = loading || error !== null;
      button.title = name;
      button.setAttribute("aria-pressed", String(chosen.has(key)));
      button.append(icon(chosen.has(key) ? "check" : "plus"), el("span", "", name));
      button.addEventListener("click", () => {
        if (chosen.has(key)) chosen.delete(key);
        else chosen.set(key, name);
        button.setAttribute("aria-pressed", String(chosen.has(key)));
        button.replaceChildren(icon(chosen.has(key) ? "check" : "plus"), el("span", "", name));
      });
      entries.append(button);
    }
    entries.hidden = entries.childElementCount === 0;
    entries.setAttribute("aria-busy", String(loading));
    refresh.disabled = loading;
    accept.disabled = loading || error !== null || choices === null;
    const available = new Set(choices?.map(name => name.toLowerCase()));
    const missing = [...chosen].filter(([key]) => !available.has(key)).map(([, name]) => name);
    const messageText = loading ? ""
      : error ?? (missing.length > 0
        ? `Unavailable selections are kept: ${missing.join(", ")}. Remove them from their chips after confirming.`
        : entries.hidden ? choices?.length ? "No matching capabilities." : `No ${label} available in this workspace.` : "");
    setDashboardOverlayMessage(message, messageText,
      !loading && error !== null ? "error" : !loading && missing.length > 0 ? "warning" : "neutral");
  }
  /** Refreshes discovery while preserving search text, choices, and keyboard focus. */
  async function reload(): Promise<void> {
    if (loading || closed || signal.aborted) return;
    const restoreFocus = document.activeElement === refresh;
    loading = true;
    error = null;
    render();
    try {
      const result = await loadChoices(request.signal);
      if (closed || request.signal.aborted) return;
      choices = result;
    }
    catch (reason) {
      if (closed || request.signal.aborted) return;
      error = reason instanceof Error ? reason.message : "Could not discover capabilities.";
    }
    finally {
      if (!closed && dialog.open) {
        loading = false;
        render();
        if (restoreFocus && (document.activeElement === document.body || document.activeElement === dialog))
          refresh.focus({ preventScroll: true });
      }
    }
  }
  refresh.addEventListener("click", () => { void reload(); });
  search.addEventListener("input", render);
  accept.addEventListener("click", () => dialog.close("accept"));
  render();
  return showDashboardDialog(dialog, {
    signal,
    focus: search,
    readResult: () => dialog.returnValue === "accept" && !accept.disabled ? [...chosen.values()] : null,
    dispose: () => {
      closed = true;
      request.abort();
    },
    onOpen: () => { if (choices === null) void reload(); },
  });
}
