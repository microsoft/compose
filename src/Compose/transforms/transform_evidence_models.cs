////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_evidence_models.cs
//
//  Abstract:
//      Generic transform evidence catalog, bounded entry models, and read methods.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Stable evidence kinds shared by edit edges and evidence read models.
    /// </summary>
    internal static class TransformEvidenceKinds
    {
        /// <summary>
        /// Imported issue evidence.
        /// </summary>
        internal const string Issue = "issue";
        /// <summary>
        /// Authored or built-in pattern evidence.
        /// </summary>
        internal const string Pattern = "pattern";
        /// <summary>
        /// Validation evidence.
        /// </summary>
        internal const string Validation = "validation";

        /// <summary>
        /// Returns whether an edge represents neutral Compose-owned built-in pattern evidence.
        /// </summary>
        internal static bool IsBuiltInPatternEdge(TransformEvidenceEdge edge) =>
            string.Equals(edge?.EvidenceKind, Pattern, StringComparison.OrdinalIgnoreCase)
            && string.Equals(edge.EvidenceRole, BuiltInChangeEvidence.BuiltInRole, StringComparison.OrdinalIgnoreCase)
            && BuiltInChangeEvidence.IsBuiltInPattern(edge.EvidenceId);
    }

    /// <summary>
    /// Canonical observation kinds used by target-group evidence protocols.
    /// </summary>
    internal static class TransformEvidenceObservationKinds
    {
        /// <summary>
        /// Evidence reporting a failed validation.
        /// </summary>
        internal const string ValidationFailed = "validation-failed";
        /// <summary>
        /// Evidence reporting a missing validation.
        /// </summary>
        internal const string ValidationMissing = "validation-missing";
        /// <summary>
        /// Evidence derived from a decision outcome.
        /// </summary>
        internal const string DecisionOutcome = "decision-outcome";
        /// <summary>
        /// Observation indicating that no evidence was selected.
        /// </summary>
        internal const string NoEvidence = "no-evidence";
    }

    /// <summary>
    /// Aggregate transform evidence rollups.
    /// </summary>
    internal sealed record TransformEvidenceSummary
    {
        /// <summary>
        /// Contract validation matrix rows.
        /// </summary>
        public IReadOnlyList<TransformValidationEvidenceSummary> Validations { get; init; } = [];

        /// <summary>
        /// Pattern evidence rows.
        /// </summary>
        public IReadOnlyList<TransformPatternEvidenceSummary> Patterns { get; init; } = [];

        /// <summary>
        /// Issue evidence rows for issue worksets.
        /// </summary>
        public IReadOnlyList<TransformIssueEvidenceSummary> Issues { get; init; } = [];

        /// <summary>
        /// Total validation cells in the matrix.
        /// </summary>
        public int ValidationCellCount { get; init; }

        /// <summary>
        /// Passing validation cells.
        /// </summary>
        public int PassedValidationCount { get; init; }

        /// <summary>
        /// Failing validation cells.
        /// </summary>
        public int FailedValidationCount { get; init; }

        /// <summary>
        /// Missing validation cells.
        /// </summary>
        public int MissingValidationCount { get; init; }

        /// <summary>
        /// Number of issue evidence rows.
        /// </summary>
        public int IssueEvidenceCount { get; init; }

        /// <summary>
        /// Number of resolved issue rows.
        /// </summary>
        public int IssueEvidenceResolvedCount { get; init; }

        /// <summary>
        /// Number of issue rows still unresolved.
        /// </summary>
        public int IssueEvidenceUnresolvedCount { get; init; }

        /// <summary>
        /// Number of imported issue rows without transform evidence yet.
        /// </summary>
        public int IssueEvidenceUnverifiedCount { get; init; }

        /// <summary>
        /// Number of issue rows with multiple structural-only candidate edits.
        /// </summary>
        public int IssueEvidenceAmbiguousCount { get; init; }
    }

    /// <summary>
    /// Issue evidence summary or exact issue location.
    /// </summary>
    internal sealed record TransformIssueEvidenceSummary
    {
        /// <summary>
        /// Stable issue identity used by the entry route.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Key { get; init; }

        /// <summary>
        /// Target id that owns the evidence row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Evidence row kind.
        /// </summary>
        public string Kind { get; init; } = TransformEvidenceKinds.Issue;

        /// <summary>
        /// Targets represented by an aggregate summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<string> TargetIds { get; init; }

        /// <summary>
        /// Number of represented targets.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int TargetCount { get; init; }

        /// <summary>
        /// Number of exact issue locations represented by the summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int LocationCount { get; init; }

        /// <summary>
        /// Number of distinct files represented by the summary.
        /// </summary>
        public int FileCount { get; init; }

        /// <summary>
        /// Number of exact issue locations represented by the summary.
        /// </summary>
        public int IssueLocationCount { get; init; }

        /// <summary>
        /// Number of resolved issue locations represented by the summary.
        /// </summary>
        public int ResolvedCount { get; init; }

        /// <summary>
        /// Number of unresolved issue locations represented by the summary.
        /// </summary>
        public int UnresolvedCount { get; init; }

        /// <summary>
        /// Number of unverified issue locations represented by the summary.
        /// </summary>
        public int UnverifiedCount { get; init; }

        /// <summary>
        /// Number of ambiguous issue locations represented by the summary.
        /// </summary>
        public int AmbiguousCount { get; init; }

        /// <summary>
        /// Counts by target-local issue status.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<TransformCount> Statuses { get; init; }

        /// <summary>
        /// Distinct compact values used to search grouped issue evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<string> SearchFields { get; init; }

        /// <summary>
        /// Issue resolution status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Evidence kind that justified the status.
        /// </summary>
        public string EvidenceKind { get; init; }

        /// <summary>
        /// Review mode that produced the current issue-evidence verdict.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReviewMode { get; init; }

        /// <summary>
        /// Evidence certainty classification.
        /// </summary>
        public string Certainty { get; init; }

        /// <summary>
        /// Machine-readable evidence reason.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Workspace-relative issue file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Optional 1-based issue start line.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? StartLine { get; init; }

        /// <summary>
        /// Optional 1-based issue start column.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? StartColumn { get; init; }

        /// <summary>
        /// Optional 1-based issue end line.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EndLine { get; init; }

        /// <summary>
        /// Optional 1-based issue end column.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EndColumn { get; init; }

        /// <summary>
        /// Original source text retained on the imported issue entry.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SourceText { get; init; }

        /// <summary>
        /// Optional diagnostic code.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Code { get; init; }

        /// <summary>
        /// Optional diagnostic severity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Severity { get; init; }

        /// <summary>
        /// Optional issue category.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Category { get; init; }

        /// <summary>
        /// Optional diagnostic message.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Message { get; init; }

        /// <summary>
        /// Optional matched diff digest.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DiffDigest { get; init; }

        /// <summary>
        /// Optional cited evidence file path for semantic review.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EvidenceFilePath { get; init; }

        /// <summary>
        /// Optional cited evidence start line for semantic review.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EvidenceStartLine { get; init; }

        /// <summary>
        /// Optional cited evidence end line for semantic review.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EvidenceEndLine { get; init; }

        /// <summary>
        /// Optional cited evidence quote for semantic review.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EvidenceQuote { get; init; }

        /// <summary>
        /// Optional semantic review explanation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReviewExplanation { get; init; }

        /// <summary>
        /// Capture timestamp for the issue evidence row.
        /// </summary>
        public DateTime CapturedAt { get; init; }

        /// <summary>
        /// Source evidence event sequence, when this row came from a captured evidence event.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? SourceEventSequence { get; init; }

        /// <summary>
        /// Stable evidence row ordinal.
        /// </summary>
        public int Ordinal { get; init; }

        /// <summary>
        /// Optional imported issue row ordinal.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? IssueRowOrdinal { get; init; }

        /// <summary>
        /// Optional imported issue id.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string IssueId { get; init; }

        /// <summary>
        /// Optional imported issue fingerprint.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Fingerprint { get; init; }

        /// <summary>
        /// Persisted original capture-scoped code shapes for this issue location.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CodeShapeSet Shapes { get; init; }
    }

    /// <summary>
    /// Validation evidence summary.
    /// </summary>
    internal sealed record TransformValidationEvidenceSummary
    {
        /// <summary>
        /// Target id this validation row belongs to.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Whether this configured validation applies to every transform target.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool AppliesToAllTargets { get; init; }

        /// <summary>
        /// Targets represented by an observed-only aggregate.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<string> TargetIds { get; init; }

        /// <summary>
        /// Counts by target-local status.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<TransformCount> TargetStatuses { get; init; }

        /// <summary>
        /// Validation id.
        /// </summary>
        public string ValidationId { get; init; }

        /// <summary>
        /// Validation command.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Command { get; init; }

        /// <summary>
        /// Validation description from the contract.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Description { get; init; }

        /// <summary>
        /// Aggregate status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Exit code from the measured validation command.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// Validated absolute path to complete file-backed validation output.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OutputPath { get; init; }

        /// <summary>
        /// Whether persisted output was expected but its artifact is unavailable.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OutputUnavailable { get; init; }

        /// <summary>
        /// Whether the current result has inline or file-backed output.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HasOutput { get; init; }

        /// <summary>
        /// Number of targets with passing results.
        /// </summary>
        public int PassedCount { get; init; }

        /// <summary>
        /// Number of targets with failing results.
        /// </summary>
        public int FailedCount { get; init; }

        /// <summary>
        /// Number of targets missing results.
        /// </summary>
        public int MissingCount { get; init; }

        /// <summary>
        /// Latest completed validation time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? LatestCompletedAt { get; init; }

        /// <summary>
        /// Source validation event sequence, when this row has measured validation evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? SourceEventSequence { get; init; }

        /// <summary>
        /// Current matched result retained for internal consumers without changing the serialized payload.
        /// </summary>
        [JsonIgnore]
        internal TransformValidationResult CurrentResult { get; init; }
    }

    /// <summary>
    /// Current target facts required to build evidence read models.
    /// </summary>
    internal sealed record TransformEvidenceTargetFacts
    {
        /// <summary>
        /// Target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Current target source revision.
        /// </summary>
        public int SourceRevision { get; init; }

        /// <summary>
        /// Current changed-file facts without patch content.
        /// </summary>
        public IReadOnlyList<TransformCurrentFileDiff> CurrentFileDiffs { get; init; } = [];

        /// <summary>
        /// Current validation results.
        /// </summary>
        public IReadOnlyList<TransformValidationResult> ValidationResults { get; init; } = [];

        /// <summary>
        /// Current exact changed-edit pattern instances.
        /// </summary>
        public IReadOnlyList<ChangePatternInstance> PatternInstances { get; init; } = [];

        /// <summary>
        /// Latest issue evidence capture.
        /// </summary>
        public TransformIssueEvidenceCapture IssueEvidenceCapture { get; init; }
    }

    /// <summary>
    /// Indexes current-revision validation results while preserving LastOrDefault alias matching.
    /// </summary>
    internal sealed class TransformCurrentValidationResultIndex
    {
        /// <summary>
        /// One validation result and its source-list order.
        /// </summary>
        /// <param name="Ordinal">Zero-based source-list position.</param>
        /// <param name="Result">Indexed validation result.</param>
        private sealed record Entry(int Ordinal, TransformValidationResult Result);

        /// <summary>
        /// Latest entries indexed by validation id.
        /// </summary>
        private readonly Dictionary<string, Entry> validationIds = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Latest entries indexed by contract command.
        /// </summary>
        private readonly Dictionary<string, Entry> contractCommands = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Latest entries indexed by executed command.
        /// </summary>
        private readonly Dictionary<string, Entry> commands = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Latest entry whose validation id is null.
        /// </summary>
        private Entry nullValidationId;

        /// <summary>
        /// Latest entry whose contract command is null.
        /// </summary>
        private Entry nullContractCommand;

        /// <summary>
        /// Latest entry whose executed command is null.
        /// </summary>
        private Entry nullCommand;

        /// <summary>
        /// Indexes validation aliases for the supplied source revision.
        /// </summary>
        internal TransformCurrentValidationResultIndex(
            int sourceRevision,
            IReadOnlyList<TransformValidationResult> results)
        {
            sourceRevision = Math.Max(0, sourceRevision);
            results ??= [];
            for (var ordinal = 0; ordinal < results.Count; ordinal++) {
                var result = results[ordinal];
                if (result.SourceRevision != sourceRevision) {
                    continue;
                }
                var entry = new Entry(ordinal, result);
                Record(validationIds, result.ValidationId, entry, ref nullValidationId);
                Record(contractCommands, result.ContractCommand, entry, ref nullContractCommand);
                Record(commands, result.Command, entry, ref nullCommand);
            }
        }

        /// <summary>
        /// Finds the last current result matching validation id or either command alias.
        /// </summary>
        internal TransformValidationResult Find(string validationId, string command)
        {
            Entry latest = null;
            SelectLatest(ref latest, Find(validationIds, validationId, nullValidationId));
            SelectLatest(ref latest, Find(contractCommands, command, nullContractCommand));
            SelectLatest(ref latest, Find(commands, command, nullCommand));
            return latest?.Result;
        }

        /// <summary>
        /// Records one keyed or null-key entry while preserving latest-wins behavior.
        /// </summary>
        private static void Record(
            IDictionary<string, Entry> entries,
            string key,
            Entry entry,
            ref Entry nullEntry)
        {
            if (key is null) {
                nullEntry = entry;
                return;
            }
            entries[key] = entry;
        }

        /// <summary>
        /// Finds one keyed entry or its corresponding null-key entry.
        /// </summary>
        private static Entry Find(
            IReadOnlyDictionary<string, Entry> entries,
            string key,
            Entry nullEntry) =>
            key is null ? nullEntry : entries.GetValueOrDefault(key);

        /// <summary>
        /// Retains the candidate occurring latest in the source result list.
        /// </summary>
        private static void SelectLatest(ref Entry latest, Entry candidate)
        {
            if (candidate is not null
                && (latest is null || candidate.Ordinal > latest.Ordinal)) {
                latest = candidate;
            }
        }
    }

    /// <summary>
    /// Pattern evidence summary.
    /// </summary>
    internal sealed record TransformPatternEvidenceSummary
    {
        /// <summary>
        /// Target id this pattern evidence row belongs to.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Whether this configured pattern applies to every transform target.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool AppliesToAllTargets { get; init; }

        /// <summary>
        /// Targets with evidence for this aggregate.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<string> TargetIds { get; init; }

        /// <summary>
        /// Counts by target-local status.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public IReadOnlyList<TransformCount> TargetStatuses { get; init; }

        /// <summary>
        /// Pattern id.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Pattern title.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Title { get; init; }

        /// <summary>
        /// Pattern description from the contract.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Description { get; init; }

        /// <summary>
        /// Optional source/example form supplied by the pattern descriptor.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Find { get; init; }

        /// <summary>
        /// Optional desired/example form supplied by the pattern descriptor.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Ensure { get; init; }

        /// <summary>
        /// Optional forbidden form supplied by the pattern descriptor.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Forbid { get; init; }

        /// <summary>
        /// Derived structural analysis for the pattern diff preview.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternDefinitionAnalysis PatternDefinitionAnalysis { get; init; }

        /// <summary>
        /// Pattern operation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Operation { get; init; }

        /// <summary>
        /// Pattern role.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternRole { get; init; }

        /// <summary>
        /// Number of current pattern instances.
        /// </summary>
        public int InstanceCount { get; init; }

        /// <summary>
        /// Number of targets with evidence for this pattern.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Counts by instance status.
        /// </summary>
        public IReadOnlyList<TransformCount> InstanceStatuses { get; init; } = [];

        /// <summary>
        /// Number of files with pattern evidence locations.
        /// </summary>
        public int FileCount { get; init; }

        /// <summary>
        /// Number of exact persisted occurrences or built-in evidence edges.
        /// </summary>
        public int LocationCount { get; init; }

        /// <summary>
        /// Evidence sources contributing to the unified row.
        /// </summary>
        public IReadOnlyList<string> Provenance { get; init; } = [];

        /// <summary>
        /// Distinct accepted real-source shape candidates for the pattern forms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformPatternShapeCandidate> ShapeCandidates { get; init; }

    }

    /// <summary>
    /// One distinct real-source shape candidate accepted for a pattern form.
    /// </summary>
    internal sealed record TransformPatternShapeCandidate(
        string TargetId,
        string InstanceId,
        string FormName,
        string FormRole,
        string Side,
        CodeShapeSet Shapes);

    /// <summary>
    /// Compact transform evidence catalog.
    /// </summary>
    internal sealed record TransformEvidenceCatalog
    {
        /// <summary>
        /// Resource discriminator serialized in the catalog response.
        /// </summary>
        public string Operation { get; init; } = "evidence.catalog";
        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Stable target identities represented by the catalog.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; } = [];

        /// <summary>
        /// Aggregate evidence rollups included in the catalog.
        /// </summary>
        public TransformEvidenceSummary Evidence { get; init; }
    }

    /// <summary>
    /// Shared sizing policy for generic evidence entry continuation batches.
    /// </summary>
    internal static class TransformEvidenceEntryBatchPolicy
    {
        /// <summary>
        /// Target results loaded per continuation request by default.
        /// </summary>
        internal const int DefaultSize = 50;

        /// <summary>
        /// Maximum target results accepted in one continuation request.
        /// </summary>
        internal const int MaximumSize = 100;
    }

    /// <summary>
    /// One generic target result in an evidence entry batch.
    /// </summary>
    internal sealed record TransformEvidenceTargetResult
    {
        /// <summary>
        /// Stable target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Target-local pattern evidence, when requested.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformPatternEvidenceSummary Pattern { get; init; }

        /// <summary>
        /// Target-local validation evidence, when requested.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformValidationEvidenceSummary Validation { get; init; }

        /// <summary>
        /// Exact issue evidence locations, when requested.
        /// </summary>
        public IReadOnlyList<TransformIssueEvidenceSummary> Issues { get; init; } = [];

        /// <summary>
        /// Exact pattern evidence locations, when requested.
        /// </summary>
        public IReadOnlyList<TransformEvidenceLocationFile> Locations { get; init; } = [];

        /// <summary>
        /// Current changed-file metadata relevant to this result.
        /// </summary>
        public IReadOnlyList<TransformCurrentFileDiff> CurrentFileDiffs { get; init; } = [];
    }

    /// <summary>
    /// Generic evidence entry continuation batch read model.
    /// </summary>
    internal sealed record TransformEvidenceEntryBatch
    {
        /// <summary>
        /// Resource discriminator.
        /// </summary>
        public string Operation { get; init; } = "evidence.entry";

        /// <summary>
        /// Stable transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Last event sequence represented by this batch.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Evidence kind.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Evidence identity.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Aggregate summary for the selected evidence kind.
        /// </summary>
        public object Summary { get; init; }

        /// <summary>
        /// One-based batch index.
        /// </summary>
        public int BatchIndex { get; init; }

        /// <summary>
        /// Requested bounded batch size.
        /// </summary>
        public int BatchSize { get; init; }

        /// <summary>
        /// Number of continuation batches in the filtered result.
        /// </summary>
        public int BatchCount { get; init; }

        /// <summary>
        /// Number of target results in the full filtered result.
        /// </summary>
        public int TotalCount { get; init; }

        /// <summary>
        /// Requested target results.
        /// </summary>
        public IReadOnlyList<TransformEvidenceTargetResult> Rows { get; init; } = [];
    }

    /// <summary>
    /// Lightweight pattern evidence for one target and file.
    /// </summary>
    internal sealed record TransformEvidencePatternFileSummary
    {
        /// <summary>
        /// Stable target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Pattern identifier represented by the file.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Dashboard-normalized file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Whether the file has a current changed-file diff.
        /// </summary>
        public bool HasDiff { get; init; }

        /// <summary>
        /// Changed-file type when diff evidence exists.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FileChangeKind? ChangeType { get; init; }

        /// <summary>
        /// Number of pattern instances represented by the file.
        /// </summary>
        public int InstanceCount { get; init; }

        /// <summary>
        /// Number of exact evidence locations represented by the file.
        /// </summary>
        public int LocationCount { get; init; }

        /// <summary>
        /// Counts by pattern instance status.
        /// </summary>
        public IReadOnlyList<TransformCount> InstanceStatuses { get; init; } = [];
    }

    /// <summary>
    /// One bounded page of lightweight pattern evidence files.
    /// </summary>
    internal sealed record TransformEvidencePatternFilePage
    {
        /// <summary>
        /// Resource discriminator.
        /// </summary>
        public string Operation { get; init; } = "evidence.pattern-files";

        /// <summary>
        /// Stable transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Last event sequence represented by the page.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Pattern identifier represented by the page.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Aggregate descriptor included on the first page.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformPatternEvidenceSummary Summary { get; init; }

        /// <summary>
        /// One-based page index.
        /// </summary>
        public int PageIndex { get; init; }

        /// <summary>
        /// Requested bounded page size.
        /// </summary>
        public int PageSize { get; init; }

        /// <summary>
        /// Number of pages in the filtered result.
        /// </summary>
        public int PageCount { get; init; }

        /// <summary>
        /// Number of files in the full filtered result.
        /// </summary>
        public int TotalCount { get; init; }

        /// <summary>
        /// Requested lightweight file summaries.
        /// </summary>
        public IReadOnlyList<TransformEvidencePatternFileSummary> Items { get; init; } = [];
    }

    /// <summary>
    /// Main database and WAL metadata used to validate cached transform read models.
    /// </summary>
    internal readonly record struct TransformStorageStamp(
        TransformStorageFileStamp Database,
        TransformStorageFileStamp Wal)
    {
        /// <summary>
        /// Whether the storage files are readable and suitable for cache validation.
        /// </summary>
        internal bool IsCacheable =>
            Database.Readable && Database.Exists && Wal.Readable;

        /// <summary>
        /// Reads the database and write-ahead-log storage stamps.
        /// </summary>
        internal static TransformStorageStamp Read(string databasePath) =>
            new(
                TransformStorageFileStamp.Read(databasePath),
                TransformStorageFileStamp.Read(databasePath + "-wal"));
    }

    /// <summary>
    /// Length and UTC write time for one transform storage file.
    /// </summary>
    internal readonly record struct TransformStorageFileStamp(
        bool Readable,
        bool Exists,
        long Length,
        long LastWriteTimeUtcTicks)
    {
        /// <summary>
        /// Reads one storage file stamp without propagating file-system access failures.
        /// </summary>
        internal static TransformStorageFileStamp Read(string path)
        {
            try {
                var file = new FileInfo(path);
                file.Refresh();
                return file.Exists
                    ? new TransformStorageFileStamp(
                        true,
                        true,
                        file.Length,
                        file.LastWriteTimeUtc.Ticks)
                    : new TransformStorageFileStamp(true, false, 0, 0);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException) {
                return new TransformStorageFileStamp(false, false, 0, 0);
            }
        }
    }

    /// <summary>
    /// Transform evidence read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Synchronizes the bounded last-used transform evidence read context.
        /// </summary>
        private readonly Lock transformEvidenceReadContextSync = new();

        /// <summary>
        /// Last stable transform evidence context retained by this workspace service.
        /// </summary>
        private TransformEvidenceReadContext transformEvidenceReadContext;

        /// <summary>
        /// Provenance emitted for deterministic evidence.
        /// </summary>
        private static readonly string[] DeterministicEvidenceProvenance =
            ["deterministic"];

        /// <summary>
        /// Stable shared inputs for catalog and batched evidence reads.
        /// </summary>
        private sealed record TransformEvidenceReadContext(
            TransformStorageStamp StorageStamp,
            Transform Transform,
            long LastEventSequence,
            IReadOnlyList<string> TargetIds,
            TransformContract Contract,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> Targets,
            IReadOnlyList<TransformEvidenceEdge> CorrelationEdges,
            IReadOnlyList<TransformValidationEvidenceSummary> ValidationRows,
            IReadOnlyList<TransformPatternEvidenceSummary> PatternRows,
            IReadOnlyList<TransformIssueEvidenceSummary> IssueRows,
            TransformEvidenceSummary Evidence);

        /// <summary>
        /// Builds validation, pattern, and file evidence rollups.
        /// </summary>
        private static TransformEvidenceSummary BuildEvidenceSummary(
            TransformContract contract,
            IReadOnlyList<TransformValidationEvidenceSummary> validationRows,
            IReadOnlyList<TransformPatternEvidenceSummary> patternRows,
            IReadOnlyList<TransformIssueEvidenceSummary> seedRows)
        {
            return new TransformEvidenceSummary {
                Validations = AggregateValidationEvidence(validationRows, contract),
                Patterns = AggregatePatternEvidence(patternRows, contract),
                Issues = AggregateIssueEvidence(seedRows),
                ValidationCellCount = validationRows.Sum(row => row.PassedCount + row.FailedCount + row.MissingCount),
                PassedValidationCount = validationRows.Sum(row => row.PassedCount),
                FailedValidationCount = validationRows.Sum(row => row.FailedCount),
                MissingValidationCount = validationRows.Sum(row => row.MissingCount),
                IssueEvidenceCount = seedRows.Count,
                IssueEvidenceResolvedCount = seedRows.Count(row =>
                    string.Equals(row.Status, TransformIssueEvidenceStatuses.Resolved, StringComparison.OrdinalIgnoreCase)),
                IssueEvidenceUnresolvedCount = seedRows.Count(row =>
                    string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase)),
                IssueEvidenceUnverifiedCount = seedRows.Count(row =>
                    string.Equals(row.Status, TransformIssueEvidenceStatuses.Unverified, StringComparison.OrdinalIgnoreCase)),
                IssueEvidenceAmbiguousCount = seedRows.Count(row =>
                    string.Equals(row.Status, TransformIssueEvidenceStatuses.Ambiguous, StringComparison.OrdinalIgnoreCase))
            };
        }

        /// <summary>
        /// Collapses target validation cells into one catalog entry per validation identity.
        /// </summary>
        private static IReadOnlyList<TransformValidationEvidenceSummary> AggregateValidationEvidence(
            IReadOnlyList<TransformValidationEvidenceSummary> rows,
            TransformContract contract)
        {
            var configuredIds = (contract?.Validations ?? [])
                .Select(validation => validation.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. (rows ?? [])
                .GroupBy(row => row.ValidationId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var entries = group.ToList();
                    var representative = entries[0];
                    var appliesToAllTargets = configuredIds.Contains(group.Key);
                    return representative with {
                        TargetId = null,
                        AppliesToAllTargets = appliesToAllTargets,
                        TargetIds = appliesToAllTargets
                            ? []
                            : [.. entries.Select(row => row.TargetId)
                                .Where(id => !string.IsNullOrWhiteSpace(id))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)],
                        TargetStatuses = CountStatuses(entries.Select(row => row.Status)),
                        Status = SelectAttentionStatus(entries.Select(row => row.Status)),
                        ExitCode = null,
                        OutputPath = null,
                        OutputUnavailable = false,
                        HasOutput = false,
                        PassedCount = entries.Sum(row => row.PassedCount),
                        FailedCount = entries.Sum(row => row.FailedCount),
                        MissingCount = entries.Sum(row => row.MissingCount),
                        LatestCompletedAt = entries
                            .Select(row => row.LatestCompletedAt)
                            .Where(value => value is not null)
                            .DefaultIfEmpty()
                            .Max(),
                        SourceEventSequence = entries
                            .Select(row => row.SourceEventSequence)
                            .Where(value => value is not null)
                            .DefaultIfEmpty()
                            .Max(),
                        CurrentResult = null
                    };
                })];
        }

        /// <summary>
        /// Collapses target pattern rows into one catalog entry per pattern identity.
        /// </summary>
        private static IReadOnlyList<TransformPatternEvidenceSummary> AggregatePatternEvidence(
            IReadOnlyList<TransformPatternEvidenceSummary> rows,
            TransformContract contract)
        {
            var expectedDescriptors = (contract?.ExpectedPatterns ?? [])
                .ToDictionary(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase);
            var forbiddenDescriptors = (contract?.ForbiddenPatterns ?? [])
                .ToDictionary(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase);
            var configuredIds = (contract?.ToChangePatterns() ?? [])
                .Concat(BuiltInChangeEvidence.Patterns)
                .Select(pattern => pattern.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. (rows ?? [])
                .GroupBy(row => row.PatternId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var entries = group.ToList();
                    var representative = entries[0];
                    var evidenceEntries = entries.Where(HasPatternEvidence).ToList();
                    expectedDescriptors.TryGetValue(group.Key, out var expectedDescriptor);
                    forbiddenDescriptors.TryGetValue(group.Key, out var forbiddenDescriptor);
                    return representative with {
                        TargetId = null,
                        AppliesToAllTargets = configuredIds.Contains(group.Key),
                        TargetIds = configuredIds.Contains(group.Key)
                            ? []
                            : [.. evidenceEntries
                                .Select(row => row.TargetId)
                                .Where(id => !string.IsNullOrWhiteSpace(id))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)],
                        TargetStatuses = CountPatternTargetStatuses(
                            entries.Select(row => row.InstanceStatuses)),
                        Find = expectedDescriptor?.Find ?? forbiddenDescriptor?.Find ?? representative.Find,
                        Ensure = expectedDescriptor?.Ensure ?? representative.Ensure,
                        Forbid = forbiddenDescriptor?.Forbid ?? representative.Forbid,
                        InstanceCount = entries.Sum(row => row.InstanceCount),
                        TargetCount = evidenceEntries.Count,
                        InstanceStatuses = MergeCounts(entries.SelectMany(row => row.InstanceStatuses ?? [])),
                        FileCount = entries.Sum(row => row.FileCount),
                        LocationCount = entries.Sum(row => row.LocationCount),
                        Provenance = [.. entries
                            .SelectMany(row => row.Provenance ?? [])
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)]
                    };
                })];
        }

        /// <summary>
        /// Collapses exact issue locations into one catalog entry per issue identity.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceSummary> AggregateIssueEvidence(
            IReadOnlyList<TransformIssueEvidenceSummary> rows) =>
            [.. (rows ?? [])
                .GroupBy(IssueEvidenceKey, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var entries = group.ToList();
                    var representative = entries[0];
                    var targetIds = entries
                        .Select(row => row.TargetId)
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    return ToIssueIndexSummary(representative) with {
                        Key = group.Key,
                        TargetId = null,
                        TargetIds = targetIds,
                        TargetCount = targetIds.Count,
                        LocationCount = entries.Count,
                        FileCount = entries
                            .Select(row => row.FilePath)
                            .Where(path => !string.IsNullOrWhiteSpace(path))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Count(),
                        IssueLocationCount = entries.Count,
                        ResolvedCount = entries.Count(row => string.Equals(
                            row.Status,
                            TransformIssueEvidenceStatuses.Resolved,
                            StringComparison.OrdinalIgnoreCase)),
                        UnresolvedCount = entries.Count(row => string.Equals(
                            row.Status,
                            TransformIssueEvidenceStatuses.Unresolved,
                            StringComparison.OrdinalIgnoreCase)),
                        UnverifiedCount = entries.Count(row => string.Equals(
                            row.Status,
                            TransformIssueEvidenceStatuses.Unverified,
                            StringComparison.OrdinalIgnoreCase)),
                        AmbiguousCount = entries.Count(row => string.Equals(
                            row.Status,
                            TransformIssueEvidenceStatuses.Ambiguous,
                            StringComparison.OrdinalIgnoreCase)),
                        Statuses = CountStatuses(entries.Select(row => row.Status)),
                        SearchFields = [.. entries
                            .SelectMany(row => new[] {
                                row.TargetId,
                                row.Code,
                                row.Message,
                                row.Reason,
                                row.FilePath,
                                row.Category,
                                row.Severity,
                                row.Status
                            })
                            .Where(value => !string.IsNullOrWhiteSpace(value))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)],
                        Status = SelectAttentionStatus(entries.Select(row => row.Status)),
                        FilePath = null,
                        StartLine = null,
                        StartColumn = null,
                        EndLine = null,
                        EndColumn = null,
                        DiffDigest = null,
                        EvidenceFilePath = null,
                        EvidenceStartLine = null,
                        EvidenceEndLine = null,
                        CapturedAt = entries.Max(row => row.CapturedAt),
                        SourceEventSequence = entries
                            .Select(row => row.SourceEventSequence)
                            .Where(value => value is not null)
                            .DefaultIfEmpty()
                            .Max(),
                        Ordinal = entries.Min(row => row.Ordinal),
                        IssueRowOrdinal = null
                    };
                })];

        /// <summary>
        /// Returns the stable issue identity used by catalog and entry routes.
        /// </summary>
        private static string IssueEvidenceKey(TransformIssueEvidenceSummary row) =>
            !string.IsNullOrWhiteSpace(row.Code)
                ? row.Code
                : !string.IsNullOrWhiteSpace(row.IssueId)
                    ? $"issue:{row.IssueId}"
                    : !string.IsNullOrWhiteSpace(row.Fingerprint)
                        ? $"fingerprint:{row.Fingerprint}"
                        : $"location:{HashUtils.GetSha256Hex(string.Join(
                            '\u001f',
                            row.TargetId,
                            row.FilePath,
                            row.StartLine?.ToString(CultureInfo.InvariantCulture),
                            row.EndLine?.ToString(CultureInfo.InvariantCulture),
                            row.Category,
                            row.Message,
                            (row.IssueRowOrdinal ?? row.Ordinal).ToString(CultureInfo.InvariantCulture)))[..16]}";

        /// <summary>
        /// Counts normalized statuses.
        /// </summary>
        private static IReadOnlyList<TransformCount> CountStatuses(IEnumerable<string> statuses) =>
            [.. (statuses ?? [])
                .Select(status => status.TrimToNull() ?? "unknown")
                .GroupBy(status => status, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TransformCount { Name = group.Key, Count = group.Count() })
                .OrderByDescending(count => count.Count)
                .ThenBy(count => count.Name, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Merges named counters.
        /// </summary>
        private static IReadOnlyList<TransformCount> MergeCounts(IEnumerable<TransformCount> counts) =>
            [.. (counts ?? [])
                .Where(count => count is not null)
                .GroupBy(count => count.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TransformCount {
                    Name = group.Key,
                    Count = group.Sum(count => count.Count)
                })
                .OrderByDescending(count => count.Count)
                .ThenBy(count => count.Name, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Counts one attention status per target carrying pattern evidence.
        /// </summary>
        private static IReadOnlyList<TransformCount> CountPatternTargetStatuses(
            IEnumerable<IEnumerable<TransformCount>> statusesByTarget) =>
            CountStatuses((statusesByTarget ?? [])
                .Select(statuses => (statuses ?? [])
                    .Where(count => count is not null && count.Count > 0)
                    .Select(count => count.Name)
                    .ToList())
                .Where(statuses => statuses.Count > 0)
                .Select(SelectAttentionStatus));

        /// <summary>
        /// Selects the most attention-worthy status deterministically.
        /// </summary>
        private static string SelectAttentionStatus(IEnumerable<string> statuses) =>
            (statuses ?? [])
                .Select(status => status.TrimToNull() ?? "unknown")
                .OrderBy(EvidenceAttentionRank)
                .ThenBy(status => status, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? "unknown";

        /// <summary>
        /// Orders evidence states from attention-required to healthy.
        /// </summary>
        private static int EvidenceAttentionRank(string status) =>
            (status ?? string.Empty).ToLowerInvariant() switch {
                "failed" or "failure" or "error" or "violated" or "unresolved" => 0,
                "ambiguous" or "review-needed" or "review" or "missing" or "unverified" or "unknown" or "pending" => 1,
                "observed" or "resolved" or "passed" or "satisfied" or "avoided" => 3,
                _ => 2
            };

        /// <summary>
        /// Projects compact outcome facts and current evidence into the evidence target model.
        /// </summary>
        private static TransformEvidenceTargetFacts CreateEvidenceTargetFacts(
            TargetOutcomeFacts facts,
            IReadOnlyList<TransformCurrentFileDiff> currentFileDiffs,
            TransformIssueEvidenceCapture issueEvidence,
            IReadOnlyList<ChangePatternInstance> patternInstances) =>
            new() {
                TargetId = facts.TargetId,
                SourceRevision = facts.State?.SourceRevision ?? 0,
                CurrentFileDiffs = currentFileDiffs ?? [],
                ValidationResults = facts.ValidationResults,
                PatternInstances = patternInstances ?? [],
                IssueEvidenceCapture = issueEvidence
            };

        /// <summary>
        /// Projects a validation-specific execution snapshot into evidence target facts.
        /// </summary>
        private static TransformEvidenceTargetFacts CreateEvidenceTargetFacts(
            TargetExecutionSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));
            return new TransformEvidenceTargetFacts {
                TargetId = snapshot.TargetId,
                SourceRevision = snapshot.State?.SourceRevision ?? 0,
                CurrentFileDiffs = snapshot.CurrentFileDiffs,
                ValidationResults = snapshot.ValidationResults,
                PatternInstances = snapshot.PatternInstances,
                IssueEvidenceCapture = snapshot.IssueEvidenceCapture
            };
        }

        /// <summary>
        /// Loads the evidence-only index.
        /// </summary>
        internal TransformEvidenceCatalog GetTransformEvidenceCatalog(string idOrName)
        {
            var context = GetTransformEvidenceReadContext(idOrName);
            return new TransformEvidenceCatalog {
                TransformId = context.Transform.Id,
                TransformName = context.Transform.Name,
                LastEventSequence = context.LastEventSequence,
                TargetIds = context.TargetIds,
                Evidence = context.Evidence
            };
        }

        /// <summary>
        /// Loads or reuses one storage-stamp-validated evidence read context.
        /// </summary>
        private TransformEvidenceReadContext GetTransformEvidenceReadContext(
            string idOrName,
            bool allowRetry = true)
        {
            lock (transformEvidenceReadContextSync) {
                if (transformEvidenceReadContext is { } cached
                    && (string.Equals(cached.Transform.Id, idOrName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cached.Transform.Name, idOrName, StringComparison.OrdinalIgnoreCase))) {
                    var cachedStamp = TransformStorageStamp.Read(cached.Transform.DatabaseFilePath);
                    if (cachedStamp.IsCacheable
                        && cached.StorageStamp == cachedStamp
                        && TransformStorageStamp.Read(cached.Transform.DatabaseFilePath) == cachedStamp) {
                        return cached;
                    }
                    transformEvidenceReadContext = null;
                }
            }
            var identity = GetTransformReadContext(idOrName);
            var initialStamp = TransformStorageStamp.Read(identity.DatabaseFilePath);
            lock (transformEvidenceReadContextSync) {
                if (initialStamp.IsCacheable
                    && transformEvidenceReadContext is { } cached
                    && string.Equals(cached.Transform.Id, identity.Id, StringComparison.OrdinalIgnoreCase)
                    && cached.StorageStamp == initialStamp
                    && TransformStorageStamp.Read(identity.DatabaseFilePath) == initialStamp) {
                    return cached;
                }
                var database = TransformDatabase.OpenReadOnly(identity.DatabaseFilePath);
                var built = database.ExecuteReadSnapshot(() => {
                    var transform = database.LoadTransformSnapshot(identity.StateDirectory, identity.Id);
                    var targetIds = transform.Targets
                        .Select(target => target.Id)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(id => id, StringComparer.Ordinal)
                        .ToList();
                    var currentFileDiffs = database.LoadCurrentFileDiffs(
                            transform,
                            targetIds,
                            includePatchContent: false)
                        .GroupBy(file => file.TargetId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(
                            files => files.Key,
                            files => (IReadOnlyList<TransformCurrentFileDiff>)[.. files],
                            StringComparer.OrdinalIgnoreCase);
                    var issueEvidence = database.LoadCurrentIssueEvidenceIndex(transform, targetIds);
                    var patternInstances = database.LoadCurrentPatternChangeInstances(
                        transform,
                        targetIds);
                    var targets = database.LoadTargetOutcomeFacts(
                            transform,
                            targetIds,
                            includeIssueEvidenceCounts: false)
                        .ToDictionary(
                            facts => facts.TargetId,
                            facts => CreateEvidenceTargetFacts(
                                facts,
                                currentFileDiffs.GetValueOrDefault(facts.TargetId),
                                issueEvidence.GetValueOrDefault(facts.TargetId),
                                patternInstances.GetValueOrDefault(facts.TargetId)),
                            StringComparer.OrdinalIgnoreCase);
                    var contract = transform.LoadTransformContract();
                    var issueCaptures = database.LoadLatestScopeIssueCaptures(
                        transform,
                        includeSourceRecords: false);
                    var correlationEdges = database.LoadCurrentEvidenceEdges(
                        transform,
                        issueEvidence,
                        includeFacts: true);
                    var classifiedTargetIds = database.LoadCurrentClassifiedTargetIds(transform)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    classifiedTargetIds.UnionWith(
                        database.LoadClassifiedTargetIds(transform)
                            .Where(targetId =>
                                (currentFileDiffs.GetValueOrDefault(targetId)?.Count ?? 0) == 0));
                    var validationRows = BuildValidationMatrix(contract, targets);
                    var patternDefinitionAnalyses = database
                        .LoadPatternDefinitionAnalyses(
                            transform.Id,
                            contract?.ToChangePatterns() ?? [])
                        .ToDictionary(
                            analysis => analysis.PatternId,
                            StringComparer.OrdinalIgnoreCase);
                    var patternRows = BuildPatternEvidenceRows(
                        contract,
                        targets,
                        patternDefinitionAnalyses,
                        correlationEdges,
                        classifiedTargetIds);
                    var issueRows = BuildIssueEvidenceRows(
                        targets,
                        issueCaptures,
                        issueAttributions: database.LoadCurrentIssueChangeAttributions(
                            transform,
                            targetIds));
                    return new TransformEvidenceReadContext(
                        initialStamp,
                        transform,
                        database.LoadLastEventSequence(transform.Id),
                        targetIds,
                        contract,
                        targets,
                        correlationEdges,
                        validationRows,
                        patternRows,
                        issueRows,
                        BuildEvidenceSummary(contract, validationRows, patternRows, issueRows));
                });
                var completedStamp = TransformStorageStamp.Read(identity.DatabaseFilePath);
                if (initialStamp.IsCacheable && completedStamp == initialStamp) {
                    transformEvidenceReadContext = built with { StorageStamp = completedStamp };
                    return transformEvidenceReadContext;
                }
                transformEvidenceReadContext = null;
                if (initialStamp.IsCacheable) {
                    if (allowRetry) {
                        return GetTransformEvidenceReadContext(idOrName, allowRetry: false);
                    }
                    throw new IOException(
                        $"Transform `{identity.Name}` changed repeatedly while its evidence catalog was being read.");
                }
                return built;
            }
        }

        /// <summary>
        /// Loads one generic evidence identity as a filtered, bounded target batch.
        /// </summary>
        internal TransformEvidenceEntryBatch GetTransformEvidenceEntryBatch(
            string idOrName,
            string kind,
            string key,
            int batch = 1,
            int batchSize = TransformEvidenceEntryBatchPolicy.DefaultSize,
            string targetId = null,
            string status = null,
            string search = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind, nameof(kind));
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(key));
            if (batch < 1) {
                throw new ArgumentOutOfRangeException(nameof(batch), "batch must be a positive integer.");
            }
            if (batchSize is < 1 or > TransformEvidenceEntryBatchPolicy.MaximumSize) {
                throw new ArgumentOutOfRangeException(
                    nameof(batchSize),
                    $"batchSize must be between 1 and {TransformEvidenceEntryBatchPolicy.MaximumSize}.");
            }
            kind = kind.Trim().ToLowerInvariant();
            if (!string.Equals(kind, TransformEvidenceKinds.Pattern, StringComparison.Ordinal)
                && !string.Equals(kind, TransformEvidenceKinds.Validation, StringComparison.Ordinal)
                && !string.Equals(kind, TransformEvidenceKinds.Issue, StringComparison.Ordinal)) {
                throw new FileNotFoundException($"Evidence kind `{kind}` was not found.");
            }
            key = key.Trim();
            targetId = targetId.TrimToNull();
            status = status.TrimToNull();
            search = search.TrimToNull();
            return BuildTransformEvidenceResource(
                idOrName,
                targetId,
                $"evidence entry `{kind}/{key}`",
                allowRetry: true,
                build: (context, database) => kind switch {
                    TransformEvidenceKinds.Pattern => CreatePatternEvidenceEntryBatch(
                        database,
                        context.Transform,
                        context.LastEventSequence,
                        key,
                        batch,
                        batchSize,
                        targetId,
                        status,
                        search,
                        context.Contract,
                        context.PatternRows,
                        context.Targets,
                        context.CorrelationEdges),
                    TransformEvidenceKinds.Validation => CreateValidationEvidenceEntryBatch(
                        database,
                        context.Transform,
                        context.LastEventSequence,
                        key,
                        batch,
                        batchSize,
                        targetId,
                        status,
                        search,
                        context.Contract,
                        context.ValidationRows,
                        context.Targets),
                    _ => CreateIssueEvidenceEntryBatch(
                        database,
                        context.Transform,
                        context.LastEventSequence,
                        key,
                        batch,
                        batchSize,
                        targetId,
                        status,
                        search,
                        context.IssueRows,
                        context.Targets,
                        context.CorrelationEdges)
                });
        }

        /// <summary>
        /// Loads one lightweight pattern evidence file page.
        /// </summary>
        internal TransformEvidencePatternFilePage GetTransformEvidencePatternFiles(
            string idOrName,
            string patternId,
            int page = 1,
            int pageSize = TransformEvidenceEntryBatchPolicy.MaximumSize,
            string targetId = null,
            string status = null,
            string search = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(patternId, nameof(patternId));
            if (page < 1) {
                throw new ArgumentOutOfRangeException(nameof(page), "page must be a positive integer.");
            }
            if (pageSize is < 1 or > TransformEvidenceEntryBatchPolicy.MaximumSize) {
                throw new ArgumentOutOfRangeException(
                    nameof(pageSize),
                    $"pageSize must be between 1 and {TransformEvidenceEntryBatchPolicy.MaximumSize}.");
            }
            patternId = patternId.Trim();
            targetId = targetId.TrimToNull();
            status = status.TrimToNull();
            search = search.TrimToNull();
            return BuildTransformEvidenceResource(
                idOrName,
                targetId,
                $"pattern evidence files `{patternId}`",
                allowRetry: true,
                build: (context, database) => CreatePatternEvidenceFilePage(
                    database,
                    context.Transform,
                    context.LastEventSequence,
                    patternId,
                    page,
                    pageSize,
                    targetId,
                    status,
                    search,
                    context.Contract,
                    context.PatternRows,
                    context.Targets,
                    context.CorrelationEdges));
        }

        /// <summary>
        /// Builds one Evidence resource from a revision-stable shared read context.
        /// </summary>
        private TResult BuildTransformEvidenceResource<TResult>(
            string idOrName,
            string targetId,
            string subject,
            bool allowRetry,
            Func<TransformEvidenceReadContext, TransformDatabase, TResult> build)
        {
            var context = GetTransformEvidenceReadContext(idOrName);
            var transform = context.Transform;
            if (targetId is not null && transform.GetTarget(targetId) is null) {
                throw new FileNotFoundException(
                    $"Target `{targetId}` was not found in transform `{transform.Name}`.");
            }
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            var result = build(context, database);
            if (context.StorageStamp.IsCacheable
                && TransformStorageStamp.Read(transform.DatabaseFilePath) != context.StorageStamp) {
                lock (transformEvidenceReadContextSync) {
                    if (ReferenceEquals(transformEvidenceReadContext, context)) {
                        transformEvidenceReadContext = null;
                    }
                }
                if (allowRetry) {
                    return BuildTransformEvidenceResource(
                        idOrName,
                        targetId,
                        subject,
                        allowRetry: false,
                        build: build);
                }
                throw new IOException(
                    $"Transform `{transform.Name}` changed repeatedly while {subject} was being read.");
            }
            return result;
        }

        /// <summary>
        /// Materializes one lightweight pattern file page without exact location payloads.
        /// </summary>
        private static TransformEvidencePatternFilePage CreatePatternEvidenceFilePage(
            TransformDatabase database,
            Transform transform,
            long lastEventSequence,
            string patternId,
            int page,
            int pageSize,
            string targetId,
            string status,
            string search,
            TransformContract contract,
            IReadOnlyList<TransformPatternEvidenceSummary> patternRows,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets,
            IReadOnlyList<TransformEvidenceEdge> correlationEdges)
        {
            var definition = ResolvePatternEvidenceDefinition(
                transform,
                contract,
                patternRows,
                patternId);
            var patternContract = definition.Contract;
            var identityRows = definition.Rows;
            var matchingRows = identityRows
                .Where(row => MatchesPatternEvidenceFilters(row, targetId, status))
                .OrderBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.TargetId, StringComparer.Ordinal)
                .ToList();
            var parentMatchesSearch = MatchesEvidenceSearch(
                search,
                identityRows[0].PatternId,
                identityRows[0].Title,
                identityRows[0].Description,
                identityRows[0].Operation,
                identityRows[0].PatternRole);
            var files = new List<TransformEvidencePatternFileSummary>();
            foreach (var row in matchingRows) {
                var target = transform.GetTarget(row.TargetId);
                var relevantEdges = SelectPatternEvidenceEdges(
                    correlationEdges,
                    row.TargetId,
                    patternId);
                files.AddRange(BuildPatternEvidenceFileSummaries(
                    target,
                    targets[row.TargetId],
                    relevantEdges,
                    patternId));
            }
            var filtered = files
                .Where(file => status is null
                    || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)
                    || file.InstanceStatuses.Any(count =>
                        count.Count > 0
                        && string.Equals(
                            count.Name,
                            status,
                            StringComparison.OrdinalIgnoreCase)))
                .Where(file => parentMatchesSearch || MatchesEvidenceSearch(
                    search,
                    file.TargetId,
                    file.FilePath,
                    string.Join(" ", file.InstanceStatuses.Select(count => count.Name))))
                .OrderBy(file => file.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.TargetId, StringComparer.Ordinal)
                .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.FilePath, StringComparer.Ordinal)
                .ToList();
            var pageIndex = ClampEvidenceBatchIndex(filtered.Count, page, pageSize);
            TransformPatternEvidenceSummary summary = null;
            if (pageIndex == 1) {
                var representedTargetIds = filtered
                    .Select(file => file.TargetId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(id => id, StringComparer.Ordinal)
                    .ToList();
                var aggregateSource = matchingRows
                    .Where(row => representedTargetIds.Contains(
                        row.TargetId,
                        StringComparer.OrdinalIgnoreCase))
                    .ToList();
                if (aggregateSource.Count == 0) aggregateSource.Add(identityRows[0]);
                var shapeCandidates = database.LoadCurrentPatternShapeCandidates(
                    transform,
                    representedTargetIds,
                    patternId);
                summary = AggregatePatternEvidence(aggregateSource, patternContract).Single() with {
                    TargetStatuses = CountPatternTargetStatuses(filtered
                        .GroupBy(file => file.TargetId, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.SelectMany(file => file.InstanceStatuses))),
                    InstanceCount = filtered.Sum(file => file.InstanceCount),
                    TargetCount = representedTargetIds.Count,
                    InstanceStatuses = MergeCounts(filtered.SelectMany(file => file.InstanceStatuses)),
                    FileCount = filtered.Count,
                    LocationCount = filtered.Sum(file => file.LocationCount),
                    Provenance = filtered.Count > 0 ? DeterministicEvidenceProvenance : [],
                    ShapeCandidates = shapeCandidates
                };
                if (filtered.Count == 0) {
                    summary = ClearPatternEvidenceSummary(summary);
                }
            }
            return new TransformEvidencePatternFilePage {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = lastEventSequence,
                PatternId = patternId,
                Summary = summary,
                PageIndex = pageIndex,
                PageSize = pageSize,
                PageCount = filtered.Count == 0
                    ? 0
                    : (filtered.Count + pageSize - 1) / pageSize,
                TotalCount = filtered.Count,
                Items = SelectEvidenceBatch(filtered, pageIndex, pageSize)
            };
        }

        /// <summary>
        /// Materializes a pattern batch while delaying exact locations until after batching.
        /// </summary>
        private static TransformEvidenceEntryBatch CreatePatternEvidenceEntryBatch(
            TransformDatabase database,
            Transform transform,
            long lastEventSequence,
            string key,
            int batch,
            int batchSize,
            string targetId,
            string status,
            string search,
            TransformContract contract,
            IReadOnlyList<TransformPatternEvidenceSummary> patternRows,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets,
            IReadOnlyList<TransformEvidenceEdge> correlationEdges)
        {
            var definition = ResolvePatternEvidenceDefinition(
                transform,
                contract,
                patternRows,
                key);
            var patternContract = definition.Contract;
            var identityRows = definition.Rows;
            var filtered = identityRows
                .Where(row => MatchesPatternEvidenceFilters(row, targetId, status))
                .Where(row => MatchesEvidenceSearch(search,
                    row.TargetId,
                    row.PatternId,
                    row.Title,
                    row.Description,
                    row.Operation,
                    row.PatternRole,
                    string.Join(" ", (row.InstanceStatuses ?? []).Select(count => count.Name))))
                .OrderBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.TargetId, StringComparer.Ordinal)
                .ToList();
            var batchIndex = ClampEvidenceBatchIndex(filtered.Count, batch, batchSize);
            var batchRows = SelectEvidenceBatch(filtered, batchIndex, batchSize);
            var occurrenceShapes = database.LoadCurrentPatternOccurrenceCodeShapes(
                transform,
                [.. batchRows.Select(row => row.TargetId)],
                key);
            var shapeCandidates = database.LoadCurrentPatternShapeCandidates(
                transform,
                [.. filtered.Select(row => row.TargetId)],
                key);
            var items = new List<TransformEvidenceTargetResult>(batchRows.Count);
            foreach (var row in batchRows) {
                var target = transform.GetTarget(row.TargetId);
                var facts = targets[row.TargetId];
                var relevantEdges = SelectPatternEvidenceEdges(
                    correlationEdges,
                    row.TargetId,
                    key);
                var builtInEdges = relevantEdges
                    .Where(TransformEvidenceKinds.IsBuiltInPatternEdge)
                    .ToList();
                var locations = BuildPatternEvidenceLocations(
                    target,
                    facts,
                    builtInEdges,
                    key,
                    occurrenceShapes.GetValueOrDefault(row.TargetId));
                items.Add(new TransformEvidenceTargetResult {
                    TargetId = row.TargetId,
                    Pattern = ToPatternTargetResult(row),
                    Locations = locations,
                    CurrentFileDiffs = AttachPatternOccurrenceFacts(
                        database,
                        transform,
                        target,
                        facts.CurrentFileDiffs,
                        relevantEdges,
                        locations)
                });
            }
            var aggregateSource = filtered.Count > 0 ? filtered : [.. identityRows.Take(1)];
            var summary = AggregatePatternEvidence(aggregateSource, patternContract).Single() with {
                ShapeCandidates = shapeCandidates
            };
            if (filtered.Count == 0) {
                summary = ClearPatternEvidenceSummary(summary);
            }
            return CreateEvidenceEntryBatch(
                transform,
                lastEventSequence,
                TransformEvidenceKinds.Pattern,
                key,
                batchIndex,
                batchSize,
                filtered.Count,
                items) with {
                    Summary = summary
                };
        }

        /// <summary>
        /// Resolves one pattern descriptor and its target-local evidence rows.
        /// </summary>
        private static TransformPatternEvidenceDefinition ResolvePatternEvidenceDefinition(
                Transform transform,
                TransformContract contract,
                IReadOnlyList<TransformPatternEvidenceSummary> patternRows,
                string patternId)
        {
                var rows = (patternRows ?? [])
                    .Where(row => string.Equals(
                        row.PatternId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (rows.Count == 0) {
                    throw new FileNotFoundException(
                        $"Pattern evidence `{patternId}` was not found in transform `{transform.Name}`.");
                }
                return new(
                    contract is null ? null : contract with {
                        ExpectedPatterns = [.. (contract.ExpectedPatterns ?? []).Where(pattern =>
                            string.Equals(pattern.Id, patternId, StringComparison.OrdinalIgnoreCase))],
                        ForbiddenPatterns = [.. (contract.ForbiddenPatterns ?? []).Where(pattern =>
                            string.Equals(pattern.Id, patternId, StringComparison.OrdinalIgnoreCase))],
                        Validations = []
                    },
                    rows);
        }

        /// <summary>
        /// Selects pattern evidence edges for one target and pattern identity.
        /// </summary>
        private static IReadOnlyList<TransformEvidenceEdge> SelectPatternEvidenceEdges(
                IReadOnlyList<TransformEvidenceEdge> edges,
                string targetId,
                string patternId) =>
                [.. (edges ?? []).Where(edge =>
                    string.Equals(
                        edge.TargetId,
                        targetId,
                        StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        edge.EvidenceKind,
                        TransformEvidenceKinds.Pattern,
                        StringComparison.Ordinal)
                    && string.Equals(
                        edge.EvidenceId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase))];

        /// <summary>
        /// Clears aggregate values when active filters select no pattern evidence.
        /// </summary>
        private static TransformPatternEvidenceSummary ClearPatternEvidenceSummary(
                TransformPatternEvidenceSummary summary) =>
                summary with {
                    TargetIds = [],
                    TargetStatuses = [],
                    InstanceCount = 0,
                    TargetCount = 0,
                    InstanceStatuses = [],
                    FileCount = 0,
                    LocationCount = 0,
                    Provenance = [],
                    ShapeCandidates = []
                };

        /// <summary>
        /// Reports whether one target-pattern row carries concrete observed evidence.
        /// </summary>
        private static bool HasPatternEvidence(TransformPatternEvidenceSummary row) =>
            row is not null
                && (row.TargetCount > 0
                    || row.InstanceCount > 0
                    || row.FileCount > 0
                    || row.LocationCount > 0);

        /// <summary>
        /// Materializes a validation batch and batch-loads output metadata only for the selected targets.
        /// </summary>
        private static TransformEvidenceEntryBatch CreateValidationEvidenceEntryBatch(
            TransformDatabase database,
            Transform transform,
            long lastEventSequence,
            string key,
            int batch,
            int batchSize,
            string targetId,
            string status,
            string search,
            TransformContract contract,
            IReadOnlyList<TransformValidationEvidenceSummary> validationRows,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets)
        {
            var identityRows = (validationRows ?? [])
                .Where(row => string.Equals(row.ValidationId, key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (identityRows.Count == 0) {
                throw new FileNotFoundException(
                    $"Validation evidence `{key}` was not found in transform `{transform.Name}`.");
            }
            var validationContract = contract is null ? null : contract with {
                ExpectedPatterns = [],
                ForbiddenPatterns = [],
                Validations = [.. (contract.Validations ?? []).Where(validation =>
                    string.Equals(validation.Id, key, StringComparison.OrdinalIgnoreCase))]
            };
            var filtered = identityRows
                .Where(row => MatchesEvidenceFilters(
                    row.TargetId,
                    row.Status,
                    targetId,
                    NormalizeValidationEvidenceStatus(status)))
                .Where(row => MatchesEvidenceSearch(search,
                    row.TargetId,
                    row.ValidationId,
                    row.Command,
                    row.Description,
                    row.Status))
                .OrderBy(row => EvidenceAttentionRank(row.Status))
                .ThenBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.TargetId, StringComparer.Ordinal)
                .ToList();
            var batchIndex = ClampEvidenceBatchIndex(filtered.Count, batch, batchSize);
            var batchRows = SelectEvidenceBatch(filtered, batchIndex, batchSize);
            var validationCommand = validationContract?.Validations?.FirstOrDefault()?.Command;
            var detailTargets = database.LoadEvidenceValidationSnapshots(
                    transform,
                    batchRows.Select(row => row.TargetId),
                    key,
                    validationCommand,
                    includeOutput: false)
                .Select(CreateEvidenceTargetFacts)
                .ToDictionary(target => target.TargetId, StringComparer.OrdinalIgnoreCase);
            var detailRows = BuildValidationMatrix(validationContract, detailTargets)
                .Where(row => string.Equals(row.ValidationId, key, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(row => row.TargetId, StringComparer.OrdinalIgnoreCase);
            var items = batchRows.Select(row => {
                var detail = detailRows.GetValueOrDefault(row.TargetId)
                    ?? throw new InvalidDataException(
                        $"Validation evidence `{key}` could not be materialized for target `{row.TargetId}`.");
                var result = detail.CurrentResult;
                var (outputPath, outputUnavailable) = ResolveEvidenceValidationOutput(transform, result);
                return new TransformEvidenceTargetResult {
                    TargetId = row.TargetId,
                    Validation = detail with {
                        Description = null,
                        Command = result?.Command.TrimToNull() ?? detail.Command,
                        ExitCode = result?.ExitCode,
                        OutputPath = outputPath,
                        OutputUnavailable = outputUnavailable,
                        HasOutput = result?.HasOutput == true
                    }
                };
            }).ToList();
            var summary = AggregateValidationEvidence(filtered.Count > 0 ? filtered : [.. identityRows.Take(1)], validationContract)
                .Single();
            if (filtered.Count == 0) {
                summary = summary with {
                    TargetIds = [],
                    TargetStatuses = [],
                    PassedCount = 0,
                    FailedCount = 0,
                    MissingCount = 0,
                    LatestCompletedAt = null,
                    SourceEventSequence = null
                };
            }
            return CreateEvidenceEntryBatch(
                transform,
                lastEventSequence,
                "validation",
                key,
                batchIndex,
                batchSize,
                filtered.Count,
                items) with {
                    Summary = summary
                };
        }

        /// <summary>
        /// Materializes an issue continuation batch from one grouped issue projection.
        /// </summary>
        private static TransformEvidenceEntryBatch CreateIssueEvidenceEntryBatch(
            TransformDatabase database,
            Transform transform,
            long lastEventSequence,
            string key,
            int batch,
            int batchSize,
            string targetId,
            string status,
            string search,
            IReadOnlyList<TransformIssueEvidenceSummary> issueRows,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets,
            IReadOnlyList<TransformEvidenceEdge> correlationEdges)
        {
            var identityRows = (issueRows ?? [])
                .Where(row => MatchesIssueKey(row, key))
                .ToList();
            if (identityRows.Count == 0) {
                throw new FileNotFoundException(
                    $"Issue evidence `{key}` was not found in transform `{transform.Name}`.");
            }
            var filteredIssueRows = identityRows
                .Where(row => MatchesEvidenceFilters(row.TargetId, row.Status, targetId, status))
                .Where(row => MatchesEvidenceSearch(
                    search,
                    row.TargetId,
                    key,
                    row.Status,
                    row.Code,
                    row.Message,
                    row.FilePath,
                    row.Category,
                    row.Severity))
                .ToList();
            var targetGroups = filteredIssueRows
                .GroupBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .Select(group => new {
                    TargetId = group.Key,
                    Rows = group.ToList(),
                    Status = SelectAttentionStatus(group.Select(row => row.Status))
                })
                .OrderBy(group => EvidenceAttentionRank(group.Status))
                .ThenBy(group => group.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.TargetId, StringComparer.Ordinal)
                .ToList();
            var batchIndex = ClampEvidenceBatchIndex(targetGroups.Count, batch, batchSize);
            var batchGroups = SelectEvidenceBatch(targetGroups, batchIndex, batchSize);
            var selectedTargetIds = batchGroups.Select(group => group.TargetId).ToList();
            var exactIssueEvidence = database.LoadIssueEvidenceEntries(
                transform,
                selectedTargetIds,
                key);
            var exactTargets = selectedTargetIds.ToDictionary(
                selectedTargetId => selectedTargetId,
                selectedTargetId => new TransformEvidenceTargetFacts {
                    TargetId = selectedTargetId,
                    CurrentFileDiffs = targets[selectedTargetId].CurrentFileDiffs,
                    IssueEvidenceCapture = exactIssueEvidence.GetValueOrDefault(selectedTargetId)
                },
                StringComparer.OrdinalIgnoreCase);
            var exactRows = BuildIssueEvidenceRows(
                    exactTargets,
                    database.LoadIssueEvidenceSources(transform, selectedTargetIds, key),
                    database.LoadIssueCaptureCodeShapes(transform, selectedTargetIds),
                    database.LoadCurrentIssueChangeAttributions(transform, selectedTargetIds))
                .Where(row => MatchesIssueKey(row, key))
                .Where(row => MatchesEvidenceFilters(row.TargetId, row.Status, targetId, status))
                .Where(row => MatchesEvidenceSearch(
                    search,
                    row.TargetId,
                    key,
                    row.Status,
                    row.Code,
                    row.Message,
                    row.FilePath,
                    row.Category,
                    row.Severity))
                .GroupBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            var items = batchGroups.Select(group => {
                var target = transform.GetTarget(group.TargetId);
                var issues = exactRows.GetValueOrDefault(group.TargetId) ?? group.Rows;
                var filePaths = issues.SelectMany(row => new[] {
                    row.FilePath,
                    row.EvidenceFilePath
                }).ToList();
                var files = (targets[group.TargetId].CurrentFileDiffs ?? [])
                    .Where(file => filePaths.Any(path => EvidenceFileMatches(target, file.FilePath, path)))
                    .ToList();
                var evidenceIds = issues
                    .SelectMany(issue => new[] {
                        issue.IssueId,
                        issue.Fingerprint
                    })
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var relevantEdges = (correlationEdges ?? [])
                    .Where(edge =>
                        string.Equals(edge.TargetId, group.TargetId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal)
                        && evidenceIds.Contains(edge.EvidenceId))
                    .ToList();
                return new TransformEvidenceTargetResult {
                    TargetId = group.TargetId,
                    Issues = issues,
                    CurrentFileDiffs = AttachIssueEditFacts(
                        database,
                        transform,
                        target,
                        files,
                        relevantEdges)
                };
            }).ToList();
            var filteredRows = targetGroups.SelectMany(group => group.Rows).ToList();
            var summary = AggregateIssueEvidence(filteredRows.Count > 0 ? filteredRows : [.. identityRows.Take(1)]).Single();
            if (filteredRows.Count == 0) {
                summary = summary with {
                    TargetIds = [],
                    TargetCount = 0,
                    LocationCount = 0,
                    FileCount = 0,
                    IssueLocationCount = 0,
                    ResolvedCount = 0,
                    UnresolvedCount = 0,
                    UnverifiedCount = 0,
                    AmbiguousCount = 0,
                    Statuses = []
                };
            }
            return CreateEvidenceEntryBatch(
                transform,
                lastEventSequence,
                TransformEvidenceKinds.Issue,
                key,
                batchIndex,
                batchSize,
                targetGroups.Count,
                items) with {
                    Summary = summary
                };
        }

        /// <summary>
        /// Attaches only facts selected by the active evidence entry to patch-free file rows.
        /// </summary>
        private static IReadOnlyList<TransformCurrentFileDiff> AttachCorrelatedChangeFacts(
            TransformTarget target,
            IReadOnlyList<TransformCurrentFileDiff> files,
            IReadOnlyList<TransformEvidenceEdge> edges,
            bool onlyCorrelatedFiles = false)
        {
            var projected = new List<TransformCurrentFileDiff>();
            var edgesByFile = new TransformPathRelationshipIndex<TransformEvidenceEdge>(
                edges ?? [],
                edge => edge.TargetId,
                edge => edge.File);
            foreach (var file in files ?? []) {
                var displayPath = target is null
                    ? file.FilePath
                    : GetRelativePath(target.WorkspaceDirectory, file.FilePath);
                var matchingEdges = edgesByFile
                    .GetMatches(
                        file.TargetId,
                        displayPath,
                        file.FilePath,
                        int.MaxValue)
                    .ToList();
                if (onlyCorrelatedFiles && matchingEdges.Count == 0) continue;
                var facts = matchingEdges
                    .Where(edge => edge.Fact is not null)
                    .Select(edge => edge.Fact)
                    .DistinctBy(fact => fact.FactId)
                    .OrderBy(fact => fact.EditKey, StringComparer.Ordinal)
                    .ThenBy(fact => fact.Ordinal)
                    .ToList();
                projected.Add(file with { CorrelatedChangeFacts = facts });
            }
            return projected;
        }

        /// <summary>
        /// Projects every normalized fact inside the selected pattern occurrences without widening persisted correlations.
        /// </summary>
        private static IReadOnlyList<TransformCurrentFileDiff> AttachPatternOccurrenceFacts(
            TransformDatabase database,
            Transform transform,
            TransformTarget target,
            IReadOnlyList<TransformCurrentFileDiff> files,
            IReadOnlyList<TransformEvidenceEdge> edges,
            IReadOnlyList<TransformEvidenceLocationFile> locationFiles)
        {
            var projected = AttachCorrelatedChangeFacts(
                target,
                files,
                edges,
                onlyCorrelatedFiles: true);
            var locationIndex = new TransformPathRelationshipIndex<TransformEvidenceLocationFile>(
                locationFiles ?? [],
                location => location.TargetId,
                location => location.FilePath);
            return [.. projected.Select(file => {
                var displayPath = GetRelativePath(target.WorkspaceDirectory, file.FilePath);
                var locations = locationIndex.GetMatches(
                        target.Id,
                        displayPath,
                        file.FilePath,
                        limit: int.MaxValue)
                    .SelectMany(locationFile => locationFile.Locations ?? [])
                    .ToList();
                if (locations.Count == 0) return file;
                var occurrenceFacts = database.LoadChangeFactsForFile(
                        transform,
                        target.Id,
                        file.FilePath,
                        displayPath)
                    .Where(fact => locations.Any(location =>
                        PatternFactIntersectsLocation(fact, location)));
                var selectedFacts = file.CorrelatedChangeFacts ?? [];
                var correlated = selectedFacts
                    .Concat(occurrenceFacts)
                    .DistinctBy(fact => fact.FactId)
                    .OrderBy(fact => fact.EditKey, StringComparer.Ordinal)
                    .ThenBy(fact => fact.Ordinal)
                    .ToList();
                return file with {
                    CorrelatedChangeFacts = correlated
                };
            })];
        }

        /// <summary>
        /// Projects every normalized fact from edits selected by the active issue without widening persisted correlations.
        /// </summary>
        private static IReadOnlyList<TransformCurrentFileDiff> AttachIssueEditFacts(
            TransformDatabase database,
            Transform transform,
            TransformTarget target,
            IReadOnlyList<TransformCurrentFileDiff> files,
            IReadOnlyList<TransformEvidenceEdge> edges)
        {
            var projected = AttachCorrelatedChangeFacts(target, files, edges);
            return [.. projected.Select(file => {
                var selectedEditKeys = (file.CorrelatedChangeFacts ?? [])
                    .Select(fact => fact.EditKey)
                    .Where(editKey => !string.IsNullOrWhiteSpace(editKey))
                    .ToHashSet(StringComparer.Ordinal);
                if (selectedEditKeys.Count == 0) return file;
                var displayPath = GetRelativePath(target.WorkspaceDirectory, file.FilePath);
                var editFacts = database.LoadChangeFactsForFile(
                        transform,
                        target.Id,
                        file.FilePath,
                        displayPath)
                    .Where(fact => selectedEditKeys.Contains(fact.EditKey));
                var correlated = (file.CorrelatedChangeFacts ?? [])
                    .Concat(editFacts)
                    .DistinctBy(fact => fact.FactId)
                    .OrderBy(fact => fact.EditKey, StringComparer.Ordinal)
                    .ThenBy(fact => fact.Ordinal)
                    .ToList();
                return file with {
                    CorrelatedChangeFacts = correlated
                };
            })];
        }

        /// <summary>
        /// Returns whether one normalized fact intersects an exact occurrence on the same edit and source side.
        /// </summary>
        private static bool PatternFactIntersectsLocation(
            ChangeFactRecord fact,
            TransformEvidenceLocation location)
        {
            if (fact is null
                || location is null
                || !string.Equals(fact.EditKey, location.EditKey, StringComparison.Ordinal)
                || location.StartLineNumber is not int locationStartLine
                || location.StartColumnNumber is not int locationStartColumn
                || location.EndLineNumber is not int locationEndLine
                || location.EndColumnNumber is not int locationEndColumn) {
                return false;
            }
            var range = string.Equals(
                location.Side,
                ChangePatternOccurrenceSides.Old,
                StringComparison.Ordinal)
                    ? fact.BeforeRange
                    : string.Equals(
                        location.Side,
                        ChangePatternOccurrenceSides.New,
                        StringComparison.Ordinal)
                            ? fact.AfterRange
                            : null;
            return range is not null
                && SourceCoordinateStartsBefore(
                    range.StartLine,
                    range.StartColumn,
                    locationEndLine,
                    locationEndColumn)
                && SourceCoordinateStartsBefore(
                    locationStartLine,
                    locationStartColumn,
                    range.EndLine,
                    range.EndColumn);
        }

        /// <summary>
        /// Compares one-based source coordinates.
        /// </summary>
        private static bool SourceCoordinateStartsBefore(
            int leftLine,
            int leftColumn,
            int rightLine,
            int rightColumn) =>
            leftLine < rightLine
            || leftLine == rightLine && leftColumn < rightColumn;

        /// <summary>
        /// Creates shared batch metadata.
        /// </summary>
        private static TransformEvidenceEntryBatch CreateEvidenceEntryBatch(
            Transform transform,
            long lastEventSequence,
            string kind,
            string key,
            int batch,
            int batchSize,
            int totalCount,
            IReadOnlyList<TransformEvidenceTargetResult> items) =>
            new() {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = lastEventSequence,
                Kind = kind,
                Key = key,
                BatchIndex = batch,
                BatchSize = batchSize,
                BatchCount = totalCount == 0 ? 0 : (totalCount + batchSize - 1) / batchSize,
                TotalCount = totalCount,
                Rows = items
            };

        /// <summary>
        /// Selects one batch from an already ordered filtered result.
        /// </summary>
        private static IReadOnlyList<T> SelectEvidenceBatch<T>(
            IReadOnlyList<T> items,
            int batch,
            int batchSize) =>
            [.. items.Skip((batch - 1) * batchSize).Take(batchSize)];

        /// <summary>
        /// Clamps one requested batch to the available filtered result.
        /// </summary>
        private static int ClampEvidenceBatchIndex(int totalCount, int batch, int batchSize) =>
            Math.Min(
                Math.Max(1, batch),
                Math.Max(1, (totalCount + batchSize - 1) / batchSize));

        /// <summary>
        /// Applies exact target and status filters.
        /// </summary>
        private static bool MatchesEvidenceFilters(
            string candidateTargetId,
            string candidateStatus,
            string targetId,
            string status) =>
            (targetId is null || string.Equals(candidateTargetId, targetId, StringComparison.OrdinalIgnoreCase))
                && (status is null
                    || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidateStatus, status, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Applies target and nested-instance status filters to one pattern rollup.
        /// </summary>
        private static bool MatchesPatternEvidenceFilters(
            TransformPatternEvidenceSummary row,
            string targetId,
            string status) =>
            (targetId is null
                || string.Equals(
                    row?.TargetId,
                    targetId,
                    StringComparison.OrdinalIgnoreCase))
            && (status is null
                || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)
                || (row?.InstanceStatuses ?? []).Any(count =>
                    count.Count > 0
                    && string.Equals(
                       count.Name,
                       status,
                       StringComparison.OrdinalIgnoreCase)));

        /// <summary>
        /// Maps the Validation UI's pending alias onto the persisted missing status.
        /// </summary>
        private static string NormalizeValidationEvidenceStatus(string status) =>
            string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase)
                ? "missing"
                : status;

        /// <summary>
        /// Applies a generic case-insensitive text filter.
        /// </summary>
        private static bool MatchesEvidenceSearch(string search, params string[] values) =>
            search is null || values.Any(value =>
                value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

        /// <summary>
        /// Removes contract descriptor data from one target-local pattern result.
        /// </summary>
        private static TransformPatternEvidenceSummary ToPatternTargetResult(
            TransformPatternEvidenceSummary row) =>
            row with {
                Title = null,
                Description = null,
                Find = null,
                Ensure = null,
                Forbid = null,
                PatternDefinitionAnalysis = null,
                Operation = null,
                PatternRole = null,
                AppliesToAllTargets = false,
                TargetIds = null,
                TargetStatuses = null
            };

        /// <summary>
        /// Matches absolute and workspace-relative file identities for one target.
        /// </summary>
        private static bool EvidenceFileMatches(
            TransformTarget target,
            string currentFilePath,
            string selectedPath)
        {
            if (string.IsNullOrWhiteSpace(selectedPath) || string.IsNullOrWhiteSpace(currentFilePath)) {
                return false;
            }
            return string.Equals(currentFilePath, selectedPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    GetRelativePath(target?.WorkspaceDirectory, currentFilePath),
                    GetRelativePath(target?.WorkspaceDirectory, selectedPath),
                    StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Resolves persisted validation output without mutating shared evidence read state.
        /// </summary>
        private static (string OutputPath, bool OutputUnavailable) ResolveEvidenceValidationOutput(
            Transform transform,
            TransformValidationResult result)
        {
            var output = result?.Output.TrimToNull();
            var outputPath = result?.OutputPath.TrimToNull();
            if (outputPath is null) {
                return (null, false);
            }
            try {
                return (ResolveValidationOutputPath(transform, outputPath), false);
            }
            catch (Exception ex) when (ex is ArgumentException
                or FileNotFoundException
                or IOException
                or UnauthorizedAccessException) {
                return (null, true);
            }
        }

        /// <summary>
        /// Removes detail-only issue payloads from the compact evidence index.
        /// </summary>
        private static TransformIssueEvidenceSummary ToIssueIndexSummary(TransformIssueEvidenceSummary row) =>
            row with {
                SourceText = null,
                EvidenceQuote = null,
                ReviewExplanation = null,
                Shapes = null
            };

        /// <summary>
        /// Matches the stable issue entry key used by evidence readers.
        /// </summary>
        private static bool MatchesIssueKey(TransformIssueEvidenceSummary row, string key)
            => string.Equals(IssueEvidenceKey(row), key, StringComparison.OrdinalIgnoreCase);
        /// <summary>
        /// Builds issue evidence rows from current target facts.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceSummary> BuildIssueEvidenceRows(
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets,
            IReadOnlyList<TransformIssueCapture> issueCaptures,
            IReadOnlyDictionary<TransformIssueCaptureShapeKey, CodeShapeSet> issueShapes = null,
            IReadOnlyDictionary<TransformIssueChangeAttributionKey, TransformIssueChangeAttribution> issueAttributions = null)
        {
            var rows = new List<TransformIssueEvidenceSummary>();
            var observedIssueKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sourceTextByCaptureRow = (issueCaptures ?? [])
                .SelectMany(capture => (capture.Records ?? []).Select(record => new {
                    Key = IssueCaptureRowKey(capture.CaptureId, record.RowOrdinal),
                    record.SourceText
                }))
                .ToDictionary(item => item.Key, item => item.SourceText, StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets.Values.OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)) {
                var capture = target.IssueEvidenceCapture;
                if (capture is null) {
                    continue;
                }
                foreach (var row in capture.Rows.OrderBy(row => row.Ordinal)) {
                    observedIssueKeys.Add(IssueEvidenceSourceKey(row.TargetId, row.IssueCaptureId, row.IssueRowOrdinal));
                    var shapeKey = new TransformIssueCaptureShapeKey(
                        row.IssueCaptureId,
                        row.IssueRowOrdinal);
                    var shapes = issueShapes?.GetValueOrDefault(shapeKey);
                    var attribution = issueAttributions?.GetValueOrDefault(
                        new TransformIssueChangeAttributionKey(
                            row.TargetId,
                            row.IssueCaptureId,
                            row.IssueRowOrdinal));
                    rows.Add(new TransformIssueEvidenceSummary {
                        TargetId = row.TargetId,
                        Kind = TransformEvidenceKinds.Issue,
                        Status = attribution?.Status ?? row.Status,
                        EvidenceKind = row.EvidenceKind,
                        ReviewMode = row.ReviewMode,
                        Certainty = row.Certainty,
                        Reason = row.Reason,
                        FilePath = row.FilePath,
                        StartLine = row.StartLine,
                        StartColumn = row.StartColumn,
                        EndLine = row.EndLine,
                        EndColumn = row.EndColumn,
                        SourceText = sourceTextByCaptureRow.GetValueOrDefault(IssueCaptureRowKey(row.IssueCaptureId, row.IssueRowOrdinal)),
                        Code = row.Code,
                        Severity = row.Severity,
                        Category = row.Category,
                        Message = row.Message,
                        DiffDigest = row.DiffDigest,
                        EvidenceFilePath = row.EvidenceFilePath,
                        EvidenceStartLine = row.EvidenceStartLine,
                        EvidenceEndLine = row.EvidenceEndLine,
                        EvidenceQuote = row.EvidenceQuote,
                        ReviewExplanation = row.ReviewExplanation,
                        CapturedAt = capture.CapturedAt,
                        SourceEventSequence = capture.SourceEventSequence,
                        Ordinal = row.Ordinal,
                        IssueRowOrdinal = row.IssueRowOrdinal,
                        IssueId = row.IssueId,
                        Fingerprint = row.Fingerprint,
                        Shapes = shapes
                    });
                }
            }
            var ordinal = rows.Count;
            foreach (var capture in (issueCaptures ?? [])
                .Where(capture => string.Equals(capture.Status, TransformIssueCapture.StatusCaptured, StringComparison.OrdinalIgnoreCase))
                .OrderBy(capture => capture.IssueImportId, StringComparer.OrdinalIgnoreCase)) {
                foreach (var issue in (capture.Issues ?? [])
                    .Where(issue => issue.InScope)
                    .OrderBy(issue => issue.TargetId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(issue => issue.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(issue => issue.StartLine ?? int.MaxValue)
                    .ThenBy(issue => issue.RowOrdinal)) {
                    if (observedIssueKeys.Contains(IssueEvidenceSourceKey(issue.TargetId, capture.CaptureId, issue.RowOrdinal))) {
                        continue;
                    }
                    var shapeKey = new TransformIssueCaptureShapeKey(
                        capture.CaptureId,
                        issue.RowOrdinal);
                    var shapes = issueShapes?.GetValueOrDefault(shapeKey);
                    var attribution = issueAttributions?.GetValueOrDefault(
                        new TransformIssueChangeAttributionKey(
                            issue.TargetId,
                            capture.CaptureId,
                            issue.RowOrdinal));
                    rows.Add(new TransformIssueEvidenceSummary {
                        TargetId = issue.TargetId,
                        Kind = TransformEvidenceKinds.Issue,
                        Status = attribution?.Status
                            ?? TransformIssueEvidenceStatuses.Unverified,
                        EvidenceKind = TransformIssueEvidenceKinds.None,
                        ReviewMode = "deterministic",
                        Certainty = TransformIssueEvidenceCertainties.Unverified,
                        Reason = "no-transform-evidence-captured",
                        FilePath = issue.FilePath,
                        StartLine = issue.StartLine,
                        StartColumn = issue.StartColumn,
                        EndLine = issue.EndLine,
                        EndColumn = issue.EndColumn,
                        SourceText = sourceTextByCaptureRow.GetValueOrDefault(IssueCaptureRowKey(capture.CaptureId, issue.RowOrdinal)),
                        Code = issue.Code,
                        Severity = issue.Severity,
                        Category = issue.Category,
                        Message = issue.Message,
                        CapturedAt = capture.CapturedAt,
                        Ordinal = ordinal++,
                        IssueRowOrdinal = issue.RowOrdinal,
                        IssueId = issue.IssueId,
                        Fingerprint = issue.Fingerprint,
                        Shapes = shapes
                    });
                }
            }
            return NormalizeIssueEvidenceRows(rows);
        }

        /// <summary>
        /// Normalizes raw issue evidence observations into logical issue locations.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceSummary> NormalizeIssueEvidenceRows(
            IEnumerable<TransformIssueEvidenceSummary> rows)
        {
            return [.. (rows ?? [])
                .Where(row => row is not null)
                .GroupBy(TransformIssueEvidenceIdentity.CreateLocationKey, StringComparer.OrdinalIgnoreCase)
                .Select(MergeIssueEvidenceLocation)
                .OrderBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.StartLine ?? int.MaxValue)
                .ThenBy(row => row.Code, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Message, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Ordinal)];
        }

        /// <summary>
        /// Counts normalized issue evidence locations for target summary read models.
        /// </summary>
        private static (int Resolved, int Unresolved, int Unverified) CountNormalizedIssueEvidence(TransformIssueEvidenceCapture capture)
        {
            if (capture is null) {
                return (0, 0, 0);
            }
            var statuses = (capture.Rows ?? [])
                .GroupBy(TransformIssueEvidenceIdentity.CreateLocationKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    if (group.Any(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase))) {
                        return TransformIssueEvidenceStatuses.Unresolved;
                    }
                    if (group.Any(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unverified, StringComparison.OrdinalIgnoreCase))) {
                        return TransformIssueEvidenceStatuses.Unverified;
                    }
                    return TransformIssueEvidenceStatuses.Resolved;
                })
                .ToList();
            return (
                statuses.Count(status => string.Equals(status, TransformIssueEvidenceStatuses.Resolved, StringComparison.OrdinalIgnoreCase)),
                statuses.Count(status => string.Equals(status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase)),
                statuses.Count(status => string.Equals(status, TransformIssueEvidenceStatuses.Unverified, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Returns the imported issue row identity used to overlay observed issue evidence on seed rows.
        /// </summary>
        private static string IssueEvidenceSourceKey(string targetId, string issueCaptureId, int issueRowOrdinal) =>
            string.Join('\u001f',
                targetId.TrimToNull() ?? string.Empty,
                issueCaptureId.TrimToNull() ?? string.Empty,
                issueRowOrdinal.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// Returns the imported issue-entry key used to recover its retained source text.
        /// </summary>
        private static string IssueCaptureRowKey(string issueCaptureId, int issueRowOrdinal) =>
            string.Join('\u001f',
                issueCaptureId.TrimToNull() ?? string.Empty,
                issueRowOrdinal.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// Merges duplicate raw observations for one logical issue location.
        /// </summary>
        private static TransformIssueEvidenceSummary MergeIssueEvidenceLocation(
            IGrouping<string, TransformIssueEvidenceSummary> group)
        {
            var ordered = group
                .OrderBy(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(row => row.Ordinal)
                .ThenBy(row => row.IssueRowOrdinal ?? int.MaxValue)
                .ToList();
            var representative = ordered[0];
            return representative with {
                Status = ResolveIssueEvidenceStatus(ordered),
                CapturedAt = ordered
                    .Select(row => row.CapturedAt)
                    .DefaultIfEmpty(representative.CapturedAt)
                    .Max(),
                Ordinal = ordered.Min(row => row.Ordinal),
                IssueRowOrdinal = ordered
                    .Select(row => row.IssueRowOrdinal)
                    .Where(ordinal => ordinal is not null)
                    .DefaultIfEmpty(representative.IssueRowOrdinal)
                    .Min(),
                Shapes = ordered
                    .Select(row => row.Shapes)
                    .FirstOrDefault(shapes => shapes is not null)
            };
        }

        /// <summary>
        /// Resolves the merged issue evidence status for one diagnostic location.
        /// </summary>
        private static string ResolveIssueEvidenceStatus(IReadOnlyList<TransformIssueEvidenceSummary> rows)
            => TransformIssueEvidencePresentation.SelectStatus(
                (rows ?? []).Select(row => row.Status));

        /// <summary>
        /// Builds contract validation matrix rows.
        /// </summary>
        private static IReadOnlyList<TransformValidationEvidenceSummary> BuildValidationMatrix(
            TransformContract contract,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets)
        {
            var configured = contract?.Validations ?? [];
            var indexedTargets = targets.Values
                .Select(target => new {
                    Target = target,
                    CurrentResults = new TransformCurrentValidationResultIndex(
                        target.SourceRevision,
                        target.ValidationResults)
                })
                .ToList();
            if (configured.Count == 0) {
                return [.. indexedTargets
                    .SelectMany(indexed => (indexed.Target.ValidationResults ?? []).Select(result => new {
                        indexed.Target.TargetId,
                        Result = result,
                        indexed.CurrentResults
                    }))
                    .GroupBy(entry => new {
                        entry.TargetId,
                        Id = entry.Result.ValidationId.TrimToNull()
                            ?? entry.Result.ContractCommand.TrimToNull()
                            ?? entry.Result.Command.TrimToNull()
                            ?? "observed-validation"
                    })
                    .Select(group => {
                        var row = CreateObservedValidationRow(
                            group.Key.Id,
                            group.Key.TargetId,
                            [.. group.Select(entry => entry.Result)]);
                        return row with {
                            CurrentResult = group.First().CurrentResults.Find(row.ValidationId, row.Command)
                        };
                    })
                    .OrderBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.ValidationId, StringComparer.OrdinalIgnoreCase)];
            }
            var orderedTargets = indexedTargets
                .OrderBy(indexed => indexed.Target.TargetId, StringComparer.OrdinalIgnoreCase);
            return [.. configured.SelectMany(validation => orderedTargets.Select(indexed => {
                var target = indexed.Target;
                var result = indexed.CurrentResults.Find(validation.Id, validation.Command);
                var passed = result?.Passed == true ? 1 : 0;
                var failed = result is not null && !result.Passed ? 1 : 0;
                var missing = result is null ? 1 : 0;
                return new TransformValidationEvidenceSummary {
                    TargetId = target.TargetId,
                    ValidationId = validation.Id,
                    Command = validation.Command,
                    Description = validation.Description,
                    Status = failed == 1
                        ? "failed"
                        : missing == 1
                            ? "missing"
                            : "passed",
                    ExitCode = result?.ExitCode,
                    PassedCount = passed,
                    FailedCount = failed,
                    MissingCount = missing,
                    LatestCompletedAt = result?.CompletedAt,
                    SourceEventSequence = result?.SourceEventSequence,
                    CurrentResult = result
                };
            }))];
        }

        /// <summary>
        /// Creates a validation row for observed validations without configured contract entries.
        /// </summary>
        private static TransformValidationEvidenceSummary CreateObservedValidationRow(
            string id,
            string targetId,
            IReadOnlyList<TransformValidationResult> results)
        {
            var passed = results.Count(result => result.Passed);
            var failed = results.Count(result => !result.Passed);
            return new TransformValidationEvidenceSummary {
                TargetId = targetId,
                ValidationId = id,
                Command = results.Select(result => result.Command.TrimToNull() ?? result.ContractCommand.TrimToNull()).FirstOrDefault(value => value is not null),
                Status = failed > 0 ? "failed" : "passed",
                ExitCode = results
                    .OrderByDescending(result => result.CompletedAt)
                    .Select(result => result.ExitCode)
                    .FirstOrDefault(),
                PassedCount = passed,
                FailedCount = failed,
                MissingCount = 0,
                LatestCompletedAt = results
                    .Select(result => result.CompletedAt)
                    .Where(value => value is not null)
                    .DefaultIfEmpty()
                    .Max(),
                SourceEventSequence = results
                    .OrderByDescending(result => result.CompletedAt)
                    .ThenByDescending(result => result.SourceEventSequence)
                    .Select(result => result.SourceEventSequence)
                    .FirstOrDefault(value => value is not null)
            };
        }

        /// <summary>
        /// Finds the validation result that corresponds to a contract validation.
        /// </summary>
        private static TransformValidationResult FindCurrentValidationResult(
            TargetExecutionSnapshot snapshot,
            TransformContractValidation validation) =>
            FindCurrentValidationResult(snapshot, validation.Id, validation.Command);

        /// <summary>
        /// Finds the current validation result by contract identity.
        /// </summary>
        private static TransformValidationResult FindCurrentValidationResult(
            TargetExecutionSnapshot snapshot,
            string validationId,
            string command) =>
            new TransformCurrentValidationResultIndex(
                snapshot?.State?.SourceRevision ?? 0,
                snapshot?.ValidationResults).Find(validationId, command);

        /// <summary>
        /// Builds pattern evidence rows.
        /// </summary>
        private static IReadOnlyList<TransformPatternEvidenceSummary> BuildPatternEvidenceRows(
            TransformContract contract,
            IReadOnlyDictionary<string, TransformEvidenceTargetFacts> targets,
            IReadOnlyDictionary<string, ChangePatternDefinitionAnalysis> patternDefinitionAnalyses,
            IReadOnlyList<TransformEvidenceEdge> correlationEdges = null,
            IReadOnlySet<string> classifiedTargetIds = null,
            string selectedPatternId = null)
        {
            var configured = (contract?.ToChangePatterns() ?? [])
                .Concat(BuiltInChangeEvidence.Patterns)
                .Where(pattern => selectedPatternId is null
                    || string.Equals(pattern.Id, selectedPatternId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
            var rows = configured.SelectMany(pattern => targets.Values
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .Select(target => {
                var builtIn = BuiltInChangeEvidence.IsBuiltInPattern(pattern.Id);
                var builtInEdges = builtIn
                    ? (correlationEdges ?? [])
                        .Where(TransformEvidenceKinds.IsBuiltInPatternEdge)
                        .Where(edge => string.Equals(edge.TargetId, target.TargetId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(edge.EvidenceId, pattern.Id, StringComparison.OrdinalIgnoreCase))
                        .ToList()
                    : [];
                var classified = classifiedTargetIds?.Contains(target.TargetId) == true;
                var instances = (target.PatternInstances ?? [])
                    .Where(instance => string.Equals(
                        instance.PatternId,
                        pattern.Id,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var statusCounts = instances
                    .GroupBy(
                        instance => instance.Status.TrimToNull() ?? ChangePatternInstanceStatuses.Unverified,
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group => new TransformCount {
                        Name = group.Key,
                        Count = group.Count()
                    })
                    .OrderByDescending(count => count.Count)
                    .ThenBy(count => count.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (builtInEdges.Count > 0) {
                    statusCounts.Add(new TransformCount {
                        Name = BuiltInChangeEvidence.ResolvedStatus,
                        Count = builtInEdges.Count
                    });
                }
                var hasEvidence = instances.Count > 0 || builtInEdges.Count > 0;
                var deterministicFiles = instances.Select(instance => instance.FilePath)
                    .Concat(builtInEdges.Select(edge => edge.File));
                var fileCount = deterministicFiles
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var locationCount = CountPatternEvidenceLocations(
                    instances,
                    builtInEdges);
                return new TransformPatternEvidenceSummary {
                    TargetId = target.TargetId,
                    PatternId = pattern.Id,
                    Title = pattern.Title,
                    Description = pattern.Description,
                    Find = TransformContractAuthoringForm.FromPatternForm(pattern.Find),
                    Ensure = TransformContractAuthoringForm.FromPatternForm(pattern.Ensure),
                    Forbid = TransformContractAuthoringForm.FromPatternForm(pattern.Forbid),
                    PatternDefinitionAnalysis = patternDefinitionAnalyses.GetValueOrDefault(pattern.Id),
                    Operation = pattern.Operation,
                    PatternRole = ChangePatternRules.GetPatternRole(pattern),
                    InstanceCount = instances.Count + builtInEdges.Count,
                    TargetCount = hasEvidence ? 1 : 0,
                    InstanceStatuses = statusCounts,
                    FileCount = fileCount,
                    LocationCount = locationCount,
                    Provenance = hasEvidence || classified
                        ? DeterministicEvidenceProvenance
                        : []
                };
            })).ToList();
            return rows;
        }

        /// <summary>
        /// Groups exact and built-in pattern evidence by target file.
        /// </summary>
        private static IReadOnlyList<TransformPatternEvidenceFileGroup> GroupPatternEvidenceFiles(
            TransformTarget target,
            TransformEvidenceTargetFacts facts,
            IReadOnlyList<TransformEvidenceEdge> builtInEdges,
            string patternId)
        {
            if (target is null || facts is null) return [];
            var currentDiffFiles = (facts.CurrentFileDiffs ?? [])
                .GroupBy(
                    file => GetRelativePath(target.WorkspaceDirectory, file.FilePath),
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.OrdinalIgnoreCase);
            var sources = (facts.PatternInstances ?? [])
                .Where(instance => instance is not null)
                .Where(instance => patternId is null || string.Equals(
                    instance.PatternId,
                    patternId,
                    StringComparison.OrdinalIgnoreCase))
                .Select(instance => new TransformPatternEvidenceFileSource(
                    instance.PatternId,
                    GetRelativePath(target.WorkspaceDirectory, instance.FilePath),
                    instance,
                    null))
                .Concat((builtInEdges ?? [])
                    .Where(TransformEvidenceKinds.IsBuiltInPatternEdge)
                    .Where(edge => patternId is null || string.Equals(
                        edge.EvidenceId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(CreateBuiltInPatternEvidenceLocationKey)
                    .Select(edge => new TransformPatternEvidenceFileSource(
                        edge.EvidenceId,
                        GetRelativePath(target.WorkspaceDirectory, edge.File),
                        null,
                        edge)))
                .ToList();
            return [.. sources
                .GroupBy(
                    source => string.Join('\u001f', source.PatternId, source.FilePath),
                    StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.First().PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.First().FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var first = group.First();
                    currentDiffFiles.TryGetValue(first.FilePath, out var currentDiff);
                    return new TransformPatternEvidenceFileGroup(
                        target.Id,
                        first.PatternId,
                        first.FilePath,
                        currentDiff,
                        [.. group
                            .Select(source => source.Instance)
                            .Where(instance => instance is not null)
                            .OrderBy(instance => instance.InstanceId, StringComparer.Ordinal)],
                        [.. group
                            .Select(source => source.BuiltInEdge)
                            .Where(edge => edge is not null)
                            .OrderBy(edge => edge.PostFixLine ?? int.MaxValue)
                            .ThenBy(edge => edge.EditKey, StringComparer.Ordinal)]);
                })];
        }

        /// <summary>
        /// Builds lightweight pattern file summaries without hydrating exact locations.
        /// </summary>
        private static IReadOnlyList<TransformEvidencePatternFileSummary> BuildPatternEvidenceFileSummaries(
            TransformTarget target,
            TransformEvidenceTargetFacts facts,
            IReadOnlyList<TransformEvidenceEdge> builtInEdges,
            string patternId) =>
            [.. GroupPatternEvidenceFiles(target, facts, builtInEdges, patternId)
                .Select(group => {
                    var statuses = group.Instances
                        .Select(instance =>
                            instance.Status.TrimToNull() ?? ChangePatternInstanceStatuses.Unverified)
                        .Concat(group.BuiltInEdges.Select(_ => BuiltInChangeEvidence.ResolvedStatus));
                    return new TransformEvidencePatternFileSummary {
                        TargetId = group.TargetId,
                        PatternId = group.PatternId,
                        FilePath = group.FilePath,
                        HasDiff = group.CurrentDiff is not null,
                        ChangeType = group.CurrentDiff?.ChangeType,
                        InstanceCount = group.Instances.Count + group.BuiltInEdges.Count,
                        LocationCount = CountPatternEvidenceLocations(
                            group.Instances,
                            group.BuiltInEdges),
                        InstanceStatuses = CountStatuses(statuses)
                    };
                })];

        /// <summary>
        /// Builds the backend-owned exact location projection for selected pattern evidence.
        /// </summary>
        private static IReadOnlyList<TransformEvidenceLocationFile> BuildPatternEvidenceLocations(
            TransformTarget target,
            TransformEvidenceTargetFacts facts,
            IReadOnlyList<TransformEvidenceEdge> builtInEdges,
            string patternId,
            IReadOnlyDictionary<string, CodeShapeSet> occurrenceShapes) =>
            [.. GroupPatternEvidenceFiles(target, facts, builtInEdges, patternId)
                .Select(group => new TransformEvidenceLocationFile {
                    TargetId = group.TargetId,
                    PatternId = group.PatternId,
                    FilePath = group.FilePath,
                    HasDiff = group.CurrentDiff is not null,
                    ChangeType = group.CurrentDiff?.ChangeType,
                    Locations = [.. group.Instances
                        .SelectMany(instance => CreatePatternInstanceLocations(
                            instance,
                            occurrenceShapes))
                        .Concat(group.BuiltInEdges.Select(CreateBuiltInPatternEvidenceLocation))]
                })];

        /// <summary>
        /// Counts distinct physical locations plus one placeholder for each occurrence-free instance.
        /// </summary>
        private static int CountPatternEvidenceLocations(
            IReadOnlyList<ChangePatternInstance> instances,
            IReadOnlyList<TransformEvidenceEdge> builtInEdges)
        {
            var patternInstances = instances ?? [];
            var physicalLocations = patternInstances
                .SelectMany(instance => instance.Occurrences ?? [])
                .Select(occurrence => (
                    occurrence.FilePath,
                    occurrence.Side,
                    occurrence.StartLine,
                    occurrence.StartColumn,
                    occurrence.EndLine,
                    occurrence.EndColumn,
                    occurrence.SelectedFactId))
                .Distinct()
                .Count();
            var placeholders = patternInstances.Count(instance =>
                instance.Occurrences is not { Count: > 0 });
            var builtInLocations = (builtInEdges ?? [])
                .DistinctBy(CreateBuiltInPatternEvidenceLocationKey)
                .Count();
            return physicalLocations + placeholders + builtInLocations;
        }

        /// <summary>
        /// Creates exact location projections for one pattern instance.
        /// </summary>
        private static IEnumerable<TransformEvidenceLocation> CreatePatternInstanceLocations(
            ChangePatternInstance instance,
            IReadOnlyDictionary<string, CodeShapeSet> occurrenceShapes)
        {
            if (instance.Occurrences is not { Count: > 0 }) {
                yield return new TransformEvidenceLocation {
                    Key = instance.InstanceId,
                    InstanceId = instance.InstanceId,
                    Status = instance.Status,
                    Reason = instance.Reason,
                    EditKey = instance.EditKey
                };
                yield break;
            }
            foreach (var occurrence in instance.Occurrences) {
                yield return new TransformEvidenceLocation {
                    Key = string.Join('\u001f', instance.InstanceId, occurrence.OccurrenceId),
                    InstanceId = instance.InstanceId,
                    Status = instance.Status,
                    Reason = instance.Reason,
                    Side = occurrence.Side,
                    StartLineNumber = occurrence.StartLine,
                    StartColumnNumber = occurrence.StartColumn,
                    EndLineNumber = occurrence.EndLine,
                    EndColumnNumber = occurrence.EndColumn,
                    EditKey = occurrence.EditKey,
                    FactId = occurrence.SelectedFactId,
                    Shapes = occurrenceShapes?.GetValueOrDefault(occurrence.OccurrenceId)
                };
            }
        }

        /// <summary>
        /// Creates one stable identity for a built-in pattern evidence location.
        /// </summary>
        private static string CreateBuiltInPatternEvidenceLocationKey(TransformEvidenceEdge edge) =>
            string.Join('\u001f', edge.TargetId, edge.EvidenceId, edge.File, edge.EditKey, edge.FactId, edge.PostFixLine);

        /// <summary>
        /// Creates one exact location from a built-in pattern evidence edge.
        /// </summary>
        private static TransformEvidenceLocation CreateBuiltInPatternEvidenceLocation(
            TransformEvidenceEdge edge)
        {
            var anchors = CreateBuiltInPatternEvidenceAnchors(edge.Edit);
            var primary = anchors.FirstOrDefault(anchor =>
                    string.Equals(anchor.Side, "new", StringComparison.Ordinal))
                ?? anchors.FirstOrDefault()
                ?? new TransformEvidenceLocationAnchor(
                    edge.DiffSide,
                    string.Equals(edge.DiffSide, "old", StringComparison.Ordinal)
                        ? "removed"
                        : "added",
                    edge.PostFixLine ?? 1,
                    edge.PostFixLine ?? 1);
            return new() {
                Key = string.Join('\u001f', edge.EditKey, edge.FactId, edge.PostFixLine),
                Side = anchors.Count == 1 ? anchors[0].Side : edge.DiffSide,
                StartLineNumber = primary.StartLineNumber,
                EndLineNumber = primary.EndLineNumber,
                EditKey = edge.EditKey,
                FactId = edge.FactId,
                Status = BuiltInChangeEvidence.ResolvedStatus,
                Anchors = anchors
            };
        }

        /// <summary>
        /// Creates exact old/new anchors from one persisted built-in edit.
        /// </summary>
        private static IReadOnlyList<TransformEvidenceLocationAnchor> CreateBuiltInPatternEvidenceAnchors(
            EditOccurrence edit)
        {
            if (edit is null) return [];
            var anchors = new List<TransformEvidenceLocationAnchor>(2);
            if (edit.OldCount > 0) {
                anchors.Add(new(
                    "old",
                    "removed",
                    edit.OldStart,
                    edit.OldStart + edit.OldCount - 1));
            }
            if (edit.NewCount > 0) {
                anchors.Add(new(
                    "new",
                    "added",
                    edit.NewStart,
                    edit.NewStart + edit.NewCount - 1));
            }
            return anchors;
        }

        /// <summary>
        /// One selected pattern descriptor and its target-local evidence rows.
        /// </summary>
        /// <param name="Contract">Contract narrowed to the selected pattern.</param>
        /// <param name="Rows">Target-local evidence rows for the selected pattern.</param>
        private sealed record TransformPatternEvidenceDefinition(
            TransformContract Contract,
            IReadOnlyList<TransformPatternEvidenceSummary> Rows);

        /// <summary>
        /// One pattern evidence source before target-file grouping.
        /// </summary>
        /// <param name="PatternId">Pattern identity.</param>
        /// <param name="FilePath">Dashboard-normalized file path.</param>
        /// <param name="Instance">Optional persisted pattern instance.</param>
        /// <param name="BuiltInEdge">Optional built-in evidence edge.</param>
        private sealed record TransformPatternEvidenceFileSource(
            string PatternId,
            string FilePath,
            ChangePatternInstance Instance,
            TransformEvidenceEdge BuiltInEdge);

        /// <summary>
        /// Pattern evidence sources and current diff metadata for one target file.
        /// </summary>
        /// <param name="TargetId">Stable target identity.</param>
        /// <param name="PatternId">Pattern identity.</param>
        /// <param name="FilePath">Dashboard-normalized file path.</param>
        /// <param name="CurrentDiff">Optional current changed-file metadata.</param>
        /// <param name="Instances">Persisted pattern instances in the file.</param>
        /// <param name="BuiltInEdges">Built-in evidence edges in the file.</param>
        private sealed record TransformPatternEvidenceFileGroup(
            string TargetId,
            string PatternId,
            string FilePath,
            TransformCurrentFileDiff CurrentDiff,
            IReadOnlyList<ChangePatternInstance> Instances,
            IReadOnlyList<TransformEvidenceEdge> BuiltInEdges);
    }
}
