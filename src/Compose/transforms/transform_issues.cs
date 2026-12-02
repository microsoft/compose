////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_issues.cs
//
//  Abstract:
//      Issue import and projection for the transform engine.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Captured issue facts for one transform contract.
    /// </summary>
    internal sealed record TransformIssueCapture
    {
        /// <summary>
        /// Capture succeeded.
        /// </summary>
        internal const string StatusCaptured = "captured";

        /// <summary>
        /// Capture failed before usable rows could be read.
        /// </summary>
        internal const string StatusFailed = "failed";

        /// <summary>
        /// Unique capture id.
        /// </summary>
        public string CaptureId { get; init; } = Guid.NewGuid().ToString("D");

        /// <summary>
        /// Contract issue import id.
        /// </summary>
        public string IssueImportId { get; init; }

        /// <summary>
        /// Issue importer id.
        /// </summary>
        public string Importer { get; init; }

        /// <summary>
        /// Source descriptor used to resolve the input.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Resolved source path, when available.
        /// </summary>
        public string SourcePath { get; init; }

        /// <summary>
        /// Source content digest, when available.
        /// </summary>
        public string SourceDigest { get; init; }

        /// <summary>
        /// Capture status.
        /// </summary>
        public string Status { get; init; } = StatusCaptured;

        /// <summary>
        /// Machine-readable error code.
        /// </summary>
        public string ErrorCode { get; init; }

        /// <summary>
        /// Human-readable error message.
        /// </summary>
        public string ErrorMessage { get; init; }

        /// <summary>
        /// Capture timestamp.
        /// </summary>
        public DateTime CapturedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Captured issue rows.
        /// </summary>
        public IReadOnlyList<TransformIssueRecord> Records { get; init; } = [];

        /// <summary>
        /// Derived target issue files.
        /// </summary>
        public IReadOnlyList<TransformTargetIssueFile> IssueFiles { get; init; } = [];

        /// <summary>
        /// Derived target issues.
        /// </summary>
        public IReadOnlyList<TransformTargetIssue> Issues { get; init; } = [];

        /// <summary>
        /// Total parsed row count.
        /// </summary>
        public int RowCount => Records.Count;

        /// <summary>
        /// Total in-scope issue-file count.
        /// </summary>
        public int IssueFileCount => IssueFiles.Count(seed => seed.InScope);

        /// <summary>
        /// Total in-scope issue count.
        /// </summary>
        public int IssueCount => Issues.Count(seed => seed.InScope);
    }

    /// <summary>
    /// One normalized issue row.
    /// </summary>
    internal sealed record TransformIssueRecord
    {
        /// <summary>
        /// 1-based row ordinal, excluding the CSV header.
        /// </summary>
        public int RowOrdinal { get; init; }

        /// <summary>
        /// Internal issue id derived from the normalized fingerprint.
        /// </summary>
        public string IssueId { get; init; }

        /// <summary>
        /// Deterministic issue fingerprint.
        /// </summary>
        public string Fingerprint { get; init; }

        /// <summary>
        /// Optional target id from the input row.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Workspace-relative issue file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Optional 1-based issue start line.
        /// </summary>
        public int? StartLine { get; set; }

        /// <summary>
        /// Optional 1-based issue start column.
        /// </summary>
        public int? StartColumn { get; set; }

        /// <summary>
        /// Optional 1-based issue end line.
        /// </summary>
        public int? EndLine { get; set; }

        /// <summary>
        /// Optional 1-based issue end column.
        /// </summary>
        public int? EndColumn { get; set; }

        /// <summary>
        /// Original source text resolved from the issue range and used for classification.
        /// </summary>
        public string SourceText { get; init; }

        /// <summary>
        /// Optional diagnostic code/rule.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Optional diagnostic severity.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Optional issue category.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Optional diagnostic message.
        /// </summary>
        public string Message { get; init; }
    }

    /// <summary>
    /// File-level issue rollup derived from issue rows.
    /// </summary>
    internal sealed record TransformTargetIssueFile
    {
        /// <summary>
        /// Target id this issue file applies to, when known.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Workspace-relative file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Whether this issue file is inside the declared contract scope.
        /// </summary>
        public bool InScope { get; init; }

        /// <summary>
        /// Reason for out-of-scope issues.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Number of issue rows that contributed to this issue file.
        /// </summary>
        public int IssueRecordCount { get; init; }
    }

    /// <summary>
    /// Target-projected issue derived from one normalized issue row.
    /// </summary>
    internal sealed record TransformTargetIssue
    {
        /// <summary>
        /// Target id this issue applies to, when known.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// 1-based row ordinal from the issue import, excluding the CSV header.
        /// </summary>
        public int RowOrdinal { get; init; }

        /// <summary>
        /// Internal issue id derived from the normalized fingerprint.
        /// </summary>
        public string IssueId { get; init; }

        /// <summary>
        /// Deterministic issue fingerprint.
        /// </summary>
        public string Fingerprint { get; init; }

        /// <summary>
        /// Workspace-relative file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Optional 1-based start line.
        /// </summary>
        public int? StartLine { get; set; }

        /// <summary>
        /// Optional 1-based start column.
        /// </summary>
        public int? StartColumn { get; set; }

        /// <summary>
        /// Optional 1-based end line.
        /// </summary>
        public int? EndLine { get; set; }

        /// <summary>
        /// Optional 1-based end column.
        /// </summary>
        public int? EndColumn { get; set; }

        /// <summary>
        /// Optional issue code or rule.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Optional issue severity.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Optional issue category.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Optional issue message.
        /// </summary>
        public string Message { get; init; }

        /// <summary>
        /// Whether this issue is inside the declared contract and target scope.
        /// </summary>
        public bool InScope { get; init; }

        /// <summary>
        /// Reason for out-of-scope or unprojectable locations.
        /// </summary>
        public string Reason { get; init; }
    }

    /// <summary>
    /// Loads configured issue imports and projects their records onto targets.
    /// </summary>
    internal static class TransformIssueImportService
    {
        /// <summary>
        /// Loads every issue import from a normalized contract.
        /// </summary>
        internal static IReadOnlyList<TransformIssueCapture> Capture(
            TransformContract contract,
            string workspaceDirectory,
            IReadOnlyList<TransformTarget> targets)
        {
            ArgumentNullException.ThrowIfNull(contract, nameof(contract));
            ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDirectory, nameof(workspaceDirectory));
            return [.. contract.Scope.Issues.Imports.Select(source => CaptureInput(contract, source, workspaceDirectory, targets ?? []))];
        }

        /// <summary>
        /// Normalizes projected issue locations while preserving the raw imported records.
        /// </summary>
        internal static TransformIssueCapture NormalizeCapture(TransformIssueCapture capture)
        {
            if (capture is null || !string.Equals(capture.Status, TransformIssueCapture.StatusCaptured, StringComparison.OrdinalIgnoreCase)) {
                return capture;
            }
            var issues = NormalizeIssues(capture.Issues);
            return capture with {
                Issues = issues,
                IssueFiles = CreateIssueFiles(issues)
            };
        }

        /// <summary>
        /// Imports one issue import.
        /// </summary>
        private static TransformIssueCapture CaptureInput(
            TransformContract contract,
            TransformContractScope.TransformContractIssueImport input,
            string workspaceDirectory,
            IReadOnlyList<TransformTarget> targets)
        {
            var source = input.ToDisplayString();
            string path;
            try {
                path = ResolveSourcePath(input, workspaceDirectory);
                if (!File.Exists(path)) {
                    return Failed(input, source, path, "issue-import-not-found", $"Issue import `{input.Id}` file `{path}` was not found.");
                }
                var records = ApplyFocus(ReadIssueCsv(input, path, workspaceDirectory), contract.Scope.Issues?.Focus);
                return NormalizeCapture(new TransformIssueCapture {
                    IssueImportId = input.Id,
                    Importer = input.Importer,
                    Source = source,
                    SourcePath = path,
                    SourceDigest = ComputeFileDigest(path),
                    Records = records,
                    Issues = CreateIssues(contract.Scope, records, targets, workspaceDirectory)
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) {
                return Failed(input, source, null, "input-read-failed", ex.Message);
            }
        }

        /// <summary>
        /// Resolves an issue import path.
        /// </summary>
        private static string ResolveSourcePath(TransformContractScope.TransformContractIssueImport input, string workspaceDirectory)
        {
            if (!string.IsNullOrWhiteSpace(input.Env)) {
                var value = Environment.GetEnvironmentVariable(input.Env);
                if (string.IsNullOrWhiteSpace(value)) {
                    throw new InvalidDataException($"Environment variable `{input.Env}` for issue import `{input.Id}` is not set.");
                }
                return PathUtils.Normalize(value);
            }
            return PathUtils.Normalize(Path.Combine(workspaceDirectory, input.Path));
        }

        /// <summary>
        /// Reads issue rows from a CSV input.
        /// </summary>
        internal static IReadOnlyList<TransformIssueRecord> ReadIssueCsv(
            TransformContractScope.TransformContractIssueImport input,
            string path,
            string workspaceDirectory) =>
            [.. CodeFindingImportService.ReadCsv(CreateFindingCsvImport(input), path, workspaceDirectory)
                .Select(ToIssueRecord)];

        /// <summary>
        /// Applies a deterministic issue focus filter to imported records.
        /// </summary>
        private static IReadOnlyList<TransformIssueRecord> ApplyFocus(
            IReadOnlyList<TransformIssueRecord> records,
            TransformContractScope.TransformIssueFilter focus)
        {
            IEnumerable<TransformIssueRecord> filtered = records ?? [];
            if (focus is not null) {
                filtered = filtered.Where(record =>
                    MatchesAny(record.Code, focus.Codes)
                    && MatchesAny(record.Severity, focus.Severities)
                    && MatchesPath(record.FilePath, focus.Paths)
                    && MatchesAny(record.Category, focus.Categories)
                    && (string.IsNullOrWhiteSpace(focus.MessageContains)
                        || (record.Message?.Contains(focus.MessageContains, StringComparison.OrdinalIgnoreCase) == true)));
                if (focus.Limit is int limit) {
                    filtered = filtered.Take(limit);
                }
            }
            return [.. filtered];
        }

        /// <summary>
        /// Returns whether an optional scalar filter matches.
        /// </summary>
        private static bool MatchesAny(string value, IReadOnlyList<string> filters) =>
            (filters?.Count ?? 0) == 0
            || filters.Any(filter => string.Equals(filter, value, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Returns whether an optional path glob filter matches.
        /// </summary>
        private static bool MatchesPath(string path, IReadOnlyList<string> filters) =>
            (filters?.Count ?? 0) == 0
            || filters.Any(filter => PathUtils.MatchesGlobPattern(path, filter));

        /// <summary>
        /// Creates a generic finding CSV import from a transform issue import.
        /// </summary>
        private static CodeFindingCsvImport CreateFindingCsvImport(TransformContractScope.TransformContractIssueImport input)
        {
            var columns = input.Columns;
            return new CodeFindingCsvImport {
                Id = input.Id,
                Path = input.Path,
                Columns = columns is null
                    ? null
                    : new CodeFindingColumns {
                        File = columns.File,
                        StartLine = columns.StartLine,
                        StartColumn = columns.StartColumn,
                        EndLine = columns.EndLine,
                        EndColumn = columns.EndColumn,
                        Code = columns.Code,
                        Severity = columns.Severity,
                        Category = columns.Category,
                        Message = columns.Message,
                        Target = columns.Target
                    }
            };
        }

        /// <summary>
        /// Adapts a generic code finding into a transform issue row.
        /// </summary>
        private static TransformIssueRecord ToIssueRecord(CodeFindingRecord finding) =>
            new() {
                RowOrdinal = finding.RowOrdinal,
                IssueId = $"issue-{finding.Fingerprint}",
                Fingerprint = finding.Fingerprint,
                TargetId = finding.TargetId,
                FilePath = finding.Range?.FilePath,
                StartLine = finding.Range?.StartLine,
                StartColumn = finding.Range?.StartColumn,
                EndLine = finding.Range?.EndLine,
                EndColumn = finding.Range?.EndColumn,
                Code = finding.Code,
                Severity = finding.Severity,
                Category = finding.Category,
                Message = finding.Message
            };

        /// <summary>
        /// Creates file-level issue rows by de-duplicating projected issue spans.
        /// </summary>
        private static IReadOnlyList<TransformTargetIssueFile> CreateIssueFiles(
            IReadOnlyList<TransformTargetIssue> locations) =>
            [.. (locations ?? [])
                .GroupBy(location => new {
                    TargetId = location.TargetId ?? string.Empty,
                    location.FilePath
                })
                .Select(group => {
                    var inScope = group.All(location => location.InScope);
                    return new TransformTargetIssueFile {
                        TargetId = string.IsNullOrWhiteSpace(group.Key.TargetId) ? null : group.Key.TargetId,
                        FilePath = group.Key.FilePath,
                        InScope = inScope,
                        Reason = inScope ? null : group.FirstOrDefault(location => !location.InScope)?.Reason,
                        IssueRecordCount = group.Count()
                    };
                })
                .OrderBy(seed => seed.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(seed => seed.FilePath, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Projects each normalized issue row into the selected target scope.
        /// </summary>
        private static IReadOnlyList<TransformTargetIssue> CreateIssues(
            TransformContractScope scope,
            IReadOnlyList<TransformIssueRecord> records,
            IReadOnlyList<TransformTarget> targets,
            string workspaceDirectory)
        {
            var projections = CreateTargetProjections(targets, workspaceDirectory);
            return NormalizeIssues((records ?? [])
                .Select(record => ProjectIssue(scope, record, projections))
                .OrderBy(location => location.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(location => location.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(location => location.StartLine ?? 0)
                .ThenBy(location => location.RowOrdinal));
        }

        /// <summary>
        /// Collapses span-only duplicates into one logical issue location.
        /// </summary>
        private static IReadOnlyList<TransformTargetIssue> NormalizeIssues(IEnumerable<TransformTargetIssue> issues) =>
            [.. (issues ?? [])
                .Where(issue => issue is not null)
                .GroupBy(IssueLocationKey, StringComparer.OrdinalIgnoreCase)
                .Select(MergeIssueLocation)
                .OrderBy(issue => issue.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(issue => issue.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(issue => issue.StartLine ?? 0)
                .ThenBy(issue => issue.RowOrdinal)];

        /// <summary>
        /// Returns the logical issue location key; columns identify spans, not separate issues.
        /// </summary>
        private static string IssueLocationKey(TransformTargetIssue issue)
        {
            var identity = issue.Fingerprint.TrimToNull()
                ?? issue.IssueId.TrimToNull()
                ?? issue.Code.TrimToNull()
                ?? issue.Message.TrimToNull()
                ?? issue.Reason.TrimToNull()
                ?? "issue";
            return string.Join('\u001f',
                issue.TargetId.TrimToNull() ?? string.Empty,
                identity,
                issue.FilePath.TrimToNull() ?? string.Empty,
                issue.StartLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                issue.EndLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                issue.Message.TrimToNull() ?? string.Empty);
        }

        /// <summary>
        /// Merges duplicate target issue projections into one logical issue location.
        /// </summary>
        private static TransformTargetIssue MergeIssueLocation(IGrouping<string, TransformTargetIssue> group)
        {
            var ordered = group
                .OrderBy(issue => issue.RowOrdinal)
                .ToList();
            var representative = ordered[0];
            var inScope = ordered.All(issue => issue.InScope);
            return representative with {
                RowOrdinal = ordered.Min(issue => issue.RowOrdinal),
                StartColumn = ordered
                    .Select(issue => issue.StartColumn)
                    .Where(column => column is not null)
                    .DefaultIfEmpty(representative.StartColumn)
                    .Min(),
                EndColumn = ordered
                    .Select(issue => issue.EndColumn)
                    .Where(column => column is not null)
                    .DefaultIfEmpty(representative.EndColumn)
                    .Max(),
                InScope = inScope,
                Reason = inScope ? null : ordered.FirstOrDefault(issue => !issue.InScope)?.Reason
            };
        }

        /// <summary>
        /// Projects one issue row to its explicit or inferred target.
        /// </summary>
        private static TransformTargetIssue ProjectIssue(
            TransformContractScope scope,
            TransformIssueRecord record,
            IReadOnlyList<TargetProjection> projections)
        {
            var contractInScope = IsInFileScope(scope, record.FilePath);
            var explicitTargetId = record.TargetId.TrimToNull();
            if (explicitTargetId is not null) {
                var projection = projections.FirstOrDefault(target =>
                    string.Equals(target.TargetId, explicitTargetId, StringComparison.OrdinalIgnoreCase));
                if (projection is null) {
                    return CreateIssue(record, explicitTargetId, false, "target-not-selected");
                }
                if (!IsUnderTarget(record.FilePath, projection.RelativeRoot)) {
                    return CreateIssue(record, explicitTargetId, false, "outside-target-scope");
                }
                return CreateIssue(record, explicitTargetId, contractInScope, contractInScope ? null : "outside-contract-scope");
            }
            var matches = projections
                .Where(target => IsUnderTarget(record.FilePath, target.RelativeRoot))
                .OrderByDescending(target => target.RelativeRoot.Length)
                .ThenBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matches.Count == 0) {
                return CreateIssue(record, null, false, "no-target-match");
            }
            var best = matches[0];
            if (matches.Skip(1).Any(match => match.RelativeRoot.Length == best.RelativeRoot.Length)) {
                return CreateIssue(record, null, false, "ambiguous-target-match");
            }
            return CreateIssue(record, best.TargetId, contractInScope, contractInScope ? null : "outside-contract-scope");
        }

        /// <summary>
        /// Creates one projected target issue span.
        /// </summary>
        private static TransformTargetIssue CreateIssue(
            TransformIssueRecord record,
            string targetId,
            bool inScope,
            string reason) =>
            new() {
                TargetId = targetId,
                RowOrdinal = record.RowOrdinal,
                IssueId = record.IssueId,
                Fingerprint = record.Fingerprint,
                FilePath = record.FilePath,
                StartLine = record.StartLine,
                StartColumn = record.StartColumn,
                EndLine = record.EndLine,
                EndColumn = record.EndColumn,
                Code = record.Code,
                Severity = record.Severity,
                Category = record.Category,
                Message = record.Message,
                InScope = inScope,
                Reason = reason
            };

        /// <summary>
        /// Builds target path projections relative to the seed workspace root.
        /// </summary>
        private static IReadOnlyList<TargetProjection> CreateTargetProjections(
            IReadOnlyList<TransformTarget> targets,
            string workspaceDirectory)
        {
            var workspaceRoot = PathUtils.Normalize(workspaceDirectory);
            return [.. (targets ?? [])
                .Where(target => !string.IsNullOrWhiteSpace(target?.Id) && !string.IsNullOrWhiteSpace(target.WorkspaceDirectory))
                .Select(target => new TargetProjection(target.Id, GetRelativeTargetRoot(workspaceRoot, target.WorkspaceDirectory)))
                .Where(target => target.RelativeRoot is not null)
                .GroupBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())];
        }

        /// <summary>
        /// Converts a target workspace directory to a normalized workspace-relative root.
        /// </summary>
        private static string GetRelativeTargetRoot(string workspaceRoot, string targetWorkspaceDirectory)
        {
            var relative = Path.GetRelativePath(workspaceRoot, PathUtils.Normalize(targetWorkspaceDirectory)).Replace('\\', '/');
            if (relative == ".") {
                return string.Empty;
            }
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) {
                return null;
            }
            return relative.Trim('/');
        }

        /// <summary>
        /// Returns whether a workspace-relative file path belongs to a target root.
        /// </summary>
        private static bool IsUnderTarget(string filePath, string relativeRoot) =>
            PathUtils.IsSameOrUnderRelativePath(filePath, relativeRoot);

        /// <summary>
        /// Target root projection used to allocate issue rows.
        /// </summary>
        private sealed record TargetProjection(string TargetId, string RelativeRoot);

        /// <summary>
        /// Computes a stable content digest for one source input file.
        /// </summary>
        private static string ComputeFileDigest(string path)
        {
            using var stream = File.OpenRead(path);
            return HashUtils.GetHash(stream);
        }

        /// <summary>
        /// Checks include/exclude file scope for a normalized workspace-relative path.
        /// </summary>
        private static bool IsInFileScope(TransformContractScope scope, string filePath)
        {
            var include = scope?.Include ?? [];
            var exclude = scope?.Exclude ?? [];
            var included = include.Count == 0 || include.Any(pattern => PathUtils.MatchesGlobPattern(filePath, pattern));
            var excluded = exclude.Any(pattern => PathUtils.MatchesGlobPattern(filePath, pattern));
            return included && !excluded;
        }

        /// <summary>
        /// Creates a failed capture row.
        /// </summary>
        private static TransformIssueCapture Failed(
            TransformContractScope.TransformContractIssueImport input,
            string source,
            string path,
            string code,
            string message) =>
            new() {
                IssueImportId = input.Id,
                Importer = input.Importer,
                Source = source,
                SourcePath = path,
                Status = TransformIssueCapture.StatusFailed,
                ErrorCode = code,
                ErrorMessage = message
            };
    }

    /// <summary>
    /// Resolves exact original source text for imported issue captures.
    /// </summary>
    internal static class TransformIssueSourceCapture
    {
        /// <summary>
        /// Resolves and retains original issue source before transformation starts.
        /// </summary>
        internal static IReadOnlyList<TransformIssueCapture> ResolveSourceText(
            IReadOnlyList<TransformIssueCapture> captures,
            string workspaceDirectory)
        {
            var resolved = new List<TransformIssueCapture>();
            foreach (var capture in captures ?? []) {
                if (capture is null
                    || !string.Equals(
                        capture.Status,
                        TransformIssueCapture.StatusCaptured,
                        StringComparison.OrdinalIgnoreCase)) {
                    resolved.Add(capture);
                    continue;
                }
                var findings = capture.Records
                    .Where(record => record is not null
                        && !string.IsNullOrWhiteSpace(record.FilePath))
                    .Select(ToFindingRecord)
                    .ToList();
                if (findings.Count == 0) {
                    resolved.Add(capture);
                    continue;
                }
                var input = new CodeClassifierLocationInput {
                    Source = capture.CaptureId,
                    Workspace = workspaceDirectory,
                    Findings = findings
                };
                // Unresolved windows intentionally leave SourceText null; evidence projects that as unavailable.
                var sourceDiagnostics = new List<CodeClassifierDiagnostic>();
                var sourceTextByOrdinal = CodeClassifierLocationReport
                    .CreateDrafts([input], null, sourceDiagnostics)
                    .Where(draft => draft.Input is not null)
                    .ToDictionary(
                        draft => draft.Entry.RowIndex,
                        draft => draft.Input.Text);
                resolved.Add(capture with {
                    Records = [.. capture.Records.Select(record =>
                        sourceTextByOrdinal.TryGetValue(
                            record.RowOrdinal,
                            out var sourceText)
                            ? record with { SourceText = sourceText }
                            : record)]
                });
            }
            return resolved;
        }

        /// <summary>
        /// Maps one captured issue row to the shared location-classifier input.
        /// </summary>
        private static CodeFindingRecord ToFindingRecord(
            TransformIssueRecord record) =>
            new() {
                RowOrdinal = record.RowOrdinal,
                FindingId = record.IssueId,
                Fingerprint = record.Fingerprint,
                TargetId = record.TargetId,
                Range = new CodeLocationRange {
                    FilePath = record.FilePath,
                    StartLine = record.StartLine,
                    StartColumn = record.StartColumn,
                    EndLine = record.EndLine,
                    EndColumn = record.EndColumn
                },
                Code = record.Code,
                Message = record.Message
            };
    }

    /// <summary>
    /// Issue evidence capture status constants.
    /// </summary>
    internal static class TransformIssueEvidenceCaptureStatuses
    {
        /// <summary>
        /// Issue evidence capture succeeded.
        /// </summary>
        internal const string Captured = "captured";
    }

    /// <summary>
    /// Issue evidence resolution and change-attribution status constants.
    /// </summary>
    internal static class TransformIssueEvidenceStatuses
    {
        /// <summary>
        /// Issue evidence shows the imported issue was addressed.
        /// </summary>
        internal const string Resolved = "resolved";

        /// <summary>
        /// Issue evidence does not show the imported issue was addressed.
        /// </summary>
        internal const string Unresolved = "unresolved";

        /// <summary>
        /// Imported issue exists, but no transform evidence has checked it yet.
        /// </summary>
        internal const string Unverified = "unverified";

        /// <summary>
        /// The issue has multiple structural-only candidate edits and no stronger attribution.
        /// </summary>
        internal const string Ambiguous = "ambiguous";
    }

    /// <summary>
    /// Issue evidence source kind constants.
    /// </summary>
    internal static class TransformIssueEvidenceKinds
    {
        /// <summary>
        /// No issue evidence kind applies.
        /// </summary>
        internal const string None = "none";

        /// <summary>
        /// Issue evidence came from deterministic current diff evidence.
        /// </summary>
        internal const string Diff = "diff";

        /// <summary>
        /// Issue evidence is owned by the issue-review ledger.
        /// </summary>
        internal const string Review = "review";
    }

    /// <summary>
    /// Issue evidence certainty constants.
    /// </summary>
    internal static class TransformIssueEvidenceCertainties
    {
        /// <summary>
        /// Issue evidence is verified by current evidence.
        /// </summary>
        internal const string Verified = "verified";

        /// <summary>
        /// Issue evidence was not verified.
        /// </summary>
        internal const string Unverified = "unverified";

        /// <summary>
        /// Issue evidence has a current signal but is not definitive.
        /// </summary>
        internal const string Uncertain = "uncertain";
    }

    /// <summary>
    /// Shared issue-evidence ordering and source-span presentation policy.
    /// </summary>
    internal static class TransformIssueEvidencePresentation
    {
        /// <summary>
        /// Returns the unresolved-first display rank for an issue evidence status.
        /// </summary>
        internal static int StatusRank(string status) =>
            status?.ToLowerInvariant() switch {
                TransformIssueEvidenceStatuses.Unresolved => 0,
                TransformIssueEvidenceStatuses.Ambiguous => 1,
                TransformIssueEvidenceStatuses.Unverified => 2,
                TransformIssueEvidenceStatuses.Resolved => 3,
                _ => 4
            };

        /// <summary>
        /// Selects the most attention-worthy known issue status.
        /// </summary>
        internal static string SelectStatus(IEnumerable<string> statuses) =>
            (statuses ?? [])
                .Where(status => !string.IsNullOrWhiteSpace(status))
                .Select(status => status.Trim().ToLowerInvariant())
                .OrderBy(StatusRank)
                .ThenBy(status => status, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
                ?? TransformIssueEvidenceStatuses.Resolved;

        /// <summary>
        /// Formats one optional issue source span.
        /// </summary>
        internal static string FormatSpan(TransformIssueEvidenceRow row) =>
            row?.StartLine is null
                ? "?"
                : row.EndLine is not null && row.EndLine != row.StartLine
                    ? $"{row.StartLine.Value.ToString(CultureInfo.InvariantCulture)}-{row.EndLine.Value.ToString(CultureInfo.InvariantCulture)}"
                    : row.StartLine.Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Shared issue-evidence identity policy.
    /// </summary>
    internal static class TransformIssueEvidenceIdentity
    {
        /// <summary>
        /// Returns a logical row location key that ignores span-only duplicate columns.
        /// </summary>
        internal static string CreateLocationKey(TransformIssueEvidenceRow row) =>
            CreateLocationKey(
                row.Fingerprint,
                row.IssueId,
                row.Code,
                row.Message,
                row.Reason,
                row.TargetId,
                row.FilePath,
                row.StartLine,
                row.EndLine);

        /// <summary>
        /// Returns a logical summary location key that ignores span-only duplicate columns.
        /// </summary>
        internal static string CreateLocationKey(TransformIssueEvidenceSummary row) =>
            CreateLocationKey(
                row.Fingerprint,
                row.IssueId,
                row.Code,
                row.Message,
                row.Reason,
                row.TargetId,
                row.FilePath,
                row.StartLine,
                row.EndLine);

        /// <summary>
        /// Builds a logical issue location key from normalized identity components.
        /// </summary>
        private static string CreateLocationKey(
            string fingerprint,
            string issueId,
            string code,
            string message,
            string reason,
            string targetId,
            string filePath,
            int? startLine,
            int? endLine)
        {
            var issueIdentity = fingerprint.TrimToNull()
                ?? issueId.TrimToNull()
                ?? code.TrimToNull()
                ?? message.TrimToNull()
                ?? reason.TrimToNull()
                ?? "issue";
            return string.Join('\u001f',
                targetId.TrimToNull() ?? string.Empty,
                issueIdentity,
                filePath.TrimToNull() ?? string.Empty,
                startLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                endLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                message.TrimToNull() ?? string.Empty);
        }
    }

    /// <summary>
    /// Stable serialized hunk shape stored with file evidence.
    /// </summary>
    internal sealed record TransformDiffHunk
    {
        /// <summary>
        /// Old-file hunk start line.
        /// </summary>
        public int OldStart { get; init; }

        /// <summary>
        /// Old-file hunk line count.
        /// </summary>
        public int OldCount { get; init; }

        /// <summary>
        /// New-file hunk start line.
        /// </summary>
        public int NewStart { get; init; }

        /// <summary>
        /// New-file hunk line count.
        /// </summary>
        public int NewCount { get; init; }

        /// <summary>
        /// Number of added lines in the hunk.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines in the hunk.
        /// </summary>
        public int DeletedLineCount { get; init; }

        /// <summary>
        /// Exact added line numbers.
        /// </summary>
        public IReadOnlyList<int> AddedLines { get; init; } = [];

        /// <summary>
        /// Exact deleted line numbers.
        /// </summary>
        public IReadOnlyList<int> DeletedLines { get; init; } = [];

        /// <summary>
        /// Inclusive old-file hunk end line.
        /// </summary>
        internal int OldEnd => OldStart + Math.Max(OldCount, 1) - 1;

        /// <summary>
        /// Inclusive new-file hunk end line.
        /// </summary>
        internal int NewEnd => NewStart + Math.Max(NewCount, 1) - 1;
    }

    /// <summary>
    /// A current changed-file row normalized for issue evidence classification.
    /// </summary>
    internal sealed record TransformIssueEvidenceChange
    {
        /// <summary>
        /// Stable changed-file ordinal.
        /// </summary>
        public int Ordinal { get; init; }

        /// <summary>
        /// Changed file path.
        /// </summary>
        public string Path { get; init; }

        /// <summary>
        /// Previous file path for rename changes.
        /// </summary>
        public string OldPath { get; init; }

        /// <summary>
        /// File change type.
        /// </summary>
        public FileChangeKind ChangeType { get; init; } = FileChangeKind.Modified;

        /// <summary>
        /// Current diff digest.
        /// </summary>
        public string DiffDigest { get; init; }

        /// <summary>
        /// Serialized diff hunk JSON.
        /// </summary>
        public string HunksJson { get; init; }

        /// <summary>
        /// Parsed diff hunks.
        /// </summary>
        public IReadOnlyList<TransformDiffHunk> Hunks { get; init; } = [];
    }

    /// <summary>
    /// Issue evidence capture header plus current row projections.
    /// </summary>
    internal sealed record TransformIssueEvidenceCapture
    {
        /// <summary>
        /// Unique issue evidence capture id.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Contract revision associated with the capture.
        /// </summary>
        public int? ContractRevision { get; init; }

        /// <summary>
        /// Source issue capture id.
        /// </summary>
        public string IssueCaptureId { get; init; }

        /// <summary>
        /// Source file evidence capture id.
        /// </summary>
        public string FileEvidenceCaptureId { get; init; }

        /// <summary>
        /// Target id associated with the capture.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Target execution revision.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Source evidence stream.
        /// </summary>
        public string Source { get; init; } = "file-evidence";

        /// <summary>
        /// Event sequence of the source file-evidence capture, when available.
        /// </summary>
        [JsonIgnore]
        public long? SourceEventSequence { get; init; }

        /// <summary>
        /// Capture status.
        /// </summary>
        public string Status { get; init; } = TransformIssueEvidenceCaptureStatuses.Captured;

        /// <summary>
        /// Capture timestamp.
        /// </summary>
        public DateTime CapturedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Issue evidence rows.
        /// </summary>
        public IReadOnlyList<TransformIssueEvidenceRow> Rows { get; init; } = [];

        /// <summary>
        /// Serialized capture attributes.
        /// </summary>
        public string AttributesJson { get; init; }

        /// <summary>
        /// Total projected issue evidence rows.
        /// </summary>
        public int IssueCount => Rows.Count;

        /// <summary>
        /// Issue evidence rows classified as resolved.
        /// </summary>
        public int ResolvedCount => Rows.Count(row => row.Status is TransformIssueEvidenceStatuses.Resolved);

        /// <summary>
        /// Issue evidence rows classified as unresolved.
        /// </summary>
        public int UnresolvedCount => Rows.Count(row => row.Status is TransformIssueEvidenceStatuses.Unresolved);

        /// <summary>
        /// Issue evidence rows produced by current diff evidence.
        /// </summary>
        public int DiffCount => Rows.Count(row => row.EvidenceKind is TransformIssueEvidenceKinds.Diff);

        /// <summary>
        /// Issue evidence rows owned by review.
        /// </summary>
        public int ReviewCount => Rows.Count(row => row.EvidenceKind is TransformIssueEvidenceKinds.Review);

        /// <summary>
        /// Issue evidence rows with uncertain current evidence.
        /// </summary>
        public int UncertainCount => Rows.Count(row => row.Certainty is TransformIssueEvidenceCertainties.Uncertain);

        /// <summary>
        /// Issue evidence rows without current verification.
        /// </summary>
        public int UnverifiedCount => Rows.Count(row => row.Certainty is TransformIssueEvidenceCertainties.Unverified);
    }

    /// <summary>
    /// Evidence row for one target-projected issue.
    /// </summary>
    internal sealed record TransformIssueEvidenceRow
    {
        /// <summary>
        /// Stable evidence row ordinal.
        /// </summary>
        public int Ordinal { get; init; }

        /// <summary>
        /// Target id associated with the row.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Source issue capture id.
        /// </summary>
        public string IssueCaptureId { get; init; }

        /// <summary>
        /// Imported issue row ordinal.
        /// </summary>
        public int IssueRowOrdinal { get; init; }

        /// <summary>
        /// Imported issue id.
        /// </summary>
        public string IssueId { get; init; }

        /// <summary>
        /// Imported issue fingerprint.
        /// </summary>
        public string Fingerprint { get; init; }

        /// <summary>
        /// Workspace-relative issue file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Optional 1-based issue start line.
        /// </summary>
        public int? StartLine { get; init; }

        /// <summary>
        /// Optional 1-based issue start column.
        /// </summary>
        public int? StartColumn { get; init; }

        /// <summary>
        /// Optional 1-based issue end line.
        /// </summary>
        public int? EndLine { get; init; }

        /// <summary>
        /// Optional 1-based issue end column.
        /// </summary>
        public int? EndColumn { get; init; }

        /// <summary>
        /// Optional diagnostic code.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Optional diagnostic severity.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Optional issue category.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Optional diagnostic message.
        /// </summary>
        public string Message { get; init; }

        /// <summary>
        /// Issue evidence status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Issue evidence kind.
        /// </summary>
        public string EvidenceKind { get; init; }

        /// <summary>
        /// Issue evidence certainty.
        /// </summary>
        public string Certainty { get; init; }

        /// <summary>
        /// Machine-readable issue evidence reason.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Matched diff digest.
        /// </summary>
        public string DiffDigest { get; init; }

        /// <summary>
        /// Review mode that produced the current row status.
        /// </summary>
        public string ReviewMode { get; init; } = TransformReviewModes.Deterministic;

        /// <summary>
        /// Evidence file path cited by review when it differs from the diagnostic location.
        /// </summary>
        public string EvidenceFilePath { get; init; }

        /// <summary>
        /// First evidence line cited by review.
        /// </summary>
        public int? EvidenceStartLine { get; init; }

        /// <summary>
        /// Last evidence line cited by review.
        /// </summary>
        public int? EvidenceEndLine { get; init; }

        /// <summary>
        /// Exact evidence quote cited by review.
        /// </summary>
        public string EvidenceQuote { get; init; }

        /// <summary>
        /// Human-readable review explanation.
        /// </summary>
        public string ReviewExplanation { get; init; }

        /// <summary>
        /// Structured grounding locations this row's semantic review evidence depends on.
        /// </summary>
        public IReadOnlyList<TransformIssueGroundingLocation> GroundingLocations { get; init; } = [];
    }

    /// <summary>
    /// One positive issue/edit correlation and its authoritative fact.
    /// </summary>
    internal sealed record TransformIssueChangeMatch(
        string EditKey,
        string EvidenceId,
        string SelectedFactId);

    /// <summary>
    /// One issue whose weakest structural attribution has multiple possible edits.
    /// </summary>
    internal sealed record TransformIssueChangeAmbiguity(
        string IssueCaptureId,
        int IssueRowOrdinal,
        int CandidateCount);

    /// <summary>
    /// Positive issue/edit matches, ambiguities, and candidate-index cardinality.
    /// </summary>
    internal sealed record TransformIssueCorrelationResult(
        IReadOnlyList<TransformIssueChangeMatch> Matches,
        IReadOnlyList<TransformIssueChangeAmbiguity> Ambiguities,
        long PossiblePairCount,
        long CandidatePairCount);

    /// <summary>
    /// Resolves issues against only spatially relevant atomic edit facts.
    /// </summary>
    internal static class TransformIssueChangeCorrelator
    {
        /// <summary>
        /// Correlates exact issue ranges to a bounded range-indexed edit candidate set.
        /// </summary>
        internal static TransformIssueCorrelationResult Correlate(
            CodeShapeSource before,
            IReadOnlyList<TransformIssueEvidenceRow> issues,
            IReadOnlyDictionary<string, ExtractedEditFacts> editFacts)
        {
            var evidenceRows = (issues ?? [])
                .Where(issue => issue is not null
                    && (issue.IssueId.TrimToNull()
                        ?? issue.Fingerprint.TrimToNull()) is not null)
                .ToList();
            var possiblePairCount = (long)evidenceRows.Count * (editFacts?.Count ?? 0);
            if (before is null || evidenceRows.Count == 0 || (editFacts?.Count ?? 0) == 0) {
                return new TransformIssueCorrelationResult(
                    [],
                    [],
                    possiblePairCount,
                    0);
            }
            var index = new EditRangeIndex(editFacts);
            var matches = new List<TransformIssueChangeMatch>();
            var ambiguities = new List<TransformIssueChangeAmbiguity>();
            long candidatePairCount = 0;
            foreach (var issue in evidenceRows) {
                if (!CodeShapeSubject.TryCreateExact(
                    before,
                    issue.StartLine,
                    issue.StartColumn,
                    issue.EndLine,
                    issue.EndColumn,
                    out var issueSubject)) {
                    continue;
                }
                var exactIssueNodes = CodeSyntaxShapeProvider.SelectNodes(
                    issueSubject);
                var issueNodes = exactIssueNodes.Count == 0
                    ? []
                    : CodeSyntaxRanges.SelectIssueCorrelationNodes(
                        before.Syntax.Root,
                        issueSubject.SyntaxRange.Value,
                        exactIssueNodes);
                var candidateRanges = new List<LineRange> {
                    new(
                        issueSubject.SyntaxRange.Value.Start.Row,
                        issueSubject.SyntaxRange.Value.End.Row)
                };
                candidateRanges.AddRange(issueNodes.Select(node =>
                    new LineRange(node.Start.Row, node.End.Row)));
                var candidates = candidateRanges
                    .SelectMany(range => index.Find(
                        range.StartLine,
                        Math.Max(range.StartLine, range.EndLine)))
                    .DistinctBy(candidate => candidate.EditKey, StringComparer.Ordinal)
                    .OrderBy(candidate => candidate.EditKey, StringComparer.Ordinal)
                    .ToList();
                candidatePairCount += candidates.Count;
                var evidenceId = issue.IssueId.TrimToNull()
                    ?? issue.Fingerprint.TrimToNull();
                var issueMatches = candidates
                    .Select(candidate => SelectMatch(
                        before,
                        issueSubject.SyntaxRange.Value,
                        issueNodes,
                        candidate))
                    .Where(match => match is not null)
                    .ToList();
                if (issueMatches.Count == 0) continue;
                var strongest = issueMatches.Max(match => match.Strength);
                var strongestMatches = issueMatches
                    .Where(match => match.Strength == strongest)
                    .ToList();
                if (strongest is IssueMatchStrength.Structural
                    && strongestMatches.Count > 1) {
                    ambiguities.Add(new TransformIssueChangeAmbiguity(
                        issue.IssueCaptureId,
                        issue.IssueRowOrdinal,
                        strongestMatches.Count));
                    continue;
                }
                foreach (var match in strongestMatches) {
                    matches.Add(new TransformIssueChangeMatch(
                        match.EditKey,
                        evidenceId,
                        match.Fact.FactId));
                }
            }
            return new TransformIssueCorrelationResult(
                [.. matches
                    .GroupBy(match => (
                        match.EditKey,
                        match.EvidenceId),
                        new EditEvidenceIdentityComparer())
                    .Select(group => group
                        .OrderBy(match => match.SelectedFactId, StringComparer.Ordinal)
                        .First())],
                [.. ambiguities
                    .GroupBy(ambiguity => (
                        ambiguity.IssueCaptureId,
                        ambiguity.IssueRowOrdinal))
                    .Select(group => group
                        .OrderByDescending(ambiguity => ambiguity.CandidateCount)
                        .First())],
                possiblePairCount,
                candidatePairCount);
        }

        /// <summary>
        /// Resolves one issue location against exact facts before structural ownership.
        /// </summary>
        private static IssueFactMatch SelectMatch(
            CodeShapeSource before,
            CodeSourceSpan issueRange,
            IReadOnlyList<CodeSyntaxNode> issueNodes,
            IndexedEdit edit)
        {
            var editFacts = edit.Facts;
            if (editFacts?.Extracted.HasMeaningfulChange != true) return null;
            var exact = SelectFact(
                editFacts,
                fact => fact.Before is not null
                    && issueRange.Intersects(new CodeSourceSpan(
                        before.GetSourcePosition(fact.Before.StartOffset),
                        before.GetSourcePosition(fact.Before.EndOffset))));
            if (exact is not null) {
                return new IssueFactMatch(
                    edit.EditKey,
                    exact,
                    IssueMatchStrength.Exact);
            }
            var insertion = SelectFact(
                editFacts,
                fact => fact.Kind is CodeChangeFactKind.Insert
                    && fact.BeforeAnchorOffset is int anchorOffset
                    && ContainsIssueInsertionAnchor(
                        before,
                        issueRange,
                        issueNodes,
                        anchorOffset));
            if (insertion is not null) {
                return new IssueFactMatch(
                    edit.EditKey,
                    insertion,
                    IssueMatchStrength.Insertion);
            }
            var structural = SelectFact(
                editFacts,
                fact => fact.Before?.Leaf?.Node is not null
                    && issueNodes.Any(node => node.Children.Count > 0)
                    && CodeSyntaxRanges.HaveOverlappingNodes(
                        issueNodes,
                        [fact.Before.Leaf.Node]));
            return structural is null
                ? null
                : new IssueFactMatch(
                    edit.EditKey,
                    structural,
                    IssueMatchStrength.Structural);
        }

        /// <summary>
        /// Selects the narrowest matching fact and returns its durable projection.
        /// </summary>
        private static ChangeFactRecord SelectFact(
            ExtractedEditFacts editFacts,
            Func<CodeChangeFact, bool> predicate)
        {
            var candidates = editFacts.Extracted.Facts
                .Select((fact, index) => new {
                    Source = fact,
                    Persisted = editFacts.Persisted[index]
                })
                .Where(candidate =>
                    ChangeFactAuthority.IsDecisionEligible(candidate.Source)
                    && predicate(candidate.Source))
                .OrderBy(candidate =>
                    candidate.Source.Before is null
                        ? 0
                        : candidate.Source.Before.EndOffset
                            - candidate.Source.Before.StartOffset)
                .ThenBy(candidate => candidate.Persisted.Ordinal)
                .Select(candidate => candidate.Persisted)
                .FirstOrDefault();
            return candidates;
        }

        /// <summary>
        /// Matches an insertion to a parsed construct or a local lexical boundary inside an opaque leaf.
        /// </summary>
        private static bool ContainsIssueInsertionAnchor(
            CodeShapeSource before,
            CodeSourceSpan issueRange,
            IReadOnlyList<CodeSyntaxNode> issueNodes,
            int anchorOffset)
        {
            var anchor = before.GetSourcePosition(anchorOffset);
            var constructs = (issueNodes ?? [])
                .Where(node => node.Children.Count > 0)
                .ToList();
            if (constructs.Count > 0) {
                return CodeSyntaxRanges.ContainsPoint(constructs, anchor);
            }
            var issueStart = before.GetCharacterOffset(issueRange.Start);
            var issueEnd = Math.Max(
                issueStart,
                before.GetCharacterOffset(issueRange.End));
            if (anchorOffset < issueStart || anchor.Row != issueRange.Start.Row) return false;
            if (!before.TryGetLineOffsets(anchor.Row, out _, out var lineEnd)) {
                return false;
            }
            var localEnd = Math.Min(issueEnd, lineEnd);
            while (localEnd < lineEnd
                && IsIdentifierCharacter(before.Content[localEnd])) {
                localEnd++;
            }
            if (localEnd < lineEnd
                && before.Content[localEnd] is '(' or '[' or '{') {
                localEnd++;
            }
            return anchorOffset <= localEnd;
        }

        /// <summary>
        /// Returns whether a source character can continue the diagnostic's local identifier.
        /// </summary>
        private static bool IsIdentifierCharacter(char value) =>
            char.IsLetterOrDigit(value) || value is '_';

        /// <summary>
        /// Compares edit/evidence identities using edit-key ordinal semantics and case-insensitive evidence identities.
        /// </summary>
        private sealed class EditEvidenceIdentityComparer : IEqualityComparer<(string EditKey, string EvidenceId)>
        {
            /// <inheritdoc/>
            public bool Equals(
                (string EditKey, string EvidenceId) left,
                (string EditKey, string EvidenceId) right) =>
                string.Equals(left.EditKey, right.EditKey, StringComparison.Ordinal)
                && string.Equals(left.EvidenceId, right.EvidenceId, StringComparison.OrdinalIgnoreCase);

            /// <inheritdoc/>
            public int GetHashCode((string EditKey, string EvidenceId) item) =>
                HashCode.Combine(
                    StringComparer.Ordinal.GetHashCode(item.EditKey ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(item.EvidenceId ?? string.Empty));
        }

        /// <summary>
        /// Sorted file-local edit ranges derived from exact facts, anchors, and structural owners.
        /// </summary>
        private sealed class EditRangeIndex
        {
            /// <summary>
            /// Edits sorted by start line for binary-search lookup.
            /// </summary>
            private readonly IReadOnlyList<IndexedEdit> edits;

            /// <summary>
            /// Running maximum end-line prefix used to bound the search window.
            /// </summary>
            private readonly IReadOnlyList<int> prefixMaximumEnds;

            /// <summary>
            /// Builds a safe superset index for edits that can belong to an issue line range.
            /// </summary>
            internal EditRangeIndex(
                IReadOnlyDictionary<string, ExtractedEditFacts> facts)
            {
                edits = [.. (facts ?? new Dictionary<string, ExtractedEditFacts>())
                    .Select(pair => CreateIndexedEdit(pair.Key, pair.Value))
                    .Where(item => item is not null)
                    .OrderBy(item => item.StartLine)
                    .ThenBy(item => item.EndLine)
                    .ThenBy(item => item.EditKey, StringComparer.Ordinal)];
                var maximumEnds = new List<int>(edits.Count);
                int maximum = 0;
                foreach (var edit in edits) {
                    maximum = Math.Max(maximum, edit.EndLine);
                    maximumEnds.Add(maximum);
                }
                prefixMaximumEnds = maximumEnds;
            }

            /// <summary>
            /// Returns edits whose candidate ranges overlap the issue range.
            /// </summary>
            internal IReadOnlyList<IndexedEdit> Find(int startLine, int endLine)
            {
                var upper = UpperBound(endLine);
                var matches = new List<IndexedEdit>();
                for (var index = upper - 1;
                    index >= 0 && prefixMaximumEnds[index] >= startLine;
                    index--) {
                    var edit = edits[index];
                    if (edit.EndLine >= startLine) matches.Add(edit);
                }
                matches.Sort((left, right) =>
                    StringComparer.Ordinal.Compare(left.EditKey, right.EditKey));
                return matches;
            }

            /// <summary>
            /// Finds the first edit beginning after one issue range.
            /// </summary>
            private int UpperBound(int endLine)
            {
                int low = 0;
                int high = edits.Count;
                while (low < high) {
                    var middle = low + ((high - low) / 2);
                    if (edits[middle].StartLine <= endLine) low = middle + 1;
                    else high = middle;
                }
                return low;
            }

            /// <summary>
            /// Aggregates one edit's before-side fact, anchor, and owner ranges.
            /// </summary>
            private static IndexedEdit CreateIndexedEdit(
                string editKey,
                ExtractedEditFacts facts)
            {
                var ranges = (facts?.Persisted ?? [])
                    .Where(ChangeFactAuthority.IsDecisionEligible)
                    .SelectMany(fact => CandidateRanges(fact))
                    .Where(range => range.StartLine > 0
                        && range.EndLine >= range.StartLine)
                    .ToList();
                return ranges.Count == 0
                    ? null
                    : new IndexedEdit(
                        editKey,
                        ranges.Min(range => range.StartLine),
                        ranges.Max(range => range.EndLine),
                        facts);
            }

            /// <summary>
            /// Enumerates every before-side range capable of establishing ownership.
            /// </summary>
            private static IEnumerable<LineRange> CandidateRanges(
                ChangeFactRecord fact)
            {
                if (fact.BeforeRange is not null) {
                    yield return new LineRange(
                        fact.BeforeRange.StartLine,
                        fact.BeforeRange.EndLine);
                }
                if (fact.BeforeAnchor is not null) {
                    yield return new LineRange(
                        fact.BeforeAnchor.Line,
                        fact.BeforeAnchor.Line);
                }
                if (fact.BeforeOwner?.Range is not null) {
                    yield return new LineRange(
                        fact.BeforeOwner.Range.StartLine,
                        fact.BeforeOwner.Range.EndLine);
                }
            }
        }

        /// <summary>
        /// One indexed edit candidate.
        /// </summary>
        private sealed record IndexedEdit(
            string EditKey,
            int StartLine,
            int EndLine,
            ExtractedEditFacts Facts);

        /// <summary>
        /// One edit fact matched at a deterministic evidence strength.
        /// </summary>
        private sealed record IssueFactMatch(
            string EditKey,
            ChangeFactRecord Fact,
            IssueMatchStrength Strength);

        /// <summary>
        /// Evidence strengths ordered from weakest to strongest.
        /// </summary>
        private enum IssueMatchStrength
        {
            /// <summary>
            /// Fact syntax belongs to the selected issue construct.
            /// </summary>
            Structural,
            /// <summary>
            /// Fact insertion anchor belongs to the selected issue construct.
            /// </summary>
            Insertion,
            /// <summary>
            /// Fact source range directly intersects the issue range.
            /// </summary>
            Exact
        }

        /// <summary>
        /// Inclusive source-line interval.
        /// </summary>
        private readonly record struct LineRange(int StartLine, int EndLine);
    }

    /// <summary>
    /// Computes issue evidence from current imported issues and file evidence captures.
    /// </summary>
    internal static partial class TransformIssueEvidence
    {
        /// <summary>
        /// Parses serialized diff hunks from file evidence.
        /// </summary>
        internal static IReadOnlyList<TransformDiffHunk> ParseHunks(string hunksJson)
        {
            if (string.IsNullOrWhiteSpace(hunksJson)) {
                return [];
            }
            try {
                return JsonSerializer.Deserialize<List<TransformDiffHunk>>(hunksJson, Settings.DefaultSerializerOptions) ?? [];
            }
            catch (JsonException) {
                return [];
            }
        }

        /// <summary>
        /// Creates issue evidence for one target from current changes.
        /// </summary>
        internal static TransformIssueEvidenceCapture CreateCapture(
            TransformTarget target,
            int? contractRevision,
            IReadOnlyList<TransformIssueCapture> issueCaptures,
            string fileEvidenceCaptureId,
            int executionRevision,
            IReadOnlyList<TransformIssueEvidenceChange> changes,
            TransformIssueEvidenceCapture previousCapture = null,
            string source = "file-evidence")
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            var targetIssueCaptures = (issueCaptures ?? [])
                .Where(capture => capture is not null && string.Equals(capture.Status, TransformIssueCapture.StatusCaptured, StringComparison.OrdinalIgnoreCase))
                .Select(TransformIssueImportService.NormalizeCapture)
                .ToList();
            var rows = new List<TransformIssueEvidenceRow>();
            foreach (var capture in targetIssueCaptures.OrderBy(capture => capture.IssueImportId, StringComparer.OrdinalIgnoreCase)) {
                var targetIssues = (capture.Issues ?? [])
                    .Where(issue => AppliesToTarget(issue, target.Id))
                    .Where(issue => issue.InScope)
                    .OrderBy(issue => issue.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(issue => issue.StartLine ?? 0)
                    .ThenBy(issue => issue.RowOrdinal)
                    .ToList();
                foreach (var issue in targetIssues) {
                    rows.Add(CreatePendingRow(rows.Count, target.Id, capture.CaptureId, issue));
                }
            }
            if (previousCapture?.ContractRevision == contractRevision) {
                rows = CarryForwardIssueEvidence(rows, previousCapture, changes, target);
            }
            return new TransformIssueEvidenceCapture {
                CaptureId = $"sec_{Guid.NewGuid():N}",
                ContractRevision = contractRevision,
                IssueCaptureId = string.Join(",", targetIssueCaptures
                    .Select(capture => capture.CaptureId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)),
                FileEvidenceCaptureId = fileEvidenceCaptureId,
                TargetId = target.Id,
                ExecutionRevision = executionRevision,
                Source = source,
                Status = TransformIssueEvidenceCaptureStatuses.Captured,
                CapturedAt = DateTime.UtcNow,
                Rows = rows,
                AttributesJson = CreateCarryForwardAttributes(previousCapture, rows)
            };
        }

        /// <summary>
        /// Carries stable issue evidence forward from the previous capture and resets only rows touched by current delta evidence.
        /// </summary>
        private static List<TransformIssueEvidenceRow> CarryForwardIssueEvidence(
            List<TransformIssueEvidenceRow> pendingRows,
            TransformIssueEvidenceCapture previousCapture,
            IReadOnlyList<TransformIssueEvidenceChange> changes,
            TransformTarget target)
        {
            if (previousCapture is null || previousCapture.Rows.Count == 0 || pendingRows.Count == 0) {
                return pendingRows;
            }
            var previousByKey = previousCapture.Rows
                .Where(row => row is not null)
                .GroupBy(CreateIssueSourceKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(row => IssueEvidenceCarryRank(row)).ThenBy(row => row.Ordinal).First(), StringComparer.OrdinalIgnoreCase);
            if (previousByKey.Count == 0) {
                return pendingRows;
            }
            var pathContext = new TransformIssueReviewPathContext(target?.WorkspaceDirectory, target?.ProjectPath);
            return [.. pendingRows.Select(row =>
                previousByKey.TryGetValue(CreateIssueSourceKey(row), out var previous) && !IsIssueCarryForwardTouched(row, previous, changes, pathContext)
                    ? CarryForwardIssueRow(row, previous)
                    : row)];
        }

        /// <summary>
        /// Creates a stable source issue key for carry-forward across execution revisions.
        /// </summary>
        private static string CreateIssueSourceKey(TransformIssueEvidenceRow row) =>
            string.Join('\u001f',
                row.TargetId.TrimToNull() ?? string.Empty,
                row.IssueCaptureId.TrimToNull() ?? string.Empty,
                row.IssueRowOrdinal.ToString(CultureInfo.InvariantCulture),
                row.Fingerprint.TrimToNull() ?? row.IssueId.TrimToNull() ?? row.Code.TrimToNull() ?? row.Message.TrimToNull() ?? string.Empty);

        /// <summary>
        /// Returns the strongest carry-forward candidate rank for duplicate source rows.
        /// </summary>
        private static int IssueEvidenceCarryRank(TransformIssueEvidenceRow row) =>
            string.Equals(row.Certainty, TransformIssueEvidenceCertainties.Verified, StringComparison.OrdinalIgnoreCase) ? 3 :
            string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase) ? 2 :
            string.Equals(row.Status, TransformIssueEvidenceStatuses.Resolved, StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        /// <summary>
        /// Carries previous evidence classification while preserving the new imported issue identity.
        /// </summary>
        private static TransformIssueEvidenceRow CarryForwardIssueRow(TransformIssueEvidenceRow pending, TransformIssueEvidenceRow previous) =>
            pending with {
                Status = previous.Status,
                EvidenceKind = previous.EvidenceKind,
                Certainty = previous.Certainty,
                Reason = CreateCarryForwardReason(previous),
                DiffDigest = previous.DiffDigest,
                ReviewMode = previous.ReviewMode,
                EvidenceFilePath = previous.EvidenceFilePath,
                EvidenceStartLine = previous.EvidenceStartLine,
                EvidenceEndLine = previous.EvidenceEndLine,
                EvidenceQuote = previous.EvidenceQuote,
                ReviewExplanation = previous.ReviewExplanation,
                GroundingLocations = previous.GroundingLocations
            };

        /// <summary>
        /// Prefixes the previous row reason so carry-forward is visible in inspection.
        /// </summary>
        private static string CreateCarryForwardReason(TransformIssueEvidenceRow previous)
        {
            var reason = previous.Reason.TrimToNull();
            return reason is null || reason.StartsWith("carried-forward:", StringComparison.OrdinalIgnoreCase)
                ? reason ?? "carried-forward"
                : $"carried-forward:{reason}";
        }

        /// <summary>
        /// Returns whether a current changed-file delta touches an imported issue or carried grounding row.
        /// </summary>
        private static bool IsIssueCarryForwardTouched(
            TransformIssueEvidenceRow pending,
            TransformIssueEvidenceRow previous,
            IReadOnlyList<TransformIssueEvidenceChange> changes,
            TransformIssueReviewPathContext pathContext)
        {
            var semanticUnknown = string.Equals(previous.ReviewMode, TransformReviewModes.Semantic, StringComparison.OrdinalIgnoreCase)
                && string.Equals(previous.Status, TransformIssueEvidenceStatuses.Unverified, StringComparison.OrdinalIgnoreCase);
            if (semanticUnknown) {
                return changes.Count > 0;
            }
            if (IsIssueSpanTouchedByChanges(pending.FilePath, pending.StartLine, pending.EndLine, changes, pathContext)) {
                return true;
            }
            var reviewed = string.Equals(previous.EvidenceKind, TransformIssueEvidenceKinds.Review, StringComparison.OrdinalIgnoreCase)
                && string.Equals(previous.Certainty, TransformIssueEvidenceCertainties.Verified, StringComparison.OrdinalIgnoreCase);
            if (!reviewed) {
                return false;
            }
            var groundingLocations = GetIssueCarryForwardGroundingLocations(previous).ToList();
            if (groundingLocations.Count == 0) {
                return true;
            }
            return groundingLocations.Any(location =>
                IsIssueSpanTouchedByChanges(location.FilePath, location.StartLine, location.EndLine, changes, pathContext));
        }

        /// <summary>
        /// Returns grounding locations that must stay fresh before a semantic review row can be carried.
        /// </summary>
        private static IEnumerable<TransformIssueGroundingLocation> GetIssueCarryForwardGroundingLocations(TransformIssueEvidenceRow previous)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(previous.EvidenceFilePath)) {
                var primary = new TransformIssueGroundingLocation {
                    FilePath = previous.EvidenceFilePath,
                    StartLine = previous.EvidenceStartLine,
                    EndLine = previous.EvidenceEndLine,
                    Quote = previous.EvidenceQuote,
                    DiffDigest = previous.DiffDigest
                };
                keys.Add(IssueGroundingLocationKey(primary));
                yield return primary;
            }
            foreach (var location in previous.GroundingLocations ?? []) {
                if (!string.IsNullOrWhiteSpace(location.FilePath) && keys.Add(IssueGroundingLocationKey(location))) {
                    yield return location;
                }
            }
        }

        /// <summary>
        /// Creates a stable grounding location key for carry-forward freshness checks.
        /// </summary>
        private static string IssueGroundingLocationKey(TransformIssueGroundingLocation location) =>
            string.Join('\u001f',
                location.FilePath.TrimToNull() ?? string.Empty,
                location.StartLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                location.EndLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                location.DiffDigest.TrimToNull() ?? string.Empty);

        /// <summary>
        /// Returns whether a current changed-file delta touches one issue or grounding span.
        /// </summary>
        private static bool IsIssueSpanTouchedByChanges(
            string filePath,
            int? startLine,
            int? endLine,
            IReadOnlyList<TransformIssueEvidenceChange> changes,
            TransformIssueReviewPathContext pathContext)
        {
            if (string.IsNullOrWhiteSpace(filePath)) {
                return false;
            }
            foreach (var change in changes ?? []) {
                if (!IssueEvidencePathMatches(filePath, change.Path, pathContext)
                    && !IssueEvidencePathMatches(filePath, change.OldPath, pathContext)) {
                    continue;
                }
                if (change.Hunks is null || change.Hunks.Count == 0 || startLine is null) {
                    return true;
                }
                var start = startLine.Value;
                var end = endLine ?? startLine.Value;
                if (change.Hunks.Any(hunk => OverlapsIssueRange(hunk.OldStart, hunk.OldEnd, start, end)
                    || OverlapsIssueRange(hunk.NewStart, hunk.NewEnd, start, end))) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns whether two issue-evidence paths identify the same changed file.
        /// </summary>
        private static bool IssueEvidencePathMatches(string left, string right, TransformIssueReviewPathContext pathContext)
        {
            pathContext ??= TransformIssueReviewPathContext.Empty;
            var leftAliases = pathContext.GetAliases(left);
            return leftAliases.Any() && leftAliases.Intersect(pathContext.GetAliases(right), PathUtils.PathComparison).Any();
        }

        /// <summary>
        /// Returns whether a hunk line range exactly overlaps an imported issue range.
        /// </summary>
        internal static bool OverlapsIssueRange(int hunkStart, int hunkEnd, int issueStart, int issueEnd)
        {
            return hunkEnd >= issueStart && hunkStart <= issueEnd;
        }

        /// <summary>
        /// Serializes carry-forward bookkeeping for diagnostics.
        /// </summary>
        private static string CreateCarryForwardAttributes(TransformIssueEvidenceCapture previousCapture, IReadOnlyList<TransformIssueEvidenceRow> rows)
        {
            if (previousCapture is null) {
                return null;
            }
            var carried = rows.Count(row => row.Reason?.StartsWith("carried-forward:", StringComparison.OrdinalIgnoreCase) == true
                || string.Equals(row.Reason, "carried-forward", StringComparison.OrdinalIgnoreCase));
            return JsonSerializer.Serialize(
                new {
                    previousCaptureId = previousCapture.CaptureId,
                    previousExecutionRevision = previousCapture.ExecutionRevision,
                    carriedForwardCount = carried,
                    resetCount = Math.Max(0, rows.Count - carried)
                },
                Settings.DefaultSerializerOptions);
        }

        /// <summary>
        /// Projects file evidence changes into issue evidence changes.
        /// </summary>
        internal static IReadOnlyList<TransformIssueEvidenceChange> CreateChanges(TransformFileEvidenceCapture capture) =>
            [.. (capture?.Changes ?? [])
                .OrderBy(change => change.Ordinal)
                .Select(change => new TransformIssueEvidenceChange {
                    Ordinal = change.Ordinal,
                    Path = change.Path,
                    OldPath = change.OldPath,
                    ChangeType = change.ChangeType,
                    DiffDigest = change.DiffDigest,
                    HunksJson = change.HunksJson,
                    Hunks = ParseHunks(change.HunksJson)
                })];

        /// <summary>
        /// Computes changed-file evidence between consecutive canonical diff snapshots.
        /// </summary>
        internal static IReadOnlyList<TransformIssueEvidenceChange> CreateDeltaChanges(
            IReadOnlyList<TransformCurrentFileDiff> previous,
            IReadOnlyList<TransformCurrentFileDiff> current)
        {
            var previousByPath = (previous ?? [])
                .Where(diff => !string.IsNullOrWhiteSpace(diff.FilePath))
                .GroupBy(diff => NormalizeCurrentDiffPath(diff.FilePath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
            var currentByPath = (current ?? [])
                .Where(diff => !string.IsNullOrWhiteSpace(diff.FilePath))
                .GroupBy(diff => NormalizeCurrentDiffPath(diff.FilePath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
            var changed = new List<TransformCurrentFileDiff>();
            foreach (var (path, currentDiff) in currentByPath) {
                if (!previousByPath.TryGetValue(path, out var previousDiff)
                    || !CurrentDiffEquals(previousDiff, currentDiff)) {
                    changed.Add(currentDiff);
                }
            }
            foreach (var (path, previousDiff) in previousByPath) {
                if (!currentByPath.ContainsKey(path)) {
                    changed.Add(previousDiff with { ChangeType = FileChangeKind.Deleted });
                }
            }
            return [.. changed
                .OrderBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select((diff, ordinal) => new TransformIssueEvidenceChange {
                    Ordinal = ordinal,
                    Path = diff.FilePath,
                    OldPath = diff.OldPath,
                    ChangeType = diff.ChangeType,
                    DiffDigest = diff.DiffDigest,
                    // A changed canonical diff may remove prior hunks. Invalidate the
                    // whole file rather than risk carrying grounding from a disappeared hunk.
                    HunksJson = null,
                    Hunks = []
                })];
        }

        /// <summary>
        /// Returns whether two canonical file diffs have the same review-relevant content.
        /// </summary>
        private static bool CurrentDiffEquals(TransformCurrentFileDiff left, TransformCurrentFileDiff right)
        {
            var leftDigest = left.DiffDigest.TrimToNull();
            var rightDigest = right.DiffDigest.TrimToNull();
            var leftFileHash = left.FileSha256.TrimToNull();
            var rightFileHash = right.FileSha256.TrimToNull();
            var leftPatch = left.RawPatch.TrimToNull();
            var rightPatch = right.RawPatch.TrimToNull();
            var hasComparableContent = leftDigest is not null || leftFileHash is not null || leftPatch is not null;
            return left.ChangeType == right.ChangeType
                && string.Equals(NormalizeCurrentDiffPath(left.OldPath), NormalizeCurrentDiffPath(right.OldPath), StringComparison.OrdinalIgnoreCase)
                && string.Equals(leftDigest, rightDigest, StringComparison.OrdinalIgnoreCase)
                && string.Equals(leftFileHash, rightFileHash, StringComparison.OrdinalIgnoreCase)
                && hasComparableContent
                && (leftDigest is not null
                    || leftFileHash is not null
                    || string.Equals(leftPatch, rightPatch, StringComparison.Ordinal));
        }

        /// <summary>
        /// Normalizes a canonical diff path for cross-capture comparison.
        /// </summary>
        private static string NormalizeCurrentDiffPath(string path) =>
            string.IsNullOrWhiteSpace(path) ? string.Empty : PathUtils.Normalize(path);

        /// <summary>
        /// Projects current file-evidence snapshot changes into issue evidence changes.
        /// </summary>
        internal static IReadOnlyList<TransformIssueEvidenceChange> CreateChanges(TransformFileEvidenceSnapshot capture) =>
            [.. (capture?.Changes ?? [])
                .OrderBy(change => change.Ordinal)
                .Select(change => new TransformIssueEvidenceChange {
                    Ordinal = change.Ordinal,
                    Path = change.Path,
                    OldPath = change.OldPath,
                    ChangeType = change.ChangeType,
                    DiffDigest = change.DiffDigest,
                    HunksJson = change.HunksJson,
                    Hunks = ParseHunks(change.HunksJson)
                })];
    }
}
