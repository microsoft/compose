////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review_iteration.ts
//
//  Abstract:
//      Shared iteration configuration for Run and review-feedback submission.
//

import {
  createDashboardAgentOptionControls,
  loadDashboardAgentOptions,
} from "../agent_options";
import { DashboardApiError,deleteJson,getJson,postActionJson,scopedApiPath } from "../infrastructure/api";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { targetPathKey } from "../infrastructure/identities";
import { el } from "../ui/dom";
import { uniqueValues } from "../ui/format";
import { icon } from "../ui/icons";
import { progressRoute } from "../routes";
import { activePageSession,state } from "../state";
import { confirmDashboardAction,dashboardAdvancedOptions,dashboardChoiceControl,dashboardContextOption,dashboardOverlayMessage,showDashboardActionError } from "../ui/dashboard";
import type {
  DashboardAgentOptionsSelection,
  TransformContractResponse,
  TransformReviewDecisionList,
  TransformReviewDecisionView,
  TransformReviewFindingTree,
  TransformReviewIterationStart,
  TransformReviewValidationFinding,
  TransformReviewValidationTargetSummary,
  TransformStatusSnapshot,
} from "../types";
import {
  reviewActionsUnavailableReason,
  reviewDecisionsRoute,
} from "./review_decisions";
import type { ReviewPage } from "./review";
import { createTargetSelectionEditor, type TargetSelectorResolution } from "./target_selection";
import {
  dashboardOverlayField,
  dashboardOverlayPanel,
  dashboardRowChevron,
  installDashboardPackedTiles,
  shouldHideSingleTarget,
} from "./view_shared";

/** Feedback-package editor retained only for one configuration surface lifetime. */
interface ReviewFeedbackPackageEditor {
  element: HTMLElement;
  selectedScopeKeys(): string[];
}

/** Synchronization callbacks for one feedback-package editor. */
interface ReviewFeedbackPackageEditorOptions {
  hideSingleTarget?: boolean;
  onSelectionChange?: (
    packages: TransformReviewDecisionView[],
    selectedGroupCount: number,
    groupCount: number) => void;
}

/** Inputs controlling the review toolbar's Submit presentation. */
export interface ReviewIterationActionOptions {
  decisionsEnabled: boolean;
  hasFeedback: boolean;
  activeTargetCount: number;
  hasOpenFeedbackEditor: boolean;
  starting: boolean;
  clearing: boolean;
}

/** Pure Submit availability and tooltip projection. */
export function reviewIterationActionPresentation(
  options: ReviewIterationActionOptions): { canStart: boolean; title: string } {
  const unavailableReason = reviewActionsUnavailableReason(options.decisionsEnabled);
  const canStart = !unavailableReason
    && options.hasFeedback
    && options.activeTargetCount === 0
    && !options.hasOpenFeedbackEditor
    && !options.starting
    && !options.clearing;
  const title = options.starting
    ? "Starting next iteration"
    : unavailableReason
      ?? (options.activeTargetCount > 0
        ? "A transform iteration is already running"
        : options.hasOpenFeedbackEditor
          ? "Save or cancel your feedback edit before submitting"
          : !options.hasFeedback
            ? "No review feedback to submit"
            : "Submit feedback for the next iteration");
  return { canStart, title };
}

/** One selectable feedback message and every context where it applies. */
interface ReviewFeedbackGroup {
  key: string;
  feedback: string;
  decisions: TransformReviewDecisionView[];
  files: ReviewFeedbackFile[];
  validations: ReviewFeedbackValidationContext[];
}

/** Distinct target/file context shown for one saved feedback package. */
interface ReviewFeedbackFile {
  key: string;
  targetId: string;
  file: string;
}

/** One validation target represented by a grouped feedback message. */
interface ReviewFeedbackValidationContext extends TransformReviewValidationTargetSummary {
  validationId: string;
}

/** Filters which review feedback kind the iteration modal currently displays. */
type ReviewFeedbackTypeFilter = "all" | "changes" | "validations";

/** Feedback and context composition used by the iteration modal. */
interface IterationConfigurationEditor {
  feedback: HTMLElement | null;
  context: HTMLElement;
  guidance: HTMLElement;
  targets: HTMLElement;
  selectionBadge: HTMLElement;
  canStart(): boolean;
  startDisabledReason(): string;
  guidanceValue(): string;
  initialContextKinds(): string[];
  selectedScopeKeys(): string[];
  selectedTargetIds(): string[];
}

/** Maps the iteration modal's included-context checkboxes to their server context kind values. */
const iterationContextKinds = {
  issues: "issue-findings",
  patterns: "pattern-findings",
  validations: "validation-results",
} as const;
/** Server-recognized kind of context included when starting a transform iteration. */
type IterationContextKind = typeof iterationContextKinds[keyof typeof iterationContextKinds];
/** Section heading for the feedback-to-address list in the iteration modal. */
export const iterationFeedbackLabel = "Feedback to address";
/** Section heading for the included-context selection in the iteration modal. */
export const iterationContextLabel = "Included context";
/** Section heading for the optional free-text guidance field in the iteration modal. */
export const iterationGuidanceLabel = "Additional guidance (optional)";

/** Maximum characters of feedback text shown before compaction. */
const iterationFeedbackDisplayCharacterLimit = 1024;

/** Bounds feedback text independently of the visual line clamp. */
function compactIterationFeedback(value: string): string {
  const characters = [...value];
  if (characters.length <= iterationFeedbackDisplayCharacterLimit) return value;
  return `${characters.slice(0, iterationFeedbackDisplayCharacterLimit - 1).join("").trimEnd()}…`;
}

