////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/evidence.ts
//
//  Abstract:
//      Evidence ledger, nested detail, filtering, and rendering ownership.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { evidenceTypeOptions } from "../constants";
import { el,replace,text } from "../ui/dom";
import {
eventFilterLabel
} from "../events";
import { evidenceFileDisplayPath,evidenceFileMatches } from "../state/evidence";
import {
norm,
searchQuery,
stableStringHash,
titleLabel,
uniqueValues
} from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import { configureDashboardActionTooltip } from "../ui/dashboard";
import { contiguousIndexedPages,indexedPageChainComplete,loadContinuationChain } from "../infrastructure/continuation_chain";
import { PageResource } from "../infrastructure/page_resource";
import { toneClass } from "../ui/presentation";
import { diffRoute,evidenceRoute,isDashboardView,parseHashRoute,progressRoute,routeHash } from "../routes";
import { activePageSession,state } from "../state";
import type {
TransformDashboardChangedFileDetail,
TransformDashboardValidationOutputPreview,
TransformEvidenceCatalog,
TransformEvidenceEntryBatch,
TransformEvidencePatternFilePage
} from "../types";
import { normalizePatternInstanceStatus,patternInstanceStatusTone } from "../diff_evidence";
import { targetPathKey } from "../infrastructure/identities";
import { AutomaticContinuationRegistry } from "../infrastructure/automatic_continuation";
import { diffCanonicalFiles,diffLayoutToggleOption,diffNormalizeCurrentFiles,diffSnapshotTargetWorkspaceDirectory,mergeChangedFileDetail,renderUnifiedDiffRows } from "./diff";
import { dashboardCommandExitBadge,dashboardCommandViewerBody } from "./command_viewer";
import { diffShapePresentation } from "./changes";
import { eventDetailFacts,eventFilterChip,eventJsonDisclosure,eventStatusText,firstPresentEventValue,isPresentEventValue } from "./event_presentation";
import { codeShapeDetails,compactValidationsValue,compareEvidencePatternLocationText,evidenceContractPattern,evidenceExplanationText,evidenceIssueExampleMessage,evidenceIssueGroupKey,evidenceIssueGroupLabel,evidenceIssueItem,evidenceIssueLedgerCounts,evidenceIssueLocationKey,evidenceIssueSummaryCounts,evidenceItemTone,evidenceLatestSourceEventSequence,evidenceLedgerItems,evidenceLocationRelevantEditRegions,evidenceLocationsRelevantDiffRows,evidencePatternCompareLocationRows,evidencePatternDisplayId,evidencePatternFileRows,evidencePatternIsForbidden,evidencePatternLedgerTone,evidencePatternLocationStartLine,evidencePatternMatchCount,evidencePatternPositiveNumber,evidencePatternShapeCandidatePairs,evidenceTargetCountLabel,evidenceTargetIds,evidenceValidationItem,evidenceValidationLedgerCounts,evidenceValidationStatus,issueConcreteEvidenceFilePath,issueInlineDiffEndLine,issueInlineDiffStartLine,patternEvidenceLocationCountLabel,patternEvidenceLocationRows,patternGlobsSection,patternOperationLabel,renderPatternPreview,stableIssueExampleRows,updateEvidenceLedgerColumnLayout,validationAggregate } from "./evidence_projection";
import { ensureValidationOutputPreview,loadedValidationOutputPreview,validationOutputPreviewError } from "./validation_output";
import { activePageModel,bindControl,countLabel,dashboardDisclosure,dashboardRowChevron,detailFacts,detailLinks,empty,lowerInitialLabel,renderDashboardLayeredRowPendingBody,renderSelectDropdown,renderToggleDropdown,shouldHideSingleTarget,showingCountLabel,status,syncDashboardCollapseButton,syncTransformTargetFilterVisibility } from "./view_shared";
/** Creates the active Evidence page index resource. */
type EvidencePageDetail =
  | TransformEvidenceEntryBatch
  | TransformEvidencePatternFilePage
  | TransformDashboardChangedFileDetail
  | TransformDashboardValidationOutputPreview;

/** Rendering toggles for one Evidence detail panel. */
interface EvidenceDetailContentOptions {
  includeJson?: boolean;
}

/** Active automatic continuation observers keyed by Evidence entry. */
const evidenceEntryContinuations =
  new AutomaticContinuationRegistry<NonNullable<typeof state.activePage>>();
/** Stable row retained across synchronous and asynchronous Evidence rerenders. */
let evidenceScrollAnchorKey: string | null = null;

/** Applies the shared connected-card shell to one expandable Evidence row. */
function evidenceNestedRowClasses(classes: string, expanded: boolean): string {
  return `dashboard-layered-card dashboard-layered-row ${classes}${expanded
    ? " dashboard-layered-card-open selected expanded"
    : ""}`;
}

/** Creates the lazily loaded page resource backing the Evidence view. */
export function createEvidencePage(): PageResource<TransformEvidenceCatalog, EvidencePageDetail> {
  return new PageResource("evidence", "evidence", signal =>
    getJson<TransformEvidenceCatalog>(scopedApiPath("evidence"), signal),
  (detail, page) =>
    detail.transformId === page.transformId
    && detail.lastEventSequence === page.lastEventSequence);
}
/** Loads one bounded issue, pattern, or validation entry batch. */
export function loadEvidenceEntryBatch(
  resource: PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
  kind: "issue" | "pattern" | "validation",
  evidenceKey: string,
  batchIndex = 1,
  query = evidenceEntryBatchQuery(kind, evidenceKey, batchIndex)): Promise<TransformEvidenceEntryBatch> {
  return resource.loadDetail(evidenceEntryBatchSlot(kind, evidenceKey, batchIndex), signal =>
    getJson<TransformEvidenceEntryBatch>(
      evidenceEntryApiPath(kind, evidenceKey, query),
      signal)) as Promise<TransformEvidenceEntryBatch>;
}

/** Loads one lightweight pattern file page under the active Evidence resource. */
function loadEvidencePatternFilePage(
  resource: PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
  patternId: string,
  pageIndex: number): Promise<TransformEvidencePatternFilePage> {
  const slot = evidencePatternFilePageSlot(patternId, pageIndex);
  const existing = resource.details.get(slot) as TransformEvidencePatternFilePage | undefined;
  if (existing?.operation === "evidence.pattern-files") return Promise.resolve(existing);
  const session = activePageSession(resource);
  session.detailLoadingKeys.add(slot);
  return resource.loadDetail(slot, signal =>
      getJson<TransformEvidencePatternFilePage>(
        evidenceEntryApiPath(
          "pattern",
          patternId,
          evidencePatternFilePageQuery(patternId, pageIndex)),
        signal))
    .finally(() => {
      session.detailLoadingKeys.delete(slot);
    });
}

/** Builds one URL-safe generic Evidence entry route. */
export function evidenceEntryApiPath(kind: string, evidenceKey: string, query: string): string {
  return `${scopedApiPath(`evidence/${encodeURIComponent(kind)}/${encodeURIComponent(evidenceKey)}`)}?${query}`;
}

/** Builds one bounded lightweight pattern file page query. */
function evidencePatternFilePageQuery(patternId: string, pageIndex: number): string {
  const params = evidenceEntryFilterParams("pattern", patternId);
  params.set("projection", "files");
  params.set("batch", String(Math.max(1, pageIndex)));
  params.set("batchSize", "100");
  return params.toString();
}

/** Builds the current bounded Evidence entry query. */
export function evidenceEntryBatchQuery(kind?: string, evidenceKey?: string, batchIndex = 1): string {
  const params = evidenceEntryFilterParams(kind, evidenceKey);
  params.set("batch", String(Math.max(1, batchIndex)));
  return params.toString();
}

/** Builds filter params shared by all automatically loaded batches of one entry. */
function evidenceEntryFilterParams(kind?: string, evidenceKey?: string): URLSearchParams {
  const params = new URLSearchParams();
  const targetId = evidenceEntryTargetFilter(kind, evidenceKey);
  if (targetId !== "all") params.set("targetId", targetId);
  if (state.evidenceStatusFilter !== "all") params.set("status", state.evidenceStatusFilter);
  const query = searchQuery(state.evidenceSearch);
  if (query && !evidenceEntryParentMatchesSearch(kind, evidenceKey, query)) params.set("q", query);
  return params;
}

/** Returns explicit route scope before falling back to the outer target filter. */
function evidenceEntryTargetFilter(kind?: string, evidenceKey?: string): string {
  if (kind === "pattern"
    && state.evidencePattern?.patternId === evidenceKey
    && state.evidencePattern.targetId
    && state.evidencePattern.targetId !== "all") {
    return state.evidencePattern.targetId;
  }
  if (kind === "validation"
    && state.evidenceValidation?.validationId === evidenceKey
    && state.evidenceValidation.targetId
    && state.evidenceValidation.targetId !== "all") {
    return state.evidenceValidation.targetId;
  }
  if (kind === "issue"
    && evidenceIssueSelectionKey(state.evidenceIssue) === evidenceKey
    && state.evidenceIssue.targetId
    && state.evidenceIssue.targetId !== "all") {
    return state.evidenceIssue.targetId;
  }
  const item = evidenceEntryCatalogItem(kind, evidenceKey);
  const directTargetId = String(item?.raw?.targetId ?? "").trim();
  if (directTargetId && directTargetId !== "all") return directTargetId;
  const targetIds = evidenceTargetIds(item?.raw);
  if (targetIds.length === 1) return targetIds[0];
  return state.evidenceTargetFilter;
}

/** Resolves one stable catalog entry without depending on active route selection. */
function evidenceEntryCatalogItem(
  kind: string | undefined,
  evidenceKey: string | undefined) {
  if (!kind || !evidenceKey) return null;
  return evidenceLedgerItems(activePageModel()).find(candidate =>
    candidate.type === kind
    && (kind === "pattern"
      ? String(candidate.raw?.patternId ?? "") === evidenceKey
      : kind === "validation"
        ? evidenceValidationRouteKey(candidate.raw) === evidenceKey
        : evidenceIssueGroupKey(candidate.raw) === evidenceKey)) ?? null;
}

/** Returns the page-owned cache slot for one Evidence entry query. */
export function evidenceEntryBatchSlot(
  kind: string,
  evidenceKey: string,
  batchIndex = 1): string {
  const filterKey = evidenceEntryFilterParams(kind, evidenceKey).toString();
  return `entry:${kind}:${evidenceKey}:${filterKey}:batch:${Math.max(1, batchIndex)}`;
}

/** Returns the page-owned cache slot for one lightweight pattern file page. */
function evidencePatternFilePageSlot(patternId: string, pageIndex: number): string {
  const filterKey = evidenceEntryFilterParams("pattern", patternId).toString();
  return `entry:pattern:${patternId}:${filterKey}:files:${Math.max(1, pageIndex)}`;
}

/** Returns the page-owned cache slot for one exact pattern target detail. */
function evidencePatternTargetDetailSlot(patternId: string, targetId: string): string {
  return `entry:pattern:${patternId}:target:${targetId}:detail`;
}

/** Reports whether the outer entry itself satisfies the current search. */
function evidenceEntryParentMatchesSearch(kind: string | undefined, evidenceKey: string | undefined, query: string): boolean {
  const item = evidenceEntryCatalogItem(kind, evidenceKey);
  return Boolean(item && evidenceSearchText(item).includes(query));
}

/** Loads one changed-file patch owned and cached by the active Evidence page. */
export function loadEvidenceChangedFile(
  resource: PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
  targetId: string,
  filePath: string): Promise<TransformDashboardChangedFileDetail> {
  return resource.loadDetail(evidenceChangedFileDetailSlot(targetId, filePath), async (signal: AbortSignal) => {
    const detail = await getJson<TransformDashboardChangedFileDetail>(
      evidenceChangedFileApiPath(targetId, filePath),
      signal);
    return {
      ...detail,
      file: { ...detail.file, targetId, filePath },
    };
  });
}

/** Builds the existing selected changed-file detail route for Evidence expansion. */
export function evidenceChangedFileApiPath(targetId: string, filePath: string): string {
  const query = new URLSearchParams({ path: filePath });
  return `${scopedApiPath(`changes/files/${encodeURIComponent(targetId)}`)}?${query}`;
}

/** Returns the page-owned slot shared by issue and pattern rows for one file. */
export function evidenceChangedFileDetailSlot(targetId: string, filePath: string): string {
  return `file:${targetPathKey(targetId, filePath)}`;
}

/** Binds controls owned by the active Evidence page. */
export function bindEvidenceControls(): void {
  bindControl("evidence-search", "input", event =>
    setEvidenceFilter("search", (event.target as HTMLInputElement | null)?.value));
  bindControl("evidence-collapse-expanded", "click", () => {
    disposeEvidenceContinuations();
    activePageSession().expandedEvidenceItemKeys.clear();
    activePageSession().expandedEvidenceDetailKeys.clear();
    if (state.evidenceSelectionKind === "validation") closeEvidenceValidationLedgerRoute();
    if (state.evidenceSelectionKind === "pattern") closeEvidencePatternLedgerRoute();
    if (state.evidenceSelectionKind === "issue") closeEvidenceIssueLedgerRoute();
    const model = activePageModel();
    if (model) renderEvidence(model);
  });
}
/** Prunes expanded evidence rows that are no longer visible. */
export function pruneExpandedEvidenceItems(items) {
  const visible = new Set(items.map(item => item.key).filter(Boolean));
  for (const key of activePageSession().expandedEvidenceItemKeys) {
    if (!visible.has(key)) activePageSession().expandedEvidenceItemKeys.delete(key);
  }
}
/** Updates the evidence ledger collapse-all control. */
export function renderEvidenceExpansionControls() {
  const collapse = document.getElementById("evidence-collapse-expanded") as HTMLButtonElement | null;
  if (!collapse) return;
  const count = activePageSession().expandedEvidenceItemKeys.size;
  collapse.hidden = false;
  syncDashboardCollapseButton(collapse, count, "evidence rows", "evidence rows");
  collapse.replaceChildren(icon("minimize-2"));
}
/** Returns validation summary tone for the active Evidence view. */
export function validationSummaryTone(validationCounts) {
  if (validationCounts.failed > 0) return "error";
  if (!validationCounts.total) return "neutral";
  if (validationCounts.passed >= validationCounts.total) return "success";
  return "info";
}
/** Returns validation detail for the active Evidence view. */
export function validationDetail(validationCounts) {
  if (!validationCounts.total) return "No validation matrix";
  if (validationCounts.failed) return `${validationCounts.failed} failed`;
  if (validationCounts.missing) return `${validationCounts.missing} missing`;
  return "All passed";
}
/** Renders evidence in the active dashboard view. */
export function renderEvidence(snapshot) {
  pruneEvidenceEntryContinuationObservers();
  renderEvidenceSummaryPills(snapshot);
  renderEvidenceLedger(snapshot);
}

