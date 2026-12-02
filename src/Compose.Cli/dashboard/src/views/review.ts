////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review.ts
//
//  Abstract:
//      review grouping, rendering, detail, and interaction ownership.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { AutomaticContinuationRegistry } from "../infrastructure/automatic_continuation";
import { runBoundedRequests } from "../infrastructure/bounded_requests";
import { WeightedLruCache } from "../infrastructure/cache";
import { loadContinuationChain } from "../infrastructure/continuation_chain";
import { targetPathKey } from "../infrastructure/identities";
import { BoundedViewportHydrator } from "../infrastructure/viewport_hydrator";
import { updateDashboardUserPreferences } from "../infrastructure/preferences";
import { configureDashboardActionTooltip,expandDashboardPanel,showDashboardActionError } from "../ui/dashboard";
import { disposeDomTree,el,replace,text } from "../ui/dom";
import {
norm,
searchQuery,
uniqueValues
} from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import {
  retainScrollHostPosition,
  type ScrollHostPositionRetentionOptions,
} from "../ui/scrollbars";
import { PageResource } from "../infrastructure/page_resource";
import { normalizeReviewPageIndex,reviewIndexProjection,type ReviewChangeFile,type ReviewChangeGroup,type ReviewChangeHydration,type ReviewGroup,type ReviewIndexProjection } from "../state/review";
import { activePageSession,state } from "../state";
import { evidenceRoute } from "../routes";
import type {
  DashboardUserPreferences,
  TransformReviewChildPage,
  TransformReviewDecisionList,
  TransformReviewIndex,
  TransformReviewFindingTree,
  TransformReviewNodeDetail,
  TransformReviewPage,
  TransformReviewSummary,
  TransformReviewSummaryObservation,
  TransformReviewValidationFinding,
  TransformReviewValidationGroup,
  TransformReviewValidationTargetSummary,
  TransformReviewLocation,
} from "../types";
import { appendDashboardLineTotals,dashboardFileChangesBadge,diffLayoutToggleOption,diffPatchUnavailableMessage,initializeDiffHorizontalPosition,parseUnifiedDiffHunks,renderUnifiedDiffRows,type UnifiedDiffRow } from "./diff";
import { evidenceDiffOmissionRow,evidenceLocationsRelevantDiffRows } from "./evidence_projection";
import { dashboardCommandExitBadge,dashboardCommandViewerBody } from "./command_viewer";
import { eventFilterChip } from "./event_presentation";
import {
  appendReviewDecisionDetail,
  applyReviewDecisionState,
  cancelUnsavedReviewFeedback,
  cancelUnsavedReviewFeedbackWithin,
  childReviewDecisionInheritance,
  createReviewRenderContext,
  renderReviewDecisionControls,
  renderReviewFeedbackCountBadge,
  renderReviewFindingControls,
  reviewFileDecisionScope,
  renderReviewLocationControls,
  reviewChangeDecisionScope,
  reviewChangeVisualState,
  reviewDecisionPresentation,
  reviewFeedbackEditorIsOpen,
  reviewGroupDecisionScope,
  reviewFileVisualState,
  reviewLocationDecisionScopeFromKey,
  reviewDecisionsEnabled,
  reviewScopeHasDirectState,
  reviewValidationDecisionScope,
  reviewValidationGroupDecisionScope,
  reviewValidationTargetDecisionScope,
  reviewVisualClasses,
  reviewVisualRail,
  reviewVisualState,
  shouldRenderReviewDecisionDetail,
  syncReviewDecisionState,
  withDerivedReviewVisual,
  type ReviewDecisionInheritance,
  type ReviewDecisionPresentation,
  type ReviewDecisionScope,
  type ReviewRenderContext,
  type ReviewVisualState,
} from "./review_decisions";
import { renderReviewIterationAction } from "./review_iteration";
import { createReviewContractOption } from "./review_contract";
import { createReviewRefineOption } from "./review_refine";
import { activePageData,activePageModel,bindControl,compactFilterDropdownConfig,countLabel,dashboardIterationInProgressAction,dashboardRowChevron,dashboardSummaryPill,dashboardSummaryTextPill,empty,renderDashboardLayeredRowPendingBody,renderSelectDropdown,renderToggleDropdown,setHidden,shouldHideSingleTarget,syncTransformTargetFilterVisibility,type ToggleDropdownOption } from "./view_shared";
/** Focused review payload loaded for one change or location. */
export type ReviewDetail =
  | TransformReviewChildPage
  | TransformReviewNodeDetail;
/** Maximum canonical context shown on each side of one focused review region. */
const reviewRegionContextLines = 3;
/** Maximum lightweight children returned by one progressive Review request. */
const reviewChildPageSize = 100;
/** Maximum representative locations retained by one compact Review change. */
const compactReviewExampleLimit = 3;
/** Maximum offscreen review diff details retained by one active page. */
const reviewDiffDetailCacheEntries = 2048;
/** Maximum estimated offscreen review diff detail weight retained by one active page. */
const reviewDiffDetailCacheWeight = 8 * 1024 * 1024;
/** Returns the bounded context currently enabled by user preferences. */
function activeReviewContextLines(): number {
  return state.userPreferences.showReviewContext ? reviewRegionContextLines : 0;
}
/** Returns the backend child representation required by the active full-change presentation. */
function activeReviewChangeProjection(): "locations" | "files" {
  return state.userPreferences.groupReviewOccurrencesByFile
    ? "files"
    : "locations";
}
/** Shared expansion lifecycle for one outer review entry. */
interface ReviewEntryExpansion {
  key: string;
  bulk?: boolean;
  childrenExpanded: () => boolean;
  expandChildren: () => void;
  collapseChildren: (keepParentExpanded: boolean) => void;
  expandLabel: string;
  collapseLabel: string;
  actionLabel?: string;
  load?: () => Promise<void>;
  dispose: () => void;
}
/** Page data for review loaded from one revision-consistent server snapshot. */
export interface ReviewPage extends TransformReviewIndex {
  findingsRevision: string;
  decisionState: TransformReviewDecisionList;
  findings: TransformReviewFindingTree;
  /** Persisted generated summary matching this Review revision. */
  summary: TransformReviewSummary | null;
  contractCreationDefaults?: TransformReviewPage["contractCreationDefaults"];
}

/** Hydrates a bulk-intended row reached through keyboard or assistive navigation. */
function focusReviewBulkLocation(key: string): void {
  reviewBulkViewportHydrator.focus(key);
}

/** Prioritizes a pending change reached through its persistent keyboard-focusable header. */
function focusReviewBulkChange(key: string): void {
  const focused = reviewChangeRenderInputs.has(key) ? key : focusedReviewHydrationKey();
  if (focused) reviewBulkViewportHydrator.focus(focused);
}

/** Lightweight review UI state retained across a contextual subpage round-trip. */
export interface ReviewNavigationSnapshot {
  kind: "review";
  search: string;
  typeFilter: string;
  targetFilter: string;
  expandedGroupKeys: string[];
  expandedChangeKeys: string[];
  expandedLocationKeys: string[];
  bulkExpandedChangeKeys: string[];
  bulkSuppressedLocationKeys: string[];
  compactAutoChangeKeys: string[];
  compactFullChangeKeys: string[];
  compactLocalChangeKeys?: string[];
  expandedFindingKeys: string[];
  expandedFindingGroupKeys: string[];
  expandedFindingTargetKeys: string[];
  /** Selected generated Review summary observation. */
  selectedSummaryObservationKey?: string | null;
  feedbackDrafts: [string, string][];
  feedbackEditorKeys: string[];
}
/** Pending coalesced review render frame. */
let reviewRenderFrame: number | null = null;

/** Inputs required to reproduce one review location row exactly. */
interface ReviewLocationRenderInput {
  kind: "location";
  change: ReviewChangeGroup;
  presentation: ReviewDecisionPresentation;
  context: ReviewRenderContext;
  visibleTier: "middle" | "inner";
  location: TransformReviewLocation;
  compactPreview?: boolean;
  compactPreviewCount?: number;
  compactPreviewLocations?: TransformReviewLocation[];
  compactPreviewFile?: string;
  compactPreviewGroupCount?: number;
  compactPreviewIndex?: number;
}

/** Child representations supported by the shared Review children route. */
type ReviewChildProjection = "locations" | "files" | "representatives";

/** Inputs required to reproduce one grouped Review file row exactly. */
interface ReviewFileRenderInput {
  kind: "file";
  change: ReviewChangeGroup;
  presentation: ReviewDecisionPresentation;
  context: ReviewRenderContext;
  visibleTier: "middle" | "inner";
  group: ReviewChangeFile;
}

/** Any Review row that can lazily materialize a diff detail. */
type ReviewDiffRenderInput = ReviewLocationRenderInput | ReviewFileRenderInput;
/** Pending change body loaded by the same viewport queue as its diffs. */
interface ReviewChangeRenderInput {
  kind: "change";
  changeKey: string;
  compact: boolean;
  operations: ReviewRenderContext["operations"];
  render: (change: ReviewChangeGroup, context: ReviewRenderContext) => HTMLElement;
}
type ReviewHydrationRenderInput = ReviewDiffRenderInput | ReviewChangeRenderInput;
/** Current pending change bodies keyed by canonical change identity. */
let reviewChangeRenderInputs = new Map<string, ReviewChangeRenderInput>();
/** Current render inputs keyed by stable review location identity. */
let reviewLocationRenderInputs = new Map<string, ReviewLocationRenderInput>();
/** Current render inputs keyed by stable grouped-file identity. */
let reviewFileRenderInputs = new Map<string, ReviewFileRenderInput>();
/** Active page resource owned by the current bulk viewport. */
let reviewBulkViewportResource: PageResource<TransformReviewIndex, ReviewDetail> | null = null;
/** Page-owned weighted caches for fetched review diff details. */
const reviewDiffDetailCaches = new WeakMap<
  PageResource<TransformReviewIndex, ReviewDetail>,
  WeightedLruCache<string, TransformReviewNodeDetail>>();
/** Active child-page continuation observers keyed by parent kind and identity. */
const reviewChildContinuations =
  new AutomaticContinuationRegistry<PageResource<TransformReviewIndex, ReviewDetail>>();
/** Captured review ownership required to finish one asynchronous hydration safely. */
interface ReviewBulkHydrationContext {
  resource: PageResource<TransformReviewIndex, ReviewDetail>;
  input: ReviewHydrationRenderInput;
}
/** Reusable viewport scheduler configured with review-specific retention policy. */
const reviewBulkViewportHydrator = new BoundedViewportHydrator<
  string,
  ReviewBulkHydrationContext>({
    marginPixels: 400,
    prefetchAheadViewports: 3,
    maxPrefetchAheadViewports: 8,
    prefetchBehindViewports: 1,
    lookaheadMilliseconds: 500,
    retentionViewports: 2,
    maxMaterialized: 48,
    concurrency: 2,
    root: () => document.querySelector<HTMLElement>(".main"),
    enabled: reviewBulkViewportEnabled,
    lists: reviewBulkViewportLists,
    includeList: includeReviewBulkLocationList,
    key: item => String(
      item.dataset.reviewChangeHydrationKey
      ?? item.dataset.reviewLocationKey
      ?? item.dataset.reviewFileKey
      ?? "") || null,
    focusedKey: focusedReviewHydrationKey,
    context: reviewBulkHydrationContext,
    canPrefetch: canPrefetchReviewBulkLocation,
    prefetch: prefetchReviewBulkLocation,
    canMaterialize: canMaterializeReviewBulkLocation,
    materialize: materializeReviewBulkLocation,
    canRetain: canRetainReviewBulkLocation,
    hydrated: completeReviewBulkLocation,
    evict: evictReviewBulkLocation,
    failed: (key, error, { resource, input }) => {
      if (!PageResource.isCancellation(error)) {
        console.warn("Failed to prefetch review location.", error);
        if (state.activePage !== resource) return;
        activePageSession(resource).reviewDetailLoadErrors.set(
          key,
          error instanceof Error ? error.message : "Unable to load Review detail.");
        if (input.kind === "change") rerenderReviewChangeBody(key, resource);
        else rerenderReviewDiffItem(key, input);
      }
    },
  });

/** Normalizes generated review headings into lightweight sentence form. */
function reviewSentenceLabel(value: unknown): string {
  const text = String(value ?? "").trim();
  if (!text) return "";
  const capitalized = `${text[0].toUpperCase()}${text.slice(1)}`;
  return capitalized.endsWith(".") ? capitalized : `${capitalized}.`;
}

/** Creates the active review page resource. */
export function createReviewPage(resourceKey = "review"): PageResource<ReviewPage, ReviewDetail> {
  return new PageResource(resourceKey, "review", signal =>
    loadReviewPage(signal),
  (detail, page) => {
    if (detail.operation === "review.children") {
      const validationParent = detail.parentKind === "validation"
        || detail.parentKind === "validation-group";
      return validationParent
        ? detail.findingsRevision === page.findingsRevision
        : detail.reviewRevision === page.reviewRevision;
    }
    const validationNode = detail.scopeKind === "validation-target";
    return validationNode
      ? detail.findingsRevision === page.findingsRevision
      : detail.reviewRevision === page.reviewRevision;
  });
}

/** Captures reconstructable review UI state without retaining its page payload. */
export function captureReviewNavigationSnapshot(
  resource: NonNullable<typeof state.activePage>): ReviewNavigationSnapshot {
  const session = activePageSession(resource);
  const expansion = session.reviewExpansion.capture();
  return {
    kind: "review",
    search: state.reviewSearch,
    typeFilter: state.reviewTypeFilter,
    targetFilter: state.reviewTargetFilter,
    expandedGroupKeys: [...session.expandedReviewGroupKeys],
    expandedChangeKeys: expansion.expandedChangeKeys,
    expandedLocationKeys: expansion.explicitLocationKeys,
    bulkExpandedChangeKeys: expansion.bulkChangeKeys,
    bulkSuppressedLocationKeys: expansion.suppressedLocationKeys,
    compactAutoChangeKeys: [...session.compactReviewAutoChangeKeys],
    compactFullChangeKeys: [...session.compactReviewFullChangeKeys],
    compactLocalChangeKeys: [...session.compactReviewLocalChangeKeys],
    expandedFindingKeys: [...session.expandedReviewFindingKeys],
    expandedFindingGroupKeys: [...session.expandedReviewFindingGroupKeys],
    expandedFindingTargetKeys: [...session.expandedReviewFindingTargetKeys],
    selectedSummaryObservationKey: session.selectedReviewSummaryObservationKey,
    feedbackDrafts: [...session.reviewFeedbackDrafts],
    feedbackEditorKeys: [...session.reviewFeedbackEditorKeys],
  };
}

/** Restores review UI state after its fresh page payload has loaded. */
export function restoreReviewNavigationSnapshot(
  snapshot: ReviewNavigationSnapshot,
  resource: NonNullable<typeof state.activePage>): void {
  const session = activePageSession(resource);
  state.reviewSearch = snapshot.search;
  state.reviewTypeFilter = snapshot.typeFilter;
  state.reviewTargetFilter = snapshot.targetFilter;
  session.expandedReviewGroupKeys = new Set(snapshot.expandedGroupKeys);
  session.reviewExpansion.restore({
    expandedChangeKeys: snapshot.expandedChangeKeys,
    explicitLocationKeys: snapshot.expandedLocationKeys,
    bulkChangeKeys: snapshot.bulkExpandedChangeKeys,
    suppressedLocationKeys: snapshot.bulkSuppressedLocationKeys,
  });
  session.compactReviewAutoChangeKeys = new Set(snapshot.compactAutoChangeKeys ?? []);
  session.compactReviewFullChangeKeys = new Set(snapshot.compactFullChangeKeys ?? []);
  session.compactReviewLocalChangeKeys = new Set(snapshot.compactLocalChangeKeys ?? []);
  session.expandedReviewFindingKeys = new Set(snapshot.expandedFindingKeys);
  session.expandedReviewFindingGroupKeys = new Set(
    snapshot.expandedFindingGroupKeys ?? []);
  session.expandedReviewFindingTargetKeys = new Set(snapshot.expandedFindingTargetKeys);
  session.selectedReviewSummaryObservationKey = snapshot.selectedSummaryObservationKey ?? null;
  session.reviewFeedbackDrafts = new Map(snapshot.feedbackDrafts);
  session.reviewFeedbackEditorKeys = new Set(snapshot.feedbackEditorKeys);
}

/** Loads one revision-consistent review page payload. */
async function loadReviewPage(signal: AbortSignal): Promise<ReviewPage> {
  const page = await getJson<TransformReviewPage>(reviewPageRoute(), signal);
  const review = normalizeReviewPageIndex(page.review);
  return {
    ...review,
    findingsRevision: page.findingsRevision,
    decisionState: page.decisionState,
    findings: page.findings,
    summary: page.summary,
    contractCreationDefaults: page.contractCreationDefaults,
  };
}

/** Top-level review row families presented by the shared type filter. */
const reviewTypeOptions = [
  ["all", "All types"],
  ["change", "Changes"],
  ["issue", "Issues"],
  ["pattern", "Patterns"],
  ["validation", "Validations"],
];
/** Tooltip shown on review filter controls disabled by an in-progress draft. */
const reviewDraftFilterLockTooltip =
  "Save or cancel draft feedback before changing review filters.";

/** Returns whether draft feedback currently locks review filtering controls. */
function reviewFiltersLockedByDraft(): boolean {
  return activePageSession().reviewFeedbackEditorKeys.size > 0;
}

/** Synchronizes one non-dropdown review filter control with the active draft lock. */
function syncReviewDraftFilterControl(
  control: HTMLInputElement | HTMLButtonElement | null,
  locked: boolean): void {
  if (!control) return;
  control.disabled = locked;
  if (locked) {
    control.title = reviewDraftFilterLockTooltip;
    control.dataset.dashboardControlTooltip = "";
    control.dataset.tooltip = reviewDraftFilterLockTooltip;
  }
  else {
    control.removeAttribute("title");
    delete control.dataset.dashboardControlTooltip;
    delete control.dataset.tooltip;
  }
}

/** Filters high-level findings without changing their persisted target membership. */
function reviewFilteredFindings(
  findings: TransformReviewValidationFinding[]): TransformReviewValidationFinding[] {
  if (state.reviewTypeFilter !== "all"
    && state.reviewTypeFilter !== "validation") return [];
  const query = searchQuery(state.reviewSearch);
  return findings.flatMap(finding => {
    let candidate: TransformReviewValidationFinding;
    if (finding.groups.length > 0) {
      const targetGroups = state.reviewTargetFilter === "all"
        ? finding.groups
        : finding.groups.flatMap(group =>
          group.targetIds.includes(state.reviewTargetFilter)
            ? [{
                ...group,
                targetCount: 1,
                failedTargetCount: group.status === "missing" ? 0 : 1,
                missingTargetCount: group.status === "missing" ? 1 : 0,
                targetIds: [state.reviewTargetFilter],
              }]
            : []);
      if (targetGroups.length === 0) return [];
      candidate = {
        ...finding,
        groups: targetGroups,
        failedTargetCount: targetGroups.reduce(
          (total, group) => total + group.failedTargetCount,
          0),
        missingTargetCount: targetGroups.reduce(
          (total, group) => total + group.missingTargetCount,
          0),
      };
    }
    else {
      const targetIds = finding.directTargetIds ?? [];
      if (state.reviewTargetFilter !== "all"
        && !targetIds.includes(state.reviewTargetFilter)) return [];
      const filtered = state.reviewTargetFilter !== "all";
      candidate = {
        ...finding,
        directTargetIds: filtered ? [state.reviewTargetFilter] : targetIds,
        failedTargetCount: filtered
          ? finding.directStatus === "missing" ? 0 : 1
          : finding.failedTargetCount,
        missingTargetCount: filtered
          ? finding.directStatus === "missing" ? 1 : 0
          : finding.missingTargetCount,
      };
    }
    if (!query) return [candidate];
    const matches = [
      finding.validationId,
      finding.description,
      finding.directStatus,
      finding.directExitCode,
      state.reviewTargetFilter === "all"
        ? finding.directSearchText
        : state.reviewTargetFilter,
      ...candidate.groups.flatMap(group => [
        group.label,
        group.status,
        group.exitCode,
        state.reviewTargetFilter === "all"
          ? group.searchText
          : state.reviewTargetFilter,
      ]),
    ].filter(Boolean).join(" ").toLowerCase().includes(query);
    return matches ? [candidate] : [];
  });
}

