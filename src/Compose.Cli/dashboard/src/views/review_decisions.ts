////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review_decisions.ts
//
//  Abstract:
//      Decision scope, persistence, inheritance, and interaction ownership for review.
//

import { DashboardApiError,deleteJson,getJson,putJson,scopedApiPath } from "../infrastructure/api";
import { targetPathKey } from "../infrastructure/identities";
import { el } from "../ui/dom";
import { norm } from "../ui/format";
import { icon } from "../ui/icons";
import { configureDashboardActionTooltip } from "../ui/dashboard";
import type { ReviewChangeFile,ReviewChangeGroup,ReviewGroup,ReviewIndexProjection } from "../state/review";
import { activePageSession,state,type ReviewDecision } from "../state";
import { diffRoute } from "../routes";
import type { TransformReviewChildPage,TransformReviewDecisionList,TransformReviewValidationFinding,TransformReviewValidationGroup,TransformReviewValidationTargetSummary } from "../types";
import { activePageData,countLabel } from "./view_shared";
import type { ReviewPage } from "./review";

/** Callbacks the review page exposes for scoping, rendering, and hydrating decisions. */
export interface ReviewDecisionOperations {
  requestRender(): void;
  ensureLocation(key: string, location: unknown): Promise<void>;
  locationKey(changeKey: string, location: unknown): string;
}

/** Canonical review decision scope-kind tokens. */
const reviewDecisionScopeKinds = {
  group: "group",
  change: "change",
  changeFile: "change-file",
  location: "location",
  validation: "validation",
  validationGroup: "validation-group",
  validationTarget: "validation-target",
} as const;
/** One canonical review decision scope-kind token, derived from the runtime constant map. */
type ReviewDecisionScopeKind =
  typeof reviewDecisionScopeKinds[keyof typeof reviewDecisionScopeKinds];

/** One canonical review decision scope. */
export interface ReviewDecisionScope {
  key: string;
  scopeKind: ReviewDecisionScopeKind;
  scopeKey: string;
  label: string;
  locationCount: number;
  fileCount?: number;
  targetCount?: number;
  ancestorKeys?: string[];
  descendantKeys?: string[];
  operations: ReviewDecisionOperations;
  reveal?: () => void;
  expand?: () => void;
  collapse?: () => void;
}

/** Minimal review scope required to reveal feedback ownership. */
export interface ReviewFeedbackRevealScope {
  key: string;
  reveal?: () => void;
}

/** Minimal parent scope required to activate one feedback count badge. */
export interface ReviewFeedbackBadgeScope extends ReviewFeedbackRevealScope {
  operations: Pick<ReviewDecisionOperations, "requestRender">;
}

/** Canonical review hierarchy and lookups shared by one synchronous render. */
export interface ReviewRenderContext {
  groupsByKey: Map<string, ReviewGroup>;
  changesByKey: Map<string, ReviewChangeGroup>;
  groupsByChangeKey: Map<string, ReviewGroup>;
  descendantDecisionKeysByAncestor: Map<string, string[]>;
  operations: ReviewDecisionOperations;
}

/** One inherited decision and the parent level that owns it. */
interface InheritedReviewDecision {
  decision: ReviewDecision;
  sourceLabel: string;
}

/** Parent decisions propagated separately for interaction and persisted visuals. */
export interface ReviewDecisionInheritance {
  effective?: InheritedReviewDecision;
  visual?: InheritedReviewDecision;
}

/** Complete UI projection for one review decision scope. */
export interface ReviewDecisionPresentation {
  effective?: ReviewDecision;
  visual?: ReviewDecision;
  derivedVisual?: ReviewVisualState["kind"];
  inheritance: ReviewDecisionInheritance;
  visualIsInherited: boolean;
  saving: boolean;
  relatedEditorOpen: boolean;
  savedFeedbackConflict?: "parent" | "child";
}

/** Visual state owned by a scope or derived from complete child coverage. */
export interface ReviewVisualState {
  kind: "approved" | "changes-requested" | "feedback";
  derived: boolean;
}

/** Builds the route for active recorded review decisions. */
export function reviewDecisionsRoute(): string {
  return scopedApiPath("review/decisions");
}
/** Builds the mutation route for one canonical review scope. */
export function reviewDecisionRoute(scopeKey: string): string {
  return scopedApiPath(
    `review/decisions/${encodeURIComponent(scopeKey)}`);
}
/** Builds the decision identity for one review group. */
function reviewGroupDecisionKey(group: ReviewGroup): string {
  return reviewDecisionKey(reviewDecisionScopeKinds.group, group.key);
}

/** Builds the decision identity for one change group. */
function reviewChangeDecisionKey(change: ReviewChangeGroup): string {
  return reviewDecisionKey(reviewDecisionScopeKinds.change, change.key);
}

/** Builds the decision identity for one change projected onto one file. */
function reviewChangeFileDecisionKey(file: ReviewChangeFile): string {
  return reviewDecisionKey(reviewDecisionScopeKinds.changeFile, file.scopeKey);
}

/** Builds the decision identity for one review location. */
function reviewLocationDecisionKey(location): string {
  return reviewDecisionKey(
    reviewDecisionScopeKinds.location,
    reviewLocationScopeKey(location));
}

/** Returns one canonical location scope key from a row or raw key. */
function reviewLocationScopeKey(locationOrKey: unknown): string {
  return typeof locationOrKey === "string"
    ? locationOrKey
    : String((locationOrKey as { key?: unknown } | null)?.key ?? "");
}

/** Builds the local map key for one canonical review decision. */
function reviewDecisionKey(scopeKind: string, scopeKey: string): string {
  return `${scopeKind}:${scopeKey}`;
}

/** Returns recorded descendant decision keys using server-projected ancestry. */
function recordedReviewDescendantKeys(
  context: ReviewRenderContext,
  scopeKind: string,
  scopeKey: string): string[] {
  return context.descendantDecisionKeysByAncestor.get(
    reviewDecisionKey(scopeKind, scopeKey)) ?? [];
}

/** Builds canonical hierarchy maps once for one review render. */
export function createReviewRenderContext(
  projection: ReviewIndexProjection,
  operations: ReviewDecisionOperations): ReviewRenderContext {
  const groupsByKey = new Map<string, ReviewGroup>();
  const changesByKey = new Map<string, ReviewChangeGroup>();
  const groupsByChangeKey = new Map<string, ReviewGroup>();
  const descendantDecisionKeySets = new Map<string, Set<string>>();
  const addGroup = (group: ReviewGroup) => {
    groupsByKey.set(group.key, group);
    for (const change of group.changes) {
      changesByKey.set(change.key, change);
      groupsByChangeKey.set(change.key, group);
    }
    for (const child of group.childGroups) addGroup(child);
  };
  for (const group of projection.groups) addGroup(group);
  for (const decision of activePageSession().reviewDecisionState?.decisions ?? []) {
    const decisionKey = reviewDecisionKey(decision.scopeKind, decision.scopeKey);
    for (const ancestor of decision.ancestors) {
      const ancestorKey = reviewDecisionKey(ancestor.scopeKind, ancestor.scopeKey);
      const descendants = descendantDecisionKeySets.get(ancestorKey) ?? new Set<string>();
      descendants.add(decisionKey);
      descendantDecisionKeySets.set(ancestorKey, descendants);
    }
  }
  return {
    groupsByKey,
    changesByKey,
    groupsByChangeKey,
    descendantDecisionKeysByAncestor: new Map(
      [...descendantDecisionKeySets].map(([key, values]) => [key, [...values]])),
    operations,
  };
}

