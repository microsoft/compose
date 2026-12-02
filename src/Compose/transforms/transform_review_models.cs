////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_review_models.cs
//
//  Abstract:
//      Interactive review state, indexes, projections, decisions, and drilldown models.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Supported persisted review decision kinds.
    /// </summary>
    internal static class TransformReviewDecisionKinds
    {
        /// <summary>
        /// Explicitly approves the selected review scope.
        /// </summary>
        internal const string Approved = "approved";

        /// <summary>
        /// Requests a source change for the selected review scope.
        /// </summary>
        internal const string ChangesRequested = "changes-requested";
    }

    /// <summary>
    /// Stable machine-readable review operation error codes.
    /// </summary>
    internal static class TransformReviewErrorCodes
    {
        /// <summary>
        /// Requested parent feedback conflicts with existing child feedback.
        /// </summary>
        internal const string ChildFeedbackLock = "review_child_feedback_lock";
        /// <summary>
        /// The review was already consumed by a later iteration.
        /// </summary>
        internal const string Consumed = "review_consumed";
        /// <summary>
        /// Explicit decision revision changed.
        /// </summary>
        internal const string DecisionRevisionConflict = "review_decision_revision_conflict";
        /// <summary>
        /// Group-location continuation cursor is invalid.
        /// </summary>
        internal const string ChildCursorInvalid = "review_child_cursor_invalid";
        /// <summary>
        /// The validation finding projection revision changed.
        /// </summary>
        internal const string FindingsProjectionChanged = "review_findings_projection_changed";
        /// <summary>
        /// Recursive review group key is invalid.
        /// </summary>
        internal const string GroupKeyInvalid = "review_group_key_invalid";
        /// <summary>
        /// Parent approval already covers the requested approval.
        /// </summary>
        internal const string ParentApprovalCoverage = "review_parent_approval_coverage";
        /// <summary>
        /// Existing parent feedback locks the requested child scope.
        /// </summary>
        internal const string ParentFeedbackLock = "review_parent_feedback_lock";
        /// <summary>
        /// The review projection revision changed.
        /// </summary>
        internal const string ProjectionChanged = "review_projection_changed";
        /// <summary>
        /// Submitted feedback-package selection changed.
        /// </summary>
        internal const string SelectionChanged = "review_selection_changed";
        /// <summary>
        /// The review source iteration changed.
        /// </summary>
        internal const string SourceChanged = "review_source_changed";
        /// <summary>
        /// Target selector is invalid.
        /// </summary>
        internal const string TargetSelectorInvalid = "review_target_selector_invalid";
        /// <summary>
        /// Target regular expression is invalid.
        /// </summary>
        internal const string TargetSelectorInvalidRegex = "review_target_selector_invalid_regex";
    }

    /// <summary>
    /// A review request rejected because its input is invalid.
    /// </summary>
    internal sealed class TransformReviewRequestException : ArgumentException
    {
        /// <summary>
        /// Creates one coded invalid review request.
        /// </summary>
        internal TransformReviewRequestException(string code, string message, string paramName = null)
            : base(message, paramName)
        {
            Code = code;
        }

        /// <summary>
        /// Stable machine-readable error code.
        /// </summary>
        internal string Code { get; }
    }

    /// <summary>
    /// A review request rejected because current durable state changed.
    /// </summary>
    internal sealed class TransformReviewConflictException : InvalidOperationException
    {
        /// <summary>
        /// Creates one coded review state conflict.
        /// </summary>
        internal TransformReviewConflictException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        /// <summary>
        /// Stable machine-readable error code.
        /// </summary>
        internal string Code { get; }
    }

    /// <summary>
    /// One active explicit review decision.
    /// </summary>
    internal sealed record TransformReviewDecision
    {
        /// <summary>
        /// Group, change, change-file, or location scope.
        /// </summary>
        public string ScopeKind { get; init; }

        /// <summary>
        /// Server-issued canonical review key.
        /// </summary>
        public string ScopeKey { get; init; }

        /// <summary>
        /// Identity of the exact code and evidence covered by the decision.
        /// </summary>
        [JsonIgnore]
        public string ScopeRevision { get; init; }

        /// <summary>
        /// Approved or changes-requested decision.
        /// </summary>
        public string Decision { get; init; }

        /// <summary>
        /// Required human feedback for a changes-requested decision.
        /// </summary>
        public string Feedback { get; init; }

        /// <summary>
        /// UTC timestamp when the explicit decision was first recorded.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// UTC timestamp when the explicit decision was last updated.
        /// </summary>
        public DateTime UpdatedAt { get; init; }
    }

    /// <summary>
    /// Canonical review scope selected by a caller.
    /// </summary>
    internal sealed record TransformReviewScope(string ScopeKey)
    {
        /// <summary>
        /// Concrete scope kind derived from the canonical key.
        /// </summary>
        [JsonIgnore]
        internal string ScopeKind => TransformReviewKeys.Decode(ScopeKey).Kind;
    }

    /// <summary>
    /// Caller-supplied decision for the current review.
    /// </summary>
    internal sealed record TransformReviewDecisionInput(
        string ScopeKey,
        string Decision,
        string Feedback = null)
    {
        /// <summary>
        /// Concrete scope kind derived from the canonical key.
        /// </summary>
        [JsonIgnore]
        internal string ScopeKind => TransformReviewKeys.Decode(ScopeKey).Kind;
    }

    /// <summary>
    /// Persisted review state for one completed source iteration.
    /// </summary>
    internal sealed record TransformReviewState
    {
        /// <summary>
        /// Transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Completed iteration whose current projection is being reviewed.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// Exact review projection revision accepted by decision writes.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Monotonic version incremented on every explicit decision mutation.
        /// </summary>
        public int DecisionRevision { get; init; }

        /// <summary>
        /// Later iteration that consumed this review, when any.
        /// </summary>
        public long? ConsumedByIterationId { get; init; }

        /// <summary>
        /// UTC timestamp when the first explicit decision was recorded.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// UTC timestamp when the review state last changed.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// Active explicit review decisions.
        /// </summary>
        public IReadOnlyList<TransformReviewDecision> Decisions { get; init; } = [];
    }

    /// <summary>
    /// Revision-safe request to save one explicit review decision.
    /// </summary>
    internal sealed record TransformReviewDecisionRequest
    {
        /// <summary>
        /// Completed source iteration being reviewed.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// Expected current review projection revision.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Expected current validation finding projection revision.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Expected current explicit-decision revision.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }

        /// <summary>
        /// Server-issued canonical review key.
        /// </summary>
        public string ScopeKey { get; init; }

        /// <summary>
        /// Concrete scope kind derived from the canonical key.
        /// </summary>
        [JsonIgnore]
        internal string ScopeKind =>
            string.IsNullOrWhiteSpace(ScopeKey)
                ? null
                : TransformReviewKeys.Decode(ScopeKey).Kind;

        /// <summary>
        /// Approved or changes-requested decision.
        /// </summary>
        public string Decision { get; init; }

        /// <summary>
        /// Required human feedback for changes-requested.
        /// </summary>
        public string Feedback { get; init; }
    }

    /// <summary>
    /// Revision-safe request to clear one explicit review decision.
    /// </summary>
    internal sealed record TransformReviewDecisionClearRequest
    {
        /// <summary>
        /// Completed source iteration being reviewed.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// Expected current review projection revision.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Expected current validation finding projection revision.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Expected current explicit-decision revision.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }

        /// <summary>
        /// Server-issued canonical review key.
        /// </summary>
        public string ScopeKey { get; init; }

        /// <summary>
        /// Concrete scope kind derived from the canonical key.
        /// </summary>
        [JsonIgnore]
        internal string ScopeKind =>
            string.IsNullOrWhiteSpace(ScopeKey)
                ? null
                : TransformReviewKeys.Decode(ScopeKey).Kind;
    }

    /// <summary>
    /// Compact counts for the current explicit review decisions.
    /// </summary>
    internal sealed record TransformReviewDecisionSummary
    {
        /// <summary>
        /// Number of explicit approvals.
        /// </summary>
        public int ApprovedCount { get; init; }

        /// <summary>
        /// Number of explicit requested-changes decisions.
        /// </summary>
        public int ChangesRequestedCount { get; init; }

        /// <summary>
        /// Total number of explicit decisions.
        /// </summary>
        public int TotalCount => ApprovedCount + ChangesRequestedCount;
    }

    /// <summary>
    /// Display summary for one canonical review scope.
    /// </summary>
    internal sealed record TransformReviewScopeSummary(string Label, int LocationCount);

    /// <summary>
    /// One recorded review decision with display context.
    /// </summary>
    /// <param name="ScopeKind">Canonical review scope kind.</param>
    /// <param name="ScopeKey">Server-issued review scope key.</param>
    /// <param name="Label">Human-readable scope label.</param>
    /// <param name="LocationCount">Number of affected code locations.</param>
    /// <param name="TargetIds">Concrete targets affected by requested feedback.</param>
    /// <param name="Ancestors">Canonical parent scopes, nearest parent last.</param>
    /// <param name="Files">Distinct target/file references included with requested feedback.</param>
    /// <param name="Decision">Recorded decision kind.</param>
    /// <param name="Feedback">Saved requested-feedback text.</param>
    internal sealed record TransformReviewDecisionView(
        string ScopeKind,
        string ScopeKey,
        string Label,
        int LocationCount,
        IReadOnlyList<string> TargetIds,
        IReadOnlyList<TransformReviewDecisionScopeReference> Ancestors,
        IReadOnlyList<TransformReviewDecisionFile> Files,
        string Decision,
        string Feedback);

    /// <summary>
    /// Canonical parent scope for one recorded review decision.
    /// </summary>
    /// <param name="ScopeKind">Canonical review scope kind.</param>
    /// <param name="ScopeKey">Server-issued review scope identity.</param>
    internal sealed record TransformReviewDecisionScopeReference(
        string ScopeKind,
        string ScopeKey);

    /// <summary>
    /// Distinct target/file reference included with requested review feedback.
    /// </summary>
    /// <param name="TargetId">Target containing the file.</param>
    /// <param name="File">Workspace-relative source file.</param>
    internal sealed record TransformReviewDecisionFile(
        string TargetId,
        string File);

    /// <summary>
    /// Recorded review decisions selected for display.
    /// </summary>
    internal sealed record TransformReviewDecisionList(
        string Operation,
        string TransformId,
        string TransformName,
        long LastEventSequence,
        long? SourceIterationId,
        string ReviewRevision,
        string FindingsRevision,
        bool DecisionsEnabled,
        int DecisionRevision,
        int RequestedChangesCount,
        int RequestedLocationCount,
        IReadOnlyList<string> RequestedTargetIds,
        IReadOnlyList<TransformReviewDecisionView> Decisions);

    /// <summary>
    /// Validation review finding tree.
    /// </summary>
    internal sealed record TransformReviewFindingTree
    {
        /// <summary>
        /// Resource operation name.
        /// </summary>
        public string Operation { get; init; } = "review.findings";

        /// <summary>
        /// Stable transform identity.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Last event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Latest transform iteration whose current findings are represented.
        /// </summary>
        public long? SourceIterationId { get; init; }

        /// <summary>
        /// Stable identity of the represented validation evidence and grouping.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Failed or missing validations grouped by validation id.
        /// </summary>
        public IReadOnlyList<TransformReviewValidationFinding> Validations { get; init; } = [];
    }

    /// <summary>
    /// One validation that needs human review across one or more targets.
    /// </summary>
    /// <param name="ScopeKey">Server-issued validation review scope key.</param>
    /// <param name="ValidationId">Validation identifier.</param>
    /// <param name="Description">Optional validation description.</param>
    /// <param name="FailedTargetCount">Number of targets with failed results.</param>
    /// <param name="MissingTargetCount">Number of targets without current results.</param>
    /// <param name="DirectStatus">Disposition when the validation has one direct result bucket.</param>
    /// <param name="DirectExitCode">Exit code for the direct result bucket, when available.</param>
    /// <param name="DirectTargetIds">Target ids in the direct result bucket.</param>
    /// <param name="DirectSearchText">Searchable text covering direct target summaries.</param>
    /// <param name="Groups">Deterministic result groups.</param>
    /// <param name="Targets">Affected target rows retained for exact server-side scope resolution.</param>
    internal sealed record TransformReviewValidationFinding(
        string ScopeKey,
        string ValidationId,
        string Description,
        int FailedTargetCount,
        int MissingTargetCount,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string DirectStatus,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        int? DirectExitCode,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<string> DirectTargetIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string DirectSearchText,
        IReadOnlyList<TransformReviewValidationGroup> Groups,
        [property: JsonIgnore] IReadOnlyList<TransformReviewValidationFindingTarget> Targets);

    /// <summary>
    /// One deterministic validation result bucket between a validation and its targets.
    /// </summary>
    internal sealed record TransformReviewValidationGroup
    {
        /// <summary>
        /// Server-issued validation-group review scope key.
        /// </summary>
        public string ScopeKey { get; init; }

        /// <summary>
        /// Parent validation scope key.
        /// </summary>
        public string ParentScopeKey { get; init; }

        /// <summary>
        /// Human-readable group label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Human-readable explanation of the shared validation result.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Failed, missing, or unavailable result disposition.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Process exit code represented by this group, when available.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// Number of target results represented by this group.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Number of failed target results represented by this group.
        /// </summary>
        public int FailedTargetCount { get; init; }

        /// <summary>
        /// Number of missing target results represented by this group.
        /// </summary>
        public int MissingTargetCount { get; init; }

        /// <summary>
        /// Target identities represented by this group.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; } = [];

        /// <summary>
        /// Normalized text covering lazily loaded target fields.
        /// </summary>
        public string SearchText { get; init; }

        /// <summary>
        /// Target rows retained for exact server-side scope resolution and paging.
        /// </summary>
        [JsonIgnore]
        internal IReadOnlyList<TransformReviewValidationFindingTarget> Targets { get; init; } = [];
    }

    /// <summary>
    /// One target represented by a validation finding.
    /// </summary>
    internal sealed record TransformReviewValidationFindingTarget
    {
        /// <summary>
        /// Target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Server-issued validation-target review scope key.
        /// </summary>
        public string ScopeKey { get; init; }

        /// <summary>
        /// Current validation status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Validation command declared by the transform contract.
        /// </summary>
        public string ContractCommand { get; init; }

        /// <summary>
        /// Target-local command that was executed.
        /// </summary>
        public string ExecutedCommand { get; init; }

        /// <summary>
        /// Validation process exit code.
        /// </summary>
        public int? ExitCode { get; init; }

        /// <summary>
        /// Validated absolute path to complete validation output stored outside the review payload.
        /// </summary>
        public string OutputPath { get; init; }

        /// <summary>
        /// Whether persisted validation output was expected but its artifact is unavailable.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OutputUnavailable { get; init; }

        /// <summary>
        /// Stable identity of the exact validation evidence represented by this target.
        /// </summary>
        [JsonIgnore]
        internal string ContentRevision { get; init; }
    }

    /// <summary>
    /// Target selection derived from review for the next iteration.
    /// </summary>
    /// <param name="TransformId">Stable transform id.</param>
    /// <param name="TransformName">Display transform name.</param>
    /// <param name="RequestedChangesCount">Selected feedback entry count.</param>
    /// <param name="RequestedLocationCount">Selected source location count.</param>
    /// <param name="TargetIds">Exact selected target ids.</param>
    internal sealed record TransformReviewIterationSelection(
        string TransformId,
        string TransformName,
        int RequestedChangesCount,
        int RequestedLocationCount,
        IReadOnlyList<string> TargetIds);

    /// <summary>
    /// Supplies a catalog selector for a Run target preview.
    /// </summary>
    /// <param name="TargetSelector">Selector text to preview.</param>
    internal sealed record TransformIterationTargetSelectorRequest(string TargetSelector);

    /// <summary>
    /// Supplies a catalog selector and the Review dialog's revision-bound feedback selection.
    /// </summary>
    internal sealed record TransformReviewTargetSelectorRequest
    {
        /// <summary>
        /// Completed source iteration displayed by the dialog.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// The review projection revision displayed by the dialog.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// The validation finding projection revision displayed by the dialog.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Decision revision displayed by the dialog.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }

        /// <summary>
        /// Selected server-issued feedback scope keys.
        /// </summary>
        public IReadOnlyList<string> SelectedScopeKeys { get; init; } = [];

        /// <summary>
        /// Catalog selector to preview.
        /// </summary>
        public string TargetSelector { get; init; }
    }

    /// <summary>
    /// Preview of one target selector within the current executable catalog.
    /// </summary>
    /// <param name="TargetSelector">Selector text that was previewed.</param>
    /// <param name="AvailableTargetCount">Current catalog target count.</param>
    /// <param name="TargetIds">Exact matching target ids.</param>
    internal sealed record TransformIterationTargetSelectorResolution(
        string TargetSelector,
        int AvailableTargetCount,
        IReadOnlyList<string> TargetIds);

    /// <summary>
    /// Current executable target catalog available to Run and Review iteration dialogs.
    /// </summary>
    /// <param name="TargetCount">Current catalog target count.</param>
    /// <param name="TargetIds">Current catalog target ids.</param>
    internal sealed record TransformIterationTargetCatalogSnapshot(
        int TargetCount,
        IReadOnlyList<string> TargetIds);

    /// <summary>
    /// Revision-bound transient feedback package selection for one review iteration.
    /// </summary>
    internal sealed record TransformReviewIterationRequest
    {
        /// <summary>
        /// Completed source iteration displayed by the submission dialog.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// Review projection revision displayed by the submission dialog.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Validation finding projection revision displayed by the dialog.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Decision revision displayed by the submission dialog.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }

        /// <summary>
        /// Server-issued requested-feedback scope keys selected for submission.
        /// </summary>
        public IReadOnlyList<string> SelectedScopeKeys { get; init; } = [];

        /// <summary>
        /// Server-issued target ids selected from the chosen feedback packages.
        /// </summary>
        public IReadOnlyList<string> SelectedTargetIds { get; init; } = [];

        /// <summary>
        /// Optional execution-context sections selected for the new iteration.
        /// </summary>
        public IReadOnlyList<string> InitialContextKinds { get; init; } =
            TransformIterationContextKinds.All;
    }

    /// <summary>
    /// Selects instructions and hints for semantic-only refinement.
    /// </summary>
    internal record TransformReviewRefinementRequest
    {
        /// <summary>
        /// Completed review iteration whose inputs should be refined.
        /// </summary>
        public long SourceIterationId { get; init; }
        /// <summary>
        /// Expected current review content identity.
        /// </summary>
        public string ReviewRevision { get; init; }
        /// <summary>
        /// Expected feedback counter before admission.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }
        /// <summary>
        /// Additional guidance for this semantic pass.
        /// </summary>
        public string Instructions { get; init; }
        /// <summary>
        /// Include existing groups and memberships as hints.
        /// </summary>
        public bool IncludeCurrentGrouping { get; init; } = true;
        /// <summary>
        /// Include the current summary and observations as hints.
        /// </summary>
        public bool IncludeCurrentObservations { get; init; } = true;
    }

    /// <summary>
    /// Durable inputs retained through classification and summary work.
    /// </summary>
    internal sealed record TransformReviewRefinementContext
    {
        /// <summary>
        /// Saved target selection inherited by this review-only iteration.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; }
        /// <summary>
        /// Existing review input boundary, including explicit target exclusions.
        /// </summary>
        public IReadOnlyList<string> ReviewTargetIds { get; init; }
        /// <summary>
        /// Original contract goal or review description captured for this pass.
        /// </summary>
        public string AnalysisContext { get; init; }
        /// <summary>
        /// Pass-specific guidance without changing the original analysis context.
        /// </summary>
        public string Instructions { get; init; }
        /// <summary>
        /// Optional prior grouping without its execution state.
        /// </summary>
        public TransformSemanticClassificationSnapshot Grouping { get; init; }
        /// <summary>
        /// Optional prior summary and observation text.
        /// </summary>
        public IReadOnlyList<string> Observations { get; init; }
    }

    /// <summary>
    /// Current generated summary for one completed review iteration.
    /// </summary>
    internal sealed record TransformReviewSummary
    {
        /// <summary>
        /// Iteration represented by the summary.
        /// </summary>
        [JsonIgnore]
        public long SourceIterationId { get; init; }
        /// <summary>
        /// Review content revision represented by the summary.
        /// </summary>
        [JsonIgnore]
        public string ReviewRevision { get; init; }
        /// <summary>
        /// Validation findings revision represented by the summary.
        /// </summary>
        [JsonIgnore]
        public string FindingsRevision { get; init; }
        /// <summary>
        /// User-facing explanation of the complete Review.
        /// </summary>
        public string Summary { get; init; }
        /// <summary>
        /// Useful observations selected for the reviewer.
        /// </summary>
        public IReadOnlyList<TransformReviewSummaryObservation> Observations { get; init; } = [];
    }

    /// <summary>
    /// One generated review observation and its navigation targets.
    /// </summary>
    internal sealed record TransformReviewSummaryObservation
    {
        /// <summary>
        /// User-facing review observation text.
        /// </summary>
        public string Text { get; init; }
        /// <summary>
        /// Whether deterministic review facts require closer inspection.
        /// </summary>
        public bool Attention { get; init; }
        /// <summary>
        /// Review scopes revealed when the observation is selected.
        /// </summary>
        public IReadOnlyList<TransformReviewSummaryScope> Scopes { get; init; } = [];
    }

    /// <summary>
    /// One existing review scope referenced by a generated observation.
    /// </summary>
    internal sealed record TransformReviewSummaryScope
    {
        /// <summary>
        /// Review scope kind.
        /// </summary>
        public string Kind { get; init; }
        /// <summary>
        /// Server-issued review scope key.
        /// </summary>
        public string Key { get; init; }
    }

    /// <summary>
    /// Transform review index.
    /// </summary>
    internal sealed record TransformReviewIndex
    {
        /// <summary>
        /// Operation name emitted with the response.
        /// </summary>
        public string Operation { get; init; } = "review.changes";

        /// <summary>
        /// Stable transform identity.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Last event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Latest transform iteration whose current projection is represented.
        /// </summary>
        public long? SourceIterationId { get; init; }

        /// <summary>
        /// Whether the represented source iteration accepts explicit decisions.
        /// </summary>
        [JsonIgnore]
        public bool DecisionsEnabled { get; init; }

        /// <summary>
        /// Stable identity of the persisted diff and edit content represented by this review.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Current explicit decision state when requested by the caller.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewState DecisionState { get; init; }

        /// <summary>
        /// Compact explicit-decision counts when requested by the caller.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewDecisionSummary DecisionSummary { get; init; }

        /// <summary>
        /// Readiness status for the current group hierarchy.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Optional explanation for a non-ready status.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Ordered root review group keys.
        /// </summary>
        public IReadOnlyList<string> RootGroupKeys { get; init; } = [];

        /// <summary>
        /// Review groups keyed by server-issued identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewGroup> Groups { get; init; }
            = new Dictionary<string, TransformReviewGroup>(StringComparer.Ordinal);

        /// <summary>
        /// Expanded changes keyed by server-issued identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewChange> Changes { get; init; }
            = new Dictionary<string, TransformReviewChange>(StringComparer.Ordinal);

        /// <summary>
        /// Expanded locations keyed by server-issued identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewLocation> Locations { get; init; }
            = new Dictionary<string, TransformReviewLocation>(StringComparer.Ordinal);

        /// <summary>
        /// Shared issue facts keyed by response-local identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewIssueSummary> Issues { get; init; }
            = new Dictionary<string, TransformReviewIssueSummary>(StringComparer.Ordinal);

        /// <summary>
        /// Shared pattern facts keyed by response-local identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewPatternSummary> Patterns { get; init; }
            = new Dictionary<string, TransformReviewPatternSummary>(StringComparer.Ordinal);

        /// <summary>
        /// Shared edit-region facts keyed by response-local identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewRegionFact> Regions { get; init; }
            = new Dictionary<string, TransformReviewRegionFact>(StringComparer.Ordinal);

        /// <summary>
        /// Transform-wide diff totals.
        /// </summary>
        public TransformReviewDiffSummary DiffSummary { get; init; } = new();

        /// <summary>
        /// Total projected change count.
        /// </summary>
        public int ChangeCount { get; init; }

        /// <summary>
        /// Total mechanical edit count.
        /// </summary>
        public int EditCount { get; init; }

        /// <summary>
        /// Total changed-file count.
        /// </summary>
        public int FileCount { get; init; }

        /// <summary>
        /// Indicates whether region diffs have been attached.
        /// </summary>
        [JsonIgnore]
        internal bool DiffsHydrated { get; init; }
    }

    /// <summary>
    /// Transform-wide line totals represented by the review index.
    /// </summary>
    internal sealed record TransformReviewDiffSummary
    {
        /// <summary>
        /// Number of changed files.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Number of added lines.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines.
        /// </summary>
        public int DeletedLineCount { get; init; }
    }

    /// <summary>
    /// One recursively nested review group.
    /// </summary>
    internal sealed record TransformReviewGroup
    {
        /// <summary>
        /// Server-issued group key.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Semantic, built-in, or system group identity.
        /// </summary>
        public string GroupId { get; init; }

        /// <summary>
        /// Parent review group key, when nested.
        /// </summary>
        public string ParentKey { get; init; }

        /// <summary>
        /// Ordered child review group keys.
        /// </summary>
        public IReadOnlyList<string> ChildGroupKeys { get; init; } = [];

        /// <summary>
        /// Display label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Short explanation of the group.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Group provenance kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Ordered keys of changes directly assigned to the group.
        /// </summary>
        public IReadOnlyList<string> ChangeKeys { get; init; } = [];

        /// <summary>
        /// Total mechanical edit count.
        /// </summary>
        public int EditCount { get; init; }

        /// <summary>
        /// Total distinct changed-file count across this group subtree.
        /// </summary>
        public int FileCount { get; init; }

        /// <summary>
        /// Total concrete location count across this group subtree.
        /// </summary>
        public int LocationCount { get; init; }

        /// <summary>
        /// Total added-line count across this group subtree.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Total deleted-line count across this group subtree.
        /// </summary>
        public int DeletedLineCount { get; init; }

        /// <summary>
        /// Command that retrieves this group.
        /// </summary>
        public string NextAction { get; init; }
    }

    /// <summary>
    /// One projected mechanical change referencing shared review locations.
    /// </summary>
    internal sealed record TransformReviewChange
    {
        /// <summary>
        /// Server-issued change key.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Persisted edit-group identity.
        /// </summary>
        public string EditGroupId { get; init; }

        /// <summary>
        /// Shape used to group the edits.
        /// </summary>
        public string ShapeName { get; init; }

        /// <summary>
        /// Removed normalized shape text.
        /// </summary>
        public string Removed { get; init; }

        /// <summary>
        /// Added normalized shape text.
        /// </summary>
        public string Added { get; init; }

        /// <summary>
        /// Semantic change label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Classification rationale.
        /// </summary>
        public string Rationale { get; init; }

        /// <summary>
        /// Whether the change lacks a reliable semantic classification.
        /// </summary>
        public bool IsUnclassified { get; init; }

        /// <summary>
        /// Keys of locations belonging to the change.
        /// </summary>
        public IReadOnlyList<string> LocationKeys { get; init; } = [];

        /// <summary>
        /// Ordered keys of issue facts attached to selected locations.
        /// </summary>
        public IReadOnlyList<string> IssueKeys { get; init; } = [];

        /// <summary>
        /// Ordered keys of pattern facts attached to selected locations.
        /// </summary>
        public IReadOnlyList<string> PatternKeys { get; init; } = [];

        /// <summary>
        /// Ordered keys of edit-region facts attached to selected locations.
        /// </summary>
        public IReadOnlyList<string> RegionKeys { get; init; } = [];

        /// <summary>
        /// Command that retrieves this change.
        /// </summary>
        public string NextAction { get; init; }
    }

    /// <summary>
    /// One shared concrete review location.
    /// </summary>
    internal sealed record TransformReviewLocation
    {
        /// <summary>
        /// Server-issued location key.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Persisted edit-group identity containing the edit.
        /// </summary>
        public string EditGroupId { get; init; }

        /// <summary>
        /// Target containing the edit.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Content-derived edit identity.
        /// </summary>
        public string EditKey { get; init; }

        /// <summary>
        /// Source file containing the edit.
        /// </summary>
        public string File { get; init; }

        /// <summary>
        /// One-based canonical parent hunk index.
        /// </summary>
        public int HunkIndex { get; init; }

        /// <summary>
        /// Old-side region start.
        /// </summary>
        public int OldStart { get; init; }

        /// <summary>
        /// Old-side region length.
        /// </summary>
        public int OldCount { get; init; }

        /// <summary>
        /// New-side region start.
        /// </summary>
        public int NewStart { get; init; }

        /// <summary>
        /// New-side region length.
        /// </summary>
        public int NewCount { get; init; }

        /// <summary>
        /// One-based source display line.
        /// </summary>
        public int Line => NewStart;

        /// <summary>
        /// Command that retrieves this location.
        /// </summary>
        public string NextAction { get; init; }

        /// <summary>
        /// Unified diff for this region when requested.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Diff { get; init; }
    }

    /// <summary>
    /// Compact issue evidence attached to one projected location.
    /// </summary>
    internal sealed record TransformReviewIssueSummary
    {
        /// <summary>
        /// Key of the location carrying the evidence.
        /// </summary>
        public string LocationKey { get; init; }

        /// <summary>
        /// Target represented by an aggregate review detail entry.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Number of equivalent evidence entries represented by this summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Count { get; init; }

        /// <summary>
        /// Persisted issue identity.
        /// </summary>
        public string IssueId { get; init; }

        /// <summary>
        /// Issue diagnostic code.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Issue evidence status.
        /// </summary>
        public string Status { get; init; }
    }

    /// <summary>
    /// Compact pattern evidence attached to one projected location.
    /// </summary>
    internal sealed record TransformReviewPatternSummary
    {
        /// <summary>
        /// Key of the location carrying the evidence.
        /// </summary>
        public string LocationKey { get; init; }

        /// <summary>
        /// Target represented by an aggregate review detail entry.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Number of equivalent evidence entries represented by this summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Count { get; init; }

        /// <summary>
        /// Persisted pattern identity.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Pattern display title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Pattern description.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Pattern evidence role.
        /// </summary>
        public string Role { get; init; }

        /// <summary>
        /// Pattern evidence status.
        /// </summary>
        public string Status { get; init; }
    }

    /// <summary>
    /// Compact persisted edit-region facts attached to one projected location.
    /// </summary>
    internal sealed record TransformReviewRegionFact
    {
        /// <summary>
        /// Key of the location represented by the region.
        /// </summary>
        public string LocationKey { get; init; }

        /// <summary>
        /// One-based canonical parent hunk index.
        /// </summary>
        public int HunkIndex { get; init; }

        /// <summary>
        /// Number of added lines in the region.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines in the region.
        /// </summary>
        public int DeletedLineCount { get; init; }
    }

    /// <summary>
    /// Internal pattern metadata used while projecting compact summaries.
    /// </summary>
    /// <param name="PatternId">Stable pattern identity.</param>
    /// <param name="Title">Pattern display title.</param>
    /// <param name="Description">Pattern description.</param>
    internal sealed record TransformReviewPatternDescriptor(string PatternId, string Title, string Description);

    /// <summary>
    /// Internal edit-region facts used before normalized changes are materialized.
    /// </summary>
    /// <param name="EditGroupId">Edit group containing the region.</param>
    /// <param name="TargetId">Target containing the edit.</param>
    /// <param name="EditKey">Content-derived edit identity.</param>
    /// <param name="File">Source file containing the edit.</param>
    /// <param name="HunkIndex">One-based canonical parent hunk index.</param>
    /// <param name="AddedLineCount">Number of added lines.</param>
    /// <param name="DeletedLineCount">Number of deleted lines.</param>
    internal sealed record TransformReviewSourceRegion(
        string EditGroupId,
        string TargetId,
        string EditKey,
        string File,
        int HunkIndex,
        int AddedLineCount,
        int DeletedLineCount);

    /// <summary>
    /// URL- and command-line-safe self-describing review key codec.
    /// </summary>
    internal static class TransformReviewKeys
    {
        /// <summary>
        /// Versioned prefix for canonical review keys.
        /// </summary>
        private const string KeyPrefix = "rv1.";

        /// <summary>
        /// Key kind used for review groups.
        /// </summary>
        internal const string GroupKind = "group";
        /// <summary>
        /// Key kind used for review changes.
        /// </summary>
        internal const string ChangeKind = "change";
        /// <summary>
        /// Key kind used for review locations.
        /// </summary>
        internal const string LocationKind = "location";
        /// <summary>
        /// Key kind used for one change projected onto one affected file.
        /// </summary>
        internal const string ChangeFileKind = "change-file";
        /// <summary>
        /// Key kind used for validation findings.
        /// </summary>
        internal const string ValidationKind = "validation";
        /// <summary>
        /// Key kind used for deterministic validation result groups.
        /// </summary>
        internal const string ValidationGroupKind = "validation-group";
        /// <summary>
        /// Key kind used for target-specific validation findings.
        /// </summary>
        internal const string ValidationTargetKind = "validation-target";
        /// <summary>
        /// Key kind used for cursor positions in any paged review child collection.
        /// </summary>
        internal const string ChildCursorKind = "review-child-cursor";

        /// <summary>
        /// Encodes one review group identity.
        /// </summary>
        internal static string EncodeGroup(string groupId) =>
            Encode(GroupKind, groupId);

        /// <summary>
        /// Encodes a review group and edit group as a change key.
        /// </summary>
        internal static string EncodeChange(string groupId, string editGroupId) =>
            Encode(ChangeKind, groupId, editGroupId);

        /// <summary>
        /// Encodes the immutable persisted identity of one edit as a location key.
        /// </summary>
        internal static string EncodeLocation(
            string targetId,
            string editKey) =>
            Encode(
                LocationKind,
                targetId,
                editKey);

        /// <summary>
        /// Encodes one change, target, and path as a canonical review file scope.
        /// </summary>
        internal static string EncodeChangeFile(
            string changeKey,
            string targetId,
            string file) =>
            Encode(
                ChangeFileKind,
                changeKey,
                targetId,
                file);

        /// <summary>
        /// Encodes one validation finding.
        /// </summary>
        internal static string EncodeValidation(string validationId) =>
            Encode(ValidationKind, validationId);

        /// <summary>
        /// Encodes one deterministic validation result group.
        /// </summary>
        internal static string EncodeValidationGroup(
            string validationId,
            string bucketId) =>
            Encode(ValidationGroupKind, validationId, bucketId);

        /// <summary>
        /// Encodes one target-specific validation finding.
        /// </summary>
        internal static string EncodeValidationTarget(
            string validationId,
            string targetId) =>
            Encode(ValidationTargetKind, validationId, targetId);

        /// <summary>
        /// Encodes the next ordered position within one revision-bound review child collection.
        /// </summary>
        internal static string EncodeChildCursor(
            string parentKind,
            string parentKey,
            string revisionKind,
            string revision,
            string targetId,
            int primaryOrdinal,
            int secondaryOrdinal) =>
            Encode(
                ChildCursorKind,
                parentKind,
                parentKey,
                revisionKind,
                revision,
                targetId,
                primaryOrdinal.ToString(CultureInfo.InvariantCulture),
                secondaryOrdinal.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// Decodes a server-issued review key.
        /// </summary>
        internal static TransformReviewDecodedKey Decode(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(key));
            if (!key.StartsWith(KeyPrefix, StringComparison.Ordinal)) {
                throw new FormatException("Review key has an unsupported format.");
            }
            try {
                var payload = key[KeyPrefix.Length..].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                var parts = JsonSerializer.Deserialize<string[]>(Convert.FromBase64String(payload));
                if (parts is null
                    || parts.Length < 2
                    || !string.Equals(parts[0], "1", StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(parts[1])
                    || !string.Equals(key, Encode(parts[1], [.. parts.Skip(2)]), StringComparison.Ordinal)) {
                    throw new FormatException("Review key payload is invalid.");
                }
                return new TransformReviewDecodedKey(parts[1], [.. parts.Skip(2)]);
            }
            catch (Exception exception) when (exception is FormatException or JsonException) {
                throw new FormatException("Review key payload is invalid.", exception);
            }
        }

        /// <summary>
        /// Decodes a server-issued review key and validates its kind.
        /// </summary>
        internal static TransformReviewDecodedKey Decode(string key, string expectedKind)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedKind, nameof(expectedKind));
            var decoded = Decode(key);
            if (!string.Equals(decoded.Kind, expectedKind, StringComparison.Ordinal)) {
                throw new FormatException("Review key payload is invalid.");
            }
            return decoded;
        }

        /// <summary>
        /// Encodes a key kind and ordered identity components.
        /// </summary>
        private static string Encode(string kind, params string[] components)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new[] { "1", kind }.Concat(components.Select(component => component ?? string.Empty)).ToArray());
            return KeyPrefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }

    /// <summary>
    /// Decoded server-issued review key.
    /// </summary>
    /// <param name="Kind">Decoded key kind.</param>
    /// <param name="Components">Decoded identity components.</param>
    internal sealed record TransformReviewDecodedKey(string Kind, IReadOnlyList<string> Components);

    /// <summary>
    /// Canonical review projection shared by the index and targeted change reads.
    /// </summary>
    internal static class TransformReviewProjector
    {
        /// <summary>
        /// Reserved group for changes without a semantic or built-in group.
        /// </summary>
        internal const string UnclassifiedChangesGroupId = "system:unclassified-changes";

        /// <summary>
        /// Projects the canonical recursive review group tree from persisted inputs.
        /// </summary>
        internal static TransformReviewIndex Project(
            string transformName,
            IReadOnlyList<EditGroup> editGroups,
            TransformSemanticClassificationSnapshot classification,
            TransformQueueItemState classificationQueueItem,
            IReadOnlyList<TransformEvidenceEdge> evidenceEdges,
            IReadOnlyList<TransformReviewPatternDescriptor> patternDescriptors,
            IReadOnlyList<TransformReviewSourceRegion> regions)
        {
            var context = CreateContext(
                transformName,
                classification,
                evidenceEdges,
                patternDescriptors,
                regions);
            var sources = editGroups
                .Where(group => group is not null && !string.IsNullOrEmpty(group.Id))
                .OrderBy(group => group.Id, StringComparer.Ordinal)
                .Select(group => CreateSource(context, group))
                .ToList();
            var sourceGroups = BuildSourceGroups(sources);
            var groups = new Dictionary<string, TransformReviewGroup>(StringComparer.Ordinal);
            var changes = new Dictionary<string, TransformReviewChange>(StringComparer.Ordinal);
            var locations = new Dictionary<string, TransformReviewLocation>(StringComparer.Ordinal);
            var facts = new FactRegistry();
            var status = ResolveStatus(
                editGroups.Count,
                sources.Any(source => source.IsUnclassified),
                classificationQueueItem);
            var reason = !string.IsNullOrEmpty(classificationQueueItem?.FailureReason)
                ? classificationQueueItem.FailureReason
                : !string.IsNullOrEmpty(classification?.State?.Reason)
                    ? classification.State.Reason
                    : null;
            var editCount = editGroups.Sum(group => group?.Edits?.Count ?? 0);
            var fileCount = editGroups
                .SelectMany(group => group?.Edits ?? [])
                .Where(edit => edit is not null && !string.IsNullOrEmpty(edit.FilePath))
                .Select(edit => edit.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var rootGroupKeys = MaterializeGroups(
                context,
                sourceGroups,
                groups,
                changes,
                locations,
                facts);
            return new TransformReviewIndex {
                Status = status,
                Reason = reason,
                RootGroupKeys = rootGroupKeys,
                Groups = groups,
                Changes = changes,
                Locations = locations,
                Issues = facts.Issues,
                Patterns = facts.Patterns,
                Regions = facts.Regions,
                ChangeCount = editGroups.Count,
                EditCount = editCount,
                FileCount = fileCount
            };
        }

        /// <summary>
        /// Projects one persisted edit as a normalized review location.
        /// </summary>
        internal static TransformReviewLocation ProjectLocation(
            string transformName,
            string editGroupId,
            EditOccurrence edit)
        {
            ArgumentNullException.ThrowIfNull(edit, nameof(edit));
            ArgumentException.ThrowIfNullOrWhiteSpace(editGroupId, nameof(editGroupId));
            var key = TransformReviewKeys.EncodeLocation(
                edit.ScopeId,
                edit.EditKey);
            return new TransformReviewLocation {
                Key = key,
                EditGroupId = editGroupId,
                TargetId = edit.ScopeId,
                EditKey = edit.EditKey,
                File = edit.FilePath,
                HunkIndex = edit.HunkIndex,
                OldStart = edit.OldStart,
                OldCount = edit.OldCount,
                NewStart = edit.NewStart,
                NewCount = edit.NewCount,
                NextAction = BuildLocationNextAction(transformName, key)
            };
        }

        /// <summary>
        /// Builds immutable lookup indexes for one projection.
        /// </summary>
        private static ProjectionContext CreateContext(
            string transformName,
            TransformSemanticClassificationSnapshot classification,
            IReadOnlyList<TransformEvidenceEdge> evidenceEdges,
            IReadOnlyList<TransformReviewPatternDescriptor> patternDescriptors,
            IReadOnlyList<TransformReviewSourceRegion> regions)
        {
            var semanticGroups = new Dictionary<string, SemanticGroup>(StringComparer.Ordinal);
            foreach (var semanticGroup in classification?.Groups ?? []) {
                if (semanticGroup is not null && !string.IsNullOrEmpty(semanticGroup.Id)) {
                    semanticGroups[semanticGroup.Id] = semanticGroup;
                }
            }
            var classifications = new Dictionary<string, SemanticClassification>(StringComparer.Ordinal);
            foreach (var semanticClassification in classification?.Classifications ?? []) {
                if (semanticClassification is not null && !string.IsNullOrEmpty(semanticClassification.EditGroupId)) {
                    classifications[semanticClassification.EditGroupId] = semanticClassification;
                }
            }
            var descriptors = new Dictionary<string, TransformReviewPatternDescriptor>(StringComparer.OrdinalIgnoreCase);
            foreach (var descriptor in patternDescriptors ?? []) {
                if (descriptor is not null && !string.IsNullOrEmpty(descriptor.PatternId)) {
                    descriptors[descriptor.PatternId] = descriptor;
                }
            }
            return new ProjectionContext(
                transformName,
                semanticGroups,
                classifications,
                evidenceEdges ?? [],
                descriptors,
                regions ?? []);
        }

        /// <summary>
        /// Builds derived evidence and group metadata for one edit group.
        /// </summary>
        private static ChangeSource CreateSource(ProjectionContext context, EditGroup group)
        {
            context.Classifications.TryGetValue(group.Id, out var classification);
            var issues = BuildIssues(group.Id, context.EvidenceEdges);
            var patterns = BuildPatterns(group.Id, context.EvidenceEdges, context.PatternDescriptors);
            var builtIn = BuiltInPatternForChange(group.Edits, patterns);
            var assignedGroupId = classification?.SemanticGroupId;
            SemanticGroup semanticGroup = null;
            var semanticGroupId = !string.IsNullOrEmpty(assignedGroupId)
                && context.SemanticGroups.TryGetValue(assignedGroupId, out semanticGroup)
                ? assignedGroupId
                : null;
            var reviewGroupId = builtIn is not null
                ? $"builtin:{builtIn.PatternId}"
                : semanticGroupId ?? UnclassifiedChangesGroupId;
            var isUnclassified = builtIn is null && semanticGroup is null;
            return new ChangeSource(
                group,
                classification,
                issues,
                patterns,
                builtIn,
                reviewGroupId,
                semanticGroup,
                isUnclassified);
        }

        /// <summary>
        /// Groups changes by their canonical semantic, built-in, or system group.
        /// </summary>
        private static IReadOnlyList<SourceGroup> BuildSourceGroups(
            IReadOnlyList<ChangeSource> sources)
        {
            var grouped = new Dictionary<string, SourceGroup>(StringComparer.Ordinal);
            foreach (var source in sources) {
                if (!grouped.TryGetValue(source.ReviewGroupId, out var group)) {
                    group = new SourceGroup {
                        GroupId = source.ReviewGroupId,
                        Label = !string.IsNullOrEmpty(source.BuiltInPattern?.Title)
                            ? source.BuiltInPattern.Title
                            : (source.IsUnclassified
                                ? "Unclassified changes"
                                : source.SemanticGroup?.Label ?? "Unclassified changes"),
                        Description = !string.IsNullOrEmpty(source.BuiltInPattern?.Description)
                            ? source.BuiltInPattern.Description
                            : source.IsUnclassified
                                ? "Changes that could not get classified."
                                : source.SemanticGroup?.Description
                                    ?? "Changes that could not get classified.",
                        Kind = source.BuiltInPattern is not null
                            ? "builtin"
                            : source.IsUnclassified ? "system" : "semantic"
                    };
                    grouped[source.ReviewGroupId] = group;
                }
                group.Changes.Add(new ProjectedSource(source, source.Group.Edits));
                group.EditCount += source.Group.Edits.Count;
            }
            foreach (var group in grouped.Values) {
                group.Changes.Sort(CompareProjectedSources);
            }
            return [.. grouped.Values
                .OrderBy(SourceGroupSortRank)
                .ThenByDescending(group => group.EditCount)
                .ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.GroupId, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Materializes the recursive review group hierarchy and its referenced records.
        /// </summary>
        private static IReadOnlyList<string> MaterializeGroups(
            ProjectionContext context,
            IReadOnlyList<SourceGroup> sourceGroups,
            IDictionary<string, TransformReviewGroup> groups,
            IDictionary<string, TransformReviewChange> changes,
            IDictionary<string, TransformReviewLocation> locations,
            FactRegistry facts)
        {
            var sourceById = sourceGroups.ToDictionary(
                group => group.GroupId,
                StringComparer.Ordinal);
            IReadOnlyList<string> OrderGroupKeys(IEnumerable<string> keys) =>
                [.. keys
                    .OrderBy(key => GroupSortRank(
                        groups[key].GroupId,
                        groups[key].Kind))
                    .ThenByDescending(key =>
                        (long)groups[key].AddedLineCount + groups[key].DeletedLineCount)
                    .ThenBy(key => groups[key].Label, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(key => groups[key].GroupId, StringComparer.Ordinal)];
            var activeSemanticIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in sourceGroups.Where(group =>
                context.SemanticGroups.ContainsKey(group.GroupId))) {
                var currentId = source.GroupId;
                while (!string.IsNullOrWhiteSpace(currentId)
                    && context.SemanticGroups.TryGetValue(currentId, out var current)) {
                    if (!activeSemanticIds.Add(currentId)) break;
                    currentId = current.ParentId;
                }
            }
            var semanticChildren = activeSemanticIds
                .Select(id => context.SemanticGroups[id])
                .Where(group => !string.IsNullOrWhiteSpace(group.ParentId)
                    && activeSemanticIds.Contains(group.ParentId))
                .GroupBy(group => group.ParentId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<string>)[.. group
                        .OrderBy(child => child.Label, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(child => child.Id, StringComparer.Ordinal)
                        .Select(child => child.Id)],
                    StringComparer.Ordinal);
            GroupAggregate MaterializeSemanticGroup(
                string groupId,
                string parentKey)
            {
                var semantic = context.SemanticGroups[groupId];
                sourceById.TryGetValue(groupId, out var source);
                var key = TransformReviewKeys.EncodeGroup(groupId);
                var changeKeys = MaterializeChanges(
                    context,
                    groupId,
                    source,
                    changes,
                    locations,
                    facts);
                var childIds = semanticChildren.GetValueOrDefault(groupId) ?? [];
                var childKeys = childIds
                    .Select(TransformReviewKeys.EncodeGroup)
                    .ToList();
                var aggregate = GroupAggregate.Create(source);
                foreach (var childId in childIds) {
                    var child = MaterializeSemanticGroup(childId, key);
                    aggregate.Add(child);
                }
                groups.Add(key, new TransformReviewGroup {
                    Key = key,
                    GroupId = groupId,
                    ParentKey = parentKey,
                    ChildGroupKeys = OrderGroupKeys(childKeys),
                    Label = semantic.Label,
                    Description = semantic.Description,
                    Kind = "semantic",
                    ChangeKeys = changeKeys,
                    EditCount = aggregate.LocationCount,
                    FileCount = aggregate.FileCount,
                    LocationCount = aggregate.LocationCount,
                    AddedLineCount = aggregate.AddedLineCount,
                    DeletedLineCount = aggregate.DeletedLineCount,
                    NextAction = BuildGroupNextAction(context.TransformName, key)
                });
                return aggregate;
            }
            var roots = new List<string>();
            foreach (var semanticRoot in activeSemanticIds
                .Select(id => context.SemanticGroups[id])
                .Where(group => string.IsNullOrWhiteSpace(group.ParentId)
                    || !activeSemanticIds.Contains(group.ParentId))
                .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Id, StringComparer.Ordinal)) {
                roots.Add(TransformReviewKeys.EncodeGroup(semanticRoot.Id));
                MaterializeSemanticGroup(semanticRoot.Id, null);
            }
            foreach (var source in sourceGroups
                .Where(group => !activeSemanticIds.Contains(group.GroupId))
                .OrderBy(SourceGroupSortRank)
                .ThenByDescending(group => group.EditCount)
                .ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.GroupId, StringComparer.Ordinal)) {
                var key = TransformReviewKeys.EncodeGroup(source.GroupId);
                var changeKeys = MaterializeChanges(
                    context,
                    source.GroupId,
                    source,
                    changes,
                    locations,
                    facts);
                var aggregate = GroupAggregate.Create(source);
                groups.Add(key, new TransformReviewGroup {
                    Key = key,
                    GroupId = source.GroupId,
                    ChildGroupKeys = [],
                    Label = source.Label,
                    Description = source.Description,
                    Kind = source.Kind,
                    ChangeKeys = changeKeys,
                    EditCount = aggregate.LocationCount,
                    FileCount = aggregate.FileCount,
                    LocationCount = aggregate.LocationCount,
                    AddedLineCount = aggregate.AddedLineCount,
                    DeletedLineCount = aggregate.DeletedLineCount,
                    NextAction = BuildGroupNextAction(context.TransformName, key)
                });
                roots.Add(key);
            }
            return OrderGroupKeys(roots);
        }

        /// <summary>
        /// Materializes changes directly assigned to one review group.
        /// </summary>
        private static IReadOnlyList<string> MaterializeChanges(
            ProjectionContext context,
            string groupId,
            SourceGroup source,
            IDictionary<string, TransformReviewChange> changes,
            IDictionary<string, TransformReviewLocation> locations,
            FactRegistry facts)
        {
            if (source is null) return [];
            var changeKeys = new List<string>();
            foreach (var projected in source.Changes) {
                var change = MaterializeChange(
                    context,
                    groupId,
                    projected.Source,
                    projected.Edits,
                    locations,
                    facts);
                changes.Add(change.Key, change);
                changeKeys.Add(change.Key);
            }
            return changeKeys;
        }

        /// <summary>
        /// Materializes one canonical change and its selected locations.
        /// </summary>
        private static TransformReviewChange MaterializeChange(
            ProjectionContext context,
            string groupId,
            ChangeSource source,
            IReadOnlyList<EditOccurrence> selectedEdits,
            IDictionary<string, TransformReviewLocation> locations,
            FactRegistry facts)
        {
            var selectedKeys = selectedEdits
                .Select(LocationKey)
                .ToHashSet(StringComparer.Ordinal);
            var locationKeys = new List<string>();
            var addedLocationKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edit in selectedEdits) {
                var location = ProjectLocation(context.TransformName, source.Group.Id, edit);
                if (!locations.ContainsKey(location.Key)) locations.Add(location.Key, location);
                if (addedLocationKeys.Add(location.Key)) locationKeys.Add(location.Key);
            }
            var key = TransformReviewKeys.EncodeChange(groupId, source.Group.Id);
            return new TransformReviewChange {
                Key = key,
                EditGroupId = source.Group.Id,
                ShapeName = source.Group.ShapeName,
                Removed = string.IsNullOrEmpty(source.Group.BeforeShape) ? null : source.Group.BeforeShape,
                Added = string.IsNullOrEmpty(source.Group.AfterShape) ? null : source.Group.AfterShape,
                Label = source.Classification?.ChangeLabel
                    ?? source.BuiltInPattern?.Title
                    ?? "Change could not be classified",
                Rationale = string.IsNullOrEmpty(source.Classification?.Rationale) ? null : source.Classification.Rationale,
                IsUnclassified = source.IsUnclassified,
                LocationKeys = locationKeys,
                IssueKeys = [.. source.Issues
                    .Where(issue => selectedKeys.Contains(issue.LocationKey))
                    .Select(facts.AddIssue)],
                PatternKeys = [.. source.Patterns
                    .Where(pattern => selectedKeys.Contains(pattern.LocationKey))
                    .Select(facts.AddPattern)],
                RegionKeys = [.. context.Regions
                    .Where(region => string.Equals(region.EditGroupId, source.Group.Id, StringComparison.Ordinal)
                        && selectedKeys.Contains(TransformReviewKeys.EncodeLocation(
                            region.TargetId,
                            region.EditKey)))
                    .Select(region => new TransformReviewRegionFact {
                        LocationKey = TransformReviewKeys.EncodeLocation(
                            region.TargetId,
                            region.EditKey),
                        HunkIndex = region.HunkIndex,
                        AddedLineCount = region.AddedLineCount,
                        DeletedLineCount = region.DeletedLineCount
                    })
                    .Distinct()
                    .Select(facts.AddRegion)],
                NextAction = BuildChangeNextAction(context.TransformName, key)
            };
        }

        /// <summary>
        /// Builds deduplicated issue summaries for one edit group.
        /// </summary>
        private static IReadOnlyList<IssueEvidenceSummary> BuildIssues(
            string editGroupId,
            IReadOnlyList<TransformEvidenceEdge> edges)
        {
            var seen = new HashSet<IssueEvidenceSummary>();
            var result = new List<IssueEvidenceSummary>();
            foreach (var edge in edges) {
                if (!string.Equals(edge?.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(edge.EditGroupId, editGroupId, StringComparison.Ordinal)
                    || string.IsNullOrEmpty(edge.EvidenceId)) {
                    continue;
                }
                var summary = new IssueEvidenceSummary(
                    TransformReviewKeys.EncodeLocation(
                        edge.TargetId,
                        edge.EditKey),
                    edge.EvidenceId,
                    edge.Code,
                    edge.Status);
                if (seen.Add(summary)) result.Add(summary);
            }
            return [.. result
                .OrderBy(issue => issue.LocationKey, StringComparer.Ordinal)
                .ThenBy(issue => issue.Code, StringComparer.OrdinalIgnoreCase)
                .ThenBy(issue => issue.IssueId, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Builds deduplicated pattern summaries for one edit group.
        /// </summary>
        private static IReadOnlyList<PatternEvidenceSummary> BuildPatterns(
            string editGroupId,
            IReadOnlyList<TransformEvidenceEdge> edges,
            IReadOnlyDictionary<string, TransformReviewPatternDescriptor> descriptors)
        {
            var seen = new HashSet<PatternEvidenceSummary>();
            var result = new List<PatternEvidenceSummary>();
            foreach (var edge in edges) {
                if (!string.Equals(edge?.EvidenceKind, TransformEvidenceKinds.Pattern, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(edge.EditGroupId, editGroupId, StringComparison.Ordinal)
                    || string.IsNullOrEmpty(edge.EvidenceId)) {
                    continue;
                }
                descriptors.TryGetValue(edge.EvidenceId, out var descriptor);
                var summary = new PatternEvidenceSummary(
                    TransformReviewKeys.EncodeLocation(
                        edge.TargetId,
                        edge.EditKey),
                    edge.EvidenceId,
                    descriptor?.Title,
                    descriptor?.Description,
                    edge.EvidenceRole,
                    TransformEvidenceKinds.IsBuiltInPatternEdge(edge)
                        ? BuiltInChangeEvidence.ResolvedStatus
                        : edge.Status);
                if (seen.Add(summary)) result.Add(summary);
            }
            return [.. result
                .OrderBy(pattern => pattern.LocationKey, StringComparer.Ordinal)
                .ThenBy(pattern => pattern.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(pattern => pattern.Role, StringComparer.OrdinalIgnoreCase)
                .ThenBy(pattern => pattern.Status, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Finds a built-in pattern that covers every edit in a change.
        /// </summary>
        private static PatternEvidenceSummary BuiltInPatternForChange(
            IReadOnlyList<EditOccurrence> edits,
            IReadOnlyList<PatternEvidenceSummary> patterns)
        {
            if (edits.Count == 0 || patterns.Count == 0) return null;
            var builtInPatterns = patterns.Where(PatternIsBuiltIn).ToList();
            if (builtInPatterns.Count == 0) return null;
            var builtInLocations = builtInPatterns.Select(pattern => pattern.LocationKey).ToHashSet(StringComparer.Ordinal);
            return edits.All(edit => builtInLocations.Contains(LocationKey(edit)))
                ? builtInPatterns[0]
                : null;
        }

        /// <summary>
        /// Returns whether evidence represents a built-in pattern.
        /// </summary>
        private static bool PatternIsBuiltIn(PatternEvidenceSummary pattern) =>
            string.Equals(pattern.Role?.Trim(), "builtin", StringComparison.OrdinalIgnoreCase)
                || (pattern.PatternId?.StartsWith("compose:", StringComparison.OrdinalIgnoreCase) is true);

        /// <summary>
        /// Compares projected changes in canonical display order.
        /// </summary>
        private static int CompareProjectedSources(ProjectedSource left, ProjectedSource right)
        {
            var editCount = right.Edits.Count.CompareTo(left.Edits.Count);
            if (editCount != 0) return editCount;
            var label = string.Compare(
                left.Source.Classification?.ChangeLabel ?? "Change could not be classified",
                right.Source.Classification?.ChangeLabel ?? "Change could not be classified",
                StringComparison.OrdinalIgnoreCase);
            return label != 0
                ? label
                : string.Compare(left.Source.Group.Id, right.Source.Group.Id, StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns the display rank for a canonical source group.
        /// </summary>
        private static int SourceGroupSortRank(SourceGroup group) =>
            GroupSortRank(group.GroupId, group.Kind);

        /// <summary>
        /// Keeps fallback and built-in groups behind semantic groups regardless of size.
        /// </summary>
        private static int GroupSortRank(string groupId, string kind) =>
            groupId is UnclassifiedChangesGroupId
                ? 1
                : kind == "builtin" || groupId.StartsWith("builtin:", StringComparison.Ordinal)
                    ? 2
                    : 0;

        /// <summary>
        /// Resolves review group readiness from classification state.
        /// </summary>
        private static string ResolveStatus(
            int editGroupCount,
            bool hasUnclassifiedChanges,
            TransformQueueItemState queueItem)
        {
            if (editGroupCount == 0) return "empty";
            var queueStatus = queueItem?.Status?.Trim().ToLowerInvariant() ?? string.Empty;
            var incomplete = queueStatus is "failed" or "canceled" or "blocked";
            var pending = queueStatus is "pending" or "claimed"
                || (!incomplete && (queueItem?.RequestedGeneration ?? 0) > (queueItem?.CompletedGeneration ?? 0));
            if (pending) return "pending";
            return incomplete || hasUnclassifiedChanges
                ? "partial"
                : "ready";
        }

        /// <summary>
        /// Builds the canonical key for an edit location.
        /// </summary>
        private static string LocationKey(EditOccurrence edit) =>
            TransformReviewKeys.EncodeLocation(edit.ScopeId, edit.EditKey);

        /// <summary>
        /// Builds the follow-up command for a group.
        /// </summary>
        private static string BuildGroupNextAction(string transformName, string key) =>
            $"compose transform review {ProcessUtils.QuoteCommandArgument(transformName)} " +
            $"--scope {ProcessUtils.QuoteCommandArgument(key)} --json";

        /// <summary>
        /// Builds the follow-up command for a change.
        /// </summary>
        private static string BuildChangeNextAction(string transformName, string key) =>
            $"compose transform review {ProcessUtils.QuoteCommandArgument(transformName)} " +
            $"--scope {ProcessUtils.QuoteCommandArgument(key)} --json";

        /// <summary>
        /// Builds the follow-up command for a location.
        /// </summary>
        private static string BuildLocationNextAction(string transformName, string key) =>
            $"compose transform review {ProcessUtils.QuoteCommandArgument(transformName)} " +
            $"--scope {ProcessUtils.QuoteCommandArgument(key)} --json";

        /// <summary>
        /// Canonical response-local review fact registry.
        /// </summary>
        private sealed class FactRegistry
        {
            private readonly Dictionary<TransformReviewIssueSummary, string> issueKeys = [];
            private readonly Dictionary<TransformReviewPatternSummary, string> patternKeys = [];
            private readonly Dictionary<TransformReviewRegionFact, string> regionKeys = [];
            internal Dictionary<string, TransformReviewIssueSummary> Issues { get; } = new(StringComparer.Ordinal);
            internal Dictionary<string, TransformReviewPatternSummary> Patterns { get; } = new(StringComparer.Ordinal);
            internal Dictionary<string, TransformReviewRegionFact> Regions { get; } = new(StringComparer.Ordinal);

            /// <summary>
            /// Adds or resolves one shared review issue fact.
            /// </summary>
            internal string AddIssue(IssueEvidenceSummary source)
            {
                var fact = new TransformReviewIssueSummary {
                    LocationKey = source.LocationKey,
                    IssueId = source.IssueId,
                    Code = source.Code,
                    Status = source.Status
                };
                return Add(fact, "i", issueKeys, Issues);
            }

            /// <summary>
            /// Adds or resolves one shared review pattern fact.
            /// </summary>
            internal string AddPattern(PatternEvidenceSummary source)
            {
                var fact = new TransformReviewPatternSummary {
                    LocationKey = source.LocationKey,
                    PatternId = source.PatternId,
                    Title = source.Title,
                    Description = source.Description,
                    Role = source.Role,
                    Status = source.Status
                };
                return Add(fact, "p", patternKeys, Patterns);
            }

            /// <summary>
            /// Adds or resolves one shared review edit-region fact.
            /// </summary>
            internal string AddRegion(TransformReviewRegionFact fact) =>
                Add(fact, "r", regionKeys, Regions);

            /// <summary>
            /// Adds or resolves one compact collision-safe review fact key.
            /// </summary>
            private static string Add<TFact>(
                TFact fact,
                string prefix,
                IDictionary<TFact, string> keys,
                IDictionary<string, TFact> facts)
            {
                if (keys.TryGetValue(fact, out var existing)) return existing;
                var key = prefix + facts.Count.ToString(CultureInfo.InvariantCulture);
                keys.Add(fact, key);
                facts.Add(key, fact);
                return key;
            }
        }

        /// <summary>
        /// Immutable inputs and lookup indexes shared by one projection.
        /// </summary>
        /// <param name="TransformName">Transform name used in next actions.</param>
        /// <param name="SemanticGroups">Semantic groups keyed by identity.</param>
        /// <param name="Classifications">Classifications keyed by edit group.</param>
        /// <param name="EvidenceEdges">Persisted evidence correlations.</param>
        /// <param name="PatternDescriptors">Pattern metadata keyed by identity.</param>
        /// <param name="Regions">Persisted region facts.</param>
        private sealed record ProjectionContext(
            string TransformName,
            IReadOnlyDictionary<string, SemanticGroup> SemanticGroups,
            IReadOnlyDictionary<string, SemanticClassification> Classifications,
            IReadOnlyList<TransformEvidenceEdge> EvidenceEdges,
            IReadOnlyDictionary<string, TransformReviewPatternDescriptor> PatternDescriptors,
            IReadOnlyList<TransformReviewSourceRegion> Regions);

        /// <summary>
        /// Persisted and derived inputs for one projected change.
        /// </summary>
        /// <param name="Group">Source edit group.</param>
        /// <param name="Classification">Semantic classification, when available.</param>
        /// <param name="Issues">Correlated issue evidence.</param>
        /// <param name="Patterns">Correlated pattern evidence.</param>
        /// <param name="BuiltInPattern">Built-in pattern covering the change.</param>
        /// <param name="ReviewGroupId">Identity selected for review grouping.</param>
        /// <param name="SemanticGroup">Selected semantic group, when available.</param>
        /// <param name="IsUnclassified">Whether no reliable semantic group is available.</param>
        private sealed record ChangeSource(
            EditGroup Group,
            SemanticClassification Classification,
            IReadOnlyList<IssueEvidenceSummary> Issues,
            IReadOnlyList<PatternEvidenceSummary> Patterns,
            PatternEvidenceSummary BuiltInPattern,
            string ReviewGroupId,
            SemanticGroup SemanticGroup,
            bool IsUnclassified);

        /// <summary>
        /// One change source and the edits selected for a grouping.
        /// </summary>
        /// <param name="Source">Source change metadata.</param>
        /// <param name="Edits">Selected edits.</param>
        private sealed record ProjectedSource(ChangeSource Source, IReadOnlyList<EditOccurrence> Edits);

        /// <summary>
        /// Mutable group assembled before canonical records are materialized.
        /// </summary>
        private sealed record SourceGroup
        {
            /// <summary>
            /// Semantic, built-in, or system group identity.
            /// </summary>
            internal string GroupId { get; init; }

            /// <summary>
            /// Group display label.
            /// </summary>
            internal string Label { get; init; }

            /// <summary>
            /// Group description.
            /// </summary>
            internal string Description { get; init; }

            /// <summary>
            /// Group provenance kind.
            /// </summary>
            internal string Kind { get; init; }

            /// <summary>
            /// Whether the group represents a classified semantic group.
            /// </summary>
            internal bool IsSemantic => Kind is "semantic";

            /// <summary>
            /// Projected changes in the group.
            /// </summary>
            internal List<ProjectedSource> Changes { get; init; } = [];

            /// <summary>
            /// Total selected edit count.
            /// </summary>
            internal int EditCount { get; set; }
        }

        /// <summary>
        /// Unique concrete locations accumulated for one recursive review group.
        /// </summary>
        private sealed class GroupAggregate
        {
            private readonly Dictionary<string, GroupAggregateLocation> locations =
                new(StringComparer.Ordinal);

            /// <summary>
            /// Creates aggregate facts for one direct source group.
            /// </summary>
            internal static GroupAggregate Create(SourceGroup source)
            {
                var aggregate = new GroupAggregate();
                foreach (var edit in source?.Changes.SelectMany(change => change.Edits) ?? []) {
                    aggregate.Add(edit);
                }
                return aggregate;
            }

            /// <summary>
            /// Total unique concrete location count.
            /// </summary>
            internal int LocationCount => locations.Count;

            /// <summary>
            /// Total unique target/file count.
            /// </summary>
            internal int FileCount => locations.Values
                .Select(location => location.FileKey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            /// <summary>
            /// Total added lines.
            /// </summary>
            internal int AddedLineCount => locations.Values.Sum(location => location.AddedLineCount);

            /// <summary>
            /// Total deleted lines.
            /// </summary>
            internal int DeletedLineCount => locations.Values.Sum(location => location.DeletedLineCount);

            /// <summary>
            /// Adds one direct edit occurrence once.
            /// </summary>
            private void Add(EditOccurrence edit)
            {
                if (edit is null) return;
                locations.TryAdd(
                    LocationKey(edit),
                    new GroupAggregateLocation(
                        $"{edit.ScopeId}\u001f{edit.FilePath}",
                        Math.Max(0, edit.NewCount),
                        Math.Max(0, edit.OldCount)));
            }

            /// <summary>
            /// Merges one child group without double-counting shared locations.
            /// </summary>
            internal void Add(GroupAggregate child)
            {
                if (child is null) return;
                foreach (var location in child.locations) {
                    locations.TryAdd(location.Key, location.Value);
                }
            }
        }

        /// <summary>
        /// Aggregate facts retained for one unique group location.
        /// </summary>
        private sealed record GroupAggregateLocation(
            string FileKey,
            int AddedLineCount,
            int DeletedLineCount);

        /// <summary>
        /// Common location identity for projected evidence.
        /// </summary>
        /// <param name="LocationKey">Server-issued location key.</param>
        private abstract record EvidenceSummary(string LocationKey);

        /// <summary>
        /// Internal issue evidence attached to one location.
        /// </summary>
        /// <param name="LocationKey">Server-issued location key.</param>
        /// <param name="IssueId">Persisted issue identity.</param>
        /// <param name="Code">Issue diagnostic code.</param>
        /// <param name="Status">Issue evidence status.</param>
        private sealed record IssueEvidenceSummary(
            string LocationKey,
            string IssueId,
            string Code,
            string Status) : EvidenceSummary(LocationKey);

        /// <summary>
        /// Internal pattern evidence attached to one location.
        /// </summary>
        /// <param name="LocationKey">Server-issued location key.</param>
        /// <param name="PatternId">Persisted pattern identity.</param>
        /// <param name="Title">Pattern display title.</param>
        /// <param name="Description">Pattern description.</param>
        /// <param name="Role">Pattern evidence role.</param>
        /// <param name="Status">Pattern evidence status.</param>
        private sealed record PatternEvidenceSummary(
            string LocationKey,
            string PatternId,
            string Title,
            string Description,
            string Role,
            string Status) : EvidenceSummary(LocationKey);
    }

    /// <summary>
    /// Canonical review read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Prefix for scope revisions that are valid only within one review projection.
        /// </summary>
        private const string IterationBoundReviewScopeRevisionPrefix = "iteration:";

        /// <summary>
        /// Minimum serialized-byte budget retained for compact review indexes.
        /// </summary>
        private const long TransformReviewIndexCacheMinimumBytes = 4L * 1024 * 1024;
        /// <summary>
        /// Absolute serialized-byte budget retained for compact review indexes.
        /// </summary>
        private const long TransformReviewIndexCacheMaximumBytes = 32L * 1024 * 1024;
        /// <summary>
        /// Process-wide compact review cache keyed by database and transform identity.
        /// </summary>
        private static readonly BoundedWeightedCache<
            TransformReviewIndexCacheKey,
            TransformReviewIndexCacheEntry> transformReviewIndexCache = new(
                GetTransformReviewIndexCacheBudget,
                EqualityComparer<TransformReviewIndexCacheKey>.Default,
                Comparer<TransformReviewIndexCacheKey>.Create((left, right) => {
                    var path = string.Compare(
                        left.DatabasePath,
                        right.DatabasePath,
                        StringComparison.Ordinal);
                    return path != 0
                        ? path
                        : string.Compare(left.TransformId, right.TransformId, StringComparison.Ordinal);
                }));
        /// <summary>
        /// Optional observer invoked before a review request loads transform state.
        /// </summary>
        internal Action<string> TransformReviewTransformLoadObserver { get; set; }

        /// <summary>
        /// Optional observer invoked before each targeted review detail attempt.
        /// </summary>
        internal Action<string, int> TransformReviewTargetedReadObserver { get; set; }

        /// <summary>
        /// Optional observer invoked before one validation findings projection load.
        /// </summary>
        internal Action<string, string, int> TransformReviewFindingsLoadObserver { get; set; }

        /// <summary>
        /// Loads the transform review index, reusing a storage-validated compact projection.
        /// </summary>
        internal TransformReviewIndex GetTransformReviewIndex(
            string idOrName,
            bool includeEntries = false,
            bool includeDecisionState = false,
            bool includeDecisionSummary = false)
        {
            ValidateTransformReviewSelector(idOrName);
            TransformReviewIndex index;
            if (!includeEntries && TryLoadCachedTransformReviewIndex(idOrName, out var cached)) {
                index = cached;
            }
            else {
                var transform = LoadTransformForReview(idOrName);
                var key = CreateTransformReviewIndexCacheKey(transform);
                var slot = GetTransformReviewIndexCacheSlot(key);
                lock (slot.SyncRoot) {
                    var compact = LoadCompactTransformReviewIndex(transform, key, slot);
                    index = includeEntries
                        ? HydrateTransformReviewIndex(transform, key, slot, compact, candidate => candidate)
                        : compact.Index;
                }
            }
            if (includeDecisionState) {
                index = AttachTransformReviewDecisionState(index);
            }
            return includeDecisionSummary ? AttachTransformReviewDecisionSummary(index) : index;
        }

        /// <summary>
        /// Adds the small mutable decision state to a cached review projection.
        /// </summary>
        private TransformReviewIndex AttachTransformReviewDecisionState(TransformReviewIndex index)
        {
            if (index?.SourceIterationId is not long sourceIterationId) {
                return index;
            }
            var transform = GetTransform(index.TransformId);
            var decisionState = TransformDatabase.OpenReadOnly(
                    transform.DatabaseFilePath)
                .LoadReviewState(transform, sourceIterationId);
            return index with {
                DecisionState = decisionState?.ConsumedByIterationId is null
                    ? decisionState
                    : decisionState with { Decisions = [] }
            };
        }

        /// <summary>
        /// Adds compact decision counts to a cached review projection.
        /// </summary>
        private TransformReviewIndex AttachTransformReviewDecisionSummary(TransformReviewIndex index)
        {
            return index?.SourceIterationId is long sourceIterationId
                ? index with {
                    DecisionSummary = GetTransformReviewDecisionSummary(
                        index.TransformId,
                        sourceIterationId)
                }
                : index;
        }

        /// <summary>
        /// Clears the process-wide compact review cache.
        /// </summary>
        internal static void ResetTransformReviewIndexCache()
        {
            transformReviewIndexCache.Clear();
        }

        /// <summary>
        /// Returns bounded process-wide compact review cache diagnostics.
        /// </summary>
        internal static TransformReviewIndexCacheStatistics GetTransformReviewIndexCacheStatistics()
        {
            var statistics = transformReviewIndexCache.GetStatistics();
            return new TransformReviewIndexCacheStatistics(
                statistics.EntryCount,
                statistics.TotalWeight,
                statistics.Budget);
        }

        /// <summary>
        /// Validates a review transform selector before cache or storage access.
        /// </summary>
        private static void ValidateTransformReviewSelector(string idOrName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName, nameof(idOrName));
            InputValidation.ValidateResourceToken(idOrName.Trim(), "Transform id or name");
        }

        /// <summary>
        /// Loads transform state for a review request and reports the load to test instrumentation.
        /// </summary>
        private Transform LoadTransformForReview(string idOrName)
        {
            TransformReviewTransformLoadObserver?.Invoke(databasePath);
            return GetTransform(idOrName, refreshWorkspaceMetadata: false);
        }

        /// <summary>
        /// Tries an exact database-path and transform-id cache lookup without creating a provisional slot.
        /// </summary>
        private bool TryLoadCachedTransformReviewIndex(
            string exactTransformId,
            out TransformReviewIndex index) =>
            TryLoadCachedTransformReviewSnapshot(
                exactTransformId,
                requireFindings: false,
                out index,
                out _);

        /// <summary>
        /// Tries to load storage-current validation findings from the shared review cache.
        /// </summary>
        private bool TryLoadCachedTransformReviewFindings(
            string exactTransformId,
            out TransformReviewFindingTree findings)
        {
            var found = TryLoadCachedTransformReviewSnapshot(
                exactTransformId,
                requireFindings: true,
                out _,
                out findings);
            return found;
        }

        /// <summary>
        /// Tries to load findings through one canonical transform read context.
        /// </summary>
        private bool TryLoadCachedTransformReviewFindings(
            TransformReadContext context,
            out TransformReviewFindingTree findings)
        {
            var found = TryLoadCachedTransformReviewSnapshot(
                CreateTransformReviewIndexCacheKey(context),
                context.Id,
                requireFindings: true,
                out _,
                out findings);
            return found;
        }

        /// <summary>
        /// Tries one exact shared review cache lookup with optional findings.
        /// </summary>
        private bool TryLoadCachedTransformReviewSnapshot(
            string exactTransformId,
            bool requireFindings,
            out TransformReviewIndex index,
            out TransformReviewFindingTree findings)
        {
            index = null;
            findings = null;
            if (databasePath is null) {
                return false;
            }
            var key = CreateTransformReviewIndexCacheKey(
                databasePath,
                exactTransformId.Trim());
            return TryLoadCachedTransformReviewSnapshot(
                key,
                exactTransformId,
                requireFindings,
                out index,
                out findings);
        }

        /// <summary>
        /// Tries one canonical shared review cache-key lookup with optional findings.
        /// </summary>
        private bool TryLoadCachedTransformReviewSnapshot(
            TransformReviewIndexCacheKey key,
            string exactTransformId,
            bool requireFindings,
            out TransformReviewIndex index,
            out TransformReviewFindingTree findings)
        {
            index = null;
            findings = null;
            if (!transformReviewIndexCache.TryGetSlot(key, out var slot)) {
                return false;
            }
            lock (slot.SyncRoot) {
                var lookupStamp = TransformStorageStamp.Read(key.DatabasePath);
                if (!lookupStamp.IsCacheable
                    || slot.Value is null) {
                    return false;
                }
                if (slot.Value.StorageStamp != lookupStamp) {
                    if (requireFindings) {
                        return false;
                    }
                    var transform = GetTransform(
                        exactTransformId,
                        refreshWorkspaceMetadata: false);
                    if (!TransformQueueStateSemantics.IsRunning(
                        transform.QueueState)) {
                        return false;
                    }
                    transformReviewIndexCache.Touch(key, slot);
                    index = RetainTransformReviewIndex(
                        slot.Value.Index,
                        transform);
                    return true;
                }
                if (requireFindings && slot.Value.Findings is null) {
                    return false;
                }
                var verifiedStamp = TransformStorageStamp.Read(key.DatabasePath);
                if (verifiedStamp != lookupStamp) {
                    return false;
                }
                transformReviewIndexCache.Touch(key, slot);
                index = slot.Value.Index;
                findings = slot.Value.Findings;
                return true;
            }
        }

        /// <summary>
        /// Loads or builds one compact review index while holding its per-key synchronization slot.
        /// </summary>
        private static TransformReviewIndexCacheResult LoadCompactTransformReviewIndex(
            Transform transform,
            TransformReviewIndexCacheKey key,
            BoundedWeightedCache<
                TransformReviewIndexCacheKey,
                TransformReviewIndexCacheEntry>.Slot slot)
        {
            var lookupStamp = TransformStorageStamp.Read(key.DatabasePath);
            if (lookupStamp.IsCacheable
                && slot.Value is not null
                && slot.Value.StorageStamp == lookupStamp) {
                var verifiedStamp = TransformStorageStamp.Read(key.DatabasePath);
                if (verifiedStamp == lookupStamp) {
                    transformReviewIndexCache.Touch(key, slot);
                    return new TransformReviewIndexCacheResult(slot.Value.Index, lookupStamp);
                }
            }
            if (slot.Value is not null
                && TransformQueueStateSemantics.IsRunning(
                    transform.QueueState)) {
                transformReviewIndexCache.Touch(key, slot);
                return new TransformReviewIndexCacheResult(
                    RetainTransformReviewIndex(
                        slot.Value.Index,
                        transform),
                    null);
            }
            var buildStamp = TransformStorageStamp.Read(key.DatabasePath);
            var index = BuildCompactTransformReviewIndex(transform);
            var completedStamp = TransformStorageStamp.Read(key.DatabasePath);
            if (buildStamp.IsCacheable && completedStamp == buildStamp) {
                CacheTransformReviewIndex(key, slot, buildStamp, index);
                return new TransformReviewIndexCacheResult(index, buildStamp);
            }
            return new TransformReviewIndexCacheResult(index, null);
        }

        /// <summary>
        /// Hydrates a selected review projection without mutating its compact cached records.
        /// </summary>
        private static TransformReviewIndex HydrateTransformReviewIndex(
            Transform transform,
            TransformReviewIndexCacheKey key,
            BoundedWeightedCache<
                TransformReviewIndexCacheKey,
                TransformReviewIndexCacheEntry>.Slot slot,
            TransformReviewIndexCacheResult compact,
            Func<TransformReviewIndex, TransformReviewIndex> select)
        {
            var selected = CloneTransformReviewIndex(select(compact.Index));
            if (TransformQueueStateSemantics.IsRunning(
                transform.QueueState)) {
                return RetainTransformReviewIndex(
                    selected,
                    transform);
            }
            var hydrationStamp = TransformStorageStamp.Read(key.DatabasePath);
            if (compact.StorageStamp is not null && compact.StorageStamp.Value == hydrationStamp) {
                var hydrated = HydrateTransformReviewIndexSnapshot(transform, selected);
                var completedStamp = TransformStorageStamp.Read(key.DatabasePath);
                if (hydrationStamp.IsCacheable && completedStamp == hydrationStamp) {
                    return hydrated;
                }
            }
            var buildStamp = TransformStorageStamp.Read(key.DatabasePath);
            var rebuilt = BuildHydratedTransformReviewIndexSnapshot(transform, select, out var rebuiltCompact);
            var rebuiltStamp = TransformStorageStamp.Read(key.DatabasePath);
            if (buildStamp.IsCacheable && rebuiltStamp == buildStamp) {
                CacheTransformReviewIndex(key, slot, buildStamp, rebuiltCompact);
            }
            return rebuilt;
        }

        /// <summary>
        /// Builds a compact review index inside one SQLite read snapshot.
        /// </summary>
        private static TransformReviewIndex BuildCompactTransformReviewIndex(Transform transform)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                return BuildTransformReviewIndex(transform, database);
            });
        }

        /// <summary>
        /// Returns whether a review summary still represents the given source iteration and content revisions.
        /// </summary>
        internal static bool TransformReviewSummaryMatchesRevisions(
            TransformReviewSummary summary,
            long? sourceIterationId,
            string reviewRevision,
            string findingsRevision) =>
            summary is not null
            && summary.SourceIterationId == sourceIterationId
            && string.Equals(summary.ReviewRevision, reviewRevision, StringComparison.Ordinal)
            && string.Equals(summary.FindingsRevision, findingsRevision, StringComparison.Ordinal);

        /// <summary>
        /// Builds the stable outgoing review snapshot before allocating a later iteration.
        /// </summary>
        private TransformReviewPublishedSnapshot BuildCurrentReviewSnapshot(
            Transform transform)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                var index = BuildCurrentTransformReviewIndex(transform, database) with {
                    DecisionsEnabled = false,
                    DecisionState = null,
                    DecisionSummary = null
                };
                var findings = CreateTransformReviewFindingTree(
                    transform,
                    index.LastEventSequence,
                    LoadTransformReviewValidationFindings(
                        database,
                        transform,
                        validationId: null,
                        targetIds: null)) with {
                            SourceIterationId = index.SourceIterationId
                        };
                var summary = database.LoadReviewSummary(transform);
                if (transform.QueueState.Cancellation is TransformCancellation.SkipReview) summary = null;
                if (!TransformReviewSummaryMatchesRevisions(
                    summary,
                    index.SourceIterationId,
                    index.ReviewRevision,
                    findings.FindingsRevision)) {
                    summary = null;
                }
                return new TransformReviewPublishedSnapshot(index, findings, summary);
            });
        }

        /// <summary>
        /// Hydrates selected review locations inside one SQLite read snapshot.
        /// </summary>
        private static TransformReviewIndex HydrateTransformReviewIndexSnapshot(
            Transform transform,
            TransformReviewIndex selected)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                var currentFiles = database.LoadCurrentFileDiffs(
                    transform,
                    selected.Locations.Values
                        .Select(location => (location.TargetId, location.File))
                        .ToList(),
                    includePatchContent: true);
                return selected with {
                    Locations = HydrateReviewLocations(selected.Locations, transform, currentFiles),
                    DiffsHydrated = true
                };
            });
        }

        /// <summary>
        /// Rebuilds compact and hydrated review projections inside one SQLite read snapshot.
        /// </summary>
        private static TransformReviewIndex BuildHydratedTransformReviewIndexSnapshot(
            Transform transform,
            Func<TransformReviewIndex, TransformReviewIndex> select,
            out TransformReviewIndex compact)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            TransformReviewIndex builtCompact = null;
            var hydrated = database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                builtCompact = BuildTransformReviewIndex(transform, database);
                var selected = CloneTransformReviewIndex(select(builtCompact));
                var currentFiles = database.LoadCurrentFileDiffs(
                    transform,
                    selected.Locations.Values
                        .Select(location => (location.TargetId, location.File))
                        .ToList(),
                    includePatchContent: true);
                return selected with {
                    Locations = HydrateReviewLocations(selected.Locations, transform, currentFiles),
                    DiffsHydrated = true
                };
            });
            compact = builtCompact;
            return hydrated;
        }

        /// <summary>
        /// Clones a review projection so subsets and hydration never expose cached mutable collections.
        /// </summary>
        private static TransformReviewIndex CloneTransformReviewIndex(TransformReviewIndex index)
        {
            return index with {
                RootGroupKeys = [.. index.RootGroupKeys],
                Groups = CloneTransformReviewDictionary(index.Groups, group => group with {
                    ChildGroupKeys = [.. group.ChildGroupKeys],
                    ChangeKeys = [.. group.ChangeKeys]
                }),
                Changes = CloneTransformReviewDictionary(index.Changes, change => change with {
                    LocationKeys = [.. change.LocationKeys],
                    IssueKeys = [.. change.IssueKeys],
                    PatternKeys = [.. change.PatternKeys],
                    RegionKeys = [.. change.RegionKeys]
                }),
                Locations = CloneTransformReviewDictionary(index.Locations, location => location with { }),
                Issues = CloneTransformReviewDictionary(index.Issues, issue => issue with { }),
                Patterns = CloneTransformReviewDictionary(index.Patterns, pattern => pattern with { }),
                Regions = CloneTransformReviewDictionary(index.Regions, region => region with { }),
                DiffSummary = index.DiffSummary with { }
            };
        }

        /// <summary>
        /// Clones one optional normalized review dictionary with ordinal keys.
        /// </summary>
        private static IReadOnlyDictionary<string, TValue> CloneTransformReviewDictionary<TValue>(
            IReadOnlyDictionary<string, TValue> source,
            Func<TValue, TValue> clone)
        {
            return source?.ToDictionary(
                item => item.Key,
                item => clone(item.Value),
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Builds the compact review index inside the caller's read snapshot.
        /// </summary>
        private static TransformReviewIndex BuildTransformReviewIndex(
            Transform transform,
            TransformDatabase database)
        {
            if (TransformQueueStateSemantics.IsRunning(
                transform.QueueState)) {
                var retained = LoadRetainedTransformReviewIndex(transform);
                if (retained is not null) {
                    return retained;
                }
                var published = database.LoadPublishedReviewIndex(transform);
                if (published?.SourceIterationId is long sourceIterationId
                    && IsPublishedReviewSource(transform, sourceIterationId)) {
                    return RetainTransformReviewIndex(published, transform);
                }
                return CreateEmptyTransformReviewIndex(
                    transform,
                    database);
            }
            return BuildCurrentTransformReviewIndex(transform, database);
        }

        /// <summary>
        /// Builds the review index from current persisted transform state.
        /// </summary>
        private static TransformReviewIndex BuildCurrentTransformReviewIndex(
            Transform transform,
            TransformDatabase database)
        {
            var editGroups = database.LoadReviewEditGroups(transform);
            var currentFileDiffs = database.LoadReviewCurrentFileDiffs(
                transform,
                includePatchContent: false);
            return BuildCurrentTransformReviewIndex(
                transform,
                database,
                editGroups,
                currentFileDiffs);
        }

        /// <summary>
        /// Builds the review index from caller-provided current edits and diffs.
        /// </summary>
        private static TransformReviewIndex BuildCurrentTransformReviewIndex(
            Transform transform,
            TransformDatabase database,
            IReadOnlyList<EditGroup> editGroups,
            IReadOnlyList<TransformCurrentFileDiff> currentFileDiffs)
        {
            var correlation = database.LoadReviewCorrelationReport(transform);
            var currentGroupIds = editGroups.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
            var diffProjection = BuildReviewDiffProjection(transform, editGroups, currentFileDiffs);
            var persistedClassification = database.LoadSemanticClassification(transform);
            var currentClassifications = persistedClassification.Classifications
                .Where(value => currentGroupIds.Contains(value.EditGroupId)).ToList();
            var classification = new TransformSemanticClassificationSnapshot(
                persistedClassification.State is null
                    ? null
                    : persistedClassification.State with {
                        EditGroupCount = editGroups.Count,
                        ClassifiedEditGroupCount = currentClassifications.Count
                    },
                persistedClassification.Groups,
                currentClassifications);
            var classificationQueueItem = transform.QueueState?.Normalize().Items.SingleOrDefault(item =>
                item.ItemKind is TransformQueueItemKind.Classification);
            var patternDescriptors = LoadReviewPatternDescriptors(transform);
            var sourceIterationId = transform.QueueState?.IterationId;
            var index = TransformReviewProjector.Project(
                transform.Name,
                editGroups,
                classification,
                classificationQueueItem,
                correlation.Edges,
                patternDescriptors,
                diffProjection.Regions) with {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = database.LoadLastEventSequence(transform.Id),
                SourceIterationId = sourceIterationId,
                DecisionsEnabled = sourceIterationId is long iterationId
                    && database.ReviewSourceIterationAllowsDecisions(transform, iterationId),
                ReviewRevision = CreateReviewRevision(
                    editGroups, currentFileDiffs, classificationQueueItem?.CompletedGeneration ?? 0),
                DiffSummary = diffProjection.Summary
            };
            return index;
        }

        /// <summary>
        /// Creates the ordinary empty review projection while the first iteration is still running.
        /// </summary>
        private static TransformReviewIndex CreateEmptyTransformReviewIndex(
            Transform transform,
            TransformDatabase database)
        {
            var sourceIterationId = transform.QueueState?.IterationId;
            return TransformReviewProjector.Project(
                transform.Name,
                [],
                null,
                null,
                [],
                [],
                []) with {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = database.LoadLastEventSequence(transform.Id),
                SourceIterationId = sourceIterationId,
                DecisionsEnabled = false,
                ReviewRevision = CreateReviewRevision([], []),
                DiffSummary = new TransformReviewDiffSummary()
            };
        }

        /// <summary>
        /// Loads the published review while execution or refinement is running.
        /// </summary>
        private static TransformReviewIndex LoadRetainedTransformReviewIndex(
            Transform transform)
        {
            var key = CreateTransformReviewIndexCacheKey(transform);
            if (!transformReviewIndexCache.TryGetSlot(key, out var slot)) {
                return null;
            }
            lock (slot.SyncRoot) {
                if (slot.Value is null) {
                    return null;
                }
                transformReviewIndexCache.Touch(key, slot);
                return RetainTransformReviewIndex(
                    slot.Value.Index,
                    transform);
            }
        }

        /// <summary>
        /// Matches a retained review to an earlier completed iteration.
        /// </summary>
        private static bool IsPublishedReviewSource(Transform transform, long sourceIterationId) =>
            transform.QueueState.IterationId is long currentIterationId
            && sourceIterationId < currentIterationId;

        /// <summary>
        /// Advances one published snapshot through current events without exposing in-progress review data.
        /// </summary>
        private static TransformReviewIndex RetainTransformReviewIndex(
            TransformReviewIndex index,
            Transform transform) =>
            index with {
                LastEventSequence = TransformDatabase.OpenReadOnly(
                        transform.DatabaseFilePath)
                    .LoadLastEventSequence(transform.Id),
                DecisionsEnabled = false
            };

        /// <summary>
        /// Creates a revision from captured changes and their completed semantic classification generation.
        /// </summary>
        private static string CreateReviewRevision(
            IReadOnlyList<EditGroup> editGroups,
            IReadOnlyList<TransformCurrentFileDiff> currentFiles,
            int semanticGeneration = 0)
        {
            var identity = new {
                SemanticGeneration = semanticGeneration,
                EditGroups = (editGroups ?? [])
                    .Where(group => group is not null)
                    .OrderBy(group => group.Id, StringComparer.Ordinal)
                    .Select(group => new {
                        group.Id,
                        group.ShapeName,
                        group.BeforeShape,
                        group.AfterShape,
                        Edits = (group.Edits ?? [])
                            .Where(edit => edit is not null)
                            .OrderBy(edit => edit.ScopeId, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(edit => edit.ScopeId, StringComparer.Ordinal)
                            .ThenBy(edit => NormalizeReviewPath(edit.FilePath), StringComparer.OrdinalIgnoreCase)
                            .ThenBy(edit => NormalizeReviewPath(edit.FilePath), StringComparer.Ordinal)
                            .ThenBy(edit => edit.Line)
                            .ThenBy(edit => edit.EditKey, StringComparer.Ordinal)
                            .Select(edit => new {
                                edit.ScopeId,
                                File = NormalizeReviewPath(edit.FilePath),
                                edit.EditKey,
                                edit.Line
                            })
                    }),
                Files = (currentFiles ?? [])
                    .Where(file => file is not null)
                    .OrderBy(file => file.TargetId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(file => file.TargetId, StringComparer.Ordinal)
                    .ThenBy(file => NormalizeReviewPath(file.FilePath), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(file => NormalizeReviewPath(file.FilePath), StringComparer.Ordinal)
                    .Select(file => new {
                        file.TargetId,
                        File = NormalizeReviewPath(file.FilePath),
                        OldFile = NormalizeReviewPath(file.OldPath),
                        ChangeType = file.ChangeType.ToString(),
                        file.DiffDigest,
                        file.CaptureId,
                        file.ExecutionRevision,
                        file.HunksJson,
                        file.AddedLineCount,
                        file.DeletedLineCount
                    })
            };
            return HashUtils.GetSha256Digest(JsonSerializer.Serialize(identity, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Creates the stable cache key for one transform review index.
        /// </summary>
        private static TransformReviewIndexCacheKey CreateTransformReviewIndexCacheKey(Transform transform) =>
            CreateTransformReviewIndexCacheKey(transform.DatabaseFilePath, transform.Id);

        /// <summary>
        /// Creates the stable cache key for one transform context.
        /// </summary>
        private static TransformReviewIndexCacheKey CreateTransformReviewIndexCacheKey(
            TransformReadContext context) =>
            CreateTransformReviewIndexCacheKey(context.DatabaseFilePath, context.Id);

        /// <summary>
        /// Creates the stable cache key from normalized storage identity.
        /// </summary>
        private static TransformReviewIndexCacheKey CreateTransformReviewIndexCacheKey(
            string databasePath,
            string transformId) =>
            new(PathUtils.Normalize(databasePath), transformId);

        /// <summary>
        /// Gets or creates a bounded per-key synchronization slot for review projection work.
        /// </summary>
        private static BoundedWeightedCache<
            TransformReviewIndexCacheKey,
            TransformReviewIndexCacheEntry>.Slot GetTransformReviewIndexCacheSlot(
            TransformReviewIndexCacheKey key)
        {
            return transformReviewIndexCache.GetOrCreateSlot(key);
        }

        /// <summary>
        /// Stores one compact review index if its synchronization slot remains retained.
        /// </summary>
        private static void CacheTransformReviewIndex(
            TransformReviewIndexCacheKey key,
            BoundedWeightedCache<
                TransformReviewIndexCacheKey,
                TransformReviewIndexCacheEntry>.Slot slot,
            TransformStorageStamp storageStamp,
            TransformReviewIndex index,
            TransformReviewFindingTree findings = null)
        {
            var retainedFindings = findings;
            if (retainedFindings is null
                && slot.Value?.StorageStamp == storageStamp) {
                retainedFindings = slot.Value.Findings;
            }
            var serializedBytes = JsonSerializer.SerializeToUtf8Bytes(index).LongLength
                + EstimateTransformReviewFindingsCacheWeight(retainedFindings);
            transformReviewIndexCache.Set(
                key,
                slot,
                new TransformReviewIndexCacheEntry(
                    storageStamp,
                    index,
                    retainedFindings),
                serializedBytes);
        }

        /// <summary>
        /// Stores findings only when the matching compact code index is still storage-current.
        /// </summary>
        private static void CacheTransformReviewFindings(
            TransformReviewIndexCacheKey key,
            BoundedWeightedCache<
                TransformReviewIndexCacheKey,
                TransformReviewIndexCacheEntry>.Slot slot,
            TransformStorageStamp storageStamp,
            TransformReviewFindingTree findings)
        {
            lock (slot.SyncRoot) {
                if (slot.Value?.StorageStamp != storageStamp) {
                    return;
                }
                CacheTransformReviewIndex(
                    key,
                    slot,
                    storageStamp,
                    slot.Value.Index,
                    findings);
            }
        }

        /// <summary>
        /// Estimates retained findings bytes including server-only target detail rows.
        /// </summary>
        private static long EstimateTransformReviewFindingsCacheWeight(
            TransformReviewFindingTree findings) =>
            findings is null
                ? 0
                : JsonSerializer.SerializeToUtf8Bytes(new {
                    Findings = findings,
                    Targets = findings.Validations.Select(validation =>
                        validation.Targets)
                }).LongLength;

        /// <summary>
        /// Calculates a conservative cache budget from available managed memory.
        /// </summary>
        private static long GetTransformReviewIndexCacheBudget()
        {
            var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            return Math.Clamp(
                available / 100,
                TransformReviewIndexCacheMinimumBytes,
                TransformReviewIndexCacheMaximumBytes);
        }

        /// <summary>
        /// Stable identity for one compact review cache entry.
        /// </summary>
        /// <param name="DatabasePath">Canonical transform database path.</param>
        /// <param name="TransformId">Stable transform identity.</param>
        private readonly record struct TransformReviewIndexCacheKey(
            string DatabasePath,
            string TransformId);

        /// <summary>
        /// One storage-validated compact review snapshot cache entry.
        /// </summary>
        /// <param name="StorageStamp">Database files represented by the projection.</param>
        /// <param name="Index">Compact review index without hydrated hunk strings.</param>
        /// <param name="Findings">Compact validation findings with server-only target rows.</param>
        private sealed record TransformReviewIndexCacheEntry(
            TransformStorageStamp StorageStamp,
            TransformReviewIndex Index,
            TransformReviewFindingTree Findings);

        /// <summary>
        /// Compact review lookup result and its optional stable storage stamp.
        /// </summary>
        /// <param name="Index">Compact review projection.</param>
        /// <param name="StorageStamp">Stable storage stamp, or null after a changing read.</param>
        private sealed record TransformReviewIndexCacheResult(
            TransformReviewIndex Index,
            TransformStorageStamp? StorageStamp);

        /// <summary>
        /// Bounded compact review cache diagnostics.
        /// </summary>
        internal sealed record TransformReviewIndexCacheStatistics(
            int EntryCount,
            long SerializedBytes,
            long BudgetBytes);

        /// <summary>
        /// Builds compact review line totals and region facts from persisted changed files and edits.
        /// </summary>
        private static ReviewDiffProjection BuildReviewDiffProjection(
            Transform transform,
            IReadOnlyList<EditGroup> editGroups,
            IReadOnlyList<TransformCurrentFileDiff> currentFiles)
        {
            var indexedFiles = currentFiles
                .Select(file => new ReviewDiffFile(file))
                .ToList();
            var regions = new List<TransformReviewSourceRegion>();
            foreach (var editGroup in editGroups) {
                foreach (var edit in editGroup.Edits) {
                    var target = transform.GetTarget(edit.ScopeId);
                    var file = FindReviewDiffFile(indexedFiles, target, edit);
                    if (file is null) {
                        continue;
                    }
                    regions.Add(new TransformReviewSourceRegion(
                        editGroup.Id,
                        edit.ScopeId,
                        edit.EditKey,
                        edit.FilePath,
                        edit.HunkIndex,
                        edit.NewCount,
                        edit.OldCount));
                }
            }
            return new ReviewDiffProjection(
                new TransformReviewDiffSummary {
                    ChangedFileCount = currentFiles.Count,
                    AddedLineCount = currentFiles.Sum(file => file.AddedLineCount),
                    DeletedLineCount = currentFiles.Sum(file => file.DeletedLineCount)
                },
                regions);
        }

        /// <summary>
        /// Finds the unique current changed-file row represented by one review edit.
        /// </summary>
        private static ReviewDiffFile FindReviewDiffFile(
            IReadOnlyList<ReviewDiffFile> files,
            TransformTarget target,
            EditOccurrence edit)
        {
            var candidates = files
                .Where(file => string.Equals(file.File.TargetId, edit.ScopeId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count == 0) {
                return null;
            }
            if (target is not null && !string.IsNullOrWhiteSpace(target.WorkspaceDirectory)) {
                var absoluteEditPath = Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, edit.FilePath));
                var exact = candidates
                    .Where(file => ReviewPathsEqual(file.File.FilePath, absoluteEditPath))
                    .ToList();
                if (exact.Count == 1) {
                    return exact[0];
                }
            }
            var editPath = NormalizeReviewPath(edit.FilePath);
            var relative = candidates
                .Where(file => ReviewPathsEqual(file.File.FilePath, editPath))
                .ToList();
            if (relative.Count == 1) {
                return relative[0];
            }
            var suffix = candidates
                .Where(file => NormalizeReviewPath(file.File.FilePath).EndsWith($"/{editPath}", StringComparison.OrdinalIgnoreCase))
                .ToList();
            return suffix.Count == 1 ? suffix[0] : null;
        }

        /// <summary>
        /// Returns whether two persisted paths identify the same normalized path.
        /// </summary>
        private static bool ReviewPathsEqual(string left, string right) =>
            string.Equals(NormalizeReviewPath(left), NormalizeReviewPath(right), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Normalizes persisted path separators for review matching.
        /// </summary>
        private static string NormalizeReviewPath(string path) =>
            PathUtils.NormalizePathForComparison(path) ?? string.Empty;

        /// <summary>
        /// Indexed current changed-file row used while building the review read model.
        /// </summary>
        /// <param name="File">Persisted changed-file row.</param>
        private sealed record ReviewDiffFile(TransformCurrentFileDiff File);

        /// <summary>
        /// Compact review diff projection.
        /// </summary>
        /// <param name="Summary">Transform-wide line totals.</param>
        /// <param name="Regions">Region facts attached to review locations.</param>
        private sealed record ReviewDiffProjection(
            TransformReviewDiffSummary Summary,
            IReadOnlyList<TransformReviewSourceRegion> Regions);

        /// <summary>
        /// Loads one review region diff without returning a whole file patch.
        /// </summary>
        private TransformReviewNodeDetail GetTransformReviewLocationNode(
            string idOrName,
            string locationKey,
            int contextLines = 0)
        {
            ValidateTransformReviewContextLines(contextLines);
            var decoded = DecodeReviewKey(locationKey, TransformReviewKeys.LocationKind, 2);
            var targetId = decoded.Components[0];
            var editKey = decoded.Components[1];
            return ReadConsistentTransformReviewDetail(
                idOrName,
                "location",
                (transformId, reviewRevision) => LoadTransformReviewLocationNode(
                    transformId,
                    locationKey,
                    targetId,
                    editKey,
                    contextLines,
                    reviewRevision));
        }

        /// <summary>
        /// Loads one targeted location detail with the supplied compact-index revision.
        /// </summary>
        private TransformReviewNodeDetail LoadTransformReviewLocationNode(
            string idOrName,
            string locationKey,
            string targetId,
            string editKey,
            int contextLines,
            string reviewRevision)
        {
            var index = GetTransformReviewIndex(idOrName);
            if (!index.Locations.ContainsKey(locationKey)) {
                throw new FileNotFoundException($"review location `{locationKey}` was not found.");
            }
            var transform = GetTransform(idOrName, refreshWorkspaceMetadata: false);
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                var target = transform.GetTarget(targetId)
                    ?? throw new FileNotFoundException($"review location `{locationKey}` was not found.");
                var lookup = database.LoadTransformEdit(
                    transform,
                    targetId,
                    editKey)
                    ?? throw new FileNotFoundException($"review location `{locationKey}` was not found.");
                var edit = lookup.Edit;
                var location = TransformReviewProjector.ProjectLocation(transform.Name, lookup.EditGroupId, edit);
                if (!string.Equals(location.Key, locationKey, StringComparison.Ordinal)) {
                    throw new FileNotFoundException($"review location `{locationKey}` was not found.");
                }
                var file = database.LoadCurrentFileDiffs(
                        transform,
                        [(targetId, edit.FilePath)],
                        includePatchContent: true)
                    .SingleOrDefault()
                    ?? throw new FileNotFoundException($"Changed file `{edit.FilePath}` was not found for target `{targetId}`.");
                var regionDiff = EditClassifier.SelectUnifiedDiffRegion(
                    file.RawPatch,
                    edit.EditKey,
                    edit.HunkIndex,
                    edit.OldStart,
                    edit.OldCount,
                    edit.NewStart,
                    edit.NewCount,
                    contextLines);
                var changeFacts = database.LoadChangeFactsForFile(
                        transform,
                        targetId,
                        edit.FilePath)
                    .Where(fact => string.Equals(
                        fact.EditKey,
                        editKey,
                        StringComparison.Ordinal))
                    .ToList();
                return new TransformReviewNodeDetail {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = database.LoadLastEventSequence(transform.Id),
                    ReviewRevision = reviewRevision,
                    ScopeKind = TransformReviewKeys.LocationKind,
                    ScopeKey = locationKey,
                    Location = location with { Diff = regionDiff },
                    Diff = regionDiff,
                    ChangeFacts = changeFacts
                };
            });
        }

        /// <summary>
        /// Revalidates a targeted detail against the compact review index and retries one changing read.
        /// </summary>
        private T ReadConsistentTransformReviewDetail<T>(
            string idOrName,
            string detailKind,
            Func<string, string, T> read)
        {
            var index = GetTransformReviewIndex(idOrName);
            for (var attempt = 0; attempt < 2; attempt++) {
                TransformReviewTargetedReadObserver?.Invoke(detailKind, attempt);
                T detail;
                try {
                    detail = read(index.TransformId, index.ReviewRevision);
                }
                catch (FileNotFoundException) {
                    var missingRevalidated = GetTransformReviewIndex(index.TransformId);
                    if (string.Equals(index.ReviewRevision, missingRevalidated.ReviewRevision, StringComparison.Ordinal)) {
                        throw;
                    }
                    if (attempt == 1) {
                        throw CreateTransformReviewReadConsistencyException(detailKind);
                    }
                    index = missingRevalidated;
                    continue;
                }
                var revalidated = GetTransformReviewIndex(index.TransformId);
                if (string.Equals(index.ReviewRevision, revalidated.ReviewRevision, StringComparison.Ordinal)) {
                    return detail;
                }
                if (attempt == 1) {
                    throw CreateTransformReviewReadConsistencyException(detailKind);
                }
                index = revalidated;
            }
            throw CreateTransformReviewReadConsistencyException(detailKind);
        }

        /// <summary>
        /// Creates the explicit retryable error for a repeatedly changing targeted review read.
        /// </summary>
        private static InvalidOperationException CreateTransformReviewReadConsistencyException(string detailKind) =>
            new($"Review {detailKind} read consistency changed during retry; the request is retryable.");

        /// <summary>
        /// Decodes one server-issued review key or reports it as a missing resource.
        /// </summary>
        private static TransformReviewDecodedKey DecodeReviewKey(string key, string kind, int componentCount)
        {
            try {
                var decoded = TransformReviewKeys.Decode(key, kind);
                return decoded.Components.Count == componentCount
                    ? decoded
                    : throw new FormatException("Review key component count is invalid.");
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException) {
                throw new FileNotFoundException($"review {kind} `{key}` was not found.", exception);
            }
        }

        /// <summary>
        /// Attaches region diffs to an already-selected normalized location dictionary.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformReviewLocation> HydrateReviewLocations(
            IReadOnlyDictionary<string, TransformReviewLocation> selected,
            Transform transform,
            IReadOnlyList<TransformCurrentFileDiff> currentFiles,
            int contextLines = 0)
        {
            var indexedFiles = currentFiles.Select(file => new ReviewDiffFile(file)).ToList();
            return selected.ToDictionary(
                item => item.Key,
                item => {
                    var location = item.Value;
                    var target = transform.GetTarget(location.TargetId);
                    var edit = new EditOccurrence(
                        location.EditKey,
                        location.File,
                        location.HunkIndex,
                        location.OldStart,
                        location.OldCount,
                        location.NewStart,
                        location.NewCount) {
                        ScopeId = location.TargetId
                    };
                    var reviewFile = FindReviewDiffFile(indexedFiles, target, edit);
                    return location with {
                        Diff = reviewFile is null
                            ? null
                            : EditClassifier.SelectUnifiedDiffRegion(
                                reviewFile.File.RawPatch,
                                location.EditKey,
                                location.HunkIndex,
                                location.OldStart,
                                location.OldCount,
                                location.NewStart,
                                location.NewCount,
                                contextLines)
                    };
                },
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Validates the bounded canonical context requested around one review region.
        /// </summary>
        private static void ValidateTransformReviewContextLines(int contextLines)
        {
            if (contextLines is < 0 or > 3) {
                throw new ArgumentOutOfRangeException(
                   nameof(contextLines),
                   "Review context must be between 0 and 3 lines.");
            }
        }

        /// <summary>
        /// Loads operation contract and built-in pattern descriptors for review projection.
        /// </summary>
        private static IReadOnlyList<TransformReviewPatternDescriptor> LoadReviewPatternDescriptors(
            Transform transform) =>
            [.. (transform.LoadTransformContract()?.ToChangePatterns() ?? [])
                .Concat(BuiltInChangeEvidence.Patterns)
                .Where(pattern => pattern is not null && !string.IsNullOrWhiteSpace(pattern.Id))
                .GroupBy(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase)
                .Select(patterns => patterns.First())
                .OrderBy(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase)
                .Select(pattern => new TransformReviewPatternDescriptor(pattern.Id, pattern.Title, pattern.Description))];
    }

    /// <summary>
    /// Provides revision-safe review decision operations over the canonical review projection.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// One validation finding grouped with its affected target rows.
        /// </summary>
        /// <param name="ValidationId">Validation identifier.</param>
        /// <param name="Description">Optional validation description.</param>
        /// <param name="Targets">Affected target matrix rows.</param>
        private sealed record TransformReviewValidationFindingProjection(
            string ValidationId,
            string Description,
            IReadOnlyList<TransformValidationEvidenceSummary> Targets);

        /// <summary>
        /// Loads persisted review decisions for one completed source iteration.
        /// </summary>
        internal TransformReviewState GetTransformReviewState(string idOrName, long sourceIterationId)
        {
            var transform = GetTransform(idOrName);
            return TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadReviewState(transform, sourceIterationId);
        }

        /// <summary>
        /// Loads compact counts for one completed iteration's explicit review decisions.
        /// </summary>
        internal TransformReviewDecisionSummary GetTransformReviewDecisionSummary(
            string idOrName,
            long sourceIterationId)
        {
            var state = GetTransformReviewState(idOrName, sourceIterationId);
            if (state?.ConsumedByIterationId is not null) {
                return new TransformReviewDecisionSummary();
            }
            return new TransformReviewDecisionSummary {
                ApprovedCount = state?.Decisions.Count(decision =>
                    decision.Decision is TransformReviewDecisionKinds.Approved) ?? 0,
                ChangesRequestedCount = state?.Decisions.Count(decision =>
                    decision.Decision is TransformReviewDecisionKinds.ChangesRequested) ?? 0
            };
        }

        /// <summary>
        /// Loads failed and missing validation findings for review.
        /// </summary>
        internal TransformReviewFindingTree GetTransformReviewFindings(string idOrName) =>
            GetTransformReviewFindingsSnapshot(idOrName);

        /// <summary>
        /// Materializes one validation finding tree from a caller-owned read snapshot.
        /// </summary>
        private TransformReviewFindingTree CreateTransformReviewFindingTree(
            Transform transform,
            long lastEventSequence,
            IReadOnlyList<TransformReviewValidationFindingProjection> findings)
        {
            var findingsRevision = CreateTransformReviewFindingsRevision(
                transform,
                findings);
            return new TransformReviewFindingTree {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = lastEventSequence,
                FindingsRevision = findingsRevision,
                Validations = [.. findings.Select(finding => {
                    var validationScopeKey = TransformReviewKeys.EncodeValidation(
                        finding.ValidationId);
                    var targets = finding.Targets
                        .Select(row => MaterializeTransformReviewValidationTarget(
                            transform,
                            finding.ValidationId,
                            row))
                        .ToList();
                    var buckets = targets
                        .GroupBy(ValidationResultBucketId, StringComparer.Ordinal)
                        .OrderBy(group => ValidationResultBucketOrder(group.Key))
                        .ThenBy(group => ValidationResultBucketExitCode(group.Key))
                        .ThenBy(group => group.Key, StringComparer.Ordinal)
                        .ToList();
                    var directBucket = buckets.Count == 1 ? buckets[0] : null;
                    var groups = buckets.Count > 1
                        ? buckets.Select(group => CreateTransformReviewValidationGroup(
                            finding.ValidationId,
                            validationScopeKey,
                            group.Key,
                            [.. group.OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)],
                            includeTargetQualifier: !UsesImplicitTarget(transform))).ToList()
                        : [];
                    var directExitCode = directBucket is null
                        ? int.MaxValue
                        : ValidationResultBucketExitCode(directBucket.Key);
                    return new TransformReviewValidationFinding(
                        validationScopeKey,
                        finding.ValidationId,
                        finding.Description,
                        finding.Targets.Sum(row => row.FailedCount),
                        finding.Targets.Sum(row => row.MissingCount),
                        directBucket is null
                            ? null
                            : ValidationResultBucketStatus(directBucket.Key),
                        directExitCode is int.MaxValue
                            ? null
                            : directExitCode,
                        directBucket is null
                            ? null
                            : [.. directBucket
                                .Select(target => target.TargetId)
                                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)],
                        directBucket is null
                            ? null
                            : CreateValidationTargetSearchText(directBucket),
                        groups,
                        targets);
                })]
            };
        }

        /// <summary>
        /// Creates a stable identity for the exact validation finding matrix.
        /// </summary>
        private static string CreateTransformReviewFindingsRevision(
            Transform transform,
            IReadOnlyList<TransformReviewValidationFindingProjection> findings)
        {
            var identity = (findings ?? [])
                .OrderBy(finding => finding.ValidationId, StringComparer.OrdinalIgnoreCase)
                .Select(finding => new {
                    finding.ValidationId,
                    finding.Description,
                    Targets = finding.Targets
                        .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                        .Select(target => CreateTransformReviewValidationTargetProjectionRevision(
                            transform,
                            target))
                        .ToList()
                })
                .ToList();
            return HashUtils.GetSha256Digest(
                JsonSerializer.Serialize(identity, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Creates a stable identity for one target's exact current validation evidence.
        /// </summary>
        private static string CreateTransformReviewValidationTargetProjectionRevision(
            Transform transform,
            TransformValidationEvidenceSummary target)
        {
            var (resolvedOutputPath, resolvedOutputUnavailable) = transform is null
                ? (null, false)
                : ResolveEvidenceValidationOutput(
                    transform,
                    target.CurrentResult);
            var result = target.CurrentResult;
            var identity = new {
                target.TargetId,
                target.Status,
                target.Command,
                target.FailedCount,
                target.MissingCount,
                target.ExitCode,
                target.OutputUnavailable,
                target.HasOutput,
                ResolvedOutputPath = resolvedOutputPath,
                ResolvedOutputUnavailable = resolvedOutputUnavailable,
                Result = result is null
                    ? null
                    : new {
                        result.SourceObservationId,
                        result.SourceEventSequence,
                        result.SourceRevision,
                        result.Pass,
                        result.Status,
                        result.ValidationId,
                        result.ContractCommand,
                        result.Command,
                        result.Passed,
                        result.ExitCode,
                        OutputDigest = result.Output is null
                            ? null
                            : HashUtils.GetSha256Digest(result.Output),
                        result.OutputPath,
                        result.HasOutput,
                        result.MatchMethod,
                        result.CompletedAt
                    }
            };
            return HashUtils.GetSha256Digest(
                JsonSerializer.Serialize(identity, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Creates a portable normalized content identity for validation feedback carry-forward.
        /// </summary>
        private static string CreateTransformReviewValidationTargetContentRevision(
            Transform transform,
            TransformValidationEvidenceSummary target)
        {
            var result = target.CurrentResult;
            var (resolvedOutputPath, resolvedOutputUnavailable) =
                ResolveEvidenceValidationOutput(transform, result);
            var outputDigest = result?.Output is not null
                ? HashUtils.GetSha256Digest(result.Output)
                : HashUtils.GetFileSha256DigestOrNull(resolvedOutputPath);
            var identity = new {
                target.TargetId,
                Status = target.FailedCount > 0 ? "failed" : "missing",
                ContractCommand = result?.ContractCommand.TrimToNull()
                    ?? target.Command.TrimToNull(),
                ExecutedCommand = result?.Command.TrimToNull(),
                ExitCode = result?.ExitCode,
                OutputDigest = outputDigest,
                ResolvedOutputUnavailable = resolvedOutputUnavailable
            };
            return HashUtils.GetSha256Digest(
                JsonSerializer.Serialize(identity, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Creates one deterministic validation result group.
        /// </summary>
        private static TransformReviewValidationGroup CreateTransformReviewValidationGroup(
            string validationId,
            string validationScopeKey,
            string bucketId,
            IReadOnlyList<TransformReviewValidationFindingTarget> targets,
            bool includeTargetQualifier)
        {
            var exitCode = bucketId.StartsWith("exit:", StringComparison.Ordinal)
                ? int.Parse(bucketId["exit:".Length..], CultureInfo.InvariantCulture)
                : (int?)null;
            var status = ValidationResultBucketStatus(bucketId);
            var label = status switch {
                "missing" => "Validation result missing",
                "unavailable" => "Validation failed without an exit code",
                _ => $"Validation failed with exit code {exitCode}"
            };
            var targetQualifier = includeTargetQualifier ? " for these targets" : "";
            var description = status switch {
                "missing" => $"The validation command has no current result{targetQualifier}.",
                "unavailable" => $"The validation command failed{targetQualifier} without a reported process exit code.",
                _ => $"The validation command failed with process exit code {exitCode}{targetQualifier}."
            };
            return new TransformReviewValidationGroup {
                ScopeKey = TransformReviewKeys.EncodeValidationGroup(
                    validationId,
                    bucketId),
                ParentScopeKey = validationScopeKey,
                Label = label,
                Description = description,
                Status = status,
                ExitCode = exitCode,
                TargetCount = targets.Count,
                FailedTargetCount = targets.Count(target => target.Status is "failed"),
                MissingTargetCount = targets.Count(target => target.Status is "missing"),
                TargetIds = [.. targets.Select(target => target.TargetId)],
                SearchText = CreateValidationTargetSearchText(targets),
                Targets = targets
            };
        }

        /// <summary>
        /// Returns the review disposition represented by one result bucket.
        /// </summary>
        private static string ValidationResultBucketStatus(string bucketId) =>
            bucketId is "missing"
                ? "missing"
                : bucketId is "unavailable"
                    ? "unavailable"
                    : "failed";

        /// <summary>
        /// Builds compact searchable text for lazily paged validation targets.
        /// </summary>
        private static string CreateValidationTargetSearchText(
            IEnumerable<TransformReviewValidationFindingTarget> targets) =>
            string.Join(
                '\u001f',
                targets.SelectMany(target => new[] {
                    target.TargetId,
                    target.Status,
                    target.ContractCommand,
                    target.ExecutedCommand,
                    target.ExitCode?.ToString(CultureInfo.InvariantCulture)
                }).Where(value => !string.IsNullOrWhiteSpace(value)));

        /// <summary>
        /// Returns the deterministic result bucket for one validation target.
        /// </summary>
        private static string ValidationResultBucketId(TransformReviewValidationFindingTarget target) =>
            target.Status is "missing"
                ? "missing"
                : target.ExitCode is int exitCode
                    ? $"exit:{exitCode.ToString(CultureInfo.InvariantCulture)}"
                    : "unavailable";

        /// <summary>
        /// Orders concrete exit codes before unavailable and missing result buckets.
        /// </summary>
        private static int ValidationResultBucketOrder(string bucketId) =>
            bucketId.StartsWith("exit:", StringComparison.Ordinal)
                ? 0
                : bucketId is "unavailable"
                    ? 1
                    : 2;

        /// <summary>
        /// Returns the numeric exit-code order inside concrete result buckets.
        /// </summary>
        private static int ValidationResultBucketExitCode(string bucketId) =>
            bucketId.StartsWith("exit:", StringComparison.Ordinal)
                && int.TryParse(
                    bucketId["exit:".Length..],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var exitCode)
                    ? exitCode
                    : int.MaxValue;

        /// <summary>
        /// Loads the shared validation-only review projection in one consistent read.
        /// </summary>
        private T ReadTransformReviewValidationProjection<T>(
            string idOrName,
            Func<
                TransformDatabase,
                Transform,
                long,
                IReadOnlyList<TransformReviewValidationFindingProjection>,
                T> project,
            string validationId = null,
            IEnumerable<string> targetIds = null)
        {
            ArgumentNullException.ThrowIfNull(project, nameof(project));
            var transform = GetTransform(idOrName);
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                transform = database.LoadTransformSnapshot(transform.StateDirectory, transform.Id);
                var findings = LoadTransformReviewValidationFindings(
                    database,
                    transform,
                    validationId,
                    targetIds);
                return project(
                    database,
                    transform,
                    database.LoadLastEventSequence(transform.Id),
                    findings);
            });
        }

        /// <summary>
        /// Loads failed and missing validation rows inside a caller-owned read snapshot.
        /// </summary>
        private IReadOnlyList<TransformReviewValidationFindingProjection>
            LoadTransformReviewValidationFindings(
                TransformDatabase database,
                Transform transform,
                string validationId,
                IEnumerable<string> targetIds)
        {
            var includedTargetIds = database.LoadReviewTargetIds(transform);
            var selectedTargetIds = (targetIds ?? includedTargetIds)
                .Where(includedTargetIds.Contains)
                .ToList();
            TransformReviewFindingsLoadObserver?.Invoke(
                transform.Id,
                validationId,
                selectedTargetIds.Count);
            var currentContract = transform.LoadTransformContract();
            if (currentContract is null) {
                return [];
            }
            var contract = FilterTransformReviewValidationContract(
                currentContract,
                validationId);
            var validationCommand = validationId is null
                ? null
                : contract.Validations?.FirstOrDefault()?.Command;
            var targets = database.LoadEvidenceValidationSnapshots(
                    transform,
                    selectedTargetIds,
                    validationId,
                    validationCommand,
                    includeOutput: false)
                .Select(CreateEvidenceTargetFacts)
                .ToDictionary(target => target.TargetId, StringComparer.OrdinalIgnoreCase);
            return [.. BuildValidationMatrix(contract, targets)
                .Where(row => row.FailedCount > 0 || row.MissingCount > 0)
                .GroupBy(row => row.ValidationId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TransformReviewValidationFindingProjection(
                    group.Key,
                    group.Select(row => row.Description.TrimToNull())
                        .FirstOrDefault(value => value is not null),
                    [.. group.OrderBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)]))];
        }

        /// <summary>
        /// Limits matrix construction to one configured validation when requested.
        /// </summary>
        private static TransformContract FilterTransformReviewValidationContract(
            TransformContract contract,
            string validationId)
        {
            if (validationId is null) {
                return contract;
            }
            return contract with {
                Validations = [.. (contract.Validations ?? []).Where(validation =>
                    string.Equals(validation.Id, validationId, StringComparison.OrdinalIgnoreCase))]
            };
        }

        /// <summary>
        /// Materializes command and output-path metadata for one selected target row.
        /// </summary>
        private static TransformReviewValidationFindingTarget MaterializeTransformReviewValidationTarget(
            Transform transform,
            string validationId,
            TransformValidationEvidenceSummary row)
        {
            var result = row.CurrentResult;
            var (outputPath, outputUnavailable) = ResolveEvidenceValidationOutput(
                transform,
                result);
            return new TransformReviewValidationFindingTarget {
                TargetId = row.TargetId,
                ScopeKey = TransformReviewKeys.EncodeValidationTarget(
                    validationId,
                    row.TargetId),
                Status = row.FailedCount > 0 ? "failed" : "missing",
                ContractCommand = result?.ContractCommand.TrimToNull() ?? row.Command.TrimToNull(),
                ExecutedCommand = result?.Command.TrimToNull(),
                ExitCode = result?.ExitCode,
                OutputPath = outputPath,
                OutputUnavailable = outputUnavailable,
                ContentRevision = CreateTransformReviewValidationTargetContentRevision(
                    transform,
                    row)
            };
        }

        /// <summary>
        /// Saves one decision against the current review hierarchy.
        /// </summary>
        internal TransformReviewState SaveCurrentTransformReviewDecision(
            string idOrName,
            TransformReviewDecisionInput input)
        {
            ArgumentNullException.ThrowIfNull(input, nameof(input));
            var index = GetTransformReviewIndex(idOrName, includeDecisionState: true);
            var sourceIterationId = index.SourceIterationId
                ?? throw new InvalidOperationException("No completed transform iteration is available for review.");
            var scopeKind = input.ScopeKind.TrimToNull()?.ToLowerInvariant();
            var findingsRevision = IsValidationReviewScope(scopeKind)
                ? GetTransformReviewFindings(idOrName).FindingsRevision
                : null;
            return SaveTransformReviewDecision(
                idOrName,
                new TransformReviewDecisionRequest {
                    SourceIterationId = sourceIterationId,
                    ReviewRevision = index.ReviewRevision,
                    FindingsRevision = findingsRevision,
                    ExpectedDecisionRevision = index.DecisionState?.DecisionRevision ?? 0,
                    ScopeKey = input.ScopeKey,
                    Decision = input.Decision,
                    Feedback = input.Feedback
                });
        }

        /// <summary>
        /// Clears one decision from the current review without exposing revision plumbing.
        /// </summary>
        internal TransformReviewState ClearCurrentTransformReviewDecision(
            string idOrName,
            TransformReviewScope scope)
        {
            ArgumentNullException.ThrowIfNull(scope, nameof(scope));
            var index = GetTransformReviewIndex(idOrName, includeDecisionState: true);
            var sourceIterationId = index.SourceIterationId
                ?? throw new InvalidOperationException("No completed transform iteration is available for review.");
            var findingsRevision = IsValidationReviewScope(scope.ScopeKind)
                ? GetTransformReviewFindings(idOrName).FindingsRevision
                : null;
            return ClearTransformReviewDecision(
                idOrName,
                new TransformReviewDecisionClearRequest {
                    SourceIterationId = sourceIterationId,
                    ReviewRevision = index.ReviewRevision,
                    FindingsRevision = findingsRevision,
                    ExpectedDecisionRevision = index.DecisionState?.DecisionRevision ?? 0,
                    ScopeKey = scope.ScopeKey
                });
        }

        /// <summary>
        /// Loads recorded decisions and feedback, optionally limited to one review subtree.
        /// </summary>
        internal TransformReviewDecisionList GetTransformReviewDecisions(
            string idOrName,
            string scopeKey = null)
        {
            var index = GetTransformReviewIndex(idOrName, includeDecisionState: true);
            scopeKey = scopeKey.TrimToNull();
            var scopeKind = scopeKey is null
                ? null
                : TransformReviewKeys.Decode(scopeKey).Kind;
            var findings = GetTransformReviewFindings(idOrName);
            return CreateTransformReviewDecisionList(index, findings, scopeKind, scopeKey);
        }

        /// <summary>
        /// Materializes review decisions from caller-owned revision-consistent projections.
        /// </summary>
        private static TransformReviewDecisionList CreateTransformReviewDecisionList(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            string scopeKind,
            string scopeKey)
        {
            var sourceIterationId = index.SourceIterationId;
            var activeReview = index.DecisionState?.ConsumedByIterationId is null;
            var decisions = activeReview
                ? index.DecisionState?.Decisions ?? []
                : [];
            decisions = [.. decisions.Where(decision =>
                !IsValidationReviewScope(decision.ScopeKind)
                || TryResolveCurrentReviewDecisionScope(
                    index,
                    findings,
                    decision,
                    out _))];
            if (scopeKind is not null || scopeKey is not null) {
                var selectedKeys = ResolveTransformReviewDecisionKeys(index, findings, scopeKind, scopeKey);
                decisions = [.. decisions.Where(decision =>
                    selectedKeys.Contains((decision.ScopeKind, decision.ScopeKey)))];
            }
            var requestedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var requestedLocations = new HashSet<string>(StringComparer.Ordinal);
            var resolvedRequestedScopes = new Dictionary<(string ScopeKind, string ScopeKey), ResolvedReviewDecisionScope>();
            int requestedChangesCount = 0;
            foreach (var decision in decisions.Where(decision =>
                decision.Decision is TransformReviewDecisionKinds.ChangesRequested)) {
                var resolved = ResolveReviewDecisionScope(
                    index,
                    findings,
                    decision.ScopeKind,
                    decision.ScopeKey);
                resolvedRequestedScopes[(decision.ScopeKind, decision.ScopeKey)] = resolved;
                requestedChangesCount++;
                requestedTargets.UnionWith(resolved.TargetIds);
                foreach (var context in resolved.PromptContexts.Values) {
                    requestedLocations.UnionWith(context.Locations.Select(location => location.Key));
                }
            }
            return new TransformReviewDecisionList(
                "review.decisions",
                index.TransformId,
                index.TransformName,
                index.LastEventSequence,
                sourceIterationId,
                index.ReviewRevision,
                findings?.FindingsRevision ?? CreateTransformReviewFindingsRevision(null, []),
                activeReview && index.DecisionsEnabled,
                index.DecisionState?.DecisionRevision ?? 0,
                requestedChangesCount,
                requestedLocations.Count,
                [.. requestedTargets.OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)],
                [.. decisions.Select(decision => {
                    var summary = ResolveTransformReviewScopeSummary(
                        index,
                        findings,
                        decision.ScopeKind,
                        decision.ScopeKey);
                    var requestedScope = resolvedRequestedScopes
                        .GetValueOrDefault((decision.ScopeKind, decision.ScopeKey));
                    var resolved = requestedScope
                        ?? ResolveReviewDecisionScope(
                            index,
                            findings,
                            decision.ScopeKind,
                            decision.ScopeKey,
                            includeApplications: false);
                    return new TransformReviewDecisionView(
                        decision.ScopeKind,
                        decision.ScopeKey,
                        summary.Label,
                        summary.LocationCount,
                        requestedScope?.TargetIds ?? [],
                        [.. resolved.ParentKeys.Select(parent =>
                            new TransformReviewDecisionScopeReference(
                                parent.ScopeKind,
                                parent.ScopeKey))],
                        [.. (requestedScope?.Locations ?? [])
                            .DistinctBy(location => (location.TargetId, location.File))
                            .Select(location => new TransformReviewDecisionFile(
                                location.TargetId,
                                location.File))],
                        decision.Decision,
                        decision.Feedback);
                })]);
        }

        /// <summary>
        /// Selects the next iteration targets from active requested review changes.
        /// </summary>
        internal TransformReviewIterationSelection GetTransformReviewIterationSelection(
            string idOrName,
            TransformReviewIterationRequest request = null)
        {
            var decisions = GetTransformReviewDecisions(idOrName);
            _ = TransformIterationContextKinds.Normalize(request?.InitialContextKinds);
            var selected = ResolveSelectedReviewFeedback(
                decisions,
                request?.SourceIterationId,
                request?.ReviewRevision,
                request?.FindingsRevision,
                request?.ExpectedDecisionRevision,
                request?.SelectedScopeKeys);
            var transform = GetTransform(idOrName);
            var availableTargetIds = ResolveCurrentIterationCatalogTargetIds(transform);
            var requiredTargetIds = selected
                .SelectMany(decision => decision.TargetIds)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unavailableRequiredTargetIds = requiredTargetIds
                .Where(targetId => !availableTargetIds.Contains(targetId, StringComparer.OrdinalIgnoreCase))
                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unavailableRequiredTargetIds.Count > 0) {
                throw new InvalidOperationException(
                    $"Selected feedback requires target(s) not present in the current target catalog: {string.Join(", ", unavailableRequiredTargetIds.Select(targetId => $"`{targetId}`"))}.");
            }
            var selectedTargetIds = request is null
                ? requiredTargetIds.ToHashSet(StringComparer.OrdinalIgnoreCase)
                : (request.SelectedTargetIds ?? [])
                .Select(targetId => targetId.TrimToNull())
                .Where(targetId => targetId is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknownTargetIds = selectedTargetIds
                .Where(targetId => !availableTargetIds.Contains(targetId, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unknownTargetIds.Count > 0) {
                throw new ArgumentException(
                    $"Review feedback target(s) were not found: {string.Join(", ", unknownTargetIds.Select(targetId => $"`{targetId}`"))}.",
                    nameof(request));
            }
            var omittedRequiredTargetIds = requiredTargetIds
                .Where(targetId => !selectedTargetIds.Contains(targetId))
                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (omittedRequiredTargetIds.Count > 0) {
                throw new ArgumentException(
                    $"Selected targets omit target(s) required by feedback: {string.Join(", ", omittedRequiredTargetIds.Select(targetId => $"`{targetId}`"))}.",
                    nameof(request));
            }
            var targetIds = availableTargetIds
                .Where(selectedTargetIds.Contains)
                .ToList();
            var applicable = selected
                .Where(decision => decision.TargetIds.Any(selectedTargetIds.Contains))
                .ToList();
            if (applicable.Count == 0 || targetIds.Count == 0) {
                throw new InvalidOperationException(
                    "No active requested review changes are selected for another transform iteration.");
            }
            return new TransformReviewIterationSelection(
                decisions.TransformId,
                decisions.TransformName,
                applicable.Count,
                applicable.Sum(decision => decision.LocationCount),
                targetIds);
        }

        /// <summary>
        /// Previews a catalog selector after validating the current review feedback selection.
        /// </summary>
        internal TransformIterationTargetSelectorResolution ResolveTransformReviewTargetSelector(
            string idOrName,
            TransformReviewTargetSelectorRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var decisions = GetTransformReviewDecisions(idOrName);
            _ = ResolveSelectedReviewFeedback(
                decisions,
                request.SourceIterationId,
                request.ReviewRevision,
                request.FindingsRevision,
                request.ExpectedDecisionRevision,
                request.SelectedScopeKeys);
            return ResolveTransformIterationTargetSelector(idOrName, request.TargetSelector);
        }

        /// <summary>
        /// Resolves a target filter against the executable catalog without requiring a review.
        /// </summary>
        internal TransformIterationTargetSelectorResolution ResolveTransformIterationTargetSelector(
            string idOrName,
            string targetSelector)
        {
            var transform = GetTransform(idOrName);
            var availableTargetIds = ResolveCurrentIterationCatalogTargetIds(transform);
            var targetIds = ResolveIterationTargetSelector(
                transform,
                availableTargetIds,
                targetSelector);
            return new TransformIterationTargetSelectorResolution(
                targetSelector.Trim(),
                availableTargetIds.Count,
                [.. availableTargetIds.Where(targetIds.Contains)]);
        }

        /// <summary>
        /// Returns current executable catalog targets for Run and Review iteration configuration.
        /// </summary>
        internal TransformIterationTargetCatalogSnapshot GetTransformIterationTargetCatalog(string idOrName)
        {
            var targetIds = ResolveCurrentIterationCatalogTargetIds(GetTransform(idOrName));
            return new TransformIterationTargetCatalogSnapshot(targetIds.Count, targetIds);
        }

        /// <summary>
        /// Resolves all targets from the current catalog using the same execution preflight path.
        /// </summary>
        private IReadOnlyList<string> ResolveCurrentIterationCatalogTargetIds(Transform transform)
        {
            var resolution = ResolveIterationTargetsWithDiagnostics(transform, "all");
            var blocking = resolution.Diagnostics.FirstOrDefault(diagnostic =>
                string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
            if (blocking is not null) {
                throw new InvalidOperationException(blocking.Message);
            }
            return [.. resolution.Targets
                .Select(target => target.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Validates revision-bound feedback package selection.
        /// </summary>
        private static IReadOnlyList<TransformReviewDecisionView> ResolveSelectedReviewFeedback(
            TransformReviewDecisionList decisions,
            long? sourceIterationId,
            string reviewRevision,
            string findingsRevision,
            int? expectedDecisionRevision,
            IReadOnlyList<string> selectedScopeKeys)
        {
            if (sourceIterationId is not null
                && (decisions.SourceIterationId != sourceIterationId
                    || !string.Equals(decisions.ReviewRevision, reviewRevision, StringComparison.Ordinal)
                    || !string.Equals(decisions.FindingsRevision, findingsRevision, StringComparison.Ordinal)
                    || decisions.DecisionRevision != expectedDecisionRevision)) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.SelectionChanged,
                    ReviewSelectionChangedMessage);
            }
            var requested = decisions.Decisions
                .Where(decision => decision.Decision is TransformReviewDecisionKinds.ChangesRequested)
                .ToList();
            var selectedKeys = selectedScopeKeys is null
                ? requested.Select(decision => decision.ScopeKey).ToHashSet(StringComparer.Ordinal)
                : selectedScopeKeys
                    .Select(key => key.TrimToNull())
                    .Where(key => key is not null)
                    .ToHashSet(StringComparer.Ordinal);
            var unknownKeys = selectedKeys
                .Where(key => requested.All(decision => !string.Equals(decision.ScopeKey, key, StringComparison.Ordinal)))
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
            if (unknownKeys.Count > 0) {
                throw new ArgumentException(
                    $"Review feedback scope(s) were not found: {string.Join(", ", unknownKeys.Select(key => $"`{key}`"))}.",
                    nameof(selectedScopeKeys));
            }
            return [.. requested.Where(decision => selectedKeys.Contains(decision.ScopeKey))];
        }

        /// <summary>
        /// Resolves one Compose selector within the current executable catalog.
        /// </summary>
        private HashSet<string> ResolveIterationTargetSelector(
            Transform transform,
            IReadOnlyList<string> availableTargetIds,
            string targetSelector)
        {
            if (string.IsNullOrWhiteSpace(targetSelector)) {
                throw new TransformReviewRequestException(
                    TransformReviewErrorCodes.TargetSelectorInvalid,
                    "Target selector cannot be empty.",
                    nameof(targetSelector));
            }
            var resolution = ResolveIterationTargetsWithDiagnostics(transform, targetSelector);
            var blocking = resolution.Diagnostics.FirstOrDefault(diagnostic =>
                string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
            if (blocking is not null) {
                if (string.Equals(blocking.Code, "no-targets-matched", StringComparison.Ordinal)) {
                    return [];
                }
                throw new TransformReviewRequestException(
                    targetSelector.TrimStart().StartsWith("regex:", StringComparison.OrdinalIgnoreCase)
                        ? TransformReviewErrorCodes.TargetSelectorInvalidRegex
                        : TransformReviewErrorCodes.TargetSelectorInvalid,
                    blocking.Message,
                    nameof(targetSelector));
            }
            var available = availableTargetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return resolution.Targets
                .Select(target => target.Id)
                .Where(available.Contains)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Runs the next iteration using active requested review changes.
        /// </summary>
        internal async Task<TransformIterationResult> RunTransformReviewIterationAsync(
            string idOrName,
            TransformReviewIterationRequest request = null,
            string guidance = null,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            var selection = GetTransformReviewIterationSelection(idOrName, request);
            return await RunTransformTargetsAsync(
                idOrName,
                selection.TargetIds,
                guidance: guidance,
                acceptCriteria: true,
                reviewRequest: request,
                agentOptions: agentOptions,
                onIterationStarted: onIterationStarted,
                logger: logger,
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Loads the display summary for one canonical review scope.
        /// </summary>
        internal TransformReviewScopeSummary GetTransformReviewScopeSummary(
            string idOrName,
            string scopeKey)
        {
            var scopeKind = TransformReviewKeys.Decode(scopeKey).Kind;
            return
            ResolveTransformReviewScopeSummary(
                GetTransformReviewIndex(idOrName),
                IsValidationReviewScope(scopeKind)
                    ? GetTransformReviewFindings(idOrName)
                    : null,
                scopeKind,
                scopeKey);
        }

        /// <summary>
        /// Resolves the selected scope and descendant decision keys.
        /// </summary>
        private static HashSet<(string ScopeKind, string ScopeKey)> ResolveTransformReviewDecisionKeys(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            string scopeKind,
            string scopeKey)
        {
            scopeKind = scopeKind.TrimToNull()
                ?? throw new ArgumentException("Review scope kind is required.", nameof(scopeKind));
            scopeKey = scopeKey.TrimToNull()
                ?? throw new ArgumentException("Review scope key is required.", nameof(scopeKey));
            var resolved = ResolveReviewDecisionScope(
                index,
                findings,
                scopeKind,
                scopeKey);
            return new HashSet<(string ScopeKind, string ScopeKey)>(resolved.Descendants) {
                (scopeKind, scopeKey)
            };
        }

        /// <summary>
        /// Resolves one scope's display label and location count.
        /// </summary>
        private static TransformReviewScopeSummary ResolveTransformReviewScopeSummary(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            string scopeKind,
            string scopeKey)
        {
            if (scopeKind is TransformReviewKeys.GroupKind
                && index.Groups.TryGetValue(scopeKey, out var group)) {
                var resolved = ResolveReviewDecisionScope(
                    index,
                    findings,
                    scopeKind,
                    scopeKey);
                return new TransformReviewScopeSummary(
                    group.Label,
                    resolved.Locations.Count);
            }
            if (scopeKind is TransformReviewKeys.ChangeKind
                && index.Changes.TryGetValue(scopeKey, out var change)) {
                return new TransformReviewScopeSummary(change.Label, change.LocationKeys.Count);
            }
            if (scopeKind is TransformReviewKeys.ChangeFileKind) {
                var resolved = ResolveReviewDecisionScope(
                    index,
                    findings,
                    scopeKind,
                    scopeKey);
                var decoded = TransformReviewKeys.Decode(scopeKey);
                if (decoded.Components.Count == 3) {
                    return new TransformReviewScopeSummary(
                        decoded.Components[2],
                        resolved.Locations.Count);
                }
            }
            if (scopeKind is TransformReviewKeys.LocationKind
                && index.Locations.TryGetValue(scopeKey, out var location)) {
                return new TransformReviewScopeSummary(
                    location.Line > 0 ? $"{location.File}:{location.Line}" : location.File,
                    1);
            }
            if (scopeKind is TransformReviewKeys.ValidationKind) {
                var validation = findings?.Validations.SingleOrDefault(candidate =>
                    string.Equals(candidate.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (validation is not null) {
                    return new TransformReviewScopeSummary(
                        $"Validation {validation.ValidationId}",
                        0);
                }
            }
            if (scopeKind is TransformReviewKeys.ValidationGroupKind) {
                var match = findings?.Validations
                    .SelectMany(validation => validation.Groups.Select(group =>
                        (Validation: validation, Group: group)))
                    .SingleOrDefault(candidate =>
                        string.Equals(candidate.Group.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (match?.Group is not null) {
                    return new TransformReviewScopeSummary(
                        $"Validation {match.Value.Validation.ValidationId} · {match.Value.Group.Label}",
                        0);
                }
            }
            if (scopeKind is TransformReviewKeys.ValidationTargetKind) {
                var match = findings?.Validations
                    .SelectMany(validation => validation.Targets.Select(target =>
                        (Validation: validation, Target: target)))
                    .SingleOrDefault(candidate =>
                        string.Equals(candidate.Target.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (match?.Target is not null) {
                    return new TransformReviewScopeSummary(
                        $"Validation {match.Value.Validation.ValidationId} · {match.Value.Target.TargetId}",
                        0);
                }
            }
            throw new KeyNotFoundException($"Review {scopeKind} `{scopeKey}` was not found.");
        }

        /// <summary>
        /// Saves one explicit review decision against the exact current review projection.
        /// </summary>
        internal TransformReviewState SaveTransformReviewDecision(
            string idOrName,
            TransformReviewDecisionRequest request)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var transform = GetTransform(idOrName);
            var normalized = NormalizeReviewDecisionRequest(request);
            var index = GetTransformReviewIndex(transform.Id);
            var existing = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadReviewState(transform, normalized.SourceIterationId);
            if (existing?.ConsumedByIterationId is long consumedByIterationId) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.Consumed,
                    $"Review feedback was already consumed by iteration `{consumedByIterationId}`.");
            }
            var findings = IsValidationReviewScope(normalized.ScopeKind)
                ? GetTransformReviewFindings(transform.Id)
                : null;
            ValidateReviewDecisionRevision(index, findings, normalized);
            if (IsValidationReviewScope(normalized.ScopeKind)
                && normalized.Decision is not TransformReviewDecisionKinds.ChangesRequested) {
                throw new ArgumentException(
                    "Validation findings support requested feedback only.",
                    nameof(request));
            }
            var scope = ResolveReviewDecisionScope(
                index,
                findings,
                normalized.ScopeKind,
                normalized.ScopeKey);
            var scopeRevision = CreateReviewDecisionScopeRevision(
                index,
                findings,
                scope);
            var staleDecisions = findings is null
                ? []
                : existing?.Decisions
                    .Where(decision =>
                        IsValidationReviewScope(decision.ScopeKind)
                        && !TryResolveCurrentReviewDecisionScope(
                            index,
                            findings,
                            decision,
                            out _))
                    .Select(decision => (decision.ScopeKind, decision.ScopeKey))
                    .ToList()
                    ?? [];
            return TransformDatabase.Open(transform.DatabaseFilePath)
                .SaveReviewDecision(
                    transform,
                    normalized,
                    scope.ParentKeys,
                    scope.Descendants,
                    staleDecisions,
                    scopeRevision);
        }

        /// <summary>
        /// Persists exact unchanged portable review decisions after an iteration reaches a terminal state.
        /// </summary>
        private void CarryForwardReviewDecisions(Transform transform)
        {
            if (TransformQueueStateSemantics.ResolveRootState(transform?.QueueState)
                is not ("completed" or "failed" or "canceled" or "blocked")
                || transform.QueueState.Cancellation is TransformCancellation.SkipReview) {
                return;
            }
            var index = GetTransformReviewIndex(transform.Id);
            if (index?.SourceIterationId is not long sourceIterationId) {
                return;
            }
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            if (database.LoadReviewState(transform, sourceIterationId) is not null) {
                return;
            }
            var priorReview = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadReviewConsumedByIteration(transform, sourceIterationId);
            if (priorReview is null) {
                return;
            }
            var findings = priorReview.Decisions.Any(decision =>
                IsValidationReviewScope(decision.ScopeKind))
                    ? GetTransformReviewFindings(transform.Id)
                    : null;
            var decisions = new List<TransformReviewDecision>();
            foreach (var decision in priorReview.Decisions.Where(decision =>
                IsPortableReviewScopeRevision(decision.ScopeRevision))) {
                if (!TryResolveCurrentReviewDecisionScope(
                    index,
                    findings,
                    decision,
                    out _)) {
                    continue;
                }
                decisions.Add(decision);
            }
            database.CarryForwardReviewDecisions(
                transform,
                sourceIterationId,
                index.ReviewRevision,
                decisions);
        }

        /// <summary>
        /// Creates the appropriate content identity for any review decision scope.
        /// </summary>
        private static string CreateReviewDecisionScopeRevision(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            ResolvedReviewDecisionScope scope) =>
            IsValidationReviewScope(scope.ScopeKind)
                ? CreateValidationReviewScopeRevision(findings, scope)
                : CreateReviewScopeRevision(index, scope);

        /// <summary>
        /// Creates a stable identity for the exact normalized content covered by one review scope.
        /// </summary>
        private static string CreateReviewScopeRevision(
            TransformReviewIndex index,
            ResolvedReviewDecisionScope scope)
        {
            var locationKeys = new string[scope.Locations.Count];
            for (var position = 0; position < scope.Locations.Count; position++) {
                locationKeys[position] = scope.Locations[position].Key;
            }
            return CreateReviewScopeRevision(
                index,
                scope.ScopeKind,
                scope.ScopeKey,
                locationKeys);
        }

        /// <summary>
        /// Creates a portable content identity or an iteration-bound identity for ambiguous members.
        /// </summary>
        internal static string CreateReviewScopeRevision(
            TransformReviewIndex index,
            string scopeKind,
            string scopeKey,
            IReadOnlyList<string> scopeLocationKeys)
        {
            var locationKeys = (scopeLocationKeys ?? [])
                .Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
            foreach (var key in locationKeys) {
                if (index.Locations.TryGetValue(key, out var location)
                    && EditClassifier.IsAmbiguousEditKey(location.EditKey)) {
                    return IterationBoundReviewScopeRevisionPrefix + HashUtils.GetSha256Digest(
                        JsonSerializer.Serialize(new {
                            index.ReviewRevision,
                            ScopeKind = scopeKind,
                            ScopeKey = scopeKey,
                            LocationKeys = locationKeys
                        }, Settings.DefaultSerializerOptions));
                }
            }
            var changes = index.Changes.Values
                .Where(change => change.LocationKeys.Any(locationKeys.Contains))
                .OrderBy(change => change.Key, StringComparer.Ordinal)
                .Select(change => new {
                    change.Key,
                    change.EditGroupId,
                    change.ShapeName,
                    change.Removed,
                    change.Added,
                    LocationKeys = change.LocationKeys
                        .Where(locationKeys.Contains)
                        .OrderBy(key => key, StringComparer.Ordinal)
                        .ToList()
                })
                .ToList();
            var identity = new {
                ScopeKind = scopeKind,
                ScopeKey = scopeKey,
                Changes = changes,
                Issues = index.Issues.Values
                    .Where(issue => locationKeys.Contains(issue.LocationKey))
                    .OrderBy(issue => issue.LocationKey, StringComparer.Ordinal)
                    .ThenBy(issue => issue.IssueId, StringComparer.Ordinal)
                    .ThenBy(issue => issue.Code, StringComparer.Ordinal)
                    .Select(issue => new {
                        issue.LocationKey,
                        issue.IssueId,
                        issue.Code,
                        issue.Status
                    })
                    .ToList(),
                Patterns = index.Patterns.Values
                    .Where(pattern => locationKeys.Contains(pattern.LocationKey))
                    .OrderBy(pattern => pattern.LocationKey, StringComparer.Ordinal)
                    .ThenBy(pattern => pattern.PatternId, StringComparer.Ordinal)
                    .Select(pattern => new {
                        pattern.LocationKey,
                        pattern.PatternId,
                        pattern.Title,
                        pattern.Description,
                        pattern.Role,
                        pattern.Status
                    })
                    .ToList()
            };
            return HashUtils.GetSha256Digest(
                JsonSerializer.Serialize(identity, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Returns whether a scope revision can identify unchanged code in a later iteration.
        /// </summary>
        internal static bool IsPortableReviewScopeRevision(string scopeRevision) =>
            !string.IsNullOrWhiteSpace(scopeRevision)
            && !scopeRevision.StartsWith(
                IterationBoundReviewScopeRevisionPrefix,
                StringComparison.Ordinal);

        /// <summary>
        /// Creates a portable identity for exact validation evidence membership and content.
        /// </summary>
        private static string CreateValidationReviewScopeRevision(
            TransformReviewFindingTree findings,
            ResolvedReviewDecisionScope scope)
        {
            ArgumentNullException.ThrowIfNull(findings);
            ArgumentNullException.ThrowIfNull(scope);
            var decoded = TransformReviewKeys.Decode(scope.ScopeKey);
            var validationId = decoded.Components.FirstOrDefault()
                ?? throw new KeyNotFoundException(
                    $"Review {scope.ScopeKind} `{scope.ScopeKey}` was not found.");
            var validation = findings.Validations.SingleOrDefault(candidate =>
                string.Equals(
                    candidate.ValidationId,
                    validationId,
                    StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException(
                    $"Review {scope.ScopeKind} `{scope.ScopeKey}` was not found.");
            var targets = validation.Targets
                .Where(target => scope.TargetIds.Contains(
                    target.TargetId,
                    StringComparer.OrdinalIgnoreCase))
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .Select(target => new {
                    target.TargetId,
                    target.ContentRevision
                })
                .ToList();
            return HashUtils.GetSha256Digest(
                JsonSerializer.Serialize(new {
                    scope.ScopeKind,
                    scope.ScopeKey,
                    Targets = targets
                }, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Clears one explicit review decision.
        /// </summary>
        internal TransformReviewState ClearTransformReviewDecision(
            string idOrName,
            TransformReviewDecisionClearRequest request)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var transform = GetTransform(idOrName);
            var index = GetTransformReviewIndex(transform.Id);
            var existing = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadReviewState(transform, request.SourceIterationId)
                ?? throw new InvalidOperationException("Review has no persisted decisions.");
            var normalized = NormalizeReviewDecisionRequest(new TransformReviewDecisionRequest {
                SourceIterationId = request.SourceIterationId,
                ReviewRevision = request.ReviewRevision,
                FindingsRevision = request.FindingsRevision,
                ExpectedDecisionRevision = request.ExpectedDecisionRevision,
                ScopeKey = request.ScopeKey,
                Decision = TransformReviewDecisionKinds.Approved
            });
            var findings = IsValidationReviewScope(normalized.ScopeKind)
                ? GetTransformReviewFindings(transform.Id)
                : null;
            ValidateReviewDecisionRevision(index, findings, normalized);
            ResolveReviewDecisionScope(
                index,
                findings,
                normalized.ScopeKind,
                normalized.ScopeKey);
            return TransformDatabase.Open(transform.DatabaseFilePath)
                .ClearReviewDecisions(
                    transform,
                    normalized.SourceIterationId,
                    normalized.ReviewRevision,
                    normalized.ExpectedDecisionRevision,
                    normalized.ScopeKind,
                    normalized.ScopeKey);
        }

        /// <summary>
        /// Clears every explicit decision.
        /// </summary>
        internal TransformReviewState ClearAllTransformReviewDecisions(
            string idOrName,
            TransformReviewDecisionClearRequest request)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var transform = GetTransform(idOrName);
            var index = GetTransformReviewIndex(transform.Id);
            var findings = GetTransformReviewFindings(transform.Id);
            ValidateReviewDecisionRevision(index, findings, new TransformReviewDecisionRequest {
                SourceIterationId = request.SourceIterationId,
                ReviewRevision = request.ReviewRevision,
                FindingsRevision = request.FindingsRevision
            });
            return TransformDatabase.Open(transform.DatabaseFilePath)
                .ClearReviewDecisions(
                    transform,
                    request.SourceIterationId,
                    request.ReviewRevision,
                    request.ExpectedDecisionRevision);
        }

        /// <summary>
        /// Normalizes and validates one persisted review decision request.
        /// </summary>
        private static TransformReviewDecisionRequest NormalizeReviewDecisionRequest(
            TransformReviewDecisionRequest request)
        {
            if (request.SourceIterationId <= 0) {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    "Review source iteration id must be greater than zero.");
            }
            var reviewRevision = request.ReviewRevision.TrimToNull()
                ?? throw new ArgumentException("Review revision is required.", nameof(request));
            var scopeKey = request.ScopeKey.TrimToNull()
                ?? throw new ArgumentException("Review scope key is required.", nameof(request));
            var scopeKind = TransformReviewKeys.Decode(scopeKey).Kind;
            if (scopeKind is not (
                TransformReviewKeys.GroupKind
                or TransformReviewKeys.ChangeKind
                or TransformReviewKeys.ChangeFileKind
                or TransformReviewKeys.LocationKind
                or TransformReviewKeys.ValidationKind
                or TransformReviewKeys.ValidationGroupKind
                or TransformReviewKeys.ValidationTargetKind)) {
                throw new ArgumentException($"Unsupported review scope `{scopeKind}`.", nameof(request));
            }
            var decision = request.Decision.TrimToNull()?.ToLowerInvariant()
                ?? throw new ArgumentException("Review decision is required.", nameof(request));
            if (decision is not (
                TransformReviewDecisionKinds.Approved
                or TransformReviewDecisionKinds.ChangesRequested)) {
                throw new ArgumentException($"Unsupported review decision `{decision}`.", nameof(request));
            }
            var feedback = request.Feedback.TrimToNull();
            if (feedback is not null) {
                feedback = StringUtils.NormalizeLineEndings(feedback).Trim();
            }
            if (decision is TransformReviewDecisionKinds.ChangesRequested && feedback is null) {
                throw new ArgumentException("Changes-requested decisions require feedback.", nameof(request));
            }
            if (decision is TransformReviewDecisionKinds.Approved) {
                feedback = null;
            }
            InputValidation.ValidateTextArgument(feedback, "Review feedback");
            var findingsRevision = request.FindingsRevision.TrimToNull();
            if (IsValidationReviewScope(scopeKind) && findingsRevision is null) {
                throw new ArgumentException(
                    "Validation finding revision is required.",
                    nameof(request));
            }
            return request with {
                ReviewRevision = reviewRevision,
                FindingsRevision = findingsRevision,
                ScopeKey = scopeKey,
                Decision = decision,
                Feedback = feedback
            };
        }

        /// <summary>
        /// Returns whether one scope is owned by review findings rather than the code-change hierarchy.
        /// </summary>
        private static bool IsValidationReviewScope(string scopeKind) =>
            scopeKind is TransformReviewKeys.ValidationKind
                or TransformReviewKeys.ValidationGroupKind
                or TransformReviewKeys.ValidationTargetKind;

        /// <summary>
        /// Verifies the decision targets the current terminal iteration and review revision.
        /// </summary>
        private static void ValidateReviewDecisionRevision(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            TransformReviewDecisionRequest request)
        {
            if (index.SourceIterationId != request.SourceIterationId) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.SourceChanged,
                    $"Review source iteration changed from `{request.SourceIterationId}` to `{index.SourceIterationId?.ToString() ?? "none"}`.");
            }
            var validatesAll = string.IsNullOrWhiteSpace(request.ScopeKind);
            if ((validatesAll || !IsValidationReviewScope(request.ScopeKind))
                && !string.Equals(index.ReviewRevision, request.ReviewRevision, StringComparison.Ordinal)) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.ProjectionChanged,
                    "Review projection changed. Reload review before saving feedback.");
            }
            if ((validatesAll || IsValidationReviewScope(request.ScopeKind))
                && !string.Equals(
                    findings?.FindingsRevision,
                    request.FindingsRevision,
                    StringComparison.Ordinal)) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.FindingsProjectionChanged,
                    "Validation findings changed. Reload review before saving feedback.");
            }
        }

        /// <summary>
        /// Shared empty prompt context for hierarchy-only decision projections.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, ResolvedReviewPromptContext>
            emptyReviewPromptContexts =
                new Dictionary<string, ResolvedReviewPromptContext>(
                    StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves one decision and verifies that its exact current scope content is unchanged.
        /// </summary>
        private static bool TryResolveCurrentReviewDecisionScope(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            TransformReviewDecision decision,
            out ResolvedReviewDecisionScope scope)
        {
            try {
                scope = ResolveReviewDecisionScope(
                    index,
                    findings,
                    decision.ScopeKind,
                    decision.ScopeKey,
                    includeApplications: true);
                return string.Equals(
                    decision.ScopeRevision,
                    CreateReviewDecisionScopeRevision(index, findings, scope),
                    StringComparison.Ordinal);
            }
            catch (KeyNotFoundException) {
                scope = null;
                return false;
            }
        }

        /// <summary>
        /// Resolves one canonical review or validation-finding scope.
        /// </summary>
        private static ResolvedReviewDecisionScope ResolveReviewDecisionScope(
            TransformReviewIndex index,
            TransformReviewFindingTree findings,
            string scopeKind,
            string scopeKey,
            bool includeApplications = true)
        {
            if (IsValidationReviewScope(scopeKind)) {
                return ResolveValidationReviewDecisionScope(
                    findings,
                    scopeKind,
                    scopeKey,
                    includeApplications);
            }
            IReadOnlyList<(string ScopeKind, string ScopeKey)> GroupAncestors(
                TransformReviewGroup group)
            {
                var ancestors = new List<(string ScopeKind, string ScopeKey)>();
                var visited = new HashSet<string>(StringComparer.Ordinal);
                var parentKey = group.ParentKey;
                while (!string.IsNullOrWhiteSpace(parentKey)) {
                    if (!visited.Add(parentKey)) {
                        throw new InvalidDataException(
                            $"Review group ancestor cycle includes `{parentKey}`.");
                    }
                    if (!index.Groups.TryGetValue(parentKey, out var parent)) {
                        throw new KeyNotFoundException(
                            $"Review group parent `{parentKey}` was not found.");
                    }
                    ancestors.Add((TransformReviewKeys.GroupKind, parentKey));
                    parentKey = parent.ParentKey;
                }
                return ancestors;
            }
            IReadOnlyList<string> GroupSubtreeKeys(TransformReviewGroup root)
            {
                var result = new List<string>();
                var visited = new HashSet<string>(StringComparer.Ordinal);
                void Visit(string key)
                {
                    if (!visited.Add(key)) {
                        throw new InvalidDataException($"Review group cycle includes `{key}`.");
                    }
                    var group = index.Groups.TryGetValue(key, out var value)
                        ? value
                        : throw new KeyNotFoundException($"Review group `{key}` was not found.");
                    result.Add(key);
                    foreach (var childKey in group.ChildGroupKeys) Visit(childKey);
                }
                Visit(root.Key);
                return result;
            }
            TransformReviewGroup OwningGroup(string changeKey) =>
                index.Groups.Values.SingleOrDefault(group =>
                    group.ChangeKeys.Contains(changeKey, StringComparer.Ordinal))
                ?? throw new KeyNotFoundException(
                    $"Review change `{changeKey}` has no owning group.");
            IReadOnlyList<(string ScopeKey, IReadOnlyList<TransformReviewLocation> Locations)> ChangeFiles(
                TransformReviewChange change) =>
                [.. change.LocationKeys
                    .Select(locationKey => index.Locations[locationKey])
                    .GroupBy(
                        location => CreateReviewFileKey(location.TargetId, location.File),
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group => {
                        var locations = group.ToList();
                        var representative = locations[0];
                        return (
                            TransformReviewKeys.EncodeChangeFile(
                                change.Key,
                                representative.TargetId,
                                representative.File),
                            (IReadOnlyList<TransformReviewLocation>)locations);
                    })];
            if (scopeKind is TransformReviewKeys.GroupKind) {
                if (!index.Groups.TryGetValue(scopeKey, out var group)) {
                    throw new KeyNotFoundException($"Review group `{scopeKey}` was not found.");
                }
                var subtreeKeys = GroupSubtreeKeys(group);
                var subtreeGroups = subtreeKeys.Select(key => index.Groups[key]).ToList();
                var changes = subtreeGroups
                    .SelectMany(item => item.ChangeKeys)
                    .Distinct(StringComparer.Ordinal)
                    .Select(changeKey => index.Changes[changeKey])
                    .ToList();
                var locationKeys = changes
                    .SelectMany(change => change.LocationKeys)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var fileKeys = changes
                    .SelectMany(change => ChangeFiles(change).Select(file => file.ScopeKey))
                    .ToList();
                var locations = includeApplications
                    ? locationKeys.Select(locationKey => index.Locations[locationKey]).ToList()
                    : [];
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: GroupAncestors(group),
                    Descendants: includeApplications
                        ? [
                            .. subtreeKeys.Skip(1).Select(key =>
                                (TransformReviewKeys.GroupKind, key)),
                            .. changes.Select(change =>
                                (TransformReviewKeys.ChangeKind, change.Key)),
                            .. fileKeys.Select(fileKey =>
                                (TransformReviewKeys.ChangeFileKind, fileKey)),
                            .. locationKeys.Select(locationKey =>
                                (TransformReviewKeys.LocationKind, locationKey))
                        ]
                        : [],
                    Locations: locations,
                    PromptContexts: includeApplications
                        ? BuildReviewPromptContexts(locations)
                        : emptyReviewPromptContexts);
            }
            if (scopeKind is TransformReviewKeys.ChangeKind) {
                if (!index.Changes.TryGetValue(scopeKey, out var change)) {
                    throw new KeyNotFoundException($"Review change `{scopeKey}` was not found.");
                }
                var group = OwningGroup(scopeKey);
                var fileKeys = ChangeFiles(change).Select(file => file.ScopeKey).ToList();
                IReadOnlyList<TransformReviewLocation> locations = includeApplications
                    ? change.LocationKeys
                        .Select(locationKey => index.Locations[locationKey])
                        .ToList()
                    : [];
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: [
                        (TransformReviewKeys.GroupKind, group.Key),
                        .. GroupAncestors(group)
                    ],
                    Descendants: includeApplications
                        ? [
                            .. fileKeys.Select(fileKey =>
                                (TransformReviewKeys.ChangeFileKind, fileKey)),
                            .. change.LocationKeys.Select(locationKey =>
                                (TransformReviewKeys.LocationKind, locationKey))
                        ]
                        : [],
                    Locations: locations,
                    PromptContexts: includeApplications
                        ? BuildReviewPromptContexts(locations)
                        : emptyReviewPromptContexts);
            }
            if (scopeKind is TransformReviewKeys.ChangeFileKind) {
                var decoded = TransformReviewKeys.Decode(scopeKey);
                if (decoded.Components.Count != 3
                    || !index.Changes.TryGetValue(decoded.Components[0], out var change)) {
                    throw new KeyNotFoundException($"Review file `{scopeKey}` was not found.");
                }
                var (ScopeKey, Locations) = ChangeFiles(change).SingleOrDefault(candidate =>
                    string.Equals(candidate.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (Locations is null) {
                    throw new KeyNotFoundException($"Review file `{scopeKey}` was not found.");
                }
                var group = OwningGroup(change.Key);
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: [
                        (TransformReviewKeys.GroupKind, group.Key),
                        .. GroupAncestors(group),
                        (TransformReviewKeys.ChangeKind, change.Key)
                    ],
                    Descendants: includeApplications
                        ? [.. Locations.Select(location =>
                            (TransformReviewKeys.LocationKind, location.Key))]
                        : [],
                    Locations: includeApplications ? Locations : [],
                    PromptContexts: includeApplications
                        ? BuildReviewPromptContexts(Locations)
                        : emptyReviewPromptContexts);
            }
            var owningChange = index.Changes.Values.SingleOrDefault(change =>
                change.LocationKeys.Contains(scopeKey, StringComparer.Ordinal));
            var owningGroup = owningChange is null ? null : OwningGroup(owningChange.Key);
            if (owningChange is null
                || owningGroup is null
                || !index.Locations.TryGetValue(scopeKey, out var location)) {
                throw new KeyNotFoundException($"Review location `{scopeKey}` was not found.");
            }
            return new ResolvedReviewDecisionScope(
                scopeKind,
                scopeKey,
                ParentKeys: [
                    (TransformReviewKeys.GroupKind, owningGroup.Key),
                    .. GroupAncestors(owningGroup),
                    (TransformReviewKeys.ChangeKind, owningChange.Key),
                    (TransformReviewKeys.ChangeFileKind, ChangeFiles(owningChange)
                        .Single(file => file.Locations.Any(candidate =>
                            string.Equals(candidate.Key, scopeKey, StringComparison.Ordinal)))
                        .ScopeKey)
                ],
                Descendants: [],
                Locations: includeApplications ? [location] : [],
                PromptContexts: includeApplications
                    ? BuildReviewPromptContexts([location])
                    : emptyReviewPromptContexts);
        }

        /// <summary>
        /// Resolves validation-wide or target-specific feedback hierarchy membership.
        /// </summary>
        private static ResolvedReviewDecisionScope ResolveValidationReviewDecisionScope(
            TransformReviewFindingTree findings,
            string scopeKind,
            string scopeKey,
            bool includeApplications)
        {
            if (findings is null) {
                throw new KeyNotFoundException($"Review {scopeKind} `{scopeKey}` was not found.");
            }
            if (scopeKind is TransformReviewKeys.ValidationKind) {
                var validation = findings.Validations.SingleOrDefault(candidate =>
                    string.Equals(candidate.ScopeKey, scopeKey, StringComparison.Ordinal))
                    ?? throw new KeyNotFoundException($"Review validation `{scopeKey}` was not found.");
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: [],
                    Descendants: [
                        .. validation.Groups.Select(group =>
                            (TransformReviewKeys.ValidationGroupKind, group.ScopeKey)),
                        .. validation.Targets.Select(target =>
                            (TransformReviewKeys.ValidationTargetKind, target.ScopeKey))
                    ],
                    Locations: [],
                    PromptContexts: includeApplications
                        ? validation.Targets.ToDictionary(
                            target => target.TargetId,
                            target => BuildValidationReviewPromptContext(validation, target),
                            StringComparer.OrdinalIgnoreCase)
                        : emptyReviewPromptContexts);
            }
            if (scopeKind is TransformReviewKeys.ValidationGroupKind) {
                var (Validation, Group) = findings.Validations
                    .SelectMany(validation => validation.Groups.Select(group =>
                        (Validation: validation, Group: group)))
                    .SingleOrDefault(candidate =>
                        string.Equals(candidate.Group.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (Group is null) {
                    throw new KeyNotFoundException($"Review validation group `{scopeKey}` was not found.");
                }
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: [
                        (TransformReviewKeys.ValidationKind, Validation.ScopeKey)
                    ],
                    Descendants: [.. Group.Targets.Select(target =>
                        (TransformReviewKeys.ValidationTargetKind, target.ScopeKey))],
                    Locations: [],
                    PromptContexts: includeApplications
                        ? Group.Targets.ToDictionary(
                            target => target.TargetId,
                            target => BuildValidationReviewPromptContext(Validation, target),
                            StringComparer.OrdinalIgnoreCase)
                        : emptyReviewPromptContexts);
            }
            if (scopeKind is TransformReviewKeys.ValidationTargetKind) {
                var (Validation, Target) = findings.Validations
                    .SelectMany(validation => validation.Targets.Select(target =>
                        (Validation: validation, Target: target)))
                    .SingleOrDefault(candidate =>
                        string.Equals(candidate.Target.ScopeKey, scopeKey, StringComparison.Ordinal));
                if (Target is null) {
                    throw new KeyNotFoundException($"Review validation target `{scopeKey}` was not found.");
                }
                var group = Validation.Groups.SingleOrDefault(candidate =>
                    candidate.Targets.Any(candidateTarget =>
                        string.Equals(candidateTarget.ScopeKey, scopeKey, StringComparison.Ordinal)));
                return new ResolvedReviewDecisionScope(
                    scopeKind,
                    scopeKey,
                    ParentKeys: group is null
                        ? [(TransformReviewKeys.ValidationKind, Validation.ScopeKey)]
                        : [
                            (TransformReviewKeys.ValidationKind, Validation.ScopeKey),
                            (TransformReviewKeys.ValidationGroupKind, group.ScopeKey)
                        ],
                    Descendants: [],
                    Locations: [],
                    PromptContexts: includeApplications
                        ? new Dictionary<string, ResolvedReviewPromptContext>(StringComparer.OrdinalIgnoreCase) {
                            [Target.TargetId] = BuildValidationReviewPromptContext(
                                Validation,
                                Target)
                        }
                        : emptyReviewPromptContexts);
            }
            throw new KeyNotFoundException($"Review {scopeKind} `{scopeKey}` was not found.");
        }

        /// <summary>
        /// Builds deterministic target-local validation context for the next iteration prompt.
        /// </summary>
        private static ResolvedReviewPromptContext BuildValidationReviewPromptContext(
            TransformReviewValidationFinding validation,
            TransformReviewValidationFindingTarget target)
        {
            var details = new StringBuilder();
            details.AppendLine($"Status: {target.Status}");
            var executedCommand = target.ExecutedCommand.TrimToNull();
            var contractCommand = target.ContractCommand.TrimToNull();
            if (executedCommand is not null) {
                details.AppendLine($"Executed command: {executedCommand}");
            }
            else if (contractCommand is not null) {
                details.AppendLine($"Expected command: {contractCommand}");
            }
            if (executedCommand is not null
                && contractCommand is not null
                && !string.Equals(executedCommand, contractCommand, StringComparison.Ordinal)) {
                details.AppendLine($"Contract command: {contractCommand}");
            }
            if (target.ExitCode is int exitCode) {
                details.AppendLine($"Exit code: {exitCode}");
            }
            if (target.OutputPath.TrimToNull() is { } outputPath) {
                details.AppendLine($"Full output: `{outputPath}`");
            }
            else if (target.OutputUnavailable) {
                details.AppendLine("Full output: unavailable");
            }
            return new ResolvedReviewPromptContext(
                Locations: [],
                ValidationLabel: $"Validation `{validation.ValidationId}` on target `{target.TargetId}`",
                Details: details.ToString().TrimEnd());
        }

        /// <summary>
        /// Builds target-specific prompt context for one resolved review scope.
        /// </summary>
        private static IReadOnlyDictionary<string, ResolvedReviewPromptContext> BuildReviewPromptContexts(
            IReadOnlyList<TransformReviewLocation> locations)
        {
            return (locations ?? [])
                .Where(location => location is not null && !string.IsNullOrWhiteSpace(location.TargetId))
                .GroupBy(location => location.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => new ResolvedReviewPromptContext(
                        [.. group
                            .OrderBy(location => location.File, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(location => location.Line)
                            .ThenBy(location => location.EditKey, StringComparer.Ordinal)]),
                    StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Normalizes one requested review instruction for durable target guidance.
        /// </summary>
        private static string BuildReviewFeedbackContent(string feedback)
        {
            return StringUtils.NormalizeLineEndings(feedback ?? string.Empty).Trim();
        }

        /// <summary>
        /// Formats every target-local code or validation context to which feedback applies.
        /// </summary>
        private static string BuildReviewFeedbackApplications(ResolvedReviewPromptContext context)
        {
            if (context is null) return null;
            var builder = new StringBuilder();
            if (context.Locations.Count > 0) {
                foreach (var group in context.Locations
                    .GroupBy(location => location.File, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)) {
                    var lines = group
                        .Where(location => location.Line > 0)
                        .Select(location => location.Line)
                        .Distinct()
                        .Order()
                        .ToList();
                    builder.AppendLine(lines.Count switch {
                        0 => $"- `{group.Key}`",
                        1 => $"- `{group.Key}:{lines[0]}`",
                        _ => $"- `{group.Key}`: lines {string.Join(", ", lines)}"
                    });
                }
            }
            else {
                builder.AppendLine($"- {context.ValidationLabel}");
                if (context.Details.TrimToNull() is { } details) {
                    foreach (var line in StringUtils.NormalizeLineEndings(details)
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
                        builder.AppendLine($"  - {line.Trim()}");
                    }
                }
            }
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// One resolved decision scope and its canonical hierarchy membership.
        /// </summary>
        private sealed record ResolvedReviewDecisionScope(
            string ScopeKind,
            string ScopeKey,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> ParentKeys,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> Descendants,
            IReadOnlyList<TransformReviewLocation> Locations,
            IReadOnlyDictionary<string, ResolvedReviewPromptContext> PromptContexts)
        {
            /// <summary>
            /// Concrete targets affected by this review scope.
            /// </summary>
            internal IReadOnlyList<string> TargetIds =>
                [.. PromptContexts.Keys.OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Target-local code locations or validation application details.
        /// </summary>
        private sealed record ResolvedReviewPromptContext(
            IReadOnlyList<TransformReviewLocation> Locations,
            string ValidationLabel = null,
            string Details = null);
    }
}
