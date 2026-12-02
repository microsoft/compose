////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/progress.ts
//
//  Abstract:
//      Progress page orchestration: event timeline, iteration insights, and target
//      status composition, plus event paging, filtering, and detail ownership.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { updateDashboardUserPreferences } from "../infrastructure/preferences";
import {
defaultEventSeverityFilter,
defaultEventWindowLimit,
eventSeverityOptions,
eventWindowOptions
} from "../constants";
import { el,replace,text } from "../ui/dom";
import { eventInsightsPresentation } from "../event_insights";
import type { EventInsightActivityItem } from "../event_insights";
import {
acceptedEventPageIndex,
applyEventFilterValue,
eventApiQuery,
eventRouteStateFromParams,
filterEventsForDisplay,
type EventFilterState
} from "../state/event";
import {
eventAttributes,
eventCategory,
eventDisplayLabel,
eventFilterLabel,
eventIcon,
eventIconClass,
eventKindFilterValue,
eventKinds,
eventRailTone,
eventSeverityTone,
isEditToolEventKind,
isSkillEventKind,
isSubagentEventKind,
queueWorkItemDetailValue,
} from "../events";
import {
formatDurationMs,
formatTime,
norm,
shortId,
titleLabel
} from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import { PageResource } from "../infrastructure/page_resource";
import { SupplementalResourceController } from "../infrastructure/supplemental_resource_controller";
import { toneClass } from "../ui/presentation";
import { diffRoute,progressRoute,syncEventRoute } from "../routes";
import { activePageSession,state } from "../state";
import {
cachedEventFacets,
cachedEventInsights,
loadCachedEventFacets,
loadCachedEventInsights
} from "../infrastructure/cache";
import type {
TransformDashboardEventFacets,
TransformDashboardEventInsights,
TransformDashboardEventPage,
TransformDashboardTargetPage,
TransformDashboardTargetProgress,
TransformEventInsights
} from "../types";
import {
copyValueButton,
dashboardOpenButton,
pathValueInput,
previewDashboardStoredTextButton,
previewDashboardTextButton
} from "../ui/dashboard";
import { eventDetailFacts,eventDetailSection,eventFilterChip,eventJsonDisclosure,eventStatusText,firstPresentEventValue,isPresentEventValue,overviewActivityItem } from "./event_presentation";
import { updateScrollHints } from "./layout";
import { cancellationAction } from "./cancellation";
import { iterationRetryAction } from "./iteration_retry";
import { activePageData,activePageModel,bindControl,clearDashboardPanelAvailability,compactFilterDropdownConfig,countLabel,dashboardIterationInProgressAction,dashboardLoadFallbackMessage,dashboardReviewChangesAction,dashboardRowChevron,detailFacts,empty,renderDashboardPanelAvailability,renderSelectDropdown,renderToggleDropdown,renderUnavailableDashboardControls,setHidden,showingCountLabel,syncDashboardCollapseButton,syncPagingControlVisibility,syncTransformTargetFilterVisibility } from "./view_shared";
import {
progressTargetPageSnapshot,
progressTargetProgressSnapshot,
ensureExpandedTargetDetails,
renderProgressTargetProgress,
renderProgressTargets,
syncProgressWorkbenchVisibility
} from "./progress_targets";
/** Union of lazily loaded detail payloads attachable to the Progress page resource. */
type ProgressDetail =
  | TransformDashboardEventFacets
  | TransformDashboardEventInsights
  | TransformDashboardTargetPage
  | TransformDashboardTargetProgress;
/** Page resource type for the Progress view, parameterized over its detail union. */
export type ProgressPageResource = PageResource<TransformDashboardEventPage, ProgressDetail>;
/** Progress subresources have independent invalidation and remain owned by the same page. */
const retainProgressDetail = () => true;
/** Returns the bounded event route for one explicit filter selection. */
function progressEventRoute(filters: EventFilterState): string {
  const query = eventApiQuery(filters);
  return query ? `events?${query}` : "events";
}
/** Creates the Progress page resource with an explicitly selected event query. */
export function createProgressPage(
  filters: EventFilterState): ProgressPageResource {
  const suffix = progressEventRoute(filters);
  return new PageResource("progress", suffix, signal =>
    getJson<TransformDashboardEventPage>(scopedApiPath(suffix), signal),
    retainProgressDetail);
}
/** Loads event control facets without retaining a second event array. */
export function loadEventFacets(
  resource: ProgressPageResource,
  minimumSequence = resource.lastEventSequence): Promise<TransformDashboardEventFacets> {
  return eventFacetsController.load(resource, minimumSequence);
}

/** Loads standalone transform-wide Event Insights under the active Progress owner. */
export function loadEventInsights(
  resource: ProgressPageResource,
  minimumSequence = resource.lastEventSequence): Promise<TransformDashboardEventInsights> {
  return eventInsightsController.load(resource, minimumSequence);
}

/** Which supplemental Progress resources were freshly loaded by one refresh pass. */
export interface ProgressSupplementalLoadResult {
  facets: boolean;
  insights: boolean;
}

/** Coordinates loading, caching, and rendering of transform-wide event facets. */
const eventFacetsController = new SupplementalResourceController<
  ProgressPageResource,
  TransformDashboardEventFacets
>({
  name: "Event facets",
  slot: "facets",
  currentOwner: activeProgressPageResource,
  load: (resource, minimumSequence, slot) =>
    resource.refreshDetail(
      slot,
      signal => loadCachedEventFacets(signal),
      minimumSequence) as Promise<TransformDashboardEventFacets>,
  commit: (resource, value, minimumSequence) => {
    resource.cacheDetail("facets", value, minimumSequence);
  },
  release: (resource, slot) => resource.disposeDetail(slot),
  clearLoading: () => clearDashboardPanelAvailability(
    "progress",
    [".event-stream-panel .dashboard-list-controls"]),
  render: () => renderEvents(activeEventPage()?.events ?? []),
  isCancellation: PageResource.isCancellation,
});

/** Coordinates loading, caching, and rendering of transform-wide Event Insights. */
const eventInsightsController = new SupplementalResourceController<
  ProgressPageResource,
  TransformDashboardEventInsights
>({
  name: "Event Insights",
  slot: "insights",
  currentOwner: activeProgressPageResource,
  load: (resource, minimumSequence, slot) =>
    resource.refreshDetail(
      slot,
      signal => loadCachedEventInsights(signal, minimumSequence),
      minimumSequence) as Promise<TransformDashboardEventInsights>,
  commit: (resource, value, minimumSequence) => {
    resource.cacheDetail("insights", value, minimumSequence);
  },
  release: (resource, slot) => resource.disposeDetail(slot),
  clearLoading: () => clearDashboardPanelAvailability(
    "progress",
    [".event-insights-panel"]),
  render: () => renderEventInsights(activeEventInsights()),
  isCancellation: PageResource.isCancellation,
});

/** Returns the active Progress page resource for supplemental ownership. */
function activeProgressPageResource(): ProgressPageResource | null {
  const resource = state.activePage;
  return state.currentView === "progress" && resource?.key === "progress"
    ? resource as unknown as ProgressPageResource
    : null;
}

/** Cancels queued supplemental retries when Progress ownership changes. */
export function resetProgressSupplementalRefreshes(): void {
  eventFacetsController.reset();
  eventInsightsController.reset();
}

/** Suspends supplemental retries while preserving their newest required sequence. */
export function pauseProgressSupplementalRefreshes(): void {
  eventFacetsController.pause();
  eventInsightsController.pause();
}

/** Resumes supplemental retries after the visible page has reconciled accepted resources. */
export function resumeProgressSupplementalRefreshes(): void {
  eventFacetsController.resume();
  eventInsightsController.resume();
}

/** Loads independent Progress resources without letting one failure block accepted Events. */
export async function loadProgressSupplementalResources(
  resource: ProgressPageResource): Promise<ProgressSupplementalLoadResult> {
  void loadEventInsights(resource).then(() => {
    if (state.activePage !== resource || state.currentView !== "progress") return;
    clearDashboardPanelAvailability("progress", [".event-insights-panel"]);
    renderEventInsights(activeEventInsights());
  }).catch(error => {
    if (PageResource.isCancellation(error)) return;
    console.warn("Failed to load Event Insights.", error);
    refreshProgressEventInsights(resource.lastEventSequence);
  });
  let facetsLoaded = false;
  try {
    await loadEventFacets(resource);
    facetsLoaded = true;
  }
  catch (error) {
    if (PageResource.isCancellation(error)) {
      return { facets: false, insights: resource.details.has("insights") };
    }
    console.warn("Failed to load Event facets.", error);
    refreshProgressEventFacets(resource.lastEventSequence);
  }
  return {
    facets: facetsLoaded,
    insights: resource.details.has("insights"),
  };
}

