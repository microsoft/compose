////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/command_viewer.ts
//
//  Abstract:
//      Shared command execution viewer presentation.
//

import { el } from "../ui/dom";
import { iconBadge } from "../ui/icons";
import {
  copyValueButton,
  openDashboardPathButton,
  pathValueInput,
  previewDashboardStoredTextButton
} from "../ui/dashboard";

/** Data rendered by one reusable command viewer. */
export interface DashboardCommandViewerOptions {
  command?: string;
  exitCode?: number | null;
  output?: string;
  outputPath?: string;
  outputPathKind?: string;
  outputPreview?: string;
  outputPreviewTruncated?: boolean;
  outputPreviewError?: string;
  emptyOutput?: string;
}

/** Renders one command, exit status, and inline or file-backed output. */
export function dashboardCommandViewer(
  options: DashboardCommandViewerOptions): HTMLElement {
  const card = el("section", "dashboard-viewer command-viewer");
  card.append(...dashboardCommandViewerContent(options));
  return card;
}

/** Renders reusable command content without the surrounding viewer shell. */
export function dashboardCommandViewerContent(
  options: DashboardCommandViewerOptions): HTMLElement[] {
  const command = String(options.command ?? "").trim();
  const head = el("div", "dashboard-viewer-head command-viewer-head");
  const commandText = command || "Command unavailable";
  const commandElement = el("code", "command-viewer-command", commandText);
  head.append(
    iconBadge("terminal", "command-viewer-icon"),
    commandElement);
  head.append(dashboardCommandExitBadge(options.exitCode));
  return [head, dashboardCommandViewerBody(options)];
}

/** Renders the reusable command exit-status badge. */
export function dashboardCommandExitBadge(
  exitCode?: number | null,
  className = "",
  emphasizeValue = false): HTMLElement {
  const value = exitCode == null ? "unknown" : String(exitCode);
  const badge = el(
    "span",
    `dashboard-change-summary-badge command-viewer-exit${className ? ` ${className}` : ""}`);
  badge.setAttribute("aria-label", `Exit code ${value}`);
  badge.append(
    el("span", "dashboard-change-summary-label", "exit code"),
    el(
      emphasizeValue ? "strong" : "span",
      emphasizeValue ? "dashboard-change-summary-count" : "dashboard-change-summary-label",
      value));
  return badge;
}

/** Renders reusable command output without the surrounding viewer shell or header. */
export function dashboardCommandViewerBody(
  options: DashboardCommandViewerOptions): HTMLElement {
  const output = String(options.output ?? "").trim();
  const outputPath = String(options.outputPath ?? "").trim();
  const outputPreview = String(
    options.outputPreview
    ?? (outputPath ? options.output : "")
    ?? "").trim();
  const outputPreviewError = String(options.outputPreviewError ?? "").trim();
  const body = el("div", "command-viewer-body");
  body.setAttribute("role", "region");
  body.setAttribute("aria-label", "Command output");
  if (outputPath) {
    if (outputPreview) {
      if (options.outputPreviewTruncated) {
        body.append(el(
          "span",
          "command-viewer-output-omitted",
          "Earlier output omitted…"));
      }
      body.append(el(
        "pre",
        "command-viewer-output command-viewer-output-preview dashboard-overlay-scroll-host",
        outputPreview));
    }
    else if (outputPreviewError) {
      body.append(el(
        "span",
        "command-viewer-output-error",
        outputPreviewError));
    }
    const row = el("span", "dashboard-value-row command-viewer-output-path");
    if (outputPreview || outputPreviewError) row.classList.add("with-preview");
    row.append(
      el(
        "span",
        "command-viewer-output-note",
        "Output saved at"),
      pathValueInput(
        outputPath,
        "dashboard-value target-location-value command-viewer-output-path-value"),
      copyValueButton(
        outputPath,
        "validation output path",
        "inline-copy-button dashboard-value-copy command-viewer-action"));
    if (options.outputPathKind) {
      row.append(previewDashboardStoredTextButton(
        outputPath,
        outputPath,
        "Validation output",
        options.outputPathKind,
        "validation output"));
      row.append(openDashboardPathButton(
        options.outputPathKind,
        "validation output",
        outputPath));
    }
    body.append(row);
  }
  else if (output) {
    body.append(el(
      "pre",
      "command-viewer-output dashboard-overlay-scroll-host",
      output));
  }
  else {
    body.append(el(
      "span",
      "command-viewer-empty muted",
      options.emptyOutput ?? "No output was captured."));
  }
  return body;
}
