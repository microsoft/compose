////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      types.ts
//
//  Abstract:
//      Dashboard DTO and state types for the Compose dashboard.
//

/** Durable category assigned to a transform event. */
export type EventCategory =
  | "execution"
  | "agents"
  | "evidence"
  | "classification"
  | "review"
  | "governance"
  | "contract"
  | "system"
  | "unknown";

/** Navigable top-level dashboard pages. */
export type DashboardView = "home" | "progress" | "health" | "transform" | "review" | "evidence" | "diff";

/** Backend object with known fields and additional serialized values. */
export type LooseRecord = Record<string, any>;

/** Durable event row returned only by the bounded transform Events resource. */
export interface TransformEvent {
  schema?: string;
  eventId?: string;
  sequence?: number;
  transformId?: string;
  transformName?: string;
  iterationId?: number;
  targetId?: string;
  queueItemId?: string;
  queueAttempt?: number;
  pass?: number;
  agentId?: string;
  sessionId?: string;
  kind?: string;
  category?: EventCategory | string;
  severity?: string;
  timestamp?: string;
  status?: string;
  decision?: string;
  summary?: string;
  reason?: string;
  content?: string;
  contentTruncated?: boolean;
  attributesJson?: string;
}

/** Per-model usage accumulated across transform iterations. */
export interface TransformEventInsightModelUsage {
  model?: string;
  reasoningEffort?: string;
  callCount?: number;
  durationMs?: number;
  inputTokens?: number;
  outputTokens?: number;
  aiCredits?: number;
}

/** Materialized transform-wide insights with latest-iteration context. */
export interface TransformEventInsights {
  transformId?: string;
  /** Latest iteration represented by this transform-wide projection. */
  iterationId?: number;
  /** Number of persisted iteration contributions represented by this projection. */
  iterationCount?: number;
  /** Targets selected by the latest persisted iteration. */
  latestSelectedTargetCount?: number;
  /** Targets available when the latest persisted iteration started. */
  latestCatalogTargetCount?: number;
  targetExecutionCount?: number;
  passCount?: number;
  lastEventSequence?: number;
  requestedModel?: string;
  requestedReasoningEffort?: string;
  modelUsage?: TransformEventInsightModelUsage[];
  iterationStartedAt?: string;
  iterationCompletedAt?: string;
  wallClockMs?: number;
  latestIterationWallClockMs?: number;
  latestIterationModelDurationMs?: number;
  /** Runtime outside the union of measured execution and review intervals. */
  otherMs?: number;
  executionMs?: number;
  /** Classification and review duration, without double-counting overlapping intervals. */
  reviewMs?: number;
  eventCount?: number;
  warningCount?: number;
  errorCount?: number;
  assistantTurnCount?: number;
  promptCount?: number;
  modelCallCount?: number;
  modelDurationMs?: number;
  inputTokens?: number;
  outputTokens?: number;
  toolCallCount?: number;
  subagentCount?: number;
  skillInvocationCount?: number;
  mcpToolCallCount?: number;
  editCount?: number;
  changedFileCount?: number;
  validationCount?: number;
  classifiedFileCount?: number;
  diffCount?: number;
  addedLineCount?: number;
  deletedLineCount?: number;
  editGroupCount?: number;
  correlationEdgeCount?: number;
  matchedIssueCount?: number;
  unmatchedIssueCount?: number;
  resolvedIssueCount?: number;
  unresolvedIssueCount?: number;
  unverifiedIssueCount?: number;
}

/** Workspace identity and availability shown in the shell selector. */
export interface WorkspaceSummary extends LooseRecord {
  workspaceId?: string;
  displayName?: string;
  workspaceDirectory?: string;
  lastOpenedAt?: string | number | Date;
  primaryRemoteName?: string;
  primaryRemoteUrl?: string;
  availability?: string;
  availabilityReason?: string;
}

/** Cached transform catalog row shown in the shell selector. */
export interface TransformCatalogSummary extends LooseRecord {
  id?: string;
  workspaceId?: string;
  name?: string;
  stateDirectory?: string;
  databaseFilePath?: string;
  isIncompatible?: boolean;
  incompatibilityReason?: string;
  isUnavailable?: boolean;
  unavailabilityReason?: string;
  currentStatus?: string;
  statusPresentation?: TransformStatusPresentation;
  targetCount?: number;
  completedTargetCount?: number;
  changedFileCount?: number;
  createdAt?: string | number | Date;
  updatedAt?: string | number | Date;
  lastOpenedAt?: string | number | Date;
}

