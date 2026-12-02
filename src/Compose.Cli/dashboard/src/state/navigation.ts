////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/navigation.ts
//
//  Abstract:
//      Content-based dashboard navigation.
//

import type { DashboardView, TransformDashboardContent } from "../types";

/** Stable navigation order, independent of content and execution mode. */
export const dashboardNavigationOrder: readonly DashboardView[] = [
  "transform", "review", "progress", "diff", "evidence", "health",
];

/** Global pages do not require transform ownership. */
export function isGlobalDashboardView(view: string): view is "health" {
  return view === "health";
}

/** Keeps global pages available; hides only confirmed-empty transform pages. */
export function dashboardVisibleViews(
  content: TransformDashboardContent | null,
  errors: ReadonlyMap<DashboardView, string>,
  loadingView: DashboardView | null = null,
  transformSelected = true): DashboardView[] {
  if (!transformSelected) return ["home", "health"];
  return dashboardNavigationOrder.filter(view =>
    isGlobalDashboardView(view)
      || view === loadingView || errors.has(view)
      || content?.[view] !== false);
}

/** Keeps available pages, otherwise prefers Review content, Contract, Progress, then Health. */
export function dashboardNavigationView(
  requested: DashboardView,
  visible: readonly DashboardView[],
  reviewHasContent: boolean): DashboardView {
  return requested === "home" || visible.includes(requested)
    ? requested
    : reviewHasContent && visible.includes("review") ? "review"
    : visible.includes("transform") ? "transform"
    : visible.includes("progress") ? "progress"
    : visible.includes("home") ? "home"
    : "health";
}