/** Creates global package selection with a read-only target-specific view. */
function createReviewFeedbackPackageEditor(
  decisions: TransformReviewDecisionList,
  findings: TransformReviewFindingTree,
  options: ReviewFeedbackPackageEditorOptions = {}): ReviewFeedbackPackageEditor {
  const groups = createReviewFeedbackGroups(decisions, findings);
  const selected = new Set(groups.map(group => group.key));
  const expanded = new Set<string>();
  let searchQuery = "";
  let appliedSearchQuery = "";
  let typeFilter: ReviewFeedbackTypeFilter = "all";
  const element = el(
    "section",
    "dashboard-overlay-list-panel review-submit-packages");
  const searchToolbar = el(
    "div",
    "dashboard-overlay-toolbar");
  const search = el(
    "div",
    "dashboard-overlay-search");
  const searchInput = el(
    "input",
    "dashboard-overlay-search-input") as HTMLInputElement;
  searchInput.type = "search";
  searchInput.placeholder = "Search feedback…";
  searchInput.setAttribute("aria-label", "Search feedback");
  search.append(icon("lens"), searchInput);
  const typeOptions: Array<[ReviewFeedbackTypeFilter, string]> = [
    ["all", "All types"],
    ["changes", "Changes"],
    ["validations", "Validations"],
  ];
  const typeFilterChoice = dashboardChoiceControl(
    "Feedback type",
    typeOptions.map(([value, label]) => ({ value, label })),
    typeFilter,
    value => {
      typeFilter = value as ReviewFeedbackTypeFilter;
      renderPackages();
      searchInput.focus();
    },
    {
      standardButton: true,
      hideLabel: true,
      ariaLabel: "Filter feedback by type",
    });
  const typeFilterControl = typeFilterChoice.element;
  typeFilterControl.classList.add("review-feedback-type-filter");
  typeFilterControl.querySelector(".dashboard-select-menu")
    ?.classList.add("review-feedback-type-filter-menu");
  const collapseFeedback = el(
    "button",
    "dashboard-button dashboard-icon-button dashboard-overlay-icon-button") as HTMLButtonElement;
  collapseFeedback.type = "button";
  collapseFeedback.title = "Collapse expanded feedback";
  collapseFeedback.setAttribute("aria-label", collapseFeedback.title);
  collapseFeedback.append(icon("minimize-2"));
  collapseFeedback.disabled = true;
  collapseFeedback.addEventListener("click", () => {
    expanded.clear();
    renderPackages();
  });
  searchToolbar.append(search, typeFilterControl, collapseFeedback);
  const activeFilterRow = el(
    "div",
    "dashboard-overlay-active-filter-row");
  const activeFilter = el(
    "button",
    "chip dashboard-filter-chip dashboard-overlay-active-filter") as HTMLButtonElement;
  activeFilter.type = "button";
  const activeFilterText = el("span", "dashboard-filter-chip-text");
  activeFilter.append(
    activeFilterText,
    icon("x", "dashboard-filter-chip-close"));
  const typeActiveFilter = el(
    "button",
    "chip dashboard-filter-chip dashboard-overlay-active-filter") as HTMLButtonElement;
  typeActiveFilter.type = "button";
  const typeActiveFilterText = el("span", "dashboard-filter-chip-text");
  typeActiveFilter.append(
    typeActiveFilterText,
    icon("x", "dashboard-filter-chip-close"));
  typeActiveFilter.addEventListener("click", () => {
    typeFilter = "all";
    typeFilterChoice.setOptions(
      typeOptions.map(([value, label]) => ({ value, label })),
      typeFilter);
    renderPackages();
    searchInput.focus();
  });
  activeFilterRow.append(activeFilter, typeActiveFilter);
  activeFilterRow.hidden = true;
  const list = el(
    "div",
    "panel-subsection-list dashboard-overlay-list review-submit-package-list dashboard-overlay-scroll-host");
  element.append(searchToolbar, activeFilterRow, list);
  const selectedPackages = () => groups
    .filter(group => selected.has(group.key))
    .flatMap(group => group.decisions);
  const renderPackages = () => {
    const currentSelection = selectedPackages();
    const normalizedSearch = (searchQuery || appliedSearchQuery).trim().toLowerCase();
    const visibleGroups = groups.filter(group =>
      (!normalizedSearch || group.feedback.toLowerCase().includes(normalizedSearch))
      && (typeFilter === "all"
        || (typeFilter === "changes" && group.files.length > 0)
        || (typeFilter === "validations" && group.validations.length > 0)));
    const typeFilterOption = typeOptions.find(([value]) => value === typeFilter);
    activeFilterRow.hidden = !appliedSearchQuery && typeFilter === "all";
    activeFilter.hidden = !appliedSearchQuery;
    typeActiveFilter.hidden = typeFilter === "all";
    activeFilterText.textContent = appliedSearchQuery
      ? `Feedback: ${appliedSearchQuery}`
      : "";
    typeActiveFilterText.textContent = typeFilterOption
      ? `Type: ${typeFilterOption[1]}`
      : "";
    activeFilter.setAttribute(
      "aria-label",
      appliedSearchQuery
        ? `Clear feedback filter ${appliedSearchQuery}`
        : "Clear feedback filter");
    typeActiveFilter.setAttribute(
      "aria-label",
      typeFilterOption
        ? `Clear feedback type filter ${typeFilterOption[1]}`
        : "Clear feedback type filter");
    collapseFeedback.disabled = expanded.size === 0;
    list.replaceChildren(...visibleGroups.map(group => {
      const included = selected.has(group.key);
      const row = el(
        "details",
        `panel-subsection-item review-submit-package${included ? "" : " excluded"}`) as HTMLDetailsElement;
      row.open = expanded.has(group.key);
      row.addEventListener("toggle", () => {
        if (row.open) expanded.add(group.key);
        else expanded.delete(group.key);
        collapseFeedback.disabled = expanded.size === 0;
      });
      const rowHead = el("summary", "review-submit-package-head");
      const toggle = el(
        "input",
        "dashboard-overlay-toggle") as HTMLInputElement;
      toggle.type = "checkbox";
      toggle.checked = included;
      toggle.setAttribute("aria-label", `${included ? "Exclude" : "Include"} feedback: ${group.feedback}`);
      toggle.addEventListener("click", event => event.stopPropagation());
      toggle.addEventListener("change", () => {
        if (toggle.checked) selected.add(group.key);
        else {
          selected.delete(group.key);
          expanded.delete(group.key);
        }
        renderPackages();
      });
      const rowChevron = dashboardRowChevron(false);
      rowHead.append(toggle);
      const feedbackDescription = el(
        "strong",
        "review-feedback-description",
        compactIterationFeedback(group.feedback));
      rowHead.append(
        feedbackDescription,
        rowChevron);
      row.append(
        rowHead,
        renderReviewFeedbackGroupBody(group, options.hideSingleTarget));
      return row;
    }));
    if (visibleGroups.length === 0) {
      list.append(el(
        "p",
        "review-submit-package-empty",
        groups.length === 0
          ? "No feedback packages are available."
          : typeFilter === "all"
            ? "No feedback matches this search."
            : "No feedback matches these filters."));
    }
    options.onSelectionChange?.(currentSelection, selected.size, groups.length);
  };
  searchInput.addEventListener("input", () => {
    if (searchInput.value && appliedSearchQuery) appliedSearchQuery = "";
    searchQuery = searchInput.value;
    renderPackages();
  });
  searchInput.addEventListener("keydown", event => {
    if (event.key !== "Enter") return;
    event.preventDefault();
    event.stopPropagation();
    const query = searchInput.value.trim();
    if (!query) return;
    appliedSearchQuery = query;
    searchQuery = "";
    searchInput.value = "";
    renderPackages();
  });
  activeFilter.addEventListener("click", () => {
    appliedSearchQuery = "";
    searchQuery = "";
    searchInput.value = "";
    renderPackages();
    searchInput.focus();
  });
  renderPackages();
  return {
    element,
    selectedScopeKeys: () => selectedPackages().map(decision => decision.scopeKey),
  };
}