/** User-facing transform status presentation supplied by the backend. */
export interface TransformStatusPresentation extends LooseRecord {
  state?: string;
  label?: string;
  tone?: string;
  icon?: string;
  summary?: string;
  rawStatus?: string;
  reason?: string;
}

/** Registered dashboard workspace plus its currently discoverable saved transforms. */
export interface DashboardWorkspaceEntry extends LooseRecord {
  workspace?: WorkspaceSummary;
  transforms?: TransformCatalogSummary[];
}

/** Target progress and evidence counts shown in paged Target outcomes. */
export interface TransformTargetSummary extends LooseRecord {
  targetId?: string;
  workspaceDirectory?: string;
  path?: string;
  currentStatus?: string;
  statusPresentation?: TransformStatusPresentation;
  startedAt?: string;
  completedAt?: string;
  decisionKind?: string;
  decisionOutcome?: string;
  completedPassCount?: number;
  patternCount?: number;
  issueEvidenceResolvedCount?: number;
  issueEvidenceUnresolvedCount?: number;
  issueEvidenceUnverifiedCount?: number;
  issueEvidenceAmbiguousCount?: number;
}

/** Lightweight persisted cumulative target progress. */
export interface TransformDashboardTargetProgress extends TransformDashboardResource {
  targetCount: number;
  targetStatusCounts: TransformTargetStatusCounts;
}

/** One server-paged target outcome window. */
export interface TransformDashboardTargetPage extends TransformDashboardResource {
  targets: TransformTargetSummary[];
  pageIndex: number;
  pageSize: number;
  totalCount: number;
  pageCount: number;
  hasPrevious: boolean;
  hasNext: boolean;
}

/** Aggregate target status counts. */
export interface TransformTargetStatusCounts {
  total: number;
  planned: number;
  idle: number;
  queued: number;
  running: number;
  completed: number;
  blocked: number;
  failed: number;
  canceled: number;
}

/** Current transform lifecycle status. */
export interface TransformStatusSnapshot extends TransformDashboardResource {
  operation: "status";
  /** Latest iteration represented by the aggregate status. */
  iterationId?: number | null;
  targetCount: number;
  /** Whether Settings synthesized the sole target. */
  implicitTarget: boolean;
  /** Aggregate status; Running reflects active iteration queue work. */
  currentStatus: string;
  /** Cancellation is requested but its affected queue work has not ended. */
  cancellationPending: boolean;
  /** Latest failed/canceled iteration; absent when there is nothing to retry. */
  retry?: {
    /** Source identity checked again when a retry is submitted. */
    iterationId: number;
    /** Blocking reason; absent or null when retry is available. */
    unavailableReason?: string | null;
  } | null;
  targetStatusCounts: TransformTargetStatusCounts;
  progressPercentage: number;
  /** Unfiltered content availability, independent of execution mode. */
  content: TransformDashboardContent;
}

/** Content-backed dashboard pages; Health is always available. */
export interface TransformDashboardContent {
  transform: boolean;
  review: boolean;
  diff: boolean;
  evidence: boolean;
  progress: boolean;
}

/** One labeled count. */
export interface TransformCount {
  name: string;
  count: number;
}

/** Aggregate transform Evidence catalog summary. */
export interface TransformEvidenceSummary {
  validations: LooseRecord[];
  patterns: LooseRecord[];
  issues: LooseRecord[];
  validationCellCount: number;
  passedValidationCount: number;
  failedValidationCount: number;
  missingValidationCount: number;
  issueEvidenceCount: number;
  issueEvidenceResolvedCount: number;
  issueEvidenceUnresolvedCount: number;
  issueEvidenceUnverifiedCount: number;
  issueEvidenceAmbiguousCount: number;
}

/** Failed and missing validation finding tree shown in review. */
export interface TransformReviewFindingTree extends TransformDashboardResource {
  operation: "review.findings";
  sourceIterationId?: number;
  findingsRevision: string;
  validations: TransformReviewValidationFinding[];
}

