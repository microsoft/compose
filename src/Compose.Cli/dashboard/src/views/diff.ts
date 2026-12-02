////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/diff.ts
//
//  Abstract:
//      Shared unified-diff parsing, alignment, rendering, and presentation.
//

import { diffEvidenceLineChipGroups } from "../diff_evidence";
import { updateDashboardUserPreferences } from "../infrastructure/preferences";
import { nearestVerticalScrollRoot,renderVirtualizedFixedRows } from "../infrastructure/virtualized_rows";
import { el,registerDomDisposer } from "../ui/dom";
import { eventFilterLabel } from "../events";
import { toneClass } from "../ui/presentation";
import { state } from "../state";
import type { DashboardUserPreferences,TransformChangeFact } from "../types";
import { countLabel } from "./view_shared";

/** Parsed row fields shared by every dashboard diff renderer. */
export interface UnifiedDiffRow {
  kind: string;
  prefix?: string;
  oldLine?: string | number;
  newLine?: string | number;
  text?: string;
  editRegion?: unknown;
  displaySide?: "old" | "new";
}

/** One vertically aligned row rendered across old and new diff panes. */
export interface SideBySideDiffRow {
  old: UnifiedDiffRow | null;
  new: UnifiedDiffRow | null;
  paired?: boolean;
}

/** Exact fact overlays for one rendered source line. */
export interface DiffChangeFactDecoration {
  side: "old" | "new";
  start: number;
  end: number;
  facts: TransformChangeFact[];
}

/** One structured atomic fact tooltip entry. */
export interface DiffChangeFactTooltipItem {
  action: string;
  atom: string;
  provenance: string;
  kind: string;
}

/** One rendered code interval split at authoritative fact boundaries. */
export interface DiffCodeSegment {
  start: number;
  end: number;
  text: string;
  highlighted: boolean;
  whitespace: boolean;
  visibleWhitespace: boolean;
  side: "old" | "new" | null;
  facts: TransformChangeFact[];
}

/** Indicator slots that may appear between line numbers and source code. */
type DiffIndicatorType = "marker" | "region" | "issue" | "pattern";

/** Stable indicator order shared by inline and split diff gutters. */
const diffIndicatorOrder: readonly DiffIndicatorType[] = [
  "marker",
  "region",
  "issue",
  "pattern",
];

/** Maximum line length eligible for changed-line pairing. */
const changedLinePairMaxLength = 4096;
/** Maximum whitespace-delimited chunks eligible for changed-line pairing. */
const changedLinePairMaxChunks = 256;
/** Maximum removed-by-added line pairs evaluated for one changed run. */
const changedLinePairMaxCells = 4096;
/** Minimum shared-word similarity used to pair unequal changed-line runs. */
const changedLinePairMinimumSimilarity = 0.25;

/** Merges bounded index metadata with one lazily hydrated changed-file detail. */
export function mergeChangedFileDetail(file, detail) {
  if (!detail?.file) return file;
  const correlatedChangeFacts = Array.isArray(file?.correlatedChangeFacts)
    ? file.correlatedChangeFacts
    : detail.file.correlatedChangeFacts;
  return {
    ...(file ?? {}),
    ...detail.file,
    correlatedChangeFacts,
  };
}