/** Disconnects continuation observers that no longer belong to an expanded active entry. */
function pruneEvidenceEntryContinuationObservers(): void {
  evidenceEntryContinuations.prune();
}
/** Renders evidence summary pills in the active dashboard view. */
export function renderEvidenceSummaryPills(snapshot) {
  const evidence = snapshot.evidence ?? {};
  const validationCounts = validationAggregate(evidence);
  const patternCounts = evidencePatternSummaryCounts(evidence.patterns ?? []);
  const issueCounts = evidenceIssueSummaryCounts(evidence);
  const pills = [];
  if (issueCounts.total > 0) {
    pills.push(evidenceTypeSummaryPill(
      "issues",
      issueCounts.value,
      evidenceIssueSummaryTone(issueCounts),
      "issue"));
  }
  if (patternCounts.evaluated > 0) {
    pills.push(evidenceTypeSummaryPill(
      "patterns",
      patternCounts.value,
      evidencePatternSummaryTone(patternCounts),
      "pattern"));
  }
  if (validationCounts.total > 0) {
    pills.push(evidenceTypeSummaryPill(
      "validations",
      compactValidationsValue(validationCounts),
      validationSummaryTone(validationCounts),
      "validation"));
  }
  replace("evidence-ledger-summary-pills", pills);
}
/** Returns one summary pill that toggles its matching Evidence type filter. */
function evidenceTypeSummaryPill(label, value, tone, type) {
  const active = state.evidenceTypeFilter === type;
  const action = active
    ? `Clear ${type} filter`
    : `Show only ${type} evidence`;
  const button = el(
    "button",
    `dashboard-summary-pill ${toneClass(tone)} dashboard-summary-filter`);
  button.type = "button";
  button.title = action;
  button.setAttribute("aria-label", `${value} ${label}. ${action}`);
  button.setAttribute("aria-pressed", String(active));
  button.append(
    el("strong", "dashboard-summary-pill-value", String(value)),
    el("span", "dashboard-summary-pill-label", label));
  button.addEventListener("click", () =>
    setEvidenceFilter("type", active ? "all" : type));
  return button;
}
/** Returns evidence issue summary tone for the active Evidence view. */
export function evidenceIssueSummaryTone(issueCounts) {
  if (issueCounts.unresolved) return "warning";
  if (issueCounts.ambiguous) return "warning";
  if (issueCounts.unverified) return "warning";
  return issueCounts.total ? "success" : "neutral";
}
/** Returns evidence pattern summary counts for the active Evidence view. */
export function evidencePatternSummaryCounts(patterns) {
  const outcomes = (patterns ?? [])
    .filter(pattern =>
      Number(pattern?.locationCount ?? 0) > 0
      || (evidencePatternIsForbidden(pattern)
        && evidencePatternLedgerTone(pattern) === "success"))
    .map(pattern => {
      if (evidencePatternIsForbidden(pattern)) {
        return evidencePatternMatchCount(pattern) === 0 ? "success" : "error";
      }
      const tone = evidencePatternLedgerTone(pattern);
      return tone === "success" || tone === "error" ? tone : "warning";
    });
  const satisfied = outcomes.filter(tone => tone === "success").length;
  const failed = outcomes.filter(tone => tone === "error").length;
  const warning = outcomes.filter(tone => tone === "warning").length;
  const evaluated = satisfied + failed + warning;
  return {
    satisfied,
    failed,
    warning,
    evaluated,
    value: `${satisfied}/${evaluated}`,
  };
}
/** Returns evidence pattern summary tone for the active Evidence view. */
export function evidencePatternSummaryTone(patternCounts) {
  if (patternCounts.failed > 0) return "error";
  if (patternCounts.warning > 0) return "warning";
  return patternCounts.evaluated > 0 ? "success" : "neutral";
}
/** Returns evidence pattern summary detail for the active Evidence view. */
export function evidencePatternSummaryDetail(patternCounts) {
  const parts = [
    `${patternCounts.satisfied} of ${countLabel(patternCounts.evaluated, "pattern")} satisfied`,
  ];
  if (patternCounts.failed) {
    parts.push(`${countLabel(patternCounts.failed, "forbidden pattern violation")}`);
  }
  if (patternCounts.warning) {
    parts.push(`${countLabel(patternCounts.warning, "pattern")} need review`);
  }
  return parts.join(", ");
}
/** Renders evidence ledger in the active dashboard view. */
export function renderEvidenceLedger(snapshot) {
  const allItems = evidenceLedgerItems(snapshot);
  const items = allItems.filter(evidenceItemMatchesFilters);
  const routedItem = state.evidenceSelectionKind === "validation"
    ? items.find(item =>
      item.type === "validation"
      && evidenceValidationRouteKey(item.raw) === state.evidenceValidation?.validationId)
    : state.evidenceSelectionKind === "pattern"
      ? items.find(item =>
        item.type === "pattern"
        && String(item.raw?.patternId ?? "") === state.evidencePattern?.patternId)
      : state.evidenceSelectionKind === "issue"
        ? items.find(item =>
          item.type === "issue"
          && evidenceIssueGroupKey(item.raw) === state.evidenceIssue?.issueKey)
      : null;
  if (routedItem) {
    state.evidenceSelectedItemKey = routedItem.key;
    activePageSession().expandedEvidenceItemKeys.add(routedItem.key);
  }
  const selected = items.find(item => item.key === state.evidenceSelectedItemKey) ?? items[0] ?? null;
  state.evidenceSelectedItemKey = selected?.key ?? null;
  pruneExpandedEvidenceItems(items);
  renderEvidenceFilterControls();
  renderEvidenceOptionsControl();
  renderEvidenceExpansionControls();
  const ledgerCountLabel = countLabel(allItems.length, "entry", "entries");
  const [ledgerCountValue, ledgerCountUnit] = ledgerCountLabel.split(/\s+/, 2);
  const ledgerCount = document.getElementById("evidence-ledger-count");
  if (ledgerCount) {
    ledgerCount.setAttribute("aria-label", ledgerCountLabel);
    ledgerCount.replaceChildren(
      el("strong", "dashboard-summary-pill-value", ledgerCountValue),
      el("span", "dashboard-summary-pill-label", ledgerCountUnit));
  }
  text("evidence-ledger-foot", showingCountLabel(items.length, allItems.length, "entry", "entries"));
  replace("evidence-ledger-list", items.length ? items.map(renderEvidenceLedgerItem) : [renderEvidenceEmptyState(allItems.length)]);
  updateEvidenceLedgerColumnLayout();
  const list = document.getElementById("evidence-ledger-list");
  if (list && state.evidenceLedgerScrollTop) {
    list.scrollTop = state.evidenceLedgerScrollTop;
    state.evidenceLedgerScrollTop = 0;
  }
}
/** Renders evidence filter controls in the active dashboard view. */
export function renderEvidenceFilterControls() {
  const search = document.getElementById("evidence-search") as HTMLInputElement | null;
  if (search && search.value !== state.evidenceSearch) search.value = state.evidenceSearch;
  normalizeEvidenceStatusFilter();
  renderSelectDropdown("evidence-status-filter", "evidence-status", evidenceLedgerStatusOptions(), state.evidenceStatusFilter, evidenceFilterDropdownConfig);
  renderSelectDropdown("evidence-type-filter", "evidence-type", evidenceTypeOptions, state.evidenceTypeFilter, evidenceFilterDropdownConfig);
  const target = document.getElementById("evidence-target-filter");
  if (target) {
    renderSelectDropdown(
      "evidence-target-filter",
      "evidence-target",
      evidenceLedgerTargetOptions(),
      state.evidenceTargetFilter,
      evidenceFilterDropdownConfig);
    syncTransformTargetFilterVisibility(target, () => {
      state.evidenceTargetFilter = "all";
    });
  }
  renderEvidenceActiveFilters();
}
/** Renders shared diff presentation options in Evidence. */
export function renderEvidenceOptionsControl() {
  renderToggleDropdown(
    "evidence-options",
    [diffLayoutToggleOption(renderEvidencePreferences)],
    {
      iconName: "sliders",
      buttonClass: "dashboard-icon-select-button",
      buttonTooltip: "Options",
    });
}
/** Renders persisted diff presentation changes while Evidence is active. */
function renderEvidencePreferences() {
  if (state.currentView === "evidence" && activePageModel()) {
    rerenderEvidencePreservingScroll();
  }
}
/** Keeps evidence filter triggers on the toolbar grid while sizing menus to content. */
export const evidenceFilterDropdownConfig = { fitMenuToContent: true };
/** Renders evidence active filters in the active dashboard view. */
export function renderEvidenceActiveFilters() {
  const host = document.getElementById("evidence-active-filters");
  if (!host) return;
  const chips = [];
  if (state.evidenceStatusFilter !== "all") chips.push(eventFilterChip("Status", evidenceOptionLabel(evidenceLedgerStatusOptions(), state.evidenceStatusFilter), () => setEvidenceFilter("status", "all")));
  if (state.evidenceTypeFilter !== "all") chips.push(eventFilterChip("Type", evidenceOptionLabel(evidenceTypeOptions, state.evidenceTypeFilter), () => setEvidenceFilter("type", "all")));
  if (state.evidenceTargetFilter !== "all") chips.push(eventFilterChip("Target", state.evidenceTargetFilter, () => setEvidenceFilter("target", "all")));
  if (state.evidenceSearch) chips.push(eventFilterChip("Search", state.evidenceSearch, () => setEvidenceFilter("search", "")));
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Returns evidence option label for the active Evidence view. */
export function evidenceOptionLabel(options, value) {
  return options.find(([candidate]) => candidate === value)?.[1] ?? eventFilterLabel(value);
}
/** Returns the complete target selector for the Evidence ledger. */
function evidenceLedgerTargetOptions() {
  const catalogTargetIds = (activePageModel() as TransformEvidenceCatalog | null)?.targetIds ?? [];
  const targetIds = uniqueValues([
    ...catalogTargetIds,
    ...evidenceLedgerItems(activePageModel())
      .flatMap(item => evidenceTargetIds(item.raw)),
  ])
    .sort((left, right) => left.localeCompare(right, undefined, { sensitivity: "base" }));
  const options = [["all", "All targets"], ...targetIds.map(targetId => [targetId, targetId])];
  if (state.evidenceTargetFilter !== "all" && !targetIds.includes(state.evidenceTargetFilter)) {
    options.push([state.evidenceTargetFilter, state.evidenceTargetFilter]);
  }
  return options;
}
/** Returns the real status vocabulary for the selected Evidence type. */
function evidenceLedgerStatusOptions() {
  if (state.evidenceTypeFilter === "validation") return evidenceValidationLedgerStatusOptions;
  if (state.evidenceTypeFilter === "issue") return evidenceIssueLocationStatusOptions;
  if (state.evidenceTypeFilter === "pattern") {
    return mergeEvidenceStatusOptions(
      evidenceExpectedPatternLocationStatusOptions,
      evidenceForbiddenPatternLocationStatusOptions);
  }
  return mergeEvidenceStatusOptions(
    evidenceValidationLedgerStatusOptions,
    evidenceIssueLocationStatusOptions,
    evidenceExpectedPatternLocationStatusOptions,
    evidenceForbiddenPatternLocationStatusOptions);
}
/** Defines validation statuses using the consolidated outer terminology. */
const evidenceValidationLedgerStatusOptions = [
  ["all", "All statuses"],
  ["failed", "Failed"],
  ["passed", "Passed"],
  ["pending", "Pending"],
];
/** Merges status option sets without changing their first-seen order. */
function mergeEvidenceStatusOptions(...groups) {
  const seen = new Set();
  return groups.flat().filter(([value]) => {
    if (seen.has(value)) return false;
    seen.add(value);
    return true;
  });
}
/** Resets an outer Evidence status that is invalid for the selected type. */
function normalizeEvidenceStatusFilter() {
  const allowed = new Set(evidenceLedgerStatusOptions().map(([value]) => value));
  if (!allowed.has(state.evidenceStatusFilter)) state.evidenceStatusFilter = "all";
}
/** Renders evidence empty state in the active dashboard view. */
export function renderEvidenceEmptyState(totalCount) {
  if (totalCount > 0) return empty("No evidence matches the current filters.");
  return empty("No evidence collected yet.");
}
/** Provides issue status tone mapping. */
export function evidenceIssueTone(statusValue) {
  const value = norm(statusValue);
  if (["unresolved", "ambiguous"].includes(value)) return "warning";
  if (["resolved"].includes(value)) return "success";
  return evidenceItemTone(statusValue);
}
/** Returns evidence item matches filters for the active Evidence view. */
export function evidenceItemMatchesFilters(item) {
  const query = searchQuery(state.evidenceSearch);
  if (state.evidenceTypeFilter !== "all" && item.type !== state.evidenceTypeFilter) return false;
  if (state.evidenceStatusFilter !== "all"
    && !evidenceItemHasStatus(item, state.evidenceStatusFilter)) return false;
  if (state.evidenceTargetFilter !== "all"
    && !evidenceTargetIds(item.raw).includes(state.evidenceTargetFilter)) return false;
  if (!query) return true;
  return evidenceSearchText(item).includes(query);
}
/** Returns evidence search text for the active Evidence view. */
export function evidenceSearchText(item) {
  const raw = item.raw ?? {};
  return norm([
    item.label,
    item.title,
    item.detail,
    item.targetLabel,
    item.meta,
    item.status,
    raw.targetId,
    ...evidenceTargetIds(raw),
    raw.validationId,
    raw.patternId,
    raw.code,
    raw.message,
    raw.reason,
    raw.certainty,
    ...(Array.isArray(raw.searchFields) ? raw.searchFields : []),
    raw.command,
    raw.filePath,
    raw.changeType,
  ].filter(value => value != null && value !== "").join(" "));
}
/** Reports whether an aggregate ledger entry contains one exact status. */
function evidenceItemHasStatus(item, requestedStatus) {
  const aggregateStatuses = item.type === "issue"
    ? item.raw?.statuses
    : item.raw?.targetStatuses;
  const normalizedStatus = item.type === "validation" && requestedStatus === "pending"
    ? "missing"
    : requestedStatus;
  if (Array.isArray(aggregateStatuses)) {
    return aggregateStatuses.some(statusCount =>
      norm(statusCount?.name) === normalizedStatus && Number(statusCount?.count) > 0);
  }
  return norm(item.raw?.status) === normalizedStatus;
}
/** Renders evidence ledger item in the active dashboard view. */
export function renderEvidenceLedgerItem(item) {
  const expanded = activePageSession().expandedEvidenceItemKeys.has(item.key);
  const tone = toneClass(item.tone);
  const row = el("div", `dashboard-status-row dashboard-status-row-tone-${tone} evidence-ledger-row evidence-ledger-${item.type ?? "item"} ${tone}${expanded ? " expanded selected" : ""}`);
  row.dataset.evidenceItemKey = item.key;
  const summaryRow = el("div", "dashboard-status-row-summary evidence-ledger-summary-row");
  summaryRow.tabIndex = 0;
  summaryRow.setAttribute("role", "button");
  summaryRow.setAttribute("aria-pressed", String(expanded));
  summaryRow.setAttribute("aria-expanded", String(expanded));
  summaryRow.setAttribute("aria-label", `${expanded ? "Collapse" : "Expand"} evidence row ${item.summary ?? item.title ?? ""}`);
  summaryRow.addEventListener("click", event => {
    if (isEvidenceRowInteractiveEvent(event)) return;
    activateEvidenceItem(item);
  });
  summaryRow.addEventListener("keydown", event => {
    if (isEvidenceRowInteractiveEvent(event)) return;
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      activateEvidenceItem(item);
    }
  });
  const kind = el("span", "evidence-ledger-kind", titleLabel(item.label));
  const summary = el("strong", "evidence-ledger-summary", item.summary ?? item.title);
  summaryRow.append(dashboardRowChevron(expanded), iconBadge(item.icon, `evidence-ledger-icon evidence-ledger-icon-${item.icon}`), kind, summary, evidenceLedgerMetric(item));
  row.append(summaryRow);
  if (expanded) {
    row.append(item.type === "validation"
      ? renderEvidenceValidationLedgerDetail(item)
      : item.type === "pattern"
        ? renderEvidencePatternLedgerDetail(item)
        : item.type === "issue"
          ? renderEvidenceIssueLedgerDetail(item)
          : renderEvidenceLedgerInlineDetail(item));
  }
  return row;
}
/** Renders the existing compact inline detail for issue and pattern rows. */
function renderEvidenceLedgerInlineDetail(item) {
  const detail = el("div", "dashboard-status-row-detail evidence-inline-detail dashboard-inline-facts");
  detail.append(evidenceDetailContent(item, { includeJson: false }));
  return detail;
}
/** Provides the top-level evidence ledger counter chip. */
export function evidenceLedgerMetric(item) {
  if (item.type === "validation") {
    const counts = evidenceValidationLedgerCounts(item.raw ?? item);
    return evidenceSummaryStrip([
      evidenceNonzeroSummaryChip(counts.passed, "passed", "passed", counts.passed ? "success" : ""),
      evidenceNonzeroSummaryChip(counts.failed, "failed", "failed", "error"),
      evidenceNonzeroSummaryChip(counts.missing, "pending", "pending", "info"),
    ]);
  }
  if (item.type === "issue") {
    const counts = evidenceIssueLedgerCounts(item.raw ?? item);
    const tone = counts.total > 0 && counts.fixed === counts.total
      ? "success"
      : "error";
    return evidenceSummaryStrip([
      evidenceIssueFixedSummaryChip(counts.fixed, counts.total, tone),
    ]);
  }
  if (item.type === "pattern") {
    const pattern = item.raw ?? item;
    const count = evidencePatternMatchCount(pattern);
    const tone = toneClass(item.tone);
    return evidenceSummaryStrip([
      evidenceLedgerSummaryChip(
        count,
        "match",
        "matches",
        tone === "neutral" ? "" : tone),
    ]);
  }
  return status(item.status, item.tone);
}
/** Returns one neutral-text issue metric with a semantic outline. */
function evidenceIssueFixedSummaryChip(fixed, total, tone) {
  const node = el(
    "span",
    `evidence-pattern-summary-chip evidence-issue-fixed-summary-chip ${tone}`);
  node.setAttribute("aria-label", `${fixed} of ${total} fixed`);
  const value = el("span", "evidence-fixed-count-value");
  value.append(
    el("span", "evidence-pattern-summary-count", String(fixed)),
    el("span", "evidence-issue-fixed-label", "of"),
    el("span", "evidence-pattern-summary-count", String(total)));
  node.append(
    value,
    el("span", "evidence-issue-fixed-label", "fixed"));
  return node;
}
/** Returns one outer ledger metric, including meaningful zero counts. */
function evidenceLedgerSummaryChip(
  count,
  singular,
  plural = `${singular}s`,
  tone = "") {
  const node = el("span", `evidence-pattern-summary-chip${tone ? ` ${tone}` : ""}`);
  node.append(
    el("span", "evidence-pattern-summary-count", String(count)),
    document.createTextNode(Number(count) === 1 ? singular : plural));
  return node;
}
/** Reports whether is evidence row interactive event. */
export function isEvidenceRowInteractiveEvent(event) {
  const target = event.target instanceof Element ? event.target : null;
  return Boolean(target?.closest(".evidence-inline-detail, input, button, a, textarea, select"));
}
/** Selects or toggles an evidence ledger row depending on the current layout. */
export function activateEvidenceItem(item) {
  state.evidenceSelectedItemKey = item.key;
  evidenceScrollAnchorKey = item.key;
  const expanded = activePageSession().expandedEvidenceItemKeys;
  if (expanded.has(item.key)) {
    expanded.delete(item.key);
    disposeEvidenceEntry(item.type, evidenceItemEntryKey(item));
    if (isEvidenceItemFocused(item)) {
      if (item.type === "validation") closeEvidenceValidationLedgerRoute();
      if (item.type === "pattern") closeEvidencePatternLedgerRoute();
      if (item.type === "issue") closeEvidenceIssueLedgerRoute();
    }
  } else {
    if (item.type === "validation") selectEvidenceValidationLedgerRow(item.raw);
    if (item.type === "pattern") selectEvidencePatternLedgerRow(item.raw);
    if (item.type === "issue") selectEvidenceIssueLedgerRow(item.raw);
    expanded.add(item.key);
  }
  rerenderEvidencePreservingScroll(item.key);
}