/** Describes one recursive group decision and every descendant it replaces. */
export function reviewGroupDecisionScope(
  group: ReviewGroup,
  context: ReviewRenderContext): ReviewDecisionScope {
  const canonical = context.groupsByKey.get(group.key) ?? group;
  const descendants: string[] = [];
  const fileKeys = new Set<string>();
  let locationCount = 0;
  const collect = (current: ReviewGroup) => {
    for (const child of current.childGroups) {
      descendants.push(reviewGroupDecisionKey(child));
      collect(child);
    }
    for (const change of current.changes) {
      descendants.push(reviewChangeDecisionKey(change));
      descendants.push(...change.fileScopeKeys.map(scopeKey =>
        reviewDecisionKey(reviewDecisionScopeKinds.changeFile, scopeKey)));
      locationCount += change.stats.locationCount;
      for (const fileKey of change.fileKeys) fileKeys.add(fileKey);
      descendants.push(...change.locationKeys.map(locationKey =>
        reviewLocationDecisionKey(locationKey)));
      descendants.push(...recordedReviewDescendantKeys(
        context,
        reviewDecisionScopeKinds.change,
        change.key));
    }
  };
  collect(canonical);
  const ancestorKeys: string[] = [];
  let parentKey = canonical.parentKey;
  while (parentKey) {
    const parent = context.groupsByKey.get(parentKey);
    if (!parent) break;
    ancestorKeys.push(reviewGroupDecisionKey(parent));
    parentKey = parent.parentKey;
  }
  return {
    key: reviewGroupDecisionKey(canonical),
    scopeKind: reviewDecisionScopeKinds.group,
    scopeKey: canonical.key,
    label: "review group",
    locationCount,
    fileCount: fileKeys.size,
    operations: context.operations,
    ancestorKeys,
    descendantKeys: [...new Set(descendants)],
    reveal: () => activePageSession().expandedReviewGroupKeys.add(canonical.key),
    expand: () => activePageSession().expandedReviewGroupKeys.add(canonical.key),
  };
}

/** Describes one change-group decision and every descendant it replaces. */
export function reviewChangeDecisionScope(
  change: ReviewChangeGroup,
  context: ReviewRenderContext): ReviewDecisionScope {
  const canonical = context.changesByKey.get(change.key) ?? change;
  const group = context.groupsByChangeKey.get(canonical.key);
  const ancestorKeys: string[] = [];
  let current = group;
  while (current) {
    ancestorKeys.push(reviewGroupDecisionKey(current));
    current = current.parentKey
      ? context.groupsByKey.get(current.parentKey)
      : undefined;
  }
  return {
    key: reviewChangeDecisionKey(canonical),
    scopeKind: reviewDecisionScopeKinds.change,
    scopeKey: canonical.key,
    label: "change group",
    locationCount: canonical.stats.locationCount,
    fileCount: canonical.stats.fileCount,
    operations: context.operations,
    ancestorKeys,
    descendantKeys: [...new Set([
      ...canonical.fileScopeKeys.map(scopeKey =>
        reviewDecisionKey(reviewDecisionScopeKinds.changeFile, scopeKey)),
      ...canonical.locationKeys.map(locationKey =>
        reviewLocationDecisionKey(locationKey)),
      ...recordedReviewDescendantKeys(
        context,
        reviewDecisionScopeKinds.change,
        canonical.key),
    ])],
    reveal: () => activePageSession().reviewExpansion.expandChange(canonical.key),
    expand: () => activePageSession().reviewExpansion.expandChange(canonical.key),
  };
}

/** Describes one edit group's exact changed-file decision scope. */
export function reviewFileDecisionScope(
  change: ReviewChangeGroup,
  file: ReviewChangeFile,
  context: ReviewRenderContext): ReviewDecisionScope {
  const canonical = context.changesByKey.get(change.key) ?? change;
  const key = context.operations.locationKey(canonical.key, { key: file.scopeKey });
  const groupKeys: string[] = [];
  let group = context.groupsByChangeKey.get(canonical.key);
  while (group) {
    groupKeys.push(reviewGroupDecisionKey(group));
    group = group.parentKey
      ? context.groupsByKey.get(group.parentKey)
      : undefined;
  }
  return {
    key: reviewChangeFileDecisionKey(file),
    scopeKind: reviewDecisionScopeKinds.changeFile,
    scopeKey: file.scopeKey,
    label: "file",
    locationCount: file.stats.locationCount,
    fileCount: 1,
    operations: context.operations,
    ancestorKeys: [
      ...groupKeys,
      reviewChangeDecisionKey(canonical),
    ],
    descendantKeys: recordedReviewDescendantKeys(
      context,
      reviewDecisionScopeKinds.changeFile,
      file.scopeKey),
    reveal: () => {
      activePageSession().reviewExpansion.openLocation(canonical.key, key);
    },
    expand: () => {
      activePageSession().reviewExpansion.openLocation(canonical.key, key);
      context.operations.requestRender();
    },
  };
}

/** Describes one leaf review-location decision before its row is hydrated. */
export function reviewLocationDecisionScopeFromKey(
  changeKey: string,
  locationKey: string,
  context: ReviewRenderContext): ReviewDecisionScope {
  const key = context.operations.locationKey(changeKey, { key: locationKey });
  const groupKeys: string[] = [];
  let group = context.groupsByChangeKey.get(changeKey);
  while (group) {
    groupKeys.push(reviewGroupDecisionKey(group));
    group = group.parentKey
      ? context.groupsByKey.get(group.parentKey)
      : undefined;
  }
  const change = context.changesByKey.get(changeKey);
  const location = change?.locations.find(candidate => candidate.key === locationKey);
  const fileKey = location
    ? targetPathKey(location.targetId, location.file)
    : null;
  const fileIndex = fileKey
    ? change?.fileKeys.findIndex(candidate => norm(candidate) === norm(fileKey)) ?? -1
    : -1;
  const fileScopeKey = fileIndex >= 0
    ? change?.fileScopeKeys[fileIndex]
    : null;
  return {
    key: reviewLocationDecisionKey(locationKey),
    scopeKind: reviewDecisionScopeKinds.location,
    scopeKey: locationKey,
    label: "location",
    locationCount: 1,
    fileCount: 1,
    operations: context.operations,
    ancestorKeys: [
      ...groupKeys,
      reviewDecisionKey(reviewDecisionScopeKinds.change, changeKey),
      ...(fileScopeKey
        ? [reviewDecisionKey(reviewDecisionScopeKinds.changeFile, fileScopeKey)]
        : []),
    ],
    reveal: () => {
      activePageSession().reviewExpansion.openLocation(changeKey, key);
    },
    expand: () => {
      activePageSession().reviewExpansion.openLocation(changeKey, key);
      context.operations.requestRender();
    },
  };
}

