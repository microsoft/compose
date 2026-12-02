////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_inspect.cs
//
//  Abstract:
//      Transform evidence and review inspection surface.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Known transform inspection kind selectors.
    /// </summary>
    internal static class TransformInspectKinds
    {
        /// <summary>
        /// Selects every inspection section.
        /// </summary>
        internal const string All = "all";

        /// <summary>
        /// Selects transform criteria evidence.
        /// </summary>
        internal const string Criteria = "criteria";

        /// <summary>
        /// Selects target scope evidence.
        /// </summary>
        internal const string Scope = "scope";

        /// <summary>
        /// Selects pattern evidence.
        /// </summary>
        internal const string Patterns = "patterns";

        /// <summary>
        /// Selects validation results.
        /// </summary>
        internal const string Validations = "validations";

        /// <summary>
        /// Selects changed-file evidence.
        /// </summary>
        internal const string Changes = "changes";
    }

    /// <summary>
    /// Request options for reading transform inspections.
    /// </summary>
    internal sealed record TransformInspectRequest
    {
        /// <summary>
        /// Gets the transform id or name to inspect.
        /// </summary>
        public string Transform { get; init; }

        /// <summary>
        /// Gets the target selector to inspect.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Gets the pattern selector to inspect.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Gets the validation selector to inspect.
        /// </summary>
        public string ValidationSelector { get; init; }

        /// <summary>
        /// Gets the selected inspection section.
        /// </summary>
        public string Kind { get; init; } = TransformInspectKinds.All;

        /// <summary>
        /// Gets the evidence cluster detail mode for target-group inspections.
        /// </summary>
        public string EvidenceClusters { get; init; } = "compact";

        /// <summary>
        /// Gets the compact evidence cluster limit for target-group inspections.
        /// </summary>
        public int? EvidenceClusterLimit { get; init; }
    }

    /// <summary>
    /// Aggregate status for one inspection section.
    /// </summary>
    internal sealed record TransformInspectKindSummary
    {
        /// <summary>
        /// Gets the aggregate status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Gets the aggregate freshness classification.
        /// </summary>
        public string Freshness { get; init; }

        /// <summary>
        /// Gets the authority for the evidence.
        /// </summary>
        public string Authority { get; init; }

        /// <summary>
        /// Gets the total evidence item count.
        /// </summary>
        public int TotalCount { get; init; }

        /// <summary>
        /// Gets the number of passing items.
        /// </summary>
        public int PassedCount { get; init; }

        /// <summary>
        /// Gets the number of failing items.
        /// </summary>
        public int FailedCount { get; init; }

        /// <summary>
        /// Gets the number of warning items.
        /// </summary>
        public int WarningCount { get; init; }

        /// <summary>
        /// Gets the number of unknown items.
        /// </summary>
        public int UnknownCount { get; init; }

        /// <summary>
        /// Gets additional notes for the inspection section.
        /// </summary>
        public IReadOnlyList<string> Notes { get; init; } = [];
    }

    /// <summary>
    /// Top-level aggregate counts for a transform inspection result.
    /// </summary>
    internal sealed record TransformInspectSummary
    {
        /// <summary>
        /// Gets the overall inspection status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Gets the number of inspected targets.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Gets the number of diagnostics.
        /// </summary>
        public int DiagnosticCount { get; init; }

        /// <summary>
        /// Gets the number of failed validations.
        /// </summary>
        public int FailedValidationCount { get; init; }

        /// <summary>
        /// Gets the number of missing validation results.
        /// </summary>
        public int MissingValidationCount { get; init; }

        /// <summary>
        /// Gets the number of unresolved pattern instances.
        /// </summary>
        public int UnresolvedPatternCount { get; init; }

        /// <summary>
        /// Gets the number of unverified pattern instances.
        /// </summary>
        public int UnverifiedPatternCount { get; init; }

        /// <summary>
        /// Gets the number of resolved pattern instances.
        /// </summary>
        public int ResolvedPatternCount { get; init; }

        /// <summary>
        /// Gets the number of changed files.
        /// </summary>
        public int ChangedFileCount { get; init; }
    }

    /// <summary>
    /// Summary of evidence requirements and their current evidence states.
    /// </summary>
    internal sealed record TransformEvidenceStateSummary
    {
        /// <summary>
        /// Whether issue imports contribute evidence requirements.
        /// </summary>
        public bool HasIssues { get; init; }

        /// <summary>
        /// Number of compiled evidence requirements represented in this summary.
        /// </summary>
        public int RequirementCount { get; init; }

        /// <summary>
        /// Number of issue files represented by evidence requirements.
        /// </summary>
        public int IssueFileCount { get; init; }

        /// <summary>
        /// Number of issue spans represented by evidence requirements.
        /// </summary>
        public int IssueCount { get; init; }

        /// <summary>
        /// Counts by derived evidence state.
        /// </summary>
        public IReadOnlyList<TransformCount> States { get; init; } = [];
    }

    /// <summary>
    /// Check projection for one contract validation.
    /// </summary>
    internal sealed record TransformValidationCheck
    {
        /// <summary>
        /// Gets the validation identifier.
        /// </summary>
        public string ValidationId { get; init; }

        /// <summary>
        /// Gets the validation description from the contract.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Gets the configured validation command.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Gets the validation inspection status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Gets the freshness of the latest validation result.
        /// </summary>
        public string Freshness { get; init; }

        /// <summary>
        /// Gets the evidence authority for the latest validation result.
        /// </summary>
        public string Authority { get; init; }

        /// <summary>
        /// Gets the latest persisted validation result.
        /// </summary>
        public TransformValidationResult LatestResult { get; init; }
    }

    /// <summary>
    /// Check projection for one target's execution scope.
    /// </summary>
    internal sealed record TransformScopeCheck
    {
        /// <summary>
        /// Gets the target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Gets the target workspace directory.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Gets a value indicating whether the target workspace exists.
        /// </summary>
        public bool WorkspaceExists { get; init; }

        /// <summary>
        /// Gets the target project path.
        /// </summary>
        public string ProjectPath { get; init; }

        /// <summary>
        /// Gets the target execution status.
        /// </summary>
        public BackgroundTaskStatus Status { get; init; }

        /// <summary>
        /// Gets the persisted decision, if any.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }

        /// <summary>
        /// Gets the target write boundary.
        /// </summary>
        public IReadOnlyList<string> WriteBoundary { get; init; } = [];
    }

    /// <summary>
    /// Check projection for one changed file.
    /// </summary>
    internal sealed record ChangedFileSummary
    {
        /// <summary>
        /// Gets the transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Gets the target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Gets the absolute file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Gets the file path relative to the target workspace.
        /// </summary>
        public string RelativeFilePath { get; init; }

        /// <summary>
        /// Gets the kind of file change.
        /// </summary>
        public FileChangeKind ChangeType { get; init; }
    }

    /// <summary>
    /// Evidence projection for one pattern form.
    /// </summary>
    internal sealed record TransformPatternFormEvidence
    {
        /// <summary>
        /// Gets the form name.
        /// </summary>
        public string Form { get; init; }

        /// <summary>
        /// Gets the parent pattern role.
        /// </summary>
        public string PatternRole { get; init; }

        /// <summary>
        /// Gets the semantic form role.
        /// </summary>
        public string FormRole { get; init; }

        /// <summary>
        /// Gets whether the form should be present, absent, or pending semantic review.
        /// </summary>
        public string ExpectedPresence { get; init; }

        /// <summary>
        /// Gets the matcher kind.
        /// </summary>
        public string Kind { get; init; }
    }

    /// <summary>
    /// Evidence projection for one transform pattern.
    /// </summary>
    internal sealed record TransformPatternEvidence
    {
        /// <summary>
        /// Gets the pattern identifier.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Gets the pattern title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Gets the pattern role.
        /// </summary>
        public string PatternRole { get; init; }

        /// <summary>
        /// Gets the pattern description.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// File globs shared by all forms of this pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string> Globs { get; init; }

        /// <summary>
        /// Gets authored pattern form metadata.
        /// </summary>
        public IReadOnlyList<TransformPatternFormEvidence> Forms { get; init; }

        /// <summary>
        /// Gets current exact pattern instances.
        /// </summary>
        public IReadOnlyList<ChangePatternInstance> Instances { get; init; } = [];

        /// <summary>
        /// Gets the number of resolved current pattern instances.
        /// </summary>
        public int ResolvedCount => Instances.Count(instance =>
            string.Equals(instance.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal));

        /// <summary>
        /// Gets the number of unresolved current pattern instances.
        /// </summary>
        public int UnresolvedCount => Instances.Count(instance =>
            string.Equals(instance.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal));

        /// <summary>
        /// Gets the number of unverified current pattern instances.
        /// </summary>
        public int UnverifiedCount => Instances.Count(instance =>
            string.Equals(instance.Status, ChangePatternInstanceStatuses.Unverified, StringComparison.Ordinal));
    }

    /// <summary>
    /// Check projection for one target.
    /// </summary>
    internal sealed record TransformInspectTarget
    {
        /// <summary>
        /// Gets the target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Gets the target execution status.
        /// </summary>
        public BackgroundTaskStatus Status { get; init; }

        /// <summary>
        /// Gets the persisted decision.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }

        /// <summary>
        /// Gets the persisted decision outcome.
        /// </summary>
        public string DecisionOutcome { get; init; }

        /// <summary>
        /// Gets the persisted decision tags.
        /// </summary>
        public IReadOnlyList<string> DecisionTags { get; init; }

        /// <summary>
        /// Gets scope inspection details.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformScopeCheck Scope { get; init; }

        /// <summary>
        /// Gets changed file inspection details.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ChangedFileSummary> ChangedFiles { get; init; }

        /// <summary>
        /// Gets validation inspection details.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformValidationCheck> Validations { get; init; }

        /// <summary>
        /// Gets pattern evidence details.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformPatternEvidence> Patterns { get; init; }

        /// <summary>
        /// Gets the latest changed-file evidence health.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformFileEvidenceHealth FileEvidenceHealth { get; init; }

        /// <summary>
        /// Gets latest issue evidence for issue worksets.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformIssueEvidenceCapture IssueEvidence { get; init; }

        /// <summary>
        /// Gets the number of changed files.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ChangedFileCount => ChangedFiles?.Count;

        /// <summary>
        /// Gets the number of validations.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ValidationCount => Validations?.Count;

        /// <summary>
        /// Gets the number of failed validations.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? FailedValidationCount => Validations?.Count(validation => validation.Status == "failed");

        /// <summary>
        /// Gets the number of missing validation results.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MissingValidationCount => Validations?.Count(validation => validation.Status == "missing");

        /// <summary>
        /// Gets the number of patterns.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? PatternCount => Patterns?.Count;

        /// <summary>
        /// Gets the number of unresolved pattern instances.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? UnresolvedPatternCount => Patterns?.Sum(pattern => pattern.UnresolvedCount);

        /// <summary>
        /// Gets the number of unverified pattern instances.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? UnverifiedPatternCount => Patterns?.Sum(pattern => pattern.UnverifiedCount);

        /// <summary>
        /// Gets the number of resolved pattern instances.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ResolvedPatternCount => Patterns?.Sum(pattern => pattern.ResolvedCount);
    }

    /// <summary>
    /// Target-group evidence drill-down returned by target-group scoped inspections.
    /// </summary>
    internal sealed record TransformInspectTargetGroup
    {
        /// <summary>
        /// Gets the stable target group id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Gets the readable target group title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Gets the deterministic grouping basis.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Gets the command-ready target selector for this group.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Gets the target count from the target group projection.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Gets the number of targets resolved and checked.
        /// </summary>
        public int ResolvedTargetCount { get; init; }

        /// <summary>
        /// Gets whether target-group evidence covered every cumulative group member.
        /// </summary>
        public string Coverage { get; init; }

        /// <summary>
        /// Gets cumulative target-group target ids that could not be resolved to current transform targets.
        /// </summary>
        public IReadOnlyList<string> UnresolvedTargetIds { get; init; } = [];

        /// <summary>
        /// Gets the deterministic target group signals that define the group.
        /// </summary>
        public IReadOnlyList<TransformTargetGroupSignal> Signals { get; init; } = [];

        /// <summary>
        /// Gets representative target ids for compact human review.
        /// </summary>
        public IReadOnlyList<string> RepresentativeTargets { get; init; } = [];

        /// <summary>
        /// Gets whether the selected evidence appears homogeneous.
        /// </summary>
        public TransformInspectTargetGroupHomogeneity Homogeneity { get; init; }

        /// <summary>
        /// Gets evidence cluster membership semantics. Evidence clusters are overlapping evidence clusters, not a partition.
        /// </summary>
        public string EvidenceClusterMembership { get; init; } = "overlapping";

        /// <summary>
        /// Gets the total number of deterministic evidence clusters before output limiting.
        /// </summary>
        public int EvidenceClusterCount { get; init; }

        /// <summary>
        /// Gets a value indicating whether evidence cluster output was limited.
        /// </summary>
        public bool EvidenceClustersTruncated { get; init; }

        /// <summary>
        /// Gets deterministic evidence-aware evidence clusters for the target group.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> EvidenceClusters { get; init; } = [];

        /// <summary>
        /// Gets deterministic display rollups over all evidence clusters before output limiting.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupEvidenceRollup> EvidenceRollups { get; init; } = [];

        /// <summary>
        /// Gets target-group-level coverage for the selected evidence cluster subset.
        /// </summary>
        public TransformInspectTargetGroupEvidenceClusterCoverage EvidenceClusterCoverage { get; init; }

        /// <summary>
        /// Gets a structured summary of evidence clusters omitted from compact output.
        /// </summary>
        public TransformInspectTargetGroupHiddenClusterSummary HiddenClustersSummary { get; init; }

        /// <summary>
        /// Gets structured follow-up actions for inspecting evidence-cluster evidence.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupEvidenceClusterNextAction> EvidenceClusterNextActions { get; init; } = [];

        /// <summary>
        /// Gets decision evidence summary.
        /// </summary>
        public TransformInspectTargetGroupDecisionSummary Decision { get; init; }

        /// <summary>
        /// Gets validation evidence summaries.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupValidationSummary> Validations { get; init; } = [];

        /// <summary>
        /// Gets changed-file evidence summary.
        /// </summary>
        public TransformInspectTargetGroupChangedFileSummary ChangedFiles { get; init; }

        /// <summary>
        /// Gets pattern evidence summary.
        /// </summary>
        public TransformInspectTargetGroupPatternSummary Patterns { get; init; }
    }

    /// <summary>
    /// Deterministic evidence-aware evidence cluster for a target group.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceCluster
    {
        /// <summary>
        /// Stable evidence cluster id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Evidence cluster kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// User-facing cluster title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Evidence basis used to build the cluster.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Evidence category for grouping.
        /// </summary>
        public string EvidenceCategory { get; init; }

        /// <summary>
        /// Specificity classification for presentation.
        /// </summary>
        public string Specificity { get; init; }

        /// <summary>
        /// Deterministic explanatory sort rank.
        /// </summary>
        public int ExplanatoryRank { get; init; }

        /// <summary>
        /// Shared signal label for the cluster.
        /// </summary>
        public string SharedSignal { get; init; }

        /// <summary>
        /// Evidence signature shared by clustered targets.
        /// </summary>
        public EvidenceSignature EvidenceSignature { get; init; }

        /// <summary>
        /// Overlap with stronger clusters.
        /// </summary>
        public TransformInspectTargetGroupEvidenceClusterOverlap Overlap { get; init; }

        /// <summary>
        /// Narrative explanation for why the cluster is shown.
        /// </summary>
        public TransformInspectTargetGroupEvidenceClusterExplanation Explanation { get; init; }

        /// <summary>
        /// Recovery class for suggested follow-up.
        /// </summary>
        public string RecoveryClass { get; init; }

        /// <summary>
        /// Number of targets represented by this cluster.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Full target id set represented by this cluster.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<string> TargetIds { get; init; } = [];

        /// <summary>
        /// Representative target ids for display.
        /// </summary>
        public IReadOnlyList<string> RepresentativeTargets { get; init; } = [];

        /// <summary>
        /// Optional validation id for validation clusters.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ValidationId { get; init; }

        /// <summary>
        /// Optional validation status for validation clusters.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ValidationStatus { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// Optional pattern id for pattern clusters.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternId { get; init; }

        /// <summary>
        /// Optional pattern form for pattern clusters.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternForm { get; init; }

        /// <summary>
        /// Optional pattern instance status for pattern clusters.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternInstanceStatus { get; init; }

        /// <summary>
        /// Representative decision reason samples.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupReasonSample> ReasonSamples { get; init; } = [];

        /// <summary>
        /// Representative validation output samples.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupOutputSample> OutputSamples { get; init; } = [];

        /// <summary>
        /// Representative file paths.
        /// </summary>
        public IReadOnlyList<string> RepresentativeFiles { get; init; } = [];

        /// <summary>
        /// Suggested recovery actions for the cluster.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupRecoveryAction> SuggestedActions { get; init; } = [];
    }

    /// <summary>
    /// Display-only deterministic rollup over related evidence clusters.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceRollup
    {
        /// <summary>
        /// Gets the stable rollup key.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Gets the evidence kind shared by the rolled-up clusters.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Gets the readable rollup title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Gets the broad evidence category shared by the rollup.
        /// </summary>
        public string EvidenceCategory { get; init; }

        /// <summary>
        /// Gets the strongest specificity among rolled-up clusters.
        /// </summary>
        public string Specificity { get; init; }

        /// <summary>
        /// Gets the validation id for validation-backed rollups.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ValidationId { get; init; }

        /// <summary>
        /// Gets the number of deterministic clusters represented by the rollup.
        /// </summary>
        public int ClusterCount { get; init; }

        /// <summary>
        /// Gets the number of distinct targets represented by the rollup.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Gets representative targets from the rolled-up clusters.
        /// </summary>
        public IReadOnlyList<string> RepresentativeTargets { get; init; } = [];

        /// <summary>
        /// Gets representative deterministic evidence summaries inside the rollup.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupEvidenceRollupSignal> Signals { get; init; } = [];

        /// <summary>
        /// Gets deterministic evidence-cluster ids contained by the rollup.
        /// </summary>
        public IReadOnlyList<string> ClusterIds { get; init; } = [];

        /// <summary>
        /// Gets the highest explanatory rank among rolled-up clusters.
        /// </summary>
        public int FirstRank { get; init; }
    }

    /// <summary>
    /// Display-only deterministic evidence summary inside an evidence rollup.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceRollupSignal
    {
        /// <summary>
        /// Gets the readable signal label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Gets the number of deterministic clusters represented by the signal.
        /// </summary>
        public int ClusterCount { get; init; }

        /// <summary>
        /// Gets the number of distinct targets represented by the signal.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Gets representative targets for the signal.
        /// </summary>
        public IReadOnlyList<string> RepresentativeTargets { get; init; } = [];

        /// <summary>
        /// Gets deterministic evidence-cluster ids contained by the signal.
        /// </summary>
        public IReadOnlyList<string> ClusterIds { get; init; } = [];
    }

    /// <summary>
    /// Deterministic overlap summary for a target-group evidence cluster.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceClusterOverlap
    {
        /// <summary>
        /// Targets not covered by stronger clusters.
        /// </summary>
        public int TargetsNotCoveredByStrongerClusters { get; init; }

        /// <summary>
        /// Targets also covered by stronger clusters.
        /// </summary>
        public int TargetsCoveredByStrongerClusters { get; init; }

        /// <summary>
        /// Kinds of stronger overlapping clusters.
        /// </summary>
        public IReadOnlyList<string> OverlapKinds { get; init; } = [];
    }

    /// <summary>
    /// Target-group-level evidence cluster coverage summary.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceClusterCoverage
    {
        /// <summary>
        /// Number of clusters shown in the response.
        /// </summary>
        public int ShownClusterCount { get; init; }

        /// <summary>
        /// Number of clusters hidden by compact selection.
        /// </summary>
        public int HiddenClusterCount { get; init; }

        /// <summary>
        /// Number of targets represented by any cluster.
        /// </summary>
        public int ClusteredTargetCount { get; init; }

        /// <summary>
        /// Number of targets covered by shown clusters.
        /// </summary>
        public int ShownClusterCoveredTargetCount { get; init; }

        /// <summary>
        /// Number of targets covered by hidden clusters.
        /// </summary>
        public int HiddenClusterCoveredTargetCount { get; init; }

        /// <summary>
        /// Number of targets covered only by hidden clusters.
        /// </summary>
        public int HiddenOnlyTargetCount { get; init; }

        /// <summary>
        /// Optional note explaining compact cluster selection.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SelectionNote { get; init; }
    }

    /// <summary>
    /// Structured summary of evidence clusters omitted from compact output.
    /// </summary>
    internal sealed record TransformInspectTargetGroupHiddenClusterSummary
    {
        /// <summary>
        /// Hidden cluster counts by kind.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupHiddenClusterKindCount> ByKind { get; init; } = [];

        /// <summary>
        /// Hidden cluster counts by specificity.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupHiddenClusterSpecificityCount> BySpecificity { get; init; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectTargetGroupHiddenClusterRankRange HiddenRankRange { get; init; }
    }

    /// <summary>
    /// Count of hidden evidence clusters by kind.
    /// </summary>
    internal sealed record TransformInspectTargetGroupHiddenClusterKindCount
    {
        /// <summary>
        /// Hidden cluster kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Number of hidden clusters with this kind.
        /// </summary>
        public int Count { get; init; }
    }

    /// <summary>
    /// Count of hidden evidence clusters by specificity.
    /// </summary>
    internal sealed record TransformInspectTargetGroupHiddenClusterSpecificityCount
    {
        /// <summary>
        /// Hidden cluster specificity.
        /// </summary>
        public string Specificity { get; init; }

        /// <summary>
        /// Number of hidden clusters with this specificity.
        /// </summary>
        public int Count { get; init; }
    }

    /// <summary>
    /// Min and max presentation ranks among hidden evidence clusters.
    /// </summary>
    internal sealed record TransformInspectTargetGroupHiddenClusterRankRange
    {
        /// <summary>
        /// Lowest hidden explanatory rank.
        /// </summary>
        public int Min { get; init; }

        /// <summary>
        /// Highest hidden explanatory rank.
        /// </summary>
        public int Max { get; init; }
    }

    /// <summary>
    /// Structured follow-up action for evidence-cluster inspection.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceClusterNextAction
    {
        /// <summary>
        /// Next action kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Suggested command text.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Rationale for the next action.
        /// </summary>
        public string Rationale { get; init; }
    }

    /// <summary>
    /// Deterministic narrative explanation for a target-group evidence cluster.
    /// </summary>
    internal sealed record TransformInspectTargetGroupEvidenceClusterExplanation
    {
        /// <summary>
        /// Why this cluster is shown.
        /// </summary>
        public string WhyShown { get; init; }

        /// <summary>
        /// Shared evidence summary.
        /// </summary>
        public string SharedEvidence { get; init; }

        /// <summary>
        /// Cluster target coverage summary.
        /// </summary>
        public string Coverage { get; init; }

        /// <summary>
        /// Cluster overlap summary.
        /// </summary>
        public string Overlap { get; init; }

        /// <summary>
        /// User-facing interpretation.
        /// </summary>
        public string Interpretation { get; init; }
    }

    /// <summary>
    /// Deterministic recovery hint for a target-group evidence cluster.
    /// </summary>
    internal sealed record TransformInspectTargetGroupRecoveryAction
    {
        /// <summary>
        /// Recovery action kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Recovery action title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Recovery action rationale.
        /// </summary>
        public string Rationale { get; init; }

        /// <summary>
        /// Optional recovery command.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Command { get; init; }

        /// <summary>
        /// Whether the action needs explicit confirmation.
        /// </summary>
        public bool RequiresConfirmation { get; init; }
    }

    /// <summary>
    /// Homogeneity classification for a target group evidence drill-down.
    /// </summary>
    internal sealed record TransformInspectTargetGroupHomogeneity
    {
        /// <summary>
        /// Homogeneity classification.
        /// </summary>
        public string Classification { get; init; }

        /// <summary>
        /// Evidence basis for the classification.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Number of targets in the dominant signal.
        /// </summary>
        public int DominantTargetCount { get; init; }

        /// <summary>
        /// Mixed signals observed across the group.
        /// </summary>
        public IReadOnlyList<string> MixedSignals { get; init; } = [];
    }

    /// <summary>
    /// Decision evidence summary for a target group.
    /// </summary>
    internal sealed record TransformInspectTargetGroupDecisionSummary
    {
        /// <summary>
        /// Execution decision counts.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupCount> Decisions { get; init; } = [];

        /// <summary>
        /// Decision tag counts.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupCount> Tags { get; init; } = [];

        /// <summary>
        /// Representative decision reason samples.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupReasonSample> ReasonSamples { get; init; } = [];
    }

    /// <summary>
    /// Count for a grouped target-group evidence value.
    /// </summary>
    internal sealed record TransformInspectTargetGroupCount
    {
        /// <summary>
        /// Grouped value.
        /// </summary>
        public string Value { get; init; }

        /// <summary>
        /// Number of targets with this value.
        /// </summary>
        public int TargetCount { get; init; }
    }

    /// <summary>
    /// Target decision reason sample.
    /// </summary>
    internal sealed record TransformInspectTargetGroupReasonSample
    {
        /// <summary>
        /// Representative target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Representative decision reason.
        /// </summary>
        public string Reason { get; init; }
    }

    /// <summary>
    /// Validation evidence summary for a target group.
    /// </summary>
    internal sealed record TransformInspectTargetGroupValidationSummary
    {
        /// <summary>
        /// Validation id.
        /// </summary>
        public string ValidationId { get; init; }

        /// <summary>
        /// Validation command.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Validation status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Number of targets represented by this validation status.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Exit-code distribution for this validation.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupExitCodeSummary> ExitCodes { get; init; } = [];

        /// <summary>
        /// Representative target ids.
        /// </summary>
        public IReadOnlyList<string> RepresentativeTargets { get; init; } = [];

        /// <summary>
        /// Representative validation outputs.
        /// </summary>
        public IReadOnlyList<TransformInspectTargetGroupOutputSample> OutputSamples { get; init; } = [];
    }

    /// <summary>
    /// Exit-code evidence count for a validation summary.
    /// </summary>
    internal sealed record TransformInspectTargetGroupExitCodeSummary
    {
        /// <summary>
        /// Validation process exit code.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// Number of targets with this exit code.
        /// </summary>
        public int TargetCount { get; init; }
    }

    /// <summary>
    /// Validation output sample for a representative target.
    /// </summary>
    internal sealed record TransformInspectTargetGroupOutputSample
    {
        /// <summary>
        /// Representative target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Representative output text.
        /// </summary>
        public string Output { get; init; }
    }

    /// <summary>
    /// Changed-file evidence summary for a target group.
    /// </summary>
    internal sealed record TransformInspectTargetGroupChangedFileSummary
    {
        /// <summary>
        /// Number of targets with changed-file evidence.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Number of changed files.
        /// </summary>
        public int FileCount { get; init; }

        /// <summary>
        /// Representative changed file paths.
        /// </summary>
        public IReadOnlyList<string> RepresentativeFiles { get; init; } = [];
    }

    /// <summary>
    /// Pattern evidence summary for a target group.
    /// </summary>
    internal sealed record TransformInspectTargetGroupPatternSummary
    {
        /// <summary>
        /// Number of unresolved current pattern instances.
        /// </summary>
        public int UnresolvedCount { get; init; }

        /// <summary>
        /// Number of unverified current pattern instances.
        /// </summary>
        public int UnverifiedCount { get; init; }

        /// <summary>
        /// Number of resolved current pattern instances.
        /// </summary>
        public int ResolvedCount { get; init; }

        /// <summary>
        /// Representative pattern ids.
        /// </summary>
        public IReadOnlyList<string> RepresentativePatterns { get; init; } = [];
    }

    /// <summary>
    /// Result returned by the transform inspect API.
    /// </summary>
    internal record TransformInspectResult
    {
        /// <summary>
        /// Gets a value indicating whether the inspection completed without errors.
        /// </summary>
        public bool Ok { get; init; }

        /// <summary>
        /// Gets the operation name.
        /// </summary>
        public string Operation { get; init; } = "inspect";

        /// <summary>
        /// Gets the transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Gets the transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Most recent used snapshot; the editable current content may differ.
        /// </summary>
        public int? LastUsedContractRevision { get; init; }

        /// <summary>
        /// Digest of the editable current contract returned for subsequent edits.
        /// </summary>
        public string ContractDigest { get; init; }

        /// <summary>
        /// Full saved contract when the contract section is requested.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContract Contract { get; init; }

        /// <summary>
        /// Gets the normalized target selector.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Gets the normalized pattern selector.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Gets the normalized validation selector.
        /// </summary>
        public string ValidationSelector { get; init; }

        /// <summary>
        /// Gets the top-level inspection summary.
        /// </summary>
        public TransformInspectSummary Summary { get; init; }

        /// <summary>
        /// Gets target-group drill-down evidence when the inspection is scoped to a target-group selector.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectTargetGroup TargetGroup { get; init; }

        /// <summary>
        /// Gets criteria inspection summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectKindSummary Criteria { get; init; }

        /// <summary>
        /// Gets scope inspection summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectKindSummary Scope { get; init; }

        /// <summary>
        /// Gets workset evidence-state and requirement-state rollups.
        /// </summary>
        public TransformEvidenceStateSummary EvidenceState { get; init; }

        /// <summary>
        /// Gets issue captures and issue-file summaries.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformIssueCapture> IssueCaptures { get; init; }

        /// <summary>
        /// Gets current issue evidence captures for issue worksets.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformIssueEvidenceCapture> IssueEvidence { get; init; }

        /// <summary>
        /// Gets pattern inspection summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectKindSummary Patterns { get; init; }

        /// <summary>
        /// Gets validation inspection summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectKindSummary Validations { get; init; }

        /// <summary>
        /// Gets changed-file inspection summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformInspectKindSummary Changes { get; init; }

        /// <summary>
        /// Gets diagnostics emitted by the inspection.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; }

        /// <summary>
        /// Gets inspected targets.
        /// </summary>
        public IReadOnlyList<TransformInspectTarget> Targets { get; init; }

        /// <summary>
        /// Gets recommended follow-up actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Provides transform service inspection operations.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Maximum representative targets, files, samples, and rollup signals to include in compact summaries.
        /// </summary>
        private const int TargetGroupRepresentativeLimit = 3;

        /// <summary>
        /// Maximum characters to keep for target-group text samples.
        /// </summary>
        private const int TargetGroupSampleTextLimit = 240;

        /// <summary>
        /// Default number of evidence clusters to include in compact target-group inspections.
        /// </summary>
        private const int TargetGroupEvidenceClusterLimit = 8;

        /// <summary>
        /// Number of useful missing-evidence clusters to preserve in compact output.
        /// </summary>
        private const int TargetGroupUsefulMissingEvidenceLimit = 2;

        /// <summary>
        /// Compact evidence-cluster output mode.
        /// </summary>
        private const string TargetGroupEvidenceClustersCompact = "compact";

        /// <summary>
        /// Complete evidence-cluster output mode.
        /// </summary>
        private const string TargetGroupEvidenceClustersAll = "all";

        /// <summary>
        /// Raw evidence observation used before cluster aggregation.
        /// </summary>
        private sealed record TargetGroupEvidenceObservation
        {
            /// <summary>
            /// Stable observation key.
            /// </summary>
            public string Key { get; init; }

            /// <summary>
            /// Observation kind.
            /// </summary>
            public string Kind { get; init; }

            /// <summary>
            /// Observation title.
            /// </summary>
            public string Title { get; init; }

            /// <summary>
            /// Observation evidence basis.
            /// </summary>
            public string Basis { get; init; }

            /// <summary>
            /// Observation evidence category.
            /// </summary>
            public string EvidenceCategory { get; init; }

            /// <summary>
            /// Target id that produced the observation.
            /// </summary>
            public string TargetId { get; init; }

            /// <summary>
            /// Optional validation id for validation observations.
            /// </summary>
            public string ValidationId { get; init; }

            /// <summary>
            /// Optional validation status.
            /// </summary>
            public string ValidationStatus { get; init; }

            /// <summary>
            /// Optional validation exit code.
            /// </summary>
            public int? ExitCode { get; init; }

            /// <summary>
            /// Optional validation command.
            /// </summary>
            public string Command { get; init; }

            /// <summary>
            /// Evidence signature for clustering.
            /// </summary>
            public EvidenceSignature EvidenceSignature { get; init; }

            /// <summary>
            /// Optional pattern id.
            /// </summary>
            public string PatternId { get; init; }

            /// <summary>
            /// Optional pattern form.
            /// </summary>
            public string PatternForm { get; init; }

            /// <summary>
            /// Optional pattern instance status.
            /// </summary>
            public string PatternInstanceStatus { get; init; }

            /// <summary>
            /// Optional decision reason sample.
            /// </summary>
            public string ReasonSample { get; init; }

            /// <summary>
            /// Optional validation output sample.
            /// </summary>
            public string OutputSample { get; init; }

            /// <summary>
            /// Related file paths.
            /// </summary>
            public IReadOnlyList<string> Files { get; init; } = [];
        }

        /// <summary>
        /// Options for evidence cluster output selection.
        /// </summary>
        private sealed record TargetGroupEvidenceClusterOptions
        {
            /// <summary>
            /// Evidence cluster output mode.
            /// </summary>
            public string Mode { get; init; } = TargetGroupEvidenceClustersCompact;

            /// <summary>
            /// Maximum compact cluster count.
            /// </summary>
            public int Limit { get; init; } = TargetGroupEvidenceClusterLimit;
        }

        /// <summary>
        /// Reads persisted review evidence for a transform without mutating Compose state.
        /// </summary>
        internal Task<TransformInspectResult> InspectTransformAsync(
            TransformInspectRequest request,
            ILogger logger = null,
            CancellationToken cancellationToken = default) =>
            InspectTransformCoreAsync(request, logger, cancellationToken);

        /// <summary>
        /// Reads persisted review evidence for a transform without mutating Compose state.
        /// </summary>
        internal async Task<TransformInspectResult> InspectTransformCoreAsync(
            TransformInspectRequest request,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Transform, nameof(request.Transform));
            var transform = GetTransform(request.Transform);
            var contractMetadata = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadContractMetadataOrDefault();
            var currentContract = contractMetadata is null ? null : TransformContract.Parse(contractMetadata.Json);
            var contract = transform.LoadTransformContract();
            var selectedKinds = ParseInspectKinds(request.Kind);
            var targetSelector = string.IsNullOrWhiteSpace(request.TargetSelector)
                ? TransformInspectKinds.All
                : request.TargetSelector.Trim();
            var patternSelector = string.IsNullOrWhiteSpace(request.PatternSelector)
                ? TransformInspectKinds.All
                : StringUtils.ToKebabCase(request.PatternSelector);
            var validationSelector = string.IsNullOrWhiteSpace(request.ValidationSelector)
                ? TransformInspectKinds.All
                : StringUtils.ToKebabCase(request.ValidationSelector);
            var diagnostics = new List<TransformDiagnostic>();
            var evidenceClusterOptions = NormalizeTargetGroupEvidenceClusterOptions(request, diagnostics);
            var targetResolution = ResolveHistoricalTargetsWithDiagnostics(transform, targetSelector);
            diagnostics.AddRange(targetResolution.Diagnostics);
            if (!targetResolution.Ok) {
                var emptySummary = CreateInspectSummary([], diagnostics);
                return new TransformInspectResult {
                    Ok = false,
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastUsedContractRevision = contractMetadata?.Revision,
                    ContractDigest = contractMetadata?.Digest,
                    Contract = selectedKinds.Contains(TransformInspectKinds.Criteria) ? currentContract : null,
                    TargetSelector = targetResolution.TargetSelector,
                    PatternSelector = patternSelector,
                    ValidationSelector = validationSelector,
                    Summary = emptySummary,
                    EvidenceState = CreateEvidenceStateSummary(contract, [], []),
                    Criteria = selectedKinds.Contains(TransformInspectKinds.Criteria)
                        ? CreateCriteriaSummary(currentContract, diagnostics)
                        : null,
                    Scope = selectedKinds.Contains(TransformInspectKinds.Scope)
                        ? CreateScopeSummary([])
                        : null,
                    Patterns = selectedKinds.Contains(TransformInspectKinds.Patterns)
                        ? CreatePatternSummary([])
                        : null,
                    Validations = selectedKinds.Contains(TransformInspectKinds.Validations)
                        ? CreateValidationSummary([], contract?.Validations?.Count ?? 0)
                        : null,
                    Changes = selectedKinds.Contains(TransformInspectKinds.Changes)
                        ? CreateChangeSummary([])
                        : null,
                    Diagnostics = diagnostics,
                    Targets = [],
                    NextActions = BuildInspectNextActions(transform.Name, emptySummary, diagnostics)
                };
            }
            var targets = targetResolution.Targets;
            var patterns = SelectInspectPatterns(contract?.ToChangePatterns() ?? [], patternSelector, transform.Name);
            var validations = SelectInspectValidations(contract?.Validations ?? [], validationSelector, transform.Name);
            bool hasIssues = contract?.Scope.HasIssueAuthority == true;
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            var snapshots = database
                .LoadTargetExecutionSnapshots(transform, targets.Select(target => target.Id))
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var issueCaptures = hasIssues
                ? database.LoadLatestScopeIssueCaptures(transform)
                : [];
            AddMissingIssueMaterializationDiagnostic(hasIssues, issueCaptures, diagnostics);
            AddIssueCaptureDiagnostics(issueCaptures, diagnostics);
            var targetChecks = targets
                .Select(target => CreateInspectTarget(transform, target, snapshots[target.Id], patterns, validations))
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var outputTargets = targetChecks
                .Select(target => SelectInspectTargetSections(target, selectedKinds))
                .ToList();
            var issueEvidence = targetChecks
                .Select(target => target.IssueEvidence)
                .Where(capture => capture is not null)
                .ToList();
            AddFileEvidenceDiagnostics(targetChecks, selectedKinds, diagnostics);
            var targetGroup = CreateInspectTargetGroup(transform.Name, targetResolution, outputTargets, evidenceClusterOptions);
            var summary = PromoteInspectSummaryForTargetGroupCoverage(
                CreateInspectSummary(targetChecks, diagnostics),
                targetGroup);
            return new TransformInspectResult {
                Ok = !diagnostics.Any(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase)),
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastUsedContractRevision = contractMetadata?.Revision,
                ContractDigest = contractMetadata?.Digest,
                Contract = selectedKinds.Contains(TransformInspectKinds.Criteria) ? currentContract : null,
                TargetSelector = targetResolution.TargetSelector,
                PatternSelector = patternSelector,
                ValidationSelector = validationSelector,
                Summary = summary,
                TargetGroup = targetGroup,
                EvidenceState = CreateEvidenceStateSummary(contract, targetChecks, issueCaptures),
                Criteria = selectedKinds.Contains(TransformInspectKinds.Criteria)
                    ? CreateCriteriaSummary(currentContract, diagnostics)
                    : null,
                Scope = selectedKinds.Contains(TransformInspectKinds.Scope)
                    ? CreateScopeSummary(targetChecks)
                    : null,
                IssueCaptures = selectedKinds.Contains(TransformInspectKinds.Scope) && issueCaptures.Count > 0
                    ? issueCaptures
                    : null,
                IssueEvidence = hasIssues
                    && (selectedKinds.Contains(TransformInspectKinds.Scope)
                        || selectedKinds.Contains(TransformInspectKinds.Changes))
                    && issueEvidence.Count > 0
                    ? issueEvidence
                    : null,
                Patterns = selectedKinds.Contains(TransformInspectKinds.Patterns)
                    ? CreatePatternSummary(targetChecks)
                    : null,
                Validations = selectedKinds.Contains(TransformInspectKinds.Validations)
                    ? CreateValidationSummary(targetChecks, validations.Count)
                    : null,
                Changes = selectedKinds.Contains(TransformInspectKinds.Changes)
                    ? CreateChangeSummary(targetChecks)
                    : null,
                Diagnostics = diagnostics,
                Targets = outputTargets,
                NextActions = BuildInspectNextActions(transform.Name, summary, diagnostics)
            };
        }

        /// <summary>
        /// Adds a diagnostic when a issue-focused transform has not established a durable issue workset yet.
        /// </summary>
        private static void AddMissingIssueMaterializationDiagnostic(
            bool hasIssues,
            IReadOnlyList<TransformIssueCapture> captures,
            List<TransformDiagnostic> diagnostics)
        {
            if (!hasIssues || (captures?.Count ?? 0) > 0) {
                return;
            }
            diagnostics.Add(new TransformDiagnostic {
                Severity = "warning",
                Code = "issue-workset-not-materialized",
                Message = "The issue workset has not been materialized by a transform iteration yet.",
                Suggestion = "Run `compose transform run <id> --targets <selector> --dry-run --json` to preview issue scope, or run the transform to persist issue captures."
            });
        }

        /// <summary>
        /// Adds diagnostics for seed capture health.
        /// </summary>
        private static void AddIssueCaptureDiagnostics(
            IReadOnlyList<TransformIssueCapture> captures,
            List<TransformDiagnostic> diagnostics)
        {
            foreach (var capture in captures ?? []) {
                if (string.Equals(capture.Status, TransformIssueCapture.StatusFailed, StringComparison.OrdinalIgnoreCase)) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = capture.ErrorCode ?? "issue-capture-failed",
                        Message = $"Issue import `{capture.IssueImportId}` could not be captured: {capture.ErrorMessage ?? "unknown error"}.",
                        Suggestion = "Fix the issue import before running a issue-focused transform."
                    });
                    continue;
                }
                if (capture.RowCount == 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "warning",
                        Code = "issue-empty",
                        Message = $"Issue import `{capture.IssueImportId}` did not contain rows.",
                        Suggestion = "Confirm the issue CSV is from the intended iteration and contains unresolved diagnostics."
                    });
                }
                if (capture.IssueFileCount == 0 && capture.RowCount > 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "issue-no-files",
                        Message = $"Issue import `{capture.IssueImportId}` did not produce any in-scope issue files.",
                        Suggestion = "Check scope.include, scope.exclude, and issue file paths."
                    });
                }
                if (capture.IssueCount == 0 && capture.RowCount > 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "issue-no-locations",
                        Message = $"Issue import `{capture.IssueImportId}` did not produce any in-scope issue spans.",
                        Suggestion = "Check target selection, target paths, scope.include, scope.exclude, and issue file paths."
                    });
                }
                var outOfScopeCount = capture.IssueFiles.Count(seed => !seed.InScope);
                if (outOfScopeCount > 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "warning",
                        Code = "issue-out-of-scope-files",
                        Message = $"Issue import `{capture.IssueImportId}` produced {outOfScopeCount} out-of-scope issue file(s).",
                        Suggestion = "Adjust the contract scope or issue input if these files should be fixed."
                    });
                }
            }
        }

        /// <summary>
        /// Builds the evidence-state summary from current inspection evidence.
        /// </summary>
        private static TransformEvidenceStateSummary CreateEvidenceStateSummary(
            TransformContract contract,
            IReadOnlyList<TransformInspectTarget> targetChecks,
            IReadOnlyList<TransformIssueCapture> issueCaptures)
        {
            var stateCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var hasIssues = contract?.Scope.HasIssueAuthority == true;
            if (hasIssues) {
                AddIssueWorksetEvidenceStates(stateCounts, targetChecks, issueCaptures, contract.Scope.Issues?.Imports?.Count ?? 0);
            }
            else {
                AddPatternInstanceEvidenceStates(stateCounts, targetChecks);
            }
            return new TransformEvidenceStateSummary {
                HasIssues = hasIssues,
                RequirementCount = stateCounts.Values.Sum(),
                IssueFileCount = issueCaptures?.Sum(capture => capture.IssueFileCount) ?? 0,
                IssueCount = issueCaptures?.Sum(capture => capture.IssueCount) ?? 0,
                States = [.. stateCounts
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => new TransformCount { Name = pair.Key, Count = pair.Value })]
            };
        }

        /// <summary>
        /// Derives evidence states from deterministic pattern instances.
        /// </summary>
        private static void AddPatternInstanceEvidenceStates(
            Dictionary<string, int> stateCounts,
            IReadOnlyList<TransformInspectTarget> targetChecks)
        {
            foreach (var instance in (targetChecks ?? [])
                .SelectMany(target => target.Patterns ?? [])
                .SelectMany(pattern => pattern.Instances ?? [])) {
                AddEvidenceState(stateCounts, instance.Status);
            }
        }

        /// <summary>
        /// Derives issue-workset evidence states from issue files and changed-file evidence.
        /// </summary>
        private static void AddIssueWorksetEvidenceStates(
            Dictionary<string, int> stateCounts,
            IReadOnlyList<TransformInspectTarget> targetChecks,
            IReadOnlyList<TransformIssueCapture> issueCaptures,
            int declaredIssueImportCount)
        {
            if ((issueCaptures?.Count ?? 0) == 0) {
                for (int i = 0; i < Math.Max(1, declaredIssueImportCount); i++) {
                    AddEvidenceState(stateCounts, TransformIssueEvidenceStatuses.Unverified);
                }
                return;
            }
            var issueEvidence = (targetChecks ?? [])
                .Select(target => target.IssueEvidence)
                .Where(capture => capture is not null)
                .ToList();
            var evidenceRowsByIssue = issueEvidence
                .SelectMany(capture => capture.Rows ?? [])
                .GroupBy(row => $"{row.IssueCaptureId}\u001f{row.IssueRowOrdinal}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var capture in issueCaptures) {
                if (string.Equals(capture.Status, TransformIssueCapture.StatusFailed, StringComparison.OrdinalIgnoreCase)) {
                    AddEvidenceState(stateCounts, TransformEvidenceStates.Error);
                    continue;
                }
                if (capture.Issues.Count == 0) {
                    AddEvidenceState(
                        stateCounts,
                        capture.RowCount == 0
                            ? TransformIssueEvidenceStatuses.Unverified
                            : TransformEvidenceStates.Error);
                    continue;
                }
                foreach (var seed in capture.Issues) {
                    if (!seed.InScope) {
                        AddEvidenceState(stateCounts, TransformIssueEvidenceStatuses.Unresolved);
                    }
                    else {
                        var key = $"{capture.CaptureId}\u001f{seed.RowOrdinal}";
                        AddEvidenceState(
                            stateCounts,
                            evidenceRowsByIssue.TryGetValue(key, out var evidenceRow)
                                ? evidenceRow.Status
                                : TransformIssueEvidenceStatuses.Unverified);
                    }
                }
            }
        }

        /// <summary>
        /// Increments an evidence state count.
        /// </summary>
        private static void AddEvidenceState(Dictionary<string, int> stateCounts, string state)
        {
            stateCounts.TryGetValue(state, out int count);
            stateCounts[state] = count + 1;
        }

        /// <summary>
        /// Parses the requested inspection section selector into normalized kind names.
        /// </summary>
        private static HashSet<string> ParseInspectKinds(string kindSelector)
        {
            var raw = string.IsNullOrWhiteSpace(kindSelector)
                ? TransformInspectKinds.All
                : kindSelector.Trim();
            var requested = raw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(kind => kind.ToLowerInvariant())
                .ToList();
            if (requested.Count == 0 || requested.Contains(TransformInspectKinds.All)) {
                requested = [
                    TransformInspectKinds.Criteria,
                    TransformInspectKinds.Scope,
                    TransformInspectKinds.Patterns,
                    TransformInspectKinds.Validations,
                    TransformInspectKinds.Changes
                ];
            }
            var allowed = new HashSet<string>([
                TransformInspectKinds.Criteria,
                TransformInspectKinds.Scope,
                TransformInspectKinds.Patterns,
                TransformInspectKinds.Validations,
                TransformInspectKinds.Changes
            ], StringComparer.OrdinalIgnoreCase);
            foreach (var kind in requested) {
                if (!allowed.Contains(kind)) {
                    throw new InvalidOperationException(
                        $"Unknown inspection section `{kind}`. Use all, criteria, scope, patterns, validations, or changes.");
                }
            }
            return new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Normalizes target-group evidence-cluster display options.
        /// </summary>
        private static TargetGroupEvidenceClusterOptions NormalizeTargetGroupEvidenceClusterOptions(
            TransformInspectRequest request,
            List<TransformDiagnostic> diagnostics)
        {
            var mode = string.IsNullOrWhiteSpace(request.EvidenceClusters)
                ? TargetGroupEvidenceClustersCompact
                : request.EvidenceClusters.Trim().ToLowerInvariant();
            if (mode is not TargetGroupEvidenceClustersCompact and not TargetGroupEvidenceClustersAll) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "check_invalid_evidence_clusters_mode",
                    Message = $"Unknown evidence-clusters mode `{request.EvidenceClusters}`.",
                    Suggestion = "Use --evidence-clusters compact or --evidence-clusters all."
                });
                mode = TargetGroupEvidenceClustersCompact;
            }
            var limit = request.EvidenceClusterLimit ?? TargetGroupEvidenceClusterLimit;
            if (request.EvidenceClusterLimit is <= 0) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "check_invalid_evidence_cluster_limit",
                    Message = "--evidence-cluster-limit must be greater than zero.",
                    Suggestion = "Use a positive compact limit, for example --evidence-cluster-limit 12."
                });
                limit = TargetGroupEvidenceClusterLimit;
            }
            return new TargetGroupEvidenceClusterOptions {
                Mode = mode,
                Limit = limit
            };
        }

        /// <summary>
        /// Selects the patterns covered by the inspection request.
        /// </summary>
        private static IReadOnlyList<ChangePattern> SelectInspectPatterns(
            IReadOnlyList<ChangePattern> patterns,
            string patternSelector,
            string transformName)
        {
            if (string.IsNullOrWhiteSpace(patternSelector)
                || string.Equals(patternSelector, TransformInspectKinds.All, StringComparison.OrdinalIgnoreCase)) {
                return patterns ?? [];
            }
            return [ResolvePattern(patterns ?? [], patternSelector, transformName)];
        }

        /// <summary>
        /// Selects the contract validations covered by the inspection request.
        /// </summary>
        private static IReadOnlyList<TransformContractValidation> SelectInspectValidations(
            IReadOnlyList<TransformContractValidation> validations,
            string validationSelector,
            string transformName)
        {
            validations ??= [];
            if (string.IsNullOrWhiteSpace(validationSelector)
                || string.Equals(validationSelector, TransformInspectKinds.All, StringComparison.OrdinalIgnoreCase)) {
                return validations;
            }
            var validation = validations.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, validationSelector, StringComparison.OrdinalIgnoreCase));
            return validation is not null
                ? [validation]
                : throw new FileNotFoundException(
                    $"Validation `{validationSelector}` was not found in transform `{transformName}`.");
        }

        /// <summary>
        /// Creates the inspection projection for one target.
        /// </summary>
        private static TransformInspectTarget CreateInspectTarget(
            Transform transform,
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            IReadOnlyList<ChangePattern> patterns,
            IReadOnlyList<TransformContractValidation> validations)
        {
            return new TransformInspectTarget {
                TargetId = target.Id,
                Status = snapshot.TargetStatus.ToBackgroundTaskStatus(),
                DecisionKind = snapshot.State.DecisionKind,
                DecisionOutcome = snapshot.State.DecisionOutcome,
                DecisionTags = snapshot.State.DecisionTags ?? [],
                Scope = new TransformScopeCheck {
                    TargetId = target.Id,
                    WorkspaceDirectory = target.WorkspaceDirectory,
                    WorkspaceExists = !string.IsNullOrWhiteSpace(target.WorkspaceDirectory) && Directory.Exists(target.WorkspaceDirectory),
                    ProjectPath = target.ProjectPath,
                    Status = snapshot.TargetStatus.ToBackgroundTaskStatus(),
                    DecisionKind = snapshot.State.DecisionKind,
                    WriteBoundary = transform.FilterSettings.IncludedPatterns.Length > 0
                        ? transform.FilterSettings.IncludedPatterns
                        : transform.LoadTransformContract()?.Scope?.Include ?? []
                },
                ChangedFiles = [.. snapshot.ChangedFiles
                    .Select(file => new ChangedFileSummary {
                        TransformId = transform.Id,
                        TargetId = target.Id,
                        FilePath = file.FilePath,
                        RelativeFilePath = GetRelativePath(target.WorkspaceDirectory, file.FilePath),
                        ChangeType = file.ChangeType
                    })
                    .OrderBy(file => file.RelativeFilePath, StringComparer.OrdinalIgnoreCase)],
                FileEvidenceHealth = snapshot.FileEvidenceHealth,
                IssueEvidence = snapshot.IssueEvidenceCapture,
                Validations = [.. validations.Select(validation => CreateValidationCheck(snapshot, validation))],
                Patterns = [.. patterns.Select(pattern => CreatePatternEvidence(pattern, snapshot.PatternInstances))]
            };
        }

        /// <summary>
        /// Removes unrequested target details after complete evidence has been used for aggregate summaries.
        /// </summary>
        private static TransformInspectTarget SelectInspectTargetSections(
            TransformInspectTarget target,
            IReadOnlySet<string> selectedKinds)
        {
            var includeScope = selectedKinds.Contains(TransformInspectKinds.Scope);
            var includeChanges = selectedKinds.Contains(TransformInspectKinds.Changes);
            return target with {
                Scope = includeScope ? target.Scope : null,
                ChangedFiles = includeChanges ? target.ChangedFiles : null,
                FileEvidenceHealth = includeChanges ? target.FileEvidenceHealth : null,
                IssueEvidence = includeScope || includeChanges ? target.IssueEvidence : null,
                Validations = selectedKinds.Contains(TransformInspectKinds.Validations) ? target.Validations : null,
                Patterns = selectedKinds.Contains(TransformInspectKinds.Patterns) ? target.Patterns : null
            };
        }

        /// <summary>
        /// Adds warning diagnostics for targets with incomplete changed-file evidence.
        /// </summary>
        private static void AddFileEvidenceDiagnostics(
            IReadOnlyList<TransformInspectTarget> targets,
            HashSet<string> selectedKinds,
            List<TransformDiagnostic> diagnostics)
        {
            if (!selectedKinds.Contains(TransformInspectKinds.Changes)) {
                return;
            }
            foreach (var target in targets.Where(target => IsDegradedFileEvidence(target.FileEvidenceHealth))) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "warning",
                    Code = target.FileEvidenceHealth.ReasonCode,
                    Message = $"Target `{target.TargetId}`: {target.FileEvidenceHealth.Summary}",
                    Suggestion = "Inspect the current workspace diff and edit audit before relying on changed-file evidence for review."
                });
            }
        }

        /// <summary>
        /// Returns whether the compact file-evidence health represents an incomplete capture.
        /// </summary>
        private static bool IsDegradedFileEvidence(TransformFileEvidenceHealth health) =>
            string.Equals(health?.Status, TransformFileEvidence.StatusDegraded, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Creates the inspection projection for one validation on one target.
        /// </summary>
        private static TransformValidationCheck CreateValidationCheck(
            TargetExecutionSnapshot snapshot,
            TransformContractValidation validation)
        {
            var latest = (snapshot?.ValidationResults ?? [])
                .LastOrDefault(result =>
                    string.Equals(result.ValidationId, validation.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(result.ContractCommand, validation.Command, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(result.Command, validation.Command, StringComparison.OrdinalIgnoreCase));
            var isStale = IsStaleValidationResult(snapshot, latest);
            var status = latest is null
                ? "missing"
                : IsMissingValidationResult(latest)
                    ? "missing"
                    : isStale
                        ? "missing"
                        : latest.Passed ? "passed" : "failed";
            return new TransformValidationCheck {
                ValidationId = validation.Id,
                Description = validation.Description,
                Command = validation.Command,
                Status = status,
                Freshness = isStale ? "stale" : latest is null || status is "missing" ? "unknown" : "current",
                Authority = latest is null ? "derived" : "shell-validation",
                LatestResult = latest
            };
        }

        /// <summary>
        /// Returns true when validation evidence was captured for an older source revision.
        /// </summary>
        private static bool IsStaleValidationResult(
            TargetExecutionSnapshot snapshot,
            TransformValidationResult latest)
        {
            if (snapshot is null || latest is null) {
                return false;
            }
            return latest.SourceRevision != Math.Max(0, snapshot.State?.SourceRevision ?? 0);
        }

        /// <summary>
        /// Returns true when validation evidence should remain missing instead of passed/failed.
        /// </summary>
        private static bool IsMissingValidationResult(TransformValidationResult result)
        {
            var status = result?.Status?.Trim().ToLowerInvariant();
            return status is "unknown" or "observed" or "error" or "timeout" or "cancelled" or "rejected";
        }

        /// <summary>
        /// Creates pattern evidence for one target.
        /// </summary>
        private static TransformPatternEvidence CreatePatternEvidence(
            ChangePattern pattern,
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            var formEvidence = pattern.EnumerateForms()
                .Select(form => CreatePatternFormEvidence(pattern, form.Name, form.Form))
                .ToList();
            return new TransformPatternEvidence {
                PatternId = pattern.Id,
                Title = pattern.Title,
                PatternRole = ChangePatternRules.GetPatternRole(pattern),
                Description = pattern.Description,
                Globs = pattern.Globs,
                Forms = formEvidence,
                Instances = [.. (patternInstances ?? [])
                    .Where(instance => string.Equals(instance.PatternId, pattern.Id, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)]
            };
        }

        /// <summary>
        /// Creates evidence for one pattern form on one target.
        /// </summary>
        private static TransformPatternFormEvidence CreatePatternFormEvidence(
            ChangePattern pattern,
            string formName,
            ChangePatternForm form)
        {
            return new TransformPatternFormEvidence {
                Form = formName,
                PatternRole = ChangePatternRules.GetPatternRole(pattern),
                FormRole = ChangePatternRules.GetFormRole(pattern, formName),
                ExpectedPresence = ChangePatternRules.GetExpectedPresence(pattern, formName),
                Kind = form?.Kind
            };
        }

        /// <summary>
        /// Creates the top-level inspection summary from target inspections and diagnostics.
        /// </summary>
        private static TransformInspectSummary CreateInspectSummary(
            IReadOnlyList<TransformInspectTarget> targets,
            IReadOnlyList<TransformDiagnostic> diagnostics)
        {
            int failedValidations = targets.Sum(target => target.FailedValidationCount ?? 0);
            int missingValidations = targets.Sum(target => target.MissingValidationCount ?? 0);
            int unresolvedPatterns = targets.Sum(target => target.UnresolvedPatternCount ?? 0);
            int unverifiedPatterns = targets.Sum(target => target.UnverifiedPatternCount ?? 0);
            int resolvedPatterns = targets.Sum(target => target.ResolvedPatternCount ?? 0);
            int changedFiles = targets.Sum(target => target.ChangedFileCount ?? 0);
            int fileEvidenceWarnings = targets.Count(target => IsDegradedFileEvidence(target.FileEvidenceHealth));
            string status = diagnostics.Any(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))
                || unresolvedPatterns > 0
                ? "failed"
                : failedValidations > 0
                    || unverifiedPatterns > 0
                    || fileEvidenceWarnings > 0
                    ? "warning"
                    : missingValidations > 0
                        ? "unknown"
                        : "passed";
            return new TransformInspectSummary {
                Status = status,
                TargetCount = targets.Count,
                DiagnosticCount = diagnostics.Count,
                FailedValidationCount = failedValidations,
                MissingValidationCount = missingValidations,
                UnresolvedPatternCount = unresolvedPatterns,
                UnverifiedPatternCount = unverifiedPatterns,
                ResolvedPatternCount = resolvedPatterns,
                ChangedFileCount = changedFiles
            };
        }

        /// <summary>
        /// Downgrades a passed inspection when the target selector did not resolve complete target coverage.
        /// </summary>
        private static TransformInspectSummary PromoteInspectSummaryForTargetGroupCoverage(
            TransformInspectSummary summary,
            TransformInspectTargetGroup targetGroup)
        {
            if (targetGroup is null
                || string.Equals(targetGroup.Coverage, "complete", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(summary.Status, "passed", StringComparison.OrdinalIgnoreCase)) {
                return summary;
            }
            return summary with {
                Status = targetGroup.ResolvedTargetCount == 0 ? "unknown" : "warning"
            };
        }

        /// <summary>
        /// Creates the criteria inspection summary.
        /// </summary>
        private static TransformInspectKindSummary CreateCriteriaSummary(
            TransformContract contract,
            IReadOnlyList<TransformDiagnostic> diagnostics)
        {
            int errorCount = diagnostics.Count(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
            return new TransformInspectKindSummary {
                Status = contract is null ? "not_applicable" : errorCount > 0 ? "failed" : "passed",
                Freshness = "current",
                Authority = "compose-deterministic",
                TotalCount = diagnostics.Count,
                FailedCount = errorCount,
                WarningCount = diagnostics.Count(diagnostic => string.Equals(diagnostic.Severity, "warning", StringComparison.OrdinalIgnoreCase)),
                Notes = contract is null ? ["No contract supplied; this review describes existing changes."] : [
                    $"{contract.ExpectedPatterns.Count} pattern(s)",
                    $"{contract.Validations.Count} validation(s)",
                    $"{contract.Requirements.Count} requirement(s)"
                ]
            };
        }

        /// <summary>
        /// Creates the scope inspection summary.
        /// </summary>
        private static TransformInspectKindSummary CreateScopeSummary(IReadOnlyList<TransformInspectTarget> targets)
        {
            int missing = targets.Count(target => target.Scope?.WorkspaceExists != true);
            return new TransformInspectKindSummary {
                Status = missing > 0 ? "failed" : "passed",
                Freshness = "current",
                Authority = "compose-deterministic",
                TotalCount = targets.Count,
                PassedCount = targets.Count - missing,
                FailedCount = missing
            };
        }

        /// <summary>
        /// Creates the pattern inspection summary.
        /// </summary>
        private static TransformInspectKindSummary CreatePatternSummary(IReadOnlyList<TransformInspectTarget> targets)
        {
            var instances = targets
                .SelectMany(target => target.Patterns ?? [])
                .SelectMany(pattern => pattern.Instances ?? [])
                .ToList();
            int failed = instances.Count(instance =>
                string.Equals(instance.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal));
            int warning = instances.Count(instance =>
                string.Equals(instance.Status, ChangePatternInstanceStatuses.Unverified, StringComparison.Ordinal));
            return new TransformInspectKindSummary {
                Status = failed > 0 ? "failed" : warning > 0 ? "warning" : "passed",
                Freshness = "current",
                Authority = "compose-deterministic",
                TotalCount = instances.Count,
                PassedCount = instances.Count - failed - warning,
                FailedCount = failed,
                WarningCount = warning
            };
        }

        /// <summary>
        /// Creates the validation inspection summary.
        /// </summary>
        private static TransformInspectKindSummary CreateValidationSummary(
            IReadOnlyList<TransformInspectTarget> targets,
            int validationCount)
        {
            var validations = targets.SelectMany(target => target.Validations ?? []).ToList();
            int failed = validations.Count(validation => validation.Status == "failed");
            int missing = validations.Count(validation => validation.Status == "missing");
            bool stale = validations.Any(validation => validation.Freshness == "stale");
            return new TransformInspectKindSummary {
                Status = failed > 0 ? "failed" : missing > 0 && validationCount > 0 ? "unknown" : "passed",
                Freshness = stale ? "stale" : missing > 0 && validationCount > 0 ? "unknown" : "current",
                Authority = validations.Any(validation => validation.Authority == "shell-validation") ? "shell-validation" : "derived",
                TotalCount = validations.Count,
                PassedCount = validations.Count(validation => validation.Status == "passed"),
                FailedCount = failed,
                UnknownCount = missing
            };
        }

        /// <summary>
        /// Creates the changed-file inspection summary.
        /// </summary>
        private static TransformInspectKindSummary CreateChangeSummary(IReadOnlyList<TransformInspectTarget> targets)
        {
            int changed = targets.Sum(target => target.ChangedFileCount ?? 0);
            var degradedTargets = targets
                .Where(target => IsDegradedFileEvidence(target.FileEvidenceHealth))
                .ToList();
            var notes = new List<string> {
                changed == 0 ? "No changed files observed." : $"{changed} changed file(s) observed."
            };
            notes.AddRange(degradedTargets
                .Select(target => target.FileEvidenceHealth.Summary)
                .Where(summary => !string.IsNullOrWhiteSpace(summary))
                .Distinct(StringComparer.Ordinal));
            return new TransformInspectKindSummary {
                Status = degradedTargets.Count > 0 ? "warning" : "passed",
                Freshness = "volatile",
                Authority = "copilot-workspace-diff",
                TotalCount = changed,
                PassedCount = changed,
                WarningCount = degradedTargets.Count,
                Notes = notes
            };
        }

        /// <summary>
        /// Creates target-group drill-down evidence for target-group scoped inspections.
        /// </summary>
        private static TransformInspectTargetGroup CreateInspectTargetGroup(
            string transformName,
            TransformTargetResolutionResult targetResolution,
            IReadOnlyList<TransformInspectTarget> targets,
            TargetGroupEvidenceClusterOptions evidenceClusterOptions)
        {
            var targetGroup = targetResolution.TargetGroup;
            if (targetGroup is null) return null;
            var unresolvedTargetIds = targetResolution.UnresolvedTargetIds ?? [];
            var evidenceClusters = CreateTargetGroupEvidenceClusters(transformName, targetGroup.TargetSelector, targets);
            var selectedEvidenceClusters = SelectTargetGroupEvidenceClustersForOutput(evidenceClusters, evidenceClusterOptions);
            var evidenceClusterCoverage = CreateTargetGroupEvidenceClusterCoverage(evidenceClusters, selectedEvidenceClusters);
            return new TransformInspectTargetGroup {
                Id = targetGroup.Id,
                Title = targetGroup.Title,
                Basis = targetGroup.Basis,
                TargetSelector = targetGroup.TargetSelector,
                TargetCount = targetGroup.TargetCount,
                ResolvedTargetCount = targets.Count,
                Coverage = targets.Count == targetGroup.TargetCount && unresolvedTargetIds.Count == 0
                    ? "complete"
                    : "partial",
                UnresolvedTargetIds = [.. unresolvedTargetIds.OrderBy(target => target, StringComparer.OrdinalIgnoreCase)],
                Signals = targetGroup.Signals,
                RepresentativeTargets = SelectRepresentativeTargets(targets),
                Homogeneity = CreateTargetGroupHomogeneity(targets),
                EvidenceClusterCount = evidenceClusters.Count,
                EvidenceClustersTruncated = evidenceClusters.Count > selectedEvidenceClusters.Count,
                EvidenceClusters = selectedEvidenceClusters,
                EvidenceRollups = CreateTargetGroupEvidenceRollups(evidenceClusters),
                EvidenceClusterCoverage = evidenceClusterCoverage,
                HiddenClustersSummary = CreateTargetGroupHiddenClusterSummary(evidenceClusters, selectedEvidenceClusters),
                EvidenceClusterNextActions = CreateTargetGroupEvidenceClusterNextActions(
                    transformName,
                    targetGroup.TargetSelector,
                    evidenceClusterCoverage),
                Decision = CreateTargetGroupDecisionSummary(targets),
                Validations = CreateTargetGroupValidationSummaries(targets),
                ChangedFiles = CreateTargetGroupChangedFileSummary(targets),
                Patterns = CreateTargetGroupPatternSummary(targets)
            };
        }

        /// <summary>
        /// Selects deterministic representative targets with distinct evidence signatures first.
        /// </summary>
        private static IReadOnlyList<string> SelectRepresentativeTargets(IReadOnlyList<TransformInspectTarget> targets)
        {
            var selected = targets
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(CreateTargetEvidenceSignature, StringComparer.OrdinalIgnoreCase)
                .Select(target => target.TargetId)
                .Take(TargetGroupRepresentativeLimit)
                .ToList();
            if (selected.Count < TargetGroupRepresentativeLimit) {
                selected.AddRange(targets
                    .Select(target => target.TargetId)
                    .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                    .Where(target => !selected.Contains(target, StringComparer.OrdinalIgnoreCase))
                    .Take(TargetGroupRepresentativeLimit - selected.Count));
            }
            return selected;
        }

        /// <summary>
        /// Creates a compact signature used only to diversify representative target selection.
        /// </summary>
        private static string CreateTargetEvidenceSignature(TransformInspectTarget target)
        {
            var tags = string.Join(",", (target.DecisionTags ?? [])
                .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase));
            var failedValidations = string.Join(",", (target.Validations ?? [])
                .Where(validation => validation.Status == "failed")
                .OrderBy(validation => validation.ValidationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(validation => validation.LatestResult?.ExitCode ?? int.MinValue)
                .Select(validation => $"{validation.ValidationId}:{validation.Status}:{validation.LatestResult?.ExitCode.ToString() ?? "none"}"));
            var missingValidations = string.Join(",", (target.Validations ?? [])
                .Where(validation => validation.Status == "missing")
                .OrderBy(validation => validation.ValidationId, StringComparer.OrdinalIgnoreCase)
                .Select(validation => validation.ValidationId));
            return $"{target.DecisionKind?.ToString() ?? "none"}|{tags}|{failedValidations}|{missingValidations}";
        }

        /// <summary>
        /// Creates homogeneity classification for target-group target evidence.
        /// </summary>
        private static TransformInspectTargetGroupHomogeneity CreateTargetGroupHomogeneity(IReadOnlyList<TransformInspectTarget> targets)
        {
            if (targets.Count == 0) {
                return new TransformInspectTargetGroupHomogeneity {
                    Classification = "empty",
                    Basis = "No targets were resolved for this target group.",
                    DominantTargetCount = 0,
                    MixedSignals = []
                };
            }
            var decisionCounts = targets
                .GroupBy(target => target.DecisionKind?.ToString() ?? "none", StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Count())
                .OrderDescending()
                .ToList();
            var tagCounts = targets
                .SelectMany(target => target.DecisionTags ?? [])
                .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Count())
                .OrderDescending()
                .ToList();
            var failedValidationCounts = targets
                .SelectMany(target => (target.Validations ?? [])
                    .Where(validation => validation.Status == "failed")
                    .Select(validation => new { target.TargetId, validation.ValidationId }))
                .GroupBy(entry => entry.ValidationId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Select(entry => entry.TargetId).Distinct(StringComparer.OrdinalIgnoreCase).Count())
                .OrderDescending()
                .ToList();
            var validationSignatureCounts = targets
                .GroupBy(CreateTargetValidationSignature, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Count())
                .OrderDescending()
                .ToList();
            int dominantDecisionCount = decisionCounts.FirstOrDefault();
            int dominantTagCount = tagCounts.FirstOrDefault();
            int dominantValidationCount = failedValidationCounts.FirstOrDefault();
            int dominantValidationSignatureCount = validationSignatureCounts.FirstOrDefault();
            int dominantTargetCount = Math.Max(dominantDecisionCount, Math.Max(dominantTagCount, dominantValidationCount));
            bool sharedDecision = decisionCounts.Count <= 1 || dominantDecisionCount == targets.Count;
            bool sharedTag = dominantTagCount == targets.Count;
            bool sharedFailedValidation = dominantValidationCount == targets.Count;
            bool sharedValidationSignature = dominantValidationSignatureCount == targets.Count;
            var mixedSignals = new List<string>();
            if (!sharedDecision) mixedSignals.Add("decision-decisions");
            if (!sharedTag) mixedSignals.Add("decision-tags");
            if (!sharedFailedValidation) mixedSignals.Add("validation-failures");
            if (!sharedValidationSignature) mixedSignals.Add("validation-signatures");
            string classification = sharedDecision && sharedTag && sharedFailedValidation && sharedValidationSignature
                ? "homogeneous"
                : sharedDecision && (sharedTag || dominantValidationCount >= Math.Ceiling(targets.Count * 0.7))
                    ? "mostly-homogeneous"
                    : "mixed";
            string basis = classification switch {
                "homogeneous" => "Targets share decision, decision tag, dominant failed validation, and validation signature.",
                "mostly-homogeneous" => "Targets share the main decision and validation signal, but detailed validation evidence varies.",
                _ => "Targets have mixed decision or validation evidence."
            };
            return new TransformInspectTargetGroupHomogeneity {
                Classification = classification,
                Basis = basis,
                DominantTargetCount = dominantTargetCount,
                MixedSignals = [.. mixedSignals]
            };
        }

        /// <summary>
        /// Creates a validation signature used for homogeneity classification.
        /// </summary>
        private static string CreateTargetValidationSignature(TransformInspectTarget target)
        {
            return string.Join(",", (target.Validations ?? [])
                .Where(validation => validation.Status is "failed" or "missing")
                .OrderBy(validation => validation.ValidationId, StringComparer.OrdinalIgnoreCase)
                .Select(validation => $"{validation.ValidationId}:{validation.Status}:{validation.LatestResult?.ExitCode.ToString() ?? "none"}"));
        }

        /// <summary>
        /// Creates an explicit cluster observation for targets without selected evidence.
        /// </summary>
        private static TargetGroupEvidenceObservation CreateNoEvidenceObservation(TransformInspectTarget target)
        {
            var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                Kind = TransformEvidenceObservationKinds.NoEvidence,
                Source = EvidenceSignatureSources.EvidenceGap,
                RepresentativeFiles = [.. (target.ChangedFiles ?? [])
                    .Select(file => file.RelativeFilePath)
                    .Where(file => !string.IsNullOrWhiteSpace(file))]
            });
            return new TargetGroupEvidenceObservation {
                Key = CreateTargetGroupEvidenceObservationKey(TransformEvidenceObservationKinds.NoEvidence),
                Kind = TransformEvidenceObservationKinds.NoEvidence,
                Title = "No selected evidence in selected inspection sections",
                Basis = "The target resolved for the target group, but the selected inspection sections did not expose validation, pattern, or decision evidence.",
                EvidenceCategory = CreateTargetGroupEvidenceSignatureEvidenceCategory(signature),
                TargetId = target.TargetId,
                EvidenceSignature = signature
            };
        }

        /// <summary>
        /// Creates deterministic overlapping evidence clusters from target evidence.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> CreateTargetGroupEvidenceClusters(
            string transformName,
            string targetSelector,
            IReadOnlyList<TransformInspectTarget> targets)
        {
            var targetIds = targets
                .Select(target => target.TargetId)
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .ToList();
            var observations = targets
                .SelectMany(target => CreateTargetGroupEvidenceObservations(target, targetIds))
                .ToList();
            var targetsWithEvidence = observations
                .Select(observation => observation.TargetId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            observations.AddRange(targets
                .Where(target => !targetsWithEvidence.Contains(target.TargetId))
                .Select(CreateNoEvidenceObservation));
            var clusters = observations
                .GroupBy(observation => observation.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => CreateTargetGroupEvidenceCluster(transformName, targetSelector, group))
                .ToList();
            return RankTargetGroupEvidenceClusters(clusters);
        }

        /// <summary>
        /// Creates deterministic display rollups over all evidence clusters.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceRollup> CreateTargetGroupEvidenceRollups(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters)
        {
            if (clusters.Count == 0) return [];
            return [.. clusters
                .GroupBy(CreateTargetGroupEvidenceRollupGroupingKey, StringComparer.OrdinalIgnoreCase)
                .Select(CreateTargetGroupEvidenceRollup)
                .Where(rollup => rollup.ClusterCount > 1 || rollup.Signals.Count > 1)
                .OrderBy(rollup => rollup.FirstRank)
                .ThenBy(rollup => GetTargetGroupEvidenceClusterOrder(rollup.Kind))
                .ThenByDescending(rollup => rollup.TargetCount)
                .ThenBy(rollup => rollup.Title, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Creates one deterministic display rollup from related evidence clusters.
        /// </summary>
        private static TransformInspectTargetGroupEvidenceRollup CreateTargetGroupEvidenceRollup(
            IGrouping<string, TransformInspectTargetGroupEvidenceCluster> group)
        {
            var clusters = group
                .OrderBy(cluster => cluster.ExplanatoryRank)
                .ThenBy(cluster => cluster.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var first = clusters.First();
            var targetIds = clusters
                .SelectMany(cluster => cluster.TargetIds ?? [])
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new TransformInspectTargetGroupEvidenceRollup {
                Key = $"v1:{first.Kind}:{CreateTargetGroupEvidenceObservationFingerprint(group.Key)}",
                Kind = first.Kind,
                Title = CreateTargetGroupEvidenceRollupTitle(first),
                EvidenceCategory = CreateTargetGroupEvidenceRollupEvidenceCategory(first),
                Specificity = CreateTargetGroupEvidenceRollupSpecificity(clusters),
                ValidationId = string.Equals(first.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : first.ValidationId,
                ClusterCount = clusters.Count,
                TargetCount = targetIds.Count,
                RepresentativeTargets = [.. targetIds.Take(TargetGroupRepresentativeLimit)],
                Signals = CreateTargetGroupEvidenceRollupSignals(clusters),
                ClusterIds = [.. clusters.Select(cluster => cluster.Id)],
                FirstRank = clusters.Min(cluster => cluster.ExplanatoryRank)
            };
        }

        /// <summary>
        /// Creates deterministic evidence summaries for an evidence rollup.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceRollupSignal> CreateTargetGroupEvidenceRollupSignals(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters)
        {
            return [.. clusters
                .GroupBy(CreateTargetGroupEvidenceRollupSignalLabel, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var groupedClusters = group
                        .OrderBy(cluster => cluster.ExplanatoryRank)
                        .ThenBy(cluster => cluster.Id, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var targetIds = groupedClusters
                        .SelectMany(cluster => cluster.TargetIds ?? [])
                        .Where(target => !string.IsNullOrWhiteSpace(target))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    return new TransformInspectTargetGroupEvidenceRollupSignal {
                        Label = group.Key,
                        ClusterCount = groupedClusters.Count,
                        TargetCount = targetIds.Count,
                        RepresentativeTargets = [.. targetIds.Take(TargetGroupRepresentativeLimit)],
                        ClusterIds = [.. groupedClusters.Select(cluster => cluster.Id)]
                    };
                })
                .OrderBy(signal => clusters
                    .Where(cluster => signal.ClusterIds.Contains(cluster.Id, StringComparer.OrdinalIgnoreCase))
                    .Min(cluster => cluster.ExplanatoryRank))
                .ThenByDescending(signal => signal.TargetCount)
                .ThenBy(signal => signal.Label, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Creates a grouping key for display rollups without affecting cluster identity.
        /// </summary>
        private static string CreateTargetGroupEvidenceRollupGroupingKey(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var signature = cluster.EvidenceSignature;
            var validationKey = string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : cluster.ValidationId;
            return CreateTargetGroupEvidenceObservationKey(
                cluster.Kind,
                validationKey,
                cluster.PatternId,
                cluster.PatternForm,
                cluster.PatternInstanceStatus,
                signature?.Recognizer,
                signature?.Category ?? cluster.EvidenceCategory,
                signature?.DisplaySummary ?? signature?.DisplayTitle ?? CreateTargetGroupEvidenceRollupTitle(cluster));
        }

        /// <summary>
        /// Creates a human title for a deterministic display rollup.
        /// </summary>
        private static string CreateTargetGroupEvidenceRollupTitle(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var signature = cluster.EvidenceSignature;
            return cluster.Kind switch {
                TransformEvidenceObservationKinds.ValidationFailed when !string.IsNullOrWhiteSpace(signature?.DisplaySummary)
                    => $"{cluster.ValidationId} validation failed: {signature.DisplaySummary}",
                TransformEvidenceObservationKinds.ValidationFailed when !string.IsNullOrWhiteSpace(signature?.DisplayTitle)
                    => $"{cluster.ValidationId} validation failed: {signature.DisplayTitle}",
                TransformEvidenceObservationKinds.ValidationFailed when !string.IsNullOrWhiteSpace(signature?.Category)
                    => $"{cluster.ValidationId} validation failed: {signature.Category}",
                TransformEvidenceObservationKinds.ValidationFailed => $"{cluster.ValidationId} validation failed",
                TransformEvidenceObservationKinds.ValidationMissing => "Missing validation evidence",
                ChangePatternEvidenceVocabulary.Kind when !string.IsNullOrWhiteSpace(cluster.PatternId)
                    => $"Pattern evidence: {cluster.PatternId}",
                TransformEvidenceObservationKinds.DecisionOutcome when !string.IsNullOrWhiteSpace(signature?.DisplaySummary)
                    => $"Decision outcome evidence: {signature.DisplaySummary}",
                TransformEvidenceObservationKinds.DecisionOutcome => "Decision outcome evidence",
                TransformEvidenceObservationKinds.NoEvidence => "No selected evidence",
                _ => cluster.Title
            };
        }

        /// <summary>
        /// Creates a representative evidence category for a display rollup.
        /// </summary>
        private static string CreateTargetGroupEvidenceRollupEvidenceCategory(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var signature = cluster.EvidenceSignature;
            if (!string.IsNullOrWhiteSpace(signature?.Category)) return signature.Category;
            return cluster.EvidenceCategory;
        }

        /// <summary>
        /// Selects the strongest specificity represented by a display rollup.
        /// </summary>
        private static string CreateTargetGroupEvidenceRollupSpecificity(IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters) =>
            clusters
                .OrderByDescending(cluster => GetTargetGroupEvidenceSpecificityWeight(cluster.Specificity))
                .ThenBy(cluster => cluster.Specificity, StringComparer.OrdinalIgnoreCase)
                .Select(cluster => cluster.Specificity)
                .FirstOrDefault() ?? "weak";

        /// <summary>
        /// Creates a human label for a signal inside a display rollup.
        /// </summary>
        private static string CreateTargetGroupEvidenceRollupSignalLabel(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var signature = cluster.EvidenceSignature;
            if (!string.IsNullOrWhiteSpace(signature?.DisplayReason)) return signature.DisplayReason;
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(cluster.ValidationId)) {
                return cluster.ValidationId;
            }
            if (!string.IsNullOrWhiteSpace(signature?.ReasonCode)) return signature.ReasonCode;
            if (!string.IsNullOrWhiteSpace(cluster.PatternInstanceStatus)) return cluster.PatternInstanceStatus;
            return cluster.Title;
        }

        /// <summary>
        /// Selects a deterministic, explanatory subset of evidence clusters for compact output.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> SelectTargetGroupEvidenceClustersForOutput(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters,
            TargetGroupEvidenceClusterOptions options)
        {
            if (string.Equals(options.Mode, TargetGroupEvidenceClustersAll, StringComparison.OrdinalIgnoreCase)) return clusters;
            var limit = Math.Max(1, options.Limit);
            if (clusters.Count <= limit) return clusters;
            var selected = clusters
                .Take(limit)
                .ToList();
            var usefulMissingEvidence = clusters
                .Where(cluster => string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase))
                .Where(cluster => cluster.TargetCount > 1 || (cluster.Overlap?.TargetsNotCoveredByStrongerClusters ?? 0) > 0)
                .OrderBy(cluster => cluster.ExplanatoryRank)
                .Take(TargetGroupUsefulMissingEvidenceLimit)
                .ToList();
            foreach (var missingEvidence in usefulMissingEvidence) {
                if (selected.Any(cluster => string.Equals(cluster.Id, missingEvidence.Id, StringComparison.OrdinalIgnoreCase))) continue;
                var replacementIndex = selected
                    .Select((cluster, index) => new { Cluster = cluster, Index = index })
                    .Where(item => !usefulMissingEvidence.Any(missing => string.Equals(missing.Id, item.Cluster.Id, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(item => IsStrongValidationEvidenceCluster(item.Cluster) ? 1 : 0)
                    .ThenBy(item => item.Cluster.TargetCount)
                    .ThenByDescending(item => item.Cluster.ExplanatoryRank)
                    .Select(item => (int?)item.Index)
                    .FirstOrDefault() ?? selected.Count - 1;
                selected[replacementIndex] = missingEvidence;
            }
            return [.. selected.OrderBy(cluster => cluster.ExplanatoryRank)];
        }

        /// <summary>
        /// Creates target coverage metrics for the selected evidence cluster subset.
        /// </summary>
        private static TransformInspectTargetGroupEvidenceClusterCoverage CreateTargetGroupEvidenceClusterCoverage(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters,
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> selectedClusters)
        {
            var hiddenClusters = GetHiddenTargetGroupEvidenceClusters(clusters, selectedClusters);
            var allTargets = CreateTargetGroupEvidenceClusterTargetSet(clusters);
            var shownTargets = CreateTargetGroupEvidenceClusterTargetSet(selectedClusters);
            var hiddenTargets = CreateTargetGroupEvidenceClusterTargetSet(hiddenClusters);
            var hiddenOnlyTargetCount = hiddenTargets.Count(target => !shownTargets.Contains(target));
            var selectionNote = CreateTargetGroupEvidenceClusterSelectionNote(selectedClusters, hiddenClusters);
            return new TransformInspectTargetGroupEvidenceClusterCoverage {
                ShownClusterCount = selectedClusters.Count,
                HiddenClusterCount = hiddenClusters.Count,
                ClusteredTargetCount = allTargets.Count,
                ShownClusterCoveredTargetCount = shownTargets.Count,
                HiddenClusterCoveredTargetCount = hiddenTargets.Count,
                HiddenOnlyTargetCount = hiddenOnlyTargetCount,
                SelectionNote = selectionNote
            };
        }

        /// <summary>
        /// Creates a structured summary for hidden evidence clusters.
        /// </summary>
        private static TransformInspectTargetGroupHiddenClusterSummary CreateTargetGroupHiddenClusterSummary(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters,
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> selectedClusters)
        {
            var hiddenClusters = GetHiddenTargetGroupEvidenceClusters(clusters, selectedClusters);
            return new TransformInspectTargetGroupHiddenClusterSummary {
                ByKind = [.. hiddenClusters
                    .GroupBy(cluster => cluster.Kind, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new TransformInspectTargetGroupHiddenClusterKindCount {
                        Kind = group.Key,
                        Count = group.Count()
                    })
                    .OrderBy(count => GetTargetGroupEvidenceClusterOrder(count.Kind))
                    .ThenBy(count => count.Kind, StringComparer.OrdinalIgnoreCase)],
                BySpecificity = [.. hiddenClusters
                    .GroupBy(cluster => cluster.Specificity, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new TransformInspectTargetGroupHiddenClusterSpecificityCount {
                        Specificity = group.Key,
                        Count = group.Count()
                    })
                    .OrderByDescending(count => GetTargetGroupEvidenceSpecificityWeight(count.Specificity))
                    .ThenBy(count => count.Specificity, StringComparer.OrdinalIgnoreCase)],
                HiddenRankRange = hiddenClusters.Count == 0
                    ? null
                    : new TransformInspectTargetGroupHiddenClusterRankRange {
                        Min = hiddenClusters.Min(cluster => cluster.ExplanatoryRank),
                        Max = hiddenClusters.Max(cluster => cluster.ExplanatoryRank)
                    }
            };
        }

        /// <summary>
        /// Returns evidence clusters omitted from compact output.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> GetHiddenTargetGroupEvidenceClusters(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters,
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> selectedClusters)
        {
            var selectedIds = selectedClusters
                .Select(cluster => cluster.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. clusters
                .Where(cluster => !selectedIds.Contains(cluster.Id))
                .OrderBy(cluster => cluster.ExplanatoryRank)];
        }

        /// <summary>
        /// Builds the target id set covered by the supplied evidence clusters.
        /// </summary>
        private static HashSet<string> CreateTargetGroupEvidenceClusterTargetSet(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters) =>
            clusters
                .SelectMany(cluster => cluster.TargetIds ?? [])
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Creates a note when compact output hides higher-ranked evidence clusters.
        /// </summary>
        private static string CreateTargetGroupEvidenceClusterSelectionNote(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> selectedClusters,
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> hiddenClusters)
        {
            if (selectedClusters.Count == 0 || hiddenClusters.Count == 0) return null;
            var lowestShownRank = selectedClusters.Max(cluster => cluster.ExplanatoryRank);
            var highestHiddenRank = hiddenClusters.Min(cluster => cluster.ExplanatoryRank);
            return highestHiddenRank < lowestShownRank
                ? "Shown clusters are chosen for strongest evidence plus useful missing-evidence signals; use --evidence-clusters all to inspect hidden clusters."
                : null;
        }

        /// <summary>
        /// Creates follow-up commands for inspecting hidden evidence clusters.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceClusterNextAction> CreateTargetGroupEvidenceClusterNextActions(
            string transformName,
            string targetSelector,
            TransformInspectTargetGroupEvidenceClusterCoverage coverage)
        {
            if (coverage is null || coverage.HiddenClusterCount == 0) return [];
            var rationale = coverage.HiddenOnlyTargetCount > 0
                ? $"{StringUtils.CountedClause(coverage.HiddenOnlyTargetCount, "target", "appears", "appear")} only in hidden evidence clusters."
                : $"{coverage.HiddenClusterCount} evidence clusters are hidden by compact output.";
            return [
                new TransformInspectTargetGroupEvidenceClusterNextAction {
                    Kind = "inspect-all-evidence-clusters",
                    Command = $"compose transform inspect {transformName} --section all --targets {targetSelector} --evidence-clusters all --json",
                    Rationale = rationale
                }
            ];
        }

        /// <summary>
        /// Adds deterministic overlap metadata and explanatory ranks to evidence clusters.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> RankTargetGroupEvidenceClusters(
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters)
        {
            var withOverlap = clusters
                .Select(cluster => cluster with { Overlap = CreateTargetGroupEvidenceClusterOverlap(cluster, clusters) })
                .ToList();
            return [.. withOverlap
                .OrderByDescending(GetTargetGroupEvidenceClusterScore)
                .ThenBy(cluster => GetTargetGroupEvidenceClusterOrder(cluster.Kind))
                .ThenByDescending(cluster => cluster.TargetCount)
                .ThenBy(cluster => cluster.Id, StringComparer.OrdinalIgnoreCase)
                .Select((cluster, index) => cluster with { ExplanatoryRank = index + 1 })
                .Select(cluster => cluster with { Explanation = CreateTargetGroupEvidenceClusterExplanation(cluster) })];
        }

        /// <summary>
        /// Computes overlap between one evidence cluster and the rest of the target group.
        /// </summary>
        private static TransformInspectTargetGroupEvidenceClusterOverlap CreateTargetGroupEvidenceClusterOverlap(
            TransformInspectTargetGroupEvidenceCluster cluster,
            IReadOnlyList<TransformInspectTargetGroupEvidenceCluster> clusters)
        {
            var targetIds = cluster.TargetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var strongerTargets = clusters
                .Where(other => GetTargetGroupEvidenceSpecificityWeight(other.Specificity) > GetTargetGroupEvidenceSpecificityWeight(cluster.Specificity))
                .SelectMany(other => other.TargetIds)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var coveredByStronger = targetIds.Count(strongerTargets.Contains);
            var overlapKinds = clusters
                .Where(other => !string.Equals(other.Id, cluster.Id, StringComparison.OrdinalIgnoreCase))
                .Where(other => other.TargetIds.Any(targetIds.Contains))
                .Select(other => other.Kind)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(GetTargetGroupEvidenceClusterOrder)
                .ThenBy(kind => kind, StringComparer.OrdinalIgnoreCase)
                .Take(TargetGroupRepresentativeLimit)
                .ToList();
            return new TransformInspectTargetGroupEvidenceClusterOverlap {
                TargetsNotCoveredByStrongerClusters = Math.Max(0, targetIds.Count - coveredByStronger),
                TargetsCoveredByStrongerClusters = coveredByStronger,
                OverlapKinds = overlapKinds
            };
        }

        /// <summary>
        /// Scores an evidence cluster for deterministic explanatory ranking.
        /// </summary>
        private static int GetTargetGroupEvidenceClusterScore(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var specificityScore = GetTargetGroupEvidenceSpecificityWeight(cluster.Specificity) * 100_000;
            var strongerCoverageScore = (cluster.Overlap?.TargetsNotCoveredByStrongerClusters ?? 0) * 5_000;
            var supportScore = cluster.TargetCount * 100;
            var kindScore = GetTargetGroupEvidenceKindScore(cluster);
            return specificityScore + strongerCoverageScore + supportScore + kindScore;
        }

        /// <summary>
        /// Scores evidence kinds within the deterministic cluster ranking.
        /// </summary>
        private static int GetTargetGroupEvidenceKindScore(TransformInspectTargetGroupEvidenceCluster cluster) =>
            cluster.Kind switch {
                TransformEvidenceObservationKinds.ValidationFailed => 80,
                ChangePatternEvidenceVocabulary.Kind when string.Equals(
                    cluster.PatternInstanceStatus,
                    ChangePatternInstanceStatuses.Unresolved,
                    StringComparison.Ordinal) => 70,
                TransformEvidenceObservationKinds.ValidationMissing => 50,
                ChangePatternEvidenceVocabulary.Kind => 40,
                TransformEvidenceObservationKinds.DecisionOutcome => 20,
                _ => 0
            };

        /// <summary>
        /// Returns whether the cluster is a strong failed-validation signal.
        /// </summary>
        private static bool IsStrongValidationEvidenceCluster(TransformInspectTargetGroupEvidenceCluster cluster) =>
            string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationFailed, StringComparison.OrdinalIgnoreCase)
            && string.Equals(cluster.Specificity, "strong", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Creates deterministic explanatory text for an evidence cluster.
        /// </summary>
        private static TransformInspectTargetGroupEvidenceClusterExplanation CreateTargetGroupEvidenceClusterExplanation(
            TransformInspectTargetGroupEvidenceCluster cluster)
        {
            return new TransformInspectTargetGroupEvidenceClusterExplanation {
                WhyShown = CreateTargetGroupEvidenceClusterWhyShown(cluster),
                SharedEvidence = string.IsNullOrWhiteSpace(cluster.SharedSignal)
                    ? "No compact shared evidence signal."
                    : cluster.SharedSignal,
                Coverage = CreateTargetGroupEvidenceClusterCoverageExplanation(cluster),
                Overlap = CreateTargetGroupEvidenceClusterOverlapExplanation(cluster),
                Interpretation = CreateTargetGroupEvidenceClusterInterpretation(cluster)
            };
        }

        /// <summary>
        /// Explains why an evidence cluster is included in the displayed subset.
        /// </summary>
        private static string CreateTargetGroupEvidenceClusterWhyShown(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var targetText = StringUtils.CountLabel(cluster.TargetCount, "target");
            return cluster.Kind switch {
                TransformEvidenceObservationKinds.ValidationFailed when string.Equals(cluster.Specificity, "strong", StringComparison.OrdinalIgnoreCase)
                    => $"Strong validation evidence shared by {targetText}.",
                TransformEvidenceObservationKinds.ValidationFailed
                    => $"Validation evidence shared by {targetText}, but the signature is less specific.",
                TransformEvidenceObservationKinds.ValidationMissing
                    => $"Missing validation evidence affects {targetText}.",
                ChangePatternEvidenceVocabulary.Kind when string.Equals(
                    cluster.PatternInstanceStatus,
                    ChangePatternInstanceStatuses.Unresolved,
                    StringComparison.Ordinal)
                    => $"Unresolved pattern instances affect {targetText}.",
                ChangePatternEvidenceVocabulary.Kind
                    => $"Pattern evidence shared by {targetText}.",
                TransformEvidenceObservationKinds.DecisionOutcome
                    => $"Decision outcome evidence shared by {targetText}.",
                TransformEvidenceObservationKinds.NoEvidence
                    => $"Selected inspections did not expose target-group evidence for {targetText}.",
                _ => $"Deterministic evidence shared by {targetText}."
            };
        }

        /// <summary>
        /// Explains the target coverage contribution of an evidence cluster.
        /// </summary>
        private static string CreateTargetGroupEvidenceClusterCoverageExplanation(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var targetsNotCoveredByStronger = cluster.Overlap?.TargetsNotCoveredByStrongerClusters ?? 0;
            var coveredByStronger = cluster.Overlap?.TargetsCoveredByStrongerClusters ?? 0;
            if (targetsNotCoveredByStronger > 0) {
                return $"Adds {StringUtils.CountLabel(targetsNotCoveredByStronger, "target")} not covered by stronger evidence.";
            }
            if (coveredByStronger > 0) {
                return "All targets are already covered by stronger evidence.";
            }
            return "Does not add target coverage beyond stronger evidence.";
        }

        /// <summary>
        /// Explains how an evidence cluster overlaps other evidence kinds.
        /// </summary>
        private static string CreateTargetGroupEvidenceClusterOverlapExplanation(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var overlapKinds = cluster.Overlap?.OverlapKinds ?? [];
            if (overlapKinds.Count == 0) {
                return "No overlapping selected evidence kinds.";
            }
            return $"Also overlaps {FormatTargetGroupInlineList(overlapKinds)}.";
        }

        /// <summary>
        /// Interprets the deterministic evidence cluster for human review.
        /// </summary>
        private static string CreateTargetGroupEvidenceClusterInterpretation(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var targetsNotCoveredByStronger = cluster.Overlap?.TargetsNotCoveredByStrongerClusters ?? 0;
            var coveredByStronger = cluster.Overlap?.TargetsCoveredByStrongerClusters ?? 0;
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationFailed, StringComparison.OrdinalIgnoreCase)
                && string.Equals(cluster.Specificity, "strong", StringComparison.OrdinalIgnoreCase)
                && targetsNotCoveredByStronger > 0) {
                return $"This cluster is based on a specific failed-validation signature and adds {StringUtils.CountLabel(targetsNotCoveredByStronger, "target")} not covered by stronger clusters.";
            }
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationFailed, StringComparison.OrdinalIgnoreCase)
                && string.Equals(cluster.Specificity, "medium", StringComparison.OrdinalIgnoreCase)) {
                return "This cluster is based on failed-validation evidence, but the shared signature is broad.";
            }
            if (string.Equals(
                cluster.Kind,
                ChangePatternEvidenceVocabulary.Kind,
                StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    cluster.PatternInstanceStatus,
                    ChangePatternInstanceStatuses.Unresolved,
                    StringComparison.Ordinal)
                && targetsNotCoveredByStronger > 0) {
                return $"This cluster is based on unresolved changed-edit pattern instances and adds {StringUtils.CountLabel(targetsNotCoveredByStronger, "target")} not covered by stronger clusters.";
            }
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                && coveredByStronger > 0) {
                return $"This cluster tracks missing {cluster.ValidationId} validation evidence; {FormatTargetGroupCoveredByStrongerText(cluster)}.";
            }
            if (string.Equals(
                cluster.Kind,
                ChangePatternEvidenceVocabulary.Kind,
                StringComparison.OrdinalIgnoreCase)
                && coveredByStronger > 0) {
                return $"This cluster tracks {cluster.PatternInstanceStatus} {cluster.PatternId} instances; {FormatTargetGroupCoveredByStrongerText(cluster)}.";
            }
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.DecisionOutcome, StringComparison.OrdinalIgnoreCase)
                && coveredByStronger > 0) {
                return $"This cluster tracks decision evidence; {FormatTargetGroupCoveredByStrongerText(cluster)}.";
            }
            if (string.Equals(cluster.Specificity, "weak", StringComparison.OrdinalIgnoreCase) && coveredByStronger > 0) {
                return $"This cluster is based on weak evidence; {FormatTargetGroupCoveredByStrongerText(cluster)}.";
            }
            if (string.Equals(cluster.Specificity, "weak", StringComparison.OrdinalIgnoreCase) && targetsNotCoveredByStronger > 0) {
                return $"This weak-evidence cluster adds {StringUtils.CountLabel(targetsNotCoveredByStronger, "target")} not covered by stronger clusters.";
            }
            return "This cluster preserves deterministic evidence that does not fit a stronger explanation.";
        }

        /// <summary>
        /// Formats overlap text for targets already covered by stronger evidence.
        /// </summary>
        private static string FormatTargetGroupCoveredByStrongerText(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            var coveredByStronger = cluster.Overlap?.TargetsCoveredByStrongerClusters ?? 0;
            var targetText = coveredByStronger == cluster.TargetCount
                ? FormatTargetGroupAllTargetsText(cluster.TargetCount)
                : $"{StringUtils.CountLabel(coveredByStronger, "target")} in this cluster";
            var verb = coveredByStronger == 1 ? "also appears" : "also appear";
            var strongerClusterText = (cluster.Overlap?.OverlapKinds ?? []).Any(kind => string.Equals(kind, TransformEvidenceObservationKinds.ValidationFailed, StringComparison.OrdinalIgnoreCase))
                ? "stronger validation-failed clusters"
                : "stronger clusters";
            return $"{targetText} {verb} in {strongerClusterText}";
        }

        /// <summary>
        /// Formats text for all targets in an evidence cluster.
        /// </summary>
        private static string FormatTargetGroupAllTargetsText(int targetCount) =>
            targetCount == 1 ? "the target" : $"all {targetCount} targets";

        /// <summary>
        /// Formats a compact inline list for evidence explanations.
        /// </summary>
        private static string FormatTargetGroupInlineList(IReadOnlyList<string> values) =>
            string.Join(", ", (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value)));

        /// <summary>
        /// Creates target-scoped evidence observations that may overlap across evidence clusters.
        /// </summary>
        private static IEnumerable<TargetGroupEvidenceObservation> CreateTargetGroupEvidenceObservations(
            TransformInspectTarget target,
            IReadOnlyList<string> targetIds)
        {
            foreach (var validation in target.Validations ?? []) {
                if (validation.Status == "failed") {
                    var exitCode = validation.LatestResult?.ExitCode;
                    var command = validation.Command ?? validation.LatestResult?.Command ?? validation.LatestResult?.ContractCommand;
                    var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                        Kind = TransformEvidenceObservationKinds.ValidationFailed,
                        Source = "validation-output",
                        ValidationId = validation.ValidationId,
                        ValidationStatus = validation.Status,
                        Command = command,
                        ExitCode = exitCode,
                        OutputSamples = string.IsNullOrWhiteSpace(validation.LatestResult?.Output) ? [] : [validation.LatestResult.Output],
                        RepresentativeFiles = [.. target.ChangedFiles
                            .Select(file => file.RelativeFilePath)
                            .Where(file => !string.IsNullOrWhiteSpace(file))],
                        TargetIds = targetIds
                    });
                    yield return new TargetGroupEvidenceObservation {
                        Key = CreateTargetGroupEvidenceObservationKey(
                            TransformEvidenceObservationKinds.ValidationFailed,
                            validation.ValidationId,
                            exitCode?.ToString() ?? "none",
                            signature.Category,
                            signature.ReasonCode,
                            signature.Fingerprint),
                        Kind = TransformEvidenceObservationKinds.ValidationFailed,
                        Title = CreateTargetGroupValidationFailureTitle(validation.ValidationId, signature),
                        Basis = $"Validation `{validation.ValidationId}` failed with exit code `{exitCode?.ToString() ?? "none"}` and deterministic signature `{signature.Category}/{signature.ReasonCode}`.",
                        EvidenceCategory = CreateTargetGroupEvidenceSignatureEvidenceCategory(signature),
                        TargetId = target.TargetId,
                        ValidationId = validation.ValidationId,
                        ValidationStatus = validation.Status,
                        ExitCode = exitCode,
                        Command = command,
                        EvidenceSignature = signature,
                        OutputSample = validation.LatestResult?.Output
                    };
                }
                else if (validation.Status == "missing") {
                    var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                        Kind = TransformEvidenceObservationKinds.ValidationMissing,
                        Source = EvidenceSignatureSources.EvidenceGap,
                        ValidationId = validation.ValidationId,
                        ValidationStatus = validation.Status,
                        Command = validation.Command,
                        TargetIds = targetIds
                    });
                    yield return new TargetGroupEvidenceObservation {
                        Key = CreateTargetGroupEvidenceObservationKey(TransformEvidenceObservationKinds.ValidationMissing, validation.ValidationId),
                        Kind = TransformEvidenceObservationKinds.ValidationMissing,
                        Title = $"Missing validation evidence: {validation.ValidationId}",
                        Basis = $"Validation `{validation.ValidationId}` has no current persisted result.",
                        EvidenceCategory = CreateTargetGroupEvidenceSignatureEvidenceCategory(signature),
                        TargetId = target.TargetId,
                        ValidationId = validation.ValidationId,
                        ValidationStatus = validation.Status,
                        Command = validation.Command,
                        EvidenceSignature = signature
                    };
                }
            }
            foreach (var pattern in target.Patterns ?? []) {
                foreach (var instance in pattern.Instances ?? []) {
                    if (string.Equals(instance.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal)) continue;
                    var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                        Kind = ChangePatternEvidenceVocabulary.Kind,
                        Source = EvidenceSignatureSources.PatternEvidence,
                        ValidationStatus = instance.Status,
                        ReasonSamples = string.IsNullOrWhiteSpace(instance.Reason) ? [] : [instance.Reason],
                        RepresentativeFiles = string.IsNullOrWhiteSpace(instance.FilePath) ? [] : [instance.FilePath],
                        TargetIds = targetIds
                    });
                    yield return new TargetGroupEvidenceObservation {
                        Key = CreateTargetGroupEvidenceObservationKey(
                            ChangePatternEvidenceVocabulary.Kind,
                            instance.InstanceId,
                            instance.Status),
                        Kind = ChangePatternEvidenceVocabulary.Kind,
                        Title = $"{pattern.PatternId} pattern instance is {instance.Status}",
                        Basis = $"Pattern `{pattern.PatternId}` instance `{instance.InstanceId}` is `{instance.Status}` because `{instance.Reason}`.",
                        EvidenceCategory = instance.Status,
                        TargetId = target.TargetId,
                        PatternId = pattern.PatternId,
                        PatternForm = instance.Occurrences is { Count: > 0 } ? instance.Occurrences[0]?.FormName : null,
                        PatternInstanceStatus = instance.Status,
                        EvidenceSignature = signature,
                        ReasonSample = instance.Reason,
                        Files = string.IsNullOrWhiteSpace(instance.FilePath) ? [] : [instance.FilePath]
                    };
                }
            }
            if (target.DecisionKind is not null
                || (target.DecisionTags?.Count ?? 0) > 0
                || !string.IsNullOrWhiteSpace(target.DecisionOutcome)) {
                var decision = target.DecisionKind?.ToString() ?? "none";
                var tags = string.Join(",", (target.DecisionTags ?? []).OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase));
                var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                    Kind = TransformEvidenceObservationKinds.DecisionOutcome,
                    Source = EvidenceSignatureSources.DecisionOutcome,
                    ReasonSamples = string.IsNullOrWhiteSpace(target.DecisionOutcome) ? [] : [target.DecisionOutcome],
                    RepresentativeFiles = [.. (target.ChangedFiles ?? [])
                        .Select(file => file.RelativeFilePath)
                        .Where(file => !string.IsNullOrWhiteSpace(file))],
                    TargetIds = targetIds
                });
                yield return new TargetGroupEvidenceObservation {
                    Key = CreateTargetGroupEvidenceObservationKey(TransformEvidenceObservationKinds.DecisionOutcome, decision, tags, signature.Category, signature.ReasonCode, signature.Fingerprint),
                    Kind = TransformEvidenceObservationKinds.DecisionOutcome,
                    Title = $"Execution decision: {decision} ({signature.Category}/{signature.ReasonCode})",
                    Basis = string.IsNullOrWhiteSpace(tags)
                        ? $"Execution decision `{decision}` has no tags and deterministic signature `{signature.Category}/{signature.ReasonCode}`."
                        : $"Execution decision `{decision}` includes tags `{tags}` and deterministic signature `{signature.Category}/{signature.ReasonCode}`.",
                    EvidenceCategory = CreateTargetGroupEvidenceSignatureEvidenceCategory(signature),
                    TargetId = target.TargetId,
                    EvidenceSignature = signature,
                    ReasonSample = target.DecisionOutcome,
                    Files = [.. (target.ChangedFiles ?? [])
                        .Select(file => file.RelativeFilePath)
                        .Where(file => !string.IsNullOrWhiteSpace(file))]
                };
            }
        }

        /// <summary>
        /// Creates one API evidence cluster from grouped evidence observations.
        /// </summary>
        private static TransformInspectTargetGroupEvidenceCluster CreateTargetGroupEvidenceCluster(
            string transformName,
            string targetSelector,
            IGrouping<string, TargetGroupEvidenceObservation> group)
        {
            var ordered = group
                .OrderBy(observation => observation.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var first = ordered.First();
            return new TransformInspectTargetGroupEvidenceCluster {
                Id = $"v2:{first.Kind}:{CreateTargetGroupEvidenceObservationFingerprint(first.Key)}",
                Kind = first.Kind,
                Title = first.Title,
                Basis = first.Basis,
                EvidenceCategory = first.EvidenceCategory,
                Specificity = CreateTargetGroupEvidenceSpecificity(first),
                SharedSignal = CreateTargetGroupEvidenceSharedSignal(first),
                EvidenceSignature = first.EvidenceSignature,
                RecoveryClass = CreateTargetGroupRecoveryClass(first),
                TargetCount = ordered.Select(observation => observation.TargetId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                TargetIds = [.. ordered
                    .Select(observation => observation.TargetId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)],
                RepresentativeTargets = [.. ordered
                    .Select(observation => observation.TargetId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                    .Take(TargetGroupRepresentativeLimit)],
                ValidationId = first.ValidationId,
                ValidationStatus = first.ValidationStatus,
                ExitCode = first.ExitCode,
                PatternId = first.PatternId,
                PatternForm = first.PatternForm,
                PatternInstanceStatus = first.PatternInstanceStatus,
                ReasonSamples = [.. ordered
                    .Where(observation => !string.IsNullOrWhiteSpace(observation.ReasonSample))
                    .DistinctBy(observation => NormalizeTargetGroupSample(observation.ReasonSample), StringComparer.Ordinal)
                    .Take(TargetGroupRepresentativeLimit)
                    .Select(observation => new TransformInspectTargetGroupReasonSample {
                        TargetId = observation.TargetId,
                        Reason = NormalizeTargetGroupSample(observation.ReasonSample)
                    })],
                OutputSamples = [.. ordered
                    .Where(observation => !string.IsNullOrWhiteSpace(observation.OutputSample))
                    .DistinctBy(observation => NormalizeTargetGroupSample(observation.OutputSample), StringComparer.Ordinal)
                    .Take(TargetGroupRepresentativeLimit)
                    .Select(observation => new TransformInspectTargetGroupOutputSample {
                        TargetId = observation.TargetId,
                        Output = NormalizeTargetGroupSample(observation.OutputSample)
                    })],
                RepresentativeFiles = [.. ordered
                    .SelectMany(observation => observation.Files ?? [])
                    .Where(file => !string.IsNullOrWhiteSpace(file))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                    .Take(TargetGroupRepresentativeLimit)],
                SuggestedActions = CreateTargetGroupRecoveryActions(transformName, targetSelector, first)
            };
        }

        /// <summary>
        /// Classifies how specific a deterministic evidence signature is.
        /// </summary>
        private static string CreateTargetGroupEvidenceSpecificity(TargetGroupEvidenceObservation observation)
        {
            var isLowSpecificity = IsLowSpecificityTargetGroupEvidenceSignature(observation.EvidenceSignature);
            return observation.Kind switch {
                TransformEvidenceObservationKinds.ValidationFailed when observation.ExitCode is not null && !isLowSpecificity => "strong",
                TransformEvidenceObservationKinds.ValidationFailed => "medium",
                ChangePatternEvidenceVocabulary.Kind when string.Equals(
                    observation.PatternInstanceStatus,
                    ChangePatternInstanceStatuses.Unresolved,
                    StringComparison.Ordinal) => "strong",
                ChangePatternEvidenceVocabulary.Kind when string.Equals(
                    observation.PatternInstanceStatus,
                    ChangePatternInstanceStatuses.Unverified,
                    StringComparison.Ordinal) => "weak",
                ChangePatternEvidenceVocabulary.Kind => "medium",
                TransformEvidenceObservationKinds.DecisionOutcome when !isLowSpecificity => "medium",
                TransformEvidenceObservationKinds.DecisionOutcome => "weak",
                TransformEvidenceObservationKinds.ValidationMissing => "weak",
                TransformEvidenceObservationKinds.NoEvidence => "weak",
                _ => "weak"
            };
        }

        /// <summary>
        /// Creates a compact shared evidence string for an evidence observation.
        /// </summary>
        private static string CreateTargetGroupEvidenceSharedSignal(TargetGroupEvidenceObservation observation) =>
            observation.Kind switch {
                TransformEvidenceObservationKinds.ValidationFailed => $"{observation.ValidationId}/{observation.ValidationStatus}, exit {observation.ExitCode?.ToString() ?? "none"}, {FormatTargetGroupEvidenceSignatureSignal(observation.EvidenceSignature)}",
                TransformEvidenceObservationKinds.ValidationMissing => $"{observation.ValidationId}/{observation.ValidationStatus}",
                ChangePatternEvidenceVocabulary.Kind
                    => $"{observation.PatternId}/{observation.PatternForm}/{observation.PatternInstanceStatus}",
                TransformEvidenceObservationKinds.DecisionOutcome => $"decision, {FormatTargetGroupEvidenceSignatureSignal(observation.EvidenceSignature)}",
                TransformEvidenceObservationKinds.NoEvidence => "no selected evidence",
                _ => observation.EvidenceCategory ?? observation.Kind
            };

        /// <summary>
        /// Creates the human title for a failed validation evidence cluster.
        /// </summary>
        private static string CreateTargetGroupValidationFailureTitle(string validationId, EvidenceSignature signature)
        {
            if (!string.IsNullOrWhiteSpace(signature?.DisplayTitle)) return signature.DisplayTitle;
            if (signature is null || string.IsNullOrWhiteSpace(signature.ReasonCode)) return $"{validationId} validation failed";
            return string.IsNullOrWhiteSpace(signature.DisplayReason)
                ? $"{validationId} validation failed: {signature.ReasonCode}"
                : $"{validationId} validation failed: {signature.DisplayReason}";
        }

        /// <summary>
        /// Formats an evidence signature as a compact category/reason signal.
        /// </summary>
        private static string FormatTargetGroupEvidenceSignatureSignal(EvidenceSignature signature)
        {
            if (signature is null) return "no signature";
            return $"{signature.Category}/{signature.ReasonCode}";
        }

        /// <summary>
        /// Creates the evidence category string stored on an evidence cluster.
        /// </summary>
        private static string CreateTargetGroupEvidenceSignatureEvidenceCategory(EvidenceSignature signature)
        {
            if (signature is null || string.IsNullOrWhiteSpace(signature.Category)) return null;
            return string.IsNullOrWhiteSpace(signature.ReasonCode)
                ? signature.Category
                : $"{signature.Category}/{signature.ReasonCode}";
        }

        /// <summary>
        /// Converts specificity text into a deterministic ranking weight.
        /// </summary>
        private static int GetTargetGroupEvidenceSpecificityWeight(string specificity) =>
            specificity switch {
                "strong" => 3,
                "medium" => 2,
                "weak" => 1,
                _ => 0
            };

        /// <summary>
        /// Returns whether an evidence signature is too broad to rank as strong.
        /// </summary>
        private static bool IsLowSpecificityTargetGroupEvidenceSignature(EvidenceSignature signature)
        {
            if (signature is null) return true;
            return signature.IsLowSpecificity;
        }

        /// <summary>
        /// Creates a deterministic recovery class for a evidence cluster.
        /// </summary>
        private static string CreateTargetGroupRecoveryClass(TargetGroupEvidenceObservation observation)
        {
            var category = observation.EvidenceCategory ?? string.Empty;
            return observation.Kind switch {
                TransformEvidenceObservationKinds.ValidationMissing => "missing-evidence",
                TransformEvidenceObservationKinds.ValidationFailed when IsRetryableEvidenceCategory(category) => "rerun-validation",
                TransformEvidenceObservationKinds.ValidationFailed => "inspect-validation-failure",
                ChangePatternEvidenceVocabulary.Kind when observation.PatternInstanceStatus == ChangePatternInstanceStatuses.Unresolved => "follow-up-transform",
                ChangePatternEvidenceVocabulary.Kind when observation.PatternInstanceStatus == ChangePatternInstanceStatuses.Unverified => "inspect-pattern-evidence",
                ChangePatternEvidenceVocabulary.Kind => "needs-review",
                TransformEvidenceObservationKinds.DecisionOutcome when IsRetryableEvidenceCategory(category) => "rerun-validation",
                TransformEvidenceObservationKinds.DecisionOutcome => "inspect-evidence",
                TransformEvidenceObservationKinds.NoEvidence => "missing-evidence",
                _ => "inspect-evidence"
            };
        }

        /// <summary>
        /// Creates deterministic safe recovery actions for a evidence cluster.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupRecoveryAction> CreateTargetGroupRecoveryActions(
            string transformName,
            string targetSelector,
            TargetGroupEvidenceObservation observation)
        {
            var actions = new List<TransformInspectTargetGroupRecoveryAction>();
            var validationOption = string.IsNullOrWhiteSpace(observation.ValidationId)
                ? string.Empty
                : $" --validation {observation.ValidationId}";
            switch (CreateTargetGroupRecoveryClass(observation)) {
            case "missing-evidence":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "inspect-validation-evidence",
                    Title = "Inspect validation evidence",
                    Rationale = "The cluster is based on missing persisted validation evidence; inspection is read-only and cannot refresh it.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector}{validationOption} --section validations --json"
                });
                break;
            case "rerun-validation":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "preview-validation-rerun",
                    Title = "Preview rerunning the affected validation",
                    Rationale = "The evidence category looks retryable or environment-sensitive; preview before rerunning shell commands.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector}{validationOption} --section validations --json"
                });
                break;
            case "retry-agent":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "preview-transform-rerun",
                    Title = "Preview rerunning affected targets",
                    Rationale = "The evidence points to agent/runtime execution failure rather than source evidence.",
                    Command = $"compose transform run {transformName} --targets {targetSelector} --dry-run --json"
                });
                break;
            case "follow-up-transform":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "inspect-pattern-evidence",
                    Title = "Inspect unresolved pattern instances",
                    Rationale = "Unresolved changed-edit instances may require another transform pass or a contract revision.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector} --pattern {observation.PatternId} --section patterns --json"
                });
                break;
            case "inspect-pattern-evidence":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "inspect-pattern-evidence",
                    Title = "Inspect pattern evidence",
                    Rationale = "Unverified changed-edit instances expose an evidence limitation that should be reviewed before changing execution.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector} --pattern {observation.PatternId} --section patterns --json"
                });
                break;
            case "inspect-validation-failure":
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "inspect-validation-evidence",
                    Title = "Inspect validation failure evidence",
                    Rationale = "The cluster has persisted validation failures; inspect representative evidence before rerunning or revising.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector}{validationOption} --section validations --json"
                });
                break;
            default:
                actions.Add(new TransformInspectTargetGroupRecoveryAction {
                    Kind = "inspect-evidence",
                    Title = "Inspect representative evidence",
                    Rationale = "The cluster needs human review before selecting a recovery action.",
                    Command = $"compose transform inspect {transformName} --targets {targetSelector}{validationOption} --section all --json"
                });
                break;
            }
            return actions;
        }

        /// <summary>
        /// Returns whether an evidence category should suggest retrying validation.
        /// </summary>
        private static bool IsRetryableEvidenceCategory(string category) =>
            category.EndsWith("/timeout", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Provides a stable display order for evidence cluster kinds.
        /// </summary>
        private static int GetTargetGroupEvidenceClusterOrder(string kind) =>
            kind switch {
                TransformEvidenceObservationKinds.ValidationFailed => 0,
                TransformEvidenceObservationKinds.DecisionOutcome => 1,
                TransformEvidenceObservationKinds.ValidationMissing => 2,
                ChangePatternEvidenceVocabulary.Kind => 3,
                TransformEvidenceObservationKinds.NoEvidence => 4,
                _ => 5
            };

        /// <summary>
        /// Creates a deterministic grouping key for evidence observations.
        /// </summary>
        private static string CreateTargetGroupEvidenceObservationKey(params string[] parts) =>
            string.Join("\u001f", parts.Select(part => part ?? string.Empty));

        /// <summary>
        /// Creates a compact fingerprint for an evidence observation key.
        /// </summary>
        private static string CreateTargetGroupEvidenceObservationFingerprint(string key) =>
            HashUtils.GetSha256Hex(key)[..12];

        /// <summary>
        /// Creates decision evidence summary for a target group.
        /// </summary>
        private static TransformInspectTargetGroupDecisionSummary CreateTargetGroupDecisionSummary(IReadOnlyList<TransformInspectTarget> targets)
        {
            return new TransformInspectTargetGroupDecisionSummary {
                Decisions = CreateTargetGroupCounts(targets.Select(target => target.DecisionKind?.ToString() ?? "none")),
                Tags = CreateTargetGroupCounts(targets.SelectMany(target => target.DecisionTags ?? [])),
                ReasonSamples = [.. targets
                    .Where(target => !string.IsNullOrWhiteSpace(target.DecisionOutcome))
                    .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                    .Take(TargetGroupRepresentativeLimit)
                    .Select(target => new TransformInspectTargetGroupReasonSample {
                        TargetId = target.TargetId,
                        Reason = NormalizeTargetGroupSample(target.DecisionOutcome)
                    })]
            };
        }

        /// <summary>
        /// Counts deterministic evidence values.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupCount> CreateTargetGroupCounts(IEnumerable<string> values) =>
            [.. values
                .Select(value => string.IsNullOrWhiteSpace(value) ? "none" : value)
                .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TransformInspectTargetGroupCount {
                    Value = group.Key,
                    TargetCount = group.Count()
                })
                .OrderByDescending(count => count.TargetCount)
                .ThenBy(count => count.Value, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Creates validation evidence summaries for a target group.
        /// </summary>
        private static IReadOnlyList<TransformInspectTargetGroupValidationSummary> CreateTargetGroupValidationSummaries(
            IReadOnlyList<TransformInspectTarget> targets)
        {
            var entries = targets
                .SelectMany(target => (target.Validations ?? []).Select(validation => new { target, validation }))
                .ToList();
            return [.. entries
                .GroupBy(entry => $"{entry.validation.ValidationId}\u001f{entry.validation.Status}", StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var ordered = group
                        .OrderBy(entry => entry.target.TargetId, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var first = ordered.First().validation;
                    return new TransformInspectTargetGroupValidationSummary {
                        ValidationId = first.ValidationId,
                        Command = first.Command,
                        Status = first.Status,
                        TargetCount = ordered.Select(entry => entry.target.TargetId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                        ExitCodes = [.. ordered
                            .Where(entry => entry.validation.LatestResult is not null)
                            .GroupBy(entry => entry.validation.LatestResult.ExitCode)
                            .Select(exitGroup => new TransformInspectTargetGroupExitCodeSummary {
                                ExitCode = exitGroup.Key,
                                TargetCount = exitGroup.Select(entry => entry.target.TargetId).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                            })
                            .OrderBy(exit => exit.ExitCode ?? int.MinValue)],
                        RepresentativeTargets = [.. ordered
                            .Select(entry => entry.target.TargetId)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                            .Take(TargetGroupRepresentativeLimit)],
                        OutputSamples = [.. ordered
                            .Where(entry => entry.validation.Status == "failed"
                                && !string.IsNullOrWhiteSpace(entry.validation.LatestResult?.Output))
                            .DistinctBy(entry => entry.validation.LatestResult.Output, StringComparer.Ordinal)
                            .OrderBy(entry => entry.target.TargetId, StringComparer.OrdinalIgnoreCase)
                            .Take(TargetGroupRepresentativeLimit)
                            .Select(entry => new TransformInspectTargetGroupOutputSample {
                                TargetId = entry.target.TargetId,
                                Output = NormalizeTargetGroupSample(entry.validation.LatestResult.Output)
                            })]
                    };
                })
                .OrderBy(summary => summary.ValidationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(summary => GetValidationStatusOrder(summary.Status))
                .ThenBy(summary => summary.Status, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns deterministic validation status sort order.
        /// </summary>
        private static int GetValidationStatusOrder(string status) =>
            status switch {
                "failed" => 0,
                "missing" => 1,
                "passed" => 2,
                _ => 3
            };

        /// <summary>
        /// Creates changed-file summary for a target group.
        /// </summary>
        private static TransformInspectTargetGroupChangedFileSummary CreateTargetGroupChangedFileSummary(
            IReadOnlyList<TransformInspectTarget> targets)
        {
            var changedFiles = targets
                .SelectMany(target => target.ChangedFiles ?? [])
                .ToList();
            return new TransformInspectTargetGroupChangedFileSummary {
                TargetCount = targets.Count(target => target.ChangedFileCount > 0),
                FileCount = changedFiles.Count,
                RepresentativeFiles = [.. changedFiles
                    .Select(file => file.RelativeFilePath)
                    .Where(file => !string.IsNullOrWhiteSpace(file))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                    .Take(TargetGroupRepresentativeLimit)]
            };
        }

        /// <summary>
        /// Creates pattern evidence summary for a target group.
        /// </summary>
        private static TransformInspectTargetGroupPatternSummary CreateTargetGroupPatternSummary(
            IReadOnlyList<TransformInspectTarget> targets)
        {
            var patternInstances = targets
                .SelectMany(target => target.Patterns ?? [])
                .SelectMany(pattern => (pattern.Instances ?? []).Select(instance => new { pattern.PatternId, instance.Status }))
                .ToList();
            return new TransformInspectTargetGroupPatternSummary {
                UnresolvedCount = patternInstances.Count(entry =>
                    string.Equals(entry.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal)),
                UnverifiedCount = patternInstances.Count(entry =>
                    string.Equals(entry.Status, ChangePatternInstanceStatuses.Unverified, StringComparison.Ordinal)),
                ResolvedCount = patternInstances.Count(entry =>
                    string.Equals(entry.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal)),
                RepresentativePatterns = [.. patternInstances
                    .Where(entry => !string.Equals(entry.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal))
                    .Select(entry => entry.PatternId)
                    .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(pattern => pattern, StringComparer.OrdinalIgnoreCase)
                    .Take(TargetGroupRepresentativeLimit)]
            };
        }

        /// <summary>
        /// Normalizes and truncates evidence samples for stable API output.
        /// </summary>
        private static string NormalizeTargetGroupSample(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var normalized = string.Join("\n", value
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0));
            return normalized.Length <= TargetGroupSampleTextLimit
                ? normalized
                : $"{normalized[..TargetGroupSampleTextLimit]}...";
        }

        /// <summary>
        /// Builds recommended follow-up commands for a inspection result.
        /// </summary>
        private static IReadOnlyList<string> BuildInspectNextActions(
            string transformName,
            TransformInspectSummary summary,
            IReadOnlyList<TransformDiagnostic> diagnostics)
        {
            if (diagnostics.Any(IsTargetGroupSelectorDiagnostic)) {
                return [$"compose transform inspect {transformName} --target-groups --json"];
            }
            if (summary.ChangedFileCount > 0) {
                return [$"compose transform review {transformName} --json"];
            }
            return [];
        }
    }
}
