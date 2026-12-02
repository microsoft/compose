////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/health.ts
//
//  Abstract:
//      Health page rendering and interaction ownership.
//

import { getJson,postActionJson } from "../infrastructure/api";
import { disposeDomTree,el,registerDomDisposer,replace } from "../ui/dom";
import { norm } from "../ui/format";
import { icon } from "../ui/icons";
import { PageResource } from "../infrastructure/page_resource";
import { state } from "../state";
import { canvasRestartMessage } from "../../shared/runtime_types";
import type {
DashboardRuntimeActionAvailability,
DashboardRuntimeHealth,
DashboardRuntimeUpdateResult
} from "../types";
import {
confirmDashboardAction,
dashboardCanvasRestartDisabledReason,
copyValueButton,
openDashboardRuntimePathButton,
pathValueInput
} from "../ui/dashboard";
import {
dashboardInfoDot,
renderToggleDropdown,
} from "./view_shared";
/** Runtime update action currently owned by the Health page. */
let runtimeUpdatePending: HealthRuntimeUpdateKey | null = null;
let healthStatusMeasureContext: CanvasRenderingContext2D | null = null;
/** Identifies which Compose runtime component a Health update action targets. */
type HealthRuntimeUpdateKey = "copilot-cli";
/** Custom event name dispatched to trigger a full database rebuild from the Health view. */
export const healthDatabaseRebuildEventName = "compose-dashboard-rebuild-database";
export const healthComposeCliRestartEventName = "compose-dashboard-restart-cli";
/** Endpoint, availability check, and confirmation copy for one runtime update action. */
interface HealthRuntimeUpdateDefinition {
  label: string;
  availability(snapshot: DashboardRuntimeHealth): DashboardRuntimeActionAvailability;
  path: string;
  action: string;
  confirmTitle: string;
  confirmDetail: string;
}
/** Runtime update action definitions keyed by update target. */
const healthRuntimeUpdates: Record<HealthRuntimeUpdateKey, HealthRuntimeUpdateDefinition> = {
  "copilot-cli": {
    label: "Update Copilot CLI",
    availability: snapshot => snapshot.copilotCliUpdate,
    path: "/api/runtime/update/copilot-cli",
    action: "update-copilot-cli",
    confirmTitle: "Update Compose-managed Copilot CLI?",
    confirmDetail: "Verifies or repairs only the SDK-required CLI under the Compose data root. CLI installations from PATH are not modified.",
  },
};

/** Creates the active Health page resource. */
export function createHealthPage(): PageResource<DashboardRuntimeHealth> {
  return new PageResource("health", "health", signal =>
    getJson<DashboardRuntimeHealth>("/api/dashboard-health", signal));
}
/** Renders health in the active dashboard view. */
export function renderHealth(snapshot: DashboardRuntimeHealth | null, catalogError: string | null = null) {
  const grid = document.querySelector("#health-runtime-meta > .health-info-grid");
  if (grid) {
    disposeDomTree(grid);
    grid.replaceWith(healthGeneralInfoGrid(snapshot, healthRuntimeDiagnostics(catalogError)));
  }
  else replace("health-runtime-meta", statusRuntimeMeta(snapshot, catalogError));
  renderHealthRuntimeActionMenu(snapshot);
}
/** Builds the root-wide runtime toolbar and information grid. */
export function statusRuntimeMeta(snapshot: DashboardRuntimeHealth | null, catalogError: string | null = null) {
  return [healthRuntimeToolbar(), healthGeneralInfoGrid(snapshot, healthRuntimeDiagnostics(catalogError))];
}

