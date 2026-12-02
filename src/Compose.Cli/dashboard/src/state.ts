////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state.ts
//
//  Abstract:
//      Shell and active-page state for the Compose dashboard.
//

import { defaultDashboardView,defaultEventSeverityFilter,defaultEventWindowLimit,defaultTargetPageSize } from "./constants";
import type { PageResource } from "./infrastructure/page_resource";
import type { SequencedResource,SequencedResourceValue } from "./infrastructure/sequenced_resource";
import { ReviewExpansionState } from "./state/review_expansion";
import { initialDashboardPreferences } from "./infrastructure/preference_values";
import type { CanvasRuntimeSnapshot } from "../shared/runtime_types";
import type {
DashboardView,
DashboardRuntimeHealth,
DashboardUserPreferences,
DashboardWorkspaceEntry,
DiffEvidenceContextSelection,
DiffFileSelection,
EvidenceIssueSelection,
EvidencePatternSelection,
EvidenceValidationSelection,
TransformStatusSnapshot,
TransformReviewDecisionList,
} from "./types";

/** One review decision presented by the dashboard. */
export type ReviewDecisionKind = "approved" | "changes-requested";

/** One review decision keyed by its canonical scope. */
export interface ReviewDecision {
  kind: ReviewDecisionKind;
  feedback: string;
}

/** Detail and expansion values owned by the current page resource. */
export interface ActivePageSession {
  targetDetailLoadingIds: Set<string>;
  targetPageSlot: string | null;
  targetPageRequestSlot: string | null;
  targetPageRequestRevision: number;
  targetPageLoading: boolean;
  targetPageLoadUnavailable: boolean;
  changedFileLoadingTokens: Map<string, object>;
  expandedTargetIds: Set<string>;
  expandedPatternIds: Set<string>;
  expandedReviewGroupKeys: Set<string>;
  compactReviewAutoChangeKeys: Set<string>;
  compactReviewFullChangeKeys: Set<string>;
  compactReviewLocalChangeKeys: Set<string>;
  reviewExpansion: ReviewExpansionState;
  expandedReviewFindingKeys: Set<string>;
  expandedReviewFindingGroupKeys: Set<string>;
  expandedReviewFindingTargetKeys: Set<string>;
  /** Selected generated Review summary observation. */
  selectedReviewSummaryObservationKey: string | null;
  reviewDecisionState: TransformReviewDecisionList | null;
  reviewDecisions: Map<string, ReviewDecision>;
  reviewDecisionSavingKeys: Set<string>;
  reviewFeedbackErrors: Map<string, string>;
  reviewDetailLoadErrors: Map<string, string>;
  reviewFeedbackDrafts: Map<string, string>;
  reviewFeedbackEditorKeys: Set<string>;
  reviewDecisionsClearing: boolean;
  reviewIterationStarting: boolean;
  /** Whether the review refinement dialog is open or submitting. */
  reviewRefining: boolean;
  /** A cancellation request is being submitted. */
  cancellationSending: boolean;
  /** The cancellation overlay is loading or open. */
  cancellationOpen: boolean;
  /** Whether the Progress retry dialog is loading, open, or submitting. */
  iterationRetrying: boolean;
  reviewActionError: string | null;
  reviewContractCreating: boolean;
  /** Whether the active Contract page owns an edit dialog or save request. */
  contractEditing: boolean;
  /** Whether the Contract page owns Run configuration or a start request. */
  transformRunStarting: boolean;
  expandedEvidenceItemKeys: Set<string>;
  expandedEvidenceDetailKeys: Set<string>;
  evidenceEntryLoadErrors: Map<string, string>;
  evidenceEntryLoadErrorRevision: number;
  collapsedDiffTreeKeys: Set<string>;
  expandedEventSequences: Set<number>;
  detailLoadingKeys: Set<string>;
  reviewChildLoads: Map<string, Promise<boolean>>;
  reviewDiffLoads: Map<string, Promise<void>>;
  validationOutputPreviewErrors: Map<string, string>;
  validationOutputPreviewErrorRevision: number;
}

/** Shell state and scalar route preferences retained across active-page resources. */
export interface DashboardState {
  workspaces: DashboardWorkspaceEntry[];
  selectedWorkspaceId: string | null;
  selectedTransformId: string | null;
  /** Sequence-aware status retained across transform page navigation. */
  statusResource: SequencedResource<TransformStatusSnapshot> | null;
  dashboardHealth: DashboardRuntimeHealth | null;
  backendUnavailableReason: string | null;
  backendUnavailableCode: string | null;
  backendCliVersion: string | null;
  canvasRuntime: CanvasRuntimeSnapshot | null;
  dashboardHealthError: string | null;
  preferenceError: string | null;
  activePage: PageResource<SequencedResourceValue, SequencedResourceValue> | null;
  selectedTargetId: string | null;
  selectedPatternId: string | null;
  contractPatternSearch: string;
  contractPatternRoleFilter: string;
  userPreferences: DashboardUserPreferences;
  reviewSearch: string;
  reviewTypeFilter: string;
  reviewTargetFilter: string;
  currentView: DashboardView;
  targetFilter: string;
  targetSearch: string;
  targetPageSize: number;
  targetPageIndex: number;
  targetFilterTimer: number | null;
  eventSearch: string;
  eventTargetFilter: string;
  eventCategoryFilter: string;
  eventSeverityFilter: string;
  eventKindFilter: string;
  eventWindowLimit: number;
  eventPageIndex: number;
  eventSequenceFilter: number | null;
  selectedEventSequence: number | null;
  scrollToEventSequence: number | null;
  eventFilterTimer: number | null;
  evidenceSelectionKind: string;
  evidenceSelectedItemKey: string | null;
  evidenceSearch: string;
  evidenceStatusFilter: string;
  evidenceTargetFilter: string;
  evidenceTypeFilter: string;
  evidencePattern: EvidencePatternSelection | null;
  evidenceIssue: EvidenceIssueSelection | null;
  evidenceValidation: EvidenceValidationSelection | null;
  evidenceLedgerScrollTop: number;
  diffSelectedFile: DiffFileSelection | null;
  diffEvidenceContext: DiffEvidenceContextSelection | null;
  diffSearch: string;
  diffTargetFilter: string;
  diffChangeFilter: string;
  diffEvidenceFilter: string;
  deletingTransformIds: Set<string>;
  lastEventSequence: number;
  connectionLabel: string;
  connectionTone: string;
}