/** Renders one expandable validation finding and its backend-projected result groups. */
function renderReviewValidationFinding(
  finding: TransformReviewValidationFinding,
  context: ReviewRenderContext): HTMLElement {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const canonicalFinding = activePageData<ReviewPage>()?.findings?.validations
    ?.find(candidate => candidate.scopeKey === finding.scopeKey)
    ?? finding;
  const decisionScope = reviewValidationDecisionScope(canonicalFinding, context);
  const presentation = reviewDecisionPresentation(decisionScope);
  const canonicalGroups = finding.groups.map(group =>
    canonicalFinding.groups.find(candidate =>
      candidate.scopeKey === group.scopeKey) ?? group);
  const groupScopes = canonicalGroups.map(group =>
    reviewValidationGroupDecisionScope(canonicalFinding, group, context));
  const groupInheritance = childReviewDecisionInheritance(
    presentation,
    `validation ${finding.validationId}`);
  const groupPresentations = groupScopes.map(scope =>
    reviewDecisionPresentation(scope, groupInheritance));
  const directPages = finding.groups.length === 0
    ? loadedReviewChildPages(resource, "validation", finding.scopeKey)
    : [];
  const directTargets = directPages.flatMap(page => page.items)
    .flatMap(item => item.validationTarget ? [item.validationTarget] : []);
  const directInheritance = childReviewDecisionInheritance(
    presentation,
    `validation ${finding.validationId}`);
  const directTargetScopes = directTargets.map(target =>
    reviewValidationTargetDecisionScope(
      canonicalFinding,
      null,
      target,
      context));
  const directTargetPresentations = directTargetScopes.map(scope =>
    reviewDecisionPresentation(scope, directInheritance));
  const childScopes = finding.groups.length > 0
    ? groupScopes
    : directTargetScopes;
  const childPresentations = finding.groups.length > 0
    ? groupPresentations
    : directTargetPresentations;
  const visualState = reviewVisualState(
    presentation.visual,
    childPresentations.map(child =>
      reviewVisualState(child.visual, [], true)),
    true);
  const details = el(
    "details",
    `review-node review-node-outer review-node-finding dashboard-status-row dashboard-status-row-tone-${reviewVisualRail(visualState)}${reviewVisualClasses(visualState)}`);
  details.dataset.reviewFindingScopeKey = finding.scopeKey;
  details.dataset.reviewObservationScopeKey = finding.scopeKey;
  const session = activePageSession();
  const isExpanded = () =>
    session.expandedReviewFindingKeys.has(finding.scopeKey)
    || reviewFeedbackEditorIsOpen(decisionScope)
    || childScopes.some(reviewFeedbackEditorIsOpen);
  const open = () => {
    session.expandedReviewFindingKeys.add(finding.scopeKey);
    requestReviewRender();
    if (finding.groups.length === 0) {
      void ensureReviewChildPage("validation", finding.scopeKey);
    }
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(details);
    collapseReviewValidationFinding(finding);
    requestReviewRender();
  };
  const descendantFeedbackBadge = renderReviewFeedbackCountBadge(
    decisionScope,
    childScopes);
  details.open = isExpanded();
  const summary = el(
    "summary",
    "review-node-summary dashboard-status-row-summary review-node-summary-with-kind-icon");
  summary.classList.toggle(
    "review-node-summary-with-descendant-feedback",
    Boolean(descendantFeedbackBadge));
  const failed = finding.failedTargetCount > 0;
  const title = el(
    "span",
    "review-node-title",
    reviewSentenceLabel(failed
      ? `Validation \`${finding.validationId}\` failed`
      : `Validation \`${finding.validationId}\` result missing`));
  const validationCounts = el("span", "review-finding-counts");
  if (finding.failedTargetCount > 0) {
    validationCounts.append(renderReviewValidationStatusPill(
      "failed",
      finding.failedTargetCount));
  }
  if (finding.missingTargetCount > 0) {
    validationCounts.append(renderReviewValidationStatusPill(
      "missing",
      finding.missingTargetCount));
  }
  const targetCount = reviewValidationFindingTargetIds(finding).length;
  summary.setAttribute(
    "aria-label",
    `${failed ? "Failed" : "Missing"} validation ${finding.validationId} for ${countLabel(targetCount, "target")}`);
  summary.append(
    dashboardRowChevron(false),
    iconBadge("terminal", "review-node-icon review-root-kind-icon"),
    title);
  if (descendantFeedbackBadge) summary.append(descendantFeedbackBadge);
  summary.append(validationCounts);
  summary.append(renderReviewFindingControls(
    decisionScope,
    null,
    withDerivedReviewVisual(presentation, visualState)));
  details.append(summary);
  bindReviewDisclosureState(details, summary, isExpanded, open, close);
  appendReviewDecisionDetail(details, decisionScope);
  if (details.open) {
    const showsDirectTargets = finding.groups.length === 0;
    if (showsDirectTargets && !directPages.length) {
      details.append(renderReviewValidationCommandsPending());
      void ensureReviewChildPage("validation", finding.scopeKey);
      return details;
    }
    const body = el(
      "div",
      `dashboard-layered-body review-node-body${showsDirectTargets
        ? " review-full-bleed-body"
        : ""}`);
    const description = el(
      "p",
      "dashboard-layered-description review-node-description",
      finding.description ?? "This validation does not currently pass for every target.");
    if (showsDirectTargets) {
      const contextBody = el("div", "review-layered-context");
      contextBody.append(description);
      body.append(contextBody);
    }
    else {
      body.append(description);
    }
    if (!showsDirectTargets) {
      const groups = createReviewStructuralNodeStack();
      for (let index = 0; index < finding.groups.length; index++) {
        groups.append(renderReviewValidationGroup(
          canonicalFinding,
          finding.groups[index],
          groupScopes[index],
          groupPresentations[index],
          context));
      }
      body.append(groups);
    }
    else {
      body.append(renderReviewValidationTargetList(
        canonicalFinding,
        null,
        directTargets,
        directTargetScopes,
        directTargetPresentations,
        directPages,
        resource));
    }
    details.append(body);
  }
  return details;
}

/** Returns target identities represented by grouped or direct validation children. */
function reviewValidationFindingTargetIds(
  finding: TransformReviewValidationFinding): string[] {
  return finding.groups.length > 0
    ? finding.groups.flatMap(group => group.targetIds)
    : finding.directTargetIds ?? [];
}

/** Renders one deterministic exit-code group beneath a validation. */
function renderReviewValidationGroup(
  finding: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup,
  decisionScope: ReviewDecisionScope,
  presentation: ReviewDecisionPresentation,
  context: ReviewRenderContext): HTMLElement {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const pages = loadedReviewChildPages(
    resource,
    "validation-group",
    group.scopeKey);
  const targets = pages.flatMap(page => page.items)
    .flatMap(item => item.validationTarget ? [item.validationTarget] : []);
  const targetInheritance = childReviewDecisionInheritance(
    presentation,
    group.label);
  const targetScopes = targets.map(target =>
    reviewValidationTargetDecisionScope(
      finding,
      group,
      target,
      context));
  const targetPresentations = targetScopes.map(scope =>
    reviewDecisionPresentation(scope, targetInheritance));
  const visualState = reviewVisualState(
    presentation.visual,
    targetPresentations.map(target =>
      reviewVisualState(target.visual, [], true)),
    true);
  const details = el(
    "details",
    `dashboard-layered-card review-node review-node-middle review-node-card review-validation-group${reviewVisualClasses(visualState)}`);
  details.dataset.reviewValidationGroupKey = group.scopeKey;
  const session = activePageSession();
  const isExpanded = () =>
    session.expandedReviewFindingGroupKeys.has(group.scopeKey)
    || reviewFeedbackEditorIsOpen(decisionScope)
    || targetScopes.some(reviewFeedbackEditorIsOpen);
  const open = () => {
    session.expandedReviewFindingKeys.add(finding.scopeKey);
    session.expandedReviewFindingGroupKeys.add(group.scopeKey);
    requestReviewRender();
    void ensureReviewChildPage("validation-group", group.scopeKey);
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(details);
    collapseReviewValidationGroup(group);
    requestReviewRender();
  };
  const descendantFeedbackBadge = renderReviewFeedbackCountBadge(
    decisionScope,
    targetScopes);
  details.open = isExpanded();
  const summary = el("summary", "review-node-summary review-group-summary");
  summary.classList.toggle(
    "review-node-summary-with-descendant-feedback",
    Boolean(descendantFeedbackBadge));
  summary.append(
    dashboardRowChevron(false),
    el("span", "review-node-title", reviewSentenceLabel(group.label)));
  if (descendantFeedbackBadge) summary.append(descendantFeedbackBadge);
  summary.append(renderReviewValidationStatusPill(
    group.status === "missing" ? "missing" : "failed",
    group.status === "missing"
      ? group.missingTargetCount
      : group.failedTargetCount));
  summary.append(renderReviewFindingControls(
    decisionScope,
    null,
    withDerivedReviewVisual(presentation, visualState)));
  details.append(summary);
  bindReviewDisclosureState(details, summary, isExpanded, open, close);
  if (shouldRenderReviewDecisionDetail(
    presentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(details, decisionScope);
  }
  if (details.open) {
    if (!pages.length) {
      details.append(renderReviewValidationCommandsPending());
      void ensureReviewChildPage("validation-group", group.scopeKey);
      return details;
    }
    const body = el(
      "div",
      "dashboard-layered-body dashboard-layered-card-body review-node-body review-full-bleed-body");
    const contextBody = el("div", "review-layered-context");
    contextBody.append(el(
      "p",
      "dashboard-layered-description review-node-description",
      group.description));
    body.append(contextBody);
    body.append(renderReviewValidationTargetList(
      finding,
      group,
      targets,
      targetScopes,
      targetPresentations,
      pages,
      resource));
    details.append(body);
  }
  return details;
}

/** Renders one grouped or direct lazy validation-target collection. */
function renderReviewValidationTargetList(
  finding: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup | null,
  targets: TransformReviewValidationTargetSummary[],
  targetScopes: ReviewDecisionScope[],
  targetPresentations: ReviewDecisionPresentation[],
  pages: TransformReviewChildPage[],
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null): HTMLElement {
  const parentKind = group ? "validation-group" : "validation";
  const parentKey = group?.scopeKey ?? finding.scopeKey;
  const targetCount = group?.targetCount ?? finding.directTargetIds?.length ?? 0;
  const list = el(
    "div",
    "dashboard-layered-list review-node-children review-node-children-connected");
  if (group) list.classList.add("review-flat-leaf-list");
  list.setAttribute("role", "list");
  const cap = targetCount > 0
    ? renderReviewLeafListCap(
      reviewValidationTargetsExpansion(finding, group),
      {
        description: `${countLabel(targetCount, "command run")}${shouldHideSingleTarget()
          ? ""
          : ` · ${countLabel(targetCount, "target")}`}`,
        descriptionIcon: "terminal",
      })
    : null;
  if (group && cap) list.append(cap);
  for (let index = 0; index < targets.length; index++) {
    list.append(renderReviewValidationTarget(
      finding,
      group,
      targets[index],
      targetScopes[index],
      targetPresentations[index]));
  }
  const continuation = renderReviewChildContinuation(
    parentKind,
    parentKey,
    pages,
    resource,
    () => group
      ? activePageSession(resource!).expandedReviewFindingGroupKeys.has(group.scopeKey)
      : activePageSession(resource!).expandedReviewFindingKeys.has(finding.scopeKey));
  if (continuation) list.append(continuation);
  return group
    ? list
    : renderReviewDirectLeafSection(cap, list);
}

/** Renders one flat validation-command loading body beneath its owning summary. */
function renderReviewValidationCommandsPending(): HTMLElement {
  return renderDashboardLayeredRowPendingBody(
    "Loading validation commands");
}

/** Renders the shared failed/missing validation count vocabulary. */
function renderReviewValidationStatusPill(
  status: "failed" | "missing",
  count: number): HTMLElement {
  const plural = count === 1 ? "validation" : "validations";
  const badge = dashboardSummaryPill(
    null,
    `${status} ${plural}`,
    count,
    status === "failed" ? "error" : "warning");
  badge.dataset.reviewSummaryPriority = status === "failed" ? "20" : "10";
  return badge;
}

/** Renders one lazily paged validation target row. */
function renderReviewValidationTarget(
  finding: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup | null,
  target: TransformReviewValidationTargetSummary,
  targetScope: ReviewDecisionScope,
  targetPresentation: ReviewDecisionPresentation): HTMLElement {
  const targetVisualState = reviewVisualState(
    targetPresentation.visual,
    [],
    true);
  const targetDecisionClass = `${reviewVisualClasses(targetVisualState)}${targetPresentation.visualIsInherited
    ? " review-decision-inherited"
    : ""}`;
  const row = el(
    "details",
    `dashboard-layered-row review-node review-node-middle review-node-connected review-finding-target${targetDecisionClass}`);
  row.setAttribute("role", "listitem");
  const session = activePageSession();
  const isExpanded = () =>
    session.expandedReviewFindingTargetKeys.has(target.scopeKey)
    || reviewFeedbackEditorIsOpen(targetScope);
  const open = () => {
    session.expandedReviewFindingKeys.add(finding.scopeKey);
    if (group) session.expandedReviewFindingGroupKeys.add(group.scopeKey);
    session.expandedReviewFindingTargetKeys.add(target.scopeKey);
    session.reviewDetailLoadErrors.delete(target.scopeKey);
    requestReviewRender();
    void ensureReviewNode(
      target.scopeKey,
      0,
      target.contentRevision);
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(row);
    session.expandedReviewFindingTargetKeys.delete(target.scopeKey);
    session.reviewDetailLoadErrors.delete(target.scopeKey);
    state.activePage?.disposeDetail(reviewNodeDetailSlot(target.scopeKey));
    requestReviewRender();
  };
  row.open = isExpanded();
  const availableCommand = String(
    target.executedCommand
    ?? target.contractCommand
    ?? "").trim();
  const targetSummary = el(
    "summary",
    `dashboard-layered-row-summary dashboard-layered-command-summary review-node-summary review-finding-target-summary${availableCommand
      ? " dashboard-layered-command-summary-with-command review-finding-target-summary-command"
      : ""}${shouldHideSingleTarget()
      ? " dashboard-layered-command-summary-single-target review-finding-target-summary-single-target"
      : ""}`);
  const commandText = availableCommand || finding.validationId;
  const command = el(
    "code",
    "dashboard-layered-command-title review-finding-target-title",
    commandText);
  const targetBadge = el(
    "span",
    "dashboard-change-summary-badge dashboard-layered-command-target review-finding-target-badge");
  targetBadge.setAttribute("aria-label", `Target ${target.targetId}`);
  targetBadge.append(el("span", "dashboard-change-summary-label", target.targetId));
  targetSummary.setAttribute(
    "aria-label",
    `${target.status === "failed" ? "Failed" : "Missing"} validation ${finding.validationId} for target ${target.targetId}: ${commandText}`);
  targetSummary.append(
    dashboardRowChevron(false),
    iconBadge("terminal", "dashboard-layered-command-icon review-node-icon"),
    command);
  if (!shouldHideSingleTarget()) targetSummary.append(targetBadge);
  targetSummary.append(
    dashboardCommandExitBadge(
      target.exitCode,
      "dashboard-layered-command-exit review-finding-target-exit",
      true),
    renderReviewFindingControls(
      targetScope,
      evidenceRoute({
        returnTo: "review",
        validation: {
          targetId: target.targetId,
          validationId: finding.validationId,
        },
      }),
      targetPresentation));
  row.append(targetSummary);
  bindReviewDisclosureState(row, targetSummary, isExpanded, open, close);
  if (shouldRenderReviewDecisionDetail(
    targetPresentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(row, targetScope);
  }
  if (row.open) {
    row.append(renderReviewValidationTargetDetail(target));
    if (!activePageSession().reviewDetailLoadErrors.has(target.scopeKey)) {
      void ensureReviewNode(
        target.scopeKey,
        0,
        target.contentRevision);
    }
  }
  return row;
}

/** Renders exact persisted validation detail for one affected target. */
function renderReviewValidationTargetDetail(
  target: TransformReviewValidationTargetSummary): HTMLElement {
  const detail = el(
    "div",
    "dashboard-layered-command-detail review-node-detail review-finding-target-detail");
  detail.classList.add("dashboard-layered-row-detail");
  const node = state.activePage?.details.get(
    reviewNodeDetailSlot(target.scopeKey)) as TransformReviewNodeDetail | undefined;
  const loadError = activePageSession().reviewDetailLoadErrors.get(target.scopeKey);
  if (loadError) {
    detail.append(dashboardCommandViewerBody({
      outputPreviewError: loadError,
      emptyOutput: "Unable to load validation output.",
    }));
    return detail;
  }
  if (!node) {
    detail.append(renderDashboardLayeredRowPendingBody(
      "Loading validation output"));
    return detail;
  }
  detail.append(dashboardCommandViewerBody({
    outputPath: node.outputPath,
    outputPathKind: "validation-output",
    outputPreview: node.outputPreview?.output,
    outputPreviewTruncated: node.outputPreview?.truncated,
    emptyOutput: node.outputUnavailable
      ? "Validation output artifact is unavailable."
      : target.status === "missing"
      ? "No current validation result."
      : "No validation output was captured.",
  }));
  return detail;
}
/** Builds the route for the revision-consistent review page. */
export function reviewPageRoute(): string {
  return scopedApiPath("review/page");
}
/** Builds the route for one cursor-bounded Review child page. */
export function reviewChildrenRoute(
  parentKey: string,
  cursor?: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  revision?: string,
  projection: ReviewChildProjection = "locations"): string {
  const query = new URLSearchParams({
    limit: String(limit),
  });
  if (projection !== "locations") query.set("projection", projection);
  if (cursor) query.set("cursor", cursor);
  if (targetId && targetId !== "all") query.set("target", targetId);
  if (revision) query.set("revision", revision);
  return `${scopedApiPath(
    `review/children/${encodeURIComponent(parentKey)}`)}?${query}`;
}
/** Builds the page-owned slot for one Review child cursor. */
function reviewChildPageSlot(
  parentKind: string,
  parentKey: string,
  cursor?: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations"): string {
  return `children:${parentKind}:${parentKey}:${targetId || "all"}:${projection}:${limit}:${cursor || "root"}`;
}
/** Builds the active continuation identity for one Review child projection. */
function reviewChildContinuationKey(
  parentKind: string,
  parentKey: string,
  projection: ReviewChildProjection): string {
  return `${parentKind}:${parentKey}:${projection}`;
}
/** Loads one cursor page for any Review parent. */
export function loadReviewChildPage(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  parentKind: string,
  parentKey: string,
  cursor?: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations"): Promise<TransformReviewChildPage> {
  const slot = reviewChildPageSlot(
    parentKind,
    parentKey,
    cursor,
    targetId,
    limit,
    projection);
  const page = resource.data as ReviewPage | undefined;
  const validationParent = parentKind === "validation"
    || parentKind === "validation-group";
  const revision = validationParent
    ? page?.findingsRevision
    : page?.reviewRevision;
  return resource.loadDetail(slot, signal =>
    getJson<TransformReviewChildPage>(
      reviewChildrenRoute(
        parentKey,
        cursor,
        targetId,
        limit,
        revision,
        projection),
      signal));
}
/** Returns one accepted cursor chain in server order. */
function loadedReviewChildPages(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  parentKind: string,
  parentKey: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations"): TransformReviewChildPage[] {
  if (!resource) return [];
  const pages: TransformReviewChildPage[] = [];
  const seen = new Set<string>();
  let cursor: string | undefined;
  while (true) {
    const page = resource.details.get(
      reviewChildPageSlot(
        parentKind,
        parentKey,
        cursor,
        targetId,
        limit,
        projection)) as
      TransformReviewChildPage | undefined;
    if (!page
      || page.operation !== "review.children"
      || page.parentKind !== parentKind
      || page.parentKey !== parentKey
      || page.projection !== projection
      || norm(page.targetId ?? "all") !== norm(targetId ?? "all")) break;
    pages.push(page);
    if (!page.nextCursor || !seen.add(page.nextCursor)) break;
    cursor = page.nextCursor;
  }
  return pages;
}
/** Loads one Review child cursor once and preserves the current scroll position. */
async function ensureReviewChildPage(
  parentKind: string,
  parentKey: string,
  cursor?: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations",
  requestRender = true): Promise<boolean> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource || resource.key !== "review") return false;
  const slot = reviewChildPageSlot(
    parentKind,
    parentKey,
    cursor,
    targetId,
    limit,
    projection);
  const session = activePageSession(resource);
  if (resource.details.has(slot)) return true;
  let load = session.reviewChildLoads.get(slot);
  if (!load) {
    session.detailLoadingKeys.add(slot);
    load = loadReviewChildPage(
      resource,
      parentKind,
      parentKey,
      cursor,
      targetId,
      limit,
      projection)
      .then(() => {
        if (requestRender
            && state.activePage === resource
            && state.currentView === "review"
            && reviewChildParentExpanded(
              session,
              parentKind,
              parentKey)) {
          requestReviewRender();
        }
        return true;
      })
      .catch(error => {
        if (!PageResource.isCancellation(error)) {
          console.warn("Failed to load Review children.", error);
          session.reviewDetailLoadErrors.set(
            parentKey,
            error instanceof Error ? error.message : "Unable to load Review children.");
          if (requestRender && !cursor && state.activePage === resource && state.currentView === "review"
            && reviewChildParentExpanded(session, parentKind, parentKey)) requestReviewRender();
        }
        return false;
      })
      .finally(() => {
        if (session.reviewChildLoads.get(slot) === load) {
          session.detailLoadingKeys.delete(slot);
          session.reviewChildLoads.delete(slot);
        }
      });
    session.reviewChildLoads.set(slot, load);
  }
  return await load;
}
/** Returns whether one paged Review parent is still expanded. */
function reviewChildParentExpanded(
  session: ReturnType<typeof activePageSession>,
  parentKind: string,
  parentKey: string): boolean {
  if (parentKind === "group") {
    return session.expandedReviewGroupKeys.has(parentKey);
  }
  if (parentKind === "change") {
    return session.reviewExpansion.isChangeExpanded(parentKey);
  }
  if (parentKind === "validation") {
    return session.expandedReviewFindingKeys.has(parentKey);
  }
  if (parentKind === "validation-group") {
    return session.expandedReviewFindingGroupKeys.has(parentKey);
  }
  return false;
}
/** Loads one complete bounded child chain for validation bulk actions. */
async function ensureAllReviewChildPages(
  parentKind: string,
  parentKey: string,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations"): Promise<void> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource) return;
  await loadContinuationChain<TransformReviewChildPage, string | undefined>(
    undefined,
    async cursor => {
      const loaded = await ensureReviewChildPage(
        parentKind,
        parentKey,
        cursor,
        targetId,
        limit,
        projection,
        false);
      if (!loaded) return null;
      return resource.details.get(reviewChildPageSlot(
        parentKind,
        parentKey,
        cursor,
        targetId,
        limit,
        projection)) as TransformReviewChildPage | undefined ?? null;
    },
    page => page.nextCursor ?? null,
    cursor => cursor ?? "root",
    () => state.activePage === resource);
}
/** Releases every cursor page retained for one Review parent. */
function clearReviewChildPages(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  parentKind: string,
  parentKey: string): void {
  reviewChildContinuations.disconnect(
    reviewChildContinuationKey(parentKind, parentKey, "locations"));
  reviewChildContinuations.disconnect(
    reviewChildContinuationKey(parentKind, parentKey, "files"));
  if (!resource) return;
  const prefix = `children:${parentKind}:${parentKey}:`;
  const session = activePageSession(resource);
  for (const slot of [...session.detailLoadingKeys]) {
    if (!slot.startsWith(prefix)) continue;
    resource.disposeDetail(slot);
    session.detailLoadingKeys.delete(slot);
    session.reviewChildLoads.delete(slot);
    const changeLoadKey = `change:${slot}`;
    session.detailLoadingKeys.delete(changeLoadKey);
    session.reviewChildLoads.delete(changeLoadKey);
  }
  for (const slot of [...resource.details.keys()]) {
    if (slot.startsWith(prefix)) resource.disposeDetail(slot);
  }
}
/** Builds the route for one exact Review node. */
export function reviewNodeRoute(
  scopeKey: string,
  contextLines = 0,
  findingsRevision?: string,
  contentRevision?: string): string {
  const route = scopedApiPath(`review/nodes/${encodeURIComponent(scopeKey)}`);
  const query = new URLSearchParams();
  if (contextLines > 0) query.set("context", String(contextLines));
  if (findingsRevision) query.set("findingsRevision", findingsRevision);
  if (contentRevision) query.set("contentRevision", contentRevision);
  return query.size > 0 ? `${route}?${query}` : route;
}
/** Builds the page-owned slot for one exact Review node. */
function reviewNodeDetailSlot(scopeKey: string, contextLines = 0): string {
  return `node:${scopeKey}:context:${contextLines}`;
}
/** Loads one exact Review node. */
export function loadReviewNode(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  scopeKey: string,
  contextLines = 0,
  contentRevision = reviewValidationTargetContentRevision(
    resource,
    scopeKey)): Promise<TransformReviewNodeDetail> {
  const slot = reviewNodeDetailSlot(scopeKey, contextLines);
  const findingsRevision = (resource.data as ReviewPage | undefined)?.findingsRevision;
  return resource.loadDetail(slot, signal =>
    getJson<TransformReviewNodeDetail>(
      reviewNodeRoute(
        scopeKey,
        contextLines,
        findingsRevision,
        contentRevision),
      signal));
}
/** Returns the cached content revision for one lazily loaded validation target. */
function reviewValidationTargetContentRevision(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  scopeKey: string): string | undefined {
  for (const detail of resource.details.values()) {
    if (detail.operation !== "review.children") continue;
    const target = detail.items.find(item =>
      item.validationTarget?.scopeKey === scopeKey)?.validationTarget;
    if (target?.contentRevision) return target.contentRevision;
  }
  return undefined;
}
/** Loads one exact Review node once under the active page owner. */
async function ensureReviewNode(
  scopeKey: string,
  contextLines = 0,
  contentRevision?: string,
  requestRender = true): Promise<boolean> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource || resource.key !== "review") return false;
  const slot = reviewNodeDetailSlot(scopeKey, contextLines);
  const session = activePageSession(resource);
  if (resource.details.has(slot)) return true;
  if (session.detailLoadingKeys.has(slot)) return false;
  session.detailLoadingKeys.add(slot);
  try {
    await loadReviewNode(resource, scopeKey, contextLines, contentRevision);
    session.reviewDetailLoadErrors.delete(scopeKey);
    if (requestRender
        && state.activePage === resource
        && state.currentView === "review"
        && reviewNodeExpanded(session, scopeKey)) {
      requestReviewRender();
    }
    return true;
  }
  catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load Review node.", error);
      session.reviewDetailLoadErrors.set(
        scopeKey,
        error instanceof Error ? error.message : "Unable to load Review detail.");
      if (requestRender
          && state.activePage === resource
          && state.currentView === "review"
          && reviewNodeExpanded(session, scopeKey)) {
        requestReviewRender();
      }
    }
    return false;
  }
  finally {
    session.detailLoadingKeys.delete(slot);
  }
}
/** Returns whether one lazily loaded Review node is still expanded. */
function reviewNodeExpanded(
  session: ReturnType<typeof activePageSession>,
  scopeKey: string): boolean {
  return session.expandedReviewFindingTargetKeys.has(scopeKey)
    || session.reviewExpansion.isChangeExpanded(scopeKey)
    || session.reviewExpansion.isLocationExpanded(scopeKey);
}
/** Returns progressively hydrated Review changes keyed by canonical identity. */
function loadedReviewChangeDetails(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null =
    state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null):
  Record<string, ReviewChangeHydration> {
  if (!resource) return {};
  const projection = activeReviewChangeProjection();
  const details = [...resource.details.values()]
    .filter((detail): detail is TransformReviewNodeDetail =>
      detail.operation === "review.node"
      && detail.scopeKind === "change"
      && Boolean(detail.change));
  return Object.fromEntries(details.map(detail => {
    const changeKey = detail.scopeKey;
    const fullPages = loadedReviewChildPages(
      resource,
      "change",
      changeKey,
      state.reviewTargetFilter,
      reviewChildPageSize,
      projection);
    const compactPages = loadedReviewChildPages(
      resource,
      "change",
      changeKey,
      state.reviewTargetFilter,
      compactReviewExampleLimit,
      "representatives");
    const compactPresentation = reviewChangeUsesCompactPresentation(
      activePageSession(resource),
      changeKey,
      detail.change?.stats?.locationCount);
    const pages = compactPresentation && compactPages.length
      ? compactPages
      : fullPages.length ? fullPages : compactPages;
    const pageLocations = pages.flatMap(page => page.items)
      .flatMap(item => item.location ? [item.location] : []);
    const pageFiles = pages.flatMap(page => page.items)
      .flatMap(item => item.file ? [{
        ...item.file,
        scopeKey: item.scopeKey,
      }] : []);
    const locations = Object.fromEntries(pageLocations.map(location => [
        location.key,
        { ...location, line: location.line ?? location.newStart },
      ]));
    const locationKeys = pageLocations.map(location => location.key);
    return [changeKey, {
      change: {
        ...detail.change!,
        key: changeKey,
        locationKeys,
      },
      locations,
      issues: detail.issues ?? {},
      patterns: detail.patterns ?? {},
      files: pageFiles,
    }];
  }));
}
/** Builds one Review projection with any page-owned lazy changes hydrated. */
function activeReviewProjection(snapshot: TransformReviewIndex) {
  return reviewIndexProjection(
    snapshot,
    loadedReviewChangeDetails());
}
/** Loads one change's metadata and the requested location projection. */
async function ensureReviewChange(
  changeKey: string,
  compact = false,
  requestRender = true): Promise<boolean> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource || resource.key !== "review") return false;
  const session = activePageSession(resource);
  const targetId = state.reviewTargetFilter;
  const nodeSlot = reviewNodeDetailSlot(changeKey);
  const defaultPageSize = compact ? compactReviewExampleLimit : reviewChildPageSize;
  const projection = compact ? "representatives" : activeReviewChangeProjection();
  const childSlot = reviewChildPageSlot(
    "change",
    changeKey,
    undefined,
    targetId,
    defaultPageSize,
    projection);
  const slots = [nodeSlot, childSlot];
  if (slots.every(slot => resource.details.has(slot))) return true;
  const loadingKey = `change:${childSlot}`;
  const pending = session.reviewChildLoads.get(loadingKey);
  if (pending) return pending;
  session.detailLoadingKeys.add(loadingKey);
  session.reviewDetailLoadErrors.delete(changeKey);
  const loads: Promise<unknown>[] = [];
  if (!resource.details.has(nodeSlot)) {
    loads.push(loadReviewDiffData(
      resource, nodeSlot, () => {}, () => loadReviewNode(resource, changeKey)));
  }
  if (!resource.details.has(childSlot)) {
    loads.push(ensureReviewChildPage(
      "change", changeKey, undefined, targetId, defaultPageSize, projection, false));
  }
  const load = Promise.allSettled(loads)
    .then(outcomes => {
      for (const outcome of outcomes) {
        if (outcome.status === "rejected") throw outcome.reason;
      }
      if (requestRender
        && state.activePage === resource
        && state.currentView === "review"
        && session.reviewExpansion.isChangeExpanded(changeKey)) {
        requestReviewRender();
      }
      return slots.every(slot => resource.details.has(slot));
    })
    .catch(error => {
      if (!PageResource.isCancellation(error)) {
        console.warn("Failed to load Review change.", error);
        session.reviewDetailLoadErrors.set(
          changeKey,
          error instanceof Error ? error.message : "Unable to load Review change.");
      }
      return false;
    })
    .finally(() => {
      if (session.reviewChildLoads.get(loadingKey) === load) {
        session.detailLoadingKeys.delete(loadingKey);
        session.reviewChildLoads.delete(loadingKey);
      }
      if (state.activePage === resource && state.currentView === "review") {
        reviewBulkViewportHydrator.schedule();
      }
    });
  session.reviewChildLoads.set(loadingKey, load);
  return load;
}
/** Loads the region diff for an expanded review location. */
export function loadReviewLocation(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  detailKey: string,
  locationKey: string,
  contextLines = activeReviewContextLines()): Promise<TransformReviewNodeDetail> {
  const slot = reviewLocationDetailSlot(detailKey, contextLines);
  return resource.loadDetail(slot, signal =>
    getJson<TransformReviewNodeDetail>(
      reviewNodeRoute(locationKey, contextLines),
      signal))
    .then(detail => {
      reviewDiffDetailCache(resource).set(
        slot,
        detail,
        activePageSession(resource).reviewExpansion.isLocationExpanded(detailKey));
      return detail;
    });
}