/** Returns the backend entry identity represented by one ledger item. */
function evidenceItemEntryKey(item): string {
  if (item.type === "pattern") return String(item.raw?.patternId ?? "");
  if (item.type === "validation") return evidenceValidationRouteKey(item.raw);
  return evidenceIssueGroupKey(item.raw);
}

/** Reports whether one ledger item owns the current route focus. */
function isEvidenceItemFocused(item): boolean {
  if (item.type === "pattern") {
    return state.evidenceSelectionKind === "pattern"
      && state.evidencePattern?.patternId === item.raw?.patternId;
  }
  if (item.type === "validation") {
    return state.evidenceSelectionKind === "validation"
      && state.evidenceValidation?.validationId === evidenceValidationRouteKey(item.raw);
  }
  return state.evidenceSelectionKind === "issue"
    && evidenceIssueSelectionKey(state.evidenceIssue) === evidenceIssueGroupKey(item.raw);
}
/** Selects one validation while retaining the Evidence ledger as the active surface. */
function selectEvidenceValidationLedgerRow(row) {
  const targetIds = evidenceTargetIds(row);
  const targetId = row?.targetId && row.targetId !== "all"
    ? row.targetId
    : targetIds.length === 1 ? targetIds[0] : "all";
  const validationId = evidenceValidationRouteKey(row);
  if (!targetId || !validationId) return;
  state.evidenceSelectionKind = "validation";
  state.evidencePattern = null;
  state.evidenceIssue = null;
  state.evidenceValidation = { targetId, validationId };
  history.replaceState(null, "", evidenceRoute({ validation: state.evidenceValidation }));
}
/** Clears a nested validation selection without leaving the Evidence page. */
function closeEvidenceValidationLedgerRoute() {
  state.evidenceSelectionKind = "ledger";
  state.evidenceValidation = null;
  history.replaceState(null, "", evidenceRoute({ validation: null }));
}
/** Selects one pattern while retaining the Evidence ledger as the active surface. */
function selectEvidencePatternLedgerRow(row) {
  const patternId = String(row?.patternId ?? "").trim();
  if (!patternId) return;
  state.evidenceSelectionKind = "pattern";
  state.evidencePattern = { targetId: "all", patternId };
  state.evidenceIssue = null;
  state.evidenceValidation = null;
  history.replaceState(null, "", evidenceRoute({ pattern: state.evidencePattern }));
}
/** Clears a nested pattern selection without leaving the Evidence page. */
function closeEvidencePatternLedgerRoute() {
  state.evidenceSelectionKind = "ledger";
  state.evidencePattern = null;
  history.replaceState(null, "", evidenceRoute({ pattern: null }));
}
/** Selects one issue while retaining the Evidence ledger as the active surface. */
function selectEvidenceIssueLedgerRow(row) {
  const targetIds = evidenceTargetIds(row);
  const targetId = row?.targetId && row.targetId !== "all"
    ? row.targetId
    : targetIds.length === 1 ? targetIds[0] : "all";
  const issueKey = evidenceIssueGroupKey(row);
  if (!targetId || !issueKey) return;
  state.evidenceSelectionKind = "issue";
  state.evidencePattern = null;
  state.evidenceIssue = { targetId, issueKey };
  state.evidenceValidation = null;
  history.replaceState(null, "", evidenceRoute({ issue: state.evidenceIssue }));
  void ensureEvidenceEntryBatch("issue", issueKey);
}
/** Clears a nested issue selection without leaving the Evidence page. */
function closeEvidenceIssueLedgerRoute() {
  state.evidenceSelectionKind = "ledger";
  state.evidenceIssue = null;
  history.replaceState(null, "", evidenceRoute({ issue: null }));
}
/** Returns evidence detail content for the active Evidence view. */
export function evidenceDetailContent(item, options: EvidenceDetailContentOptions = {}) {
  const includeJson = options.includeJson !== false;
  if (item.type === "validation") {
    const row = item.raw;
    const counts = evidenceValidationLedgerCounts(row);
    const facts = eventDetailFacts([
      ["Validation", row.validationId ?? "validation"],
      ["Targets", evidenceTargetCountLabel(row)],
      ["Passed", String(counts.passed)],
      ["Failed", String(counts.failed)],
      ["Pending", String(counts.missing)],
    ]);
    return evidenceDetailContentFrame(item, [
      facts,
      evidenceExplanationSection(row),
      validationDescriptionSection(row),
      validationEvidenceLinks(row),
    ], includeJson);
  }
  if (item.type === "pattern") {
    const pattern = item.raw;
    void ensureEvidencePatternFilePages(pattern.patternId);
    const facts = detailFacts([
      ["Pattern", evidencePatternDisplayId(pattern.patternId ?? pattern.title ?? "pattern")],
      ["Operation", lowerInitialLabel(patternOperationLabel(pattern))],
      ["Targets", evidenceTargetCountLabel(pattern)],
      ["Files", patternEvidenceFileCountLabel(pattern)],
      ["Locations", patternEvidenceLocationCountLabel(pattern)],
    ]);
    return evidenceDetailContentFrame(item, [
      facts,
      patternDescriptionSection(pattern),
      patternEvidenceLinks(pattern),
    ], includeJson);
  }
  if (item.type === "issue") {
    const issue = item.raw;
    const factItems: [string, any][] = [
      ["Issue", issue.code ?? issue.message ?? issue.issueId ?? "issue"],
      ["Review", issueReviewModeLabel(issue.reviewMode)],
      ["Targets", evidenceTargetCountLabel(issue)],
      ["Files", issue.fileCount == null ? null : String(issue.fileCount)],
      ["Locations", issue.issueLocationCount == null ? null : String(issue.issueLocationCount)],
    ];
    const facts = detailFacts(factItems);
    return evidenceDetailContentFrame(item, [
      facts,
    ], includeJson);
  }
  return evidenceDetailContentFrame(item, detailFacts([
    ["Type", titleLabel(item.type ?? "evidence")],
    ["Status", lowerInitialLabel(eventStatusText(item.status ?? "unknown"))],
  ]), includeJson);
}
/** Returns evidence detail content frame for the active Evidence view. */
export function evidenceDetailContentFrame(item, content, includeJson = true) {
  const detail = el("div", "dashboard-status-row-detail-content evidence-detail-content");
  const sections = Array.isArray(content) ? content.filter(Boolean) : [content].filter(Boolean);
  if (!includeJson) {
    detail.append(...sections);
    return detail;
  }
  const payloadJson = safeJsonStringify(item.raw ?? {});
  const json = el("pre", "dashboard-json");
  json.textContent = payloadJson;
  detail.append(...sections, eventJsonDisclosure(item.raw ?? {}, payloadJson, json, "JSON payload", `${item.label} evidence JSON`));
  return detail;
}
/** Returns validation description section for the active Evidence view. */
export function validationDescriptionSection(row) {
  const description = firstPresentEventValue(row?.description, row?.reason);
  return evidenceDescriptionSection("Description", description);
}
/** Returns pattern description section for the active Evidence view. */
export function patternDescriptionSection(pattern) {
  const contractPattern = evidenceContractPattern(pattern?.patternId);
  const description = firstPresentEventValue(pattern?.description, contractPattern?.description, pattern?.reason);
  return evidenceDescriptionSection("Description", description);
}
/** Returns evidence explanation section for the active Evidence view. */
export function evidenceExplanationSection(row) {
  return evidenceDescriptionSection("Review explanation", evidenceExplanationText(row));
}
/** Returns evidence description section for the active Evidence view. */
export function evidenceDescriptionSection(title, text) {
  if (!isPresentEventValue(text)) return null;
  const section = el("section", "dashboard-detail-section dashboard-detail-section-special evidence-description-section");
  section.append(el("h3", "", title), el("p", "", text));
  return section;
}
/** Provides the file count for pattern evidence, preferring loaded target details. */
export function patternEvidenceFileCountLabel(pattern) {
  const rows = patternEvidenceLocationRows(pattern);
  if (rows.length) return String(rows.length);
  return pattern.fileCount == null ? null : String(pattern.fileCount);
}
/** Provides the unique diagnostic file count for an issue evidence group. */
export function issueFileCountLabel(issueRows) {
  return String(uniqueValues(issueRows.map(row => String(row?.filePath ?? "").trim()).filter(Boolean)).length);
}
/** Reports whether issue review mode label. */
export function issueReviewModeLabel(reviewMode) {
  const value = norm(reviewMode);
  if (value === "semantic") return "semantic";
  if (value === "deterministic") return "deterministic";
  return null;
}
/** Reports whether issue evidence location value. */
export function issueEvidenceLocationValue(issue) {
  const evidencePath = String(issue?.evidenceFilePath ?? "").trim();
  if (!evidencePath) return null;
  const targetId = issue?.targetId ?? state.evidenceIssue?.targetId;
  const evidenceDisplayPath = evidenceIssueDisplayPath(evidencePath, targetId);
  const startLine = evidencePatternPositiveNumber(issue?.evidenceStartLine);
  const endLine = evidencePatternPositiveNumber(issue?.evidenceEndLine);
  const evidenceSpan = startLine
    ? endLine && endLine !== startLine
      ? `${startLine}-${endLine}`
      : String(startLine)
    : null;
  const evidenceLocation = evidenceSpan ? `${evidenceDisplayPath}:${evidenceSpan}` : evidenceDisplayPath;
  const diagnosticPath = String(issue?.filePath ?? "").trim();
  const diagnosticStart = evidencePatternPositiveNumber(issue?.startLine ?? issue?.line);
  const diagnosticEnd = evidencePatternPositiveNumber(issue?.endLine);
  const diagnosticDisplayPath = evidenceIssueDisplayPath(diagnosticPath, targetId);
  const diagnosticSpan = diagnosticStart
    ? diagnosticEnd && diagnosticEnd !== diagnosticStart
      ? `${diagnosticStart}-${diagnosticEnd}`
      : String(diagnosticStart)
    : null;
  const diagnosticLocation = diagnosticPath && diagnosticSpan ? `${diagnosticDisplayPath}:${diagnosticSpan}` : diagnosticDisplayPath;
  return evidenceLocation && evidenceLocation !== diagnosticLocation ? evidenceLocation : null;
}
/** Provides the unique evidence location count for an issue evidence group. */
export function issueEvidenceLocationCountLabel(issueRows) {
  const citedLocations = uniqueValues(issueRows.map(issueEvidenceLocationValue).filter(Boolean));
  if (citedLocations.length) return String(citedLocations.length);
  return String(uniqueValues(issueRows.map(issueDiagnosticLocationValue).filter(Boolean)).length);
}
/** Reports whether issue diagnostic location value. */
export function issueDiagnosticLocationValue(issue) {
  const path = String(issue?.filePath ?? "").trim();
  if (!path) return null;
  const displayPath = evidenceIssueDisplayPath(path, issue?.targetId ?? state.evidenceIssue?.targetId);
  const startLine = evidencePatternPositiveNumber(issue?.startLine ?? issue?.line);
  const endLine = evidencePatternPositiveNumber(issue?.endLine);
  const span = startLine
    ? endLine && endLine !== startLine
      ? `${startLine}-${endLine}`
      : String(startLine)
    : null;
  return span ? `${displayPath}:${span}` : displayPath;
}
/** Reports whether issue review explanation text. */
export function issueReviewExplanationText(issueRows, representative) {
  const explainedIssue = issueRows.find(row => evidenceExplanationText(row)) ?? representative;
  const explanation = evidenceExplanationText(explainedIssue);
  return explanation ?? deterministicIssueBasis(issueRows, representative);
}
/** Summarizes the deterministic evidence supporting an issue verdict. */
export function deterministicIssueBasis(issueRows, representative) {
  const reviewMode = norm(representative?.reviewMode ?? issueRows.find(row => row?.reviewMode)?.reviewMode);
  if (reviewMode !== "deterministic") return null;
  const statusValue = norm(representative?.status ?? issueRows.find(row => row?.status)?.status);
  const issueLabel = representative?.code ?? representative?.issueId ?? "issue";
  const fileCount = Number(issueFileCountLabel(issueRows));
  const locationCount = Number(issueEvidenceLocationCountLabel(issueRows));
  const scope = locationCount > 0 && fileCount > 0
    ? `${countLabel(locationCount, "evidence location")} across ${countLabel(fileCount, "file")}`
    : fileCount > 0
      ? countLabel(fileCount, "file")
      : "the captured evidence set";
  if (statusValue === "resolved") {
    return `Deterministic evidence marked ${issueLabel} resolved from captured issue evidence in ${scope}.`;
  }
  if (statusValue === "unresolved") {
    return `Deterministic evidence kept ${issueLabel} unresolved because captured issue evidence did not show a matching resolution in ${scope}.`;
  }
  return `Deterministic evidence classified ${issueLabel} as ${statusValue || "reviewed"} from captured issue evidence in ${scope}.`;
}
/** Returns validation evidence links for the active Evidence view. */
export function validationEvidenceLinks(row) {
  const items = [];
  if ((row?.targetId || evidenceTargetIds(row).length) && evidenceValidationRouteKey(row)) {
    items.push({
      icon: "terminal",
      label: "View validation evidence",
      onClick: () => openEvidenceValidation(row),
    });
  }
  return items.length ? detailLinks(items) : null;
}
/** Returns pattern evidence links for the active Evidence view. */
export function patternEvidenceLinks(row) {
  const items = [];
  if ((row?.targetId || evidenceTargetIds(row).length) && row?.patternId) {
    const forbidden = evidencePatternIsForbidden(row);
    items.push({
      icon: forbidden ? "ban" : "arrows",
      label: forbidden ? "View forbidden pattern evidence" : "View expected pattern evidence",
      onClick: () => openEvidencePattern(row),
    });
  }
  return items.length ? detailLinks(items) : null;
}
/** Returns safe json stringify for the active Evidence view. */
export function safeJsonStringify(value) {
  return JSON.stringify(value, (_key, child) => typeof child === "bigint" ? child.toString() : child, 2);
}
/** Returns evidence changed files for the active Evidence view. */
export function evidenceChangedFiles(snapshot) {
  const details = [...(state.activePage?.details.values() ?? [])]
    .filter((detail): detail is TransformDashboardChangedFileDetail =>
      "operation" in detail && detail.operation === "changes.file");
  const files = [];
  for (const file of [
    ...diffCanonicalFiles(snapshot),
    ...evidenceDetailChangedFiles(snapshot),
    ...details.map(detail => detail.file),
  ]) {
    if (!file?.targetId || !file?.filePath) continue;
    const existingIndex = files.findIndex(existing =>
      evidenceFileMatches(existing, file));
    if (existingIndex < 0) files.push(file);
    else files[existingIndex] = mergeChangedFileDetail(
      files[existingIndex],
      { file });
  }
  return files;
}
/** Returns current changed-file rows loaded with selected Evidence details. */
function evidenceDetailChangedFiles(snapshot) {
  return [...(state.activePage?.details.values() ?? [])]
    .filter((detail): detail is TransformEvidenceEntryBatch =>
      "operation" in detail && detail.operation === "evidence.entry")
    .flatMap(detail => detail.rows.flatMap(row =>
      diffNormalizeCurrentFiles(row.currentFileDiffs ?? [], row.targetId, null, snapshot)));
}

