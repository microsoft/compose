////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/review.ts
//
//  Abstract:
//      Lightweight review selectors over the normalized backend review index.
//

import type {
TransformReviewChange,
TransformReviewFileSummary,
TransformReviewIndex,
TransformReviewIssueSummary,
TransformReviewLocation,
TransformReviewPageIndex,
TransformReviewPageStats,
TransformReviewPatternSummary,
} from "../types";
import { targetPathKey } from "../infrastructure/identities";

/** Issue details hydrated with their normalized location. */
export interface ReviewIssue extends TransformReviewIssueSummary {
  targetId: string;
}

/** Pattern details hydrated with their normalized location. */
export interface ReviewPattern extends TransformReviewPatternSummary {
  targetId: string;
}

/** One backend-projected changed-file child with its canonical Review scope. */
export interface ReviewChangeFile extends TransformReviewFileSummary {
  scopeKey: string;
}

/** One backend-projected mechanical change with hydrated locations. */
export interface ReviewChangeGroup {
  key: string;
  editGroupId: string;
  shapeName: string;
  removed?: string;
  added?: string;
  label: string;
  rationale?: string;
  isUnclassified: boolean;
  locationKeys: string[];
  fileKeys: string[];
  fileScopeKeys: string[];
  targetIds: string[];
  stats: TransformReviewPageStats;
  targetStats: Record<string, TransformReviewPageStats>;
  searchText: string;
  detailLoaded: boolean;
  locations: TransformReviewLocation[];
  files: ReviewChangeFile[];
  issues: ReviewIssue[];
  patterns: ReviewPattern[];
}

/** Page-owned metadata and progressively loaded locations for one change. */
export interface ReviewChangeHydration {
  change: TransformReviewChange;
  locations: Record<string, TransformReviewLocation>;
  issues: Record<string, TransformReviewIssueSummary>;
  patterns: Record<string, TransformReviewPatternSummary>;
  files?: ReviewChangeFile[];
}

/** One backend-projected recursive review group with hydrated direct changes. */
export interface ReviewGroup {
  key: string;
  groupId: string;
  parentKey?: string;
  label: string;
  description?: string;
  kind?: string;
  childGroups: ReviewGroup[];
  changes: ReviewChangeGroup[];
  editCount: number;
  stats: TransformReviewPageStats;
}

/** Complete recursive review presentation state. */
export interface ReviewIndexProjection {
  status: "empty" | "pending" | "ready" | "partial";
  reason?: string;
  groups: ReviewGroup[];
  changeCount: number;
  editCount: number;
  fileCount: number;
}

/** Selects and hydrates the server-projected recursive review group tree. */
export function reviewIndexProjection(
  snapshot: TransformReviewIndex | null | undefined,
  details: Record<string, ReviewChangeHydration> = {},
): ReviewIndexProjection {
  const visiting = new Set<string>();
  const hydrateGroup = (groupKey: string): ReviewGroup | null => {
    const group = snapshot?.groups?.[groupKey];
    if (!group) return null;
    if (!visiting.add(groupKey)) {
      throw new Error(`Review group cycle includes ${groupKey}`);
    }
    const changes = (group.changeKeys ?? []).flatMap(changeKey => {
      const change = snapshot?.changes?.[changeKey];
      return change ? [hydrateReviewChange(
        change,
        details[changeKey],
        snapshot?.locations ?? {},
        snapshot?.issues ?? {},
        snapshot?.patterns ?? {},
      )] : [];
    });
    const childGroups = (group.childGroupKeys ?? [])
      .map(hydrateGroup)
      .filter((child): child is ReviewGroup => child !== null);
    visiting.delete(groupKey);
    return {
      key: group.key,
      groupId: group.groupId,
      parentKey: group.parentKey,
      label: group.label,
      description: group.description,
      kind: group.kind,
      childGroups,
      changes,
      editCount: group.editCount,
      stats: group.stats,
    };
  };
  const groups = (snapshot?.rootGroupKeys ?? [])
    .map(hydrateGroup)
    .filter((group): group is ReviewGroup => group !== null);
  return {
    status: reviewGroupingStatus(snapshot?.status),
    reason: snapshot?.reason,
    groups,
    changeCount: snapshot?.changeCount ?? 0,
    editCount: snapshot?.editCount ?? 0,
    fileCount: snapshot?.fileCount ?? 0,
  };
}

