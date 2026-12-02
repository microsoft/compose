////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      diff_evidence.ts
//
//  Abstract:
//      Pure helpers for rendering explicit diff evidence anchors.
//

/** Defines a normalized diff evidence anchor. */
export interface DiffEvidenceAnchor {
  side: "old" | "new";
  rowKind: "removed" | "added";
  startLineNumber: number;
  endLineNumber?: number;
  snippet?: string;
}

/** Loosely typed anchor shape as received from server evidence payloads before normalization. */
interface DiffEvidenceAnchorInput {
  side?: unknown;
  rowKind?: unknown;
  startLineNumber?: unknown;
  endLineNumber?: unknown;
  snippet?: unknown;
}

/** Loosely typed location shape carrying unnormalized diff evidence anchors. */
interface DiffEvidenceLocationInput {
  anchors?: DiffEvidenceAnchorInput[];
}

/** Defines a rendered diff line shape used by explicit evidence matching. */
export interface DiffEvidenceLine {
  kind?: string;
  oldLine?: number | string;
  newLine?: number | string;
}

/** Defines a normalized diff evidence location shape. */
export interface DiffEvidenceLocation {
  key?: string;
  instanceId?: string;
  status?: string;
  reason?: string;
  startLineNumber?: number;
  startColumnNumber?: number;
  endLineNumber?: number;
  endColumnNumber?: number;
  editKey?: string;
  factId?: string;
  snippet?: string;
  anchors?: DiffEvidenceAnchor[];
}

/** Defines one structured issue marker tooltip entry. */
export interface DiffEvidenceIssueTooltip {
  code: string;
  status: string;
  detail: string;
}

/** Defines one structured pattern marker tooltip entry. */
export interface DiffEvidencePatternTooltip {
  id: string;
  status: string;
  detail: string;
}

/** Defines a normalized diff evidence item shape. */
export interface DiffEvidenceItem {
  family?: string;
  key?: string;
  patternId?: string;
  issueKey?: string;
  role?: string;
  title?: string;
  href?: string;
  markerLabel?: string;
  markerTitle?: string;
  markerTone?: string;
  statusLabel?: string;
  issueTooltip?: DiffEvidenceIssueTooltip;
  locations?: DiffEvidenceLocation[];
}

/** Defines one aggregated inline evidence chip. */
export interface DiffEvidenceLineChipGroup {
  label: string;
  count: number;
  tone: string;
  title: string;
  href?: string;
  role?: string;
  family?: string;
  issueTooltips?: DiffEvidenceIssueTooltip[];
  patternTooltips?: DiffEvidencePatternTooltip[];
}

/** Returns normalized anchors attached to a projected evidence location. */
export function diffEvidenceLocationAnchors(
  location: DiffEvidenceLocationInput | null | undefined): DiffEvidenceAnchor[] {
  if (!Array.isArray(location?.anchors)) return [];
  return location.anchors
    .map(anchor => {
      const side = normalizedAnchorSide(anchor?.side);
      const rowKind = normalizedAnchorRowKind(anchor?.rowKind);
      const startLineNumber = positiveNumber(anchor?.startLineNumber);
      if (!side || !rowKind || !startLineNumber) return null;
      const endLineNumber = positiveNumber(anchor?.endLineNumber);
      const result: DiffEvidenceAnchor = {
        side,
        rowKind,
        startLineNumber,
        endLineNumber: endLineNumber && endLineNumber !== startLineNumber ? endLineNumber : undefined,
        snippet: stringValue(anchor?.snippet),
      };
      return result;
    })
    .filter((anchor): anchor is DiffEvidenceAnchor => anchor !== null);
}

/** Returns the concrete anchors from the location that intersect the rendered diff line. */
export function diffEvidenceAnchorsForLine(location: DiffEvidenceLocation, line: DiffEvidenceLine): DiffEvidenceAnchor[] {
  const expectedSide = diffEvidenceLineSide(line);
  if (!expectedSide) return [];
  const lineNumber = expectedSide === "old"
    ? positiveNumber(line.oldLine)
    : positiveNumber(line.newLine);
  if (!lineNumber) return [];
  return (location.anchors ?? [])
    .filter(anchor => anchor.side === expectedSide)
    .filter(anchor => lineNumber >= anchor.startLineNumber && lineNumber <= (anchor.endLineNumber ?? anchor.startLineNumber));
}