/** Describes validation-wide feedback across every currently affected target. */
export function reviewValidationDecisionScope(
  validation: TransformReviewValidationFinding,
  context: ReviewRenderContext): ReviewDecisionScope {
  return {
    key: reviewDecisionKey(reviewDecisionScopeKinds.validation, validation.scopeKey),
    scopeKind: reviewDecisionScopeKinds.validation,
    scopeKey: validation.scopeKey,
    label: `validation ${validation.validationId}`,
    locationCount: 0,
    targetCount: validation.groups.length > 0
      ? validation.groups.reduce(
          (total, group) => total + group.targetCount,
          0)
      : validation.directTargetIds?.length ?? 0,
    operations: context.operations,
    descendantKeys: [
      ...validation.groups.map(group =>
        reviewDecisionKey(reviewDecisionScopeKinds.validationGroup, group.scopeKey)),
      ...recordedReviewDescendantKeys(
        context,
        reviewDecisionScopeKinds.validation,
        validation.scopeKey),
    ],
    reveal: () => activePageSession().expandedReviewFindingKeys.add(validation.scopeKey),
    expand: () => activePageSession().expandedReviewFindingKeys.add(validation.scopeKey),
    collapse: () => {
      activePageSession().expandedReviewFindingKeys.delete(validation.scopeKey);
      for (const group of validation.groups) {
        activePageSession().expandedReviewFindingGroupKeys.delete(group.scopeKey);
      }
    },
  };
}

/** Describes feedback for one deterministic validation result group. */
export function reviewValidationGroupDecisionScope(
  validation: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup,
  context: ReviewRenderContext): ReviewDecisionScope {
  return {
    key: reviewDecisionKey(reviewDecisionScopeKinds.validationGroup, group.scopeKey),
    scopeKind: reviewDecisionScopeKinds.validationGroup,
    scopeKey: group.scopeKey,
    label: `validation ${validation.validationId} · ${group.label}`,
    locationCount: 0,
    targetCount: group.targetCount,
    operations: context.operations,
    ancestorKeys: [
      reviewDecisionKey(reviewDecisionScopeKinds.validation, validation.scopeKey),
    ],
    descendantKeys: recordedReviewDescendantKeys(
      context,
      reviewDecisionScopeKinds.validationGroup,
      group.scopeKey),
    reveal: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      activePageSession().expandedReviewFindingGroupKeys.add(group.scopeKey);
    },
    expand: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      activePageSession().expandedReviewFindingGroupKeys.add(group.scopeKey);
    },
    collapse: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      activePageSession().expandedReviewFindingGroupKeys.delete(group.scopeKey);
    },
  };
}

/** Describes target-specific feedback for one validation finding. */
export function reviewValidationTargetDecisionScope(
  validation: TransformReviewValidationFinding,
  group: TransformReviewValidationGroup | null,
  target: TransformReviewValidationTargetSummary,
  context: ReviewRenderContext): ReviewDecisionScope {
  const groupKey = group
    ? reviewDecisionKey(reviewDecisionScopeKinds.validationGroup, group.scopeKey)
    : null;
  return {
    key: reviewDecisionKey(reviewDecisionScopeKinds.validationTarget, target.scopeKey),
    scopeKind: reviewDecisionScopeKinds.validationTarget,
    scopeKey: target.scopeKey,
    label: `validation ${validation.validationId} on ${target.targetId}`,
    locationCount: 0,
    targetCount: 1,
    operations: context.operations,
    ancestorKeys: [
      reviewDecisionKey(reviewDecisionScopeKinds.validation, validation.scopeKey),
      ...(groupKey ? [groupKey] : []),
    ],
    reveal: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      if (group) activePageSession().expandedReviewFindingGroupKeys.add(group.scopeKey);
      activePageSession().expandedReviewFindingTargetKeys.add(target.scopeKey);
    },
    expand: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      if (group) activePageSession().expandedReviewFindingGroupKeys.add(group.scopeKey);
      activePageSession().expandedReviewFindingTargetKeys.add(target.scopeKey);
    },
    collapse: () => {
      activePageSession().expandedReviewFindingKeys.add(validation.scopeKey);
      if (group) activePageSession().expandedReviewFindingGroupKeys.add(group.scopeKey);
      activePageSession().expandedReviewFindingTargetKeys.delete(target.scopeKey);
    },
  };
}

/** Renders a compact count of explicit requested feedback in one hierarchy. */
export function renderReviewFeedbackCountBadge(
  parentScope: ReviewDecisionScope,
  descendantScopes: ReviewDecisionScope[]): HTMLButtonElement | null {
  const hierarchyScopes = [parentScope, ...descendantScopes];
  const feedbackScopes = hierarchyScopes.filter(scope =>
    directReviewDecision(scope)?.kind === "changes-requested");
  const hierarchyKeys = new Set([
    parentScope.key,
    ...(parentScope.descendantKeys ?? []),
    ...descendantScopes.map(scope => scope.key),
  ]);
  const count = countExplicitReviewFeedback(
    [...hierarchyKeys].map(key =>
      activePageSession().reviewDecisions.get(key)));
  if (count === 0) return null;
  const label = `${count} explicit ${count === 1 ? "feedback entry" : "feedback entries"} in this ${parentScope.label}`;
  const badge = el("button", "review-feedback-count-badge");
  badge.type = "button";
  badge.title = `${label}. Expand to view.`;
  badge.setAttribute("aria-label", badge.title);
  badge.append(
    icon("prompt-message"),
    el("strong", "review-feedback-count", String(count)));
  badge.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    activateReviewFeedbackBadge(parentScope, feedbackScopes);
  });
  return badge;
}

/** Counts explicit requested-feedback decisions without inherited or draft state. */
export function countExplicitReviewFeedback(
  decisions: Array<ReviewDecision | undefined>): number {
  return decisions.filter(decision => decision?.kind === "changes-requested").length;
}

/** Activates one feedback count badge and requests its resulting render. */
export function activateReviewFeedbackBadge(
  parentScope: ReviewFeedbackBadgeScope,
  feedbackScopes: ReviewFeedbackRevealScope[]): void {
  revealReviewFeedbackScopes(parentScope, feedbackScopes);
  parentScope.operations.requestRender();
}

/** Reveals each feedback-owning scope once without loading location evidence. */
function revealReviewFeedbackScopes(
  parentScope: ReviewFeedbackRevealScope,
  feedbackScopes: ReviewFeedbackRevealScope[]): void {
  const scopes = new Map(
    [parentScope, ...feedbackScopes].map(scope => [scope.key, scope]));
  for (const scope of scopes.values()) scope.reveal?.();
}

/** Returns the direct decision owned by one review scope. */
function directReviewDecision(scope: ReviewDecisionScope): ReviewDecision | undefined {
  return activePageSession().reviewDecisions.get(scope.key);
}

/** Returns whether one finding scope must remain expanded for its active editor. */
export function reviewFeedbackEditorIsOpen(scope: ReviewDecisionScope): boolean {
  return activePageSession().reviewFeedbackEditorKeys.has(scope.key);
}

/** Reports whether one scope owns state that must remain directly visible. */
export function reviewScopeHasDirectState(scope: ReviewDecisionScope): boolean {
  const session = activePageSession();
  return Boolean(
    directReviewDecision(scope)
    || session.reviewFeedbackEditorKeys.has(scope.key)
    || session.reviewFeedbackErrors.has(scope.key)
    || session.reviewDecisionSavingKeys.has(scope.key));
}

/** Returns every parent and child feedback key related to one scope. */
function relatedReviewFeedbackKeys(scope: ReviewDecisionScope): Set<string> {
  return new Set([
    ...(scope.ancestorKeys ?? []),
    ...(scope.descendantKeys ?? []),
  ]);
}