/** Groups explicit requested feedback by its normalized saved message. */
function createReviewFeedbackGroups(
  decisions: TransformReviewDecisionList,
  findings: TransformReviewFindingTree): ReviewFeedbackGroup[] {
  const groups = new Map<string, ReviewFeedbackGroup>();
  for (const decision of decisions.decisions.filter(item =>
    item.decision === "changes-requested")) {
    const feedback = iterationFeedbackDisplayText(decision.feedback);
    const key = feedback || decision.scopeKey;
    const group = groups.get(key) ?? {
      key,
      feedback: feedback || "No feedback text was saved.",
      decisions: [],
      files: [],
      validations: [],
    };
    group.decisions.push(decision);
    for (const file of reviewDecisionFiles(decision)) {
      if (!group.files.some(item => item.key === file.key)) {
        group.files.push(file);
      }
    }
    for (const validation of reviewDecisionValidations(decision, findings)) {
      if (!group.validations.some(item => item.scopeKey === validation.scopeKey)) {
        group.validations.push(validation);
      }
    }
    groups.set(key, group);
  }
  return [...groups.values()];
}

/** Describes the saved feedback footprint without exposing configuration details. */
function reviewIterationConfirmationDetail(
  decisions: TransformReviewDecisionList,
  findings: TransformReviewFindingTree): string {
  const groups = createReviewFeedbackGroups(decisions, findings);
  const fileCount = new Set(groups.flatMap(group =>
    group.files.map(file => file.key))).size;
  const targetCount = new Set(decisions.requestedTargetIds).size;
  const hideTarget = shouldHideSingleTarget();
  const scope = [];
  if (fileCount > 0) scope.push(`${fileCount} ${fileCount === 1 ? "file" : "files"}`);
  if (!hideTarget && targetCount > 0) {
    scope.push(`${targetCount} ${targetCount === 1 ? "target" : "targets"}`);
  }
  return "This will start the next iteration to address your feedback"
    + `${scope.length ? ` across ${scope.join(" and ")}` : ""}. `
    + `You can use advanced options to adjust feedback and context, ${hideTarget ? "" : "select targets, "}or provide additional guidance.`;
}

/** Normalizes saved feedback for compact sentence-style presentation only. */
function iterationFeedbackDisplayText(value: unknown): string {
  const feedback = String(value ?? "").trim();
  if (!feedback) return "";
  const sentence = `${feedback[0].toUpperCase()}${feedback.slice(1)}`;
  return /[.!?…]$/.test(sentence) ? sentence : `${sentence}.`;
}

/** Resolves server-projected target/file context for one explicit feedback decision. */
function reviewDecisionFiles(
  decision: TransformReviewDecisionView): ReviewFeedbackFile[] {
  return decision.files.map(file => ({
    key: targetPathKey(file.targetId, file.file),
    targetId: file.targetId,
    file: file.file,
  }));
}