/** Returns aggregated chip groups for a rendered diff line. */
export function diffEvidenceLineChipGroups(items: DiffEvidenceItem[] | undefined, line: DiffEvidenceLine): DiffEvidenceLineChipGroup[] {
  if (!items?.length) return [];
  const groups = new Map<string, {
    count: number;
    tone: string;
    labels: Set<string>;
    markerLabels: Set<string>;
    titles: Set<string>;
    snippets: Set<string>;
    markerTitles: Set<string>;
    hrefs: Set<string>;
    roles: Set<string>;
    families: Set<string>;
    issueTooltips: Map<string, DiffEvidenceIssueTooltip>;
    patternTooltips: Map<string, DiffEvidencePatternTooltip>;
  }>();
  const seen = new Set<string>();
  for (const item of items) {
    for (const location of item.locations ?? []) {
      const anchors = diffEvidenceAnchorsForLine(location, line);
      for (const anchor of anchors) {
        const family = item.family ?? "pattern";
        const rawStatus = location.status ?? item.statusLabel;
        const statusValue = family === "pattern"
          ? normalizePatternInstanceStatus(rawStatus)
          : normalizedString(rawStatus) || "unresolved";
        const label = item.markerLabel ?? `${item.role ?? "evidence"} · ${statusValue}`;
        const tone = item.markerTone ?? patternInstanceStatusTone(statusValue);
        const matchKey = [
          item.patternId ?? "",
          item.issueKey ?? "",
          item.key ?? "",
          location.key ?? "",
          anchor.side,
          anchor.startLineNumber,
          anchor.endLineNumber ?? "",
          item.family ?? "",
          label,
        ].join("\u001f");
        if (seen.has(matchKey)) continue;
        seen.add(matchKey);
        const groupKey = family;
        let group = groups.get(groupKey);
        if (!group) {
          group = {
            count: 0,
            tone,
            labels: new Set(),
            markerLabels: new Set(),
            titles: new Set(),
            snippets: new Set(),
            markerTitles: new Set(),
            hrefs: new Set(),
            roles: new Set(),
            families: new Set(),
            issueTooltips: new Map(),
            patternTooltips: new Map(),
          };
          groups.set(groupKey, group);
        }
        group.count += 1;
        group.tone = diffEvidenceStrongerTone(group.tone, tone);
        group.labels.add(label);
        group.markerLabels.add(String(item.markerLabel ?? label));
        if (item.title) group.titles.add(String(item.title));
        if (item.markerTitle) group.markerTitles.add(String(item.markerTitle));
        if (item.href) group.hrefs.add(String(item.href));
        if (item.role) group.roles.add(String(item.role));
        if (item.issueTooltip) {
          group.issueTooltips.set(
            item.issueKey ?? item.key ?? item.issueTooltip.code,
            item.issueTooltip);
        }
        if (family === "pattern") {
          const id = String(item.patternId ?? item.key ?? "pattern");
          const status = normalizePatternInstanceStatus(location.status ?? item.statusLabel);
          const detail = String(location.reason ?? "").trim();
          group.patternTooltips.set(
            `${id}\u001f${status}\u001f${detail}`,
            { id, status, detail });
        }
        group.families.add(family);
        const snippet = stringValue(location.snippet ?? anchor.snippet);
        if (snippet) group.snippets.add(snippet);
      }
    }
  }
  return [...groups.values()].map(group => {
    const family = [...group.families][0];
    const baseLabel = family === "issue"
      ? "issue evidence"
      : family === "pattern"
        ? "pattern evidence"
        : [...group.labels][0] ?? "evidence";
    const label = group.count > 1 ? `${baseLabel} \u00d7${group.count}` : ([...group.labels][0] ?? baseLabel);
    const labelTitle = group.count > 1 || group.labels.size > 1 ? [...group.labels].join("; ") : "";
    const title = diffEvidenceLineChipGroupTitle(group, labelTitle);
    return {
      label,
      count: group.count,
      tone: group.tone,
      title,
      href: [...group.hrefs][0],
      role: [...group.roles][0],
      family,
      issueTooltips: [...group.issueTooltips.values()],
      patternTooltips: [...group.patternTooltips.values()],
    };
  });
}