/** Loads one expanded issue/pattern file patch once for the active Evidence page. */
export async function ensureEvidenceChangedFileDetail(row): Promise<void> {
  const resource = state.activePage;
  const targetId = String(row?.file?.targetId ?? row?.targetId ?? "").trim();
  const filePath = evidenceRowFilePath(row);
  if (!resource || !targetId || !filePath) return;
  const slot = evidenceChangedFileDetailSlot(targetId, filePath);
  const session = activePageSession(resource);
  if (resource.details.has(slot) || session.detailLoadingKeys.has(slot)) return;
  session.evidenceEntryLoadErrors.delete(slot);
  session.detailLoadingKeys.add(slot);
  let acceptedDetail = false;
  try {
    await loadEvidenceChangedFile(
      resource as unknown as PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
      targetId,
      filePath);
    acceptedDetail = state.activePage === resource && resource.details.has(slot);
  } catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load Evidence changed-file detail.", error);
      session.evidenceEntryLoadErrors.set(slot, evidenceLoadErrorMessage(error));
      if (state.activePage === resource && activePageModel()) {
        rerenderEvidencePreservingScroll();
      }
    }
  } finally {
    session.detailLoadingKeys.delete(slot);
    if (acceptedDetail && state.activePage === resource && activePageModel()) {
      rerenderEvidencePreservingScroll();
    }
  }
}
/** Returns the canonical changed-file path carried by one Evidence row. */
function evidenceRowFilePath(row): string {
  return String(row?.fileLabel ?? row?.file?.filePath ?? "").trim();
}

/** Returns the cached changed-file state required by one expanded Evidence row. */
function evidenceChangedFileDetailState(row, required: boolean) {
  if (!required) return { loaded: true, error: null };
  const targetId = String(row?.file?.targetId ?? row?.targetId ?? "").trim();
  const filePath = evidenceRowFilePath(row);
  if (!targetId || !filePath) return { loaded: true, error: null };
  const slot = evidenceChangedFileDetailSlot(targetId, filePath);
  return {
    loaded: Boolean(state.activePage?.details.has(slot)),
    error: evidenceStoredLoadError(slot),
  };
}

/** Ensures resources required by one expanded Evidence file row. */
function ensureEvidenceExpandedFileDetails(row, patternId?: string): void {
  if (patternId && !row.detailLoaded) {
    void ensureEvidencePatternTargetDetail(patternId, row.targetId);
  }
  const requiresChangedFile = patternId ? Boolean(row.hasDiff) : Boolean(row.file);
  const changedFile = evidenceChangedFileDetailState(row, requiresChangedFile);
  if (!changedFile.loaded && !changedFile.error) {
    void ensureEvidenceChangedFileDetail(row);
  }
}
/** Returns open evidence pattern for the active Evidence view. */
export function openEvidencePattern(row, updateHistory = true) {
  const targetId = "all";
  const patternId = row?.patternId;
  if (!targetId || !patternId) return;
  const list = document.getElementById("evidence-ledger-list");
  if (list) state.evidenceLedgerScrollTop = list.scrollTop;
  state.evidenceSelectionKind = "pattern";
  state.evidencePattern = { targetId, patternId };
  state.evidenceIssue = null;
  state.evidenceValidation = null;
  state.evidenceSelectedItemKey = `pattern:${targetId}:${patternId}`;
  if (updateHistory) history.replaceState(null, "", evidenceRoute({ pattern: state.evidencePattern }));
  rerenderEvidencePreservingScroll();
  void ensureEvidencePatternFilePages(patternId);
}
/** Returns open evidence issue for the active Evidence view. */
export function openEvidenceIssue(row, updateHistory = true) {
  const targetIds = evidenceTargetIds(row);
  const targetId = row?.targetId && row.targetId !== "all"
    ? row.targetId
    : targetIds.length === 1 ? targetIds[0] : "all";
  const issueKey = evidenceIssueGroupKey(row);
  if (!targetId || !issueKey) return;
  const list = document.getElementById("evidence-ledger-list");
  if (list) state.evidenceLedgerScrollTop = list.scrollTop;
  state.evidenceSelectionKind = "issue";
  state.evidencePattern = null;
  state.evidenceIssue = { targetId, issueKey };
  state.evidenceValidation = null;
  const itemKey = evidenceIssueItem(row).key;
  state.evidenceSelectedItemKey = itemKey;
  activePageSession().expandedEvidenceItemKeys.add(itemKey);
  if (updateHistory) history.replaceState(null, "", evidenceRoute({ issue: state.evidenceIssue }));
  rerenderEvidencePreservingScroll();
  void ensureEvidenceEntryBatch("issue", issueKey);
}
/** Returns open evidence validation for the active Evidence view. */
export function openEvidenceValidation(row, updateHistory = true) {
  const targetIds = evidenceTargetIds(row);
  const targetId = row?.targetId && row.targetId !== "all"
    ? row.targetId
    : targetIds.length === 1 ? targetIds[0] : "all";
  const validationId = evidenceValidationRouteKey(row);
  if (!targetId || !validationId) return;
  const list = document.getElementById("evidence-ledger-list");
  if (list) state.evidenceLedgerScrollTop = list.scrollTop;
  state.evidenceSelectionKind = "validation";
  state.evidencePattern = null;
  state.evidenceIssue = null;
  state.evidenceValidation = { targetId, validationId };
  const itemKey = evidenceValidationItem(row).key;
  state.evidenceSelectedItemKey = itemKey;
  activePageSession().expandedEvidenceItemKeys.add(itemKey);
  if (updateHistory) history.replaceState(null, "", evidenceRoute({ validation: state.evidenceValidation }));
  rerenderEvidencePreservingScroll();
  void ensureEvidenceEntryBatch("validation", validationId);
}

/** Returns every contiguous lightweight pattern file page for the current filters. */
function loadedEvidencePatternFilePages(patternId: string): TransformEvidencePatternFilePage[] {
  const resource = state.activePage;
  if (!resource) return [];
  const prefix = evidencePatternFilePageSlot(patternId, 1).replace(/files:1$/, "files:");
  const pages = [...resource.details.entries()]
    .filter(([slot, detail]) =>
      slot.startsWith(prefix)
      && (detail as TransformEvidencePatternFilePage)?.operation === "evidence.pattern-files")
    .map(([, detail]) => detail as TransformEvidencePatternFilePage);
  const catalogSequence = Number(activePageModel()?.lastEventSequence);
  if (Number.isFinite(catalogSequence)
    && pages.some(page => page.lastEventSequence !== catalogSequence)) {
    clearEvidencePatternFilePages(resource, patternId);
    return [];
  }
  return contiguousIndexedPages(pages);
}

/** Loads every lightweight pattern file page before exposing any file rows. */
async function ensureEvidencePatternFilePages(patternId: string): Promise<void> {
  const resource = state.activePage;
  if (!resource || !patternId) return;
  const existing = loadedEvidencePatternFilePages(patternId);
  if (indexedPageChainComplete(existing)) return;
  const rootSlot = evidencePatternFilePageSlot(patternId, 1);
  const loadingKey = `${rootSlot}:chain`;
  const session = activePageSession(resource);
  if (session.detailLoadingKeys.has(loadingKey)) return;
  session.detailLoadingKeys.add(loadingKey);
  session.evidenceEntryLoadErrors.delete(rootSlot);
  try {
    let pages = existing;
    for (let attempt = 0; attempt < 2 && !indexedPageChainComplete(pages); attempt++) {
      const loaded = await loadContinuationChain(
        pages.length + 1,
        pageIndex => loadEvidencePatternFilePage(
          resource as PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
          patternId,
          pageIndex),
        page => page.pageIndex < page.pageCount ? page.pageIndex + 1 : null,
        pageIndex => String(pageIndex),
        () => state.activePage === resource
          && state.currentView === "evidence"
          && isEvidenceEntryExpanded("pattern", patternId));
      if (state.activePage !== resource || !isEvidenceEntryExpanded("pattern", patternId)) {
        return;
      }
      pages = loadedEvidencePatternFilePages(patternId);
      if (indexedPageChainComplete(pages)) break;
      const loadedSequence = loaded.reduce(
        (maximum, page) => Math.max(maximum, page.lastEventSequence),
        0);
      if (attempt === 0 && loadedSequence > 0) {
        clearEvidencePatternFilePages(resource, patternId);
        await resource.load(loadedSequence);
        pages = [];
      }
    }
    if (!indexedPageChainComplete(pages)) {
      throw new Error("Pattern Evidence changed while its files were being loaded.");
    }
    rerenderEvidencePreservingScroll();
  } catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load pattern Evidence files.", error);
      session.evidenceEntryLoadErrors.set(rootSlot, evidenceLoadErrorMessage(error));
      if (state.activePage === resource && isEvidenceEntryExpanded("pattern", patternId)) {
        rerenderEvidencePreservingScroll();
      }
    }
  } finally {
    session.detailLoadingKeys.delete(loadingKey);
  }
}

/** Loads exact locations for one pattern target when one of its files opens. */
async function ensureEvidencePatternTargetDetail(
  patternId: string,
  targetId: string): Promise<void> {
  const resource = state.activePage;
  if (!resource || !patternId || !targetId) return;
  const slot = evidencePatternTargetDetailSlot(patternId, targetId);
  const session = activePageSession(resource);
  if (resource.details.has(slot) || session.detailLoadingKeys.has(slot)) return;
  session.detailLoadingKeys.add(slot);
  session.evidenceEntryLoadErrors.delete(slot);
  const params = new URLSearchParams({ batch: "1", targetId });
  try {
    await resource.loadDetail(slot, signal =>
      getJson<TransformEvidenceEntryBatch>(
        evidenceEntryApiPath("pattern", patternId, params.toString()),
        signal));
    if (state.activePage === resource && isEvidenceEntryExpanded("pattern", patternId)) {
      rerenderEvidencePreservingScroll();
    }
  } catch (error) {
    if (!PageResource.isCancellation(error)) {
      console.warn("Failed to load pattern Evidence target detail.", error);
      session.evidenceEntryLoadErrors.set(slot, evidenceLoadErrorMessage(error));
      if (state.activePage === resource && isEvidenceEntryExpanded("pattern", patternId)) {
        rerenderEvidencePreservingScroll();
      }
    }
  } finally {
    session.detailLoadingKeys.delete(slot);
  }
}

/** Normalizes one Evidence request failure for inline presentation. */
function evidenceLoadErrorMessage(error: unknown): string {
  return error instanceof Error && error.message.trim()
    ? error.message
    : "Unable to load more Evidence results.";
}

/** Returns every contiguous batch loaded for the current Evidence entry filters. */
function evidenceEntryBatches(
  kind: "issue" | "validation",
  evidenceKey: string | undefined): TransformEvidenceEntryBatch[] {
  if (!evidenceKey) return [];
  const prefix = evidenceEntryBatchSlot(kind, evidenceKey, 1).replace(/batch:1$/, "batch:");
  const batches = [...(state.activePage?.details.entries() ?? [])]
    .filter(([slot, detail]) =>
      slot.startsWith(prefix)
      && (detail as TransformEvidenceEntryBatch)?.operation === "evidence.entry")
    .map(([, detail]) => detail as TransformEvidenceEntryBatch)
    .sort((left, right) => left.batchIndex - right.batchIndex);
  const catalogSequence = Number(activePageModel()?.lastEventSequence);
  if (Number.isFinite(catalogSequence)
    && batches.some(batch => batch.lastEventSequence !== catalogSequence)) {
    clearEvidenceEntryBatches(state.activePage, kind, evidenceKey);
    return [];
  }
  const contiguous = [];
  for (const batch of batches) {
    if (batch.batchIndex !== contiguous.length + 1) break;
    contiguous.push(batch);
  }
  return contiguous;
}