/** Revision-consistent review page payload. */
export interface TransformReviewPage extends TransformDashboardResource {
  operation: "review.page";
  findingsRevision: string;
  review: TransformReviewPageIndex;
  /** Current generated summary for the represented Review. */
  summary: TransformReviewSummary | null;
  /** Prefilled authoring fields, present only when this review can receive its first contract. */
  contractCreationDefaults?: TransformContractAuthoringRequest | null;
  decisionState: TransformReviewDecisionList;
  findings: TransformReviewFindingTree;
}

/** Shared editable content of a saved contract or an authoring form. */
export interface TransformContractContent {
  goal: string | null;
  requirements?: TransformContractRequirement[] | null;
  expectedPatterns?: TransformContractExpectedPattern[] | null;
  forbiddenPatterns?: TransformContractForbiddenPattern[] | null;
  validationCommands?: TransformContractValidation[] | null;
  execution?: TransformContractExecution | null;
  access?: TransformContractAccess | null;
  scope: {
    authority: string;
    include: string[];
    exclude: string[];
    includeNestedRepos: boolean;
    includeTemp: boolean;
    workspaceRoot?: string | null;
    issues?: LooseRecord | null;
  };
}

/** Read permissions and file access denials independent of write scope. */
export interface TransformContractAccess {
  allowExternalReads: boolean;
  deny: string[];
}

/** Authoring fields and the digest required to edit an existing transform. */
export interface TransformContractAuthoringRequest extends TransformContractContent {
  name?: string | null;
  workspaceDirectory?: string;
  expectedDigest?: string | null;
}

/** Complete saved contract, including its editable name. */
export interface TransformContractDefinition extends TransformContractContent {
  name: string;
}

/** Source snippet and explicitly variable tokens for one pattern form. */
export interface TransformContractAuthoringForm {
  snippet: string;
  placeholders?: string[] | null;
}

/** An identified condition the transform must satisfy. */
export interface TransformContractRequirement {
  id?: string;
  description: string;
}

/** An identified command the transform may use for validation. */
export interface TransformContractValidation extends TransformContractRequirement {
  command: string;
}

/** Capability names explicitly authorized by the contract. */
export interface TransformContractExecution {
  skills: string[];
  subagents: string[];
  mcpServers: string[];
}

/** Discoverable workspace capabilities and any discovery warnings. */
export interface TransformReviewCapabilities extends TransformContractExecution {
  warnings: string[];
}

/** Expected code change expressed through optional before and after forms. */
export interface TransformContractExpectedPattern {
  id?: string;
  title: string;
  description: string;
  globs?: string[] | null;
  find?: TransformContractAuthoringForm | null;
  ensure?: TransformContractAuthoringForm | null;
}

/** Forbidden result, optionally conditioned on matching original code. */
export interface TransformContractForbiddenPattern {
  id?: string;
  title: string;
  description: string;
  globs?: string[] | null;
  find?: TransformContractAuthoringForm | null;
  forbid: TransformContractAuthoringForm;
}

/** Destination selected after a successful contract save or transform creation. */
export interface TransformContractAuthoringResult {
  workspaceId: string;
  transformId: string;
}

/** Resolved workspace identity and optional directory-browser contents. */
export interface TransformReviewWorkspace {
  workspaceDirectory: string;
  isCurrentWorkspace: boolean;
  parentDirectory: string | null;
  directories: string[];
}

/** Current generated Review summary. */
export interface TransformReviewSummary {
  /** User-facing explanation of the complete Review. */
  summary: string;
  /** Useful generated observations. */
  observations: TransformReviewSummaryObservation[];
}

/** One generated Review observation and its navigation targets. */
export interface TransformReviewSummaryObservation {
  /** User-facing observation text. */
  text: string;
  /** Whether deterministic Review facts require closer inspection. */
  attention: boolean;
  /** Review scopes revealed when selected. */
  scopes: TransformReviewSummaryScope[];
}

/** One existing Review scope referenced by a generated observation. */
export interface TransformReviewSummaryScope {
  /** Review scope kind. */
  kind: string;
  /** Server-issued Review scope key. */
  key: string;
}

/** Compact initial Review wire index with lazy change details omitted. */
export interface TransformReviewPageIndex
  extends Omit<TransformReviewIndex, "groups" | "changes" | "locations" | "issues" | "patterns"> {
  groups: Record<string, Omit<TransformReviewGroup, "key">>;
  changes: Record<string, TransformReviewPageChange>;
}