/** Keeps failed supplemental panels in their existing loading presentation during retry. */
export function renderProgressSupplementalAvailability(
  result: ProgressSupplementalLoadResult): void {
  if (!result.facets) {
    renderUnavailableDashboardControls(
      "progress",
      "Disabled while event filters load",
      [".event-stream-panel .dashboard-list-controls"]);
  }
  if (!result.insights && !activeEventInsights()) {
    renderDashboardPanelAvailability(
      "progress",
      [".event-insights-panel"],
      ["Loading…"],
      "loading");
  }
}

/** Coalesces projection-only Event Insights refreshes without replacing loaded content with Loading. */
export function refreshProgressEventInsights(minimumSequence: number): void {
  eventInsightsController.refresh(minimumSequence);
}

/** Coalesces Event facet retries without replacing loaded content with Loading. */
function refreshProgressEventFacets(minimumSequence: number): void {
  eventFacetsController.refresh(minimumSequence);
}

/** Binds event controls owned by the active Progress page. */
export function bindEventsControls(): void {
  bindControl("event-search", "input", event =>
    setEventFilter("search", (event.target as HTMLInputElement | null)?.value));
  bindControl("event-load-older", "click", () => void loadEventWindow("older"));
  bindControl("event-load-newer", "click", () => void loadEventWindow("newer"));
  bindControl("event-collapse-expanded", "click", () => {
    activePageSession().expandedEventSequences.clear();
    renderEvents(activeEventPage()?.events ?? []);
  });
}
/** Returns the bounded active Progress event page. */
export function activeEventPage(): TransformDashboardEventPage | null {
  return state.currentView === "progress" ? activePageData<TransformDashboardEventPage>() : null;
}
/** Returns facets retained in the active Progress resource detail slot. */
export function activeEventFacets(): TransformDashboardEventFacets | null {
  return state.activePage?.details.get("facets") as TransformDashboardEventFacets | null
    ?? cachedEventFacets();
}
/** Returns transform-wide insights retained by the active Progress resource or shared cache. */
export function activeEventInsights(): TransformEventInsights | null {
  const owned = state.activePage?.details.get("insights") as TransformDashboardEventInsights | undefined;
  return owned?.insights ?? cachedEventInsights()?.insights ?? null;
}
/** Paints cached Progress chrome before the bounded timeline request finishes. */
export function renderCachedProgressResources(): void {
  renderEventInsights(activeEventInsights());
  renderEventControls(activeEventFacets());
  renderProgressTargetProgress(progressTargetProgressSnapshot());
  if (state.activePage?.key === "progress") renderProgressTargets(progressTargetPageSnapshot());
  syncProgressWorkbenchVisibility(activeEventPage());
}
/** Renders the composed Progress page: iteration insights, event timeline, and target status. */
export function renderProgress(page: TransformDashboardEventPage | null): void {
  renderEvents(page?.events ?? []);
  renderProgressTargetProgress(progressTargetProgressSnapshot());
  renderProgressTargets(progressTargetPageSnapshot());
  syncProgressWorkbenchVisibility(page);
}
/** Loads another bounded event window without replacing sibling Progress resources. */
export async function loadEventWindow(mode = "replace"): Promise<void> {
  const resource = activeProgressPageResource();
  if (!resource) return;
  window.clearTimeout(state.eventFilterTimer);
  state.eventFilterTimer = null;
  if (mode === "older") {
    state.eventPageIndex += 1;
    state.eventSequenceFilter = null;
    state.selectedEventSequence = null;
  }
  else if (mode === "newer") {
    state.eventPageIndex = Math.max(1, state.eventPageIndex - 1);
    state.eventSequenceFilter = null;
    state.selectedEventSequence = null;
  }
  renderDashboardPanelAvailability("progress", [".event-stream-panel"], ["Loading…"], "loading", true);
  const route = progressEventRoute(state);
  const request = resource.loadRoute(route, signal =>
    getJson<TransformDashboardEventPage>(scopedApiPath(route), signal));
  const requestRevision = resource.revision;
  try {
    await request;
    if (state.activePage !== resource || resource.revision !== requestRevision) return;
    const supplemental = await loadProgressSupplementalResources(resource);
    if (state.activePage !== resource || resource.revision !== requestRevision) return;
    ensureExpandedTargetDetails();
    clearDashboardPanelAvailability("progress", [".event-stream-panel"]);
    renderEvents(resource.data?.events ?? []);
    renderProgressSupplementalAvailability(supplemental);
    syncProgressWorkbenchVisibility(resource.data);
  }
  catch (error) {
    if (state.activePage !== resource
      || resource.revision !== requestRevision
      || PageResource.isCancellation(error)) return;
    console.warn("Failed to load events.", error);
    const message = error instanceof Error && error.message.trim()
      ? error.message
      : dashboardLoadFallbackMessage;
    renderDashboardPanelAvailability("progress", [".event-stream-panel"], [message], "error");
    return;
  }
  syncEventRoute();
}
/** Renders events in the active dashboard view. */
export function renderEvents(events) {
  const resource = activeProgressPageResource();
  if (resource && (resource.isLoading
    || resource.needsRefresh
    || state.eventFilterTimer !== null)) return;
  const allEvents = Array.isArray(events) ? events : [];
  const page = activeEventPage();
  const acceptedPageIndex = acceptedEventPageIndex(page?.pageIndex, state.eventPageIndex);
  if (acceptedPageIndex !== state.eventPageIndex) {
    state.eventPageIndex = acceptedPageIndex;
    syncEventRoute();
  }
  renderEventInsights(activeEventInsights());
  renderEventControls(activeEventFacets());
  const sortedEvents = allEvents.slice().sort((left, right) => (right.sequence ?? 0) - (left.sequence ?? 0));
  const visibleEvents = filterEventsForDisplay(sortedEvents, state);
  const eventResultCount = Math.max(page?.totalCount ?? 0, visibleEvents.length);
  const knownEventCount = Math.max(
    activeEventFacets()?.totalCount ?? 0,
    eventResultCount,
    allEvents.length);
  const routedSequence = state.scrollToEventSequence;
  if (routedSequence != null
    && routedSequence === state.eventSequenceFilter
    && visibleEvents.some(event => event.sequence === routedSequence)) {
    activePageSession().expandedEventSequences.add(routedSequence);
  }
  pruneExpandedEvents(visibleEvents);
  ensureSelectedEvent(visibleEvents);
  renderEventTotalBadge();
  renderEventPagingControls();
  renderEventExpansionControls();
  text("event-list-foot", showingCountLabel(visibleEvents.length, knownEventCount, "event"));
  updateEventSequenceColumnWidth(visibleEvents);
  replace("event-list", visibleEvents.length ? visibleEvents.map(renderEventRow) : [renderEventEmptyState(knownEventCount)]);
  renderEventActiveFilters();
  scrollRoutedEventIntoView();
  requestAnimationFrame(updateScrollHints);
}
/** Updates Progress options and actions independently of insight loading and timeline filters. */
export function renderProgressActions(): void {
  const options = document.getElementById("progress-options") ?? el("div", "dashboard-select");
  options.id = "progress-options";
  options.setAttribute("aria-label", "Customize the progress view");
  const action = dashboardReviewChangesAction();
  const cancellation = cancellationAction(renderProgressActions);
  const retry = iterationRetryAction(renderProgressActions);
  const running = transformIterationRunning(state.statusResource?.data)
    ? dashboardIterationInProgressAction(scrollProgressTimelineIntoView) : null;
  const actions = [running, action, cancellation, retry, options].filter((value): value is HTMLElement => value !== null);
  replace("event-insights-review-action", actions);
  setHidden("event-insights-review-action", false);
  renderToggleDropdown("progress-options", [
    [
      "per-target-outcomes",
      "Show per-target outcomes",
      state.userPreferences.showPerTargetOutcomes,
      checked => void updateDashboardUserPreferences({ showPerTargetOutcomes: checked }, () => {
        if (state.currentView !== "progress") return;
        renderProgressTargetProgress();
        syncProgressWorkbenchVisibility();
        renderProgressActions();
      }),
    ],
  ], {
    buttonVariant: "summary-pill",
    buttonTooltip: "Customize the progress view",
    iconName: "ellipsis-horizontal",
  });
}