/** Resolves validation targets covered by one explicit feedback decision. */
function reviewDecisionValidations(
  decision: TransformReviewDecisionView,
  findings: TransformReviewFindingTree): ReviewFeedbackValidationContext[] {
  if (decision.scopeKind === "validation") {
    const validation = findings.validations.find(item =>
      item.scopeKey === decision.scopeKey);
    return validation
      ? validation.groups.length > 0
        ? validation.groups.flatMap(group =>
            validationGroupFeedbackContexts(validation.validationId, group))
        : validationDirectFeedbackContexts(validation)
      : [];
  }
  if (decision.scopeKind === "validation-group") {
    for (const validation of findings.validations) {
      const group = validation.groups.find(item =>
        item.scopeKey === decision.scopeKey);
      if (group) {
        return validationGroupFeedbackContexts(validation.validationId, group);
      }
    }
  }
  if (decision.scopeKind === "validation-target") {
    const validationKey = decision.ancestors.find(ancestor =>
      ancestor.scopeKind === "validation")?.scopeKey;
    const groupKey = decision.ancestors.find(ancestor =>
      ancestor.scopeKind === "validation-group")?.scopeKey;
    const validation = findings.validations.find(item =>
      item.scopeKey === validationKey);
    const group = validation?.groups.find(item =>
      item.scopeKey === groupKey);
    const status = group?.status ?? validation?.directStatus;
    if (!validation || !status) return [];
    return decision.targetIds.map(targetId => ({
      scopeKey: decision.scopeKey,
      targetId,
      status: status === "missing" ? "missing" : "failed",
      exitCode: group?.exitCode ?? validation.directExitCode,
      validationId: validation.validationId,
    }));
  }
  return [];
}

/** Builds lightweight validation context without eagerly loading target detail. */
function validationGroupFeedbackContexts(
  validationId: string,
  group: TransformReviewValidationFinding["groups"][number]):
  ReviewFeedbackValidationContext[] {
  return group.targetIds.map(targetId => ({
    scopeKey: `${group.scopeKey}:${targetId}`,
    targetId,
    status: group.status === "missing" ? "missing" : "failed",
    exitCode: group.exitCode,
    validationId,
  }));
}

/** Builds lightweight validation context for one direct singleton result bucket. */
function validationDirectFeedbackContexts(
  validation: TransformReviewValidationFinding):
  ReviewFeedbackValidationContext[] {
  return (validation.directTargetIds ?? []).map(targetId => ({
    scopeKey: `${validation.scopeKey}:${targetId}`,
    targetId,
    status: validation.directStatus === "missing" ? "missing" : "failed",
    exitCode: validation.directExitCode,
    validationId: validation.validationId,
  }));
}

/** One feedback file path split into its display form and path segments. */
interface FeedbackPathEntry {
  displayPath: string;
  segments: string[];
}

/** One compacted tile of grouped feedback paths sharing a common prefix. */
interface FeedbackPathGroup {
  label: string;
  paths: string[];
}

/** Splits a large path group until each tile remains compact enough to scan. */
function splitFeedbackPathGroup(
  prefix: string[],
  entries: FeedbackPathEntry[],
  depth: number): FeedbackPathGroup[] {
  if (entries.length <= 10 || depth >= 3) {
    return [{
      label: prefix.join("/"),
      paths: entries.map(entry =>
        entry.segments.slice(depth).join("/") || entry.displayPath),
    }];
  }
  const direct: FeedbackPathEntry[] = [];
  const descendants = new Map<string, FeedbackPathEntry[]>();
  for (const entry of entries) {
    if (entry.segments.length <= depth + 1) {
      direct.push(entry);
      continue;
    }
    const segment = entry.segments[depth];
    const group = descendants.get(segment) ?? [];
    group.push(entry);
    descendants.set(segment, group);
  }
  if (descendants.size === 0) {
    return [{
      label: prefix.join("/"),
      paths: entries.map(entry =>
        entry.segments.slice(depth).join("/") || entry.displayPath),
    }];
  }
  const groups: FeedbackPathGroup[] = direct.length > 0
    ? [{
      label: prefix.join("/"),
      paths: direct.map(entry =>
        entry.segments.slice(depth).join("/") || entry.displayPath),
    }]
    : [];
  for (const [segment, childEntries] of [...descendants]
    .sort(([left], [right]) => left.localeCompare(right))) {
    groups.push(...splitFeedbackPathGroup(
      [...prefix, segment],
      childEntries,
      depth + 1));
  }
  return groups;
}

/** Creates one context tree using the shared tile primitives. */
function feedbackPathTree(label: string, paths: string[]): HTMLElement {
  const tree = el("div", "dashboard-context-subtree");
  tree.append(el("strong", "dashboard-context-tile-label", label));
  const children = el("div", "dashboard-context-tree");
  for (const pathValue of paths) {
    const row = el("div", "dashboard-context-tree-item");
    row.append(el("code", "dashboard-context-tree-path", pathValue));
    children.append(row);
  }
  tree.append(children);
  return tree;
}