function healthRuntimeDiagnostics(catalogError: string | null = null): HealthRuntimeDiagnostics {
  const restartReason = state.canvasRuntime?.restartReason;
  const restartMessage = restartReason ? canvasRestartMessage(restartReason) : null;
  const cliError = state.backendUnavailableCode?.startsWith("compose_cli_")
    || state.backendUnavailableCode === "compose_version_invalid"
    || state.backendUnavailableCode === "compose_version_mismatch";
  const olderComponent = state.backendUnavailableCode === "compose_version_mismatch" && state.backendCliVersion
    ? olderComposeComponent(state.backendCliVersion) : null;
  const cliErrorMessage = olderComponent === "cli"
    ? "Does not match canvas version; supply a matching CLI path" : state.backendUnavailableReason;
  let canvasError: string | null = null;
  if (olderComponent === "canvas") {
    canvasError = "Canvas version is older than the CLI; update the canvas";
  }
  else if (state.backendUnavailableCode && !cliError && state.backendUnavailableReason && !restartMessage) {
    canvasError = state.backendUnavailableCode === "compose_backend_unavailable"
      ? "Cannot connect to the Compose CLI" : state.backendUnavailableReason;
  }
  else if (catalogError) {
    canvasError = catalogError;
  }
  else if (state.dashboardHealthError) {
    canvasError = "Unable to load health information";
  }
  else if (state.preferenceError) {
    canvasError = "Unable to load canvas preferences";
  }
  return {
    canvasError,
    canvasWarning: !catalogError && olderComponent !== "canvas" && !(state.backendUnavailableCode && !cliError && !restartMessage),
    composeCliError: restartMessage ?? (cliError && olderComponent !== "canvas" ? cliErrorMessage : null),
    composeCliWarning: Boolean(restartMessage),
    composeCliStatus: state.backendUnavailableCode === "compose_cli_missing" ? "Not detected" : null,
  };
}

export interface DashboardHomeHealthStatus {
  message: string;
  tone: "warning" | "error";
  blocking: boolean;
}

/** Shows the most severe Health issue without treating every issue as blocking. */
export function dashboardHomeHealthStatus(
  connectionUnavailable: boolean,
  catalogError: string | null): DashboardHomeHealthStatus | null {
  const diagnostics = healthRuntimeDiagnostics(catalogError);
  const snapshot = state.dashboardHealth;
  let message: string | null | undefined;
  let tone: DashboardHomeHealthStatus["tone"] = "error";
  let blocking = false;
  if (connectionUnavailable) {
    const restartReason = state.canvasRuntime?.restartReason;
    if (restartReason) {
      message = canvasRestartMessage(restartReason);
      tone = "warning";
    }
    else switch (state.backendUnavailableCode) {
      case "compose_cli_missing":
        message = "Compose CLI was not detected";
        break;
      case "compose_cli_path_invalid":
        message = "The Compose executable path is invalid";
        break;
      case "compose_cli_failed":
        message = "Unable to run the Compose CLI";
        break;
      case "compose_version_invalid":
        message = "Unable to read the Compose CLI version";
        break;
      case "compose_version_mismatch":
        message = "Compose CLI and canvas versions do not match";
        break;
      default:
        message = "Cannot connect to the Compose CLI";
        break;
    }
    blocking = true;
  }
  else if (snapshot?.rootDatabaseState && norm(snapshot.rootDatabaseState) !== "readable") {
    message = "The root database could not be read";
    blocking = true;
  }
  else if (catalogError) {
    message = "Unable to load transforms";
  }
  else if (snapshot?.copilotCliReady === false) {
    message = "Copilot CLI is unavailable";
  }
  else {
    message = diagnostics.canvasError;
    tone = "warning";
  }
  return message ? { message: healthStatusMessage(message), tone, blocking } : null;
}

/** Identifies the older component without relying on string version ordering. */
function olderComposeComponent(cliVersion: string): "cli" | "canvas" | null {
  const canvasVersion = document.documentElement.dataset.dashboardVersion ?? "";
  if (!/^\d+\.\d+\.\d+$/.test(cliVersion) || !/^\d+\.\d+\.\d+$/.test(canvasVersion)) {
    console.warn("Cannot compare Compose CLI and canvas versions.", { cliVersion, canvasVersion });
    return null;
  }
  const cli = cliVersion.split(".").map(Number);
  const canvas = canvasVersion.split(".").map(Number);
  for (let index = 0; index < cli.length; index++) {
    if (cli[index] < canvas[index]) return "cli";
    if (cli[index] > canvas[index]) return "canvas";
  }
  return null;
}

interface HealthRuntimeDiagnostics {
  canvasError?: string | null;
  canvasWarning?: boolean;
  composeCliError?: string | null;
  composeCliWarning?: boolean;
  composeCliStatus?: string | null;
}