/** Loads one canonical grouped-file Review node through the shared detail cache. */
function loadReviewFileDetail(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  detailKey: string,
  scopeKey: string): Promise<TransformReviewNodeDetail> {
  const slot = reviewFileDetailSlot(detailKey);
  return resource.loadDetail(slot, signal =>
    getJson<TransformReviewNodeDetail>(
      reviewNodeRoute(scopeKey),
      signal))
    .then(detail => {
      reviewDiffDetailCache(resource).set(
        slot,
        detail,
        activePageSession(resource).reviewExpansion.isLocationExpanded(detailKey));
      return detail;
    });
}

/** Builds the page-owned cache slot for one canonical grouped Review file. */
function reviewFileDetailSlot(fileKey: string): string {
  return `review-file:${fileKey}`;
}

/** Builds the page-owned cache slot for one context-sensitive location detail. */
export function reviewLocationDetailSlot(
  locationKey: string,
  contextLines = activeReviewContextLines()): string {
  return `location:${locationKey}:context:${contextLines}`;
}
/** Returns the bounded detail cache owned by one review page resource. */
function reviewDiffDetailCache(
  resource: PageResource<TransformReviewIndex, ReviewDetail>):
  WeightedLruCache<string, TransformReviewNodeDetail> {
  let cache = reviewDiffDetailCaches.get(resource);
  if (cache) return cache;
  cache = new WeightedLruCache({
    maxEntries: reviewDiffDetailCacheEntries,
    maxWeight: reviewDiffDetailCacheWeight,
    weight: reviewDiffDetailWeight,
    evicted: key => resource.disposeDetail(key),
  });
  reviewDiffDetailCaches.set(resource, cache);
  return cache;
}

/** Estimates retained diff-detail memory without serializing the diff. */
function reviewDiffDetailWeight(detail: TransformReviewNodeDetail): number {
  const location = detail.location;
  const strings = [
    detail.diff,
    detail.file?.rawPatch,
    detail.file?.hunksJson,
    detail.file?.diffDigest,
    detail.reviewRevision,
    detail.transformId,
    detail.transformName,
    location?.key,
    location?.targetId,
    location?.editKey,
    location?.file,
    location?.nextAction,
    ...(detail.locations ?? []).flatMap(item => [
      item.key,
      item.targetId,
      item.editKey,
      item.file,
      item.nextAction,
    ]),
  ];
  return 512 + strings.reduce((total, value) => total + String(value ?? "").length * 2, 0);
}

/** Removes cache metadata rejected by the authoritative PageResource detail map. */
function syncReviewDiffDetailCache(
  resource: PageResource<TransformReviewIndex, ReviewDetail>): void {
  reviewDiffDetailCaches.get(resource)?.prune(
    (detail, key) => resource.details.get(key) === detail);
}

/** Updates retained details for one location without removing their fetched data. */
function retainReviewLocationDetails(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  locationKey: string,
  pinned: boolean): void {
  if (!resource) return;
  const cache = reviewDiffDetailCache(resource);
  const activeContextLines = activeReviewContextLines();
  for (const contextLines of [0, reviewRegionContextLines]) {
    const slot = reviewLocationDetailSlot(locationKey, contextLines);
    const detail = resource.details.get(slot) as TransformReviewNodeDetail | undefined;
    if (!detail) continue;
    const activePinned = pinned && contextLines === activeContextLines;
    if (cache.get(slot)) cache.pin(slot, activePinned);
    else cache.set(slot, detail, activePinned);
  }
}

/** Updates retained cache state for one grouped Review file detail. */
function retainReviewFileDetail(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  fileKey: string,
  pinned: boolean): void {
  if (!resource) return;
  const slot = reviewFileDetailSlot(fileKey);
  const detail = resource.details.get(slot) as TransformReviewNodeDetail | undefined;
  if (!detail) return;
  const cache = reviewDiffDetailCache(resource);
  if (cache.get(slot)) cache.pin(slot, pinned);
  else cache.set(slot, detail, pinned);
}

/** Clears every cached review diff detail owned by one page resource. */
function clearReviewDiffDetailCache(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null): void {
  if (!resource) return;
  reviewDiffDetailCaches.get(resource)?.clear();
  reviewDiffDetailCaches.delete(resource);
}

/** Releases every context variant retained for one location detail. */
function disposeReviewLocationDetails(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  locationKey: string): void {
  if (!resource) return;
  const cache = reviewDiffDetailCaches.get(resource);
  for (const contextLines of [0, reviewRegionContextLines]) {
    const slot = reviewLocationDetailSlot(locationKey, contextLines);
    if (!cache?.delete(slot)) resource.disposeDetail(slot);
  }
}

/** Binds controls owned by the active review page. */
export function bindReviewControls(): void {
  bindControl("review-search", "input", event =>
    setReviewFilter("search", (event.target as HTMLInputElement | null)?.value));
  bindControl("review-collapse-expanded", "click", collapseExpandedReviewRows);
}

/** Renders the review tab as recursive groups, mechanical changes, and locations. */
export function renderReview(snapshot: ReviewPage) {
  applyReviewFeedbackButtonLayout(state.userPreferences.inlineReviewFeedbackButtons);
  if (reviewRenderFrame !== null) {
    cancelAnimationFrame(reviewRenderFrame);
    reviewRenderFrame = null;
  }
  const session = activePageSession();
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail>;
  pruneReviewChildContinuations();
  syncReviewDiffDetailCache(resource);
  reviewChangeRenderInputs = new Map();
  reviewLocationRenderInputs = new Map();
  reviewFileRenderInputs = new Map();
  syncTransformTargetFilterVisibility(
    "review-target-filter",
    () => { state.reviewTargetFilter = "all"; });
  if (session.reviewDecisionState !== snapshot.decisionState) {
    session.reviewDetailLoadErrors.clear();
  }
  syncReviewDecisionState(snapshot);
  const iterationAction = renderReviewIterationAction(snapshot, {
    rerender: requestReviewRender,
    applyDecisionState: applyReviewDecisionState,
  });
  const projection = activeReviewProjection(snapshot);
  const renderContext = createReviewRenderContext(projection, {
    requestRender: requestReviewRender,
    ensureLocation: async (key, location) => {
      await ensureReviewLocation(key, location);
    },
    locationKey: reviewLocationKey,
  });
  const rootGroups = projection.groups;
  const allFindings = snapshot.findings?.validations ?? [];
  renderReviewSummary(snapshot, projection, iterationAction);
  const includeChanges = state.reviewTypeFilter === "all"
    || state.reviewTypeFilter === "change";
  const groups = includeChanges ? reviewFilteredGroups(rootGroups) : [];
  const findings = reviewFilteredFindings(allFindings);
  const totalRows = rootGroups.length + allFindings.length;
  const footnote = document.getElementById("review-footnote");
  const footnoteMessage = session.reviewActionError ?? "";
  if (footnote) {
    footnote.hidden = !footnoteMessage;
    const text = footnote.querySelector(".dashboard-footnote-text");
    if (text) text.textContent = footnoteMessage;
  }
  replace("review-cards", [
    reviewAggregateChangesBadge(snapshot),
    reviewCountPill(totalRows, "entry", "entries"),
  ]);
  renderReviewFilterControls(rootGroups, allFindings);
  renderReviewOptionsControl(snapshot);
  renderReviewCollapseControl();
  renderReviewActiveFilters();
  const visibleRows = groups.length + findings.length;
  text(
    "review-list-foot",
    `Showing ${visibleRows} of ${totalRows} ${totalRows === 1 ? "entry" : "entries"}`);
  const rows = [
    ...groups.map(group => renderReviewGroup(group, renderContext)),
    ...findings.map(finding =>
      renderReviewValidationFinding(finding, renderContext)),
  ];
  if (rows.length > 0) {
    replace("review-edit-groups", rows);
  } else if (projection.status === "pending" && includeChanges) {
    replace("review-edit-groups", [el("p", "empty review-classification-pending", "Loading…")]);
  } else if (totalRows === 0) {
    replace("review-edit-groups", [el("p", "empty", "No review rows yet.")]);
  } else {
    replace("review-edit-groups", [el("p", "empty review-filter-empty", "No review rows match the current filters.")]);
  }
  syncReviewBulkViewport();
}
/** Renders the current persisted Review summary. */
function renderReviewSummary(
  snapshot: ReviewPage,
  projection: ReviewIndexProjection,
  iterationAction: HTMLButtonElement | null): void {
  const iterationInProgress = transformIterationRunning(state.statusResource?.data);
  const canSubmitReview = !iterationInProgress
    && iterationAction !== null
    && !iterationAction.disabled;
  const reviewReady = reviewDecisionsEnabled()
    && projection.status !== "pending"
    && projection.groups.length + (snapshot.findings?.validations?.length ?? 0) > 0;
  const statusTooltip = canSubmitReview
      ? iterationAction.title
      : "Review the changes and submit any feedback";
  const status = iterationInProgress
    ? dashboardIterationInProgressAction()
    : canSubmitReview
      ? dashboardSummaryTextPill(
        "send",
        "submit review",
        "info",
        statusTooltip,
        null,
        () => iterationAction.click())
    : reviewReady
      ? dashboardSummaryTextPill(
        "check-circle",
        "ready for review",
        "info",
        statusTooltip,
        null,
        showReviewChangesAndFindings)
      : null;
  if (canSubmitReview) status?.setAttribute("aria-haspopup", "dialog");
  const secondaryOptions = [
    createReviewContractOption(snapshot.contractCreationDefaults, requestReviewRender),
    createReviewRefineOption(snapshot, requestReviewRender),
  ].filter((option): option is ToggleDropdownOption => option !== null);
  const optionsMenu = secondaryOptions.length
    ? document.getElementById("review-secondary-options") ?? el("div", "dashboard-select") : null;
  if (optionsMenu) {
    optionsMenu.id = "review-secondary-options";
    optionsMenu.setAttribute("aria-label", "Additional review actions");
  }
  replace("review-summary-metrics", [
    ...(status ? [status] : []),
    ...(optionsMenu ? [optionsMenu] : []),
  ]);
  if (optionsMenu) renderToggleDropdown("review-secondary-options", secondaryOptions,
    {
      actionItems: true,
      buttonVariant: "summary-pill",
      buttonTooltip: "Additional review actions",
      iconName: "ellipsis-horizontal",
    });
  replace("review-summary-body", [reviewSummaryDescription(snapshot.summary, projection)]);
  const observations = projection.status === "pending"
    ? []
    : snapshot.summary?.observations ?? [];
  setHidden("review-observations-panel", observations.length === 0);
  replace(
    "review-observations-count",
    observations.length ? [reviewCountPill(observations.length, "observation", "observations")] : []);
  replace(
    "review-observations-body",
    observations.map(observation =>
      reviewSummaryObservationRow(observation, projection)));
}

/** Expands review panels before scrolling to changes and findings. */
function showReviewChangesAndFindings(): void {
  const changes = document.querySelector<HTMLElement>(".review-panel");
  expandDashboardPanel(document.getElementById("review-observations-panel"));
  expandDashboardPanel(changes);
  requestAnimationFrame(() => {
    changes?.scrollIntoView({ block: "start" });
    reviewBulkViewportHydrator.schedule();
  });
}

/** Creates a neutral Review count pill. */
function reviewCountPill(count: number, singular: string, plural: string): HTMLElement {
  const label = count === 1 ? singular : plural;
  const pill = dashboardSummaryPill(
    null,
    label,
    count,
    "neutral");
  pill.setAttribute("aria-label", `${count} ${label}`);
  return pill;
}

/** Renders the generated summary when it matches the active Review. */
function reviewSummaryDescription(
  summary: TransformReviewSummary | null,
  projection: ReviewIndexProjection): HTMLElement {
  const overview = el("section", "review-summary-section review-summary-overview");
  if (projection.status === "pending") {
    overview.append(el(
      "p",
      "dashboard-panel-description review-summary-empty subtle",
      "Preparing the review summary…"));
    return overview;
  }
  if (!summary) {
    overview.append(el(
      "p",
      "dashboard-panel-description review-summary-empty subtle",
      "No review summary yet."));
    return overview;
  }
  overview.append(el(
    "p",
    "dashboard-panel-description",
    summary.summary));
  return overview;
}

/** Creates one persisted observation row with optional semantic Review navigation. */
function reviewSummaryObservationRow(
  observation: TransformReviewSummaryObservation,
  projection: ReviewIndexProjection): HTMLElement {
  const navigable = observation.scopes.length > 0;
  const content = el(
    "div",
    `dashboard-navigation-row-content${navigable ? " with-trailing" : ""}`);
  const attentionClass = observation.attention ? " attention" : "";
  const toneClass = observation.attention
    ? " dashboard-status-row-tone-warning"
    : " dashboard-status-row-tone-info";
  const accessibleText = `${observation.attention ? "Attention: " : ""}${observation.text}`;
  content.append(
    iconBadge(
      observation.attention ? "metric-alert" : "sparkles",
      "dashboard-navigation-row-icon"),
    el("span", "dashboard-navigation-row-text", observation.text));
  if (!navigable) {
    const row = el(
      "div",
      `dashboard-navigation-row readonly${attentionClass}${toneClass}`);
    row.setAttribute("role", "listitem");
    row.setAttribute("aria-label", accessibleText);
    row.append(content);
    return row;
  }
  const key = JSON.stringify([
    observation.text,
    [...observation.scopes]
      .map(scope => `${scope.kind}:${scope.key}`)
      .sort((left, right) => left.localeCompare(right)),
  ]);
  const selected = activePageSession().selectedReviewSummaryObservationKey === key;
  const button = el(
    "button",
    `dashboard-navigation-row${attentionClass}${toneClass}${selected ? " selected" : ""}`) as HTMLButtonElement;
  button.type = "button";
  button.setAttribute("role", "listitem");
  button.setAttribute(
    "aria-label",
    `${accessibleText.replace(/[.!?]+$/, "")}. Open in changes and findings.`);
  button.setAttribute("aria-pressed", String(selected));
  button.dataset.reviewSummaryObservationKey = key;
  content.append(dashboardRowChevron(false));
  button.append(content);
  button.addEventListener("click", () => {
    void reviewSummaryOpenObservation(key, observation, projection);
  });
  return button;
}