/** Returns an open editor on the same parent/child path as one feedback scope. */
function conflictingReviewFeedbackEditor(
  scope: ReviewDecisionScope): string | undefined {
  const session = activePageSession();
  const relatedKeys = relatedReviewFeedbackKeys(scope);
  return [...session.reviewFeedbackEditorKeys]
    .find(key =>
      relatedKeys.has(key)
      && Boolean(session.reviewFeedbackDrafts.get(key)?.trim()));
}

/** Returns saved requested feedback on the same parent/child path as one scope. */
function conflictingSavedReviewFeedback(
  scope: ReviewDecisionScope): string | undefined {
  const session = activePageSession();
  return [...relatedReviewFeedbackKeys(scope)].find(key =>
    session.reviewDecisions.get(key)?.kind === "changes-requested");
}

/** Replaces the page-owned decision map from authoritative server state. */
export function applyReviewDecisionState(value: TransformReviewDecisionList): void {
  const session = activePageSession();
  session.reviewDecisionState = value;
  session.reviewDecisions.clear();
  for (const decision of value.decisions ?? []) {
    if (decision.decision !== "approved" && decision.decision !== "changes-requested") continue;
    session.reviewDecisions.set(
      reviewDecisionKey(decision.scopeKind, decision.scopeKey),
      {
        kind: decision.decision,
        feedback: String(decision.feedback ?? ""),
      });
  }
  const page = activePageData<ReviewPage>();
  if (page) page.decisionState = value;
}

/** Synchronizes server decisions after a page load or invalidation refresh. */
export function syncReviewDecisionState(snapshot: ReviewPage): void {
  if (activePageSession().reviewDecisionState !== snapshot.decisionState) {
    applyReviewDecisionState(snapshot.decisionState);
  }
}

/** Returns the decision currently presented, including an open unsubmitted feedback editor. */
function presentedReviewDecision(scope: ReviewDecisionScope): ReviewDecision | undefined {
  const session = activePageSession();
  if (session.reviewFeedbackEditorKeys.has(scope.key)) {
    const feedback = session.reviewFeedbackDrafts.get(scope.key)?.trim();
    if (feedback) return { kind: "changes-requested", feedback };
  }
  return directReviewDecision(scope);
}

/** Resolves direct review exceptions over inherited approval while preserving inherited rejection locks. */
function effectiveReviewDecision(
  direct: ReviewDecision | undefined,
  inherited?: InheritedReviewDecision): ReviewDecision | undefined {
  if (inherited?.decision.kind === "changes-requested") return inherited.decision;
  return direct ?? inherited?.decision;
}

/** Projects persisted, draft-aware, inherited, visual, and lock state for one scope. */
export function reviewDecisionPresentation(
  scope: ReviewDecisionScope,
  inheritance: ReviewDecisionInheritance = {}): ReviewDecisionPresentation {
  const persisted = directReviewDecision(scope);
  const presented = presentedReviewDecision(scope);
  const savedFeedbackConflictKey = conflictingSavedReviewFeedback(scope);
  return {
    effective: effectiveReviewDecision(presented, inheritance.effective),
    visual: effectiveReviewDecision(persisted, inheritance.visual),
    inheritance,
    visualIsInherited: Boolean(
      inheritance.visual
      && (inheritance.visual.decision.kind === "changes-requested" || !persisted)),
    saving: activePageSession().reviewDecisionSavingKeys.has(scope.key),
    relatedEditorOpen: Boolean(conflictingReviewFeedbackEditor(scope)),
    savedFeedbackConflict: savedFeedbackConflictKey
      ? scope.ancestorKeys?.includes(savedFeedbackConflictKey) ? "parent" : "child"
      : undefined,
  };
}

/** Creates the inheritance pair passed from one review scope to its children. */
export function childReviewDecisionInheritance(
  presentation: ReviewDecisionPresentation,
  sourceLabel: string): ReviewDecisionInheritance {
  return {
    effective: presentation.effective
      ? { decision: presentation.effective, sourceLabel }
      : undefined,
    visual: presentation.visual
      ? { decision: presentation.visual, sourceLabel }
      : undefined,
  };
}

/** Resolves one persisted decision and complete child coverage into a visual state. */
export function reviewVisualState(
  decision: ReviewDecision | undefined,
  childStates: Array<ReviewVisualState | undefined>,
  feedbackOnly = false): ReviewVisualState | undefined {
  if (decision) {
    return {
      kind: feedbackOnly ? "feedback" : decision.kind,
      derived: false,
    };
  }
  if (!childStates.length || childStates.some(state => !state)) return undefined;
  if (feedbackOnly) {
    return childStates.every(state => state?.kind === "feedback")
      ? { kind: "feedback", derived: true }
      : undefined;
  }
  return childStates.some(state => state?.kind === "changes-requested")
    ? { kind: "changes-requested", derived: true }
    : { kind: "approved", derived: true };
}

/** Maps a review visual state to the shared dashboard rail tone. */
export function reviewVisualRail(state: ReviewVisualState | undefined): string {
  if (state?.kind === "approved") return "success";
  if (state?.kind === "changes-requested") return "error";
  if (state?.kind === "feedback") return "info";
  return "neutral";
}

/** Builds modifier classes for one derived or persisted review visual state. */
export function reviewVisualClasses(state: ReviewVisualState | undefined): string {
  if (!state) return "";
  const decisionKind = state.kind === "feedback"
    ? "changes-requested"
    : state.kind;
  return ` review-decision-${decisionKind}${state.derived
    ? ` review-decision-derived review-decision-derived-${state.kind}`
    : ""}`;
}

/** Adds one derived roll-up to the decision presentation consumed by controls. */
export function withDerivedReviewVisual(
  presentation: ReviewDecisionPresentation,
  state: ReviewVisualState | undefined): ReviewDecisionPresentation {
  return state?.derived
    ? { ...presentation, derivedVisual: state.kind }
    : presentation;
}

/** Resolves one change group through its persisted location states. */
export function reviewChangeVisualState(
  change: ReviewChangeGroup,
  context: ReviewRenderContext,
  presentation: ReviewDecisionPresentation): ReviewVisualState | undefined {
  if (presentation.visual) return reviewVisualState(presentation.visual, []);
  const canonical = context.changesByKey.get(change.key) ?? change;
  const inheritance = childReviewDecisionInheritance(
    presentation,
    "change group");
  if (canonical.files.length > 0) {
    const fileStates: Array<ReviewVisualState | undefined> = [];
    let coveredLocationCount = 0;
    for (const file of canonical.files) {
      const locationCount = Math.max(0, Math.trunc(file.stats.locationCount));
      coveredLocationCount += locationCount;
      if (locationCount === 0) continue;
      const scope = reviewFileDecisionScope(canonical, file, context);
      const filePresentation = reviewDecisionPresentation(scope, inheritance);
      fileStates.push(reviewFileVisualState(
        canonical,
        file,
        context,
        filePresentation));
    }
    if (coveredLocationCount < canonical.stats.locationCount) return undefined;
    return reviewVisualState(undefined, fileStates);
  }
  const locationKeys = canonical.locationKeys.length
    ? canonical.locationKeys
    : recordedReviewDescendantKeys(
        context,
        reviewDecisionScopeKinds.change,
        canonical.key)
      .filter(key => key.startsWith(`${reviewDecisionScopeKinds.location}:`))
      .map(key => key.slice(`${reviewDecisionScopeKinds.location}:`.length));
  if (locationKeys.length < canonical.stats.locationCount) return undefined;
  const locationStates = locationKeys.map(locationKey => {
      const scope = reviewLocationDecisionScopeFromKey(
        canonical.key,
        locationKey,
        context);
      const locationPresentation = reviewDecisionPresentation(
        scope,
        inheritance);
      return reviewVisualState(locationPresentation.visual, []);
    });
  return reviewVisualState(undefined, locationStates);
}

