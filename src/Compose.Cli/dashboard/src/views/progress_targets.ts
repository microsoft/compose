////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/progress_targets.ts
//
//  Abstract:
//      Progress page target rendering, per-target detail, and filter ownership.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { targetPageSizeOptions,targetFilters } from "../constants";
import { el,text } from "../ui/dom";
import {
formatClock,
formatDuration,
formatTime,
titleLabel
} from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import { PageResource } from "../infrastructure/page_resource";
import type { SequencedResourceValue } from "../infrastructure/sequenced_resource";
import { statusPresentationTitle,statusPresentationTone,toneClass } from "../ui/presentation";
import { diffRoute,evidenceRoute,syncEventRoute } from "../routes";
import { activePageSession,state } from "../state";
import {
acceptedTargetPageIndex,
applyTargetFilterValue,
targetApiQuery,
targetRouteStateFromParams
} from "../state/target";
import { cachedTargetProgress,loadCachedTargetPage,loadCachedTargetProgress,warmCachedTargetPage } from "../infrastructure/cache";
import type {
TransformDashboardEventPage,
TransformDashboardTargetPage,
TransformDashboardTargetProgress,
TransformTargetDetail
} from "../types";
import { eventFilterChip } from "./event_presentation";
import {
copyValueButton,
dashboardOpenButton,
pathValueInput
} from "../ui/dashboard";
import { activePageData,bindControl,clearDashboardPanelAvailability,compactFilterDropdownConfig,dashboardLoadFallbackMessage,dashboardRowChevron,detailFacts,detailLinks,div,empty,isMissingDashboardFactValue,lowerInitialLabel,renderDashboardPanelAvailability,renderSelectDropdown,setHidden,showingCountLabel,syncDashboardCollapseButton,syncPagingControlVisibility } from "./view_shared";
/** Loosely typed page resource shape used to read a resource generically across data kinds. */
type ProgressPageResource = PageResource<SequencedResourceValue, SequencedResourceValue>;

/** Rendering toggles for one target's detail node tree. */
interface TargetDetailNodeOptions {
  includeHero?: boolean;
}
/** Starts the current target page through the shared cache before Events completes. */
export function warmProgressTargetPage(): void {
  warmCachedTargetPage(targetApiQuery(state));
}
/** Loads cached cumulative target progress into the active Progress page. */
export function loadProgressTargetProgress(
  resource: ProgressPageResource,
  minimumSequence = 0): Promise<TransformDashboardTargetProgress> {
  return resource.refreshDetail("target-progress", signal =>
    loadCachedTargetProgress(signal), minimumSequence) as Promise<TransformDashboardTargetProgress>;
}

/** Loads one server-paged target outcome window while retaining the previous accepted page. */
export function loadProgressTargetPage(
  resource: ProgressPageResource,
  minimumSequence = 0): Promise<TransformDashboardTargetPage> {
  const query = targetApiQuery(state);
  return loadProgressTargetPageRequest(resource, query, minimumSequence);
}

/** Owns one concrete target page request after identical reads have been coalesced. */
async function loadProgressTargetPageRequest(
  resource: ProgressPageResource,
  query: string,
  minimumSequence: number): Promise<TransformDashboardTargetPage> {
  const session = activePageSession(resource);
  if (session.targetPageRequestSlot) resource.disposeDetail(session.targetPageRequestSlot);
  const requestSlot = `target-page:${++session.targetPageRequestRevision}`;
  session.targetPageRequestSlot = requestSlot;
  session.targetPageLoading = true;
  try {
    const page = await resource.loadDetail(requestSlot, signal =>
      loadCachedTargetPage(query, signal), minimumSequence);
    if (session.targetPageRequestSlot !== requestSlot) return page;
    const previousSlot = session.targetPageSlot;
    session.targetPageSlot = requestSlot;
    session.targetPageRequestSlot = null;
    session.targetPageLoadUnavailable = false;
    if (previousSlot && previousSlot !== requestSlot) resource.disposeDetail(previousSlot);
    return page;
  }
  catch (error) {
    if (session.targetPageRequestSlot === requestSlot) {
      session.targetPageRequestSlot = null;
      if (!PageResource.isCancellation(error)) session.targetPageLoadUnavailable = true;
    }
    throw error;
  }
  finally {
    if (!session.targetPageRequestSlot) session.targetPageLoading = false;
  }
}