/** Resets expansion and reveals the ancestor paths for one generated observation. */
async function reviewSummaryOpenObservation(
  key: string,
  observation: TransformReviewSummaryObservation,
  projection: ReviewIndexProjection): Promise<void> {
  if (reviewFiltersLockedByDraft()) return;
  const session = activePageSession();
  const deselecting = session.selectedReviewSummaryObservationKey === key;
  collapseExpandedReviewRows();
  if (deselecting) return;
  state.reviewSearch = "";
  state.reviewTypeFilter = "all";
  state.reviewTargetFilter = "all";
  session.selectedReviewSummaryObservationKey = key;
  session.compactReviewAutoChangeKeys.clear();
  session.compactReviewFullChangeKeys.clear();
  session.compactReviewLocalChangeKeys.clear();
  const groups = flattenReviewGroups(projection.groups);
  const groupsByKey = new Map(groups.map(group => [group.key, group]));
  const groupScopeKeys = new Set(observation.scopes
    .filter(scope => scope.kind === "group")
    .map(scope => scope.key));
  const matches = groups.filter(group => groupScopeKeys.has(group.key));
  for (const match of matches) {
    let current: ReviewGroup | undefined = match;
    while (current) {
      session.expandedReviewGroupKeys.add(current.key);
      current = current.parentKey
        ? groupsByKey.get(current.parentKey)
        : undefined;
    }
  }
  for (const match of matches) {
    if (reviewGroupSupportsCompactChanges(match)) {
      const compact = state.userPreferences.compactReviewChanges;
      for (const change of match.changes) {
        session.reviewExpansion.expandChange(change.key);
        if (compact) session.compactReviewAutoChangeKeys.add(change.key);
      }
    }
  }
  const findings = activePageData<ReviewPage>()?.findings.validations ?? [];
  for (const scope of observation.scopes) {
    if (scope.kind !== "validation") continue;
    const finding = findings.find(candidate => candidate.scopeKey === scope.key);
    if (!finding) continue;
    session.expandedReviewFindingKeys.add(finding.scopeKey);
    if (finding.groups.length > 0) {
      for (const group of finding.groups) {
        session.expandedReviewFindingGroupKeys.add(group.scopeKey);
        void ensureReviewChildPage(
          "validation-group",
          group.scopeKey,
          undefined,
          state.reviewTargetFilter,
          reviewChildPageSize,
          "locations",
          true);
      }
    }
    else {
      void ensureReviewChildPage(
        "validation",
        finding.scopeKey,
        undefined,
        state.reviewTargetFilter,
        reviewChildPageSize,
        "locations",
        true);
    }
  }
  requestReviewRender();
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
  if (session.selectedReviewSummaryObservationKey !== key
    || session !== activePageSession()
    || state.currentView !== "review") return;
  const target = observation.scopes
    .map(scope => {
      const owner = document.querySelector<HTMLElement>(
        `[data-review-observation-scope-key="${CSS.escape(scope.key)}"]`);
      return reviewObservationScrollTarget(owner);
    })
    .find(element => element != null);
  (target
    ?? document.querySelector<HTMLElement>(".review-panel"))
    ?.scrollIntoView({ block: "start" });
  reviewBulkViewportHydrator.schedule();
}
/** Selects the first concrete row revealed by one observation scope. */
export function reviewObservationScrollTarget(
  owner: HTMLElement | null): HTMLElement | null {
  if (!owner) return null;
  return owner.querySelector<HTMLElement>(
    "[data-review-change-key], [data-review-location-key]") ?? owner;
}
/** Filters review hierarchy while retaining matching group ancestors. */
export function reviewFilteredGroups(groups) {
  const query = searchQuery(state.reviewSearch);
  if (!query && state.reviewTargetFilter === "all") return groups;
  const filterGroup = group => {
    const groupMatches = !query || reviewGroupSearchText(group).includes(query);
    const changes = group.changes.flatMap(change => {
      const target = state.reviewTargetFilter;
      if (target !== "all" && !change.targetIds.includes(target)) return [];
      const locations = target === "all" ? change.locations : change.locations.filter(location => location?.targetId === target);
      const locationKeys = change.detailLoaded
        ? locations.map(location => location.key)
        : [];
      const issues = target === "all" ? change.issues : change.issues.filter(issue => issue?.targetId === target);
      const patterns = target === "all" ? change.patterns : change.patterns.filter(pattern => pattern?.targetId === target);
      const fileEntries = change.fileKeys.map((key, index) => ({
        key,
        scopeKey: change.fileScopeKeys[index],
      })).filter(file => target === "all"
        || file.key.startsWith(targetPathKey(target, "")));
      const loadedLocationKeys = new Set(locations.map(location => location.key));
      const candidate = {
        ...change,
        locationKeys,
        fileKeys: fileEntries.map(file => file.key),
        fileScopeKeys: fileEntries.flatMap(file =>
          file.scopeKey ? [file.scopeKey] : []),
        targetIds: target === "all" ? change.targetIds : [target],
        stats: target === "all"
          ? change.stats
          : change.targetStats[target] ?? {
            locationCount: locationKeys.length,
            fileCount: 0,
            addedLineCount: 0,
            deletedLineCount: 0,
          },
        locations,
          files: target === "all"
            ? change.files
            : change.files.filter(file => file.targetId === target),
        issues: issues.filter(issue => loadedLocationKeys.has(issue.locationKey)),
        patterns: patterns.filter(pattern => loadedLocationKeys.has(pattern.locationKey)),
      };
      if (!groupMatches && query && !reviewChangeSearchText(candidate).includes(query)) return [];
      return [candidate];
    });
    const childGroups = group.childGroups.flatMap(child => {
      const filtered = filterGroup(child);
      return filtered ? [filtered] : [];
    });
    if (!changes.length && !childGroups.length) return null;
    const fileKeys = new Set([
      ...changes.flatMap(change => change.fileKeys),
      ...childGroups.flatMap(child => reviewGroupFileKeys(child)),
    ]);
    const stats = [...changes, ...childGroups].reduce(
      (total, item) => ({
        locationCount: total.locationCount + item.stats.locationCount,
        fileCount: fileKeys.size,
        addedLineCount: total.addedLineCount + item.stats.addedLineCount,
        deletedLineCount: total.deletedLineCount + item.stats.deletedLineCount,
      }),
      {
        locationCount: 0,
        fileCount: fileKeys.size,
        addedLineCount: 0,
        deletedLineCount: 0,
      });
    return {
      ...group,
      childGroups,
      changes,
      editCount: stats.locationCount,
      stats,
    };
  };
  return groups.flatMap(group => {
    const filtered = filterGroup(group);
    return filtered ? [filtered] : [];
  });
}
/** Returns distinct target/file identities represented by one filtered group subtree. */
function reviewGroupFileKeys(group: ReviewGroup): string[] {
  return [
    ...group.changes.flatMap(change => change.fileKeys),
    ...group.childGroups.flatMap(reviewGroupFileKeys),
  ];
}
/** Flattens a recursive review group tree in stable pre-order. */
function flattenReviewGroups(groups: ReviewGroup[]): ReviewGroup[] {
  return groups.flatMap(group => [
    group,
    ...flattenReviewGroups(group.childGroups),
  ]);
}
/** Builds searchable text for one review group. */
export function reviewGroupSearchText(group) {
  return [
    group.groupId,
    group.label,
    group.description,
  ].map(value => String(value ?? "").toLowerCase()).join(" ");
}
/** Builds searchable text for one edit group and its evidence. */
export function reviewChangeSearchText(change) {
  return [
    change.editGroupId,
    change.shapeName,
    change.label,
    change.rationale,
    change.isUnclassified ? "unclassified" : "",
    change.searchText,
    ...change.locations.flatMap(location => [location?.file, location?.line, location?.targetId]),
    ...change.issues.flatMap(issue => [issue?.issueId, issue?.code, issue?.status, issue?.targetId]),
    ...change.patterns.flatMap(pattern => [pattern?.patternId, pattern?.role, pattern?.status, pattern?.targetId]),
  ].map(value => String(value ?? "").toLowerCase()).join(" ");
}
/** Renders shared review search, type, and target controls. */
export function renderReviewFilterControls(
  groups,
  findings: TransformReviewValidationFinding[]) {
  const filtersLocked = reviewFiltersLockedByDraft();
  const search = document.getElementById("review-search") as HTMLInputElement | null;
  if (search && search.value !== state.reviewSearch) search.value = state.reviewSearch;
  syncReviewDraftFilterControl(search, filtersLocked);
  renderSelectDropdown(
    "review-type-filter",
    "review-type",
    reviewTypeOptions,
    state.reviewTypeFilter,
    {
      ...compactFilterDropdownConfig(180),
      disabled: filtersLocked,
      disabledTooltip: reviewDraftFilterLockTooltip,
    });
  renderSelectDropdown(
    "review-target-filter",
    "review-target",
    reviewTargetOptions(groups, findings),
    state.reviewTargetFilter,
    {
      ...compactFilterDropdownConfig(280),
      disabled: filtersLocked,
      disabledTooltip: reviewDraftFilterLockTooltip,
    });
}

/** Renders checkable review presentation options. */
export function renderReviewOptionsControl(snapshot: ReviewPage) {
  renderToggleDropdown(
    "review-options",
    [
      [
        "compact-review",
        "Compact repeated changes",
        state.userPreferences.compactReviewChanges,
        checked => void updateDashboardUserPreferences(
          { compactReviewChanges: checked },
          (preferences, previous) =>
            applyDashboardPreferences(preferences, previous, snapshot)),
      ],
      [
        "group-review-files",
        "Group occurrences by file",
        state.userPreferences.groupReviewOccurrencesByFile,
        checked => void updateDashboardUserPreferences(
          { groupReviewOccurrencesByFile: checked },
          (preferences, previous) =>
            applyDashboardPreferences(preferences, previous, snapshot)),
      ],
      [
        "inline-feedback-buttons",
        "Inline feedback buttons",
        state.userPreferences.inlineReviewFeedbackButtons,
        checked => void updateDashboardUserPreferences(
          { inlineReviewFeedbackButtons: checked },
          preferences => {
            applyReviewFeedbackButtonLayout(preferences.inlineReviewFeedbackButtons);
            renderReviewOptionsControl(snapshot);
          },
          error => showDashboardActionError("Couldn't save review options",
            error instanceof Error ? error.message : "The preference could not be saved.")),
      ],
      [
        "multiple-compact-examples",
        "Show multiple examples",
        state.userPreferences.showMultipleCompactExamples,
        checked => void updateDashboardUserPreferences(
          { showMultipleCompactExamples: checked },
          (preferences, previous) =>
            applyDashboardPreferences(preferences, previous, snapshot)),
      ],
      diffLayoutToggleOption((preferences, previous) =>
        applyDashboardPreferences(preferences, previous, snapshot)),
      [
        "context",
        "Show surrounding context",
        state.userPreferences.showReviewContext,
        checked => void updateDashboardUserPreferences(
          { showReviewContext: checked },
          (preferences, previous) =>
            applyDashboardPreferences(preferences, previous, snapshot)),
      ],
    ],
    {
      iconName: "sliders",
      buttonClass: "dashboard-icon-select-button",
      buttonTooltip: "Options",
    });
}

/** Changes feedback placement without rebuilding open rows or editors. */
function applyReviewFeedbackButtonLayout(enabled: boolean): void {
  document.getElementById("view-review")?.classList.toggle("review-inline-feedback", enabled);
}

/** Applies dashboard preferences while preserving open review disclosures. */
function applyDashboardPreferences(
  preferences: DashboardUserPreferences,
  previous: DashboardUserPreferences,
  snapshot: ReviewPage) {
  const contextChanged = previous.showReviewContext
    !== preferences.showReviewContext;
  const compactChanged = previous.compactReviewChanges
    !== preferences.compactReviewChanges;
  const groupingChanged = previous.groupReviewOccurrencesByFile
    !== preferences.groupReviewOccurrencesByFile;
  const session = activePageSession();
  if (compactChanged || groupingChanged) {
    stopReviewBulkViewport();
  }
  if (compactChanged) {
    const compactChangeKeys = new Set([
      ...session.compactReviewAutoChangeKeys,
      ...session.compactReviewFullChangeKeys,
      ...session.compactReviewLocalChangeKeys,
    ]);
    for (const changeKey of compactChangeKeys) {
      collapseReviewLocationDiffs(changeKey);
    }
    session.compactReviewAutoChangeKeys.clear();
    session.compactReviewFullChangeKeys.clear();
    session.compactReviewLocalChangeKeys.clear();
  }
  if (groupingChanged) {
    const projection = activeReviewProjection(snapshot);
    for (const change of flattenReviewGroups(projection.groups)
      .flatMap(group => group.changes)) {
      collapseReviewLocationDiffs(change.key);
      clearReviewChildPages(
        state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
        "change",
        change.key);
    }
  }
  if (contextChanged) {
    clearReviewDiffDetailCache(
      state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null);
    for (const key of session.reviewExpansion.takeMaterializedLocations()) {
      disposeReviewLocationDetails(
        state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
        key);
    }
    for (const key of session.reviewExpansion.explicitLocationKeys) {
      disposeReviewLocationDetails(
        state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
        key);
    }
  }
  renderReview(snapshot);
  if (!contextChanged) return;
  const projection = activeReviewProjection(snapshot);
  const reloads: Array<
    | { kind: "location"; key: string; location: TransformReviewLocation }
    | { kind: "file"; key: string; input: ReviewFileRenderInput }> = [];
  for (const group of flattenReviewGroups(projection.groups)) {
    for (const change of group.changes) {
      for (const file of change.files) {
        const key = reviewLocationKey(change.key, { key: file.scopeKey });
        const input = reviewFileRenderInputs.get(key);
        if (input && session.reviewExpansion.isLocationExpanded(key)) {
          reloads.push({ kind: "file", key, input });
        }
      }
      for (const location of change.locations) {
        const key = reviewLocationKey(change.key, location);
        if (session.reviewExpansion.isLocationExpanded(key)) {
          reloads.push({ kind: "location", key, location });
        }
      }
    }
  }
  void runBoundedRequests(
    reloads,
    async item => {
      if (item.kind === "file") {
        await ensureReviewFileGroupLoaded(item.key, item.input);
      }
      else {
        await ensureReviewLocation(item.key, item.location);
      }
    },
    2);
}

