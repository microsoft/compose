////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_changes.cs
//
//  Abstract:
//      Changed-file index and detail read models for the Compose dashboard.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.Logging;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Patch-free changed-file index row.
    /// </summary>
    internal sealed record TransformDashboardChangedFile
    {
        /// <summary>
        /// Stable identifier of the owning target.
        /// </summary>
        public string TargetId { get; init; }
        /// <summary>
        /// Workspace-relative path of the changed file.
        /// </summary>
        public string FilePath { get; init; }
        /// <summary>
        /// Previous file path for a rename, when present.
        /// </summary>
        public string OldPath { get; init; }
        /// <summary>
        /// Kind of file change represented by the row.
        /// </summary>
        public FileChangeKind ChangeType { get; init; }
        /// <summary>
        /// Content digest of the captured diff, when available.
        /// </summary>
        public string DiffDigest { get; init; }
        /// <summary>
        /// Number of added lines in the captured diff.
        /// </summary>
        public int AddedLineCount { get; init; }
        /// <summary>
        /// Number of deleted lines in the captured diff.
        /// </summary>
        public int DeletedLineCount { get; init; }
        /// <summary>
        /// Number of normalized atomic change facts for the file.
        /// </summary>
        public int FactCount { get; init; }
        /// <summary>
        /// Detected language of the changed file.
        /// </summary>
        public string Language { get; init; }
        /// <summary>
        /// Normalized extension of the changed file.
        /// </summary>
        public string Extension { get; init; }
        /// <summary>
        /// Current changed-file evidence completeness state.
        /// </summary>
        public string EvidenceStatus { get; init; }
        /// <summary>
        /// Durable event sequence associated with the capture.
        /// </summary>
        public long? EventSequence { get; init; }
        /// <summary>
        /// UTC time when the row was captured.
        /// </summary>
        public DateTime CapturedAt { get; init; }
        /// <summary>
        /// Bounded pattern instances associated with the file.
        /// </summary>
        public IReadOnlyList<TransformDashboardChangedFilePattern> PatternInstances { get; init; } = [];
        /// <summary>
        /// Bounded issue metadata associated with the file.
        /// </summary>
        public IReadOnlyList<TransformDashboardChangedFileIssue> IssueEvidence { get; init; } = [];
        /// <summary>
        /// Bounded edit-to-evidence correlations for the file.
        /// </summary>
        public IReadOnlyList<TransformDashboardChangedFileCorrelation> Correlations { get; init; } = [];
        /// <summary>
        /// Normalized values retained for client-side filtering.
        /// </summary>
        public IReadOnlyList<string> SearchFields { get; init; } = [];
    }

    /// <summary>
    /// Bounded pattern instance metadata retained in the patch-free Changes index.
    /// </summary>
    /// <param name="InstanceId">Stable current pattern instance identifier.</param>
    /// <param name="PatternId">Stable contract pattern identifier.</param>
    /// <param name="Status">Deterministic instance status.</param>
    /// <param name="Reason">Deterministic instance reason.</param>
    /// <param name="Form">Pattern form for the occurrence.</param>
    /// <param name="Side">Exact source side for the occurrence.</param>
    /// <param name="LineNumber">One-based evidence line, when available.</param>
    internal sealed record TransformDashboardChangedFilePattern(
        string InstanceId,
        string PatternId,
        string Status,
        string Reason,
        string Form,
        string Side,
        int? LineNumber);

    /// <summary>
    /// Bounded issue metadata retained in the patch-free Changes index.
    /// </summary>
    /// <param name="Key">Stable issue identity used by client filters.</param>
    /// <param name="Code">Diagnostic code, when available.</param>
    /// <param name="Status">Current issue evidence status.</param>
    /// <param name="StartLine">One-based issue start line, when available.</param>
    internal sealed record TransformDashboardChangedFileIssue(
        string Key,
        string Code,
        string Status,
        int? StartLine);

    /// <summary>
    /// Bounded correlation metadata retained in the patch-free Changes index.
    /// </summary>
    /// <param name="EditGroupId">Edit group containing the correlated change.</param>
    /// <param name="EvidenceKind">Kind of evidence related to the edit.</param>
    /// <param name="EvidenceId">Stable identity of the related evidence.</param>
    /// <param name="EvidenceRole">Role of the evidence subject in shape comparison.</param>
    /// <param name="DiffSide">Diff side used for the correlation.</param>
    /// <param name="Method">Method that established the correlation.</param>
    /// <param name="FactId">Selected normalized change fact identity.</param>
    /// <param name="Code">Diagnostic code carried by issue correlations.</param>
    /// <param name="Status">Current evidence status.</param>
    /// <param name="Line">One-based correlated line, when available.</param>
    internal sealed record TransformDashboardChangedFileCorrelation(
        string EditGroupId,
        string EvidenceKind,
        string EvidenceId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string EvidenceRole,
        string DiffSide,
        string Method,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string FactId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Code,
        string Status,
        int? Line);

    /// <summary>
    /// Patch-free changed-file index page.
    /// </summary>
    internal sealed record TransformDashboardChanges
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "changes";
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
        /// Whether the sole target was synthesized from workspace settings.
        /// </summary>
        public bool ImplicitTarget { get; init; }
        /// <summary>
        /// Changed-file rows included in the page.
        /// </summary>
        public IReadOnlyList<TransformDashboardChangedFile> Files { get; init; } = [];
    }

    /// <summary>
    /// One requested changed-file patch.
    /// </summary>
    internal sealed record TransformDashboardChangedFileDetail
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "changes.file";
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
        /// Requested changed-file detail, including its patch.
        /// </summary>
        public TransformCurrentFileDiff File { get; init; }
    }

    /// <summary>
    /// Dashboard changes read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads the patch-free changed-file index.
        /// </summary>
        internal TransformDashboardChanges GetTransformDashboardChanges(string idOrName)
        {
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var targetIds = transform.Targets.Select(target => target.Id).ToList();
                var files = database.LoadCurrentFileDiffs(transform, targetIds, includePatchContent: false);
                var patternInstances = database.LoadCurrentPatternChangeInstances(transform, targetIds);
                var factCounts = database.LoadCurrentChangeFactFileCounts(transform, targetIds);
                var issueEvidence = database.LoadCurrentIssueEvidenceSummaries(transform, targetIds);
                var issueTargets = targetIds.ToDictionary(
                targetId => targetId,
                targetId => new TransformEvidenceTargetFacts {
                    TargetId = targetId,
                    IssueEvidenceCapture = issueEvidence.GetValueOrDefault(targetId)
                },
                StringComparer.OrdinalIgnoreCase);
                var issues = BuildIssueEvidenceRows(
                issueTargets,
                database.LoadLatestScopeIssueCaptures(transform, includeSourceRecords: false));
                var edges = database.LoadCurrentEvidenceEdges(transform, issueEvidence);
                TransformPathRelationshipIndex<TransformIssueEvidenceSummary> issuesByFile;
                TransformPathRelationshipIndex<TransformEvidenceEdge> edgesByFile;
                TransformPathRelationshipIndex<TransformChangeFactFileCount> factCountsByFile;
                issuesByFile = new TransformPathRelationshipIndex<TransformIssueEvidenceSummary>(
                    issues,
                    issue => issue.TargetId,
                    issue => issue.FilePath);
                edgesByFile = new TransformPathRelationshipIndex<TransformEvidenceEdge>(
                    edges,
                    edge => edge.TargetId,
                    edge => edge.File);
                factCountsByFile = new TransformPathRelationshipIndex<TransformChangeFactFileCount>(
                    factCounts,
                    count => count.TargetId,
                    count => count.FilePath);
                return new TransformDashboardChanges {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = database.LoadLastEventSequence(transform.Id),
                    ImplicitTarget = UsesImplicitTarget(transform),
                    Files = [.. files.Select(file => {
                    var displayPath = NormalizeDashboardFilePath(transform, file);
                    var overlaysReady = string.Equals(
                        file.Status,
                        TransformFileEvidence.StatusCaptured,
                        StringComparison.OrdinalIgnoreCase);
                    var issueMetadata = !overlaysReady
                        ? []
                        : issuesByFile
                            .GetMatches(file.TargetId, displayPath, file.FilePath, 32)
                            .Select(issue => new TransformDashboardChangedFileIssue(
                                DashboardIssueKey(issue),
                                issue.Code,
                                issue.Status,
                                issue.StartLine))
                            .ToList();
                    var correlationMetadata = !overlaysReady
                        ? []
                        : edgesByFile
                            .GetMatches(file.TargetId, displayPath, file.FilePath, 32)
                            .Select(edge => new TransformDashboardChangedFileCorrelation(
                                edge.EditGroupId,
                                edge.EvidenceKind,
                                edge.EvidenceId,
                                edge.EvidenceRole,
                                edge.DiffSide,
                                edge.Method,
                                edge.FactId,
                                edge.Code,
                                edge.Status,
                                edge.PostFixLine))
                            .ToList();
                    var patternMetadata = !overlaysReady
                        ? []
                        : (patternInstances.GetValueOrDefault(file.TargetId) ?? [])
                            .Where(instance =>
                                DashboardPatternPathMatches(instance.FilePath, displayPath, file.FilePath))
                            .SelectMany(instance => (instance.Occurrences ?? [])
                                .DefaultIfEmpty()
                                .Select(occurrence => new TransformDashboardChangedFilePattern(
                                    instance.InstanceId,
                                    instance.PatternId,
                                    instance.Status,
                                    instance.Reason,
                                    occurrence?.FormName,
                                    occurrence?.Side,
                                    occurrence?.StartLine)))
                            .Take(32)
                            .ToList();
                    var searchFields = new[] {
                        displayPath,
                        file.OldPath,
                        file.Language,
                        file.Extension,
                        file.ChangeType.ToString(),
                        file.EvidenceStatus
                    }
                    .Concat(patternMetadata.SelectMany(pattern => new[] {
                        pattern.InstanceId,
                        pattern.PatternId,
                        pattern.Status,
                        pattern.Reason,
                        pattern.Form,
                        pattern.Side
                    }))
                    .Concat(issueMetadata.SelectMany(issue => new[] { issue.Key, issue.Code, issue.Status }))
                    .Concat(correlationMetadata.SelectMany(edge => new[] { edge.EditGroupId, edge.EvidenceKind, edge.EvidenceId }))
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value.Length <= 160 ? value : value[..160])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(64)
                    .ToList();
                    return new TransformDashboardChangedFile {
                    TargetId = file.TargetId,
                    FilePath = displayPath,
                    OldPath = file.OldPath,
                    ChangeType = file.ChangeType,
                    DiffDigest = file.DiffDigest,
                    AddedLineCount = file.AddedLineCount,
                    DeletedLineCount = file.DeletedLineCount,
                    FactCount = factCountsByFile
                        .GetMatches(file.TargetId, displayPath, file.FilePath, 8)
                        .Sum(count => count.Count),
                    Language = file.Language,
                    Extension = file.Extension,
                    EvidenceStatus = file.EvidenceStatus,
                    EventSequence = file.EventSequence,
                    CapturedAt = file.CapturedAt,
                    PatternInstances = patternMetadata,
                    IssueEvidence = issueMetadata,
                    Correlations = correlationMetadata,
                    SearchFields = searchFields
                    };
                })]
                };
            });
        }

        /// <summary>
        /// Builds the stable compact issue identity used by Changes filters.
        /// </summary>
        private static string DashboardIssueKey(TransformIssueEvidenceSummary issue) =>
            !string.IsNullOrWhiteSpace(issue.Code)
                ? issue.Code
                : !string.IsNullOrWhiteSpace(issue.IssueId)
                    ? $"issue:{issue.IssueId}"
                    : $"fingerprint:{issue.Fingerprint}";

        /// <summary>
        /// Loads one requested changed-file patch.
        /// </summary>
        internal TransformDashboardChangedFileDetail GetTransformDashboardChangedFile(
            string idOrName,
            string targetId,
            string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var target = transform.GetTarget(targetId)
                    ?? throw new FileNotFoundException($"Target `{targetId}` was not found in transform `{transform.Name}`.");
                var absolutePath = Path.IsPathRooted(filePath)
                    ? filePath
                    : Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, filePath));
                var file = database.LoadDashboardCurrentFileDiff(transform, target.Id, filePath, absolutePath)
                    ?? throw new FileNotFoundException($"Changed file `{filePath}` was not found for target `{target.Id}`.");
                return new TransformDashboardChangedFileDetail {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = database.LoadLastEventSequence(transform.Id),
                    File = AddPersistedDiffMetadata(
                        database,
                        transform,
                        file)
                };
            });
        }

        /// <summary>
        /// Normalizes a changed-file path for dashboard display.
        /// </summary>
        private static string NormalizeDashboardFilePath(Transform transform, TransformCurrentFileDiff file)
        {
            var target = transform.GetTarget(file.TargetId);
            return target is null ? file.FilePath : GetRelativePath(target.WorkspaceDirectory, file.FilePath);
        }
        /// <summary>
        /// Matches a pattern instance path to a current dashboard file.
        /// </summary>
        private static bool DashboardPatternPathMatches(
            string patternPath,
            string displayPath,
            string filePath)
        {
            var normalized = PathUtils.NormalizePathToUnixStyle(patternPath);
            return string.Equals(normalized, PathUtils.NormalizePathToUnixStyle(displayPath), StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, PathUtils.NormalizePathToUnixStyle(filePath), StringComparison.OrdinalIgnoreCase);
        }
    }
}