/** Renders one compound file-count plus line totals badge. */
export function dashboardFileChangesBadge(stats, title, className = "") {
  const files = Number(stats?.files) || 0;
  const badge = el("span", `dashboard-change-summary-badge${className}`);
  if (title) badge.title = title;
  badge.setAttribute("aria-label",
    `${countLabel(files, "file")}, ${countLabel(stats.added, "line")} added, ${countLabel(stats.removed, "line")} removed`);
  badge.append(
    el("strong", "dashboard-change-summary-count", String(files)),
    el("span", "dashboard-change-summary-label", files === 1 ? "file" : "files"),
  );
  appendDashboardLineTotals(badge, stats);
  return badge;
}
/** Renders a Diff-header badge containing only added and removed line totals. */
export function dashboardLineTotalsBadge(stats, title) {
  if (!(Number(stats?.added) > 0 || Number(stats?.removed) > 0)) return null;
  const badge = el("span", "dashboard-change-summary-badge dashboard-line-summary-badge");
  if (title) badge.title = title;
  badge.setAttribute("aria-label",
    `${countLabel(stats.added, "line")} added, ${countLabel(stats.removed, "line")} removed`);
  appendDashboardLineTotals(badge, stats);
  return badge;
}
/** Appends colored added and removed line totals to a dashboard badge. */
export function appendDashboardLineTotals(badge, stats) {
  if (stats.added > 0) badge.append(el("span", "dashboard-change-summary-added", `+${stats.added}`));
  if (stats.removed > 0) badge.append(el("span", "dashboard-change-summary-removed", `−${stats.removed}`));
}
/** Returns one rendered diff line with authoritative fact highlights. */
function diffLine(
  kind,
  prefix,
  oldLine,
  newLine,
  value,
  decorations = [],
  editRegion = null,
  indicatorTypes: readonly DiffIndicatorType[] = [],
  side: "inline" | "old" | "new" = "inline",
  changeFacts: readonly DiffChangeFactDecoration[] = [],
  showFactOverlays = true,
  showChangeHighlights = true) {
  const row = el(
    "div",
    `diff-line ${kind} diff-line-${side}${side === "inline" ? "" : " diff-line-split"}`);
  const omitted = kind === "omitted";
  if (omitted) {
    const description = String(value ?? "Lines omitted");
    row.setAttribute("role", "separator");
    row.setAttribute("aria-label", description);
  }
  if (decorations.length) row.classList.add("has-evidence");
  const showRegion = indicatorTypes.includes("region") && editRegion;
  if (showRegion) {
    row.classList.add("diff-edit-region");
    row.dataset.diffRegionOrdinal = String(editRegion.ordinal);
    if (editRegion.start) row.classList.add("diff-edit-region-start");
    if (editRegion.end) row.classList.add("diff-edit-region-end");
  }
  const regionMarker = showRegion
    ? el("button", "diff-line-region")
    : el("span", "diff-line-region");
  if (regionMarker instanceof HTMLButtonElement) {
    regionMarker.type = "button";
    regionMarker.dataset.diffRegionOrdinal = String(editRegion.ordinal);
    regionMarker.dataset.tooltip = `Edit region ${editRegion.ordinal + 1} of ${editRegion.total}`;
    regionMarker.dataset.tooltipAdded = String(editRegion.newCount);
    regionMarker.dataset.tooltipRemoved = String(editRegion.oldCount);
    const regionLabel = `${regionMarker.dataset.tooltip} +${editRegion.newCount} −${editRegion.oldCount}`;
    regionMarker.setAttribute("aria-label", regionLabel);
    regionMarker.setAttribute("aria-pressed", "false");
  }
  const code = el("code");
  appendDiffCode(
    code,
    omitted ? "" : String(value ?? ""),
    changeFacts,
    kind,
    showFactOverlays,
    showChangeHighlights);
  const gutter = el("span", "diff-line-gutter");
  if (side !== "new") {
    gutter.append(el("span", "diff-line-number", oldLine ? String(oldLine) : omitted ? "." : ""));
  }
  if (side !== "old") {
    gutter.append(el("span", "diff-line-number", newLine ? String(newLine) : omitted ? "." : ""));
  }
  const indicators = el("span", "diff-line-indicators");
  indicators.style.gridTemplateColumns = indicatorTypes
    .map(type => type === "marker" ? "24px" : "8px")
    .join(" ");
  if (indicatorTypes.length > 0
      && indicatorTypes[indicatorTypes.length - 1] !== "marker") {
    indicators.classList.add("ends-with-rail");
  }
  for (const type of indicatorTypes) {
    if (type === "marker") {
      indicators.append(el("span", "diff-marker", prefix));
      continue;
    }
    if (type === "region") {
      indicators.append(regionMarker);
      continue;
    }
    const slot = el(
      "span",
      `diff-line-indicator diff-line-indicator-${type}`);
    slot.append(...decorations.filter(decoration =>
      decoration.classList.contains(type)));
    indicators.append(slot);
  }
  gutter.append(indicators);
  row.append(gutter, code);
  return row;
}
/** Appends code split only at authoritative fact boundaries. */
export function appendDiffCode(
  code: HTMLElement,
  value: string,
  facts: readonly DiffChangeFactDecoration[],
  lineKind: string,
  showFactOverlays: boolean,
  showChangeHighlights: boolean,
  showWhitespace = state.userPreferences.showDiffWhitespace): void {
  for (const segment of diffCodeSegments(
    value,
    facts,
    lineKind,
    showWhitespace)) {
    const overlayFacts = showFactOverlays
      ? segment.facts
      : segment.facts.filter(fact =>
        fact.extractionMethod === "pattern-slot");
    const visibleFacts = !segment.whitespace || segment.highlighted
      ? overlayFacts
      : [];
    const patternSlot = visibleFacts.some(fact =>
      fact.extractionMethod === "pattern-slot");
    const highlighted = showChangeHighlights
      && segment.highlighted
      && !patternSlot;
    const diffAuthority = visibleFacts.length > 0
      && visibleFacts.every(fact =>
        String(fact.extractionMethod ?? "").toLowerCase() === "diff"
        || String(fact.atomKind ?? "").toLowerCase() === "whitespace");
    const classes = [
      highlighted ? "diff-change-highlight" : "",
      highlighted && segment.whitespace ? "whitespace" : "",
      segment.visibleWhitespace ? "diff-whitespace-visible" : "",
      visibleFacts.length ? "diff-change-fact" : "",
      diffAuthority ? "diff-change-fact-diff" : "",
      ...new Set(visibleFacts.map(fact => `diff-change-fact-${fact.kind}`)),
    ].filter(Boolean).join(" ");
    const renderedText = segment.visibleWhitespace
      ? visibleDiffWhitespace(segment.text)
      : segment.text;
    if (!classes) {
      code.append(document.createTextNode(renderedText));
      continue;
    }
    const span = el("span", classes, renderedText);
    if (visibleFacts.length) {
      const tooltip = diffChangeFactTooltip(
        visibleFacts,
        segment.text,
        segment.side ?? "new");
      span.dataset.tooltipFacts = JSON.stringify(
        diffChangeFactTooltipItems(
          visibleFacts,
          segment.side ?? "new"));
      span.dataset.tooltip = tooltip;
      span.dataset.changeFactIds = [
        ...new Set(visibleFacts.map(fact => fact.factId)),
      ].join(",");
      span.setAttribute("aria-label", tooltip);
      span.setAttribute("role", "note");
      span.tabIndex = 0;
    }
    code.append(span);
  }
}
/** Projects authoritative fact atoms without computing presentation-only text diffs. */
export function diffCodeSegments(
  value: string,
  facts: readonly DiffChangeFactDecoration[],
  lineKind: string,
  showWhitespace: boolean): DiffCodeSegment[] {
  const factSegments = normalizedDiffFactDecorations(facts, value.length);
  const projected: DiffCodeSegment[] = [];
  let position = 0;
  let factIndex = 0;
  while (position < value.length) {
    const fact = factSegments[factIndex];
    if (fact && position === fact.start) {
      projected.push(createDiffCodeSegment(
        value,
        fact.start,
        fact.end,
        true,
        fact.side,
        fact.facts,
        lineKind,
        showWhitespace));
      position = fact.end;
      factIndex++;
      continue;
    }
    const end = fact?.start ?? value.length;
    projected.push(createDiffCodeSegment(
      value,
      position,
      end,
      false,
      null,
      [],
      lineKind,
      showWhitespace));
    position = end;
  }
  return projected;
}
/** Creates one visible code segment without changing authored text boundaries. */
function createDiffCodeSegment(
  value: string,
  start: number,
  end: number,
  changed: boolean,
  side: "old" | "new" | null,
  facts: TransformChangeFact[],
  lineKind: string,
  showWhitespace: boolean): DiffCodeSegment {
  const text = value.slice(start, end);
  const whitespace = /^\s+$/u.test(text);
  return {
    start,
    end,
    text,
    highlighted: changed && (!whitespace || showWhitespace),
    whitespace,
    visibleWhitespace: whitespace
      && showWhitespace
      && (lineKind === "added" || lineKind === "removed"),
    side,
    facts,
  };
}
/** Coalesces overlapping overlays and contiguous pieces of one operator atom. */
function normalizedDiffFactDecorations(
  facts: readonly DiffChangeFactDecoration[],
  length: number): DiffChangeFactDecoration[] {
  const normalized: DiffChangeFactDecoration[] = [];
  for (const fact of [...(facts ?? [])]
    .map(item => ({
      side: item.side,
      start: Math.max(0, Math.min(length, item.start)),
      end: Math.max(0, Math.min(length, item.end)),
      facts: [...(item.facts ?? [])],
    }))
    .filter(item => item.end > item.start && item.facts.length > 0)
    .sort((left, right) => left.start - right.start || left.end - right.end)) {
    const previous = normalized.at(-1);
    const sharesFact = previous?.facts.some(left =>
      fact.facts.some(right => left.factId === right.factId)) == true;
    const continuesOperator = previous
      && fact.start === previous.end
      && equivalentOperatorFacts(previous, fact);
    if (previous
        && (fact.start < previous.end
          || (fact.start === previous.end && sharesFact)
          || continuesOperator)) {
      previous.end = Math.max(previous.end, fact.end);
      previous.facts = [
        ...new Map(
          [...previous.facts, ...fact.facts]
            .map(item => [item.factId, item])).values(),
      ];
      continue;
    }
    normalized.push(fact);
  }
  return normalized;
}
/** Returns whether adjacent ranges are pieces of the same presented operator change. */
function equivalentOperatorFacts(
  left: DiffChangeFactDecoration,
  right: DiffChangeFactDecoration): boolean {
  if (left.side !== right.side
      || !left.facts.length
      || !right.facts.length
      || [...left.facts, ...right.facts].some(fact =>
        String(fact.atomKind ?? "").toLowerCase() !== "operator")) return false;
  const keys = facts => new Set(facts.map(fact => [
    fact.kind,
    fact.atomKind,
    fact.extractionMethod,
    left.side === "old" ? fact.beforeOwner?.kind : fact.afterOwner?.kind,
  ].join("\u001f")));
  const leftKeys = keys(left.facts);
  const rightKeys = keys(right.facts);
  return leftKeys.size === rightKeys.size
    && [...leftKeys].every(key => rightKeys.has(key));
}
/** Projects normalized source ranges onto one parsed diff row. */
export function diffChangeFactsForLine(
  line: UnifiedDiffRow,
  facts: readonly TransformChangeFact[] = []): DiffChangeFactDecoration[] {
  const side = line.kind === "removed"
    ? "old"
    : line.kind === "added" || line.kind === "forbidden"
      ? "new"
      : null;
  const lineNumber = Number(side === "old" ? line.oldLine : line.newLine);
  const text = String(line.text ?? "");
  if (!side || !Number.isInteger(lineNumber) || lineNumber <= 0) return [];
  const grouped = new Map<string, DiffChangeFactDecoration>();
  for (const fact of facts ?? []) {
    const range = side === "old" ? fact.beforeRange : fact.afterRange;
    if (!range
        || lineNumber < Number(range.startLine)
        || lineNumber > Number(range.endLine)) continue;
    const start = lineNumber === Number(range.startLine)
      ? Number(range.startColumn) - 1
      : 0;
    const end = lineNumber === Number(range.endLine)
      ? Number(range.endColumn) - 1
      : text.length;
    const boundedStart = Math.max(0, Math.min(text.length, start));
    const boundedEnd = Math.max(boundedStart, Math.min(text.length, end));
    if (boundedEnd <= boundedStart) continue;
    const key = `${boundedStart}\u001f${boundedEnd}`;
    const existing = grouped.get(key);
    if (existing) existing.facts.push(fact);
    else {
      grouped.set(key, {
        side,
        start: boundedStart,
        end: boundedEnd,
        facts: [fact],
      });
    }
  }
  return [...grouped.values()].sort((left, right) =>
    left.start - right.start || left.end - right.end);
}
/** Formats the accessible tooltip for one exact fact highlight. */
export function diffChangeFactTooltip(
  facts: readonly TransformChangeFact[],
  _text: string,
  side: "old" | "new"): string {
  return diffChangeFactTooltipItems(facts, side)
    .map(item => `${item.action} ${item.atom} · ${item.provenance}`)
    .join("; ");
}
/** Returns structured tooltip entries for exact fact highlights. */
export function diffChangeFactTooltipItems(
  facts: readonly TransformChangeFact[],
  side: "old" | "new"): DiffChangeFactTooltipItem[] {
  const items = [...new Map((facts ?? []).map(fact => [fact.factId, fact])).values()]
    .map(fact => {
      if (fact.extractionMethod === "pattern-slot") {
        return {
          action: "matches any",
          atom: diffChangeFactDisplayName(fact.atomKind),
          provenance: "pattern placeholder",
          kind: "slot",
        };
      }
      const action = fact.kind === "insert"
        ? "inserted"
        : fact.kind === "delete"
          ? "deleted"
          : "replaced";
      const atom = diffChangeFactDisplayName(
        fact.atomKind ?? "source");
      const rawOwner = diffChangeFactDisplayName(
        side === "old"
          ? fact.beforeOwner?.kind
          : fact.afterOwner?.kind);
      const owner = /[\p{L}\p{N}]/u.test(rawOwner) ? rawOwner : "";
      const provenance = fact.extractionMethod === "lexical"
        ? `lexical match${owner ? ` in ${owner}` : ""}`
        : fact.extractionMethod === "syntactic"
          ? `syntactic match${owner ? ` in ${owner}` : ""}`
          : "source diff fallback";
      return {
        action,
        atom,
        provenance,
        kind: fact.kind,
      };
    });
  return [...new Map(items.map(item => [[
    item.action,
    item.atom,
    item.provenance,
    item.kind,
  ].join("\u001f"), item])).values()];
}
/** Formats one raw fact category or syntax owner for display. */
function diffChangeFactDisplayName(value): string {
  return String(value ?? "")
    .replace(/[-_]+/gu, " ")
    .trim();
}
/** Sums added and removed line counts across the given diff files. */
export function diffLineTotals(files) {
  let added = 0;
  let removed = 0;
  for (const file of files) {
    added += Number(file?.addedLineCount) || 0;
    removed += Number(file?.deletedLineCount) || 0;
  }
  return { added, removed };
}
/** Returns diff evidence options for the active Changes view. */
export function diffEvidenceOptions() {
  return [
    ["all", "All evidence"],
    ["issue", "Issues"],
    ["pattern", "Patterns"],
    ["none", "None"],
  ];
}
/** Returns the shared persisted side-by-side diff presentation toggle. */
export function diffLayoutToggleOption(
  onApplied: (
    preferences: DashboardUserPreferences,
    previous: DashboardUserPreferences) => void,
): [string, string, boolean, (checked: boolean) => void] {
  return [
    "side-by-side",
    "Show side-by-side diffs",
    state.userPreferences.diffLayout === "side-by-side",
    checked => void updateDashboardUserPreferences(
      { diffLayout: checked ? "side-by-side" : "inline" },
      onApplied),
  ];
}
/** Returns diff evidence filter label for the active Changes view. */
export function diffEvidenceFilterLabel(value) {
  return diffEvidenceOptions().find(([option]) => option === value)?.[1] ?? eventFilterLabel(value);
}
/** Returns diff changed files for the active Changes view. */
export function diffChangedFiles(targetId, snapshot) {
  return diffCanonicalFiles(snapshot).filter(file => !targetId || file.targetId === targetId);
}
/** Returns diff canonical files for the active Changes view. */
export function diffCanonicalFiles(snapshot) {
  const files = Array.isArray(snapshot?.currentFileDiffs) ? snapshot.currentFileDiffs : [];
  return diffNormalizeCurrentFiles(files, null, null, snapshot);
}
/** Returns diff normalize current files for the active Changes view. */
export function diffNormalizeCurrentFiles(files, targetId = null, targetWorkspaceDirectory = null, snapshot = null) {
  return files
    .map(file => {
      const resolvedTargetId = file.targetId ?? targetId;
      return {
        ...file,
        targetId: resolvedTargetId,
        targetWorkspaceDirectory: targetWorkspaceDirectory ?? diffSnapshotTargetWorkspaceDirectory(snapshot, resolvedTargetId),
        filePath: file.filePath ?? file.path,
        rawPatch: file.rawPatch ?? "",
      };
    })
    .filter(file => file.targetId && file.filePath);
}
/** Returns diff snapshot target workspace directory for the active Changes view. */
export function diffSnapshotTargetWorkspaceDirectory(snapshot, targetId) {
  if (!snapshot || !targetId) return null;
  const target = (snapshot.targets ?? []).find(candidate => candidate.targetId === targetId);
  return target?.workspaceDirectory ?? target?.path ?? null;
}
/** Returns diff patch unavailable message for the active Changes view. */
export function diffPatchUnavailableMessage() {
  return "Changes for this file are not available.";
}
/** Reports whether is rendered diff line. */
export function isRenderedDiffLine(line) {
  return line.kind === "added" || line.kind === "removed" || line.kind === "context";
}
/** Parses a unified diff patch and decorates authoritative changed regions. */
export function parseUnifiedDiffPatch(diffText, regions = []) {
  const rows = [];
  let oldLine = 0;
  let newLine = 0;
  for (const rawLine of String(diffText ?? "").split(/\r?\n/)) {
    const hunk = /^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@(.*)$/.exec(rawLine);
    if (hunk) {
      oldLine = Number(hunk[1]);
      newLine = Number(hunk[2]);
      rows.push({ kind: "hunk", oldLine: "", newLine: "", prefix: "", text: rawLine });
      continue;
    }
    if (rawLine.startsWith("+") && !rawLine.startsWith("+++")) {
      rows.push({ kind: "added", oldLine: "", newLine: newLine++, prefix: "+", text: rawLine.slice(1) });
      continue;
    }
    if (rawLine.startsWith("-") && !rawLine.startsWith("---")) {
      rows.push({ kind: "removed", oldLine: oldLine++, newLine: "", prefix: "-", text: rawLine.slice(1) });
      continue;
    }
    if (rawLine.startsWith(" ")) {
      rows.push({ kind: "context", oldLine: oldLine++, newLine: newLine++, prefix: "", text: rawLine.slice(1) });
      continue;
    }
    rows.push({ kind: rawLine.startsWith("\\") ? "note" : "meta", oldLine: "", newLine: "", prefix: "", text: rawLine });
  }
  return Array.isArray(regions) && regions.length > 0
    ? decorateDiffRegions(rows, regions)
    : rows;
}
/** Provides parsed unified diff hunks with old/new line ranges. */
export function parseUnifiedDiffHunks(diffText, regions = []) {
  const hunks = [];
  let current = null;
  for (const line of parseUnifiedDiffPatch(diffText, regions)) {
    if (line.kind === "hunk") {
      const parsed = /^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@/.exec(line.text ?? "");
      current = {
        header: line.text,
        oldStart: parsed ? Number(parsed[1]) : null,
        oldEnd: parsed ? Number(parsed[1]) + Math.max(0, Number(parsed[2] ?? 1) - 1) : null,
        newStart: parsed ? Number(parsed[3]) : null,
        newEnd: parsed ? Number(parsed[3]) + Math.max(0, Number(parsed[4] ?? 1) - 1) : null,
        rows: [line],
      };
      hunks.push(current);
      continue;
    }
    if (current && isRenderedDiffLine(line)) current.rows.push(line);
  }
  return hunks;
}
/** Renders unified diff line in the active dashboard view. */
function renderUnifiedDiffLine(
  line,
  evidenceContext,
  indicatorTypes: readonly DiffIndicatorType[],
  pairedChange = false) {
  return diffLine(
    line.kind,
    line.prefix,
    line.oldLine,
    line.newLine,
    line.text,
    diffEvidenceLineMarkers(line, evidenceContext),
    line.editRegion ?? null,
    indicatorTypes,
    "inline",
    diffChangeFactsForLine(line, evidenceContext?.changeFacts),
    evidenceContext?.showFactOverlays !== false,
    shouldHighlightChangedLine(line, pairedChange));
}
/** Renders one old- or new-side diff line with side-specific evidence coordinates. */
function renderSideBySideDiffLine(
  line: UnifiedDiffRow | null,
  side: "old" | "new",
  evidenceContext,
  indicatorTypes: readonly DiffIndicatorType[],
  pairedChange = false) {
  if (!line) {
    const blank = diffLine(
      "blank",
      "",
      "",
      "",
      "",
      [],
      null,
      indicatorTypes,
      side);
    blank.setAttribute("aria-hidden", "true");
    return blank;
  }
  const sideLine = diffRowForSide(line, side);
  return diffLine(
    sideLine.kind,
    sideLine.kind === "context" ? "" : sideLine.prefix,
    sideLine.oldLine,
    sideLine.newLine,
    sideLine.text,
    diffEvidenceLineMarkers(sideLine, evidenceContext),
    sideLine.editRegion ?? null,
    indicatorTypes,
    side,
    diffChangeFactsForLine(sideLine, evidenceContext?.changeFacts),
    evidenceContext?.showFactOverlays !== false,
    shouldHighlightChangedLine(sideLine, pairedChange));
}
/** Highlights fact ranges on changed rows only when old and new lines are paired. */
export function shouldHighlightChangedLine(
  line: UnifiedDiffRow,
  pairedChange = false): boolean {
  return line.kind !== "added" && line.kind !== "removed"
    ? true
    : pairedChange;
}
/** Returns whether one rendered diff slice contains changes on both sides. */
export function hasTwoSidedDiffChanges(rows: readonly UnifiedDiffRow[]): boolean {
  let hasAdded = false;
  let hasRemoved = false;
  for (const row of rows) {
    if (row.kind === "added") hasAdded = true;
    else if (row.kind === "removed") hasRemoved = true;
    if (hasAdded && hasRemoved) return true;
  }
  return false;
}
/** Renders one shared eager or virtualized diff-row collection. */
export function renderUnifiedDiffRows(
  host: HTMLElement,
  rows: readonly UnifiedDiffRow[],
  evidenceContext = null,
  options: {
    authoritativeChangedLineHighlights?: boolean;
    root?: () => HTMLElement | null;
    spanSideBySideHunks?: boolean;
  } = {}): void {
  const root = options.root ?? (() => nearestVerticalScrollRoot(host));
  setDiffLineNumberWidths(host, rows);
  if (state.userPreferences.diffLayout === "side-by-side") {
    return renderSideBySideDiffRows(
      host,
      rows,
      evidenceContext,
      root,
      options.spanSideBySideHunks === true,
      options.authoritativeChangedLineHighlights === true);
  }
  host.classList.remove(
    "diff-side-by-side",
    "diff-single-sided",
    "diff-side-by-side-spanning-hunks");
  const pairedRows = options.authoritativeChangedLineHighlights
    ? new Set(rows.filter(line =>
      line.kind === "added" || line.kind === "removed"))
    : pairedChangedDiffRows(rows);
  const indicatorTypes = diffIndicatorTypes(host, rows, evidenceContext);
  renderDiffRowCollection(
    host,
    rows,
    line => renderUnifiedDiffLine(
      line,
      evidenceContext,
      indicatorTypes,
      pairedRows.has(line)),
    diffRowTextWidth,
    root);
  installDiffHorizontalScrollState(host);
}
/** Sets shared old/new gutter widths from the longest rendered line numbers. */
function setDiffLineNumberWidths(
  host: HTMLElement,
  rows: readonly UnifiedDiffRow[]): void {
  const properties = [
    ["--diff-old-line-number-width", "oldLine"],
    ["--diff-new-line-number-width", "newLine"],
  ] as const;
  for (const [property, field] of properties) {
    const digits = Math.max(
      1,
      ...rows.map(row => String(row[field] ?? ""))
        .filter(value => /^\d+$/u.test(value))
        .map(value => value.length));
    const width = `calc(${digits}ch + 17px)`;
    if (typeof host.style.setProperty === "function") {
      host.style.setProperty(property, width);
    }
    else {
      host.style[property] = width;
    }
  }
}
/** Renders one aligned two-pane diff while sharing vertical window ownership. */
function renderSideBySideDiffRows(
  host: HTMLElement,
  rows: readonly UnifiedDiffRow[],
  evidenceContext,
  root: () => HTMLElement | null,
  spanHunks: boolean,
  authoritativeChangedLineHighlights: boolean): void {
  const alignedRows = alignSideBySideDiffRows(rows);
  const spanningHunks = spanHunks
    && alignedRows.some(row => sideBySideSpanningHunk(row) !== null);
  const oldIndicatorTypes = diffIndicatorTypes(
    host,
    alignedRows.flatMap(row => row.old ? [diffRowForSide(row.old, "old")] : []),
    evidenceContext);
  const newIndicatorTypes = diffIndicatorTypes(
    host,
    alignedRows.flatMap(row => row.new ? [diffRowForSide(row.new, "new")] : []),
    evidenceContext);
  const oldPane = el(
    "div",
    "diff-side-by-side-pane diff-side-by-side-old");
  const newPane = el(
    "div",
    "diff-side-by-side-pane diff-side-by-side-new");
  const oldRows = el("div", "diff-side-by-side-rows");
  const newRows = el("div", "diff-side-by-side-rows");
  const hasOld = alignedRows.some(row =>
    row.old !== null && (!spanningHunks || sideBySideSpanningHunk(row) === null));
  const hasNew = alignedRows.some(row =>
    row.new !== null && (!spanningHunks || sideBySideSpanningHunk(row) === null));
  const singleSide = hasOld === hasNew
    ? null
    : hasNew ? "new" : "old";
  oldPane.setAttribute("role", "region");
  newPane.setAttribute("role", "region");
  oldPane.setAttribute("aria-label", "Before");
  newPane.setAttribute("aria-label", "After");
  oldPane.append(oldRows);
  newPane.append(newRows);
  host.classList.add("diff-side-by-side");
  host.classList.toggle("diff-single-sided", singleSide !== null);
  host.classList.toggle("diff-side-by-side-spanning-hunks", spanningHunks);
  if (singleSide !== "new") {
    host.append(oldPane);
    renderDiffRowCollection(
      oldRows,
      alignedRows,
      row => spanningHunks && sideBySideSpanningHunk(row)
        ? renderSideBySideSpanningHunkPlaceholder(
          "old",
          evidenceContext,
          oldIndicatorTypes)
        : renderSideBySideDiffLine(
          row.old,
          "old",
          evidenceContext,
          oldIndicatorTypes,
          authoritativeChangedLineHighlights || row.paired === true),
      row => diffRowTextWidth(
        spanningHunks && sideBySideSpanningHunk(row) ? null : row.old),
      root);
    installDiffHorizontalScrollState(oldPane);
  }
  if (singleSide !== "old") {
    host.append(newPane);
    renderDiffRowCollection(
      newRows,
      alignedRows,
      row => spanningHunks && sideBySideSpanningHunk(row)
        ? renderSideBySideSpanningHunkPlaceholder(
          "new",
          evidenceContext,
          newIndicatorTypes)
        : renderSideBySideDiffLine(
          row.new,
          "new",
          evidenceContext,
          newIndicatorTypes,
          authoritativeChangedLineHighlights || row.paired === true),
      row => diffRowTextWidth(
        spanningHunks && sideBySideSpanningHunk(row) ? null : row.new),
      root);
    installDiffHorizontalScrollState(newPane);
  }
  if (spanningHunks) {
    const spanningRows = el("div", "diff-side-by-side-spanning-rows");
    const indicatorTypes = diffIndicatorTypes(host, rows, evidenceContext);
    renderDiffRowCollection(
      spanningRows,
      alignedRows,
      row => renderSideBySideSpanningRow(
        sideBySideSpanningHunk(row),
        evidenceContext,
        indicatorTypes),
      row => diffRowTextWidth(sideBySideSpanningHunk(row)),
      root);
    host.append(spanningRows);
  }
  if (!singleSide) {
    linkSideBySideHorizontalScroll(
      host,
      oldPane,
      newPane);
  }
}
/** Returns one side-neutral hunk that can span both split panes. */
function sideBySideSpanningHunk(row: SideBySideDiffRow): UnifiedDiffRow | null {
  const oldHunk = row.old?.kind === "hunk" ? row.old : null;
  const newHunk = row.new?.kind === "hunk" ? row.new : null;
  if (!oldHunk) return newHunk;
  if (!newHunk) return oldHunk;
  return oldHunk.text === newHunk.text ? oldHunk : null;
}
/** Preserves split-row alignment beneath one full-width hunk. */
function renderSideBySideSpanningHunkPlaceholder(
  side: "old" | "new",
  evidenceContext,
  indicatorTypes: readonly DiffIndicatorType[]): HTMLElement {
  const placeholder = renderSideBySideDiffLine(
    null,
    side,
    evidenceContext,
    indicatorTypes);
  placeholder.classList.add("diff-side-by-side-spanning-placeholder");
  return placeholder;
}
/** Renders one full-width hunk or an invisible row-height spacer. */
function renderSideBySideSpanningRow(
  hunk: UnifiedDiffRow | null,
  evidenceContext,
  indicatorTypes: readonly DiffIndicatorType[]): HTMLElement {
  if (hunk) {
    const row = renderUnifiedDiffLine(hunk, evidenceContext, indicatorTypes);
    row.classList.add("diff-side-by-side-spanning-row");
    return row;
  }
  const spacer = el(
    "div",
    "diff-line blank diff-line-inline diff-side-by-side-spanning-placeholder");
  spacer.setAttribute("aria-hidden", "true");
  return spacer;
}
/** Projects one canonical row onto the coordinates rendered by a split pane. */
function diffRowForSide(
  line: UnifiedDiffRow,
  side: "old" | "new"): UnifiedDiffRow {
  return {
    ...line,
    oldLine: side === "old" ? line.oldLine : "",
    newLine: side === "new" ? line.newLine : "",
  };
}
/** Discovers only indicator types that occur in one rendered diff panel. */
function diffIndicatorTypes(
  host: HTMLElement,
  rows: readonly UnifiedDiffRow[],
  evidenceContext): readonly DiffIndicatorType[] {
  const available = new Set<DiffIndicatorType>();
  if (rows.some(row => String(row?.prefix ?? "").length > 0)) {
    available.add("marker");
  }
  if (host.classList.contains("with-regions")
      && state.userPreferences.showDiffEditRegions
      && rows.some(row => row?.editRegion)) {
    available.add("region");
  }
  if (host.classList.contains("with-evidence")
      && state.userPreferences.showDiffEvidence
      && evidenceContext?.items?.length) {
    for (const family of diffEvidenceFamilies(rows, evidenceContext.items)) {
      available.add(family);
    }
  }
  return diffIndicatorOrder.filter(type => available.has(type));
}
/** Finds evidence rail families whose anchors intersect rendered changed lines. */
function diffEvidenceFamilies(
  rows: readonly UnifiedDiffRow[],
  items): ReadonlySet<"issue" | "pattern"> {
  const lineNumbers = {
    old: sortedDiffLineNumbers(rows, "removed", "oldLine"),
    new: sortedDiffLineNumbers(rows, "added", "newLine"),
  };
  const families = new Set<"issue" | "pattern">();
  for (const item of items ?? []) {
    const family = item?.family === "issue" ? "issue" : "pattern";
    if (families.has(family)) continue;
    const matched = (item?.locations ?? []).some(location =>
      (location?.anchors ?? []).some(anchor =>
        (anchor?.side === "old" || anchor?.side === "new")
        && sortedLinesIntersectRange(
          lineNumbers[anchor.side],
          Number(anchor.startLineNumber),
          Number(anchor.endLineNumber ?? anchor.startLineNumber))));
    if (matched) families.add(family);
  }
  return families;
}
/** Returns sorted unique line numbers rendered for one changed side. */
function sortedDiffLineNumbers(
  rows: readonly UnifiedDiffRow[],
  kind: "removed" | "added",
  field: "oldLine" | "newLine"): number[] {
  return [...new Set(rows
    .filter(row => row.kind === kind)
    .map(row => Number(row[field]))
    .filter(Number.isInteger))]
    .sort((left, right) => left - right);
}
/** Reports whether one sorted line-number set intersects an inclusive range. */
function sortedLinesIntersectRange(
  lines: readonly number[],
  start: number,
  end: number): boolean {
  if (!Number.isInteger(start) || !Number.isInteger(end) || start > end) return false;
  let low = 0;
  let high = lines.length;
  while (low < high) {
    const middle = (low + high) >> 1;
    if (lines[middle] < start) low = middle + 1;
    else high = middle;
  }
  return low < lines.length && lines[low] <= end;
}
/** One normalized scroll interval and ideal center for a rendered change. */
interface DiffHorizontalVisibilityRange {
  start: number;
  end: number;
  center: number;
}
/** Returns a centered position shared by the most visibility ranges. */
function preferredDiffScrollProgress(
  ranges: readonly DiffHorizontalVisibilityRange[]): number {
  if (!ranges.length) return 0;
  const events = new Map<number, { starts: number; ends: number }>();
  const centers: number[] = [];
  for (const range of ranges) {
    const start = Math.max(0, Math.min(1, range.start));
    const end = Math.max(start, Math.min(1, range.end));
    centers.push(Math.max(0, Math.min(1, range.center)));
    const startEvent = events.get(start) ?? { starts: 0, ends: 0 };
    startEvent.starts++;
    events.set(start, startEvent);
    const endEvent = events.get(end) ?? { starts: 0, ends: 0 };
    endEvent.ends++;
    events.set(end, endEvent);
  }
  centers.sort((left, right) => left - right);
  const middle = centers.length >> 1;
  const preferredCenter = centers.length % 2
    ? centers[middle]
    : (centers[middle - 1] + centers[middle]) / 2;
  const sortedEvents = [...events.entries()]
    .sort(([left], [right]) => left - right);
  let active = 0;
  let bestCount = 0;
  let bestProgress = 0;
  let bestDistance = Number.POSITIVE_INFINITY;
  const consider = (start: number, end: number, count: number) => {
    const progress = Math.max(start, Math.min(end, preferredCenter));
    const distance = Math.abs(progress - preferredCenter);
    if (count > bestCount
        || (count === bestCount && distance < bestDistance)
        || (count === bestCount
          && distance === bestDistance
          && progress < bestProgress)) {
      bestCount = count;
      bestProgress = progress;
      bestDistance = distance;
    }
  };
  for (let index = 0; index < sortedEvents.length; index++) {
    const [progress, event] = sortedEvents[index];
    const pointCount = active + event.starts;
    consider(progress, progress, pointCount);
    active = pointCount - event.ends;
    const nextProgress = sortedEvents[index + 1]?.[0];
    if (nextProgress !== undefined && nextProgress > progress) {
      consider(progress, nextProgress, active);
    }
  }
  const zeroCount = ranges.filter(range => range.start <= 0).length;
  if (zeroCount === bestCount) return 0;
  return bestProgress;
}
/** Projects materialized row changes into positions supported by one scroll host. */
function diffHorizontalVisibilityRanges(
  host: HTMLElement): DiffHorizontalVisibilityRange[] {
  const extent = Math.max(0, host.scrollWidth - host.clientWidth);
  if (extent <= .5 || host.clientWidth <= 0) return [];
  const hostBounds = host.getBoundingClientRect();
  const gutter = host.querySelector<HTMLElement>(
    ".diff-line:not(.dashboard-virtual-row-sentinel) .diff-line-gutter");
  const context = Number.parseFloat(getComputedStyle(host).fontSize) || 13;
  const leftInset = (gutter?.getBoundingClientRect().width ?? 0) + context;
  const rightEdge = Math.max(leftInset + 1, host.clientWidth - context);
  const availableWidth = Math.max(1, rightEdge - leftInset);
  const ranges: DiffHorizontalVisibilityRange[] = [];
  for (const row of host.querySelectorAll<HTMLElement>(
    ".diff-line:not(.dashboard-virtual-row-sentinel)")) {
    const highlights = row.querySelectorAll<HTMLElement>(
      ".diff-change-highlight");
    if (!highlights.length) continue;
    const firstBounds = highlights[0].getBoundingClientRect();
    const lastBounds = highlights[highlights.length - 1].getBoundingClientRect();
    const left = firstBounds.left - hostBounds.left + host.scrollLeft;
    const right = lastBounds.right - hostBounds.left + host.scrollLeft;
    const fits = right - left <= availableWidth;
    const start = Math.max(
      0,
      Math.min(extent, (fits ? right : left + availableWidth) - rightEdge));
    const end = Math.max(start, Math.min(extent, left - leftInset));
    const center = fits
      ? Math.max(
        0,
        Math.min(
          extent,
          (left + right - leftInset - rightEdge) / 2))
      : start;
    ranges.push({
      start: start / extent,
      end: end / extent,
      center: center / extent,
    });
  }
  return ranges;
}
/** Returns the proportional scroll surfaces owned by one inline or split diff. */
function diffHorizontalScrollHosts(host: HTMLElement): HTMLElement[] {
  if (!host.classList.contains("diff-side-by-side")) return [host];
  return [...host.children].filter((child): child is HTMLElement =>
    child instanceof HTMLElement
    && child.classList.contains("diff-side-by-side-pane"));
}
/** Updates sticky-gutter presentation for one horizontal diff surface. */
function updateDiffHorizontalScrollState(host: HTMLElement): void {
  host.classList.toggle(
    "diff-code-scrolled",
    host.scrollLeft > .5 && host.scrollWidth - host.clientWidth > .5);
}
/**
 * Chooses one initial position from the first materialized row window.
 * Later virtualization and user scrolling retain complete ownership of the host.
 */