/** Loads one bounded Evidence entry batch and commits it with one rerender. */
async function ensureEvidenceEntryBatch(
  kind: "issue" | "validation",
  evidenceKey: string | undefined,
  batchIndex = 1): Promise<void> {
  const resource = state.activePage;
  if (!resource || !evidenceKey) return;
  const session = activePageSession(resource);
  reconcileEvidenceEntryLoadErrors(resource);
  const previousBatches = evidenceEntryBatches(kind, evidenceKey);
  const query = evidenceEntryBatchQuery(kind, evidenceKey, batchIndex);
  const slot = evidenceEntryBatchSlot(kind, evidenceKey, batchIndex);
  if (resource.details.has(slot) || session.detailLoadingKeys.has(slot)) return;
  session.evidenceEntryLoadErrors.delete(slot);
  session.detailLoadingKeys.add(slot);
  let rerenderAfterLoad = false;
  try {
    const batch = await loadEvidenceEntryBatch(
      resource as unknown as PageResource<TransformEvidenceCatalog, EvidencePageDetail>,
      kind,
      evidenceKey,
      batchIndex,
      query);
    if (batch.batchIndex !== batchIndex
      || previousBatches.some(previous => previous.lastEventSequence !== batch.lastEventSequence)) {
      clearEvidenceEntryBatches(resource, kind, evidenceKey);
      if (state.activePage === resource
        && state.currentView === "evidence"
        && isEvidenceEntryExpanded(kind, evidenceKey)) {
        rerenderEvidencePreservingScroll();
        void ensureEvidenceEntryBatch(kind, evidenceKey, 1);
      }
      return;
    }
    if (state.activePage === resource
      && state.currentView === "evidence"
      && isEvidenceEntryExpanded(kind, evidenceKey)
      && resource.details.has(slot)) {
      rerenderEvidencePreservingScroll();
    }
  } catch (error) {
    if (PageResource.isCancellation(error)) {
      rerenderAfterLoad = state.activePage === resource
        && state.currentView === "evidence"
        && isEvidenceEntryExpanded(kind, evidenceKey);
    } else {
      console.warn(`Failed to load ${kind} Evidence batch.`, error);
      session.evidenceEntryLoadErrors.set(
        slot,
        evidenceLoadErrorMessage(error));
      rerenderAfterLoad = state.activePage === resource
        && state.currentView === "evidence"
        && isEvidenceEntryExpanded(kind, evidenceKey);
    }
  } finally {
    session.detailLoadingKeys.delete(slot);
    if (rerenderAfterLoad) rerenderEvidencePreservingScroll();
  }
}

/** Drops page-local entry failures recorded before the current resource revision. */
function reconcileEvidenceEntryLoadErrors(
  resource: NonNullable<typeof state.activePage>): void {
  const session = activePageSession(resource);
  if (session.evidenceEntryLoadErrorRevision === resource.revision) return;
  session.evidenceEntryLoadErrors.clear();
  session.evidenceEntryLoadErrorRevision = resource.revision;
}

/** Returns one current entry-batch loading failure. */
function evidenceEntryLoadError(
  kind: string,
  evidenceKey: string,
  batchIndex = 1): string | null {
  const resource = state.activePage;
  if (!resource) return null;
  reconcileEvidenceEntryLoadErrors(resource);
  return activePageSession(resource).evidenceEntryLoadErrors.get(
    evidenceEntryBatchSlot(kind, evidenceKey, batchIndex)) ?? null;
}

/** Returns one revision-consistent Evidence failure by exact resource slot. */
function evidenceStoredLoadError(slot: string): string | null {
  const resource = state.activePage;
  if (!resource) return null;
  reconcileEvidenceEntryLoadErrors(resource);
  return activePageSession(resource).evidenceEntryLoadErrors.get(slot) ?? null;
}

/** Renders an actionable entry loading failure without hiding aggregate metadata. */
function renderEvidenceEntryLoadError(message: string): HTMLElement {
  const detail = ["load failed", "failed to fetch", "network request failed"]
      .includes(norm(message))
    ? "Unable to load evidence details."
    : /[.!?]$/u.test(message.trim()) ? message.trim() : `${message.trim()}.`;
  const node = el("div", "dashboard-layered-list evidence-entry-load-error");
  node.setAttribute("role", "alert");
  const row = el(
    "div",
    "dashboard-layered-row dashboard-layered-row-tone-error evidence-entry-load-error-row");
  const summary = el(
    "div",
    "dashboard-layered-row-summary evidence-entry-load-error-summary");
  summary.append(
    iconBadge("metric-alert", "evidence-entry-load-error-icon"),
    el(
      "span",
      "evidence-entry-load-error-message",
      `${detail} Please refresh the page.`));
  row.append(summary);
  node.append(row);
  return node;
}

/** Drops every retained continuation batch for one entry and active filter identity. */
function clearEvidenceEntryBatches(
  resource: NonNullable<typeof state.activePage>,
  kind: string,
  evidenceKey: string): void {
  const prefix = evidenceEntryBatchSlot(kind, evidenceKey, 1).replace(/batch:1$/, "batch:");
  const slots = new Set([
    ...resource.details.keys(),
    ...activePageSession(resource).detailLoadingKeys,
  ]);
  for (const slot of slots) {
    if (slot.startsWith(prefix)) resource.disposeDetail(slot);
  }
}

/** Drops every retained lightweight file page for one pattern and filter identity. */
function clearEvidencePatternFilePages(
  resource: NonNullable<typeof state.activePage>,
  patternId: string): void {
  const prefix = evidencePatternFilePageSlot(patternId, 1).replace(/files:1$/, "files:");
  const slots = new Set([
    ...resource.details.keys(),
    ...activePageSession(resource).detailLoadingKeys,
  ]);
  for (const slot of slots) {
    if (slot.startsWith(prefix)) resource.disposeDetail(slot);
  }
}

/** Releases one collapsed Evidence entry's continuation batches and observers. */
function disposeEvidenceEntry(
  kind: "issue" | "pattern" | "validation",
  evidenceKey: string): void {
  if (!evidenceKey) return;
  const observerKey = `${kind}:${evidenceKey}`;
  evidenceEntryContinuations.disconnect(observerKey);
  const resource = state.activePage;
  if (!resource) return;
  if (kind === "pattern") {
    clearEvidencePatternFilePages(resource, evidenceKey);
    const targetPrefix = `entry:pattern:${evidenceKey}:target:`;
    const targetSlots = new Set([
      ...resource.details.keys(),
      ...activePageSession(resource).detailLoadingKeys,
    ]);
    for (const slot of targetSlots) {
      if (slot.startsWith(targetPrefix)) resource.disposeDetail(slot);
    }
  }
  else {
    clearEvidenceEntryBatches(resource, kind, evidenceKey);
  }
  const prefix = evidenceEntryBatchSlot(kind, evidenceKey, 1).replace(/batch:1$/, "batch:");
  const session = activePageSession(resource);
  for (const key of [...session.evidenceEntryLoadErrors.keys()]) {
    if (key.startsWith(prefix)
      || kind === "pattern" && key.startsWith(`entry:pattern:${evidenceKey}:`)) {
      session.evidenceEntryLoadErrors.delete(key);
    }
  }
}

/** Releases every Evidence continuation owned by one page resource. */
export function disposeEvidenceContinuations(
  resource = state.activePage): void {
  clearEvidenceScrollCushion();
  if (resource) evidenceEntryContinuations.clear(resource);
  else evidenceEntryContinuations.clear();
  if (!resource) return;
  const slots = new Set([
    ...resource.details.keys(),
    ...activePageSession(resource).detailLoadingKeys,
  ]);
  for (const slot of slots) {
    if (slot.startsWith("entry:")) resource.disposeDetail(slot);
  }
  const session = activePageSession(resource);
  session.evidenceEntryLoadErrors.clear();
  session.evidenceEntryLoadErrorRevision = resource.revision;
}

/** Reports whether one Evidence entry remains expanded while its batch loads. */
function isEvidenceEntryExpanded(kind: string, evidenceKey: string): boolean {
  const item = evidenceEntryCatalogItem(kind, evidenceKey);
  return Boolean(item && activePageSession().expandedEvidenceItemKeys.has(item.key));
}
/** Clears the selected Evidence route and its active detail state. */
export function closeEvidenceSelection(updateHistory = true) {
  const returnView = updateHistory ? parseHashRoute().params.get("from") : null;
  state.evidenceSelectionKind = "ledger";
  state.evidencePattern = null;
  state.evidenceIssue = null;
  state.evidenceValidation = null;
  if (isDashboardView(returnView)) {
    window.location.hash = routeHash(returnView);
    return;
  }
  if (updateHistory) history.replaceState(null, "", evidenceRoute());
  rerenderEvidencePreservingScroll();
}
/** Normalizes route issue keys from older code-plus-message URLs to code-only keys. */
export function evidenceIssueSelectionKey(selected) {
  const raw = String(selected?.issueKey ?? "").trim();
  const separatorIndex = raw.indexOf("\u001f");
  return separatorIndex > 0 ? raw.slice(0, separatorIndex) : raw;
}
/** Returns evidence issue group message for the active Evidence view. */
export function evidenceIssueGroupMessage(rows, representative) {
  return evidenceIssueExampleMessage(rows)
    ?? representative?.message
    ?? representative?.reason
    ?? "No issue message captured.";
}
/** Provides distinct captured issue messages in stable order. */
export function evidenceIssueUniqueMessages(rows) {
  return [...new Set(stableIssueExampleRows(rows)
    .map(row => String(row?.message ?? row?.reason ?? "").trim())
    .filter(Boolean))];
}
/** Provides issue summary data for a selected issue group. */
export function evidenceIssueSummaryData(rows, selected, snapshot, scopedFiles = []) {
  const counts = evidenceIssueStatusCounts(rows);
  const evidenceRows = evidenceIssueFileRows(rows, snapshot, scopedFiles);
  const issueRows = evidenceRows.flatMap(row => [...row.locationDetails.values()].map(location => location.raw));
  return {
    status: counts.unresolved
      ? "unresolved"
      : counts.ambiguous
        ? "ambiguous"
        : counts.unverified
          ? "unverified"
          : "resolved",
    statusTone: counts.unresolved || counts.ambiguous || counts.unverified
      ? "warning"
      : "success",
    counts,
    evidenceRows,
    locationCount: rows.length,
    fileCount: evidenceRows.length,
    targetCount: evidenceTargetRowCount(evidenceRows),
    messageCount: evidenceIssueUniqueMessages(issueRows).length,
    issueKey: evidenceIssueSelectionKey(selected),
  };
}
/** Provides selected issue summary counts. */
export function evidenceIssueStatusCounts(rows) {
  return rows.reduce((counts, row) => {
    const statusValue = norm(row?.status);
    if (statusValue === "resolved") counts.resolved++;
    else if (statusValue === "ambiguous") counts.ambiguous++;
    else if (statusValue === "unverified") counts.unverified++;
    else counts.unresolved++;
    counts.total++;
    return counts;
  }, { resolved: 0, unresolved: 0, unverified: 0, ambiguous: 0, total: 0 });
}
/** Builds grouped issue evidence file rows. */
export function evidenceIssueFileRows(issueRows, snapshot, scopedFiles = []) {
  const groups = new Map();
  const changedFiles = evidenceChangedFiles(snapshot);
  for (const issue of issueRows) {
    const targetId = issue.targetId ?? state.evidenceIssue?.targetId;
    const evidenceFilePath = issueConcreteEvidenceFilePath(issue);
    const fileLabel = evidenceIssueDisplayPath(evidenceFilePath, targetId);
    const groupKey = [targetId, fileLabel].join("\u001f");
    let row = groups.get(groupKey);
    if (!row) {
      const scopedFile = evidenceIssueFindChangedFile(issue, scopedFiles);
      const changedFile = evidenceIssueFindChangedFile(issue, changedFiles);
      row = {
        fileLabel,
        targetId,
        file: scopedFile && changedFile
          ? mergeChangedFileDetail(scopedFile, { file: changedFile })
          : scopedFile ?? changedFile,
        eventSequence: evidenceLatestSourceEventSequence(issue),
        statuses: new Set(),
        locations: new Set(),
        locationDetails: new Map(),
        lines: [],
      };
      groups.set(groupKey, row);
    }
    const locationKey = evidenceIssueLocationKey(issue);
    const startLine = issueInlineDiffStartLine(issue);
    const endLine = issueInlineDiffEndLine(issue);
    const rawStatus = norm(issue.status);
    const statusValue = ["resolved", "unverified", "ambiguous"].includes(rawStatus)
      ? rawStatus
      : "unresolved";
    row.statuses.add(statusValue);
    row.locations.add(locationKey);
    if (startLine) row.lines.push(startLine);
    row.eventSequence = Math.max(row.eventSequence ?? 0, evidenceLatestSourceEventSequence(issue) ?? 0) || null;
    row.locationDetails.set(locationKey, {
      key: locationKey,
      startLineNumber: startLine,
      endLineNumber: endLine,
      message: issue.message ?? issue.reason ?? issue.code ?? "Issue evidence",
      snippet: issue.message ?? issue.reason ?? issue.code ?? "Issue evidence",
      useExactIssueRange: true,
      status: statusValue,
      raw: issue,
    });
  }
  for (const row of groups.values()) {
    const rowIssues = [...row.locationDetails.values()].map(location => location.raw);
    row.reviewExplanationText = issueReviewExplanationText(rowIssues, rowIssues[0]);
  }
  return [...groups.values()].sort(evidencePatternCompareLocationRows);
}
/** Returns evidence issue display path for the active Evidence view. */
export function evidenceIssueDisplayPath(filePath, targetId) {
  return evidenceFileDisplayPath({
    targetId,
    filePath: filePath ?? "issue",
    targetWorkspaceDirectory: diffSnapshotTargetWorkspaceDirectory(activePageModel(), targetId),
  });
}
/** Finds the changed diff file for an issue row. */
export function evidenceIssueFindChangedFile(issue, changedFiles) {
  const targetId = issue?.targetId ?? state.evidenceIssue?.targetId;
  const candidates = [issueConcreteEvidenceFilePath(issue), issue?.filePath]
    .filter(Boolean)
    .map(filePath => ({ targetId, filePath }));
  return changedFiles.find(file => candidates.some(candidate => evidenceFileMatches(file, candidate))) ?? null;
}
/** Builds the Changes route for a grouped issue file row. */
export function evidenceIssueDiffHref(row) {
  return row.file
    ? diffRoute({ file: row.file, target: row.file.targetId ?? row.targetId ?? state.evidenceIssue?.targetId })
    : null;
}
/** Provides the issue location evidence view. */
export function evidenceIssueLocationView(row, viewId) {
  const view = el("div", "dashboard-leaf-list");
  view.id = viewId;
  view.setAttribute("role", "region");
  view.setAttribute("aria-label", `Issue locations in ${row.fileLabel}`);
  const locations = [...(row.locationDetails?.values?.() ?? [])].sort((left, right) =>
    (evidencePatternLocationStartLine(left) || 0) - (evidencePatternLocationStartLine(right) || 0));
  for (let index = 0; index < locations.length; index++) {
    view.append(evidenceIssueLocationEntry(row, locations[index], index + 1));
  }
  return view;
}
/** Provides one cohesive issue location with its source, diff, and code shapes. */
export function evidenceIssueLocationEntry(row, location, locationNumber) {
  const codeEvidence = location.status === "resolved"
    ? renderEvidenceLocationsCodeEvidence(row, [location])
    : renderEvidenceIssueProblemPreview(location);
  return evidenceLocationLeaf(
    `Issue location #${locationNumber}`,
    location.status,
    evidenceIssueTone(location.status),
    codeEvidence,
    evidenceIssueLocationShapes(row, location));
}
/** Renders one flat Evidence leaf with a compact status strip. */
function evidenceLocationLeaf(
  message,
  statusValue,
  tone,
  codeEvidence,
  shapes) {
  const entry = el("section", "dashboard-leaf-strip evidence-location-leaf");
  const header = el(
    "div",
    "dashboard-layered-row-summary dashboard-leaf-strip-row evidence-location-leaf-header");
  const description = el("span", "dashboard-leaf-strip-title", message);
  const statusBadge = el(
    "span",
    `dashboard-compact-tag dashboard-leaf-badge ${toneClass(tone)}`,
    String(statusValue ?? "unknown").trim().toLowerCase());
  header.append(description, statusBadge);
  entry.append(header);
  if (codeEvidence || shapes) {
    const detail = el("div", "dashboard-leaf-detail");
    if (codeEvidence) {
      codeEvidence.classList.add("dashboard-leaf-diff");
      detail.append(codeEvidence);
    }
    if (shapes) detail.append(shapes);
    entry.append(detail);
  }
  return entry;
}
/** Renders the issue diagnostic once above its numbered location viewers. */
export function evidenceIssueLedgerDescription(message) {
  const description = el(
    "p",
    "dashboard-layered-description evidence-issue-ledger-description");
  description.append(
    el("span", "evidence-location-diff-marker", "↳"),
    el("span", "evidence-issue-ledger-description-text", message));
  return description;
}
/** Provides the issue subject followed by correlated before/after edit shapes. */
export function evidenceIssueLocationShapes(row, location) {
  const pairs = norm(location?.status) === "ambiguous"
    ? []
    : diffShapePresentation(
      row?.file,
      evidenceLocationRelevantEditRegions(row, location));
  const issueShape = codeShapeDetails(
    { shapes: location?.raw?.shapes },
    {
      tone: "issue",
      accessibleLabel: "Issue code shapes",
    });
  if (!issueShape && !pairs.length) return null;
  const list = el("div", "code-shape-card-list");
  if (issueShape) {
    const issueGroup = el(
      "div",
      "panel-subsection-list code-shape-card-region diff-shape-region evidence-code-shape-region evidence-issue-shape-region");
    issueGroup.setAttribute("aria-label", "Issue shape");
    issueGroup.append(issueShape);
    list.append(issueGroup);
  }
  appendEvidenceDiffShapePairs(list, pairs);
  if (!list.childElementCount) return null;
  return dashboardDisclosure(
    "Code shapes",
    list,
    "evidence-code-shape-disclosure evidence-location-code-shapes",
    "evidence-code-shape-body");
}
/** Appends comparable before/after cards for correlated diff shape pairs. */
function appendEvidenceDiffShapePairs(list, pairs) {
  for (const pair of pairs) {
    const cards = [];
    const before = codeShapeDetails(
      { shapes: pair.before },
      {
        tone: "before",
        accessibleLabel: "Before code shapes",
      });
    if (before) cards.push(before);
    const after = codeShapeDetails(
      { shapes: pair.after },
      {
        tone: "after",
        accessibleLabel: "After code shapes",
      });
    if (after) cards.push(after);
    if (!cards.length) continue;
    const group = el(
      "div",
      "panel-subsection-list code-shape-card-region diff-shape-region evidence-code-shape-region evidence-diff-shape-region");
    group.setAttribute("aria-label", "Correlated diff shape pair");
    group.append(...cards);
    list.append(group);
  }
}
/** Renders all distinct real-source shape candidates accepted for one pattern. */
function evidencePatternCandidateShapeSection(pattern) {
  const candidates = Array.isArray(pattern?.shapeCandidates)
    ? pattern.shapeCandidates
    : [];
  if (!candidates.length) return null;
  const list = el("div", "code-shape-card-list");
  for (const pair of evidencePatternShapeCandidatePairs(candidates)) {
    const cards = [];
    for (const candidate of pair) {
      const formRole = norm(candidate?.formRole);
      const tone = formRole === "source"
        ? "before"
        : formRole === "target"
          ? "after"
          : formRole === "forbidden"
            ? "forbidden"
            : undefined;
      const card = codeShapeDetails(
        { shapes: candidate?.shapes },
        {
          tone,
          accessibleLabel: `${titleLabel(candidate?.formName ?? candidate?.formRole)} candidate code shapes`,
        });
      if (card) cards.push(card);
    }
    if (!cards.length) continue;
    const group = el(
      "div",
      "panel-subsection-list code-shape-card-region diff-shape-region evidence-code-shape-region evidence-diff-shape-region");
    group.setAttribute("aria-label", cards.length > 1
      ? "Pattern candidate shape pair"
      : "Pattern candidate code shapes");
    group.append(...cards);
    list.append(group);
  }
  if (!list.childElementCount) return null;
  return dashboardDisclosure(
    "Code shapes",
    list,
    "evidence-code-shape-disclosure evidence-pattern-candidate-shapes",
    "evidence-code-shape-body");
}
/** Provides a route-safe validation id for a row. */
export function evidenceValidationRouteKey(row) {
  return String(row?.validationId ?? row?.validationGroupKey ?? row?.command ?? "validation").trim();
}
/** Provides validation command rows in deterministic display order. */
export function validationCommandRows(rows, representative) {
  const sourceRows = rows.length ? rows : [representative].filter(Boolean);
  return [...sourceRows].sort((left, right) =>
    validationStatusRank(evidenceValidationStatus(left)) - validationStatusRank(evidenceValidationStatus(right))
    || compareEvidencePatternLocationText(left?.targetId, right?.targetId)
    || compareEvidencePatternLocationText(left?.validationId ?? left?.command, right?.validationId ?? right?.command));
}
/** Provides validation status priority. */
export function validationStatusRank(statusValue) {
  const value = norm(statusValue);
  if (value === "failed") return 0;
  if (value === "passed") return 1;
  if (value === "missing") return 2;
  return 3;
}
/** Renders pattern definition metadata and locations inside its ledger row. */
function renderEvidencePatternLedgerDetail(item) {
  const snapshot = activePageModel();
  const row = item.raw;
  const pages = loadedEvidencePatternFilePages(row.patternId);
  const firstPage = pages[0];
  const descriptor = firstPage?.summary ?? row;
  const detail = el(
    "div",
    "dashboard-status-row-detail evidence-inline-detail evidence-pattern-ledger-detail");
  const body = el(
    "div",
    "dashboard-layered-body dashboard-layered-stack evidence-pattern-ledger-body");
  if (!indexedPageChainComplete(pages)) {
    const error = evidenceStoredLoadError(
      evidencePatternFilePageSlot(row.patternId, 1));
    if (error) {
      body.append(renderEvidenceEntryLoadError(error));
      detail.append(body);
    }
    else {
      detail.append(renderEvidenceEntryPending());
      void ensureEvidencePatternFilePages(row.patternId);
    }
    return detail;
  }
  const targetDetails = [...(state.activePage?.details.values() ?? [])]
    .map(detail => detail as TransformEvidenceEntryBatch)
    .filter(detail =>
      detail?.operation === "evidence.entry"
      && detail.kind === "pattern"
      && detail.key === row.patternId)
    .flatMap(detail => detail.rows)
    .map(entry => ({
      ...entry,
      targetId: entry.targetId,
      patternEvidenceLocations: entry.locations,
    }));
  const fileSummaries = pages.flatMap(page => page.items);
  const description = firstPresentEventValue(descriptor?.description, row?.reason);
  if (description) {
    body.append(el("p", "dashboard-layered-description", description));
  }
  if (descriptor?.find || descriptor?.ensure || descriptor?.forbid) {
    const viewer = renderPatternPreview(descriptor);
    const shapes = evidencePatternCandidateShapeSection(descriptor);
    if (shapes) viewer.append(shapes);
    const globs = patternGlobsSection(descriptor);
    if (globs) viewer.append(globs);
    body.append(viewer);
  }
  const summary = evidencePatternSummaryData(
    row,
    snapshot,
    targetDetails,
    fileSummaries);
  body.append(renderEvidencePatternLedgerTable(summary.evidenceRows, descriptor));
  detail.append(body);
  return detail;
}