/** Hydrates normalized location references used by review rendering and filters. */
function hydrateReviewChange(
  change: TransformReviewChange,
  detail?: ReviewChangeHydration,
  fallbackLocations: Record<string, TransformReviewLocation> = {},
  fallbackIssues: Record<string, TransformReviewIssueSummary> = {},
  fallbackPatterns: Record<string, TransformReviewPatternSummary> = {},
): ReviewChangeGroup {
  const value = detail?.change
    ? { ...change, ...detail.change }
    : change;
  const locations = detail?.locations ?? fallbackLocations;
  const issues = detail?.issues ?? fallbackIssues;
  const patterns = detail?.patterns ?? fallbackPatterns;
  const locationKeys = value.locationKeys ?? [];
  const hydratedLocations = locationKeys.flatMap(key => locations?.[key] ? [locations[key]] : []);
  const stats = change.stats ?? {
    locationCount: locationKeys.length,
    fileCount: new Set(hydratedLocations.map(location =>
      targetPathKey(location.targetId, location.file))).size,
    addedLineCount: hydratedLocations.reduce((total, location) => total + (Number(location.newCount) || 0), 0),
    deletedLineCount: hydratedLocations.reduce((total, location) => total + (Number(location.oldCount) || 0), 0),
  };
  const loadedLocationKeysByTarget = Object.fromEntries(
    uniqueTargetIds(hydratedLocations).map(targetId => [
      targetId,
      hydratedLocations
        .filter(location => location.targetId === targetId)
        .map(location => location.key),
    ]));
  const targetStats = change.targetStats ?? Object.fromEntries(
    Object.entries(loadedLocationKeysByTarget).map(([targetId, keys]) => {
      const keySet = new Set(keys);
      const targetLocations = hydratedLocations.filter(location => keySet.has(location.key));
      return [targetId, {
        locationCount: targetLocations.length,
        fileCount: new Set(targetLocations.map(location => location.file)).size,
        addedLineCount: targetLocations.reduce((total, location) => total + (Number(location.newCount) || 0), 0),
        deletedLineCount: targetLocations.reduce((total, location) => total + (Number(location.oldCount) || 0), 0),
      }];
    }));
  return {
    key: change.key,
    editGroupId: value.editGroupId,
    shapeName: value.shapeName,
    removed: value.removed,
    added: value.added,
    label: value.label,
    rationale: value.rationale,
    isUnclassified: value.isUnclassified,
    locationKeys,
    fileKeys: change.fileKeys ?? [...new Set(hydratedLocations.map(location =>
      targetPathKey(location.targetId, location.file)))],
    fileScopeKeys: change.fileScopeKeys ?? [],
    targetIds: change.targetIds ?? uniqueTargetIds(hydratedLocations),
    stats,
    targetStats,
    searchText: String(change.searchText ?? ""),
    detailLoaded: Boolean(detail) || hydratedLocations.length === stats.locationCount,
    locations: hydratedLocations,
    files: detail?.files ?? [],
    issues: (value.issueKeys ?? []).flatMap(key =>
      issues?.[key] ? [hydrateReviewIssue(issues[key], locations)] : []),
    patterns: (value.patternKeys ?? []).flatMap(key =>
      patterns?.[key] ? [hydrateReviewPattern(patterns[key], locations)] : []),
  };
}

/** Restores canonical dictionary keys and compact target facts after initial page parsing. */
export function normalizeReviewPageIndex(snapshot: TransformReviewPageIndex): TransformReviewIndex {
  const changes = Object.fromEntries(Object.entries(snapshot.changes ?? {}).map(([key, change]) => [
    key,
    {
      ...change,
      key,
      shapeName: "",
      locationKeys: [],
      issueKeys: [],
      patternKeys: [],
      targetStats: Object.fromEntries((change.targetIds ?? []).map((targetId, index) => [
        targetId,
        {
          locationCount: Number(change.targetLocationCounts?.[index]) || 0,
          fileCount: Number(change.targetFileCounts?.[index]) || 0,
          addedLineCount: Number(change.targetAddedLineCounts?.[index]) || 0,
          deletedLineCount: Number(change.targetDeletedLineCounts?.[index]) || 0,
        },
      ])),
    },
  ]));
  const groups = Object.fromEntries(Object.entries(snapshot.groups ?? {}).map(([key, group]) => [
    key,
    { ...group, key },
  ]));
  return {
    ...snapshot,
    groups,
    changes,
    locations: {},
    issues: {},
    patterns: {},
  };
}

/** Returns distinct target identities represented by loaded location rows. */
function uniqueTargetIds(locations: TransformReviewLocation[]): string[] {
  return [...new Set(locations
    .map(location => String(location.targetId ?? ""))
    .filter(Boolean))];
}

/** Adds location fields needed by the unchanged issue presentation. */
function hydrateReviewIssue(
  issue: TransformReviewIssueSummary,
  locations: Record<string, TransformReviewLocation>,
): ReviewIssue {
  const location = locations?.[issue.locationKey];
  return {
    ...issue,
    targetId: String(issue.targetId ?? location?.targetId ?? ""),
  };
}

/** Adds location fields needed by one exact pattern instance presentation. */
function hydrateReviewPattern(
  pattern: TransformReviewPatternSummary,
  locations: Record<string, TransformReviewLocation>,
): ReviewPattern {
  const location = locations?.[pattern.locationKey];
  return {
    ...pattern,
    targetId: String(pattern.targetId ?? location?.targetId ?? ""),
  };
}

/** Constrains backend grouping status to the review presentation states. */
function reviewGroupingStatus(value: string | undefined): ReviewIndexProjection["status"] {
  if (value === "pending" || value === "ready" || value === "partial") return value;
  return "empty";
}