/** Loads one target detail only while the Progress page owns the active resource. */
export function loadProgressTarget(
  resource: PageResource<SequencedResourceValue, SequencedResourceValue>,
  targetId: string): Promise<TransformTargetDetail> {
  return resource.loadDetail(targetId, signal =>
    getJson<TransformTargetDetail>(scopedApiPath(`targets/${encodeURIComponent(targetId)}`), signal)) as Promise<TransformTargetDetail>;
}

/** Returns cumulative target progress from page ownership or the current-transform cache. */
export function progressTargetProgressSnapshot(): TransformDashboardTargetProgress | null {
  return state.activePage?.details.get("target-progress") as TransformDashboardTargetProgress | undefined
    ?? cachedTargetProgress();
}

/** Returns the currently accepted server-paged target outcome window. */
export function progressTargetPageSnapshot(): TransformDashboardTargetPage | null {
  const resource = state.activePage;
  if (!resource) return null;
  const slot = activePageSession(resource).targetPageSlot;
  return slot ? resource.details.get(slot) as TransformDashboardTargetPage | undefined ?? null : null;
}

/** Returns whether target outcomes or the event timeline have content to present. */
export function progressWorkbenchHasContent(eventCount: number, targetCount: number): boolean {
  return eventCount > 0 || targetCount > 0;
}

/** Hides the lower Progress workbench until targets or events have been recorded. */
export function syncProgressWorkbenchVisibility(
  eventPage: TransformDashboardEventPage | null = activePageData<TransformDashboardEventPage>(),
  targetProgress: TransformDashboardTargetProgress | null = progressTargetProgressSnapshot(),
  targetPage: TransformDashboardTargetPage | null = progressTargetPageSnapshot()): void {
  const eventCount = Math.max(eventPage?.totalCount ?? 0, eventPage?.events?.length ?? 0);
  const targetCount = Math.max(
    targetProgress?.targetCount ?? 0,
    targetPage?.totalCount ?? 0,
    targetPage?.targets?.length ?? 0);
  const hidden = !progressWorkbenchHasContent(eventCount, targetCount);
  setHidden("target-outcomes-workbench", hidden || !state.userPreferences.showPerTargetOutcomes);
  setHidden("event-timeline-workbench", hidden);
}

/** Reloads target progress and the active target page without touching events. */
export async function reloadProgressTargetResources(minimumSequence = 0): Promise<boolean> {
  const resource = state.activePage;
  if (!resource || resource.key !== "progress" || state.currentView !== "progress") return false;
  if (document.visibilityState !== "visible") return false;
  const requests = [
    loadProgressTargetProgress(resource, minimumSequence),
    loadProgressTargetPage(resource, minimumSequence),
  ];
  const showLoading = progressTargetPageSnapshot() === null;
  if (showLoading) {
    renderDashboardPanelAvailability("progress", [".target-panel"], ["Loading…"], "loading");
  }
  try {
    await Promise.all(requests);
    if (state.activePage !== resource) return false;
    if (showLoading) clearDashboardPanelAvailability("progress", [".target-panel"]);
    renderProgressTargetProgress();
    renderProgressTargets();
    syncProgressWorkbenchVisibility();
    return true;
  } catch (error) {
    if (!PageResource.isCancellation(error)) console.warn("Failed to refresh target outcomes.", error);
    if (state.activePage === resource) {
      if (showLoading) clearDashboardPanelAvailability("progress", [".target-panel"]);
      renderProgressTargets();
      syncProgressWorkbenchVisibility();
    }
    return false;
  }
}

