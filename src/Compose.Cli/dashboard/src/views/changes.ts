////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/changes.ts
//
//  Abstract:
//      Changes index, changed-file detail, filtering, and diff rendering ownership.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { updateDashboardUserPreferences } from "../infrastructure/preferences";
import { diffEvidenceLocationAnchors,normalizePatternInstanceStatus } from "../diff_evidence";
import { el,replace,text } from "../ui/dom";
import {
eventFilterLabel
} from "../events";
import { evidenceFileDisplayPath,evidenceFileKey,evidenceFileMatches } from "../state/evidence";
import {
norm,
searchQuery,
uniqueValues
} from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import { PageResource } from "../infrastructure/page_resource";
import { toneClass } from "../ui/presentation";
import { diffRoute,evidenceRoute } from "../routes";
import { activePageSession,state } from "../state";
import type {
TransformDashboardChangedFileDetail,
TransformDashboardChanges
} from "../types";
import { configureDashboardActionTooltip,hideDashboardTooltip,showOverflowTooltip } from "../ui/dashboard";
import { targetPathKey } from "../infrastructure/identities";
import { virtualRowsRenderedEvent } from "../infrastructure/virtualized_rows";
import { dashboardFileChangesBadge,dashboardLineTotalsBadge,diffChangedFiles,diffEvidenceFilterLabel,diffEvidenceOptions,diffLayoutToggleOption,diffLineTotals,initializeDiffHorizontalPosition,isRenderedDiffLine,mergeChangedFileDetail,parseUnifiedDiffPatch,renderUnifiedDiffRows } from "./diff";
import { eventFilterChip,eventJsonDisclosure } from "./event_presentation";
import { codeShapeDetails,evidenceContractPattern,evidenceIssueLocationKey,evidencePatternDisplayId,evidencePatternDisplayPath,evidencePatternIsBuiltIn,evidencePatternIsForbidden,evidencePatternLocationKey,evidencePatternPositiveNumber,evidencePatternRow,issueInlineDiffEndLine,issueInlineDiffStartLine } from "./evidence_projection";
import { activePageData,bindControl,clearDashboardPageAvailability,compactFilterDropdownConfig,countLabel,dashboardDisclosure,dashboardReviewChangesAction,dashboardRowChevron,empty,renderDashboardPageAvailability,renderSelectDropdown,renderToggleDropdown,shouldHideSingleTarget,syncTransformTargetFilterVisibility } from "./view_shared";
/** Options controlling side effects when switching the active diff file selection. */
type SelectDiffFileOptions = { clearEvidenceContext?: boolean; render?: boolean; syncRoute?: boolean; updateHistory?: boolean; };
/** Folder keys currently rendered in the diff tree, used to derive expand/collapse state. */
let renderedDiffTreeKeys = new Set<string>();
/** Whether the shared window resize listener for the diff tree layout is installed. */
let diffResizerWindowBound = false;
/** Pixel tolerance used to retain bottom-pinned file trees across fractional layout changes. */
const diffTreeBottomTolerancePx = 2;
/** Scroll state retained while the changed-file tree is rerendered. */
interface DiffTreeScrollSnapshot {
  bottomPinned: boolean;
  left: number;
  top: number;
}
/** Creates the patch-free active Changes page resource. */
export function createChangesPage(): PageResource<TransformDashboardChanges, TransformDashboardChangedFileDetail> {
  return new PageResource(
    "diff",
    "changes",
    signal => getJson<TransformDashboardChanges>(scopedApiPath("changes"), signal),
    (detail, page) => detail.transformId === page.transformId
      && page.files.some(file =>
        file.targetId === detail.file?.targetId
        && evidenceFileDisplayPath(file) === evidenceFileDisplayPath(detail.file)));
}

/** Builds Changes renderer input with the selected full patch merged into its canonical file row. */
export function activeChangesModel() {
  const changes = activePageData<TransformDashboardChanges>();
  if (!changes) return null;
  const detail = state.activePage?.details.get("selected-file") as TransformDashboardChangedFileDetail | undefined;
  const selected = detail?.file;
  const files = changes.files.map(file =>
    selected?.targetId === file.targetId && evidenceFileDisplayPath(selected) === file.filePath
      ? { ...file, ...selected }
      : file);
  return { ...changes, currentFileDiffs: files };
}
/** Loads one changed-file detail under the active Changes page owner. */
export function loadChangedFile(
  resource: PageResource<TransformDashboardChanges, TransformDashboardChangedFileDetail>,
  targetId: string,
  filePath: string): Promise<TransformDashboardChangedFileDetail> {
  const query = new URLSearchParams({ path: filePath });
  return resource.refreshDetail(targetPathKey(targetId, filePath), async signal => {
    const detail = await getJson<TransformDashboardChangedFileDetail>(
      `${scopedApiPath(`changes/files/${encodeURIComponent(targetId)}`)}?${query}`,
      signal);
    return {
      ...detail,
      file: { ...detail.file, targetId, filePath },
    };
  });
}

/** Binds controls owned by the active Changes page. */
export function bindChangesControls(): void {
  bindControl("diff-search", "input", event =>
    setDiffFilter("search", (event.target as HTMLInputElement | null)?.value));
  bindControl("diff-collapse-expanded", "click", collapseDiffTree);
  installDiffResizer();
  installDiffTreeInteractions();
}
/** Defines the default desktop diff file tree width. */
export const diffTreeDefaultWidthPx = 345;
/** Defines the minimum desktop diff file tree width. */
export const diffTreeMinWidthPx = 220;
/** Defines the minimum desktop diff detail pane width. */
export const diffDetailMinWidthPx = 360;
/** Defines the fixed diff resizer track width. */
export const diffResizerWidthPx = 8;
/** Loads the selected Changes file detail once per expanded file. */
export async function ensureChangedFileDetail(targetId) {
  const resource = state.activePage;
  const selectedFile = state.diffSelectedFile;
  if (!resource || resource.key !== "diff" || !selectedFile?.filePath || !targetId) return;
  const session = activePageSession(resource);
  const requestKey = targetPathKey(targetId, selectedFile.filePath);
  const selectedFileDetail = resource.details.get(requestKey) as TransformDashboardChangedFileDetail | undefined;
  const loaded = selectedFileDetail?.file?.targetId === selectedFile.targetId
    && evidenceFileDisplayPath(selectedFileDetail.file) === selectedFile.filePath
    && selectedFileDetail.lastEventSequence >= resource.lastEventSequence;
  if (loaded || session.changedFileLoadingTokens.has(requestKey)) return;
  const requestToken = {};
  session.changedFileLoadingTokens.set(requestKey, requestToken);
  try {
    await loadChangedFile(
      resource as unknown as ReturnType<typeof createChangesPage>,
      targetId,
      selectedFile.filePath);
  } catch (error) {
    if (!PageResource.isCancellation(error)) console.warn("Failed to load changed-file detail.", error);
  } finally {
    if (session.changedFileLoadingTokens.get(requestKey) !== requestToken) return;
    session.changedFileLoadingTokens.delete(requestKey);
    const current = state.diffSelectedFile;
    if (state.activePage === resource
      && state.currentView === "diff"
      && current?.targetId === targetId
      && current.filePath === selectedFile.filePath
      && activeChangesModel()) renderLoadedDiffDetail(activeChangesModel());
  }
}
export { mergeChangedFileDetail } from "./diff";
/** Selects diff file and synchronizes active page state. */
export function selectDiffFile(file, options: SelectDiffFileOptions = {}) {
  const selected = normalizeDiffFileSelection(file);
  const previous = state.diffSelectedFile;
  if (!previous || !evidenceFileMatches(previous, selected)) {
    state.activePage?.clearDetails();
    activePageSession().changedFileLoadingTokens.clear();
  }
  state.diffSelectedFile = selected;
  expandDiffTreeAncestorsForFile(selected);
  if (options.clearEvidenceContext !== false) state.diffEvidenceContext = null;
  if (options.updateHistory) history.replaceState(null, "", diffRoute({ file: selected }));
  else if (options.syncRoute) replaceDiffRouteIfChanged();
  if (options.render !== false) {
    const snapshot = activeChangesModel();
    if (snapshot && updateRenderedDiffTreeSelection(selected)) {
      renderSelectedDiffFile(snapshot, selected);
    } else {
      renderDiff(snapshot);
    }
  }
}
/** Returns replace diff route if changed for the active Changes view. */
export function replaceDiffRouteIfChanged() {
  const route = diffRoute({ file: state.diffSelectedFile });
  if (location.hash !== route) history.replaceState(null, "", route);
}
/** Normalizes diff file selection for consistent dashboard matching. */
export function normalizeDiffFileSelection(file) {
  return { ...file, filePath: evidenceFileDisplayPath(file) };
}
/** Renders diff in the active dashboard view. */
export function renderDiff(snapshot) {
  if (!snapshot) return;
  const allFiles = diffChangedFiles(null, snapshot);
  const hideSingleTarget = shouldHideSingleTarget(snapshot.implicitTarget);
  syncTransformTargetFilterVisibility(
    "diff-target-filter",
    () => { state.diffTargetFilter = "all"; },
    snapshot.implicitTarget);
  let selected = state.diffSelectedFile;
  const targetId = state.diffTargetFilter === "all" ? null : state.diffTargetFilter;
  const targetFiles = diffChangedFiles(targetId, snapshot);
  const filteredFiles = targetFiles.filter(diffFileMatchesFilters);
  const selectedPool = selected && (!targetId || selected.targetId === targetId) ? targetFiles : allFiles;
  let selectedFile = selected ? evidenceSelectedDiffFile(selected, selectedPool) : null;
  const files = diffVisibleFiles(filteredFiles, selectedFile);
  const tree = buildDiffTree(files);
  if (!selectedFile) {
    const firstFile = firstDiffTreeFile(tree);
    if (firstFile) {
      selected = normalizeDiffFileSelection(firstFile);
      state.diffSelectedFile = selected;
      selectedFile = firstFile;
      expandDiffTreeAncestorsForFile(selected);
      replaceDiffRouteIfChanged();
    }
  }
  pruneExpandedDiffTreeKeys(files);
  renderDiffFilterControls(allFiles);
  renderDiffOptionsControl();
  renderDiffExpansionControls(tree, hideSingleTarget);
  renderDiffSummaryPills(allFiles);
  text("diff-detail-title", "Changed files");
  clearDashboardPageAvailability("diff");
  if (!files.length) {
    replaceDiffTree([]);
    replace("diff-panel", []);
    updateDiffResizerA11y();
    renderDashboardPageAvailability("diff", ["No changes available."], "empty");
    return;
  }
  replaceDiffTree(renderDiffFiles(files, selectedFile, tree, hideSingleTarget));
  renderSelectedDiffFile(snapshot, selected, selectedFile);
}

