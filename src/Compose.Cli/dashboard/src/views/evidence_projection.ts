////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/evidence_projection.ts
//
//  Abstract:
//      Shared evidence projection, formatting, and presentation.
//

import { el } from "../ui/dom";
import { evidenceFileDisplayPath,evidenceFileMatches } from "../state/evidence";
import { evidenceLedgerSources } from "../state/evidence";
import { contiguousIndexedPages,indexedPageChainComplete } from "../infrastructure/continuation_chain";
import { norm,titleLabel,uniqueValues } from "../ui/format";
import { statusTone } from "../ui/presentation";
import { state } from "../state";
import type { LooseRecord,PatternDefinitionSlotRange,TransformChangeFact,TransformEvidenceCatalog,TransformEvidenceEntryBatch,TransformEvidencePatternFilePage } from "../types";
import { targetPathKey } from "../infrastructure/identities";
import { normalizePatternInstanceStatus } from "../diff_evidence";
import {
  diffChangedFiles,
  diffNormalizeCurrentFiles,
  mergeChangedFileDetail,
  parseUnifiedDiffHunks,
  renderUnifiedDiffRows,
} from "./diff";
import { firstPresentEventValue } from "./event_presentation";
import { activePageData,activePageModel,countLabel,dashboardDisclosure,dashboardSummaryPill,empty,lowerInitialLabel } from "./view_shared";