/** Provides review target options across review groups and findings. */
export function reviewTargetOptions(
  groups,
  findings: TransformReviewValidationFinding[] = []) {
  const targetIds = uniqueValues([
    ...(activePageModel()?.targets ?? []).map(target => target?.targetId),
    ...flattenReviewGroups(groups)
      .flatMap(group => group.changes.flatMap(change => change.targetIds)),
    ...findings.flatMap(finding =>
      reviewValidationFindingTargetIds(finding)),
  ].filter(Boolean)).sort();
  return [["all", "All targets"], ...targetIds.map(targetId => [targetId, targetId])];
}
/** Renders active review filter chips. */
export function renderReviewActiveFilters() {
  const host = document.getElementById("review-active-filters");
  if (!host) return;
  const filtersLocked = reviewFiltersLockedByDraft();
  const chips: HTMLButtonElement[] = [];
  if (state.reviewTypeFilter !== "all") {
    const label = reviewTypeOptions.find(([value]) =>
      value === state.reviewTypeFilter)?.[1] ?? state.reviewTypeFilter;
    chips.push(eventFilterChip("Type", label, () => setReviewFilter("type", "all")));
  }
  if (state.reviewTargetFilter !== "all") {
    chips.push(eventFilterChip("Target", state.reviewTargetFilter, () => setReviewFilter("target", "all")));
  }
  if (state.reviewSearch) chips.push(eventFilterChip("Search", state.reviewSearch, () => setReviewFilter("search", "")));
  for (const chip of chips) {
    if (!filtersLocked) continue;
    chip.disabled = true;
    chip.title = reviewDraftFilterLockTooltip;
  }
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Renders the transform-wide review collapse control. */
export function renderReviewCollapseControl() {
  const button = document.getElementById("review-collapse-expanded") as HTMLButtonElement | null;
  if (!button) return;
  const session = activePageSession();
  const filtersLocked = reviewFiltersLockedByDraft();
  const count = session.expandedReviewGroupKeys.size
    + session.reviewExpansion.changeCount
    + session.reviewExpansion.explicitLocationKeys.size
    + session.reviewExpansion.bulkChangeCount
    + session.expandedReviewFindingKeys.size
    + session.expandedReviewFindingGroupKeys.size
    + session.expandedReviewFindingTargetKeys.size;
  const label = "Collapse all expanded review rows";
  button.replaceChildren(icon("minimize-2"));
  button.disabled = filtersLocked || count === 0;
  button.title = filtersLocked ? reviewDraftFilterLockTooltip : label;
  button.setAttribute("aria-label", button.title);
}
/** Resolves one group's visual state from direct and nested child scopes. */
function reviewGroupVisualState(
  group: ReviewGroup,
  context: ReviewRenderContext,
  inheritance: ReviewDecisionInheritance = {}) {
  const scope = reviewGroupDecisionScope(group, context);
  const presentation = reviewDecisionPresentation(scope, inheritance);
  const childInheritance = childReviewDecisionInheritance(
    presentation,
    "review group");
  const childStates = [
    ...group.childGroups.map(child =>
      reviewGroupVisualState(child, context, childInheritance).visualState),
    ...group.changes.map(change => {
      const changeScope = reviewChangeDecisionScope(change, context);
      const changePresentation = reviewDecisionPresentation(
        changeScope,
        childInheritance);
      return reviewChangeVisualState(
        change,
        context,
        changePresentation);
    }),
  ];
  return {
    scope,
    presentation,
    childInheritance,
    visualState: reviewVisualState(presentation.visual, childStates),
  };
}

/** Returns descendant feedback scopes represented beneath one review group. */
function reviewGroupDescendantScopes(
  group: ReviewGroup,
  context: ReviewRenderContext) {
  return [
    ...group.childGroups.flatMap(child => [
      reviewGroupDecisionScope(child, context),
      ...reviewGroupDescendantScopes(child, context),
    ]),
    ...group.changes.flatMap(change => [
      reviewChangeDecisionScope(change, context),
      ...change.locationKeys.map(locationKey =>
        reviewLocationDecisionScopeFromKey(change.key, locationKey, context)),
    ]),
  ];
}

/** Renders one recursive review group and its directly assigned changes. */
export function renderReviewGroup(
  group: ReviewGroup,
  context: ReviewRenderContext,
  depth = 0,
  parentInheritance: ReviewDecisionInheritance = {}) {
  const canonicalGroup = context.groupsByKey.get(group.key) ?? group;
  const {
    scope: decisionScope,
    presentation,
    childInheritance,
    visualState,
  } = reviewGroupVisualState(
    canonicalGroup,
    context,
    parentInheritance);
  const controlPresentation = withDerivedReviewVisual(
    presentation,
    visualState);
  const flattenedChange = flattenedReviewGroupChange(group, context);
  const directLeafClass = depth === 0 && flattenedChange
    ? " review-node-direct-leaf"
    : "";
  const layerClass = depth === 0
    ? `review-node review-node-outer review-node-change${directLeafClass}`
    : "dashboard-layered-card review-node review-node-middle review-node-card";
  const statusClass = depth === 0
    ? ` dashboard-status-row dashboard-status-row-tone-${reviewVisualRail(visualState)}`
    : "";
  const details = el(
    "details",
    `${layerClass}${statusClass}${reviewVisualClasses(visualState)}`);
  details.dataset.reviewGroupKey = group.key;
  details.dataset.reviewObservationScopeKey = group.key;
  if (flattenedChange) {
    details.dataset.reviewFocusChangeKey = flattenedChange.key;
    details.addEventListener("focusin", () => focusReviewBulkChange(flattenedChange.key));
  }
  const session = activePageSession();
  const isExpanded = () =>
    session.expandedReviewGroupKeys.has(group.key);
  details.open = isExpanded();
  const open = () => {
    session.expandedReviewGroupKeys.add(group.key);
    requestReviewRender();
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(details);
    collapseReviewGroupState(canonicalGroup, context);
    requestReviewRender();
  };
  const summary = renderReviewGroupSummary(
    group, context, depth === 0, decisionScope, controlPresentation);
  details.append(summary);
  bindReviewDisclosureState(details, summary, isExpanded, open, close);
  appendReviewDecisionDetail(details, decisionScope);
  if (details.open) {
    const body = el(
      "div",
      `dashboard-layered-body review-node-body${flattenedChange
        ? " review-full-bleed-body"
        : ""}`);
    if (flattenedChange) {
      body.append(renderFlattenedReviewGroupChange(
        canonicalGroup,
        flattenedChange,
        childInheritance,
        context));
    }
    else {
      if (group.description) {
        body.append(el(
          "p",
          "dashboard-layered-description review-node-description",
          group.description));
      }
      const compactChanges = reviewGroupSupportsCompactChanges(group);
      const children = createReviewStructuralNodeStack();
      for (const child of group.childGroups) {
        children.append(renderReviewGroup(
          child,
          context,
          depth + 1,
          childInheritance));
      }
      for (const change of group.changes) {
        const useCompact = compactChanges
          && reviewChangeUsesCompactPresentation(
            session,
            change.key,
            change.stats.locationCount);
        children.append(useCompact
          ? renderCompactReviewChange(change, childInheritance, context)
          : renderReviewChange(
            change,
            childInheritance,
            context,
            compactChanges));
      }
      if (children.childElementCount) body.append(children);
    }
    details.append(body);
  }
  return details;
}

/** Shares the exact group header between full rendering and lazy status updates. */
function renderReviewGroupSummary(
  group: ReviewGroup,
  context: ReviewRenderContext,
  root: boolean,
  scope: ReviewDecisionScope,
  presentation: ReviewDecisionPresentation): HTMLElement {
  const canonical = context.groupsByKey.get(group.key) ?? group;
  const feedback = renderReviewFeedbackCountBadge(scope, reviewGroupDescendantScopes(canonical, context));
  const summary = el(
    "summary",
    root
      ? "review-node-summary dashboard-status-row-summary review-node-summary-with-kind-icon"
      : "review-node-summary review-group-summary");
  summary.classList.toggle("review-node-summary-with-descendant-feedback", Boolean(feedback));
  summary.append(dashboardRowChevron(false));
  if (root) summary.append(iconBadge("file-diff", "review-node-icon review-root-kind-icon"));
  summary.append(el("span", "review-node-title", reviewSentenceLabel(group.label)));
  if (feedback) summary.append(feedback);
  summary.append(reviewGroupSummaryBadge(group), renderReviewDecisionControls(scope, presentation));
  return summary;
}

/** Creates a connected stack whose expanded structural cards detach from adjacent cards. */
function createReviewStructuralNodeStack(): HTMLElement {
  return el(
    "div",
    "dashboard-layered-card-stack review-node-children");
}

/** Returns whether one leaf group uses the compact repeated-change presentation. */
export function reviewGroupSupportsCompactChanges(group: ReviewGroup): boolean {
  return group.childGroups.length === 0;
}

/** Resolves exhaustive examples before global and row-local compact presentation overrides. */
function reviewChangeUsesCompactPresentation(
  session: ReturnType<typeof activePageSession>,
  changeKey: string,
  locationCount?: number): boolean {
  if (compactReviewExamplesAreExhaustive(locationCount)) return true;
  return (state.userPreferences.compactReviewChanges
      || session.compactReviewLocalChangeKeys.has(changeKey))
    && !session.compactReviewFullChangeKeys.has(changeKey);
}

/** Returns the sole semantic-leaf change when it can be safely presented as its group. */
function flattenedReviewGroupChange(
  group: ReviewGroup,
  context: ReviewRenderContext): ReviewChangeGroup | null {
  if (group.childGroups.length !== 0
      || group.changes.length !== 1) {
    return null;
  }
  const change = group.changes[0];
  return reviewScopeHasDirectState(reviewChangeDecisionScope(change, context))
    ? null
    : change;
}

/** Renders one singleton semantic leaf without a redundant nested change card. */
function renderFlattenedReviewGroupChange(
  group: ReviewGroup,
  change: ReviewChangeGroup,
  inheritance: ReviewDecisionInheritance,
  context: ReviewRenderContext): HTMLElement {
  const presentation = reviewDecisionPresentation(
    reviewChangeDecisionScope(change, context),
    inheritance);
  const session = activePageSession();
  if (!session.reviewExpansion.isChangeExpanded(change.key)) {
    session.reviewExpansion.expandChange(change.key);
    session.compactReviewAutoChangeKeys.add(change.key);
  }
  const description = joinedReviewDescription(
    group.description,
    change.rationale);
  const compact = reviewChangeUsesCompactPresentation(
    session,
    change.key,
    change.stats.locationCount);
  let body: HTMLElement;
  if (!reviewChangePresentationLoaded(change, compact)) {
    body = el(
      "div",
      "dashboard-layered-row-detail review-compact-change-body");
    if (description) {
      body.append(el(
        "p",
        "dashboard-layered-description review-node-description",
        description));
    }
    body.append(renderReviewChangePendingBody(change.key));
  }
  else if (compact) {
    if (!session.reviewExpansion.isBulkChangeExpanded(change.key)) {
      session.reviewExpansion.expandBulkChange(change.key);
      session.compactReviewAutoChangeKeys.add(change.key);
    }
    body = renderCompactReviewChangeBody(
      change,
      presentation,
      context,
      description);
  }
  else {
    body = renderReviewChangeBody(
      change,
      presentation,
      context,
      "inner",
      description,
      true,
      true);
  }
  body.classList.add("review-singleton-change-body");
  body.dataset.editGroupId = change.editGroupId;
  body.dataset.reviewChangeKey = change.key;
  return deferReviewChangeBody(body, change, compact, context, (hydrated, currentContext) =>
    renderFlattenedReviewGroupChange(
      currentContext.groupsByChangeKey.get(hydrated.key) ?? group,
      hydrated,
      inheritance,
      currentContext));
}

/** Joins complementary Review descriptions without repeating exact text. */
function joinedReviewDescription(...values: Array<string | null | undefined>): string {
  const seen = new Set<string>();
  const descriptions: string[] = [];
  for (const value of values) {
    const description = value?.trim();
    if (!description) continue;
    const key = description.replace(/\s+/g, " ").toLowerCase();
    if (!seen.add(key)) continue;
    descriptions.push(description);
  }
  return descriptions.join(" ");
}

/** Collapses one group and every expanded Review row in its subtree. */
function collapseReviewGroupState(
  group: ReviewGroup,
  context: ReviewRenderContext): void {
  const canonical = context.groupsByKey.get(group.key) ?? group;
  const session = activePageSession();
  session.expandedReviewGroupKeys.delete(canonical.key);
  for (const child of canonical.childGroups) {
    collapseReviewGroupState(child, context);
  }
  for (const change of canonical.changes) {
    collapseReviewChangeState(change.key);
    session.compactReviewAutoChangeKeys.delete(change.key);
    session.compactReviewFullChangeKeys.delete(change.key);
    session.compactReviewLocalChangeKeys.delete(change.key);
  }
  clearReviewChildPages(
    state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
    "group",
    canonical.key);
}

/** Disconnects child continuations whose parent is no longer active. */
function pruneReviewChildContinuations(): void {
  reviewChildContinuations.prune();
}

/** Renders one automatic cursor continuation for any Review child collection. */
function renderReviewChildContinuation(
  parentKind: string,
  parentKey: string,
  pages: TransformReviewChildPage[],
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  isExpanded: () => boolean,
  targetId = state.reviewTargetFilter,
  limit = reviewChildPageSize,
  projection: ReviewChildProjection = "locations"): HTMLElement | null {
  const observerKey = reviewChildContinuationKey(
    parentKind,
    parentKey,
    projection);
  reviewChildContinuations.disconnect(observerKey);
  const nextCursor = pages.at(-1)?.nextCursor;
  if (!resource || !nextCursor) return null;
  return reviewChildContinuations.render({
    key: observerKey,
    owner: resource,
    className: "review-child-continuation",
    valid: () => state.activePage === resource
      && state.currentView === "review"
      && isExpanded(),
    load: () => {
      void ensureReviewChildPage(
        parentKind,
        parentKey,
        nextCursor,
        targetId,
        limit,
        projection);
    },
  });
}

/** Renders one friendly change group with correlated issues and concrete locations. */
export function renderReviewChange(
  change,
  inheritance: ReviewDecisionInheritance,
  context: ReviewRenderContext,
  compactCapable = false) {
  const decisionScope = reviewChangeDecisionScope(change, context);
  const presentation = reviewDecisionPresentation(
    decisionScope,
    inheritance);
  const visualState = reviewChangeVisualState(
    change,
    context,
    presentation);
  const controlPresentation = withDerivedReviewVisual(
    presentation,
    visualState);
  const canonicalChange = context.changesByKey.get(change.key) ?? change;
  const details = el(
    "details",
    `dashboard-layered-card review-node review-node-middle review-node-card${reviewVisualClasses(visualState)}`);
  details.dataset.editGroupId = change.editGroupId;
  details.dataset.reviewChangeKey = change.key;
  details.addEventListener("focusin", () => focusReviewBulkChange(change.key));
  const renderBody: ReviewChangeRenderInput["render"] = (hydrated, currentContext) =>
    renderReviewChangeBody(
      hydrated,
      reviewDecisionPresentation(reviewChangeDecisionScope(hydrated, currentContext), inheritance),
      currentContext,
      "inner",
      hydrated.rationale,
      false,
      compactCapable);
  const isExpanded = () =>
    activePageSession().reviewExpansion.isChangeExpanded(change.key);
  details.open = isExpanded();
  const open = () => {
    activePageSession().reviewExpansion.expandChange(change.key);
    requestReviewRender();
    void ensureReviewChange(change.key);
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(details);
    collapseReviewChangeState(change.key);
    if (compactCapable) {
      const session = activePageSession();
      session.compactReviewFullChangeKeys.delete(change.key);
      session.compactReviewLocalChangeKeys.delete(change.key);
    }
    requestReviewRender();
  };
  const summary = renderReviewChangeSummary(
    change,
    decisionScope,
    controlPresentation,
    decisionScope,
    canonicalChange.locationKeys.map(locationKey =>
      reviewLocationDecisionScopeFromKey(canonicalChange.key, locationKey, context)),
    false,
    false);
  details.append(summary);
  bindReviewDisclosureState(details, summary, isExpanded, open, close);
  if (shouldRenderReviewDecisionDetail(
    presentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(details, decisionScope);
  }
  if (details.open) {
    if (reviewChangePresentationLoaded(change, false)) {
      details.append(deferReviewChangeBody(
        renderBody(change, context), change, false, context, renderBody));
    }
    else {
      details.append(deferReviewChangeBody(
        renderReviewChangePendingBody(change.key), change, false, context, renderBody));
    }
  }
  return details;
}

/** Renders one compact edit group as a collapsed disclosure inside its semantic leaf. */
function renderCompactReviewChange(
  change: ReviewChangeGroup,
  inheritance: ReviewDecisionInheritance,
  context: ReviewRenderContext): HTMLElement {
  const decisionScope = reviewChangeDecisionScope(change, context);
  const presentation = reviewDecisionPresentation(decisionScope, inheritance);
  const visualState = reviewChangeVisualState(change, context, presentation);
  const controlPresentation = withDerivedReviewVisual(presentation, visualState);
  const canonicalChange = context.changesByKey.get(change.key) ?? change;
  const details = el(
    "details",
    `dashboard-layered-card dashboard-layered-row review-node review-node-inner review-node-connected review-compact-change${reviewVisualClasses(visualState)}`);
  details.dataset.editGroupId = change.editGroupId;
  details.dataset.reviewChangeKey = change.key;
  details.addEventListener("focusin", () => focusReviewBulkChange(change.key));
  const session = activePageSession();
  const isExpanded = () =>
    session.reviewExpansion.isChangeExpanded(change.key);
  details.open = isExpanded();
  const open = () => {
    session.reviewExpansion.expandChange(change.key);
    requestReviewRender();
    void ensureReviewChange(change.key, true);
  };
  const close = () => {
    cancelUnsavedReviewFeedbackWithin(details);
    collapseReviewChangeState(change.key);
    session.compactReviewAutoChangeKeys.delete(change.key);
    session.compactReviewFullChangeKeys.delete(change.key);
    session.compactReviewLocalChangeKeys.delete(change.key);
    requestReviewRender();
  };
  const summary = renderReviewChangeSummary(
    change,
    decisionScope,
    controlPresentation,
    decisionScope,
    canonicalChange.locationKeys.map(locationKey =>
      reviewLocationDecisionScopeFromKey(canonicalChange.key, locationKey, context)),
    false,
    true);
  details.append(summary);
  bindReviewDisclosureState(details, summary, isExpanded, open, close);
  if (shouldRenderReviewDecisionDetail(
    presentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(details, decisionScope);
  }
  if (!details.open) return details;
  if (!reviewChangePresentationLoaded(change, true)) {
    details.append(deferReviewChangeBody(
      renderReviewChangePendingBody(change.key), change, true, context,
      (hydrated, currentContext) => renderCompactReviewChangeBody(
        hydrated,
        reviewDecisionPresentation(reviewChangeDecisionScope(hydrated, currentContext), inheritance),
        currentContext)));
    return details;
  }
  if (!session.reviewExpansion.isBulkChangeExpanded(change.key)) {
    session.reviewExpansion.expandBulkChange(change.key);
    session.compactReviewAutoChangeKeys.add(change.key);
  }
  details.append(renderCompactReviewChangeBody(
    change,
    presentation,
    context));
  return details;
}

/** Renders rationale, evidence, representative locations, and the compact disclosure footer. */
function renderCompactReviewChangeBody(
  change: ReviewChangeGroup,
  presentation: ReviewDecisionPresentation,
  context: ReviewRenderContext,
  description = change.rationale): HTMLElement {
  const body = el(
    "div",
    "dashboard-layered-row-detail review-compact-change-body");
  if (description) {
    body.append(el(
      "p",
      "dashboard-layered-description review-node-description",
      description));
  }
  const representatives = compactReviewRepresentativeLocations(change);
  const list = renderReviewLocations(
    change,
    presentation,
    context,
    "inner",
    representatives,
    true);
  list.classList.add("review-flat-leaf-list");
  body.append(list);
  return body;
}

/** Registers a pending change body without starting offscreen requests. */
function deferReviewChangeBody(
  body: HTMLElement,
  change: ReviewChangeGroup,
  compact: boolean,
  context: ReviewRenderContext,
  render: ReviewChangeRenderInput["render"]): HTMLElement {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource || reviewChangeDetailsLoaded(resource, change.key, compact)) return body;
  body.dataset.reviewChangeHydrationKey = change.key;
  reviewChangeRenderInputs.set(change.key, {
    kind: "change",
    changeKey: change.key,
    compact,
    operations: context.operations,
    render,
  });
  return body;
}

/** Keeps incomplete compact and full presentations in the shared pending state. */
function reviewChangePresentationLoaded(change: ReviewChangeGroup, compact: boolean): boolean {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  return change.detailLoaded
    && (!resource || reviewChangeDetailsLoaded(resource, change.key, compact))
    && (!compact || change.locations.length > 0 || change.stats.locationCount === 0);
}

/** Checks the same node and child representation required by the change loader. */
function reviewChangeDetailsLoaded(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  changeKey: string,
  compact: boolean): boolean {
  return resource.details.has(reviewNodeDetailSlot(changeKey))
    && loadedReviewChildPages(
      resource,
      "change",
      changeKey,
      state.reviewTargetFilter,
      compact ? compactReviewExampleLimit : reviewChildPageSize,
      compact ? "representatives" : activeReviewChangeProjection()).length > 0;
}

/** Selects the canonical compact representative for one coherent edit group. */
export function compactReviewRepresentativeLocations(
  change: Pick<ReviewChangeGroup, "locations">,
  showMultiple = state.userPreferences.showMultipleCompactExamples): TransformReviewLocation[] {
  return change.locations.slice(0, compactReviewRepresentativeCapacity(showMultiple));
}

/** Returns the number of compact examples enabled by the current presentation preference. */
function compactReviewRepresentativeCapacity(
  showMultiple = state.userPreferences.showMultipleCompactExamples): number {
  return showMultiple ? compactReviewExampleLimit : 1;
}

/** Returns whether compact examples can represent every occurrence of one change. */
function compactReviewExamplesAreExhaustive(
  locationCount: number | undefined,
  showMultiple = state.userPreferences.showMultipleCompactExamples): boolean {
  return typeof locationCount === "number"
    && Number.isFinite(locationCount)
    && locationCount <= compactReviewRepresentativeCapacity(showMultiple);
}

/** Preserves a location-row outline while one expanded change hydrates. */
export function renderReviewChangePendingBody(changeKey?: string): HTMLElement {
  const error = changeKey ? activePageSession().reviewDetailLoadErrors.get(changeKey) : null;
  if (error) return empty(error);
  return renderDashboardLayeredRowPendingBody(
    "Loading change locations");
}

/** Renders one change summary for regular or promoted hierarchy placement. */
function renderReviewChangeSummary(
  change,
  controlScope: ReviewDecisionScope,
  controlPresentation: ReviewDecisionPresentation,
  feedbackRootScope: ReviewDecisionScope,
  feedbackScopes: ReviewDecisionScope[],
  promoted = false,
  compact = false): HTMLElement {
  const descendantFeedbackBadge = renderReviewFeedbackCountBadge(
    feedbackRootScope,
    feedbackScopes);
  const summary = el(
    "summary",
    `review-node-summary review-change-summary${promoted
      ? " dashboard-status-row-summary review-change-summary-promoted"
      : ""}${compact
      ? " review-change-summary-compact"
      : ""}`);
  summary.classList.toggle(
    "review-node-summary-with-descendant-feedback",
    Boolean(descendantFeedbackBadge));
  const changeSummaryBadge = reviewChangeSummaryBadge(change);
  summary.append(dashboardRowChevron(false));
  summary.append(el(
    "span",
    "review-node-title review-change-label",
    reviewSentenceLabel(change.label)));
  if (descendantFeedbackBadge) summary.append(descendantFeedbackBadge);
  summary.append(changeSummaryBadge);
  summary.append(renderReviewDecisionControls(
    controlScope,
    controlPresentation));
  return summary;
}

/** Switches one compact structural change to its complete occurrence list. */
function showAllReviewOccurrences(change: ReviewChangeGroup): void {
  const session = activePageSession();
  session.compactReviewFullChangeKeys.add(change.key);
  session.compactReviewAutoChangeKeys.delete(change.key);
  session.compactReviewLocalChangeKeys.delete(change.key);
  collapseReviewLocationDiffs(change.key);
  session.reviewExpansion.expandChange(change.key);
  requestReviewRender();
  void ensureReviewChange(change.key);
}

/** Switches one open full occurrence list to its compact representative examples. */
function showReviewExamples(change: ReviewChangeGroup): void {
  const session = activePageSession();
  session.compactReviewLocalChangeKeys.add(change.key);
  session.compactReviewFullChangeKeys.delete(change.key);
  collapseReviewLocationDiffs(change.key);
  session.reviewExpansion.expandChange(change.key);
  requestReviewRender();
  void ensureReviewChange(change.key, true);
}

/** Renders change rationale, evidence, and locations for either visible hierarchy depth. */
function renderReviewChangeBody(
  change,
  presentation: ReviewDecisionPresentation,
  context: ReviewRenderContext,
  visibleLocationTier: "middle" | "inner",
  description = change.rationale,
  insetLocations = false,
  compactCapable = false): HTMLElement {
  const body = el(
    "div",
    "dashboard-layered-body dashboard-layered-card-body review-node-body review-full-bleed-body");
  const contextBody = el("div", "review-layered-context");
  if (description) {
    contextBody.append(el(
      "p",
      "dashboard-layered-description review-node-description",
      description));
  }
  const classificationSection = renderReviewChangeClassification(change);
  if (classificationSection) contextBody.append(classificationSection);
  if (contextBody.childElementCount > 0) body.append(contextBody);
  const locations = renderReviewLocations(
    change,
    presentation,
    context,
    visibleLocationTier,
    change.locations,
    false,
    !insetLocations,
    compactCapable);
  locations.classList.add("review-flat-leaf-list");
  const cap = insetLocations && change.stats.locationCount > 0
    ? renderReviewLocationListCap(
      change,
      reviewChangeExpansion(change, reviewChangePresentationKeys(change)),
      compactCapable ? change : undefined)
    : null;
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const projection = activeReviewChangeProjection();
  const pages = loadedReviewChildPages(
    resource,
    "change",
    change.key,
    state.reviewTargetFilter,
    reviewChildPageSize,
    projection);
  const continuation = renderReviewChildContinuation(
    "change",
    change.key,
    pages,
    resource,
    () => activePageSession(resource!).reviewExpansion.isChangeExpanded(change.key),
    state.reviewTargetFilter,
    reviewChildPageSize,
    projection);
  if (continuation) locations.append(continuation);
  body.append(renderReviewLeafLocationSection(locations, insetLocations, cap));
  return body;
}

/** Uses the inset connected-list treatment when a change is promoted into its group. */
function renderReviewLeafLocationSection(
  list: HTMLElement,
  inset: boolean,
  cap: HTMLElement | null = null): HTMLElement {
  if (!inset) return list;
  list.classList.remove("review-flat-leaf-list");
  return renderReviewDirectLeafSection(cap, list);
}

/** Renders explicit classification metadata without adding another review hierarchy row. */
function renderReviewChangeClassification(change: ReviewChangeGroup): HTMLElement | null {
  if (!change.isUnclassified) return null;
  const chips = el("div", "review-classification-chips");
  chips.append(el("span", "review-classification-chip warning", "unclassified"));
  return chips;
}

/** Retains automatic-load errors without retaining their offscreen diff materialization. */
function reviewDiffErrorVisible(changeKey: string, key: string): boolean {
  const session = activePageSession();
  return session.reviewDetailLoadErrors.has(key)
    && session.reviewExpansion.isBulkChangeExpanded(changeKey)
    && !session.reviewExpansion.isLocationSuppressed(key);
}

/** Renders identically styled connected locations while retaining their visible hierarchy tier. */
function renderReviewLocations(
  change,
  presentation: ReviewDecisionPresentation,
  context: ReviewRenderContext,
  visibleTier: "middle" | "inner",
  locations: TransformReviewLocation[] = change.locations,
  compactPreview = false,
  includeCap = true,
  compactCapable = false): HTMLElement {
  const list = el(
    "div",
    "dashboard-layered-list review-node-children review-node-children-connected");
  list.dataset.reviewChangeKey = change.key;
  list.setAttribute("role", "list");
  if (includeCap && !compactPreview && change.stats.locationCount > 0) {
    list.append(renderReviewLocationListCap(
      change,
      reviewChangeExpansion(change, reviewChangePresentationKeys(change)),
      compactCapable ? change : undefined));
  }
  if (!compactPreview && state.userPreferences.groupReviewOccurrencesByFile) {
    for (const group of change.files) {
      list.append(renderReviewFileItem({
        kind: "file",
        change,
        presentation,
        context,
        visibleTier,
        group,
      }));
    }
    return list;
  }
  const locationInheritance = childReviewDecisionInheritance(
    presentation,
    "change group");
  const locationGroups = compactPreview
    ? compactReviewRepresentativeFileGroups(locations)
    : locations.map(location => [location]);
  const compactPreviewFile = compactPreview && locationGroups.length === 1
    ? locationGroups[0][0].file
    : undefined;
  for (const [compactPreviewIndex, compactPreviewLocations] of locationGroups.entries()) {
    const location = compactPreviewLocations[0];
    list.append(renderReviewLocationItem({
      kind: "location",
      change,
      presentation,
      context,
      visibleTier,
      location,
      compactPreview,
      compactPreviewCount: compactPreview ? locations.length : undefined,
      compactPreviewLocations: compactPreview ? compactPreviewLocations : undefined,
      compactPreviewFile,
      compactPreviewGroupCount: compactPreview ? locationGroups.length : undefined,
      compactPreviewIndex: compactPreview ? compactPreviewIndex : undefined,
    }, locationInheritance));
  }
  return list;
}

/** Groups bounded compact representatives by file while retaining first-seen file order. */
function compactReviewRepresentativeFileGroups(
  locations: readonly TransformReviewLocation[]): TransformReviewLocation[][] {
  const groups = new Map<string, TransformReviewLocation[]>();
  for (const location of locations) {
    const key = `${location.targetId}\u001f${location.file || location.key}`;
    const group = groups.get(key) ?? [];
    group.push(location);
    groups.set(key, group);
  }
  return [...groups.values()].map(group => group.sort((left, right) =>
    compactReviewLocationStart(left) - compactReviewLocationStart(right)));
}

/** Returns the first available source coordinate for stable same-file ordering. */
function compactReviewLocationStart(location: TransformReviewLocation): number {
  for (const value of [location.oldStart, location.newStart, location.line]) {
    const line = Number(value);
    if (Number.isFinite(line) && line > 0) return line;
  }
  return Number.MAX_SAFE_INTEGER;
}

/** Renders one expandable file row containing every occurrence in that file. */
function renderReviewFileItem(input: ReviewFileRenderInput): HTMLElement {
  const { change, context, group, presentation, visibleTier } = input;
  const key = reviewLocationKey(change.key, { key: group.scopeKey });
  reviewFileRenderInputs.set(key, input);
  const selected = activePageSession().reviewExpansion.isLocationExpanded(key);
  const detailId = `review-file-detail-${encodeURIComponent(key)}`;
  const decisionScope = reviewFileDecisionScope(change, group, context);
  const inheritance = childReviewDecisionInheritance(presentation, "change group");
  const filePresentation = reviewDecisionPresentation(decisionScope, inheritance);
  const fileVisualState = reviewFileVisualState(
    change,
    group,
    context,
    filePresentation);
  const controlPresentation = withDerivedReviewVisual(
    filePresentation,
    fileVisualState);
  const inheritedDecisionClass = filePresentation.visualIsInherited
    ? " review-decision-inherited"
    : "";
  const item = el(
    "div",
    `dashboard-layered-row review-node review-node-${visibleTier} review-node-connected review-location-item review-file-item${selected
      ? " selected"
      : ""}${reviewVisualClasses(fileVisualState)}${inheritedDecisionClass}`);
  item.id = reviewFileItemId(key);
  item.dataset.reviewFileKey = key;
  item.setAttribute("role", "listitem");
  item.addEventListener("focusin", () => focusReviewBulkLocation(key));
  const row = el(
    "div",
    "dashboard-layered-row-summary review-node-summary review-location-row review-file-row");
  const disclosure = el("button", "review-location-disclosure") as HTMLButtonElement;
  disclosure.type = "button";
  disclosure.setAttribute("aria-expanded", String(selected));
  disclosure.setAttribute("aria-controls", detailId);
  disclosure.setAttribute(
    "aria-label",
    `${selected ? "Collapse" : "Expand"} grouped diff for ${group.file}`);
  disclosure.append(dashboardRowChevron(selected));
  disclosure.addEventListener("click", () => toggleReviewFileGroup(key));
  const content = el("button", "review-location-content") as HTMLButtonElement;
  content.type = "button";
  content.setAttribute("aria-expanded", String(selected));
  content.setAttribute("aria-controls", detailId);
  content.setAttribute("aria-label", disclosure.getAttribute("aria-label")!);
  content.append(
    iconBadge("file-diff", "review-location-icon"),
    el("span", "review-location-file mono", group.file));
  const badge = reviewFileGroupBadge(group);
  if (badge) content.append(badge);
  content.addEventListener("click", () => toggleReviewFileGroup(key));
  const controls = renderReviewLocationControls(
    decisionScope,
    controlPresentation,
    group);
  row.append(disclosure, content, controls);
  item.append(row);
  if (selected && shouldRenderReviewDecisionDetail(
    filePresentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(item, decisionScope);
  }
  if (selected || reviewDiffErrorVisible(change.key, key)) {
    const detail = el("div", "dashboard-leaf-detail");
    detail.id = detailId;
    detail.append(renderReviewFileDiff(key));
    item.append(detail);
  }
  return item;
}

/** Builds line totals for one grouped file row. */
function reviewFileGroupBadge(
  group: ReviewChangeFile): HTMLElement | null {
  const added = group.stats.addedLineCount;
  const removed = group.stats.deletedLineCount;
  if (added === 0 && removed === 0) return null;
  const badge = el(
    "span",
    "dashboard-change-summary-badge review-location-diff-badge");
  badge.setAttribute(
    "aria-label",
    `${countLabel(added, "line")} added, ${countLabel(removed, "line")} removed`);
  appendDashboardLineTotals(badge, { added, removed });
  return badge;
}

/** Builds the complete selected multi-hunk diff for one edit group and file. */
function renderReviewFileDiff(key: string): HTMLElement {
  const body = el(
    "div",
    "diff-hunk dashboard-leaf-diff");
  const error = activePageSession().reviewDetailLoadErrors.get(key);
  if (error) {
    body.append(empty(error));
    return body;
  }
  const detail = state.activePage?.details.get(
    reviewFileDetailSlot(key)) as TransformReviewNodeDetail | undefined;
  if (!detail?.file?.rawPatch) {
    body.append(empty(detail ? diffPatchUnavailableMessage() : "Loading…"));
    return body;
  }
  const locations = (detail.locations ?? []).map(location => ({
    raw: { hunk: location },
  }));
  const rows = evidenceLocationsRelevantDiffRows(
    { file: detail.file },
    locations,
    activeReviewContextLines(),
    true)
    .filter(row => row.kind !== "hunk");
  renderUnifiedDiffRows(body, rows, {
    items: [],
    changeFacts: detail.file.changeFacts ?? [],
    showFactOverlays: false,
  }, {
    spanSideBySideHunks: true,
  });
  initializeDiffHorizontalPosition(body);
  if (!body.childElementCount) {
    body.append(empty("No grouped diff is available."));
  }
  return body;
}

/** Builds the stable DOM identity for one grouped Review file row. */
function reviewFileItemId(key: string): string {
  return `review-file-item-${encodeURIComponent(key)}`;
}

/** Renders one shared summary and expansion strip above a Review leaf list. */
function renderReviewLeafListCap(
  expansion: ReviewEntryExpansion,
  options: {
    metadata?: Pick<ReviewChangeGroup, "issues" | "patterns">;
    description: string;
    descriptionIcon?: string;
    afterAction?: HTMLElement;
  }): HTMLElement {
  const {
    metadata,
    description,
    descriptionIcon = "arrows",
    afterAction,
  } = options;
  const cap = el(
    "div",
    "dashboard-layered-row review-node review-node-inner review-node-connected dashboard-leaf-strip review-leaf-list-cap review-leaf-list-cap-with-description");
  const row = el(
    "div",
    "dashboard-layered-row-summary review-node-summary dashboard-leaf-strip-row");
  const action = reviewEntryExpandButton(expansion, true);
  action.classList.add("review-leaf-list-cap-action");
  const descriptionNode = el(
    "span",
    "review-location-content review-leaf-list-description");
  descriptionNode.append(
    iconBadge(descriptionIcon, "review-location-icon"),
    el("span", "dashboard-leaf-strip-title", description));
  row.append(descriptionNode);
  const summaryBadges = renderReviewLeafSummaryBadges(
    metadata,
    afterAction ? [action, afterAction] : action);
  row.append(summaryBadges);
  cap.append(row);
  return cap;
}

/** Separates a root leaf summary from its inset rounded row collection. */
function renderReviewDirectLeafSection(
  cap: HTMLElement | null,
  list: HTMLElement): HTMLElement {
  const section = el("div", "review-direct-leaf-section");
  if (cap) section.append(cap);
  section.append(list);
  return section;
}

/** Renders full location-list controls using the compact occurrence count language. */
function renderReviewLocationListCap(
  change: Pick<ReviewChangeGroup, "issues" | "patterns" | "stats">,
  expansion: ReviewEntryExpansion,
  examplesChange?: ReviewChangeGroup): HTMLElement {
  return renderReviewLeafListCap(
    expansion,
    {
      metadata: change,
      description: `${countLabel(change.stats.locationCount, "occurrence")} of this change · ${countLabel(change.stats.fileCount, "file")}`,
      afterAction: examplesChange
        ? renderReviewExamplesButton(examplesChange)
        : undefined,
    });
}

/** Builds the local full-to-compact mode action for one open change. */
function renderReviewExamplesButton(change: ReviewChangeGroup): HTMLButtonElement {
  const button = el(
    "button",
    "dashboard-compact-tag dashboard-compact-tag-action review-leaf-list-cap-action review-leaf-list-cap-action-labeled review-location-mode-action review-location-mode-action-secondary") as HTMLButtonElement;
  button.type = "button";
  configureDashboardActionTooltip(button, "Show representative examples");
  button.append(el("span", "", "Examples"), icon("chevrons-right"));
  button.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    showReviewExamples(change);
  });
  return button;
}

/** Renders optional change facts and one trailing leaf-list action. */
function renderReviewLeafSummaryBadges(
  metadata: Pick<ReviewChangeGroup, "issues" | "patterns"> | undefined,
  action?: HTMLElement | HTMLElement[]): HTMLElement {
  const badges = el("span", "review-leaf-summary-badges");
  const contextBadges = metadata ? renderReviewChangeFactBadges(metadata) : [];
  if (contextBadges.length > 0) {
    const context = el("span", "review-leaf-context-badges");
    context.append(...contextBadges);
    badges.append(context);
  }
  if (Array.isArray(action)) {
    const actions = el("span", "review-leaf-actions");
    actions.append(...action);
    badges.append(actions);
  }
  else if (action) {
    badges.append(action);
  }
  return badges;
}

/** Summarizes correlated issue and pattern identities without adding another body row. */
function renderReviewChangeFactBadges(
  metadata: Pick<ReviewChangeGroup, "issues" | "patterns">): HTMLElement[] {
  const issueIds = [...new Map((metadata.issues ?? []).flatMap(issue => {
    const identity = String(issue?.code ?? issue?.issueId ?? "").trim();
    return identity ? [[identity, identity] as const] : [];
  })).values()].sort((left, right) => left.localeCompare(right));
  const patternIds = [...new Set((metadata.patterns ?? [])
    .map(pattern => String(pattern?.patternId ?? "").trim())
    .filter(Boolean))]
    .sort((left, right) => left.localeCompare(right));
  const issueCount = (metadata.issues ?? []).reduce(
    (total, issue) => total + Math.max(1, Number(issue?.count) || 1),
    0);
  const patternCount = (metadata.patterns ?? []).reduce(
    (total, pattern) => total + Math.max(1, Number(pattern?.count) || 1),
    0);
  const badges: HTMLElement[] = [];
  if (issueIds.length > 0) {
    badges.push(renderReviewChangeFactBadge(
      "issues",
      `${countLabel(issueCount, "issue")} resolved`,
      "resolved",
      issueIds));
  }
  if (patternIds.length > 0) {
    badges.push(renderReviewChangeFactBadge(
      "patterns",
      `${countLabel(patternCount, "pattern")} matched`,
      "matched",
      patternIds));
  }
  return badges;
}

/** Renders one keyboard-accessible compact fact badge and its dashboard tooltip. */
function renderReviewChangeFactBadge(
  kind: "issues" | "patterns",
  label: string,
  tooltipLead: string,
  ids: string[]): HTMLElement {
  const badge = el(
    "span",
    `dashboard-compact-tag dashboard-leaf-badge ${kind}`,
    label);
  const tooltip = ids.join(", ");
  badge.dataset.tooltip = tooltip;
  badge.dataset.tooltipLead = tooltipLead;
  badge.dataset.tooltipTone = kind === "issues" ? "warning" : "insight";
  badge.dataset.tooltipPlacement = "above";
  badge.setAttribute("aria-label", `${label}. ${tooltipLead} · ${tooltip}`);
  badge.tabIndex = 0;
  return badge;
}

/** Renders the unchanged compact summary strip for one or several examples. */
function renderCompactReviewSummaryRow(
  change: ReviewChangeGroup,
  representativeCount: number,
  locationLabel?: string): HTMLElement {
  const row = el(
    "div",
    "dashboard-layered-row-summary review-node-summary review-location-row dashboard-leaf-strip-row");
  const content = el("div", "review-location-content");
  content.append(iconBadge("arrows", "review-location-icon"));
  const occurrenceCount = countLabel(change.stats.locationCount, "occurrence");
  const occurrenceLabel = `${occurrenceCount} of this change`;
  const complete = representativeCount >= change.stats.locationCount;
  const compactLabel = complete
    ? locationLabel ? `${occurrenceLabel} · ${locationLabel}` : occurrenceLabel
    : `${occurrenceLabel} · ${countLabel(
      representativeCount,
      "representative example")}`;
  content.append(el(
    "span",
    "dashboard-leaf-strip-title",
    compactLabel));
  let showAll: HTMLButtonElement | undefined;
  if (!complete) {
    showAll = el(
      "button",
      "dashboard-compact-tag dashboard-compact-tag-action review-expand-all review-leaf-list-cap-action review-leaf-list-cap-action-labeled review-location-mode-action review-location-mode-action-secondary") as HTMLButtonElement;
    showAll.type = "button";
    configureDashboardActionTooltip(showAll, "Show all occurrences");
    showAll.append(el("span", "", "Show all"), icon("chevrons-right"));
    showAll.addEventListener("click", event => {
      event.preventDefault();
      event.stopPropagation();
      showAllReviewOccurrences(change);
    });
  }
  row.append(content, renderReviewLeafSummaryBadges(change, showAll));
  return row;
}

/** Renders one stable review location wrapper and all current child state. */
function renderReviewLocationItem(
  input: ReviewLocationRenderInput,
  inherited = childReviewDecisionInheritance(input.presentation, "change group")): HTMLElement {
  const {
    change,
    compactPreview = false,
    compactPreviewCount = 1,
    compactPreviewLocations = [input.location],
    compactPreviewFile,
    compactPreviewGroupCount = 1,
    compactPreviewIndex = 0,
    context,
    location,
    visibleTier,
  } = input;
  const key = reviewLocationKey(change.key, location);
  reviewLocationRenderInputs.set(key, input);
  const selected = activePageSession().reviewExpansion.isLocationExpanded(key);
  const detailId = `review-location-detail-${encodeURIComponent(key)}`;
  const multipleCompactExamples = compactPreview && compactPreviewCount > 1;
  const multipleCompactGroups = compactPreview && compactPreviewGroupCount > 1;
  const showCompactFileMetadata = compactPreview
    && (compactPreviewCount < change.stats.locationCount || !compactPreviewFile);
  const decisionScope = reviewLocationDecisionScopeFromKey(
    change.key,
    String(location?.key ?? ""),
    context);
  const locationPresentation = reviewDecisionPresentation(decisionScope, inherited);
  const locationVisualState = reviewVisualState(locationPresentation.visual, []);
  const inheritedDecisionClass = locationPresentation.visualIsInherited
    ? " review-decision-inherited" : "";
  const decisionClass = compactPreview
    ? ""
    : `${reviewVisualClasses(locationVisualState)}${inheritedDecisionClass}`;
  const item = el(
    "div",
    `dashboard-layered-row review-node review-node-${visibleTier} review-node-connected review-location-item${compactPreview
      ? ` review-location-item-compact${multipleCompactExamples ? " review-compact-example" : ""}`
      : ""}${selected ? " selected" : ""}${decisionClass}`);
  if (compactPreview && (!multipleCompactGroups || compactPreviewIndex === 0)) {
    item.classList.add("dashboard-leaf-strip");
  }
  item.id = reviewLocationItemId(key);
  item.dataset.reviewLocationKey = key;
  item.setAttribute("role", "listitem");
  item.addEventListener("focusin", () => focusReviewBulkLocation(key));
  const locationLabel = `${location?.file ?? "?"}:${location?.line ?? 0}`;
  const compactLocationLabel = location?.file ?? "?";
  if (compactPreview) {
    if (!multipleCompactGroups || compactPreviewIndex === 0) {
      item.append(renderCompactReviewSummaryRow(
        change,
        compactPreviewCount,
        compactPreviewFile ?? (multipleCompactExamples ? undefined : compactLocationLabel)));
    }
    if (selected || reviewDiffErrorVisible(change.key, key)) {
      item.append(compactPreviewLocations.length > 1
        ? renderCompactReviewLocationDiffDetail(
          change.key,
          compactPreviewLocations,
          detailId,
          showCompactFileMetadata ? compactLocationLabel : undefined)
        : renderReviewLocationDiffDetail(
          location,
          key,
          detailId,
          showCompactFileMetadata ? compactLocationLabel : undefined));
    }
    return item;
  }
  const row = el(
    "div",
    "dashboard-layered-row-summary review-node-summary review-location-row");
  const disclosure = el("button", "review-location-disclosure") as HTMLButtonElement;
  disclosure.type = "button";
  disclosure.setAttribute("aria-expanded", String(selected));
  disclosure.setAttribute("aria-controls", detailId);
  disclosure.setAttribute("aria-label", `${selected ? "Collapse" : "Expand"} diff for ${location?.file ?? "unknown file"} at line ${location?.line ?? 0}`);
  disclosure.append(dashboardRowChevron(selected));
  const content = el("button", "review-location-content") as HTMLButtonElement;
  content.type = "button";
  content.setAttribute("aria-expanded", String(selected));
  content.setAttribute("aria-controls", detailId);
  content.setAttribute(
    "aria-label",
    disclosure.getAttribute("aria-label") ?? "Toggle diff");
  content.append(
    iconBadge("file-diff", "review-location-icon"),
    el("span", "review-location-file mono", locationLabel));
  const diffBadge = reviewLocationDiffBadge(location, key, selected);
  if (diffBadge) content.append(diffBadge);
  disclosure.addEventListener("click", () =>
    toggleReviewLocation(key, location, decisionScope.key));
  content.addEventListener("click", () =>
    toggleReviewLocation(key, location, decisionScope.key));
  row.append(disclosure);
  row.append(content);
  row.append(renderReviewLocationControls(
    decisionScope,
    locationPresentation,
    location));
  item.append(row);
  if (selected && shouldRenderReviewDecisionDetail(
    locationPresentation.inheritance.effective?.decision.kind)) {
    appendReviewDecisionDetail(item, decisionScope);
  }
  if (selected || reviewDiffErrorVisible(change.key, key)) {
    item.append(renderReviewLocationDiffDetail(
      location,
      key,
      detailId));
  }
  return item;
}

/** Renders the complete non-virtualized detail subtree for one review location. */
export function renderReviewLocationDiffDetail(
  location: TransformReviewLocation,
  key: string,
  detailId: string,
  leadingHunk?: string): HTMLElement {
  const detail = el(
    "div",
    "dashboard-leaf-detail");
  detail.id = detailId;
  detail.append(renderReviewLocationDiff(location, key, leadingHunk));
  return detail;
}

/** Renders same-file compact representatives as one discontinuous diff stream. */
function renderCompactReviewLocationDiffDetail(
  changeKey: string,
  locations: readonly TransformReviewLocation[],
  detailId: string,
  leadingHunk?: string): HTMLElement {
  const detail = el("div", "dashboard-leaf-detail");
  detail.id = detailId;
  for (const location of locations) {
    const error = activePageSession().reviewDetailLoadErrors.get(reviewLocationKey(changeKey, location));
    if (error) {
      detail.append(empty(error));
      return detail;
    }
  }
  const files = locations.map(location =>
    reviewLocationDiffFile(location, reviewLocationKey(changeKey, location)));
  if (files.some(file => !file?.rawPatch)) {
    detail.append(el("p", "empty review-location-diff-empty", "Loading…"));
    return detail;
  }
  const rows: UnifiedDiffRow[] = [];
  const changeFacts = [];
  for (const [index, file] of files.entries()) {
    const segment = reviewLocationDiffRows(file!, index === 0 ? leadingHunk : undefined);
    if (rows.length > 0 && segment.length > 0) {
      const omission = evidenceDiffOmissionRow(rows, segment, [], true);
      if (omission) rows.push(omission);
    }
    rows.push(...segment);
    changeFacts.push(...file!.changeFacts);
  }
  detail.append(renderReviewDiffRows(rows, changeFacts));
  return detail;
}

/** Reconciles one location's expandable detail beneath its stable header. */
function rerenderReviewLocationItem(
  key: string,
  options: ScrollHostPositionRetentionOptions = {}): HTMLElement | null {
  const input = reviewLocationRenderInputs.get(key);
  const existing = document.getElementById(reviewLocationItemId(key));
  if (!input || !existing) return null;
  return reconcileReviewDiffItem(
    existing,
    renderReviewLocationItem(input),
    options);
}

/** Builds one DOM-safe identity for a stable review location wrapper. */
function reviewLocationItemId(key: string): string {
  return `review-location-item-${encodeURIComponent(key)}`;
}

/** Keeps keyboard priority on a compact example after its pending change body is replaced. */
function focusedReviewHydrationKey(): string | null {
  const active = document.activeElement;
  const item = active?.closest<HTMLElement>("[data-review-location-key], [data-review-file-key]");
  const diffKey = item?.dataset.reviewLocationKey ?? item?.dataset.reviewFileKey;
  if (diffKey) return diffKey;
  const change = active?.closest<HTMLElement>("[data-review-change-key], [data-review-focus-change-key]");
  const changeKey = change?.dataset.reviewChangeKey ?? change?.dataset.reviewFocusChangeKey;
  if (changeKey && reviewChangeRenderInputs.has(changeKey)) return changeKey;
  return change?.querySelector<HTMLElement>(
    ".review-location-item-compact[data-review-location-key]")?.dataset.reviewLocationKey ?? null;
}

/** Includes pending change bodies and location lists in one bounded viewport queue. */
function reviewBulkViewportLists(): Iterable<HTMLElement> {
  const lists = new Set(document.querySelectorAll<HTMLElement>(
    "[data-review-change-key].review-node-children-connected, "
    + "[data-review-change-keys].review-node-children-connected"));
  for (const body of document.querySelectorAll<HTMLElement>("[data-review-change-hydration-key]")) {
    if (body.parentElement) lists.add(body.parentElement);
  }
  return lists;
}

/** Recreates viewport reconciliation after every full review render. */
function syncReviewBulkViewport(): void {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  reviewBulkViewportResource = resource;
  reviewBulkViewportHydrator.refresh();
}

/** Reports whether the current review page has active bulk hydration work. */
function reviewBulkViewportEnabled(): boolean {
  const resource = reviewBulkViewportResource;
  return Boolean(resource
    && state.activePage === resource
    && state.currentView === "review"
    && (activePageSession(resource).reviewExpansion.bulkChangeCount > 0
      || reviewChangeRenderInputs.size > 0));
}

/** Selects one visible review change list with active bulk hydration. */
function includeReviewBulkLocationList(list: HTMLElement): boolean {
  const resource = reviewBulkViewportResource;
  if (!resource || state.activePage !== resource) return false;
  const changeKey = String(list.dataset.reviewChangeKey ?? "");
  if (list.classList.contains("review-node-children-connected")) {
    return Boolean(changeKey
      && activePageSession(resource).reviewExpansion.isBulkChangeExpanded(changeKey));
  }
  for (const child of list.children) {
    const key = (child as HTMLElement).dataset.reviewChangeHydrationKey;
    if (key && reviewChangeRenderInputs.has(key)
      && activePageSession(resource).reviewExpansion.isChangeExpanded(key)) return true;
  }
  return false;
}

/** Stops viewport hydration and releases queued client-only work. */
export function stopReviewBulkViewport(): void {
  reviewBulkViewportHydrator.pause();
  reviewChildContinuations.clear();
  reviewBulkViewportResource = null;
}

/** Disposes review viewport work and render inputs when the page is abandoned. */
export function disposeReviewBulkViewport(): void {
  const resource = reviewBulkViewportResource
    ?? state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  clearReviewDiffDetailCache(resource);
  reviewBulkViewportHydrator.reset();
  reviewChildContinuations.clear();
  reviewBulkViewportResource = null;
  reviewChangeRenderInputs.clear();
  reviewLocationRenderInputs.clear();
  reviewFileRenderInputs.clear();
}

/** Reconnects viewport hydration for a retained visible review page. */
export function resumeReviewBulkViewport(): void {
  syncReviewBulkViewport();
}

/** Captures active review ownership for one viewport-prefetched location. */
function reviewBulkHydrationContext(key: string): ReviewBulkHydrationContext {
  const resource = reviewBulkViewportResource;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key);
  if (!resource || state.activePage !== resource || !input) {
    throw new Error(`Review diff \`${key}\` has no active hydration context.`);
  }
  return { resource, input };
}