/** Updates only the selected tree row so file navigation cannot disturb the tree viewport. */
function updateRenderedDiffTreeSelection(selected): boolean {
  const tree = document.getElementById("changes-tree");
  if (!tree) return false;
  let found = false;
  for (const button of tree.querySelectorAll<HTMLElement>("[data-changes-tree-file-path]")) {
    const matches = evidenceFileMatches({
      targetId: button.dataset.changesTreeFileTarget,
      filePath: button.dataset.changesTreeFilePath,
    }, selected);
    found ||= matches;
    if (button.getAttribute("aria-pressed") !== String(matches)) {
      button.setAttribute("aria-pressed", String(matches));
    }
    const row = button.closest(".changes-tree-file-row");
    if (row && row.classList.contains("selected") !== matches) {
      row.classList.toggle("selected", matches);
    }
  }
  return found;
}

/** Renders the selected file detail without rebuilding the changed-file tree. */
function renderSelectedDiffFile(snapshot, selected, selectedFile = null): void {
  const file = selectedFile
    ?? evidenceSelectedDiffFile(selected, diffChangedFiles(null, snapshot));
  const detail = renderSelectedDiffPanel(selected, file);
  if (selected?.targetId && !detail.fresh
    && (!detail.requestKey || !activePageSession().changedFileLoadingTokens.has(detail.requestKey))) {
    void ensureChangedFileDetail(selected.targetId);
    renderSelectedDiffPanel(selected, file);
  }
}

/** Replaces changed-file rows without allowing refreshes to move the user's tree viewport. */
function replaceDiffTree(children: Node[]): void {
  const tree = document.getElementById("changes-tree");
  if (!tree) return;
  const scroll = captureDiffTreeScroll(tree);
  replace(tree, children);
  restoreDiffTreeScroll(tree, scroll);
}

/** Captures whether the changed-file tree is pinned to its current bottom edge. */
function captureDiffTreeScroll(tree: HTMLElement): DiffTreeScrollSnapshot {
  const maxTop = Math.max(0, tree.scrollHeight - tree.clientHeight);
  return {
    bottomPinned: maxTop > 0 && maxTop - tree.scrollTop <= diffTreeBottomTolerancePx,
    left: tree.scrollLeft,
    top: tree.scrollTop,
  };
}

/** Restores an absolute tree offset, or the new bottom edge when the user was already there. */
function restoreDiffTreeScroll(tree: HTMLElement, scroll: DiffTreeScrollSnapshot): void {
  const maxLeft = Math.max(0, tree.scrollWidth - tree.clientWidth);
  const maxTop = Math.max(0, tree.scrollHeight - tree.clientHeight);
  tree.scrollLeft = Math.min(scroll.left, maxLeft);
  tree.scrollTop = scroll.bottomPinned ? maxTop : Math.min(scroll.top, maxTop);
}

/** Keeps the selected file visible when it falls outside active filters. */
function diffVisibleFiles(files, selectedFile) {
  if (!selectedFile || files.some(file => evidenceFileMatches(file, selectedFile))) return files;
  return [selectedFile, ...files];
}

/** Renders only selected-file detail after its lazy payload arrives. */
function renderLoadedDiffDetail(snapshot) {
  const selected = state.diffSelectedFile;
  if (!selected) return;
  const allFiles = diffChangedFiles(null, snapshot);
  const selectedFile = evidenceSelectedDiffFile(selected, allFiles);
  renderSelectedDiffPanel(selected, selectedFile);
}