/** Resolves one grouped file through its persisted location exceptions. */
export function reviewFileVisualState(
  change: ReviewChangeGroup,
  file: ReviewChangeFile,
  context: ReviewRenderContext,
  presentation: ReviewDecisionPresentation): ReviewVisualState | undefined {
  if (presentation.visual) return reviewVisualState(presentation.visual, []);
  const inheritance = childReviewDecisionInheritance(presentation, "file");
  const locationKeys = recordedReviewDescendantKeys(
    context,
    reviewDecisionScopeKinds.changeFile,
    file.scopeKey)
    .filter(key => key.startsWith(`${reviewDecisionScopeKinds.location}:`))
    .map(key => key.slice(`${reviewDecisionScopeKinds.location}:`.length));
  if (locationKeys.length < file.stats.locationCount) return undefined;
  const locationStates = locationKeys.map(locationKey => {
    const scope = reviewLocationDecisionScopeFromKey(
      change.key,
      locationKey,
      context);
    const locationPresentation = reviewDecisionPresentation(
      scope,
      inheritance);
    return reviewVisualState(locationPresentation.visual, []);
  });
  return reviewVisualState(undefined, locationStates);
}

/** One desired review decision mutation. */
type ReviewDecisionMutation =
  | { kind: "clear" }
  | { kind: ReviewDecision["kind"]; feedback: string };
/** Stable review API error codes used by decision and iteration interactions. */
export const reviewErrorCodes = {
  childFeedbackLock: "review_child_feedback_lock",
  consumed: "review_consumed",
  decisionRevisionConflict: "review_decision_revision_conflict",
  parentApprovalCoverage: "review_parent_approval_coverage",
  parentFeedbackLock: "review_parent_feedback_lock",
  projectionChanged: "review_projection_changed",
  findingsProjectionChanged: "review_findings_projection_changed",
  sourceChanged: "review_source_changed",
  targetSelectorInvalidRegex: "review_target_selector_invalid_regex",
} as const;
/** Tooltip shown while the represented iteration cannot accept review decisions. */
export const reviewDecisionsDisabledTooltip =
  "Wait until the current iteration finishes";

/** Returns the shared mutation blocker for one review-decision capability. */
export function reviewActionsUnavailableReason(
  decisionsEnabled: boolean): string | null {
  return decisionsEnabled ? null : reviewDecisionsDisabledTooltip;
}

/** Returns whether the represented review may accept explicit decisions. */
export function reviewDecisionsEnabled(): boolean {
  return !activePageSession().reviewRefining
    && activePageSession().reviewDecisionState?.decisionsEnabled === true;
}

/** Returns whether one canonical scope still exists in the loaded review. */
function reviewScopeExists(scope: ReviewDecisionScope): boolean {
  const review = activePageData<ReviewPage>();
  if (scope.scopeKind === reviewDecisionScopeKinds.group) return Boolean(review?.groups?.[scope.scopeKey]);
  if (scope.scopeKind === reviewDecisionScopeKinds.change) return Boolean(review?.changes?.[scope.scopeKey]);
  if (scope.scopeKind === reviewDecisionScopeKinds.changeFile) {
    return Boolean(Object.values(review?.changes ?? {}).some(change =>
      change.fileScopeKeys?.includes(scope.scopeKey)));
  }
  if (scope.scopeKind === reviewDecisionScopeKinds.location) return Boolean(review?.locations?.[scope.scopeKey]);
  if (scope.scopeKind === reviewDecisionScopeKinds.validation) {
    return Boolean(review?.findings?.validations?.some(validation =>
      validation.scopeKey === scope.scopeKey));
  }
  if (scope.scopeKind === reviewDecisionScopeKinds.validationGroup) {
    return Boolean(review?.findings?.validations?.some(validation =>
      validation.groups.some(group => group.scopeKey === scope.scopeKey)));
  }
  if (scope.scopeKind === reviewDecisionScopeKinds.validationTarget) {
    return Boolean([...(state.activePage?.details.values() ?? [])].some(detail =>
      (detail as TransformReviewChildPage).operation === "review.children"
      && (detail as TransformReviewChildPage).items.some(item =>
        item.scopeKey === scope.scopeKey)));
  }
  return false;
}

/** Sends one desired decision against a loaded decision version. */
async function sendReviewDecisionMutation(
  scope: ReviewDecisionScope,
  mutation: ReviewDecisionMutation,
  version: TransformReviewDecisionList): Promise<TransformReviewDecisionList> {
  if (!version.sourceIterationId) {
    throw new Error("No transform iteration is available for review.");
  }
  const route = reviewDecisionRoute(scope.scopeKey);
  const common = {
    sourceIterationId: version.sourceIterationId,
    reviewRevision: version.reviewRevision,
    findingsRevision: version.findingsRevision,
    expectedDecisionRevision: version.decisionRevision,
  };
  if (mutation.kind === "clear") {
    return deleteJson<TransformReviewDecisionList>(
      route,
      "clear-review-decision",
      common);
  }
  return putJson<TransformReviewDecisionList>(
    route,
    "save-review-decision",
    {
      ...common,
      decision: mutation.kind,
      feedback: mutation.kind === "changes-requested" ? mutation.feedback : null,
    });
}

/** Returns concise inline feedback for a failed decision mutation. */
export function reviewMutationError(error: unknown): string {
  if (!(error instanceof DashboardApiError)) return "Unable to save feedback";
  if (error.code === reviewErrorCodes.consumed
    || error.code === reviewErrorCodes.sourceChanged) {
    return "A new transform iteration started. Draft not submitted.";
  }
  if (error.code === reviewErrorCodes.parentFeedbackLock) {
    return "Changes are now requested for the parent group. Draft kept.";
  }
  if (error.code === reviewErrorCodes.childFeedbackLock) {
    return "Clear child feedback first.";
  }
  if (error.code === reviewErrorCodes.parentApprovalCoverage) {
    return "This scope is already covered by parent approval.";
  }
  if (error.code === reviewErrorCodes.decisionRevisionConflict
    || error.code === reviewErrorCodes.projectionChanged
    || error.code === reviewErrorCodes.findingsProjectionChanged) {
    return "Review changed. Check the updated row and submit again.";
  }
  return "Unable to save feedback";
}

