////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      shell_context.ts
//
//  Abstract:
//      Dashboard shell context option and remote presentation models.
//

import { sortTransformContextOptions,transformContextTimestamp } from "./state/workspace";
import type { TransformContextOption } from "./state/workspace";
import type { DashboardWorkspaceEntry,TransformCatalogSummary,TransformStatusPresentation } from "./types";

/** One selectable or diagnostic transform context entry rendered by the dashboard picker. */
export interface DashboardContextOption extends TransformContextOption {
  value: string;
  label: string;
  workspaceId: string;
  transformId: string;
  origin: string;
  group: string;
  disabled: boolean;
  incompatible: boolean;
  incompatibilityReason?: string;
  unavailable: boolean;
  unavailabilityReason?: string;
  statusPresentation?: TransformStatusPresentation;
  currentStatus?: string;
}

/** Returns the canonical selector value for one workspace transform. */
export function dashboardContextValue(workspaceId: string | null, transformId: string | null): string {
  return workspaceId && transformId ? `workspace:${workspaceId}:${transformId}` : "";
}

/** Identifies catalog entries whose workspace or storage cannot currently be opened. */
export function isUnavailableTransform(transform: TransformCatalogSummary | null | undefined): boolean {
  return Boolean(transform?.isUnavailable)
    || String(transform?.statusPresentation?.state ?? "").toLowerCase() === "unavailable";
}

/** Returns a compact display model for a known git remote URL. */
export function gitRemoteDisplayInfo(value: unknown): { display: string; provider: string | null } {
  const raw = String(value ?? "").trim();
  if (!raw) return { display: "", provider: null };
  const githubSsh = raw.match(/^git@github\.com:(?<owner>[^/]+)\/(?<repo>.+?)(?:\.git)?$/i);
  if (githubSsh?.groups) {
    return {
      display: `${githubSsh.groups.owner}/${githubSsh.groups.repo.replace(/\.git$/i, "")}`,
      provider: "GitHub",
    };
  }
  let url: URL;
  try {
    url = new URL(raw);
  }
  catch {
    return { display: raw, provider: null };
  }
  const host = url.hostname.toLowerCase();
  const parts = url.pathname.split("/").filter(Boolean);
  if (host === "github.com" && parts.length >= 2) {
    return { display: `${parts[0]}/${parts[1].replace(/\.git$/i, "")}`, provider: "GitHub" };
  }
  if (host === "dev.azure.com" && parts.length >= 3 && parts[2].toLowerCase() === "_git") {
    return { display: `${parts[0]}/${parts[1]}/${parts[3] ?? ""}`.replace(/\/$/u, ""), provider: "ADO" };
  }
  if (host.endsWith(".visualstudio.com") && parts.length >= 3 && parts[1].toLowerCase() === "_git") {
    return { display: `${host.split(".")[0]}/${parts[0]}/${parts[2]}`, provider: "ADO" };
  }
  if (host === "ssh.dev.azure.com" && parts.length >= 4 && parts[0].toLowerCase() === "v3") {
    return { display: `${parts[1]}/${parts[2]}/${parts[3]}`, provider: "ADO" };
  }
  return { display: raw, provider: null };
}

/** Distinguishes network URLs and scp-style remotes from local Git origins. */
function isNetworkGitRemote(origin: string): boolean {
  if (/^(?:[a-z]:|file:)/i.test(origin)) return false;
  if (origin.includes("://")) {
    try {
      return Boolean(new URL(origin).hostname);
    }
    catch {
      return false;
    }
  }
  return /^(?:[^/@\\:\s]+@)?(?:\[[^\]]+\]|[^/\\:\s]+):[^:].*$/.test(origin);
}

/** Builds grouped shell selector options without owning orchestration state. */
export function dashboardContextOptions(
  workspaces: DashboardWorkspaceEntry[],
  isIncompatible: (transform: TransformCatalogSummary) => boolean): DashboardContextOption[] {
  const normalOptions: DashboardContextOption[] = [];
  const unavailableOptions: DashboardContextOption[] = [];
  const incompatibleOptions: DashboardContextOption[] = [];
  for (const workspace of workspaces) {
    for (const transform of workspace.transforms ?? []) {
      const workspaceId = workspace.workspace?.workspaceId ?? "";
      const origin = String(workspace.workspace?.primaryRemoteUrl ?? "").trim();
      const unavailable = isUnavailableTransform(transform);
      const incompatible = !unavailable && isIncompatible(transform);
      const option = {
        value: dashboardContextValue(workspaceId, transform.id ?? ""),
        label: String(transform?.name ?? "").trim() || (transform.id ? String(transform.id).slice(0, 8) : "Transform"),
        workspaceId,
        transformId: transform.id ?? "",
        origin,
        group: unavailable ? "Unavailable" : incompatible ? "Incompatible" : isNetworkGitRemote(origin) ? origin : "Workspaces",
        disabled: false,
        incompatible,
        unavailable,
        unavailabilityReason: unavailable
          ? transform.unavailabilityReason
            ?? transform.statusPresentation?.reason
            ?? transform.statusPresentation?.summary
            ?? "This transform is currently unavailable."
          : undefined,
        incompatibilityReason: incompatible
          ? transform.incompatibilityReason
            ?? transform.statusPresentation?.summary
            ?? "This transform is unavailable to the current Compose build."
          : undefined,
        statusPresentation: unavailable
          ? { ...transform.statusPresentation, state: "unavailable", label: "Unavailable transform", tone: "warning" }
          : transform.statusPresentation,
        currentStatus: transform.currentStatus,
        timestamp: transformContextTimestamp(transform),
      };
      (unavailable ? unavailableOptions : incompatible ? incompatibleOptions : normalOptions).push(option);
    }
  }
  return [
    ...sortTransformContextOptions(normalOptions),
    ...sortTransformContextOptions(unavailableOptions),
    ...sortTransformContextOptions(incompatibleOptions),
  ];
}
