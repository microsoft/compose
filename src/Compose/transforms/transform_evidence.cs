////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_evidence.cs
//
//  Abstract:
//      The source code transform evidence model.
//


using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Represents a single file transform.
    /// </summary>
    public sealed record FileTransform
    {
        /// <summary>
        /// The absolute path to the file being transformed.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// The type of change applied to the file.
        /// </summary>
        public FileChangeKind ChangeType { get; internal set; }

        /// <summary>
        /// The previous file path for renamed files.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OldPath { get; init; }

        /// <summary>
        /// Source file evidence capture id.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EvidenceCaptureId { get; init; }

        /// <summary>
        /// Initializes a new instance of the <see cref="FileTransform"/> record.
        /// </summary>
        public FileTransform(
            string filePath,
            FileChangeKind changeType = FileChangeKind.Modified,
            string oldPath = null,
            string evidenceCaptureId = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            FilePath = filePath;
            ChangeType = changeType;
            OldPath = oldPath;
            EvidenceCaptureId = evidenceCaptureId;
        }
    }

    /// <summary>
    /// Source provenance persisted with an existing-change evidence capture.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record TransformExistingChangeSource(
        string BaseCommit,
        string HeadCommit,
        string ToCommit,
        string ToRef);

    /// <summary>
    /// Header row and payload for one changed-file evidence capture.
    /// </summary>
    internal sealed record TransformFileEvidenceCapture
    {
        /// <summary>
        /// Stable identifier for this evidence capture.
        /// </summary>
        /// <summary>
        /// Monotonic transform iteration id that produced the evidence.
        /// </summary>
        internal long? IterationId { get; init; }

        /// <summary>
        /// Target that produced the evidence.
        /// </summary>
        internal string TargetId { get; init; }

        /// <summary>
        /// Execution-agent pass number associated with this capture.
        /// </summary>
        internal int? Pass { get; init; }

        /// <summary>
        /// Stable identifier for this evidence capture.
        /// </summary>
        internal string CaptureId { get; init; }

        /// <summary>
        /// Target execution snapshot revision associated with this capture.
        /// </summary>
        internal int ExecutionRevision { get; init; }

        /// <summary>
        /// Timeline event sequence for the compact capture event.
        /// </summary>
        internal long? EventSequence { get; init; }

        /// <summary>
        /// Evidence source, such as workspace diff.
        /// </summary>
        internal string Source { get; init; } = TransformFileEvidence.SourceWorkspaceDiff;

        /// <summary>
        /// Capture status, for example captured or failed.
        /// </summary>
        internal string Status { get; init; } = "captured";

        /// <summary>
        /// Diff mode requested by Compose.
        /// </summary>
        internal string RequestedMode { get; init; }

        /// <summary>
        /// Diff mode actually used by the provider.
        /// </summary>
        internal string ActualMode { get; init; }

        /// <summary>
        /// Base branch used for branch diffs, when available.
        /// </summary>
        internal string BaseBranch { get; init; }

        /// <summary>
        /// Number of changed-file evidence rows in this capture.
        /// </summary>
        internal int ChangedFileCount { get; init; }

        /// <summary>
        /// Number of workspace diff rows present before the agent turn.
        /// </summary>
        internal int BaselineChangeCount { get; init; }

        /// <summary>
        /// Number of workspace diff rows present after the agent turn.
        /// </summary>
        internal int FinalChangeCount { get; init; }

        /// <summary>
        /// Number of final workspace diff rows excluded because they matched the baseline diff.
        /// </summary>
        internal int PreexistingUnchangedCount { get; init; }

        /// <summary>
        /// Number of in-scope edit-hook paths projected for reconciliation.
        /// </summary>
        internal int HookProjectedFileCount { get; init; }

        /// <summary>
        /// Number of hook-projected paths not present in the workspace diff.
        /// </summary>
        internal int WorkspaceDiffMissedHookFileCount { get; init; }

        /// <summary>
        /// Number of workspace-diff-missed hook paths converted into synthesized evidence.
        /// </summary>
        internal int SynthesizedDiffCount { get; init; }

        /// <summary>
        /// Number of hook snapshots skipped before reconciliation.
        /// </summary>
        internal int SkippedSnapshotCount { get; init; }

        /// <summary>
        /// Number of hook-projected paths whose final content matched the pre-edit snapshot.
        /// </summary>
        internal int UnchangedHookFileCount { get; init; }

        /// <summary>
        /// Serialized Copilot workspace metadata and any metadata capture error.
        /// </summary>
        internal string WorkspaceJson { get; init; }

        /// <summary>
        /// Stable error code when capture failed or degraded.
        /// </summary>
        internal string ErrorCode { get; init; }

        /// <summary>
        /// Error detail when capture failed or degraded.
        /// </summary>
        internal string ErrorMessage { get; init; }

        /// <summary>
        /// UTC time when evidence was captured.
        /// </summary>
        internal DateTime CapturedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Per-file evidence rows captured for this pass.
        /// </summary>
        internal IReadOnlyList<TransformFileEvidenceChange> Changes { get; init; } = [];
    }

    /// <summary>
    /// Pass-local evidence plus the complete current-diff projection captured from the same workspace snapshot.
    /// </summary>
    internal sealed record TransformFileEvidenceCaptureSet(
        TransformFileEvidenceCapture Delta,
        TransformFileEvidenceCapture Current);

    /// <summary>
    /// Compact changed-file evidence health used by read-only operator surfaces.
    /// </summary>
    internal sealed record TransformFileEvidenceHealth
    {
        /// <summary>
        /// Latest capture health status, such as captured or degraded.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Capture source that produced the health state.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Stable machine-readable reason for degraded or failed evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReasonCode { get; init; }

        /// <summary>
        /// Human-readable evidence health summary.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Summary { get; init; }

        /// <summary>
        /// Number of files reported by the capture.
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
        /// UTC timestamp when the capture was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? CapturedAt { get; init; }
    }

    /// <summary>
    /// Evidence suitable for review for one changed file from a capture.
    /// </summary>
    internal sealed record TransformFileEvidenceChange
    {
        /// <summary>
        /// Stable row order within the capture.
        /// </summary>
        internal int Ordinal { get; init; }

        /// <summary>
        /// Absolute path of the changed file.
        /// </summary>
        internal string Path { get; init; }

        /// <summary>
        /// Previous absolute path for rename evidence.
        /// </summary>
        internal string OldPath { get; init; }

        /// <summary>
        /// Kind of file change reported for this row.
        /// </summary>
        internal FileChangeKind ChangeType { get; init; } = FileChangeKind.Modified;

        /// <summary>
        /// Unified diff payload returned by workspace capture, when available.
        /// </summary>
        internal string Diff { get; init; }

        /// <summary>
        /// SHA-256 digest of the diff payload.
        /// </summary>
        internal string DiffDigest { get; init; }

        /// <summary>
        /// Serialized summary of unified diff hunks.
        /// </summary>
        internal string HunksJson { get; init; }

        /// <summary>
        /// Number of added lines in the diff payload.
        /// </summary>
        internal int AddedLineCount { get; init; }

        /// <summary>
        /// Number of deleted lines in the diff payload.
        /// </summary>
        internal int DeletedLineCount { get; init; }

        /// <summary>
        /// SHA-256 digest of the current file contents, when the file exists.
        /// </summary>
        internal string FileSha256 { get; init; }

        /// <summary>
        /// Current file size in bytes, when the file exists.
        /// </summary>
        internal long? FileSize { get; init; }

        /// <summary>
        /// Language hint derived from the file extension.
        /// </summary>
        internal string Language { get; init; }

        /// <summary>
        /// File extension, including the leading dot.
        /// </summary>
        internal string Extension { get; init; }

        /// <summary>
        /// Evidence status for this workspace diff row.
        /// </summary>
        internal string EvidenceStatus { get; init; }

        /// <summary>
        /// Machine-readable reason for this evidence row.
        /// </summary>
        internal string ReasonCode { get; init; }

        /// <summary>
        /// Additional source-specific evidence attributes.
        /// </summary>
        internal string AttributesJson { get; init; }
    }

    /// <summary>
    /// Transient pre-edit content snapshot captured from an edit tool hook.
    /// </summary>
    internal sealed record TransformEditSnapshot
    {
        /// <summary>
        /// Queue iteration id associated with the edit tool call, when available.
        /// </summary>
        internal long? IterationId { get; init; }

        /// <summary>
        /// Target id whose workspace contains the edited path.
        /// </summary>
        internal string TargetId { get; init; }

        /// <summary>
        /// Target execution pass that captured this pre-edit snapshot.
        /// </summary>
        internal int Pass { get; init; }

        /// <summary>
        /// Absolute path captured before the edit tool ran.
        /// </summary>
        internal string Path { get; init; }

        /// <summary>
        /// Intended write operation, such as created, modified, or deleted.
        /// </summary>
        internal string Operation { get; init; }

        /// <summary>
        /// Edit tool name that requested the write.
        /// </summary>
        internal string ToolName { get; init; }

        /// <summary>
        /// Snapshot capture status.
        /// </summary>
        internal string Status { get; init; }

        /// <summary>
        /// Machine-readable skip reason when snapshot capture was skipped.
        /// </summary>
        internal string SkipReason { get; init; }

        /// <summary>
        /// File bytes captured before the edit, empty for new files.
        /// </summary>
        internal byte[] BaselineContent { get; init; }

        /// <summary>
        /// Whether the file existed before the edit tool ran.
        /// </summary>
        internal bool BaselineExists { get; init; }

        /// <summary>
        /// SHA-256 digest of the pre-edit bytes, when captured.
        /// </summary>
        internal string BaselineSha256 { get; init; }

        /// <summary>
        /// Pre-edit file size in bytes, when known.
        /// </summary>
        internal long? BaselineSize { get; init; }

        /// <summary>
        /// Maximum byte size allowed for snapshot capture.
        /// </summary>
        internal long? LimitBytes { get; init; }

        /// <summary>
        /// UTC timestamp when the snapshot was captured.
        /// </summary>
        internal DateTime CapturedAt { get; init; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Captures changed-file evidence for transform passes and pre-existing changes.
    /// </summary>
    internal static class TransformFileEvidence
    {
        /// <summary>
        /// Stable internal source id for workspace diff captures.
        /// </summary>
        internal const string SourceWorkspaceDiff = "workspace-diff";

        /// <summary>
        /// Evidence source for captured pre-existing changes.
        /// </summary>
        internal const string SourceExistingChanges = "existing-changes";

        /// <summary>
        /// Actual capture mode recorded for git-backed diffs against HEAD.
        /// </summary>
        private const string ActualModeGitHead = "git-head";

        /// <summary>
        /// Per-row provenance for synthesized diffs built from edit-hook snapshots.
        /// </summary>
        internal const string SourceHookSynthesized = "hook-synthesized";

        /// <summary>
        /// Capture status used when changed-file evidence is complete.
        /// </summary>
        internal const string StatusCaptured = "captured";

        /// <summary>
        /// Current diff status used while evidence and review overlays are being recomputed.
        /// </summary>
        internal const string StatusWorking = "working";

        /// <summary>
        /// Capture status used when changed-file evidence is incomplete but still persisted.
        /// </summary>
        internal const string StatusDegraded = "degraded";

        /// <summary>
        /// Maximum source file size eligible for edit-hook baseline snapshots and synthesized diffs.
        /// </summary>
        internal const long MaxEditSnapshotBytes = 8 * 1024 * 1024;

        /// <summary>
        /// Marker stored on per-file rows produced by workspace diff deltas.
        /// </summary>
        private const string DeltaEvidenceStatus = "workspace-diff-delta";

        /// <summary>
        /// Reason stored on workspace diff rows included because the final diff changed.
        /// </summary>
        private const string DeltaReasonCode = "workspace-diff-new-or-changed";

        /// <summary>
        /// Marker stored on per-file rows synthesized from edit-hook snapshots.
        /// </summary>
        private const string HookSynthesizedEvidenceStatus = "hook-synthesized-delta";

        /// <summary>
        /// Reason stored on synthesized rows when workspace diff missed a content-confirmed edit.
        /// </summary>
        private const string HookSynthesizedReasonCode = "workspace-diff-blind-content-confirmed";

        /// <summary>
        /// Compact summary of one unified diff hunk.
        /// </summary>
        private sealed record DiffHunk(
            int OldStart,
            int OldCount,
            int NewStart,
            int NewCount,
            IReadOnlyList<int> AddedLines,
            IReadOnlyList<int> DeletedLines);

        /// <summary>
        /// Parsed diff totals and serialized hunk metadata.
        /// </summary>
        private sealed record DiffSummary(
            string HunksJson,
            int AddedLineCount,
            int DeletedLineCount);

        /// <summary>
        /// Candidate source root used when resolving workspace diff-relative paths.
        /// </summary>
        private sealed record WorkspaceRootCandidate(string Kind, string Path);

        /// <summary>
        /// Captured decision for resolving one raw workspace diff path.
        /// </summary>
        private sealed record ResolvedDiffPath(
            string RawPath,
            string Path,
            string SelectedRootKind,
            string SelectedRootPath,
            string ResolutionReason);

        /// <summary>
        /// Structured scope used for fast workspace diff capture.
        /// </summary>
        internal sealed record WorkspaceDiffCaptureScope
        {
            /// <summary>
            /// Concrete file paths that are safe to use as fast git discovery path-specs.
            /// </summary>
            public IReadOnlyList<string> ConcreteCapturePaths { get; init; } = [];

            /// <summary>
            /// Broad contract policy filters omitted from fast git discovery.
            /// </summary>
            public IReadOnlyList<string> PolicyFilterPaths { get; init; } = [];

            /// <summary>
            /// Exact paths returned by git discovery that may represent tracked submodule directories.
            /// </summary>
            public IReadOnlySet<string> GitDiscoveredCapturePaths { get; init; } =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// Current paths whose patches must be generated in their owning nested repositories.
            /// </summary>
            public IReadOnlyList<GitRepositoryChange> GitDiscoveredChanges { get; init; } = [];

            /// <summary>
            /// Git metadata retained for the current workspace evidence capture.
            /// </summary>
            internal GitDiscoveryContext GitDiscoveryContext { get; init; }

            /// <summary>
            /// Whether target-level path identity is case-insensitive.
            /// </summary>
            public bool IgnoreCase { get; init; } = true;

            /// <summary>
            /// Comparer matching target-level path identity.
            /// </summary>
            internal StringComparer Comparer =>
                IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        }

        /// <summary>
        /// Git-backed capture result plus local event attributes.
        /// </summary>
        private sealed record GitWorkspaceDiffCaptureResult(
            WorkspaceDiffResult Diff,
            string CaptureBackend,
            int ScopedPathSpecCount,
            int ConcreteCapturePathCount,
            int PolicyFilterPathCount,
            int SkippedBroadCandidateCount,
            int ReusedDiffCount = 0,
            int GeneratedDiffCount = 0);

        /// <summary>
        /// Repository scope and exclusions used by Git status snapshots.
        /// </summary>
        /// <param name="GitRoot">Normalized containing repository root.</param>
        /// <param name="ScopePath">Repository-relative target scope.</param>
        /// <param name="ExcludedRootPaths">Repository-root-relative state paths excluded from discovery.</param>
        private sealed record GitWorkspaceStatusScope(
            string GitRoot,
            string ScopePath,
            IReadOnlyList<string> ExcludedRootPaths);

        /// <summary>
        /// Captures and compares workspace state around one write-capable agent turn.
        /// </summary>
        internal interface IWorkspaceChangeProvider
        {
            /// <summary>
            /// Current workspace state captured with the baseline.
            /// </summary>
            WorkspaceChangeSet BaselineChanges { get; }

            /// <summary>
            /// Captures workspace state immediately before the first write.
            /// </summary>
            Task CaptureBaselineAsync(CancellationToken cancellationToken = default);

            /// <summary>
            /// Returns target-relative changes and current nested-repository state.
            /// </summary>
            Task<WorkspaceChangeSet> DetectChangesAsync(CancellationToken cancellationToken = default);
        }

        /// <summary>
        /// Net target changes plus current Git paths requiring repository-specific patch capture.
        /// </summary>
        /// <param name="ChangedPaths">Target-relative paths changed since the baseline.</param>
        /// <param name="CurrentGitChanges">Current nested-repository changes grouped by owning repository.</param>
        /// <param name="GitDiscoveryContext">Git metadata retained for this evidence capture.</param>
        /// <param name="IgnoreCase">Whether target-level path identity is case-insensitive.</param>
        internal sealed record WorkspaceChangeSet(
            IReadOnlyList<string> ChangedPaths,
            IReadOnlyList<GitRepositoryChange> CurrentGitChanges,
            GitDiscoveryContext GitDiscoveryContext = null,
            bool IgnoreCase = true)
        {
            /// <summary>
            /// Comparer matching the target repository's configured path identity.
            /// </summary>
            internal StringComparer Comparer =>
                IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        }

        /// <summary>
        /// Git-backed provider using names-only status snapshots and dirty-path fingerprints.
        /// </summary>
        private sealed class GitWorkspaceChangeProvider(TransformTarget target) : IWorkspaceChangeProvider
        {
            /// <summary>
            /// Successful Git metadata reused across baseline and final snapshots.
            /// </summary>
            private readonly GitDiscoveryContext gitDiscoveryContext = new();

            /// <summary>
            /// Baseline snapshots keyed by target-relative repository prefix.
            /// </summary>
            private Dictionary<string, GitStatusSnapshot> baselines =
                new(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// Path comparer resolved from the target's root repository.
            /// </summary>
            private StringComparer targetPathComparer = StringComparer.OrdinalIgnoreCase;

            /// <summary>
            /// Parent repository scope resolved for the current snapshot phase.
            /// </summary>
            private GitRepositoryScope rootRepository;

            /// <summary>
            /// Parent repository paths excluded from status snapshots.
            /// </summary>
            private IReadOnlyList<string> rootExcludedPaths = [];

            /// <inheritdoc/>
            public WorkspaceChangeSet BaselineChanges { get; private set; } = new([], []);

            /// <inheritdoc/>
            public async Task CaptureBaselineAsync(CancellationToken cancellationToken = default)
            {
                var repositories = await ResolveRepositoriesAsync(cancellationToken);
                var snapshots = new List<(GitRepositoryScope Repository, GitStatusSnapshot Snapshot)>();
                foreach (var repository in repositories) {
                    snapshots.Add((repository, await CaptureSnapshotAsync(
                        repository,
                        fingerprintGitPaths: null,
                        cancellationToken)));
                }
                targetPathComparer = snapshots[0].Snapshot.Comparer;
                baselines = new Dictionary<string, GitStatusSnapshot>(targetPathComparer);
                foreach (var (Repository, Snapshot) in snapshots) {
                    baselines[Repository.OutputPrefix] = Snapshot;
                }
                var unchangedDirtyGitlinkPaths = await GetUnchangedDirtyGitlinkPathsAsync(
                    repositories,
                    baselines,
                    cancellationToken);
                BaselineChanges = new WorkspaceChangeSet(
                    [],
                    BuildCurrentNestedChanges(
                        repositories,
                        baselines,
                        unchangedDirtyGitlinkPaths,
                        targetPathComparer),
                    gitDiscoveryContext,
                    GitUtils.IsCaseInsensitive(targetPathComparer));
            }

            /// <inheritdoc/>
            public async Task<WorkspaceChangeSet> DetectChangesAsync(
                CancellationToken cancellationToken = default)
            {
                var repositories = await ResolveRepositoriesAsync(cancellationToken);
                var changedPaths = new HashSet<string>(targetPathComparer);
                var finalSnapshots = new Dictionary<string, GitStatusSnapshot>(
                    targetPathComparer);
                foreach (var repository in repositories) {
                    baselines.TryGetValue(repository.OutputPrefix, out var baseline);
                    var fingerprintGitPaths = baseline is null
                        ? new HashSet<string>(targetPathComparer)
                        : baseline.Paths.Keys.ToHashSet(baseline.Comparer);
                    var final = await CaptureSnapshotAsync(
                        repository,
                        fingerprintGitPaths,
                        cancellationToken);
                    finalSnapshots[repository.OutputPrefix] = final;
                    foreach (var path in GitUtils.GetPathsChangedSince(baseline, final)) {
                        changedPaths.Add(PathUtils.CombineRelativePaths(repository.OutputPrefix, path));
                    }
                }
                var unchangedDirtyGitlinkPaths = await GetUnchangedDirtyGitlinkPathsAsync(
                    repositories,
                    finalSnapshots,
                    cancellationToken);
                var currentGitChanges = BuildCurrentNestedChanges(
                    repositories,
                    finalSnapshots,
                    unchangedDirtyGitlinkPaths,
                    targetPathComparer);
                foreach (var prefix in unchangedDirtyGitlinkPaths) {
                    changedPaths.Remove(prefix);
                }
                return new WorkspaceChangeSet(
                    [.. changedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)],
                    currentGitChanges,
                    gitDiscoveryContext,
                    GitUtils.IsCaseInsensitive(targetPathComparer));
            }

            /// <summary>
            /// Builds current nested-repository changes while suppressing unchanged gitlink boundaries.
            /// </summary>
            private static IReadOnlyList<GitRepositoryChange> BuildCurrentNestedChanges(
                IReadOnlyList<GitRepositoryScope> repositories,
                IReadOnlyDictionary<string, GitStatusSnapshot> snapshots,
                IReadOnlySet<string> unchangedDirtyGitlinkPaths,
                StringComparer targetPathComparer)
            {
                var changes = new List<GitRepositoryChange>();
                foreach (var repository in repositories.Where(repository =>
                    !string.IsNullOrWhiteSpace(repository.OutputPrefix))) {
                    if (!snapshots.TryGetValue(repository.OutputPrefix, out var snapshot)) {
                        continue;
                    }
                    changes.AddRange(snapshot.Paths.Values.Select(path =>
                        GitUtils.PrefixChange(repository, path.Change)));
                }
                foreach (var repository in repositories.Where(repository =>
                    unchangedDirtyGitlinkPaths.Contains(repository.OutputPrefix))) {
                    changes.RemoveAll(change =>
                        targetPathComparer.Equals(change.Path, repository.OutputPrefix)
                        && string.Equals(
                            change.Repository.GitRoot,
                            repository.ParentGitRoot,
                            PathUtils.PathStringComparison));
                }
                return changes;
            }

            /// <summary>
            /// Returns dirty submodule paths whose checked-out commit still matches the parent gitlink.
            /// </summary>
            private static async Task<IReadOnlySet<string>> GetUnchangedDirtyGitlinkPathsAsync(
                IReadOnlyList<GitRepositoryScope> repositories,
                IReadOnlyDictionary<string, GitStatusSnapshot> snapshots,
                CancellationToken cancellationToken)
            {
                var rootComparer = snapshots.TryGetValue(string.Empty, out var rootSnapshot)
                    ? rootSnapshot.Comparer
                    : StringComparer.OrdinalIgnoreCase;
                var prefixes = new HashSet<string>(
                    rootComparer);
                foreach (var repository in repositories.Where(repository =>
                    !string.IsNullOrWhiteSpace(repository.OutputPrefix)
                    && snapshots.TryGetValue(repository.OutputPrefix, out var snapshot)
                    && snapshot.Paths.Count > 0)) {
                    if (!await GitUtils.HasSubmoduleCommitChangedAsync(repository, cancellationToken)) {
                        prefixes.Add(repository.OutputPrefix);
                    }
                }
                return prefixes;
            }

            /// <summary>
            /// Resolves the parent repository and recursively included initialized submodules.
            /// </summary>
            /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
            /// <returns>The root and initialized nested repository scopes.</returns>
            private async Task<IReadOnlyList<GitRepositoryScope>> ResolveRepositoriesAsync(
                CancellationToken cancellationToken)
            {
                var statusScope = await ResolveGitWorkspaceStatusScopeAsync(
                    target,
                    gitDiscoveryContext: gitDiscoveryContext,
                    cancellationToken: cancellationToken);
                rootRepository = new GitRepositoryScope(
                    statusScope.GitRoot,
                    statusScope.ScopePath,
                    string.Empty);
                rootExcludedPaths = statusScope.ExcludedRootPaths;
                var repositories = new List<GitRepositoryScope> {
                    rootRepository
                };
                if (target.FilterSettings?.ExcludeNestedRepos != true) {
                    repositories.AddRange(await GitUtils.GetInitializedSubmoduleScopesAsync(
                        rootRepository.GitRoot,
                        rootRepository.ScopePath,
                        discoveryContext: gitDiscoveryContext,
                        cancellationToken: cancellationToken));
                }
                return repositories;
            }

            /// <summary>
            /// Captures one repository snapshot with target-state exclusions applied to the parent.
            /// </summary>
            /// <param name="repository">Repository scope to capture.</param>
            /// <param name="fingerprintGitPaths">Dirty paths whose content should be fingerprinted.</param>
            /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
            /// <returns>The scoped Git status snapshot.</returns>
            private async Task<GitStatusSnapshot> CaptureSnapshotAsync(
                GitRepositoryScope repository,
                IReadOnlySet<string> fingerprintGitPaths,
                CancellationToken cancellationToken)
            {
                IReadOnlyList<string> excludedRootPaths = [];
                if (string.IsNullOrWhiteSpace(repository.OutputPrefix)) {
                    if (!string.Equals(repository.GitRoot, rootRepository?.GitRoot, PathUtils.PathStringComparison)
                        || !string.Equals(repository.ScopePath, rootRepository?.ScopePath, PathUtils.PathStringComparison)) {
                        throw new InvalidOperationException("Root Git repository scope changed during workspace capture.");
                    }
                    excludedRootPaths = rootExcludedPaths;
                }
                return await GitUtils.CaptureStatusSnapshotAsync(
                    repository.GitRoot,
                    repository.ScopePath,
                    excludedRootPaths,
                    fingerprintGitPaths,
                    discoveryContext: gitDiscoveryContext,
                    cancellationToken: cancellationToken);
            }
        }

        /// <summary>
        /// JSON options used for compact nullable metadata blobs.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(Settings.DefaultSerializerOptions) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Builds the structured candidate set for scoped workspace diff capture.
        /// </summary>
        internal static WorkspaceDiffCaptureScope CreateWorkspaceDiffCaptureScope(
            TransformTarget target,
            IReadOnlyList<string> observedWritePaths,
            WorkspaceChangeSet workspaceChanges = null)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            var pathComparer = workspaceChanges?.Comparer ?? StringComparer.OrdinalIgnoreCase;
            var concretePaths = new HashSet<string>(pathComparer);
            var policyFilters = new HashSet<string>(pathComparer);
            var discoveredPaths = new HashSet<string>(pathComparer);
            AddIssueCaptureCandidates(target, concretePaths);
            AddContractIncludeCandidates(target, concretePaths, policyFilters);
            foreach (var observedPath in observedWritePaths ?? []) {
                AddCandidate(concretePaths, observedPath);
            }
            foreach (var discoveredPath in workspaceChanges?.ChangedPaths ?? []) {
                AddCandidate(concretePaths, discoveredPath);
                AddCandidate(discoveredPaths, discoveredPath);
            }
            foreach (var discoveredChange in workspaceChanges?.CurrentGitChanges ?? []) {
                AddCandidate(concretePaths, discoveredChange.Path);
            }
            return new WorkspaceDiffCaptureScope {
                ConcreteCapturePaths = [.. concretePaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)],
                PolicyFilterPaths = [.. policyFilters.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)],
                GitDiscoveredCapturePaths = discoveredPaths,
                GitDiscoveredChanges = workspaceChanges?.CurrentGitChanges ?? [],
                GitDiscoveryContext = workspaceChanges?.GitDiscoveryContext,
                IgnoreCase = GitUtils.IsCaseInsensitive(pathComparer)
            };
        }

        /// <summary>
        /// Adds in-scope issue-file candidates for this target.
        /// </summary>
        private static void AddIssueCaptureCandidates(TransformTarget target, HashSet<string> candidates)
        {
            if (target?.Root is null) {
                return;
            }
            var captures = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                .LoadLatestScopeIssueCaptures(target.Root);
            foreach (var issueFile in captures.SelectMany(capture => capture.IssueFiles ?? [])) {
                if (!issueFile.InScope
                    || string.IsNullOrWhiteSpace(issueFile.FilePath)
                    || (!string.IsNullOrWhiteSpace(issueFile.TargetId)
                        && !string.Equals(issueFile.TargetId, target.Id, StringComparison.OrdinalIgnoreCase))) {
                    continue;
                }
                AddCandidate(candidates, issueFile.FilePath);
            }
        }

        /// <summary>
        /// Adds explicit structured contract include candidates.
        /// </summary>
        private static void AddContractIncludeCandidates(
            TransformTarget target,
            HashSet<string> concretePaths,
            HashSet<string> policyFilters)
        {
            foreach (var include in target?.Root?.LoadTransformContract()?.Scope?.Include ?? []) {
                AddCandidate(IsBroadPolicyFilter(target, include) ? policyFilters : concretePaths, include);
            }
        }

        /// <summary>
        /// Adds one raw candidate path after lightweight normalization.
        /// </summary>
        private static void AddCandidate(HashSet<string> candidates, string path)
        {
            path = path.TrimToNull();
            if (path is null) {
                return;
            }
            candidates.Add(path);
        }

        /// <summary>
        /// Returns true when a contract include describes policy scope instead of one concrete file.
        /// </summary>
        private static bool IsBroadPolicyFilter(TransformTarget target, string path)
        {
            path = path.TrimToNull();
            if (path is null) {
                return false;
            }
            var normalized = PathUtils.NormalizePathToUnixStyle(path).Trim();
            if (HasPathSpecPattern(normalized) || normalized.EndsWith('/')) {
                return true;
            }
            var absolutePath = PathUtils.IsAbsolute(path)
                ? path
                : Path.Combine(target.WorkspaceDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
            return Directory.Exists(absolutePath);
        }

        /// <summary>
        /// Creates the workspace change provider used by transform execution.
        /// </summary>
        internal static IWorkspaceChangeProvider CreateWorkspaceChangeProvider(TransformTarget target) =>
            new GitWorkspaceChangeProvider(target ?? throw new ArgumentNullException(nameof(target)));

        /// <summary>
        /// Resolves the repository scope and state-directory exclusions used by git status snapshots.
        /// </summary>
        /// <param name="target">Transform target whose workspace scope is resolved.</param>
        /// <param name="gitDiscoveryContext">Metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>The resolved Git workspace status scope.</returns>
        private static async Task<GitWorkspaceStatusScope> ResolveGitWorkspaceStatusScopeAsync(
            TransformTarget target,
            GitDiscoveryContext gitDiscoveryContext,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            cancellationToken.ThrowIfCancellationRequested();
            var repositoryLocation = await GitUtils.GetRequiredRepositoryLocationAsync(
                target.WorkspaceDirectory,
                discoveryContext: gitDiscoveryContext,
                cancellationToken: cancellationToken);
            var excludedRootPaths = GetTransformStateRootRelativePaths(
                repositoryLocation.GitRoot,
                repositoryLocation.ScopePath,
                target.WorkspaceDirectory,
                target.Root?.StateDirectory);
            return new GitWorkspaceStatusScope(
                repositoryLocation.GitRoot,
                repositoryLocation.ScopePath,
                excludedRootPaths);
        }

        /// <summary>
        /// Captures one workspace diff snapshot and emits its lifecycle event.
        /// </summary>
        internal static async Task<WorkspaceDiffResult> CaptureWorkspaceDiffSnapshotAsync(
            ICopilotSession session,
            TransformTarget target,
            TransformEventSink eventSink,
            int pass,
            string queueItemId,
            int? queueAttempt,
            string phase,
            bool required,
            WorkspaceDiffCaptureScope captureScope = null,
            IReadOnlyList<TransformCurrentFileDiff> reusableCurrentDiffs = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(session, nameof(session));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            phase = phase.TrimToNull() ?? "unknown";
            var preferredCaptureBackend = session is not ScriptedCopilotHost.Session
                ? "git-scoped-names-first"
                : "session-full-workspace";
            try {
                string captureBackend = preferredCaptureBackend;
                WorkspaceDiffResult diff = null;
                GitWorkspaceDiffCaptureResult gitCapture = null;
                if (session is not ScriptedCopilotHost.Session) {
                    gitCapture = await CaptureGitWorkspaceDiffSnapshotAsync(
                        target,
                        captureScope,
                        reusableCurrentDiffs,
                        cancellationToken);
                    diff = gitCapture.Diff;
                    captureBackend = gitCapture.CaptureBackend;
                }
                else {
                    diff = await session.DiffWorkspaceAsync(WorkspaceDiffMode.Unstaged, cancellationToken);
                }
                if (diff is null) {
                    throw new InvalidOperationException("Copilot session did not return a workspace diff.");
                }
                eventSink?.Emit(
                    TransformEventKinds.Evidence.Workspace.Diff.Completed,
                    new TransformEventEmitOptions {
                        IterationId = target.Root.QueueState?.IterationId,
                        TargetId = target.Id,
                        QueueItemId = queueItemId,
                        QueueAttempt = queueAttempt,
                        Pass = pass,
                        Severity = "info",
                        Status = "completed",
                        Summary = $"Workspace diff {phase} capture completed.",
                        Attributes = new {
                            phase,
                            source = SourceWorkspaceDiff,
                            requestedMode = diff.RequestedMode,
                            actualMode = diff.Mode,
                            baseBranch = diff.BaseBranch,
                            changeCount = diff.Changes?.Count ?? 0,
                            captureBackend,
                            scopedPathSpecCount = gitCapture?.ScopedPathSpecCount,
                            concreteCapturePathCount = gitCapture?.ConcreteCapturePathCount ?? captureScope?.ConcreteCapturePaths?.Count,
                            policyFilterCount = gitCapture?.PolicyFilterPathCount ?? captureScope?.PolicyFilterPaths?.Count,
                            skippedBroadCandidateCount = gitCapture?.SkippedBroadCandidateCount ?? captureScope?.PolicyFilterPaths?.Count,
                            effectiveGitScan = gitCapture is not null ? "explicit-paths-only" : null,
                            reusedDiffCount = gitCapture?.ReusedDiffCount,
                            generatedDiffCount = gitCapture?.GeneratedDiffCount
                        }
                    });
                return diff;
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (Exception ex) {
                eventSink?.Emit(
                    TransformEventKinds.Evidence.Workspace.Diff.Failed,
                    new TransformEventEmitOptions {
                        IterationId = target.Root.QueueState?.IterationId,
                        TargetId = target.Id,
                        QueueItemId = queueItemId,
                        QueueAttempt = queueAttempt,
                        Pass = pass,
                        Severity = required ? "error" : "warning",
                        Status = "failed",
                        Summary = $"Workspace diff {phase} capture failed.",
                        Reason = ex.Message,
                        Attributes = new {
                            phase,
                            source = SourceWorkspaceDiff,
                            requestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                            captureBackend = preferredCaptureBackend,
                            exceptionType = ex.GetType().Name,
                            required
                        }
                    });
                if (required) {
                    throw;
                }
                return null;
            }
        }

        /// <summary>
        /// Selects requested or saved endpoints without resolving Git references.
        /// </summary>
        internal static (string FromRef, string ToRef) SelectExistingChangeComparison(
            TransformExistingChangeSource previous,
            string fromCommit,
            string toCommit) =>
            (fromCommit ?? previous?.BaseCommit,
                toCommit ?? (fromCommit is null ? previous?.ToRef : null));

        /// <summary>
        /// Captures existing changes, analyzing each file before releasing its endpoint source.
        /// </summary>
        internal static async Task<TransformFileEvidenceCapture> CaptureExistingChangesAsync(
            TransformTarget target,
            string fromCommit,
            string toCommit,
            Action<FileChange> analyzeFile,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(analyzeFile);
            var scope = await ResolveGitWorkspaceStatusScopeAsync(target, new GitDiscoveryContext(), cancellationToken);
            var previous = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                .LoadExistingChangeSource(target.Root.Id, target.Id);
            var head = await GitUtils.ResolveCommitAsync(scope.GitRoot, "HEAD", cancellationToken);
            var (fromRef, toRef) = SelectExistingChangeComparison(previous, fromCommit, toCommit);
            var endpoint = toRef is null
                ? null
                : await GitUtils.ResolveCommitAsync(scope.GitRoot, toRef, cancellationToken);
            var baseline = fromRef ?? head;
            if (fromCommit is not null) {
                if (endpoint is not null && string.Equals(fromRef, $"{toRef}^", StringComparison.Ordinal)) {
                    // Resolve a parent-to-commit pair from one pinned endpoint, including root commits.
                    baseline = await GitUtils.GetCommitParentOrEmptyTreeAsync(scope.GitRoot, endpoint, cancellationToken);
                    toRef = endpoint;
                }
                else {
                    baseline = await GitUtils.ResolveCommitAsync(scope.GitRoot, fromRef, cancellationToken);
                }
            }
            var source = new TransformExistingChangeSource(baseline, head, endpoint, toRef);
            var comparer = await GitUtils.GetPathComparerAsync(scope.GitRoot, cancellationToken: cancellationToken);
            var paths = await GitUtils.GetChangedPathsAgainstHeadAsync(
                scope.GitRoot,
                scope.ScopePath,
                baseCommit: baseline,
                headCommit: endpoint,
                excludedRootPaths: scope.ExcludedRootPaths,
                pathComparer: comparer,
                cancellationToken: cancellationToken);
            var changes = new List<TransformFileEvidenceChange>();
            foreach (var path in paths.OrderBy(
                path => Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, path.Path)),
                StringComparer.OrdinalIgnoreCase)) {
                cancellationToken.ThrowIfCancellationRequested();
                var absolutePath = Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, path.Path));
                if (!IsInTargetScope(target, absolutePath)) {
                    continue;
                }
                var oldPath = path.OldPath is null ? null : Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, path.OldPath));
                var kind = ParseChangeType(ToWorkspaceDiffChangeType(path.Status));
                var patch = await GitUtils.GetDiffAgainstHeadAsync(
                    scope.GitRoot,
                    scope.ScopePath,
                    path.GitPath,
                    oldGitPath: path.OldGitPath,
                    baseCommit: baseline,
                    headCommit: endpoint,
                    isUntracked: path.IsUntracked,
                    cancellationToken: cancellationToken);
                var binary = patch.Contains("\nBinary files ", StringComparison.Ordinal);
                var submodule = IsSubmoduleDiff(patch);
                var bytes = kind is FileChangeKind.Deleted || submodule
                    ? []
                    : endpoint is not null
                        ? await GitUtils.ReadCommitFileBytesAsync(scope.GitRoot, endpoint, path.GitPath, MaxEditSnapshotBytes, cancellationToken)
                        : ReadExistingFileBytes(absolutePath);
                using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
                var after = binary || submodule ? string.Empty : reader.ReadToEnd();
                var parsed = UnifiedDiff.Parse(patch);
                if (!submodule && parsed.Count == 1 && parsed[0].Hunks.Count > 0
                    && !UnifiedDiff.TryReconstructSources(
                        after, patch, parsed[0].Hunks, kind is not FileChangeKind.Deleted,
                        out _, out _)) {
                    throw new InvalidOperationException($"Source `{path.Path}` changed during diff capture. Retry the review.");
                }
                var summary = ParseDiff(patch);
                analyzeFile(new FileChange {
                    WorkspacePath = absolutePath,
                    ChangeKind = kind,
                    RawPatch = patch,
                    AfterSourceText = after
                });
                changes.Add(new TransformFileEvidenceChange {
                    Ordinal = changes.Count,
                    Path = absolutePath,
                    OldPath = oldPath,
                    ChangeType = kind,
                    Diff = patch,
                    DiffDigest = HashUtils.GetSha256DigestOrNull(patch),
                    HunksJson = summary.HunksJson,
                    AddedLineCount = summary.AddedLineCount,
                    DeletedLineCount = summary.DeletedLineCount,
                    FileSha256 = kind is FileChangeKind.Deleted || submodule ? null : HashUtils.GetSha256Digest(bytes),
                    FileSize = kind is FileChangeKind.Deleted || submodule ? null : bytes.Length,
                    Extension = Path.GetExtension(absolutePath),
                    Language = Path.GetExtension(absolutePath).TrimStart('.').ToLowerInvariant(),
                    EvidenceStatus = SourceExistingChanges,
                    ReasonCode = binary || submodule ? "metadata-only" : endpoint is not null ? "commit-range" : "working-tree"
                });
            }
            if (endpoint is null) {
                var finalPaths = await GitUtils.GetChangedPathsAgainstHeadAsync(
                    scope.GitRoot,
                    scope.ScopePath,
                    baseCommit: baseline,
                    excludedRootPaths: scope.ExcludedRootPaths,
                    pathComparer: comparer,
                    cancellationToken: cancellationToken);
                if (!paths.SequenceEqual(finalPaths)) {
                    throw new InvalidOperationException("Working-tree changes changed during capture. Retry the review.");
                }
                foreach (var change in changes) {
                    if (change.FileSha256 is not null && !string.Equals(
                        change.FileSha256, HashUtils.GetSha256Digest(ReadExistingFileBytes(change.Path)), StringComparison.Ordinal)) {
                        throw new InvalidOperationException($"Source `{change.Path}` changed during capture. Retry the review.");
                    }
                }
            }
            if (!string.Equals(head, await GitUtils.ResolveCommitAsync(scope.GitRoot, "HEAD", cancellationToken), StringComparison.Ordinal)) {
                throw new InvalidOperationException("HEAD changed during diff capture. Retry the review.");
            }
            return new TransformFileEvidenceCapture {
                CaptureId = $"fec_{Guid.NewGuid():N}",
                IterationId = target.Root.QueueState.IterationId,
                TargetId = target.Id,
                Source = SourceExistingChanges,
                CapturedAt = DateTime.UtcNow,
                Status = StatusCaptured,
                RequestedMode = endpoint is not null ? "commit-range" : "working-tree",
                ActualMode = endpoint is not null ? "git-commit-range" : "git-working-tree",
                BaseBranch = baseline,
                WorkspaceJson = JsonSerializer.Serialize(source, JsonOptions),
                ChangedFileCount = changes.Count,
                FinalChangeCount = changes.Count,
                Changes = changes
            };
        }

        /// <summary>
        /// Reads bounded source bytes, preserving a symbolic link's target text.
        /// </summary>
        private static byte[] ReadExistingFileBytes(string path)
        {
            var file = new FileInfo(path);
            if (file.LinkTarget is not null) {
                return Encoding.UTF8.GetBytes(file.LinkTarget);
            }
            using var stream = File.OpenRead(path);
            var length = stream.Length;
            if (length > MaxEditSnapshotBytes) {
                throw new InvalidOperationException($"Source `{path}` exceeds the supported snapshot size.");
            }
            var bytes = new byte[checked((int)length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) {
                throw new InvalidOperationException($"Source `{path}` grew during diff capture. Retry the review.");
            }
            return bytes;
        }

        /// <summary>
        /// Detects Git submodule entries from their file-mode metadata.
        /// </summary>
        internal static bool IsSubmoduleDiff(string patch)
        {
            foreach (var line in (patch ?? string.Empty).Split('\n')) {
                if (line.EndsWith(" 160000", StringComparison.Ordinal)
                    && (line.StartsWith("index ", StringComparison.Ordinal)
                        || line.StartsWith("new file mode ", StringComparison.Ordinal)
                        || line.StartsWith("deleted file mode ", StringComparison.Ordinal)
                        || line.StartsWith("old mode ", StringComparison.Ordinal)
                        || line.StartsWith("new mode ", StringComparison.Ordinal))) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Captures current Git changes for explicit paths, or the complete target when paths is null.
        /// </summary>
        internal static async Task<TransformFileEvidenceCapture> CaptureWorkingCurrentAsync(
            long? iterationId,
            TransformTarget target,
            int pass,
            IReadOnlyList<string> paths,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            if (paths is null) {
                var repository = await GitUtils.GetRequiredRepositoryLocationAsync(
                    target.WorkspaceDirectory, cancellationToken: cancellationToken);
                var source = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                    .LoadExistingChangeSource(target.Root.Id, target.Id);
                var changed = await GitUtils.GetChangedPathsAgainstHeadAsync(
                    repository.GitRoot, repository.ScopePath, baseCommit: source?.BaseCommit,
                    excludedRootPaths: GetTransformStateRootRelativePaths(
                        repository.GitRoot, repository.ScopePath, target.WorkspaceDirectory, target.Root.StateDirectory),
                    cancellationToken: cancellationToken);
                var discovered = new List<string>();
                foreach (var file in changed) {
                    discovered.Add(file.Path);
                    if (file.OldPath is not null) discovered.Add(file.OldPath);
                }
                paths = discovered;
            }
            var captureScope = new WorkspaceDiffCaptureScope {
                ConcreteCapturePaths = paths
            };
            var gitCapture = await CaptureGitWorkspaceDiffSnapshotAsync(
                target,
                captureScope,
                reusableCurrentDiffs: null,
                cancellationToken: cancellationToken);
            return CreateWorkspaceDiffCapture(
                $"fec_{Guid.NewGuid():N}",
                iterationId,
                target,
                pass,
                DateTime.UtcNow,
                workspace: null,
                workspaceErrorMessage: null,
                baselineDiff: null,
                gitCapture.Diff) with {
                    Status = StatusWorking
                };
        }

        /// <summary>
        /// Creates a captured zero-change file evidence result when no allowed write-capable tool ran.
        /// </summary>
        internal static async Task<TransformFileEvidenceCapture> CaptureNoWriteActivityAsync(
            ICopilotSession session,
            long? iterationId,
            TransformTarget target,
            int pass,
            TransformEventSink eventSink,
            string queueItemId,
            int? queueAttempt,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(session, nameof(session));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            if (TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                .LoadExistingChangeSource(target.Root.Id, target.Id) is not null) {
                var existingCapture = await CaptureWorkingCurrentAsync(iterationId, target, pass, [], cancellationToken);
                return existingCapture with { Status = StatusCaptured };
            }
            var captureId = $"fec_{Guid.NewGuid():N}";
            var capturedAt = DateTime.UtcNow;
            CopilotWorkspaceInfo workspace = null;
            string workspaceErrorMessage = null;
            try {
                workspace = await session.GetWorkspaceAsync(cancellationToken);
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (Exception ex) {
                workspaceErrorMessage = ex.Message;
            }
            eventSink?.Emit(
                TransformEventKinds.Evidence.Workspace.Diff.Completed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass,
                    Severity = "debug",
                    Status = "skipped",
                    Summary = "Workspace diff capture skipped because no write-capable tool activity was allowed.",
                    Reason = "no-write-capable-activity",
                    Attributes = new {
                        phase = "final",
                        source = SourceWorkspaceDiff,
                        requestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                        actualMode = "skipped-no-write-capable-activity",
                        changeCount = 0,
                        captureBackend = "skipped-no-write-capable-activity"
                    }
                });
            var capture = CreateCapture(
                captureId,
                iterationId,
                target,
                pass,
                capturedAt,
                source: SourceWorkspaceDiff,
                status: StatusCaptured,
                requestedMode: WorkspaceDiffMode.Unstaged.ToString(),
                actualMode: "skipped-no-write-capable-activity",
                baseBranch: null,
                workspace: workspace,
                workspaceErrorMessage: workspaceErrorMessage,
                changes: [],
                baselineChangeCount: 0,
                finalChangeCount: 0,
                preexistingUnchangedCount: 0);
            return ReconcileEditSnapshots(target, iterationId, pass, capture);
        }

        /// <summary>
        /// Captures a workspace diff by first asking git for changed tracked paths, then diffing only those paths.
        /// </summary>
        private static async Task<GitWorkspaceDiffCaptureResult> CaptureGitWorkspaceDiffSnapshotAsync(
            TransformTarget target,
            WorkspaceDiffCaptureScope captureScope,
            IReadOnlyList<TransformCurrentFileDiff> reusableCurrentDiffs,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            captureScope ??= new WorkspaceDiffCaptureScope();
            var database = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath);
            var existingSource = database.LoadExistingChangeSource(target.Root.Id, target.Id);
            if (existingSource is not null) {
                var paths = new HashSet<string>(captureScope.ConcreteCapturePaths ?? [], captureScope.Comparer);
                var discovered = new HashSet<string>(captureScope.GitDiscoveredCapturePaths ?? new HashSet<string>(), captureScope.Comparer);
                foreach (var file in database.LoadTargetExecutionSnapshot(target.Root, target.Id, includePatchContent: false).CurrentFileDiffs) {
                    AddCandidate(paths, file.FilePath);
                    AddCandidate(paths, file.OldPath);
                    AddCandidate(discovered, file.FilePath);
                }
                captureScope = captureScope with { ConcreteCapturePaths = [.. paths], GitDiscoveredCapturePaths = discovered };
            }
            if ((captureScope.ConcreteCapturePaths?.Count ?? 0) == 0) {
                return new GitWorkspaceDiffCaptureResult(
                    new WorkspaceDiffResult {
                        PathRoot = target.WorkspaceDirectory,
                        RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                        Mode = "git-head-scoped-empty",
                        BaseBranch = null,
                        Changes = []
                    },
                    "git-scoped-empty",
                    ScopedPathSpecCount: 0,
                    ConcreteCapturePathCount: 0,
                    PolicyFilterPathCount: captureScope.PolicyFilterPaths?.Count ?? 0,
                    SkippedBroadCandidateCount: captureScope.PolicyFilterPaths?.Count ?? 0);
            }
            var gitDiscoveryContext = captureScope.GitDiscoveryContext
                ?? new GitDiscoveryContext();
            var repositoryLocation = await GitUtils.GetRequiredRepositoryLocationAsync(
                target.WorkspaceDirectory,
                discoveryContext: gitDiscoveryContext,
                cancellationToken: cancellationToken);
            var gitRoot = repositoryLocation.GitRoot;
            var scopePath = repositoryLocation.ScopePath;
            var excludedRootPaths = GetTransformStateRootRelativePaths(gitRoot, scopePath, target.WorkspaceDirectory, target.Root?.StateDirectory);
            var scopedPathSpecs = ResolveScopedRootPathSpecs(
                gitRoot,
                scopePath,
                target.WorkspaceDirectory,
                captureScope.ConcreteCapturePaths,
                captureScope.GitDiscoveredCapturePaths,
                captureScope.Comparer);
            var skippedConcretePathCount = Math.Max(0, (captureScope.ConcreteCapturePaths?.Count ?? 0) - scopedPathSpecs.Count);
            var skippedBroadCandidateCount = (captureScope.PolicyFilterPaths?.Count ?? 0) + skippedConcretePathCount;
            IReadOnlyList<GitChangedPath> changedPaths = scopedPathSpecs.Count == 0
                ? []
                : await GitUtils.GetChangedPathsAgainstHeadAsync(
                    gitRoot,
                    scopePath,
                    baseCommit: existingSource?.BaseCommit,
                    rootPathSpecs: scopedPathSpecs,
                    excludedRootPaths: excludedRootPaths,
                    pathComparer: captureScope.Comparer,
                    cancellationToken: cancellationToken);
            var nestedChanges = captureScope.GitDiscoveredChanges
                .Where(change => !string.IsNullOrWhiteSpace(change.Repository.OutputPrefix))
                .ToList();
            var captureBackend = GetGitWorkspaceDiffCaptureBackend(scopedPathSpecs.Count);
            if (changedPaths.Count == 0 && nestedChanges.Count == 0) {
                return new GitWorkspaceDiffCaptureResult(
                    new WorkspaceDiffResult {
                        PathRoot = target.WorkspaceDirectory,
                        RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                        Mode = ActualModeGitHead,
                        BaseBranch = null,
                        Changes = []
                    },
                    captureBackend,
                    scopedPathSpecs.Count,
                    captureScope.ConcreteCapturePaths?.Count ?? 0,
                    captureScope.PolicyFilterPaths?.Count ?? 0,
                    skippedBroadCandidateCount);
            }
            var reusableByPath = (reusableCurrentDiffs ?? [])
                .Where(file => !string.IsNullOrWhiteSpace(file?.FilePath))
                .ToDictionary(
                    file => PathUtils.Normalize(file.FilePath),
                    StringComparer.OrdinalIgnoreCase);
            var changes = new List<WorkspaceDiffFileChange>(changedPaths.Count + nestedChanges.Count);
            var capturedPaths = new HashSet<string>(captureScope.Comparer);
            int reusedDiffCount = 0;
            int generatedDiffCount = 0;
            foreach (var changedPath in changedPaths) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!capturedPaths.Add(changedPath.Path)) {
                    continue;
                }
                if (TryReuseCurrentDiff(target, changedPath, reusableByPath, out var reusable)) {
                    changes.Add(reusable);
                    reusedDiffCount++;
                    continue;
                }
                var diff = await GitUtils.GetDiffAgainstHeadAsync(
                    gitRoot,
                    scopePath,
                    changedPath.GitPath,
                    oldGitPath: existingSource is null ? null : changedPath.OldGitPath,
                    baseCommit: existingSource?.BaseCommit,
                    isUntracked: changedPath.IsUntracked,
                    cancellationToken: cancellationToken);
                changes.Add(new WorkspaceDiffFileChange {
                    Path = changedPath.Path,
                    OldPath = changedPath.OldPath,
                    ChangeType = ToWorkspaceDiffChangeType(changedPath.Status),
                    Diff = NormalizeWorkspaceDiffText(diff)
                });
                generatedDiffCount++;
            }
            foreach (var nestedChange in nestedChanges) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!capturedPaths.Add(nestedChange.Path)) {
                    continue;
                }
                var targetChange = nestedChange.Change with {
                    Path = nestedChange.Path,
                    OldPath = nestedChange.OldPath
                };
                if (TryReuseCurrentDiff(target, targetChange, reusableByPath, out var reusable)) {
                    changes.Add(reusable);
                    reusedDiffCount++;
                    continue;
                }
                var diff = await GitUtils.GetDiffAgainstHeadAsync(
                    nestedChange.Repository.GitRoot,
                    nestedChange.Repository.ScopePath,
                    nestedChange.Change.GitPath,
                    isUntracked: nestedChange.Change.IsUntracked,
                    cancellationToken: cancellationToken);
                changes.Add(new WorkspaceDiffFileChange {
                    Path = nestedChange.Path,
                    OldPath = nestedChange.OldPath,
                    ChangeType = ToWorkspaceDiffChangeType(nestedChange.Change.Status),
                    Diff = NormalizeWorkspaceDiffText(diff)
                });
                generatedDiffCount++;
            }
            return new GitWorkspaceDiffCaptureResult(
                new WorkspaceDiffResult {
                    PathRoot = target.WorkspaceDirectory,
                    RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                    Mode = ActualModeGitHead,
                    BaseBranch = existingSource?.BaseCommit,
                    Changes = changes
                },
                captureBackend,
                scopedPathSpecs.Count,
                captureScope.ConcreteCapturePaths?.Count ?? 0,
                captureScope.PolicyFilterPaths?.Count ?? 0,
                skippedBroadCandidateCount,
                reusedDiffCount,
                generatedDiffCount);
        }

        /// <summary>
        /// Reuses one current patch when its path identity and working-tree content are unchanged.
        /// </summary>
        private static bool TryReuseCurrentDiff(
            TransformTarget target,
            GitChangedPath changedPath,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> reusableByPath,
            out WorkspaceDiffFileChange reusable)
        {
            reusable = null;
            var absolutePath = PathUtils.Normalize(Path.Combine(
                target.WorkspaceDirectory,
                changedPath.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!reusableByPath.TryGetValue(absolutePath, out var current)
                || string.IsNullOrWhiteSpace(current.RawPatch)) {
                return false;
            }
            var changeType = ToWorkspaceDiffChangeType(changedPath.Status);
            if (!Enum.TryParse<FileChangeKind>(changeType, ignoreCase: true, out var parsedChangeType)
                || current.ChangeType != parsedChangeType) {
                return false;
            }
            var oldPath = string.IsNullOrWhiteSpace(changedPath.OldPath)
                ? null
                : PathUtils.Normalize(Path.Combine(
                    target.WorkspaceDirectory,
                    changedPath.OldPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!string.Equals(
                    current.OldPath.TrimToNull(),
                    oldPath.TrimToNull(),
                    StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            if (parsedChangeType is FileChangeKind.Deleted) {
                if (File.Exists(absolutePath)) {
                    return false;
                }
            }
            else {
                var currentFileSha256 = HashUtils.GetFileSha256DigestOrNull(absolutePath);
                if (currentFileSha256 is null
                    || !string.Equals(current.FileSha256, currentFileSha256, StringComparison.OrdinalIgnoreCase)) {
                    return false;
                }
            }
            reusable = new WorkspaceDiffFileChange {
                Path = changedPath.Path,
                OldPath = changedPath.OldPath,
                ChangeType = changeType,
                Diff = current.RawPatch
            };
            return true;
        }

        /// <summary>
        /// Builds a concise backend label for scoped capture.
        /// </summary>
        private static string GetGitWorkspaceDiffCaptureBackend(int scopedPathSpecCount) =>
            scopedPathSpecCount == 0 ? "git-scoped-empty" : "git-scoped-names-first";

        /// <summary>
        /// Resolves candidate paths to safe repository-root path-specs for git.
        /// </summary>
        private static IReadOnlyList<string> ResolveScopedRootPathSpecs(
            string gitRoot,
            string scopePath,
            string workspaceDirectory,
            IReadOnlyList<string> candidatePaths,
            IReadOnlySet<string> gitDiscoveredPaths,
            StringComparer pathComparer)
        {
            var pathSpecs = new HashSet<string>(pathComparer);
            var normalizedGitRoot = PathUtils.Normalize(gitRoot);
            var normalizedWorkspaceDirectory = PathUtils.Normalize(workspaceDirectory);
            foreach (var candidate in candidatePaths ?? []) {
                var pathSpec = ResolveCandidateRootPathSpec(
                    normalizedGitRoot,
                    scopePath,
                    normalizedWorkspaceDirectory,
                    candidate,
                    gitDiscoveredPaths?.Contains(candidate) == true);
                if (pathSpec is not null) {
                    pathSpecs.Add(pathSpec);
                }
            }
            return [.. pathSpecs.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Converts one candidate path to a root-relative git path-spec, rejecting repo-sized candidates.
        /// </summary>
        private static string ResolveCandidateRootPathSpec(
            string gitRoot,
            string scopePath,
            string workspaceDirectory,
            string candidate,
            bool allowExistingDirectory)
        {
            candidate = candidate.TrimToNull();
            if (candidate is null) {
                return null;
            }
            string rootRelative;
            if (PathUtils.IsAbsolute(candidate)) {
                var normalizedCandidate = PathUtils.Normalize(candidate);
                if (!string.IsNullOrWhiteSpace(workspaceDirectory)
                    && PathUtils.IsUnderDirectory(normalizedCandidate, workspaceDirectory)) {
                    var workspaceRelative = Path.GetRelativePath(workspaceDirectory, normalizedCandidate);
                    rootRelative = string.IsNullOrWhiteSpace(scopePath) || scopePath is "."
                        ? workspaceRelative
                        : $"{scopePath.TrimEnd('/')}/{workspaceRelative}";
                }
                else if (PathUtils.IsUnderDirectory(normalizedCandidate, gitRoot)) {
                    rootRelative = Path.GetRelativePath(gitRoot, normalizedCandidate);
                }
                else {
                    return null;
                }
            }
            else {
                var normalizedCandidate = PathUtils.NormalizePathToUnixStyle(candidate).Trim().TrimStart('/');
                while (normalizedCandidate.StartsWith("./", StringComparison.Ordinal)) {
                    normalizedCandidate = normalizedCandidate[2..];
                }
                if (IsUnsafeScopedPathSpec(normalizedCandidate)) {
                    return null;
                }
                rootRelative = string.IsNullOrWhiteSpace(scopePath) || scopePath is "."
                    ? normalizedCandidate
                    : $"{scopePath.TrimEnd('/')}/{normalizedCandidate}";
            }
            rootRelative = PathUtils.NormalizePathToUnixStyle(rootRelative).Trim('/');
            if (IsUnsafeScopedPathSpec(rootRelative)
                || (!allowExistingDirectory && IsExistingDirectoryPathSpec(gitRoot, rootRelative))) {
                return null;
            }
            return rootRelative;
        }

        /// <summary>
        /// Returns true for path-specs that would broaden capture to the whole repository.
        /// </summary>
        private static bool IsUnsafeScopedPathSpec(string pathSpec)
        {
            pathSpec = PathUtils.NormalizePathToUnixStyle(pathSpec?.Trim() ?? string.Empty).Trim('/');
            if (string.IsNullOrWhiteSpace(pathSpec)
                || pathSpec is "." or "*" or "**" or "**/*") {
                return true;
            }
            if (HasPathSpecPattern(pathSpec)) {
                return true;
            }
            return pathSpec.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => segment is "." or "..");
        }

        /// <summary>
        /// Returns true when a path contains git path-spec wildcard syntax.
        /// </summary>
        private static bool HasPathSpecPattern(string path) =>
            PathUtils.NormalizePathToUnixStyle(path?.Trim() ?? string.Empty).IndexOfAny(['*', '?', '[']) >= 0;

        /// <summary>
        /// Returns true when a candidate resolves to a directory and would broaden git discovery.
        /// </summary>
        private static bool IsExistingDirectoryPathSpec(string gitRoot, string rootRelativePathSpec)
        {
            if (string.IsNullOrWhiteSpace(gitRoot) || string.IsNullOrWhiteSpace(rootRelativePathSpec)) {
                return false;
            }
            var candidatePath = Path.Combine(
                gitRoot,
                rootRelativePathSpec.Replace('/', Path.DirectorySeparatorChar));
            return Directory.Exists(candidatePath);
        }

        /// <summary>
        /// Maps git name-status codes to workspace diff change type strings.
        /// </summary>
        private static string ToWorkspaceDiffChangeType(string status)
        {
            var statusKind = string.IsNullOrWhiteSpace(status) ? '\0' : char.ToUpperInvariant(status[0]);
            return statusKind switch {
                'A' => "created",
                'D' => "deleted",
                'R' => "renamed",
                _ => "modified"
            };
        }

        /// <summary>
        /// Returns git root-relative paths for configured transform state when it lives under the repository.
        /// </summary>
        private static IReadOnlyList<string> GetTransformStateRootRelativePaths(
            string gitRoot,
            string scopePath,
            string workspaceDirectory,
            string stateDirectory)
        {
            if (string.IsNullOrWhiteSpace(gitRoot) || string.IsNullOrWhiteSpace(stateDirectory)) {
                return [];
            }
            var normalizedGitRoot = PathUtils.Normalize(gitRoot);
            var normalizedStateDirectory = PathUtils.Normalize(stateDirectory);
            string relativeStatePath;
            if (PathUtils.TryGetRelativePathUnderDirectory(normalizedStateDirectory, workspaceDirectory, out var workspaceRelative)) {
                relativeStatePath = string.IsNullOrWhiteSpace(scopePath) || scopePath is "."
                    ? workspaceRelative
                    : $"{scopePath.TrimEnd('/')}/{workspaceRelative}";
            }
            else if (PathUtils.TryGetRelativePathUnderDirectory(normalizedStateDirectory, normalizedGitRoot, out var gitRelative)) {
                relativeStatePath = gitRelative;
            }
            else {
                return [];
            }
            relativeStatePath = PathUtils.NormalizeRelativePathForComparison(relativeStatePath);
            return string.IsNullOrWhiteSpace(relativeStatePath) || relativeStatePath is "."
                ? []
                : [relativeStatePath];
        }

        /// <summary>
        /// Captures changed-file evidence by comparing before/after workspace diff snapshots.
        /// </summary>
        internal static async Task<TransformFileEvidenceCapture> CaptureDeltaAsync(
            ICopilotSession session,
            long? iterationId,
            TransformTarget target,
            WorkspaceDiffResult baselineDiff,
            WorkspaceDiffResult finalDiff,
            int pass,
            CancellationToken cancellationToken)
        {
            var captures = await CaptureDeltaSetAsync(
                session,
                iterationId,
                target,
                baselineDiff,
                finalDiff,
                pass,
                includeCurrent: false,
                cancellationToken);
            return captures.Delta;
        }

        /// <summary>
        /// Captures a target pass delta and complete current diff from the same final workspace snapshot.
        /// Edit-hook reconciliation runs once and any git-missed rows are retained in both projections.
        /// </summary>
        internal static Task<TransformFileEvidenceCaptureSet> CaptureDeltaAndCurrentAsync(
            ICopilotSession session,
            long? iterationId,
            TransformTarget target,
            WorkspaceDiffResult baselineDiff,
            WorkspaceDiffResult finalDiff,
            int pass,
            CancellationToken cancellationToken) =>
            CaptureDeltaSetAsync(
                session,
                iterationId,
                target,
                baselineDiff,
                finalDiff,
                pass,
                includeCurrent: true,
                cancellationToken);

        /// <summary>
        /// Creates file-evidence projections while sharing workspace metadata and edit-hook reconciliation.
        /// </summary>
        private static async Task<TransformFileEvidenceCaptureSet> CaptureDeltaSetAsync(
            ICopilotSession session,
            long? iterationId,
            TransformTarget target,
            WorkspaceDiffResult baselineDiff,
            WorkspaceDiffResult finalDiff,
            int pass,
            bool includeCurrent,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(session, nameof(session));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            var captureId = $"fec_{Guid.NewGuid():N}";
            var capturedAt = DateTime.UtcNow;
            CopilotWorkspaceInfo workspace = null;
            string workspaceErrorMessage = null;
            try {
                workspace = await session.GetWorkspaceAsync(cancellationToken);
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (Exception ex) {
                workspace = null;
                workspaceErrorMessage = ex.Message;
            }
            if (finalDiff is null) {
                var failed = CreateCapture(
                    captureId,
                    iterationId,
                    target,
                    pass,
                    capturedAt,
                    source: SourceWorkspaceDiff,
                    status: "failed",
                    requestedMode: WorkspaceDiffMode.Unstaged.ToString(),
                    actualMode: null,
                    baseBranch: null,
                    workspace: workspace,
                    workspaceErrorMessage: workspaceErrorMessage,
                    changes: [],
                    baselineChangeCount: baselineDiff?.Changes?.Count ?? 0,
                    finalChangeCount: 0,
                    preexistingUnchangedCount: 0,
                    errorCode: "workspace-final-diff-unavailable",
                    errorMessage: "Final Copilot workspace diff is unavailable.");
                return new TransformFileEvidenceCaptureSet(failed, includeCurrent ? failed : null);
            }
            var deltaCapture = CreateWorkspaceDiffCapture(
                captureId,
                iterationId,
                target,
                pass,
                capturedAt,
                workspace,
                workspaceErrorMessage,
                baselineDiff,
                finalDiff);
            var reconciledDelta = ReconcileEditSnapshots(target, iterationId, pass, deltaCapture);
            if (!includeCurrent) {
                return new TransformFileEvidenceCaptureSet(reconciledDelta, null);
            }
            var currentCapture = CreateWorkspaceDiffCapture(
                $"fec_{Guid.NewGuid():N}",
                iterationId,
                target,
                pass,
                capturedAt,
                workspace,
                workspaceErrorMessage,
                baselineDiff: null,
                finalDiff);
            return new TransformFileEvidenceCaptureSet(
                reconciledDelta,
                MergeMissingEvidenceChanges(currentCapture, reconciledDelta));
        }

        /// <summary>
        /// Adds edit-hook rows absent from the full git snapshot without replacing authoritative current patches.
        /// </summary>
        private static TransformFileEvidenceCapture MergeMissingEvidenceChanges(
            TransformFileEvidenceCapture current,
            TransformFileEvidenceCapture reconciledDelta)
        {
            var changes = (current?.Changes ?? []).ToList();
            var paths = changes
                .Where(change => !string.IsNullOrWhiteSpace(change.Path))
                .Select(change => PathUtils.Normalize(change.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var change in reconciledDelta?.Changes ?? []) {
                if (string.IsNullOrWhiteSpace(change.Path) || !paths.Add(PathUtils.Normalize(change.Path))) {
                    continue;
                }
                changes.Add(change with { Ordinal = changes.Count });
            }
            return current with {
                ChangedFileCount = changes.Count,
                Changes = changes
            };
        }

        /// <summary>
        /// Converts rich evidence rows into the latest lightweight changed-file projection.
        /// </summary>
        internal static IReadOnlyList<FileTransform> ToChangedFiles(TransformFileEvidenceCapture capture) =>
            !string.Equals(capture?.Status, StatusCaptured, StringComparison.OrdinalIgnoreCase)
                || !(string.Equals(capture.Source, SourceWorkspaceDiff, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(capture.Source, SourceExistingChanges, StringComparison.OrdinalIgnoreCase))
                ? []
                : [.. (capture.Changes ?? [])
                .Where(change => !string.IsNullOrWhiteSpace(change.Path))
                .OrderBy(change => change.Ordinal)
                .Select(change => new FileTransform(
                    change.Path,
                    change.ChangeType,
                    change.OldPath,
                    capture.CaptureId))];

        /// <summary>
        /// Builds an authoritative capture from before/after workspace diffs.
        /// </summary>
        private static TransformFileEvidenceCapture CreateWorkspaceDiffCapture(
            string captureId,
            long? iterationId,
            TransformTarget target,
            int pass,
            DateTime capturedAt,
            CopilotWorkspaceInfo workspace,
            string workspaceErrorMessage,
            WorkspaceDiffResult baselineDiff,
            WorkspaceDiffResult finalDiff)
        {
            var (changes, preexistingUnchangedCount) = BuildWorkspaceDiffDeltaChanges(target, workspace, baselineDiff, finalDiff);
            return CreateCapture(
                captureId,
                iterationId,
                target,
                pass,
                capturedAt,
                source: SourceWorkspaceDiff,
                status: StatusCaptured,
                requestedMode: finalDiff.RequestedMode,
                actualMode: finalDiff.Mode,
                baseBranch: finalDiff.BaseBranch,
                workspace: workspace,
                workspaceErrorMessage: workspaceErrorMessage,
                changes: changes,
                baselineChangeCount: baselineDiff?.Changes?.Count ?? 0,
                finalChangeCount: finalDiff?.Changes?.Count ?? 0,
                preexistingUnchangedCount: preexistingUnchangedCount);
        }

        /// <summary>
        /// Merges workspace-diff-missed hook snapshots into the same evidence capture.
        /// </summary>
        private static TransformFileEvidenceCapture ReconcileEditSnapshots(
            TransformTarget target,
            long? iterationId,
            int pass,
            TransformFileEvidenceCapture capture)
        {
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            var snapshots = database.LoadEditSnapshots(target.Root, target.Id, iterationId, pass);
            if (snapshots.Count == 0) {
                return capture;
            }
            try {
                var capturedPaths = new HashSet<string>(
                    capture.Changes
                        .Where(change => !string.IsNullOrWhiteSpace(change.Path))
                        .Select(change => PathUtils.Normalize(change.Path)),
                    StringComparer.OrdinalIgnoreCase);
                var changes = capture.Changes.ToList();
                var hookProjectedFileCount = snapshots
                    .Select(snapshot => snapshot.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var skippedSnapshotCount = snapshots.Count(snapshot => string.Equals(snapshot.Status, "skipped", StringComparison.OrdinalIgnoreCase));
                int workspaceDiffMissedHookFileCount = 0;
                int synthesizedDiffCount = 0;
                int unchangedHookFileCount = 0;
                foreach (var snapshot in snapshots.OrderBy(snapshot => snapshot.Path, StringComparer.OrdinalIgnoreCase)) {
                    if (string.IsNullOrWhiteSpace(snapshot.Path)) {
                        continue;
                    }
                    var normalizedPath = PathUtils.Normalize(snapshot.Path);
                    if (capturedPaths.Contains(normalizedPath)) {
                        continue;
                    }
                    workspaceDiffMissedHookFileCount++;
                    if (!string.Equals(snapshot.Status, "captured", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    var synthesized = CreateSynthesizedChange(target, snapshot, changes.Count, out var unchanged);
                    if (unchanged) {
                        unchangedHookFileCount++;
                        continue;
                    }
                    if (synthesized is null) {
                        continue;
                    }
                    changes.Add(synthesized);
                    capturedPaths.Add(normalizedPath);
                    synthesizedDiffCount++;
                }
                return capture with {
                    ChangedFileCount = changes.Count,
                    Changes = changes,
                    HookProjectedFileCount = hookProjectedFileCount,
                    WorkspaceDiffMissedHookFileCount = workspaceDiffMissedHookFileCount,
                    SynthesizedDiffCount = synthesizedDiffCount,
                    SkippedSnapshotCount = skippedSnapshotCount,
                    UnchangedHookFileCount = unchangedHookFileCount
                };
            }
            finally {
                database.DeleteEditSnapshots(target.Root, target.Id, iterationId, pass);
            }
        }

        /// <summary>
        /// Creates one synthesized changed-file evidence row from a pre-edit snapshot and final content.
        /// </summary>
        private static TransformFileEvidenceChange CreateSynthesizedChange(
            TransformTarget target,
            TransformEditSnapshot snapshot,
            int ordinal,
            out bool unchanged)
        {
            unchanged = false;
            var path = PathUtils.Normalize(snapshot.Path);
            var baselineBytes = snapshot.BaselineContent ?? [];
            var finalExists = File.Exists(path);
            byte[] finalBytes = [];
            long? finalSize = null;
            if (finalExists) {
                var fileInfo = new FileInfo(path);
                finalSize = fileInfo.Length;
                if (fileInfo.Length > MaxEditSnapshotBytes) {
                    return null;
                }
                finalBytes = File.ReadAllBytes(path);
                if (DataUtils.IsBinary(finalBytes)) {
                    return null;
                }
            }
            if (baselineBytes.SequenceEqual(finalBytes)) {
                unchanged = true;
                return null;
            }
            var changeType = !snapshot.BaselineExists
                ? FileChangeKind.Created
                : !finalExists
                    ? FileChangeKind.Deleted
                    : FileChangeKind.Modified;
            var diff = CreateSynthesizedUnifiedDiff(
                target,
                path,
                baselineBytes,
                finalBytes,
                snapshot.BaselineExists,
                finalExists);
            var summary = ParseDiff(diff);
            var extension = Path.GetExtension(path).TrimToNull();
            return new TransformFileEvidenceChange {
                Ordinal = ordinal,
                Path = path,
                ChangeType = changeType,
                Diff = diff,
                DiffDigest = HashUtils.GetSha256DigestOrNull(diff),
                HunksJson = summary.HunksJson,
                AddedLineCount = summary.AddedLineCount,
                DeletedLineCount = summary.DeletedLineCount,
                FileSha256 = finalExists ? HashUtils.GetSha256DigestOrNull(finalBytes) : null,
                FileSize = finalSize,
                Language = extension?.TrimStart('.').ToLowerInvariant(),
                Extension = extension,
                EvidenceStatus = HookSynthesizedEvidenceStatus,
                ReasonCode = HookSynthesizedReasonCode,
                AttributesJson = JsonSerializer.Serialize(new {
                    provenance = SourceHookSynthesized,
                    visibleInWorkspaceDiff = false,
                    contentConfirmed = true,
                    toolName = snapshot.ToolName,
                    operation = snapshot.Operation,
                    baselineSha256 = snapshot.BaselineSha256,
                    finalSha256 = finalExists ? HashUtils.GetSha256DigestOrNull(finalBytes) : null,
                    baselineSize = snapshot.BaselineSize,
                    finalSize,
                    snapshotCapturedAt = snapshot.CapturedAt
                }, JsonOptions)
            };
        }

        /// <summary>
        /// Creates a canonical unified diff for a synthesized baseline-to-final change.
        /// </summary>
        private static string CreateSynthesizedUnifiedDiff(
            TransformTarget target,
            string path,
            byte[] baselineBytes,
            byte[] finalBytes,
            bool baselineExists,
            bool finalExists)
        {
            var relativePath = PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(target.WorkspaceDirectory, path));
            var oldLines = SplitDiffLines(Encoding.UTF8.GetString(baselineBytes ?? []));
            var newLines = SplitDiffLines(Encoding.UTF8.GetString(finalBytes ?? []));
            if (!UnifiedDiff.TryCreateUnifiedDiff(
                relativePath,
                oldLines,
                newLines,
                baselineExists,
                finalExists,
                contextLines: 3,
                out var diff)) {
                throw new InvalidOperationException(
                    $"Exact line alignment exceeded its bounded work budget for `{relativePath}`.");
            }
            return diff;
        }

        /// <summary>
        /// Splits text into normalized diff lines without preserving the final empty line.
        /// </summary>
        private static IReadOnlyList<string> SplitDiffLines(string text)
        {
            text = (text ?? string.Empty)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .TrimEnd('\n');
            return text.Length == 0 ? [] : text.Split('\n');
        }

        /// <summary>
        /// Creates the capture header and aggregate counters shared by all evidence sources.
        /// </summary>
        private static TransformFileEvidenceCapture CreateCapture(
            string captureId,
            long? iterationId,
            TransformTarget target,
            int pass,
            DateTime capturedAt,
            string source,
            string status,
            string requestedMode,
            string actualMode,
            string baseBranch,
            CopilotWorkspaceInfo workspace,
            string workspaceErrorMessage,
            IReadOnlyList<TransformFileEvidenceChange> changes,
            int baselineChangeCount = 0,
            int finalChangeCount = 0,
            int preexistingUnchangedCount = 0,
            int hookProjectedFileCount = 0,
            int workspaceDiffMissedHookFileCount = 0,
            int synthesizedDiffCount = 0,
            int skippedSnapshotCount = 0,
            int unchangedHookFileCount = 0,
            string errorCode = null,
            string errorMessage = null)
        {
            changes ??= [];
            return new TransformFileEvidenceCapture {
                IterationId = iterationId,
                TargetId = target.Id,
                Pass = pass,
                CaptureId = captureId,
                Source = source,
                Status = status,
                RequestedMode = requestedMode,
                ActualMode = actualMode,
                BaseBranch = baseBranch,
                ChangedFileCount = changes.Count,
                BaselineChangeCount = baselineChangeCount,
                FinalChangeCount = finalChangeCount,
                PreexistingUnchangedCount = preexistingUnchangedCount,
                HookProjectedFileCount = hookProjectedFileCount,
                WorkspaceDiffMissedHookFileCount = workspaceDiffMissedHookFileCount,
                SynthesizedDiffCount = synthesizedDiffCount,
                SkippedSnapshotCount = skippedSnapshotCount,
                UnchangedHookFileCount = unchangedHookFileCount,
                WorkspaceJson = CreateWorkspaceJson(workspace, workspaceErrorMessage),
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                CapturedAt = capturedAt,
                Changes = changes
            };
        }

        /// <summary>
        /// Creates a compact health status projection from a persisted file-evidence capture.
        /// </summary>
        internal static TransformFileEvidenceHealth CreateHealthStatus(TransformFileEvidenceCapture capture)
        {
            if (capture is null) {
                return null;
            }
            return new TransformFileEvidenceHealth {
                Status = capture.Status,
                Source = capture.Source,
                ReasonCode = capture.ErrorCode,
                Summary = capture.ErrorMessage,
                ChangedFileCount = capture.ChangedFileCount,
                BaselineChangeCount = capture.BaselineChangeCount,
                FinalChangeCount = capture.FinalChangeCount,
                PreexistingUnchangedCount = capture.PreexistingUnchangedCount,
                CapturedAt = capture.CapturedAt
            };
        }

        /// <summary>
        /// Converts workspace diff rows into per-file evidence for rows whose final diff is new or changed since baseline.
        /// </summary>
        private static (List<TransformFileEvidenceChange> Changes, int PreexistingUnchangedCount) BuildWorkspaceDiffDeltaChanges(
            TransformTarget target,
            CopilotWorkspaceInfo workspace,
            WorkspaceDiffResult baselineDiff,
            WorkspaceDiffResult finalDiff)
        {
            var workspaceRoots = ResolveWorkspaceRootCandidates(
                target,
                workspace,
                finalDiff.PathRoot);
            var baselineByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var baselineChange in baselineDiff?.Changes ?? []) {
                if (!string.IsNullOrWhiteSpace(baselineChange.Path)) {
                    baselineByPath[baselineChange.Path] = NormalizeWorkspaceDiffText(baselineChange.Diff);
                }
            }
            var changes = new List<TransformFileEvidenceChange>();
            int preexistingUnchangedCount = 0;
            foreach (var change in finalDiff.Changes ?? []) {
                if (string.IsNullOrWhiteSpace(change.Path)) {
                    continue;
                }
                if (baselineByPath.TryGetValue(change.Path, out var baselineDiffText)
                    && string.Equals(baselineDiffText, NormalizeWorkspaceDiffText(change.Diff), StringComparison.Ordinal)) {
                    preexistingUnchangedCount++;
                    continue;
                }
                var resolvedPath = ResolveDiffPath(target, workspaceRoots, change.Path);
                var resolvedOldPath = string.IsNullOrWhiteSpace(change.OldPath)
                    ? null
                    : ResolveDiffPath(target, workspaceRoots, change.OldPath);
                var absolutePath = resolvedPath.Path;
                if (!IsInTargetScope(target, absolutePath)) {
                    continue;
                }
                changes.Add(CreateWorkspaceDiffChange(
                    target,
                    change,
                    resolvedPath,
                    resolvedOldPath,
                    changes.Count));
            }
            return (changes, preexistingUnchangedCount);
        }

        /// <summary>
        /// Normalizes patch framing for comparison without rewriting source characters or trailing spaces.
        /// </summary>
        private static string NormalizeWorkspaceDiffText(string value)
        {
            value ??= string.Empty;
            var firstEnd = value.IndexOf('\n');
            // CRLF headers indicate presentation framing; carriage returns in hunks belong to source.
            if (firstEnd > 0 && value[firstEnd - 1] == '\r') {
                value = value.Replace("\r\n", "\n", StringComparison.Ordinal);
            }
            return value.TrimEnd('\n');
        }

        /// <summary>
        /// Creates one review-grade evidence row from a workspace diff file change.
        /// </summary>
        private static TransformFileEvidenceChange CreateWorkspaceDiffChange(
            TransformTarget target,
            WorkspaceDiffFileChange change,
            ResolvedDiffPath resolvedPath,
            ResolvedDiffPath resolvedOldPath,
            int ordinal)
        {
            var absolutePath = resolvedPath.Path;
            var oldPath = resolvedOldPath?.Path;
            var summary = ParseDiff(change.Diff);
            var fileInfo = File.Exists(absolutePath) ? new FileInfo(absolutePath) : null;
            var extension = Path.GetExtension(absolutePath).TrimToNull();
            return new TransformFileEvidenceChange {
                Ordinal = ordinal,
                Path = absolutePath,
                OldPath = oldPath,
                ChangeType = ParseChangeType(change.ChangeType),
                Diff = string.IsNullOrWhiteSpace(change.Diff) ? null : change.Diff,
                DiffDigest = HashUtils.GetSha256DigestOrNull(change.Diff),
                HunksJson = summary.HunksJson,
                AddedLineCount = summary.AddedLineCount,
                DeletedLineCount = summary.DeletedLineCount,
                FileSha256 = fileInfo is null ? null : HashUtils.GetFileSha256DigestOrNull(absolutePath),
                FileSize = fileInfo?.Length,
                Language = extension?.TrimStart('.').ToLowerInvariant(),
                Extension = extension,
                EvidenceStatus = DeltaEvidenceStatus,
                ReasonCode = DeltaReasonCode,
                AttributesJson = JsonSerializer.Serialize(new {
                    rawPath = resolvedPath.RawPath,
                    rawOldPath = resolvedOldPath?.RawPath,
                    selectedRootKind = resolvedPath.SelectedRootKind,
                    selectedRootPath = resolvedPath.SelectedRootPath,
                    resolutionReason = resolvedPath.ResolutionReason,
                    oldSelectedRootKind = resolvedOldPath?.SelectedRootKind,
                    oldSelectedRootPath = resolvedOldPath?.SelectedRootPath,
                    oldResolutionReason = resolvedOldPath?.ResolutionReason,
                    targetDirectory = target.WorkspaceDirectory
                }, JsonOptions)
            };
        }

        /// <summary>
        /// Serializes workspace metadata, preserving metadata capture errors when present.
        /// </summary>
        private static string CreateWorkspaceJson(CopilotWorkspaceInfo workspace, string errorMessage)
        {
            if (workspace is null && string.IsNullOrWhiteSpace(errorMessage)) {
                return null;
            }
            if (workspace is not null && string.IsNullOrWhiteSpace(errorMessage)) {
                return JsonSerializer.Serialize(workspace, JsonOptions);
            }
            return JsonSerializer.Serialize(new {
                workspace,
                metadataError = new {
                    code = "workspace-metadata-failed",
                    message = errorMessage
                }
            }, JsonOptions);
        }

        /// <summary>
        /// Parses a unified diff into hunk metadata and line-change totals.
        /// </summary>
        private static DiffSummary ParseDiff(string diff)
        {
            if (string.IsNullOrWhiteSpace(diff)) {
                return new DiffSummary(null, 0, 0);
            }
            var parsed = UnifiedDiff.Parse(diff)
                .SelectMany(file => file.Hunks)
                .ToList();
            var hunks = parsed
                .Select(hunk => new DiffHunk(
                    hunk.OldStart,
                    hunk.OldCount,
                    hunk.NewStart,
                    hunk.NewCount,
                    hunk.AddedLineNumbers,
                    hunk.RemovedLineNumbers))
                .ToList();
            return new DiffSummary(
                hunks.Count == 0 ? null : JsonSerializer.Serialize(hunks, JsonOptions),
                parsed.Sum(hunk => hunk.AddedLines.Count),
                parsed.Sum(hunk => hunk.RemovedLines.Count));
        }

        /// <summary>
        /// Resolves candidate source roots for workspace-relative diff paths.
        /// </summary>
        private static IReadOnlyList<WorkspaceRootCandidate> ResolveWorkspaceRootCandidates(
            TransformTarget target,
            CopilotWorkspaceInfo workspace,
            string pathRoot)
        {
            var roots = new List<WorkspaceRootCandidate>();
            AddWorkspaceRootCandidate(roots, "workspaceDiff.pathRoot", pathRoot);
            if (roots.Count > 0) {
                return roots;
            }
            AddWorkspaceRootCandidate(roots, "transform.workspaceRoot", target.Root?.WorkspaceMetadata?.WorkspaceRoot);
            AddWorkspaceRootCandidate(roots, "workspace.gitRoot", workspace?.GitRoot);
            AddWorkspaceRootCandidate(roots, "workspace.cwd", workspace?.Cwd);
            AddWorkspaceRootCandidate(roots, "workspace.path", workspace?.Path);
            return roots.Count == 0
                ? [new WorkspaceRootCandidate(
                    "target.workspace",
                    PathUtils.Normalize(target.WorkspaceDirectory))]
                : roots;
        }

        /// <summary>
        /// Adds a usable root candidate.
        /// </summary>
        private static void AddWorkspaceRootCandidate(List<WorkspaceRootCandidate> roots, string kind, string path)
        {
            path = path.TrimToNull();
            if (path is null) {
                return;
            }
            path = PathUtils.Normalize(path);
            if (!roots.Any(root => string.Equals(root.Path, path, StringComparison.OrdinalIgnoreCase))) {
                roots.Add(new WorkspaceRootCandidate(kind, path));
            }
        }

        /// <summary>
        /// Converts a workspace diff path to the best matching normalized absolute path.
        /// </summary>
        private static ResolvedDiffPath ResolveDiffPath(
            TransformTarget target,
            IReadOnlyList<WorkspaceRootCandidate> workspaceRoots,
            string path)
        {
            if (PathUtils.IsAbsolute(path)) {
                return new ResolvedDiffPath(
                    path,
                    PathUtils.Normalize(path),
                    "absolute",
                    null,
                    "absolute-path");
            }
            ResolvedDiffPath firstCandidate = null;
            foreach (var workspaceRoot in workspaceRoots) {
                var candidate = PathUtils.Normalize(Path.GetFullPath(Path.Combine(workspaceRoot.Path, path)));
                firstCandidate ??= new ResolvedDiffPath(
                    path,
                    candidate,
                    workspaceRoot.Kind,
                    workspaceRoot.Path,
                    "fallback-first-source-root");
                if (IsInTargetScope(target, candidate)) {
                    return new ResolvedDiffPath(
                        path,
                        candidate,
                        workspaceRoot.Kind,
                        workspaceRoot.Path,
                        "in-target-scope");
                }
            }
            return firstCandidate;
        }

        /// <summary>
        /// Checks whether a file belongs to the target and is not excluded transform state.
        /// </summary>
        internal static bool IsInTargetScope(TransformTarget target, string absolutePath)
        {
            var normalizedPath = PathUtils.Normalize(absolutePath);
            if (target.Root.IsAccessDenied(normalizedPath)) return false;
            var targetDir = PathUtils.Normalize(target.WorkspaceDirectory);
            if (!PathUtils.IsUnderDirectory(normalizedPath, targetDir)) {
                return false;
            }
            var stateDir = PathUtils.Normalize(target.Root.StateDirectory);
            if (PathUtils.IsUnderDirectory(normalizedPath, stateDir)) {
                return false;
            }
            var relativePath = Path.GetRelativePath(targetDir, normalizedPath);
            return !target.FilterSettings.ExcludedPatterns.Any(pattern => PathUtils.MatchesGlobPattern(relativePath, pattern));
        }

        /// <summary>
        /// Maps workspace change-type strings to the transform evidence enum.
        /// </summary>
        private static FileChangeKind ParseChangeType(string changeType)
        {
            changeType = changeType.TrimToNull();
            if (string.Equals(changeType, "added", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "created", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "new", StringComparison.OrdinalIgnoreCase)) {
                return FileChangeKind.Created;
            }
            if (string.Equals(changeType, "deleted", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "removed", StringComparison.OrdinalIgnoreCase)) {
                return FileChangeKind.Deleted;
            }
            if (string.Equals(changeType, "renamed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "moved", StringComparison.OrdinalIgnoreCase)) {
                return FileChangeKind.Renamed;
            }
            return FileChangeKind.Modified;
        }
    }

    /// <summary>
    /// Represents the result of a single validation command execution.
    /// </summary>
    public sealed record TransformValidationResult
    {
        /// <summary>
        /// Source validation observation id, when this is a projected measured validation row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SourceObservationId { get; init; }

        /// <summary>
        /// Source event sequence, when this is a projected measured validation row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? SourceEventSequence { get; init; }

        /// <summary>
        /// Target source revision validated by this result.
        /// </summary>
        public int SourceRevision { get; init; }

        /// <summary>
        /// Target execution pass associated with this validation result.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pass { get; init; }

        /// <summary>
        /// Validation status.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; init; }

        /// <summary>
        /// The contract validation id this result satisfies.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ValidationId { get; init; }

        /// <summary>
        /// A display name for the validation command.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// The validation command from the transform contract before target-local adaptation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ContractCommand { get; init; }

        /// <summary>
        /// The full target-local validation command that was executed.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Whether the validation passed.
        /// </summary>
        public bool Passed { get; init; }

        /// <summary>
        /// The exit code of the validation command, when the shell reported one.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// The output of the validation command.
        /// </summary>
        public string Output { get; init; }

        /// <summary>
        /// Relative path (under the transform state directory) of a spilled tool output file,
        /// populated only when the measured output was too large to inline.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OutputPath { get; init; }

        /// <summary>
        /// Whether persisted inline or file-backed output exists when content was not projected.
        /// </summary>
        [JsonIgnore]
        internal bool HasOutput { get; init; }

        /// <summary>
        /// How the measured command matched the contract validation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string MatchMethod { get; init; }

        /// <summary>
        /// When validation completed.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? CompletedAt { get; init; }
    }

    /// <summary>
    /// Shared dashboard preview and artifact policy for validation command output.
    /// </summary>
    internal static class TransformValidationOutputPolicy
    {
        /// <summary>
        /// Maximum characters returned by one dashboard output preview.
        /// </summary>
        private const int PreviewCharacterLimit = 2048;

        /// <summary>
        /// Maximum trailing bytes read before constructing one output preview.
        /// </summary>
        private const int PreviewReadByteLimit = 64 * 1024;

        /// <summary>
        /// Materializes complete output beneath the transform validation directory.
        /// </summary>
        internal static string EnsureOutputArtifact(Transform transform, string output)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            output = output.TrimToNull()
                ?? throw new ArgumentException("Validation output is required.", nameof(output));
            var directory = PathUtils.Normalize(Path.Combine(transform.StateDirectory, "validations"));
            Directory.CreateDirectory(directory);
            var path = PathUtils.Normalize(Path.Combine(
                directory,
                $"{HashUtils.GetSha256Hex(output)}.txt"));
            if (!File.Exists(path)) {
                FileUtils.WriteFileAtomic(path, output);
            }
            return PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(transform.StateDirectory, path));
        }

        /// <summary>
        /// Builds one bounded tail preview from captured output.
        /// </summary>
        internal static string CreatePreview(string output, out bool truncated)
        {
            output = output.TrimToNull();
            if (output is null) {
                truncated = false;
                return null;
            }
            var normalized = output
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');
            truncated = normalized.Length > PreviewCharacterLimit;
            var preview = truncated
                ? normalized[^PreviewCharacterLimit..].TrimStart()
                : normalized.Trim();
            return preview.TrimToNull();
        }

        /// <summary>
        /// Reads a bounded byte tail before creating an output preview.
        /// </summary>
        internal static string ReadPreview(string filePath, out bool truncated)
        {
            var output = FileUtils.ReadFileTail(
                filePath,
                PreviewReadByteLimit,
                out truncated);
            if (truncated) {
                var firstLineEnd = output.IndexOf('\n');
                if (firstLineEnd >= 0) output = output[(firstLineEnd + 1)..];
            }
            var preview = CreatePreview(output, out var previewTruncated);
            truncated |= previewTruncated;
            return preview;
        }
    }

    /// <summary>
    /// Runs configured transform validation commands and returns measured observations.
    /// </summary>
    internal interface ITransformValidationRunner
    {
        /// <summary>
        /// Runs one configured validation command in the target workspace.
        /// </summary>
        Task<TransformValidationObservation> RunAsync(
            long? iterationId,
            TransformTarget target,
            TransformContractValidation validation,
            int? pass,
            string captureSource,
            ILogger logger,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Process-backed validation runner used by the control plane.
    /// </summary>
    internal sealed class ProcessTransformValidationRunner : ITransformValidationRunner
    {
        /// <summary>
        /// Shared process-backed validation runner instance.
        /// </summary>
        internal static ProcessTransformValidationRunner Instance { get; } = new();

        /// <summary>
        /// Initializes the singleton process-backed validation runner.
        /// </summary>
        private ProcessTransformValidationRunner()
        {
        }

        /// <inheritdoc/>
        public async Task<TransformValidationObservation> RunAsync(
            long? iterationId,
            TransformTarget target,
            TransformContractValidation validation,
            int? pass,
            string captureSource,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(validation, nameof(validation));
            cancellationToken.ThrowIfCancellationRequested();
            var command = validation.Command.Trim();
            var startedAt = DateTime.UtcNow;
            try {
                var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                    CommandName = command,
                    ShellPath = GetValidationShellPath(),
                    ShellArguments = GetValidationShellArguments(command),
                    ShellArgsFormat = GetValidationShellArgsFormat(),
                    WorkingDirectory = target.WorkspaceDirectory,
                    Timeout = TimeSpan.FromMinutes(10),
                    FailOnNonZeroExit = false,
                    StreamLogLevel = LogLevel.None
                }, logger);
                var completedAt = DateTime.UtcNow;
                var output = CombineProcessOutput(result.Output, result.ErrorOutput);
                return CreateObservation(
                    iterationId,
                    target,
                    validation,
                    command,
                    pass,
                    captureSource,
                    status: result.ExitCode == 0 ? "passed" : "failed",
                    exitCode: result.ExitCode,
                    startedAt,
                    completedAt,
                    output);
            }
            catch (TimeoutException ex) {
                var completedAt = DateTime.UtcNow;
                return CreateObservation(
                    iterationId,
                    target,
                    validation,
                    command,
                    pass,
                    captureSource,
                    status: "timeout",
                    exitCode: null,
                    startedAt,
                    completedAt,
                    ex.Message);
            }
            catch (InvalidOperationException ex) {
                var completedAt = DateTime.UtcNow;
                return CreateObservation(
                    iterationId,
                    target,
                    validation,
                    command,
                    pass,
                    captureSource,
                    status: "error",
                    exitCode: null,
                    startedAt,
                    completedAt,
                    ex.Message);
            }
        }

        /// <summary>
        /// Creates a normalized validation observation from a process execution outcome.
        /// </summary>
        private static TransformValidationObservation CreateObservation(
            long? iterationId,
            TransformTarget target,
            TransformContractValidation validation,
            string command,
            int? pass,
            string captureSource,
            string status,
            int? exitCode,
            DateTime startedAt,
            DateTime completedAt,
            string output) =>
            new() {
                IterationId = iterationId,
                TargetId = target.Id,
                Pass = pass,
                ValidationId = validation.Id,
                Name = validation.Id,
                ContractCommand = command,
                ActualCommand = command,
                NormalizedCommand = command,
                WorkingDirectory = target.WorkspaceDirectory,
                MatchMethod = "exact",
                Status = status,
                ExitCode = exitCode,
                StartedAt = startedAt,
                CompletedAt = completedAt,
                DurationMs = Math.Max(0, (long)(completedAt - startedAt).TotalMilliseconds),
                Output = output,
                CaptureSource = captureSource.TrimToNull() ?? "control-plane"
            };

        /// <summary>
        /// Gets the shell executable used for validation commands.
        /// </summary>
        private static string GetValidationShellPath() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? Environment.GetEnvironmentVariable("ComSpec").TrimToNull() ?? "cmd.exe"
                : "/bin/bash";

        /// <summary>
        /// Gets shell arguments for a validation command.
        /// </summary>
        private static string[] GetValidationShellArguments(string command)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return [];
            }
            return ["-lc", command];
        }

        /// <summary>
        /// Gets the raw Windows shell argument formatter for a validation command.
        /// </summary>
        private static Func<string, string> GetValidationShellArgsFormat() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? command => $"/d /s /c \"{command}\""
                : null;

        /// <summary>
        /// Combines bounded validation stdout and stderr.
        /// </summary>
        internal static string CombineProcessOutput(string output, string errorOutput)
        {
            var combined = string.Join(
                Environment.NewLine,
                new[] { output?.Trim(), errorOutput?.Trim() }.Where(part => !string.IsNullOrWhiteSpace(part)));
            return combined.Length <= 4000 ? combined : combined[..4000] + "\n... truncated";
        }
    }

    /// <summary>
    /// Reconciles validation evidence after execution-agent passes.
    /// </summary>
    internal static class TransformValidationEvidence
    {
        /// <summary>
        /// Runs validations that do not already have fresh, usable evidence.
        /// </summary>
        internal static async Task<int> ReconcilePostPassAsync(
            TransformTarget target,
            int pass,
            bool passHadChanges,
            TransformQueueClaim queueClaim = null,
            ITransformValidationRunner runner = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            var transform = target.Root;
            var validations = transform?.HasTransformContract() == true
                ? transform.LoadTransformContract().Validations ?? []
                : [];
            if (validations.Count == 0) {
                return 0;
            }
            runner ??= ProcessTransformValidationRunner.Instance;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var targetSourceRevision = Math.Max(0, snapshot.State.SourceRevision) + (passHadChanges ? 1 : 0);
            var validationsToRun = validations
                .Where(validation => !HasFreshUsableEvidence(snapshot.ValidationResults, validation, targetSourceRevision))
                .ToList();
            foreach (var validation in validationsToRun) {
                cancellationToken.ThrowIfCancellationRequested();
                var observation = await runner.RunAsync(
                    transform.QueueState?.IterationId,
                    target,
                    validation,
                    pass,
                    "control-plane",
                    logger,
                    cancellationToken);
                database.RecordValidationObservation(transform, target, observation with {
                    SourceRevision = targetSourceRevision
                }, queueClaim);
            }
            return validationsToRun.Count;
        }

        /// <summary>
        /// Returns true when the latest matching validation result is usable for the supplied source revision.
        /// </summary>
        private static bool HasFreshUsableEvidence(
            IReadOnlyList<TransformValidationResult> latestValidationResults,
            TransformContractValidation validation,
            int sourceRevision)
        {
            var latest = FindLatestValidationResult(latestValidationResults, validation);
            if (latest is null || !IsUsableValidationResult(latest)) {
                return false;
            }
            return latest.SourceRevision == sourceRevision;
        }

        /// <summary>
        /// Finds the latest projected validation result matching the configured validation.
        /// </summary>
        internal static TransformValidationResult FindLatestValidationResult(
            IReadOnlyList<TransformValidationResult> latestValidationResults,
            TransformContractValidation validation) =>
            (latestValidationResults ?? [])
                .LastOrDefault(result =>
                    string.Equals(result.ValidationId, validation.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(result.ContractCommand, validation.Command, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(result.Command, validation.Command, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Returns true when a validation result is a usable validation outcome rather than unknown or operational failure.
        /// </summary>
        private static bool IsUsableValidationResult(TransformValidationResult result)
        {
            var status = result.Status.TrimToNull()?.ToLower(CultureInfo.InvariantCulture);
            if (status is "unknown" or "observed" or "error" or "timeout" or "cancelled" or "rejected") {
                return false;
            }
            return status is null or "passed" or "failed";
        }
    }
}