/** Persists one desired decision, retrying one same-review version conflict. */
async function persistReviewDecision(
  scope: ReviewDecisionScope,
  mutation: ReviewDecisionMutation): Promise<void> {
  if (!reviewDecisionsEnabled()) return;
  const session = activePageSession();
  if (session.reviewDecisionSavingKeys.has(scope.key)) return;
  const page = activePageData<ReviewPage>();
  const initial = session.reviewDecisionState;
  if (!page || !initial?.sourceIterationId) return;
  session.reviewDecisionSavingKeys.add(scope.key);
  session.reviewFeedbackErrors.delete(scope.key);
  markReviewDecisionSaving(scope.key);
  try {
    let version = initial;
    for (let attempt = 0; attempt < 2; attempt++) {
      try {
        const updated = await sendReviewDecisionMutation(scope, mutation, version);
        applyReviewDecisionState(updated);
        session.reviewFeedbackErrors.delete(scope.key);
        session.reviewFeedbackEditorKeys.delete(scope.key);
        return;
      } catch (error) {
        if (!(error instanceof DashboardApiError
          && error.code === reviewErrorCodes.decisionRevisionConflict
          && attempt === 0)) {
          throw error;
        }
        const latest = await getJson<TransformReviewDecisionList>(
          reviewDecisionsRoute());
        if (latest.sourceIterationId !== page.sourceIterationId
          || latest.reviewRevision !== page.reviewRevision
          || !reviewScopeExists(scope)) {
          throw error;
        }
        version = latest;
        applyReviewDecisionState(latest);
      }
    }
  } catch (error) {
    session.reviewFeedbackErrors.set(scope.key, reviewMutationError(error));
  } finally {
    session.reviewDecisionSavingKeys.delete(scope.key);
    scope.operations.requestRender();
  }
}

/** Freezes one scope's existing controls without rebuilding its expanded hierarchy. */
function markReviewDecisionSaving(scopeKey: string): void {
  for (const host of document.querySelectorAll<HTMLElement>(
    "[data-review-decision-key]")) {
    if (host.dataset.reviewDecisionKey !== scopeKey) continue;
    host.setAttribute("aria-busy", "true");
    for (const button of host.querySelectorAll<HTMLButtonElement>("button")) {
      button.disabled = true;
    }
    const textarea = host.querySelector<HTMLTextAreaElement>("textarea");
    if (textarea) textarea.readOnly = true;
    const timing = host.querySelector<HTMLElement>(".review-feedback-timing");
    if (timing) {
      timing.textContent = "Saving…";
      timing.classList.remove("warning");
    }
  }
}

/** Applies or clears one approval decision. */
function toggleReviewApproval(scope: ReviewDecisionScope): void {
  if (!reviewDecisionsEnabled()) return;
  const session = activePageSession();
  const current = session.reviewDecisions.get(scope.key);
  if (current?.kind === "approved") {
    void persistReviewDecision(scope, { kind: "clear" });
  } else {
    if (current?.kind === "changes-requested") {
      session.reviewFeedbackDrafts.set(scope.key, current.feedback);
    }
    void persistReviewDecision(scope, { kind: "approved", feedback: "" });
  }
}

/** Opens or clears the Request changes interaction. */
function toggleReviewFeedback(scope: ReviewDecisionScope): void {
  if (!reviewDecisionsEnabled()) return;
  const session = activePageSession();
  const current = session.reviewDecisions.get(scope.key);
  if (session.reviewFeedbackEditorKeys.has(scope.key)) {
    cancelReviewFeedback(scope);
    return;
  }
  if (current?.kind === "changes-requested") {
    if (conflictingReviewFeedbackEditor(scope)
      || conflictingSavedReviewFeedback(scope)) return;
    openReviewFeedbackEditor(scope, current.feedback);
    return;
  }
  if (conflictingReviewFeedbackEditor(scope)
    || conflictingSavedReviewFeedback(scope)) return;
  openReviewFeedbackEditor(scope);
}

/** Opens one scope's feedback editor with an optional saved-feedback draft. */
function openReviewFeedbackEditor(
  scope: ReviewDecisionScope,
  feedback?: string): void {
  const session = activePageSession();
  for (const relatedKey of relatedReviewFeedbackKeys(scope)) {
    if (!session.reviewFeedbackEditorKeys.has(relatedKey)
      || session.reviewFeedbackDrafts.get(relatedKey)?.trim()) continue;
    cancelUnsavedReviewFeedback(relatedKey);
  }
  if (feedback !== undefined) {
    session.reviewFeedbackDrafts.set(scope.key, feedback);
  }
  scope.expand?.();
  session.reviewFeedbackEditorKeys.add(scope.key);
  scope.operations.requestRender();
  requestAnimationFrame(() => focusReviewFeedbackEditor(scope.key));
}

/** Clears one saved feedback decision through its explicit summary action. */
function clearReviewFeedback(scope: ReviewDecisionScope): void {
  if (!reviewDecisionsEnabled()) return;
  const session = activePageSession();
  session.reviewFeedbackDrafts.delete(scope.key);
  session.reviewFeedbackErrors.delete(scope.key);
  scope.collapse?.();
  void persistReviewDecision(scope, { kind: "clear" });
}

/** Focuses the feedback editor associated with one scope. */
function focusReviewFeedbackEditor(
  scopeKey: string,
  selectionStart?: number | null,
  selectionEnd?: number | null): void {
  for (const editor of document.querySelectorAll<HTMLElement>("[data-review-feedback-editor]")) {
    if (editor.dataset.reviewFeedbackEditor !== scopeKey) continue;
    const textarea = editor.querySelector<HTMLTextAreaElement>("textarea");
    textarea?.focus();
    if (textarea && selectionStart != null) {
      textarea.setSelectionRange(selectionStart, selectionEnd ?? selectionStart);
    }
    return;
  }
}

/** Saves one Request changes decision from the inline editor. */
function saveReviewFeedback(scope: ReviewDecisionScope, feedback: string): void {
  feedback = feedback.trim();
  if (!feedback) return;
  activePageSession().reviewFeedbackDrafts.set(scope.key, feedback);
  void persistReviewDecision(scope, { kind: "changes-requested", feedback });
}

/** Clears one unsaved feedback editor while preserving any persisted decision. */
export function cancelUnsavedReviewFeedback(scopeKey: string | null | undefined): boolean {
  const session = activePageSession();
  if (!scopeKey || !session.reviewFeedbackEditorKeys.delete(scopeKey)) return false;
  session.reviewFeedbackDrafts.delete(scopeKey);
  session.reviewFeedbackErrors.delete(scopeKey);
  return true;
}

/** Clears every unsaved feedback editor contained by a closing row. */
export function cancelUnsavedReviewFeedbackWithin(host: HTMLElement): boolean {
  let canceled = false;
  for (const editor of host.querySelectorAll<HTMLElement>("[data-review-feedback-editor]")) {
    canceled = cancelUnsavedReviewFeedback(editor.dataset.reviewFeedbackEditor) || canceled;
  }
  return canceled;
}

/** Cancels one feedback edit without changing its recorded decision. */
function cancelReviewFeedback(scope: ReviewDecisionScope): void {
  cancelUnsavedReviewFeedback(scope.key);
  scope.collapse?.();
  scope.operations.requestRender();
}

/** Returns the platform-appropriate shortcut label for saving review feedback. */
function reviewFeedbackShortcutLabel(updating: boolean): string {
  const platform = `${navigator.platform} ${navigator.userAgent}`;
  const action = updating ? "update" : "save";
  return /Mac|iPhone|iPad|iPod/i.test(platform)
    ? `⌘ Enter to ${action}`
    : `Ctrl+Enter to ${action}`;
}

/** Builds the shared feedback timing label. */
function reviewFeedbackTimingLabel(): string {
  return "Feedback will be used by the next transform iteration";
}

/** Formats the concrete locations, validations, or targets affected by one feedback scope. */
export function reviewFeedbackScopeCountLabel(scope: ReviewDecisionScope): string {
  if (scope.scopeKind === reviewDecisionScopeKinds.validation) {
    return countLabel(scope.targetCount ?? 0, "validation");
  }
  return scope.targetCount == null
    ? countLabel(scope.locationCount, "location")
    : countLabel(scope.targetCount, "target");
}