/** Returns the general runtime information grid. */
export function healthGeneralInfoGrid(snapshot: DashboardRuntimeHealth | null, diagnostics: HealthRuntimeDiagnostics = {}) {
  const composeHome = snapshot?.composeHome ?? "";
  const composeCliPath = snapshot?.composeCliPath ?? state.canvasRuntime?.selection?.cliPath ?? "";
  const storageVersion = snapshot?.storageVersion ?? "-";
  const composeVersion = snapshot?.composeVersion ?? state.canvasRuntime?.selection?.version.split("-")[0]
    ?? state.backendCliVersion ?? "-";
  const canvasVersion = document.documentElement.dataset.dashboardVersion ?? "-";
  const copilotSdkVersion = snapshot?.copilotSdkVersion ?? "-";
  const copilotCliVersion = snapshot?.copilotCliVersion;
  const grid = el("div", "health-info-grid");
  if (snapshot === null) grid.classList.add("unloaded");
  grid.append(
    healthInfoItem("Compose canvas", diagnostics.canvasError
      ? healthStatusValue(canvasVersion, diagnostics.canvasError, "health-schema-status",
        diagnostics.canvasWarning ? "health-schema-status-icon warning" : "health-schema-status-icon",
        diagnostics.canvasWarning ? "metric-alert" : "x-circle")
      : canvasVersion !== "-"
      ? healthStatusValue(canvasVersion, "Compose canvas is loaded", "health-schema-status",
        "health-schema-status-icon success", "check-circle") : canvasVersion, "health-info-known"),
    healthInfoItem("Compose CLI", composeCliValue(String(composeVersion), diagnostics),
      composeVersion !== "-" ? "health-info-known" : ""),
    healthInfoItem("Copilot SDK", String(copilotSdkVersion)),
    healthInfoItem("Copilot CLI", copilotCliVersionNode(
      copilotCliVersion,
      snapshot?.copilotCliReady,
      snapshot?.copilotCliError,
      snapshot?.copilotCliManaged,
      snapshot?.copilotCliPath,
      snapshot?.copilotCliUpdate?.disabledReason)),
    healthInfoItem(
      "Schema version",
      catalogSchemaNode(snapshot, storageVersion),
      "health-info-section-break"),
    healthInfoPathItem("Compose home", String(composeHome), "compose-home"),
    healthInfoPathItem("Compose CLI path", String(composeCliPath), "compose-cli"),
  );
  return grid;
}

function composeCliValue(version: string, diagnostics: HealthRuntimeDiagnostics): HTMLElement | string {
  const fullVersion = state.canvasRuntime?.selection?.version ?? version;
  const displayVersion = fullVersion === "-" ? fullVersion : fullVersion.split(/[+-]/)[0];
  const node = diagnostics.composeCliError
    ? healthStatusValue(diagnostics.composeCliStatus ?? displayVersion, diagnostics.composeCliError,
      "health-schema-status", diagnostics.composeCliWarning ? "health-schema-status-icon warning" : "health-schema-status-icon",
      diagnostics.composeCliWarning ? "metric-alert" : "x-circle")
    : displayVersion !== "-" ? healthStatusValue(displayVersion, "Compose CLI was detected",
      "health-schema-status", "health-schema-status-icon success", "check-circle") : displayVersion;
  const source = state.canvasRuntime?.selection?.source;
  if (node instanceof HTMLElement && source === "explicit") {
    const badge = el("span", "dashboard-compact-tag health-runtime-source-badge", source);
    badge.dataset.dashboardControlTooltip = "";
    badge.dataset.tooltip = "Using an explicitly selected Compose executable";
    badge.dataset.tooltipPlacement = "below";
    badge.setAttribute("aria-label", badge.dataset.tooltip);
    node.append(badge);
  }
  if (node instanceof HTMLElement && /^\d+\.\d+\.\d+-/.test(fullVersion)) {
    const badge = el("span", "dashboard-compact-tag health-runtime-preview-badge", "preview");
    badge.dataset.dashboardControlTooltip = "";
    badge.dataset.tooltip = `Using Compose CLI preview "${fullVersion.split("+")[0]}"`;
    badge.dataset.tooltipPlacement = "below";
    badge.setAttribute("aria-label", badge.dataset.tooltip);
    badge.tabIndex = 0;
    node.append(badge);
  }
  return node;
}