/** Loads change metadata or a complete compact example through the shared queue. */
async function prefetchReviewBulkLocation(
  key: string,
  { resource }: ReviewBulkHydrationContext): Promise<boolean> {
  if (state.activePage !== resource) return false;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key);
  if (!input) return false;
  try {
    if (input.kind === "change") {
      const loaded = await ensureReviewChange(input.changeKey, input.compact, false);
      if (!loaded && activePageSession(resource).reviewDetailLoadErrors.has(key)) {
        rerenderReviewChangeBody(key, resource);
      }
      return loaded;
    }
    if (input.kind === "file") {
      return await loadReviewFileData(resource, key, input.group.scopeKey);
    }
    for (const location of input.compactPreviewLocations ?? [input.location]) {
      if (!await loadReviewLocationData(
        resource,
        reviewLocationKey(input.change.key, location),
        location)) return false;
    }
    return true;
  }
  finally {
    if (state.activePage === resource && state.currentView === "review") {
      reviewBulkViewportHydrator.schedule();
    }
  }
}

/** Replaces only a hydrated body, retaining its interactive header and page position. */
function rerenderReviewChangeBody(
  key: string,
  resource: PageResource<TransformReviewIndex, ReviewDetail>): void {
  const input = reviewChangeRenderInputs.get(key);
  const snapshot = resource.data as ReviewPage | undefined;
  if (!input || !snapshot || state.activePage !== resource
    || state.currentView !== "review"
    || !activePageSession(resource).reviewExpansion.isChangeExpanded(key)) return;
  const existing = document.querySelector<HTMLElement>(
    `[data-review-change-hydration-key="${CSS.escape(key)}"]`);
  if (!existing) return;
  const projection = activeReviewProjection(snapshot);
  const context = createReviewRenderContext(projection, input.operations);
  const visibleGroups = flattenReviewGroups(reviewFilteredGroups(projection.groups));
  const change = visibleGroups.flatMap(group => group.changes).find(candidate => candidate.key === key);
  if (!change) return;
  const error = activePageSession(resource).reviewDetailLoadErrors.get(key);
  if (!error && !reviewChangeDetailsLoaded(resource, key, input.compact)) return;
  if (input.compact && !error) {
    const session = activePageSession(resource);
    session.reviewExpansion.expandBulkChange(key);
    session.compactReviewAutoChangeKeys.add(key);
  }
  const rendered = error ? renderReviewChangePendingBody(key) : input.render(change, context);
  if (error) rendered.dataset.reviewChangeHydrationKey = key;
  const scroller = existing.closest<HTMLElement>(".main");
  if (scroller) retainScrollHostPosition(scroller);
  disposeDomTree(existing);
  existing.replaceWith(rendered);
  if (!error) {
    reviewChangeRenderInputs.delete(key);
    refreshReviewHydratedHeaders(change, context, new Map(visibleGroups.map(group => [group.key, group])));
  }
  reviewBulkViewportHydrator.schedule();
}