/** Groups one hidden target's files into natural path-rooted context tiles. */
function renderSingleTargetFeedbackPaths(files: string[]): HTMLElement[] {
  const entries = [...new Set(files)].map(displayPath => ({
    displayPath,
    segments: displayPath.replaceAll("\\", "/").split("/").filter(Boolean),
  })).sort((left, right) => left.displayPath.localeCompare(right.displayPath));
  const rootFiles = entries.filter(entry => entry.segments.length <= 1);
  const directoryEntries = new Map<string, FeedbackPathEntry[]>();
  for (const entry of entries.filter(item => item.segments.length > 1)) {
    const root = entry.segments[0];
    const group = directoryEntries.get(root) ?? [];
    group.push(entry);
    directoryEntries.set(root, group);
  }
  const tiles: HTMLElement[] = [];
  if (rootFiles.length > 0) {
    const tile = el(
      "section",
      "dashboard-context-tile dashboard-context-tile-flat");
    const children = el("div", "dashboard-context-tree");
    for (const entry of rootFiles) {
      const row = el("div", "dashboard-context-tree-item");
      row.append(el("code", "dashboard-context-tree-path", entry.displayPath));
      children.append(row);
    }
    tile.append(children);
    tiles.push(tile);
  }
  const sparseGroups: FeedbackPathGroup[] = [];
  for (const [root, groupEntries] of [...directoryEntries]
    .sort(([left], [right]) => left.localeCompare(right))) {
    const groups = splitFeedbackPathGroup([root], groupEntries, 1);
    for (const group of groups) {
      if (group.paths.length === 1) {
        sparseGroups.push(group);
        continue;
      }
      const tile = el("section", "dashboard-context-tile");
      tile.append(feedbackPathTree(group.label, group.paths));
      tiles.push(tile);
    }
  }
  if (sparseGroups.length > 0) {
    const tile = el(
      "section",
      "dashboard-context-tile dashboard-context-tile-multi-root");
    tile.append(...sparseGroups.map(group =>
      feedbackPathTree(group.label, group.paths)));
    tiles.push(tile);
  }
  return tiles;
}

/** Renders code locations and validation findings as target-rooted trees. */
function renderReviewFeedbackGroupBody(
  group: ReviewFeedbackGroup,
  hideSingleTarget = false): HTMLElement {
  const body = el(
    "div",
    "dashboard-context-tiles review-submit-package-body");
  const targetIds = uniqueValues(group.files.map(file => file.targetId));
  if (hideSingleTarget && targetIds.length === 1) {
    body.append(...renderSingleTargetFeedbackPaths(
      group.files
        .filter(file => file.targetId === targetIds[0])
        .map(file => file.file)));
  }
  else {
    body.append(...targetIds.map(targetId => {
    const hasTarget = targetId.trim().length > 0;
    const target = el(
      "section",
      `dashboard-context-tile${hasTarget
        ? ""
        : " dashboard-context-tile-targetless"}`);
    if (hasTarget) {
      target.append(el("strong", "dashboard-context-tile-label", targetId));
    }
    const children = el("div", "dashboard-context-tree");
    const files = new Set<string>();
    for (const file of group.files.filter(item => item.targetId === targetId)) {
      files.add(file.file);
    }
    for (const file of files) {
      const row = el("div", "dashboard-context-tree-item");
      const path = el("code", "dashboard-context-tree-path", file);
      row.append(path);
      children.append(row);
    }
    target.append(children);
    return target;
    }));
  }
  if (group.validations.length > 0) {
    const validationTargetIds = uniqueValues(
      group.validations.map(validation => validation.targetId));
    body.append(...validationTargetIds.map(targetId => {
      const hasTarget = targetId.trim().length > 0;
      const hideTargetRoot = hasTarget && hideSingleTarget;
      const target = el(
        "section",
        `dashboard-context-tile${hasTarget
          ? hideTargetRoot ? " dashboard-context-tile-flat" : ""
          : " dashboard-context-tile-targetless"}`);
      if (hasTarget && !hideTargetRoot) {
        target.append(el("strong", "dashboard-context-tile-label", targetId));
      }
      const children = el("div", "dashboard-context-tree");
      for (const validation of group.validations.filter(item =>
        item.targetId === targetId)) {
        const row = el(
          "div",
          "dashboard-context-tree-item dashboard-context-tree-item-with-icon");
        row.append(icon(
          "terminal",
          `dashboard-context-status-icon ${validation.status}`));
        row.append(el(
          "span",
          "dashboard-context-status-text",
          `Validation ${validation.validationId} ${validation.status}`));
        children.append(row);
      }
      target.append(children);
      return target;
    }));
  }
  installDashboardPackedTiles(body);
  return body;
}