/** Compact initial Review change whose detail is loaded only when expanded. */
export interface TransformReviewPageChange
  extends Pick<TransformReviewChange, "editGroupId" | "label"> {
  fileKeys: string[];
  targetIds: string[];
  stats: TransformReviewPageStats;
  targetLocationCounts: number[];
  targetFileCounts: number[];
  targetAddedLineCounts: number[];
  targetDeletedLineCounts: number[];
  isUnclassified: boolean;
  searchText: string;
}

/** Aggregate Review facts retained without eager location hydration. */
export interface TransformReviewPageStats {
  locationCount: number;
  fileCount: number;
  addedLineCount: number;
  deletedLineCount: number;
}

/** One validation finding grouped across affected targets. */
export interface TransformReviewValidationFinding {
  scopeKey: string;
  validationId: string;
  description?: string;
  failedTargetCount: number;
  missingTargetCount: number;
  directStatus?: "failed" | "missing" | "unavailable";
  directExitCode?: number;
  directTargetIds?: string[];
  directSearchText?: string;
  groups: TransformReviewValidationGroup[];
}

/** One deterministic validation result group. */
export interface TransformReviewValidationGroup {
  scopeKey: string;
  parentScopeKey: string;
  label: string;
  description: string;
  status: "failed" | "missing" | "unavailable";
  exitCode?: number;
  targetCount: number;
  failedTargetCount: number;
  missingTargetCount: number;
  targetIds: string[];
  searchText: string;
}

/** One affected target represented by a validation finding group. */
export interface TransformReviewValidationTargetSummary {
  targetId: string;
  scopeKey: string;
  contentRevision?: string;
  status: "failed" | "missing";
  contractCommand?: string;
  executedCommand?: string;
  exitCode?: number;
}

/** One cursor-paged child collection for any Review parent scope. */
export interface TransformReviewChildPage extends TransformDashboardResource {
  operation: "review.children";
  reviewRevision?: string;
  findingsRevision?: string;
  parentKind: string;
  parentKey: string;
  targetId?: string;
  projection?: "locations" | "files" | "representatives";
  cursor?: string;
  nextCursor?: string;
  pageSize: number;
  totalCount: number;
  hasNext: boolean;
  items: TransformReviewChildItem[];
}

/** One discriminated child summary within a Review collection. */
export interface TransformReviewChildItem {
  kind: "location" | "validation-group" | "validation-target" | string;
  scopeKey: string;
  changeKey?: string;
  location?: TransformReviewLocation;
  file?: TransformReviewFileSummary;
  validationGroup?: TransformReviewValidationGroup;
  validationTarget?: TransformReviewValidationTargetSummary;
}

/** Exact detail for one discriminated Review node. */
export interface TransformReviewNodeDetail extends TransformDashboardResource {
  operation: "review.node";
  reviewRevision?: string;
  findingsRevision?: string;
  scopeKind: "change" | "location" | "validation-target" | string;
  scopeKey: string;
  change?: TransformReviewChange;
  issues?: Record<string, TransformReviewIssueSummary>;
  patterns?: Record<string, TransformReviewPatternSummary>;
  location?: TransformReviewLocation;
  locations?: TransformReviewLocation[];
  file?: CurrentFileDiff;
  diff?: string;
  changeFacts?: TransformChangeFact[];
  validationTarget?: TransformReviewValidationTargetSummary;
  outputPath?: string;
  outputUnavailable?: boolean;
  outputPreview?: TransformDashboardValidationOutputPreview;
}

/** Shared sequence metadata on transform-scoped dashboard resources. */
export interface TransformDashboardResource {
  operation: string;
  transformId: string;
  transformName: string;
  lastEventSequence: number;
  loadPending?: boolean;
  loadUnavailable?: boolean;
}

/** User-owned dashboard and runtime preferences loaded from the root catalog. */
export interface DashboardUserPreferences {
  /** Global dashboard theme. */
  theme: "system" | "compose-light" | "compose-dark";
  /** Whether navigation uses the horizontal header. */
  horizontalNavigation: boolean;
  showReviewContext: boolean;
  /** Whether semantic Review leaves show compact repeated-change previews. */
  compactReviewChanges: boolean;
  /** Whether compact repeated changes show up to three representative examples. */
  showMultipleCompactExamples: boolean;
  /** Whether full Review occurrence lists group locations by changed file. */
  groupReviewOccurrencesByFile: boolean;
  /** Whether Review feedback buttons follow row descriptions. */
  inlineReviewFeedbackButtons: boolean;
  /** Whether Progress shows per-target outcomes and progress. */
  showPerTargetOutcomes: boolean;
  /** Layout applied to every dashboard diff renderer. */
  diffLayout: "inline" | "side-by-side";
  showDiffWhitespace: boolean;
  showDiffEditRegions: boolean;
  showDiffEvidence: boolean;
}