/** Refreshes derived decisions along the loaded change's ancestry without rebuilding the list. */
function refreshReviewHydratedHeaders(
  change: ReviewChangeGroup,
  context: ReviewRenderContext,
  visibleGroups: Map<string, ReviewGroup>): void {
  const ancestors: ReviewGroup[] = [];
  let group = context.groupsByChangeKey.get(change.key);
  while (group) {
    ancestors.push(group);
    group = group.parentKey ? context.groupsByKey.get(group.parentKey) : undefined;
  }
  let inheritance: ReviewDecisionInheritance = {};
  for (const ancestor of ancestors.reverse()) {
    const state = reviewGroupVisualState(ancestor, context, inheritance);
    const owner = document.querySelector<HTMLElement>(
      `details[data-review-group-key="${CSS.escape(ancestor.key)}"]`);
    const visible = visibleGroups.get(ancestor.key);
    if (owner && visible) {
      refreshReviewHeader(
        owner,
        renderReviewGroupSummary(
          visible, context, owner.classList.contains("dashboard-status-row"),
          state.scope, withDerivedReviewVisual(state.presentation, state.visualState)),
        state.visualState);
    }
    inheritance = state.childInheritance;
  }
  const owner = document.querySelector<HTMLElement>(
    `details[data-review-change-key="${CSS.escape(change.key)}"]`);
  if (!owner) return;
  const scope = reviewChangeDecisionScope(change, context);
  const presentation = reviewDecisionPresentation(scope, inheritance);
  const visual = reviewChangeVisualState(change, context, presentation);
  const canonical = context.changesByKey.get(change.key) ?? change;
  refreshReviewHeader(
    owner,
    renderReviewChangeSummary(
      change, scope, withDerivedReviewVisual(presentation, visual), scope,
      canonical.locationKeys.map(key => reviewLocationDecisionScopeFromKey(change.key, key, context)),
      false, owner.classList.contains("review-compact-change")),
    visual);
}

/** Keeps the disclosure node and restores focused actions while updating its canonical presentation. */
function refreshReviewHeader(
  owner: HTMLElement,
  rendered: HTMLElement,
  visual: ReviewVisualState | undefined): void {
  const header = owner.querySelector<HTMLElement>(":scope > summary");
  if (!header) throw new Error("Review row is missing its persistent summary.");
  const focused = document.activeElement;
  const focusedControl = focused && header.contains(focused)
    ? [".review-decision-button.approved", ".review-decision-button.changes-requested", ".review-feedback-count-badge"]
      .find(selector => focused.matches(selector))
    : undefined;
  const scroller = owner.closest<HTMLElement>(".main");
  if (scroller) retainScrollHostPosition(scroller);
  replace(header, [...rendered.childNodes]);
  header.className = rendered.className;
  for (const name of [...owner.classList]) {
    if (name.startsWith("review-decision-")
      || name.startsWith("dashboard-status-row-tone-")) owner.classList.remove(name);
  }
  for (const name of reviewVisualClasses(visual).trim().split(" ")) {
    if (name) owner.classList.add(name);
  }
  if (owner.classList.contains("dashboard-status-row")) {
    owner.classList.add(`dashboard-status-row-tone-${reviewVisualRail(visual)}`);
  }
  if (focusedControl) {
    const control = header.querySelector<HTMLElement>(focusedControl);
    if (control && !(control instanceof HTMLButtonElement && control.disabled)) {
      control.focus({ preventScroll: true });
    }
    else header.focus({ preventScroll: true });
  }
}

/** Returns the active render input for one location or grouped-file diff row. */
function reviewDiffRenderInput(key: string): ReviewDiffRenderInput | undefined {
  return reviewLocationRenderInputs.get(key) ?? reviewFileRenderInputs.get(key);
}

/** Builds the active detail slot for one location or grouped-file diff row. */
function reviewDiffDetailSlot(key: string, input: ReviewDiffRenderInput): string {
  return input.kind === "file"
    ? reviewFileDetailSlot(key)
    : reviewLocationDetailSlot(key);
}

/** Retains one location or grouped-file detail in the shared weighted cache. */
function retainReviewDiffDetail(
  resource: PageResource<TransformReviewIndex, ReviewDetail> | null,
  key: string,
  input: ReviewDiffRenderInput,
  pinned: boolean): void {
  if (input.kind === "file") retainReviewFileDetail(resource, key, pinned);
  else retainReviewLocationDetails(resource, key, pinned);
}

/** Renders one location or grouped-file row from its retained input. */
function rerenderReviewDiffItem(
  key: string,
  input: ReviewDiffRenderInput): HTMLElement | null {
  return input.kind === "file"
    ? rerenderReviewFileItem(key)
    : rerenderReviewLocationItem(key);
}

/** Reports whether one review diff remains eligible for data prefetch. */
function canPrefetchReviewBulkLocation(key: string): boolean {
  const resource = reviewBulkViewportResource;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key);
  if (!resource || state.activePage !== resource || !input) return false;
  const session = activePageSession(resource);
  if (input.kind === "change") {
    const childSlot = reviewChildPageSlot(
      "change", key, undefined, state.reviewTargetFilter,
      input.compact ? compactReviewExampleLimit : reviewChildPageSize,
      input.compact ? "representatives" : activeReviewChangeProjection());
    const loadingKey = `change:${childSlot}`;
    return session.reviewExpansion.isChangeExpanded(key)
      && !session.reviewDetailLoadErrors.has(key)
      && !session.detailLoadingKeys.has(loadingKey)
      && !reviewChangeDetailsLoaded(resource, key, input.compact);
  }
  return session.reviewExpansion.isBulkChangeExpanded(input.change.key)
    && !session.reviewExpansion.isLocationSuppressed(key)
    && !session.reviewDetailLoadErrors.has(key)
    && (input.kind === "location"
      ? (input.compactPreviewLocations ?? [input.location]).some(location =>
          !resource.details.has(reviewLocationDetailSlot(reviewLocationKey(input.change.key, location))))
      : !resource.details.has(reviewDiffDetailSlot(key, input)));
}

/** Reports whether one prefetched review location may enter the DOM working set. */
function canMaterializeReviewBulkLocation(key: string): boolean {
  const resource = reviewBulkViewportResource;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key);
  if (resource && activePageSession(resource).reviewDetailLoadErrors.has(key)) return false;
  if (input?.kind === "change") {
    return Boolean(resource
      && state.activePage === resource
      && activePageSession(resource).reviewExpansion.isChangeExpanded(key)
      && !reviewBulkViewportHydrator.retainedKeys.has(key));
  }
  return Boolean(resource
    && state.activePage === resource
    && input
    && activePageSession(resource).reviewExpansion.canMaterialize(input.change.key, key));
}

/** Materializes one review location, using prefetched data synchronously when available. */
function materializeReviewBulkLocation(
  key: string,
  context: ReviewBulkHydrationContext): void {
  const { resource } = context;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key) ?? context.input;
  if (input.kind === "change") {
    rerenderReviewChangeBody(key, resource);
    return;
  }
  const session = activePageSession(resource);
  if (input.kind === "location" && input.compactPreviewLocations) {
    for (const location of input.compactPreviewLocations) {
      const locationKey = reviewLocationKey(input.change.key, location);
      session.reviewExpansion.materialize(input.change.key, locationKey);
      retainReviewLocationDetails(resource, locationKey, true);
    }
  }
  else {
    session.reviewExpansion.materialize(input.change.key, key);
    retainReviewDiffDetail(resource, key, input, true);
  }
  rerenderReviewDiffItem(key, input);
}

/** Reports whether one loaded review location still belongs to active bulk hydration. */
function canRetainReviewBulkLocation(
  key: string,
  context: ReviewBulkHydrationContext): boolean {
  const { resource } = context;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key) ?? context.input;
  const session = activePageSession(resource);
  if (input.kind === "change") {
    return state.activePage === resource
      && session.reviewExpansion.isChangeExpanded(key);
  }
  return state.activePage === resource
    && session.reviewExpansion.canRetainMaterialized(input.change.key, key);
}

/** Commits one completed viewport-driven location load through the exact row renderer. */
function completeReviewBulkLocation(
  key: string,
  context: ReviewBulkHydrationContext): void {
  const { resource } = context;
  const input = reviewChangeRenderInputs.get(key) ?? reviewDiffRenderInput(key) ?? context.input;
  if (input.kind === "change") {
    rerenderReviewChangeBody(key, resource);
    return;
  }
  rerenderReviewDiffItem(key, input);
}

/** Evicts one offscreen bulk materialization while retaining explicit expansions. */
function evictReviewBulkLocation(
  key: string,
  context?: ReviewBulkHydrationContext): void {
  const resource = context?.resource ?? reviewBulkViewportResource;
  if (!resource) return;
  const session = activePageSession(resource);
  const input = context?.input ?? reviewDiffRenderInput(key);
  if (!input) return;
  if (input.kind === "change") return;
  if (input.kind === "location" && input.compactPreviewLocations) {
    let evicted = false;
    for (const location of input.compactPreviewLocations) {
      const locationKey = reviewLocationKey(input.change.key, location);
      const removed = context
        ? session.reviewExpansion.discardMaterialized(locationKey)
        : session.reviewExpansion.evictMaterialized(input.change.key, locationKey);
      if (removed) {
        evicted = true;
        retainReviewLocationDetails(resource, locationKey, false);
      }
    }
    if (evicted) rerenderReviewDiffItem(key, input);
    return;
  }
  const evicted = context
    ? session.reviewExpansion.discardMaterialized(key)
    : session.reviewExpansion.evictMaterialized(input.change.key, key);
  if (!evicted) return;
  retainReviewDiffDetail(resource, key, input, false);
  rerenderReviewDiffItem(key, input);
}

/** Builds the local expansion identity for one normalized review location. */
export function reviewLocationKey(changeKey, location) {
  return `${changeKey}\u001f${location?.key ?? ""}`;
}
/** Builds every location key owned by one edit group. */
export function reviewChangeLocationKeys(change) {
  return change.locationKeys.map(locationKey =>
    reviewLocationKey(change.key, { key: locationKey }));
}

/** Builds the child expansion keys represented by the active Review presentation. */
function reviewChangePresentationKeys(change: ReviewChangeGroup): string[] {
  if (!state.userPreferences.groupReviewOccurrencesByFile) {
    return reviewChangeLocationKeys(change);
  }
  return change.files.map(file =>
    reviewLocationKey(change.key, { key: file.scopeKey }));
}

/** Toggles one grouped changed-file diff while preserving the owning change. */
function toggleReviewFileGroup(key: string): void {
  const input = reviewFileRenderInputs.get(key);
  if (!input) throw new Error(`Review file \`${key}\` has no render input.`);
  const session = activePageSession();
  if (!session.reviewExpansion.isLocationExpanded(key)) {
    session.reviewExpansion.openLocation(input.change.key, key);
    rerenderReviewFileItem(key, { interaction: true });
    void ensureReviewFileGroupLoaded(key, input);
    return;
  }
  const decisionScope = reviewFileDecisionScope(
    input.change,
    input.group,
    input.context);
  cancelUnsavedReviewFeedback(decisionScope.key);
  session.reviewExpansion.collapseLocation(input.change.key, key);
  retainReviewFileDetail(
    state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
    key,
    false);
  rerenderReviewFileItem(key, { interaction: true });
  refreshReviewExpansionControls();
}

/** Loads the canonical grouped Review file node. */
async function ensureReviewFileGroupLoaded(
  key: string,
  input: ReviewFileRenderInput): Promise<void> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource) return;
  const session = activePageSession(resource);
  session.reviewDetailLoadErrors.delete(key);
  try {
    await loadReviewFileData(
      resource,
      key,
      input.group.scopeKey);
  }
  catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load grouped Review file.", error);
      session.reviewDetailLoadErrors.set(
        key,
        error instanceof Error ? error.message : "Unable to load grouped file diff.");
    }
  }
  if (state.activePage === resource
    && session.reviewExpansion.isLocationExpanded(key)) {
    rerenderReviewFileItem(key);
    refreshReviewExpansionControls();
  }
}

/** Reconciles one grouped file's expandable detail beneath its stable header. */
function rerenderReviewFileItem(
  key: string,
  options: ScrollHostPositionRetentionOptions = {}): HTMLElement | null {
  const input = reviewFileRenderInputs.get(key);
  const existing = document.getElementById(reviewFileItemId(key));
  if (!input || !existing) return null;
  return reconcileReviewDiffItem(
    existing,
    renderReviewFileItem(input),
    options);
}

/** Applies canonical diff state without replacing the interactive row header. */
function reconcileReviewDiffItem(
  existing: HTMLElement,
  rendered: HTMLElement,
  options: ScrollHostPositionRetentionOptions): HTMLElement {
  const scroller = existing.closest<HTMLElement>(".main");
  const currentRow = existing.querySelector<HTMLElement>(
    ":scope > .review-location-row");
  const renderedRow = rendered.querySelector<HTMLElement>(
    ":scope > .review-location-row");
  if (!currentRow && !renderedRow
    && existing.classList.contains("review-location-item-compact")
    && rendered.classList.contains("review-location-item-compact")) {
    if (scroller) retainScrollHostPosition(scroller, options);
    replace(existing, [...rendered.childNodes]);
    existing.className = rendered.className;
    disposeDomTree(rendered);
    return existing;
  }
  const currentContent = currentRow?.querySelector<HTMLElement>(
    ":scope > .review-location-content");
  const renderedContent = renderedRow?.querySelector<HTMLElement>(
    ":scope > .review-location-content");
  if (!currentRow || !renderedRow || !currentContent || !renderedContent) {
    throw new Error("Review diff row is missing its stable header structure.");
  }
  if (scroller) retainScrollHostPosition(scroller, options);
  syncReviewDiffHeaderControl(currentContent, renderedContent);
  syncReviewDiffDisclosure(currentRow, renderedRow);
  syncReviewDiffBadge(currentContent, renderedContent);
  replaceReviewDiffDetails(existing, currentRow, renderedRow);
  currentRow.className = renderedRow.className;
  existing.className = rendered.className;
  disposeDomTree(rendered);
  return existing;
}

/** Synchronizes the accessible expansion state on one persistent header control. */
function syncReviewDiffHeaderControl(
  current: HTMLElement,
  rendered: HTMLElement): void {
  current.className = rendered.className;
  for (const name of ["aria-controls", "aria-expanded", "aria-label"]) {
    const value = rendered.getAttribute(name);
    if (value == null) current.removeAttribute(name);
    else current.setAttribute(name, value);
  }
}

/** Synchronizes one optional disclosure while retaining its button and chevron. */
function syncReviewDiffDisclosure(
  currentRow: HTMLElement,
  renderedRow: HTMLElement): void {
  const current = currentRow.querySelector<HTMLElement>(
    ":scope > .review-location-disclosure");
  const rendered = renderedRow.querySelector<HTMLElement>(
    ":scope > .review-location-disclosure");
  if (!current && !rendered) return;
  if (!current || !rendered) {
    throw new Error("Review diff disclosure structure changed during reconciliation.");
  }
  syncReviewDiffHeaderControl(current, rendered);
  const currentChevron = current.querySelector<HTMLElement>(
    ":scope > .dashboard-row-toggle");
  const renderedChevron = rendered.querySelector<HTMLElement>(
    ":scope > .dashboard-row-toggle");
  if (!currentChevron || !renderedChevron) {
    throw new Error("Review diff disclosure is missing its chevron.");
  }
  currentChevron.className = renderedChevron.className;
}

/** Refreshes lazy line totals without replacing the owning content button. */
function syncReviewDiffBadge(
  currentContent: HTMLElement,
  renderedContent: HTMLElement): void {
  const current = currentContent.querySelector<HTMLElement>(
    ":scope > .review-location-diff-badge");
  const rendered = renderedContent.querySelector<HTMLElement>(
    ":scope > .review-location-diff-badge");
  if (current) {
    disposeDomTree(current);
    if (rendered) current.replaceWith(rendered);
    else current.remove();
  }
  else if (rendered) {
    currentContent.append(rendered);
  }
}

/** Replaces only decision and diff details while retaining the interactive header. */
function replaceReviewDiffDetails(
  existing: HTMLElement,
  currentRow: HTMLElement,
  renderedRow: HTMLElement): void {
  for (let detail = currentRow.nextElementSibling; detail;) {
    const next = detail.nextElementSibling;
    disposeDomTree(detail);
    detail.remove();
    detail = next;
  }
  const details: Element[] = [];
  for (let detail = renderedRow.nextElementSibling; detail;) {
    const next = detail.nextElementSibling;
    details.push(detail);
    detail = next;
  }
  existing.append(...details);
}

/** Toggles one inline review location diff while preserving page position. */
export function toggleReviewLocation(key, location, decisionKey?: string) {
  const session = activePageSession();
  const input = reviewLocationRenderInputs.get(key);
  if (!input) throw new Error(`Review location \`${key}\` has no render input.`);
  const opening = !session.reviewExpansion.isLocationExpanded(key);
  if (opening) {
    session.reviewExpansion.openLocation(input.change.key, key);
    rerenderReviewLocationItem(key, { interaction: true });
    void loadReviewLocationExpansion(key, location);
    return;
  }
  cancelUnsavedReviewFeedback(decisionKey);
  session.reviewExpansion.collapseLocation(input.change.key, key);
  retainReviewLocationDetails(
    state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
    key,
    false);
  rerenderReviewLocationItem(key, { interaction: true });
  refreshReviewExpansionControls();
}
/** Removes expansion state for one edit group and every location diff it owns. */
export function collapseReviewChangeState(changeKey) {
  const groupChanged = activePageSession().reviewExpansion.collapseChange(changeKey);
  clearReviewChildPages(
    state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null,
    "change",
    changeKey);
  return collapseReviewLocationDiffs(changeKey) || groupChanged;
}
/** Removes every expanded location diff owned by one edit group. */
export function collapseReviewLocationDiffs(changeKey) {
  let changed = false;
  const session = activePageSession();
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const prefix = reviewLocationKey(changeKey, { key: "" });
  for (const key of session.reviewDetailLoadErrors.keys()) {
    if (key.startsWith(prefix)) session.reviewDetailLoadErrors.delete(key);
  }
  const locationKeys = session.reviewExpansion.locationKeysForChange(changeKey);
  changed = session.reviewExpansion.isBulkChangeExpanded(changeKey)
    || locationKeys.length > 0;
  for (const key of session.reviewExpansion.collapseChangeLocations(
    changeKey,
    locationKeys,
    session.reviewExpansion.isChangeExpanded(changeKey))) {
    const input = reviewDiffRenderInput(key);
    if (input) retainReviewDiffDetail(resource, key, input, false);
    else if (resource?.details.has(reviewFileDetailSlot(key))) {
      retainReviewFileDetail(resource, key, false);
    }
    else retainReviewLocationDetails(resource, key, false);
  }
  return changed;
}
/** Creates the shared expansion lifecycle for one change entry. */
function reviewChangeExpansion(
  change: ReviewChangeGroup,
  locationKeys: string[]): ReviewEntryExpansion {
  const resource = state.activePage;
  const expansion = activePageSession().reviewExpansion;
  const grouped = state.userPreferences.groupReviewOccurrencesByFile;
  return {
    key: change.key,
    bulk: true,
    childrenExpanded: () => expansion.isBulkChangeExpanded(change.key)
      || expansion.isChangeExpanded(change.key)
      && locationKeys.some(key => expansion.isLocationExpanded(key)),
    expandChildren: () => expansion.expandBulkChange(change.key),
    collapseChildren: keepParentExpanded => {
      expansion.collapseChangeLocations(change.key, locationKeys, keepParentExpanded);
    },
    expandLabel: "Expand all occurrences",
    collapseLabel: "Collapse all occurrences",
    dispose: () => {
      for (const key of locationKeys) {
        if (grouped) {
          retainReviewFileDetail(
            resource as PageResource<TransformReviewIndex, ReviewDetail> | null,
            key,
            false);
        }
        else {
          retainReviewLocationDetails(
            resource as PageResource<TransformReviewIndex, ReviewDetail> | null,
            key,
            false);
        }
      }
    },
  };
}

