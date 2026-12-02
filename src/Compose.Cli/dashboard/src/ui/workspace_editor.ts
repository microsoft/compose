////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/workspace_editor.ts
//
//  Abstract:
//      Workspace selection shared by contract authoring and existing-change review.
//

import { postActionJson } from "../infrastructure/api";
import type { TransformReviewWorkspace } from "../types";
import { pathValueInput } from "./dashboard";
import { el } from "./dom";
import { icon } from "./icons";
import { showDashboardPathPicker } from "./path_picker";

/** Workspace input and optional notification of a validated destination. */
interface DashboardWorkspaceEditorOptions {
  directory: string;
  route: string;
  title: string;
  description: string;
  /** Warns about creating a separate transform when changing this saved workspace. */
  originalDirectory?: string;
  onChange?: (directory: string | null) => void;
}

/** Resolves and browses a workspace while guarding stale responses and disposal. */
export function createDashboardWorkspaceEditor(options: DashboardWorkspaceEditorOptions) {
  const { directory, route, title, description, originalDirectory } = options;
  const element = el("div", "review-workspace-editor");
  const row = el("div", "review-workspace-input-row");
  const input = pathValueInput(directory, "dashboard-value workspace-path-value", { resetScroll: false });
  input.readOnly = false;
  input.autocomplete = "off";
  input.spellcheck = false;
  input.placeholder = "Enter a workspace directory";
  input.setAttribute("aria-label", "Workspace root");
  const warning = el("span", "review-workspace-warning");
  warning.id = "review-workspace-error";
  const warningText = "This workspace is different from the original workspace. Using this workspace will create a separate transform.";
  warning.hidden = true;
  warning.tabIndex = 0;
  warning.setAttribute("role", "img");
  warning.setAttribute("aria-label", warningText);
  warning.dataset.dashboardControlTooltip = "";
  warning.dataset.tooltip = warningText;
  warning.dataset.tooltipPlacement = "below";
  const warningIcon = icon("metric-alert");
  // Crop the default icon padding for the workspace warning.
  warningIcon.setAttribute("viewBox", "2 4 20 20");
  warning.append(warningIcon);
  const browse = el("button", "dashboard-button");
  browse.type = "button";
  browse.title = "Select directory";
  browse.setAttribute("aria-label", "Select directory");
  browse.setAttribute("aria-haspopup", "dialog");
  browse.append(icon("folder"));
  row.append(warning, input, browse);
  element.append(row);
  let message = "";
  let workspaceChanged = false;
  let valid = false;
  let pending = false;
  let picking = false;
  let disposed = false;
  let requestVersion = 0;
  let timer: number | undefined;
  const pickerAbort = new AbortController();
  /** Marks workspace changes that would create a separate transform. */
  function updateWarning(changed: boolean): void {
    workspaceChanged = Boolean(originalDirectory) && changed;
  }
  /** Synchronizes workspace validity with consumers and the parent dialog. */
  function notify(): void {
    input.setAttribute("aria-invalid", String(!valid && !pending));
    const warningMessage = !pending && message ? message : workspaceChanged ? warningText : "";
    warning.hidden = !warningMessage;
    warning.setAttribute("aria-label", warningMessage);
    warning.dataset.tooltip = warningMessage;
    row.classList.toggle("workspace-warning", Boolean(warningMessage));
    if (warningMessage) input.setAttribute("aria-describedby", warning.id);
    else input.removeAttribute("aria-describedby");
    input.setAttribute("aria-busy", String(pending || picking));
    browse.disabled = pending || picking;
    options.onChange?.(valid && !pending ? input.value.trim() : null);
    element.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  /** Validates the latest workspace text without accepting stale responses. */
  async function resolve(value: string): Promise<void> {
    window.clearTimeout(timer);
    const version = ++requestVersion;
    pending = true;
    valid = false;
    message = "Checking workspace...";
    notify();
    try {
      const result = await postActionJson<TransformReviewWorkspace>(
        route, "resolve-review-workspace", { directory: value });
      if (disposed || version !== requestVersion) return;
      valid = true;
      message = "";
      updateWarning(!result.isCurrentWorkspace);
    }
    catch (error) {
      if (disposed || version !== requestVersion) return;
      message = error instanceof Error ? error.message : "Could not check the workspace.";
    }
    finally {
      if (!disposed && version === requestVersion) {
        pending = false;
        notify();
      }
    }
  }
  input.addEventListener("input", () => {
    window.clearTimeout(timer);
    requestVersion++;
    valid = false;
    pending = true;
    message = "Checking workspace...";
    updateWarning(input.value.trim().replace(/[\\/]+$/, "") !== (originalDirectory ?? "").replace(/[\\/]+$/, ""));
    notify();
    timer = window.setTimeout(() => { void resolve(input.value.trim()); }, 250);
  });
  browse.addEventListener("click", async () => {
    if (picking || disposed) return;
    picking = true;
    notify();
    try {
      const selected = await showDashboardPathPicker({
        mode: "directory",
        directory: input.value.trim() || directory || "~",
        title,
        description,
        loadDirectory: async value => {
          const result = await postActionJson<TransformReviewWorkspace>(
            route, "resolve-review-workspace", { directory: value, browse: true });
          return {
            directory: result.workspaceDirectory,
            parentDirectory: result.parentDirectory,
            directories: result.directories,
            files: [],
          };
        },
        signal: pickerAbort.signal,
      });
      if (selected === null || disposed) return;
      input.value = selected;
      await resolve(selected);
    }
    catch (error) {
      if (disposed) return;
      message = error instanceof Error ? error.message : "Could not open the directory picker.";
    }
    finally {
      if (!disposed) {
        picking = false;
        notify();
        browse.focus({ preventScroll: true });
      }
    }
  });
  return {
    element,
    value: () => input.value.trim(),
    canConfirm: () => valid && !pending && !picking,
    disabledReason: () => message || "Choose a valid workspace directory.",
    start: () => { if (input.value.trim()) void resolve(input.value.trim()); },
    dispose: () => {
      disposed = true;
      requestVersion++;
      window.clearTimeout(timer);
      pickerAbort.abort();
    },
  };
}
