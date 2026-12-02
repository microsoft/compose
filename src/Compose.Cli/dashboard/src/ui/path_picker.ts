////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/path_picker.ts
//
//  Abstract:
//      Reusable directory/file picker with caller-provided directory browsing.
//

import { createDashboardEditorDialog, dashboardOverlayMessage, pathValueInput, setDashboardOverlayMessage, showDashboardDialog } from "./dashboard";
import { el } from "./dom";
import { icon } from "./icons";

/** Directory contents returned by the caller's browsing provider. */
export interface DashboardPathListing {
  directory: string;
  parentDirectory?: string | null;
  directories: readonly string[];
  files: readonly string[];
}

/** Selection mode, initial location, and lifetime of a path picker. */
export interface DashboardPathPickerOptions {
  mode: "directory" | "file";
  directory: string;
  title?: string;
  description?: string;
  loadDirectory: (directory: string) => Promise<DashboardPathListing>;
  signal?: AbortSignal;
}

/** Selects a directory or file using the caller's workspace-scoped directory browser. */
export function showDashboardPathPicker(options: DashboardPathPickerOptions): Promise<string | null> {
  if (options.signal?.aborted) return Promise.resolve(null);
  const title = options.title ?? (options.mode === "file" ? "Select file" : "Select directory");
  const { dialog, content, close, accept: choose } = createDashboardEditorDialog(
    title, options.mode === "file" ? "file" : "folder", false);
  dialog.classList.add("dashboard-path-picker");
  dialog.tabIndex = -1;
  close.setAttribute("aria-label", "Close picker");
  content.classList.add("dashboard-path-picker-content");
  const description = options.description?.trim();
  if (description) content.append(el("p", "dashboard-confirm-dialog-detail", description));
  const toolbar = el("div", "dashboard-path-picker-toolbar");
  const parent = el("button", "dashboard-button dashboard-nav-button");
  parent.type = "button";
  parent.title = "Parent directory";
  parent.setAttribute("aria-label", "Parent directory");
  parent.append(icon("chevron-left"));
  const forward = el("button", "dashboard-button dashboard-nav-button");
  forward.type = "button";
  forward.setAttribute("aria-label", "Forward directory");
  forward.append(icon("chevron-right"));
  const path = pathValueInput(options.directory, "dashboard-value dashboard-path-picker-path", { resetScroll: true });
  path.setAttribute("aria-label", "Current directory");
  toolbar.append(parent, forward, path);
  const message = dashboardOverlayMessage();
  const entries = el("div", "dashboard-overlay-panel dashboard-picker-entries dashboard-path-picker-entries");
  entries.hidden = true;
  entries.setAttribute("role", "group");
  entries.setAttribute("aria-label", options.mode === "file" ? "Files and directories" : "Directories");
  content.append(toolbar, message, entries);
  let current: DashboardPathListing | null = null;
  const forwardDirectories: string[] = [];
  let selectedFile: string | null = null;
  let pending = false;
  let closed = false;
  let requestVersion = 0;
  /** Gates navigation and confirmation on the current listing and selection. */
  function updateControls(): void {
    parent.disabled = pending || !current?.parentDirectory;
    forward.disabled = pending || forwardDirectories.length === 0;
    forward.title = forward.disabled ? "" : "Return to previous directory";
    choose.disabled = pending || !current || (options.mode === "file" && selectedFile === null);
    entries.setAttribute("aria-busy", String(pending));
    for (const button of entries.querySelectorAll("button")) button.disabled = pending;
  }
  /** Builds a compact row while retaining its full path in the tooltip. */
  function entryButton(path: string, iconName: string): HTMLButtonElement {
    const button = el("button", "dashboard-select-option");
    button.type = "button";
    button.title = path;
    button.append(icon(iconName), el("span", "", path.split(/[\\/]/).pop() ?? path));
    return button;
  }
  /** Loads a directory without applying stale responses or losing navigation focus. */
  async function load(directory: string, navigation: "browse" | "parent" | "forward" = "browse"): Promise<void> {
    const version = ++requestVersion;
    const focusEntries = entries.contains(document.activeElement);
    pending = true;
    setDashboardOverlayMessage(message,
      options.mode === "file" ? "Loading files and directories..." : "Loading directories...");
    updateControls();
    try {
      const result = await options.loadDirectory(directory);
      if (closed || !dialog.open || version !== requestVersion) return;
      if (navigation === "parent" && current && result.directory !== current.directory) {
        forwardDirectories.push(current.directory);
      }
      else if (navigation === "forward") forwardDirectories.pop();
      else forwardDirectories.length = 0;
      current = result;
      selectedFile = null;
      path.value = result.directory;
      path.scrollLeft = 0;
      entries.replaceChildren();
      for (const directory of result.directories) {
        const folder = entryButton(directory, "folder");
        folder.addEventListener("click", () => { void load(directory); });
        entries.append(folder);
      }
      if (options.mode === "file") {
        for (const file of result.files) {
          const button = entryButton(file, "file");
          button.setAttribute("aria-pressed", "false");
          button.addEventListener("click", () => {
            selectedFile = file;
            for (const candidate of entries.querySelectorAll("[aria-pressed]")) {
              candidate.setAttribute("aria-pressed", String(candidate === button));
            }
            updateControls();
          });
          entries.append(button);
        }
      }
      entries.hidden = entries.childElementCount === 0;
      entries.scrollTop = 0;
      setDashboardOverlayMessage(message, "");
    }
    catch (error) {
      if (closed || !dialog.open || version !== requestVersion) return;
      const reason = error instanceof Error ? error.message : "Could not load directory contents.";
      setDashboardOverlayMessage(message, `Could not browse "${directory}": ${reason}`, "error");
    }
    finally {
      if (!closed && dialog.open && version === requestVersion) {
        pending = false;
        updateControls();
        if (focusEntries) {
          (entries.querySelector<HTMLButtonElement>("button") ?? path).focus({ preventScroll: true });
        }
      }
    }
  }
  parent.addEventListener("click", () => {
    if (!parent.disabled && current?.parentDirectory) void load(current.parentDirectory, "parent");
  });
  forward.addEventListener("click", () => {
    const directory = forwardDirectories.at(-1);
    if (!forward.disabled && directory) void load(directory, "forward");
  });
  choose.addEventListener("click", () => {
    if (!choose.disabled) dialog.close("select");
  });
  return showDashboardDialog(dialog, {
    signal: options.signal,
    focus: dialog,
    readResult: () => dialog.returnValue !== "select" ? null
      : options.mode === "file" ? selectedFile : current?.directory ?? null,
    dispose: () => {
      closed = true;
      requestVersion++;
    },
    onOpen: () => { void load(options.directory); },
  });
}