/** Creates the icon-only runtime action toolbar. */
function healthRuntimeToolbar() {
  const toolbar = el("div", "health-runtime-toolbar");
  const menu = el("div", "dashboard-select dashboard-icon-select health-runtime-action-menu");
  menu.id = "health-runtime-action-menu";
  menu.setAttribute("aria-label", "Health actions");
  toolbar.append(menu);
  return toolbar;
}

/** Renders alphabetical runtime actions in the shared dropdown shell. */
function renderHealthRuntimeActionMenu(snapshot: DashboardRuntimeHealth | null): void {
  const pendingReason = runtimeUpdatePending
    ? "Disabled while a runtime update is in progress"
    : "";
  const updateOption = (key: HealthRuntimeUpdateKey | "compose-cli"):
    [string, string, boolean, (checked: boolean) => void, string?, string?] => {
    if (key === "compose-cli") {
      const isCanvas = document.body.dataset.dashboardCanvas === "true";
      const runtime = state.canvasRuntime;
      const label = runtime?.inFlight ? "Connecting to Compose…" : "Restart Compose backend";
      const disabledReason = pendingReason
        || (isCanvas
          ? dashboardCanvasRestartDisabledReason(runtime)
          : "Restart the dashboard from the CLI");
      return [
        key,
        label,
        false,
        () => {
          if (isCanvas && !runtimeUpdatePending
            && !dashboardCanvasRestartDisabledReason(state.canvasRuntime)) {
            document.dispatchEvent(new Event(healthComposeCliRestartEventName));
          }
        },
        disabledReason || undefined,
        runtime?.restartReason ? canvasRestartMessage(runtime.restartReason) : undefined,
      ];
    }
    const definition = healthRuntimeUpdates[key];
    const availability = snapshot ? definition.availability(snapshot) : null;
    const disabledReason = snapshot === null
    ? "Disabled during loading"
      : pendingReason
        ? pendingReason
      : availability?.available
        ? ""
        : availability?.disabledReason?.trim().replace(/\.+$/, "") || "This update is unavailable";
    return [
      key,
      runtimeUpdatePending === key ? "Updating…" : definition.label,
      false,
      () => void runHealthRuntimeUpdate(key, disabledReason),
      disabledReason || undefined,
    ];
  };
  const rebuildDisabledReason = snapshot === null
    ? "Disabled during loading"
    : pendingReason || undefined;
  const options: Array<[string, string, boolean, (checked: boolean) => void, string?, string?]> = [
    [
      "rebuild-database",
      "Rebuild Compose database",
      false,
      () => document.dispatchEvent(new CustomEvent(
        healthDatabaseRebuildEventName,
        { detail: rebuildDisabledReason ?? "" })),
      rebuildDisabledReason,
    ],
    updateOption("compose-cli"),
    updateOption("copilot-cli"),
  ];
  options.sort((left, right) => left[1].localeCompare(right[1]));
  const host = document.getElementById("health-runtime-action-menu");
  const signature = JSON.stringify(options.map(option => [option[0], option[1], option[4] ?? "", option[5] ?? ""]));
  if (host?.dataset.healthRuntimeActions === signature && host.querySelector(".dashboard-select-menu")) return;
  renderToggleDropdown(
    "health-runtime-action-menu",
    options,
    {
      actionItems: true,
      buttonClass: "dashboard-icon-select-button",
      iconName: "wrench",
      buttonTooltip: "Choose an action",
    });
  if (host) host.dataset.healthRuntimeActions = signature;
}