/** Availability of one Health runtime update action. */
export interface DashboardRuntimeActionAvailability {
  available: boolean;
  disabledReason?: string;
}

/** Result of one Health runtime update action. */
export interface DashboardRuntimeUpdateResult {
  succeeded: boolean;
  message?: string;
}

/** Transform-independent Health page resource. */
export interface DashboardRuntimeHealth {
  operation: "health";
  lastEventSequence: number;
  composeVersion: string;
  composeHome: string;
  composeCliPath: string;
  copilotSdkVersion: string;
  copilotCliPath?: string;
  copilotCliVersion?: string;
  copilotCliReady?: boolean;
  copilotCliError?: string;
  copilotCliManaged: boolean;
  copilotCliUpdate: DashboardRuntimeActionAvailability;
  storageVersion?: number;
  rootDatabaseState: string;
  rootDatabasePath: string;
  rootDatabaseError?: string;
}

/** Transform review page index. */
export interface TransformReviewIndex extends TransformDashboardResource {
  operation: "review.changes";
  sourceIterationId?: number;
  reviewRevision: string;
  status: "empty" | "pending" | "ready" | "partial" | string;
  reason?: string;
  rootGroupKeys: string[];
  groups: Record<string, TransformReviewGroup>;
  changes?: Record<string, TransformReviewChange>;
  locations?: Record<string, TransformReviewLocation>;
  issues?: Record<string, TransformReviewIssueSummary>;
  patterns?: Record<string, TransformReviewPatternSummary>;
  diffSummary: TransformReviewDiffSummary;
  changeCount: number;
  editCount: number;
  fileCount: number;
}

/** Recorded decisions and requested feedback for the active review. */
export interface TransformReviewDecisionList extends TransformDashboardResource {
  sourceIterationId?: number;
  reviewRevision: string;
  findingsRevision: string;
  decisionsEnabled: boolean;
  decisionRevision: number;
  requestedChangesCount: number;
  requestedLocationCount: number;
  requestedTargetIds: string[];
  decisions: TransformReviewDecisionView[];
}

/** Accepted review action that starts the next transform iteration. */
export interface TransformReviewIterationStart {
  started: boolean;
  transformId: string;
  transformName: string;
  requestedChangesCount: number;
  requestedLocationCount: number;
  targetIds: string[];
}

/** One Copilot model available to dashboard actions. */
export interface DashboardAgentModel {
  /** Copilot model id. */
  id: string;
  /** User-facing model name. */
  displayName: string;
  /** Advertised premium-request multiplier. */
  billingMultiplier?: number;
  /** Whether explicit reasoning is supported. */
  supportsReasoningEffort: boolean;
  /** Supported reasoning tokens. */
  supportedReasoningEfforts: string[];
  /** Advertised default reasoning token. */
  defaultReasoningEffort?: string;
}

/** Server-lifetime defaults and discovered models for Copilot-backed dashboard actions. */
export interface DashboardAgentOptions {
  /** Resource operation name. */
  operation: "agent.options" | string;
  /** Model discovery status. */
  status: "loading" | "ready" | "error" | string;
  /** Discovery error, if any. */
  message?: string;
  /** Default model for the next action. */
  model: string;
  /** Default reasoning effort for the next action. */
  reasoningEffort?: string;
  /** Discovered models. */
  models: DashboardAgentModel[];
}

/** Copilot execution preferences selected for one dashboard action. */
export interface DashboardAgentOptionsSelection {
  /** Selected model id. */
  model: string;
  /** Selected reasoning effort. */
  reasoningEffort?: string;
}

/** One recorded review decision with display context. */
export interface TransformReviewDecisionView {
  scopeKind: "group" | "change" | "location" | string;
  scopeKey: string;
  label: string;
  locationCount: number;
  targetIds: string[];
  ancestors: Array<{ scopeKind: string; scopeKey: string }>;
  files: Array<{ targetId: string; file: string }>;
  decision: "approved" | "changes-requested" | string;
  feedback?: string;
}

