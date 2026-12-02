////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/lifecycle.ts
//
//  Abstract:
//      Pure lifecycle decisions shared by dashboard orchestration and behavioral tests.
//

import type { PageResource } from "./page_resource";
import type { SequencedResource,SequencedResourceValue } from "./sequenced_resource";
import type { DashboardView, TransformStatusSnapshot } from "../types";

/** Reports active iteration work from the aggregate status shared by Contract and Review. */
export function transformIterationRunning(status: TransformStatusSnapshot | null | undefined): boolean {
  return status?.currentStatus === "Running";
}

/** Describes the work selected by one compact invalidation. */
export interface DashboardInvalidationPlan {
  /** Whether transform status must reload. */
  reloadStatus: boolean;

  /** Whether the active page must reload. */
  reloadActivePage: boolean;

  /** Whether Progress target details must reload. */
  reloadProgressTargets: boolean;

  /** Whether workspace and transform summaries must reload. */
  refreshCatalog: boolean;
}

/** Selects only the resources affected by a compact invalidation. */
export function dashboardInvalidationPlan(
  resources: Iterable<string>,
  activeRoute: string | null,
  currentView: DashboardView): DashboardInvalidationPlan
{
  const changed = new Set(resources);
  return {
    reloadStatus: changed.has("status"),
    reloadActivePage: Boolean(activeRoute && changed.has(activeRoute))
      || currentView === "diff" && changed.has("changes")
      || currentView === "transform" && changed.has("contract")
      || currentView === "progress" && changed.has("events"),
    reloadProgressTargets: currentView === "progress"
      && (changed.has("status") || changed.has("targets")),
    refreshCatalog: changed.has("catalog"),
  };
}

/** Accepts same-sequence projection refreshes while rejecting older invalidations. */
export function shouldAcceptDashboardInvalidation(currentSequence: number, incomingSequence: number): boolean {
  return incomingSequence >= currentSequence;
}

/** Reports whether one review decision invalidation is newer than the loaded revision. */
export function shouldAcceptReviewDecisionInvalidation(
  currentSourceIterationId: number,
  currentDecisionRevision: number,
  incomingSourceIterationId?: number,
  incomingDecisionRevision?: number): boolean {
  if (incomingSourceIterationId == null || incomingDecisionRevision == null) return true;
  return incomingSourceIterationId > currentSourceIterationId
    || incomingSourceIterationId === currentSourceIterationId
      && incomingDecisionRevision > currentDecisionRevision;
}

/** Aborts and releases browser-owned work when a transform is switched. */
export function abortDashboardWork<
  TStatus extends SequencedResourceValue,
  TPage extends SequencedResourceValue,
  TDetail extends SequencedResourceValue>(
  catalogRequest: AbortController | null,
  statusResource: SequencedResource<TStatus> | null,
  activePage: PageResource<TPage, TDetail> | null): void
{
  catalogRequest?.abort();
  statusResource?.dispose();
  activePage?.dispose();
}

/** Aborts browser-owned requests while retaining accepted page values. */
export function pauseDashboardWork<
  TStatus extends SequencedResourceValue,
  TPage extends SequencedResourceValue,
  TDetail extends SequencedResourceValue>(
  catalogRequest: AbortController | null,
  statusResource: SequencedResource<TStatus> | null,
  activePage: PageResource<TPage, TDetail> | null): void
{
  catalogRequest?.abort();
  statusResource?.pause();
  activePage?.pause();
}

/** Reports whether a visibility transition must retry the bounded catalog request. */
export function shouldRefreshCatalogOnVisibility(visibilityState: string): boolean {
  return visibilityState === "visible";
}
