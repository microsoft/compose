////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/workspace.ts
//
//  Abstract:
//      Pure workspace selection helpers for the Compose dashboard.
//

import type { TransformCatalogSummary,WorkspaceSummary } from "../types";

/** Minimal transform-selector option shape used by deterministic context sorting. */
export interface TransformContextOption {
  value?: string;
  label?: string;
  group?: string;
  timestamp?: string | number | Date | null;
}

/** Defines the empty dashboard state summary. */
export interface EmptyDashboardContext {
  title: string;
  detail: string | null;
  currentStatus: string;
}

/** Returns whether a registered workspace can be treated as selectable/active. */
export function isAvailableWorkspace(workspace: WorkspaceSummary | null | undefined): boolean {
  const availability = String(workspace?.availability ?? "available").toLowerCase();
  return availability === "available" || availability === "unverified";
}

/** Returns a transform-owned activity timestamp, using workspace activity only when transform metadata is absent. */
export function transformContextTimestamp(
  transform: TransformCatalogSummary | null | undefined,
): string | number | Date | null {
  return transform?.lastOpenedAt ?? transform?.updatedAt ?? transform?.createdAt ?? null;
}

/** Sorts transform selector options by stable group order and newest transform activity within each group. */
export function sortTransformContextOptions<T extends TransformContextOption>(options: T[]): T[] {
  const groupFirstSeen = new Map<string, number>();
  for (const option of options) {
    const group = String(option.group ?? "");
    if (!groupFirstSeen.has(group)) groupFirstSeen.set(group, groupFirstSeen.size);
  }
  return [...options].sort((left, right) => {
    const leftGroup = String(left.group ?? "");
    const rightGroup = String(right.group ?? "");
    return (leftGroup === "Workspaces" ? 1 : 0) - (rightGroup === "Workspaces" ? 1 : 0)
      || (groupFirstSeen.get(leftGroup) ?? 0) - (groupFirstSeen.get(rightGroup) ?? 0)
      || transformContextTimestampValue(right.timestamp) - transformContextTimestampValue(left.timestamp)
      || String(left.label ?? "").localeCompare(String(right.label ?? ""))
      || String(left.value ?? "").localeCompare(String(right.value ?? ""));
  });
}

/** Converts one context timestamp to a sortable millisecond value. */
function transformContextTimestampValue(value: string | number | Date | null | undefined): number {
  if (value == null) return 0;
  const milliseconds = value instanceof Date ? value.getTime() : new Date(value).getTime();
  return Number.isFinite(milliseconds) ? milliseconds : 0;
}

/** Returns the empty dashboard state for missing or unavailable context. */
export function emptyDashboardContext(workspace: WorkspaceSummary | null | undefined, hasWorkspace: boolean): EmptyDashboardContext {
  const unavailable = Boolean(workspace) && !isAvailableWorkspace(workspace);
  return {
    title: unavailable ? "Workspace unavailable" : hasWorkspace ? "No transforms" : "No workspace",
    detail: unavailable ? workspace?.availabilityReason ?? "Unable to load transform data." : null,
    currentStatus: unavailable ? "unavailable" : "idle",
  };
}