/** Creates iteration configuration, optionally constrained by selected review feedback. */
export function createIterationConfigurationEditor(
  decisions: TransformReviewDecisionList | null,
  findings: TransformReviewFindingTree | null,
  catalogTargetIds: string[],
  hasContract: boolean): IterationConfigurationEditor {
  let selectedPackages: TransformReviewDecisionView[] = [];
  let selectedFeedbackGroupCount = 0;
  let feedbackGroupCount = 0;
  const excludedContextKinds = new Set<IterationContextKind>();
  const context = el(
    "div",
    "dashboard-overlay-option-grid");
  const guidance = el("textarea", "iteration-guidance-textarea") as HTMLTextAreaElement;
  guidance.rows = 2;
  guidance.setAttribute("aria-label", iterationGuidanceLabel);
  guidance.placeholder =
    "Add constraints, priorities, or other instructions. Applies to this iteration only.";
  const selectionBadge = el("span", "count-badge iteration-config-selection-badge");
  const targets = createTargetSelectionEditor({
    title: "Targets to transform",
    targetIds: catalogTargetIds,
    requiredTargetIds: decisions && findings ? [] : undefined,
    resolveSelector: selector => postActionJson<TargetSelectorResolution>(
      scopedApiPath(decisions ? "review/targets/resolve" : "iteration/targets/resolve"),
      decisions ? "resolve-review-targets" : "resolve-transform-targets",
      {
        ...(decisions ? {
          sourceIterationId: decisions.sourceIterationId,
          reviewRevision: decisions.reviewRevision,
          findingsRevision: decisions.findingsRevision,
          expectedDecisionRevision: decisions.decisionRevision,
          selectedScopeKeys: packages?.selectedScopeKeys() ?? [],
        } : {}),
        targetSelector: selector,
      }),
  });
  const resizeGuidance = () => {
    guidance.style.height = "auto";
    guidance.style.height = `${Math.min(guidance.scrollHeight, 180)}px`;
  };
  guidance.addEventListener("input", resizeGuidance);
  requestAnimationFrame(resizeGuidance);
  const contextRow = (
    kind: IterationContextKind | null,
    label: string,
    status: string,
    locked = false,
    available = true): HTMLElement => dashboardContextOption(
      label, status, kind === null || !excludedContextKinds.has(kind),
      locked || kind === null ? undefined : included => {
        if (included) excludedContextKinds.delete(kind);
        else excludedContextKinds.add(kind);
        renderContext();
      }, available);
  const renderSelectionBadge = () => {
    selectionBadge.textContent =
      `${selectedFeedbackGroupCount} of ${feedbackGroupCount} selected`;
    selectionBadge.classList.toggle(
      "warning",
      selectedFeedbackGroupCount === 0 && feedbackGroupCount > 0);
  };
  const renderContext = () => {
    const requiresValidation = selectedPackages.some(decision =>
      decision.scopeKind.startsWith("validation"));
    if (requiresValidation) excludedContextKinds.delete(iterationContextKinds.validations);
    context.replaceChildren(
      contextRow(null, "Transform contract", hasContract ? "Required" : "None", true, hasContract),
      contextRow(
        iterationContextKinds.issues,
        "Issue findings",
        "Optional"),
      contextRow(
        iterationContextKinds.patterns,
        "Pattern findings",
        "Optional"),
      contextRow(
        iterationContextKinds.validations,
        "Validation results",
        requiresValidation
          ? "Required by feedback"
          : "Optional",
        requiresValidation));
  };
  const packages = decisions && findings ? createReviewFeedbackPackageEditor(decisions, findings, {
    hideSingleTarget: shouldHideSingleTarget(),
    onSelectionChange: (next, selectedCount, totalCount) => {
      selectedPackages = next;
      selectedFeedbackGroupCount = selectedCount;
      feedbackGroupCount = totalCount;
      targets.setRequiredTargetIds(next.flatMap(decision => decision.targetIds));
      renderSelectionBadge();
      renderContext();
    },
  }) : null;
  if (!packages) {
    renderContext();
  }
  return {
    feedback: packages?.element ?? null,
    context,
    guidance,
    targets: targets.element,
    selectionBadge,
    canStart: () =>
      (packages === null || packages.selectedScopeKeys().length > 0)
      && targets.selectedTargetIds().length > 0,
    startDisabledReason: () => {
      if (packages && packages.selectedScopeKeys().length === 0) {
        return "Select at least one feedback entry to start an iteration";
      }
      return catalogTargetIds.length === 0
        ? "No targets are available to transform"
        : "Select at least one target to start an iteration";
    },
    guidanceValue: () => guidance.value.trim(),
    initialContextKinds: () => Object.values(iterationContextKinds)
      .filter(kind => !excludedContextKinds.has(kind)),
    selectedScopeKeys: () => packages?.selectedScopeKeys() ?? [],
    selectedTargetIds: targets.selectedTargetIds,
  };
}

/** Explicit choices returned only after Start iteration is confirmed. */
export interface IterationConfigurationSelection {
  agentOptions: DashboardAgentOptionsSelection;
  guidance: string;
  initialContextKinds: string[];
  selectedScopeKeys: string[];
  selectedTargetIds: string[];
  expectedContractDigest?: string;
}