/** Renders transform-wide insights with latest-iteration context independently of timeline filters. */
export function renderEventInsights(insights) {
  renderProgressActions();
  if (!insights) {
    renderEventAlertSummary(null);
    renderTargetActivity([]);
    replace("event-insights-content", [empty("No insights available yet.")]);
    setHidden("event-insights-model-section", true);
    return;
  }
  const presentation = eventInsightsPresentation(insights);
  renderEventAlertSummary(presentation);
  renderTargetActivity(presentation.targetActivity);
  const metrics = el("div", "event-insights-metrics");
  metrics.append(...presentation.metrics.map(metric => eventInsightMetric(metric.label, metric.value, metric.detail)));
  const phaseSection = el("div", "event-insights-phases");
  const phaseBar = el("div", "event-insights-phase-bar");
  const phases = presentation.phases.filter(phase => phase.durationMs > 0);
  if (phases.length) {
    for (const phase of phases) {
      const segment = el("span", `event-insights-phase-segment event-insights-phase-${phase.key}`);
      segment.style.width = `${phase.share}%`;
      segment.setAttribute("aria-label", `${phase.label}: ${phase.duration}`);
      phaseBar.append(segment);
    }
  } else {
    phaseBar.setAttribute("aria-label", "No phase timing yet");
  }
  const legend = el("div", "event-insights-phase-legend");
  for (const phase of phases) {
    legend.append(el("span", `event-insights-phase-key event-insights-phase-${phase.key}`, `${phase.label} · ${phase.duration}`));
  }
  phaseSection.append(phaseBar, legend);
  const activity = el("div", "overview-activity");
  for (const item of presentation.activity) {
    const changeHref = item.label === "Files changed"
      ? diffRoute({ target: "all", change: "all", evidence: "all", search: "", file: null })
      : null;
    const eventHref = eventInsightTimelineRoute(item.label);
    const node = overviewActivityItem(item.label, item.value, changeHref ?? eventHref);
    if (eventHref) bindTimelineActivityLink(node);
    if (item.added || item.removed) {
      node.append(
        el("strong", "mono event-insights-projection-added", item.added ?? "+0"),
        el("strong", "mono event-insights-projection-removed", item.removed ?? "\u22120"),
      );
    }
    activity.append(node);
  }
  replace("event-insights-content", [metrics, phaseSection, activity]);
  setHidden("event-insights-model-section", !presentation.models.length);
  const modelRows = [];
  if (presentation.models.length) {
    const header = el("div", "event-insights-model-table-head");
    const reasoningHeader = el("span", "event-insights-model-reasoning", "Reasoning");
    header.append(
      el("span", "", "Model"),
      reasoningHeader,
      el("span", "", "Calls"),
      el("span", "", "Time"),
      el("span", "", "Tokens"),
      el("span", "", "AI Credits"),
    );
    modelRows.push(header);
    for (const model of presentation.models) {
      const row = el("div", "event-insights-model-row");
      const reasoning = el(
        "strong",
        "event-insights-model-name event-insights-model-reasoning mono",
        model.reasoning ?? "\u2014");
      row.append(
        el("strong", "event-insights-model-name mono", model.model),
        reasoning,
        el("span", "event-insights-model-value mono", model.calls),
        el("span", "event-insights-model-value mono", model.duration),
        el("span", "event-insights-model-value mono", model.tokens),
        el("span", "event-insights-model-value mono", model.aiCredits),
      );
      modelRows.push(row);
    }
  }
  replace("event-insights-model-content", modelRows);
  replace("event-insights-model-meta", presentation.modelMeta.map(item => {
    const eventHref = eventInsightTimelineRoute(item.label);
    const meta = overviewActivityItem(item.label, item.value, eventHref);
    if (eventHref) bindTimelineActivityLink(meta);
    if (item.suffix) {
      meta.append(
        el("span", "event-insights-model-meta-separator", "\u00b7"),
        el("strong", "mono", item.suffix),
      );
    }
    return meta;
  }));
}

/** Renders transform-wide activity under the target progress summary. */
function renderTargetActivity(items: EventInsightActivityItem[]): void {
  const host = document.getElementById("target-activity");
  if (!host) return;
  host.replaceChildren();
  if (!items.length) {
    host.hidden = true;
    return;
  }
  host.hidden = false;
  for (const item of items) {
    const node = overviewActivityItem(item.label, item.value, eventInsightTimelineRoute(item.label));
    if (item.valueParts) {
      const value = el("span", "event-insights-selection-value");
      value.append(
        el("strong", "mono", item.valueParts[0]),
        el("span", "event-insights-selection-separator", item.valueParts[1]),
        el("strong", "mono", item.valueParts[2]),
        el("span", "event-insights-selection-separator", "targets"));
      node.lastElementChild?.replaceWith(value);
    }
    bindTimelineActivityLink(node);
    host.append(node);
  }
}

/** Returns the filtered Event timeline route for one activity badge. */
export function eventInsightTimelineRoute(label: string): string | null {
  const filters: Record<string, { category: string; kind: string; severity: string }> = {
    "Iterations": { category: "all", kind: "iteration", severity: defaultEventSeverityFilter },
    "Executions": { category: "execution", kind: "execution", severity: defaultEventSeverityFilter },
    "Passes": { category: "execution", kind: "pass", severity: defaultEventSeverityFilter },
    "Validations": { category: "evidence", kind: "validation", severity: "debug+" },
    "Assistant turns": { category: "agents", kind: "assistant", severity: "debug+" },
    "Prompts sent": { category: "agents", kind: "prompt", severity: "debug+" },
    "Subagents launched": { category: "agents", kind: "subagent", severity: defaultEventSeverityFilter },
    "Skills invoked": { category: "agents", kind: "skill", severity: defaultEventSeverityFilter },
    "Tools called": { category: "agents", kind: "tool", severity: "debug+" },
    "MCP tools called": { category: "agents", kind: "mcp", severity: "debug+" },
  };
  const filter = filters[label];
  return filter ? progressRoute({
    event: null,
    target: "all",
    category: filter.category,
    severity: filter.severity,
    kind: filter.kind,
    search: "",
    page: 1,
  }) : null;
}