/** Projects and renders the selected Changes detail without rebuilding its tree. */
function renderSelectedDiffPanel(selected, selectedFile) {
  const requestKey = selected?.targetId && selected?.filePath
    ? targetPathKey(selected.targetId, selected.filePath)
    : null;
  const selectedDetail = requestKey
    ? state.activePage?.details.get(requestKey) as TransformDashboardChangedFileDetail | undefined
    : undefined;
  const matches = Boolean(selected
    && selectedDetail?.file?.targetId === selected.targetId
    && evidenceFileDisplayPath(selectedDetail.file) === selected.filePath);
  const fresh = matches
    && selectedDetail!.lastEventSequence >= (state.activePage?.lastEventSequence ?? 0);
  const detailFile = matches
    ? mergeChangedFileDetail(selectedFile, selectedDetail)
    : selectedFile;
  const loading = Boolean(requestKey
    && activePageSession().changedFileLoadingTokens.has(requestKey));
  replace("diff-panel", [
    loading && !matches && detailFile
      ? renderDiffFileStatus(detailFile, "loading")
      : renderDiffPanel(detailFile, null),
  ]);
  updateDiffResizerA11y();
  return { requestKey, matches, fresh };
}
/** Renders diff filter controls in the active dashboard view. */
export function renderDiffFilterControls(allFiles = []) {
  const search = document.getElementById("diff-search") as HTMLInputElement | null;
  if (search && search.value !== state.diffSearch) search.value = state.diffSearch;
  renderSelectDropdown("diff-target-filter", "diff-target", diffTargetOptions(allFiles), state.diffTargetFilter, compactFilterDropdownConfig(280));
  renderSelectDropdown("diff-change-filter", "diff-change", diffChangeOptions(), state.diffChangeFilter, compactFilterDropdownConfig(150));
  renderSelectDropdown("diff-evidence-filter", "diff-evidence", diffEvidenceOptions(), state.diffEvidenceFilter, compactFilterDropdownConfig(220));
  renderDiffActiveFilters();
}
/** Renders shared diff presentation options in Changes. */
export function renderDiffOptionsControl() {
  renderToggleDropdown(
    "diff-options",
    [
      [
        "edit-regions",
        "Show edit regions",
        state.userPreferences.showDiffEditRegions,
        checked => void updateDashboardUserPreferences(
          { showDiffEditRegions: checked },
          renderDiffPreferences),
      ],
      [
        "evidence",
        "Show evidence",
        state.userPreferences.showDiffEvidence,
        checked => void updateDashboardUserPreferences(
          { showDiffEvidence: checked },
          renderDiffPreferences),
      ],
      diffLayoutToggleOption(renderDiffPreferences),
      [
        "whitespace",
        "Show whitespace",
        state.userPreferences.showDiffWhitespace,
        checked => void updateDashboardUserPreferences(
          { showDiffWhitespace: checked },
          renderDiffPreferences),
      ],
    ],
    {
      iconName: "sliders",
      buttonClass: "dashboard-icon-select-button",
      buttonTooltip: "Options",
    });
}
/** Renders diff expansion controls in the active dashboard view. */
export function renderDiffExpansionControls(
  tree,
  hideSingleTarget = shouldHideSingleTarget()) {
  const collapse = document.getElementById("diff-collapse-expanded");
  if (!collapse) return;
  renderedDiffTreeKeys = new Set();
  for (const node of diffTreeVisibleRoots(tree, hideSingleTarget)) {
    collectDiffTreeFolderKeys(node, renderedDiffTreeKeys);
  }
  const collapsedKeys = activePageSession().collapsedDiffTreeKeys;
  const hasExpandedContainer = [...renderedDiffTreeKeys].some(key => !collapsedKeys.has(key));
  collapse.replaceChildren(icon("minimize-2"));
  collapse.hidden = false;
  collapse.toggleAttribute("disabled", !hasExpandedContainer);
  const label = hasExpandedContainer ? "Collapse entire tree" : "Tree fully collapsed";
  collapse.title = label;
  collapse.setAttribute("aria-label", label);
}
/** Installs diff resizer for active page interactions. */
export function installDiffResizer() {
  const resizer = document.getElementById("diff-resizer");
  if (!resizer) return;
  if (resizer.dataset.diffResizerBound === "true") {
    updateDiffResizerA11y();
    return;
  }
  resizer.dataset.diffResizerBound = "true";
  let dragging = false;
  let bodyRect = null;
  /** Ends an active diff-pane resize gesture and releases pointer ownership. */
  function stopDragging(event = null) {
    if (!dragging) return;
    dragging = false;
    bodyRect = null;
    document.body.classList.remove("diff-resizing");
    if (event?.pointerId != null && resizer.hasPointerCapture?.(event.pointerId)) {
      resizer.releasePointerCapture(event.pointerId);
    }
  }
  resizer.addEventListener("pointerdown", event => {
    const body = diffBodyElement();
    if (!body) return;
    event.preventDefault();
    dragging = true;
    bodyRect = body.getBoundingClientRect();
    document.body.classList.add("diff-resizing");
    resizer.setPointerCapture?.(event.pointerId);
    setDiffTreeWidth(event.clientX - bodyRect.left);
  });
  resizer.addEventListener("pointermove", event => {
    if (!dragging || !bodyRect) return;
    event.preventDefault();
    setDiffTreeWidth(event.clientX - bodyRect.left);
  });
  resizer.addEventListener("pointerup", stopDragging);
  resizer.addEventListener("pointercancel", stopDragging);
  resizer.addEventListener("keydown", event => {
    if (event.key === "Home") {
      event.preventDefault();
      resetDiffSplit();
      return;
    }
    if (!["ArrowLeft", "ArrowRight"].includes(event.key)) return;
    event.preventDefault();
    setDiffTreeWidth(currentDiffTreeWidth() + (event.key === "ArrowRight" ? 24 : -24));
  });
  if (!diffResizerWindowBound) {
    diffResizerWindowBound = true;
    window.addEventListener("resize", () => updateDiffResizerA11y(), { passive: true });
  }
  updateDiffResizerA11y();
}
/** Installs diff tree interactions for active page interactions. */
export function installDiffTreeInteractions() {
  const host = document.getElementById("changes-tree");
  if (!host) return;
  if (host.dataset.changesTreeBound === "true") return;
  host.dataset.changesTreeBound = "true";
  host.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    const folder = target?.closest<HTMLElement>("[data-changes-tree-key]");
    if (folder?.dataset.changesTreeKey) {
      event.preventDefault();
      event.stopPropagation();
      toggleDiffFolder(folder.dataset.changesTreeKey);
      return;
    }
    const fileButton = target?.closest<HTMLElement>("[data-changes-tree-file-path]");
    if (!fileButton?.dataset.changesTreeFilePath) return;
    event.preventDefault();
    event.stopPropagation();
    const selected = {
      targetId: fileButton.dataset.changesTreeFileTarget,
      filePath: fileButton.dataset.changesTreeFilePath,
    };
    const targetId = state.diffTargetFilter === "all" ? null : state.diffTargetFilter;
    const files = diffChangedFiles(targetId, activeChangesModel());
    const file = evidenceSelectedDiffFile(selected, files) ?? selected;
    selectDiffFile(file, { syncRoute: true });
  }, { capture: true });
}
/** Returns diff body element for the active Changes view. */
export function diffBodyElement() {
  return document.querySelector<HTMLElement>("#diff-view .diff-body");
}
/** Returns current diff tree width for the active Changes view. */
export function currentDiffTreeWidth() {
  const body = diffBodyElement();
  if (!body) return diffTreeDefaultWidthPx;
  const firstTrack = getComputedStyle(body).gridTemplateColumns.split(/\s+/)[0];
  return Number.parseFloat(firstTrack || "") || diffTreeDefaultWidthPx;
}
/** Updates diff tree width for the active dashboard view. */
export function setDiffTreeWidth(width) {
  const body = diffBodyElement();
  if (!body) return;
  const bounds = diffTreeWidthBounds(body);
  const next = Math.round(Math.min(bounds.max, Math.max(bounds.min, width)));
  const bodyWidth = body.getBoundingClientRect().width;
  body.style.setProperty("--changes-tree-width", bodyWidth > 0 ? `${(next / bodyWidth) * 100}%` : `${next}px`);
  updateDiffResizerA11y(next, bounds);
}
/** Returns diff tree width bounds for the active Changes view. */
export function diffTreeWidthBounds(body = diffBodyElement()) {
  const width = body?.getBoundingClientRect().width ?? 0;
  const maxByDetail = Math.max(diffTreeMinWidthPx, width - diffDetailMinWidthPx - diffResizerWidthPx);
  const maxByRatio = Math.max(diffTreeMinWidthPx, width * 0.72);
  return {
    min: diffTreeMinWidthPx,
    max: Math.max(diffTreeMinWidthPx, Math.min(maxByDetail, maxByRatio)),
  };
}
/** Updates diff resizer a11y after a dashboard state change. */
export function updateDiffResizerA11y(width = currentDiffTreeWidth(), bounds = diffTreeWidthBounds()) {
  const resizer = document.getElementById("diff-resizer");
  if (!resizer) return;
  const current = Math.round(Math.min(bounds.max, Math.max(bounds.min, width)));
  resizer.setAttribute("aria-valuemin", String(Math.round(bounds.min)));
  resizer.setAttribute("aria-valuemax", String(Math.round(bounds.max)));
  resizer.setAttribute("aria-valuenow", String(current));
  resizer.setAttribute("aria-valuetext", `${current}px file tree`);
}
/** Renders diff summary pills in the active dashboard view. */
export function renderDiffSummaryPills(files = diffChangedFiles(null, activeChangesModel())) {
  const lines = diffLineTotals(files);
  replace("diff-summary-pills", [
    dashboardReviewChangesAction(),
    dashboardFileChangesBadge(
      { files: files.length, ...lines },
      null,
    ),
  ].filter(Boolean));
}
/** Renders diff active filters in the active dashboard view. */
export function renderDiffActiveFilters() {
  const host = document.getElementById("diff-active-filters");
  if (!host) return;
  const chips = [];
  if (state.diffTargetFilter !== "all") chips.push(eventFilterChip("Target", state.diffTargetFilter, () => setDiffFilter("target", "all")));
  if (state.diffChangeFilter !== "all") chips.push(eventFilterChip("Change", diffChangeFilterLabel(state.diffChangeFilter), () => setDiffFilter("change", "all")));
  if (state.diffEvidenceFilter !== "all") chips.push(eventFilterChip("Evidence", diffEvidenceFilterLabel(state.diffEvidenceFilter), () => setDiffFilter("evidence", "all")));
  if (state.diffSearch) chips.push(eventFilterChip("Search", state.diffSearch, () => setDiffFilter("search", "")));
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Returns diff target options for the active Changes view. */
export function diffTargetOptions(files = []) {
  const targetIds = uniqueValues([
    ...files.map(file => file.targetId),
  ].filter(Boolean)).sort();
  const options = [["all", "All targets"], ...targetIds.map(targetId => [targetId, targetId])];
  if (state.diffTargetFilter !== "all" && !targetIds.includes(state.diffTargetFilter)) {
    options.push([state.diffTargetFilter, state.diffTargetFilter]);
  }
  return options;
}
/** Returns diff change options for the active Changes view. */
export function diffChangeOptions() {
  return [
    ["all", "All changes"],
    ["created", "Added"],
    ["deleted", "Deleted"],
    ["modified", "Modified"],
    ["renamed", "Renamed"],
  ];
}
/** Returns the display label for one Changes change-type filter value. */
export function diffChangeFilterLabel(value) {
  return diffChangeOptions().find(([option]) => option === value)?.[1] ?? eventFilterLabel(value);
}
/** Returns diff file matches filters for the active Changes view. */
export function diffFileMatchesFilters(file) {
  const query = searchQuery(state.diffSearch);
  if (state.diffChangeFilter !== "all" && diffFileChangeValue(file) !== state.diffChangeFilter) return false;
  if (!diffFileMatchesEvidenceFilter(file)) return false;
  if (query && !diffFileSearchText(file).includes(query)) return false;
  return true;
}
/** Returns diff file matches evidence filter for the active Changes view. */
export function diffFileMatchesEvidenceFilter(file) {
  const value = state.diffEvidenceFilter;
  if (value === "all") return true;
  const coverage = diffFileEvidenceCoverage(file);
  if (value === "issue") return coverage.issue;
  if (value === "pattern") return coverage.pattern;
  if (value === "none") return !coverage.issue && !coverage.pattern;
  return true;
}
/** Returns diff file evidence coverage for the active Changes view. */
export function diffFileEvidenceCoverage(file) {
  return {
    issue: diffFileHasIssueEvidence(file),
    pattern: diffFileHasPatternEvidence(file),
  };
}
/** Returns diff file has issue evidence for the active Changes view. */
export function diffFileHasIssueEvidence(file) {
  return (file.issueEvidence ?? []).length > 0;
}
/** Returns diff file has pattern evidence for the active Changes view. */
export function diffFileHasPatternEvidence(file) {
  return (file.correlations ?? []).some(correlation =>
    norm(correlation?.evidenceKind) === "pattern");
}
/** Returns diff file search text for the active Changes view. */
export function diffFileSearchText(file) {
  return norm([
    evidenceFileDisplayPath(file),
    file.targetId,
    file.changeType,
    file.language,
    file.extension,
    ...(file.searchFields ?? []),
    JSON.stringify(file.issueEvidence ?? []),
    JSON.stringify(file.correlations ?? []),
  ].filter(Boolean).join(" "));
}
/** Returns diff file change value for the active Changes view. */
export function diffFileChangeValue(file) {
  return norm(file?.changeType ?? "changed") || "changed";
}
/** Returns evidence selected diff file for the active Changes view. */
export function evidenceSelectedDiffFile(selected, files) {
  return files.find(file => evidenceFileMatches(file, selected));
}
/** Renders diff files in the active dashboard view. */
export function renderDiffFiles(
  files,
  selectedFile,
  tree = buildDiffTree(files),
  hideSingleTarget = shouldHideSingleTarget()) {
  if (!files.length) return [];
  const nodes = [];
  const depthOffset = hideSingleTarget ? 1 : 0;
  for (const node of diffTreeVisibleRoots(tree, hideSingleTarget)) {
    nodes.push(...renderDiffTreeNode(node, selectedFile, depthOffset));
  }
  return nodes;
}
/** Returns tree roots after applying single-target presentation. */
export function diffTreeVisibleRoots(
  tree,
  hideSingleTarget = shouldHideSingleTarget()) {
  return hideSingleTarget
    ? tree.children.flatMap(node => node.type === "target" ? node.children : [node])
    : tree.children;
}
/** Returns the first file in the rendered diff-tree order. */
export function firstDiffTreeFile(node) {
  if (node.type === "file") return node.file;
  for (const child of node.children) {
    const file = firstDiffTreeFile(child);
    if (file) return file;
  }
  return null;
}
/** Builds diff tree for the active dashboard view. */
export function buildDiffTree(files) {
  const root = { type: "folder", name: "", path: "", key: diffFolderKey(""), depth: -1, children: [], files: [] };
  const targets = new Map();
  const folders = new Map();
  for (const file of files) {
    const targetId = String(file.targetId ?? "target");
    let target = targets.get(targetId);
    if (!target) {
      target = {
        type: "target",
        name: targetId,
        path: targetId,
        key: diffTargetKey(targetId),
        depth: 0,
        children: [],
        files: [],
        targetId,
      };
      targets.set(targetId, target);
      root.children.push(target);
      folders.set(diffTreeFolderMapKey(targetId, ""), target);
    }
    const displayPath = evidenceFileDisplayPath(file);
    const parts = diffTreePathParts(displayPath);
    const fileName = parts.pop() ?? displayPath;
    let folderPath = "";
    let parent = target;
    for (const part of parts) {
      folderPath = folderPath ? `${folderPath}/${part}` : part;
      const mapKey = diffTreeFolderMapKey(targetId, folderPath);
      let folder = folders.get(mapKey);
      if (!folder) {
        folder = {
          type: "folder",
          name: part,
          path: folderPath,
          key: diffFolderKey(folderPath, targetId),
          depth: parent.depth + 1,
          children: [],
          files: [],
          targetId,
        };
        folders.set(mapKey, folder);
        parent.children.push(folder);
      }
      parent = folder;
    }
    parent.children.push({ type: "file", name: fileName, path: displayPath, key: evidenceFileKey(file), depth: parent.depth + 1, file });
  }
  finalizeDiffTreeFolder(root);
  compactDiffTreeFolder(root);
  assignDiffTreeDepths(root, -1);
  return root;
}
/** Returns finalize diff tree folder for the active Changes view. */
export function finalizeDiffTreeFolder(folder) {
  folder.children.sort((left, right) => {
    if (left.type !== right.type) return left.type !== "file" ? -1 : 1;
    return left.name.localeCompare(right.name);
  });
  folder.files = [];
  for (const child of folder.children) {
    if (child.type !== "file") {
      finalizeDiffTreeFolder(child);
      folder.files.push(...child.files);
    } else {
      folder.files.push(child.file);
    }
  }
}
/** Returns compact diff tree folder for the active Changes view. */
export function compactDiffTreeFolder(folder) {
  for (const child of folder.children) {
    if (child.type !== "file") compactDiffTreeFolder(child);
  }
  for (const child of folder.children) {
    if (child.type !== "folder") continue;
    while (diffTreeHasOnlyChildFolder(child)) {
      compactDiffTreeFolderChain(child, child.children[0]);
    }
  }
}
/** Provides the single-child diff folder chain guard. */
export function diffTreeHasOnlyChildFolder(folder) {
  return folder.children.length === 1 && folder.children[0].type === "folder";
}
/** Returns compact diff tree folder chain for the active Changes view. */
export function compactDiffTreeFolderChain(folder, child) {
  folder.name = `${folder.name}/${child.name}`;
  folder.path = child.path;
  folder.key = child.key;
  folder.children = child.children;
  folder.files = child.files;
}
/** Returns assign diff tree depths for the active Changes view. */
export function assignDiffTreeDepths(node, depth) {
  node.depth = depth;
  if (node.type === "file") return;
  for (const child of node.children) assignDiffTreeDepths(child, depth + 1);
}
/** Renders diff tree node in the active dashboard view. */
export function renderDiffTreeNode(node, selectedFile, depthOffset = 0) {
  const depth = Math.max(0, node.depth - depthOffset);
  if (node.type === "file") return [renderDiffFileRow(node.file, selectedFile, depth, node.name)];
  const expanded = !activePageSession().collapsedDiffTreeKeys.has(node.key);
  const rows = [
    node.type === "target"
      ? renderDiffTargetRow(node, expanded, depth)
      : renderDiffFolderRow(node, expanded, depth),
  ];
  if (expanded) {
    for (const child of node.children) {
      rows.push(...renderDiffTreeNode(child, selectedFile, depthOffset));
    }
  }
  return rows;
}
/** Removes obsolete entries from expanded diff tree keys. */
export function pruneExpandedDiffTreeKeys(files) {
  const visible = diffTreeFolderKeys(files);
  for (const key of activePageSession().collapsedDiffTreeKeys) {
    if (!visible.has(key)) activePageSession().collapsedDiffTreeKeys.delete(key);
  }
}
/** Renders diff folder row in the active dashboard view. */
export function renderDiffFolderRow(node, expanded, depth = node.depth) {
  return renderDiffContainerRow(node, expanded, "folder", depth);
}
/** Renders one target as the virtual root of its changed-file tree. */
export function renderDiffTargetRow(node, expanded, depth = node.depth) {
  return renderDiffContainerRow(node, expanded, "target", depth);
}
/** Renders one collapsible target or folder container row. */
function renderDiffContainerRow(node, expanded, kind, depth) {
  const target = kind === "target";
  const row = el(
    "article",
    `changes-tree-row changes-tree-container-row${target ? " changes-tree-target-row" : ""}${expanded ? " expanded" : ""}`);
  row.style.setProperty("--changes-tree-depth", String(Math.max(0, depth)));
  const button = el("button", `changes-tree-container${target ? " changes-tree-target" : ""}`);
  button.type = "button";
  button.dataset.changesTreeKey = node.key;
  button.setAttribute("aria-expanded", String(expanded));
  button.setAttribute(
    "aria-label",
    `${expanded ? "Collapse" : "Expand"} ${kind} ${target ? node.targetId : diffFolderDisplayPath(node.path)}`);
  button.append(dashboardRowChevron(expanded));
  if (target) button.append(iconBadge("target", "changes-tree-icon"));
  const label = el(
    "span",
    "changes-tree-label",
    target ? node.targetId : diffFolderName(node));
  button.append(label);
  bindChangesTreeOverflowTooltip(button, label);
  row.append(button);
  return row;
}
/** Binds the shared immediate tooltip to one potentially truncated tree label. */
function bindChangesTreeOverflowTooltip(button: HTMLElement, label: HTMLElement): void {
  button.dataset.dashboardOverflowTooltip = "";
  button.dataset.tooltip = label.textContent?.trim() ?? "";
  button.addEventListener("mouseenter", () => showOverflowTooltip(button, label));
  button.addEventListener("mouseleave", hideDashboardTooltip);
}
/** Returns diff folder name for the active Changes view. */
export function diffFolderName(node) {
  return diffFolderDisplayPath(node.name);
}
/** Returns diff folder display path for the active Changes view. */
export function diffFolderDisplayPath(path) {
  const value = String(path ?? "");
  return /^[A-Za-z]:\//.test(value) ? value.replace(/\//g, "\\") : value;
}
/** Toggles diff folder in the active page. */
export function toggleDiffFolder(key) {
  if (activePageSession().collapsedDiffTreeKeys.has(key)) activePageSession().collapsedDiffTreeKeys.delete(key);
  else activePageSession().collapsedDiffTreeKeys.add(key);
  renderDiff(activeChangesModel());
}
/** Collapses every target and folder without changing the selected file. */
export function collapseDiffTree() {
  const session = activePageSession();
  for (const key of renderedDiffTreeKeys) session.collapsedDiffTreeKeys.add(key);
  const model = activeChangesModel();
  if (model) renderDiff(model);
}
/** Returns diff tree folder keys for the active Changes view. */
export function diffTreeFolderKeys(files) {
  const keys = new Set();
  for (const node of buildDiffTree(files).children) collectDiffTreeFolderKeys(node, keys);
  return keys;
}
/** Collects diff tree folder keys for dashboard presentation. */
export function collectDiffTreeFolderKeys(node, keys) {
  if (node.type === "file") return;
  keys.add(node.key);
  for (const child of node.children) collectDiffTreeFolderKeys(child, keys);
}
/** Returns expand diff tree ancestors for file for the active Changes view. */
export function expandDiffTreeAncestorsForFile(file) {
  const targetId = String(file.targetId ?? "target");
  activePageSession().collapsedDiffTreeKeys.delete(diffTargetKey(targetId));
  for (const folderPath of diffTreeAncestorPaths(file)) {
    activePageSession().collapsedDiffTreeKeys.delete(diffFolderKey(folderPath, targetId));
  }
}
/** Returns diff tree ancestor paths for the active Changes view. */
export function diffTreeAncestorPaths(file) {
  const parts = diffTreePathParts(evidenceFileDisplayPath(file));
  parts.pop();
  const paths = [];
  let current = "";
  for (const part of parts) {
    current = current ? `${current}/${part}` : part;
    paths.push(current);
  }
  return paths;
}
/** Returns diff tree path parts for the active Changes view. */
export function diffTreePathParts(path) {
  return String(path ?? "").replace(/\\/g, "/").split("/").filter(Boolean);
}
/** Returns diff folder key for the active Changes view. */
export function diffFolderKey(path, targetId = "") {
  return `folder:${targetId}:${path}`;
}
/** Returns target root key for the active Changes view. */
export function diffTargetKey(targetId) {
  return `target:${targetId}`;
}
/** Returns target-scoped folder map key for the active Changes view. */
function diffTreeFolderMapKey(targetId, path) {
  return targetPathKey(targetId, path);
}
/** Renders diff file row in the active dashboard view. */
export function renderDiffFileRow(file, selectedFile, depth = 0, label = null) {
  const selected = evidenceFileMatches(file, selectedFile);
  const displayPath = evidenceFileDisplayPath(file);
  const row = el("article", `changes-tree-file-row${selected ? " selected" : ""}`);
  row.style.setProperty("--changes-tree-depth", String(Math.max(0, depth)));
  const button = el("button", "changes-tree-file");
  button.type = "button";
  button.dataset.changesTreeFileTarget = file.targetId ?? selectedFile?.targetId ?? "";
  button.dataset.changesTreeFilePath = displayPath;
  button.setAttribute("aria-pressed", String(selected));
  button.setAttribute("aria-label", `Open changed file ${displayPath}`);
  const content = el("span", "changes-tree-file-content");
  const path = el("span", "changes-tree-file-label", label ?? displayPath);
  content.append(path);
  const meta = renderDiffFileMeta(file);
  if (meta) content.append(meta);
  const iconTone = diffFileIconTone(file);
  button.append(iconBadge("file-diff", `changes-tree-icon${iconTone ? ` changes-tree-icon-${iconTone}` : ""}`), content);
  bindChangesTreeOverflowTooltip(button, path);
  row.append(button);
  return row;
}
/** Returns the semantic icon tone for a changed file. */
export function diffFileIconTone(file) {
  const change = diffFileChangeValue(file);
  return ["modified", "created", "deleted"].includes(change) ? change : null;
}
/** Builds a file-row meta line with green +added / red -removed stats before the status. */
export function renderDiffFileMeta(file) {
  const added = Number(file?.addedLineCount) || 0;
  const removed = Number(file?.deletedLineCount) || 0;
  if (added <= 0 && removed <= 0) return null;
  const meta = el("small", "changes-tree-file-meta");
  if (added > 0) meta.append(el("span", "changes-tree-file-added", `+${added}`), " ");
  if (removed > 0) meta.append(el("span", "changes-tree-file-removed", `-${removed}`), " ");
  return meta;
}
/** Renders diff panel in the active dashboard view. */
export function renderDiffPanel(file, targetDetail) {
  const panel = el("section", "diff-empty");
  if (!file) return panel;
  const displayPath = evidenceFileDisplayPath(file);
  const diffText = file.rawPatch ?? "";
  const evidenceContext = diffEvidenceContext(file, targetDetail);
  const evidenceLens = renderDiffEvidenceLenses(evidenceContext);
  panel.className = "dashboard-file-content";
  if (diffText) {
    const [header, diff] = renderUnifiedDiffPatch(
      diffText,
      displayPath,
      evidenceContext,
      diffLineTotals([file]),
      file.diffStructure?.editRegions ?? []);
    panel.append(header);
    if (evidenceLens) panel.append(evidenceLens);
    panel.append(diff);
    const shapes = renderDiffShapeSection(file);
    if (shapes) panel.append(shapes);
    panel.append(renderRawDiffPatchDisclosure(diffText, displayPath));
    return panel;
  }
  return renderDiffFileStatus(file, "unavailable");
}
/** Renders the known file header while its patch is loading or unavailable. */
export function renderDiffFileStatus(file, status) {
  const panel = el("section", "dashboard-file-content");
  const header = el("div", "dashboard-file-content-head");
  const actions = el("div", "dashboard-file-content-actions");
  const badge = el(
    "span",
    `dashboard-change-summary-badge dashboard-file-content-status ${status}`,
    status);
  badge.setAttribute("aria-label", status);
  actions.append(badge);
  header.append(el("span", "", evidenceFileDisplayPath(file)), actions);
  panel.append(header);
  return panel;
}
/** Renders diff evidence lenses in the active dashboard view. */
export function renderDiffEvidenceLenses(context) {
  if (!context) return null;
  const lenses = el("div", "diff-evidence-lenses");
  const issueLens = renderDiffIssueEvidenceLens(context.issueItems ?? []);
  const patternLens = renderDiffPatternEvidenceLens(context.patternItems ?? context.items ?? []);
  if (issueLens) lenses.append(issueLens);
  if (patternLens) lenses.append(patternLens);
  return lenses.childElementCount ? lenses : null;
}
/** Renders diff pattern evidence lens in the active dashboard view. */
export function renderDiffPatternEvidenceLens(items) {
  if (!items.length) return null;
  const details = el("details", "diff-evidence-lens pattern");
  const summary = el("summary", "diff-evidence-lens-summary");
  const totalLocations = items.reduce((total, item) => total + item.locationCount, 0);
  const text = el("span", "diff-evidence-lens-text");
  text.append(
    el("strong", "diff-evidence-lens-title", countLabel(items.length, "transform pattern")),
  );
  summary.append(
    dashboardRowChevron(false),
    iconBadge("arrows", "diff-evidence-lens-icon insight"),
    text,
    diffEvidenceLensSummaryChips(items, totalLocations),
  );
  const body = el("div", "diff-evidence-lens-body");
  for (const item of items) body.append(renderDiffEvidenceLensRow(item));
  details.append(summary, body);
  return details;
}
/** Renders diff issue evidence lens in the active dashboard view. */
export function renderDiffIssueEvidenceLens(items) {
  if (!items.length) return null;
  const unresolved = items.reduce((total, item) => total + (item.unresolvedCount ?? 0), 0);
  const resolved = items.reduce((total, item) => total + (item.resolvedCount ?? 0), 0);
  const totalLocations = resolved + unresolved;
  const details = el("details", "diff-evidence-lens issue");
  const summary = el("summary", "diff-evidence-lens-summary");
  const text = el("span", "diff-evidence-lens-text");
  text.append(
    el("strong", "diff-evidence-lens-title", `${countLabel(totalLocations, "issue location")} observed`),
  );
  summary.append(
    dashboardRowChevron(false),
    iconBadge("metric-alert", "diff-evidence-lens-icon issue"),
    text,
    diffIssueEvidenceLensSummaryChips(resolved, unresolved, totalLocations),
  );
  const body = el("div", "diff-evidence-lens-body");
  for (const item of items) body.append(renderDiffEvidenceLensRow(item));
  details.append(summary, body);
  return details;
}
/** Renders diff evidence lens row in the active dashboard view. */
export function renderDiffEvidenceLensRow(item) {
  const row = el("div", `diff-evidence-lens-row ${item.role}`);
  row.append(el("span", "diff-evidence-lens-row-title", item.title), diffEvidenceLensChips(item));
  const action = el("a", "diff-evidence-open", "");
  action.href = item.href;
  configureDashboardActionTooltip(action, "Go to evidence");
  action.append(icon("lens"));
  action.addEventListener("click", event => event.stopPropagation());
  row.append(action);
  return row;
}
/** Returns diff evidence lens summary chips for the active Changes view. */
export function diffEvidenceLensSummaryChips(items, totalLocations) {
  const chips = el("div", "diff-evidence-lens-chips");
  const expectedCount = items.filter(item => item.role === "expected").length;
  const forbiddenCount = items.filter(item => item.role === "forbidden").length;
  if (expectedCount) chips.append(diffEvidenceChip(`${expectedCount} expected`, "success"));
  if (forbiddenCount) chips.append(diffEvidenceChip(`${forbiddenCount} forbidden`, "warning"));
  chips.append(diffEvidenceChip(countLabel(totalLocations, "location"), totalLocations ? "info" : "neutral"));
  return chips;
}
/** Returns diff issue evidence lens summary chips for the active Changes view. */
export function diffIssueEvidenceLensSummaryChips(resolved, unresolved, totalLocations) {
  const chips = el("div", "diff-evidence-lens-chips");
  if (resolved) chips.append(diffEvidenceChip(`${resolved} resolved`, "success"));
  if (unresolved) chips.append(diffEvidenceChip(`${unresolved} unresolved`, "warning"));
  chips.append(diffEvidenceChip(countLabel(totalLocations, "location"), totalLocations ? "info" : "neutral"));
  return chips;
}
/** Returns diff evidence lens chips for the active Changes view. */
export function diffEvidenceLensChips(item) {
  const chips = el("div", "diff-evidence-lens-chips");
  chips.append(
    diffEvidenceChip(item.roleLabel, item.roleTone),
    diffEvidenceChip(countLabel(item.locationCount, "location"), item.locationCount ? "info" : "neutral"),
  );
  return chips;
}
/** Returns diff evidence context for the active Changes view. */
export function diffEvidenceContext(file, targetDetail) {
  const selectedPatternId = state.diffEvidenceContext?.patternId ?? null;
  const targetId = file.targetId ?? targetDetail?.target?.targetId ?? targetDetail?.targetId;
  const displayPath = evidenceFileDisplayPath(file);
  const projectedPatterns = targetDetail?.patternEvidenceLocations
    ?? diffPatternInstanceProjections(file.patternInstances, targetId, displayPath);
  const patternItems = projectedPatterns
    .filter(row => !targetId || String(row.targetId ?? targetId) === String(targetId))
    .map(row => diffEvidenceItemFromProjection(row, targetDetail, targetId, displayPath, selectedPatternId))
    .filter(Boolean)
    .sort(diffEvidenceCompareItems);
  const issueItems = diffIssueEvidenceItems(file, targetId);
  const items = [...issueItems, ...patternItems];
  const changeFacts = Array.isArray(file?.correlatedChangeFacts)
    ? file.correlatedChangeFacts
    : Array.isArray(file?.changeFacts)
        ? file.changeFacts
        : [];
  return items.length || changeFacts.length
    ? { items, patternItems, issueItems, changeFacts }
    : null;
}
/** Projects compact changed-file pattern instances into the shared exact location shape. */
function diffPatternInstanceProjections(instances, targetId, displayPath) {
  const groups = new Map();
  for (const instance of instances ?? []) {
    if (!instance?.patternId || !instance?.instanceId) continue;
    const key = `${instance.patternId}\u001f${instance.instanceId}`;
    const group = groups.get(key) ?? {
      targetId,
      patternId: instance.patternId,
      filePath: displayPath,
      locations: [],
    };
    const lineNumber = evidencePatternPositiveNumber(instance.lineNumber);
    const side = instance.side === "old" || instance.side === "new"
      ? instance.side
      : null;
    group.locations.push({
      key,
      instanceId: instance.instanceId,
      status: instance.status,
      reason: instance.reason,
      startLineNumber: lineNumber,
      endLineNumber: lineNumber,
      forms: [instance.form].filter(Boolean),
      anchors: lineNumber && side
        ? [{
            side,
            rowKind: side === "old" ? "removed" : "added",
            startLineNumber: lineNumber,
            endLineNumber: lineNumber,
          }]
        : [],
    });
    groups.set(key, group);
  }
  return [...groups.values()];
}

/** Returns diff evidence item from projection for the active Changes view. */
export function diffEvidenceItemFromProjection(projectedFile, targetDetail, targetId, displayPath, selectedPatternId) {
  const patternId = projectedFile.patternId;
  if (!patternId) return null;
  const fileLabel = evidencePatternDisplayPath(projectedFile.filePath, targetDetail, targetId);
  if (fileLabel !== displayPath) return null;
  const selected = { targetId, patternId };
  const row = evidencePatternRow(activeChangesModel(), selected) ?? { targetId, patternId, title: patternId };
  const contractPattern = evidenceContractPattern(patternId);
  const builtIn = evidencePatternIsBuiltIn(row);
  const role = builtIn ? "built-in" : evidencePatternIsForbidden(row, contractPattern) ? "forbidden" : "expected";
  const locations = (projectedFile.locations ?? []).map(location => diffEvidenceLocationFromProjection(location));
  const statuses = new Set(locations.map(location => location.status));
  return {
    family: "pattern",
    key: patternId,
    patternId,
    targetId,
    role,
    roleLabel: role,
    roleTone: role === "built-in" ? "neutral" : role === "forbidden" ? "warning" : "success",
    title: contractPattern?.title ?? row.title ?? evidencePatternDisplayId(patternId),
    statusLabel: locations[0]?.status ?? "unverified",
    locationCount: locations.length,
    statuses,
    locations,
    href: evidenceRoute({ pattern: { targetId: "all", patternId } }),
    selected: String(patternId) === String(selectedPatternId ?? ""),
  };
}
/** Returns diff evidence location from projection for the active Changes view. */
export function diffEvidenceLocationFromProjection(projectedLocation) {
  return {
    key: projectedLocation.key ?? evidencePatternLocationKey(projectedLocation),
    instanceId: projectedLocation.instanceId,
    status: normalizePatternInstanceStatus(projectedLocation.status),
    reason: projectedLocation.reason,
    startLineNumber: evidencePatternPositiveNumber(projectedLocation.startLineNumber),
    startColumnNumber: evidencePatternPositiveNumber(projectedLocation.startColumnNumber),
    endLineNumber: evidencePatternPositiveNumber(projectedLocation.endLineNumber),
    endColumnNumber: evidencePatternPositiveNumber(projectedLocation.endColumnNumber),
    editKey: projectedLocation.editKey,
    factId: projectedLocation.factId,
    snippet: projectedLocation.snippet,
    anchors: diffEvidenceLocationAnchors(projectedLocation),
  };
}
/** Returns diff evidence compare items for the active Changes view. */
export function diffEvidenceCompareItems(left, right) {
  if (left.selected !== right.selected) return left.selected ? -1 : 1;
  const severity = item => item.statuses.has("unresolved") ? 0 : item.statuses.has("unverified") ? 1 : 2;
  const severityDelta = severity(left) - severity(right);
  if (severityDelta) return severityDelta;
  return String(left.title).localeCompare(String(right.title));
}
/** Provides diff issue evidence items for the selected file. */
export function diffIssueEvidenceItems(file, targetId) {
  const selectedIssueKey = state.evidenceIssue?.targetId === "all" || state.evidenceIssue?.targetId === targetId
    ? state.evidenceIssue?.issueKey
    : null;
  const groups = new Map();
  for (const issue of file.issueEvidence ?? []) {
    const issueKey = String(issue.key ?? "");
    if (!issueKey) continue;
    const statusValue = diffIssueEvidenceStatus(issue.status);
    const label = issue.code ?? issueKey;
    let item = groups.get(issueKey);
    if (!item) {
      item = {
        family: "issue",
        key: issueKey,
        issueKey,
        targetId,
        role: "issue",
        roleLabel: "resolved",
        roleTone: "success",
        markerTone: "success",
        markerLabel: "resolved",
        title: label,
        locationCount: 0,
        resolvedCount: 0,
        unresolvedCount: 0,
        unverifiedCount: 0,
        ambiguousCount: 0,
        locations: [],
        href: evidenceRoute({ issue: { targetId: targetId ?? "all", issueKey } }),
        selected: String(issueKey) === String(selectedIssueKey ?? ""),
      };
      groups.set(issueKey, item);
    }
    const message = label;
    item.locations.push(diffIssueEvidenceLocation(issue, file, statusValue, message));
    item.locationCount = item.locations.length;
    if (statusValue === "resolved") item.resolvedCount += 1;
    else if (statusValue === "ambiguous") item.ambiguousCount += 1;
    else if (statusValue === "unverified") item.unverifiedCount += 1;
    else item.unresolvedCount += 1;
    const markerStatus = item.unresolvedCount
      ? "unresolved"
      : item.ambiguousCount
        ? "ambiguous"
        : item.unverifiedCount
          ? "unverified"
          : "resolved";
    item.roleLabel = markerStatus;
    item.roleTone = diffIssueEvidenceStatusTone(markerStatus);
    item.markerTone = item.roleTone;
    item.markerLabel = markerStatus;
    item.issueTooltip = {
      code: label,
      status: markerStatus,
      detail: diffIssueEvidenceStatusDetail(markerStatus),
    };
    item.title = diffIssueEvidenceTitle(label, message);
  }
  return [...groups.values()].sort(diffIssueEvidenceCompareItems);
}
/** Returns diff issue evidence title for the active Changes view. */
export function diffIssueEvidenceTitle(label, message) {
  return message && message !== label ? `${label} · ${message}` : label;
}
/** Normalizes one issue status for Changes rail presentation. */
export function diffIssueEvidenceStatus(statusValue) {
  const value = norm(statusValue);
  return ["resolved", "unresolved", "unverified", "ambiguous"].includes(value)
    ? value
    : "unresolved";
}
/** Returns one issue status tone for Changes rail presentation. */
export function diffIssueEvidenceStatusTone(statusValue) {
  if (statusValue === "resolved") return "success";
  if (statusValue === "unverified") return "info";
  return "warning";
}
/** Returns one concise issue rail explanation. */
export function diffIssueEvidenceStatusDetail(statusValue) {
  if (statusValue === "resolved") return "linked to this edit";
  if (statusValue === "ambiguous") return "multiple edits may apply";
  if (statusValue === "unverified") return "not checked yet";
  return "issue remains";
}
/** Returns diff issue evidence location for the active Changes view. */
export function diffIssueEvidenceLocation(issue, file, statusValue, message) {
  const startLine = issueInlineDiffStartLine(issue);
  const endLine = issueInlineDiffEndLine(issue);
  return {
    key: evidenceIssueLocationKey(issue),
    status: statusValue,
    startLineNumber: startLine,
    endLineNumber: endLine,
    snippet: message,
    anchors: diffIssueEvidenceLocationAnchors(issue, file, startLine, endLine),
  };
}
/** Provides rendered diff anchors for an issue evidence row. */
export function diffIssueEvidenceLocationAnchors(issue, file, startLine, endLine) {
  const exact = diffIssueEvidencePatchAnchors(file.rawPatch, issue, startLine, endLine, true);
  if (exact.length) return exact;
  const hunk = diffIssueEvidencePatchAnchors(file.rawPatch, issue, startLine, endLine, false);
  if (hunk.length) return [hunk[0]];
  return diffIssueEvidenceCoordinateAnchors(issue, startLine, endLine);
}
/** Finds issue anchors by matching rendered changed lines from the patch. */
export function diffIssueEvidencePatchAnchors(diffText, issue, startLine, endLine, exactOnly) {
  const anchors = [];
  const seen = new Set();
  const hunk = issue?.hunk;
  const oldStart = evidencePatternPositiveNumber(hunk?.oldStart ?? hunk?.OldStart);
  const oldCount = Number(hunk?.oldCount ?? hunk?.OldCount ?? 0);
  const newStart = evidencePatternPositiveNumber(hunk?.newStart ?? hunk?.NewStart);
  const newCount = Number(hunk?.newCount ?? hunk?.NewCount ?? 0);
  const oldEnd = oldStart && oldCount ? oldStart + Math.max(0, oldCount - 1) : null;
  const newEnd = newStart && newCount ? newStart + Math.max(0, newCount - 1) : null;
  const start = startLine ?? null;
  const end = endLine ?? start;
  for (const line of parseUnifiedDiffPatch(diffText)) {
    if (line.kind === "added") {
      const lineNumber = evidencePatternPositiveNumber(line.newLine);
      if (!lineNumber) continue;
      const matchesExact = start && lineNumber >= start && lineNumber <= (end ?? start);
      const matchesHunk = newStart && newEnd && lineNumber >= newStart && lineNumber <= newEnd;
      if (exactOnly ? matchesExact : matchesHunk) appendDiffIssueAnchor(anchors, seen, "new", "added", lineNumber, issue);
    }
    if (line.kind === "removed") {
      const lineNumber = evidencePatternPositiveNumber(line.oldLine);
      if (!lineNumber) continue;
      const matchesExact = start && lineNumber >= start && lineNumber <= (end ?? start);
      const matchesHunk = oldStart && oldEnd && lineNumber >= oldStart && lineNumber <= oldEnd;
      if (exactOnly ? matchesExact : matchesHunk) appendDiffIssueAnchor(anchors, seen, "old", "removed", lineNumber, issue);
    }
  }
  return anchors;
}
/** Provides coordinate-only issue anchors when patch matching is unavailable. */
export function diffIssueEvidenceCoordinateAnchors(issue, startLine, endLine) {
  const anchors = [];
  const seen = new Set();
  const start = startLine ?? evidencePatternPositiveNumber(issue?.hunk?.newStart ?? issue?.hunk?.NewStart);
  if (start) appendDiffIssueAnchor(anchors, seen, "new", "added", start, issue, endLine);
  return anchors;
}
/** Appends one issue diff anchor if unique. */
export function appendDiffIssueAnchor(anchors, seen, side, rowKind, lineNumber, issue, endLine = null) {
  const key = `${side}:${rowKind}:${lineNumber}:${endLine ?? ""}`;
  if (seen.has(key)) return;
  seen.add(key);
  anchors.push({
    side,
    rowKind,
    startLineNumber: lineNumber,
    endLineNumber: endLine && endLine !== lineNumber ? endLine : undefined,
    snippet: issue?.message ?? issue?.reason ?? issue?.code,
  });
}
/** Returns diff issue evidence compare items for the active Changes view. */
export function diffIssueEvidenceCompareItems(left, right) {
  const unresolvedDelta = (right.unresolvedCount ?? 0) - (left.unresolvedCount ?? 0);
  if (unresolvedDelta) return unresolvedDelta;
  if (left.selected !== right.selected) return left.selected ? -1 : 1;
  return String(left.title).localeCompare(String(right.title));
}
/** Renders unified diff patch in the active dashboard view. */
export function renderUnifiedDiffPatch(
  diffText,
  titleText,
  evidenceContext = null,
  lineTotals = null,
  regions = []) {
  const lines = parseUnifiedDiffPatch(diffText, regions)
    .filter(isRenderedDiffLine);
  const visibleEvidenceContext = state.userPreferences.showDiffEvidence
    ? {
        ...evidenceContext,
        showFactOverlays: true,
      }
    : evidenceContext
      ? {
          ...evidenceContext,
          items: [],
          showFactOverlays: false,
        }
      : null;
  const withEvidence = Boolean(visibleEvidenceContext?.items?.length);
  const header = el("div", "dashboard-file-content-head");
  const actions = el("div", "dashboard-file-content-actions");
  const lineTotalsBadge = dashboardLineTotalsBadge(
    lineTotals,
    null);
  if (lineTotalsBadge) actions.append(lineTotalsBadge);
  header.append(el("span", "", titleText), actions);
  const withRegions = state.userPreferences.showDiffEditRegions
    && lines.some(line => line.editRegion);
  const hunk = el(
    "div",
    `dashboard-file-content-diff diff-hunk${withEvidence ? " with-evidence" : ""}${withRegions ? " with-regions" : ""}`);
  renderUnifiedDiffRows(
    hunk,
    lines,
    visibleEvidenceContext,
    { root: () => document.getElementById("diff-panel") });
  initializeDiffHorizontalPosition(hunk);
  if (withRegions) installDiffRegionInteractions(hunk);
  if (!hunk.childElementCount) hunk.append(empty("No changed lines captured in this patch."));
  return [header, hunk];
}
/** Installs delegated hover, focus, and pinned selection for one region-marked diff. */
function installDiffRegionInteractions(hunk: HTMLElement) {
  let hoveredOrdinal: string | null = null;
  let selectedOrdinal: string | null = null;
  const apply = () => {
    for (const row of hunk.querySelectorAll<HTMLElement>(".diff-edit-region")) {
      const ordinal = row.dataset.diffRegionOrdinal ?? "";
      row.classList.toggle("diff-edit-region-hovered", ordinal === hoveredOrdinal);
      row.classList.toggle("diff-edit-region-selected", ordinal === selectedOrdinal);
    }
    for (const marker of hunk.querySelectorAll<HTMLButtonElement>(".diff-line-region")) {
      marker.setAttribute(
        "aria-pressed",
        String(marker.dataset.diffRegionOrdinal === selectedOrdinal));
    }
  };
  hunk.addEventListener(virtualRowsRenderedEvent, apply);
  const markerFor = (target: EventTarget | null) =>
    target instanceof Element
      ? target.closest<HTMLButtonElement>(".diff-line-region")
      : null;
  hunk.addEventListener("pointerover", event => {
    const marker = markerFor(event.target);
    if (!marker) return;
    hoveredOrdinal = marker.dataset.diffRegionOrdinal ?? null;
    apply();
  });
  hunk.addEventListener("pointerout", event => {
    const marker = markerFor(event.target);
    if (!marker) return;
    const related = markerFor(event.relatedTarget);
    if (related?.dataset.diffRegionOrdinal === marker.dataset.diffRegionOrdinal) return;
    hoveredOrdinal = null;
    apply();
  });
  hunk.addEventListener("focusin", event => {
    const marker = markerFor(event.target);
    if (!marker) return;
    hoveredOrdinal = marker.dataset.diffRegionOrdinal ?? null;
    apply();
  });
  hunk.addEventListener("focusout", event => {
    const marker = markerFor(event.target);
    if (!marker) return;
    const related = markerFor(event.relatedTarget);
    if (related?.dataset.diffRegionOrdinal === marker.dataset.diffRegionOrdinal) return;
    hoveredOrdinal = null;
    apply();
  });
  hunk.addEventListener("click", event => {
    const marker = markerFor(event.target);
    if (!marker) return;
    event.preventDefault();
    event.stopPropagation();
    const ordinal = marker.dataset.diffRegionOrdinal ?? null;
    selectedOrdinal = selectedOrdinal === ordinal ? null : ordinal;
    apply();
  });
  hunk.addEventListener("keydown", event => {
    if (event.key !== "Escape" || selectedOrdinal === null) return;
    selectedOrdinal = null;
    apply();
  });
}
/** Renders persisted Changes preferences only while Changes owns the active page. */
function renderDiffPreferences() {
  if (state.currentView === "diff" && activeChangesModel()) {
    renderDiff(activeChangesModel());
  }
}
/** Returns diff evidence chip for the active Changes view. */
export function diffEvidenceChip(label, tone = "neutral", className = "") {
  return el("span", `diff-evidence-chip ${toneClass(tone)}${className ? ` ${className}` : ""}`, label);
}
/** Renders raw diff patch disclosure in the active dashboard view. */
export function renderRawDiffPatchDisclosure(diffText, displayPath) {
  const raw = el("pre", "dashboard-json diff-raw-patch");
  raw.textContent = diffText;
  return eventJsonDisclosure({}, diffText, raw, "Patch", `${displayPath} raw patch`);
}
/** Provides the collapsible code-shape section for one changed diff file or region selection. */
export function renderDiffShapeSection(file, editRegions = null) {
  const pairs = diffShapePresentation(file, editRegions);
  if (!pairs.length) return null;
  const list = el("div", "code-shape-card-list");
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
      "panel-subsection-list code-shape-card-region diff-shape-region");
    group.append(...cards);
    list.append(group);
  }
  if (!list.childElementCount) return null;
  return renderDiffDisclosure(
    "Code shapes",
    list,
    "diff-shape-section",
    "diff-shape-body");
}
/** Resolves file-level or region-scoped shape pairs to their response-local shape sets. */
export function diffShapePresentation(file, editRegions = null) {
  const detail = file?.diffStructure;
  const sets = new Map((detail?.shapeSets ?? []).map(set => [
    set.id,
    { language: set.language, shapes: set.shapes ?? [] },
  ]));
  const sourcePairs = editRegions === null
    ? detail?.shapePairs ?? []
    : aggregateDiffShapeRegionPairs(editRegions);
  return sourcePairs.map(pair => ({
    before: sets.get(pair.beforeShapeSetId) ?? null,
    after: sets.get(pair.afterShapeSetId) ?? null,
    occurrenceCount: Number(pair.occurrenceCount) || 0,
  }));
}
/** Aggregates selected edit-region shape references without widening to the whole file. */
export function aggregateDiffShapeRegionPairs(editRegions) {
  const pairs = new Map();
  for (const region of editRegions ?? []) {
    const beforeShapeSetId = region?.beforeShapeSetId ?? null;
    const afterShapeSetId = region?.afterShapeSetId ?? null;
    if (!beforeShapeSetId && !afterShapeSetId) continue;
    const key = `${beforeShapeSetId ?? ""}\u001f${afterShapeSetId ?? ""}`;
    const pair = pairs.get(key) ?? {
      beforeShapeSetId,
      afterShapeSetId,
      occurrenceCount: 0,
    };
    pair.occurrenceCount++;
    pairs.set(key, pair);
  }
  return [...pairs.values()];
}
/** Creates one collapsed diff disclosure using the shared dashboard behavior. */
export function renderDiffDisclosure(label, content, sectionClass = "", bodyClass = "") {
  return dashboardDisclosure(label, content, sectionClass, bodyClass);
}
/** Updates diff filter for the active dashboard view. */
export function setDiffFilter(name, value) {
  if (name === "target") state.diffTargetFilter = value || "all";
  if (name === "change") state.diffChangeFilter = value || "all";
  if (name === "evidence") state.diffEvidenceFilter = value || "all";
  if (name === "search") state.diffSearch = String(value ?? "").toLowerCase();
  state.diffSelectedFile = null;
  state.diffEvidenceContext = null;
  activePageSession().collapsedDiffTreeKeys.clear();
  history.replaceState(null, "", diffRoute());
  if (activeChangesModel()) renderDiff(activeChangesModel());
}