/** Binds target controls owned by the active Progress page. */
export function bindProgressTargetControls(): void {
  bindControl("target-search", "input", event => {
    Object.assign(state, applyTargetFilterValue(
      state,
      "search",
      (event.target as HTMLInputElement | null)?.value));
    renderTargetActiveFilters();
    syncEventRoute();
    window.clearTimeout(state.targetFilterTimer);
    state.targetFilterTimer = window.setTimeout(() => void loadTargetWindow(), 180);
  });
  bindControl("target-load-previous", "click", () => void loadTargetWindow("previous"));
  bindControl("target-load-next", "click", () => void loadTargetWindow("next"));
  bindControl("target-collapse-expanded", "click", collapseExpandedTargets);
}

/** Applies a target status, page, or window control and loads only that target page. */
export function setTargetPageFilter(name: string, value: string): void {
  Object.assign(state, applyTargetFilterValue(state, name, value));
  renderTargetActiveFilters();
  syncEventRoute();
  renderTargetControls(progressTargetPageSnapshot());
  void loadTargetWindow();
}

/** Resets target filters, paging, and expanded target details. */
export function resetProgressTargetPanel(): void {
  window.clearTimeout(state.targetFilterTimer);
  state.targetFilterTimer = null;
  state.targetFilter = "all";
  state.targetSearch = "";
  state.targetPageIndex = 1;
  const resource = state.activePage as ProgressPageResource | null;
  if (resource?.key === "progress") clearTargetPageSelection(resource);
  renderTargetActiveFilters();
  syncEventRoute();
  renderTargetControls(progressTargetPageSnapshot());
  void loadTargetWindow();
}

/** Applies target paging params from the Progress route. */
export function applyTargetRouteParams(params: URLSearchParams): void {
  Object.assign(state, targetRouteStateFromParams(params));
}
/** Loads only the requested target outcome page. */
export async function loadTargetWindow(mode: "replace" | "previous" | "next" = "replace"): Promise<void> {
  const resource = state.activePage;
  if (!resource || resource.key !== "progress" || state.currentView !== "progress") return;
  if (mode === "previous") state.targetPageIndex = Math.max(1, state.targetPageIndex - 1);
  if (mode === "next") state.targetPageIndex += 1;
  clearTargetPageSelection(resource);
  syncEventRoute();
  const pageRequest = loadProgressTargetPage(resource);
  renderDashboardPanelAvailability("progress", [".target-panel"], ["Loading…"], "loading");
  try {
    await pageRequest;
    if (state.activePage !== resource) return;
    clearDashboardPanelAvailability("progress", [".target-panel"]);
    renderProgressTargets();
  }
  catch (error) {
    if (!PageResource.isCancellation(error)) console.warn("Failed to load target outcomes.", error);
    if (state.activePage === resource) {
      clearDashboardPanelAvailability("progress", [".target-panel"]);
      renderProgressTargets();
    }
  }
}

/** Clears page-local target selections before a paging query changes. */
function clearTargetPageSelection(resource: ProgressPageResource): void {
  const session = activePageSession(resource);
  for (const targetId of session.expandedTargetIds) resource.disposeDetail(targetId);
  session.expandedTargetIds.clear();
  if (state.selectedTargetId) resource.disposeDetail(state.selectedTargetId);
  state.selectedTargetId = null;
}