/** Keeps page-owned expansion state collectible with its resource owner. */
const pageSessions = new WeakMap<PageResource<SequencedResourceValue, SequencedResourceValue>, ActivePageSession>();

/** Returns data and expansion state owned only by the supplied active page resource. */
export function activePageSession(
  resource = state.activePage): ActivePageSession {
  if (!resource) throw new Error("No dashboard page is active.");
  let session = pageSessions.get(resource);
  if (!session) {
    session = {
      targetDetailLoadingIds: new Set(),
      targetPageSlot: null,
      targetPageRequestSlot: null,
      targetPageRequestRevision: 0,
      targetPageLoading: false,
      targetPageLoadUnavailable: false,
      changedFileLoadingTokens: new Map(),
      expandedTargetIds: new Set(),
      expandedPatternIds: new Set(),
      expandedReviewGroupKeys: new Set(),
      compactReviewAutoChangeKeys: new Set(),
      compactReviewFullChangeKeys: new Set(),
      compactReviewLocalChangeKeys: new Set(),
      reviewExpansion: new ReviewExpansionState(),
      expandedReviewFindingKeys: new Set(),
      expandedReviewFindingGroupKeys: new Set(),
      expandedReviewFindingTargetKeys: new Set(),
      selectedReviewSummaryObservationKey: null,
      reviewDecisionState: null,
      reviewDecisions: new Map(),
      reviewDecisionSavingKeys: new Set(),
      reviewFeedbackErrors: new Map(),
      reviewDetailLoadErrors: new Map(),
      reviewFeedbackDrafts: new Map(),
      reviewFeedbackEditorKeys: new Set(),
      reviewDecisionsClearing: false,
      reviewIterationStarting: false,
      reviewRefining: false,
      cancellationSending: false,
      cancellationOpen: false,
      iterationRetrying: false,
      reviewActionError: null,
      reviewContractCreating: false,
      contractEditing: false,
      transformRunStarting: false,
      expandedEvidenceItemKeys: new Set(),
      expandedEvidenceDetailKeys: new Set(),
      evidenceEntryLoadErrors: new Map(),
      evidenceEntryLoadErrorRevision: 0,
      collapsedDiffTreeKeys: new Set(),
      expandedEventSequences: new Set(),
      detailLoadingKeys: new Set(),
      reviewChildLoads: new Map(),
      reviewDiffLoads: new Map(),
      validationOutputPreviewErrors: new Map(),
      validationOutputPreviewErrorRevision: 0,
    };
    pageSessions.set(resource, session);
  }
  return session;
}

/** Mutable state for the dashboard shell and exactly one active page. */
export const state: DashboardState = {
  workspaces: [],
  selectedWorkspaceId: null,
  selectedTransformId: null,
  statusResource: null,
  dashboardHealth: null,
  backendUnavailableReason: null,
  backendUnavailableCode: null,
  backendCliVersion: null,
  canvasRuntime: null,
  dashboardHealthError: null,
  preferenceError: typeof document !== "undefined" ? document.documentElement.dataset.dashboardPreferenceError ?? null : null,
  activePage: null,
  selectedTargetId: null,
  selectedPatternId: null,
  contractPatternSearch: "",
  contractPatternRoleFilter: "all",
  userPreferences: initialDashboardPreferences(),
  reviewSearch: "",
  reviewTypeFilter: "all",
  reviewTargetFilter: "all",
  currentView: defaultDashboardView,
  targetFilter: "all",
  targetSearch: "",
  targetPageSize: defaultTargetPageSize,
  targetPageIndex: 1,
  targetFilterTimer: null,
  eventSearch: "",
  eventTargetFilter: "all",
  eventCategoryFilter: "all",
  eventSeverityFilter: defaultEventSeverityFilter,
  eventKindFilter: "all",
  eventWindowLimit: defaultEventWindowLimit,
  eventPageIndex: 1,
  eventSequenceFilter: null,
  selectedEventSequence: null,
  scrollToEventSequence: null,
  eventFilterTimer: null,
  evidenceSelectionKind: "ledger",
  evidenceSelectedItemKey: null,
  evidenceSearch: "",
  evidenceStatusFilter: "all",
  evidenceTargetFilter: "all",
  evidenceTypeFilter: "all",
  evidencePattern: null,
  evidenceIssue: null,
  evidenceValidation: null,
  evidenceLedgerScrollTop: 0,
  diffSelectedFile: null,
  diffEvidenceContext: null,
  diffSearch: "",
  diffTargetFilter: "all",
  diffChangeFilter: "all",
  diffEvidenceFilter: "all",
  deletingTransformIds: new Set(),
  lastEventSequence: 0,
  connectionLabel: "connecting",
  connectionTone: "info",
};