/** Runs one confirmed runtime update through the shared Health page resource. */
async function runHealthRuntimeUpdate(
  key: HealthRuntimeUpdateKey,
  disabledReason = ""): Promise<void> {
  const definition = healthRuntimeUpdates[key];
  const confirmed = await confirmDashboardAction({
    title: definition.confirmTitle,
    detail: disabledReason || definition.confirmDetail,
    confirmLabel: "Update",
    confirmValue: "update",
    iconName: "wrench",
    tone: "primary",
    canConfirm: disabledReason ? () => false : undefined,
  });
  if (!confirmed) return;
  const resource = state.activePage as PageResource<DashboardRuntimeHealth> | null;
  if (!resource || resource.key !== "health") return;
  runtimeUpdatePending = key;
  renderHealth(resource.data);
  try {
    const result = await postActionJson<DashboardRuntimeUpdateResult>(
      definition.path,
      definition.action);
    if (!result.succeeded) {
      throw new Error(result.message || `${definition.label} failed.`);
    }
    const snapshot = await resource.load();
    if (state.activePage !== resource) return;
    state.dashboardHealth = snapshot;
  }
  catch (error) {
    console.warn(`${definition.label} failed.`, error);
    void confirmDashboardAction({
      title: `${definition.label} failed`,
      detail: error instanceof Error ? error.message : `${definition.label} failed.`,
      confirmLabel: "Close",
      confirmValue: "close",
      hideCancel: true,
    });
  }
  finally {
    runtimeUpdatePending = null;
    if (state.activePage === resource) renderHealth(resource.data);
  }
}
function healthStatusMessage(message: string): string {
  return message.trim().replace(/\s+/g, " ")
    .replace(/[.!?]+\s+(?=[A-Za-z])/g, "; ")
    .replace(/[.!?]+$/, "");
}

/** Uses the same focusable status icon for runtime and connection errors. */
function healthStatusIcon(message: string, className: string, name = "x-circle"): SVGSVGElement {
  const statusIcon = icon(name, className);
  const detail = healthStatusMessage(message);
  statusIcon.removeAttribute("aria-hidden");
  statusIcon.setAttribute("aria-label", detail);
  if (!statusIcon.classList.contains("success")) {
    statusIcon.dataset.tooltip = detail;
    statusIcon.setAttribute("tabindex", "0");
  }
  return statusIcon;
}

/** Existing values keep an icon tooltip; missing values may show a fitting message. */
function healthStatusValue(
  value: string,
  message: string,
  className = "health-schema-status",
  iconClass = "health-schema-status-icon",
  iconName = "x-circle"): HTMLElement {
  const node = el("span", className);
  const statusIcon = healthStatusIcon(message, iconClass, iconName);
  // Match the warning triangle's painted height to the status circle.
  if (iconName === "metric-alert") statusIcon.setAttribute("viewBox", "2.5 2.5 19 19");
  const hasValue = Boolean(value?.trim() && value.trim() !== "-");
  const detail = statusIcon.getAttribute("aria-label")!;
  const text = el("span", hasValue ? "health-status-number" : "health-status-message", hasValue ? value : detail);
  const baseline = el("span", "health-status-baseline");
  baseline.setAttribute("aria-hidden", "true");
  text.append(baseline);
  text.hidden = !hasValue;
  node.classList.add("health-status-with-message");
  if (!hasValue) node.classList.add("health-status-without-value");
  if (hasValue) node.append(text, statusIcon);
  else node.append(statusIcon, text);
  const resize = new ResizeObserver(() => {
    text.hidden = false;
    statusIcon.style.removeProperty("transform");
    const bounds = statusIcon.getBBox();
    const viewBox = statusIcon.viewBox.baseVal;
    const scale = statusIcon.getBoundingClientRect().width / viewBox.width;
    const strokeInset = (bounds.x - viewBox.x) * scale
      - parseFloat(getComputedStyle(statusIcon).strokeWidth) * scale / 2;
    if (!hasValue) node.style.marginLeft = `${-strokeInset}px`;
    healthStatusMeasureContext ??= document.createElement("canvas").getContext("2d");
    if (healthStatusMeasureContext) {
      const style = getComputedStyle(text);
      healthStatusMeasureContext.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
      const metrics = healthStatusMeasureContext.measureText(hasValue ? value : detail);
      const textCenter = baseline.getBoundingClientRect().top
        - (metrics.actualBoundingBoxAscent - metrics.actualBoundingBoxDescent) / 2;
      const iconCenter = statusIcon.getBoundingClientRect().top
        + (bounds.y - viewBox.y + bounds.height / 2) * scale;
      // Balance the warning triangle's wider base.
      const opticalOffset = iconName === "metric-alert" ? -.5 : 0;
      statusIcon.style.transform = `translateY(${textCenter - iconCenter + opticalOffset}px)`;
    }
    if (hasValue) return;
    const gap = parseFloat(getComputedStyle(node).columnGap) || 0;
    let occupied = gap * (node.children.length - 1);
    for (const child of node.children) {
      if (child !== text) occupied += child.getBoundingClientRect().width;
    }
    const fits = node.clientWidth >= occupied + text.getBoundingClientRect().width;
    text.hidden = !fits;
    if (fits) {
      delete statusIcon.dataset.tooltip;
      statusIcon.removeAttribute("tabindex");
      statusIcon.setAttribute("aria-hidden", "true");
    }
    else {
      statusIcon.dataset.tooltip = detail;
      statusIcon.setAttribute("tabindex", "0");
      statusIcon.removeAttribute("aria-hidden");
    }
  });
  resize.observe(node);
  registerDomDisposer(node, () => resize.disconnect());
  return node;
}

