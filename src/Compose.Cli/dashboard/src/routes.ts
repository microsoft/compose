////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      routes.ts
//
//  Abstract:
//      Hash route parsing and construction for the Compose dashboard.
//

import { defaultDashboardView,defaultEventSeverityFilter,defaultEventWindowLimit,defaultTargetPageSize,views } from "./constants";
import { evidenceFileDisplayPath } from "./state/evidence";
import { searchQuery } from "./ui/format";
import { state } from "./state";
import type { DashboardView } from "./types";

/** Identifies the target scoped by an Evidence route. */
interface EvidenceRouteSelection {
  targetId?: string | null;
}

/** Identifies the pattern selected within an Evidence route. */
interface EvidencePatternRouteSelection extends EvidenceRouteSelection {
  patternId?: string | null;
}

/** Identifies the issue selected within an Evidence route. */
interface EvidenceIssueRouteSelection extends EvidenceRouteSelection {
  issueKey?: string | null;
}

/** Identifies the validation entry selected within an Evidence route. */
interface EvidenceValidationRouteSelection extends EvidenceRouteSelection {
  validationId?: string | null;
}

/** Overrides applied when building or updating the Evidence hash route. */
interface EvidenceRouteOverrides {
  pattern?: EvidencePatternRouteSelection | null;
  issue?: EvidenceIssueRouteSelection | null;
  validation?: EvidenceValidationRouteSelection | null;
  returnTo?: DashboardView | null;
  type?: string | null;
  status?: string | null;
  targetFilter?: string | null;
  search?: unknown;
}

/** Identifies the target and file path selected within a Diff route. */
interface DiffRouteFile {
  targetId?: string | null;
  filePath?: string | null;
}

/** Overrides applied when building or updating the Diff hash route. */
interface DiffRouteOverrides {
  file?: DiffRouteFile | null;
  target?: string | null;
  change?: string | null;
  evidence?: string | null;
  search?: unknown;
  returnTo?: "evidence-pattern" | null;
  returnTarget?: string | null;
  returnPattern?: string | null;
}

/** Overrides applied when building or updating the Progress hash route. */
interface ProgressRouteOverrides {
  event?: unknown;
  target?: string | null;
  category?: string | null;
  severity?: string | null;
  kind?: string | null;
  show?: string | number | null;
  page?: string | number | null;
  search?: unknown;
  targetStatus?: string | null;
  targetShow?: string | number | null;
  targetPage?: string | number | null;
  targetSearch?: unknown;
}

/**
 * Dashboard route parsing and construction.
 *
 * The dashboard is static browser code served by the C# process.
 * Home uses the root URL without selection; other views use hash routes.
 */

export function parseHashRoute(): { view: DashboardView; params: URLSearchParams } {
  return parseDashboardHashRoute(location.hash);
}

