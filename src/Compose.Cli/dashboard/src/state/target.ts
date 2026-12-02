////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/target.ts
//
//  Abstract:
//      Pure target outcome paging and route state.
//

import { defaultTargetPageSize,targetPageSizeOptions,targetFilters } from "../constants";
import { searchQuery } from "../ui/format";

/** Target outcome filters retained in route and application state. */
export interface TargetPageState {
  targetFilter: string;
  targetSearch: string;
  targetPageSize: number;
  targetPageIndex: number;
}

/** Applies one target filter mutation and resets paging unless the page itself changed. */
export function applyTargetFilterValue(
  state: TargetPageState,
  name: unknown,
  value: unknown): TargetPageState {
  const next = { ...state };
  const filterName = String(name ?? "");
  if (filterName === "status") next.targetFilter = normalizeTargetFilter(value);
  if (filterName === "search") next.targetSearch = String(value ?? "").trim().toLowerCase();
  if (filterName === "window") next.targetPageSize = parseTargetPageSize(value);
  if (filterName === "page") next.targetPageIndex = Math.max(1, Number(value) || 1);
  else next.targetPageIndex = 1;
  return next;
}

/** Parses target paging state from the Progress hash route. */
export function targetRouteStateFromParams(params: URLSearchParams): TargetPageState {
  return {
    targetFilter: normalizeTargetFilter(params.get("targetStatus")),
    targetSearch: String(params.get("targetQ") ?? "").trim().toLowerCase(),
    targetPageSize: parseTargetPageSize(params.get("targetShow")),
    targetPageIndex: Math.max(1, Number(params.get("targetPage")) || 1),
  };
}

/** Builds the bounded target outcomes API query. */
export function targetApiQuery(state: TargetPageState): string {
  const params = new URLSearchParams();
  const search = searchQuery(state.targetSearch);
  params.set("limit", String(state.targetPageSize));
  params.set("page", String(Math.max(1, state.targetPageIndex)));
  if (state.targetFilter !== "all") params.set("status", state.targetFilter);
  if (search) params.set("q", search);
  return params.toString();
}

/** Adopts a server-clamped target page index. */
export function acceptedTargetPageIndex(pageIndex: unknown, currentPageIndex: number): number {
  const accepted = Number(pageIndex);
  return Number.isInteger(accepted) && accepted > 0 ? accepted : Math.max(1, currentPageIndex);
}

/** Parses a supported target page size. */
export function parseTargetPageSize(value: unknown): number {
  const pageSize = Number(value);
  return targetPageSizeOptions.includes(pageSize) ? pageSize : defaultTargetPageSize;
}

/** Normalizes a target status filter against the dashboard options. */
function normalizeTargetFilter(value: unknown): string {
  const filter = String(value || "all").toLowerCase();
  return targetFilters.some(([id]) => id === filter) ? filter : "all";
}