/** One recursively nested review group. */
export interface TransformReviewGroup {
  key: string;
  groupId: string;
  parentKey?: string;
  childGroupKeys: string[];
  label: string;
  description?: string;
  kind?: string;
  changeKeys: string[];
  editCount: number;
  stats: TransformReviewPageStats;
}

/** One normalized mechanical review change. */
export interface TransformReviewChange {
  key: string;
  editGroupId: string;
  shapeName: string;
  removed?: string;
  added?: string;
  label: string;
  rationale?: string;
  isUnclassified: boolean;
  locationKeys: string[];
  issueKeys: string[];
  patternKeys: string[];
  nextAction?: string;
  /** Compact root aggregate facts available before lazy detail hydration. */
  stats?: TransformReviewPageStats;
  /** Compact root aggregate facts keyed by target. */
  targetStats?: Record<string, TransformReviewPageStats>;
  /** Distinct target/file identities represented by this change. */
  fileKeys?: string[];
  /** Canonical Review file scopes aligned with target/file identities. */
  fileScopeKeys?: string[];
  /** Distinct targets represented by this change. */
  targetIds?: string[];
  /** Normalized lazy location and evidence search text. */
  searchText?: string;
}

/** One normalized changed source location shared across review groupings. */
export interface TransformReviewLocation {
  key: string;
  targetId: string;
  editKey?: string;
  file: string;
  hunkIndex?: number;
  oldStart: number;
  oldCount: number;
  newStart: number;
  newCount: number;
  line: number;
  nextAction?: string;
  diff?: string;
}

/** One edit group's exact occurrence coverage within a changed file. */
export interface TransformReviewFileSummary {
  targetId: string;
  file: string;
  stats: TransformReviewPageStats;
}

/** Compact issue evidence attached to one review location. */
export interface TransformReviewIssueSummary {
  locationKey: string;
  targetId?: string;
  count?: number;
  issueId: string;
  code?: string;
  status?: string;
}

/** Compact exact pattern instance attached to one review location. */
export interface TransformReviewPatternSummary {
  locationKey: string;
  targetId?: string;
  count?: number;
  patternId: string;
  title?: string;
  description?: string;
  role?: string;
  status?: "resolved" | "unresolved" | "unverified";
}

/** Transform-wide line totals represented by the review index. */
export interface TransformReviewDiffSummary {
  changedFileCount: number;
  addedLineCount: number;
  deletedLineCount: number;
}

/** Compact transform Evidence catalog. */
export interface TransformEvidenceCatalog extends TransformDashboardResource {
  operation: "evidence.catalog";
  targetIds: string[];
  evidence: TransformEvidenceSummary;
}

/** One target result contained in a batched Evidence entry response. */
export interface TransformEvidenceEntryTarget {
  targetId: string;
  pattern?: LooseRecord;
  validation?: LooseRecord;
  issues: LooseRecord[];
  locations: LooseRecord[];
  currentFileDiffs: CurrentFileDiff[];
}

/** One generic Evidence entry continuation batch response. */
export interface TransformEvidenceEntryBatch extends TransformDashboardResource {
  operation: "evidence.entry";
  kind: "issue" | "pattern" | "validation";
  key: string;
  batchIndex: number;
  batchSize: number;
  batchCount: number;
  totalCount: number;
  summary: LooseRecord;
  rows: TransformEvidenceEntryTarget[];
}

/** Lightweight pattern evidence for one target and file. */
export interface TransformEvidencePatternFileSummary {
  targetId: string;
  patternId: string;
  filePath: string;
  hasDiff: boolean;
  changeType?: string;
  instanceCount: number;
  locationCount: number;
  instanceStatuses: TransformCount[];
}

/** One bounded page of lightweight pattern evidence files. */
export interface TransformEvidencePatternFilePage extends TransformDashboardResource {
  operation: "evidence.pattern-files";
  patternId: string;
  summary?: LooseRecord;
  pageIndex: number;
  pageSize: number;
  pageCount: number;
  totalCount: number;
  items: TransformEvidencePatternFileSummary[];
}

