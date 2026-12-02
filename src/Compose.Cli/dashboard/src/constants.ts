////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      constants.ts
//
//  Abstract:
//      Shared constants and filter options for the Compose dashboard.
//

/** Defines the default event window limit. */
export const defaultEventWindowLimit = 250;
/** Defines the default event severity filter. */
export const defaultEventSeverityFilter = "info+";
/** Defines the default target outcome page size. */
export const defaultTargetPageSize = 25;
/** Defines the default dashboard view. */
export const defaultDashboardView = "transform";
/** Defines the delay between visible global Health refreshes. */
export const dashboardHealthRefreshDelayMilliseconds = 30_000;
/** Defines the event window options. */
export const eventWindowOptions = [25, 50, 100, 250, 500, 1000];
/** Defines target outcome page size options. */
export const targetPageSizeOptions = [10, 25, 50, 100];
/** Defines the event severity options. */
export const eventSeverityOptions = [
  ["error", "Error"],
  ["warning+", "Warning+"],
  ["warning", "Warning"],
  ["info+", "Info+"],
  ["info", "Info"],
  ["debug+", "Debug+"],
  ["debug", "Debug"],
];

/** Defines the evidence type options. */
export const evidenceTypeOptions = [
  ["all", "All evidence"],
  ["issue", "Issues"],
  ["pattern", "Patterns"],
  ["validation", "Validations"],
];

/** Defines the views. */
export const views = ["home", "progress", "health", "transform", "review", "evidence", "diff"];

/** Defines the target filters. */
export const targetFilters = [
  ["all", "All statuses"],
  ["failed", "Failed"],
  ["canceled", "Canceled"],
  ["review", "Needs review"],
  ["running", "Running"],
  ["queued", "Queued"],
  ["completed", "Ready to review"],
  ["pending", "Pending"],
];