/** Shares Run and Submit controls while keeping feedback out of ordinary runs. */
export async function showIterationConfigurationDialog(
  review: { decisions: TransformReviewDecisionList; findings: TransformReviewFindingTree } | null = null,
  isCurrent: () => boolean = () => true,
  submit?: (selection: IterationConfigurationSelection) => Promise<void>): Promise<IterationConfigurationSelection | null> {
  /** Loads and validates options without starting work. */
  async function loadConfiguration() {
    const result = await Promise.all([
      loadDashboardAgentOptions(),
      getJson<{ targetCount: number; targetIds: string[] }>(
        scopedApiPath(review ? "review/targets/catalog" : "iteration/targets/catalog")),
      getJson<TransformStatusSnapshot>(scopedApiPath("status")),
      review ? Promise.resolve(null) : getJson<TransformContractResponse>(scopedApiPath("contract")),
    ]);
    const [, , status, savedContract] = result;
    if (transformIterationRunning(status)) {
      throw new Error("Wait until the transform's queues are idle.");
    }
    if (!review && status.content.review) {
      throw new Error("Review is available. Start the next iteration from the Review page.");
    }
    if (!review && (!savedContract?.contract || !savedContract.digest)) {
      throw new Error("Save a transform contract before starting an iteration.");
    }
    return result;
  }
  let configuration: Awaited<ReturnType<typeof loadConfiguration>>;
  while (true) {
    try {
      configuration = await loadConfiguration();
      break;
    }
    catch (error) {
      if (!isCurrent()) return null;
      if (!review) throw error;
      const message = dashboardOverlayMessage(
        error instanceof Error ? error.message : "Could not load iteration configuration.", "error");
      const retry = await confirmDashboardAction({
        title: "Submit feedback and iterate on the transform?",
        detail: "Could not load the submission options. Retry or go back to the review.",
        confirmLabel: "Retry",
        confirmValue: "retry",
        iconName: "send",
        tone: "primary",
        variant: "divided",
        content: [message],
        canConfirm: isCurrent,
        confirmDisabledReason: () => "The selected transform changed. Reopen this dialog.",
      });
      if (!retry || !isCurrent()) return null;
    }
  }
  if (!isCurrent()) return null;
  const [preferences, targetCatalog, statusSnapshot, contract] = configuration;
  const iterationEditor = createIterationConfigurationEditor(
    review?.decisions ?? null,
    review?.findings ?? null,
    targetCatalog.targetIds,
    statusSnapshot.content.transform);
  const preferenceControls = createDashboardAgentOptionControls(preferences);
  const simplePreferenceRow = el("div", "iteration-preference-row");
  simplePreferenceRow.append(...preferenceControls.controls);
  const advancedPreferenceRow = el("div", "iteration-preference-row");
  const simpleContent = el("div", "iteration-quick-content");
  simpleContent.append(simplePreferenceRow);
  const iterationContent = el("div", "iteration-config-modal-content");
  const iterationSections: HTMLElement[] = [];
  if (iterationEditor.feedback) {
    iterationSections.push(dashboardOverlayPanel(
      iterationFeedbackLabel, iterationEditor.feedback, iterationEditor.selectionBadge, "", false));
  }
  const hideTarget = shouldHideSingleTarget(statusSnapshot.implicitTarget);
  if (!hideTarget) {
    iterationSections.push(dashboardOverlayField("", iterationEditor.targets));
  }
  iterationSections.push(
    dashboardOverlayField(iterationContextLabel, iterationEditor.context),
    dashboardOverlayField(iterationGuidanceLabel, iterationEditor.guidance),
    dashboardOverlayField("", advancedPreferenceRow));
  iterationContent.append(...iterationSections);
  iterationContent.hidden = true;
  const advancedToggle = dashboardAdvancedOptions(visible => {
    const dialog = document.getElementById("dashboard-confirm-dialog");
    const detail = document.getElementById("dashboard-confirm-dialog-detail");
    if (!(dialog instanceof HTMLDialogElement) || !detail) return;
    (visible ? advancedPreferenceRow : simplePreferenceRow).append(...preferenceControls.controls);
    if (!review) detail.textContent = runDetail();
    simpleContent.hidden = visible;
    iterationContent.hidden = !visible;
    detail.hidden = visible;
    dialog.classList.toggle("dashboard-confirm-dialog-divided", !visible);
    dialog.classList.toggle("dashboard-confirm-dialog-iteration", visible);
  });
  const runDetail = () => {
    const targetCount = iterationEditor.selectedTargetIds().length;
    return "This will start the next iteration of the transform"
      + (!hideTarget && targetCount > 0
        ? ` across ${targetCount} ${targetCount === 1 ? "target" : "targets"}` : "")
      + `. You can use advanced options to adjust context, ${hideTarget ? "" : "select targets, "}or provide additional guidance.`;
  };
  /** Reads the current inputs only when submission is confirmed. */
  function selection(): IterationConfigurationSelection {
    return {
      agentOptions: preferenceControls.selection(),
      guidance: iterationEditor.guidanceValue(),
      initialContextKinds: iterationEditor.initialContextKinds(),
      selectedScopeKeys: iterationEditor.selectedScopeKeys(),
      selectedTargetIds: iterationEditor.selectedTargetIds(),
      expectedContractDigest: contract?.digest,
    };
  }
  const confirmed = await confirmDashboardAction({
    title: review ? "Submit feedback and iterate on the transform?" : "Run the transform",
    detail: review ? reviewIterationConfirmationDetail(review.decisions, review.findings) : runDetail(),
    confirmLabel: "Start iteration",
    confirmValue: "start",
    iconName: review ? "send" : "iteration",
    tone: "primary",
    content: [simpleContent, iterationContent],
    controls: [advancedToggle],
    variant: "divided",
    canConfirm: () => isCurrent()
      && !transformIterationRunning(state.statusResource?.data)
      && (review !== null || state.statusResource?.data?.content.review !== true)
      && iterationEditor.canStart(),
    confirmDisabledReason: () => !isCurrent() ? "The selected transform changed. Reopen this dialog."
      : transformIterationRunning(state.statusResource?.data) ? "Wait until the transform's queues are idle."
      : !review && state.statusResource?.data?.content.review
        ? "Review is now available. Start the next iteration from the Review page."
      : iterationEditor.startDisabledReason(),
    submit: submit ? () => submit(selection()) : undefined,
  });
  if (!confirmed || !isCurrent()) return null;
  return selection();
}

/** Hooks the review page uses to refresh itself after an iteration starts. */
export interface ReviewIterationCallbacks {
  rerender(): void;
  applyDecisionState(value: TransformReviewDecisionList): void;
}

/** Builds the action route for starting the next iteration from review feedback. */
export function reviewIterationRoute(): string {
  return scopedApiPath("review/iteration");
}
/** Starts the next transform iteration using active requested review changes. */
async function startReviewIteration(
  agentOptions: DashboardAgentOptionsSelection,
  guidance: string,
  initialContextKinds: string[],
  selectedScopeKeys: string[],
  selectedTargetIds: string[],
  decisions: TransformReviewDecisionList,
  callbacks: ReviewIterationCallbacks): Promise<void> {
  const session = activePageSession();
  const page = state.activePage;
  session.reviewIterationStarting = true;
  session.reviewActionError = null;
  callbacks.rerender();
  try {
    await postActionJson<TransformReviewIterationStart>(
      reviewIterationRoute(),
      "start-review-iteration",
      {
        ...agentOptions,
        guidance: guidance || undefined,
        initialContextKinds,
        sourceIterationId: decisions.sourceIterationId,
        reviewRevision: decisions.reviewRevision,
        findingsRevision: decisions.findingsRevision,
        expectedDecisionRevision: decisions.decisionRevision,
        selectedScopeKeys,
        selectedTargetIds,
      });
  }
  catch (error) {
    const message = error instanceof DashboardApiError
        && error.code === "storage_error"
      ? "Unable to start next iteration because of an internal state failure."
      : error instanceof Error
        ? error.message
        : "Couldn’t start the next transform iteration.";
    throw new Error(message, { cause: error });
  }
  finally {
    session.reviewIterationStarting = false;
    if (state.activePage === page) callbacks.rerender();
  }
}