/** Returns the tooltip title for a collapsed evidence marker group. */
function diffEvidenceLineChipGroupTitle(group: {
  count: number;
  labels: Set<string>;
  markerLabels: Set<string>;
  markerTitles: Set<string>;
  titles: Set<string>;
  snippets: Set<string>;
}, labelTitle: string): string {
  const markerTitles = [...group.markerTitles];
  if (group.count > 1) {
    const groupStatus = diffEvidenceLineChipGroupStatus(group.markerLabels);
    const fallbackDetails = [
      groupStatus === "mixed" ? labelTitle : "",
      [...group.titles].join("; "),
      [...group.snippets].join("; "),
    ].filter(Boolean);
    const details = markerTitles.length ? markerTitles.join("; ") : fallbackDetails.join("; ");
    const lead = groupStatus ? `${groupStatus} (${group.count}x)` : `${group.count}x`;
    return details ? `${lead} — ${details}` : lead;
  }
  if (markerTitles.length) return markerTitles.join("; ");
  return [
    labelTitle,
    [...group.titles].join("; "),
    [...group.snippets].join("; "),
  ].filter(Boolean).join(": ");
}

/** Returns the status label for an aggregated evidence marker group. */
function diffEvidenceLineChipGroupStatus(labels: Set<string>): string {
  const values = [...labels].map(value => String(value ?? "").trim()).filter(Boolean);
  if (!values.length) return "";
  const unique = [...new Set(values)];
  return unique.length === 1 ? unique[0] : "mixed";
}

/** Returns the stronger marker tone for a collapsed evidence family. */
function diffEvidenceStrongerTone(left: string, right: string): string {
  return diffEvidenceToneRank(right) < diffEvidenceToneRank(left) ? right : left;
}

/** Provides marker tone priority. */
function diffEvidenceToneRank(tone: string): number {
  switch (normalizedString(tone)) {
    case "error":
      return 0;
    case "warning":
      return 1;
    case "success":
      return 2;
    case "info":
      return 3;
    default:
      return 4;
  }
}

/** Returns the tone for one normalized pattern instance status. */
export function patternInstanceStatusTone(statusValue: unknown): string {
  switch (normalizedString(statusValue)) {
    case "unresolved":
    case "unverified":
      return "warning";
    case "resolved":
      return "success";
    default:
      return "neutral";
  }
}

/** Returns the diff side owned by a rendered diff line. */
function diffEvidenceLineSide(line: DiffEvidenceLine): "old" | "new" | null {
  if (line?.kind === "removed") return "old";
  if (line?.kind === "added") return "new";
  return null;
}

/** Restricts one exact pattern instance to the dashboard status vocabulary. */
export function normalizePatternInstanceStatus(value: unknown): "resolved" | "unresolved" | "unverified" {
  const status = normalizedString(value);
  return status === "resolved" || status === "unresolved" || status === "unverified"
    ? status
    : "unverified";
}

/** Normalizes an anchor side. */
function normalizedAnchorSide(value: unknown): "old" | "new" | null {
  const normalized = normalizedString(value);
  return normalized === "old" || normalized === "new" ? normalized : null;
}

/** Normalizes an anchor row kind. */
function normalizedAnchorRowKind(value: unknown): "removed" | "added" | null {
  const normalized = normalizedString(value);
  return normalized === "removed" || normalized === "added" ? normalized : null;
}

/** Returns a positive number when the value is a valid 1-based line number. */
function positiveNumber(value: unknown): number | null {
  const number = Number(value);
  return Number.isFinite(number) && number > 0 ? number : null;
}

/** Returns a trimmed string, or undefined when empty. */
function stringValue(value: unknown): string | undefined {
  const text = String(value ?? "").trim();
  return text || undefined;
}

/** Returns a normalized lower-case string. */
function normalizedString(value: unknown): string {
  return String(value ?? "").trim().toLowerCase();
}