/** Formats location and file coverage for one source-change feedback scope. */
function reviewFeedbackScopeCoverageLabel(scope: ReviewDecisionScope): string {
  if (scope.fileCount == null) return reviewFeedbackScopeCountLabel(scope);
  const preposition = scope.fileCount === 1 ? "in" : "across";
  return `${countLabel(scope.locationCount, "location")} ${preposition} ${countLabel(scope.fileCount, "file")}`;
}

/** Builds the compact mutually exclusive review controls for one hierarchy row. */
export function renderReviewDecisionControls(
  scope: ReviewDecisionScope,
  presentation = reviewDecisionPresentation(scope)): HTMLElement {
  const inheritedClass = presentation.inheritance.effective
    ? presentation.inheritance.effective.decision.kind === "changes-requested"
      ? " inherited-locked"
      : " inherited-approval"
    : "";
  const savedConflictClass = presentation.savedFeedbackConflict
    ? " related-feedback-locked"
    : "";
  const controls = el(
    "span",
    `review-decision-controls${inheritedClass}${savedConflictClass}`);
  controls.dataset.reviewDecisionKey = scope.key;
  controls.setAttribute("role", "group");
  controls.setAttribute("aria-label", `Review actions for ${scope.label}`);
  controls.append(
    reviewDecisionButton(scope, "approved", presentation),
    reviewDecisionButton(scope, "changes-requested", presentation),
  );
  isolateReviewSummaryControls(controls);
  return controls;
}

/** Adds an exact changed-file link to one leaf location's review controls. */
export function renderReviewLocationControls(
  scope: ReviewDecisionScope,
  presentation: ReviewDecisionPresentation,
  location): HTMLElement {
  const controls = renderReviewDecisionControls(scope, presentation);
  controls.classList.add("review-location-controls");
  const changes = renderReviewChangesLink(location);
  if (changes) controls.append(changes);
  return controls;
}

/** Builds an exact changed-file link for any Review row representing one file. */
export function renderReviewChangesLink(location): HTMLAnchorElement | null {
  const targetId = String(location?.targetId ?? "").trim();
  const filePath = String(location?.file ?? "").trim();
  if (!targetId || !filePath) return null;
  const changes = el(
    "a",
    "review-decision-button changes-link") as HTMLAnchorElement;
  changes.href = diffRoute({
    target: targetId,
    file: { targetId, filePath },
  });
  configureDashboardActionTooltip(changes, "View file in changes");
  changes.append(icon("lens"));
  return changes;
}

/** Builds aligned Evidence and Feedback actions for one validation finding scope. */
export function renderReviewFindingControls(
  scope: ReviewDecisionScope,
  evidenceHref: string | null,
  presentation = reviewDecisionPresentation(scope)): HTMLElement {
  const savedConflictClass = presentation.savedFeedbackConflict
    ? " related-feedback-locked"
    : "";
  const controls = el(
    "span",
    `review-decision-controls review-finding-controls${evidenceHref
      ? ""
      : " feedback-only"}${savedConflictClass}`);
  controls.dataset.reviewDecisionKey = scope.key;
  controls.setAttribute("role", "group");
  controls.setAttribute("aria-label", `Review actions for ${scope.label}`);
  const feedback = reviewDecisionButton(
    scope,
    "changes-requested",
    presentation,
    "Feedback",
    "prompt-message",
    "feedback");
  feedback.classList.add("feedback");
  controls.append(feedback);
  if (evidenceHref) {
    const evidence = el("a", "review-decision-button evidence") as HTMLAnchorElement;
    evidence.href = evidenceHref;
    evidence.title = "View evidence";
    evidence.setAttribute("aria-label", "View evidence");
    evidence.append(icon("lens"));
    controls.append(evidence);
  }
  isolateReviewSummaryControls(controls);
  return controls;
}

/** Prevents controls embedded in a summary from toggling its disclosure. */
function isolateReviewSummaryControls(controls: HTMLElement): void {
  controls.addEventListener("pointerdown", event => event.stopPropagation());
  controls.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target?.closest("a")) event.preventDefault();
    event.stopPropagation();
  });
}

/** Builds one icon-only review decision button. */
function reviewDecisionButton(
  scope: ReviewDecisionScope,
  kind: ReviewDecision["kind"],
  presentation: ReviewDecisionPresentation,
  displayLabel?: string,
  displayIcon?: string,
  semanticKind: ReviewVisualState["kind"] = kind): HTMLButtonElement {
  const selected = presentation.effective?.kind === kind;
  const derived = presentation.derivedVisual === semanticKind;
  const label = displayLabel ?? (kind === "approved" ? "Approve changes" : "Request changes");
  const inheritedRejection = presentation.inheritance.effective?.decision.kind === "changes-requested";
  const inheritedApproval = presentation.inheritance.effective?.decision.kind === "approved";
  const unavailableReason = reviewActionsUnavailableReason(reviewDecisionsEnabled());
  const disabled = Boolean(
    unavailableReason
    || presentation.saving
    || presentation.relatedEditorOpen
    || (kind === "changes-requested" && presentation.savedFeedbackConflict)
    || inheritedRejection
    || (inheritedApproval && kind === "approved")
    || derived);
  const button = el(
    "button",
    `review-decision-button ${kind}${selected ? " selected" : ""}${derived ? " derived" : ""}`);
  button.type = "button";
  button.append(icon(displayIcon ?? (kind === "approved" ? "check" : "x")));
  button.disabled = disabled;
  button.setAttribute("aria-pressed", String(selected));
  button.setAttribute("aria-label", disabled
    ? unavailableReason
      ? unavailableReason
      : presentation.saving
      ? `Saving ${label.toLowerCase()}`
      : presentation.relatedEditorOpen
        ? "Save or cancel parent or child feedback first"
      : derived
        ? `Disabled due to child ${semanticKind === "approved"
          ? "approvals"
          : semanticKind === "feedback" ? "feedback" : "rejections"}`
      : presentation.savedFeedbackConflict
        ? `Disabled due to ${presentation.savedFeedbackConflict} feedback`
      : `${label} inherited from ${presentation.inheritance.effective?.sourceLabel ?? "parent"}`
    : selected
      ? kind === "changes-requested"
        ? "Edit feedback"
        : "Clear approved changes"
      : kind === "approved"
        ? label
        : semanticKind === "feedback"
          ? "Give feedback"
          : "Reject changes with feedback");
  button.title = button.getAttribute("aria-label") ?? label;
  if (!disabled) {
    button.addEventListener("click", event => {
      event.preventDefault();
      event.stopPropagation();
      if (kind === "approved") toggleReviewApproval(scope);
      else toggleReviewFeedback(scope);
    });
  }
  return button;
}

/** Adds the active inline editor or compact feedback summary to one row host. */
export function appendReviewDecisionDetail(host: HTMLElement, scope: ReviewDecisionScope): void {
  const session = activePageSession();
  const decision = directReviewDecision(scope);
  if (session.reviewFeedbackEditorKeys.has(scope.key)) {
    host.append(renderReviewFeedbackEditor(scope, decision));
  } else if (decision?.kind === "changes-requested") {
    host.append(renderReviewFeedbackSummary(scope, decision.feedback));
  }
  const error = session.reviewFeedbackErrors.get(scope.key);
  const editorKey = session.reviewFeedbackEditorKeys.has(scope.key) ? scope.key : null;
  if (shouldRenderReviewDecisionError(error, editorKey, scope.key)) {
    host.append(renderReviewDecisionError(error));
  }
}