/** Clears every saved approval and requested-feedback decision after confirmation. */
async function clearAllReviewDecisions(
  snapshot: ReviewPage,
  callbacks: ReviewIterationCallbacks): Promise<void> {
  const session = activePageSession();
  const decisions = snapshot.decisionState;
  if (!decisions.sourceIterationId || decisions.decisions.length === 0) return;
  const confirmed = await confirmDashboardAction({
    title: "Clear saved review feedback?",
    detail: "This will permanently clear all saved approvals and requested feedback for this review. Source changes will not be affected.",
    confirmLabel: "Clear feedback",
    confirmValue: "clear",
    iconName: "alert-circle",
    tone: "danger",
  });
  if (!confirmed) return;
  session.reviewDecisionsClearing = true;
  session.reviewActionError = null;
  callbacks.rerender();
  try {
    const updated = await deleteJson<TransformReviewDecisionList>(
      reviewDecisionsRoute(),
      "clear-review-decisions",
      {
        sourceIterationId: decisions.sourceIterationId,
        reviewRevision: decisions.reviewRevision,
        findingsRevision: decisions.findingsRevision,
        expectedDecisionRevision: decisions.decisionRevision,
      });
    callbacks.applyDecisionState(updated);
    session.reviewFeedbackDrafts.clear();
    session.reviewFeedbackErrors.clear();
    session.reviewFeedbackEditorKeys.clear();
  }
  catch (error) {
    session.reviewActionError = error instanceof Error
      ? error.message
      : "Couldn’t clear saved review feedback.";
  }
  finally {
    session.reviewDecisionsClearing = false;
    callbacks.rerender();
  }
}

/** Renders the contextual iteration action in the review toolbar. */
export function renderReviewIterationAction(
  snapshot: ReviewPage,
  callbacks: ReviewIterationCallbacks): HTMLButtonElement | null {
  const host = document.getElementById("review-iteration-action");
  if (!host) return null;
  const session = activePageSession();
  const decisions = snapshot.decisionState;
  const activeTargetCount = Number(state.statusResource?.data?.targetStatusCounts.running ?? 0)
    + Number(state.statusResource?.data?.targetStatusCounts.queued ?? 0);
  const hasFeedback = decisions.requestedChangesCount > 0
    && decisions.requestedTargetIds.length > 0;
  const hasOpenFeedbackEditor = session.reviewFeedbackEditorKeys.size > 0;
  const action = reviewIterationActionPresentation({
    decisionsEnabled: decisions.decisionsEnabled,
    hasFeedback,
    activeTargetCount,
    hasOpenFeedbackEditor,
    starting: session.reviewIterationStarting,
    clearing: session.reviewDecisionsClearing,
  });
  host.hidden = false;
  const button = el("button", "dashboard-button review-iteration-start");
  button.append(
    icon("send"),
    el(
      "span",
      "review-iteration-start-label",
      session.reviewIterationStarting ? "Submitting…" : "Submit"));
  button.type = "button";
  button.disabled = !action.canStart;
  button.title = action.title;
  button.setAttribute("aria-label", action.title);
  if (action.canStart) {
    button.setAttribute("aria-haspopup", "dialog");
    button.addEventListener("click", () => {
      session.reviewActionError = null;
      void (async () => {
        const page = state.activePage;
        button.disabled = true;
        try {
          const selection = await showIterationConfigurationDialog(
            { decisions, findings: snapshot.findings }, () => state.activePage === page,
            selection => startReviewIteration(
              selection.agentOptions,
              selection.guidance,
              selection.initialContextKinds,
              selection.selectedScopeKeys,
              selection.selectedTargetIds,
              decisions,
              callbacks));
          if (selection && state.activePage === page) window.location.hash = progressRoute();
        }
        catch (error) {
          if (state.activePage !== page) return;
          showDashboardActionError("Could not open Submit",
            error instanceof Error ? error.message : "Could not load iteration configuration.");
        }
        finally {
          if (state.activePage === page) callbacks.rerender();
        }
      })();
    });
  }
  const hasSavedFeedback = decisions.decisions.length > 0;
  const canClear = hasSavedFeedback
    && activeTargetCount === 0
    && !hasOpenFeedbackEditor
    && !session.reviewIterationStarting
    && !session.reviewDecisionsClearing;
  const clearTitle = session.reviewDecisionsClearing
    ? "Clearing saved review feedback"
    : activeTargetCount > 0
      ? "A transform iteration is already running"
      : hasOpenFeedbackEditor
        ? "Save or cancel your feedback edit before clearing"
        : !hasSavedFeedback
          ? "No saved review feedback to clear"
          : "Clear saved review feedback";
  const clear = el(
    "button",
    "dashboard-button dashboard-icon-button dashboard-controls-collapse review-clear-decisions");
  clear.append(icon("eraser"));
  clear.type = "button";
  clear.disabled = !canClear;
  clear.title = clearTitle;
  clear.setAttribute("aria-label", clearTitle);
  if (canClear) {
    clear.setAttribute("aria-haspopup", "dialog");
    clear.addEventListener("click", () => {
      void clearAllReviewDecisions(snapshot, callbacks);
    });
  }
  host.replaceChildren(button, clear);
  return button;
}