/** Lazily loaded bounded tail of one validation output file. */
export interface TransformDashboardValidationOutputPreview extends TransformDashboardResource {
  operation: "evidence.validation-output";
  targetId: string;
  validationId: string;
  output?: string;
  truncated: boolean;
}

/** Patch-free changed-file index row. */
export interface TransformDashboardChangedFile {
  targetId: string;
  filePath: string;
  oldPath?: string;
  changeType: string;
  diffDigest?: string;
  addedLineCount: number;
  deletedLineCount: number;
  factCount: number;
  language?: string;
  extension?: string;
  evidenceStatus?: string;
  eventSequence?: number;
  capturedAt: string;
  patternInstances: TransformDashboardChangedFilePattern[];
  issueEvidence: TransformDashboardChangedFileIssue[];
  correlations: TransformDashboardChangedFileCorrelation[];
  searchFields: string[];
}
/** Compact exact pattern-instance metadata in a patch-free Changes index row. */
export interface TransformDashboardChangedFilePattern {
  instanceId: string;
  patternId: string;
  status: "resolved" | "unresolved" | "unverified";
  reason: string;
  form?: string;
  side?: "old" | "new";
  lineNumber?: number;
}

/** Compact issue metadata in a patch-free Changes index row. */
export interface TransformDashboardChangedFileIssue {
  key: string;
  code?: string;
  status?: string;
  startLine?: number;
}

/** Compact correlation metadata in a patch-free Changes index row. */
export interface TransformDashboardChangedFileCorrelation {
  editGroupId?: string;
  evidenceKind?: string;
  evidenceId?: string;
  evidenceRole?: string;
  diffSide?: string;
  method?: string;
  factId?: string;
  code?: string;
  status?: string;
  line?: number;
}

/** Changes page metadata index. */
export interface TransformDashboardChanges extends TransformDashboardResource {
  /** Whether Settings synthesized the sole target. */
  implicitTarget: boolean;
  files: TransformDashboardChangedFile[];
}

/** One selected changed-file detail. */
export interface TransformDashboardChangedFileDetail extends TransformDashboardResource {
  operation: "changes.file";
  file: CurrentFileDiff;
}

/** One event facet value and count. */
export interface TransformDashboardEventFacet {
  value: string;
  count: number;
}

/** Event controls loaded independently from the selected event window. */
export interface TransformDashboardEventFacets extends TransformDashboardResource {
  targets: TransformDashboardEventFacet[];
  severities: TransformDashboardEventFacet[];
  kinds: TransformDashboardEventFacet[];
  categories: TransformDashboardEventFacet[];
  totalCount: number;
  targetOtherCount: number;
  severityOtherCount: number;
  kindOtherCount: number;
  categoryOtherCount: number;
  targetsTruncated: boolean;
  severitiesTruncated: boolean;
  kindsTruncated: boolean;
  categoriesTruncated: boolean;
}

/** Event insights loaded independently from the selected event window. */
export interface TransformDashboardEventInsights extends TransformDashboardResource {
  insights?: TransformEventInsights;
}

/** Bounded Events page. */
export interface TransformDashboardEventPage extends TransformDashboardResource {
  events: TransformEvent[];
  hasOlder: boolean;
  hasNewer: boolean;
  totalCount: number;
  pageIndex: number;
}

/** Compact SSE invalidation; it never carries an event payload. */
export interface TransformDashboardInvalidation {
  sequence: number;
  kind: string;
  targetId?: string;
  timestamp: string;
  resources: string[];
  reviewSourceIterationId?: number;
  reviewDecisionRevision?: number;
}

/** Canonical current Compose-captured diff row returned by the backend. */
export interface CurrentFileDiff {
  targetId?: string;
  filePath?: string;
  path?: string;
  oldPath?: string;
  changeType?: string;
  rawPatch?: string;
  diffDigest?: string;
  hunksJson?: string;
  addedLineCount?: number;
  deletedLineCount?: number;
  fileSha256?: string;
  fileSize?: number;
  language?: string;
  extension?: string;
  reconciliationStatus?: string;
  reasonCode?: string;
  captureId?: string;
  iterationId?: number;
  pass?: number;
  eventSequence?: number;
  source?: string;
  status?: string;
  baseBranch?: string;
  capturedAt?: string;
  diffStructure?: LooseRecord;
  changeFacts?: TransformChangeFact[];
  correlatedChangeFacts?: TransformChangeFact[];
  targetWorkspaceDirectory?: string | null;
}