function rootDatabaseErrorMessage(snapshot: DashboardRuntimeHealth | null): string {
  return String(snapshot?.rootDatabaseError || "The root database could not be read");
}

/** Provides schema status and database recovery. */
export function catalogSchemaNode(snapshot: DashboardRuntimeHealth | null, storageVersion: unknown) {
  const loaded = snapshot !== null;
  const expectedVersion = String(storageVersion ?? "-");
  const readable = loaded && norm(snapshot?.rootDatabaseState) === "readable";
  if (loaded && !readable) {
    return healthStatusValue(expectedVersion, rootDatabaseErrorMessage(snapshot), "health-schema-status error");
  }
  const node = el("span", "health-schema-status");
  node.append(document.createTextNode(expectedVersion));
  return node;
}
/** Builds one labeled value in the Health information grid. */
export function healthInfoItem(label, value, extraClass = "") {
  const item = el("div", `health-info-item ${extraClass}`.trim());
  const valueNode = el("span", "health-info-value");
  if (value instanceof Node) {
    valueNode.append(value);
  } else {
    valueNode.textContent = value || "-";
  }
  item.append(el("span", "health-info-label", label), valueNode);
  return item;
}
/** Provides the Copilot CLI version/readiness value. */
export function copilotCliVersionNode(
  version,
  ready,
  error,
  managed = true,
  path = null,
  sourceMessage = "") {
  let node: HTMLElement;
  if (ready === false) {
    node = healthStatusValue(version ? String(version) : "", copilotCliErrorMessage(error),
      "health-copilot-cli-version", "health-copilot-cli-status error");
  }
  else {
    node = el("span", "health-copilot-cli-version");
    node.append(document.createTextNode(version ? String(version) : "-"));
  }
  if (ready != null && !managed && String(path ?? "").trim()) {
    node.append(dashboardInfoDot(
      "About Copilot CLI source",
      sourceMessage || "The Copilot CLI comes from PATH and must be updated manually"));
  }
  return node;
}

function copilotCliErrorMessage(error: unknown): string {
  return String(error || "Copilot CLI failed its readiness probe.");
}
/** Builds one copyable path in the Health information grid. */
export function healthInfoPathItem(label, value, pathKind) {
  const item = el("div", "health-info-item health-info-path-item");
  const row = el("span", "dashboard-value-row health-info-path-row");
  const copyLabel = label.toLowerCase().endsWith(" path")
    ? label.toLowerCase()
    : `${label.toLowerCase()} path`;
  const hasValue = Boolean(String(value ?? "").trim());
  const copy = copyValueButton(value, copyLabel, "inline-copy-button dashboard-value-copy health-info-copy");
  const open = openDashboardRuntimePathButton(pathKind, copyLabel);
  if (!hasValue) {
    copy.disabled = true;
    open.disabled = true;
  }
  row.append(
    pathValueInput(value, "dashboard-value target-location-value health-info-path-value"),
    copy,
    open,
  );
  item.append(el("span", "health-info-label", label), row);
  return item;
}