/** One aggregate target-status badge shown in the Progress panel heading. */
export interface ProgressTargetBadge {
  filter: string;
  label: string;
  text: string;
  tone: "error" | "warning" | "info" | "neutral" | "success";
  count: number;
}
/** Returns ordered nonzero target-status badges for an available status snapshot. */
export function progressTargetBadges(snapshot: TransformDashboardTargetProgress | null): ProgressTargetBadge[] {
  if (!snapshot || snapshot.loadPending || snapshot.loadUnavailable) return [];
  const counts = snapshot.targetStatusCounts;
  const completed = Number(counts?.completed ?? 0);
  const failed = Number(counts?.failed ?? 0);
  const canceled = Number(counts?.canceled ?? 0);
  const needsReview = Number(counts?.blocked ?? 0);
  const running = Number(counts?.running ?? 0);
  const queued = Number(counts?.queued ?? 0);
  const pending = Number(counts?.planned ?? 0) + Number(counts?.idle ?? 0);
  const badges: ProgressTargetBadge[] = [
    { filter: "completed", label: "Ready to review targets", text: `Ready to review targets · ${completed}`, tone: "success", count: completed },
    {
      filter: "review",
      label: "Needs review targets",
      text: `Needs review targets · ${needsReview}`,
      tone: "warning",
      count: needsReview,
    },
    { filter: "failed", label: "Failed targets", text: `Failed targets · ${failed}`, tone: "error", count: failed },
    { filter: "canceled", label: "Canceled targets", text: `Canceled targets · ${canceled}`, tone: "error", count: canceled },
    { filter: "running", label: "Running targets", text: `Running targets · ${running}`, tone: "info", count: running },
    { filter: "queued", label: "Queued targets", text: `Queued targets · ${queued}`, tone: "neutral", count: queued },
    { filter: "pending", label: "Pending targets", text: `Pending targets · ${pending}`, tone: "neutral", count: pending },
  ];
  return badges.filter(badge => badge.count > 0);
}
/** Renders cumulative persisted target state between runtime and model transform insights. */
export function renderProgressTargetProgress(
  snapshot: TransformDashboardTargetProgress | null = progressTargetProgressSnapshot()) {
  const section = document.getElementById("target-progress-section");
  const bar = document.getElementById("target-progress-bar");
  const host = document.getElementById("target-status-badges");
  if (!section || !bar || !host) return;
  const badges = progressTargetBadges(snapshot);
  section.hidden = badges.length === 0 || !state.userPreferences.showPerTargetOutcomes;
  const total = Math.max(1, badges.reduce((sum, badge) => sum + badge.count, 0));
  bar.replaceChildren(...badges.map(badge => {
    const segment = el("span", `target-progress-segment ${badge.tone}`);
    segment.style.width = `${badge.count * 100 / total}%`;
    segment.setAttribute("aria-label", `${badge.label}: ${badge.count}`);
    return segment;
  }));
  host.replaceChildren(...badges.map(badge =>
    el("span", `target-status-badge ${badge.tone}`, badge.text)));
}
/** Renders the current server-paged target outcome window. */
export function renderProgressTargets(page: TransformDashboardTargetPage | null = progressTargetPageSnapshot()) {
  const search = document.getElementById("target-search") as HTMLInputElement | null;
  if (search && search.value !== state.targetSearch) search.value = state.targetSearch;
  const targets = page?.targets ?? [];
  const resource = state.activePage;
  const session = resource ? activePageSession(resource) : null;
  const loadUnavailable = Boolean(session?.targetPageLoadUnavailable);
  const loadPending = !page && Boolean(session?.targetPageLoading);
  renderTargetTabs();
  renderTargetControls(page);
  renderTargetActiveFilters();
  if (!session?.targetPageLoading) {
    const acceptedPageIndex = acceptedTargetPageIndex(page?.pageIndex, state.targetPageIndex);
    if (acceptedPageIndex !== state.targetPageIndex) {
      state.targetPageIndex = acceptedPageIndex;
      syncEventRoute();
    }
  }
  const rows = targets;
  pruneExpandedTargets(targets);
  ensureVisibleTarget(rows);
  renderTargetExpansionControls();
  const targetList = document.getElementById("target-list-body");
  const emptyTargetText = loadPending
    ? "Loading…"
    : loadUnavailable
    ? dashboardLoadFallbackMessage
    : "No targets match the current filter.";
  targetList?.replaceChildren(...(rows.length ? rows.map(renderTargetRow) : [empty(emptyTargetText)]));
  updateTargetPanelDetailState();
  text("target-list-foot", showingCountLabel(rows.length, page?.totalCount ?? rows.length, "target"));
  ensureExpandedTargetDetails();
}
/** Ensures visible target for the active page. */
export function ensureVisibleTarget(targets) {
  if (targets.some(target => target.targetId === state.selectedTargetId)) return;
  const previousTargetId = state.selectedTargetId;
  state.selectedTargetId = targets[0]?.targetId ?? null;
  if (previousTargetId && !activePageSession().expandedTargetIds.has(previousTargetId)) {
    state.activePage?.disposeDetail(previousTargetId);
  }
}
/** Renders target tabs in the active dashboard view. */
export function renderTargetTabs() {
  renderSelectDropdown("target-tabs", "target-status", targetFilters, state.targetFilter, compactFilterDropdownConfig(180));
}
/** Renders active Target outcome filters using the shared chip primitive. */
export function renderTargetActiveFilters() {
  const host = document.getElementById("target-active-filters");
  if (!host) return;
  const chips = [];
  if (state.targetFilter !== "all") {
    const label = targetFilters.find(([value]) => value === state.targetFilter)?.[1]
      ?? titleLabel(state.targetFilter);
    chips.push(eventFilterChip("Status", label, () => setTargetPageFilter("status", "all")));
  }
  if (state.targetSearch) {
    chips.push(eventFilterChip("Search", state.targetSearch, () => setTargetPageFilter("search", "")));
  }
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Renders bounded target page controls from the accepted server response. */
export function renderTargetControls(page: TransformDashboardTargetPage | null) {
  const pageCount = Math.max(1, Number(page?.pageCount) || 1);
  renderSelectDropdown(
    "target-page-select",
    "target-page",
    Array.from({ length: pageCount }, (_, index) => {
      const pageNumber = index + 1;
      return [String(pageNumber), `Page ${pageNumber}`];
    }),
    String(Math.min(state.targetPageIndex, pageCount)),
    { buttonLabel: selected => selected?.[1] ?? `Page ${state.targetPageIndex}` },
  );
  renderSelectDropdown(
    "target-window-size",
    "target-window",
    targetPageSizeOptions.map(value => [String(value), String(value)]),
    String(state.targetPageSize),
    { buttonLabel: selected => `Show ${selected?.[1] ?? state.targetPageSize}` },
  );
  const previous = document.getElementById("target-load-previous") as HTMLButtonElement | null;
  if (previous) {
    previous.disabled = !page?.hasPrevious;
    previous.replaceChildren(icon("chevron-left"));
  }
  const next = document.getElementById("target-load-next") as HTMLButtonElement | null;
  if (next) {
    next.disabled = !page?.hasNext;
    next.replaceChildren(icon("chevron-right"));
  }
  syncPagingControlVisibility(
    document.querySelector("#view-progress .target-controls"),
    pageCount,
    page?.totalCount,
    targetPageSizeOptions);
}
/** Renders target expansion controls in the active dashboard view. */
export function renderTargetExpansionControls() {
  const button = document.getElementById("target-collapse-expanded") as HTMLButtonElement | null;
  if (!button) return;
  const count = activePageSession().expandedTargetIds.size;
  button.hidden = false;
  syncDashboardCollapseButton(
    button,
    count,
    "targets",
    "targets",
    "No expanded targets to collapse");
  button.replaceChildren(icon("minimize-2"));
}
/** Removes obsolete entries from expanded targets. */
export function pruneExpandedTargets(targets) {
  const ids = new Set(targets.map(target => String(target.targetId ?? "")));
  for (const targetId of activePageSession().expandedTargetIds) {
    if (!ids.has(targetId)) {
      activePageSession().expandedTargetIds.delete(targetId);
      state.activePage?.disposeDetail(targetId);
    }
  }
}
/** Renders target row in the active dashboard view. */
export function renderTargetRow(target) {
  const expanded = activePageSession().expandedTargetIds.has(target.targetId);
  const rail = targetRowRailTone(target);
  const row = el("div", `dashboard-status-row dashboard-status-row-tone-${rail} target-row${expanded ? " expanded selected" : ""}`);
  row.dataset.targetId = target.targetId;
  const summary = el("div", "dashboard-status-row-summary target-row-summary");
  summary.tabIndex = 0;
  summary.setAttribute("role", "button");
  summary.setAttribute("aria-pressed", String(expanded));
  summary.setAttribute("aria-expanded", String(expanded));
  summary.setAttribute("aria-label", `${expanded ? "Collapse" : "Expand"} target ${target.targetId ?? target.name ?? ""}`);
  summary.addEventListener("click", () => selectTarget(target.targetId));
  summary.addEventListener("keydown", event => {
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      selectTarget(target.targetId);
    }
  });
  const updatedAt = target.activity?.updatedAt ?? target.completedAt ?? target.startedAt;
  summary.append(dashboardRowChevron(expanded));
  summary.append(
    targetRowIconField(target),
    targetRowField("Target", targetCell(target)),
    targetRowField("Latest activity", el("span", "last-activity", target.activity?.summary ?? target.decisionKind ?? "")),
    targetRowField("State", statusDotLabel(targetStatusPresentation(target), target.currentStatus)),
    targetRowField("Updated", el("span", "mono", formatClock(updatedAt))),
  );
  row.append(summary);
  if (expanded) row.append(renderTargetInlineDetail(target));
  return row;
}
/** Returns target row rail tone for the active Status view. */
export function targetRowRailTone(target) {
  return toneClass(statusPresentationTone(targetStatusPresentation(target)));
}
/** Returns target row field for the active Status view. */
export function targetRowField(label, value) {
  const field = el("span", "dashboard-status-row-field target-row-field");
  field.dataset.label = label;
  if (value instanceof Node) field.append(value);
  else field.textContent = String(value ?? "");
  return field;
}
/** Returns target row icon field for the active Status view. */
export function targetRowIconField(target) {
  const field = el("span", "dashboard-status-row-field target-row-field target-row-icon-field");
  field.dataset.label = "Target icon";
  const presentation = targetStatusPresentation(target);
  field.append(iconBadge("target", `target-icon ${toneClass(statusPresentationTone(presentation))}`));
  return field;
}
/** Renders target inline detail in the active dashboard view. */
export function renderTargetInlineDetail(target) {
  const detail = el("div", "dashboard-status-row-detail target-inline-detail");
  detail.dataset.targetDetailId = target.targetId;
  detail.append(...targetDetailNodes(target, { includeHero: false }));
  return detail;
}
/** Updates target panel detail state after a dashboard state change. */
export function updateTargetPanelDetailState() {
  const hasInlineDetail = Boolean(document.querySelector("#target-list-body .target-inline-detail"));
  document.querySelector("#view-progress .layout-2")?.classList.toggle("has-target-inline-detail", hasInlineDetail);
  document.querySelector("#view-progress .target-panel")?.classList.toggle("has-inline-detail", hasInlineDetail);
}
/** Returns target pattern count for the active Status view. */
export function targetPatternCount(target) {
  return Number(
    target.patternCount
    ?? target.appliedPatternCount
    ?? target.completedPatternCount
    ?? 0);
}
/** Returns target issue evidence summary for the active Status view. */
export function targetIssueEvidenceSummary(target) {
  const total = Number(target.issueEvidenceCount ?? 0);
  if (!total) return el("span", "muted", "N/A");
  return el("span", "", `${Number(target.issueEvidenceResolvedCount ?? 0)}/${total}`);
}
/** Provides the backend target status presentation. */
export function targetStatusPresentation(target) {
  return target?.statusPresentation;
}
/** Returns target cell for the active Status view. */
export function targetCell(target) {
  const cell = el("div", "target-cell");
  cell.append(el("strong", "mono", target.targetId ?? target.name ?? "target"));
  return cell;
}
/** Returns target workspace path for the active Status view. */
export function targetWorkspacePath(target) {
  return target.workspaceDirectory
    ?? target.workspaceDisplayPath
    ?? target.workspaceRelativePath
    ?? target.relativePath
    ?? "Workspace path unavailable";
}
/** Returns status dot label for the active Status view. */
export function statusDotLabel(presentation, value = null) {
  const node = el("span", `status-dot-label ${toneClass(statusPresentationTone(presentation))}`);
  node.append(el("span", "", presentation?.label ?? titleLabel(value ?? "unknown")));
  return node;
}
/** Returns target validation table summary for the active Status view. */
export function targetValidationTableSummary(target) {
  const summary = String(target?.lastValidationSummary ?? "").trim();
  const passedFailedMatch = summary.match(/^(\d+)\s+validations?\s+passed(?:,\s+(\d+)\s+failed)?\.?$/i);
  if (passedFailedMatch) {
    const passed = Number(passedFailedMatch[1]);
    const failed = Number(passedFailedMatch[2] ?? target?.failedValidationCount ?? 0);
    return `${passed}/${passed + failed}`;
  }
  const compact = normalizeValidationSummary(summary);
  if (compact && compact !== "none failed") return compact;
  const failed = Number(target?.failedValidationCount ?? 0);
  return failed ? `0/${failed}` : "—";
}
/** Selects target and synchronizes active page state. */
export async function selectTarget(targetId) {
  const wasExpanded = activePageSession().expandedTargetIds.has(targetId);
  if (wasExpanded) {
    activePageSession().expandedTargetIds.delete(targetId);
    state.activePage?.disposeDetail(targetId);
  }
  else activePageSession().expandedTargetIds.add(targetId);
  state.selectedTargetId = targetId;
  renderProgressTargets();
  if (!wasExpanded) await loadTargetDetail(targetId);
}
/** Collapses expanded targets without discarding shared status or event detail slots. */
export function collapseExpandedTargets() {
  for (const targetId of activePageSession().expandedTargetIds) state.activePage?.disposeDetail(targetId);
  activePageSession().expandedTargetIds.clear();
  renderProgressTargets();
}
/** Ensures expanded target details for the active page. */
export function ensureExpandedTargetDetails() {
  for (const targetId of activePageSession().expandedTargetIds) {
    if (!hasLoadedTargetDetail(targetId) && !activePageSession().targetDetailLoadingIds.has(targetId)) void loadTargetDetail(targetId);
  }
}
/** Reports whether has loaded target detail. */
export function hasLoadedTargetDetail(targetId) {
  return state.activePage?.details.has(targetId) ?? false;
}
/** Loads target detail for the active page. */
export async function loadTargetDetail(targetId) {
  if (!targetId) return;
  const resource = state.activePage;
  if (!resource) return;
  const session = activePageSession(resource);
  if (hasLoadedTargetDetail(targetId) || session.targetDetailLoadingIds.has(targetId)) return;
  session.targetDetailLoadingIds.add(targetId);
  try {
    await loadProgressTarget(resource, targetId);
    if (state.activePage === resource
      && (session.expandedTargetIds.has(targetId) || state.selectedTargetId === targetId)) {
      renderProgressTargets();
    }
  } catch (error) {
    if (!PageResource.isCancellation(error)) console.warn(`Failed to load target detail for ${targetId}.`, error);
    if (state.activePage === resource
      && (session.expandedTargetIds.has(targetId) || state.selectedTargetId === targetId)) {
      renderProgressTargets();
    }
  } finally {
    session.targetDetailLoadingIds.delete(targetId);
  }
}
/** Returns target detail id for the active Status view. */
export function targetDetailId(detail) {
  return detail?.targetId ?? detail?.target?.targetId ?? detail?.execution?.targetId ?? null;
}
/** Returns target detail nodes for the active Status view. */
export function targetDetailNodes(target, options: TargetDetailNodeOptions = {}) {
  const detail = state.activePage?.details.get(target.targetId) as TransformTargetDetail | undefined ?? null;
  const detailTarget = detail?.target ?? target;
  const validationText = targetValidationTableSummary(detailTarget);
  const updatedAt = detailTarget.activity?.updatedAt ?? detailTarget.completedAt ?? detailTarget.startedAt;
  const patternCount = targetPatternCount(detailTarget);
  const issueCount = Number(detailTarget.issueEvidenceCount ?? 0);
  const validationCount = detail?.execution?.validationCount;
  const presentation = targetStatusPresentation(detailTarget);
  const decisionOutcome = detailTarget.decisionOutcome
    ?? detail?.execution?.state?.decisionOutcome
    ?? "No decision outcome recorded.";
  const nodes = options.includeHero === false ? [] : [detailHero(detailTarget)];
  nodes.push(detailFacts([
    ["Path", targetPathControl(detailTarget)],
    ["Status", targetDetailStatusLabel(presentation)],
    ["Outcome", targetReasonControl(decisionOutcome)],
    ["Latest activity", detailTarget.activity?.summary ?? detailTarget.decisionKind ?? "-"],
    ["Files changed", detailTarget.changedFileCount ?? 0],
    ["Patterns matched", patternCount || 0],
    ["Issues fixed", targetIssueEvidenceSummary(detailTarget)],
    ["Validations", validationText],
    ["Passes", detailTarget.completedPassCount ?? "-"],
    ["Duration", formatDuration(detailTarget.startedAt, detailTarget.completedAt)],
    ["Started", formatTime(detailTarget.startedAt)],
    ["Finished", detailTarget.completedAt ? formatTime(detailTarget.completedAt) : "not finished"],
    ["Updated", formatClock(updatedAt)],
  ]));
  const links: [string, string, string][] = [];
  const targetId = detailTarget.targetId ?? target.targetId;
  const evidenceOptions = {
    targetFilter: targetId, status: "all", search: "",
    pattern: null, issue: null, validation: null,
  };
  if (Number(detailTarget.changedFileCount ?? 0) > 0) {
    links.push(["file-diff", "View changed files",
      diffRoute({ target: targetId, change: "all", evidence: "all", search: "" })]);
  }
  if (patternCount > 0) links.push(["arrows", "View observed patterns", evidenceRoute({ ...evidenceOptions, type: "pattern" })]);
  if (issueCount > 0) links.push(["metric-alert", "View issues", evidenceRoute({ ...evidenceOptions, type: "issue" })]);
  if (validationCount == null || Number(validationCount) > 0) {
    links.push(["check-circle", "View validations", evidenceRoute({ ...evidenceOptions, type: "validation" })]);
  }
  if (links.length) nodes.push(detailLinks(links));
  return nodes;
}
/** Returns target detail status label for the active Status view. */
export function targetDetailStatusLabel(presentation) {
  const label = lowerInitialLabel(titleLabel(statusPresentationTitle(presentation)));
  return label === "in progress" ? "in-progress" : label;
}
/** Returns detail hero for the active Status view. */
export function detailHero(target) {
  const hero = el("section", "target-hero");
  hero.append(iconBadge("target", "target-icon"));
  hero.append(div([
    el("strong", "mono", target.targetId ?? "target"),
  ]));
  return hero;
}
/** Returns target path control for the active Status view. */
export function targetPathControl(target) {
  const path = targetWorkspacePath(target);
  const pathRow = el("span", "dashboard-value-row target-path-row");
  pathRow.append(
    pathValueInput(path, "dashboard-value target-location-value"),
    copyValueButton(path, "target path", "inline-copy-button dashboard-value-copy"),
  );
  if (target.targetId) {
    pathRow.append(dashboardOpenButton(
      scopedApiPath(`targets/${encodeURIComponent(target.targetId)}/open`),
      "open-target",
      "Open target location with default application",
      "target location"));
  }
  return pathRow;
}
/** Returns target reason control for the active Status view. */
export function targetReasonControl(value) {
  const unavailable = isMissingDashboardFactValue(value);
  const textValue = unavailable ? "N/A" : String(value);
  const reasonRow = el("span", "dashboard-value-row dashboard-reason-row");
  const reasonValue = el("span", `dashboard-value dashboard-reason-value${unavailable ? " muted" : ""}`, textValue);
  reasonRow.append(reasonValue);
  return reasonRow;
}
/** Normalizes validation summary for consistent dashboard matching. */
export function normalizeValidationSummary(value) {
  return String(value ?? "").replace(/\s+\/\s+/g, "/");
}