/** Renders one seamless automatic continuation for a nested Evidence entry. */
function renderEvidenceEntryContinuation(
  batches: TransformEvidenceEntryBatch[],
  kind: "issue" | "validation",
  evidenceKey: string): HTMLElement | null {
  const lastBatch = batches.at(-1);
  const observerKey = `${kind}:${evidenceKey}`;
  evidenceEntryContinuations.disconnect(observerKey);
  if (!lastBatch || lastBatch.batchIndex >= lastBatch.batchCount) return null;
  const nextBatch = lastBatch.batchIndex + 1;
  const slot = evidenceEntryBatchSlot(kind, evidenceKey, nextBatch);
  if (state.activePage) reconcileEvidenceEntryLoadErrors(state.activePage);
  const error = activePageSession().evidenceEntryLoadErrors.get(slot);
  if (error) return null;
  const resource = state.activePage;
  const queryIdentity = evidenceEntryBatchSlot(kind, evidenceKey, 1);
  if (!resource) return null;
  return evidenceEntryContinuations.render({
    key: observerKey,
    owner: resource,
    className: "evidence-entry-continuation",
    valid: () => state.activePage === resource
      && evidenceEntryBatchSlot(kind, evidenceKey, 1) === queryIdentity
      && isEvidenceEntryExpanded(kind, evidenceKey),
    load: () => {
      void ensureEvidenceEntryBatch(kind, evidenceKey, nextBatch);
    },
  });
}
/** Renders exact pattern instance rows without a nested toolbar or subpage. */
function renderEvidencePatternLedgerTable(rows, descriptor) {
  const evidenceKey = String(descriptor?.patternId ?? "");
  const filteredRows = rows.filter(row =>
    evidencePatternLedgerRowMatchesFilters(row, descriptor));
  pruneExpandedEvidenceDetailRows(filteredRows, "pattern", evidenceKey);
  const wrap = el(
    "div",
    "dashboard-layered-card-stack evidence-pattern-ledger-locations");
  wrap.setAttribute("role", "list");
  wrap.setAttribute("aria-label", "Evidence locations");
  if (!filteredRows.length) {
    wrap.append(empty(rows.length
      ? "No pattern locations match the current filters."
      : "No evidence locations were recorded for this pattern."));
    return wrap;
  }
  for (const row of filteredRows) {
    wrap.append(renderEvidencePatternLedgerRow(
      row,
      evidenceKey));
  }
  return wrap;
}
/** Renders one file-backed exact pattern instance with the shared layered row contract. */
function renderEvidencePatternLedgerRow(row, evidenceKey) {
  const key = evidenceDetailRowKey(row, "pattern", evidenceKey);
  const expanded = activePageSession().expandedEvidenceDetailKeys.has(key);
  const statusValue = state.evidenceStatusFilter === "all"
    ? evidencePatternRowStatus(row)
    : state.evidenceStatusFilter;
  const tone = statusValue === "unresolved" && row.isForbidden
    ? "error"
    : patternInstanceStatusTone(statusValue);
  const rowNode = el(
    "div",
    evidenceNestedRowClasses(
      `dashboard-layered-row-tone-${tone} evidence-pattern-ledger-row`,
      expanded));
  rowNode.setAttribute("role", "listitem");
  const viewId = locationEvidenceViewId(key);
  const summary = el(
    "div",
    "dashboard-layered-row-summary dashboard-layered-file-summary dashboard-layered-file-summary-no-status evidence-pattern-ledger-row-summary");
  summary.tabIndex = 0;
  summary.setAttribute("role", "button");
  summary.setAttribute("aria-expanded", String(expanded));
  summary.setAttribute("aria-controls", viewId);
  summary.setAttribute(
    "aria-label",
    `${expanded ? "Collapse" : "Expand"} file evidence details for ${row.fileLabel}`);
  summary.addEventListener("click", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    toggleEvidenceDetailRow(key);
  });
  summary.addEventListener("keydown", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      toggleEvidenceDetailRow(key);
    }
  });
  const visibleGroups = evidenceVisiblePatternInstanceLocationGroups(row);
  const matchCount = row.detailLoaded
    ? visibleGroups.length
    : state.evidenceStatusFilter === "all"
      ? Number(row.matchCount ?? 0)
      : Number((row.instanceStatuses ?? []).find(status =>
        norm(status?.name) === state.evidenceStatusFilter)?.count ?? 0);
  const countBadge = el(
    "span",
    `dashboard-change-summary-badge dashboard-layered-file-count evidence-pattern-ledger-match-count ${tone}`);
  countBadge.setAttribute(
    "aria-label",
    countLabel(matchCount, "match", "matches"));
  countBadge.append(
    el("strong", "dashboard-change-summary-count", String(matchCount)),
    el(
      "span",
      "dashboard-change-summary-label",
      matchCount === 1 ? "match" : "matches"));
  summary.append(
    dashboardRowChevron(expanded),
    iconBadge(
      "file-diff",
      "dashboard-layered-file-icon evidence-pattern-ledger-file-icon"),
    el(
      "code",
      "dashboard-layered-file-title evidence-pattern-ledger-file-title",
      row.fileLabel),
    countBadge);
  summary.append(evidenceFileLedgerActions(
    row,
    evidencePatternDiffHref(row),
    false));
  rowNode.append(summary);
  if (expanded) {
    const detail = el(
      "div",
      "dashboard-layered-row-detail dashboard-layered-file-detail evidence-pattern-ledger-location-detail");
    const targetError = evidenceStoredLoadError(
      evidencePatternTargetDetailSlot(evidenceKey, row.targetId));
    const changedFile = evidenceChangedFileDetailState(row, Boolean(row.hasDiff));
    if (targetError || changedFile.error) {
      detail.append(renderEvidenceEntryLoadError(targetError ?? changedFile.error));
    }
    else if (!row.detailLoaded || !changedFile.loaded) {
      detail.append(renderEvidenceEntryPending());
      ensureEvidenceExpandedFileDetails(row, evidenceKey);
    }
    else {
      detail.append(evidencePatternLocationView(row, viewId));
    }
    rowNode.append(detail);
  }
  return rowNode;
}
/** Renders compact file-backed evidence actions. */
function evidenceFileLedgerActions(row, diffHref, includeEvent = true) {
  const actions = el(
    "span",
    "dashboard-layered-actions evidence-pattern-ledger-actions");
  actions.setAttribute("role", "group");
  actions.setAttribute("aria-label", `Actions for ${row.fileLabel}`);
  const diffAction = evidencePatternDiffAction(
    row,
    diffHref,
    "dashboard-layered-action evidence-diff-action");
  actions.append(diffAction);
  if (includeEvent) {
    actions.append(evidenceEventIconAction(
      row,
      "dashboard-layered-action evidence-file-ledger-event-action"));
  }
  return actions;
}
/** Applies the outer Evidence search, status, and target filters to pattern rows. */
function evidencePatternLedgerRowMatchesFilters(row, descriptor) {
  if (state.evidenceTargetFilter !== "all"
    && String(row?.targetId ?? "") !== state.evidenceTargetFilter) return false;
  if (state.evidenceStatusFilter !== "all"
    && !evidencePatternRowStatuses(row).has(
      normalizePatternInstanceStatus(state.evidenceStatusFilter))) return false;
  const query = searchQuery(state.evidenceSearch);
  if (!query) return true;
  const parentText = norm([
    descriptor?.patternId,
    descriptor?.title,
    descriptor?.description,
    descriptor?.operation,
  ].filter(Boolean).join(" "));
  if (parentText.includes(query)) return true;
  return norm([
    row?.targetId,
    row?.fileLabel,
    row?.file?.filePath,
    evidencePatternRowStatus(row),
    ...(row?.locations?.values?.() ?? []),
  ].filter(value => value != null && value !== "").join(" ")).includes(query);
}
/** Renders issue metadata and exact locations inside its ledger row. */
function renderEvidenceIssueLedgerDetail(item) {
  const snapshot = activePageModel();
  const issue = item.raw;
  const issueKey = evidenceIssueGroupKey(issue);
  const selected = evidenceIssueSelectionKey(state.evidenceIssue) === issueKey
    ? state.evidenceIssue
    : { targetId: issue.targetId ?? "all", issueKey };
  const batches = evidenceEntryBatches("issue", selected.issueKey);
  const batch = batches[0];
  const detail = el(
    "div",
    "dashboard-status-row-detail evidence-inline-detail evidence-issue-ledger-detail");
  const body = el(
    "div",
    "dashboard-layered-body dashboard-layered-stack evidence-issue-ledger-body");
  if (!batch) {
    const error = evidenceEntryLoadError("issue", selected.issueKey);
    if (error) {
      body.append(renderEvidenceEntryLoadError(error));
      detail.append(body);
    }
    else {
      detail.append(renderEvidenceEntryPending());
      void ensureEvidenceEntryBatch("issue", selected.issueKey);
    }
    return detail;
  }
  const rows = batches.flatMap(loadedBatch => loadedBatch.rows).flatMap(entry => entry.issues ?? []);
  const scopedFiles = batches.flatMap(loadedBatch => loadedBatch.rows.flatMap(entry =>
    diffNormalizeCurrentFiles(
      entry.currentFileDiffs ?? [],
      entry.targetId,
      null,
      snapshot)));
  const representative = batch.summary ?? rows[0] ?? issue;
  const summary = evidenceIssueSummaryData(rows, selected, snapshot, scopedFiles);
  const exactRows = summary.evidenceRows.flatMap(row =>
    [...row.locationDetails.values()].map(location => location.raw));
  const message = evidenceIssueGroupMessage(exactRows, representative);
  if (message) body.append(evidenceIssueLedgerDescription(message));
  const filteredRows = summary.evidenceRows.filter(row =>
    evidenceIssueLedgerRowMatchesFilters(row, representative));
  pruneExpandedEvidenceDetailRows(filteredRows, "issue", selected.issueKey);
  const wrap = el(
    "div",
    "dashboard-layered-card-stack evidence-issue-ledger-locations");
  wrap.setAttribute("role", "list");
  wrap.setAttribute("aria-label", "Issue evidence locations");
  if (!filteredRows.length) {
    wrap.append(empty(summary.evidenceRows.length
      ? "No issue locations match the current filters."
      : "No file-level issue evidence rows were recorded for this issue."));
  } else {
    for (const row of filteredRows) {
      wrap.append(renderEvidenceIssueLedgerRow(row, selected.issueKey));
    }
  }
  body.append(wrap);
  const continuation = renderEvidenceEntryContinuation(batches, "issue", selected.issueKey);
  if (continuation) body.append(continuation);
  detail.append(body);
  return detail;
}
/** Renders one file-backed issue result with the shared layered row contract. */
function renderEvidenceIssueLedgerRow(row, evidenceKey) {
  const key = evidenceDetailRowKey(row, "issue", evidenceKey);
  const expanded = activePageSession().expandedEvidenceDetailKeys.has(key);
  const counts = evidenceIssueRowFixedCounts(row);
  const tone = counts.fixed === counts.total && counts.total
    ? "success"
    : "warning";
  const rowNode = el(
    "div",
    evidenceNestedRowClasses(
      `dashboard-layered-row-tone-${tone} evidence-issue-ledger-row`,
      expanded));
  rowNode.setAttribute("role", "listitem");
  const viewId = locationEvidenceViewId(key);
  const summary = el(
    "div",
    "dashboard-layered-row-summary dashboard-layered-file-summary dashboard-layered-file-summary-no-count evidence-issue-ledger-row-summary");
  summary.tabIndex = 0;
  summary.setAttribute("role", "button");
  summary.setAttribute("aria-expanded", String(expanded));
  summary.setAttribute("aria-controls", viewId);
  summary.setAttribute(
    "aria-label",
    `${expanded ? "Collapse" : "Expand"} issue evidence details for ${row.fileLabel}`);
  summary.addEventListener("click", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    toggleEvidenceDetailRow(key);
  });
  summary.addEventListener("keydown", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      toggleEvidenceDetailRow(key);
    }
  });
  const statusLabel = `${counts.fixed} of ${counts.total} fixed`;
  const statusBadge = el(
    "span",
    `dashboard-change-summary-badge dashboard-layered-file-status ${tone}`);
  statusBadge.setAttribute("aria-label", statusLabel);
  const statusValue = el("span", "evidence-fixed-count-value");
  statusValue.append(
    el("strong", "dashboard-change-summary-count", String(counts.fixed)),
    el("span", "dashboard-change-summary-label", "of"),
    el("strong", "dashboard-change-summary-count", String(counts.total)));
  statusBadge.append(
    statusValue,
    el("span", "dashboard-change-summary-label", "fixed"));
  summary.append(
    dashboardRowChevron(expanded),
    iconBadge(
      "file-diff",
      "dashboard-layered-file-icon evidence-issue-ledger-file-icon"),
    el(
      "code",
      "dashboard-layered-file-title evidence-issue-ledger-file-title",
      row.fileLabel),
    statusBadge,
    evidenceFileLedgerActions(row, evidenceIssueDiffHref(row)));
  rowNode.append(summary);
  if (expanded) {
    const detail = el(
      "div",
      "dashboard-layered-row-detail dashboard-layered-file-detail evidence-issue-ledger-location-detail");
    const changedFile = evidenceChangedFileDetailState(row, Boolean(row.file));
    if (changedFile.error) {
      detail.append(renderEvidenceEntryLoadError(changedFile.error));
    }
    else if (!changedFile.loaded) {
      detail.append(renderEvidenceEntryPending());
      ensureEvidenceExpandedFileDetails(row);
    }
    else {
      detail.append(evidenceIssueLocationView(row, viewId));
    }
    rowNode.append(detail);
  }
  return rowNode;
}
/** Applies the outer Evidence search, status, and target filters to issue files. */
function evidenceIssueLedgerRowMatchesFilters(row, representative) {
  if (state.evidenceTargetFilter !== "all"
    && String(row?.targetId ?? "") !== state.evidenceTargetFilter) return false;
  if (state.evidenceStatusFilter !== "all"
    && !row?.statuses?.has?.(state.evidenceStatusFilter)) return false;
  const query = searchQuery(state.evidenceSearch);
  if (!query) return true;
  const parentText = norm([
    evidenceIssueGroupLabel(representative),
    representative?.message,
    representative?.reason,
    representative?.reviewMode,
  ].filter(Boolean).join(" "));
  if (parentText.includes(query)) return true;
  return norm([
    row?.targetId,
    row?.fileLabel,
    ...[...(row?.locationDetails?.values?.() ?? [])].flatMap(location => [
      location?.message,
      location?.status,
      location?.startLineNumber,
      location?.endLineNumber,
    ]),
  ].filter(value => value != null && value !== "").join(" ")).includes(query);
}
/** Renders nested validation evidence inside its ledger row. */
function renderEvidenceValidationLedgerDetail(item) {
  const validationId = evidenceValidationRouteKey(item.raw);
  const batches = evidenceEntryBatches("validation", validationId);
  const batch = batches[0];
  const detail = el(
    "div",
    "dashboard-status-row-detail evidence-inline-detail evidence-validation-ledger-detail");
  const body = el(
    "div",
    "dashboard-layered-body evidence-validation-ledger-body");
  if (!batch) {
    const error = evidenceEntryLoadError("validation", validationId);
    if (error) {
      body.append(renderEvidenceEntryLoadError(error));
      detail.append(body);
    }
    else {
      detail.append(renderEvidenceEntryPending());
      void ensureEvidenceEntryBatch("validation", validationId);
    }
    return detail;
  }
  const rows = validationCommandRows(
    batches.flatMap(loadedBatch => loadedBatch.rows).map(entry => entry.validation).filter(Boolean),
    batch.summary ?? item.raw);
  const representative = batch.summary ?? rows[0] ?? item.raw;
  const filteredRows = rows.filter(row =>
    evidenceValidationCommandMatchesLedgerFilters(row, item.raw));
  pruneExpandedEvidenceDetailRows(filteredRows, "validation", validationId);
  const description = firstPresentEventValue(representative?.description, representative?.reason);
  if (description) {
    body.append(el(
      "p",
      "dashboard-layered-description",
      description));
  }
  const list = el(
    "div",
    "dashboard-layered-card-stack evidence-validation-command-list");
  for (const row of filteredRows) list.append(renderEvidenceValidationCommandRow(row, validationId));
  if (!list.childElementCount) {
    list.append(empty(rows.length
      ? "No validation commands match the current filters."
      : "No validation command evidence rows were recorded for this validation."));
  }
  body.append(list);
  const continuation = renderEvidenceEntryContinuation(batches, "validation", validationId);
  if (continuation) body.append(continuation);
  detail.append(body);
  return detail;
}
/** Applies the outer Evidence search, status, and target filters to command rows. */
function evidenceValidationCommandMatchesLedgerFilters(row, validation) {
  if (state.evidenceTargetFilter !== "all"
    && String(row?.targetId ?? "") !== state.evidenceTargetFilter) return false;
  if (state.evidenceStatusFilter !== "all"
    && evidenceValidationLedgerStatus(row) !== state.evidenceStatusFilter) return false;
  const query = searchQuery(state.evidenceSearch);
  if (!query) return true;
  const parentText = norm([
    validation?.validationId,
    validation?.description,
    validation?.command,
  ].filter(Boolean).join(" "));
  if (parentText.includes(query)) return true;
  return norm([
    row?.targetId,
    row?.status,
    row?.command,
    row?.exitCode,
    row?.latestCompletedAt,
  ].filter(value => value != null && value !== "").join(" ")).includes(query);
}
/** Maps persisted validation missing state to the consolidated pending status. */
function evidenceValidationLedgerStatus(row) {
  const statusValue = evidenceValidationStatus(row);
  return statusValue === "missing" ? "pending" : statusValue;
}
/** Renders one validation command using the shared dashboard row contract. */
export function renderEvidenceValidationCommandRow(row, evidenceKey = evidenceValidationRouteKey(row)) {
  const key = evidenceDetailRowKey(row, "validation", evidenceKey);
  const expanded = activePageSession().expandedEvidenceDetailKeys.has(key);
  const statusValue = evidenceValidationStatus(row);
  const tone = evidenceItemTone(statusValue);
  const rowNode = el(
    "div",
    evidenceNestedRowClasses(
      `evidence-validation-command-row evidence-validation-command-row-${tone}`,
      expanded));
  const hideTarget = shouldHideSingleTarget();
  const summary = el(
    "div",
    `dashboard-layered-row-summary dashboard-layered-command-summary dashboard-layered-command-summary-with-command evidence-validation-command-summary${hideTarget
      ? " dashboard-layered-command-summary-single-target"
      : ""}`);
  const commandText = String(
    row.command
    ?? row.contractCommand
    ?? row.validationId
    ?? "Command unavailable").trim();
  const command = el(
    "code",
    "dashboard-layered-command-title evidence-validation-command-title",
    commandText);
  const targetBadge = el(
    "span",
    "dashboard-change-summary-badge dashboard-layered-command-target evidence-validation-command-target");
  targetBadge.setAttribute("aria-label", `Target ${row.targetId ?? "target"}`);
  targetBadge.append(el(
    "span",
    "dashboard-change-summary-label",
    row.targetId ?? "target"));
  summary.tabIndex = 0;
  summary.setAttribute("role", "button");
  summary.setAttribute("aria-pressed", String(expanded));
  summary.setAttribute("aria-expanded", String(expanded));
  summary.setAttribute("aria-controls", validationEvidenceViewId(key));
  summary.setAttribute(
    "aria-label",
    `${expanded ? "Collapse" : "Expand"} validation command for ${row.targetId ?? "target"}`);
  summary.addEventListener("click", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    toggleEvidenceDetailRow(key);
  });
  summary.addEventListener("keydown", event => {
    if (isEvidenceNestedRowInteractiveEvent(event)) return;
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      toggleEvidenceDetailRow(key);
    }
  });
  summary.append(
    dashboardRowChevron(expanded),
    iconBadge("terminal", "dashboard-layered-command-icon evidence-validation-command-icon"),
    command);
  if (!hideTarget) summary.append(targetBadge);
  summary.append(
    dashboardCommandExitBadge(
      row.exitCode,
      "dashboard-layered-command-exit evidence-validation-command-exit",
      true),
    evidenceValidationCommandEventCell(row));
  rowNode.append(summary);
  if (!expanded) return rowNode;
  ensureEvidenceValidationOutputPreview(row, key);
  const detailId = validationEvidenceViewId(key);
  rowNode.append(evidenceValidationCommandDetail(row, detailId));
  return rowNode;
}
/** Reports whether a nested validation command event belongs to its own control. */
function isEvidenceNestedRowInteractiveEvent(event) {
  const target = event.target instanceof Element ? event.target : null;
  return Boolean(target?.closest("input, button, a, textarea, select"));
}
/** Lazily loads one expanded validation command's artifact-aware output preview. */
function ensureEvidenceValidationOutputPreview(row, key): void {
  const outputPath = String(row?.outputPath ?? "");
  if (!state.activePage
    || state.currentView !== "evidence"
    || !activePageSession().expandedEvidenceDetailKeys.has(key)
    || (!outputPath && !row?.hasOutput)) return;
  void ensureValidationOutputPreview(
    String(row.targetId ?? ""),
    String(row.validationId ?? ""),
    outputPath).then(loaded => {
      if (loaded
        && state.currentView === "evidence"
        && activePageSession().expandedEvidenceDetailKeys.has(key)) {
        rerenderEvidencePreservingScroll();
      }
    });
}
/** Returns evidence validation command event cell for the active Evidence view. */
export function evidenceValidationCommandEventCell(row) {
  return evidenceEventIconAction(
    row,
    "dashboard-button evidence-row-action evidence-row-icon-action evidence-validation-event-action");
}
/** Renders one Event icon action in the requested shared control shell. */
function evidenceEventIconAction(row, className) {
  const sequence = evidenceLatestSourceEventSequence(row);
  const label = sequence == null
    ? "No related event"
    : `View related event #${sequence}`;
  if (sequence == null) {
    const button = el(
      "button",
      className);
    button.type = "button";
    button.disabled = true;
    button.append(icon("list"));
    configureDashboardActionTooltip(button, label);
    return button;
  }
  const link = el(
    "a",
    className);
  link.href = progressRoute({ show: 250, event: sequence });
  link.append(icon("list"));
  configureDashboardActionTooltip(link, label);
  return link;
}
/** Returns evidence validation command detail for the active Evidence view. */
export function evidenceValidationCommandDetail(row, detailId) {
  const detail = el(
    "div",
    "dashboard-layered-row-detail dashboard-layered-command-detail evidence-validation-command-detail");
  detail.id = detailId;
  detail.setAttribute("role", "region");
  detail.setAttribute("aria-label", `Validation command for ${row.targetId ?? "target"}`);
  const outputPath = String(row.outputPath ?? "");
  const preview = loadedValidationOutputPreview(
    String(row.targetId ?? ""),
    String(row.validationId ?? ""),
    outputPath);
  detail.append(dashboardCommandViewerBody({
      outputPath: row.outputPath,
      outputPathKind: "validation-output",
      outputPreview: preview?.output,
      outputPreviewTruncated: preview?.truncated,
      outputPreviewError: validationOutputPreviewError(
        String(row.targetId ?? ""),
        String(row.validationId ?? ""),
        outputPath),
      emptyOutput: row.outputUnavailable
        ? "Validation output artifact is unavailable."
        : evidenceValidationStatus(row) === "missing"
        ? "No current validation result."
        : "No validation output was captured.",
    }));
  return detail;
}
/** Returns evidence event detail links for expanded rows without a primary event action. */
export function evidenceEventDetailLinks(sequence) {
  if (sequence == null) return null;
  return detailLinks([{
    icon: "list",
    label: `View event #${sequence}`,
    href: progressRoute({ show: 250, event: sequence }),
  }]);
}
/** Returns evidence pattern summary data for the active Evidence view. */
export function evidencePatternSummaryData(
  row,
  snapshot,
  targetDetails,
  fileSummaries = []) {
  const detailList = Array.isArray(targetDetails) ? targetDetails : [targetDetails].filter(Boolean);
  const evidenceRows = evidencePatternFileRows(
    row,
    snapshot,
    detailList,
    fileSummaries);
  return { evidenceRows };
}
/** Provides the count of targets represented by evidence rows. */
function evidenceTargetRowCount(evidenceRows) {
  return uniqueValues(evidenceRows.map(row => row?.targetId).filter(Boolean)).length;
}
/** Returns one nonzero summary chip for the active Evidence view. */
function evidenceNonzeroSummaryChip(count, singular, plural = `${singular}s`, tone = "") {
  if (Number(count) <= 0) return null;
  const node = el("span", `evidence-pattern-summary-chip${tone ? ` ${tone}` : ""}`);
  node.append(
    el("span", "evidence-pattern-summary-count", String(count)),
    document.createTextNode(count === 1 ? singular : plural),
  );
  return node;
}
/** Builds one selected Evidence summary strip from nonzero chips only. */
function evidenceSummaryStrip(chips) {
  const node = el("div", "evidence-pattern-summary-strip");
  for (const chip of chips) {
    if (chip) node.append(chip);
  }
  return node;
}
/** Provides the pattern location evidence view. */
export function evidencePatternLocationView(row, viewId) {
  const view = el("div", "dashboard-leaf-list");
  view.id = viewId;
  view.setAttribute("role", "region");
  view.setAttribute("aria-label", `Pattern matches in ${row.fileLabel}`);
  const groups = evidenceVisiblePatternInstanceLocationGroups(row);
  for (let index = 0; index < groups.length; index++) {
    const locations = groups[index];
    const statusValue = normalizePatternInstanceStatus(
      locations.map(location => location.status).find(Boolean));
    const codeEvidence = renderEvidenceLocationsCodeEvidence(row, locations);
    const shapes = evidencePatternInstanceDiffShapeSection(row, locations);
    view.append(evidenceLocationLeaf(
      `Pattern location #${index + 1}`,
      statusValue,
      patternInstanceStatusTone(statusValue),
      codeEvidence,
      shapes));
  }
  if (!view.childElementCount) view.append(empty("No matching diff is available."));
  return view;
}
/** Groups exact old/new occurrence locations by their owning pattern instance. */
function evidencePatternInstanceLocationGroups(row) {
  const groups = new Map();
  for (const location of row?.locationDetails?.values?.() ?? []) {
    const key = String(location.instanceId ?? location.key);
    const locations = groups.get(key) ?? [];
    locations.push(location);
    groups.set(key, locations);
  }
  return [...groups.values()]
    .map(locations => locations.sort((left, right) =>
      (evidencePatternLocationStartLine(left) || 0)
      - (evidencePatternLocationStartLine(right) || 0)))
    .sort((left, right) =>
      (evidencePatternLocationStartLine(left[0]) || 0)
      - (evidencePatternLocationStartLine(right[0]) || 0));
}
/** Applies the active status filter to grouped pattern instances inside one file row. */
function evidenceVisiblePatternInstanceLocationGroups(row) {
  const groups = evidencePatternInstanceLocationGroups(row);
  if (state.evidenceStatusFilter === "all") return groups;
  return groups.filter(locations => locations.some(location =>
    normalizePatternInstanceStatus(location.status) === state.evidenceStatusFilter));
}
/** Renders the correlated before/after diff shapes for one pattern instance. */
function evidencePatternInstanceDiffShapeSection(row, locations) {
  const editRegions = new Map();
  for (const location of locations ?? []) {
    for (const region of evidenceLocationRelevantEditRegions(row, location)) {
      const key = [
        region?.index,
        region?.oldStart,
        region?.oldCount,
        region?.newStart,
        region?.newCount,
        region?.beforeShapeSetId,
        region?.afterShapeSetId,
      ].join("\u001f");
      editRegions.set(key, region);
    }
  }
  const pairs = diffShapePresentation(row?.file, [...editRegions.values()]);
  if (!pairs.length) return null;
  const list = el("div", "code-shape-card-list");
  appendEvidenceDiffShapePairs(list, pairs);
  if (!list.childElementCount) return null;
  return dashboardDisclosure(
    "Code shapes",
    list,
    "evidence-code-shape-disclosure evidence-pattern-code-shapes",
    "evidence-code-shape-body");
}
/** Re-renders Evidence while preserving page or stable row position. */
export function rerenderEvidencePreservingScroll(
  anchorKey: string | null = evidenceScrollAnchorKey) {
  if (!activePageModel()) return;
  if (anchorKey) evidenceScrollAnchorKey = anchorKey;
  const scroller = document.querySelector<HTMLElement>(".main");
  const list = document.getElementById("evidence-ledger-list");
  const anchor = anchorKey
    ? [...(list?.children ?? [])].find(node =>
        node instanceof HTMLElement
        && node.dataset.evidenceItemKey === anchorKey) as HTMLElement | undefined
    : null;
  const anchorTop = anchor?.getBoundingClientRect().top ?? null;
  const top = scroller?.scrollTop ?? 0;
  const left = scroller?.scrollLeft ?? 0;
  const pageX = window.scrollX;
  const pageY = window.scrollY;
  renderEvidence(activePageModel());
  const restore = () => restoreEvidenceScrollPosition(
    scroller,
    anchorKey,
    anchorTop,
    top,
    left,
    pageX,
    pageY);
  restore();
}