/** Creates the shared expansion lifecycle for grouped or direct validation targets. */
function reviewValidationTargetsExpansion(
  finding: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup | null): ReviewEntryExpansion {
  const resource = state.activePage;
  const session = activePageSession();
  const parentKind = group ? "validation-group" : "validation";
  const parentKey = group?.scopeKey ?? finding.scopeKey;
  const childKeys = () => loadedReviewChildPages(
    resource as PageResource<TransformReviewIndex, ReviewDetail> | null,
    parentKind,
    parentKey)
    .flatMap(page => page.items.map(item => item.scopeKey));
  return {
    key: parentKey,
    childrenExpanded: () => session.expandedReviewFindingKeys.has(finding.scopeKey)
      && (!group || session.expandedReviewFindingGroupKeys.has(group.scopeKey))
      && childKeys().some(key => session.expandedReviewFindingTargetKeys.has(key)),
    expandChildren: () => {
      session.expandedReviewFindingKeys.add(finding.scopeKey);
      if (group) session.expandedReviewFindingGroupKeys.add(group.scopeKey);
      for (const key of childKeys()) {
        session.expandedReviewFindingTargetKeys.add(key);
      }
    },
    collapseChildren: keepParentExpanded => {
      if (keepParentExpanded) session.expandedReviewFindingKeys.add(finding.scopeKey);
      else session.expandedReviewFindingKeys.delete(finding.scopeKey);
      if (group && keepParentExpanded) {
        session.expandedReviewFindingGroupKeys.add(group.scopeKey);
      }
      else if (group) {
        session.expandedReviewFindingGroupKeys.delete(group.scopeKey);
      }
      for (const key of childKeys()) {
        session.expandedReviewFindingTargetKeys.delete(key);
      }
    },
    expandLabel: "Expand commands",
    collapseLabel: "Collapse commands",
    actionLabel: "Commands",
    load: async () => {
      await ensureAllReviewChildPages(parentKind, parentKey);
      const keys = childKeys();
      for (const key of keys) session.expandedReviewFindingTargetKeys.add(key);
      requestReviewRender();
      await runBoundedRequests(keys, async key => {
        await ensureReviewNode(key);
      }, 2);
    },
    dispose: () => {
      for (const key of childKeys()) {
        resource?.disposeDetail(reviewNodeDetailSlot(key));
      }
      clearReviewChildPages(
        resource as PageResource<TransformReviewIndex, ReviewDetail> | null,
        parentKind,
        parentKey);
    },
  };
}
/** Collapses one validation result group and releases its lazy children. */
function collapseReviewValidationGroup(group: TransformReviewValidationGroup): void {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const keys = loadedReviewChildPages(
    resource,
    "validation-group",
    group.scopeKey)
    .flatMap(page => page.items.map(item => item.scopeKey));
  const session = activePageSession();
  session.expandedReviewFindingGroupKeys.delete(group.scopeKey);
  for (const key of keys) {
    session.expandedReviewFindingTargetKeys.delete(key);
    session.reviewDetailLoadErrors.delete(key);
    resource?.disposeDetail(reviewNodeDetailSlot(key));
  }
  clearReviewChildPages(resource, "validation-group", group.scopeKey);
}
/** Collapses one validation and every loaded result group beneath it. */
function collapseReviewValidationFinding(
  finding: TransformReviewValidationFinding): void {
  const session = activePageSession();
  session.expandedReviewFindingKeys.delete(finding.scopeKey);
  if (finding.groups.length > 0) {
    for (const group of finding.groups) collapseReviewValidationGroup(group);
    return;
  }
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  const keys = loadedReviewChildPages(resource, "validation", finding.scopeKey)
    .flatMap(page => page.items.map(item => item.scopeKey));
  for (const key of keys) {
    session.expandedReviewFindingTargetKeys.delete(key);
    session.reviewDetailLoadErrors.delete(key);
    resource?.disposeDetail(reviewNodeDetailSlot(key));
  }
  clearReviewChildPages(resource, "validation", finding.scopeKey);
}
/** Returns whether one review entry has expanded children. */
function reviewEntryChildrenExpanded(expansion: ReviewEntryExpansion): boolean {
  return expansion.childrenExpanded();
}
/** Collapses one review entry's children and releases its bulk detail. */
function collapseReviewEntryChildren(
  expansion: ReviewEntryExpansion,
  keepParentExpanded = true): void {
  expansion.collapseChildren(keepParentExpanded);
  expansion.dispose();
}
/** Applies shared parent/child expansion state for any review entry type. */
export function setReviewEntryExpansionState(
  key: string,
  childKeys: string[],
  expandedEntryKeys: Set<string>,
  expandedChildKeys: Set<string>,
  collapse: boolean): void {
  expandedEntryKeys.add(key);
  for (const childKey of childKeys) {
    if (collapse) expandedChildKeys.delete(childKey);
    else expandedChildKeys.add(childKey);
  }
}
/** Applies one generic outer-row expansion action. */
function setReviewEntryExpansion(
  expansion: ReviewEntryExpansion,
  collapse: boolean,
  button?: HTMLButtonElement): void {
  if (collapse) {
    collapseReviewEntryChildren(expansion);
    requestReviewRender();
    return;
  }
  if (expansion.bulk) {
    expansion.expandChildren();
    const owner = [...document.querySelectorAll<HTMLDetailsElement>("details[data-review-change-key]")]
      .find(details => details.dataset.reviewChangeKey === expansion.key);
    if (owner) owner.open = true;
    if (button) {
      updateReviewExpansionButton(
        button,
        true,
        expansion.expandLabel,
        expansion.collapseLabel,
        expansion.actionLabel);
    }
    requestReviewRender();
    void expansion.load?.().then(() => {
      if (state.currentView === "review") {
        requestReviewRender();
        requestAnimationFrame(syncReviewBulkViewport);
      }
    });
    return;
  }
  expansion.expandChildren();
  requestReviewRender();
  if (expansion.load) void expansion.load();
}
/** Builds one generic outer-row expansion action. */
function reviewEntryExpandButton(
  expansion: ReviewEntryExpansion,
  labeled = false): HTMLButtonElement {
  const button = el(
    "button",
    labeled
      ? "dashboard-compact-tag dashboard-compact-tag-action review-expand-all review-leaf-list-cap-action-labeled"
      : "dashboard-button dashboard-icon-button review-expand-all");
  button.type = "button";
  updateReviewExpansionButton(
    button,
    reviewEntryChildrenExpanded(expansion),
    expansion.expandLabel,
    expansion.collapseLabel,
    expansion.actionLabel);
  button.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    setReviewEntryExpansion(
      expansion,
      reviewEntryChildrenExpanded(expansion),
      button);
  });
  return button;
}
/** Updates one review bulk control without rebuilding its owning disclosure. */
export function updateReviewExpansionButton(
  button,
  collapse,
  expandLabel,
  collapseLabel,
  actionLabel = "Diffs") {
  const label = collapse ? collapseLabel : expandLabel;
  const labeled = button.classList.contains("review-leaf-list-cap-action-labeled");
  const expansionIcon = icon(labeled
    ? collapse ? "chevrons-up" : "chevrons-down"
    : collapse ? "minimize-2" : "maximize-2");
  button.replaceChildren(...(labeled
    ? [expansionIcon, el("span", "", actionLabel)]
    : [expansionIcon]));
  configureDashboardActionTooltip(button, label);
}
/** Refreshes all visible review bulk controls after a native disclosure toggle. */
export function refreshReviewExpansionControls() {
  const review = activePageData<ReviewPage>();
  if (!review) return;
  const projection = activeReviewProjection(review);
  const groups = state.reviewTypeFilter === "all" || state.reviewTypeFilter === "change"
    ? reviewFilteredGroups(projection.groups)
    : [];
  renderReviewCollapseControl();
  const changes = new Map<string, ReviewChangeGroup>(
    flattenReviewGroups(groups)
      .flatMap(group => group.changes.map(change => [change.key, change] as const)),
  );
  for (const details of document.querySelectorAll<HTMLElement>(
    "#review-edit-groups details[data-review-change-key]")) {
    const change = changes.get(String(details.dataset.reviewChangeKey ?? ""));
    const button = details.querySelector<HTMLButtonElement>(".review-expand-all");
    if (!change || !button) continue;
    const expansion = reviewChangeExpansion(
      change,
      reviewChangePresentationKeys(change));
    updateReviewExpansionButton(
      button,
      reviewEntryChildrenExpanded(expansion),
      expansion.expandLabel,
      expansion.collapseLabel,
      expansion.actionLabel);
  }
  const validationGroups = new Map<string, {
    finding: TransformReviewValidationFinding;
    group: TransformReviewValidationGroup;
  }>((review.findings?.validations ?? []).flatMap(finding =>
    finding.groups.map(group => [
      group.scopeKey,
      { finding, group },
    ] as const)));
  for (const details of document.querySelectorAll<HTMLElement>(
    "#review-edit-groups [data-review-validation-group-key]")) {
    const entry = validationGroups.get(String(
      details.dataset.reviewValidationGroupKey ?? ""));
    const button = details.querySelector<HTMLButtonElement>(".review-expand-all");
    if (!entry || !button) continue;
    const expansion = reviewValidationTargetsExpansion(
      entry.finding,
      entry.group);
    updateReviewExpansionButton(
      button,
      reviewEntryChildrenExpanded(expansion),
      expansion.expandLabel,
      expansion.collapseLabel,
      expansion.actionLabel);
  }
  const directValidations = new Map(
    (review.findings?.validations ?? [])
      .filter(finding => finding.groups.length === 0)
      .map(finding => [finding.scopeKey, finding] as const));
  for (const details of document.querySelectorAll<HTMLElement>(
    "#review-edit-groups details[data-review-finding-scope-key]")) {
    const finding = directValidations.get(String(
      details.dataset.reviewFindingScopeKey ?? ""));
    const button = details.querySelector<HTMLButtonElement>(
      ":scope > .review-node-body > .review-direct-leaf-section "
      + "> .review-leaf-list-cap .review-expand-all");
    if (!finding || !button) continue;
    const expansion = reviewValidationTargetsExpansion(finding, null);
    updateReviewExpansionButton(
      button,
      reviewEntryChildrenExpanded(expansion),
      expansion.expandLabel,
      expansion.collapseLabel,
      expansion.actionLabel);
  }
}
/** Loads one lazy review diff expansion through its final visible render. */
async function loadReviewLocationExpansion(
  key,
  location): Promise<void> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource) {
    return;
  }
  const session = activePageSession(resource);
  const loaded = await ensureReviewLocationLoaded(key, location, false);
  if (!loaded) {
    session.reviewExpansion.discardLocation(key);
    if (state.activePage === resource) rerenderReviewLocationItem(key);
    return;
  }
  rerenderReviewLocationItem(key);
  refreshReviewExpansionControls();
}

/** Loads one region diff and reports whether its location remains expanded. */
export async function ensureReviewLocation(key, location): Promise<boolean> {
  return ensureReviewLocationLoaded(key, location);
}

/** Loads and caches one location detail without requiring DOM materialization. */
async function loadReviewLocationData(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  key,
  location): Promise<boolean> {
  const session = activePageSession(resource);
  const contextLines = activeReviewContextLines();
  const slot = reviewLocationDetailSlot(key, contextLines);
  const loaded = await loadReviewDiffData(
    resource,
    slot,
    () => retainReviewLocationDetails(
      resource,
      key,
      session.reviewExpansion.isLocationExpanded(key)),
    () => loadReviewLocation(resource, key, location.key, contextLines));
  return loaded
    && contextLines === activeReviewContextLines();
}

/** Loads and caches one grouped-file detail without requiring DOM materialization. */
async function loadReviewFileData(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  key: string,
  scopeKey: string): Promise<boolean> {
  const session = activePageSession(resource);
  const slot = reviewFileDetailSlot(key);
  return loadReviewDiffData(
    resource,
    slot,
    () => retainReviewFileDetail(
      resource,
      key,
      session.reviewExpansion.isLocationExpanded(key)),
    () => loadReviewFileDetail(resource, key, scopeKey));
}

/** Coalesces one cached Review diff load under the active page owner. */
async function loadReviewDiffData(
  resource: PageResource<TransformReviewIndex, ReviewDetail>,
  slot: string,
  retain: () => void,
  loadDetail: () => Promise<TransformReviewNodeDetail>): Promise<boolean> {
  if (resource.details.has(slot)) {
    retain();
    return true;
  }
  const session = activePageSession(resource);
  let load = session.reviewDiffLoads.get(slot);
  if (!load) {
    session.detailLoadingKeys.add(slot);
    load = loadDetail()
      .then(() => undefined)
      .finally(() => {
        if (session.reviewDiffLoads.get(slot) === load) {
          session.detailLoadingKeys.delete(slot);
          session.reviewDiffLoads.delete(slot);
        }
      });
    session.reviewDiffLoads.set(slot, load);
  }
  await load;
  return state.activePage === resource && resource.details.has(slot);
}

/** Loads one region diff and reports whether it remains visible. */
async function ensureReviewLocationLoaded(
  key,
  location,
  requestRender = true): Promise<boolean> {
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  if (!resource) return false;
  const session = activePageSession(resource);
  session.reviewDetailLoadErrors.delete(key);
  try {
    const loaded = await loadReviewLocationData(resource, key, location);
    if (!loaded
      || !session.reviewExpansion.isLocationExpanded(key)) return false;
    if (requestRender) requestReviewRender();
    return true;
  }
  catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load review location.", error);
      session.reviewDetailLoadErrors.set(
        key, error instanceof Error ? error.message : "Unable to load Review detail.");
      if (requestRender && state.activePage === resource && state.currentView === "review") {
        requestReviewRender();
      }
    }
    return false;
  }
}
/** Coalesces review rendering to one scroll-preserving update per frame. */
function requestReviewRender(): void {
  if (reviewRenderFrame !== null) return;
  const scroller = state.currentView === "review" && typeof document !== "undefined"
    ? document.querySelector<HTMLElement>(".main")
    : null;
  const top = scroller ? scroller.scrollTop : 0;
  reviewRenderFrame = requestAnimationFrame(() => {
    reviewRenderFrame = null;
    if (state.currentView !== "review") return;
    const review = activePageData<ReviewPage>();
    if (!review) return;
    renderReview(review);
    if (scroller) scroller.scrollTop = top;
  });
}
/** Prevents browser-restored disclosure state from diverging from page-owned expansion state. */
function stabilizeReviewDisclosureState(
  details: HTMLDetailsElement,
  isExpanded: () => boolean): void {
  requestAnimationFrame(() => {
    const expanded = isExpanded();
    if (details.isConnected && details.open !== expanded) {
      details.open = expanded;
    }
  });
}
/** Binds one lazy disclosure to page-owned expansion state instead of native state. */
function bindReviewDisclosureState(
  details: HTMLDetailsElement,
  summary: HTMLElement,
  isExpanded: () => boolean,
  open: () => void,
  close: () => void): void {
  summary.addEventListener("click", () => {
    if (isExpanded()) close();
    else open();
  });
  stabilizeReviewDisclosureState(details, isExpanded);
}
/** Finds the canonical captured diff file for one review edit location. */
export function reviewLocationDiffFile(location, key) {
  const detail = state.activePage?.details.get(
    reviewLocationDetailSlot(key)) as TransformReviewNodeDetail | undefined;
  if (detail?.location?.key !== location?.key) return null;
  return detail?.diff ? {
    targetId: location?.targetId,
    filePath: location?.file,
    rawPatch: detail.diff,
    changeFacts: detail.changeFacts ?? [],
    editRegions: [{
      oldStart: location?.oldStart,
      oldCount: location?.oldCount,
      newStart: location?.newStart,
      newCount: location?.newCount,
    }],
  } : null;
}
/** Renders one region diff directly beneath its review location row. */
export function renderReviewLocationDiff(location, key, leadingHunk?: string) {
  const error = activePageSession().reviewDetailLoadErrors.get(key);
  if (error) return empty(error);
  const file = reviewLocationDiffFile(location, key);
  if (!file?.rawPatch) {
    const detail = el("div", "dashboard-leaf-diff");
    detail.append(el("p", "empty review-location-diff-empty",
      file ? diffPatchUnavailableMessage() : "Loading…"));
    return detail;
  }
  return renderReviewDiffRows(
    reviewLocationDiffRows(file, leadingHunk),
    file.changeFacts);
}
/** Builds the visible row stream for one focused Review location. */
function reviewLocationDiffRows(file, leadingHunk?: string): UnifiedDiffRow[] {
  const hunks = reviewLocationDiffHunks(file);
  const rows: UnifiedDiffRow[] = [];
  for (const hunk of hunks) {
    for (const line of hunk.rows) {
      if (line.kind !== "hunk") rows.push(line);
    }
  }
  if (leadingHunk) {
    rows.unshift({
      kind: "hunk",
      oldLine: "",
      newLine: "",
      prefix: "",
      text: leadingHunk,
    });
  }
  return rows;
}
/** Renders one prepared Review diff row stream in the active layout. */
function renderReviewDiffRows(
  rows: readonly UnifiedDiffRow[],
  changeFacts): HTMLElement {
  const body = el("div", "diff-hunk dashboard-leaf-diff");
  renderUnifiedDiffRows(body, rows, {
    items: [],
    changeFacts,
    showFactOverlays: false,
  }, {
    spanSideBySideHunks: true,
  });
  initializeDiffHorizontalPosition(body);
  if (!body.childElementCount) body.append(empty("No region diff is available."));
  return body;
}
/** Parses the region diff represented by one review edit location. */
export function reviewLocationDiffHunks(file) {
  if (!file?.rawPatch) return [];
  return parseUnifiedDiffHunks(file.rawPatch, file.editRegions ?? []);
}
/** Builds compact change and line totals for one edit group. */
export function reviewChangeDiffStats(change) {
  const stats = change.stats ?? {};
  return {
    changes: Number(stats.locationCount) || 0,
    files: Number(stats.fileCount) || 0,
    added: Number(stats.addedLineCount) || 0,
    removed: Number(stats.deletedLineCount) || 0,
  };
}
/** Returns persisted location totals with lazy patch fallback for zero-count directions. */
export function reviewLocationDiffLineTotals(
  location,
  loadFile: () => ReturnType<typeof reviewLocationDiffFile> | null) {
  const persistedAdded = Number(location?.newCount) || 0;
  const persistedRemoved = Number(location?.oldCount) || 0;
  if (persistedAdded > 0 && persistedRemoved > 0) {
    return { added: persistedAdded, removed: persistedRemoved };
  }
  const loaded = reviewLocationDiffHunks(loadFile());
  return {
    added: persistedAdded
      || loaded.reduce((total, hunk) =>
        total + hunk.rows.filter(row => row.kind === "added").length, 0),
    removed: persistedRemoved
      || loaded.reduce((total, hunk) =>
        total + hunk.rows.filter(row => row.kind === "removed").length, 0),
  };
}
/** Renders colored line totals for one focused review region. */
export function reviewLocationDiffBadge(location, key, expanded) {
  const { added, removed } = reviewLocationDiffLineTotals(
    location,
    expanded ? () => reviewLocationDiffFile(location, key) : () => null);
  if (added === 0 && removed === 0) return null;
  const badge = el("span", "dashboard-change-summary-badge review-location-diff-badge");
  badge.setAttribute(
    "aria-label",
    `${countLabel(added, "line")} added, ${countLabel(removed, "line")} removed`);
  appendDashboardLineTotals(badge, { added, removed });
  return badge;
}
/** Renders combined file-count and line-total metrics for one edit group. */
export function reviewChangeSummaryBadge(change) {
  const stats = reviewChangeDiffStats(change);
  return reviewSummaryBadges(stats);
}
/** Renders combined file-count and line-total metrics for one recursive group. */
export function reviewGroupSummaryBadge(group) {
  const stats = {
    files: Number(group.stats?.fileCount) || 0,
    added: Number(group.stats?.addedLineCount) || 0,
    removed: Number(group.stats?.deletedLineCount) || 0,
  };
  return reviewSummaryBadges(stats);
}
/** Groups one combined review summary badge for responsive overflow handling. */
function reviewSummaryBadges(stats) {
  const badges = el("span", "review-node-summary-badge review-node-summary-metrics");
  const summary = dashboardFileChangesBadge(stats, null);
  summary.dataset.reviewSummaryPriority = "20";
  badges.append(summary);
  return badges;
}
/** Renders the transform-wide review changes and line totals. */
export function reviewAggregateChangesBadge(snapshot) {
  const lines = snapshot?.diffSummary ?? {};
  const stats = {
    files: Number(lines.changedFileCount) || 0,
    added: Number(lines.addedLineCount) || 0,
    removed: Number(lines.deletedLineCount) || 0,
  };
  return dashboardFileChangesBadge(stats, null);
}
/** Updates one review filter and re-renders the hierarchy. */
export function setReviewFilter(name, value) {
  if (reviewFiltersLockedByDraft()) return;
  if (name === "type") state.reviewTypeFilter = value || "all";
  if (name === "target") state.reviewTargetFilter = value || "all";
  if (name === "search") state.reviewSearch = String(value ?? "").toLowerCase();
  state.activePage?.clearDetails();
  const session = activePageSession();
  session.reviewExpansion.clearLocations();
  stopReviewBulkViewport();
  const review = activePageData<ReviewPage>();
  if (review) renderReview(review);
}

/** Resets Review filters and every expanded or selected review row. */
export function resetReviewPanel(): void {
  if (reviewFiltersLockedByDraft()) return;
  state.reviewSearch = "";
  state.reviewTypeFilter = "all";
  state.reviewTargetFilter = "all";
  collapseExpandedReviewRows();
}

/** Collapses every expanded review row without opening closed rows. */
export function collapseExpandedReviewRows() {
  if (reviewFiltersLockedByDraft()) return;
  const session = activePageSession();
  for (const scopeKey of [...session.reviewFeedbackEditorKeys]) {
    cancelUnsavedReviewFeedback(scopeKey);
  }
  session.expandedReviewGroupKeys.clear();
  const resource = state.activePage as PageResource<TransformReviewIndex, ReviewDetail> | null;
  for (const key of session.reviewExpansion.clear()) {
    const input = reviewDiffRenderInput(key);
    if (input) retainReviewDiffDetail(resource, key, input, false);
    else if (resource?.details.has(reviewFileDetailSlot(key))) {
      retainReviewFileDetail(resource, key, false);
    }
    else retainReviewLocationDetails(resource, key, false);
  }
  session.expandedReviewFindingKeys.clear();
  session.expandedReviewFindingGroupKeys.clear();
  session.expandedReviewFindingTargetKeys.clear();
  session.selectedReviewSummaryObservationKey = null;
  session.compactReviewAutoChangeKeys.clear();
  session.compactReviewFullChangeKeys.clear();
  session.compactReviewLocalChangeKeys.clear();
  session.reviewDetailLoadErrors.clear();
  state.activePage?.cancelDetailRequests();
  stopReviewBulkViewport();
  requestReviewRender();
}
