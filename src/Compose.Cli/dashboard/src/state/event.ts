////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/event.ts
//
//  Abstract:
//      Pure event view state helpers for the Compose dashboard.
//

import { defaultEventSeverityFilter } from "../constants";
import {
eventCategory,
eventKindFilterValue,
eventSearchText,
eventSeverityMatchesFilter,
parseEventWindowLimit,
} from "../events";
import { searchQuery } from "../ui/format";
import { parseEventSequence } from "../routes";
import type { TransformEvent } from "../types";

/** Events page filters retained in route and application state. */
export interface EventFilterState {
  eventTargetFilter: string;
  eventCategoryFilter: string;
  eventSeverityFilter: string;
  eventKindFilter: string;
  eventWindowLimit: number;
  eventPageIndex: number;
  eventSearch: string;
  eventSequenceFilter?: number | null;
  selectedEventSequence?: number | null;
}

/** Parsed Events route state before it is applied to the page. */
export interface EventRouteState extends EventFilterState {
  eventSequenceFilter: number | null;
  selectedEventSequence: number | null;
  scrollToEventSequence: number | null;
  expandedEventSequences: Set<number>;
}

/** Query values sent to the bounded Events API. */
export interface EventApiQueryOptions {
  limit?: unknown;
  page?: unknown;
  after?: unknown;
  before?: unknown;
}

/** Horizontal geometry used to place an Events dropdown. */
export interface SelectDropdownRect {
  left: number;
  width: number;
}

/** Allowed horizontal range for an Events dropdown. */
export interface SelectDropdownBounds {
  left: number;
  right: number;
}

/** Applies one event filter mutation and returns the next filter state. */
export function applyEventFilterValue(filters: EventFilterState, name: unknown, value: unknown): EventFilterState {
  const next = { ...filters };
  const filterName = String(name ?? "");
  if (filterName === "target") next.eventTargetFilter = String(value || "all");
  if (filterName === "category") next.eventCategoryFilter = String(value || "all");
  if (filterName === "severity") next.eventSeverityFilter = String(value || defaultEventSeverityFilter);
  if (filterName === "kind") next.eventKindFilter = String(value || "all");
  if (filterName === "search") next.eventSearch = String(value ?? "").toLowerCase();
  if (filterName === "window") next.eventWindowLimit = parseEventWindowLimit(value);
  if (filterName === "page") {
    next.eventPageIndex = Math.max(1, Number(value) || 1);
  }
  else {
    next.eventPageIndex = 1;
  }
  return next;
}

/** Applies event route params and returns the next event route state. */
export function eventRouteStateFromParams(params: URLSearchParams): EventRouteState {
  const routeEventSequence = parseEventSequence(params.get("event"));
  const hasExactEvent = routeEventSequence !== null;
  return {
    eventTargetFilter: hasExactEvent ? "all" : params.get("target") || "all",
    eventCategoryFilter: hasExactEvent ? "all" : params.get("category") || "all",
    eventSeverityFilter: hasExactEvent ? "debug+" : params.get("severity") || defaultEventSeverityFilter,
    eventKindFilter: hasExactEvent ? "all" : params.get("kind") || "all",
    eventWindowLimit: parseEventWindowLimit(params.get("show")),
    eventPageIndex: hasExactEvent ? 1 : Math.max(1, Number(params.get("page")) || 1),
    eventSearch: hasExactEvent ? "" : String(params.get("q") ?? "").toLowerCase(),
    eventSequenceFilter: routeEventSequence,
    selectedEventSequence: null,
    scrollToEventSequence: routeEventSequence,
    expandedEventSequences: new Set<number>(),
  };
}

/** Applies the current event filters to an event collection for immediate local rendering. */
export function filterEventsForDisplay(events: TransformEvent[], filters: EventFilterState): TransformEvent[] {
  if (filters.eventSequenceFilter != null) {
    return events.filter(event => event.sequence === filters.eventSequenceFilter);
  }
  const query = searchQuery(filters.eventSearch);
  return events.filter(event => {
    if (filters.eventTargetFilter !== "all" && event.targetId !== filters.eventTargetFilter) return false;
    if (filters.eventCategoryFilter !== "all" && eventCategory(event) !== filters.eventCategoryFilter) return false;
    if (!eventSeverityMatchesFilter(event.severity, filters.eventSeverityFilter)) return false;
    if (filters.eventKindFilter !== "all" && eventKindFilterValue(event) !== filters.eventKindFilter) return false;
    if (query && !eventSearchText(event).includes(query)) return false;
    return true;
  });
}

/** Builds the event API query string from the current event filters. */
export function eventApiQuery(filters: EventFilterState, options: EventApiQueryOptions = {}): string {
  const params = new URLSearchParams();
  const query = searchQuery(filters.eventSearch);
  params.set("limit", String(options.limit ?? filters.eventWindowLimit));
  const page = options.page ?? filters.eventPageIndex;
  if (options.after == null && options.before == null) params.set("page", String(Math.max(1, Number(page) || 1)));
  if (options.after != null) params.set("after", String(Math.max(0, Number(options.after) || 0)));
  if (options.before != null) params.set("before", String(Math.max(0, Number(options.before) || 0)));
  if (filters.eventTargetFilter !== "all") params.set("targetId", filters.eventTargetFilter);
  if (filters.eventCategoryFilter !== "all") params.set("category", filters.eventCategoryFilter);
  if (filters.eventSeverityFilter !== "all") params.set("severity", filters.eventSeverityFilter);
  if (filters.eventKindFilter !== "all") params.set("kind", filters.eventKindFilter);
  if (query) params.set("q", query);
  if (options.after == null && options.before == null && filters.eventSequenceFilter != null) {
    params.set("event", String(filters.eventSequenceFilter));
  }
  return params.toString();
}

/** Adopts a server-clamped page index from an accepted Events response. */
export function acceptedEventPageIndex(pageIndex: unknown, currentPageIndex: number): number {
  const accepted = Number(pageIndex);
  return Number.isInteger(accepted) && accepted > 0 ? accepted : Math.max(1, currentPageIndex);
}

/** Computes the inline style values for a horizontally clamped event dropdown. */
export function selectDropdownLayout(hostRect: SelectDropdownRect, bounds: SelectDropdownBounds, measuredMenuWidth: number) {
  const availableWidth = Math.max(hostRect.width, bounds.right - bounds.left);
  const desiredWidth = Math.max(hostRect.width, measuredMenuWidth);
  const width = Math.min(desiredWidth, availableWidth);
  const viewportLeft = Math.min(Math.max(hostRect.left, bounds.left), bounds.right - width);
  return {
    left: `${Math.round(viewportLeft - hostRect.left)}px`,
    width: `${Math.ceil(width)}px`,
    minWidth: `${Math.ceil(hostRect.width)}px`,
    maxWidth: `${Math.ceil(availableWidth)}px`,
  };
}