export function initializeDiffHorizontalPosition(host: HTMLElement): void {
  host.classList.add("diff-initial-horizontal-position-pending");
  requestAnimationFrame(() => {
    try {
      if (!host.isConnected) return;
      const scrollHosts = diffHorizontalScrollHosts(host);
      const progress = preferredDiffScrollProgress(
        scrollHosts.flatMap(diffHorizontalVisibilityRanges));
      for (const scrollHost of scrollHosts) {
        const extent = Math.max(
          0,
          scrollHost.scrollWidth - scrollHost.clientWidth);
        const position = progress * extent;
        if (Math.abs(scrollHost.scrollLeft - position) > .5) {
          scrollHost.scrollLeft = position;
        }
        updateDiffHorizontalScrollState(scrollHost);
      }
    } finally {
      host.classList.remove("diff-initial-horizontal-position-pending");
    }
  });
}
/** Tracks whether one diff scroll host has moved beyond its sticky gutter. */
function installDiffHorizontalScrollState(host: HTMLElement): void {
  let frame = 0;
  const update = () => {
    frame = 0;
    updateDiffHorizontalScrollState(host);
  };
  const schedule = () => {
    if (frame) return;
    frame = requestAnimationFrame(update);
  };
  const observer = new ResizeObserver(schedule);
  observer.observe(host);
  host.addEventListener("scroll", schedule, { passive: true });
  registerDomDisposer(host, () => {
    host.removeEventListener("scroll", schedule);
    observer.disconnect();
    if (frame) cancelAnimationFrame(frame);
  });
  schedule();
}
/** Links split-pane horizontal positions by proportional scroll progress. */
function linkSideBySideHorizontalScroll(
  host: HTMLElement,
  oldPane: HTMLElement,
  newPane: HTMLElement): void {
  let syncFrame = 0;
  let pendingSource: HTMLElement | null = null;
  let pendingTarget: HTMLElement | null = null;
  const expectedPositions = new Map<HTMLElement, number>();
  const synchronize = () => {
    syncFrame = 0;
    const source = pendingSource;
    const target = pendingTarget;
    pendingSource = null;
    pendingTarget = null;
    if (!source || !target) return;
    const sourceExtent = Math.max(0, source.scrollWidth - source.clientWidth);
    const targetExtent = Math.max(0, target.scrollWidth - target.clientWidth);
    const next = sourceExtent > 0
      ? source.scrollLeft / sourceExtent * targetExtent
      : 0;
    if (Math.abs(target.scrollLeft - next) <= .5) return;
    expectedPositions.set(target, next);
    target.scrollLeft = next;
  };
  const schedule = (source: HTMLElement, target: HTMLElement) => {
    const expected = expectedPositions.get(source);
    if (expected !== undefined && Math.abs(source.scrollLeft - expected) <= .5) {
      expectedPositions.delete(source);
      return;
    }
    expectedPositions.delete(source);
    pendingSource = source;
    pendingTarget = target;
    if (!syncFrame) syncFrame = requestAnimationFrame(synchronize);
  };
  const syncNew = () => schedule(oldPane, newPane);
  const syncOld = () => schedule(newPane, oldPane);
  oldPane.addEventListener("scroll", syncNew, { passive: true });
  newPane.addEventListener("scroll", syncOld, { passive: true });
  registerDomDisposer(host, () => {
    oldPane.removeEventListener("scroll", syncNew);
    newPane.removeEventListener("scroll", syncOld);
    if (syncFrame) cancelAnimationFrame(syncFrame);
    expectedPositions.clear();
  });
}
/** Renders one eager or virtualized fixed-height diff-row collection. */
function renderDiffRowCollection<T>(
  host: HTMLElement,
  rows: readonly T[],
  render: (row: T) => HTMLElement,
  width: (row: T) => number,
  root: () => HTMLElement | null): void {
  renderVirtualizedFixedRows(host, rows, {
    threshold: 400,
    estimatedRowHeight: 19,
    overscanViewports: 3,
    retentionViewports: 1,
    root,
    render,
    width,
  });
}
/** Returns one approximate monospace width used only for virtual sentinels. */
function diffRowTextWidth(row: UnifiedDiffRow | null): number {
  return String(row?.text ?? "").replace(/\t/g, "    ").length;
}
/** Aligns canonical unified rows into old/new visual rows for split rendering. */
export function alignSideBySideDiffRows(
  rows: readonly UnifiedDiffRow[]): SideBySideDiffRow[] {
  const aligned: SideBySideDiffRow[] = [];
  for (let index = 0; index < rows.length;) {
    const row = rows[index];
    if (isOldDiffLine(row) || isNewDiffLine(row)) {
      const changed = [];
      while (index < rows.length
        && (isOldDiffLine(rows[index]) || isNewDiffLine(rows[index]))) {
        changed.push(rows[index++]);
      }
      appendSideBySideChangedRows(aligned, changed);
      continue;
    }
    const next = rows[index + 1];
    if (row.displaySide === "old" && next?.displaySide === "new") {
      aligned.push({ old: row, new: next });
      index += 2;
      continue;
    }
    aligned.push({
      old: row.displaySide === "new" ? null : row,
      new: row.displaySide === "old" ? null : row,
    });
    index++;
  }
  return aligned;
}
/** Aligns one contiguous changed run using shared bounded line pairing. */
function appendSideBySideChangedRows(
  output: SideBySideDiffRow[],
  changed: readonly UnifiedDiffRow[]): void {
  const removed = changed.filter(isOldDiffLine);
  const added = changed.filter(isNewDiffLine);
  const pairs = pairChangedDiffLines(removed, added);
  let oldIndex = 0;
  let newIndex = 0;
  for (const [pairedOldIndex, pairedNewIndex] of pairs) {
    appendSideBySideGap(
      output,
      removed.slice(oldIndex, pairedOldIndex),
      added.slice(newIndex, pairedNewIndex));
    output.push({
      old: removed[pairedOldIndex],
      new: added[pairedNewIndex],
      paired: true,
    });
    oldIndex = pairedOldIndex + 1;
    newIndex = pairedNewIndex + 1;
  }
  appendSideBySideGap(output, removed.slice(oldIndex), added.slice(newIndex));
}
/** Zips unmatched changed rows without inventing semantic correspondence. */
function appendSideBySideGap(
  output: SideBySideDiffRow[],
  removed: readonly UnifiedDiffRow[],
  added: readonly UnifiedDiffRow[]): void {
  const count = Math.max(removed.length, added.length);
  for (let index = 0; index < count; index++) {
    output.push({
      old: removed[index] ?? null,
      new: added[index] ?? null,
    });
  }
}
/** Returns changed rows participating in the shared bounded old/new pairing. */
export function pairedChangedDiffRows(
  rows: readonly UnifiedDiffRow[]): Set<UnifiedDiffRow> {
  const paired = new Set<UnifiedDiffRow>();
  for (let index = 0; index < rows.length;) {
    if (!isOldDiffLine(rows[index]) && !isNewDiffLine(rows[index])) {
      index++;
      continue;
    }
    const changed: UnifiedDiffRow[] = [];
    while (index < rows.length
      && (isOldDiffLine(rows[index]) || isNewDiffLine(rows[index]))) {
      changed.push(rows[index++]);
    }
    const removed = changed.filter(isOldDiffLine);
    const added = changed.filter(isNewDiffLine);
    for (const [oldIndex, newIndex] of pairChangedDiffLines(removed, added)) {
      paired.add(removed[oldIndex]);
      paired.add(added[newIndex]);
    }
  }
  return paired;
}
/** Decorates changed lines using authoritative backend region ranges. */
export function decorateDiffRegions(rows, regions) {
  const oldRows = new Map(rows
    .filter(row => row.kind === "removed" && Number.isInteger(row.oldLine))
    .map(row => [row.oldLine, row]));
  const newRows = new Map(rows
    .filter(row => row.kind === "added" && Number.isInteger(row.newLine))
    .map(row => [row.newLine, row]));
  for (let ordinal = 0; ordinal < regions.length; ordinal++) {
    const region = regions[ordinal];
    const removed = diffRegionRows(
      oldRows,
      Number(region?.oldStart),
      Number(region?.oldCount));
    const added = diffRegionRows(
      newRows,
      Number(region?.newStart),
      Number(region?.newCount));
    decorateDiffRegionRun(removed, ordinal, regions.length, region);
    decorateDiffRegionRun(added, ordinal, regions.length, region);
  }
  return rows;
}
/** Marks one contiguous changed-side run with its authoritative region ordinal. */
function decorateDiffRegionRun(rows, ordinal, total, region) {
  if (rows.length === 0) return;
  for (const row of rows) {
    row.editRegion = {
      ordinal,
      total,
      oldCount: Number(region?.oldCount) || 0,
      newCount: Number(region?.newCount) || 0,
      start: false,
      end: false,
    };
  }
  rows[0].editRegion.start = true;
  rows.at(-1).editRegion.end = true;
}
/** Returns changed rows covered by one authoritative side range. */
function diffRegionRows(rows, start, count) {
  if (!Number.isInteger(start)
    || !Number.isInteger(count)
    || count < 0) return [];
  const selected = [];
  for (let line = start; line < start + count; line++) {
    const row = rows.get(line);
    if (row) selected.push(row);
  }
  return selected;
}
/** Pairs changed lines through linear anchors and bounded gap similarity. */
function pairChangedDiffLines(removed, added) {
  const anchored = pairAnchoredChangedLines(removed, added);
  if (anchored.length > 0) return anchored;
  return removed.length * added.length <= changedLinePairMaxCells
    ? pairChangedLinesBySimilarity(removed, added)
    : pairExactChangedLines(removed, added);
}
/** Pairs unique normalized lines, then resolves only the gaps between anchors. */
function pairAnchoredChangedLines(removed, added) {
  const removedIndexes = uniqueChangedLineIndexes(removed);
  const addedIndexes = uniqueChangedLineIndexes(added);
  const anchors = [];
  let priorNewIndex = -1;
  for (let oldIndex = 0; oldIndex < removed.length; oldIndex++) {
    const key = changedLineAnchorKey(removed[oldIndex].text);
    if (removedIndexes.get(key) !== oldIndex) continue;
    const newIndex = addedIndexes.get(key);
    if (newIndex === undefined || newIndex < 0 || newIndex <= priorNewIndex) continue;
    anchors.push([oldIndex, newIndex]);
    priorNewIndex = newIndex;
  }
  if (anchors.length === 0) return [];
  const pairs = [];
  let oldStart = 0;
  let newStart = 0;
  for (const [oldIndex, newIndex] of anchors) {
    appendChangedLineGapPairs(
      pairs,
      removed.slice(oldStart, oldIndex),
      added.slice(newStart, newIndex),
      oldStart,
      newStart);
    pairs.push([oldIndex, newIndex]);
    oldStart = oldIndex + 1;
    newStart = newIndex + 1;
  }
  appendChangedLineGapPairs(
    pairs,
    removed.slice(oldStart),
    added.slice(newStart),
    oldStart,
    newStart);
  return pairs;
}
/** Appends one bounded gap's relative matches with absolute row indexes. */
function appendChangedLineGapPairs(
  output,
  removed,
  added,
  oldOffset,
  newOffset) {
  if (removed.length === 0 || added.length === 0) return;
  const pairs = removed.length * added.length <= changedLinePairMaxCells
    ? pairChangedLinesBySimilarity(removed, added)
    : pairExactChangedLines(removed, added);
  for (const [oldIndex, newIndex] of pairs) {
    output.push([oldOffset + oldIndex, newOffset + newIndex]);
  }
}
/** Maps unique normalized line keys to indexes and duplicates to -1. */
function uniqueChangedLineIndexes(rows) {
  const indexes = new Map();
  for (let index = 0; index < rows.length; index++) {
    const key = changedLineAnchorKey(rows[index].text);
    indexes.set(key, indexes.has(key) ? -1 : index);
  }
  return indexes;
}
/** Masks volatile decimal runs while retaining stable lexical line identity. */
function changedLineAnchorKey(value) {
  return String(value ?? "").replace(/\d+/gu, "#");
}
/** Converts changed whitespace into visible monospace glyphs. */
export function visibleDiffWhitespace(value) {
  return String(value ?? "")
    .replace(/ /g, "·")
    .replace(/\t/g, "→");
}
/** Pairs corresponding lines inside one bounded changed run. */
function pairChangedLinesBySimilarity(removed, added) {
  const columns = added.length + 1;
  const scores = new Float32Array((removed.length + 1) * columns);
  const decisions = new Uint8Array(removed.length * added.length);
  const similarities = new Float32Array(removed.length * added.length);
  const removedWords = removed.map(row => changedLineWords(row.text));
  const addedWords = added.map(row => changedLineWords(row.text));
  for (let oldIndex = removed.length - 1; oldIndex >= 0; oldIndex--) {
    for (let newIndex = added.length - 1; newIndex >= 0; newIndex--) {
      const similarity = changedLineSimilarity(
        removedWords[oldIndex],
        addedWords[newIndex]);
      similarities[oldIndex * added.length + newIndex] = similarity;
      const match = similarity >= changedLinePairMinimumSimilarity
        ? similarity + scores[(oldIndex + 1) * columns + newIndex + 1]
        : Number.NEGATIVE_INFINITY;
      const skipOld = scores[(oldIndex + 1) * columns + newIndex];
      const skipNew = scores[oldIndex * columns + newIndex + 1];
      let best = skipOld;
      let decision = 2;
      if (skipNew > best) {
        best = skipNew;
        decision = 3;
      }
      if (match >= best) {
        best = match;
        decision = 1;
      }
      scores[oldIndex * columns + newIndex] = best;
      decisions[oldIndex * added.length + newIndex] = decision;
    }
  }
  const pairs = [];
  for (let oldIndex = 0, newIndex = 0;
    oldIndex < removed.length && newIndex < added.length;) {
    const decision = decisions[oldIndex * added.length + newIndex];
    if (decision === 1) {
      pairs.push([oldIndex++, newIndex++]);
    }
    else if (decision === 2) oldIndex++;
    else newIndex++;
  }
  return pairs;
}
/** Pairs monotonic exact lines without constructing a similarity matrix. */
function pairExactChangedLines(removed, added) {
  const addedIndexes = new Map();
  for (let index = 0; index < added.length; index++) {
    const indexes = addedIndexes.get(added[index].text) ?? [];
    indexes.push(index);
    addedIndexes.set(added[index].text, indexes);
  }
  const positions = new Map();
  const pairs = [];
  let priorNewIndex = -1;
  for (let oldIndex = 0; oldIndex < removed.length; oldIndex++) {
    const text = removed[oldIndex].text;
    const indexes = addedIndexes.get(text) ?? [];
    let position = positions.get(text) ?? 0;
    while (position < indexes.length && indexes[position] <= priorNewIndex) position++;
    positions.set(text, position + 1);
    if (position >= indexes.length) continue;
    priorNewIndex = indexes[position];
    pairs.push([oldIndex, priorNewIndex]);
  }
  return pairs;
}
/** Splits one line into alternating whitespace and non-whitespace chunks. */
function changedLineChunks(value) {
  return String(value ?? "").match(/\s+|\S+/gu) ?? [];
}
/** Returns bounded non-whitespace chunks used for line pairing. */
function changedLineWords(value) {
  if (value.length > changedLinePairMaxLength) return null;
  const words = changedLineChunks(value).filter(chunk => !/^\s+$/u.test(chunk));
  return words.length <= changedLinePairMaxChunks ? words : null;
}
/** Scores shared non-whitespace chunks without running a character diff. */
function changedLineSimilarity(leftChunks, rightChunks) {
  if (!leftChunks?.length || !rightChunks?.length) return 0;
  const counts = new Map();
  for (const chunk of leftChunks) counts.set(chunk, (counts.get(chunk) ?? 0) + 1);
  let shared = 0;
  for (const chunk of rightChunks) {
    const count = counts.get(chunk) ?? 0;
    if (count === 0) continue;
    counts.set(chunk, count - 1);
    shared++;
  }
  const chunkSimilarity = (2 * shared) / (leftChunks.length + rightChunks.length);
  if (chunkSimilarity > 0
    || leftChunks.length !== 1
    || rightChunks.length !== 1) return chunkSimilarity;
  return changedLineCommonEdgeSimilarity(leftChunks[0], rightChunks[0]);
}
/** Scores shared prefix and suffix text for otherwise unpaired single-token lines. */
function changedLineCommonEdgeSimilarity(left, right) {
  const { prefix, suffix } = changedLineCommonEdges(left, right);
  return (2 * (prefix + suffix)) / (left.length + right.length);
}
/** Returns non-overlapping shared prefix and suffix lengths. */
function changedLineCommonEdges(left, right) {
  let prefix = 0;
  while (prefix < left.length
    && prefix < right.length
    && left[prefix] === right[prefix]) prefix++;
  let suffix = 0;
  while (suffix < left.length - prefix
    && suffix < right.length - prefix
    && left[left.length - suffix - 1] === right[right.length - suffix - 1]) suffix++;
  return { prefix, suffix };
}
/** Returns whether one row belongs in the old split pane. */
function isOldDiffLine(line) {
  return line?.kind === "removed";
}
/** Returns whether one row belongs in the new split pane. */
function isNewDiffLine(line) {
  return line?.kind === "added" || line?.kind === "forbidden";
}
/** Returns diff evidence line markers for the active Changes view. */
export function diffEvidenceLineMarkers(line, context) {
  if (!state.userPreferences.showDiffEvidence) return [];
  if (!context?.items?.length) return [];
  return diffEvidenceLineChipGroups(context.items, line).map(diffEvidenceLineMarker);
}
/** Provides one compact line-level evidence marker. */
export function diffEvidenceLineMarker(group) {
  const familyClass = group.family ? ` ${String(group.family).replace(/[^a-z0-9_-]/gi, "-").toLowerCase()}` : "";
  const href = group.href;
  const marker = el(href ? "a" : "span", `diff-evidence-marker${familyClass} ${toneClass(group.tone)}`);
  const tooltip = diffEvidenceMarkerTooltip(group);
  if (href) marker.setAttribute("href", href);
  else {
    marker.setAttribute("role", "note");
    marker.tabIndex = 0;
  }
  marker.setAttribute("aria-label", tooltip);
  marker.setAttribute("data-tooltip", tooltip);
  if (group.issueTooltips?.length) {
    marker.dataset.tooltipIssues = JSON.stringify(group.issueTooltips);
  }
  if (group.patternTooltips?.length) {
    marker.dataset.tooltipPatterns = JSON.stringify(group.patternTooltips);
  }
  marker.addEventListener("click", event => event.stopPropagation());
  return marker;
}
/** Provides a compact evidence marker tooltip. */
export function diffEvidenceMarkerTooltip(group) {
  if (group.issueTooltips?.length) {
    return group.issueTooltips
      .map(item => `${item.code} · ${item.status} · ${item.detail}`)
      .join("; ");
  }
  if (group.patternTooltips?.length) {
    return group.patternTooltips
      .map(item => `${item.id} · ${item.status} · ${item.detail}`)
      .join("; ");
  }
  if (group.count > 1 && group.title) return group.title;
  const detail = group.title ? ` — ${group.title}` : "";
  return `${group.label}${detail}`;
}