/** Restores one Evidence row to its pre-render viewport position. */
function restoreEvidenceScrollPosition(
  scroller: HTMLElement | null,
  anchorKey: string | null,
  anchorTop: number | null,
  top: number,
  left: number,
  pageX: number,
  pageY: number): void {
  if (scroller) {
    const nextList = document.getElementById("evidence-ledger-list");
    const nextAnchor = anchorKey
      ? [...(nextList?.children ?? [])].find(node =>
          node instanceof HTMLElement
          && node.dataset.evidenceItemKey === anchorKey) as HTMLElement | undefined
      : null;
    const anchorDelta = anchorTop === null || !nextAnchor
      ? 0
      : nextAnchor.getBoundingClientRect().top - anchorTop;
    const desiredTop = Math.max(
      0,
      anchorTop === null || !nextAnchor
        ? top
        : scroller.scrollTop + anchorDelta);
    if (nextList) {
      const existingCushion = Number.parseFloat(
        nextList.style.paddingBottom) || 0;
      const naturalMaximum = Math.max(
        0,
        scroller.scrollHeight
          - existingCushion
          - scroller.clientHeight);
      const requiredCushion = Math.max(
        0,
        Math.ceil(desiredTop - naturalMaximum));
      nextList.style.paddingBottom = requiredCushion
        ? `${requiredCushion}px`
        : "";
    }
    scroller.scrollTop = desiredTop;
    scroller.scrollLeft = left;
  }
  window.scrollTo(pageX, pageY);
}