/** Exact one-based UTF-16 source range for one change fact side. */
export interface TransformChangeFactRange {
  startLine: number;
  startColumn: number;
  endLine: number;
  endColumn: number;
}

/** Exact one-based UTF-16 old-side insertion point. */
export interface TransformChangeFactPoint {
  line: number;
  column: number;
}

/** Structural owner enriching one exact fact side. */
export interface TransformChangeFactOwner {
  kind: string;
  range: TransformChangeFactRange;
}

/** One normalized atomic source change. */
export interface TransformChangeFact {
  factId: string;
  editKey: string;
  ordinal: number;
  kind: "insert" | "delete" | "replace" | string;
  atomKind: string;
  extractionMethod: "syntactic" | "lexical" | "diff" | string;
  beforeRange?: TransformChangeFactRange;
  afterRange?: TransformChangeFactRange;
  beforeAnchor?: TransformChangeFactPoint;
  beforeOwner?: TransformChangeFactOwner;
  afterOwner?: TransformChangeFactOwner;
}

/** Mostly-static transform contract page resource. */
export interface TransformContractResponse extends TransformDashboardResource {
  error?: string;
  lastUsedRevision?: number;
  digest?: string;
  workspaceDirectory?: string;
  canEdit?: boolean;
  summary?: LooseRecord;
  contract?: TransformContractDefinition;
  executionCapabilities?: LooseRecord;
  issueCaptures?: LooseRecord[];
  patternDefinitionAnalyses?: PatternDefinitionAnalysis[];
}

/** Transient comparison of raw snippet text, never saved as review evidence. */
export interface TransformReviewPatternPreview {
  diff: string;
  changeFacts: TransformChangeFact[];
  before: TransformReviewPatternFormPreview;
  after: TransformReviewPatternFormPreview;
}

/** Authored placeholders and candidate selections in one previewed snippet. */
export interface TransformReviewPatternFormPreview {
  slots: PatternDefinitionSlotRange[];
  selectionSlots: PatternDefinitionSlotRange[];
}

/** Current snippets, placeholders, selections, and scope for read-only highlighting. */
export interface TransformReviewPatternPreviewRequest {
  before: string;
  after: string;
  beforePlaceholders: string[];
  afterPlaceholders: string[];
  beforeSelection: string;
  afterSelection: string;
  globs: string[];
}

/** Derived structural analysis for one authored pattern. */
export interface PatternDefinitionAnalysis {
  definitionDigest: string;
  patternId: string;
  patternRole: string;
  find?: PatternDefinitionFormAnalysis;
  ensure?: PatternDefinitionFormAnalysis;
  forbid?: PatternDefinitionFormAnalysis;
  changeFacts: TransformChangeFact[];
}

/** Derived analysis for one authored pattern form. */
export interface PatternDefinitionFormAnalysis {
  slots: PatternDefinitionSlotRange[];
}

/** One exact authored placeholder range. */
export interface PatternDefinitionSlotRange extends TransformChangeFactRange {
  name: string;
  atomKind: string;
}

/** Target case-file details loaded lazily when a target is selected. */
export interface TransformTargetDetail extends TransformDashboardResource {
  operation: "targets.detail";
  targetId: string;
  target: TransformTargetSummary;
  execution: LooseRecord;
}

/** Selected changed file and its target-scoped identity. */
export interface DiffFileSelection {
  targetId?: string;
  filePath?: string;
}

/** Describes selected Evidence context carried into the diff view. */
export interface DiffEvidenceContextSelection {
  targetId: string;
  patternId: string;
}

/** Target-pattern identity selected by an Evidence route. */
export interface EvidencePatternSelection {
  targetId?: string;
  patternId?: string;
}

/** Target-issue identity selected by an Evidence route. */
export interface EvidenceIssueSelection {
  targetId?: string;
  issueKey?: string;
}

/** Target-validation identity selected by an Evidence route. */
export interface EvidenceValidationSelection {
  targetId?: string;
  validationId?: string;
}

/** Union of active page index payloads. */
export type DashboardPageData =
  | TransformContractResponse
  | DashboardRuntimeHealth
  | TransformReviewIndex
  | TransformEvidenceCatalog
  | TransformDashboardChanges
  | TransformDashboardEventPage;