/** Scrolls an Event Insights activity link to its filtered timeline after routing. */
function bindTimelineActivityLink(link: HTMLElement): void {
  link.addEventListener("click", scrollProgressTimelineIntoView);
}
/** Scrolls to the Event timeline after pending route and layout updates. */
function scrollProgressTimelineIntoView(): void {
  requestAnimationFrame(() => requestAnimationFrame(() =>
    document.querySelector(".event-stream-panel")?.scrollIntoView({ block: "start" })));
}
/** Renders nonzero warning and error chips before the event range. */
export function renderEventAlertSummary(presentation) {
  const summary = document.getElementById("event-alert-summary");
  if (!summary) return;
  const alerts = (presentation?.alerts ?? []).map(alert => {
    const [value, label] = String(alert.label).split(/\s+/, 2);
    const button = el(
      "button",
      `dashboard-summary-pill ${toneClass(alert.tone)} dashboard-summary-filter event-alert-${alert.tone}`);
    button.append(
      el("strong", "dashboard-summary-pill-value", value),
      el("span", "dashboard-summary-pill-label", label));
    button.type = "button";
    button.title = `Show only ${alert.tone} events`;
    button.setAttribute("aria-label", button.title);
    button.setAttribute("aria-pressed", String(state.eventSeverityFilter === alert.tone));
    button.addEventListener("click", () => setEventFilter("severity", alert.tone));
    return button;
  });
  summary.hidden = alerts.length === 0;
  summary.replaceChildren(...alerts);
}
/** Builds one Event Insights headline metric. */
export function eventInsightMetric(label, value, detail = "") {
  const metric = el("div", "insight-metric");
  metric.append(el("span", "insight-metric-label", label), el("strong", "insight-metric-value mono", value));
  if (detail) {
    const detailNode = el("span", "insight-metric-detail", detail);
    metric.append(detailNode);
  }
  return metric;
}
/** Updates event sequence column width after a dashboard state change. */
export function updateEventSequenceColumnWidth(events) {
  const list = document.getElementById("event-list");
  if (!list) return;
  const maxDigits = Math.max(1, ...events.map(event => String(event.sequence ?? "?").length));
  list.style.setProperty("--event-sequence-width", `calc(${maxDigits + 1}ch + 8px)`);
}
/** Returns scroll routed event into view for the active Events view. */
export function scrollRoutedEventIntoView() {
  const sequence = state.scrollToEventSequence;
  if (sequence == null) return;
  const row = [...document.querySelectorAll<HTMLElement>(".event-card")]
    .find(card => card.dataset.eventSequence === String(sequence));
  if (!row) return;
  state.scrollToEventSequence = null;
  requestAnimationFrame(() => row.scrollIntoView({ block: "center" }));
}
/** Renders event paging controls in the active dashboard view. */
export function renderEventPagingControls() {
  const eventPage = activeEventPage();
  const events = eventPage?.events ?? [];
  const pageCount = eventPageCount();
  renderSelectDropdown(
    "event-page-select",
    "page",
    Array.from({ length: pageCount }, (_, index) => {
      const page = index + 1;
      return [String(page), `Page ${page}`];
    }),
    String(Math.min(state.eventPageIndex, pageCount)),
    { buttonLabel: selected => selected?.[1] ?? `Page ${state.eventPageIndex}` },
  );
  const loadOlder = document.getElementById("event-load-older") as HTMLButtonElement | null;
  if (loadOlder) {
    loadOlder.disabled = !eventPage?.hasOlder || !events.length;
    loadOlder.title = `Load ${state.eventWindowLimit} older events`;
    loadOlder.setAttribute("aria-label", loadOlder.title);
    loadOlder.replaceChildren(icon("chevron-left"));
  }
  /** Returns the number of bounded server pages for the active event filters. */
  function eventPageCount() {
    const count = Number(eventPage?.totalCount) || events.length || 0;
    return Math.max(1, Math.ceil(count / state.eventWindowLimit));
  }
  const loadNewer = document.getElementById("event-load-newer") as HTMLButtonElement | null;
  if (loadNewer) {
    loadNewer.disabled = !eventPage?.hasNewer || !events.length;
    loadNewer.title = `Load ${state.eventWindowLimit} newer events`;
    loadNewer.setAttribute("aria-label", loadNewer.title);
    loadNewer.replaceChildren(icon("chevron-right"));
  }
  syncPagingControlVisibility(
    document.querySelector("#view-progress .event-controls"),
    pageCount,
    eventPage?.totalCount ?? events.length,
    eventWindowOptions);
}
/** Renders event expansion controls in the active dashboard view. */
export function renderEventExpansionControls() {
  const collapse = document.getElementById("event-collapse-expanded") as HTMLButtonElement | null;
  if (!collapse) return;
  collapse.hidden = false;
  const count = activePageSession().expandedEventSequences.size;
  syncDashboardCollapseButton(collapse, count, "events", "events");
  collapse.replaceChildren(icon("minimize-2"));
}
/** Renders Events filters from count-only facet metadata. */
export function renderEventControls(facets: TransformDashboardEventFacets | null) {
  syncTransformTargetFilterVisibility(
    "event-target-filter",
    () => { state.eventTargetFilter = "all"; });
  const search = document.getElementById("event-search") as HTMLInputElement | null;
  if (search && search.value !== state.eventSearch) search.value = state.eventSearch;
  renderSelectDropdown(
    "event-window-size",
    "window",
    eventWindowOptions.map(value => [String(value), String(value)]),
    String(state.eventWindowLimit),
    { buttonLabel: selected => `Show ${selected?.[1] ?? state.eventWindowLimit}` },
  );
  const targets = (facets?.targets ?? []).map(facet => facet.value);
  const targetOptions = [["all", "All targets"], ...targets.map(targetId => [targetId, targetId])];
  if (state.eventTargetFilter !== "all" && !targets.includes(state.eventTargetFilter)) targetOptions.push([state.eventTargetFilter, state.eventTargetFilter]);
  renderSelectDropdown("event-target-filter", "target", targetOptions, state.eventTargetFilter, compactFilterDropdownConfig(280));
  const categories = [["all", "All categories"], ...(facets?.categories ?? [])
    .map(facet => [facet.value, titleLabel(facet.value)] as [string, string])];
  if (state.eventCategoryFilter !== "all" && !categories.some(([value]) => value === state.eventCategoryFilter)) {
    categories.push([state.eventCategoryFilter, titleLabel(state.eventCategoryFilter)]);
  }
  renderSelectDropdown("event-category-filter", "category", categories, state.eventCategoryFilter, compactFilterDropdownConfig(180));
  renderSelectDropdown("event-severity-filter", "severity", eventSeverityOptions, state.eventSeverityFilter, compactFilterDropdownConfig(140));
  const kinds = [...new Set((facets?.kinds ?? []).map(facet => eventKindFilterValue({ kind: facet.value })))]
    .sort()
    .map(value => [value, eventFilterLabel(value)] as [string, string]);
  const kindOptions = [["all", "All kinds"], ...kinds];
  if (state.eventKindFilter !== "all" && !kinds.some(([value]) => value === state.eventKindFilter)) {
    kindOptions.push([state.eventKindFilter, eventFilterLabel(state.eventKindFilter)]);
  }
  renderSelectDropdown("event-kind-filter", "kind", kindOptions, state.eventKindFilter, compactFilterDropdownConfig(160));
}
/** Renders event active filters in the active dashboard view. */
export function renderEventActiveFilters() {
  const host = document.getElementById("dashboard-active-filters");
  if (!host) return;
  const chips = [];
  if (state.eventSequenceFilter != null) {
    chips.push(eventFilterChip(
      "Event",
      `#${state.eventSequenceFilter}`,
      resetEventTimelinePanel));
  }
  else {
    if (state.eventTargetFilter !== "all") chips.push(eventFilterChip("Target", state.eventTargetFilter, () => setEventFilter("target", "all")));
    if (state.eventCategoryFilter !== "all") chips.push(eventFilterChip("Category", eventFilterLabel(state.eventCategoryFilter), () => setEventFilter("category", "all")));
    if (state.eventSeverityFilter !== defaultEventSeverityFilter) chips.push(eventFilterChip("Severity", eventFilterLabel(state.eventSeverityFilter), () => setEventFilter("severity", defaultEventSeverityFilter)));
    if (state.eventKindFilter !== "all") chips.push(eventFilterChip("Kind", eventFilterLabel(state.eventKindFilter), () => setEventFilter("kind", "all")));
    if (state.eventSearch) chips.push(eventFilterChip("Search", state.eventSearch, () => setEventFilter("search", "")));
  }
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Clears the hidden exact-event filter and restores the default timeline. */
export function resetEventTimelinePanel(): void {
  state.eventTargetFilter = "all";
  state.eventCategoryFilter = "all";
  state.eventSeverityFilter = defaultEventSeverityFilter;
  state.eventKindFilter = "all";
  state.eventWindowLimit = defaultEventWindowLimit;
  state.eventPageIndex = 1;
  state.eventSearch = "";
  state.eventSequenceFilter = null;
  state.selectedEventSequence = null;
  state.scrollToEventSequence = null;
  activePageSession().expandedEventSequences.clear();
  syncEventRoute();
  void loadEventWindow();
}
/** Updates event filter for the active dashboard view. */
export function setEventFilter(name, value) {
  Object.assign(state, applyEventFilterValue(state, name, value));
  state.eventSequenceFilter = null;
  state.selectedEventSequence = null;
  activePageSession().expandedEventSequences.clear();
  syncEventRoute();
  if (activePageModel()) {
    renderEventControls(activeEventFacets());
    renderEventActiveFilters();
    window.clearTimeout(state.eventFilterTimer);
    const resource = state.activePage;
    state.eventFilterTimer = window.setTimeout(() => {
      state.eventFilterTimer = null;
      if (state.activePage === resource) void loadEventWindow("replace");
    }, name === "search" ? 180 : 0);
  }
}
/** Removes obsolete entries from expanded events. */
export function pruneExpandedEvents(events) {
  const visible = new Set(events.map(event => event.sequence).filter(sequence => sequence != null));
  for (const sequence of activePageSession().expandedEventSequences) {
    if (!visible.has(sequence)) activePageSession().expandedEventSequences.delete(sequence);
  }
}
/** Ensures selected event for the active page. */
export function ensureSelectedEvent(events) {
  if (events.some(event => event.sequence === state.selectedEventSequence)) return;
  if (state.selectedEventSequence == null) state.selectedEventSequence = events[0]?.sequence ?? null;
}
/** Renders event empty state in the active dashboard view. */
export function renderEventEmptyState(totalCount) {
  if (totalCount > 0) return empty("No events match the current filters.");
  return empty("No events available yet.");
}
/** Renders event row in the active dashboard view. */
export function renderEventRow(event) {
  const tone = eventSeverityTone(event);
  const rail = eventRailTone(event);
  const category = eventCategory(event);
  const sequence = event.sequence;
  const expanded = sequence != null && activePageSession().expandedEventSequences.has(sequence);
  const detailId = sequence != null ? `dashboard-status-row-detail-content-${sequence}` : "";
  const row = el("div", `dashboard-status-row dashboard-status-row-tone-${rail} event-card event-${category} ${toneClass(tone)}${expanded ? " expanded selected" : ""}`);
  if (sequence != null) row.dataset.eventSequence = String(sequence);
  const summaryText = eventPrimaryText(event);
  const summary = el("div", "dashboard-status-row-summary event-row event-row-summary event-row-inline");
  summary.tabIndex = 0;
  summary.setAttribute("role", "button");
  summary.setAttribute("aria-expanded", String(expanded));
  if (detailId) summary.setAttribute("aria-controls", detailId);
  summary.setAttribute("aria-label", `${expanded ? "Collapse" : "Expand"} event ${sequence ?? ""}`);
  summary.addEventListener("click", () => activateEvent(event));
  summary.addEventListener("keydown", eventKey => {
    if (eventKey.key === "Enter" || eventKey.key === " ") {
      eventKey.preventDefault();
      activateEvent(event);
    }
  });
  summary.append(dashboardRowChevron(expanded));
  summary.append(
    el("span", "event-sequence", `#${event.sequence ?? "?"}`),
    iconBadge(eventIcon(event), eventIconClass(event, `event-${category}`)),
    el("span", "event-type", eventDisplayLabel(event)),
    summaryText ? el("span", "event-summary", eventCompactSummary(summaryText)) : el("span", "event-summary subtle", "No summary"),
    el("span", "event-row-time mono", eventShortTime(event.timestamp)),
  );
  row.append(summary);
  if (expanded) row.append(renderEventDetail(event, detailId));
  return row;
}
/** Returns activate event for the active Events view. */
export function activateEvent(event) {
  const sequence = event?.sequence;
  if (sequence == null) return;
  state.selectedEventSequence = sequence;
  if (activePageSession().expandedEventSequences.has(sequence)) activePageSession().expandedEventSequences.delete(sequence);
  else activePageSession().expandedEventSequences.add(sequence);
  renderEvents(activeEventPage()?.events ?? []);
}
/** Returns event primary text for the active Events view. */
export function eventPrimaryText(event) {
  if (event?.kind === eventKinds.classification.mechanicalCompleted) {
    return "Mechanical classification completed";
  }
  if (event?.kind === eventKinds.classification.semanticCompleted) {
    return norm(event.status) === "synchronized"
      ? "Semantic classification synchronized"
      : "Semantic classification completed";
  }
  return firstPresentEventValue(event.summary, event.reason);
}
/** Returns event content text for the active Events view. */
export function eventContentText(event) {
  return firstPresentEventValue(event.content);
}
/** Returns event reason text for the active Events view. */
export function eventReasonText(event) {
  const reason = firstPresentEventValue(event.reason);
  if (!reason) return null;
  const attributes = eventAttributeObject(eventAttributes(event));
  if (String(event.kind ?? "").startsWith(eventKinds.agent.toolPrefix)
    && norm(attributes.errorCode) === norm(reason)
    && firstPresentEventValue(attributes.errorMessage)) return null;
  const content = eventContentText(event);
  const summary = firstPresentEventValue(event.summary);
  if (isInternalEventReason(event.kind, reason)) return null;
  return reason !== content && reason !== summary ? reason : null;
}
/** Reports whether human-readable failure content should replace a machine reason token. */
function eventContentIsFailureReason(event, content): boolean {
  const reason = String(event?.reason ?? "").trim();
  const status = norm(event?.status);
  const severity = norm(event?.severity);
  return Boolean(
    content
    && reason
    && !/\s/.test(reason)
    && reason === reason.toLowerCase()
    && (status === "failed" || severity === "error"));
}
/** Reports whether is internal event reason. */
export function isInternalEventReason(kind, reason) {
  const reasonValue = norm(reason);
  if (isEditToolEventKind(kind) && ["created", "modified", "deleted"].includes(reasonValue)) return true;
  return false;
}
/** Returns event compact summary for the active Events view. */
export function eventCompactSummary(value) {
  return String(value ?? "")
    .replace(/\s+/g, " ")
    .replace(/#{1,6}\s*/g, "")
    .trim();
}
/** Returns event short time for the active Events view. */
export function eventShortTime(value) {
  if (!value) return "-";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "-";
  return date.toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" });
}
/** Renders event detail in the active dashboard view. */
export function renderEventDetail(event, detailId, className = "dashboard-status-row-detail dashboard-status-row-detail-content dashboard-inline-detail") {
  const detail = el("div", className);
  if (detailId) detail.id = detailId;
  const attributes = eventAttributes(event);
  const payloadJson = eventPayloadJson(event, attributes);
  const json = el("pre", "dashboard-json");
  json.textContent = payloadJson;
  const isActivityEvent = event.kind === eventKinds.agent.activityChanged;
  const rawContent = eventContentText(event)
    ?? (isActivityEvent ? firstPresentEventValue(event.summary) : null);
  const contentAsReason = eventContentIsFailureReason(event, rawContent);
  const content = contentAsReason ? null : rawContent;
  const reason = contentAsReason ? rawContent : eventReasonText(event);
  const reasonLabel = String(event.kind ?? "").startsWith(eventKinds.agent.permissionPrefix)
    ? "Result"
    : "Reason";
  const attributeObject = eventAttributeObject(attributes);
  const isPromptEvent = event.kind === eventKinds.agent.promptSent;
  const isSkillEvent = isSkillEventKind(event.kind);
  const isSubagentEvent = isSubagentEventKind(event.kind);
  const isHookEvent = String(event.kind ?? "").startsWith(eventKinds.agent.hookPrefix);
  const isModelEvent = String(event.kind ?? "").startsWith(eventKinds.agent.modelPrefix);
  const isAssistantUsageEvent = event.kind === eventKinds.agent.assistantUsage;
  const isPolicyEvent = String(event.kind ?? "").startsWith(eventKinds.agent.policyPrefix);
  const isToolEvent = String(event.kind ?? "").startsWith(eventKinds.agent.toolPrefix);
  const promptAttributes = isPromptEvent ? attributeObject : {};
  const targetCount = isIssueWorksetEventKind(event.kind)
    ? attributeObject.selectedTargets
    : event.kind === eventKinds.iteration.started || event.kind === eventKinds.review.analysisStarted
      ? attributeObject.selected
      : event.kind === eventKinds.iteration.completed
        ? attributeObject.total
      : null;
  detail.append(...[
    eventDetailFacts([
      ["Sequence", `#${event.sequence ?? "?"}`],
      ["Kind", event.kind ?? "event"],
      ["Category", eventCategory(event)],
      ["Target", event.targetId],
      ["Iteration", event.iterationId ? shortId(event.iterationId) : null],
      ["Pass", event.pass],
      ["Model", isPromptEvent || isSkillEvent || isSubagentEvent || isModelEvent || isAssistantUsageEvent
        ? attributeObject.model
        : null],
      ["Reasoning", norm(isAssistantUsageEvent
        ? attributeObject.reasoningEffort
        : promptAttributes.reasoningEffort)],
      ["Tool", isToolEvent || isPolicyEvent ? attributeObject.toolName : null],
      ["Family", isToolEvent ? eventStatusText(attributeObject.toolFamily) : null],
      ["Targets", targetCount],
      ["Item", queueWorkItemDetailValue(event)],
      ["Agent", event.agentId],
      ["Removed", isPolicyEvent ? eventCountValue(attributeObject.removed, "item") : null],
      ["Remaining", isPolicyEvent ? eventCountValue(attributeObject.remaining, "item") : null],
      ["Action", isPolicyEvent
        ? event.kind === eventKinds.agent.policyFiltered ? "Filtered tool result" : "Denied request"
        : null],
      ["Type", isHookEvent ? attributeObject.hookType : null],
      ["Input", isHookEvent
        ? eventCountValue(firstPresentEventValue(attributeObject.inputLength, attributeObject.payloadLength), "char")
        : null],
      ["Skill", isSkillEvent ? firstPresentEventValue(attributeObject.skillName, attributeObject.name) : null],
      ["Source", isSkillEvent ? attributeObject.source : null],
      ["Trigger", isSkillEvent ? attributeObject.trigger : null],
      ["Subagent", isSubagentEvent ? firstPresentEventValue(
        attributeObject.subagentType,
        attributeObject.agentDisplayName,
        attributeObject.agentName) : null],
      ["Name", isSubagentEvent ? attributeObject.subagentName : null],
      ["Mode", isSubagentEvent ? attributeObject.subagentMode : null],
      ["Tool call", isSubagentEvent && attributeObject.toolCallId ? shortId(attributeObject.toolCallId) : null],
      ["Duration", isSubagentEvent ? attributeObject.duration : null],
      ["Tokens", isSubagentEvent ? eventCountValue(attributeObject.totalTokens, "token") : null],
      ["Tool calls", isSubagentEvent ? eventCountValue(attributeObject.totalToolCalls, "call") : null],
      ["Revision", eventSourceRevisionDetailValue(event, attributes)],
      ["Outcome", event.decision],
      ["Status", eventDetailStatus(event)],
      ["Timestamp", formatTime(event.timestamp)],
    ]),
    ...eventSpecialSections(event, attributeObject),
    eventDetailText("Content", content, event.contentTruncated ? "Truncated at backend safety limit." : null),
    eventDetailText(
      reasonLabel,
      reason,
      contentAsReason && event.contentTruncated ? "Truncated at backend safety limit." : null),
    eventJsonDisclosure(event, payloadJson, json),
  ].filter(Boolean));
  return detail;
}

/** Returns the complete semantic event payload with decoded attributes nested in place of attributesJson. */
export function eventPayloadJson(event, attributes = eventAttributes(event)): string {
  const { attributesJson: _, ...payload } = event ?? {};
  return JSON.stringify(
    attributes == null ? payload : { ...payload, attributes },
    null,
    2);
}

/** Returns event detail text for the active Events view. */
export function eventDetailText(label, value, note = null) {
  if (!isPresentEventValue(value)) return null;
  const section = el("section", "dashboard-detail-section");
  section.append(el("h3", "", label), el("p", "", value));
  if (isPresentEventValue(note)) section.append(el("small", "dashboard-status-row-detail-content-note", note));
  return section;
}
/** Returns event status only when it adds information beyond the event kind. */
export function eventDetailStatus(event) {
  const status = norm(event?.status);
  const kind = norm(event?.kind);
  if (!status) return null;
  if (kind === eventKinds.classification.semanticCompleted
      && ["completed", "synchronized", "partial"].includes(status)) return event.status;
  if (kind === eventKinds.validation.completed
      && ["passed", "failed", "unknown"].includes(status)) return event.status;
  if (kind === eventKinds.iteration.completed
      && ["passed", "blocked", "failed"].includes(status)) return event.status;
  if (kind.startsWith(eventKinds.agent.toolPrefix)
      && kind.endsWith(".completed")
      && ["failed", "denied"].includes(status)) return event.status;
  if (isWorkspaceDiffEventKind(kind) && status === "skipped") return event.status;
  return null;
}
/** Returns event special sections for the active Events view. */
export function eventSpecialSections(event, attributes) {
  const attributeObject = eventAttributeObject(attributes);
  const kind = event.kind ?? "";
  if (isEditToolEventKind(kind)) return [editEventSection(event, attributeObject)].filter(Boolean);
  if (isWorkspaceDiffEventKind(kind)) return [workspaceDiffEventSection(attributeObject)].filter(Boolean);
  if (kind.startsWith(eventKinds.validation.prefix)) return [validationEventSection(event, attributeObject)].filter(Boolean);
  if (kind === eventKinds.classification.mechanicalCompleted) {
    return [mechanicalClassificationMetricsSection(attributeObject)].filter(Boolean);
  }
  if (kind === eventKinds.classification.semanticCompleted) {
    return [semanticClassificationMetricsSection(attributeObject)].filter(Boolean);
  }
  if (kind === eventKinds.review.analysisStarted) {
    return [reviewAnalysisChangesSection(attributeObject)].filter(Boolean);
  }
  if (kind === eventKinds.agent.promptSent) return [contentEventSection(attributeObject)].filter(Boolean);
  if (isIssueWorksetEventKind(kind)) return [issueWorksetEventSection(attributeObject)].filter(Boolean);
  if (kind === eventKinds.iteration.started) return [iterationSelectionEventSection(attributeObject)].filter(Boolean);
  if (kind.startsWith(eventKinds.queue.prefix)) return [queueEventSection(attributeObject)].filter(Boolean);
  if (kind.startsWith(eventKinds.agent.skillPrefix)) return [contentEventSection(attributeObject)].filter(Boolean);
  if (kind === eventKinds.agent.assistantUsage) {
    return assistantUsageEventSections(attributeObject);
  }
  if (kind === eventKinds.agent.sessionHealth
      && norm(event.status) === "usage") {
    return sessionUsageEventSections(attributeObject);
  }
  if (kind.startsWith(eventKinds.agent.subagentPrefix)) {
    return [
      eventDetailText("Description", attributeObject.agentDescription),
      contentEventSection(attributeObject),
    ].filter(Boolean);
  }
  if (kind.startsWith(eventKinds.agent.toolPrefix)) {
    const specializedAgentTool = isSkillEventKind(kind) || isSubagentEventKind(kind);
    return [
      toolPathEventSection(event, attributeObject),
      specializedAgentTool ? null : toolEventSection(attributeObject),
      isSubagentEventKind(kind)
        ? eventDetailText("Description", attributeObject.subagentDescription)
        : null,
      contentEventSection(attributeObject),
      eventDetailText("Error", attributeObject.errorMessage),
    ].filter(Boolean);
  }
  if (kind.startsWith(eventKinds.decision.prefix)) return [decisionEventSection(event, attributeObject)].filter(Boolean);
  return [];
}
/** Returns the selected inputs for an existing-change review analysis. */
export function reviewAnalysisChangesSection(attributes) {
  return eventDetailSection("Changes", [
    eventDetailFacts([
      ["From", attributes.from],
      ["To", attributes.to],
    ]),
  ]);
}

/** Returns compact metrics for one completed mechanical classification. */
export function mechanicalClassificationMetricsSection(attributes) {
  return eventDetailSection("Metrics", [
    eventDetailFacts([
      ["Files", attributes.fileCount],
      ["Edits", attributes.editCount],
      ["Edit groups", attributes.editGroupCount],
      ["Correlations", attributes.edgeCount],
      ["Diagnostics", attributes.diagnosticCount > 0 ? attributes.diagnosticCount : null],
    ]),
  ]);
}
/** Returns structured metrics for one completed semantic-classification generation. */
export function semanticClassificationMetricItems(attributes) {
  const editGroupCount = Number(attributes.editGroupCount);
  const classifiedEditGroupCount = Number(attributes.classifiedEditGroupCount);
  const coverage = Number.isFinite(editGroupCount) && Number.isFinite(classifiedEditGroupCount)
    ? `${classifiedEditGroupCount} / ${editGroupCount}`
    : null;
  const metric = (value: unknown) => {
    const count = Number(value);
    return Number.isFinite(count) ? count : null;
  };
  const positiveMetric = (value: unknown) => {
    const count = metric(value);
    return count !== null && count > 0 ? count : null;
  };
  return [
    ["Coverage", coverage],
    ["Updated", metric(attributes.dirtyEditGroupCount)],
    ["Reused", metric(attributes.carriedEditGroupCount)],
    ["Created", positiveMetric(attributes.newGroupCount)],
    ["Parents", metric(attributes.parentSemanticGroupCount)],
    ["Leaves", metric(attributes.leafSemanticGroupCount)],
    ["Batches", positiveMetric(attributes.groupBatchCount)],
    ["Repairs", positiveMetric(attributes.repairCount)],
  ];
}
/** Returns semantic-classification metrics for the active Events view. */
export function semanticClassificationMetricsSection(attributes) {
  return eventDetailSection("Metrics", [
    eventDetailFacts(semanticClassificationMetricItems(attributes)),
  ]);
}
/** Returns the token counts presented for one assistant usage event. */
export function assistantUsageTokenItems(attributes) {
  const inputTokens = Number(attributes.inputTokens);
  return [
    ["Input", usageMetricCount(attributes.inputTokens)],
    ["Output", usageMetricCount(attributes.outputTokens)],
    ["Cached input", assistantUsageCacheValue(attributes.cacheReadTokens, inputTokens)],
    ["Cache write", assistantUsageCacheValue(attributes.cacheWriteTokens, inputTokens)],
  ];
}
/** Formats one token count with its share of total input when applicable. */
export function assistantUsageCacheValue(value, inputTokens) {
  const count = Number(value);
  if (!Number.isFinite(count)) return null;
  const countText = usageMetricCount(count);
  if (!Number.isFinite(inputTokens) || inputTokens <= 0) return countText;
  const percentage = new Intl.NumberFormat("en-US", {
    maximumFractionDigits: 1,
  }).format(count * 100 / inputTokens);
  return `${countText} (${percentage}%)`;
}
/** Formats one token count for compact metric presentation. */
export function usageMetricCount(value) {
  const count = Number(value);
  return Number.isFinite(count)
    ? new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(count)
    : null;
}
/** Returns the model-call metrics presented for one assistant usage event. */
export function assistantUsageMetricItems(attributes) {
  return [
    ["Duration", eventDurationValue(attributes.durationMs)],
    ["First token", eventDurationValue(attributes.timeToFirstTokenMs)],
    ["Token interval", eventDurationValue(attributes.interTokenLatencyMs)],
    ["Finish reason", norm(attributes.finishReason)
      ? titleLabel(norm(attributes.finishReason).replaceAll("_", " "))
      : null],
    ["Endpoint", attributes.apiEndpoint],
  ];
}
/** Returns token and model-call metric sections for one assistant usage event. */
export function assistantUsageEventSections(attributes) {
  return [
    eventDetailSection("Token breakdown", [
      eventDetailFacts(assistantUsageTokenItems(attributes)),
    ]),
    eventDetailSection("Metrics", [
      eventDetailFacts(assistantUsageMetricItems(attributes)),
    ]),
  ].filter(Boolean);
}
/** Returns current session context-window metrics. */
export function sessionUsageContextItems(attributes) {
  return [
    ["Used", usageMetricCount(attributes.currentTokens)],
    ["Limit", usageMetricCount(attributes.tokenLimit)],
    ["Utilization", usageMetricPercentage(
      attributes.currentTokens,
      attributes.tokenLimit)],
    ["Messages", usageMetricCount(attributes.messagesLength)],
  ];
}
/** Returns the known token composition for one session context snapshot. */
export function sessionUsageTokenItems(attributes) {
  return [
    ["Conversation", usageMetricCount(attributes.conversationTokens)],
    ["System", usageMetricCount(attributes.systemTokens)],
    ["Tools", usageMetricCount(attributes.toolDefinitionsTokens)],
  ];
}
/** Formats one metric as a percentage of its finite positive total. */
export function usageMetricPercentage(value, total) {
  const number = Number(value);
  const denominator = Number(total);
  if (!Number.isFinite(number)
      || !Number.isFinite(denominator)
      || denominator <= 0) return null;
  return `${new Intl.NumberFormat("en-US", {
    maximumFractionDigits: 1,
  }).format(number * 100 / denominator)}%`;
}
/** Returns context-window and token-breakdown sections for one session usage event. */
export function sessionUsageEventSections(attributes) {
  return [
    eventDetailSection("Context window", [
      eventDetailFacts(sessionUsageContextItems(attributes)),
    ]),
    eventDetailSection("Token breakdown", [
      eventDetailFacts(sessionUsageTokenItems(attributes)),
    ]),
  ].filter(Boolean);
}
/** Returns event attribute object for the active Events view. */
export function eventAttributeObject(attributes) {
  return attributes && typeof attributes === "object" && !Array.isArray(attributes) ? attributes : {};
}
/** Returns edit event section for the active Events view. */
export function editEventSection(event, attributes) {
  const pathValue = firstPresentEventValue(attributes.path, attributes.filePath, attributes.absolutePath);
  return eventDetailSection("File edit", [
    eventPathFact("Path", pathValue, "file path"),
    eventDetailFacts([
      ["Operation", eventOperationBadge(firstPresentEventValue(attributes.operation, event.reason))],
      ["Tool", attributes.toolName],
      ["Scope", eventScopeBadge(attributes.isInTargetScope)],
    ]),
  ]);
}
/** Returns tool event section for the active Events view. */
export function toolEventSection(attributes) {
  const sectionTitle = attributes.skillName
    ? "Skill"
    : attributes.mcpServerName || attributes.mcpToolName
      ? "MCP tool"
      : attributes.subagentType || attributes.subagentName
        ? "Subagent"
        : "Tool";
  return eventDetailSection(sectionTitle, [
    eventDetailFacts([
      ["Skill", attributes.skillName],
      ["MCP server", attributes.mcpServerName],
      ["MCP tool", attributes.mcpToolName],
      ["Subagent type", attributes.subagentType],
      ["Subagent name", attributes.subagentName],
      ["Subagent mode", attributes.subagentMode],
      ["Task", attributes.subagentDescription],
      ["Exit code", attributes.exitCode],
      ["Result", eventStatusText(attributes.resultType)],
      ["Parsed files", eventCountValue(attributes.parsedFileCount, "file")],
      ["Arg size", eventCountValue(attributes.argumentLength, "char")],
      ["Command size", eventCountValue(attributes.commandLength, "char")],
    ]),
    eventCommandFact(attributes.commandSummary),
  ]);
}
/** Returns one full-width persisted view-tool path row. */
export function toolPathEventSection(event, attributes) {
  if (!isPresentEventValue(attributes.path)) return null;
  const path = String(attributes.path);
  const row = el("div", "dashboard-content-artifact-row");
  row.append(
    el("span", "dashboard-content-artifact-label", "Path"),
    pathValueInput(path, "dashboard-value dashboard-content-artifact-path", {
      resetScroll: true,
      preventHorizontalWheel: true,
    }),
    copyValueButton(
      path,
      "tool path",
      "inline-copy-button dashboard-value-copy dashboard-content-artifact-action"),
  );
  if (Number(event.sequence) > 0) {
    const sequence = Number(event.sequence);
    row.append(previewDashboardTextButton(
      scopedApiPath(`tool-path/read?sequence=${encodeURIComponent(sequence)}`),
      path,
      "Path"));
    row.append(dashboardOpenButton(
      scopedApiPath(`tool-path/open?sequence=${encodeURIComponent(sequence)}`),
      "open-tool-path",
      "Open tool path in default editor",
      "tool path"));
  }
  const section = el(
    "section",
    "dashboard-detail-section dashboard-detail-section-special dashboard-content-artifact-section");
  section.append(row);
  return section;
}
/** Returns workspace diff event section for the active Events view. */
export function workspaceDiffEventSection(attributes) {
  return eventDetailSection(
    "Evidence",
    [
      eventDetailFacts([
        ["Evidence health", eventStatusText(attributes.evidenceHealth)],
        ["Degradation", firstPresentEventValue(attributes.degradationDetail, attributes.degradationReason)],
        ["Baseline changes", attributes.baselineChangeCount],
        ["Final changes", attributes.finalChangeCount],
        [attributes.source === "existing-changes" ? "Captured files" : "New files this pass",
          attributes.source === "existing-changes"
            ? attributes.changedFileCount
            : attributes.passChangedFileCount ?? attributes.changedFileCount],
        ["Current diff files", attributes.currentDiffFileCount ?? attributes.finalChangeCount],
        ["Preexisting files unchanged", attributes.preexistingUnchangedCount],
        ["Truncated files", attributes.truncatedFileCount],
        ["Mode", eventModeValue(attributes.requestedMode, attributes.actualMode)],
        ["Backend", attributes.captureBackend],
        ["Phase", attributes.phase],
        ["Git scan", attributes.effectiveGitScan],
        ["Concrete paths", attributes.concreteCapturePathCount],
        ["Policy filters", attributes.policyFilterCount],
        ["Effective path-specs", attributes.scopedPathSpecCount],
        ["Skipped broad candidates", attributes.skippedBroadCandidateCount],
        ["Source", attributes.source],
      ]),
    ],
    "single");
}
/** Returns validation event section for the active Events view. */
export function validationEventSection(event, attributes) {
  return eventDetailSection("Command", [
    isPresentEventValue(event.summary) ? eventCopyableValue(event.summary, "validation command", true) : null,
    eventDetailFacts([
      ["Exit code", attributes.exitCode],
      ["Duration", eventDurationValue(attributes.durationMs)],
      ["Command length", eventCountValue(attributes.commandLength, "character")],
    ]),
    eventPathFact("Output", firstPresentEventValue(attributes.outputPath, attributes.outputFile), "validation output path"),
  ]);
}
/** Returns decision event section for the active Events view. */
export function decisionEventSection(event, attributes) {
  const section = eventDetailSection(
    event.kind === eventKinds.decision.evidence ? "Evidence" : "Decision",
    [
      eventDetailFacts([
        ["Stage", eventStatusText(attributes.stage)],
        ["Changed files", attributes.changedFiles],
        ["Failed validations", Number(attributes.failedValidationCount) > 0
          ? attributes.failedValidationCount
          : null],
        ["Find matcher still matches", Number(attributes.findStillMatchesCount) > 0
          ? eventCountValue(attributes.findStillMatchesCount, "pattern")
          : null],
        ["Ensure criterion not satisfied", Number(attributes.fixNotSatisfiedCount) > 0
          ? eventCountValue(attributes.fixNotSatisfiedCount, "pattern")
          : null],
        ["Forbidden violations", Number(attributes.forbiddenViolationCount) > 0
          ? eventCountValue(attributes.forbiddenViolationCount, "pattern")
          : null],
        ["Exception", attributes.exceptionType],
      ]),
    ],
    "single");
  return section;
}
/** Returns content artifact details for the active Events view. */
export function contentEventSection(attributes) {
  const rows = [
    eventContentValueRow("Session", attributes.sessionId, "session id"),
    eventContentArtifactRow("System prompt", attributes, "systemPromptContent"),
    eventContentArtifactRow("User prompt", attributes, "promptContent"),
    eventContentArtifactRow("Instructions", attributes, "agentInstructionsContent"),
    eventContentArtifactRow("Task prompt", attributes, "taskPromptContent"),
    eventContentArtifactRow("Instructions", attributes, "skillContent"),
    ...eventPromptContextArtifactRows(attributes.promptContextArtifacts),
  ].filter(Boolean);
  if (!rows.length) return null;
  const section = el(
    "section",
    "dashboard-detail-section dashboard-detail-section-special dashboard-content-artifact-section");
  section.append(...rows);
  return section;
}
/** Returns one copy-only value row aligned with content artifact rows. */
export function eventContentValueRow(label, value, copyLabel) {
  if (!isPresentEventValue(value)) return null;
  const textValue = String(value);
  const row = el("div", "dashboard-content-artifact-row");
  row.append(
    el("span", "dashboard-content-artifact-label", label),
    pathValueInput(textValue, "dashboard-value dashboard-content-artifact-path", {
      resetScroll: true,
      preventHorizontalWheel: true,
    }),
    copyValueButton(textValue, copyLabel, "inline-copy-button dashboard-value-copy dashboard-content-artifact-action"),
  );
  return row;
}
/** Returns iteration selection event section for the active Events view. */
export function iterationSelectionEventSection(attributes) {
  const selected = Number(attributes.selected);
  const accepted = Number(attributes.accepted);
  const skipped = Number(attributes.skipped);
  return eventDetailSection("Iteration selection", [
    eventDetailFacts([
      ["Accepted", Number.isFinite(accepted) && accepted !== selected
        ? eventCountValue(attributes.accepted, "target")
        : null],
      ["Skipped", Number.isFinite(skipped) && skipped > 0
        ? eventCountValue(attributes.skipped, "target")
        : null],
    ]),
  ]);
}
/** Reports whether issue workset event section. */
export function issueWorksetEventSection(attributes) {
  return eventDetailSection("Workset", [
    eventDetailFacts([
      ["Captures", eventCountValue(attributes.captureCount, "capture")],
      ["Failed captures", eventCountValue(attributes.failedCaptureCount, "capture")],
      ["Rows", eventCountValue(attributes.issueRecordCount, "row")],
      ["Files", eventCountValue(attributes.issueFileCount, "file")],
      ["Locations", eventCountValue(attributes.issueCount, "location")],
      ["Failed locations", eventCountValue(attributes.failedLocationCount, "location")],
      ["Out of scope", eventCountValue(attributes.outOfScopeCount, "location")],
      ["Ambiguous", eventCountValue(attributes.ambiguousCount, "location")],
      ["Unmatched", eventCountValue(attributes.unmatchedCount, "location")],
      ["Imports", eventArrayValue(attributes.issueImportIds)],
      ["Capture ids", eventArrayValue(shortEventIds(attributes.captureIds))],
      ["Fingerprint", attributes.fingerprint ? shortId(attributes.fingerprint) : null],
    ]),
  ]);
}
/** Returns queue event section for the active Events view. */
export function queueEventSection(attributes) {
  return eventDetailSection("Queue", [
    eventDetailFacts([
      ["Pending", eventCountValue(attributes.pending, "item")],
      ["Claimed", eventCountValue(attributes.claimed, "item")],
      ["Completed", eventCountValue(attributes.completed, "item")],
      ["Blocked", eventCountValue(attributes.blocked, "item")],
      ["Failed", eventCountValue(attributes.failed, "item")],
      ["Changed files", eventCountValue(attributes.changedFiles, "file")],
    ]),
  ]);
}
/** Reports whether is issue workset event kind. */
export function isIssueWorksetEventKind(kind) {
  const value = norm(kind);
  return value.includes(".issue.workset.");
}
/** Reports whether is target terminal event kind. */
export function isTargetTerminalEventKind(kind) {
  const value = norm(kind);
  return value === eventKinds.target.completed
    || value === eventKinds.target.blocked
    || value === eventKinds.target.failed
    || value === eventKinds.target.canceled;
}
/** Reports whether is workspace diff event kind. */
export function isWorkspaceDiffEventKind(kind) {
  return norm(kind).startsWith(eventKinds.evidence.workspaceDiffPrefix);
}
/** Returns short event ids for the active Events view. */
export function shortEventIds(value) {
  if (!Array.isArray(value)) return value;
  return value.map(item => isPresentEventValue(item) ? shortId(item) : item);
}
/** Returns event path fact for the active Events view. */
export function eventPathFact(label, value, copyLabel) {
  if (!isPresentEventValue(value)) return null;
  return detailFacts([[label, eventCopyableValue(value, copyLabel)]]);
}
/** Returns one full-width content artifact row. */
export function eventContentArtifactRow(label, attributes, prefix) {
  return eventNamedContentArtifactRow(
    label,
    firstPresentEventValue(attributes[`${prefix}Path`]),
    attributes[`${prefix}AbsolutePath`]);
}
/** Returns named context artifacts spilled out of one user prompt. */
function eventPromptContextArtifactRows(value): HTMLElement[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap(item => {
    if (!item || typeof item !== "object") return [];
    const row = eventNamedContentArtifactRow(
      String(item.label ?? "Prompt context"),
      item.path,
      item.absolutePath);
    return row ? [row] : [];
  });
}
/** Returns one named content artifact row. */
function eventNamedContentArtifactRow(
  label,
  relativePathValue,
  absolutePathValue) {
  const relativePath = firstPresentEventValue(relativePathValue);
  const absolutePath = absolutePathValue;
  if (!isPresentEventValue(relativePath) && !isPresentEventValue(absolutePath)) return null;
  const displayPath = String(firstPresentEventValue(absolutePath, relativePath));
  const copyLabel = `${label.toLowerCase()} content`;
  const row = el("div", "dashboard-content-artifact-row");
  row.append(
    el("span", "dashboard-content-artifact-label", label),
    pathValueInput(displayPath, "dashboard-value dashboard-content-artifact-path", {
      resetScroll: true,
      preventHorizontalWheel: true,
    }),
    copyValueButton(displayPath, `${copyLabel} path`, "inline-copy-button dashboard-value-copy dashboard-content-artifact-action"),
  );
  if (isPresentEventValue(relativePath)) {
    row.append(previewDashboardStoredTextButton(
      String(relativePath),
      displayPath,
      label));
    row.append(openContentArtifactButton(String(relativePath), copyLabel));
  }
  return row;
}
/** Returns a button that opens one validated transform content artifact. */
export function openContentArtifactButton(relativePath: string, label: string): HTMLButtonElement {
  return dashboardOpenButton(
    scopedApiPath(`content/open?path=${encodeURIComponent(relativePath)}`),
    "open-content",
    `Open ${label} in default editor`,
    label);
}
/** Returns event command fact for the active Events view. */
export function eventCommandFact(command) {
  if (!isPresentEventValue(command)) return null;
  return detailFacts([["Command", eventCopyableValue(command, "validation command", true)]]);
}
/** Returns event copyable value for the active Events view. */
export function eventCopyableValue(value, copyLabel, wrap = false) {
  const textValue = String(value ?? "");
  const row = el("span", `dashboard-value-row dashboard-copy-value-row${wrap ? " dashboard-copy-value-row-wrap" : ""}`);
  row.append(
    pathValueInput(textValue, `dashboard-value dashboard-copy-value${wrap ? " dashboard-copy-value-wrap" : ""}`, {
      resetScroll: !wrap,
      preventHorizontalWheel: !wrap,
    }),
    copyValueButton(textValue, copyLabel, "inline-copy-button dashboard-value-copy dashboard-copy-value-button"),
  );
  return row;
}
/** Returns event operation badge for the active Events view. */
export function eventOperationBadge(value) {
  if (!isPresentEventValue(value)) return null;
  return titleLabel(value);
}
/** Returns event scope badge for the active Events view. */
export function eventScopeBadge(value) {
  if (value === true) return "In target scope";
  if (value === false) return "Out of target scope";
  return null;
}
/** Returns event count value for the active Events view. */
export function eventCountValue(value, singular, plural = `${singular}s`) {
  const count = Number(value);
  return Number.isFinite(count) ? countLabel(count, singular, plural) : null;
}
/** Returns event mode value for the active Events view. */
export function eventModeValue(requestedMode, actualMode) {
  const requested = firstPresentEventValue(requestedMode);
  const actual = firstPresentEventValue(actualMode);
  if (!requested && !actual) return null;
  if (requested && actual && requested !== actual) return `${titleLabel(actual)} (requested ${titleLabel(requested)})`;
  return titleLabel(actual ?? requested);
}
/** Returns event duration value for the active Events view. */
export function eventDurationValue(value) {
  const duration = Number(value);
  if (!Number.isFinite(duration)) return null;
  return formatDurationMs(duration);
}
/** Returns event boolean value for the active Events view. */
export function eventBooleanValue(value) {
  if (value === true) return "Yes";
  if (value === false) return "No";
  return null;
}
/** Returns event array value for the active Events view. */
export function eventArrayValue(value) {
  if (Array.isArray(value)) return value.filter(isPresentEventValue).join(", ") || null;
  return isPresentEventValue(value) ? value : null;
}
/** Returns event source revision detail value for the active Events view. */
export function eventSourceRevisionDetailValue(event, attributes) {
  return firstPresentEventValue(event.sourceRevision, attributes?.sourceRevision, attributes?.source_revision);
}
/** Renders the transform-wide event count independently of timeline filters. */
export function renderEventTotalBadge() {
  const host = document.getElementById("events-range");
  if (!host) return;
  const totalCount = Math.max(0, Number(
    activeEventFacets()?.totalCount
    ?? activeEventPage()?.totalCount
    ?? 0));
  const label = totalCount === 1 ? "event" : "events";
  host.className = "dashboard-summary-pill event-total-badge";
  host.setAttribute("aria-label", `${totalCount} ${label}`);
  host.removeAttribute("title");
  host.replaceChildren(
    el("strong", "dashboard-summary-pill-value", String(totalCount)),
    el("span", "dashboard-summary-pill-label", label),
  );
}
/** Applies event route params to active page state. */
export function applyEventRouteParams(params) {
  const { expandedEventSequences: _expandedEventSequences, ...routeState } =
    eventRouteStateFromParams(params);
  Object.assign(state, routeState);
}