/** Resets Changes filters, tree navigation, and selected-file detail. */
export function resetChangesPanel(): void {
  state.diffTargetFilter = "all";
  state.diffChangeFilter = "all";
  state.diffEvidenceFilter = "all";
  state.diffSearch = "";
  state.diffSelectedFile = null;
  state.diffEvidenceContext = null;
  state.activePage?.clearDetails();
  const session = activePageSession();
  session.changedFileLoadingTokens.clear();
  session.collapsedDiffTreeKeys.clear();
  history.replaceState(null, "", diffRoute());
  if (activeChangesModel()) renderDiff(activeChangesModel());
}
/** Applies diff route params to active page state. */
export function applyDiffRouteParams(params) {
  const previousSelection = state.diffSelectedFile;
  const targetId = params.get("target");
  const scopedTargetId = targetId && targetId !== "all" ? targetId : null;
  const fileTargetId = params.get("fileTarget") || scopedTargetId;
  const filePath = params.get("file");
  state.diffTargetFilter = targetId || "all";
  state.diffChangeFilter = params.get("change") || "all";
  state.diffEvidenceFilter = params.get("evidence") || "all";
  state.diffSearch = String(params.get("q") ?? "").toLowerCase();
  const returnTarget = params.get("returnTarget");
  const returnPattern = params.get("returnPattern");
  state.diffEvidenceContext = params.get("from") === "evidence-pattern" && returnTarget && returnPattern
    ? { targetId: returnTarget, patternId: returnPattern }
    : null;
  state.diffSelectedFile = fileTargetId && filePath ? { targetId: fileTargetId, filePath } : null;
  if (state.activePage) {
    const session = activePageSession();
    const selectionChanged = !previousSelection || !state.diffSelectedFile
      ? previousSelection !== state.diffSelectedFile
      : !evidenceFileMatches(previousSelection, state.diffSelectedFile);
    if (selectionChanged) {
      state.activePage.clearDetails();
      session.changedFileLoadingTokens.clear();
    }
    session.collapsedDiffTreeKeys.clear();
    if (state.diffSelectedFile) {
      expandDiffTreeAncestorsForFile(state.diffSelectedFile);
    }
  }
  if (state.diffSelectedFile) {
    replaceDiffRouteIfChanged();
  }
}
/** Returns reset diff split for the active Changes view. */
export function resetDiffSplit() {
  diffBodyElement()?.style.removeProperty("--changes-tree-width");
  updateDiffResizerA11y();
}
