////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_database.cs
//
//  Abstract:
//      SQLite storage primitives and schema coordination for Compose transforms.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Logging;
using Compose.Storage;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// Well-known transform database paths.
    /// </summary>
    internal static class TransformDatabasePaths
    {
        /// <summary>
        /// The transform-local SQLite database filename.
        /// </summary>
        internal const string DatabaseFileName = StorageUtils.TransformDatabaseFileName;

        /// <summary>
        /// Gets the transform-local SQLite database path.
        /// </summary>
        internal static string GetDatabasePath(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return GetDatabasePath(transform.StateDirectory);
        }

        /// <summary>
        /// Gets the transform-local SQLite database path for a state directory.
        /// </summary>
        internal static string GetDatabasePath(string stateDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory, nameof(stateDirectory));
            return Path.Combine(PathUtils.Normalize(stateDirectory), DatabaseFileName);
        }
    }

    /// <summary>
    /// Contract content and its last used revision, or the exact revision for an iteration.
    /// </summary>
    internal sealed record TransformContractMetadata(int? Revision, string Digest, string Json);

    /// <summary>
    /// Raised when a transform database was created with an incompatible schema shape.
    /// </summary>
    internal sealed class TransformDatabaseSchemaIncompatibleException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="TransformDatabaseSchemaIncompatibleException"/> class.
        /// </summary>
        internal TransformDatabaseSchemaIncompatibleException(string databasePath, string detail)
            : base($"Transform database `{databasePath}` uses an incompatible schema. {detail} Delete and recreate the transform state.")
        {
            DatabasePath = databasePath;
            Detail = detail;
        }

        /// <summary>
        /// Database path that failed schema validation.
        /// </summary>
        internal string DatabasePath { get; }

        /// <summary>
        /// Validation detail.
        /// </summary>
        internal string Detail { get; }
    }

    /// <summary>
    /// Immutable DB read model for one target's current execution state and evidence.
    /// </summary>
    internal sealed record TargetExecutionSnapshot
    {
        /// <summary>
        /// The target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Per-target execution revision for this snapshot.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// The current execution snapshot.
        /// </summary>
        public TargetExecutionState State { get; init; } = new();

        /// <summary>
        /// The derived target status row for this execution snapshot.
        /// </summary>
        public TransformTargetStatusEntry TargetStatus { get; init; }

        /// <summary>
        /// Changed-file evidence for this target.
        /// </summary>
        public IReadOnlyList<FileTransform> ChangedFiles { get; init; } = [];

        /// <summary>
        /// Current Compose-captured per-file diffs for this target.
        /// </summary>
        public IReadOnlyList<TransformCurrentFileDiff> CurrentFileDiffs { get; init; } = [];

        /// <summary>
        /// Latest validation evidence for this target.
        /// </summary>
        public IReadOnlyList<TransformValidationResult> ValidationResults { get; init; } = [];

        /// <summary>
        /// Latest validation evidence from an earlier iteration, for initial handoff only.
        /// </summary>
        public IReadOnlyList<TransformValidationResult> PriorIterationValidationResults { get; init; } = [];

        /// <summary>
        /// Current source-revision pattern instances for this target.
        /// </summary>
        public IReadOnlyList<ChangePatternInstance> PatternInstances { get; init; } = [];

        /// <summary>
        /// Latest changed-file evidence capture health for this target.
        /// </summary>
        public TransformFileEvidenceHealth FileEvidenceHealth { get; init; }

        /// <summary>
        /// Latest changed-file evidence capture with current per-file backend evidence facts.
        /// </summary>
        public TransformFileEvidenceSnapshot FileEvidenceCapture { get; init; }

        /// <summary>
        /// Latest issue evidence capture for this target, when this is an issue workset.
        /// </summary>
        public TransformIssueEvidenceCapture IssueEvidenceCapture { get; init; }
    }

    /// <summary>
    /// Immutable current outcome facts for target summaries and evidence indexes.
    /// </summary>
    internal sealed record TargetOutcomeFacts
    {
        /// <summary>
        /// The target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Per-target execution revision for these facts.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// The current execution state without historical payloads.
        /// </summary>
        public TargetExecutionState State { get; init; } = new();

        /// <summary>
        /// The resolved current target status.
        /// </summary>
        public TransformTargetStatusEntry TargetStatus { get; init; }

        /// <summary>
        /// Number of current changed files.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Current validation rows without output payloads.
        /// </summary>
        public IReadOnlyList<TransformValidationResult> ValidationResults { get; init; } = [];

        /// <summary>
        /// Latest changed-file evidence health.
        /// </summary>
        public TransformFileEvidenceHealth FileEvidenceHealth { get; init; }

        /// <summary>
        /// Normalized issue locations currently resolved.
        /// </summary>
        public int ResolvedIssueCount { get; init; }

        /// <summary>
        /// Normalized issue locations currently unresolved.
        /// </summary>
        public int UnresolvedIssueCount { get; init; }

        /// <summary>
        /// Normalized issue locations not yet verified.
        /// </summary>
        public int UnverifiedIssueCount { get; init; }

        /// <summary>
        /// Current source-revision pattern instances.
        /// </summary>
        public IReadOnlyList<ChangePatternInstance> PatternInstances { get; init; } = [];
    }

    /// <summary>
    /// Lightweight normalized fact count for one target file.
    /// </summary>
    /// <param name="TargetId">Owning target identity.</param>
    /// <param name="FilePath">Stored changed-file path.</param>
    /// <param name="Count">Number of normalized facts.</param>
    internal sealed record TransformChangeFactFileCount(
        string TargetId,
        string FilePath,
        int Count);

    /// <summary>
    /// Canonical dashboard row for one file in the current Compose-captured target diff.
    /// </summary>
    internal sealed record TransformCurrentFileDiff
    {
        /// <summary>
        /// The target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Current path for the changed file.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Previous path for rename evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OldPath { get; init; }

        /// <summary>
        /// Kind of file change.
        /// </summary>
        public FileChangeKind ChangeType { get; init; } = FileChangeKind.Modified;

        /// <summary>
        /// Unified patch text for the current captured file row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RawPatch { get; init; }

        /// <summary>
        /// SHA-256 digest of the unified patch.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DiffDigest { get; init; }

        /// <summary>
        /// Serialized hunk summary for the captured patch.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string HunksJson { get; init; }

        /// <summary>
        /// Number of added lines in the captured patch.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines in the captured patch.
        /// </summary>
        public int DeletedLineCount { get; init; }

        /// <summary>
        /// SHA-256 digest of current file contents, when available.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FileSha256 { get; init; }

        /// <summary>
        /// Current file size, when available.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? FileSize { get; init; }

        /// <summary>
        /// Language hint derived from the file extension.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Language { get; init; }

        /// <summary>
        /// File extension, including the leading dot.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Extension { get; init; }

        /// <summary>
        /// Evidence status for this file row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EvidenceStatus { get; init; }

        /// <summary>
        /// Machine-readable evidence reason.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReasonCode { get; init; }

        /// <summary>
        /// Capture id that produced this row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CaptureId { get; init; }

        /// <summary>
        /// Iteration id that produced this row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? IterationId { get; init; }

        /// <summary>
        /// Execution pass that produced this row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pass { get; init; }

        /// <summary>
        /// Execution revision that produced this row.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Event sequence that recorded this row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? EventSequence { get; init; }

        /// <summary>
        /// Capture source.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Source { get; init; }

        /// <summary>
        /// Capture status.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; init; }

        /// <summary>
        /// Base branch used for the captured diff.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string BaseBranch { get; init; }

        /// <summary>
        /// UTC timestamp when the capture was recorded.
        /// </summary>
        public DateTime CapturedAt { get; init; }

        /// <summary>
        /// Compact diff structure for dashboard/read-model display.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformDiffStructure DiffStructure { get; init; }

        /// <summary>
        /// Complete normalized change facts, loaded only for file detail.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ChangeFactRecord> ChangeFacts { get; init; }

        /// <summary>
        /// Facts selected by the active issue or pattern evidence entry.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ChangeFactRecord> CorrelatedChangeFacts { get; init; }
    }

    /// <summary>
    /// One deterministic edit/evidence relation.
    /// </summary>
    /// <param name="EditKey">Content-derived edit identity.</param>
    /// <param name="EditGroupId">Edit group containing the edit.</param>
    /// <param name="File">Changed file containing the resolving edit.</param>
    /// <param name="PostFixLine">New-side line the fix landed on (diff anchor).</param>
    /// <param name="EvidenceKind">Correlated evidence kind (issue or pattern).</param>
    /// <param name="EvidenceId">Issue or pattern identity.</param>
    /// <param name="EvidenceRole">Pattern form (find/ensure/forbid), null for issues.</param>
    /// <param name="DiffSide">Changed diff side (old/new).</param>
    /// <param name="Method">Deterministic correlation method.</param>
    /// <param name="Code">Diagnostic code, when known.</param>
    /// <param name="Status">Latest current issue or pattern instance status.</param>
    /// <param name="TargetId">Target the resolving edit belongs to.</param>
    /// <param name="FactId">Selected normalized change fact identity.</param>
    /// <param name="Fact">Selected normalized change fact.</param>
    /// <param name="EvidenceInstanceId">Owning pattern instance identity.</param>
    /// <param name="Edit">Persisted edit geometry hydrated for runtime projections.</param>
    internal sealed record TransformEvidenceEdge(
        string EditKey,
        string EditGroupId,
        string File,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PostFixLine,
        string EvidenceKind,
        string EvidenceId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string EvidenceRole,
        string DiffSide,
        string Method,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Code,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Status,
        string TargetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string FactId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactRecord Fact = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string EvidenceInstanceId = null,
        [property: JsonIgnore] EditOccurrence Edit = null);

    /// <summary>
    /// Target-local identity for one current issue change attribution.
    /// </summary>
    internal sealed record TransformIssueChangeAttributionKey(
        string TargetId,
        string IssueCaptureId,
        int IssueRowOrdinal);

    /// <summary>
    /// One canonical issue-level change attribution outcome.
    /// </summary>
    internal sealed record TransformIssueChangeAttribution(
        string Status);

    /// <summary>
    /// Relationship derived from deterministic evidence edges that share an edit.
    /// </summary>
    internal sealed record TransformDerivedEvidenceRelation(
        string Relation,
        string LeftKind,
        string LeftId,
        string RightKind,
        string RightId,
        string TargetId,
        string EditKey,
        string EditGroupId);

    /// <summary>
    /// Canonical read-only correlation projection for a transform.
    /// </summary>
    internal sealed record TransformCorrelationReport(
        IReadOnlyList<TransformEvidenceEdge> Edges,
        IReadOnlyList<TransformDerivedEvidenceRelation> DerivedRelations);

    /// <summary>
    /// Resolves target-local path relationships while preserving source order and tolerant suffix matching.
    /// </summary>
    internal sealed class TransformPathRelationshipIndex<T>
    {
        /// <summary>
        /// Relationships retained in global source order.
        /// </summary>
        private readonly IReadOnlyList<T> items;

        /// <summary>
        /// Exact paths grouped by target.
        /// </summary>
        private readonly Dictionary<string, Dictionary<string, List<int>>> exactPaths =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Delimiter-bounded path suffixes grouped by target.
        /// </summary>
        private readonly Dictionary<string, Dictionary<string, List<int>>> displaySuffixes =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Indexes target-local relationship paths.
        /// </summary>
        internal TransformPathRelationshipIndex(
            IEnumerable<T> items,
            Func<T, string> targetSelector,
            Func<T, string> pathSelector)
        {
            ArgumentNullException.ThrowIfNull(targetSelector, nameof(targetSelector));
            ArgumentNullException.ThrowIfNull(pathSelector, nameof(pathSelector));
            this.items = [.. items ?? []];
            for (var ordinal = 0; ordinal < this.items.Count; ordinal++) {
                var item = this.items[ordinal];
                var targetId = targetSelector(item);
                var path = pathSelector(item);
                if (string.IsNullOrWhiteSpace(targetId) || string.IsNullOrWhiteSpace(path)) continue;
                Add(exactPaths, targetId, path, ordinal);
                Add(displaySuffixes, targetId, path, ordinal);
                for (var index = 0; index < path.Length - 1; index++) {
                    if (path[index] is '/' or '\\') {
                        Add(displaySuffixes, targetId, path[(index + 1)..], ordinal);
                    }
                }
            }
        }

        /// <summary>
        /// Returns matching relationships in their original global order.
        /// </summary>
        internal IReadOnlyList<T> GetMatches(
            string targetId,
            string displayPath,
            string fullPath,
            int limit)
        {
            if (string.IsNullOrWhiteSpace(targetId) || limit <= 0) return [];
            var ordinals = new HashSet<int>();
            AddMatches(displaySuffixes, targetId, displayPath, ordinals);
            AddMatches(exactPaths, targetId, fullPath, ordinals);
            return [.. ordinals
                .OrderBy(ordinal => ordinal)
                .Take(limit)
                .Select(ordinal => items[ordinal])];
        }

        /// <summary>
        /// Adds one path ordinal to an index.
        /// </summary>
        private static void Add(
            IDictionary<string, Dictionary<string, List<int>>> index,
            string targetId,
            string path,
            int ordinal)
        {
            if (!index.TryGetValue(targetId, out var paths)) {
                paths = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                index[targetId] = paths;
            }
            if (!paths.TryGetValue(path, out var ordinals)) {
                ordinals = [];
                paths[path] = ordinals;
            }
            ordinals.Add(ordinal);
        }

        /// <summary>
        /// Adds indexed path matches to the result set.
        /// </summary>
        private static void AddMatches(
            IReadOnlyDictionary<string, Dictionary<string, List<int>>> index,
            string targetId,
            string path,
            ISet<int> matches)
        {
            if (string.IsNullOrWhiteSpace(path)
                || !index.TryGetValue(targetId, out var paths)
                || !paths.TryGetValue(path, out var ordinals)) {
                return;
            }
            foreach (var ordinal in ordinals) {
                matches.Add(ordinal);
            }
        }
    }

    /// <summary>
    /// Classification and correlation counts produced for one target revision.
    /// </summary>
    internal sealed record TransformClassificationCorrelationSummary(
        int ExecutionRevision,
        int FileCount,
        int DiffCount,
        int AddedLineCount,
        int DeletedLineCount,
        int EditCount,
        int EditGroupCount,
        int ShapeCount,
        int ShapeBindingCount,
        int DiagnosticCount,
        int EdgeCount,
        int IssueEdgeCount,
        int PatternEdgeCount,
        int MatchedIssueCount,
        int UnmatchedIssueCount,
        int DerivedRelationCount,
        long PossibleIssueEditPairCount,
        long CandidateIssueEditPairCount,
        long PersistedIssueMatchCount,
        long AmbiguousIssueCount);

    /// <summary>
    /// Compact edit-region and code-shape detail for one changed file.
    /// </summary>
    internal sealed record TransformDiffStructure
    {
        /// <summary>
        /// Ordered edit-region coordinates used by diff rendering.
        /// </summary>
        public IReadOnlyList<TransformDiffEditRegion> EditRegions { get; init; } = [];
        /// <summary>
        /// Unique shape sets referenced by shape pairs.
        /// </summary>
        public IReadOnlyList<TransformDiffShapeSet> ShapeSets { get; init; } = [];
        /// <summary>
        /// Unique before/after shape pairs with occurrence counts.
        /// </summary>
        public IReadOnlyList<TransformDiffShapePair> ShapePairs { get; init; } = [];
    }

    /// <summary>
    /// Coordinates for one changed diff region.
    /// </summary>
    internal sealed record TransformDiffEditRegion(
        int Index,
        int OldStart,
        int OldCount,
        int NewStart,
        int NewCount,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string BeforeShapeSetId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string AfterShapeSetId = null);

    /// <summary>
    /// One response-local unique shape set.
    /// </summary>
    internal sealed record TransformDiffShapeSet(
        string Id,
        string Language,
        IReadOnlyList<CodeShape> Shapes);

    /// <summary>
    /// One response-local before/after shape pair.
    /// </summary>
    internal sealed record TransformDiffShapePair(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string BeforeShapeSetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string AfterShapeSetId,
        int OccurrenceCount);

    /// <summary>
    /// Latest reported transform execution agent activity for one target.
    /// </summary>
    internal sealed record TransformTargetActivity
    {
        /// <summary>
        /// Monotonic transform iteration id associated with the reported activity.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Target id that reported activity.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Human-readable activity summary reported by the agent.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// When the activity was reported.
        /// </summary>
        public DateTimeOffset UpdatedAt { get; init; }
    }

    /// <summary>
    /// Append-only measured validation observation.
    /// </summary>
    internal sealed record TransformValidationObservation
    {
        /// <summary>
        /// Stable validation observation id.
        /// </summary>
        public string ObservationId { get; init; }

        /// <summary>
        /// Started event sequence, when a started event was emitted.
        /// </summary>
        public long? StartedEventSequence { get; init; }

        /// <summary>
        /// Started event id, when a started event was emitted.
        /// </summary>
        public string StartedEventId { get; init; }

        /// <summary>
        /// Completion event sequence.
        /// </summary>
        public long? CompletedEventSequence { get; init; }

        /// <summary>
        /// Completion event id.
        /// </summary>
        public string CompletedEventId { get; init; }

        /// <summary>
        /// Monotonic transform iteration id associated with the validation.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Target id associated with the validation.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Target execution pass associated with the validation.
        /// </summary>
        public int? Pass { get; init; }

        /// <summary>
        /// Contract revision observed when validation ran.
        /// </summary>
        public int? ContractRevision { get; init; }

        /// <summary>
        /// Target source revision validated by this observation.
        /// </summary>
        public int? SourceRevision { get; init; }

        /// <summary>
        /// Contract validation id this observation matches, when known.
        /// </summary>
        public string ValidationId { get; init; }

        /// <summary>
        /// Validation display name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Contract command this observation matches, when known.
        /// </summary>
        public string ContractCommand { get; init; }

        /// <summary>
        /// Measured command that ran.
        /// </summary>
        public string ActualCommand { get; init; }

        /// <summary>
        /// Normalized measured command used for matching.
        /// </summary>
        public string NormalizedCommand { get; init; }

        /// <summary>
        /// Working directory for the measured command.
        /// </summary>
        public string WorkingDirectory { get; init; }

        /// <summary>
        /// How the measured command matched the validation contract.
        /// </summary>
        public string MatchMethod { get; init; }

        /// <summary>
        /// Measured validation status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Measured validation exit code.
        /// </summary>
        public int? ExitCode { get; init; }

        /// <summary>
        /// When validation started.
        /// </summary>
        public DateTime StartedAt { get; init; }

        /// <summary>
        /// When validation completed.
        /// </summary>
        public DateTime CompletedAt { get; init; }

        /// <summary>
        /// Measured validation duration in milliseconds.
        /// </summary>
        public long DurationMs { get; init; }

        /// <summary>
        /// Full measured validation output stored inline when small enough; null when spilled to a file.
        /// </summary>
        public string Output { get; init; }

        /// <summary>
        /// Relative path under the transform state directory pointing to the spilled full validation
        /// output when the upstream tool runtime returned a truncation notice. Null when the output
        /// fit inline.
        /// </summary>
        public string OutputPath { get; init; }

        /// <summary>
        /// Tool name that produced the measured validation.
        /// </summary>
        public string ToolName { get; init; }

        /// <summary>
        /// Tool call id that produced the measured validation, when available.
        /// </summary>
        public string ToolCallId { get; init; }

        /// <summary>
        /// Optional structured metadata payload.
        /// </summary>
        public string AttributesJson { get; init; }

        /// <summary>
        /// Validation capture source.
        /// </summary>
        public string CaptureSource { get; init; } = "hook";
    }

    /// <summary>
    /// DB command payload for recording one target execution pass.
    /// </summary>
    internal sealed record TargetPassUpdate
    {
        /// <summary>
        /// Queue claim that authorizes this runtime write.
        /// </summary>
        public TransformQueueClaim Claim { get; init; }

        /// <summary>
        /// When the pass was observed.
        /// </summary>
        public DateTime ObservedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Changed files observed during the pass.
        /// </summary>
        public IReadOnlyList<FileTransform> ChangedFiles { get; init; } = [];

        /// <summary>
        /// Whether the pass produced source changes.
        /// </summary>
        public bool HadChanges { get; init; }

        /// <summary>
        /// Human-readable pass summary.
        /// </summary>
        public string PassSummary { get; init; }

        /// <summary>
        /// Complete current diff projection captured before this pass began.
        /// </summary>
        public IReadOnlyList<TransformCurrentFileDiff> BaselineFileDiffs { get; init; }

        /// <summary>
        /// Rich changed-file evidence captured for this pass.
        /// </summary>
        public TransformFileEvidenceCapture FileEvidenceCapture { get; init; }

        /// <summary>
        /// Complete current transform diff captured from the same final workspace snapshot.
        /// </summary>
        public TransformFileEvidenceCapture CurrentFileEvidenceCapture { get; init; }
    }

    /// <summary>
    /// DB command payload for setting a target decision.
    /// </summary>
    internal sealed record TargetExecutionDecisionUpdate
    {
        /// <summary>
        /// Queue claim that authorizes this runtime write.
        /// </summary>
        public TransformQueueClaim Claim { get; init; }

        /// <summary>
        /// The decision.
        /// </summary>
        public ExecutionDecisionKind? Decision { get; init; }

        /// <summary>
        /// Human-readable decision reason.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Canonical issue tags assigned by the decision.
        /// </summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>
        /// Deterministic decision progress signature captured with the decision.
        /// </summary>
        public string DecisionProgressSignature { get; init; }

        /// <summary>
        /// Consecutive no-progress decision count captured with the decision.
        /// </summary>
        public int? NoProgressPassCount { get; init; }

        /// <summary>
        /// Per-blocker semantic progress state captured with the decision.
        /// </summary>
        public IReadOnlyList<TargetDecisionProgressBlocker> DecisionProgressBlockers { get; init; } = [];
    }

    /// <summary>
    /// Read model for a changed-file evidence capture.
    /// </summary>
    internal sealed record TransformFileEvidenceSnapshot
    {
        /// <summary>
        /// Monotonic transform iteration id that produced the evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? IterationId { get; init; }

        /// <summary>
        /// Target that produced the evidence.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Target execution pass number associated with this capture.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pass { get; init; }

        /// <summary>
        /// Stable identifier for this evidence capture.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Target execution revision associated with this capture.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Timeline event sequence for the compact capture event.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? EventSequence { get; init; }

        /// <summary>
        /// Evidence source, such as workspace diff.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Capture status, for example captured or degraded.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Diff mode requested from the Copilot workspace diff.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RequestedMode { get; init; }

        /// <summary>
        /// Diff mode actually used by the Copilot workspace diff.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ActualMode { get; init; }

        /// <summary>
        /// Base branch used for the diff, when available.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string BaseBranch { get; init; }

        /// <summary>
        /// Number of changed-file evidence rows in this capture.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Number of workspace diff rows present before the agent turn.
        /// </summary>
        public int BaselineChangeCount { get; init; }

        /// <summary>
        /// Number of workspace diff rows present after the agent turn.
        /// </summary>
        public int FinalChangeCount { get; init; }

        /// <summary>
        /// Number of final workspace diff rows excluded because they matched the baseline diff.
        /// </summary>
        public int PreexistingUnchangedCount { get; init; }

        /// <summary>
        /// Serialized workspace metadata captured with the evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string WorkspaceJson { get; init; }

        /// <summary>
        /// Stable error code when capture failed or degraded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ErrorCode { get; init; }

        /// <summary>
        /// Error detail when capture failed or degraded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ErrorMessage { get; init; }

        /// <summary>
        /// UTC time when evidence was captured.
        /// </summary>
        public DateTime CapturedAt { get; init; }

        /// <summary>
        /// Per-file evidence rows captured for this pass.
        /// </summary>
        public List<TransformFileEvidenceSnapshotChange> Changes { get; init; } = [];
    }

    /// <summary>
    /// Read model for one changed-file evidence row.
    /// </summary>
    internal sealed record TransformFileEvidenceSnapshotChange
    {
        /// <summary>
        /// Stable row order within the capture.
        /// </summary>
        public int Ordinal { get; init; }

        /// <summary>
        /// Absolute path of the changed file.
        /// </summary>
        public string Path { get; init; }

        /// <summary>
        /// Previous absolute path for rename evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OldPath { get; init; }

        /// <summary>
        /// Kind of file change reported for this row.
        /// </summary>
        public FileChangeKind ChangeType { get; init; } = FileChangeKind.Modified;

        /// <summary>
        /// Unified diff payload returned by the workspace diff, when available.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Diff { get; init; }

        /// <summary>
        /// SHA-256 digest of the diff payload.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DiffDigest { get; init; }

        /// <summary>
        /// Serialized summary of unified diff hunks.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string HunksJson { get; init; }

        /// <summary>
        /// Number of added lines in the diff payload.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines in the diff payload.
        /// </summary>
        public int DeletedLineCount { get; init; }

        /// <summary>
        /// SHA-256 digest of the current file contents, when the file exists.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FileSha256 { get; init; }

        /// <summary>
        /// Current file size in bytes, when the file exists.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? FileSize { get; init; }

        /// <summary>
        /// Language hint derived from the file extension.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Language { get; init; }

        /// <summary>
        /// File extension, including the leading dot.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Extension { get; init; }

        /// <summary>
        /// Evidence status for this file row.
        /// </summary>
        public string EvidenceStatus { get; init; }

        /// <summary>
        /// Machine-readable reason for this evidence row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReasonCode { get; init; }

        /// <summary>
        /// Additional source-specific evidence attributes.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string AttributesJson { get; init; }

        /// <summary>
        /// Stable identifier for the capture that produced this row.
        /// </summary>
        [JsonIgnore]
        public string CaptureId { get; init; }

        /// <summary>
        /// Monotonic transform iteration id that produced this row.
        /// </summary>
        [JsonIgnore]
        public long? IterationId { get; init; }

        /// <summary>
        /// Target execution pass number that produced this row.
        /// </summary>
        [JsonIgnore]
        public int? Pass { get; init; }

        /// <summary>
        /// Target execution revision associated with this row.
        /// </summary>
        [JsonIgnore]
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Timeline event sequence for the capture that produced this row.
        /// </summary>
        [JsonIgnore]
        public long? EventSequence { get; init; }

        /// <summary>
        /// Evidence source for the capture that produced this row.
        /// </summary>
        [JsonIgnore]
        public string Source { get; init; }

        /// <summary>
        /// Capture status for the capture that produced this row.
        /// </summary>
        [JsonIgnore]
        public string Status { get; init; }

        /// <summary>
        /// Base branch used for the capture that produced this row.
        /// </summary>
        [JsonIgnore]
        public string BaseBranch { get; init; }

        /// <summary>
        /// UTC timestamp when the capture that produced this row was recorded.
        /// </summary>
        [JsonIgnore]
        public DateTime CapturedAt { get; init; }
    }

    /// <summary>
    /// SQLite-backed transform state projection helpers.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Absolute path to the SQLite database file.
        /// </summary>
        private readonly string databasePath;

        /// <summary>
        /// Whether this helper must open SQLite connections in strict read-only mode.
        /// </summary>
        private readonly bool readOnly;

        /// <summary>
        /// Connection shared by one explicit read-model snapshot.
        /// </summary>
        private SqliteConnection readSnapshotConnection;

        /// <summary>
        /// Maximum target ids bound into a single SQLite IN predicate.
        /// </summary>
        private const int TargetIdPredicateChunkSize = 500;

        /// <summary>
        /// Database primary result code for a busy database.
        /// </summary>
        private const int DatabaseBusyCode = 5;

        /// <summary>
        /// Database primary result code for a locked database/table.
        /// </summary>
        private const int DatabaseLockedCode = 6;

        /// <summary>
        /// Database primary result code for an integrity constraint failure.
        /// </summary>
        private const int DatabaseConstraintCode = 19;

        /// <summary>
        /// Bounded retry delays used after SQLite reports busy/locked despite the connection busy timeout.
        /// </summary>
        private static readonly TimeSpan[] BusyRetryDelays = [
            TimeSpan.FromMilliseconds(25),
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(200)
        ];

        /// <summary>
        /// Reference schema built once per process from the authoritative installer.
        /// </summary>
        private static readonly Lazy<SchemaMeta> referenceSchema = new(BuildReferenceSchema);

        /// <summary>
        /// Per-database structural and integrity validation state.
        /// </summary>
        private static readonly ConcurrentDictionary<string, ValidationState> validationStates =
            new(PathUtils.PathComparison);

        /// <summary>
        /// Maximum validated transform database paths retained by one process.
        /// </summary>
        private const int ValidationCacheLimit = 1024;

        /// <summary>
        /// Coordinates bounded cache eviction without adding per-entry bookkeeping.
        /// </summary>
        private static readonly Lock validationCacheLock = new();

        /// <summary>
        /// Cached validation versions and synchronization for one database path.
        /// </summary>
        private sealed class ValidationState
        {
            /// <summary>
            /// Serializes validation for this database path.
            /// </summary>
            internal Lock SyncRoot { get; } = new();

            /// <summary>
            /// Successfully validated SQLite structural schema version.
            /// </summary>
            internal long? SchemaVersion { get; set; }

            /// <summary>
            /// Successfully validated SQLite integrity schema version.
            /// </summary>
            internal long? IntegrityVersion { get; set; }

            /// <summary>
            /// Clears successful structural and integrity validation.
            /// </summary>
            internal void Reset()
            {
                SchemaVersion = null;
                IntegrityVersion = null;
            }
        }

        /// <summary>
        /// Normalized SQLite column metadata.
        /// </summary>
        private sealed record ColumnMeta(string Name, string Type, bool NotNull, string Default, int PkPosition, int Hidden);

        /// <summary>
        /// Normalized SQLite foreign-key metadata.
        /// </summary>
        private sealed record ForeignKeyMeta(
            int Id,
            int Seq,
            string ToTable,
            string FromColumn,
            string ToColumn,
            string OnUpdate,
            string OnDelete,
            string Match);

        /// <summary>
        /// Normalized metadata for one indexed column.
        /// </summary>
        private sealed record IndexColumnMeta(int SeqNo, int Cid, string Name, bool Desc, string Coll, bool IsKey);

        /// <summary>
        /// Normalized SQLite index metadata.
        /// </summary>
        private sealed record IndexMeta(string Name, bool Unique, string Origin, bool Partial, IReadOnlyList<IndexColumnMeta> Columns);

        /// <summary>
        /// Normalized SQL for one view or trigger.
        /// </summary>
        private sealed record ViewOrTriggerMeta(string Name, string NormalizedSql);

        /// <summary>
        /// Normalized metadata for one table.
        /// </summary>
        private sealed record TableMeta(
            string Name,
            string NormalizedSql,
            IReadOnlyDictionary<string, ColumnMeta> Columns,
            IReadOnlyList<ForeignKeyMeta> ForeignKeys,
            IReadOnlyList<IndexMeta> Indexes);

        /// <summary>
        /// Complete semantic schema manifest used for compatibility validation.
        /// </summary>
        private sealed record SchemaMeta(
            IReadOnlyDictionary<string, TableMeta> Tables,
            IReadOnlyList<ViewOrTriggerMeta> Views,
            IReadOnlyList<ViewOrTriggerMeta> Triggers);

        /// <summary>
        /// Initializes a database helper for the supplied path.
        /// </summary>
        internal TransformDatabase(string databasePath, bool readOnly = false)
        {
            this.databasePath = PathUtils.Normalize(databasePath);
            this.readOnly = readOnly;
        }

        /// <summary>
        /// Returns whether a transform state directory contains a SQLite database.
        /// </summary>
        internal static bool Exists(string stateDirectory) =>
            !string.IsNullOrWhiteSpace(stateDirectory)
                && File.Exists(TransformDatabasePaths.GetDatabasePath(stateDirectory));

        /// <summary>
        /// Returns whether a transform is backed by a SQLite database file.
        /// </summary>
        internal static bool Exists(Transform transform) =>
            transform is not null && File.Exists(transform.DatabaseFilePath);

        /// <summary>
        /// Opens an existing transform database helper.
        /// </summary>
        internal static TransformDatabase Open(string databasePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath, nameof(databasePath));
            return new TransformDatabase(databasePath);
        }

        /// <summary>
        /// Opens an existing transform database helper that refuses to create or write the SQLite database.
        /// </summary>
        internal static TransformDatabase OpenReadOnly(string databasePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath, nameof(databasePath));
            return new TransformDatabase(databasePath, readOnly: true);
        }

        /// <summary>
        /// Probes storage and schema compatibility without loading transform read models.
        /// </summary>
        internal static void ProbeStorageCompatibility(string databasePath)
        {
            var database = OpenReadOnly(databasePath);
            using var connection = database.OpenConnection(validateSchema: false);
            database.ValidateStorageSchemaCompatibility(connection, forceStructuralValidation: true);
        }

        /// <summary>
        /// Forces complete schema, foreign-key, and singleton integrity validation.
        /// </summary>
        internal static void ValidateStorageIntegrity(string databasePath)
        {
            var database = OpenReadOnly(databasePath);
            using var connection = database.OpenConnection(validateSchema: false);
            database.ValidateSchema(connection, forceValidation: true);
        }

        /// <summary>
        /// Identifies durable schema or storage incompatibility.
        /// </summary>
        internal static bool IsConfirmedCompatibilityFailure(Exception exception)
        {
            if (exception is TransformDatabaseSchemaIncompatibleException) return true;
            if (exception is not InvalidDataException invalidData) return false;
            if (invalidData.InnerException is not SqliteException sqlite) return true;
            return sqlite.SqliteErrorCode is 1 or 11 or 26;
        }

        /// <summary>
        /// Identifies an exception raised directly by the transform storage provider.
        /// </summary>
        internal static bool IsStorageException(Exception exception) =>
            exception is SqliteException;

        /// <summary>
        /// Executes a complete read model against one SQLite read snapshot.
        /// </summary>
        internal T ExecuteReadSnapshot<T>(Func<T> read)
        {
            ArgumentNullException.ThrowIfNull(read, nameof(read));
            if (readSnapshotConnection is not null) {
                return read();
            }
            using var connection = OpenConnection();
            using var snapshot = BeginReadSnapshot(connection);
            readSnapshotConnection = connection;
            try {
                var result = read();
                snapshot.Commit();
                return result;
            }
            finally {
                readSnapshotConnection = null;
            }
        }

        /// <summary>
        /// Loads transform root and catalog state through the active read snapshot.
        /// </summary>
        internal Transform LoadTransformSnapshot(string stateDirectory, string id = null, bool useCurrentContract = false)
        {
            if (readSnapshotConnection is null) {
                throw new InvalidOperationException("Transform snapshots can only be loaded inside ExecuteReadSnapshot.");
            }
            var state = LoadState();
            id = state.Id ?? id;
            var workspace = LoadWorkspaceMetadata();
            var saved = LoadContractMetadataOrDefault(useCurrentContract ? null : state.QueueState?.IterationId);
            var contract = saved is not null ? TransformContract.Parse(saved.Json) : null;
            var catalog = LoadTargetCatalog();
            return new Transform(
                id: id,
                name: state.Name ?? contract?.Name,
                stateDir: stateDirectory,
                databasePath: databasePath,
                targetCatalog: catalog,
                workspaceMetadata: workspace,
                status: state.Status,
                filterSettings: Transform.CreateFilterSettings(contract?.Scope),
                createdAt: state.CreatedAt,
                updatedAt: state.UpdatedAt,
                queueState: state.QueueState,
                targetState: state.TargetStatus,
                contractMetadata: saved,
                useCurrentContract: useCurrentContract);
        }

        /// <summary>
        /// Loads only the persisted transform identity required by lightweight readers.
        /// </summary>
        internal TransformReadContext LoadTransformReadContext(string stateDirectory)
        {
            if (readSnapshotConnection is null) {
                throw new InvalidOperationException("Transform read contexts can only be loaded inside ExecuteReadSnapshot.");
            }
            using var command = readSnapshotConnection.CreateCommand();
            command.CommandText = """
                SELECT id, name
                FROM transforms
                LIMIT 1;
                """;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                throw new InvalidDataException("Transform database does not contain a root transform row.");
            }
            var id = reader.GetString(0);
            return new TransformReadContext(
                id,
                reader.IsDBNull(1) ? id : reader.GetString(1),
                stateDirectory,
                databasePath);
        }

        /// <summary>
        /// Loads root state through the active connection.
        /// </summary>
        internal TransformState LoadState()
        {
            using var connection = OpenConnectionLease();
            return LoadRootState(connection.Connection);
        }

        /// <summary>
        /// Loads only the current queue state through the active read snapshot.
        /// </summary>
        internal TransformQueueState LoadQueueState(string transformId)
        {
            if (readSnapshotConnection is null) {
                throw new InvalidOperationException("Queue state can only be loaded inside ExecuteReadSnapshot.");
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            return LoadQueueState(readSnapshotConnection, transaction: null, transformId);
        }

        /// <summary>
        /// Loads only the compact target-status index through the active read snapshot.
        /// </summary>
        internal TransformTargetStatusIndex LoadTargetStatusIndex()
        {
            if (readSnapshotConnection is null) {
                throw new InvalidOperationException("Target status can only be loaded inside ExecuteReadSnapshot.");
            }
            return LoadTargetStatusIndex(readSnapshotConnection);
        }

        /// <summary>
        /// Loads workspace metadata through the active connection.
        /// </summary>
        internal TransformWorkspaceMetadata LoadWorkspaceMetadata()
        {
            using var connection = OpenConnectionLease();
            return LoadWorkspaceMetadata(connection.Connection);
        }

        /// <summary>
        /// Creates a new transform database for an in-memory transform.
        /// </summary>
        internal static TransformDatabase CreateForTransform(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var database = new TransformDatabase(transform.DatabaseFilePath);
            database.Recreate();
            database.SaveState(transform);
            return database;
        }

        /// <summary>
        /// Loads the root transform state from a SQLite database.
        /// </summary>
        internal static TransformState LoadState(string stateDirectory)
        {
            return LoadStateFromDatabasePath(TransformDatabasePaths.GetDatabasePath(stateDirectory));
        }

        /// <summary>
        /// Loads the root transform state from the supplied SQLite database path.
        /// </summary>
        internal static TransformState LoadStateFromDatabasePath(string databasePath)
        {
            var database = new TransformDatabase(databasePath, readOnly: true);
            using var connection = database.OpenConnection();
            using var snapshot = database.BeginReadSnapshot(connection);
            var state = LoadRootState(connection)
                ?? throw new InvalidDataException($"Transform database `{database.databasePath}` does not contain root state.");
            snapshot.Commit();
            return state;
        }

        /// <summary>
        /// Creates an empty transform database schema.
        /// </summary>
        internal static void Initialize(string databasePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath, nameof(databasePath));
            var database = new TransformDatabase(databasePath);
            database.Recreate();
        }

        /// <summary>
        /// Saves the root transform state into SQLite.
        /// </summary>
        internal void SaveState(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connection = OpenConnection(validateSchema: false);
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var nextRootState = CreateRootState(
                connection,
                transaction,
                transform,
                updatedAt: DateTime.UtcNow);
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertWorkspaceMetadata(connection, transaction, transform, appendObservation: true);
            if (!HasRows(connection, transaction, "targets", transform.Id)) {
                InsertTargets(connection, transaction, transform);
            }
            if (LoadTargetStatusIndex(connection, transaction).Targets.Count == 0) {
                InsertTargetStatus(connection, transaction, transform);
            }
            transaction.Commit();
        }

        /// <summary>
        /// Recreates the SQLite file and installs the initial schema.
        /// </summary>
        private void Recreate()
        {
            InvalidateValidation(databasePath);
            var dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(dir)) {
                Directory.CreateDirectory(dir);
            }
            if (File.Exists(databasePath)) {
                File.Delete(databasePath);
            }
            DeleteSqliteSidecars(databasePath);
            using var connection = OpenConnection(validateSchema: false);
            ExecuteNonQuery(connection, "PRAGMA journal_mode=WAL;");
            ExecuteNonQuery(connection, "PRAGMA foreign_keys=ON;");
            ExecuteNonQuery(connection, "PRAGMA busy_timeout=5000;");
            InstallSchema(connection);
            ValidateSchema(connection, forceValidation: true);
        }

        /// <summary>
        /// Installs the one authoritative transform database schema on an empty connection.
        /// </summary>
        private static void InstallSchema(SqliteConnection connection)
        {
            StorageUtils.CreateStorageMetadata(connection);
            ExecuteNonQuery(connection, """
                CREATE TABLE transforms (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    contract_json TEXT NULL,
                    contract_revision INTEGER NOT NULL DEFAULT 0,
                    root_revision INTEGER NOT NULL DEFAULT 0,
                    queue_revision INTEGER NOT NULL DEFAULT 0,
                    target_index_revision INTEGER NOT NULL DEFAULT 0
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_workspace (
                    transform_id TEXT PRIMARY KEY,
                    workspace_key TEXT NOT NULL,
                    workspace_root TEXT NOT NULL,
                    git_root TEXT NULL,
                    git_common_dir TEXT NULL,
                    head_commit TEXT NULL,
                    branch TEXT NULL,
                    default_branch TEXT NULL,
                    primary_remote_name TEXT NULL,
                    primary_remote_url TEXT NULL,
                    observed_at TEXT NOT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_workspace_observations (
                    transform_id TEXT NOT NULL,
                    observed_at TEXT NOT NULL,
                    workspace_key TEXT NOT NULL,
                    workspace_root TEXT NOT NULL,
                    git_root TEXT NULL,
                    git_common_dir TEXT NULL,
                    head_commit TEXT NULL,
                    branch TEXT NULL,
                    default_branch TEXT NULL,
                    primary_remote_name TEXT NULL,
                    primary_remote_url TEXT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE contracts (
                    transform_id TEXT NOT NULL,
                    revision INTEGER NOT NULL,
                    contract_json TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, revision),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE pattern_definition_analysis (
                    transform_id TEXT NOT NULL,
                    definition_digest TEXT NOT NULL,
                    analysis_json TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, definition_digest),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    CHECK (json_valid(analysis_json))
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE targets (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    path TEXT NULL,
                    project TEXT NULL,
                    kind TEXT NULL,
                    labels_json TEXT NULL,
                    write_boundary TEXT NULL,
                    updated_at TEXT NULL,
                    PRIMARY KEY (transform_id, target_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_status (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    status TEXT NOT NULL,
                    decision_kind TEXT NULL,
                    tags_json TEXT NULL,
                    updated_at TEXT NULL,
                    PRIMARY KEY (transform_id, target_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_execution_state (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL DEFAULT 1,
                    iteration_id INTEGER NULL,
                    agent_session_id TEXT NULL,
                    decision_kind TEXT NULL,
                    decision_outcome TEXT NULL,
                    decision_tags_json TEXT NULL,
                    completed_pass_count INTEGER NOT NULL DEFAULT 0,
                    source_revision INTEGER NOT NULL DEFAULT 0,
                    last_activity_at TEXT NULL,
                    last_change_at TEXT NULL,
                    last_pass_summary TEXT NULL,
                    last_validation_at TEXT NULL,
                    last_validation_passed INTEGER NULL,
                    last_validation_summary TEXT NULL,
                    decision_progress_signature TEXT NULL,
                    no_progress_pass_count INTEGER NOT NULL DEFAULT 0,
                    decision_progress_blockers_json TEXT NULL,
                    last_progress_signature_at TEXT NULL,
                    started_at TEXT NULL,
                    completed_at TEXT NULL,
                    updated_at TEXT NULL,
                    PRIMARY KEY (transform_id, target_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_execution_history (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL,
                    iteration_id INTEGER NULL,
                    updated_at TEXT NULL,
                    decision_kind TEXT NULL,
                    decision_outcome TEXT NULL,
                    summary TEXT NULL,
                    completed_pass_count INTEGER NOT NULL DEFAULT 0,
                    changed_file_count INTEGER NOT NULL DEFAULT 0,
                    validation_count INTEGER NOT NULL DEFAULT 0,
                    validation_failed_count INTEGER NOT NULL DEFAULT 0,
                    decision_progress_signature TEXT NULL,
                    no_progress_pass_count INTEGER NOT NULL DEFAULT 0,
                    decision_progress_blockers_json TEXT NULL,
                    state_json TEXT NOT NULL,
                    PRIMARY KEY (transform_id, target_id, execution_revision),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_validations (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL DEFAULT 1,
                    ordinal INTEGER NOT NULL,
                    source_observation_id TEXT NULL,
                    source_event_sequence INTEGER NULL,
                    source_revision INTEGER NOT NULL DEFAULT 0,
                    pass INTEGER NULL,
                    status TEXT NOT NULL DEFAULT 'missing',
                    validation_id TEXT NULL,
                    name TEXT NULL,
                    contract_command TEXT NULL,
                    command TEXT NULL,
                    passed INTEGER NOT NULL,
                    exit_code INTEGER NULL,
                    completed_at TEXT NULL,
                    match_method TEXT NULL,
                    output TEXT NULL,
                    output_path TEXT NULL,
                    PRIMARY KEY (transform_id, target_id, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_iterations (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    contract_revision INTEGER NULL,
                    startup_json TEXT NULL CHECK (startup_json IS NULL OR json_valid(startup_json)),
                    state_version INTEGER NOT NULL,
                    state TEXT NOT NULL,
                    cancellation TEXT NULL CHECK (cancellation IS NULL OR cancellation IN ('review-changes', 'skip-review')),
                    target_selector TEXT NULL,
                    target_selection_mode TEXT NOT NULL DEFAULT 'selector',
                    selected_target_count INTEGER NOT NULL,
                    catalog_target_count INTEGER NOT NULL,
                    initial_context_kinds_json TEXT NOT NULL,
                    pattern_selector TEXT NULL,
                    configured_parallelism INTEGER NOT NULL DEFAULT 0,
                    resolved_parallelism INTEGER NOT NULL DEFAULT 0,
                    started_at TEXT NULL,
                    completed_at TEXT NULL,
                    updated_at TEXT NULL,
                    PRIMARY KEY (transform_id, iteration_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, contract_revision) REFERENCES contracts(transform_id, revision),
                    CHECK (selected_target_count > 0),
                    CHECK (catalog_target_count >= selected_target_count),
                    CHECK (json_valid(initial_context_kinds_json))
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_reviews (
                    transform_id TEXT NOT NULL,
                    source_iteration_id INTEGER NOT NULL,
                    review_revision TEXT NOT NULL,
                    decision_revision INTEGER NOT NULL DEFAULT 0,
                    consumed_by_iteration_id INTEGER NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, source_iteration_id),
                    UNIQUE (transform_id, source_iteration_id, review_revision),
                    FOREIGN KEY (transform_id, source_iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, consumed_by_iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE RESTRICT,
                    CHECK (length(trim(review_revision)) > 0),
                    CHECK (decision_revision >= 0),
                    CHECK (consumed_by_iteration_id IS NULL OR consumed_by_iteration_id > source_iteration_id)
                );
                """);
            CreateTransformReviewDecisionsTable(connection);
            CreateTransformIterationGuidanceTable(connection);
            ExecuteNonQuery(connection, """
                CREATE TABLE queue_items (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    item_id TEXT NOT NULL,
                    item_kind TEXT NOT NULL,
                    target_id TEXT NULL,
                    status TEXT NOT NULL,
                    attempt INTEGER NOT NULL DEFAULT 0,
                    requested_generation INTEGER NOT NULL DEFAULT 0,
                    claimed_generation INTEGER NULL,
                    completed_generation INTEGER NOT NULL DEFAULT 0,
                    row_version INTEGER NOT NULL DEFAULT 0,
                    claim_token_hash TEXT NULL,
                    claimed_by TEXT NULL,
                    claimed_at TEXT NULL,
                    lease_expires_at TEXT NULL,
                    last_heartbeat_at TEXT NULL,
                    completed_at TEXT NULL,
                    failed_at TEXT NULL,
                    submission_id TEXT NULL,
                    summary TEXT NULL,
                    failure_reason TEXT NULL,
                    cancellation TEXT NULL CHECK (cancellation IS NULL OR cancellation IN ('review-changes', 'skip-review')),
                    updated_at TEXT NULL,
                    PRIMARY KEY (transform_id, iteration_id, item_id),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE,
                    CHECK (
                        (item_kind = 'target' AND target_id IS NOT NULL)
                        OR (item_kind = 'classification' AND target_id IS NULL AND item_id = 'classification')
                        OR (item_kind = 'review' AND target_id IS NULL AND item_id = 'review')
                    ),
                    CHECK (requested_generation >= 0),
                    CHECK (completed_generation >= 0 AND completed_generation <= requested_generation),
                    CHECK (claimed_generation IS NULL OR claimed_generation > completed_generation),
                    CHECK (claimed_generation IS NULL OR claimed_generation <= requested_generation)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE queue_item_changed_files (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    item_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    path TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, item_id, ordinal),
                    FOREIGN KEY (transform_id, iteration_id, item_id) REFERENCES queue_items(transform_id, iteration_id, item_id) ON DELETE CASCADE
                );
                """);
            CreateReviewRefinementInputSchema(connection);
            ExecuteNonQuery(connection, """
                CREATE TABLE events (
                    transform_id TEXT NOT NULL,
                    sequence INTEGER NOT NULL,
                    event_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    target_id TEXT NULL,
                    queue_item_id TEXT NULL,
                    queue_attempt INTEGER NULL,
                    pass INTEGER NULL,
                    agent_id TEXT NULL,
                    session_id TEXT NULL,
                    kind TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'unknown',
                    severity TEXT NOT NULL DEFAULT 'info',
                    timestamp TEXT NOT NULL,
                    status TEXT NULL,
                    decision TEXT NULL,
                    summary TEXT NULL,
                    reason TEXT NULL,
                    content TEXT NULL,
                    content_truncated INTEGER NOT NULL DEFAULT 0,
                    attributes_json TEXT NULL,
                    PRIMARY KEY (transform_id, sequence),
                    UNIQUE (transform_id, event_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE event_facets (
                    transform_id TEXT NOT NULL,
                    dimension TEXT NOT NULL,
                    value TEXT NOT NULL,
                    count INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, dimension, value),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    CHECK (dimension IN ('target', 'severity', 'kind', 'category')),
                    CHECK (length(value) > 0),
                    CHECK (count > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE event_insights (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    last_event_sequence INTEGER NOT NULL,
                    pass_count INTEGER NOT NULL,
                    target_execution_count INTEGER NOT NULL,
                    iteration_started_at TEXT NULL,
                    iteration_completed_at TEXT NULL,
                    updated_at TEXT NOT NULL,
                    wall_clock_ms INTEGER NOT NULL,
                    event_count INTEGER NOT NULL,
                    execution_event_count INTEGER NOT NULL,
                    agent_event_count INTEGER NOT NULL,
                    evidence_event_count INTEGER NOT NULL,
                    classification_event_count INTEGER NOT NULL,
                    review_event_count INTEGER NOT NULL,
                    governance_event_count INTEGER NOT NULL,
                    contract_event_count INTEGER NOT NULL,
                    system_event_count INTEGER NOT NULL,
                    warning_count INTEGER NOT NULL,
                    error_count INTEGER NOT NULL,
                    assistant_turn_count INTEGER NOT NULL,
                    prompt_count INTEGER NOT NULL,
                    model_call_count INTEGER NOT NULL,
                    model_duration_ms INTEGER NOT NULL,
                    input_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL,
                    requested_model TEXT NULL,
                    requested_reasoning_effort TEXT NULL,
                    tool_call_count INTEGER NOT NULL,
                    subagent_count INTEGER NOT NULL,
                    skill_invocation_count INTEGER NOT NULL,
                    mcp_tool_call_count INTEGER NOT NULL,
                    edit_count INTEGER NOT NULL,
                    validation_count INTEGER NOT NULL,
                    classified_file_count INTEGER NOT NULL,
                    diff_count INTEGER NOT NULL,
                    added_line_count INTEGER NOT NULL,
                    deleted_line_count INTEGER NOT NULL,
                    edit_group_count INTEGER NOT NULL,
                    correlation_edge_count INTEGER NOT NULL,
                    matched_issue_count INTEGER NOT NULL,
                    unmatched_issue_count INTEGER NOT NULL,
                    resolved_issue_count INTEGER NOT NULL,
                    unresolved_issue_count INTEGER NOT NULL,
                    unverified_issue_count INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE event_model_contexts (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    session_id TEXT NOT NULL,
                    agent_id TEXT NOT NULL,
                    model_key TEXT NOT NULL,
                    reasoning_effort TEXT NOT NULL,
                    updated_sequence INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, session_id, agent_id, model_key),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    CHECK (length(session_id) > 0),
                    CHECK (length(model_key) > 0),
                    CHECK (length(reasoning_effort) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE event_model_usage (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    model_key TEXT NOT NULL,
                    model TEXT NOT NULL,
                    reasoning_effort TEXT NOT NULL,
                    call_count INTEGER NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    input_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL,
                    ai_credits REAL NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, model_key, reasoning_effort),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    CHECK (length(model_key) > 0),
                    CHECK (length(model) > 0),
                    CHECK (call_count > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE event_insight_phase_intervals (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    ordinal INTEGER NOT NULL,
                    phase TEXT NOT NULL,
                    started_at TEXT NOT NULL,
                    completed_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE validations (
                    transform_id TEXT NOT NULL,
                    observation_id TEXT NOT NULL,
                    started_event_sequence INTEGER NULL,
                    started_event_id TEXT NULL,
                    completed_event_sequence INTEGER NULL,
                    completed_event_id TEXT NULL,
                    iteration_id INTEGER NULL,
                    target_id TEXT NOT NULL,
                    pass INTEGER NULL,
                    source_revision INTEGER NOT NULL DEFAULT 0,
                    validation_id TEXT NULL,
                    name TEXT NULL,
                    contract_revision INTEGER NULL,
                    contract_command TEXT NULL,
                    actual_command TEXT NOT NULL,
                    normalized_command TEXT NULL,
                    working_directory TEXT NULL,
                    match_method TEXT NOT NULL DEFAULT 'exact',
                    status TEXT NOT NULL,
                    exit_code INTEGER NULL,
                    started_at TEXT NOT NULL,
                    completed_at TEXT NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    output TEXT NULL,
                    output_path TEXT NULL,
                    tool_name TEXT NULL,
                    tool_call_id TEXT NULL,
                    capture_source TEXT NOT NULL DEFAULT 'hook',
                    attributes_json TEXT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, observation_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, completed_event_sequence) REFERENCES events(transform_id, sequence) ON DELETE SET NULL,
                    FOREIGN KEY (transform_id, started_event_sequence) REFERENCES events(transform_id, sequence) ON DELETE SET NULL,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE changed_files (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL DEFAULT 1,
                    ordinal INTEGER NOT NULL,
                    path TEXT NOT NULL,
                    old_path TEXT NULL,
                    change_type TEXT NOT NULL,
                    evidence_capture_id TEXT NULL,
                    iteration_id INTEGER NULL,
                    pass INTEGER NULL,
                    event_sequence INTEGER NULL,
                    source TEXT NULL,
                    status TEXT NULL,
                    base_branch TEXT NULL,
                    captured_at TEXT NULL,
                    diff TEXT NULL,
                    diff_digest TEXT NULL,
                    hunks_json TEXT NULL,
                    added_line_count INTEGER NOT NULL DEFAULT 0,
                    deleted_line_count INTEGER NOT NULL DEFAULT 0,
                    file_sha256 TEXT NULL,
                    file_size INTEGER NULL,
                    language TEXT NULL,
                    extension TEXT NULL,
                    evidence_status TEXT NULL,
                    reason_code TEXT NULL,
                    attributes_json TEXT NULL,
                    PRIMARY KEY (transform_id, target_id, path),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE file_evidence_captures (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    iteration_id INTEGER NULL,
                    pass INTEGER NULL,
                    execution_revision INTEGER NOT NULL DEFAULT 1,
                    event_sequence INTEGER NULL,
                    source TEXT NOT NULL,
                    status TEXT NOT NULL,
                    requested_mode TEXT NULL,
                    actual_mode TEXT NULL,
                    base_branch TEXT NULL,
                    changed_file_count INTEGER NOT NULL DEFAULT 0,
                    baseline_change_count INTEGER NOT NULL DEFAULT 0,
                    final_change_count INTEGER NOT NULL DEFAULT 0,
                    preexisting_unchanged_count INTEGER NOT NULL DEFAULT 0,
                    workspace_json TEXT NULL,
                    error_code TEXT NULL,
                    error_message TEXT NULL,
                    captured_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, capture_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, event_sequence) REFERENCES events(transform_id, sequence) ON DELETE SET NULL
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE file_evidence_changes (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    path TEXT NOT NULL,
                    old_path TEXT NULL,
                    change_type TEXT NOT NULL,
                    diff TEXT NULL,
                    diff_digest TEXT NULL,
                    hunks_json TEXT NULL,
                    added_line_count INTEGER NOT NULL DEFAULT 0,
                    deleted_line_count INTEGER NOT NULL DEFAULT 0,
                    file_sha256 TEXT NULL,
                    file_size INTEGER NULL,
                    language TEXT NULL,
                    extension TEXT NULL,
                    evidence_status TEXT NOT NULL,
                    reason_code TEXT NULL,
                    attributes_json TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id, ordinal),
                    FOREIGN KEY (transform_id, capture_id) REFERENCES file_evidence_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE edit_snapshots (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    iteration_id INTEGER NULL,
                    pass INTEGER NOT NULL,
                    path TEXT NOT NULL,
                    operation TEXT NOT NULL,
                    tool_name TEXT NULL,
                    status TEXT NOT NULL,
                    skip_reason TEXT NULL,
                    baseline_content BLOB NULL,
                    baseline_exists INTEGER NOT NULL DEFAULT 0,
                    baseline_sha256 TEXT NULL,
                    baseline_size INTEGER NULL,
                    limit_bytes INTEGER NULL,
                    captured_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, target_id, iteration_id, pass, path),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            CreateEvidenceAssessmentSchema(connection);
            CreateCodeShapeSchema(connection);
            CreateCorrelationSchema(connection);
            CreateSemanticClassificationSchema(connection);
            CreateTransformReviewSummaryTables(connection);
            CreateTransformReviewPublishedSnapshotTables(connection);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_captures (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    contract_revision INTEGER NULL,
                    contract_digest TEXT NOT NULL,
                    source_id TEXT NOT NULL,
                    importer TEXT NOT NULL,
                    source TEXT NOT NULL,
                    source_path TEXT NULL,
                    source_digest TEXT NULL,
                    status TEXT NOT NULL,
                    row_count INTEGER NOT NULL DEFAULT 0,
                    issue_file_count INTEGER NOT NULL DEFAULT 0,
                    issue_count INTEGER NOT NULL DEFAULT 0,
                    captured_at TEXT NOT NULL,
                    error_code TEXT NULL,
                    error_message TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_captures_latest
                ON issue_captures(transform_id, source_id, captured_at);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issues (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    row_ordinal INTEGER NOT NULL,
                    issue_id TEXT NOT NULL,
                    fingerprint TEXT NOT NULL,
                    target_id TEXT NULL,
                    file_path TEXT NOT NULL,
                    start_line INTEGER NULL,
                    start_column INTEGER NULL,
                    end_line INTEGER NULL,
                    end_column INTEGER NULL,
                    source_text TEXT NULL,
                    code TEXT NULL,
                    severity TEXT NULL,
                    category TEXT NULL,
                    message TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id, row_ordinal),
                    FOREIGN KEY (transform_id, capture_id) REFERENCES issue_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issues_file
                ON issues(transform_id, file_path, target_id);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_issue_files (
                    transform_id TEXT NOT NULL,
                    contract_revision INTEGER NULL,
                    target_id TEXT NOT NULL DEFAULT '',
                    file_path TEXT NOT NULL,
                    issue_capture_id TEXT NOT NULL,
                    issue_record_count INTEGER NOT NULL DEFAULT 0,
                    in_scope INTEGER NOT NULL DEFAULT 1,
                    reason TEXT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, contract_revision, target_id, file_path, issue_capture_id),
                    FOREIGN KEY (transform_id, issue_capture_id) REFERENCES issue_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_target_issue_files_scope
                ON target_issue_files(transform_id, target_id, in_scope, file_path);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE target_issues (
                    transform_id TEXT NOT NULL,
                    contract_revision INTEGER NULL,
                    target_id TEXT NOT NULL DEFAULT '',
                    issue_id TEXT NOT NULL,
                    fingerprint TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    start_line INTEGER NULL,
                    start_column INTEGER NULL,
                    end_line INTEGER NULL,
                    end_column INTEGER NULL,
                    issue_capture_id TEXT NOT NULL,
                    issue_row_ordinal INTEGER NOT NULL,
                    code TEXT NULL,
                    severity TEXT NULL,
                    category TEXT NULL,
                    message TEXT NULL,
                    in_scope INTEGER NOT NULL DEFAULT 1,
                    reason TEXT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, contract_revision, issue_capture_id, issue_row_ordinal),
                    FOREIGN KEY (transform_id, issue_capture_id) REFERENCES issue_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_target_issues_scope
                ON target_issues(transform_id, target_id, in_scope, file_path, start_line);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_evidence_captures (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    contract_revision INTEGER NULL,
                    issue_capture_id TEXT NULL,
                    file_evidence_capture_id TEXT NULL,
                    target_id TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL DEFAULT 1,
                    source TEXT NOT NULL,
                    status TEXT NOT NULL,
                    issue_count INTEGER NOT NULL DEFAULT 0,
                    unresolved_count INTEGER NOT NULL DEFAULT 0,
                    diff_count INTEGER NOT NULL DEFAULT 0,
                    review_count INTEGER NOT NULL DEFAULT 0,
                    uncertain_count INTEGER NOT NULL DEFAULT 0,
                    unverified_count INTEGER NOT NULL DEFAULT 0,
                    captured_at TEXT NOT NULL,
                    attributes_json TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, file_evidence_capture_id) REFERENCES file_evidence_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_evidence_captures_latest
                ON issue_evidence_captures(transform_id, target_id, execution_revision, captured_at);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_evidence_rows (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    target_id TEXT NOT NULL,
                    issue_capture_id TEXT NOT NULL,
                    issue_row_ordinal INTEGER NOT NULL,
                    issue_id TEXT NULL,
                    fingerprint TEXT NULL,
                    file_path TEXT NOT NULL,
                    start_line INTEGER NULL,
                    start_column INTEGER NULL,
                    end_line INTEGER NULL,
                    end_column INTEGER NULL,
                    code TEXT NULL,
                    severity TEXT NULL,
                    category TEXT NULL,
                    message TEXT NULL,
                    status TEXT NOT NULL,
                    evidence_kind TEXT NOT NULL,
                    certainty TEXT NOT NULL,
                    reason TEXT NULL,
                    diff_digest TEXT NULL,
                    review_mode TEXT NOT NULL DEFAULT 'deterministic',
                    evidence_file_path TEXT NULL,
                    evidence_start_line INTEGER NULL,
                    evidence_end_line INTEGER NULL,
                    evidence_quote TEXT NULL,
                    review_explanation TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id, ordinal),
                    FOREIGN KEY (transform_id, capture_id) REFERENCES issue_evidence_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_evidence_rows_status
                ON issue_evidence_rows(transform_id, target_id, status, file_path, start_line);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_evidence_row_groundings (
                    transform_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    evidence_row_ordinal INTEGER NOT NULL,
                    ordinal INTEGER NOT NULL,
                    grounding_location_id TEXT NULL,
                    diff_id TEXT NULL,
                    anchors_json TEXT NOT NULL DEFAULT '[]',
                    diff_side TEXT NULL,
                    file_path TEXT NULL,
                    start_line INTEGER NULL,
                    end_line INTEGER NULL,
                    quote TEXT NULL,
                    diff_digest TEXT NULL,
                    PRIMARY KEY (transform_id, capture_id, evidence_row_ordinal, ordinal),
                    FOREIGN KEY (transform_id, capture_id, evidence_row_ordinal) REFERENCES issue_evidence_rows(transform_id, capture_id, ordinal) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_evidence_row_groundings_file
                ON issue_evidence_row_groundings(transform_id, file_path, start_line, end_line);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_attempts (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    input_hash TEXT NOT NULL,
                    row_ordinals_hash TEXT NOT NULL,
                    row_ordinals_json TEXT NOT NULL,
                    pass INTEGER NOT NULL DEFAULT 0,
                    applied_claim_count INTEGER NOT NULL DEFAULT 0,
                    rejected_claim_count INTEGER NOT NULL DEFAULT 0,
                    unknown_claim_count INTEGER NOT NULL DEFAULT 0,
                    completed_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, request_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, capture_id) REFERENCES issue_evidence_captures(transform_id, capture_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_review_attempts_noop
                ON issue_review_attempts(transform_id, target_id, capture_id, input_hash, row_ordinals_hash, applied_claim_count);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_groups (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    group_id TEXT NOT NULL,
                    group_key TEXT NOT NULL,
                    row_ordinals_json TEXT NOT NULL,
                    sample_row_ordinals_json TEXT NOT NULL,
                    summary TEXT NULL,
                    PRIMARY KEY (transform_id, request_id, group_id),
                    FOREIGN KEY (transform_id, request_id) REFERENCES issue_review_attempts(transform_id, request_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_group_rows (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    group_id TEXT NOT NULL,
                    row_ordinal INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, request_id, group_id, row_ordinal),
                    FOREIGN KEY (transform_id, request_id, group_id) REFERENCES issue_review_groups(transform_id, request_id, group_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_review_group_rows_row
                ON issue_review_group_rows(transform_id, request_id, row_ordinal);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_claims (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    capture_id TEXT NOT NULL,
                    input_hash TEXT NOT NULL,
                    verdict TEXT NOT NULL,
                    row_ordinals_json TEXT NOT NULL,
                    validation_status TEXT NULL,
                    rejection_reason TEXT NULL,
                    explanation TEXT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, request_id, claim_id),
                    FOREIGN KEY (transform_id, request_id) REFERENCES issue_review_attempts(transform_id, request_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_review_claims_target
                ON issue_review_claims(transform_id, target_id, capture_id, input_hash, validation_status);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_claim_locations (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    diff_id TEXT NULL,
                    anchors_json TEXT NOT NULL DEFAULT '[]',
                    diff_side TEXT NULL,
                    file_path TEXT NULL,
                    start_line INTEGER NULL,
                    end_line INTEGER NULL,
                    quote TEXT NULL,
                    diff_digest TEXT NULL,
                    PRIMARY KEY (transform_id, request_id, claim_id, ordinal),
                    FOREIGN KEY (transform_id, request_id, claim_id) REFERENCES issue_review_claims(transform_id, request_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_review_claim_rows (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    row_ordinal INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, request_id, claim_id, row_ordinal),
                    FOREIGN KEY (transform_id, request_id, claim_id) REFERENCES issue_review_claims(transform_id, request_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_review_claim_rows_row
                ON issue_review_claim_rows(transform_id, request_id, row_ordinal);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS issue_review_claim_row_groundings (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    row_ordinal INTEGER NOT NULL,
                    verdict TEXT NOT NULL,
                    grounding_location_ids_json TEXT NOT NULL DEFAULT '[]',
                    primary_grounding_location_id TEXT NULL,
                    explanation TEXT NULL,
                    PRIMARY KEY (transform_id, request_id, claim_id, row_ordinal),
                    FOREIGN KEY (transform_id, request_id, claim_id) REFERENCES issue_review_claims(transform_id, request_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_issue_review_claim_row_groundings_row
                ON issue_review_claim_row_groundings(transform_id, request_id, row_ordinal);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_issue_review_claim_locations_file
                ON issue_review_claim_locations(transform_id, file_path, start_line, end_line);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_transform_iterations_latest ON transform_iterations(transform_id, iteration_id DESC);
                CREATE INDEX idx_transform_reviews_unconsumed ON transform_reviews(transform_id, consumed_by_iteration_id, source_iteration_id DESC);
                CREATE INDEX idx_transform_review_decisions_review ON transform_review_decisions(transform_id, source_iteration_id, decision, scope_kind);
                CREATE INDEX idx_transform_iteration_guidance_target ON transform_iteration_guidance(transform_id, iteration_id, target_id, ordinal);
                CREATE UNIQUE INDEX idx_transform_iteration_guidance_run ON transform_iteration_guidance(transform_id, iteration_id, source) WHERE source = 'run';
                CREATE UNIQUE INDEX idx_transform_iteration_guidance_review ON transform_iteration_guidance(transform_id, iteration_id, source, target_id, review_scope_kind, review_scope_key) WHERE source = 'review';
                CREATE INDEX idx_queue_items_claim ON queue_items(transform_id, iteration_id, item_kind, status, lease_expires_at, updated_at, item_id);
                CREATE INDEX idx_queue_items_target ON queue_items(transform_id, iteration_id, target_id, status);
                CREATE INDEX idx_target_execution_target ON target_execution_state(transform_id, target_id, updated_at);
                CREATE INDEX idx_target_execution_history_target ON target_execution_history(transform_id, target_id, execution_revision);
                CREATE INDEX idx_target_validations_target ON target_validations(transform_id, target_id, passed);
                CREATE INDEX idx_target_validations_status ON target_validations(transform_id, target_id, status, ordinal);
                CREATE INDEX idx_validations_target_latest ON validations(transform_id, target_id, completed_event_sequence DESC);
                CREATE INDEX idx_validations_target_validation ON validations(transform_id, target_id, validation_id, completed_event_sequence DESC);
                CREATE INDEX idx_validations_status ON validations(transform_id, status, completed_at);
                CREATE INDEX idx_changed_files_path ON changed_files(transform_id, path);
                CREATE INDEX idx_events_iteration ON events(transform_id, iteration_id, sequence);
                CREATE INDEX idx_events_target ON events(transform_id, target_id, sequence);
                CREATE INDEX idx_events_target_kind ON events(transform_id, target_id, kind, sequence);
                CREATE INDEX idx_events_kind ON events(transform_id, kind, sequence);
                CREATE INDEX idx_events_category ON events(transform_id, category, sequence);
                CREATE INDEX idx_events_severity ON events(transform_id, severity, sequence);
                CREATE INDEX idx_event_insights_latest ON event_insights(transform_id, iteration_id DESC);
                CREATE VIEW v_latest_transform_iterations AS
                    SELECT transform_id, MAX(iteration_id) AS iteration_id
                    FROM transform_iterations
                    GROUP BY transform_id;
                CREATE VIEW v_queue_summary AS
                    SELECT
                        qi.transform_id,
                        COUNT(*) AS total,
                        SUM(CASE WHEN qi.status = 'pending' THEN 1 ELSE 0 END) AS pending,
                        SUM(CASE WHEN qi.status = 'claimed' THEN 1 ELSE 0 END) AS claimed,
                        SUM(CASE WHEN qi.status = 'done' THEN 1 ELSE 0 END) AS done,
                        SUM(CASE WHEN qi.status = 'failed' THEN 1 ELSE 0 END) AS failed,
                        SUM(CASE WHEN qi.status = 'canceled' THEN 1 ELSE 0 END) AS canceled,
                        SUM(CASE WHEN qi.status = 'blocked' THEN 1 ELSE 0 END) AS blocked,
                        SUM(CASE WHEN qi.status = 'claimed' AND qi.lease_expires_at IS NOT NULL AND qi.lease_expires_at < strftime('%Y-%m-%dT%H:%M:%fZ', 'now') THEN 1 ELSE 0 END) AS stale
                    FROM queue_items qi
                    INNER JOIN v_latest_transform_iterations lr
                        ON lr.transform_id = qi.transform_id
                        AND lr.iteration_id = qi.iteration_id
                    GROUP BY qi.transform_id;
                """);
        }

        /// <summary>
        /// Creates the bounded current review summary and its review scope links.
        /// </summary>
        private static void CreateTransformReviewSummaryTables(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_summaries (
                    transform_id TEXT NOT NULL PRIMARY KEY,
                    source_iteration_id INTEGER NOT NULL,
                    review_revision TEXT NOT NULL,
                    findings_revision TEXT NOT NULL,
                    summary_text TEXT NOT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, source_iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    CHECK (source_iteration_id > 0),
                    CHECK (length(trim(review_revision)) > 0),
                    CHECK (length(trim(findings_revision)) > 0),
                    CHECK (length(trim(summary_text)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_summary_observations (
                    transform_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    attention INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (transform_id, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_summaries(transform_id) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(text)) > 0),
                    CHECK (attention IN (0, 1))
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_summary_observation_scopes (
                    transform_id TEXT NOT NULL,
                    observation_ordinal INTEGER NOT NULL,
                    scope_ordinal INTEGER NOT NULL,
                    scope_kind TEXT NOT NULL,
                    scope_key TEXT NOT NULL,
                    PRIMARY KEY (transform_id, observation_ordinal, scope_ordinal),
                    UNIQUE (transform_id, observation_ordinal, scope_kind, scope_key),
                    FOREIGN KEY (transform_id, observation_ordinal) REFERENCES transform_review_summary_observations(transform_id, ordinal) ON DELETE CASCADE,
                    CHECK (scope_ordinal > 0),
                    CHECK (scope_kind IN ('group', 'change', 'change-file', 'location', 'validation', 'validation-group', 'validation-target')),
                    CHECK (length(trim(scope_key)) > 0)
                );
                """);
        }

        /// <summary>
        /// Creates the normalized latest-published review snapshot used during a later running iteration.
        /// </summary>
        private static void CreateTransformReviewPublishedSnapshotTables(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_indexes (
                    transform_id TEXT NOT NULL PRIMARY KEY,
                    source_iteration_id INTEGER NOT NULL,
                    review_revision TEXT NOT NULL,
                    findings_revision TEXT NOT NULL,
                    last_event_sequence INTEGER NOT NULL,
                    review_status TEXT NOT NULL,
                    reason TEXT NULL,
                    changed_file_count INTEGER NOT NULL,
                    added_line_count INTEGER NOT NULL,
                    deleted_line_count INTEGER NOT NULL,
                    change_count INTEGER NOT NULL,
                    edit_count INTEGER NOT NULL,
                    file_count INTEGER NOT NULL,
                    published_at TEXT NOT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, source_iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    CHECK (source_iteration_id > 0),
                    CHECK (length(trim(review_revision)) > 0),
                    CHECK (length(trim(findings_revision)) > 0),
                    CHECK (length(trim(review_status)) > 0),
                    CHECK (last_event_sequence >= 0),
                    CHECK (changed_file_count >= 0),
                    CHECK (added_line_count >= 0),
                    CHECK (deleted_line_count >= 0),
                    CHECK (change_count >= 0),
                    CHECK (edit_count >= 0),
                    CHECK (file_count >= 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_groups (
                    transform_id TEXT NOT NULL,
                    group_key TEXT NOT NULL,
                    parent_group_key TEXT NULL,
                    sibling_ordinal INTEGER NOT NULL,
                    group_id TEXT NOT NULL,
                    label TEXT NOT NULL,
                    description TEXT NULL,
                    kind TEXT NOT NULL,
                    edit_count INTEGER NOT NULL,
                    file_count INTEGER NOT NULL,
                    location_count INTEGER NOT NULL,
                    added_line_count INTEGER NOT NULL,
                    deleted_line_count INTEGER NOT NULL,
                    next_action TEXT NOT NULL,
                    PRIMARY KEY (transform_id, group_key),
                    UNIQUE (transform_id, parent_group_key, sibling_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, parent_group_key) REFERENCES transform_review_published_groups(transform_id, group_key) ON DELETE CASCADE,
                    CHECK (sibling_ordinal > 0),
                    CHECK (length(trim(group_key)) > 0),
                    CHECK (length(trim(group_id)) > 0),
                    CHECK (length(trim(label)) > 0),
                    CHECK (length(trim(kind)) > 0),
                    CHECK (edit_count >= 0),
                    CHECK (file_count >= 0),
                    CHECK (location_count >= 0),
                    CHECK (added_line_count >= 0),
                    CHECK (deleted_line_count >= 0),
                    CHECK (length(trim(next_action)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_changes (
                    transform_id TEXT NOT NULL,
                    change_key TEXT NOT NULL,
                    group_key TEXT NOT NULL,
                    group_ordinal INTEGER NOT NULL,
                    edit_group_id TEXT NOT NULL,
                    shape_name TEXT NOT NULL,
                    removed TEXT NULL,
                    added TEXT NULL,
                    label TEXT NOT NULL,
                    rationale TEXT NULL,
                    is_unclassified INTEGER NOT NULL,
                    next_action TEXT NOT NULL,
                    PRIMARY KEY (transform_id, change_key),
                    UNIQUE (transform_id, group_key, group_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, group_key) REFERENCES transform_review_published_groups(transform_id, group_key) ON DELETE CASCADE,
                    CHECK (group_ordinal > 0),
                    CHECK (length(trim(change_key)) > 0),
                    CHECK (length(trim(edit_group_id)) > 0),
                    CHECK (length(trim(shape_name)) > 0),
                    CHECK (length(trim(label)) > 0),
                    CHECK (is_unclassified IN (0, 1)),
                    CHECK (length(trim(next_action)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_locations (
                    transform_id TEXT NOT NULL,
                    location_key TEXT NOT NULL,
                    change_key TEXT NOT NULL,
                    change_ordinal INTEGER NOT NULL,
                    edit_group_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    edit_key TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    hunk_index INTEGER NOT NULL,
                    old_start INTEGER NOT NULL,
                    old_count INTEGER NOT NULL,
                    new_start INTEGER NOT NULL,
                    new_count INTEGER NOT NULL,
                    next_action TEXT NOT NULL,
                    PRIMARY KEY (transform_id, location_key),
                    UNIQUE (transform_id, change_key, change_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, change_key) REFERENCES transform_review_published_changes(transform_id, change_key) ON DELETE CASCADE,
                    CHECK (change_ordinal > 0),
                    CHECK (length(trim(location_key)) > 0),
                    CHECK (length(trim(edit_group_id)) > 0),
                    CHECK (length(trim(target_id)) > 0),
                    CHECK (length(trim(edit_key)) > 0),
                    CHECK (length(trim(file_path)) > 0),
                    CHECK (hunk_index > 0),
                    CHECK (old_start >= 0),
                    CHECK (old_count >= 0),
                    CHECK (new_start >= 0),
                    CHECK (new_count >= 0),
                    CHECK (length(trim(next_action)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_issues (
                    transform_id TEXT NOT NULL,
                    issue_key TEXT NOT NULL,
                    change_key TEXT NOT NULL,
                    change_ordinal INTEGER NOT NULL,
                    location_key TEXT NOT NULL,
                    target_id TEXT NULL,
                    evidence_count INTEGER NOT NULL,
                    issue_id TEXT NOT NULL,
                    code TEXT NULL,
                    status TEXT NOT NULL,
                    PRIMARY KEY (transform_id, issue_key),
                    UNIQUE (transform_id, change_key, change_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, change_key) REFERENCES transform_review_published_changes(transform_id, change_key) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, location_key) REFERENCES transform_review_published_locations(transform_id, location_key) ON DELETE CASCADE,
                    CHECK (change_ordinal > 0),
                    CHECK (length(trim(issue_key)) > 0),
                    CHECK (evidence_count >= 0),
                    CHECK (length(trim(issue_id)) > 0),
                    CHECK (length(trim(status)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_patterns (
                    transform_id TEXT NOT NULL,
                    pattern_key TEXT NOT NULL,
                    change_key TEXT NOT NULL,
                    change_ordinal INTEGER NOT NULL,
                    location_key TEXT NOT NULL,
                    target_id TEXT NULL,
                    evidence_count INTEGER NOT NULL,
                    pattern_id TEXT NOT NULL,
                    title TEXT NULL,
                    description TEXT NULL,
                    role TEXT NOT NULL,
                    status TEXT NOT NULL,
                    PRIMARY KEY (transform_id, pattern_key),
                    UNIQUE (transform_id, change_key, change_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, change_key) REFERENCES transform_review_published_changes(transform_id, change_key) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, location_key) REFERENCES transform_review_published_locations(transform_id, location_key) ON DELETE CASCADE,
                    CHECK (change_ordinal > 0),
                    CHECK (length(trim(pattern_key)) > 0),
                    CHECK (evidence_count >= 0),
                    CHECK (length(trim(pattern_id)) > 0),
                    CHECK (length(trim(role)) > 0),
                    CHECK (length(trim(status)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_regions (
                    transform_id TEXT NOT NULL,
                    region_key TEXT NOT NULL,
                    change_key TEXT NOT NULL,
                    change_ordinal INTEGER NOT NULL,
                    location_key TEXT NOT NULL,
                    hunk_index INTEGER NOT NULL,
                    added_line_count INTEGER NOT NULL,
                    deleted_line_count INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, region_key),
                    UNIQUE (transform_id, change_key, change_ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, change_key) REFERENCES transform_review_published_changes(transform_id, change_key) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, location_key) REFERENCES transform_review_published_locations(transform_id, location_key) ON DELETE CASCADE,
                    CHECK (change_ordinal > 0),
                    CHECK (length(trim(region_key)) > 0),
                    CHECK (hunk_index > 0),
                    CHECK (added_line_count >= 0),
                    CHECK (deleted_line_count >= 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_validations (
                    transform_id TEXT NOT NULL,
                    validation_scope_key TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    validation_id TEXT NOT NULL,
                    description TEXT NULL,
                    failed_target_count INTEGER NOT NULL,
                    missing_target_count INTEGER NOT NULL,
                    direct_status TEXT NULL,
                    direct_exit_code INTEGER NULL,
                    direct_search_text TEXT NULL,
                    PRIMARY KEY (transform_id, validation_scope_key),
                    UNIQUE (transform_id, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(validation_scope_key)) > 0),
                    CHECK (length(trim(validation_id)) > 0),
                    CHECK (failed_target_count >= 0),
                    CHECK (missing_target_count >= 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_validation_groups (
                    transform_id TEXT NOT NULL,
                    group_scope_key TEXT NOT NULL,
                    validation_scope_key TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    label TEXT NOT NULL,
                    description TEXT NULL,
                    status TEXT NOT NULL,
                    exit_code INTEGER NULL,
                    target_count INTEGER NOT NULL,
                    failed_target_count INTEGER NOT NULL,
                    missing_target_count INTEGER NOT NULL,
                    search_text TEXT NULL,
                    PRIMARY KEY (transform_id, group_scope_key),
                    UNIQUE (transform_id, validation_scope_key, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, validation_scope_key) REFERENCES transform_review_published_validations(transform_id, validation_scope_key) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(group_scope_key)) > 0),
                    CHECK (length(trim(label)) > 0),
                    CHECK (length(trim(status)) > 0),
                    CHECK (target_count >= 0),
                    CHECK (failed_target_count >= 0),
                    CHECK (missing_target_count >= 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_validation_targets (
                    transform_id TEXT NOT NULL,
                    validation_scope_key TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    group_scope_key TEXT NULL,
                    scope_key TEXT NOT NULL,
                    status TEXT NOT NULL,
                    contract_command TEXT NULL,
                    executed_command TEXT NULL,
                    exit_code INTEGER NULL,
                    output_path TEXT NULL,
                    output_unavailable INTEGER NOT NULL,
                    content_revision TEXT NOT NULL,
                    PRIMARY KEY (transform_id, validation_scope_key, target_id),
                    UNIQUE (transform_id, validation_scope_key, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, validation_scope_key) REFERENCES transform_review_published_validations(transform_id, validation_scope_key) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, group_scope_key) REFERENCES transform_review_published_validation_groups(transform_id, group_scope_key) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(target_id)) > 0),
                    CHECK (length(trim(scope_key)) > 0),
                    CHECK (length(trim(status)) > 0),
                    CHECK (output_unavailable IN (0, 1)),
                    CHECK (length(trim(content_revision)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_summaries (
                    transform_id TEXT NOT NULL PRIMARY KEY,
                    source_iteration_id INTEGER NOT NULL,
                    review_revision TEXT NOT NULL,
                    findings_revision TEXT NOT NULL,
                    summary_text TEXT NOT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_indexes(transform_id) ON DELETE CASCADE,
                    CHECK (source_iteration_id > 0),
                    CHECK (length(trim(review_revision)) > 0),
                    CHECK (length(trim(findings_revision)) > 0),
                    CHECK (length(trim(summary_text)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_summary_observations (
                    transform_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    attention INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, ordinal),
                    FOREIGN KEY (transform_id) REFERENCES transform_review_published_summaries(transform_id) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(text)) > 0),
                    CHECK (attention IN (0, 1))
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE transform_review_published_summary_observation_scopes (
                    transform_id TEXT NOT NULL,
                    observation_ordinal INTEGER NOT NULL,
                    scope_ordinal INTEGER NOT NULL,
                    scope_kind TEXT NOT NULL,
                    scope_key TEXT NOT NULL,
                    PRIMARY KEY (transform_id, observation_ordinal, scope_ordinal),
                    UNIQUE (transform_id, observation_ordinal, scope_kind, scope_key),
                    FOREIGN KEY (transform_id, observation_ordinal) REFERENCES transform_review_published_summary_observations(transform_id, ordinal) ON DELETE CASCADE,
                    CHECK (scope_ordinal > 0),
                    CHECK (scope_kind IN ('group', 'change', 'change-file', 'location', 'validation', 'validation-group', 'validation-target')),
                    CHECK (length(trim(scope_key)) > 0)
                );
                """);
        }

        /// <summary>
        /// Creates durable review decisions with code-review and validation-finding scopes.
        /// </summary>
        private static void CreateTransformReviewDecisionsTable(
            SqliteConnection connection,
            SqliteTransaction transaction = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE transform_review_decisions (
                    transform_id TEXT NOT NULL,
                    source_iteration_id INTEGER NOT NULL,
                    scope_kind TEXT NOT NULL,
                    scope_key TEXT NOT NULL,
                    scope_revision TEXT NULL,
                    decision TEXT NOT NULL,
                    feedback TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, source_iteration_id, scope_kind, scope_key),
                    FOREIGN KEY (transform_id, source_iteration_id) REFERENCES transform_reviews(transform_id, source_iteration_id) ON DELETE CASCADE,
                    CHECK (scope_kind IN ('group', 'change', 'location', 'validation', 'validation-group', 'validation-target')),
                    CHECK (decision IN ('approved', 'changes-requested')),
                    CHECK (length(trim(scope_key)) > 0),
                    CHECK (
                        (decision = 'approved'
                            AND scope_kind IN ('group', 'change', 'location')
                            AND scope_revision IS NOT NULL
                            AND length(trim(scope_revision)) > 0
                            AND feedback IS NULL)
                        OR (decision = 'changes-requested'
                            AND feedback IS NOT NULL
                            AND length(trim(feedback)) > 0
                            AND (
                                scope_kind IN ('group', 'change', 'location', 'validation', 'validation-group', 'validation-target')
                                AND scope_revision IS NOT NULL
                                AND length(trim(scope_revision)) > 0
                            ))
                    )
                );
                """;
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Creates durable run and review guidance with every supported review scope.
        /// </summary>
        private static void CreateTransformIterationGuidanceTable(
            SqliteConnection connection,
            SqliteTransaction transaction = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE transform_iteration_guidance (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    ordinal INTEGER NOT NULL,
                    source TEXT NOT NULL,
                    target_id TEXT NULL,
                    content TEXT NOT NULL,
                    review_context TEXT NULL,
                    source_iteration_id INTEGER NULL,
                    review_revision TEXT NULL,
                    review_scope_kind TEXT NULL,
                    review_scope_key TEXT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, ordinal),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE RESTRICT,
                    FOREIGN KEY (transform_id, source_iteration_id, review_revision) REFERENCES transform_reviews(transform_id, source_iteration_id, review_revision) ON DELETE RESTRICT,
                    CHECK (ordinal > 0),
                    CHECK (source IN ('run', 'review')),
                    CHECK (length(trim(content)) > 0),
                    CHECK (
                        (
                            source = 'run'
                            AND target_id IS NULL
                            AND review_context IS NULL
                            AND source_iteration_id IS NULL
                            AND review_revision IS NULL
                            AND review_scope_kind IS NULL
                            AND review_scope_key IS NULL
                        )
                        OR (
                            source = 'review'
                            AND target_id IS NOT NULL
                            AND review_context IS NOT NULL
                            AND length(trim(review_context)) > 0
                            AND source_iteration_id IS NOT NULL
                            AND review_revision IS NOT NULL
                            AND review_scope_kind IN ('group', 'change', 'location', 'validation', 'validation-group', 'validation-target')
                            AND review_scope_key IS NOT NULL
                        )
                    )
                );
                """;
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Creates immutable, iteration-owned refinement inputs.
        /// </summary>
        private static void CreateReviewRefinementInputSchema(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE review_refinement_inputs (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    analysis_context TEXT NULL,
                    instructions TEXT NULL,
                    include_grouping INTEGER NOT NULL,
                    include_observations INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES transform_iterations(transform_id, iteration_id) ON DELETE CASCADE,
                    CHECK (include_grouping IN (0, 1)),
                    CHECK (include_observations IN (0, 1))
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE review_refinement_targets (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    scope TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    target_id TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, scope, target_id),
                    UNIQUE (transform_id, iteration_id, scope, ordinal),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES review_refinement_inputs(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE RESTRICT,
                    CHECK (scope IN ('selected', 'review')),
                    CHECK (ordinal > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE review_refinement_groups (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    parent_id TEXT NULL,
                    label TEXT NOT NULL,
                    description TEXT NULL,
                    PRIMARY KEY (transform_id, iteration_id, id),
                    UNIQUE (transform_id, iteration_id, ordinal),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES review_refinement_inputs(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, iteration_id, parent_id) REFERENCES review_refinement_groups(transform_id, iteration_id, id),
                    CHECK (ordinal > 0),
                    CHECK (id LIKE 'semantic-group:%'),
                    CHECK (parent_id IS NULL OR parent_id <> id),
                    CHECK (length(trim(label)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE review_refinement_memberships (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    edit_group_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    input_hash TEXT NOT NULL,
                    semantic_group_id TEXT NOT NULL,
                    change_label TEXT NOT NULL,
                    rationale TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, edit_group_id),
                    UNIQUE (transform_id, iteration_id, ordinal),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES review_refinement_inputs(transform_id, iteration_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, iteration_id, semantic_group_id) REFERENCES review_refinement_groups(transform_id, iteration_id, id),
                    CHECK (ordinal > 0),
                    CHECK (length(trim(edit_group_id)) > 0),
                    CHECK (length(trim(input_hash)) > 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE review_refinement_observations (
                    transform_id TEXT NOT NULL,
                    iteration_id INTEGER NOT NULL,
                    ordinal INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    PRIMARY KEY (transform_id, iteration_id, ordinal),
                    FOREIGN KEY (transform_id, iteration_id) REFERENCES review_refinement_inputs(transform_id, iteration_id) ON DELETE CASCADE,
                    CHECK (ordinal > 0),
                    CHECK (length(trim(text)) > 0)
                );
                """);
        }

        /// <summary>
        /// Loads the root state row using the caller's transaction.
        /// </summary>
        private static TransformState LoadRootState(SqliteConnection connection, SqliteTransaction transaction = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT id, name, status, created_at, updated_at
                FROM transforms
                LIMIT 1;
                """;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                return null;
            }
            var transformId = reader.GetString(0);
            return new TransformState {
                Id = transformId,
                Name = reader.IsDBNull(1) ? transformId : reader.GetString(1),
                Status = Enum.TryParse<TransformLifecycleStatus>(reader.IsDBNull(2) ? null : reader.GetString(2), out var status)
                    ? status
                    : TransformLifecycleStatus.Pending,
                CreatedAt = ReadDateTime(reader, 3) ?? DateTime.MinValue,
                UpdatedAt = ReadDateTime(reader, 4) ?? DateTime.MinValue,
                QueueState = LoadQueueState(connection, transaction, transformId),
                TargetStatus = LoadTargetStatusIndex(connection, transaction)
            };
        }

        /// <summary>
        /// Inserts or updates the root transform row.
        /// </summary>
        private static void UpsertTransform(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformState state)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transforms (
                    id,
                    name,
                    status,
                    created_at,
                    updated_at,
                    contract_revision,
                    root_revision,
                    queue_revision,
                    target_index_revision)
                VALUES (
                    $id,
                    $name,
                    $status,
                    $created_at,
                    $updated_at,
                    0,
                    1,
                    $queue_revision,
                    1)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    status = excluded.status,
                    created_at = excluded.created_at,
                    updated_at = excluded.updated_at,
                    root_revision = transforms.root_revision + 1,
                    queue_revision = excluded.queue_revision,
                    target_index_revision = transforms.target_index_revision + 1;
                """;
            AddParameter(command, "$id", state.Id ?? transform.Id);
            AddParameter(command, "$name", state.Name ?? transform.Name);
            AddParameter(command, "$status", state.Status.ToString());
            AddParameter(command, "$created_at", state.CreatedAt);
            AddParameter(command, "$updated_at", state.UpdatedAt);
            AddParameter(command, "$queue_revision", state.QueueState?.StateVersion ?? 0);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Returns whether a transform-scoped table has any rows.
        /// </summary>
        private static bool HasRows(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string tableName,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT 1 FROM {tableName} WHERE transform_id = $transform_id LIMIT 1;";
            AddParameter(command, "$transform_id", transformId);
            return command.ExecuteScalar() is not null;
        }

        /// <summary>
        /// Acquires the DB writer lock before reading mutable queue state.
        /// </summary>
        private static void AcquireTransformWriteLock(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            ExecuteWithBusyRetry(
                () => {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "UPDATE transforms SET updated_at = updated_at WHERE id = $transform_id";
                    AddParameter(command, "$transform_id", transformId);
                    command.ExecuteNonQuery();
                },
                $"acquire write lock for transform `{transformId}`");
        }

        /// <summary>
        /// Deletes all rows for one transform target from one table.
        /// </summary>
        private static void DeleteRowsForTarget(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string tableName,
            string transformId,
            string targetId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {tableName} WHERE transform_id = $transform_id AND target_id = $target_id";
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Opens a configured SQLite connection for this database.
        /// </summary>
        private SqliteConnection OpenConnection(bool validateSchema = true)
        {
            if (readOnly) {
                if (!File.Exists(databasePath)) {
                    throw new FileNotFoundException($"Transform database `{databasePath}` was not found.", databasePath);
                }
            }
            else {
                var dir = Path.GetDirectoryName(databasePath);
                if (!string.IsNullOrWhiteSpace(dir)) {
                    Directory.CreateDirectory(dir);
                }
            }
            var builder = new SqliteConnectionStringBuilder {
                DataSource = databasePath,
                Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
            };
            var connection = new SqliteConnection(builder.ToString());
            try {
                connection.Open();
                ExecuteNonQuery(connection, "PRAGMA foreign_keys=ON;");
                ExecuteNonQuery(connection, "PRAGMA busy_timeout=5000;");
                if (validateSchema) {
                    ValidateSchema(connection);
                }
                return connection;
            }
            catch {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Releases pooled SQLite connections before filesystem operations that delete database files.
        /// </summary>
        internal static void ClearConnectionPools()
        {
            SqliteConnection.ClearAllPools();
            validationStates.Clear();
        }

        /// <summary>
        /// Starts a read-only snapshot transaction on a connection without requiring every command to carry a transaction object.
        /// </summary>
        private ReadSnapshot BeginReadSnapshot(SqliteConnection connection)
        {
            if (ReferenceEquals(connection, readSnapshotConnection)) {
                return new ReadSnapshot(connection, ownsTransaction: false);
            }
            ExecuteWithBusyRetry(
                () => ExecuteNonQuery(connection, "BEGIN DEFERRED TRANSACTION;"),
                "begin read snapshot");
            return new ReadSnapshot(connection, ownsTransaction: true);
        }

        /// <summary>
        /// Borrows the active read snapshot connection or owns a new connection.
        /// </summary>
        private ConnectionLease OpenConnectionLease() =>
            readSnapshotConnection is null
                ? new ConnectionLease(OpenConnection(), ownsConnection: true)
                : new ConnectionLease(readSnapshotConnection, ownsConnection: false);

        /// <summary>
        /// Owns or borrows one SQLite connection.
        /// </summary>
        private sealed class ConnectionLease : IDisposable
        {
            /// <summary>
            /// Whether disposal must close the leased connection.
            /// </summary>
            private readonly bool ownsConnection;

            /// <summary>
            /// Creates an owned or borrowed connection lease.
            /// </summary>
            internal ConnectionLease(SqliteConnection connection, bool ownsConnection)
            {
                Connection = connection;
                this.ownsConnection = ownsConnection;
            }

            /// <summary>
            /// SQLite connection available for the lease lifetime.
            /// </summary>
            internal SqliteConnection Connection { get; }

            /// <inheritdoc />
            public void Dispose()
            {
                if (ownsConnection) {
                    Connection.Dispose();
                }
            }
        }

        /// <summary>
        /// Runs a DB operation with bounded retry for busy/locked results.
        /// </summary>
        private static void ExecuteWithBusyRetry(Action operation, string description)
        {
            for (var attempt = 0; ; attempt++) {
                try {
                    operation();
                    return;
                }
                catch (SqliteException ex) when (IsDatabaseBusy(ex) && attempt < BusyRetryDelays.Length) {
                    Thread.Sleep(ApplyJitter(BusyRetryDelays[attempt], attempt));
                }
                catch (SqliteException ex) when (IsDatabaseBusy(ex)) {
                    throw new InvalidOperationException(
                        $"Transform database is busy while trying to {description}. Retry the operation after active workers finish.",
                        ex);
                }
            }
        }

        /// <summary>
        /// Returns whether a database exception reports busy/locked contention.
        /// </summary>
        private static bool IsDatabaseBusy(SqliteException ex) =>
            ex.SqliteErrorCode is DatabaseBusyCode or DatabaseLockedCode;

        /// <summary>
        /// Returns whether a database exception reports an integrity constraint failure.
        /// </summary>
        private static bool IsDatabaseConstraint(SqliteException ex) =>
            ex.SqliteErrorCode is DatabaseConstraintCode;

        /// <summary>
        /// Applies small deterministic jitter so concurrent workers do not retry in lockstep.
        /// </summary>
        private static TimeSpan ApplyJitter(TimeSpan delay, int attempt)
        {
            var jitterMs = Environment.TickCount64 % (11 + attempt * 7);
            return delay + TimeSpan.FromMilliseconds(jitterMs);
        }

        /// <summary>
        /// Owns a read snapshot transaction and rolls back on unsuccessful read scopes.
        /// </summary>
        private sealed class ReadSnapshot : IDisposable
        {
            /// <summary>
            /// Connection whose read transaction is owned by this scope.
            /// </summary>
            private readonly SqliteConnection connection;

            /// <summary>
            /// Whether this scope owns the SQLite transaction.
            /// </summary>
            private readonly bool ownsTransaction;

            /// <summary>
            /// Whether the read transaction was successfully committed.
            /// </summary>
            private bool committed;

            /// <summary>
            /// Whether the transaction scope has already been closed.
            /// </summary>
            private bool disposed;

            /// <summary>
            /// Initializes a new read snapshot scope over an existing connection.
            /// </summary>
            internal ReadSnapshot(SqliteConnection connection, bool ownsTransaction)
            {
                this.connection = connection;
                this.ownsTransaction = ownsTransaction;
            }

            /// <summary>
            /// Commits a successful read transaction with bounded busy/locked retry.
            /// </summary>
            internal void Commit()
            {
                if (disposed) return;
                if (!ownsTransaction) {
                    committed = true;
                    disposed = true;
                    return;
                }
                try {
                    ExecuteWithBusyRetry(
                        () => ExecuteNonQuery(connection, "COMMIT;"),
                        "commit read snapshot");
                    committed = true;
                    disposed = true;
                }
                catch (SqliteException ex) {
                    HandleCommitFailure(ex);
                    throw;
                }
                catch (InvalidOperationException ex) {
                    HandleCommitFailure(ex);
                    throw;
                }
            }

            /// <summary>
            /// Rolls back after a failed commit while preserving the commit failure if rollback also fails.
            /// </summary>
            private void HandleCommitFailure(Exception commitException)
            {
                try {
                    Rollback("roll back read snapshot after failed commit");
                }
                catch (SqliteException rollbackEx) {
                    disposed = true;
                    throw new InvalidOperationException(
                        "Failed to commit read snapshot, and rollback also failed.",
                        new AggregateException(commitException, rollbackEx));
                }
                catch (InvalidOperationException rollbackEx) {
                    disposed = true;
                    throw new InvalidOperationException(
                        "Failed to commit read snapshot, and rollback also failed.",
                        new AggregateException(commitException, rollbackEx));
                }
                disposed = true;
            }

            /// <summary>
            /// Rolls back the current read transaction using the same bounded contention retry as begin/commit.
            /// </summary>
            private void Rollback(string description) =>
                ExecuteWithBusyRetry(
                    () => ExecuteNonQuery(connection, "ROLLBACK;"),
                    description);

            /// <summary>
            /// Rolls back unfinished read scopes without hiding the original read failure during stack unwinding.
            /// </summary>
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (committed || !ownsTransaction) return;
                try {
                    Rollback("roll back abandoned read snapshot");
                }
                catch (SqliteException) {
                    // Preserve the exception that caused the read scope to unwind.
                }
                catch (InvalidOperationException) {
                    // Preserve the exception that caused the read scope to unwind.
                }
            }
        }

        /// <summary>
        /// Deletes SQLite sidecar files that may remain from WAL mode.
        /// </summary>
        private static void DeleteSqliteSidecars(string databasePath)
        {
            foreach (var path in new[] {
                databasePath + "-wal",
                databasePath + "-shm"
            }) {
                if (File.Exists(path)) {
                    File.Delete(path);
                }
            }
        }

        /// <summary>
        /// Validates the database schema version and integrity before use.
        /// </summary>
        private void ValidateSchema(
            SqliteConnection connection,
            bool forceValidation = false)
        {
            var state = GetValidationState();
            lock (state.SyncRoot) {
                if (forceValidation) state.Reset();
                try {
                    StorageUtils.ValidateStorageMetadata(connection, databasePath, "Transform");
                    ValidateStructuralSchema(connection, state, forceValidation);
                    ValidateIntegrity(connection, state, forceValidation);
                }
                catch (SqliteException ex) {
                    if (forceValidation) state.Reset();
                    throw new InvalidDataException(
                        $"Transform database `{databasePath}` could not be validated as Compose storage version `{StorageUtils.Version}`. " +
                        "Recreate the transform before using it.",
                        ex);
                }
                catch {
                    if (forceValidation) state.Reset();
                    throw;
                }
            }
        }

        /// <summary>
        /// Validates foreign-key and transform-root integrity once per process and schema version.
        /// </summary>
        private void ValidateIntegrity(
            SqliteConnection connection,
            ValidationState state,
            bool forceValidation)
        {
            var schemaVersion = ReadSchemaVersion(connection);
            if (!forceValidation && state.IntegrityVersion == schemaVersion) {
                return;
            }
            ValidateForeignKeyIntegrity(connection);
            ValidateSingletonTransform(connection);
            var currentVersion = ReadSchemaVersion(connection);
            if (currentVersion != schemaVersion) {
                throw new InvalidOperationException(
                    $"Transform database `{databasePath}` changed schema while its integrity was being validated.");
            }
            state.IntegrityVersion = currentVersion;
        }

        /// <summary>
        /// Rejects relational rows that violate declared foreign keys.
        /// </summary>
        private void ValidateForeignKeyIntegrity(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM pragma_foreign_key_check LIMIT 1;";
            using var reader = command.ExecuteReader();
            if (reader.Read()) {
                throw new InvalidDataException(
                    $"Transform database `{databasePath}` failed foreign key integrity checks. " +
                    "Recreate the transform before using it.");
            }
        }

        /// <summary>
        /// Validates only storage metadata and required schema shape for cheap compatibility probes.
        /// </summary>
        private void ValidateStorageSchemaCompatibility(
            SqliteConnection connection,
            bool forceStructuralValidation = false)
        {
            var state = GetValidationState();
            lock (state.SyncRoot) {
                if (forceStructuralValidation) state.SchemaVersion = null;
                try {
                    StorageUtils.ValidateStorageMetadata(connection, databasePath, "Transform");
                    ValidateStructuralSchema(connection, state, forceStructuralValidation);
                }
                catch (SqliteException ex) {
                    if (forceStructuralValidation) state.SchemaVersion = null;
                    throw new InvalidDataException(
                        $"Transform database `{databasePath}` could not be validated as Compose storage version `{StorageUtils.Version}`. " +
                        "Recreate the transform before using it.",
                        ex);
                }
                catch {
                    if (forceStructuralValidation) state.SchemaVersion = null;
                    throw;
                }
            }
        }

        /// <summary>
        /// Validates structural schema once per SQLite schema version and database path.
        /// </summary>
        private void ValidateStructuralSchema(
            SqliteConnection connection,
            ValidationState state,
            bool forceStructuralValidation)
        {
            var schemaVersion = ReadSchemaVersion(connection);
            if (!forceStructuralValidation && state.SchemaVersion == schemaVersion) {
                return;
            }
            ValidateRequiredSchemaShape(connection);
            var currentVersion = ReadSchemaVersion(connection);
            if (currentVersion != schemaVersion) {
                throw new InvalidOperationException(
                    $"Transform database `{databasePath}` changed schema while it was being validated.");
            }
            state.SchemaVersion = currentVersion;
        }

        /// <summary>
        /// Reads SQLite's monotonically changing structural schema cookie.
        /// </summary>
        private static long ReadSchemaVersion(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA schema_version;";
            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>
        /// Returns stable process-local validation state for one database path.
        /// </summary>
        private ValidationState GetValidationState()
        {
            TrimValidationCache();
            return validationStates.GetOrAdd(databasePath, static _ => new ValidationState());
        }

        /// <summary>
        /// Removes cached validation before recreating one database path.
        /// </summary>
        private static void InvalidateValidation(string databasePath)
        {
            if (!validationStates.TryGetValue(databasePath, out var state)) return;
            lock (state.SyncRoot) {
                state.Reset();
            }
        }

        /// <summary>
        /// Bounds process-lifetime validation state; eviction only causes later full revalidation.
        /// </summary>
        private static void TrimValidationCache()
        {
            if (validationStates.Count <= ValidationCacheLimit) return;
            lock (validationCacheLock) {
                if (validationStates.Count <= ValidationCacheLimit) return;
                validationStates.Clear();
            }
        }

        /// <summary>
        /// Builds the expected schema manifest from a fresh in-memory database.
        /// </summary>
        private static SchemaMeta BuildReferenceSchema()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            InstallSchema(connection);
            return ReadSchemaManifest(connection);
        }

        /// <summary>
        /// Reads a normalized semantic schema manifest from an open connection.
        /// </summary>
        private static SchemaMeta ReadSchemaManifest(SqliteConnection connection)
        {
            var tableNames = new List<string>();
            using (var cmd = connection.CreateCommand()) {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name COLLATE NOCASE;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) {
                    tableNames.Add(reader.GetString(0));
                }
            }
            var tables = new Dictionary<string, TableMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var tableName in tableNames) {
                tables[tableName] = ReadTableMeta(connection, tableName);
            }
            return new SchemaMeta(
                tables,
                ReadObjectSqlList(connection, "view"),
                ReadObjectSqlList(connection, "trigger"));
        }

        /// <summary>
        /// Reads columns, foreign keys, and indexes for one table.
        /// </summary>
        private static TableMeta ReadTableMeta(SqliteConnection connection, string tableName)
        {
            string normalizedSql;
            using (var cmd = connection.CreateCommand()) {
                cmd.CommandText = """
                    SELECT sql
                    FROM sqlite_master
                    WHERE type = 'table'
                      AND name = $name;
                    """;
                AddParameter(cmd, "$name", tableName);
                normalizedSql = NormalizeSchemaSql(cmd.ExecuteScalar()?.ToString());
            }
            var columns = new Dictionary<string, ColumnMeta>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = connection.CreateCommand()) {
                cmd.CommandText = $"PRAGMA table_xinfo({QuoteSqlIdentifier(tableName)});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) {
                    var name = reader.GetString(1);
                    columns[name] = new ColumnMeta(
                        name,
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        reader.GetInt32(3) != 0,
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.GetInt32(5),
                        reader.GetInt32(6));
                }
            }
            var fks = new List<ForeignKeyMeta>();
            using (var cmd = connection.CreateCommand()) {
                cmd.CommandText = $"PRAGMA foreign_key_list({QuoteSqlIdentifier(tableName)});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) {
                    fks.Add(new ForeignKeyMeta(
                        reader.GetInt32(0),
                        reader.GetInt32(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.GetString(5),
                        reader.GetString(6),
                        reader.GetString(7)));
                }
            }
            var indexEntries = new List<(string Name, bool Unique, string Origin, bool Partial)>();
            using (var cmd = connection.CreateCommand()) {
                cmd.CommandText = $"PRAGMA index_list({QuoteSqlIdentifier(tableName)});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) {
                    indexEntries.Add((reader.GetString(1), reader.GetInt32(2) != 0, reader.GetString(3), reader.GetInt32(4) != 0));
                }
            }
            var indexes = new List<IndexMeta>();
            foreach (var (idxName, unique, origin, partial) in indexEntries) {
                var idxCols = new List<IndexColumnMeta>();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"PRAGMA index_xinfo({QuoteSqlIdentifier(idxName)});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) {
                    idxCols.Add(new IndexColumnMeta(
                        reader.GetInt32(0),
                        reader.GetInt32(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.GetInt32(3) != 0,
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.GetInt32(5) != 0));
                }
                indexes.Add(new IndexMeta(idxName, unique, origin, partial, idxCols));
            }
            indexes.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return new TableMeta(tableName, normalizedSql, columns, fks, indexes);
        }

        /// <summary>
        /// Reads and whitespace-normalizes view or trigger definitions.
        /// </summary>
        private static IReadOnlyList<ViewOrTriggerMeta> ReadObjectSqlList(SqliteConnection connection, string objectType)
        {
            var list = new List<ViewOrTriggerMeta>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type=$type AND name NOT LIKE 'sqlite_%' ORDER BY name COLLATE NOCASE;";
            AddParameter(cmd, "$type", objectType);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) {
                var sql = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                list.Add(new ViewOrTriggerMeta(
                    reader.GetString(0),
                    NormalizeSchemaSql(sql)));
            }
            return list;
        }

        /// <summary>
        /// Normalizes authored schema SQL while preserving all structural constraints.
        /// </summary>
        private static string NormalizeSchemaSql(string sql) =>
            string.Join(" ", (sql ?? string.Empty).Split(
                Array.Empty<char>(),
                StringSplitOptions.RemoveEmptyEntries));

        /// <summary>
        /// Compares the opened DB schema manifest exactly to the reference and throws on first difference.
        /// </summary>
        private void ValidateRequiredSchemaShape(SqliteConnection connection)
        {
            var reference = referenceSchema.Value;
            var actual = ReadSchemaManifest(connection);
            foreach (var (tableName, refTable) in reference.Tables.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)) {
                if (!actual.Tables.TryGetValue(tableName, out var actualTable)) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath, $"Missing required table `{tableName}`.");
                }
                var missing = refTable.Columns.Keys
                    .Where(col => !actualTable.Columns.ContainsKey(col))
                    .OrderBy(col => col, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (missing.Count > 0) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                        $"Table `{tableName}` is missing required column(s): {string.Join(", ", missing.Select(c => $"`{c}`"))}.");
                }
                var unexpected = actualTable.Columns.Keys
                    .Where(col => !refTable.Columns.ContainsKey(col))
                    .OrderBy(col => col, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (unexpected.Count > 0) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                        $"Table `{tableName}` contains unexpected column(s): {string.Join(", ", unexpected.Select(c => $"`{c}`"))}.");
                }
                foreach (var (colName, refCol) in refTable.Columns) {
                    if (refCol != actualTable.Columns[colName]) {
                        throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                            $"Column `{tableName}.{colName}` has incompatible definition.");
                    }
                }
                var sortedRefFks = refTable.ForeignKeys.OrderBy(f => f.Id).ThenBy(f => f.Seq).ToList();
                var sortedActualFks = actualTable.ForeignKeys.OrderBy(f => f.Id).ThenBy(f => f.Seq).ToList();
                if (!sortedRefFks.SequenceEqual(sortedActualFks)) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                        $"Table `{tableName}` has incompatible foreign key constraints.");
                }
                var refIdxByName = refTable.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
                var actualIdxByName = actualTable.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var idxName in refIdxByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) {
                    if (!actualIdxByName.TryGetValue(idxName, out var actualIdx)) {
                        throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                            $"Table `{tableName}` is missing index `{idxName}`.");
                    }
                    var refIdx = refIdxByName[idxName];
                    if (refIdx.Unique != actualIdx.Unique || refIdx.Origin != actualIdx.Origin || refIdx.Partial != actualIdx.Partial
                        || !refIdx.Columns.SequenceEqual(actualIdx.Columns)) {
                        throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                            $"Table `{tableName}` has incompatible index `{idxName}`.");
                    }
                }
                foreach (var idxName in actualIdxByName.Keys.Where(k => !refIdxByName.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath,
                        $"Table `{tableName}` contains unexpected index `{idxName}`.");
                }
                if (!string.Equals(refTable.NormalizedSql, actualTable.NormalizedSql, StringComparison.Ordinal)) {
                    throw new TransformDatabaseSchemaIncompatibleException(
                        databasePath,
                        $"Table `{tableName}` has incompatible definition.");
                }
            }
            foreach (var tableName in actual.Tables.Keys.Where(k => !reference.Tables.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) {
                throw new TransformDatabaseSchemaIncompatibleException(databasePath, $"Unexpected table `{tableName}`.");
            }
            CompareNamedSqlObjects(reference.Views, actual.Views, "view");
            CompareNamedSqlObjects(reference.Triggers, actual.Triggers, "trigger");
        }

        /// <summary>
        /// Compares named view or trigger definitions.
        /// </summary>
        private void CompareNamedSqlObjects(
            IReadOnlyList<ViewOrTriggerMeta> refObjects,
            IReadOnlyList<ViewOrTriggerMeta> actualObjects,
            string kind)
        {
            var refByName = refObjects.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
            var actualByName = actualObjects.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var name in refByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) {
                if (!actualByName.TryGetValue(name, out var actualObj)) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath, $"Missing required {kind} `{name}`.");
                }
                if (refByName[name].NormalizedSql != actualObj.NormalizedSql) {
                    throw new TransformDatabaseSchemaIncompatibleException(databasePath, $"{kind} `{name}` has incompatible definition.");
                }
            }
            foreach (var name in actualByName.Keys.Where(k => !refByName.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) {
                throw new TransformDatabaseSchemaIncompatibleException(databasePath, $"Unexpected {kind} `{name}`.");
            }
        }

        /// <summary>
        /// Quotes a validated SQLite identifier.
        /// </summary>
        private static string QuoteSqlIdentifier(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier) || identifier.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '_'))) {
                throw new ArgumentException("Invalid SQLite identifier.", nameof(identifier));
            }
            return $"\"{identifier}\"";
        }

        /// <summary>
        /// Validates that a transform-local database contains at most one transform root row and no cross-root rows.
        /// </summary>
        private void ValidateSingletonTransform(SqliteConnection connection)
        {
            var transformIds = new List<string>();
            using (var command = connection.CreateCommand()) {
                command.CommandText = "SELECT id FROM transforms ORDER BY id COLLATE NOCASE;";
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    transformIds.Add(reader.GetString(0));
                }
            }
            if (transformIds.Count > 1) {
                throw new InvalidDataException(
                    $"Transform database `{databasePath}` contains multiple root transform rows. " +
                    "A transform database must contain exactly one transform root.");
            }
            if (transformIds.Count == 0) {
                return;
            }
            string transformId = transformIds[0];
            string[] scopedTables = [
                "contracts",
                "targets",
                "transform_iterations",
                "transform_reviews",
                "transform_review_decisions",
                "transform_review_summaries",
                "transform_review_summary_observations",
                "transform_review_summary_observation_scopes",
                "transform_review_published_indexes",
                "transform_review_published_groups",
                "transform_review_published_changes",
                "transform_review_published_locations",
                "transform_review_published_issues",
                "transform_review_published_patterns",
                "transform_review_published_regions",
                "transform_review_published_validations",
                "transform_review_published_validation_groups",
                "transform_review_published_validation_targets",
                "transform_review_published_summaries",
                "transform_review_published_summary_observations",
                "transform_review_published_summary_observation_scopes",
                "transform_iteration_guidance",
                "queue_items",
                "queue_item_changed_files",
                "target_status",
                "target_execution_state",
                "target_execution_history",
                "target_validations",
                "validations",
                "changed_files",
                "file_evidence_captures",
                "file_evidence_changes",
                "edit_snapshots",
                "pattern_change_instance",
                "pattern_change_occurrence",
                "events",
                "event_facets",
                "event_insights",
                "event_insight_phase_intervals",
                "event_model_contexts",
                "event_model_usage"
            ];
            foreach (var tableName in scopedTables) {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT 1 FROM {tableName} WHERE transform_id <> $transform_id LIMIT 1;";
                AddParameter(command, "$transform_id", transformId);
                if (command.ExecuteScalar() is not null) {
                    throw new InvalidDataException(
                        $"Transform database `{databasePath}` contains rows outside singleton transform `{transformId}`. " +
                        "Recreate the transform or run a schema repair command before using it.");
                }
            }
        }

        /// <summary>
        /// Applies the latest DB root queue and target-status projection to the in-memory transform handle.
        /// </summary>
        private static void ApplyPersistedRootState(SqliteConnection connection, Transform transform)
        {
            var rootState = LoadRootState(connection)
                ?? throw new InvalidDataException("Transform database does not contain root state after write.");
            transform.ApplyPersistedQueueSnapshot(rootState.QueueState, rootState.TargetStatus, rootState.UpdatedAt);
        }

        /// <summary>
        /// Creates a root state snapshot while preserving queue rows already committed to the database.
        /// </summary>
        private static TransformState CreateRootState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTargetStatusIndex targetState = null,
            DateTime? updatedAt = null)
        {
            var rootState = LoadRootState(connection, transaction);
            var queueState = (rootState?.QueueState ?? transform.QueueState)?.Normalize() ?? new TransformQueueState();
            var mergedTargetStatus = (rootState?.TargetStatus ?? new TransformTargetStatusIndex())
                .Merge(targetState ?? transform.TargetStatus);
            var nextTargetStatus = TransformTargetStatusIndex.Reconcile(
                mergedTargetStatus,
                transform.Targets,
                queueState);
            var timestamp = (updatedAt ?? DateTime.UtcNow).ToUniversalTime();
            return CreateRootState(transform) with {
                CreatedAt = rootState?.CreatedAt ?? transform.CreatedAt.ToUniversalTime(),
                UpdatedAt = timestamp,
                QueueState = queueState,
                TargetStatus = nextTargetStatus
            };
        }

        /// <summary>
        /// Creates a root state snapshot from the loaded transform.
        /// </summary>
        private static TransformState CreateRootState(Transform transform) =>
            new() {
                Id = transform.Id,
                Name = transform.Name,
                Status = transform.Status,
                CreatedAt = transform.CreatedAt.ToUniversalTime(),
                UpdatedAt = transform.UpdatedAt.ToUniversalTime(),
                QueueState = transform.QueueState?.Normalize(),
                TargetStatus = transform.TargetStatus?.Normalize()
            };

        /// <summary>
        /// Executes a scalar SQL query and returns the string result.
        /// </summary>
        private static string QuerySingleString(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            var value = command.ExecuteScalar();
            return value is null || value == DBNull.Value ? null : Convert.ToString(value);
        }

        /// <summary>
        /// Adds target id parameters and returns a SQL predicate for target-scoped reads.
        /// </summary>
        private static string AddTargetIdPredicate(
            SqliteCommand command,
            IReadOnlyList<string> targetIds,
            string columnName = "target_id")
        {
            var parameterNames = (targetIds ?? [])
                .Select((id, index) => {
                    var name = $"$target_id_{index}";
                    AddParameter(command, name, id);
                    return name;
                })
                .ToList();
            if (parameterNames.Count == 0) {
                return "0 = 1";
            }
            return $"{columnName} COLLATE NOCASE IN ({string.Join(", ", parameterNames)})";
        }

        /// <summary>
        /// Adds capture id parameters and returns a SQL predicate for capture-scoped reads.
        /// </summary>
        private static string AddCaptureIdPredicate(
            SqliteCommand command,
            IReadOnlyList<string> captureIds,
            string columnName = "capture_id")
        {
            var parameterNames = (captureIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Select((id, index) => {
                    var name = $"$capture_id_{index}";
                    AddParameter(command, name, id);
                    return name;
                })
                .ToList();
            if (parameterNames.Count == 0) {
                return "0 = 1";
            }
            return $"{columnName} COLLATE BINARY IN ({string.Join(", ", parameterNames)})";
        }

        /// <summary>
        /// Splits target ids into bounded chunks for SQLite parameter limits.
        /// </summary>
        private static IEnumerable<IReadOnlyList<string>> ChunkTargetIds(IEnumerable<string> targetIds)
        {
            var ids = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (var index = 0; index < ids.Count; index += TargetIdPredicateChunkSize) {
                yield return ids.Skip(index).Take(TargetIdPredicateChunkSize).ToList();
            }
        }

        /// <summary>
        /// Executes a SQL statement that does not return rows.
        /// </summary>
        private static void ExecuteNonQuery(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds a SQLite parameter with normalized primitive values.
        /// </summary>
        private static void AddParameter(SqliteCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value switch {
                null => DBNull.Value,
                DateTime dateTime => dateTime.ToUniversalTime().ToString("O"),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("O"),
                bool boolean => boolean ? 1 : 0,
                _ => value
            };
            command.Parameters.Add(parameter);
        }

        /// <summary>
        /// Reads an optional ISO-8601 timestamp from a SQLite reader.
        /// </summary>
        private static DateTime? ReadDateTime(SqliteDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) {
                return null;
            }
            return DateTime.TryParse(
                reader.GetString(ordinal),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var value)
                ? value.ToUniversalTime()
                : null;
        }

        /// <summary>
        /// Reads an optional ISO-8601 timestamp with offset from a SQLite reader.
        /// </summary>
        private static DateTimeOffset? ReadDateTimeOffset(SqliteDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) {
                return null;
            }
            return DateTimeOffset.TryParse(
                reader.GetString(ordinal),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var value)
                ? value.ToUniversalTime()
                : null;
        }

        /// <summary>
        /// Serializes a value with Compose default JSON options.
        /// </summary>
        private static string Serialize<T>(T value) =>
            JsonSerializer.Serialize(value, Settings.DefaultSerializerOptions);

        /// <summary>
        /// Deserializes JSON when present, otherwise returns the default value.
        /// </summary>
        private static T DeserializeOrNull<T>(string json, JsonSerializerOptions options)
        {
            return string.IsNullOrWhiteSpace(json)
                ? default
                : JsonSerializer.Deserialize<T>(json, options);
        }
    }
}