/** Returns whether a scope error needs its own row outside the feedback editor. */
export function shouldRenderReviewDecisionError(
  error: string | undefined,
  editorKey: string | null,
  scopeKey: string): boolean {
  return Boolean(error && editorKey !== scopeKey);
}

/** Builds one compact scope-local decision error. */
function renderReviewDecisionError(message: string): HTMLElement {
  return el("div", "review-decision-error", message);
}

/** Returns whether a row may render a direct decision editor beneath inherited state. */
export function shouldRenderReviewDecisionDetail(
  inheritedKind?: ReviewDecision["kind"]): boolean {
  return inheritedKind !== "changes-requested";
}

/** Builds the inline Request changes editor. */
function renderReviewFeedbackEditor(
  scope: ReviewDecisionScope,
  decision: ReviewDecision | undefined): HTMLElement {
  const session = activePageSession();
  const saving = session.reviewDecisionSavingKeys.has(scope.key);
  const error = session.reviewFeedbackErrors.get(scope.key);
  const updating = decision?.kind === "changes-requested";
  const editor = el("div", "review-feedback-editor");
  editor.dataset.reviewFeedbackEditor = scope.key;
  editor.dataset.reviewDecisionKey = scope.key;
  editor.addEventListener("click", event => event.stopPropagation());
  editor.addEventListener("keydown", event => event.stopPropagation());
  const textarea = el("textarea", "review-feedback-textarea") as HTMLTextAreaElement;
  textarea.rows = 2;
  const affectedCount = scope.targetCount ?? scope.locationCount;
  const prompt = "Describe the desired outcome.";
  textarea.placeholder = scope.scopeKind === reviewDecisionScopeKinds.validation
    ? `${prompt} Applies to ${reviewFeedbackScopeCountLabel(scope)}.`
    : scope.fileCount != null
    ? `${prompt} Applies to ${reviewFeedbackScopeCoverageLabel(scope)}.`
    : affectedCount === 1
    ? prompt
    : `${prompt} Applies to ${reviewFeedbackScopeCountLabel(scope)}.`;
  textarea.value = session.reviewFeedbackDrafts.get(scope.key)
    ?? (decision?.kind === "changes-requested" ? decision.feedback : "");
  textarea.readOnly = saving;
  const resize = () => {
    textarea.style.height = "auto";
    textarea.style.height = `${Math.min(textarea.scrollHeight, 180)}px`;
  };
  const footer = el("div", "review-feedback-editor-footer");
  const meta = el("span", "review-feedback-meta");
  const timing = el(
    "span",
    `review-feedback-timing${error ? " warning" : ""}`,
    saving ? "Saving…" : error ?? reviewFeedbackTimingLabel());
  meta.append(timing);
  const hint = el("span", "review-feedback-shortcut", reviewFeedbackShortcutLabel(updating));
  meta.append(hint);
  const actions = el("span", "review-feedback-editor-actions");
  const cancel = el("button", "dashboard-button review-feedback-cancel", "Back");
  cancel.type = "button";
  cancel.disabled = saving;
  const save = el(
    "button",
    "dashboard-button review-feedback-save",
    updating ? "Update feedback" : "Save feedback");
  save.type = "button";
  const unavailableReason = reviewActionsUnavailableReason(reviewDecisionsEnabled());
  save.disabled = Boolean(unavailableReason) || saving || !textarea.value.trim();
  if (unavailableReason) {
    save.title = unavailableReason;
    save.setAttribute("aria-label", unavailableReason);
  }
  const saveDraft = () => {
    const claimedScope = Boolean(session.reviewFeedbackDrafts.get(scope.key)?.trim());
    session.reviewFeedbackDrafts.set(scope.key, textarea.value);
    if (session.reviewFeedbackErrors.delete(scope.key)) {
      timing.textContent = reviewFeedbackTimingLabel();
      timing.classList.remove("warning");
    }
    save.disabled = Boolean(unavailableReason) || !textarea.value.trim();
    if (claimedScope !== Boolean(textarea.value.trim())) {
      const selectionStart = textarea.selectionStart;
      const selectionEnd = textarea.selectionEnd;
      scope.operations.requestRender();
      requestAnimationFrame(() =>
        focusReviewFeedbackEditor(scope.key, selectionStart, selectionEnd));
      return;
    }
    resize();
  };
  textarea.addEventListener("input", saveDraft);
  textarea.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.preventDefault();
      cancelReviewFeedback(scope);
      return;
    }
    if (reviewDecisionsEnabled()
      && !saving
      && event.key === "Enter"
      && (event.metaKey || event.ctrlKey)
      && textarea.value.trim()) {
      event.preventDefault();
      saveReviewFeedback(scope, textarea.value);
    }
  });
  cancel.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    cancelReviewFeedback(scope);
  });
  save.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    saveReviewFeedback(scope, textarea.value);
  });
  actions.append(cancel, save);
  footer.append(meta, actions);
  editor.append(textarea, footer);
  requestAnimationFrame(resize);
  return editor;
}

/** Builds the compact submitted feedback summary retained below one row. */
function renderReviewFeedbackSummary(scope: ReviewDecisionScope, feedback: string): HTMLElement {
  const saving = activePageSession().reviewDecisionSavingKeys.has(scope.key);
  const relatedEditorOpen = Boolean(conflictingReviewFeedbackEditor(scope));
  const savedFeedbackConflict = Boolean(conflictingSavedReviewFeedback(scope));
  const summary = el("div", "review-feedback-summary");
  summary.dataset.reviewDecisionKey = scope.key;
  summary.addEventListener("click", event => event.stopPropagation());
  const content = el("span", "review-feedback-summary-content");
  content.append(el("span", "review-feedback-summary-text", feedback));
  const meta = el("span", "review-feedback-summary-meta");
  meta.append(el("span", "review-feedback-summary-scope", reviewFeedbackTimingLabel()));
  const actions = el("span", "review-feedback-summary-actions");
  const edit = el("button", "review-feedback-summary-action", "Edit");
  edit.type = "button";
  const unavailableReason = reviewActionsUnavailableReason(reviewDecisionsEnabled());
  edit.disabled = Boolean(unavailableReason)
    || saving
    || relatedEditorOpen
    || savedFeedbackConflict;
  if (unavailableReason || relatedEditorOpen || savedFeedbackConflict) {
    edit.title = unavailableReason
      ? unavailableReason
      : relatedEditorOpen
      ? "Save or cancel parent or child feedback first"
      : "Clear parent or child feedback first";
  }
  const clear = el("button", "review-feedback-summary-action", "Clear");
  clear.type = "button";
  clear.disabled = Boolean(unavailableReason) || saving;
  if (unavailableReason) clear.title = unavailableReason;
  edit.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    if (conflictingReviewFeedbackEditor(scope)
      || conflictingSavedReviewFeedback(scope)) return;
    openReviewFeedbackEditor(scope, feedback);
  });
  clear.addEventListener("click", event => {
    event.preventDefault();
    event.stopPropagation();
    clearReviewFeedback(scope);
  });
  actions.append(edit, clear);
  meta.append(actions);
  content.append(meta);
  summary.append(icon("prompt-message"), content);
  return summary;
}