/** Clears temporary Evidence scroll geometry during reset or navigation. */
function clearEvidenceScrollCushion(): void {
  evidenceScrollAnchorKey = null;
  const list = document.getElementById("evidence-ledger-list");
  if (list) list.style.paddingBottom = "";
}
/** Renders one compact diff containing the exact rows for supplied evidence locations. */
export function renderEvidenceLocationsCodeEvidence(row, locations) {
  const rows = evidenceLocationsRelevantDiffRows(row, locations);
  if (!rows.length) return null;
  const body = el("div", "diff-hunk");
  renderUnifiedDiffRows(body, rows, evidenceChangeFactContext(row));
  return body;
}
/** Renders unresolved issue source as one full-width amber problem preview. */
export function renderEvidenceIssueProblemPreview(location) {
  const raw = location?.raw ?? {};
  const sourceText = String(raw.sourceText ?? "").trim();
  const evidenceLine = String(raw.evidenceQuote ?? "")
    .split(/\r?\n/u)
    .find(line => line.trim());
  const preview = sourceText || evidenceLine || String(location?.message ?? "").trim();
  if (!preview) return null;
  const startLine = issueInlineDiffStartLine(raw) ?? 1;
  const rows = preview.split(/\r?\n/u).map((line, index) => ({
    kind: "forbidden",
    prefix: "⊘",
    oldLine: "",
    newLine: startLine + index,
    text: line,
    displaySide: "new" as const,
  }));
  const body = el("div", "diff-hunk evidence-issue-problem-preview");
  renderUnifiedDiffRows(body, rows);
  return body;
}
/** Returns only facts correlated to the active evidence entry when available. */
function evidenceChangeFactContext(row) {
  const correlated = row?.file?.correlatedChangeFacts;
  const facts = Array.isArray(correlated)
    ? correlated
    : row?.file?.changeFacts;
  return Array.isArray(facts) && facts.length > 0
    ? { changeFacts: facts }
    : null;
}
/** Provides a stable id for one location evidence view. */
export function locationEvidenceViewId(key) {
  return evidenceDetailViewId("location-evidence", key);
}
/** Provides a stable id for one validation evidence view. */
export function validationEvidenceViewId(key) {
  return evidenceDetailViewId("validation-evidence", key);
}
/** Provides a stable id for one expandable evidence view. */
export function evidenceDetailViewId(prefix, key) {
  return `${prefix}-view-${stableStringHash(key)}`;
}
/** Defines expected-pattern instance status options. */
export const evidenceExpectedPatternLocationStatusOptions = [
  ["all", "All statuses"],
  ["resolved", "Resolved"],
  ["unresolved", "Unresolved"],
  ["unverified", "Unverified"],
];
/** Defines forbidden-pattern instance status options. */
export const evidenceForbiddenPatternLocationStatusOptions = evidenceExpectedPatternLocationStatusOptions;
/** Defines the issue location status options. */
export const evidenceIssueLocationStatusOptions = [
  ["all", "All statuses"],
  ["resolved", "Resolved"],
  ["ambiguous", "Ambiguous"],
  ["unresolved", "Unresolved"],
  ["unverified", "Unverified"],
];
/** Removes obsolete entries from expanded Evidence detail rows. */
export function pruneExpandedEvidenceDetailRows(rows, kind, evidenceKey) {
  const prefix = `${kind}:${evidenceKey}\u001f`;
  const visible = new Set(rows.map(row => evidenceDetailRowKey(row, kind, evidenceKey)));
  for (const key of activePageSession().expandedEvidenceDetailKeys) {
    if (key.startsWith(prefix) && !visible.has(key)) {
      activePageSession().expandedEvidenceDetailKeys.delete(key);
    }
  }
}
/** Toggles a nested Evidence detail row in the active page. */
export function toggleEvidenceDetailRow(key) {
  if (activePageSession().expandedEvidenceDetailKeys.has(key)) {
    activePageSession().expandedEvidenceDetailKeys.delete(key);
  } else {
    activePageSession().expandedEvidenceDetailKeys.add(key);
  }
  rerenderEvidencePreservingScroll();
}
/** Returns a stable nested Evidence detail row key. */
export function evidenceDetailRowKey(row, kind, evidenceKey) {
  return `${kind}:${evidenceKey}\u001f${[
    row.targetId,
    row.fileLabel ?? row.validationId ?? row.command,
    row.instanceId,
  ].map(value => value ?? "").join("\u001f")}`;
}
/** Provides the highest-priority status for one exact pattern instance row. */
export function evidencePatternRowStatus(row) {
  return [...evidencePatternRowStatuses(row)].sort((left, right) =>
    evidencePatternRowStatusPriority(left) - evidencePatternRowStatusPriority(right))[0]
    ?? "unverified";
}
/** Provides statuses represented by one exact pattern instance row. */
export function evidencePatternRowStatuses(row) {
  const statuses = new Set(
    [...(row?.statuses ?? [])].map(normalizePatternInstanceStatus));
  for (const location of row?.locationDetails?.values?.() ?? []) {
    statuses.add(normalizePatternInstanceStatus(location?.status));
  }
  return statuses;
}
/** Ranks exact pattern instance statuses by attention priority. */
export function evidencePatternRowStatusPriority(statusValue) {
  const value = norm(statusValue);
  if (value === "unresolved") return 0;
  if (value === "unverified") return 1;
  if (value === "resolved") return 2;
  return 3;
}
/** Provides issue fixed/total counts for one issue file row. */
export function evidenceIssueRowFixedCounts(row) {
  const locations = [...(row.locationDetails?.values?.() ?? [])];
  return {
    fixed: locations.filter(location => location.status === "resolved").length,
    total: locations.length,
  };
}
/** Returns the Changes action for one pattern file row. */
export function evidencePatternDiffAction(
  row,
  href = evidencePatternDiffHref(row),
  className = "dashboard-button evidence-row-action evidence-row-icon-action evidence-diff-action") {
  if (!href) return el("span", "evidence-row-action-placeholder");
  const link = el(
    "a",
    className);
  link.href = href;
  link.append(icon("lens"));
  configureDashboardActionTooltip(link, "View file in changes");
  return link;
}
/** Returns evidence pattern diff href for the active Evidence view. */
export function evidencePatternDiffHref(row) {
  const pattern = state.evidencePattern;
  return row.file && pattern?.targetId && pattern?.patternId
    ? diffRoute({
        file: row.file,
        target: row.file.targetId ?? row.targetId ?? pattern.targetId,
        returnTo: "evidence-pattern",
        returnTarget: pattern.targetId,
        returnPattern: pattern.patternId,
      })
    : row.file
      ? diffRoute({ file: row.file, target: row.file.targetId ?? row.targetId })
      : null;
}
/** Renders one Evidence detail placeholder with destination-matched geometry. */
export function renderEvidenceEntryPending(): HTMLElement {
  return renderDashboardLayeredRowPendingBody("Loading evidence details");
}
/** Updates evidence filter for the active dashboard view. */
export function setEvidenceFilter(name, value) {
  if (name === "type") {
    state.evidenceTypeFilter = value || "all";
    normalizeEvidenceStatusFilter();
  }
  if (name === "status") state.evidenceStatusFilter = value || "all";
  if (name === "target") state.evidenceTargetFilter = value || "all";
  if (name === "search") state.evidenceSearch = String(value ?? "").toLowerCase();
  disposeEvidenceContinuations();
  activePageSession().expandedEvidenceItemKeys.clear();
  history.replaceState(null, "", evidenceRoute());
  if (activePageModel()) renderEvidence(activePageModel());
}

/** Resets Evidence filters, selection, and expanded detail state. */
export function resetEvidencePanel(): void {
  state.evidenceStatusFilter = "all";
  state.evidenceTypeFilter = "all";
  state.evidenceTargetFilter = "all";
  state.evidenceSearch = "";
  state.evidenceSelectionKind = "ledger";
  state.evidencePattern = null;
  state.evidenceIssue = null;
  state.evidenceValidation = null;
  disposeEvidenceContinuations();
  const session = activePageSession();
  session.expandedEvidenceItemKeys.clear();
  session.expandedEvidenceDetailKeys.clear();
  state.activePage?.clearDetails();
  history.replaceState(null, "", evidenceRoute());
  if (activePageModel()) renderEvidence(activePageModel());
}
/** Applies evidence route params to active page state. */
export function applyEvidenceRouteParams(params) {
  const targetId = params.get("target");
  const patternId = params.get("pattern");
  const issueKey = params.get("issue");
  const validationId = params.get("validation");
  state.evidenceTargetFilter = "all";
  state.evidenceStatusFilter = params.get("status") || "all";
  state.evidenceTypeFilter = params.get("type") || "all";
  state.evidenceTargetFilter = params.get("filterTarget") || "all";
  state.evidenceSearch = String(params.get("q") ?? "").toLowerCase();
  if (targetId && patternId) {
    state.evidenceSelectionKind = "pattern";
    state.evidencePattern = { targetId, patternId };
    state.evidenceIssue = null;
    state.evidenceValidation = null;
    state.evidenceSelectedItemKey = `pattern:${targetId}:${patternId}`;
  } else if (targetId && issueKey) {
    state.evidenceSelectionKind = "issue";
    state.evidencePattern = null;
    state.evidenceIssue = { targetId, issueKey };
    state.evidenceValidation = null;
  } else if (targetId && validationId) {
    state.evidenceSelectionKind = "validation";
    state.evidencePattern = null;
    state.evidenceIssue = null;
    state.evidenceValidation = { targetId, validationId };
    state.evidenceSelectedItemKey = `validation:all:${validationId}`;
  } else {
    state.evidenceSelectionKind = "ledger";
    state.evidencePattern = null;
    state.evidenceIssue = null;
    state.evidenceValidation = null;
  }
}