/** Parses a hash view or the unscoped root Home URL. */
export function parseDashboardHashRoute(hash: unknown): { view: DashboardView; params: URLSearchParams } {
  const raw = String(hash ?? "").replace(/^#/, "");
  if (!raw) return { view: "home", params: new URLSearchParams() };
  const [view = defaultDashboardView, query = ""] = raw.split("?");
  if (!isDashboardView(view)) return { view: defaultDashboardView, params: new URLSearchParams() };
  return { view, params: new URLSearchParams(view === "home" ? "" : query) };
}

/** Builds Evidence routes; explicit null clears the selected entry. */
export function evidenceRoute(overrides: EvidenceRouteOverrides = {}): string {
  const pattern = overrides.pattern !== undefined
    ? overrides.pattern : state.evidenceSelectionKind === "pattern" ? state.evidencePattern : null;
  const issue = overrides.issue !== undefined
    ? overrides.issue : state.evidenceSelectionKind === "issue" ? state.evidenceIssue : null;
  const validation = overrides.validation !== undefined
    ? overrides.validation : state.evidenceSelectionKind === "validation" ? state.evidenceValidation : null;
  const params = new URLSearchParams();
  if (isDashboardView(overrides.returnTo)) params.set("from", overrides.returnTo);
  const type = overrides.type ?? state.evidenceTypeFilter;
  const status = overrides.status ?? state.evidenceStatusFilter;
  const target = overrides.targetFilter ?? state.evidenceTargetFilter;
  const search = searchQuery(overrides.search ?? state.evidenceSearch);
  if (status && status !== "all") params.set("status", status);
  if (type && type !== "all") params.set("type", type);
  if (target && target !== "all") params.set("filterTarget", target);
  if (search) params.set("q", search);
  if (pattern?.targetId && pattern?.patternId) {
    params.set("target", pattern.targetId);
    params.set("pattern", pattern.patternId);
  }
  else if (issue?.targetId && issue?.issueKey) {
    params.set("target", issue.targetId);
    params.set("issue", issue.issueKey);
  }
  else if (validation?.targetId && validation?.validationId) {
    params.set("target", validation.targetId);
    params.set("validation", validation.validationId);
  }
  return routeHash("evidence", params);
}

/** Returns diff route for the active Routes view. */
export function diffRoute(overrides: DiffRouteOverrides = {}): string {
  const selected = overrides.file;
  const target = overrides.target ?? state.diffTargetFilter;
  const change = overrides.change ?? state.diffChangeFilter;
  const evidence = overrides.evidence ?? state.diffEvidenceFilter;
  const search = searchQuery(overrides.search ?? state.diffSearch);
  const params = new URLSearchParams();
  if (target && target !== "all") params.set("target", target);
  if (change && change !== "all") params.set("change", change);
  if (evidence && evidence !== "all") params.set("evidence", evidence);
  if (search) params.set("q", search);
  if (selected?.filePath) {
    if (selected.targetId) params.set("fileTarget", selected.targetId);
    params.set("file", evidenceFileDisplayPath(selected));
  }
  if (overrides.returnTo === "evidence-pattern" && overrides.returnTarget && overrides.returnPattern) {
    params.set("from", "evidence-pattern");
    params.set("returnTarget", String(overrides.returnTarget));
    params.set("returnPattern", String(overrides.returnPattern));
  }
  return routeHash("diff", params);
}

/** Returns progress route for the active Routes view. */
export function progressRoute(overrides: ProgressRouteOverrides = {}): string {
  const eventSequence = Object.prototype.hasOwnProperty.call(overrides, "event")
    ? parseEventSequence(overrides.event)
    : state.eventSequenceFilter;
  const hasExactEvent = eventSequence !== null;
  const target = hasExactEvent ? "all" : overrides.target ?? state.eventTargetFilter;
  const category = hasExactEvent ? "all" : overrides.category ?? state.eventCategoryFilter;
  const severity = hasExactEvent ? "debug+" : overrides.severity ?? state.eventSeverityFilter;
  const kind = hasExactEvent ? "all" : overrides.kind ?? state.eventKindFilter;
  const show = overrides.show ?? state.eventWindowLimit;
  const page = hasExactEvent ? 1 : overrides.page ?? state.eventPageIndex;
  const search = hasExactEvent ? "" : searchQuery(overrides.search ?? state.eventSearch);
  const targetStatus = overrides.targetStatus ?? state.targetFilter;
  const targetShow = overrides.targetShow ?? state.targetPageSize;
  const targetPage = overrides.targetPage ?? state.targetPageIndex;
  const targetSearch = searchQuery(overrides.targetSearch ?? state.targetSearch);
  const params = new URLSearchParams();
  if (target && target !== "all") params.set("target", target);
  if (category && category !== "all") params.set("category", category);
  if (severity && severity !== defaultEventSeverityFilter) params.set("severity", severity);
  if (kind && kind !== "all") params.set("kind", kind);
  if (show && Number(show) !== defaultEventWindowLimit) params.set("show", String(show));
  if (page && Number(page) > 1) params.set("page", String(page));
  if (search) params.set("q", search);
  if (eventSequence != null) params.set("event", String(eventSequence));
  if (targetStatus && targetStatus !== "all") params.set("targetStatus", targetStatus);
  if (targetShow && Number(targetShow) !== defaultTargetPageSize) params.set("targetShow", String(targetShow));
  if (targetPage && Number(targetPage) > 1) params.set("targetPage", String(targetPage));
  if (targetSearch) params.set("targetQ", targetSearch);
  return routeHash("progress", params);
}

/** Builds the root Home URL or a view hash route. */
export function routeHash(view: DashboardView, params = new URLSearchParams()): string {
  if (view === "home") return "/";
  if (view === "health") return `#${view}`;
  const merged = new URLSearchParams(params);
  if (state.selectedWorkspaceId) merged.set("workspace", state.selectedWorkspaceId);
  if (state.selectedTransformId) merged.set("transform", state.selectedTransformId);
  const query = merged.toString();
  return query ? `#${view}?${query}` : `#${view}`;
}

/** Parses event sequence from its serialized representation. */
export function parseEventSequence(value: unknown): number | null {
  const sequence = Number(value);
  return Number.isFinite(sequence) && sequence > 0 ? sequence : null;
}

/** Returns sync event route for the active Routes view. */
export function syncEventRoute(): void {
  if (state.currentView === "progress") history.replaceState(null, "", `/${progressRoute()}`);
}

/** Returns sync current route for the active Routes view. */
export function syncCurrentRoute(): void {
  const route = state.currentView === "progress"
    ? progressRoute()
    : state.currentView === "diff"
      ? diffRoute()
    : state.currentView === "evidence"
      ? evidenceRoute()
      : routeHash(state.currentView);
  history.replaceState(null, "", route.startsWith("#") ? `/${route}` : route);
}

/** Reports whether is dashboard view. */
export function isDashboardView(value: unknown): value is DashboardView {
  return typeof value === "string" && views.includes(value);
}