/** Returns validation aggregate for the active Evidence view. */
export function validationAggregate(evidence) {
  const rows = evidence?.validations ?? [];
  const passed = rows.length
    ? rows.reduce((sum, row) => sum + Number(row.passedCount ?? 0), 0)
    : Number(evidence?.passedValidationCount ?? 0);
  const failed = rows.length
    ? rows.reduce((sum, row) => sum + Number(row.failedCount ?? 0), 0)
    : Number(evidence?.failedValidationCount ?? 0);
  const missing = rows.length
    ? rows.reduce((sum, row) => sum + Number(row.missingCount ?? 0), 0)
    : Number(evidence?.missingValidationCount ?? 0);
  return {
    passed,
    failed,
    missing,
    observed: passed + failed,
    total: passed + failed + missing,
  };
}
/** Returns compact validations value for the active Evidence view. */
export function compactValidationsValue(validationCounts) {
  return validationCounts.total ? `${validationCounts.passed}/${validationCounts.total}` : "0";
}
/** Returns contract patterns for the active Evidence view. */
export function contractPatterns(contract, patternDefinitionAnalyses = []) {
  const changes = (contract?.expectedPatterns ?? []).map((pattern, index) => ({
    ...pattern,
    patternRole: pattern.patternRole ?? "expected-pattern",
    patternGroupLabel: "Expected pattern",
    patternOrdinal: index + 1,
    patternDefinitionAnalysis: patternDefinitionAnalysisProjection(
      patternDefinitionAnalyses,
      pattern.id,
      "expected-pattern"),
  }));
  const forbiddenPatterns = (contract?.forbiddenPatterns ?? []).map((pattern, index) => ({
    ...pattern,
    patternRole: pattern.patternRole ?? "forbidden-pattern",
    patternGroupLabel: "Forbidden pattern",
    patternOrdinal: index + 1,
    patternDefinitionAnalysis: patternDefinitionAnalysisProjection(
      patternDefinitionAnalyses,
      pattern.id,
      "forbidden-pattern"),
  }));
  return [...changes, ...forbiddenPatterns];
}
/** Finds derived analysis for one contract pattern. */
function patternDefinitionAnalysisProjection(analyses, patternId, patternRole) {
  return (analyses ?? []).find(analysis =>
    String(analysis?.patternId ?? "") === String(patternId ?? "")
    && norm(analysis?.patternRole) === norm(patternRole));
}
/** Returns the pattern-wide file-scope badge. */
function patternGlobBadges(pattern): HTMLElement[] {
  const globs = uniqueFileGlobs(pattern);
  if (!globs.length) return [];
  const label = `${globs.length} ${globs.length === 1 ? "glob" : "globs"}`;
  const badge = el(
    "span",
    "dashboard-compact-tag dashboard-leaf-badge pattern-glob-badge",
    label);
  const tooltip = globs.join("; ");
  badge.dataset.tooltip = tooltip;
  badge.dataset.tooltipPlacement = "above";
  badge.setAttribute("aria-label", `${label}. ${tooltip}`);
  badge.tabIndex = 0;
  return [badge];
}
/** Provides one collapsed, deduplicated file-glob disclosure. */
export function patternGlobsSection(pattern) {
  const globs = uniqueFileGlobs(pattern);
  const chips = patternGlobChips(globs);
  if (!chips) return null;
  return dashboardDisclosure(
    "Globs",
    chips,
    "evidence-code-shape-disclosure pattern-globs-section",
    "evidence-code-shape-body");
}
/** Renders one canonical pattern preview as a standalone viewer or flat leaf. */
export function renderPatternPreview(
  pattern,
  presentation: "viewer" | "leaf" = "viewer") {
  const flat = presentation === "leaf";
  const viewer = el(
    "section",
    flat ? "dashboard-leaf-strip" : "dashboard-viewer diff-viewer");
  const header = el(
    "div",
    flat
      ? "dashboard-layered-row-summary dashboard-leaf-strip-row"
      : "dashboard-viewer-head diff-viewer-head");
  const patternId = evidencePatternDisplayId(pattern.id ?? pattern.patternId ?? pattern.title ?? "Pattern");
  header.append(el("span", flat ? "dashboard-leaf-strip-title" : "", patternId));
  const placeholderCount = patternPlaceholderCount(pattern);
  if (flat) {
    const badges = patternGlobBadges(pattern);
    if (placeholderCount > 0) {
      badges.push(el(
        "span",
        "dashboard-compact-tag dashboard-leaf-badge",
        countLabel(placeholderCount, "placeholder")));
    }
    if (badges.length) {
      const badgeGroup = el("span", "pattern-preview-badges");
      badgeGroup.append(...badges);
      header.append(badgeGroup);
    }
  } else if (placeholderCount > 0) {
    header.append(dashboardSummaryPill(
        null,
        placeholderCount === 1 ? "placeholder" : "placeholders",
        placeholderCount,
        "neutral"));
  }
  viewer.append(header);
  const body = flat ? el("div", "dashboard-leaf-detail") : viewer;
  const beforeForm = pattern.find;
  const afterForm = isForbiddenPattern(pattern) ? pattern.forbid : pattern.ensure;
  const patternDefinitionAnalysis = pattern.patternDefinitionAnalysis;
  const hunk = el(
    "div",
    flat
      ? "diff-hunk diff-marker-only dashboard-leaf-diff"
      : "diff-hunk diff-marker-only");
  const forbidden = isForbiddenPattern(pattern);
  const before = patternPreviewFormRows(beforeForm, {
    lineKind: "removed",
    prefix: "-",
    oldLineStart: 1,
    newLineStart: "",
    displaySide: "old",
    slots: patternDefinitionAnalysis?.find?.slots,
  });
  const after = patternPreviewFormRows(afterForm, {
    lineKind: forbidden ? "forbidden" : "added",
    prefix: forbidden ? "⊘" : "+",
    oldLineStart: "",
    newLineStart: 1,
    displaySide: "new",
    slots: forbidden
      ? patternDefinitionAnalysis?.forbid?.slots
      : patternDefinitionAnalysis?.ensure?.slots,
  });
  const rows = [...before.lines, ...after.lines];
  if (!rows.length) {
    body.append(empty(isForbiddenPattern(pattern) ? "No find/forbid preview captured." : "No find/ensure preview captured."));
    if (flat) viewer.append(body);
    return viewer;
  }
  const changeFacts = [
    ...(patternDefinitionAnalysis?.changeFacts ?? []),
    ...before.slotFacts,
    ...after.slotFacts,
  ];
  renderUnifiedDiffRows(
    hunk,
    rows,
    changeFacts.length
      ? { changeFacts, showFactOverlays: !flat }
      : null,
    { authoritativeChangedLineHighlights: true });
  body.append(hunk);
  if (flat) viewer.append(body);
  return viewer;
}
/** Builds one side of a pattern preview through the shared diff row model. */
function patternPreviewFormRows(form, options) {
  if (!form) return { lines: [], slotFacts: [] };
  const lines = diffLines(previewText(form));
  const rows = lines.map((line, index) => ({
    kind: options.lineKind,
    prefix: options.prefix,
    oldLine: options.oldLineStart ? options.oldLineStart + index : "",
    newLine: options.newLineStart ? options.newLineStart + index : "",
    text: line,
    displaySide: options.displaySide,
  }));
  return {
    lines: rows,
    slotFacts: patternSlotFacts(options.slots, options.displaySide),
  };
}
/** Projects backend-authored pattern slots through the shared change-fact renderer. */
export function patternSlotFacts(
  slots: readonly PatternDefinitionSlotRange[] | undefined,
  side: "old" | "new"): TransformChangeFact[] {
  return (slots ?? []).map((slot, index) => ({
    factId: `pattern-slot:${side}:${slot.name}:${slot.startLine}:${slot.startColumn}:${index}`,
    editKey: "pattern-slot",
    ordinal: index + 1,
    kind: "slot",
    atomKind: String(slot.atomKind ?? "text"),
    extractionMethod: "pattern-slot",
    ...(side === "old"
      ? { beforeRange: patternSlotRange(slot) }
      : { afterRange: patternSlotRange(slot) }),
  }));
}
/** Copies one projected slot into the shared diff-range shape. */
function patternSlotRange(slot: PatternDefinitionSlotRange) {
  return {
    startLine: Number(slot.startLine),
    startColumn: Number(slot.startColumn),
    endLine: Number(slot.endLine),
    endColumn: Number(slot.endColumn),
  };
}
/** Counts unique authored placeholders across every pattern form. */
export function patternPlaceholderCount(pattern) {
  const analysis = pattern?.patternDefinitionAnalysis;
  return new Set([
    ...(analysis?.find?.slots ?? []),
    ...(analysis?.ensure?.slots ?? []),
    ...(analysis?.forbid?.slots ?? []),
  ].map(slot => String(slot?.name ?? "").trim()).filter(Boolean)).size;
}
/** Returns preview text for the active Evidence view. */
export function previewText(form) {
  if (!form) return "";
  return form.snippet ?? form.example ?? form.text ?? form.pattern ?? "";
}
/** Reports whether is forbidden pattern. */
export function isForbiddenPattern(pattern) {
  return norm(pattern?.patternRole) === "forbidden-pattern" || !!pattern?.forbid;
}
/** Returns diff lines for the active Evidence view. */
export function diffLines(value) {
  const textValue = String(value ?? "").trim();
  return textValue ? textValue.split(/\r?\n/) : [];
}
/** Returns unique file globs for the active Evidence view. */
export function uniqueFileGlobs(pattern) {
  const globs = pattern?.globs;
  if (!Array.isArray(globs)) return [];
  return [...new Set(globs.map(value => String(value ?? "").trim()).filter(Boolean))];
}
/** Provides file glob chips for one pattern form. */
export function patternGlobChips(globs) {
  if (!globs.length) return null;
  const chips = el("div", "pattern-form-globs");
  for (const glob of globs) chips.append(el("code", "pattern-form-glob", glob));
  return chips;
}
/** Returns evidence issue summary counts for the active Evidence view. */
export function evidenceIssueSummaryCounts(evidence) {
  const resolved = evidence.issueEvidenceResolvedCount ?? 0;
  const unresolved = evidence.issueEvidenceUnresolvedCount ?? 0;
  const unverified = evidence.issueEvidenceUnverifiedCount ?? 0;
  const ambiguous = evidence.issueEvidenceAmbiguousCount ?? 0;
  const total = Number(evidence.issueEvidenceCount ?? 0);
  return {
    resolved,
    unresolved,
    unverified,
    ambiguous,
    total,
    hasEvidence: total > 0,
    value: total ? `${resolved}/${total}` : "N/A",
  };
}
/** Returns evidence issue summary detail for the active Evidence view. */
export function evidenceIssueSummaryDetail(issueCounts) {
  if (!issueCounts.total) return "No issue evidence";
  const parts = [];
  if (issueCounts.unresolved) parts.push(`${issueCounts.unresolved} unresolved`);
  if (issueCounts.ambiguous) parts.push(`${issueCounts.ambiguous} ambiguous`);
  if (issueCounts.unverified) parts.push(`${issueCounts.unverified} unverified`);
  return parts.length ? parts.join(", ") : "All issues resolved";
}
/** Returns evidence ledger items for the active Evidence view. */
export function evidenceLedgerItems(snapshot) {
  return evidenceLedgerSources(snapshot)
    .map(source => source.type === "validation" ? evidenceValidationItem(source.item) : source.type === "issue" ? evidenceIssueItem(source.item) : evidencePatternItem(source.item))
    .sort(evidenceItemSort);
}
/** Returns evidence issue item for the active Evidence view. */
export function evidenceIssueItem(issue) {
  const statusValue = issue.status ?? "unresolved";
  const title = evidenceIssueGroupLabel(issue);
  const issueKey = evidenceIssueGroupKey(issue);
  return {
    key: `issue:${issueKey || issue.kind || "issue"}`,
    type: "issue",
    label: "issue",
    icon: "metric-alert",
    tone: evidenceIssueLedgerTone(issue),
    title,
    summary: title,
    detail: issue.message ?? issue.reason ?? "",
    targetId: null,
    targetIds: issue.targetIds ?? [],
    targetLabel: evidenceTargetCountLabel(issue),
    meta: issue.code ?? "",
    status: statusValue,
    raw: issue,
  };
}
/** Returns evidence validation item for the active Evidence view. */
export function evidenceValidationItem(validation) {
  const statusValue = validation.status ?? "missing";
  const targetId = validation.targetId ?? null;
  const title = validation.validationId ?? "validation";
  return {
    key: `validation:${targetId ?? "all"}:${validation.validationId ?? validation.command ?? "validation"}`,
    type: "validation",
    label: "validation",
    icon: "terminal",
    tone: evidenceValidationLedgerTone(validation),
    title,
    summary: title,
    detail: validation.description ?? validation.command ?? "",
    targetId,
    targetIds: evidenceTargetIds(validation),
    targetLabel: evidenceTargetCountLabel(validation),
    meta: validation.status ?? "missing",
    status: statusValue,
    raw: validation,
  };
}
/** Returns evidence pattern item for the active Evidence view. */
export function evidencePatternItem(pattern) {
  const targetId = pattern.targetId ?? null;
  const displayId = evidencePatternDisplayId(pattern.patternId ?? pattern.title ?? "pattern");
  const title = pattern.title && pattern.title !== pattern.patternId ? pattern.title : displayId;
  const description = pattern.title && pattern.title !== pattern.patternId ? pattern.title : patternOperationLabel(pattern);
  return {
    key: `pattern:${targetId ?? "all"}:${pattern.patternId ?? pattern.title ?? "pattern"}`,
    type: "pattern",
    label: "pattern",
    icon: evidencePatternIsForbidden(pattern) ? "ban" : "arrows",
    tone: evidencePatternLedgerTone(pattern),
    title,
    summary: title,
    detail: `${description} · ${countLabel(evidencePatternMatchCount(pattern), "match", "matches")}`,
    targetId,
    targetIds: evidenceTargetIds(pattern),
    targetLabel: evidenceTargetCountLabel(pattern),
    meta: countLabel(evidencePatternMatchCount(pattern), "match", "matches"),
    status: "",
    raw: pattern,
  };
}
/** Returns deterministic pattern instances rather than old/new occurrence coordinates. */
export function evidencePatternMatchCount(pattern) {
  return Number(pattern?.instanceCount ?? pattern?.locationCount ?? 0);
}
/** Groups accepted source/target shape candidates by instance and removes duplicate pairs. */
export function evidencePatternShapeCandidatePairs(candidates) {
  const instances = new Map();
  for (const candidate of candidates ?? []) {
    const targetId = String(candidate?.targetId ?? "").trim();
    const instanceId = String(candidate?.instanceId ?? "").trim();
    if (!targetId || !instanceId) {
      throw new Error("Pattern shape candidates require target and instance identities.");
    }
    const key = `${targetId}\u001f${instanceId}`;
    const group = instances.get(key) ?? [];
    group.push(candidate);
    instances.set(key, group);
  }
  const distinct = new Map();
  for (const group of instances.values()) {
    const ordered = [...group].sort((left, right) =>
      evidencePatternShapeCandidateRank(left)
      - evidencePatternShapeCandidateRank(right));
    const identity = JSON.stringify(ordered.map(candidate => [
      norm(candidate?.formRole),
      norm(candidate?.side),
      candidate?.shapes?.language ?? "",
      (candidate?.shapes?.shapes ?? []).map(shape => [
        shape?.name ?? "",
        shape?.key ?? "",
        shape?.representation ?? "",
      ]),
    ]));
    if (!distinct.has(identity)) distinct.set(identity, ordered);
  }
  return [...distinct.values()];
}
/** Orders source shapes before target and forbidden candidates inside one pair. */
function evidencePatternShapeCandidateRank(candidate) {
  const formRole = norm(candidate?.formRole);
  if (formRole === "source") return 0;
  if (formRole === "target") return 1;
  if (formRole === "forbidden") return 2;
  return 3;
}
/** Provides the top-level pattern tone from current deterministic instance statuses. */
export function evidencePatternLedgerTone(pattern) {
  if (evidencePatternIsBuiltIn(pattern)) return evidenceBuiltInPatternUsesEmber(pattern) ? "warning" : "neutral";
  if (evidencePatternIsForbidden(pattern)
    && evidencePatternMatchCount(pattern) === 0
    && (pattern?.provenance ?? []).some(value => norm(value) === "deterministic")) {
    return "success";
  }
  const statuses = Array.isArray(pattern?.targetStatuses)
    ? pattern.targetStatuses
    : Array.isArray(pattern?.instanceStatuses)
      ? pattern.instanceStatuses
      : [];
  const count = statusName => statuses
    .filter(status => norm(status?.name) === statusName)
    .reduce((total, status) => total + Number(status?.count ?? 0), 0);
  const unresolved = count("unresolved");
  if (unresolved > 0) return evidencePatternIsForbidden(pattern) ? "error" : "warning";
  if (count("unverified") > 0) return "warning";
  const resolved = count("resolved");
  const instanceCount = Number(pattern?.instanceCount ?? 0);
  if (resolved > 0 && resolved === instanceCount) return "success";
  return "neutral";
}
/** Applies ember tone to the matched whitespace-only built-in without changing other built-ins. */
function evidenceBuiltInPatternUsesEmber(pattern): boolean {
  return String(pattern?.patternId ?? "").trim().toLowerCase() === "compose:whitespace-only-change"
    && Number(pattern?.locationCount ?? 0) > 0;
}
/** Returns evidence item tone for the active Evidence view. */
export function evidenceItemTone(statusValue) {
  return norm(statusValue) === "missing" ? "neutral" : statusTone(statusValue);
}
/** Returns evidence item sort for the active Evidence view. */
export function evidenceItemSort(left, right) {
  return evidenceItemTypeRank(left) - evidenceItemTypeRank(right)
    || evidencePatternRoleRank(left) - evidencePatternRoleRank(right)
    || evidenceItemToneRank(left) - evidenceItemToneRank(right)
    || left.title.localeCompare(right.title);
}
/** Sorts expected patterns before forbidden patterns and Compose-owned built-ins. */
export function evidencePatternRoleRank(item) {
  if (item.type !== "pattern") return 0;
  const pattern = item.raw ?? item;
  if (evidencePatternIsBuiltIn(pattern)) return 2;
  if (evidencePatternIsForbidden(pattern)) return 1;
  return 0;
}
/** Returns evidence item type rank for the active Evidence view. */
export function evidenceItemTypeRank(item) {
  if (item.type === "issue") return 0;
  if (item.type === "pattern") return 1;
  if (item.type === "validation") return 2;
  return 3;
}
/** Returns evidence item tone rank for the active Evidence view. */
export function evidenceItemToneRank(item) {
  if (item.tone === "error") return 0;
  if (item.tone === "warning") return 1;
  return 2;
}
/** Provides validation pass/total counts for one aggregate ledger row. */
export function evidenceValidationLedgerCounts(validation) {
  const passed = Number(validation?.passedCount ?? 0);
  const failed = Number(validation?.failedCount ?? 0);
  const missing = Number(validation?.missingCount ?? 0);
  return { passed, failed, missing, total: passed + failed + missing };
}
/** Provides the top-level validation evidence icon tone from aggregate progress. */
export function evidenceValidationLedgerTone(validation) {
  const counts = evidenceValidationLedgerCounts(validation);
  if (counts.failed > 0) return "error";
  if (counts.total > 0 && counts.passed === counts.total) return "success";
  if (counts.passed > 0) return "info";
  return "neutral";
}
/** Provides issue fixed/total counts for one aggregate ledger row. */
export function evidenceIssueLedgerCounts(issue) {
  const total = Number(issue?.issueLocationCount ?? issue?.locationCount ?? 0);
  const fixed = Number(issue?.resolvedCount ?? 0);
  return {
    fixed: Math.min(total, Math.max(0, fixed)),
    total,
  };
}
/** Provides the top-level issue evidence icon tone from aggregate resolution. */
export function evidenceIssueLedgerTone(issue) {
  const counts = evidenceIssueLedgerCounts(issue);
  if (!counts.total) return "neutral";
  if (counts.fixed === counts.total) return "success";
  return counts.fixed > 0 ? "warning" : "error";
}
/** Updates evidence ledger column layout after a dashboard state change. */
export function updateEvidenceLedgerColumnLayout() {
  const list = document.getElementById("evidence-ledger-list");
  const rows = [...(list?.querySelectorAll(".evidence-ledger-row") ?? [])];
  if (!list || rows.length === 0) return;
  list.scrollLeft = 0;
  list.style.removeProperty("--evidence-summary-column");
}
/** Returns evidence explanation text for the active Evidence view. */
export function evidenceExplanationText(row) {
  const parts = [];
  const reviewExplanation = firstPresentEventValue(row?.reviewExplanation, row?.explanation, row?.rationale);
  if (reviewExplanation) parts.push(reviewExplanation);
  const reviewAttempt = firstPresentEventValue(row?.reviewAttemptExplanation);
  if (reviewAttempt) {
    const reason = firstPresentEventValue(row?.reviewAttemptRejectionReason);
    parts.push(reason ? `${reviewAttempt}\n\nRejected: ${reason}.` : reviewAttempt);
  }
  return parts.length ? parts.join("\n\n") : null;
}
/** Provides unique target ids for an evidence row. */
export function evidenceTargetIds(row) {
  if (row?.appliesToAllTargets) {
    return uniqueValues((activePageData<TransformEvidenceCatalog>()?.targetIds ?? [])
      .map(value => String(value ?? "").trim())
      .filter(Boolean));
  }
  return uniqueValues([
    ...(Array.isArray(row?.targetIds) ? row.targetIds : []),
    row?.targetId,
  ].map(value => String(value ?? "").trim()).filter(value => value && value !== "all"));
}
/** Provides a compact target count value for an evidence row. */
export function evidenceTargetCountLabel(row) {
  const targetIds = evidenceTargetIds(row);
  const count = targetIds.length || (activePageModel()?.targets ?? []).length;
  return String(count || 0);
}
/** Provides the location count for pattern evidence, preferring loaded target details. */
export function patternEvidenceLocationCountLabel(pattern) {
  const rows = patternEvidenceLocationRows(pattern);
  if (rows.length) return String(evidencePatternRowsLocationCount(rows));
  return pattern.locationCount == null ? null : String(pattern.locationCount);
}
/** Provides loaded pattern location rows for an evidence ledger pattern. */
export function patternEvidenceLocationRows(pattern) {
  const patternId = pattern?.patternId;
  if (!patternId) return [];
  const filePages = contiguousIndexedPages(
    [...(state.activePage?.details.values() ?? [])]
      .filter(detail =>
        (detail as LooseRecord)?.operation === "evidence.pattern-files"
        && String((detail as LooseRecord)?.patternId ?? "") === String(patternId))
      .map(detail => detail as TransformEvidencePatternFilePage));
  const fileSummaries = indexedPageChainComplete(filePages)
    ? filePages.flatMap(page => page.items)
    : [];
  const targetDetails = [...(state.activePage?.details.values() ?? [])]
    .map(detail => detail as TransformEvidenceEntryBatch)
    .filter(detail =>
      detail?.operation === "evidence.entry"
      && detail.kind === "pattern"
      && detail.key === patternId)
    .flatMap(detail => detail.rows.map(row => ({
      ...row,
      targetId: row.targetId,
      patternEvidenceLocations: row.locations,
    })));
  return evidencePatternFileRows(
    pattern,
    activePageModel(),
    targetDetails,
    fileSummaries);
}
/** Provides the concrete issue evidence file path, falling back to the diagnostic path. */
export function issueConcreteEvidenceFilePath(issue) {
  return String(issue?.evidenceFilePath ?? issue?.filePath ?? "").trim() || null;
}
/** Provides the concrete issue evidence start line, falling back to the diagnostic line. */
export function issueConcreteEvidenceStartLine(issue) {
  return evidencePatternPositiveNumber(issue?.evidenceStartLine)
    ?? evidencePatternPositiveNumber(issue?.startLine ?? issue?.line);
}
/** Provides the concrete issue evidence end line, falling back to the diagnostic end line. */
export function issueConcreteEvidenceEndLine(issue) {
  return evidencePatternPositiveNumber(issue?.evidenceEndLine)
    ?? evidencePatternPositiveNumber(issue?.endLine);
}
/** Uses exact diagnostic coordinates when review evidence points at the same source file. */
export function issueInlineDiffStartLine(issue) {
  return issueInlineDiffUsesDiagnosticRange(issue)
    ? evidencePatternPositiveNumber(issue?.startLine ?? issue?.line)
        ?? issueConcreteEvidenceStartLine(issue)
    : issueConcreteEvidenceStartLine(issue);
}
/** Completes the exact diagnostic range used by one issue's inline diff. */
export function issueInlineDiffEndLine(issue) {
  const start = issueInlineDiffStartLine(issue);
  return issueInlineDiffUsesDiagnosticRange(issue)
    ? evidencePatternPositiveNumber(issue?.endLine) ?? start
    : issueConcreteEvidenceEndLine(issue) ?? start;
}
/** Reports whether diagnostic and review evidence coordinates address the same file. */
function issueInlineDiffUsesDiagnosticRange(issue) {
  const diagnosticPath = String(issue?.filePath ?? "").trim();
  const evidencePath = String(issue?.evidenceFilePath ?? "").trim();
  if (!diagnosticPath || !evidencePath) return true;
  return evidenceFileMatches(
    { targetId: issue?.targetId, filePath: diagnosticPath },
    { targetId: issue?.targetId, filePath: evidencePath });
}
/** Provides the latest source event sequence from an evidence row. */
export function evidenceLatestSourceEventSequence(row) {
  const sequences = [
    row?.sourceEventSequence,
    row?.eventSequence,
  ].map(Number).filter(sequence => Number.isFinite(sequence) && sequence > 0);
  return sequences.length ? Math.max(...sequences) : null;
}
/** Returns evidence issue group key for the active Evidence view. */
export function evidenceIssueGroupKey(issue) {
  const key = String(issue?.key ?? "").trim();
  if (key) return key;
  const code = String(issue?.code ?? "").trim();
  if (code) return code;
  const issueId = String(issue?.issueId ?? "").trim();
  if (issueId) return `issue:${issueId}`;
  const fingerprint = String(issue?.fingerprint ?? "").trim();
  if (fingerprint) return `fingerprint:${fingerprint}`;
  return "";
}
/** Returns evidence issue group label for the active Evidence view. */
export function evidenceIssueGroupLabel(row, selected = state.evidenceIssue) {
  return row?.code ?? row?.issueId ?? selected?.issueKey ?? "issue";
}
/** Provides one deterministic issue example message for grouped diagnostics. */
export function evidenceIssueExampleMessage(rows) {
  return stableIssueExampleRows(rows)
    .map(row => String(row?.message ?? row?.reason ?? "").trim())
    .find(Boolean) ?? null;
}
/** Sorts issue rows so grouped examples are deterministic. */
export function stableIssueExampleRows(rows) {
  return [...(rows ?? [])].sort((left, right) =>
    issueStatusRank(left) - issueStatusRank(right)
    || String(left?.filePath ?? "").localeCompare(String(right?.filePath ?? ""))
    || Number(left?.startLine ?? left?.line ?? Number.MAX_SAFE_INTEGER) - Number(right?.startLine ?? right?.line ?? Number.MAX_SAFE_INTEGER)
    || Number(left?.issueRowOrdinal ?? left?.ordinal ?? Number.MAX_SAFE_INTEGER) - Number(right?.issueRowOrdinal ?? right?.ordinal ?? Number.MAX_SAFE_INTEGER)
    || String(left?.message ?? left?.reason ?? "").localeCompare(String(right?.message ?? right?.reason ?? "")));
}
/** Ranks unresolved issue examples before resolved ones. */
export function issueStatusRank(issue) {
  return norm(issue?.status) === "resolved" ? 1 : 0;
}
/** Provides a stable issue location key. */
export function evidenceIssueLocationKey(issue) {
  return [
    issue?.fingerprint,
    issueConcreteEvidenceFilePath(issue),
    issueConcreteEvidenceStartLine(issue),
    issueConcreteEvidenceEndLine(issue),
    issue?.filePath,
    issue?.startLine ?? issue?.line,
    issue?.message,
  ].map(value => value ?? "").join("\u001f");
}
/** Renders the code shapes embedded in one role-specific entry view. */
export function codeShapeDetails(
  entry,
  options: {
    tone?: "before" | "after" | "forbidden" | "issue";
    emptyMessage?: string | null;
    accessibleLabel?: string;
  } = {}) {
  const model = codeShapeModel(entry);
  const {
    tone,
    emptyMessage = null,
    accessibleLabel,
  } = options;
  if (!model && !emptyMessage) return null;
  const section = el(
    "section",
    `code-shape-details${tone ? ` code-shape-details-${tone}` : ""}`);
  if (accessibleLabel) section.setAttribute("aria-label", accessibleLabel);
  if (!model) {
    section.append(el("p", "code-shape-empty", emptyMessage));
    return section;
  }
  const keysList = el("div", "code-shape-key-list");
  for (const shape of model.shapes) {
    keysList.append(codeShapeItem(shape));
  }
  section.append(keysList);
  return section;
}
/** Normalizes one shaped entry into reusable code-shape presentation. */
export function codeShapeModel(entry) {
  const shapeSet = entry?.shapes;
  const shapes = Array.isArray(shapeSet?.shapes)
    ? shapeSet.shapes
      .filter(shape => shape?.key || shape?.representation)
      .map(shape => ({ ...shape, language: shapeSet?.language ?? null }))
    : [];
  if (!shapes.length && (entry?.fallbackKey || entry?.fallbackRepresentation)) {
    shapes.push({
      name: entry?.fallbackName ?? "syntactic",
      key: entry.fallbackKey ?? null,
      representation: entry.fallbackRepresentation ?? null,
      language: entry.language ?? null,
    });
  }
  if (!shapes.length) return null;
  shapes.sort((left, right) =>
    codeShapeNameRank(left?.name) - codeShapeNameRank(right?.name)
    || String(left?.name ?? "").localeCompare(String(right?.name ?? "")));
  return {
    shapes,
  };
}
/** Renders one comparable code shape. */
export function codeShapeItem(shape) {
  const name = String(shape?.name ?? "shape").trim();
  const representation = String(shape?.representation ?? "").trim();
  const row = el("div", `code-shape-key code-shape-key-${norm(name) || "shape"}`);
  row.append(el("span", "code-shape-kind", titleLabel(name)));
  row.append(el("code", "code-shape-representation", representation || "—"));
  return row;
}
/** Ranks comparable code shapes for stable presentation. */
export function codeShapeNameRank(name) {
  const value = norm(name);
  if (value === "syntactic") return 0;
  if (value === "concrete") return 1;
  return 2;
}
/** Provides the effective status for one validation command row. */
export function evidenceValidationStatus(row) {
  const value = norm(row?.status);
  if (["passed", "failed", "missing"].includes(value)) return value;
  if (Number(row?.failedCount) > 0) return "failed";
  if (Number(row?.missingCount) > 0) return "missing";
  if (Number(row?.passedCount) > 0) return "passed";
  return "missing";
}
/** Returns evidence pattern row for the active Evidence view. */
export function evidencePatternRow(snapshot, selected) {
  const rows = evidencePatternRows(snapshot, selected);
  return rows[0] ?? null;
}
/** Provides all raw evidence pattern rows selected by the active route. */
export function evidencePatternRows(snapshot, selected) {
  return (snapshot?.evidence?.patterns ?? []).filter(pattern =>
    (String(selected?.targetId ?? "") === "all" || String(pattern.targetId ?? "") === String(selected?.targetId ?? ""))
    && String(pattern.patternId ?? "") === String(selected?.patternId ?? ""));
}
/** Provides the target id carried by a target detail payload. */
export function evidenceTargetDetailTargetId(detail) {
  return detail?.target?.targetId ?? detail?.targetId ?? detail?.execution?.targetId ?? null;
}
/** Returns evidence contract pattern for the active Evidence view. */
export function evidenceContractPattern(patternId) {
  const catalogPattern = ((activePageData() as LooseRecord | null)?.evidence?.patterns ?? [])
    .find(pattern => String(pattern?.patternId ?? "") === String(patternId ?? ""));
  if (catalogPattern) return catalogPattern;
  for (const detail of state.activePage?.details.values() ?? []) {
    const record = detail as TransformEvidenceEntryBatch;
    if (record?.operation !== "evidence.entry"
      || record.kind !== "pattern"
      || String(record.key ?? "") !== String(patternId ?? "")) continue;
    if (record.summary) return record.summary;
  }
  const data = activePageData() as LooseRecord | null;
  const contract = data?.contract ?? data ?? {};
  const patterns = contractPatterns(contract);
  return patterns.find(pattern => String(pattern.id ?? "") === String(patternId ?? ""));
}
/** Builds file rows from the backend-owned latest evidence location projection. */
export function evidencePatternFileRows(row, snapshot, targetDetails, fileSummaries = []) {
  const details = Array.isArray(targetDetails) ? targetDetails : [targetDetails].filter(Boolean);
  const hydrated = details
    .flatMap(targetDetail => evidencePatternFileRowsForTarget(row, snapshot, targetDetail))
    .sort(evidencePatternCompareLocationRows);
  if (!Array.isArray(fileSummaries) || fileSummaries.length === 0) return hydrated;
  const hydratedByFile = new Map(hydrated.map(file => [
    targetPathKey(file.targetId, file.fileLabel),
    file,
  ]));
  return fileSummaries.map(summary => {
    const key = targetPathKey(summary.targetId, summary.filePath);
    return hydratedByFile.get(key) ?? {
      patternId: row.patternId,
      fileLabel: summary.filePath,
      targetId: summary.targetId,
      file: {
        targetId: summary.targetId,
        filePath: summary.filePath,
        changeType: summary.changeType,
      },
      hasDiff: Boolean(summary.hasDiff),
      detailLoaded: false,
      isForbidden: evidencePatternIsForbidden(
        row,
        evidenceContractPattern(row.patternId)),
      matchCount: Number(summary.instanceCount ?? 0),
      locationCount: Number(summary.locationCount ?? 0),
      instanceStatuses: summary.instanceStatuses ?? [],
      instanceIds: new Set(),
      statuses: new Set((summary.instanceStatuses ?? []).map(status =>
        normalizePatternInstanceStatus(status?.name))),
      locations: new Set(),
      locationDetails: new Map(),
      lines: [],
    };
  }).sort(evidencePatternCompareLocationRows);
}
/** Builds pattern file rows for one target detail payload. */
export function evidencePatternFileRowsForTarget(row, snapshot, targetDetail) {
  const projectedFiles = targetDetail?.patternEvidenceLocations;
  if (!Array.isArray(projectedFiles)) return [];
  const detailTargetId = evidenceTargetDetailTargetId(targetDetail);
  const targetFiles = evidencePatternChangedFiles(detailTargetId ?? row.targetId, snapshot, targetDetail);
  return projectedFiles
    .filter(file => String(file.patternId ?? "") === String(row.patternId ?? ""))
    .flatMap(file => {
      const targetId = file.targetId ?? detailTargetId ?? row.targetId;
      const sourceRow = targetDetail?.pattern;
      const fileLabel = evidencePatternDisplayPath(file.filePath, targetDetail, targetId);
      const indexedChangedFile = evidencePatternFindChangedFile(file.filePath, targetFiles, targetDetail, targetId)
        ?? { targetId, filePath: fileLabel };
      const loadedDetail = state.activePage?.details.get(
        `file:${targetPathKey(targetId, fileLabel)}`) as LooseRecord | undefined;
      const changedFile = loadedDetail?.file
        ? mergeChangedFileDetail(indexedChangedFile, loadedDetail)
        : indexedChangedFile;
      const projectedLocations = [];
      for (const projectedLocation of Array.isArray(file.locations) ? file.locations : []) {
        const key = projectedLocation.key ?? evidencePatternLocationKey(projectedLocation);
        const location = {
          key,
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
          side: projectedLocation.side,
          shapes: projectedLocation.shapes,
          anchors: Array.isArray(projectedLocation.anchors) ? projectedLocation.anchors : [],
        };
        projectedLocations.push(location);
      }
      const locationDetails = new Map(projectedLocations.map(location => [location.key, location]));
      const instanceIds = new Set(projectedLocations.map(location =>
        String(location.instanceId ?? location.key)));
      const statuses = new Set(projectedLocations.map(location =>
        normalizePatternInstanceStatus(location.status)));
      const lines = projectedLocations
        .map(evidencePatternLocationStartLine)
        .filter(Boolean);
      return [{
        patternId: row.patternId,
        fileLabel,
        targetId,
        file: changedFile,
        hasDiff: Boolean(file.hasDiff),
        detailLoaded: true,
        eventSequence: evidenceLatestSourceEventSequence(sourceRow),
        isForbidden: evidencePatternIsForbidden(row, evidenceContractPattern(row.patternId)),
        instanceIds,
        matchCount: instanceIds.size,
        locationCount: locationDetails.size,
        instanceStatuses: [...statuses].map(name => ({
          name,
          count: [...projectedLocations].filter(location =>
            normalizePatternInstanceStatus(location.status) === name).length,
        })),
        statuses,
        locations: new Set(locationDetails.keys()),
        locationDetails,
        lines,
      }];
    })
    .filter(file => file.locationDetails.size > 0)
    .sort(evidencePatternCompareLocationRows);
}
/** Identifies one exact pattern instance location and source range. */
export function evidencePatternLocationKey(fact) {
  return [
    fact.instanceId ?? "",
    norm(fact.snippet || ""),
    fact.startLineNumber || "",
    fact.startColumnNumber || "",
    fact.endLineNumber || "",
    fact.endColumnNumber || "",
  ].join("\u001f");
}
/** Finds a changed-file record that can open the selected diff view for a pattern file. */
export function evidencePatternFindChangedFile(filePath, targetFiles, targetDetail, targetId) {
  const displayPath = evidencePatternDisplayPath(filePath, targetDetail, targetId);
  return targetFiles.find(file => evidenceFileDisplayPath(file) === displayPath) ?? null;
}
/** Returns changed files for one selected pattern detail, preferring detail-loaded patches. */
function evidencePatternChangedFiles(targetId, snapshot, targetDetail) {
  const detailFiles = Array.isArray(targetDetail?.currentFileDiffs)
    ? diffNormalizeCurrentFiles(targetDetail.currentFileDiffs, targetId, null, snapshot)
    : [];
  const files = [
    ...detailFiles,
    ...diffChangedFiles(targetId, snapshot),
  ];
  const seen = new Set();
  return files.filter(file => {
    if (!file?.targetId || !file?.filePath) return false;
    const key = targetPathKey(file.targetId, file.filePath);
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}
/** Returns persisted edit regions whose changed side overlaps one evidence location. */
export function evidenceLocationRelevantEditRegions(row, location) {
  const regions = row?.file?.diffStructure?.editRegions ?? [];
  const selectors = evidenceLocationDiffSelectors(location);
  if (!selectors.length) return [];
  return regions.filter(region =>
    selectors.some(selector => evidenceEditRegionMatchesSelector(region, selector)));
}
/** Returns whether one persisted edit region overlaps one side-aware evidence selector. */
export function evidenceEditRegionMatchesSelector(region, selector) {
  const oldStart = evidencePatternPositiveNumber(region?.oldStart);
  const oldCount = Math.max(0, Number(region?.oldCount) || 0);
  const newStart = evidencePatternPositiveNumber(region?.newStart);
  const newCount = Math.max(0, Number(region?.newCount) || 0);
  return (oldStart && oldCount > 0
      && rangesOverlap(oldStart, oldStart + oldCount - 1, selector?.oldStart, selector?.oldEnd))
    || (newStart && newCount > 0
      && rangesOverlap(newStart, newStart + newCount - 1, selector?.newStart, selector?.newEnd));
}
/** Flattens all matched locations in one file into a single compact diff row stream. */
export function evidenceLocationsRelevantDiffRows(
  row,
  locations,
  contextLines = 3,
  partitionByHunk = false) {
  const file = row?.file;
  if (!file?.rawPatch) return [];
  const hunks = parseUnifiedDiffHunks(file.rawPatch, file.diffStructure?.editRegions ?? []);
  if (!hunks.length) return [];
  const selectorsByHunk = new Map<number, ReturnType<typeof evidenceLocationDiffSelectors>>();
  const unscopedSelectors = [];
  for (const location of locations ?? []) {
    const selectors = evidenceLocationDiffSelectors(location);
    const hunkIndex = partitionByHunk
      ? evidencePatternPositiveNumber(
          location?.hunkIndex ?? location?.raw?.hunk?.hunkIndex)
      : null;
    if (!hunkIndex) {
      unscopedSelectors.push(...selectors);
      continue;
    }
    const existing = selectorsByHunk.get(hunkIndex) ?? [];
    existing.push(...selectors);
    selectorsByHunk.set(hunkIndex, existing);
  }
  if (!unscopedSelectors.length && !selectorsByHunk.size) return [];
  const groups = [];
  for (let hunkIndex = 0; hunkIndex < hunks.length; hunkIndex++) {
    const hunk = hunks[hunkIndex];
    const selectors = [
      ...unscopedSelectors,
      ...(selectorsByHunk.get(hunkIndex + 1) ?? []),
    ];
    if (!selectors.length) continue;
    if (!selectors.some(selector => evidenceDiffHunkMatchesSelector(hunk, selector))) continue;
    groups.push(...evidenceDiffSliceGroups(
      hunk,
      evidenceLocationDiffSlices(hunk, selectors, contextLines),
      hunkIndex));
  }
  if (!groups.length) return [];
  const rows = [...groups[0].rows];
  for (let index = 1; index < groups.length; index++) {
    const previous = groups[index - 1];
    const current = groups[index];
    const omission = evidenceDiffOmissionRow(
      previous.rows,
      current.rows,
      evidenceDiffRowsBetweenGroups(hunks, previous, current));
    if (omission) rows.push(omission);
    rows.push(...current.rows);
  }
  return rows;
}
/** Merges compact slices whose visible source ranges overlap or touch. */
function evidenceDiffSliceGroups(hunk, slices, hunkIndex) {
  const sourceRows = Array.isArray(hunk?.rows) ? hunk.rows : [];
  const candidates = slices
    .map(slice => {
      const indexes = (slice?.rows ?? [])
        .map(row => sourceRows.indexOf(row))
        .filter(index => index >= 0);
      return indexes.length ? {
        hunk,
        hunkIndex,
        start: Math.min(...indexes),
        end: Math.max(...indexes),
        rows: [...slice.rows],
      } : null;
    })
    .filter(Boolean)
    .sort((left, right) => left.start - right.start);
  const groups = [];
  for (const candidate of candidates) {
    const previous = groups[groups.length - 1];
    if (!previous || candidate.start > previous.end + 1) {
      groups.push(candidate);
      continue;
    }
    previous.end = Math.max(previous.end, candidate.end);
    const selectedRows = new Set([...previous.rows, ...candidate.rows]);
    previous.rows = sourceRows.filter(row => selectedRows.has(row));
  }
  return groups;
}
/** Returns patch rows hidden between two selected compact groups. */
function evidenceDiffRowsBetweenGroups(hunks, previous, current) {
  if (previous.hunkIndex === current.hunkIndex) {
    return previous.hunk.rows.slice(previous.end + 1, current.start);
  }
  const hidden = [...previous.hunk.rows.slice(previous.end + 1)];
  for (let index = previous.hunkIndex + 1; index < current.hunkIndex; index++) {
    hidden.push(...(hunks[index]?.rows ?? []));
  }
  hidden.push(...current.hunk.rows.slice(1, current.start));
  return hidden;
}
/** Creates an explicit discontinuity row between separated compact diff groups. */
export function evidenceDiffOmissionRow(
  previousRows,
  currentRows,
  hiddenRows,
  assumeHiddenChanges = false) {
  const oldGap = evidenceDiffLineGap(previousRows, currentRows, "oldLine");
  const newGap = evidenceDiffLineGap(previousRows, currentRows, "newLine");
  if (oldGap === 0 && newGap === 0) return null;
  const hasHiddenChanges = assumeHiddenChanges
    || hiddenRows.some(evidenceDiffRowIsChanged);
  const unchangedCount = hasHiddenChanges
    ? null
    : evidenceDiffUnchangedGapCount(previousRows, currentRows);
  const text = hasHiddenChanges
    ? "… Other changes omitted …"
    : unchangedCount
      ? `… ${unchangedCount} unchanged ${unchangedCount === 1 ? "line" : "lines"} omitted …`
      : "… Lines omitted …";
  return {
    kind: "omitted",
    prefix: "",
    oldLine: evidenceDiffOmissionMarker(previousRows, currentRows, "oldLine"),
    newLine: evidenceDiffOmissionMarker(previousRows, currentRows, "newLine"),
    text,
  };
}
/** Matches an omission marker to the preceding visible line-number width. */
function evidenceDiffOmissionMarker(previousRows, currentRows, field) {
  const precedingLine = [...previousRows]
    .reverse()
    .map(row => Number(row?.[field]))
    .find(line => Number.isFinite(line) && line > 0);
  const followingLine = currentRows
    .map(row => Number(row?.[field]))
    .find(line => Number.isFinite(line) && line > 0);
  const referenceLine = precedingLine ?? followingLine;
  return ".".repeat(referenceLine ? String(referenceLine).length : 1);
}
/** Counts unchanged source lines separating two visible compact diff groups. */
function evidenceDiffUnchangedGapCount(previousRows, currentRows) {
  const oldGap = evidenceDiffLineGap(previousRows, currentRows, "oldLine");
  const newGap = evidenceDiffLineGap(previousRows, currentRows, "newLine");
  return oldGap !== null && oldGap === newGap && oldGap > 0 ? oldGap : null;
}
/** Measures one side's line-number gap between two visible row groups. */
function evidenceDiffLineGap(previousRows, currentRows, field) {
  const previousLines = previousRows
    .map(row => Number(row?.[field]))
    .filter(line => Number.isFinite(line) && line > 0);
  const currentLines = currentRows
    .map(row => Number(row?.[field]))
    .filter(line => Number.isFinite(line) && line > 0);
  if (!previousLines.length || !currentLines.length) return null;
  return Math.max(0, Math.min(...currentLines) - Math.max(...previousLines) - 1);
}
/** Selects matched edit regions with bounded nonblank context from one canonical hunk. */
export function evidenceLocationDiffSlices(hunk, selectors, contextLines = 3) {
  const rows = Array.isArray(hunk?.rows) ? hunk.rows : [];
  const runs = evidenceDiffChangedRuns(rows);
  const changedIndexes = rows
    .map((row, index) => ({ row, index }))
    .filter(item => evidenceDiffRowIsChanged(item.row));
  let matchedIndexes = changedIndexes
    .filter(item => selectors.some(selector => evidenceDiffRowMatchesSelector(item.row, selector)))
    .map(item => item.index);
  if (!matchedIndexes.length) {
    let nearestDistance = Number.POSITIVE_INFINITY;
    for (const item of changedIndexes) {
      const distance = Math.min(...selectors.map(selector =>
        evidenceDiffRowSelectorDistance(item.row, selector)));
      if (distance < nearestDistance) {
        nearestDistance = distance;
        matchedIndexes = [item.index];
      }
      else if (distance === nearestDistance) {
        matchedIndexes.push(item.index);
      }
    }
    if (nearestDistance > contextLines) matchedIndexes = [];
  }
  const matchedRuns = new Map();
  for (const index of matchedIndexes) {
    const run = runs.find(candidate => candidate.start <= index && index <= candidate.end);
    if (!run) continue;
    const key = `${run.start}:${run.end}`;
    const matched = matchedRuns.get(key) ?? { run, indexes: [] };
    matched.indexes.push(index);
    matchedRuns.set(key, matched);
  }
  return [...matchedRuns.values()]
    .sort((left, right) => left.run.start - right.run.start)
    .map(matched => ({
      ...hunk,
      rows: evidenceDiffRowsWithContext(
        rows,
        matched.run,
        evidenceDiffPairedChangedIndexes(rows, matched.run, matched.indexes),
        contextLines),
    }));
}
/** Returns whether one parsed row is a changed diff row. */
export function evidenceDiffRowIsChanged(row) {
  return row?.kind === "added" || row?.kind === "removed";
}
/** Returns whether one changed diff row overlaps one side-aware evidence selector. */
export function evidenceDiffRowMatchesSelector(row, selector) {
  return row?.kind === "removed"
    ? rangesOverlap(row.oldLine, row.oldLine, selector?.oldStart, selector?.oldEnd)
    : row?.kind === "added"
      ? rangesOverlap(row.newLine, row.newLine, selector?.newStart, selector?.newEnd)
      : false;
}
/** Measures one changed row's nearest side-aware distance from an evidence selector. */
export function evidenceDiffRowSelectorDistance(row, selector) {
  if (row?.kind === "removed" && selector?.oldStart) {
    return evidenceLineRangeDistance(row.oldLine, selector.oldStart, selector.oldEnd);
  }
  if (row?.kind === "added" && selector?.newStart) {
    return evidenceLineRangeDistance(row.newLine, selector.newStart, selector.newEnd);
  }
  return Number.POSITIVE_INFINITY;
}
/** Measures one line's distance from an inclusive line range. */
export function evidenceLineRangeDistance(line, start, end) {
  if (!Number.isFinite(line) || !Number.isFinite(start)) return Number.POSITIVE_INFINITY;
  const rangeEnd = Number.isFinite(end) ? end : start;
  if (line < start) return start - line;
  if (line > rangeEnd) return line - rangeEnd;
  return 0;
}
/** Finds contiguous changed runs in one parsed hunk. */
export function evidenceDiffChangedRuns(rows) {
  const runs = [];
  for (let index = 0; index < rows.length;) {
    if (!evidenceDiffRowIsChanged(rows[index])) {
      index++;
      continue;
    }
    const start = index;
    while (index + 1 < rows.length && evidenceDiffRowIsChanged(rows[index + 1])) index++;
    runs.push({ start, end: index });
    index++;
  }
  return runs;
}
/** Pairs exact matched changed rows with the same relative row on the opposite side. */
export function evidenceDiffPairedChangedIndexes(rows, run, matchedIndexes) {
  const removed = [];
  const added = [];
  for (let index = run.start; index <= run.end; index++) {
    if (rows[index]?.kind === "removed") removed.push(index);
    else if (rows[index]?.kind === "added") added.push(index);
  }
  const selected = new Set<number>(matchedIndexes);
  for (const index of matchedIndexes) {
    const side = rows[index]?.kind === "removed" ? removed : added;
    const otherSide = rows[index]?.kind === "removed" ? added : removed;
    const sideIndex = side.indexOf(index);
    if (sideIndex >= 0 && sideIndex < otherSide.length) selected.add(otherSide[sideIndex]);
  }
  return [...selected].sort((left, right) => left - right);
}
/** Adds bounded context around exact matched rows without crossing blanks or other changes. */
export function evidenceDiffRowsWithContext(rows, run, matchedIndexes, contextLines) {
  const before = [];
  for (let count = 0; count < contextLines && run.start - before.length > 0; count++) {
    const candidate = rows[run.start - before.length - 1];
    if (!evidenceDiffRowIsContext(candidate)) break;
    before.unshift(candidate);
  }
  const after = [];
  for (let count = 0; count < contextLines && run.end + after.length + 1 < rows.length; count++) {
    const candidate = rows[run.end + after.length + 1];
    if (!evidenceDiffRowIsContext(candidate)) break;
    after.push(candidate);
  }
  return [
    ...before,
    ...matchedIndexes.map(index => rows[index]),
    ...after,
  ];
}
/** Returns whether one parsed context row is eligible for compact evidence context. */
export function evidenceDiffRowIsContext(row) {
  return row?.kind === "context" && String(row.text ?? "").trim().length > 0;
}
/** Creates hunk selectors from one issue or pattern evidence location. */
export function evidenceLocationDiffSelectors(location) {
  const selectors = [];
  for (const anchor of location?.anchors ?? []) {
    const side = norm(anchor?.side);
    const start = evidencePatternPositiveNumber(anchor?.startLineNumber ?? anchor?.startLine);
    const end = evidencePatternPositiveNumber(anchor?.endLineNumber ?? anchor?.endLine) ?? start;
    if (!start) continue;
    if (side === "old") selectors.push({ oldStart: start, oldEnd: end });
    else if (side === "new") selectors.push({ newStart: start, newEnd: end });
  }
  if (location?.useExactIssueRange) {
    const start = evidencePatternLocationStartLine(location);
    const end = evidencePatternPositiveNumber(location?.endLineNumber) ?? start;
    return start
      ? [{ oldStart: start, oldEnd: end, newStart: start, newEnd: end }]
      : selectors;
  }
  if (selectors.length) return selectors;
  const evidenceStart = evidencePatternPositiveNumber(location?.raw?.evidenceStartLine);
  const evidenceEnd = evidencePatternPositiveNumber(location?.raw?.evidenceEndLine) ?? evidenceStart;
  if (evidenceStart) return [{ newStart: evidenceStart, newEnd: evidenceEnd }];
  const rawHunk = location?.raw?.hunk;
  const oldStart = evidencePatternPositiveNumber(rawHunk?.oldStart ?? rawHunk?.OldStart);
  const oldCount = Number(rawHunk?.oldCount ?? rawHunk?.OldCount ?? 0);
  const newStart = evidencePatternPositiveNumber(rawHunk?.newStart ?? rawHunk?.NewStart);
  const newCount = Number(rawHunk?.newCount ?? rawHunk?.NewCount ?? 0);
  if (oldStart && oldCount) selectors.push({ oldStart, oldEnd: oldStart + oldCount - 1 });
  if (newStart && newCount) selectors.push({ newStart, newEnd: newStart + newCount - 1 });
  const start = evidencePatternLocationStartLine(location);
  const end = evidencePatternPositiveNumber(location?.endLineNumber) ?? start;
  if (start) selectors.push({ oldStart: start, oldEnd: end, newStart: start, newEnd: end });
  return selectors;
}
/** Returns whether a parsed diff hunk overlaps one location selector. */
export function evidenceDiffHunkMatchesSelector(hunk, selector) {
  return rangesOverlap(hunk.oldStart, hunk.oldEnd, selector.oldStart, selector.oldEnd)
    || rangesOverlap(hunk.newStart, hunk.newEnd, selector.newStart, selector.newEnd);
}
/** Returns whether two optional line ranges overlap. */
export function rangesOverlap(leftStart, leftEnd, rightStart, rightEnd) {
  if (!leftStart || !rightStart) return false;
  return Math.max(leftStart, rightStart) <= Math.min(leftEnd ?? leftStart, rightEnd ?? rightStart);
}
/** Returns evidence pattern location start line for the active Evidence view. */
export function evidencePatternLocationStartLine(location) {
  return evidencePatternPositiveNumber(location.startLineNumber)
    ?? evidencePatternPositiveNumber(location.startLine);
}
/** Returns evidence pattern positive number for the active Evidence view. */
export function evidencePatternPositiveNumber(value) {
  const number = Number(value);
  return Number.isFinite(number) && number > 0 ? number : null;
}
/** Returns evidence pattern compare location rows for the active Evidence view. */
export function evidencePatternCompareLocationRows(left, right) {
  return Number(Boolean(right.file)) - Number(Boolean(left.file))
    || compareEvidencePatternLocationText(left.targetId, right.targetId)
    || compareEvidencePatternLocationText(left.fileLabel, right.fileLabel);
}
/** Compares evidence pattern location text for dashboard presentation ordering. */
export function compareEvidencePatternLocationText(left, right) {
  return String(left ?? "").localeCompare(String(right ?? ""), undefined, { numeric: true, sensitivity: "base" });
}
/** Returns evidence pattern row location count for the active Evidence view. */
export function evidencePatternRowLocationCount(row) {
  return row.detailLoaded
    ? row.locations?.size ?? 0
    : Number(row.locationCount ?? 0);
}
/** Returns evidence pattern rows location count for the active Evidence view. */
export function evidencePatternRowsLocationCount(rows) {
  return rows.reduce((total, row) => total + evidencePatternRowLocationCount(row), 0);
}
/** Returns a compact display id for Compose-owned pattern evidence. */
export function evidencePatternDisplayId(patternId) {
  const value = String(patternId ?? "").trim();
  return value.startsWith("compose:") ? value.slice("compose:".length) : value;
}
/** Returns whether pattern evidence is neutral Compose-owned built-in evidence. */
export function evidencePatternIsBuiltIn(row) {
  return norm(row?.patternRole) === "builtin" || String(row?.patternId ?? "").startsWith("compose:");
}
/** Returns evidence pattern is forbidden for the active Evidence view. */
export function evidencePatternIsForbidden(row, contractPattern = null) {
  return contractPattern?.patternGroupLabel === "Forbidden pattern"
    || row.patternRole === "forbidden-pattern";
}
/** Returns evidence pattern display path for the active Evidence view. */
export function evidencePatternDisplayPath(filePath, targetDetail, targetId) {
  const value = String(filePath ?? "file");
  const workspace = targetDetail?.target?.workspaceDirectory;
  if (workspace && value.startsWith(`${workspace}/`)) return value.slice(workspace.length + 1);
  if (targetId) {
    const marker = `/targets/${targetId}/`;
    const markerIndex = value.indexOf(marker);
    if (markerIndex >= 0) return value.slice(markerIndex + marker.length);
  }
  return value;
}
/** Returns pattern operation for the active Evidence view. */
export function patternOperation(pattern) {
  if (isForbiddenPattern(pattern)) return "forbidden";
  if (pattern?.find && pattern?.ensure) return "replace";
  if (pattern?.find) return "delete";
  if (pattern?.ensure) return "insert";
  return pattern?.operation ?? null;
}
/** Provides the user-facing inferred operation label. */
export function patternOperationLabel(pattern) {
  return patternOperationValueLabel(patternOperation(pattern));
}
/** Provides a user-facing operation label from the internal operation value. */
export function patternOperationValueLabel(operation) {
  switch (norm(operation)) {
  case "replace":
  case "modify":
    return "modify";
  case "delete":
  case "remove":
    return "remove";
  case "insert":
  case "add":
    return "insert";
  case "forbidden":
    return "forbidden";
  default:
    return operation ? lowerInitialLabel(operation) : null;
  }
}
