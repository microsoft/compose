////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_service.cs
//
//  Abstract:
//      Shared service and read models for transform operator surfaces.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Storage;
using Compose.Targets;
using Compose.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Compose.Transforms
{
    /// <summary>
    /// Optional agent settings applied to one transform run.
    /// </summary>
    internal sealed record TransformRunAgentOptions(
        string Model,
        ReasoningEffort? ReasoningEffort);

    /// <summary>
    /// Persisted model and reasoning selection from one transform iteration.
    /// </summary>
    internal sealed record TransformRunAgentSelection(
        string Model,
        string ReasoningEffort);

    /// <summary>
    /// Workspace projection used by non-storage catalog callers.
    /// </summary>
    internal sealed record TransformCatalogWorkspace
    {
        /// <summary>
        /// Stable workspace id derived from the canonical workspace root.
        /// </summary>
        public string WorkspaceId { get; init; }

        /// <summary>
        /// Canonical source workspace root.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// User data root that owns this workspace catalog entry.
        /// </summary>
        public string DataRoot { get; init; }

        /// <summary>
        /// Human-readable workspace display name.
        /// </summary>
        public string DisplayName { get; init; }

        /// <summary>
        /// Primary git remote name, when available.
        /// </summary>
        public string PrimaryRemoteName { get; init; }

        /// <summary>
        /// Primary git remote URL, when available.
        /// </summary>
        public string PrimaryRemoteUrl { get; init; }

        /// <summary>
        /// UTC time when the workspace was last observed.
        /// </summary>
        public DateTimeOffset LastOpenedAt { get; init; }

        /// <summary>
        /// Cached transforms owned by this workspace.
        /// </summary>
        public IReadOnlyList<TransformCatalogSummary> Transforms { get; init; } = [];
    }

    /// <summary>
    /// Cached transform fields exposed by the root catalog.
    /// </summary>
    internal sealed record TransformCatalogSummary
    {
        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Owning workspace id.
        /// </summary>
        public string WorkspaceId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Absolute transform state directory.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Absolute transform database path.
        /// </summary>
        public string DatabaseFilePath { get; init; }

        /// <summary>
        /// Whether saved transform storage has an incompatible schema.
        /// </summary>
        public bool IsIncompatible { get; init; }

        /// <summary>
        /// Reason saved transform storage has an incompatible schema.
        /// </summary>
        public string IncompatibilityReason { get; init; }

        /// <summary>
        /// Whether the workspace or saved transform storage is unavailable.
        /// </summary>
        public bool IsUnavailable { get; init; }

        /// <summary>
        /// Reason the workspace or saved transform storage cannot be opened.
        /// </summary>
        public string UnavailabilityReason { get; init; }

        /// <summary>
        /// Cached aggregate execution status.
        /// </summary>
        public string CurrentStatus { get; init; }

        /// <summary>
        /// Cached user-facing status presentation.
        /// </summary>
        public TransformCatalogStatusPresentation StatusPresentation { get; init; }

        /// <summary>
        /// Cached target count.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Cached completed target count.
        /// </summary>
        public int CompletedTargetCount { get; init; }

        /// <summary>
        /// Cached changed file count.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Transform creation time.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// Last transform update time.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// Last catalog open or refresh time.
        /// </summary>
        public DateTime LastOpenedAt { get; init; }
    }

    /// <summary>
    /// Cached transform status fields needed by catalog consumers.
    /// </summary>
    internal sealed record TransformCatalogStatusPresentation
    {
        /// <summary>
        /// Stable normalized presentation state.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// User-facing status label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Visual status tone.
        /// </summary>
        public string Tone { get; init; }

        /// <summary>
        /// Raw status represented by the presentation.
        /// </summary>
        public string RawStatus { get; init; }

        /// <summary>
        /// Optional reason for an unavailable presentation.
        /// </summary>
        public string Reason { get; init; }
    }

    /// <summary>
    /// Point-in-time root catalog projection.
    /// </summary>
    internal sealed record TransformCatalogSnapshot
    {
        /// <summary>
        /// Known workspaces with their cached transforms.
        /// </summary>
        public IReadOnlyList<TransformCatalogWorkspace> Workspaces { get; init; } = [];
    }

    /// <summary>
    /// Result of rebuilding the root catalog from transform databases on disk.
    /// </summary>
    internal sealed record TransformCatalogRebuildResult
    {
        /// <summary>
        /// Number of transform rows restored.
        /// </summary>
        public int TransformCount { get; init; }

        /// <summary>
        /// Number of workspace rows restored.
        /// </summary>
        public int WorkspaceCount { get; init; }

        /// <summary>
        /// Transform databases that could not be restored.
        /// </summary>
        public IReadOnlyList<string> Errors { get; init; } = [];

        /// <summary>
        /// Number of unreadable transform state directories deleted during rebuild.
        /// </summary>
        public int DeletedTransformCount { get; init; }
    }

    /// <summary>
    /// High-level API for root transform catalog operations.
    /// </summary>
    internal sealed class TransformCatalogService
    {
        /// <summary>
        /// Maximum process-local compatibility probe results retained across catalog reads.
        /// </summary>
        private const int CompatibilityProbeCacheCapacity = 128;

        /// <summary>
        /// Guards compatibility probe cache membership and recency.
        /// </summary>
        private static readonly Lock compatibilityProbeCacheLock = new();

        /// <summary>
        /// Bounded compatibility probes keyed by canonical database path and storage stamp.
        /// </summary>
        private static readonly Dictionary<CompatibilityProbeCacheKey, CompatibilityProbeCacheEntry>
            compatibilityProbeCache = [];

        /// <summary>
        /// Monotonic cache recency sequence.
        /// </summary>
        private static long compatibilityProbeCacheAccessSequence;

        /// <summary>
        /// Read-only compatibility probe boundary.
        /// </summary>
        private static Action<string> compatibilityProbe = TransformDatabase.ProbeStorageCompatibility;

        /// <summary>
        /// User data root that owns the catalog.
        /// </summary>
        private readonly string dataRoot;

        /// <summary>
        /// Storage boundary for the root Compose database.
        /// </summary>
        private readonly RootDatabase rootDatabase;

        /// <summary>
        /// Initializes a transform catalog service.
        /// </summary>
        private TransformCatalogService(string dataRoot)
        {
            this.dataRoot = PathUtils.Normalize(dataRoot);
            rootDatabase = RootDatabase.OpenForDataRoot(this.dataRoot);
            TransformCleanup.SignalStartup(this.dataRoot);
        }

        /// <summary>
        /// Opens the transform catalog API for the provided data root.
        /// </summary>
        internal static TransformCatalogService OpenForDataRoot(string dataRoot) =>
            new(dataRoot);

        /// <summary>
        /// Rebuilds the root catalog from compatible transform databases under the data root.
        /// </summary>
        internal static TransformCatalogRebuildResult RebuildForDataRoot(string dataRoot)
        {
            dataRoot = PathUtils.Normalize(dataRoot);
            var errors = new List<string>();
            var unreadableTransformIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var transforms = Transform.LoadAll(dataRoot, (id, error) => {
                unreadableTransformIds.Add(id);
                errors.Add($"{id}: {error.Message.TrimToNull() ?? error.GetType().Name}");
            });
            var rootDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            var workspaceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var transformCount = 0;
            foreach (var transform in transforms) {
                TransformWorkspaceMetadata metadata;
                TransformSummary summary;
                int changedFileCount;
                try {
                    metadata = transform.WorkspaceMetadata?.Normalize()
                        ?? throw new InvalidDataException("Transform workspace metadata is unavailable.");
                    if (string.IsNullOrWhiteSpace(metadata.WorkspaceKey)
                        || string.IsNullOrWhiteSpace(metadata.WorkspaceRoot)) {
                        throw new InvalidDataException("Transform workspace metadata is incomplete.");
                    }
                    var service = new TransformService(
                        new Settings {
                            WorkspaceDirectory = metadata.WorkspaceRoot,
                            DataRoot = dataRoot
                        },
                        databasePath: transform.DatabaseFilePath);
                    summary = TransformService.GetTransformSummary(transform);
                    changedFileCount = TransformService.ListTransformTargets(transform)
                        .Sum(target => target.ChangedFileCount);
                }
                catch (Exception ex) when (ex is IOException
                    or InvalidDataException
                    or InvalidOperationException
                    or UnauthorizedAccessException
                    || TransformDatabase.IsStorageException(ex)) {
                    unreadableTransformIds.Add(transform.Id);
                    errors.Add($"{transform.Id}: {ex.Message.TrimToNull() ?? ex.GetType().Name}");
                    continue;
                }
                var now = DateTime.UtcNow;
                rootDatabase.UpsertWorkspace(new WorkspaceRecord {
                    Id = metadata.WorkspaceKey,
                    WorkspaceRoot = metadata.WorkspaceRoot,
                    GitRoot = metadata.GitRoot,
                    GitCommonDirectory = metadata.GitCommonDirectory,
                    Branch = metadata.Branch,
                    HeadCommit = metadata.HeadCommit,
                    DefaultBranch = metadata.DefaultBranch,
                    PrimaryRemoteName = metadata.PrimaryRemoteName,
                    PrimaryRemoteUrl = metadata.PrimaryRemoteUrl,
                    DisplayName = Path.GetFileName(metadata.WorkspaceRoot.TrimEnd(
                        Path.DirectorySeparatorChar,
                        Path.AltDirectorySeparatorChar)),
                    CreatedAt = transform.CreatedAt == default ? now : transform.CreatedAt,
                    UpdatedAt = metadata.ObservedAt == default ? now : metadata.ObservedAt,
                    LastSeenAt = now
                });
                rootDatabase.UpsertTransform(new TransformRecord {
                    Id = transform.Id,
                    WorkspaceId = metadata.WorkspaceKey,
                    Name = transform.Name,
                    StateDirectory = transform.StateDirectory,
                    DatabasePath = transform.DatabaseFilePath,
                    CurrentStatus = summary.CurrentStatus.ToString(),
                    StatusLabel = summary.StatusPresentation?.Label,
                    StatusTone = summary.StatusPresentation?.Tone,
                    TargetCount = summary.TargetCount,
                    CompletedTargetCount = summary.TargetStatusCounts?.Completed ?? 0,
                    ChangedFileCount = changedFileCount,
                    CreatedAt = transform.CreatedAt,
                    UpdatedAt = transform.UpdatedAt,
                    LastOpenedAt = now
                });
                workspaceIds.Add(metadata.WorkspaceKey);
                ++transformCount;
            }
            if (unreadableTransformIds.Count > 0) {
                TransformDatabase.ClearConnectionPools();
                var catalogRows = rootDatabase.LoadSnapshot().Transforms
                    .ToDictionary(record => record.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var transformId in unreadableTransformIds) {
                    if (catalogRows.TryGetValue(transformId, out var record)) {
                        rootDatabase.MarkTransformDeletePending(record);
                    }
                    else {
                        var stateDirectory = TransformDataPaths.GetTransformStateDirectory(
                            dataRoot,
                            transformId);
                        FileUtils.DeleteDirectoryWithRetry(stateDirectory);
                    }
                }
                TransformCleanup.Signal(dataRoot);
            }
            return new TransformCatalogRebuildResult {
                TransformCount = transformCount,
                WorkspaceCount = workspaceIds.Count,
                Errors = errors,
                DeletedTransformCount = unreadableTransformIds.Count
            };
        }

        /// <summary>
        /// Reads workspaces and cached transforms from one root catalog snapshot.
        /// </summary>
        internal TransformCatalogSnapshot GetSnapshot()
        {
            return ProjectSnapshot(
                dataRoot,
                rootDatabase.LoadSnapshot(),
                probeCompatibility: true);
        }

        /// <summary>
        /// Projects raw root-catalog rows with optional transform compatibility probes.
        /// </summary>
        internal static TransformCatalogSnapshot ProjectSnapshot(
            string dataRoot,
            CatalogSnapshot snapshot,
            bool probeCompatibility)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot, nameof(dataRoot));
            ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));
            var transformsByWorkspace = snapshot.Transforms
                .GroupBy(transform => transform.WorkspaceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<TransformRecord>)[.. group],
                    StringComparer.OrdinalIgnoreCase);
            return new TransformCatalogSnapshot {
                Workspaces = [.. snapshot.Workspaces
                .Select(workspace => CreateWorkspace(
                    workspace,
                    transformsByWorkspace.GetValueOrDefault(workspace.Id) ?? [],
                    dataRoot,
                    probeCompatibility))
                .OrderBy(workspace => workspace.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(workspace => workspace.WorkspaceDirectory, StringComparer.OrdinalIgnoreCase)]
            };
        }

        /// <summary>
        /// Gets a registered workspace by id.
        /// </summary>
        internal TransformCatalogWorkspace GetWorkspace(string workspaceId)
        {
            if (string.IsNullOrWhiteSpace(workspaceId)) {
                throw new FileNotFoundException("Workspace id is required.");
            }
            var workspace = GetSnapshot().Workspaces
                .FirstOrDefault(entry => string.Equals(entry.WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase));
            return workspace ?? throw new FileNotFoundException($"Workspace `{workspaceId}` is not registered.");
        }

        /// <summary>
        /// Deletes a stale catalog row when its transform state has already disappeared.
        /// </summary>
        internal bool TryDeleteStaleTransform(string workspaceId, string transformId, out TransformDeleteResult result)
        {
            result = null;
            ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId, nameof(workspaceId));
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            var record = FindWorkspaceTransform(workspaceId, transformId);
            if (record is null || File.Exists(record.DatabasePath)) {
                return false;
            }
            rootDatabase.MarkTransformDeletePending(record);
            TransformCleanup.Signal(dataRoot);
            result = CreateStaleCatalogDeleteResult(record);
            return true;
        }

        /// <summary>
        /// Deletes catalog-backed transform state without requiring its source workspace.
        /// </summary>
        internal TransformDeleteResult DeleteTransformState(
            string workspaceId,
            string transformId,
            bool confirmed = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId, nameof(workspaceId));
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            var record = FindWorkspaceTransform(workspaceId, transformId)
                ?? throw new FileNotFoundException($"Transform `{transformId}` is not registered.");
            if (!confirmed) {
                throw new InvalidOperationException("Deleting transform state requires explicit confirmation.");
            }
            var stateDirectory = PathUtils.Normalize(record.StateDirectory);
            var expectedStateDirectory = PathUtils.Normalize(
                TransformDataPaths.GetTransformStateDirectory(dataRoot, record.Id));
            if (!string.Equals(
                stateDirectory,
                expectedStateDirectory,
                PathUtils.PathStringComparison)) {
                throw new InvalidOperationException(
                    $"Refusing to delete `{stateDirectory}` because catalog transform state must be `{expectedStateDirectory}`.");
            }
            rootDatabase.MarkTransformDeletePending(record);
            TransformCleanup.Signal(dataRoot);
            return CreateCatalogDeleteResult(record, stateDirectory);
        }

        /// <summary>
        /// Finds one transform catalog row scoped to a workspace.
        /// </summary>
        private TransformRecord FindWorkspaceTransform(string workspaceId, string transformId) =>
            rootDatabase.LoadSnapshot().Transforms.FirstOrDefault(transform =>
                string.Equals(transform.WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(transform.Id, transformId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Creates one workspace projection from cached catalog fields.
        /// </summary>
        private static TransformCatalogWorkspace CreateWorkspace(
            WorkspaceRecord workspace,
            IReadOnlyList<TransformRecord> transforms,
            string dataRoot,
            bool probeCompatibility)
        {
            var workspaceUnavailabilityReason = Directory.Exists(workspace.WorkspaceRoot)
                ? null
                : $"Workspace directory `{workspace.WorkspaceRoot}` does not exist.";
            return new TransformCatalogWorkspace {
                WorkspaceId = workspace.Id,
                WorkspaceDirectory = workspace.WorkspaceRoot,
                DataRoot = dataRoot,
                DisplayName = workspace.DisplayName,
                PrimaryRemoteName = workspace.PrimaryRemoteName,
                PrimaryRemoteUrl = workspace.PrimaryRemoteUrl,
                LastOpenedAt = workspace.LastSeenAt == default
                    ? DateTimeOffset.UtcNow
                    : new DateTimeOffset(workspace.LastSeenAt, TimeSpan.Zero),
                Transforms = [.. transforms
                    .Select(transform => CreateTransform(transform, probeCompatibility, workspaceUnavailabilityReason))
                    .OrderByDescending(transform => transform.UpdatedAt)
                    .ThenBy(transform => transform.Id, StringComparer.OrdinalIgnoreCase)]
            };
        }

        /// <summary>
        /// Creates one transform projection from cached catalog fields.
        /// </summary>
        private static TransformCatalogSummary CreateTransform(
            TransformRecord transform,
            bool probeCompatibility,
            string workspaceUnavailabilityReason)
        {
            var compatibility = workspaceUnavailabilityReason is not null
                ? new CompatibilityProbeResult(false, true, workspaceUnavailabilityReason, true)
                : probeCompatibility
                    ? GetCompatibilityProbe(transform.DatabasePath)
                    : new CompatibilityProbeResult(true, false, null, true);
            var unavailable = !compatibility.IsCompatible
                && (compatibility.IsMissing || !compatibility.IsCacheable);
            return new() {
                Id = transform.Id,
                WorkspaceId = transform.WorkspaceId,
                Name = transform.Name,
                StateDirectory = transform.StateDirectory,
                DatabaseFilePath = transform.DatabasePath,
                IsIncompatible = !compatibility.IsCompatible && !unavailable,
                IncompatibilityReason = unavailable ? null : compatibility.Reason,
                IsUnavailable = unavailable,
                UnavailabilityReason = unavailable ? compatibility.Reason : null,
                CurrentStatus = transform.CurrentStatus,
                StatusPresentation = compatibility.IsCompatible
                    ? CreateStatusPresentation(transform)
                    : CreateUnavailableStatusPresentation(compatibility),
                TargetCount = transform.TargetCount,
                CompletedTargetCount = transform.CompletedTargetCount,
                ChangedFileCount = transform.ChangedFileCount,
                CreatedAt = transform.CreatedAt,
                UpdatedAt = transform.UpdatedAt,
                LastOpenedAt = transform.LastOpenedAt
            };
        }

        /// <summary>
        /// Creates status presentation for unavailable or incompatible catalog storage.
        /// </summary>
        private static TransformCatalogStatusPresentation CreateUnavailableStatusPresentation(
            CompatibilityProbeResult compatibility) =>
            new() {
                State = compatibility.IsMissing || !compatibility.IsCacheable
                    ? "unavailable"
                    : "incompatible",
                Label = compatibility.IsMissing || !compatibility.IsCacheable
                    ? "Unavailable transform"
                    : "Incompatible database",
                Tone = "warning",
                RawStatus = compatibility.IsMissing || !compatibility.IsCacheable
                    ? "Unavailable"
                    : "Incompatible",
                Reason = compatibility.Reason
            };

        /// <summary>
        /// Returns a storage-stamp-validated compatibility probe without loading transform read models.
        /// </summary>
        private static CompatibilityProbeResult GetCompatibilityProbe(string databasePath)
        {
            var normalizedPath = PathUtils.Normalize(databasePath);
            var stamp = CompatibilityStorageStamp.Read(normalizedPath);
            if (stamp.IsCacheable) {
                var key = new CompatibilityProbeCacheKey(normalizedPath, stamp);
                lock (compatibilityProbeCacheLock) {
                    if (compatibilityProbeCache.TryGetValue(key, out var cached)) {
                        cached.LastAccess = ++compatibilityProbeCacheAccessSequence;
                        return cached.Result;
                    }
                }
            }
            var result = ProbeCompatibility(normalizedPath);
            var completedStamp = CompatibilityStorageStamp.Read(normalizedPath);
            if (completedStamp != stamp) {
                stamp = completedStamp;
                result = ProbeCompatibility(normalizedPath);
                completedStamp = CompatibilityStorageStamp.Read(normalizedPath);
            }
            if (result.IsCacheable && stamp.IsCacheable && completedStamp == stamp) {
                CacheCompatibilityProbe(new CompatibilityProbeCacheKey(normalizedPath, stamp), result);
            }
            return result;
        }

        /// <summary>
        /// Performs one read-only storage and schema compatibility probe.
        /// </summary>
        private static CompatibilityProbeResult ProbeCompatibility(string databasePath)
        {
            if (!File.Exists(databasePath)) {
                return new CompatibilityProbeResult(
                    false,
                    true,
                    $"Transform database `{databasePath}` was not found.",
                    true);
            }
            try {
                compatibilityProbe(databasePath);
                return new CompatibilityProbeResult(true, false, null, true);
            }
            catch (Exception exception) when (TransformDatabase.IsConfirmedCompatibilityFailure(exception)) {
                return new CompatibilityProbeResult(
                    false,
                    false,
                    TransformCompatibilityMessages.DisplayReason(exception.Message),
                    true);
            }
            catch (Exception exception) {
                return new CompatibilityProbeResult(
                    false,
                    false,
                    TransformCompatibilityMessages.DisplayReason(exception.Message),
                    false);
            }
        }

        /// <summary>
        /// Retains one probe result and discards stale stamps for the same path.
        /// </summary>
        private static void CacheCompatibilityProbe(
            CompatibilityProbeCacheKey key,
            CompatibilityProbeResult result)
        {
            lock (compatibilityProbeCacheLock) {
                foreach (var stale in compatibilityProbeCache.Keys
                    .Where(candidate => string.Equals(candidate.DatabasePath, key.DatabasePath, StringComparison.OrdinalIgnoreCase)
                        && candidate != key)
                    .ToList()) {
                    compatibilityProbeCache.Remove(stale);
                }
                if (compatibilityProbeCache.Count >= CompatibilityProbeCacheCapacity) {
                    var oldest = FindOldestCompatibilityProbe()
                        ?? throw new InvalidOperationException(
                            "Compatibility probe cache reached capacity without a retained entry.");
                    compatibilityProbeCache.Remove(oldest);
                }
                compatibilityProbeCache[key] = new CompatibilityProbeCacheEntry(
                    result,
                    ++compatibilityProbeCacheAccessSequence);
            }
        }

        /// <summary>
        /// Finds the least-recently-used compatibility probe with deterministic path tie-breaking.
        /// </summary>
        /// <returns>The oldest cache key, or <see langword="null"/> when the cache is empty.</returns>
        private static CompatibilityProbeCacheKey? FindOldestCompatibilityProbe()
        {
            KeyValuePair<CompatibilityProbeCacheKey, CompatibilityProbeCacheEntry>? oldest = null;
            foreach (var candidate in compatibilityProbeCache) {
                if (oldest is null
                    || candidate.Value.LastAccess < oldest.Value.Value.LastAccess
                    || (candidate.Value.LastAccess == oldest.Value.Value.LastAccess
                        && StringComparer.OrdinalIgnoreCase.Compare(
                            candidate.Key.DatabasePath,
                            oldest.Value.Key.DatabasePath) < 0)) {
                    oldest = candidate;
                }
            }
            return oldest?.Key;
        }

        /// <summary>
        /// Clears process-local compatibility probes and restores the default probe.
        /// </summary>
        internal static void ResetCompatibilityProbeCache()
        {
            lock (compatibilityProbeCacheLock) {
                compatibilityProbeCache.Clear();
                compatibilityProbeCacheAccessSequence = 0;
                compatibilityProbe = TransformDatabase.ProbeStorageCompatibility;
            }
        }

        /// <summary>
        /// Replaces the compatibility probe and clears retained results.
        /// </summary>
        internal static void SetCompatibilityProbe(Action<string> probe)
        {
            ArgumentNullException.ThrowIfNull(probe, nameof(probe));
            lock (compatibilityProbeCacheLock) {
                compatibilityProbeCache.Clear();
                compatibilityProbeCacheAccessSequence = 0;
                compatibilityProbe = probe;
            }
        }

        /// <summary>
        /// Compatibility result retained by the root catalog fast path.
        /// </summary>
        private sealed record CompatibilityProbeResult(
            bool IsCompatible,
            bool IsMissing,
            string Reason,
            bool IsCacheable);

        /// <summary>
        /// Cache key combining canonical database path with main and WAL storage metadata.
        /// </summary>
        private readonly record struct CompatibilityProbeCacheKey(
            string DatabasePath,
            CompatibilityStorageStamp StorageStamp);

        /// <summary>
        /// Cached probe plus deterministic process-local recency.
        /// </summary>
        private sealed class CompatibilityProbeCacheEntry
        {
            internal CompatibilityProbeCacheEntry(CompatibilityProbeResult result, long lastAccess)
            {
                Result = result;
                LastAccess = lastAccess;
            }
            internal CompatibilityProbeResult Result { get; }
            internal long LastAccess { get; set; }
        }

        /// <summary>
        /// Main database and WAL metadata used to invalidate compatibility probes.
        /// </summary>
        private readonly record struct CompatibilityStorageStamp(
            CompatibilityStorageFileStamp Database,
            CompatibilityStorageFileStamp Wal)
        {
            internal bool IsCacheable => Database.Readable && Wal.Readable;
            internal static CompatibilityStorageStamp Read(string databasePath) =>
                new(
                    CompatibilityStorageFileStamp.Read(databasePath),
                    CompatibilityStorageFileStamp.Read(databasePath + "-wal"));
        }

        /// <summary>
        /// Length and UTC write time for one compatibility storage file.
        /// </summary>
        private readonly record struct CompatibilityStorageFileStamp(
            bool Readable,
            bool Exists,
            long Length,
            long LastWriteTimeUtcTicks)
        {
            internal static CompatibilityStorageFileStamp Read(string path)
            {
                try {
                    var file = new FileInfo(path);
                    file.Refresh();
                    return file.Exists
                        ? new CompatibilityStorageFileStamp(true, true, file.Length, file.LastWriteTimeUtc.Ticks)
                        : new CompatibilityStorageFileStamp(true, false, 0, 0);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                    return new CompatibilityStorageFileStamp(false, false, 0, 0);
                }
            }
        }

        /// <summary>
        /// Restores the compact status presentation from cached catalog fields.
        /// </summary>
        private static TransformCatalogStatusPresentation CreateStatusPresentation(TransformRecord transform)
        {
            var generated = Enum.TryParse<BackgroundTaskStatus>(transform.CurrentStatus, ignoreCase: true, out var currentStatus)
                ? TransformStatusPresentations.ForTransform(currentStatus)
                : TransformStatusPresentations.StatusUnavailable(transform.CurrentStatus);
            var label = string.IsNullOrWhiteSpace(transform.StatusLabel) ? generated.Label : transform.StatusLabel;
            if ((label == "Transform planned" && generated.State == "ready")
                || (label == "Transform completed" && generated.State == "completed")) {
                label = generated.Label;
            }
            var state = label switch {
                "Transform in progress" => "in_progress",
                "Transform idle" => "idle",
                "Transform completed" or "Ready to review" => "completed",
                "Transform ready" or "Ready for review" => "ready",
                "Transform failed" => "failed",
                "Transform needs review" => "needs_review",
                _ => generated.State
            };
            return new TransformCatalogStatusPresentation {
                State = state,
                Label = label,
                Tone = state == "ready" ? "info"
                    : string.IsNullOrWhiteSpace(transform.StatusTone) ? generated.Tone : transform.StatusTone,
                RawStatus = transform.CurrentStatus
            };
        }

        /// <summary>
        /// Creates a delete result for a transform whose state was already removed.
        /// </summary>
        private static TransformDeleteResult CreateStaleCatalogDeleteResult(TransformRecord record)
        {
            Enum.TryParse<BackgroundTaskStatus>(record.CurrentStatus, ignoreCase: true, out var currentStatus);
            return new TransformDeleteResult {
                DryRun = false,
                TransformId = record.Id,
                TransformName = record.Name,
                CurrentStatus = currentStatus,
                StateDirectory = record.StateDirectory,
                RelativeFilePath = Path.GetRelativePath(Directory.GetCurrentDirectory(), record.StateDirectory),
                TargetCount = record.TargetCount,
                ChangedFileCount = record.ChangedFileCount,
                WouldDelete = true,
                Deleted = true,
                Warning = "Removed a stale Compose catalog row. Transform state was already missing.",
                NextActions = []
            };
        }

        /// <summary>
        /// Creates a delete result from durable catalog metadata.
        /// </summary>
        private static TransformDeleteResult CreateCatalogDeleteResult(
            TransformRecord record,
            string stateDirectory)
        {
            Enum.TryParse<BackgroundTaskStatus>(record.CurrentStatus, ignoreCase: true, out var currentStatus);
            return new TransformDeleteResult {
                DryRun = false,
                TransformId = record.Id,
                TransformName = record.Name,
                CurrentStatus = currentStatus,
                StateDirectory = stateDirectory,
                RelativeFilePath = Path.GetRelativePath(Directory.GetCurrentDirectory(), stateDirectory),
                TargetCount = record.TargetCount,
                ChangedFileCount = record.ChangedFileCount,
                WouldDelete = true,
                Deleted = true,
                Warning = "This deletes saved Compose transform state only. It does not revert source file changes.",
                NextActions = ["compose transform list --json"]
            };
        }
    }

    /// <summary>
    /// Coalesces asynchronous cleanup requests per Compose data root.
    /// </summary>
    internal static class TransformCleanup
    {
        /// <summary>
        /// Maximum time allowed for one SDK session deletion attempt.
        /// </summary>
        private static readonly TimeSpan SessionDeleteTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Process-local cleanup state keyed by normalized data root.
        /// </summary>
        private static readonly ConcurrentDictionary<string, CleanupState> states =
            new(PathUtils.PathComparison);

        /// <summary>
        /// Data roots that have received their one startup cleanup signal in this process.
        /// </summary>
        private static readonly ConcurrentDictionary<string, byte> startupSignals =
            new(PathUtils.PathComparison);

        /// <summary>
        /// Signals cleanup once when a data root is first opened in this process.
        /// </summary>
        internal static void SignalStartup(string dataRoot, ILogger logger = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot, nameof(dataRoot));
            var normalizedDataRoot = PathUtils.Normalize(dataRoot);
            if (startupSignals.TryAdd(normalizedDataRoot, 0)) {
                Signal(normalizedDataRoot, logger);
            }
        }

        /// <summary>
        /// Signals cleanup after durable pending-delete state has committed.
        /// </summary>
        internal static void Signal(string dataRoot, ILogger logger = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot, nameof(dataRoot));
            var normalizedDataRoot = PathUtils.Normalize(dataRoot);
            while (true) {
                var state = states.GetOrAdd(
                    normalizedDataRoot,
                    static root => new CleanupState(root));
                if (state.TrySignal(logger)) return;
                states.TryRemove(
                    new KeyValuePair<string, CleanupState>(
                        normalizedDataRoot,
                        state));
            }
        }

        /// <summary>
        /// Drains all currently pending deletes using an injected session-deletion boundary.
        /// </summary>
        internal static async Task DrainAsync(
            string dataRoot,
            Func<TransformSessionRecord, CancellationToken, Task> deleteSessionAsync,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot, nameof(dataRoot));
            ArgumentNullException.ThrowIfNull(deleteSessionAsync, nameof(deleteSessionAsync));
            logger ??= NullLogger.Instance;
            var normalizedDataRoot = PathUtils.Normalize(dataRoot);
            var rootDatabase = RootDatabase.OpenForDataRoot(normalizedDataRoot);
            foreach (var transform in rootDatabase.LoadPendingTransformDeletes()) {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var session in rootDatabase.LoadPendingTransformSessions(transform.Id)) {
                    try {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                            cancellationToken);
                        timeout.CancelAfter(SessionDeleteTimeout);
                        await deleteSessionAsync(session, timeout.Token);
                        rootDatabase.CompletePendingTransformSessionDelete(
                            transform.Id,
                            session.SessionId);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                        throw;
                    }
                    catch (Exception ex) {
                        var error = ex.GetBaseException().Message.TrimToNull()
                            ?? ex.GetType().Name;
                        rootDatabase.RecordTransformSessionDeleteFailure(
                            transform.Id,
                            session.SessionId,
                            error);
                        logger.LogWarning(
                            ex,
                            "Failed to delete Copilot session `{SessionId}` for transform `{TransformId}`",
                            session.SessionId,
                            transform.Id);
                    }
                }
                if (rootDatabase.LoadPendingTransformSessions(transform.Id).Count > 0) {
                    continue;
                }
                TransformDatabase.ClearConnectionPools();
                ValidateStateDirectory(
                    normalizedDataRoot,
                    transform.Id,
                    transform.StateDirectory);
                if (TransformStateDeletion.TryDeleteDirectory(transform.StateDirectory)) {
                    rootDatabase.DeleteTransform(transform.Id);
                }
            }
        }

        /// <summary>
        /// Deletes persisted Copilot sessions through clients grouped by configuration root.
        /// </summary>
        private sealed class CopilotSessionDeleter : IAsyncDisposable
        {
            private readonly Dictionary<string, Copilot> clients =
                new(PathUtils.PathComparison);
            private readonly string dataRoot;
            private readonly ILogger logger;
            private string cliPath;

            /// <summary>
            /// Initializes a grouped session deleter for one Compose data root.
            /// </summary>
            internal CopilotSessionDeleter(string dataRoot, ILogger logger)
            {
                this.dataRoot = dataRoot;
                this.logger = logger ?? NullLogger.Instance;
            }

            /// <summary>
            /// Deletes one session through the client for its persisted configuration root.
            /// </summary>
            internal async Task DeleteAsync(
                TransformSessionRecord session,
                CancellationToken cancellationToken)
            {
                var configDirectory = session.ConfigDirectory.TrimToNull();
                var key = configDirectory is null
                    ? string.Empty
                    : PathUtils.Normalize(configDirectory);
                if (!clients.TryGetValue(key, out var client)) {
                    cliPath ??= await CopilotResolver.TryInstallCliIfNeededAsync(
                        dataRoot: dataRoot,
                        allowPathFallback: true,
                        logger: logger,
                        cancellationToken: cancellationToken);
                    if (string.IsNullOrWhiteSpace(cliPath)) {
                        throw new InvalidOperationException(
                            "GitHub Copilot CLI is not available for session cleanup.");
                    }
                    var hostSettings = configDirectory is null
                        ? null
                        : new CopilotHostSettings {
                            ConfigDirectory = configDirectory
                        };
                    client = new Copilot(
                            cliPath: cliPath,
                            workspaceDir: Path.GetTempPath(),
                            hostSettings: hostSettings);
                    clients.Add(key, client);
                }
                await ((ICopilotSessionHost)client).DeleteSessionIfExistsAsync(
                    session.SessionId,
                    cancellationToken);
            }

            /// <inheritdoc/>
            public async ValueTask DisposeAsync()
            {
                foreach (var client in clients.Values) {
                    await client.DisposeAsync();
                }
                clients.Clear();
            }
        }

        /// <summary>
        /// Ensures cleanup never removes state outside the owning data root.
        /// </summary>
        private static void ValidateStateDirectory(
            string dataRoot,
            string transformId,
            string stateDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory, nameof(stateDirectory));
            var expectedStateDirectory = PathUtils.Normalize(
                TransformDataPaths.GetTransformStateDirectory(dataRoot, transformId));
            var normalizedStateDirectory = PathUtils.Normalize(stateDirectory);
            if (!string.Equals(
                normalizedStateDirectory,
                expectedStateDirectory,
                PathUtils.PathStringComparison)) {
                throw new InvalidOperationException(
                    $"Refusing to delete `{normalizedStateDirectory}` because transform `{transformId}` state must be `{expectedStateDirectory}`.");
            }
        }

        /// <summary>
        /// Mutable coalescing state for one data root.
        /// </summary>
        private sealed class CleanupState
        {
            private readonly Lock gate = new();
            private readonly string dataRoot;
            private bool requested;
            private bool running;
            private bool retired;
            private ILogger logger = NullLogger.Instance;

            /// <summary>
            /// Initializes cleanup state for one normalized data root.
            /// </summary>
            internal CleanupState(string dataRoot)
            {
                this.dataRoot = dataRoot;
            }

            /// <summary>
            /// Coalesces one wake-up and starts the worker when idle.
            /// </summary>
            internal bool TrySignal(ILogger logger)
            {
                lock (gate) {
                    if (retired) return false;
                    requested = true;
                    this.logger = logger ?? this.logger;
                    if (running) return true;
                    running = true;
                    _ = Task.Run(RunAsync);
                    return true;
                }
            }

            /// <summary>
            /// Drains each signaled generation without polling.
            /// </summary>
            private async Task RunAsync()
            {
                while (true) {
                    ILogger currentLogger;
                    lock (gate) {
                        if (!requested) {
                            running = false;
                            retired = true;
                            break;
                        }
                        requested = false;
                        currentLogger = logger;
                    }
                    try {
                        await using var deleter = new CopilotSessionDeleter(
                            dataRoot,
                            currentLogger);
                        await DrainAsync(
                            dataRoot,
                            deleter.DeleteAsync,
                            currentLogger);
                    }
                    catch (Exception ex) {
                        currentLogger.LogError(
                            ex,
                            "Failed to clean up pending transform state under `{DataRoot}`",
                            dataRoot);
                    }
                }
                states.TryRemove(
                    new KeyValuePair<string, CleanupState>(
                        dataRoot,
                        this));
            }
        }
    }

    /// <summary>
    /// Shared transform state directory deletion with transient file-lock handling.
    /// </summary>
    internal static class TransformStateDeletion
    {
        /// <summary>
        /// Attempts to remove one transform state directory.
        /// </summary>
        internal static bool TryDeleteDirectory(string stateDirectory)
        {
            if (!Directory.Exists(stateDirectory)) {
                return true;
            }
            try {
                FileUtils.DeleteDirectoryWithRetry(stateDirectory);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return false;
            }
        }
    }

    /// <summary>
    /// Saved transform contract used as the source of truth for headless/plugin authoring.
    /// </summary>
    internal sealed record TransformContract
    {
        /// <summary>
        /// Stable transform name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// User-approved transform goal.
        /// </summary>
        public string Goal { get; init; }

        /// <summary>
        /// Read permissions and paths denied for all access.
        /// </summary>
        public TransformContractAccess Access { get; init; } = new();

        /// <summary>
        /// Approved target and file scope.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractScope Scope { get; init; }

        /// <summary>
        /// User-approved requirements, boundaries, and done-state statements.
        /// </summary>
        public List<TransformContractRequirement> Requirements { get; init; } = [];

        /// <summary>
        /// Expected source-code patterns for the transform.
        /// </summary>
        [JsonPropertyName("expectedPatterns")]
        public List<TransformContractPattern> ExpectedPatterns { get; init; } = [];

        /// <summary>
        /// Approved forbidden patterns that must not be introduced.
        /// </summary>
        [JsonPropertyName("forbiddenPatterns")]
        public List<TransformContractForbiddenPattern> ForbiddenPatterns { get; init; } = [];

        /// <summary>
        /// Approved validation commands.
        /// </summary>
        [JsonPropertyName("validationCommands")]
        public List<TransformContractValidation> Validations { get; init; } = [];

        /// <summary>
        /// Optional execution asset allowlists.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractExecution Execution { get; init; }

        /// <summary>
        /// Serialization options used when persisting saved contracts.
        /// </summary>
        internal static JsonSerializerOptions SerializerOptions { get; } = new(Settings.DefaultSerializerOptions) {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        /// <summary>
        /// Strict parser options for rejecting unsupported contract fields.
        /// </summary>
        private static JsonSerializerOptions ParserOptions { get; } = new(Settings.DefaultSerializerOptions) {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        /// <summary>
        /// Parses and validates a transform contract JSON document.
        /// </summary>
        internal static TransformContract Parse(string json)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(json, nameof(json));
            try {
                var contract = JsonSerializer.Deserialize<TransformContract>(json, ParserOptions)
                    ?? throw new InvalidDataException("Transform contract is empty.");
                return contract.NormalizeAndValidate();
            }
            catch (Exception ex) when (ex is not InvalidDataException) {
                throw new InvalidDataException($"Transform contract JSON is invalid: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Normalizes contract text and validates required authoring fields.
        /// </summary>
        internal TransformContract NormalizeAndValidate()
        {
            var normalizedName = StringUtils.ToKebabCase(Name);
            InputValidation.ValidateResourceToken(normalizedName, "Transform contract `name`");
            if (string.IsNullOrWhiteSpace(normalizedName)) {
                throw new InvalidDataException("Transform contract must specify `name`.");
            }
            if (string.IsNullOrWhiteSpace(Goal)) {
                throw new InvalidDataException("Transform contract must specify `goal`.");
            }
            var normalized = this with {
                Name = normalizedName,
                Goal = Goal.Trim(),
                Access = (Access ?? new()).Normalize(),
                Scope = Scope?.Normalize(),
                Requirements = [.. (Requirements ?? []).Select((requirement, index) => requirement.Normalize(index + 1))],
                ExpectedPatterns = [.. (ExpectedPatterns ?? []).Select((pattern, index) => pattern.Normalize(index + 1))],
                ForbiddenPatterns = [.. (ForbiddenPatterns ?? []).Select((pattern, index) => pattern.Normalize(index + 1))],
                Validations = [.. (Validations ?? []).Select((validation, index) => validation.Normalize(index + 1))],
                Execution = Execution?.Normalize()
            };
            return normalized.ValidateRequirementIds().ValidatePatternIds().ValidateScopeAuthority();
        }

        /// <summary>
        /// Validates that contract-authored requirement identifiers are unique.
        /// </summary>
        private TransformContract ValidateRequirementIds()
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var requirement in Requirements ?? []) {
                if (!string.IsNullOrWhiteSpace(requirement.Id) && !ids.Add(requirement.Id)) {
                    throw new InvalidDataException($"Transform contract requirement id `{requirement.Id}` is duplicated.");
                }
            }
            return this;
        }

        /// <summary>
        /// Converts contract expected and forbidden patterns into runtime transform patterns.
        /// </summary>
        internal List<ChangePattern> ToChangePatterns() =>
            [.. ExpectedPatterns.Select(pattern => pattern.ToChangePattern())
                .Concat(ForbiddenPatterns.Select(pattern => pattern.ToChangePattern()))];

        /// <summary>
        /// Validates that contract-authored pattern identifiers are globally unique.
        /// </summary>
        private TransformContract ValidatePatternIds()
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pattern in ExpectedPatterns ?? []) {
                ValidateContractPatternId(pattern.Id);
                if (!string.IsNullOrWhiteSpace(pattern.Id) && !ids.Add(pattern.Id)) {
                    throw new InvalidDataException($"Transform contract pattern id `{pattern.Id}` is duplicated.");
                }
            }
            foreach (var pattern in ForbiddenPatterns ?? []) {
                ValidateContractPatternId(pattern.Id);
                if (!string.IsNullOrWhiteSpace(pattern.Id) && !ids.Add(pattern.Id)) {
                    throw new InvalidDataException($"Transform contract pattern id `{pattern.Id}` is duplicated.");
                }
            }
            return this;
        }

        /// <summary>
        /// Validates that contract-authored pattern ids do not collide with Compose-owned evidence ids.
        /// </summary>
        private static void ValidateContractPatternId(string patternId)
        {
            if (BuiltInChangeEvidence.IsReservedPatternId(patternId)) {
                throw new InvalidDataException(
                    $"Transform contract pattern id `{patternId}` uses the reserved `{BuiltInChangeEvidence.ReservedPatternIdPrefix}` prefix.");
            }
        }

        /// <summary>
        /// Validates scope authority requirements.
        /// </summary>
        private TransformContract ValidateScopeAuthority()
        {
            if (Scope is null || string.IsNullOrWhiteSpace(Scope.Authority)) {
                throw new InvalidDataException("Transform contract must specify `scope.authority`.");
            }
            if (!TransformScopeAuthority.IsValid(Scope.Authority)) {
                throw new InvalidDataException(
                    $"Transform contract `scope.authority` must be one of: {string.Join(", ", TransformScopeAuthority.ValidValues)}.");
            }
            if (Scope.Issues is { Imports.Count: 0 }) {
                throw new InvalidDataException(
                    "Transform contract `scope.issues` must specify at least one `scope.issues.imports` item.");
            }
            if (Scope.HasIssueAuthority && !Scope.HasIssues) {
                throw new InvalidDataException(
                    "Transform contract `scope.authority` value `issue` requires `scope.issues.imports`.");
            }
            if (Scope.HasSearchAuthority && Scope.HasIssues) {
                throw new InvalidDataException(
                    "Transform contract `scope.authority` value `search` must not specify `scope.issues`; use `issue` authority for issue-driven fixes.");
            }
            return this;
        }

        /// <summary>
        /// Converts contract validation commands into criteria validations.
        /// </summary>
        internal IReadOnlyList<TransformCriteriaValidation> ToCriteriaValidations() =>
            [.. Validations.Select((validation, index) => new TransformCriteriaValidation {
                Index = index + 1,
                Description = validation.Description,
                Command = validation.Command
            })];

        /// <summary>
        /// Formats the saved contract as compact review markdown.
        /// </summary>
        internal string ToInstructionsMarkdown()
        {
            var builder = new StringBuilder();
            builder.AppendLine("# Goal");
            builder.AppendLine();
            builder.AppendLine(Goal);
            AppendAccess(builder, headingLevel: 1);
            AppendScope(builder);
            AppendList(builder, "Requirements", Requirements.Select(requirement => $"{requirement.Id}: {requirement.Description}"));
            AppendList(builder, "Expected Patterns", ExpectedPatterns.Select(pattern => $"{pattern.Id}: {pattern.Title} - {pattern.Description}"));
            AppendList(builder, "Forbidden Patterns", ForbiddenPatterns.Select(pattern => $"{pattern.Id}: {pattern.Title} - {pattern.Description}"));
            AppendList(builder, "Validations", Validations.Select(validation => $"{validation.Id}: {validation.Description} - {validation.Command}"));
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats the complete saved contract for the execution agent without truncating contract-authored content.
        /// </summary>
        internal string ToExecutionInstructionsMarkdown()
        {
            var builder = new StringBuilder();
            builder.AppendLine("## Goal");
            builder.AppendLine();
            builder.AppendLine(Goal);
            AppendAccess(builder, headingLevel: 2);
            AppendExecutionScope(builder);
            AppendExecutionRequirements(builder);
            AppendExecutionPatterns(builder);
            AppendExecutionForbiddenPatterns(builder);
            AppendExecutionValidations(builder);
            AppendExecutionCapabilities(builder);
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends all contract requirements for execution-agent grounding.
        /// </summary>
        private void AppendExecutionRequirements(StringBuilder builder)
        {
            if (Requirements.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine("## Requirements");
            foreach (var requirement in Requirements) {
                builder.AppendLine();
                builder.AppendLine($"- `{requirement.Id}`: {requirement.Description}");
            }
        }

        /// <summary>
        /// Appends all contract-authored expected patterns for execution-agent grounding.
        /// </summary>
        private void AppendExecutionPatterns(StringBuilder builder)
        {
            if (ExpectedPatterns.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine("## Expected Patterns");
            foreach (var pattern in ExpectedPatterns) {
                builder.AppendLine();
                builder.AppendLine($"### {pattern.Id}: {pattern.Title}");
                builder.AppendLine();
                builder.AppendLine($"- Operation: {ChangePatternRules.NormalizePatternOperation(pattern.ToChangePattern())}");
                AppendLiteralBlock(builder, "Description", pattern.Description);
                AppendPatternGlobs(builder, pattern.Globs);
                AppendExecutionAuthoringForm(builder, "Find", pattern.Find);
                AppendExecutionAuthoringForm(builder, "Ensure", pattern.Ensure);
            }
        }

        /// <summary>
        /// Appends all contract-authored forbidden patterns for execution-agent grounding.
        /// </summary>
        private void AppendExecutionForbiddenPatterns(StringBuilder builder)
        {
            if (ForbiddenPatterns.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine("## Forbidden Patterns");
            builder.AppendLine();
            builder.AppendLine("Do not introduce the forbidden code patterns below. When `Find` is present, the rule applies only to changes whose original source matches it in the same edit. Without `Find`, `Forbid` applies throughout the pattern's file scope.");
            foreach (var pattern in ForbiddenPatterns) {
                builder.AppendLine();
                builder.AppendLine($"### {pattern.Id}: {pattern.Title}");
                AppendLiteralBlock(builder, "Description", pattern.Description);
                AppendPatternGlobs(builder, pattern.Globs);
                AppendExecutionAuthoringForm(builder, "Find", pattern.Find);
                AppendExecutionAuthoringForm(builder, "Forbid", pattern.Forbid);
            }
        }

        /// <summary>
        /// Appends the pattern-wide file scope.
        /// </summary>
        private static void AppendPatternGlobs(StringBuilder builder, IReadOnlyList<string> globs)
        {
            if (globs is { Count: > 0 }) {
                builder.AppendLine("- Globs:");
                foreach (var glob in globs) {
                    builder.AppendLine($"  - {glob}");
                }
            }
        }

        /// <summary>
        /// Appends one contract authoring form and its placeholders.
        /// </summary>
        private static void AppendExecutionAuthoringForm(StringBuilder builder, string title, TransformContractAuthoringForm form)
        {
            if (form is null) return;
            builder.AppendLine();
            builder.AppendLine($"#### {title}");
            builder.AppendLine();
            if (form.Placeholders is { Count: > 0 }) {
                builder.AppendLine($"- Placeholders: {string.Join(", ", form.Placeholders.Select(placeholder => $"`{placeholder}`"))}");
            }
            AppendLiteralBlock(builder, "Snippet", form.Snippet);
        }

        /// <summary>
        /// Appends all contract-authored validation requirements for execution-agent grounding.
        /// </summary>
        private void AppendExecutionValidations(StringBuilder builder)
        {
            if (Validations.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine("## Validations");
            foreach (var validation in Validations) {
                builder.AppendLine();
                builder.AppendLine($"### {validation.Id}");
                AppendLiteralBlock(builder, "Description", validation.Description);
                AppendLiteralBlock(builder, "Command", validation.Command);
            }
        }

        /// <summary>
        /// Appends independently optional skill and subagent selections.
        /// </summary>
        private void AppendExecutionCapabilities(StringBuilder builder)
        {
            AppendList(
                builder,
                "Skills",
                Execution?.Skills?.Select(name => $"`{name}`"),
                headingLevel: 2);
            AppendList(
                builder,
                "Subagents",
                Execution?.Subagents?.Select(name => $"`{name}`"),
                headingLevel: 2);
            AppendList(
                builder,
                "MCP Servers",
                Execution?.McpServers?.Select(name => $"`{name}`"),
                headingLevel: 2);
        }

        /// <summary>
        /// Appends approved access protections before the write scope.
        /// </summary>
        private void AppendAccess(StringBuilder builder, int headingLevel)
        {
            var access = Access ?? new();
            var lines = new List<string> { $"- Allow external reads: {access.AllowExternalReads.ToString().ToLowerInvariant()}" };
            AppendListItem(lines, "Denied paths (read and write)", access.Deny);
            AppendSection(builder, "Access", lines, headingLevel);
        }

        /// <summary>
        /// Appends the compact contract scope section used by review-oriented markdown.
        /// </summary>
        private void AppendScope(StringBuilder builder)
        {
            if (Scope is null) return;
            builder.AppendLine();
            builder.AppendLine("# Scope");
            builder.AppendLine();
            builder.AppendLine($"- Authority: {Scope.Authority}");
            if (!string.IsNullOrWhiteSpace(Scope.WorkspaceRoot)) {
                builder.AppendLine($"- Workspace root: {Scope.WorkspaceRoot}");
            }
            AppendListItems(builder, "Issue imports", Scope.Issues?.Imports?.Select(source => source.ToDisplayString()));
            if (Scope.Issues?.Focus is not null) {
                AppendListItems(builder, "Issue focus", Scope.Issues.Focus.ToDisplayStrings());
            }
            AppendListItems(builder, "Include (write)", Scope.Include);
            AppendListItems(builder, "Exclude (write)", Scope.Exclude);
            builder.AppendLine($"- Include nested repos: {Scope.IncludeNestedRepos}");
            builder.AppendLine($"- Include temp: {Scope.IncludeTemp}");
        }

        /// <summary>
        /// Appends the contract scope section used by execution-agent markdown.
        /// </summary>
        private void AppendExecutionScope(StringBuilder builder)
        {
            if (Scope is null) return;
            var lines = new List<string> {
                $"- Authority: {Scope.Authority}"
            };
            if (!string.IsNullOrWhiteSpace(Scope.WorkspaceRoot)) {
                lines.Add($"- Workspace root: {Scope.WorkspaceRoot}");
            }
            AppendListItem(lines, "Issue imports", Scope.Issues?.Imports?.Select(source => source.ToDisplayString()));
            if (Scope.Issues?.Focus is not null) {
                AppendListItem(lines, "Issue focus", Scope.Issues.Focus.ToDisplayStrings());
            }
            AppendListItem(lines, "Include (write)", Scope.Include);
            AppendListItem(lines, "Exclude (write)", Scope.Exclude);
            if (Scope.IncludeNestedRepos) {
                lines.Add("- Include nested repos: true");
            }
            if (Scope.IncludeTemp) {
                lines.Add("- Include temp: true");
            }
            AppendSection(builder, "Scope", lines, headingLevel: 2);
        }

        /// <summary>
        /// Appends a markdown section containing normalized list items.
        /// </summary>
        private static void AppendList(StringBuilder builder, string title, IEnumerable<string> values, int headingLevel = 1)
        {
            var normalized = NormalizeTextList(values);
            if (normalized.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine(MarkdownHeading(headingLevel, title));
            builder.AppendLine();
            foreach (var value in normalized) {
                builder.AppendLine($"- {value}");
            }
        }

        /// <summary>
        /// Appends multiline literal contract content while preserving line breaks.
        /// </summary>
        private static void AppendLiteralBlock(StringBuilder builder, string title, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            builder.AppendLine();
            builder.AppendLine($"{title}:");
            foreach (var line in StringUtils.NormalizeLineEndings(value).Trim().Split('\n')) {
                builder.AppendLine($"    {line}");
            }
        }

        /// <summary>
        /// Appends a markdown section from preformatted lines.
        /// </summary>
        private static void AppendSection(StringBuilder builder, string title, IReadOnlyList<string> lines, int headingLevel = 1)
        {
            if (lines.Count == 0) return;
            builder.AppendLine();
            builder.AppendLine(MarkdownHeading(headingLevel, title));
            builder.AppendLine();
            foreach (var line in lines) {
                builder.AppendLine(line);
            }
        }

        /// <summary>
        /// Returns a bounded markdown heading for the requested level.
        /// </summary>
        private static string MarkdownHeading(int level, string title) =>
            $"{new string('#', Math.Clamp(level, 1, 6))} {title}";

        /// <summary>
        /// Appends a single preformatted list line when values are present.
        /// </summary>
        private static void AppendListItem(List<string> lines, string title, IEnumerable<string> values)
        {
            var normalized = NormalizeTextList(values);
            if (normalized.Count == 0) return;
            lines.Add($"- {title}: {string.Join(", ", normalized)}");
        }

        /// <summary>
        /// Appends a single-line list item if any values are present.
        /// </summary>
        private static void AppendListItems(StringBuilder builder, string title, IEnumerable<string> values)
        {
            var normalized = NormalizeTextList(values);
            if (normalized.Count == 0) return;
            builder.AppendLine($"- {title}: {string.Join(", ", normalized)}");
        }

        /// <summary>
        /// Normalizes free-form contract text values and rejects control characters.
        /// </summary>
        private static List<string> NormalizeTextList(IEnumerable<string> values) =>
            [.. (values ?? [])
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => {
                    InputValidation.ValidateTextArgument(value, "Transform contract text value");
                    return value;
                })];
    }

    /// <summary>
    /// Contract scope.
    /// </summary>
    internal static class TransformScopeAuthority
    {
        internal const string Search = "search";
        internal const string Issue = "issue";

        internal static IReadOnlyList<string> ValidValues { get; } = [Search, Issue];

        internal static string Normalize(string value) => StringUtils.ToKebabCase(value);

        internal static bool IsSearch(string value) =>
            string.Equals(value, Search, StringComparison.Ordinal);

        internal static bool IsIssue(string value) =>
            string.Equals(value, Issue, StringComparison.Ordinal);

        internal static bool IsValid(string value) =>
            IsSearch(value) || IsIssue(value);
    }

    /// <summary>
    /// Approved access restrictions independent of the edit scope.
    /// </summary>
    internal sealed record TransformContractAccess
    {
        /// <summary>
        /// Whether reads outside the workspace are allowed.
        /// </summary>
        public bool AllowExternalReads { get; init; } = true;

        /// <summary>
        /// Workspace-relative or absolute globs denying reads and writes.
        /// </summary>
        public List<string> Deny { get; init; } = [];

        /// <summary>
        /// Validates and normalizes explicit access-denial globs.
        /// </summary>
        internal TransformContractAccess Normalize()
        {
            var denied = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in Deny ?? []) {
                var pattern = value?.Trim().Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(pattern)) continue;
                InputValidation.ValidateTextArgument(pattern, "access.deny");
                if (pattern.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("..")) {
                    throw new InvalidDataException("access.deny must not contain `..` path traversal segments.");
                }
                if (seen.Add(pattern)) denied.Add(pattern);
            }
            return this with { Deny = denied };
        }
    }

    /// <summary>
    /// Approved write scope and issue-workset selection.
    /// </summary>
    internal sealed record TransformContractScope
    {
        /// <summary>
        /// Source of truth that defines the transform work boundary.
        /// </summary>
        public string Authority { get; init; }

        /// <summary>
        /// Optional workspace root hint.
        /// </summary>
        public string WorkspaceRoot { get; init; }

        /// <summary>
        /// Optional issue workset imports and default focus filters for focused fix transforms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractIssueScope Issues { get; init; }

        /// <summary>
        /// File globs permitting writes within the target boundary.
        /// </summary>
        public List<string> Include { get; init; } = [];

        /// <summary>
        /// File globs excluding writes, without restricting reads.
        /// </summary>
        public List<string> Exclude { get; init; } = [];

        /// <summary>
        /// Whether nested git repositories are in scope.
        /// </summary>
        public bool IncludeNestedRepos { get; init; }

        /// <summary>
        /// Whether OS temporary files are in scope.
        /// </summary>
        public bool IncludeTemp { get; init; }

        /// <summary>
        /// Whether this scope declares an issue workset.
        /// </summary>
        [JsonIgnore]
        internal bool HasIssues => Issues?.Imports is { Count: > 0 };

        /// <summary>
        /// Whether issue imports define the authoritative transform workset.
        /// </summary>
        [JsonIgnore]
        internal bool HasIssueAuthority => TransformScopeAuthority.IsIssue(Authority);

        /// <summary>
        /// Whether search/pattern discovery defines the authoritative transform workset.
        /// </summary>
        [JsonIgnore]
        internal bool HasSearchAuthority => TransformScopeAuthority.IsSearch(Authority);

        /// <summary>
        /// Normalizes scope imports and path-like fields.
        /// </summary>
        internal TransformContractScope Normalize()
        {
            var normalized = this with {
                Authority = TransformScopeAuthority.Normalize(Authority),
                WorkspaceRoot = NormalizePathLikeValue(WorkspaceRoot, "scope.workspaceRoot"),
                Include = NormalizePathLikeList(Include, "scope.include"),
                Exclude = NormalizePathLikeList(Exclude, "scope.exclude"),
                Issues = Issues?.Normalize()
            };
            return normalized;
        }

        /// <summary>
        /// Normalizes one path-like contract scope value.
        /// </summary>
        private static string NormalizePathLikeValue(string value, string fieldName)
        {
            var normalized = value?.Trim();
            InputValidation.ValidateRelativePathLikeToken(normalized, fieldName);
            return normalized;
        }

        /// <summary>
        /// Optional issue workset configuration.
        /// </summary>
        internal sealed record TransformContractIssueScope
        {
            /// <summary>
            /// Issue imports to load and normalize.
            /// </summary>
            public List<TransformContractIssueImport> Imports { get; init; } = [];

            /// <summary>
            /// Optional default focus filter for imported issues.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public TransformIssueFilter Focus { get; init; }

            /// <summary>
            /// Normalizes issue imports and focus filters.
            /// </summary>
            internal TransformContractIssueScope Normalize()
            {
                var imports = (Imports ?? []).Select((import, index) => (import ?? new TransformContractIssueImport()).Normalize(index + 1)).ToList();
                var normalized = this with {
                    Imports = imports,
                    Focus = Focus?.Normalize()
                };
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var import in normalized.Imports) {
                    if (!ids.Add(import.Id)) {
                        throw new InvalidDataException($"Transform contract issue import id `{import.Id}` is duplicated.");
                    }
                }
                return normalized;
            }
        }

        /// <summary>
        /// Structured import used to load issues.
        /// </summary>
        internal sealed record TransformContractIssueImport
        {
            /// <summary>
            /// CSV issue importer.
            /// </summary>
            internal const string CsvImporter = "csv";

            /// <summary>
            /// Stable issue import id.
            /// </summary>
            public string Id { get; init; }

            /// <summary>
            /// Issue importer id.
            /// </summary>
            public string Importer { get; init; } = CsvImporter;

            /// <summary>
            /// Environment variable containing the issue import path.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Env { get; init; }

            /// <summary>
            /// Workspace-relative issue import path.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Path { get; init; }

            /// <summary>
            /// CSV column mapping.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public TransformIssueColumns Columns { get; init; }

            /// <summary>
            /// Normalizes and validates the issue import.
            /// </summary>
            internal TransformContractIssueImport Normalize(int index)
            {
                var id = StringUtils.ToKebabCase(Id);
                InputValidation.ValidateResourceToken(id, $"Transform contract issue import {index} `id`");
                if (string.IsNullOrWhiteSpace(id)) {
                    id = $"issue-import-{index}";
                }
                var importer = StringUtils.ToKebabCase(Importer);
                if (string.IsNullOrWhiteSpace(importer)) {
                    importer = CsvImporter;
                }
                if (!string.Equals(importer, CsvImporter, StringComparison.Ordinal)) {
                    throw new InvalidDataException(
                        $"Transform contract issue import `{id}` importer must be `{CsvImporter}`.");
                }
                var env = Env?.Trim();
                var path = Path?.Trim();
                var inputCount = (string.IsNullOrWhiteSpace(env) ? 0 : 1) + (string.IsNullOrWhiteSpace(path) ? 0 : 1);
                if (inputCount != 1) {
                    throw new InvalidDataException($"Transform contract issue import `{id}` must specify exactly one of `env` or `path`.");
                }
                if (!string.IsNullOrWhiteSpace(env)) {
                    InputValidation.ValidateResourceToken(env, $"Transform contract issue import `{id}` env");
                }
                if (!string.IsNullOrWhiteSpace(path)) {
                    InputValidation.ValidateRelativePathLikeToken(path, $"Transform contract issue import `{id}` path");
                }
                return this with {
                    Id = id,
                    Importer = importer,
                    Env = string.IsNullOrWhiteSpace(env) ? null : env,
                    Path = string.IsNullOrWhiteSpace(path) ? null : path,
                    Columns = (Columns ?? new TransformIssueColumns()).Normalize(id)
                };
            }

            /// <summary>
            /// Returns a compact display string for markdown and dashboard fallbacks.
            /// </summary>
            internal string ToDisplayString()
            {
                var source = !string.IsNullOrWhiteSpace(Env) ? $"env:{Env}" : $"path:{Path}";
                return $"{Id} ({Importer}, {source})";
            }
        }

        /// <summary>
        /// CSV issue column mapping.
        /// </summary>
        internal sealed record TransformIssueColumns
        {
            /// <summary>
            /// CSV header containing file paths.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string File { get; init; }

            /// <summary>
            /// CSV header containing start lines.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string StartLine { get; init; }

            /// <summary>
            /// CSV header containing start columns.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string StartColumn { get; init; }

            /// <summary>
            /// CSV header containing end lines.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string EndLine { get; init; }

            /// <summary>
            /// CSV header containing end columns.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string EndColumn { get; init; }

            /// <summary>
            /// CSV header containing diagnostic codes or rules.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Code { get; init; }

            /// <summary>
            /// CSV header containing diagnostic messages.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Message { get; init; }

            /// <summary>
            /// CSV header containing severity values.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Severity { get; init; }

            /// <summary>
            /// CSV header containing issue categories.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Category { get; init; }

            /// <summary>
            /// CSV header containing target ids.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Target { get; init; }

            /// <summary>
            /// Normalizes all configured CSV column headers.
            /// </summary>
            internal TransformIssueColumns Normalize(string sourceId) =>
                this with {
                    File = NormalizeColumn(File, sourceId, nameof(File)),
                    StartLine = NormalizeColumn(StartLine, sourceId, nameof(StartLine)),
                    StartColumn = NormalizeColumn(StartColumn, sourceId, nameof(StartColumn)),
                    EndLine = NormalizeColumn(EndLine, sourceId, nameof(EndLine)),
                    EndColumn = NormalizeColumn(EndColumn, sourceId, nameof(EndColumn)),
                    Code = NormalizeColumn(Code, sourceId, nameof(Code)),
                    Message = NormalizeColumn(Message, sourceId, nameof(Message)),
                    Severity = NormalizeColumn(Severity, sourceId, nameof(Severity)),
                    Category = NormalizeColumn(Category, sourceId, nameof(Category)),
                    Target = NormalizeColumn(Target, sourceId, nameof(Target))
                };

            /// <summary>
            /// Normalizes a CSV column header.
            /// </summary>
            private static string NormalizeColumn(string value, string id, string fieldName)
            {
                var normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized)) {
                    InputValidation.ValidateTextArgument(normalized, $"Transform contract issue import `{id}` {fieldName}");
                }
                return normalized;
            }
        }

        /// <summary>
        /// Typed issue focus filter.
        /// </summary>
        internal sealed record TransformIssueFilter
        {
            /// <summary>
            /// Optional issue codes to include.
            /// </summary>
            public List<string> Codes { get; init; } = [];

            /// <summary>
            /// Optional severities to include.
            /// </summary>
            public List<string> Severities { get; init; } = [];

            /// <summary>
            /// Optional issue file path globs to include.
            /// </summary>
            public List<string> Paths { get; init; } = [];

            /// <summary>
            /// Optional issue categories to include.
            /// </summary>
            public List<string> Categories { get; init; } = [];

            /// <summary>
            /// Optional case-insensitive message substring filter.
            /// </summary>
            public string MessageContains { get; init; }

            /// <summary>
            /// Optional maximum number of matching issue rows.
            /// </summary>
            public int? Limit { get; init; }

            /// <summary>
            /// Normalizes issue focus filters from the transform contract.
            /// </summary>
            internal TransformIssueFilter Normalize()
            {
                if (Limit is <= 0) {
                    throw new InvalidDataException("Transform contract issue focus `limit` must be greater than zero.");
                }
                var messageContains = MessageContains?.Trim();
                InputValidation.ValidateTextArgument(messageContains, "Transform contract issue focus messageContains");
                return this with {
                    Codes = NormalizeResourceTokenList(Codes, "scope.issues.focus.codes"),
                    Severities = NormalizeResourceTokenList(Severities, "scope.issues.focus.severities"),
                    Paths = NormalizePathLikeList(Paths, "scope.issues.focus.paths"),
                    Categories = NormalizeResourceTokenList(Categories, "scope.issues.focus.categories"),
                    MessageContains = string.IsNullOrWhiteSpace(messageContains) ? null : messageContains
                };
            }

            /// <summary>
            /// Formats configured issue focus filters for display.
            /// </summary>
            internal IReadOnlyList<string> ToDisplayStrings()
            {
                var values = new List<string>();
                AddFilter(values, "code", Codes);
                AddFilter(values, "severity", Severities);
                AddFilter(values, "path", Paths);
                AddFilter(values, "category", Categories);
                if (!string.IsNullOrWhiteSpace(MessageContains)) {
                    values.Add($"message contains `{MessageContains}`");
                }
                if (Limit is not null) {
                    values.Add($"limit {Limit.Value}");
                }
                return values;
            }

            /// <summary>
            /// Appends one non-empty filter to the display list.
            /// </summary>
            private static void AddFilter(List<string> values, string name, IReadOnlyList<string> filterValues)
            {
                if ((filterValues?.Count ?? 0) > 0) {
                    values.Add($"{name}={string.Join("|", filterValues)}");
                }
            }
        }

        /// <summary>
        /// Normalizes path-like contract scope values.
        /// </summary>
        private static List<string> NormalizePathLikeList(IEnumerable<string> values, string fieldName) =>
            [.. NormalizeResourceTokenList(values, fieldName)
                .Select(value => {
                    InputValidation.ValidateRelativePathLikeToken(value, fieldName);
                    return value;
                })];

        /// <summary>
        /// Normalizes resource-like contract scope values.
        /// </summary>
        private static List<string> NormalizeResourceTokenList(IEnumerable<string> values, string fieldName) =>
            [.. (values ?? [])
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => {
                    InputValidation.ValidateResourceToken(value, fieldName);
                    return value;
                })];
    }

    /// <summary>
    /// One user-approved requirement in a transform contract.
    /// </summary>
    internal sealed record TransformContractRequirement
    {
        /// <summary>
        /// Stable requirement id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Human-readable requirement statement.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Normalizes the requirement by ensuring its statement is present and valid.
        /// </summary>
        internal TransformContractRequirement Normalize(int index)
        {
            if (string.IsNullOrWhiteSpace(Description)) {
                throw new InvalidDataException($"Transform contract requirement {index} must specify `description`.");
            }
            var id = StringUtils.ToKebabCase(Id);
            InputValidation.ValidateResourceToken(id, $"Transform contract requirement {index} `id`");
            if (string.IsNullOrWhiteSpace(id)) {
                id = $"requirement-{index}";
            }
            var description = Description.Trim();
            InputValidation.ValidateTextArgument(description, $"Transform contract requirement `{id}` description");
            return this with {
                Id = id,
                Description = description
            };
        }
    }

    /// <summary>
    /// One user-approved transform pattern in a contract.
    /// </summary>
    internal sealed record TransformContractPattern
    {
        /// <summary>
        /// Stable pattern id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Short pattern title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Explanation of what changes and why.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Optional workspace-relative file globs for the entire pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Globs { get; init; }

        /// <summary>
        /// Source or current-state matcher to find.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Find { get; init; }

        /// <summary>
        /// Desired resulting form or final-state condition.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Ensure { get; init; }

        /// <summary>
        /// Normalizes the pattern and infers a missing id or operation.
        /// </summary>
        internal TransformContractPattern Normalize(int index)
        {
            var id = StringUtils.ToKebabCase(Id);
            InputValidation.ValidateResourceToken(id, $"Transform contract pattern {index} `id`");
            if (string.IsNullOrWhiteSpace(id)) {
                id = $"pattern-{index}";
            }
            if (string.IsNullOrWhiteSpace(Title)) {
                throw new InvalidDataException($"Transform contract pattern `{id}` must specify `title`.");
            }
            if (string.IsNullOrWhiteSpace(Description)) {
                throw new InvalidDataException($"Transform contract pattern `{id}` must specify `description`.");
            }
            InputValidation.ValidateTextArgument(Title.Trim(), $"Transform contract pattern `{id}` title");
            InputValidation.ValidateTextArgument(Description.Trim(), $"Transform contract pattern `{id}` description");
            if (Find is null && Ensure is null) {
                throw new InvalidDataException($"Transform contract pattern `{id}` must specify `find`, `ensure`, or both.");
            }
            var globs = ChangePatternRules.NormalizePatternGlobs(id, Globs);
            var filePath = globs is { Count: > 0 } ? globs[0] : null;
            return this with {
                Id = id,
                Title = Title.Trim(),
                Description = Description.Trim(),
                Globs = globs,
                Find = Find?.Normalize(id, ChangePatternRules.FindFormName, filePath),
                Ensure = Ensure?.Normalize(id, ChangePatternRules.EnsureFormName, filePath)
            };
        }

        /// <summary>
        /// Converts the contract pattern into runtime pattern evidence.
        /// </summary>
        internal ChangePattern ToChangePattern()
        {
            var filePath = Globs is { Count: > 0 } ? Globs[0] : null;
            var from = Find?.ToPatternForm(filePath);
            var to = Ensure?.ToPatternForm(filePath);
            var operation = from is not null && to is not null
                ? ChangePattern.ReplaceOperation
                : from is not null
                    ? ChangePattern.DeleteOperation
                    : ChangePattern.InsertOperation;
            return new ChangePattern {
                Id = Id,
                Operation = operation,
                Title = Title,
                Description = Description,
                Globs = Globs,
                Find = from,
                Ensure = to
            };
        }
    }

    /// <summary>
    /// Source, target, or forbidden form authored in a transform contract.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record TransformContractAuthoringForm
    {
        /// <summary>
        /// Representative code snippet used to derive matchers and review prompts.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Snippet { get; init; }

        /// <summary>
        /// Snippet tokens that vary. Listed tokens compile to inferred wildcards; all other
        /// tokens stay fixed. An empty list means the whole snippet is a fixed literal.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Placeholders { get; init; }

        /// <summary>
        /// Converts this authoring form into the runtime pattern form.
        /// </summary>
        internal ChangePatternForm ToPatternForm(string filePath = null)
        {
            var normalized = Normalize("(unknown)", "(unknown)", filePath);
            var kind = normalized.Placeholders is { Count: > 0 }
                    ? ChangePatternForm.Regex
                    : ChangePatternForm.Exact;
            return new ChangePatternForm {
                Kind = kind,
                Pattern = ChangePatternForm.IsExact(kind) ? normalized.Snippet
                    : GenerateRegex(
                        normalized.Snippet,
                        normalized.Placeholders,
                        filePath),
                Example = ChangePatternForm.IsRegex(kind) ? normalized.Snippet : null,
                Placeholders = normalized.Placeholders
            };
        }

        /// <summary>
        /// Converts a normalized runtime pattern form back to the contract authoring shape.
        /// </summary>
        internal static TransformContractAuthoringForm FromPatternForm(ChangePatternForm form)
        {
            if (form is null) {
                return null;
            }
            return new TransformContractAuthoringForm {
                Snippet = form.AuthoringSnippet(),
                Placeholders = ChangePatternForm.IsRegex(form.Kind) ? form.Placeholders : null
            };
        }

        /// <summary>
        /// Normalizes and validates this authoring form.
        /// </summary>
        internal TransformContractAuthoringForm Normalize(string patternId, string formName, string filePath = null)
        {
            var snippet = Snippet?.Trim();
            if (string.IsNullOrWhiteSpace(snippet)) {
                throw new InvalidDataException($"Transform contract pattern `{patternId}` form `{formName}` must specify `snippet`.");
            }
            if (snippet.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t')) {
                throw new InvalidDataException(
                    $"Transform contract pattern `{patternId}` form `{formName}` snippet contains unsupported control characters.");
            }
            var placeholders = NormalizePlaceholders(
                patternId,
                formName,
                snippet,
                Placeholders,
                filePath);
            return this with {
                Snippet = snippet,
                Placeholders = placeholders.Count > 0 ? placeholders : null
            };
        }

        /// <summary>
        /// Generates a deterministic regex matcher from a snippet and its placeholder tokens.
        /// Placeholder tokens compile to inferred wildcards; every other token stays literal.
        /// </summary>
        private static string GenerateRegex(
            string snippet,
            IReadOnlyList<string> placeholders,
            string filePath)
        {
            if (string.IsNullOrEmpty(snippet)) {
                return string.Empty;
            }
            if ((placeholders?.Count ?? 0) == 0) {
                return Regex.Escape(snippet);
            }
            var builder = new StringBuilder();
            var cursor = 0;
            foreach (var span in ChangePatternPlaceholders.FindSpans(
                snippet,
                placeholders,
                filePath)) {
                if (span.Start > cursor) {
                    builder.Append(Regex.Escape(snippet[cursor..span.Start]));
                }
                builder.Append($"(?:{ChangePatternPlaceholders.MatcherRegex(span.Text)})");
                cursor = span.End;
            }
            if (cursor < snippet.Length) {
                builder.Append(Regex.Escape(snippet[cursor..]));
            }
            return builder.ToString();
        }

        /// <summary>
        /// Normalizes placeholders for one authoring form. Each placeholder must appear as
        /// one AST identifier or exact authored literal in the parent snippet.
        /// </summary>
        private static List<string> NormalizePlaceholders(
            string patternId,
            string formName,
            string snippet,
            IEnumerable<string> placeholders,
            string filePath)
        {
            var normalized = (placeholders ?? [])
                .Select(placeholder => placeholder?.Trim())
                .Where(placeholder => !string.IsNullOrWhiteSpace(placeholder))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (normalized.Count == 0) {
                return normalized;
            }
            foreach (var placeholder in normalized) {
                InputValidation.ValidateTextArgument(placeholder, $"Transform contract pattern `{patternId}` form `{formName}` placeholder");
                if (!ChangePatternPlaceholders.FindSpans(
                    snippet ?? string.Empty,
                    [placeholder],
                    filePath).Any()) {
                    throw new InvalidDataException($"Transform contract pattern `{patternId}` form `{formName}` placeholder `{placeholder}` must occur as an identifier or literal in the snippet.");
                }
            }
            return normalized;
        }

    }

    /// <summary>
    /// One user-approved forbidden pattern in a contract.
    /// </summary>
    internal sealed record TransformContractForbiddenPattern
    {
        /// <summary>
        /// Stable forbidden pattern id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Short forbidden pattern title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Explanation of the forbidden workaround and preferred guidance.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Optional workspace-relative file globs for the entire pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Globs { get; init; }

        /// <summary>
        /// Optional original-code condition. When present, it must match the same edit before Forbid applies.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringForm Find { get; init; }

        /// <summary>
        /// Forbidden form or state that must not be introduced.
        /// </summary>
        public TransformContractAuthoringForm Forbid { get; init; }

        /// <summary>
        /// Normalizes the forbidden pattern.
        /// </summary>
        internal TransformContractForbiddenPattern Normalize(int index)
        {
            var id = StringUtils.ToKebabCase(Id);
            InputValidation.ValidateResourceToken(id, $"Transform contract forbidden pattern {index} `id`");
            if (string.IsNullOrWhiteSpace(id)) {
                id = $"forbidden-pattern-{index}";
            }
            if (string.IsNullOrWhiteSpace(Title)) {
                throw new InvalidDataException($"Transform contract forbidden pattern `{id}` must specify `title`.");
            }
            if (string.IsNullOrWhiteSpace(Description)) {
                throw new InvalidDataException($"Transform contract forbidden pattern `{id}` must specify `description`.");
            }
            if (Forbid is null) {
                throw new InvalidDataException($"Transform contract forbidden pattern `{id}` must specify `forbid`.");
            }
            InputValidation.ValidateTextArgument(Title.Trim(), $"Transform contract forbidden pattern `{id}` title");
            InputValidation.ValidateTextArgument(Description.Trim(), $"Transform contract forbidden pattern `{id}` description");
            var globs = ChangePatternRules.NormalizePatternGlobs(id, Globs);
            var filePath = globs is { Count: > 0 } ? globs[0] : null;
            return this with {
                Id = id,
                Title = Title.Trim(),
                Description = Description.Trim(),
                Globs = globs,
                Find = Find?.Normalize(id, ChangePatternRules.FindFormName, filePath),
                Forbid = Forbid?.Normalize(id, ChangePatternRules.ForbidFormName, filePath)
            };
        }

        /// <summary>
        /// Converts the forbidden pattern into runtime pattern evidence.
        /// </summary>
        internal ChangePattern ToChangePattern()
        {
            var filePath = Globs is { Count: > 0 } ? Globs[0] : null;
            var find = Find?.ToPatternForm(filePath);
            var forbid = Forbid?.ToPatternForm(filePath);
            return new ChangePattern {
                Id = Id,
                PatternRole = ChangePattern.RoleForbiddenPattern,
                Title = Title,
                Description = Description,
                Globs = Globs,
                Find = find,
                Forbid = forbid
            };
        }
    }

    /// <summary>
    /// One validation command in a transform contract.
    /// </summary>
    internal sealed record TransformContractValidation
    {
        /// <summary>
        /// Stable validation id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Explanation of what this validation checks.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Shell command to run for validation.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Normalizes the validation by ensuring all required fields are present and valid.
        /// </summary>
        internal TransformContractValidation Normalize(int index)
        {
            if (string.IsNullOrWhiteSpace(Description)) {
                throw new InvalidDataException($"Transform contract validation {index} must specify `description`.");
            }
            if (string.IsNullOrWhiteSpace(Command)) {
                throw new InvalidDataException($"Transform contract validation {index} must specify `command`.");
            }
            var id = StringUtils.ToKebabCase(Id);
            InputValidation.ValidateResourceToken(id, $"Transform contract validation {index} `id`");
            if (string.IsNullOrWhiteSpace(id)) {
                id = $"validation-{index}";
            }
            var description = Description.Trim();
            InputValidation.ValidateTextArgument(description, $"Transform contract validation `{id}` description");
            InputValidation.ValidateTextArgument(Command.Trim(), $"Transform contract validation `{id}` command");
            return this with {
                Id = id,
                Description = description,
                Command = Command.Trim()
            };
        }
    }

    /// <summary>
    /// Explicit skills, subagents, and MCP servers approved for transform execution.
    /// </summary>
    internal sealed record TransformContractExecution
    {
        /// <summary>
        /// Skills available to the root execution agent.
        /// </summary>
        public List<string> Skills { get; init; } = [];

        /// <summary>
        /// Subagents available for delegated execution.
        /// </summary>
        public List<string> Subagents { get; init; } = [];

        /// <summary>
        /// MCP servers available during execution.
        /// </summary>
        public List<string> McpServers { get; init; } = [];

        /// <summary>
        /// Normalizes capability names and validates explicit allowlists.
        /// </summary>
        internal TransformContractExecution Normalize()
        {
            var skills = NormalizeNames(Skills, "skills");
            var subagents = NormalizeNames(Subagents, "subagents");
            var mcpServers = NormalizeNames(McpServers, "mcpServers");
            if (skills.Count == 0 && subagents.Count == 0 && mcpServers.Count == 0) {
                throw new InvalidDataException(
                    "Transform contract `execution` must specify at least one skill, subagent, or MCP server.");
            }
            return this with {
                Skills = skills,
                Subagents = subagents,
                McpServers = mcpServers
            };
        }

        /// <summary>
        /// Normalizes one explicit execution capability allowlist.
        /// </summary>
        private static List<string> NormalizeNames(IEnumerable<string> values, string field)
        {
            var result = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values ?? []) {
                var name = value?.Trim();
                if (string.IsNullOrWhiteSpace(name)) {
                    throw new InvalidDataException(
                        $"Transform contract `execution.{field}` must not contain empty names.");
                }
                if (name == "*") {
                    throw new InvalidDataException(
                        $"Transform contract `execution.{field}` requires explicit names and does not support `*`.");
                }
                InputValidation.ValidateTextArgument(name, $"Transform contract execution {field} name");
                if (!names.Add(name)) {
                    throw new InvalidDataException(
                        $"Transform contract `execution.{field}` name `{name}` is duplicated.");
                }
                result.Add(name);
            }
            return result;
        }
    }

    /// <summary>
    /// Contract persistence helpers.
    /// </summary>
    internal static class TransformContractExtensions
    {
        /// <summary>
        /// Reads the contract captured with this transform's current or iteration context.
        /// </summary>
        internal static TransformContract LoadTransformContract(this Transform transform) =>
            transform.ContractMetadata is null ? null : TransformContract.Parse(transform.ContractMetadata.Json);

        /// <summary>
        /// Gets supplied refinement context, otherwise the contract goal or review description.
        /// </summary>
        internal static string LoadAnalysisContext(
            this Transform transform, TransformReviewRefinementContext refinementContext = null) =>
            refinementContext is not null
                ? refinementContext.AnalysisContext
                : transform.LoadTransformContract()?.Goal
                    ?? TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                        .LoadExistingChangeReviewContext(transform.Id).Description;

        /// <summary>
        /// Loads separately owned refinement inputs for the current iteration.
        /// </summary>
        internal static TransformReviewRefinementContext LoadSemanticReviewContext(this Transform transform) =>
            transform.QueueState?.IterationId is long iterationId
                ? TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadReviewRefinementInputs(transform, iterationId)
                : null;

        /// <summary>
        /// Returns whether <c>transform.db</c> contains a saved contract.
        /// </summary>
        internal static bool HasTransformContract(this Transform transform) =>
            transform.ContractMetadata is not null;

        /// <summary>
        /// Validates and saves the transform contract into <c>transform.db</c>.
        /// </summary>
        internal static TransformContractMetadata SaveTransformContract(this Transform transform, TransformContract contract)
        {
            ArgumentNullException.ThrowIfNull(contract, nameof(contract));
            contract = contract.NormalizeAndValidate();
            return TransformDatabase.Open(transform.DatabaseFilePath).SaveContract(transform, contract);
        }

        /// <summary>
        /// Loads normalized change patterns from the current Transform contract.
        /// </summary>
        internal static List<ChangePattern> LoadTransformPatterns(this Transform transform) =>
            [.. (transform.LoadTransformContract()
                ?.ToChangePatterns() ?? [])
                .Select(ChangePatternRules.NormalizePatternArtifact)];

        /// <summary>
        /// Saves normalized change patterns while preserving other contract fields.
        /// </summary>
        internal static void SaveTransformPatterns(
            this Transform transform,
            List<ChangePattern> patterns = null) =>
            transform.SaveContractPatterns(
                (patterns ?? []).Select(ChangePatternRules.NormalizePatternArtifact));

        /// <summary>
        /// Replaces the contract pattern list while preserving other contract fields.
        /// </summary>
        internal static void SaveContractPatterns(this Transform transform, IEnumerable<ChangePattern> patterns)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var metadata = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadContractMetadataOrDefault()
                ?? throw new InvalidOperationException("This transform has no saved contract.");
            var contract = TransformContract.Parse(metadata.Json);
            var normalizedPatterns = (patterns ?? []).ToList();
            TransformDatabase.Open(transform.DatabaseFilePath).SaveContract(transform, contract with {
                ExpectedPatterns = [.. normalizedPatterns
                    .Where(pattern => !pattern.IsForbiddenPattern())
                    .Select(ToContractPattern)],
                ForbiddenPatterns = [.. normalizedPatterns
                    .Where(pattern => pattern.IsForbiddenPattern())
                    .Select(ToContractForbiddenPattern)]
            }, expectedDigest: metadata.Digest);
        }

        /// <summary>
        /// Returns whether the saved contract has validation commands that can be run.
        /// </summary>
        internal static bool HasActionableContractValidations(this Transform transform) =>
            transform is not null
                && transform.HasTransformContract()
                && transform.LoadTransformContract().Validations is { Count: > 0 };

        /// <summary>
        /// Converts an in-memory pattern into its persisted contract representation.
        /// </summary>
        private static TransformContractPattern ToContractPattern(ChangePattern pattern)
        {
            if (pattern is null) {
                throw new InvalidDataException("Transform pattern cannot be null.");
            }
            return new TransformContractPattern {
                Id = pattern.Id,
                Title = pattern.Title,
                Description = pattern.Description,
                Globs = pattern.Globs,
                Find = TransformContractAuthoringForm.FromPatternForm(pattern.Find),
                Ensure = TransformContractAuthoringForm.FromPatternForm(pattern.Ensure)
            };
        }

        /// <summary>
        /// Converts an in-memory forbidden pattern into its persisted contract representation.
        /// </summary>
        private static TransformContractForbiddenPattern ToContractForbiddenPattern(ChangePattern pattern)
        {
            if (pattern is null) {
                throw new InvalidDataException("Transform forbidden pattern cannot be null.");
            }
            return new TransformContractForbiddenPattern {
                Id = pattern.Id,
                Title = pattern.Title,
                Description = pattern.Description,
                Globs = pattern.Globs,
                Find = TransformContractAuthoringForm.FromPatternForm(pattern.Find),
                Forbid = TransformContractAuthoringForm.FromPatternForm(pattern.Forbid)
            };
        }
    }

    /// <summary>
    /// Counts target execution states for a transform.
    /// </summary>
    internal sealed record TransformTargetStatusCounts
    {
        /// <summary>
        /// Number of targets that have not started execution.
        /// </summary>
        public int Planned { get; init; }

        /// <summary>
        /// Number of targets with no active execution task.
        /// </summary>
        public int Idle { get; init; }

        /// <summary>
        /// Number of targets waiting for execution.
        /// </summary>
        public int Queued { get; init; }

        /// <summary>
        /// Number of targets currently executing.
        /// </summary>
        public int Running { get; init; }

        /// <summary>
        /// Number of targets that completed execution.
        /// </summary>
        public int Completed { get; init; }

        /// <summary>
        /// Number of targets blocked on operator input or validation.
        /// </summary>
        public int Blocked { get; init; }

        /// <summary>
        /// Number of targets that failed unexpectedly.
        /// </summary>
        public int Failed { get; init; }

        /// <summary>
        /// Number of targets intentionally stopped.
        /// </summary>
        public int Canceled { get; init; }

        /// <summary>
        /// Total number of counted targets.
        /// </summary>
        public int Total => Planned + Idle + Queued + Running + Completed + Blocked + Failed + Canceled;
    }

    /// <summary>
    /// Compact latest queue state exposed by transform status.
    /// </summary>
    internal sealed record TransformQueueStateSummary
    {
        /// <summary>
        /// Aggregate state for the current or latest queue execution.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// Target selector used by the latest queue execution.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// How the exact target set was selected.
        /// </summary>
        public string TargetSelectionMode { get; init; } = TargetSelectionModes.Selector;

        /// <summary>
        /// Pattern selector used by the latest queue execution.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Monotonic version incremented on each latest queue transition.
        /// </summary>
        public int StateVersion { get; init; }

        /// <summary>
        /// Resolved latest queue parallelism.
        /// </summary>
        public int ResolvedParallelism { get; init; }

        /// <summary>
        /// UTC timestamp when the latest queue started.
        /// </summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>
        /// UTC timestamp when the latest queue was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; init; }

        /// <summary>
        /// Latest queue item counts.
        /// </summary>
        public TransformQueueCounts Counts { get; init; }

        /// <summary>
        /// Latest queue claim ownership and stale lease counters.
        /// </summary>
        public TransformQueueClaimHealth ClaimHealth { get; init; }

        /// <summary>
        /// User-facing presentation for the latest queue state and counters.
        /// </summary>
        public TransformQueueStatePresentation Presentation { get; init; }
    }

    /// <summary>
    /// Read-only lifecycle readiness summary for a transform.
    /// </summary>
    internal sealed record TransformReadinessSummary
    {
        /// <summary>
        /// Gets a value indicating whether a normal run can be previewed or started.
        /// </summary>
        public bool ReadyToRun { get; init; }

        /// <summary>
        /// Gets the normalized readiness state.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// Gets lifecycle or contract blockers that prevent execution.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Blockers { get; init; }

        /// <summary>
        /// Gets warnings that should be reviewed before execution.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Warnings { get; init; }

        /// <summary>
        /// Gets valid follow-up actions for the current readiness state.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Read-only summary of a transform.
    /// </summary>
    internal sealed record TransformSummary
    {
        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Most recent used snapshot, absent until the contract has been used.
        /// </summary>
        public int? LastUsedContractRevision { get; init; }

        /// <summary>
        /// Digest of the editable current contract, used to detect stale edits.
        /// </summary>
        public string ContractDigest { get; init; }

        /// <summary>
        /// Internal transform lifecycle state.
        /// </summary>
        [JsonIgnore]
        public TransformLifecycleStatus Status { get; init; }

        /// <summary>
        /// Current aggregate status across all targets.
        /// </summary>
        public BackgroundTaskStatus CurrentStatus { get; init; }

        /// <summary>
        /// User-facing display status derived from the current read-model state.
        /// </summary>
        public TransformStatusPresentation StatusPresentation { get; init; }

        /// <summary>
        /// Whether the transform database cannot be read by this Compose build.
        /// </summary>
        public bool IsIncompatible { get; init; }

        /// <summary>
        /// Incompatibility reason when <see cref="IsIncompatible"/> is true.
        /// </summary>
        public string IncompatibilityReason { get; init; }

        /// <summary>
        /// Lifecycle readiness for previewing or running execution.
        /// </summary>
        public TransformReadinessSummary Readiness { get; init; }

        /// <summary>
        /// Absolute directory containing saved transform state.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Absolute path to the transform SQLite database.
        /// </summary>
        public string DatabaseFilePath { get; init; }

        /// <summary>
        /// Transform state directory relative to the current working directory.
        /// </summary>
        public string RelativeFilePath { get; init; }

        /// <summary>
        /// Number of targets in the transform.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Aggregate target completion percentage.
        /// </summary>
        public double ProgressPercentage { get; init; }

        /// <summary>
        /// Aggregate target status counts.
        /// </summary>
        public TransformTargetStatusCounts TargetStatusCounts { get; init; }

        /// <summary>
        /// Cumulative latest outcome index for all known transform targets.
        /// </summary>
        public TransformTargetStatusIndex TargetStatus { get; init; }

        /// <summary>
        /// Latest reported target activity, keyed by target id.
        /// </summary>
        public IReadOnlyList<TransformTargetActivity> TargetActivities { get; init; } = [];

        /// <summary>
        /// Current or latest queue execution details.
        /// </summary>
        public TransformQueueStateSummary QueueState { get; init; }

        /// <summary>
        /// UTC timestamp when the transform was created.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// UTC timestamp when the transform was last updated.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// UTC timestamp of the latest persisted transform event.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? LastEventAt { get; init; }

    }

    /// <summary>
    /// Read-only summary of one target inside a transform.
    /// </summary>
    internal sealed record TransformTargetSummary
    {
        /// <summary>
        /// Stable id of the owning transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable name of the owning transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Stable target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Absolute workspace directory for the target.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Optional Compose project file path for the target.
        /// </summary>
        public string ProjectPath { get; init; }

        /// <summary>
        /// Current read-model status for the target.
        /// </summary>
        public BackgroundTaskStatus CurrentStatus { get; init; }

        /// <summary>
        /// User-facing display status derived from the current target read-model state.
        /// </summary>
        public TransformStatusPresentation StatusPresentation { get; init; }

        /// <summary>
        /// Latest reported transform execution agent activity for this target.
        /// </summary>
        public TransformTargetActivity Activity { get; init; }

        /// <summary>
        /// Latest decision proposal, if any.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }

        /// <summary>
        /// Outcome attached to the latest decision.
        /// </summary>
        public string DecisionOutcome { get; init; }

        /// <summary>
        /// Canonical issue tags from the latest decision.
        /// </summary>
        public IReadOnlyList<string> DecisionTags { get; init; }

        /// <summary>
        /// Number of completed target execution passes.
        /// </summary>
        public int CompletedPassCount { get; init; }

        /// <summary>
        /// Target-local completion percentage.
        /// </summary>
        public double ProgressPercentage { get; init; }

        /// <summary>
        /// Number of failed validation results in the latest snapshot.
        /// </summary>
        public int FailedValidationCount { get; init; }

        /// <summary>
        /// Human-readable summary of the latest validation pass.
        /// </summary>
        public string LastValidationSummary { get; init; }

        /// <summary>
        /// Number of changed files recorded for the target.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Number of contract patterns evaluated for the target.
        /// </summary>
        public int PatternCount { get; init; }

        /// <summary>
        /// Latest changed-file evidence health for this target.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformFileEvidenceHealth FileEvidenceHealth { get; init; }

        /// <summary>
        /// Number of issue rows represented by this target.
        /// </summary>
        public int IssueEvidenceCount { get; init; }

        /// <summary>
        /// Number of issue rows resolved for this target.
        /// </summary>
        public int IssueEvidenceResolvedCount { get; init; }

        /// <summary>
        /// Number of issue rows not yet touched or resolved for this target.
        /// </summary>
        public int IssueEvidenceUnresolvedCount { get; init; }

        /// <summary>
        /// Number of issue rows whose resolution is still unverified for this target.
        /// </summary>
        public int IssueEvidenceUnverifiedCount { get; init; }

        /// <summary>
        /// UTC timestamp when target execution started.
        /// </summary>
        public DateTime StartedAt { get; init; }

        /// <summary>
        /// UTC timestamp when target execution completed, if any.
        /// </summary>
        public DateTime? CompletedAt { get; init; }

        /// <summary>
        /// Whether the target is eligible for resume or retry.
        /// </summary>
        public bool CanResumeOrRetry { get; init; }
    }

    /// <summary>
    /// Read-only grouping for targets that need operator attention.
    /// </summary>
    internal sealed record TransformTargetGroupSummary
    {
        /// <summary>
        /// Current display order for readable output.
        /// </summary>
        public int DisplayIndex { get; init; }

        /// <summary>
        /// Stable target group id for this projection algorithm.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Existing target selector grammar expression for this target group.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Human-readable title derived from persisted signals.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Human-readable grouping basis derived from persisted signals.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Compact persisted signals that explain why the group exists.
        /// </summary>
        public IReadOnlyList<TransformTargetGroupSignal> Signals { get; init; }

        /// <summary>
        /// Target ids included in the target group. Kept out of status JSON to keep the dashboard compact.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<string> TargetIds { get; init; }

        /// <summary>
        /// Number of targets included in the target group.
        /// </summary>
        public int TargetCount => TargetIds?.Count ?? 0;
    }

    /// <summary>
    /// Compact persisted signal used to explain a target group in status output.
    /// </summary>
    internal sealed record TransformTargetGroupSignal
    {
        /// <summary>
        /// Signal kind, for example decision or queue.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Execution decision for decision-derived signals.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Decision { get; init; }

        /// <summary>
        /// Status value for status- or queue-derived signals.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; init; }

        /// <summary>
        /// Decision tag for tag-derived signals.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Tag { get; init; }

        /// <summary>
        /// Queue failure or blocked reason for queue-derived signals.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Reason { get; init; }
    }

    /// <summary>
    /// Internal issue observation used by the deterministic target group projection.
    /// </summary>
    internal sealed partial record TransformTargetGroupObservation
    {
        /// <summary>
        /// Matches non-token characters in deterministic target group keys.
        /// </summary>
        [GeneratedRegex(@"[^a-z0-9]+")]
        private static partial Regex TargetGroupTokenSeparatorRegexPattern();

        /// <summary>
        /// Broad issue category, such as decision or queue.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Grouping facet within the category, such as tag, decision, or status.
        /// </summary>
        public string ScopeFacet { get; init; }

        /// <summary>
        /// Normalized reason code used to distinguish recorded evidence groups.
        /// </summary>
        public string ReasonCode { get; init; }

        /// <summary>
        /// Human-readable title to use for the resulting target group.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Human-readable grouping basis for the persisted signal.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Target id that produced this observation.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Compact structured signal captured from persisted artifacts.
        /// </summary>
        public TransformTargetGroupSignal Signal { get; init; }

        /// <summary>
        /// Canonical grouping key used to produce stable target group ids.
        /// </summary>
        public string GroupKey => string.Join("|", [
            "compose.target-grouping.v1",
            NormalizeGroupKeyPart(Category),
            NormalizeGroupKeyPart(ScopeFacet),
            NormalizeGroupKeyPart(ReasonCode),
            NormalizeGroupKeyPart(Signal?.Decision),
            NormalizeGroupKeyPart(Signal?.Status),
            NormalizeGroupKeyPart(Signal?.Tag),
            NormalizeGroupKeyPart(Signal?.Reason)
        ]);

        /// <summary>
        /// Normalizes one grouping-key component without substituting an unknown sentinel.
        /// </summary>
        private static string NormalizeGroupKeyPart(string value)
        {
            value = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return TargetGroupTokenSeparatorRegexPattern().Replace(value, "-").Trim('-');
        }
    }

    /// <summary>
    /// Read-only target scope entry for the agreed transform criteria.
    /// </summary>
    internal sealed record TransformCriteriaTarget
    {
        /// <summary>
        /// Stable target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Absolute workspace directory for the target.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Optional Compose project file path for the target.
        /// </summary>
        public string ProjectPath { get; init; }

        /// <summary>
        /// Current execution status for the target.
        /// </summary>
        public BackgroundTaskStatus Status { get; init; }

        /// <summary>
        /// Latest decision proposal, if any.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }
    }

    /// <summary>
    /// Read-only validation command entry for the agreed transform criteria.
    /// </summary>
    internal sealed record TransformCriteriaValidation
    {
        /// <summary>
        /// Stable order of the validation in the contract.
        /// </summary>
        public int Index { get; init; }

        /// <summary>
        /// Description of what the validation checks or protects.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Validation command from the contract.
        /// </summary>
        public string Command { get; init; }
    }

    /// <summary>
    /// One diagnostic for a transform contract.
    /// </summary>
    internal sealed record TransformDiagnostic
    {
        /// <summary>
        /// Diagnostic severity.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Stable diagnostic code.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Human-readable diagnostic message.
        /// </summary>
        public string Message { get; init; }

        /// <summary>
        /// Suggested remediation, if any.
        /// </summary>
        public string Suggestion { get; init; }
    }

    /// <summary>
    /// Result of resolving a selector or exact target ids.
    /// </summary>
    internal sealed record TransformTargetResolutionResult
    {
        /// <summary>
        /// Normalized selector text that was resolved.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// How the exact target set was selected.
        /// </summary>
        public string TargetSelectionMode { get; init; } = TargetSelectionModes.Selector;

        /// <summary>
        /// Concrete targets selected by the selector.
        /// </summary>
        public IReadOnlyList<TransformTarget> Targets { get; init; } = [];

        /// <summary>
        /// Number of targets available in the current catalog.
        /// </summary>
        public int CatalogTargetCount { get; init; }

        /// <summary>
        /// Target group metadata when the selector resolved through a target-group selector.
        /// </summary>
        public TransformTargetGroupSummary TargetGroup { get; init; }

        /// <summary>
        /// Cumulative target-group target ids that could not be resolved to current transform targets.
        /// </summary>
        public IReadOnlyList<string> UnresolvedTargetIds { get; init; } = [];

        /// <summary>
        /// Selector diagnostics emitted while resolving the selector.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; } = [];

        /// <summary>
        /// Whether the selector resolved without error diagnostics.
        /// </summary>
        public bool Ok => !Diagnostics.Any(diagnostic =>
            string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Read-only summary of the agreed transform requirements and evidence.
    /// </summary>
    internal sealed record TransformCriteriaSummary
    {
        /// <summary>
        /// Whether the criteria request succeeded.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Operation name for JSON responses.
        /// </summary>
        public string Operation { get; init; } = "criteria";

        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Internal transform lifecycle state.
        /// </summary>
        [JsonIgnore]
        public TransformLifecycleStatus Status { get; init; }

        /// <summary>
        /// Contract backing the current criteria.
        /// </summary>
        public TransformContract Contract { get; init; }

        /// <summary>
        /// Human-readable transform instructions.
        /// </summary>
        public string Instructions { get; init; }

        /// <summary>
        /// Contract diagnostics, if any.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; } = [];

        /// <summary>
        /// Number of contract patterns.
        /// </summary>
        public int PatternCount => Patterns?.Count ?? 0;

        /// <summary>
        /// Contract patterns selected for the transform.
        /// </summary>
        public IReadOnlyList<ChangePattern> Patterns { get; init; }

        /// <summary>
        /// Number of contract validations.
        /// </summary>
        public int ValidationCount => Validations?.Count ?? 0;

        /// <summary>
        /// Contract validation commands.
        /// </summary>
        public IReadOnlyList<TransformCriteriaValidation> Validations { get; init; }

        /// <summary>
        /// Number of targets in scope.
        /// </summary>
        public int TargetCount => Targets?.Count ?? 0;

        /// <summary>
        /// Targets in scope for the transform.
        /// </summary>
        public IReadOnlyList<TransformCriteriaTarget> Targets { get; init; }

        /// <summary>
        /// Suggested next operator actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Result for one target selected by a transform iteration.
    /// </summary>
    internal sealed record TransformTargetExecutionResult
    {
        /// <summary>
        /// Stable target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Whether the target matched the selector.
        /// </summary>
        public bool SelectorMatched { get; init; } = true;

        /// <summary>
        /// Whether the target would run in a dry run.
        /// </summary>
        public bool WouldRun { get; init; }

        /// <summary>
        /// Whether the target was accepted for execution.
        /// </summary>
        public bool Accepted { get; init; }

        /// <summary>
        /// Whether execution started for the target.
        /// </summary>
        public bool Started { get; init; }

        /// <summary>
        /// Whether execution completed during this command.
        /// </summary>
        public bool Completed { get; init; }

        /// <summary>
        /// Whether guidance applies to this target in the iteration.
        /// </summary>
        public bool GuidanceApplied { get; init; }

        /// <summary>
        /// Number of explicit review feedback items applying to this target.
        /// </summary>
        public int ReviewFeedbackCount { get; init; }

        /// <summary>
        /// Pattern selector used for the target iteration.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Status before the iteration started.
        /// </summary>
        public BackgroundTaskStatus PreviousStatus { get; init; }

        /// <summary>
        /// Status after the iteration finished, if execution started.
        /// </summary>
        public BackgroundTaskStatus? FinalStatus { get; init; }

        /// <summary>
        /// Execution decision before the iteration started.
        /// </summary>
        public ExecutionDecisionKind? PreviousDecision { get; init; }

        /// <summary>
        /// Execution decision after the iteration finished, if execution started.
        /// </summary>
        public ExecutionDecisionKind? FinalDecision { get; init; }

        /// <summary>
        /// Human-readable skip or iteration reason.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Error captured for this target iteration, if any.
        /// </summary>
        public string Error { get; init; }
    }

    /// <summary>
    /// Result for a transform iteration started by the run operation.
    /// </summary>
    internal sealed record TransformIterationResult
    {
        /// <summary>
        /// Whether the iteration request succeeded.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Operation name for JSON responses.
        /// </summary>
        public string Operation { get; init; } = "run";

        /// <summary>
        /// Whether this was a non-mutating preview.
        /// </summary>
        public bool DryRun { get; init; }

        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Monotonic iteration id for mutating executions.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? IterationId { get; init; }

        /// <summary>
        /// Immutable snapshot used by this operation, absent for previews or contract-free work.
        /// </summary>
        public int? ContractRevision { get; init; }

        /// <summary>
        /// Digest used by this operation, or the current digest checked by a preview.
        /// </summary>
        public string ContractDigest { get; init; }

        /// <summary>
        /// Target selector used for the iteration.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Whether the selector was explicit or inferred from a single/default target.
        /// </summary>
        public string TargetSelectionMode { get; init; } = TargetSelectionModes.Selector;

        /// <summary>
        /// Pattern selector used for the iteration.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Whether criteria acceptance was supplied.
        /// </summary>
        public bool CriteriaAccepted { get; init; }

        /// <summary>
        /// Contract diagnostics considered before running.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; }

        /// <summary>
        /// Maximum target parallelism requested for the iteration.
        /// </summary>
        public int MaxParallelism { get; init; }

        /// <summary>
        /// Number of targets matched by the selector.
        /// </summary>
        public int SelectedTargetCount => Targets.Count(target => target.SelectorMatched);

        /// <summary>
        /// Whether guidance was supplied for the iteration.
        /// </summary>
        public bool GuidanceApplied { get; init; }

        /// <summary>
        /// Number of applied review decisions that request changes.
        /// </summary>
        public int ReviewFeedbackCount { get; init; }

        /// <summary>
        /// Number of targets accepted for execution.
        /// </summary>
        public int AcceptedTargetCount => Targets.Count(target => target.Accepted);

        /// <summary>
        /// Number of selected targets skipped before execution.
        /// </summary>
        public int SkippedTargetCount => Targets.Count(target => !target.Accepted);

        /// <summary>
        /// Per-target execution results.
        /// </summary>
        public IReadOnlyList<TransformTargetExecutionResult> Targets { get; init; }

        /// <summary>
        /// Suggested next operator actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Result for a transform criteria authoring operation.
    /// </summary>
    internal sealed record TransformAuthoringResult
    {
        /// <summary>
        /// Whether the authoring operation succeeded.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Authoring operation name.
        /// </summary>
        public string Operation { get; init; }

        /// <summary>
        /// Whether the operation only previewed changes.
        /// </summary>
        public bool DryRun { get; init; }

        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Stable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Internal lifecycle state after authoring.
        /// </summary>
        [JsonIgnore]
        public TransformLifecycleStatus Status { get; init; }

        /// <summary>
        /// Absolute transform state directory.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Authoring target or mode.
        /// </summary>
        public string Target { get; init; }

        /// <summary>
        /// Most recent used snapshot, absent until the contract has been used.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? LastUsedContractRevision { get; init; }

        /// <summary>
        /// Digest of the saved current contract, or the current input checked by an edit preview.
        /// </summary>
        public string ContractDigest { get; init; }

        /// <summary>
        /// Number of contract expected patterns.
        /// </summary>
        public int PatternCount { get; init; }

        /// <summary>
        /// Number of contract validation commands.
        /// </summary>
        public int ValidationCount { get; init; }

        /// <summary>
        /// Contract diagnostics produced by authoring.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; } = [];

        /// <summary>
        /// Suggested next operator actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Result for a transform state delete operation.
    /// </summary>
    internal sealed record TransformDeleteResult
    {
        /// <summary>
        /// Whether the delete operation succeeded.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Operation name.
        /// </summary>
        public string Operation { get; init; } = "delete";

        /// <summary>
        /// Whether deletion was only previewed.
        /// </summary>
        public bool DryRun { get; init; }

        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Stable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Current execution state at deletion time.
        /// </summary>
        public BackgroundTaskStatus CurrentStatus { get; init; }

        /// <summary>
        /// Absolute transform state directory.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Transform state path relative to the workspace.
        /// </summary>
        public string RelativeFilePath { get; init; }

        /// <summary>
        /// Number of targets tracked by the transform.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Number of changed files detected before deletion.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Whether a dry run would delete the transform state.
        /// </summary>
        public bool WouldDelete { get; init; }

        /// <summary>
        /// Whether transform state was deleted.
        /// </summary>
        public bool Deleted { get; init; }

        /// <summary>
        /// Non-blocking warning emitted by deletion.
        /// </summary>
        public string Warning { get; init; }

        /// <summary>
        /// Suggested next operator actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Machine-readable transform contract schema guidance for agents.
    /// </summary>
    internal sealed record TransformContractSchemaResult
    {
        /// <summary>
        /// Whether the schema request succeeded.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Operation name.
        /// </summary>
        public string Operation { get; init; } = "schema";

        /// <summary>
        /// Required top-level contract fields.
        /// </summary>
        public IReadOnlyList<string> RequiredFields { get; init; }

        /// <summary>
        /// Fields needed for execution-ready contracts.
        /// </summary>
        public IReadOnlyList<string> ExecutionFields { get; init; }

        /// <summary>
        /// Field-level authoring guidance.
        /// </summary>
        public IReadOnlyDictionary<string, string> Fields { get; init; }

        /// <summary>
        /// Allowed values for enumerated fields.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Enums { get; init; }

        /// <summary>
        /// Copyable contract skeleton using the current schema.
        /// </summary>
        public TransformContract Skeleton { get; init; }

        /// <summary>
        /// Example contract using the current schema.
        /// </summary>
        public TransformContract Example { get; init; }

        /// <summary>
        /// Additional authoring notes.
        /// </summary>
        public IReadOnlyList<string> Notes { get; init; }

        /// <summary>
        /// Suggested next operator actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; }
    }

    /// <summary>
    /// Identifies a name collision without confusing it with other authoring conflicts.
    /// </summary>
    internal sealed class TransformNameConflictException(string name)
        : InvalidOperationException($"Transform `{name}` already exists.")
    {
    }

    /// <summary>
    /// Indicates that persisted transform state exists but cannot be loaded by this Compose build.
    /// </summary>
    internal sealed class TransformStateIncompatibleException : Exception
    {
        /// <summary>
        /// Initializes an incompatible transform-state error while preserving the underlying load failure.
        /// </summary>
        internal TransformStateIncompatibleException(string transformId, Exception innerException)
            : base(
                innerException?.Message
                    ?? $"Transform `{transformId}` state is incompatible with this Compose build.",
                innerException)
        {
        }
    }

    /// <summary>
    /// Shared transform service for headless CLI, plugin skills, and future MCP adapters.
    /// </summary>
    /// <summary>
    /// Shared user-facing transform compatibility messages.
    /// </summary>
    internal static class TransformCompatibilityMessages
    {
        /// <summary>
        /// Removes embedded cleanup instructions from one compatibility diagnosis.
        /// </summary>
        /// <param name="reason">Raw compatibility failure text.</param>
        /// <returns>Concise diagnosis suitable for CLI and dashboard presentation.</returns>
        internal static string DisplayReason(string reason)
        {
            const string cleanupSuffix = " Delete and recreate the transform state.";
            reason = reason.TrimToNull()
                ?? "Transform state is incompatible with this Compose build.";
            return reason.EndsWith(cleanupSuffix, StringComparison.Ordinal)
                ? reason[..^cleanupSuffix.Length]
                : reason;
        }
    }

    /// <summary>
    /// Coordinates transform lifecycle, execution, and persisted read models.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Matches non-token characters in deterministic issue ids.
        /// </summary>
        [GeneratedRegex(@"[^a-z0-9]+")]
        private static partial Regex TargetGroupTokenSeparatorRegexPattern();

        /// <summary>
        /// Matches word separators in issue titles.
        /// </summary>
        [GeneratedRegex(@"[^A-Za-z0-9]+")]
        private static partial Regex IssueTitleSeparatorRegexPattern();

        /// <summary>
        /// Executes one transform target through the agent loop.
        /// </summary>
        internal delegate Task TransformTargetExecutor(
            TransformTarget target,
            bool resume,
            string guidance,
            string patternScope,
            string model,
            TransformQueueClaim queueClaim,
            ILogger logger,
            CancellationToken cancellationToken);

        /// <summary>
        /// Upper bound for automatic target parallelism.
        /// </summary>
        private const int AutoParallelDegreeCap = 4;

        /// <summary>
        /// Compose service settings.
        /// </summary>
        private readonly Settings settings;

        /// <summary>
        /// Directory containing transform state.
        /// </summary>
        private readonly string stateDirectory;

        /// <summary>
        /// Shared data root containing the root database.
        /// </summary>
        private readonly string sharedDataRoot;

        /// <summary>
        /// Whether this service uses a caller-supplied standalone state root.
        /// </summary>
        private readonly bool usesExplicitStateRoot;

        /// <summary>
        /// Optional explicit transform database path for DB-backed inspection.
        /// </summary>
        private readonly string databasePath;

        /// <summary>
        /// Workspace metadata loaded from an explicit transform database path.
        /// </summary>
        private readonly TransformWorkspaceMetadata workspaceMetadata;

        /// <summary>
        /// Target executor implementation.
        /// </summary>
        private readonly TransformTargetExecutor transformTargetExecutor;

        /// <summary>
        /// Factory for transform event sinks.
        /// </summary>
        private readonly Func<Transform, TransformEventSinkOptions, TransformEventSink> transformEventSinkFactory;

        /// <summary>
        /// Returns machine-readable transform contract schema guidance for agent authoring.
        /// </summary>
        internal static TransformContractSchemaResult GetContractSchema() =>
            new() {
                RequiredFields = ["name", "goal", "scope.authority"],
                ExecutionFields = ["access.allowExternalReads", "access.deny", "scope.authority", "scope.issues", "requirements", "expectedPatterns", "forbiddenPatterns", "validationCommands", "execution.skills", "execution.subagents", "execution.mcpServers"],
                Fields = new Dictionary<string, string> {
                    ["name"] = "Short transform name; normalized to kebab-case and used as the stable handle.",
                    ["goal"] = "Clear user-approved goal and behavior to preserve.",
                    ["access.allowExternalReads"] = "Whether agents may read outside the workspace. Defaults to true; protected application state remains denied.",
                    ["access.deny"] = "Optional workspace-relative or absolute globs denying reads and writes. Denials override write scope and external read permission.",
                    ["scope.authority"] = "Required source of truth for the work boundary. Use search for discovery/search-scoped transforms and issue for issue-driven fixes.",
                    ["scope.workspaceRoot"] = "Optional workspace root hint. The CLI --workspace flag controls where files are persisted.",
                    ["scope.issues"] = "Issue workset for issue-authority transforms. Omit when scope.authority is search.",
                    ["scope.issues.imports"] = "Structured issue inputs to load and normalize. The supported importer is csv.",
                    ["scope.issues.imports[].id"] = "Optional kebab-case issue import id. Missing ids are generated.",
                    ["scope.issues.imports[].importer"] = "Issue importer. Must be csv.",
                    ["scope.issues.imports[].env"] = "Environment variable containing the issue import path. Specify exactly one of env or path.",
                    ["scope.issues.imports[].path"] = "Workspace-relative issue import path. Specify exactly one of env or path.",
                    ["scope.issues.imports[].columns.file"] = "CSV header containing file paths. Required unless Compose can infer one unambiguously.",
                    ["scope.issues.imports[].columns.startLine"] = "Optional CSV header containing 1-based start lines.",
                    ["scope.issues.imports[].columns.startColumn"] = "Optional CSV header containing 1-based start columns.",
                    ["scope.issues.imports[].columns.endLine"] = "Optional CSV header containing 1-based end lines. Missing values default to startLine.",
                    ["scope.issues.imports[].columns.endColumn"] = "Optional CSV header containing 1-based end columns.",
                    ["scope.issues.imports[].columns.code"] = "Optional CSV header containing diagnostic codes or rules.",
                    ["scope.issues.imports[].columns.message"] = "Optional CSV header containing diagnostic messages.",
                    ["scope.issues.imports[].columns.severity"] = "Optional CSV header containing severity values.",
                    ["scope.issues.imports[].columns.target"] = "Optional CSV header containing target ids.",
                    ["scope.issues.focus"] = "Optional default focus filter for imported issues. Use codes, severities, paths, categories, messageContains, or limit.",
                    ["scope.include"] = "Optional workspace-relative globs permitting writes within selected targets. Does not restrict reads.",
                    ["scope.exclude"] = "Optional workspace-relative globs excluding writes only. Use access.deny to prevent reads and writes.",
                    ["scope.includeNestedRepos"] = "Whether nested git repositories are in scope. Defaults to false.",
                    ["scope.includeTemp"] = "Whether files under the OS temp directory are in scope. Defaults to false.",
                    ["requirements[].id"] = "Optional kebab-case requirement id. Missing ids are generated.",
                    ["requirements[].description"] = "Required user-approved rule, boundary, invariant, or done-state statement. Write each requirement once.",
                    ["expectedPatterns"] = "Expected source-code patterns for the transform. Use find only for deletes, ensure only for inserts, and both find and ensure for replacements/remediations. Do not put requirements, scope, or validation commands here.",
                    ["expectedPatterns[].id"] = "Optional kebab-case pattern id. Missing ids are generated.",
                    ["expectedPatterns[].title"] = "Required short title.",
                    ["expectedPatterns[].description"] = "Required explanation of the expected source-code pattern and why the transform should produce it.",
                    ["expectedPatterns[].find"] = "Current/source matcher to find. Shape depends on snippet and optional placeholders. Omit for insert-only patterns.",
                    ["expectedPatterns[].ensure"] = "Final-state matcher that defines what concrete code, config, or text must be present after the transform. Shape depends on snippet and optional placeholders. Omit only for pure delete patterns.",
                    ["expectedPatterns[].find.snippet"] = "Required representative current-state snippet when this form is present. Snippets without placeholders compile to exact runtime matchers; snippets with placeholders compile to regex runtime matchers.",
                    ["expectedPatterns[].find.placeholders"] = "Optional snippet tokens that vary. Listed tokens match any value of the same kind; all other tokens stay fixed.",
                    ["expectedPatterns[].globs"] = "Optional workspace-relative scope filters for the entire pattern.",
                    ["expectedPatterns[].ensure.snippet"] = "Required representative final-state snippet when this form is present. Snippets without placeholders compile to exact runtime matchers; snippets with placeholders compile to regex runtime matchers.",
                    ["expectedPatterns[].ensure.placeholders"] = "Optional snippet tokens that vary. Listed tokens match any value of the same kind; all other tokens stay fixed.",
                    ["forbiddenPatterns"] = "Forbidden source-code patterns that must not be introduced. When find is present, its original-code match is required in the same edit before forbid applies.",
                    ["forbiddenPatterns[].id"] = "Optional kebab-case forbidden pattern id. Missing ids are generated.",
                    ["forbiddenPatterns[].title"] = "Required short title for the forbidden pattern.",
                    ["forbiddenPatterns[].description"] = "Required explanation of the forbidden workaround and preferred guidance. Do not add a separate preferred field.",
                    ["forbiddenPatterns[].find"] = "Optional original-code condition that must match the before side of the same edit as forbid. Omit to forbid the code throughout the pattern's file scope.",
                    ["forbiddenPatterns[].find.snippet"] = "Required original source snippet when this form is present. Snippets without placeholders compile to exact runtime matchers; snippets with placeholders compile to regex runtime matchers.",
                    ["forbiddenPatterns[].find.placeholders"] = "Optional snippet tokens that vary. Listed tokens match any value of the same kind; all other tokens stay fixed.",
                    ["forbiddenPatterns[].globs"] = "Optional workspace-relative scope filters for the entire pattern.",
                    ["forbiddenPatterns[].forbid"] = "Required anti-pattern that must not be introduced where the optional find condition matches. Shape depends on snippet and optional placeholders.",
                    ["forbiddenPatterns[].forbid.snippet"] = "Required representative forbidden snippet when this form is present. Snippets without placeholders compile to exact runtime matchers; snippets with placeholders compile to regex runtime matchers.",
                    ["forbiddenPatterns[].forbid.placeholders"] = "Optional snippet tokens that vary. Listed tokens match any value of the same kind; all other tokens stay fixed.",
                    ["validationCommands[].id"] = "Optional kebab-case validation id. Missing ids are generated.",
                    ["validationCommands[].description"] = "Required explanation of what this validation checks or protects.",
                    ["validationCommands[].command"] = "Required shell command that validates the transform.",
                    ["execution"] = "Optional explicit allowlists for execution skills, delegated subagents, and MCP servers. Omit when no capability is approved.",
                    ["execution.skills"] = "Skill names approved for the root execution agent. Use a plugin-qualified name when run preflight reports a conflict. Empty or omitted disables custom skills.",
                    ["execution.subagents"] = "Subagent names approved for delegation. Use a plugin-qualified name when run preflight reports a conflict. Empty or omitted disables subagents.",
                    ["execution.mcpServers"] = "MCP server names approved for use. Empty or omitted disables MCP servers."
                },
                Enums = new Dictionary<string, IReadOnlyList<string>> {
                    ["scope.authority"] = TransformScopeAuthority.ValidValues,
                    ["scope.issues.imports[].importer"] = [TransformContractScope.TransformContractIssueImport.CsvImporter]
                },
                Skeleton = CreateContractSkeleton(),
                Example = CreateContractExample(),
                Notes = [
                    "Save early with compose transform create --contract-file - --json so the dashboard can show the plan without running it.",
                    "Copy skeleton for a new contract, then omit or leave empty optional fields that do not apply. Use example only as a worked reference for expectedPatterns, forbiddenPatterns, and validationCommands shape; do not copy example-specific OldApi/NewApi values into real contracts.",
                    "access, requirements, expectedPatterns, forbiddenPatterns, validationCommands, and execution are optional contract sections.",
                    "Scope include/exclude globs limit writes only. Access deny globs restrict reads and writes; built-in protected-state rules always apply. External reads default to enabled, but never grant external writes.",
                    "execution.skills, execution.subagents, and execution.mcpServers accept explicit names only; wildcard values are not supported.",
                    "Each execution capability name must resolve to one discoverable capability. If multiple plugins expose a skill or subagent name, use the exact plugin-qualified name reported by run preflight diagnostics.",
                    "Use forbiddenPatterns when user-approved guidance names known bad workarounds or forbidden results.",
                    "Pattern operation is inferred from shape: find only deletes, ensure only inserts, and find plus ensure replaces/remediates.",
                    "Authored forms use snippet and optional placeholders. Optional globs belong to the containing pattern and scope every form together. Snippets without placeholders compile to exact runtime matchers; snippets with placeholders compile to regex runtime matchers.",
                    "Use `compose transform revise <id> --expected-digest <sha256> --contract-file - --json` to save edits safely.",
                    "Saving updates the current contract. Run or analysis startup snapshots changed content; unchanged content reuses the last used revision. Revise with --expected-digest from contract inspection.",
                    "Saving does not run a transform. Preview the exact run and obtain explicit user agreement before using --accept-criteria.",
                    "Use `compose transform inspect <id> --section contract --json` to read the saved contract and revision before editing.",
                    "Use `compose transform inspect <id> --section all --json` to review evidence.",
                    "Set scope.authority to search for broad model-driven migrations where patterns/search discover candidates.",
                    "Set scope.authority to issue and define scope.issues.imports for focused fixes driven by imported diagnostics.",
                    "search authority contracts must not include scope.issues; issue authority contracts must include scope.issues.imports.",
                    "Issue evidence can show that an issue span was touched, but touched is not the same as fixed unless pattern, validation, or explicit oracle evidence establishes resolution.",
                    "Pattern globs do not grant edit permission. Iteration target selection and Queue API writeBoundary control writable files."
                ],
                NextActions = [
                    "compose transform create --contract-file - --json",
                    "compose transform revise <id-or-name> --expected-digest <sha256> --contract-file - --json",
                    "compose transform inspect <id-or-name> --json",
                    "compose transform inspect <id-or-name> --section all --json"
                ]
            };

        /// <summary>
        /// Creates the copyable contract skeleton shown in help and schema output.
        /// </summary>
        internal static TransformContract CreateContractSkeleton() =>
            new() {
                Name = "short-kebab-case-name",
                Goal = "Describe the transform goal and behavior to preserve.",
                Access = new(),
                Scope = new TransformContractScope {
                    Authority = TransformScopeAuthority.Search,
                    Include = [],
                    Exclude = []
                },
                Requirements = [],
                ExpectedPatterns = [],
                ForbiddenPatterns = [],
                Validations = []
            };

        /// <summary>
        /// Creates the worked contract example shown in schema output.
        /// </summary>
        private static TransformContract CreateContractExample() =>
            new() {
                Name = "short-kebab-case-name",
                Goal = "Describe the transform goal and behavior to preserve.",
                Scope = new TransformContractScope {
                    Authority = TransformScopeAuthority.Search,
                    Include = ["src/**/*.cs"],
                    Exclude = ["**/bin/**", "**/obj/**"],
                    IncludeNestedRepos = false,
                    IncludeTemp = false
                },
                Requirements = [
                    new TransformContractRequirement {
                        Id = "preserve-behavior",
                        Description = "Do not change public behavior unless explicitly required by the transform goal."
                    },
                    new TransformContractRequirement {
                        Id = "validated-result",
                        Description = "Validation commands pass after the transform."
                    }
                ],
                ExpectedPatterns = [
                    new TransformContractPattern {
                        Id = "replace-old-api",
                        Title = "Replace old API usage",
                        Description = "Replace OldApi.Call(value) with NewApi.Call(value) while preserving error behavior.",
                        Globs = ["src/**/*.cs"],
                        Find = new TransformContractAuthoringForm {
                            Snippet = "OldApi.Call(value)",
                            Placeholders = ["value"],
                        },
                        Ensure = new TransformContractAuthoringForm {
                            Snippet = "NewApi.Call(value)",
                        }
                    },
                    new TransformContractPattern {
                        Id = "delete-obsolete-shim",
                        Title = "Remove obsolete compatibility shim",
                        Description = "Delete target-local compatibility shims once callers use the new shared API.",
                        Find = new TransformContractAuthoringForm {
                            Snippet = "class OldApiCompatibilityShim"
                        }
                    },
                    new TransformContractPattern {
                        Id = "insert-registration",
                        Title = "Add required service registration",
                        Description = "Insert the new service registration when the target uses the migrated API.",
                        Globs = ["**/*.cs"],
                        Ensure = new TransformContractAuthoringForm {
                            Snippet = "services.AddNewApi(options);",
                        }
                    }
                ],
                ForbiddenPatterns = [
                    new TransformContractForbiddenPattern {
                        Id = "no-local-workaround",
                        Title = "Do not add local workarounds",
                        Description = "Do not add target-local aliases or hand-written compatibility shims to dodge the migration. Fix the shared abstraction or approved pattern instead.",
                        Globs = ["src/**/*.cs"],
                        Forbid = new TransformContractAuthoringForm {
                            Snippet = "class OldApiCompatibilityShim",
                        }
                    }
                ],
                Validations = [
                    new TransformContractValidation {
                        Id = "build",
                        Description = "Builds the selected workspace to confirm the migrated code compiles.",
                        Command = "dotnet build"
                    }
                ],
                Execution = new TransformContractExecution {
                    Skills = ["migrate", "refactor"],
                    Subagents = ["fixer", "tester"],
                    McpServers = ["source-index"]
                }
            };

        /// <summary>
        /// Initializes a new instance of the <see cref="TransformService"/> class.
        /// </summary>
        internal TransformService(
            Settings settings = null,
            string stateDirectory = null,
            TransformTargetExecutor transformTargetExecutor = null,
            Func<Transform, TransformEventSinkOptions, TransformEventSink> transformEventSinkFactory = null,
            string databasePath = null)
        {
            this.settings = settings ?? new Settings();
            this.databasePath = string.IsNullOrWhiteSpace(databasePath)
                ? null
                : PathUtils.Normalize(databasePath);
            usesExplicitStateRoot = !string.IsNullOrWhiteSpace(stateDirectory);
            this.stateDirectory = !string.IsNullOrWhiteSpace(stateDirectory)
                ? PathUtils.Normalize(stateDirectory)
                : this.databasePath is not null
                ? Path.GetDirectoryName(this.databasePath) ?? this.settings.WorkspaceDirectory
                : TransformDataPaths.ResolveDataRoot(this.settings);
            sharedDataRoot = string.IsNullOrWhiteSpace(this.settings.DataRoot)
                ? this.stateDirectory
                : PathUtils.Normalize(this.settings.DataRoot);
            if (this.databasePath is null) {
                var dataRoot = this.stateDirectory;
                TransformDataPaths.EnsureDataRoot(dataRoot);
                if (!usesExplicitStateRoot) {
                    RootDatabase.OpenForDataRoot(dataRoot);
                }
                Directory.CreateDirectory(this.stateDirectory);
                workspaceMetadata = TransformWorkspaceMetadataProvider.Capture(this.settings);
                if (!usesExplicitStateRoot) {
                    UpsertCatalogWorkspace(workspaceMetadata);
                }
            }
            this.transformTargetExecutor = transformTargetExecutor;
            this.transformEventSinkFactory = transformEventSinkFactory;
        }

        /// <summary>
        /// The workspace-local transform state directory.
        /// </summary>
        internal string StateDirectory => stateDirectory;

        /// <summary>
        /// Opens the root Compose database for this service's data root.
        /// </summary>
        private RootDatabase OpenRootDatabase() =>
            RootDatabase.OpenForDataRoot(sharedDataRoot);

        /// <summary>
        /// Creates the durable session-registration callback for catalog-backed transforms.
        /// </summary>
        private Action<string> CreateSessionRegistration(Transform transform)
        {
            if (usesExplicitStateRoot || transform is null) return null;
            return sessionId => OpenRootDatabase().RegisterTransformSession(
                transform.Id,
                sessionId,
                settings.Copilot?.ConfigDirectory);
        }

        /// <summary>
        /// Upserts workspace metadata into the root Compose catalog.
        /// </summary>
        private void UpsertCatalogWorkspace(TransformWorkspaceMetadata metadata)
        {
            if (usesExplicitStateRoot) return;
            metadata = (metadata ?? TransformWorkspaceMetadataProvider.Capture(settings)).Normalize();
            var now = DateTime.UtcNow;
            OpenRootDatabase().UpsertWorkspace(new WorkspaceRecord {
                Id = metadata.WorkspaceKey,
                WorkspaceRoot = metadata.WorkspaceRoot,
                GitRoot = metadata.GitRoot,
                GitCommonDirectory = metadata.GitCommonDirectory,
                Branch = metadata.Branch,
                HeadCommit = metadata.HeadCommit,
                DefaultBranch = metadata.DefaultBranch,
                PrimaryRemoteName = metadata.PrimaryRemoteName,
                PrimaryRemoteUrl = metadata.PrimaryRemoteUrl,
                DisplayName = Path.GetFileName(metadata.WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                CreatedAt = now,
                UpdatedAt = metadata.ObservedAt == default ? now : metadata.ObservedAt,
                LastSeenAt = now
            });
        }

        /// <summary>
        /// Upserts a transform summary into the root Compose catalog.
        /// </summary>
        private void UpsertCatalogTransform(Transform transform)
        {
            if (usesExplicitStateRoot) return;
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            UpsertCatalogWorkspace(transform.WorkspaceMetadata);
            var context = CreateTransformReadModelContext(transform);
            var summary = context.Summary;
            OpenRootDatabase().UpsertTransform(new TransformRecord {
                Id = transform.Id,
                WorkspaceId = transform.WorkspaceMetadata.WorkspaceKey,
                Name = transform.Name,
                StateDirectory = transform.StateDirectory,
                DatabasePath = transform.DatabaseFilePath,
                CurrentStatus = summary.CurrentStatus.ToString(),
                StatusLabel = summary.StatusPresentation?.Label,
                StatusTone = summary.StatusPresentation?.Tone,
                TargetCount = summary.TargetCount,
                CompletedTargetCount = summary.TargetStatusCounts?.Completed ?? 0,
                ChangedFileCount = context.Targets.Sum(target => target.ChangedFileCount),
                CreatedAt = transform.CreatedAt,
                UpdatedAt = transform.UpdatedAt,
                LastOpenedAt = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Creates the transform event sink for durable control-plane observability.
        /// </summary>
        private TransformEventSink CreateEventSink(Transform transform, TransformEventSinkOptions options = null) =>
            transformEventSinkFactory?.Invoke(transform, options ?? new TransformEventSinkOptions())
                ?? new TransformEventSink(transform, options: options);

        /// <summary>
        /// Returns all transforms in the workspace state directory, failing strictly unless a load-error sink is supplied.
        /// </summary>
        /// <param name="onLoadError">Optional sink enabling explicit best-effort loading.</param>
        /// <param name="refreshWorkspaceMetadata">Whether to refresh persisted workspace metadata.</param>
        /// <param name="useCurrentContract">Whether to load editable content instead of the operation's snapshot.</param>
        /// <returns>Readable transforms in the service scope.</returns>
        internal IReadOnlyList<Transform> LoadTransforms(
            Action<string, Exception> onLoadError = null,
            bool refreshWorkspaceMetadata = true,
            bool useCurrentContract = false)
        {
            var pendingDeleteIds = RetryPendingTransformDeletes();
            var loaded = databasePath is not null
                ? [Transform.LoadDatabase(databasePath, useCurrentContract: useCurrentContract)]
                : Transform.LoadAll(stateDirectory, onLoadError, useCurrentContract);
            var transforms = FilterPendingDeleteTransforms(
                FilterLoadedTransforms(loaded),
                pendingDeleteIds);
            return refreshWorkspaceMetadata
                ? RefreshLoadedTransforms(transforms, onLoadError)
                : transforms;
        }

        /// <summary>
        /// Excludes transforms that have a catalog-backed optimistic delete pending.
        /// </summary>
        private static IReadOnlyList<Transform> FilterPendingDeleteTransforms(IReadOnlyList<Transform> transforms, ISet<string> pendingDeleteIds)
        {
            if (pendingDeleteIds is null || pendingDeleteIds.Count == 0) {
                return transforms;
            }
            return [.. (transforms ?? []).Where(transform => !pendingDeleteIds.Contains(transform.Id))];
        }

        /// <summary>
        /// Keeps a workspace-scoped service from reading transforms owned by other workspaces.
        /// </summary>
        private IReadOnlyList<Transform> FilterLoadedTransforms(IReadOnlyList<Transform> transforms)
        {
            if (databasePath is not null || usesExplicitStateRoot || workspaceMetadata is null) {
                return transforms;
            }
            return [.. (transforms ?? []).Where(transform =>
                string.Equals(transform.WorkspaceMetadata?.WorkspaceKey, workspaceMetadata.WorkspaceKey, StringComparison.OrdinalIgnoreCase))];
        }

        /// <summary>
        /// Refreshes cheap workspace metadata for transforms opened through a workspace-scoped service.
        /// </summary>
        private IReadOnlyList<Transform> RefreshLoadedTransforms(
            IReadOnlyList<Transform> transforms,
            Action<string, Exception> onLoadError)
        {
            if (databasePath is not null || workspaceMetadata is null) {
                return transforms;
            }
            var compatible = new List<Transform>();
            foreach (var transform in transforms) {
                try {
                    transform.UpdateWorkspaceMetadata(workspaceMetadata);
                    TransformDatabase.Open(transform.DatabaseFilePath)
                        .SaveWorkspaceMetadata(transform, appendObservation: true);
                    compatible.Add(transform);
                }
                catch (TransformDatabaseSchemaIncompatibleException ex) {
                    if (onLoadError is null) throw;
                    onLoadError(transform.Id, ex);
                }
            }
            return compatible;
        }

        /// <summary>
        /// Returns transform summaries for all transforms in the workspace state directory.
        /// </summary>
        internal IReadOnlyList<TransformSummary> ListTransforms(Action<string, Exception> onLoadError = null)
        {
            var loadErrors = new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
            var transforms = LoadTransforms((id, ex) => {
                loadErrors[id] = ex;
                onLoadError?.Invoke(id, ex);
            });
            ReconcileCatalogTransforms(transforms);
            var summaries = new List<TransformSummary>();
            foreach (var transform in transforms) {
                try {
                    summaries.Add(CreateTransformReadModelContext(transform).Summary);
                }
                catch (TransformDatabaseSchemaIncompatibleException ex) {
                    summaries.Add(CreateIncompatibleTransformSummary(transform, ex));
                }
            }
            summaries.AddRange(ListCatalogIncompatibleTransformSummaries(transforms, loadErrors));
            return [.. summaries.OrderByDescending(summary => summary.UpdatedAt).ThenBy(summary => summary.Id, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Lists catalog records that could not be loaded by the current Compose build.
        /// </summary>
        private IReadOnlyList<TransformSummary> ListCatalogIncompatibleTransformSummaries(
            IReadOnlyList<Transform> loadedTransforms,
            IReadOnlyDictionary<string, Exception> loadErrors)
        {
            if (databasePath is not null || usesExplicitStateRoot || workspaceMetadata is null || loadErrors.Count == 0) {
                return [];
            }
            var loadedIds = (loadedTransforms ?? [])
                .Select(transform => transform.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rootDatabase = OpenRootDatabase();
            return [.. rootDatabase.LoadSnapshot().Transforms
                .Where(record => string.Equals(record.WorkspaceId, workspaceMetadata.WorkspaceKey, StringComparison.OrdinalIgnoreCase))
                .Where(record => !loadedIds.Contains(record.Id))
                .Select(record => (Record: record, Exception: loadErrors.GetValueOrDefault(record.Id)))
                .Where(item => item.Exception is not null)
                .Select(item => CreateIncompatibleTransformSummary(item.Record, item.Exception))];
        }

        /// <summary>
        /// Creates a safe transform summary for a loaded transform whose DB schema is incompatible.
        /// </summary>
        private static TransformSummary CreateIncompatibleTransformSummary(Transform transform, TransformDatabaseSchemaIncompatibleException exception)
        {
            return CreateIncompatibleTransformSummary(
                transform.Id,
                transform.Name,
                transform.StateDirectory,
                transform.DatabaseFilePath,
                transform.CreatedAt,
                transform.UpdatedAt,
                transform.Targets?.Count ?? 0,
                exception);
        }

        /// <summary>
        /// Creates a safe transform summary from catalog metadata for an incompatible transform.
        /// </summary>
        private static TransformSummary CreateIncompatibleTransformSummary(TransformRecord record, Exception exception)
        {
            return CreateIncompatibleTransformSummary(
                record.Id,
                record.Name,
                record.StateDirectory,
                record.DatabasePath,
                record.CreatedAt,
                record.UpdatedAt,
                record.TargetCount,
                exception);
        }

        /// <summary>
        /// Creates a safe transform summary for an incompatible database without loading read-model state.
        /// </summary>
        private static TransformSummary CreateIncompatibleTransformSummary(
            string id,
            string name,
            string stateDirectory,
            string databaseFilePath,
            DateTime createdAt,
            DateTime updatedAt,
            int targetCount,
            Exception exception)
        {
            var reason = TransformCompatibilityMessages.DisplayReason(
                GetIncompatibleSchemaException(exception)?.Detail
                    ?? exception?.Message);
            var targetStatusCounts = new TransformTargetStatusCounts { Failed = Math.Max(0, targetCount) };
            return new TransformSummary {
                Id = id,
                Name = name,
                Status = TransformLifecycleStatus.Failed,
                CurrentStatus = BackgroundTaskStatus.Failed,
                StatusPresentation = IncompatibleStatusPresentation(exception),
                IsIncompatible = true,
                IncompatibilityReason = reason,
                Readiness = IncompatibleReadiness(exception),
                StateDirectory = stateDirectory,
                DatabaseFilePath = databaseFilePath,
                RelativeFilePath = GetRelativePath(Directory.GetCurrentDirectory(), stateDirectory),
                TargetCount = Math.Max(0, targetCount),
                ProgressPercentage = 0,
                TargetStatusCounts = targetStatusCounts,
                TargetStatus = new TransformTargetStatusIndex(),
                CreatedAt = createdAt,
                UpdatedAt = updatedAt
            };
        }

        /// <summary>
        /// Creates an incompatible transform status presentation.
        /// </summary>
        private static TransformStatusPresentation IncompatibleStatusPresentation(Exception exception)
        {
            var schemaException = GetIncompatibleSchemaException(exception);
            return new() {
                State = "incompatible",
                Label = schemaException is null ? "Incompatible transform" : "Incompatible database",
                Tone = "warning",
                Icon = "database",
                Summary = TransformCompatibilityMessages.DisplayReason(
                    schemaException?.Detail
                        ?? exception?.Message),
                RawStatus = "Incompatible"
            };
        }

        /// <summary>
        /// Creates fail-closed readiness for an incompatible transform.
        /// </summary>
        private static TransformReadinessSummary IncompatibleReadiness(Exception exception)
        {
            var schemaException = GetIncompatibleSchemaException(exception);
            return new() {
                ReadyToRun = false,
                State = "incompatible",
                Blockers = [
                    new TransformDiagnostic {
                        Severity = "error",
                        Code = schemaException is null ? "incompatible-transform-state" : "incompatible-transform-database",
                        Message = TransformCompatibilityMessages.DisplayReason(
                            schemaException?.Detail
                                ?? exception?.Message),
                        Suggestion = "Delete the unavailable transform if its saved state is no longer needed."
                    }
                ],
                Warnings = [],
                NextActions = []
            };
        }

        /// <summary>
        /// Extracts a transform schema incompatibility from an exception chain.
        /// </summary>
        private static TransformDatabaseSchemaIncompatibleException GetIncompatibleSchemaException(Exception exception)
        {
            while (exception is not null) {
                if (exception is TransformDatabaseSchemaIncompatibleException incompatible) {
                    return incompatible;
                }
                exception = exception.InnerException;
            }
            return null;
        }

        /// <summary>
        /// Builds canonical selector candidates from readable transforms and explicit load failures.
        /// </summary>
        /// <param name="transforms">Readable transforms in the current service scope.</param>
        /// <param name="loadErrors">Explicit transform-id load failures.</param>
        /// <returns>Workspace-scoped readable and unavailable selector candidates.</returns>
        private IReadOnlyList<TransformSelectorCandidate> CreateTransformSelectorCandidates(
            IReadOnlyList<Transform> transforms,
            IReadOnlyDictionary<string, Exception> loadErrors)
        {
            var candidates = new Dictionary<string, TransformSelectorCandidate>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var transform in transforms ?? []) {
                candidates[transform.Id] = new TransformSelectorCandidate(
                    transform.Id,
                    transform.Name,
                    transform,
                    LoadError: null);
            }
            if (databasePath is null
                && !usesExplicitStateRoot
                && workspaceMetadata is not null
                && loadErrors is { Count: > 0 }) {
                foreach (var record in OpenRootDatabase().LoadSnapshot().Transforms.Where(record =>
                    string.Equals(
                        record.WorkspaceId,
                        workspaceMetadata.WorkspaceKey,
                        StringComparison.OrdinalIgnoreCase)
                    && loadErrors.ContainsKey(record.Id))) {
                    candidates[record.Id] = new TransformSelectorCandidate(
                        record.Id,
                        record.Name,
                        Transform: null,
                        loadErrors[record.Id]);
                }
            }
            if (usesExplicitStateRoot || workspaceMetadata is null) {
                foreach (var pair in loadErrors ?? new Dictionary<string, Exception>()) {
                    if (pair.Value is null || candidates.ContainsKey(pair.Key)) continue;
                    candidates[pair.Key] = new TransformSelectorCandidate(
                        pair.Key,
                        Name: null,
                        Transform: null,
                        pair.Value);
                }
            }
            return [.. candidates.Values];
        }

        /// <summary>
        /// Resolves one exact id/name or unique id prefix across readable and unavailable transforms.
        /// </summary>
        /// <param name="selector">Validated transform id, name, or id prefix.</param>
        /// <param name="candidates">Canonical candidates in the current service scope.</param>
        /// <returns>The uniquely selected readable transform.</returns>
        private Transform ResolveTransformSelector(
            string selector,
            IReadOnlyList<TransformSelectorCandidate> candidates)
        {
            var exact = (candidates ?? [])
                .Where(candidate =>
                    string.Equals(candidate.Id, selector, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(candidate.Name)
                        && string.Equals(candidate.Name, selector, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (exact.Count > 1) {
                throw new InvalidOperationException($"Transform selector `{selector}` is ambiguous.");
            }
            if (exact.Count == 1) return ResolveTransformCandidate(selector, exact[0]);
            var prefixes = (candidates ?? [])
                .Where(candidate => candidate.Id.StartsWith(selector, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return prefixes.Count switch {
                1 => ResolveTransformCandidate(selector, prefixes[0]),
                0 => throw new FileNotFoundException(
                    $"Transform `{selector}` was not found in `{stateDirectory}`."),
                _ => throw new InvalidOperationException(
                    $"Transform id prefix `{selector}` is ambiguous.")
            };
        }

        /// <summary>
        /// Returns one readable selector candidate or surfaces its exact load failure.
        /// </summary>
        /// <param name="selector">Original selector used for diagnostics.</param>
        /// <param name="candidate">Unique canonical candidate.</param>
        /// <returns>The readable transform.</returns>
        private static Transform ResolveTransformCandidate(
            string selector,
            TransformSelectorCandidate candidate)
        {
            if (candidate.Transform is not null) return candidate.Transform;
            if (candidate.LoadError is TransformDatabaseSchemaIncompatibleException incompatibleDatabase) {
                throw incompatibleDatabase;
            }
            throw new TransformStateIncompatibleException(
                candidate.Id ?? selector,
                candidate.LoadError
                    ?? new InvalidDataException("Transform state is unavailable."));
        }

        /// <summary>
        /// Canonical readable or unavailable transform identity used by selector resolution.
        /// </summary>
        /// <param name="Id">Exact transform id.</param>
        /// <param name="Name">Catalog or loaded transform name when available.</param>
        /// <param name="Transform">Readable transform instance.</param>
        /// <param name="LoadError">Explicit load failure for an unavailable transform.</param>
        private sealed record TransformSelectorCandidate(
            string Id,
            string Name,
            Transform Transform,
            Exception LoadError);

        /// <summary>
        /// Keeps the root catalog aligned with transform state discovered on disk.
        /// </summary>
        private void ReconcileCatalogTransforms(IReadOnlyList<Transform> transforms)
        {
            if (databasePath is not null || usesExplicitStateRoot || workspaceMetadata is null) return;
            var rootDatabase = OpenRootDatabase();
            var workspaceKey = workspaceMetadata.WorkspaceKey;
            foreach (var record in rootDatabase.LoadSnapshot().Transforms.Where(record =>
                string.Equals(record.WorkspaceId, workspaceKey, StringComparison.OrdinalIgnoreCase)
                && !File.Exists(record.DatabasePath))) {
                rootDatabase.MarkTransformDeletePending(record);
            }
            TransformCleanup.Signal(stateDirectory);
            foreach (var transform in transforms ?? []) {
                UpsertCatalogTransform(transform);
            }
        }

        /// <summary>
        /// Loads a transform by id, id prefix, or name.
        /// </summary>
        internal Transform GetTransform(
            string idOrName,
            bool refreshWorkspaceMetadata = true,
            bool useCurrentContract = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName, nameof(idOrName));
            InputValidation.ValidateResourceToken(idOrName.Trim(), "Transform id or name");
            var loadErrors = new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
            var transforms = LoadTransforms(
                (id, ex) => loadErrors[id] = ex,
                refreshWorkspaceMetadata,
                useCurrentContract);
            return ResolveTransformSelector(
                idOrName,
                CreateTransformSelectorCandidates(transforms, loadErrors));
        }

        /// <summary>
        /// Executes a transform read through one database snapshot.
        /// </summary>
        private T ReadTransformContext<T>(
            string idOrName,
            Func<TransformReadContext, TransformDatabase, T> read)
        {
            ArgumentNullException.ThrowIfNull(read, nameof(read));
            var storage = ResolveTransformReadStorage(idOrName);
            var database = TransformDatabase.OpenReadOnly(storage.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                var context = database.LoadTransformReadContext(storage.StateDirectory);
                ValidateTransformReadSelector(context, idOrName);
                return read(context, database);
            });
        }

        /// <summary>
        /// Executes a full transform model read through one database snapshot.
        /// </summary>
        private T ReadTransformSnapshot<T>(
            string idOrName,
            Func<Transform, TransformDatabase, T> read) =>
            ReadTransformContext(
                idOrName,
                (context, database) => read(
                    database.LoadTransformSnapshot(context.StateDirectory, context.Id),
                    database));

        /// <summary>
        /// Resolves the exact database backing one transform read.
        /// </summary>
        private (string DatabaseFilePath, string StateDirectory) ResolveTransformReadStorage(string idOrName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName, nameof(idOrName));
            InputValidation.ValidateResourceToken(idOrName.Trim(), "Transform id or name");
            if (databasePath is not null) {
                return (databasePath, stateDirectory);
            }
            var transform = GetTransform(idOrName, refreshWorkspaceMetadata: false);
            return (transform.DatabaseFilePath, transform.StateDirectory);
        }

        /// <summary>
        /// Validates a selector against the singleton transform database identity.
        /// </summary>
        private void ValidateTransformReadSelector(
            TransformReadContext context,
            string idOrName)
        {
            if (string.Equals(context.Id, idOrName, StringComparison.OrdinalIgnoreCase)
                || databasePath is null
                    && string.Equals(context.Name, idOrName, StringComparison.OrdinalIgnoreCase)
                || context.Id.StartsWith(idOrName, StringComparison.OrdinalIgnoreCase)) {
                return;
            }
            throw new FileNotFoundException(
                $"Transform `{idOrName}` was not found in `{context.StateDirectory}`.");
        }

        /// <summary>
        /// Loads the lightweight identity for one transform.
        /// </summary>
        private TransformReadContext GetTransformReadContext(string idOrName) =>
            ReadTransformContext(idOrName, static (context, _) => context);

        /// <summary>
        /// Returns the summary for one transform.
        /// </summary>
        internal TransformSummary GetTransformSummary(string idOrName) =>
            CreateTransformReadModelContext(GetTransform(idOrName)).Summary;

        /// <summary>
        /// Returns the summary for an already-loaded transform.
        /// </summary>
        internal static TransformSummary GetTransformSummary(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return CreateTransformReadModelContext(transform).Summary;
        }

        /// <summary>
        /// Reports whether a transform uses the workspace-derived implicit default target.
        /// </summary>
        internal bool UsesImplicitTarget(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return UsesImplicitTarget(transform.Targets.Select(target => target.Id));
        }

        /// <summary>
        /// Reports whether target ids describe the workspace-derived implicit target.
        /// </summary>
        private bool UsesImplicitTarget(IEnumerable<string> targetIds)
        {
            var ids = (targetIds ?? []).Take(2).ToList();
            return settings.UsesImplicitTarget
                && ids.Count == 1
                && string.Equals(
                    ids[0],
                    TargetCatalog.DefaultTargetId,
                    StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns target summaries for one transform.
        /// </summary>
        internal IReadOnlyList<TransformTargetSummary> ListTransformTargets(string idOrName)
        {
            return ListTransformTargets(GetTransform(idOrName));
        }

        /// <summary>
        /// Returns target summaries for an already-loaded transform.
        /// </summary>
        internal static IReadOnlyList<TransformTargetSummary> ListTransformTargets(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return CreateTransformReadModelContext(transform).Targets;
        }

        /// <summary>
        /// Returns target groupings for one transform.
        /// </summary>
        internal IReadOnlyList<TransformTargetGroupSummary> ListTargetGroups(string idOrName)
        {
            return CreateTransformReadModelContext(GetTransform(idOrName)).TargetGroups;
        }

        /// <summary>
        /// Returns target groupings for an already-loaded transform.
        /// </summary>
        private static IReadOnlyList<TransformTargetGroupSummary> ListTargetGroups(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var snapshots = LoadTargetExecutionSnapshots(transform, transform.Targets);
            return ListTargetGroups(transform, snapshots);
        }

        /// <summary>
        /// Returns target groupings using preloaded target execution snapshots.
        /// </summary>
        private static IReadOnlyList<TransformTargetGroupSummary> ListTargetGroups(
            Transform transform,
            IReadOnlyDictionary<string, TargetExecutionSnapshot> snapshots)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var targetStates = (transform.TargetStatus?.Targets ?? []).ToDictionary(
                target => target.TargetId,
                StringComparer.OrdinalIgnoreCase);
            var targets = targetStates.Values
                .Where(IsTargetGroupCandidate)
                .ToList();
            var coveredTargetIds = targets
                .Select(target => target.TargetId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fileEvidenceObservations = snapshots.Values.SelectMany(CreateFileEvidenceTargetGroupObservations).ToList();
            var observations = targets
                .SelectMany(CreateTargetGroupObservations)
                .Concat(fileEvidenceObservations)
                .Concat(CreateQueueTargetGroupObservations(transform, coveredTargetIds, targetStates))
                .ToList();
            return [.. observations
                .GroupBy(observation => observation.GroupKey, StringComparer.OrdinalIgnoreCase)
                .Select(CreateTargetGroup)
                .OrderByDescending(issue => issue.TargetCount)
                .ThenBy(issue => issue.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(issue => issue.Id, StringComparer.OrdinalIgnoreCase)
                .Select((issue, index) => issue with { DisplayIndex = index + 1 })];
        }

        /// <summary>
        /// Returns the saved transform requirements and evidence for one transform.
        /// </summary>
        internal TransformCriteriaSummary GetCriteria(string idOrName) =>
            GetCriteria(GetTransform(idOrName, useCurrentContract: true));

        /// <summary>
        /// Projects criteria and execution summaries from the selected contract context.
        /// </summary>
        private static TransformCriteriaSummary GetCriteria(Transform transform)
        {
            var contract = transform.LoadTransformContract();
            var instructions = contract?.ToInstructionsMarkdown();
            var snapshots = LoadTargetExecutionSnapshots(transform, transform.Targets);
            return new TransformCriteriaSummary {
                TransformId = transform.Id,
                TransformName = transform.Name,
                Status = transform.Status,
                Contract = contract,
                Instructions = instructions,
                Patterns = contract?.ToChangePatterns() ?? [],
                Validations = contract?.ToCriteriaValidations() ?? [],
                Targets = [.. transform.Targets
                    .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(target => {
                        var snapshot = snapshots[target.Id];
                        var status = snapshot.TargetStatus.ToBackgroundTaskStatus();
                        var decision = snapshot.State.DecisionKind;
                        return new TransformCriteriaTarget {
                            TargetId = target.Id,
                            WorkspaceDirectory = target.WorkspaceDirectory,
                            ProjectPath = target.ProjectPath,
                            Status = status,
                            DecisionKind = decision
                        };
                    })],
                NextActions = BuildCriteriaNextActions(transform.Name)
            };
        }

        /// <summary>
        /// Creates a transform from a saved contract without starting execution.
        /// </summary>
        internal TransformAuthoringResult CreateTransformFromContract(
            TransformContract contract,
            bool dryRun = false)
        {
            ArgumentNullException.ThrowIfNull(contract, nameof(contract));
            contract = contract.NormalizeAndValidate();
            var transformName = NormalizeTransformName(contract.Name);
            EnsureTransformNameAvailable(transformName);
            if (dryRun) {
                return BuildAuthoringPreviewResult("create", transformName, contract);
            }
            var transform = Transform.Create(
                stateDirectory,
                new TargetCatalog(),
                workspaceMetadata,
                Transform.CreateFilterSettings(contract.Scope));
            transform.Name = transformName;
            transform.Status = TransformLifecycleStatus.Ready;
            var saved = transform.SaveTransformContract(contract);
            CaptureAuthoringIssueWorkset(transform, contract, saved);
            UpsertCatalogTransform(transform);
            return BuildAuthoringResult("create", transform, contract, saved);
        }

        /// <summary>
        /// Updates the saved current contract without starting execution.
        /// </summary>
        internal TransformAuthoringResult ReviseTransformContract(
            string idOrName,
            TransformContract contract,
            string expectedDigest,
            bool dryRun = false,
            bool requireIdle = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName, nameof(idOrName));
            ArgumentNullException.ThrowIfNull(contract, nameof(contract));
            var transform = GetTransform(idOrName, useCurrentContract: true);
            TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).VerifyContractDigest(expectedDigest, requireIdle);
            contract = contract.NormalizeAndValidate();
            var normalizedName = NormalizeTransformName(contract.Name);
            if (!string.Equals(normalizedName, transform.Name, StringComparison.OrdinalIgnoreCase)) {
                EnsureTransformNameAvailable(normalizedName);
                if (dryRun) {
                    return BuildAuthoringPreviewResult("revise", normalizedName, contract, transform, "contract", expectedDigest);
                }
                transform.Name = normalizedName;
            }
            if (dryRun) {
                return BuildAuthoringPreviewResult("revise", normalizedName, contract, transform, "contract", expectedDigest);
            }
            transform.Status = TransformLifecycleStatus.Ready;
            var saved = TransformDatabase.Open(transform.DatabaseFilePath).SaveContract(
                transform, contract, expectedDigest: expectedDigest, requireIdle: requireIdle);
            CaptureAuthoringIssueWorkset(transform, contract, saved);
            UpsertCatalogTransform(transform);
            return BuildAuthoringResult("revise", transform, contract, saved, "contract");
        }

        /// <summary>
        /// Resolves selected execution capabilities and returns blockers for missing or ambiguous names.
        /// </summary>
        private async Task<ExecutionCapabilityResolution> ResolveExecutionCapabilitiesAsync(
            TransformContract contract,
            string cliPath,
            CancellationToken cancellationToken)
        {
            var execution = contract?.Execution;
            if (execution is null) {
                return ExecutionCapabilityResolution.Empty;
            }
            if (transformTargetExecutor is null && string.IsNullOrWhiteSpace(cliPath)) {
                return CreateCapabilityDiscoveryFailure(
                    "GitHub Copilot CLI is not available from the configured Compose data root.");
            }
            var discovery = await CopilotHostCapabilityDiscovery.DiscoverAsync(
                settings.WorkspaceDirectory,
                settings.Copilot,
                resolvedCliPath: cliPath,
                refresh: true,
                cancellationToken: cancellationToken);
            if (!discovery.Succeeded) {
                string reason = discovery.DiscoveryErrors.FirstOrDefault().TrimToNull();
                return CreateCapabilityDiscoveryFailure(reason);
            }
            return ResolveExecutionCapabilities(execution, discovery);
        }

        /// <summary>
        /// Resolves selected execution capabilities against one discovery snapshot.
        /// </summary>
        private static ExecutionCapabilityResolution ResolveExecutionCapabilities(
            TransformContractExecution execution,
            CopilotHostCapabilitySnapshot discovery)
        {
            var skillResolution = ResolveCapabilitySelections(
                execution.Skills,
                discovery.Skills,
                capabilityLabel: "Skill",
                diagnosticPrefix: "execution-skill",
                settingsSuggestion: $"Check the skill name or configure skillDirectories or pluginDirectories in `{Settings.DefaultFileName}`, then retry.",
                useShortInvocationWhenUnique: true);
            var subagentResolution = ResolveCapabilitySelections(
                execution.Subagents,
                discovery.Subagents,
                capabilityLabel: "Subagent",
                diagnosticPrefix: "execution-subagent",
                settingsSuggestion: $"Check the subagent name or configure pluginDirectories in `{Settings.DefaultFileName}`, then retry.",
                useShortInvocationWhenUnique: false);
            var mcpResolution = ResolveCapabilitySelections(
                execution.McpServers,
                discovery.McpServers,
                capabilityLabel: "MCP server",
                diagnosticPrefix: "execution-mcp-server",
                settingsSuggestion: "Check the MCP server name in Copilot CLI or configure its plugin directory, then retry.",
                useShortInvocationWhenUnique: false);
            var mcpServerConfigs = new Dictionary<string, GitHub.Copilot.McpServerConfig>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var capability in mcpResolution.SelectedCapabilities) {
                if (!discovery.McpServerConfigs.TryGetValue(
                    capability.InvocationName,
                    out var configJson)) {
                    continue;
                }
                try {
                    mcpServerConfigs[capability.InvocationName] =
                        DeserializeMcpServerConfig(configJson);
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException) {
                    mcpResolution.Diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "execution-mcp-server-config-invalid",
                        Message = $"MCP server `{capability.InvocationName}` has an unsupported configuration: {ex.Message}",
                        Suggestion = "Fix the MCP server configuration, then retry."
                    });
                }
            }
            var skillDirectories = skillResolution.SelectedCapabilities
                .Select(GetSkillCatalogDirectory)
                .Where(path => path is not null)
                .Distinct(PathUtils.PathComparison)
                .ToList();
            var selectedSkillNames = skillResolution.SelectedCapabilities
                .Select(capability => capability.Name.TrimToNull())
                .Where(name => name is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (subagentResolution.SelectedCapabilities.Count > 0) {
                foreach (var duplicate in skillResolution.SelectedCapabilities
                    .Where(capability => capability.Name.TrimToNull() is not null)
                    .GroupBy(capability => capability.Name, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1)) {
                    skillResolution.Diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "execution-subagent-skill-name-ambiguous",
                        Message = $"Selected skills {string.Join(", ", duplicate.Select(capability => $"`{capability.InvocationName}`"))} share the child preload name `{duplicate.Key}`.",
                        Suggestion = "Select only one skill with this name when delegated subagents are enabled."
                    });
                }
            }
            var pluginDirectories = skillResolution.SelectedCapabilities
                .Concat(subagentResolution.SelectedCapabilities)
                .Concat(mcpResolution.SelectedCapabilities)
                .Select(capability => capability.PluginDirectory.TrimToNull())
                .Where(path => path is not null)
                .Distinct(PathUtils.PathComparison)
                .ToList();
            var customAgents = new List<GitHub.Copilot.CustomAgentConfig>();
            foreach (var capability in subagentResolution.SelectedCapabilities) {
                if (discovery.SubagentDefinitionErrors.TryGetValue(
                    capability.InvocationName,
                    out string error)) {
                    subagentResolution.Diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "execution-subagent-config-invalid",
                        Message = $"Subagent `{capability.InvocationName}` cannot be activated: {error}",
                        Suggestion = $"Fix the selected agent definition at `{capability.Path}`, then retry."
                    });
                    continue;
                }
                if (discovery.SubagentDefinitions.TryGetValue(
                    capability.InvocationName,
                    out var subagentDefinition)) {
                    customAgents.Add(subagentDefinition.CreateSessionConfig(selectedSkillNames));
                }
            }
            return new ExecutionCapabilityResolution(
                [
                    .. skillResolution.Diagnostics,
                    .. subagentResolution.Diagnostics,
                    .. mcpResolution.Diagnostics
                ],
                new CopilotSessionCapabilities {
                    AllowedSkillInvocations = skillResolution.AllowedInvocations,
                    AllowedSubagentTypes = subagentResolution.AllowedInvocations,
                    AllowedMcpServers = mcpResolution.AllowedInvocations,
                    SkillDirectories = skillDirectories,
                    PluginDirectories = pluginDirectories,
                    CustomAgents = customAgents,
                    McpServers = mcpServerConfigs
                });
        }

        /// <summary>
        /// Resolves the parent catalog directory expected by the SDK skill loader.
        /// </summary>
        internal static string GetSkillCatalogDirectory(CopilotHostCapability capability)
        {
            string path = capability?.Path.TrimToNull();
            if (path is null) {
                return null;
            }
            path = PathUtils.Normalize(path);
            string skillDirectory;
            if (File.Exists(path)
                || string.Equals(Path.GetFileName(path), "SKILL.md", StringComparison.OrdinalIgnoreCase)) {
                skillDirectory = Path.GetDirectoryName(path);
            }
            else if (Directory.Exists(path)
                && File.Exists(Path.Combine(path, "SKILL.md"))) {
                skillDirectory = path;
            }
            else {
                return path;
            }
            return Directory.GetParent(skillDirectory)?.FullName.TrimToNull();
        }

        /// <summary>
        /// Resolves short or qualified selections against discovered capability descriptors.
        /// </summary>
        private static CapabilitySelectionResolution ResolveCapabilitySelections(
            IEnumerable<string> selectedNames,
            IReadOnlyList<CopilotHostCapability> availableCapabilities,
            string capabilityLabel,
            string diagnosticPrefix,
            string settingsSuggestion,
            bool useShortInvocationWhenUnique)
        {
            var diagnostics = new List<TransformDiagnostic>();
            var allowedInvocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selectedCapabilities = new List<CopilotHostCapability>();
            foreach (string selectedName in selectedNames ?? []) {
                bool qualified = selectedName.Contains(':', StringComparison.Ordinal);
                var matches = availableCapabilities
                    .Where(capability => string.Equals(
                        qualified ? capability.InvocationName : capability.Name,
                        selectedName,
                        StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(capability => capability.InvocationName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (matches.Count == 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = $"{diagnosticPrefix}-not-discoverable",
                        Message = $"{capabilityLabel} `{selectedName}` is selected by the contract but is not discoverable by the configured Copilot host.",
                        Suggestion = settingsSuggestion
                    });
                    continue;
                }
                if (matches.Count > 1) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = $"{diagnosticPrefix}-ambiguous",
                        Message = $"{capabilityLabel} `{selectedName}` matches multiple configured plugins: {string.Join(", ", matches.Select(capability => $"`{capability.InvocationName}`"))}.",
                        Suggestion = $"Revise the contract to select one exact plugin-qualified {capabilityLabel.ToLowerInvariant()} name."
                    });
                    continue;
                }
                allowedInvocations.Add(useShortInvocationWhenUnique && !qualified
                    ? selectedName
                    : matches[0].InvocationName);
                selectedCapabilities.Add(matches[0]);
            }
            return new CapabilitySelectionResolution(
                diagnostics,
                allowedInvocations,
                selectedCapabilities);
        }

        /// <summary>
        /// Converts one discovered MCP configuration into the SDK session model.
        /// </summary>
        private static GitHub.Copilot.McpServerConfig DeserializeMcpServerConfig(
            JsonElement config)
        {
            if (config.ValueKind is not JsonValueKind.Object
                || !config.TryGetProperty("type", out var typeProperty)
                || typeProperty.ValueKind is not JsonValueKind.String) {
                throw new InvalidDataException("The configuration must specify a string `type`.");
            }
            var options = new JsonSerializerOptions {
                PropertyNameCaseInsensitive = true
            };
            string type = typeProperty.GetString();
            return type?.ToLowerInvariant() switch {
                "local" or "stdio" =>
                    (GitHub.Copilot.McpServerConfig)JsonSerializer.Deserialize<
                        GitHub.Copilot.McpStdioServerConfig>(config.GetRawText(), options),
                "http" or "sse" =>
                    JsonSerializer.Deserialize<
                        GitHub.Copilot.McpHttpServerConfig>(config.GetRawText(), options),
                _ => throw new InvalidDataException($"MCP server type `{type}` is not supported.")
            } ?? throw new InvalidDataException("The configuration could not be read.");
        }

        /// <summary>
        /// Creates the shared blocker for capability discovery infrastructure failures.
        /// </summary>
        private static ExecutionCapabilityResolution CreateCapabilityDiscoveryFailure(string reason)
        {
            reason = reason.TrimToNull();
            return new ExecutionCapabilityResolution(
                [
                    new TransformDiagnostic {
                        Severity = "error",
                        Code = "execution-capability-discovery-failed",
                        Message = reason is null
                            ? "Compose could not verify the contract's selected skills, subagents, and MCP servers against the configured Copilot host."
                            : $"Compose could not verify the contract's selected skills, subagents, and MCP servers against the configured Copilot host: {reason}",
                        Suggestion = $"Check Copilot CLI health or configure skillDirectories or pluginDirectories in `{Settings.DefaultFileName}`, then retry."
                    }
                ],
                CopilotSessionCapabilities.Empty);
        }

        /// <summary>
        /// Resolves the exact CLI used for capability discovery from the service's configured data root.
        /// </summary>
        private async Task<string> ResolveCapabilityDiscoveryCliPathAsync(
            Transform transform,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (transformTargetExecutor is not null) {
                return null;
            }
            return await CopilotResolver.TryInstallCliIfNeededAsync(
                dataRoot: stateDirectory,
                artifactDirectory: transform.StateDirectory,
                logger: logger,
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Diagnostics plus exact tool identifiers resolved for execution.
        /// </summary>
        private sealed record ExecutionCapabilityResolution(
            IReadOnlyList<TransformDiagnostic> Diagnostics,
            CopilotSessionCapabilities Capabilities)
        {
            internal static ExecutionCapabilityResolution Empty { get; } = new(
                [],
                CopilotSessionCapabilities.Empty);
        }

        /// <summary>
        /// One capability type's diagnostics and authorized invocation identifiers.
        /// </summary>
        private sealed record CapabilitySelectionResolution(
            List<TransformDiagnostic> Diagnostics,
            IReadOnlySet<string> AllowedInvocations,
            IReadOnlyList<CopilotHostCapability> SelectedCapabilities);

        /// <summary>
        /// Creates a contractless transform for a new existing-change review.
        /// </summary>
        /// <param name="name">Optional name for the new review.</param>
        internal Transform CreateExistingChangeReview(string name = null)
        {
            var normalizedName = name is null ? null : NormalizeTransformName(name);
            if (normalizedName is not null) EnsureTransformNameAvailable(normalizedName);
            var transform = Transform.Create(stateDirectory, new TargetCatalog(), workspaceMetadata);
            transform.Name = normalizedName ?? $"transform-{transform.Id[^12..]}";
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveRootMetadata();
            UpsertCatalogTransform(transform);
            return transform;
        }

        /// <summary>
        /// Analyzes existing changes for a saved transform through the normal iteration workers.
        /// </summary>
        /// <param name="idOrName">Required saved transform id or name.</param>
        /// <param name="description">Optional intent for a review without a contract.</param>
        /// <param name="fromCommit">Optional baseline commit.</param>
        /// <param name="toCommit">Optional committed endpoint; omit for working-tree changes.</param>
        /// <param name="targetSelector">Optional selector for reviewed targets.</param>
        /// <param name="targetIds">Optional exact target ids instead of a selector.</param>
        /// <param name="agentOptions">Optional model and reasoning selection for this review.</param>
        /// <param name="onIterationStarted">Observer for the allocated iteration.</param>
        /// <param name="logger">Optional execution logger.</param>
        /// <param name="cancellationToken">Cancellation for the analysis operation.</param>
        internal async Task<TransformIterationResult> AnalyzeChangesAsync(
            string idOrName,
            string description = null,
            string fromCommit = null,
            string toCommit = null,
            string targetSelector = null,
            IReadOnlyList<string> targetIds = null,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName);
            InputValidation.ValidateMultilineTextArgument(description, "Review description");
            if (fromCommit is not null) ArgumentException.ThrowIfNullOrWhiteSpace(fromCommit);
            if (toCommit is not null) ArgumentException.ThrowIfNullOrWhiteSpace(toCommit);
            if (targetIds is not null && targetSelector is not null) {
                throw new ArgumentException("Select targets by either exact ids or a selector, not both.");
            }
            var transform = GetTransform(idOrName, useCurrentContract: true);
            if (transform.HasTransformContract()) {
                if (description is not null) {
                    throw new ArgumentException(
                        "This review already has a contract. Use `compose transform revise` to change it, not `--description`.");
                }
            }
            else {
                transform.Status = TransformLifecycleStatus.Ready;
                transform.SaveRootMetadata();
                UpsertCatalogTransform(transform);
            }
            var resolvedDescription = description.TrimToNull()
                ?? TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                    .LoadExistingChangeReviewContext(transform.Id).Description;
            var result = await RunResolvedTransformIterationAsync(
                transform.Id, targetSelector, targetIds: targetIds, patternSelector: null,
                guidance: null, acceptCriteria: false, dryRun: false, compactEvents: false,
                reviewRequest: null, agentOptions: agentOptions, onIterationStarted: onIterationStarted,
                existingChanges: new TransformExistingChangesRequest(fromCommit, toCommit, resolvedDescription),
                logger: logger, cancellationToken: cancellationToken);
            return result with { Operation = "review.analyze" };
        }

        /// <summary>
        /// Runs semantic refinement without target execution or recapture.
        /// </summary>
        internal async Task<TransformIterationResult> RefineReviewAsync(
            string idOrName,
            TransformReviewRefinementRequest request,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            InputValidation.ValidateMultilineTextArgument(request.Instructions, "Review instructions");
            var transform = GetTransform(idOrName);
            var review = GetTransformReviewIndex(transform.Id);
            if (!review.DecisionsEnabled || review.Status is "pending"
                || review.SourceIterationId != request.SourceIterationId
                || review.ReviewRevision != request.ReviewRevision
                || review.RootGroupKeys.Count == 0
                    && GetTransformReviewPage(transform.Id).Findings.Validations.Count == 0) {
                throw new InvalidOperationException("The review changed or is not ready. Reopen Refine.");
            }
            var result = await RunResolvedTransformIterationAsync(
                transform.Id, targetSelector: null,
                targetIds: null,
                patternSelector: null,
                guidance: null, acceptCriteria: false, dryRun: false, compactEvents: false,
                reviewRequest: null, agentOptions: agentOptions, onIterationStarted: onIterationStarted,
                refinementRequest: request, includeReviewFeedback: false,
                logger: logger, cancellationToken: cancellationToken);
            return result with { Operation = "review.refine" };
        }

        /// <summary>
        /// Retries the latest failed or canceled operation using its immutable inputs.
        /// </summary>
        /// <param name="idOrName">Saved transform identity.</param>
        /// <param name="iterationId">Failed or canceled source identity guarded during admission.</param>
        /// <param name="agentOptions">Replacement model settings, or null to reuse the source selection.</param>
        /// <param name="onIterationStarted">Observer for the newly allocated iteration.</param>
        /// <param name="logger">Optional execution logger.</param>
        /// <param name="cancellationToken">Cancellation for startup and execution.</param>
        internal async Task<TransformIterationResult> RetryTransformIterationAsync(
            string idOrName,
            long iterationId,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterationId);
            var result = await RunResolvedTransformIterationAsync(
                idOrName, targetSelector: null, targetIds: null, patternSelector: null,
                guidance: null, acceptCriteria: true, dryRun: false, compactEvents: false,
                reviewRequest: null, agentOptions: agentOptions, onIterationStarted: onIterationStarted,
                retryIterationId: iterationId, logger: logger, cancellationToken: cancellationToken);
            return result with { Operation = "iteration.retry" };
        }

        /// <summary>
        /// Captures prior inputs and admits a new review-only iteration.
        /// </summary>
        /// <param name="transform">Current saved transform and source queue.</param>
        /// <param name="request">New refinement selection; omitted only when restoring saved context.</param>
        /// <param name="savedContext">Immutable refinement inputs for a retry, otherwise null.</param>
        /// <param name="startup">Resolved attempt metadata, or null to use current agent defaults.</param>
        internal TransformQueueResponse StartSemanticReviewRefinement(
            Transform transform,
            TransformReviewRefinementRequest request,
            TransformReviewRefinementContext savedContext = null,
            TransformIterationStartup startup = null)
        {
            if (savedContext is null) ArgumentNullException.ThrowIfNull(request);
            var previousReviewSnapshot = BuildCurrentReviewSnapshot(transform);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var context = savedContext ?? new TransformReviewRefinementContext {
                TargetIds = LoadReviewIterationTargetIds(transform),
                ReviewTargetIds = [.. database.LoadReviewTargetIds(transform)],
                AnalysisContext = transform.LoadAnalysisContext(),
                Instructions = request.Instructions.TrimToNull(),
                Grouping = request.IncludeCurrentGrouping
                    ? database.LoadSemanticClassification(transform) with { State = null }
                    : null,
                Observations = request.IncludeCurrentObservations && previousReviewSnapshot.Summary is not null
                    ? [previousReviewSnapshot.Summary.Summary, .. previousReviewSnapshot.Summary.Observations.Select(observation => observation.Text)]
                    : null
            };
            var queue = database.StartReviewRefinement(
                transform, request, context,
                startup ?? CreateIterationStartup(TransformIterationKind.Refine), previousReviewSnapshot);
            return new TransformQueueResponse {
                Operation = "review.refine",
                State = queue.State,
                StateVersion = queue.StateVersion
            };
        }

        /// <summary>
        /// Resolves operation inputs and agent defaults before atomic iteration admission.
        /// </summary>
        private TransformIterationStartup CreateIterationStartup(
            TransformIterationKind kind,
            TransformExistingChangesRequest existingChanges = null,
            TransformRunAgentOptions agentOptions = null) =>
            new() {
                Kind = kind,
                ExistingChanges = existingChanges,
                AgentOptions = new TransformRunAgentOptions(
                    agentOptions?.Model.TrimToNull() ?? settings.LanguageModel ?? ModelDescriptor.AutoModelId,
                    agentOptions is null ? settings.ReasoningEffort : agentOptions.ReasoningEffort)
            };

        /// <summary>
        /// Resolves saved iteration participants without consulting a changed target catalog.
        /// </summary>
        private static IReadOnlyList<string> LoadReviewIterationTargetIds(Transform transform)
        {
            var savedTargets = transform.QueueState.IterationId is long iterationId
                ? TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadReviewRefinementTargetIds(transform, iterationId)
                : null;
            return savedTargets ?? [.. transform.QueueState.Items.Where(item => item.ItemKind is TransformQueueItemKind.Target)
                .Select(item => item.TargetId)];
        }

        /// <summary>
        /// Resolves selected repository roots, optionally stopping once a picker cannot share one history.
        /// </summary>
        internal static async Task<IReadOnlyList<string>> GetExistingChangeRepositoriesAsync(
            IEnumerable<string> directories, bool stopAtMultipleRepositories, CancellationToken cancellationToken)
        {
            var repositories = new HashSet<string>(PathUtils.PathComparison);
            var discovery = new GitDiscoveryContext();
            foreach (var directory in directories) {
                ArgumentException.ThrowIfNullOrWhiteSpace(directory);
                var location = await GitUtils.GetRequiredRepositoryLocationAsync(
                    directory, discovery, cancellationToken);
                repositories.Add(location.GitRoot);
                // The picker only needs to distinguish one repository from multiple.
                if (stopAtMultipleRepositories && repositories.Count > 1) break;
            }
            return [.. repositories];
        }

        /// <summary>
        /// Rejects explicit comparisons spanning more than one repository.
        /// </summary>
        internal static void ValidateExistingChangeRepositories(
            IReadOnlyList<string> repositories, string fromCommit, string toCommit)
        {
            var requiresSingleRepository = toCommit is not null
                || (fromCommit is not null && !string.Equals(fromCommit.Trim(), "HEAD", StringComparison.Ordinal));
            if (requiresSingleRepository && repositories.Count > 1) {
                throw new ArgumentException(
                    "Commit, Commit Range, and custom Working Tree baselines require targets from one repository. "
                    + "Select targets from one repository, or use Working Tree from HEAD.");
            }
        }

        /// <summary>
        /// Describes the selected comparison before any target capture begins.
        /// </summary>
        private static IReadOnlyDictionary<string, object> CreateExistingChangeAnalysisAttributes(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            TransformExistingChangesRequest request)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            return database.ExecuteReadSnapshot(() => {
                string commonFrom = null;
                string commonTo = null;
                bool differentFrom = false;
                bool differentTo = false;
                bool savedOnly = true;
                foreach (var target in targets) {
                    var previous = database.LoadExistingChangeSource(transform.Id, target.Id);
                    var (fromRef, toRef) = TransformFileEvidence.SelectExistingChangeComparison(
                        previous, request.FromCommit, request.ToCommit);
                    fromRef ??= "HEAD";
                    if (commonFrom is null) {
                        commonFrom = fromRef;
                        commonTo = toRef;
                    }
                    else {
                        differentFrom |= !string.Equals(commonFrom, fromRef, StringComparison.Ordinal);
                        differentTo |= !string.Equals(commonTo, toRef, StringComparison.Ordinal);
                    }
                    savedOnly &= previous is not null;
                }
                var attributes = new Dictionary<string, object> {
                    ["selected"] = targets.Count,
                    ["from"] = differentFrom
                        ? savedOnly ? "Saved per-target baselines" : "Per-target baselines"
                        : commonFrom,
                    ["to"] = differentTo
                        ? savedOnly ? "Saved per-target endpoints" : "Per-target endpoints"
                        : commonTo ?? "Working tree"
                };
                if (request.Description is not null) attributes["goal"] = request.Description;
                return attributes;
            });
        }

        /// <summary>
        /// Rejects feedback against imported sources that no longer describe the editable checkout.
        /// </summary>
        private static async Task ValidateExistingChangeFreshnessAsync(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            CancellationToken cancellationToken)
        {
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            foreach (var target in targets) {
                var source = database.LoadExistingChangeSource(transform.Id, target.Id);
                if (source is null) {
                    continue;
                }
                var repository = await GitUtils.GetRequiredRepositoryLocationAsync(
                    target.WorkspaceDirectory, cancellationToken: cancellationToken);
                var head = await GitUtils.ResolveCommitAsync(repository.GitRoot, "HEAD", cancellationToken);
                if (!string.Equals(head, source.HeadCommit, StringComparison.Ordinal)) {
                    throw new InvalidOperationException("HEAD has changed since existing changes were captured. Refresh Review before editing.");
                }
                var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
                foreach (var file in snapshot.CurrentFileDiffs) {
                    if (TransformFileEvidence.IsSubmoduleDiff(file.RawPatch)) {
                        var patch = await GitUtils.GetDiffAgainstHeadAsync(
                            repository.GitRoot, repository.ScopePath,
                            Path.GetRelativePath(repository.GitRoot, file.FilePath),
                            oldGitPath: file.OldPath is null ? null : Path.GetRelativePath(repository.GitRoot, file.OldPath),
                            baseCommit: source.BaseCommit,
                            cancellationToken: cancellationToken);
                        if (!string.Equals(patch, file.RawPatch, StringComparison.Ordinal)) {
                            throw new InvalidOperationException($"Reviewed submodule `{file.FilePath}` has changed. Refresh Review before editing.");
                        }
                        continue;
                    }
                    if (new FileInfo(file.FilePath).LinkTarget is not null) {
                        throw new InvalidOperationException($"Reviewed symbolic link `{file.FilePath}` cannot be edited through review feedback.");
                    }
                    var matches = file.ChangeType is FileChangeKind.Deleted
                        ? !File.Exists(file.FilePath) && !Directory.Exists(file.FilePath)
                        : File.Exists(file.FilePath) && string.Equals(
                            HashUtils.GetFileSha256DigestOrNull(file.FilePath), file.FileSha256, StringComparison.Ordinal);
                    if (!matches) {
                        throw new InvalidOperationException(
                            $"Reviewed source `{file.FilePath}` differs from the working tree. Refresh Review against the intended source before editing.");
                    }
                }
            }
        }

        /// <summary>
        /// Publishes intake evidence and mechanical groups under the existing target claim.
        /// </summary>
        private static async Task<TransformTargetExecutionResult> CaptureExistingTargetAsync(
            TransformTarget target,
            TransformTargetExecutionResult initialResult,
            TransformExistingChangesRequest request,
            TransformQueueClaim claim,
            ICopilotSessionHost client,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var startedAt = DateTimeOffset.UtcNow;
            try {
                var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
                var summary = await database.MaterializeExistingChangesAsync(
                    target.Root, target,
                    analyzeFile => TransformFileEvidence.CaptureExistingChangesAsync(
                        target, request.FromCommit, request.ToCommit, analyzeFile, cancellationToken),
                    claim, cancellationToken);
                EmitMechanicalClassificationCompleted(eventSink, target, summary, "completed", claim.ItemId, claim.Attempt, pass: null);
                if (target.Root.LoadTransformPatterns().Count > 0) {
                    var assessment = TransformEvidenceAssessmentEngine.RunDecisionEvidenceAssessment(target);
                    if (client is not null) {
                        await RunPatternReviewEvidenceAsync(
                            target, client, assessment, new TransformReviewBatchBudgetState(80, 20, 200, 20),
                            model, reasoningEffort, onActivityChanged: null, onPolicyEvent: null,
                            claim.ItemId, claim.Attempt, decisionPass: 0, eventSink, new TransformReviewPassMetrics(),
                            logger, cancellationToken);
                    }
                }
                if (client is not null && target.Root.LoadTransformContract()?.Scope.HasIssueAuthority == true) {
                    await RunIssueReviewEvidenceAsync(
                        target, client, model, reasoningEffort, onActivityChanged: null, onPolicyEvent: null,
                        claim.ItemId, claim.Attempt, decisionPass: 0, eventSink, metrics: null, logger, cancellationToken);
                }
                database.MarkCurrentFileDiffOverlaysReady(target.Root, target, claim);
                database.UpdateEventInsights(target.Root, target.Root.QueueState.IterationId.Value,
                    new TransformEventInsightInterval(
                        TransformEventInsightInterval.ClassificationPhase, startedAt, DateTimeOffset.UtcNow));
                return initialResult with {
                    Started = true,
                    Completed = true,
                    FinalStatus = BackgroundTaskStatus.Completed,
                    Reason = $"Captured {summary.FileCount} existing changed file(s) for review. No edits or validations were run."
                };
            }
            catch (CancellationFailedException ex) when (cancellationToken.IsCancellationRequested) {
                return RecordTargetFailure(target, initialResult, claim, eventSink, ex);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (Exception ex) {
                return RecordTargetFailure(target, initialResult, claim, eventSink, ex);
            }
        }

        /// <summary>
        /// Runs the selected transform targets from their current durable state.
        /// </summary>
        internal Task<TransformIterationResult> RunTransformAsync(
            string idOrName,
            string targetSelector,
            string patternSelector = null,
            string guidance = null,
            bool acceptCriteria = false,
            bool dryRun = false,
            bool compactEvents = false,
            TransformReviewIterationRequest reviewRequest = null,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default) =>
            RunResolvedTransformIterationAsync(
                idOrName,
                targetSelector,
                null,
                patternSelector,
                guidance,
                acceptCriteria,
                dryRun,
                compactEvents,
                reviewRequest,
                agentOptions,
                onIterationStarted,
                logger: logger,
                cancellationToken: cancellationToken);

        /// <summary>
        /// Runs exact selected transform targets from their current durable state.
        /// </summary>
        internal Task<TransformIterationResult> RunTransformTargetsAsync(
            string idOrName,
            IReadOnlyList<string> targetIds,
            string patternSelector = null,
            string guidance = null,
            bool acceptCriteria = false,
            bool dryRun = false,
            bool compactEvents = false,
            TransformReviewIterationRequest reviewRequest = null,
            TransformRunAgentOptions agentOptions = null,
            Action<long> onIterationStarted = null,
            bool includeReviewFeedback = true,
            IReadOnlyList<string> initialContextKinds = null,
            string expectedContractDigest = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default) =>
            RunResolvedTransformIterationAsync(
                idOrName,
                null,
                targetIds,
                patternSelector,
                guidance,
                acceptCriteria,
                dryRun,
                compactEvents,
                reviewRequest,
                agentOptions,
                onIterationStarted,
                includeReviewFeedback: includeReviewFeedback,
                initialContextKinds: initialContextKinds,
                expectedContractDigest: expectedContractDigest,
                logger: logger,
                cancellationToken: cancellationToken);

        /// <summary>
        /// Loads the current iteration's cancellable targets.
        /// </summary>
        internal TransformCancellationContext GetCancellationContext(string idOrName)
        {
            var transform = GetTransform(idOrName);
            var queue = transform.QueueState;
            var targets = new List<string>();
            foreach (var item in queue.Items) {
                if (item.ItemKind is not TransformQueueItemKind.Target
                    || item.Status is not (TransformQueueItemStatus.Pending or TransformQueueItemStatus.Claimed)) continue;
                targets.Add(item.TargetId);
            }
            return new TransformCancellationContext {
                IterationId = queue.IterationId,
                TargetIds = targets,
                Running = TransformQueueStateSemantics.IsRunning(queue)
            };
        }

        /// <summary>
        /// Requests cancellation without claiming work or affecting unrelated processes.
        /// </summary>
        internal TransformCancellationContext RequestCancellation(
            string idOrName,
            TransformCancellationRequest request,
            TransformEventSink eventSink = null)
        {
            var transform = GetTransform(idOrName);
            if (TransformDatabase.Open(transform.DatabaseFilePath).RequestCancellation(transform, request, out var canceledItems)) {
                var sink = eventSink ?? CreateEventSink(transform);
                // Records accepted intent separately from confirmed cancellation.
                void EmitRequest(string targetId)
                {
                    sink.Emit(
                        targetId is null
                            ? TransformEventKinds.Iteration.CancelRequested
                            : TransformEventKinds.Target.CancelRequested,
                        new TransformEventEmitOptions {
                            IterationId = request.IterationId,
                            TargetId = targetId,
                            Severity = "debug",
                            Status = "canceling",
                            Summary = request.SkipReview ? "Cancellation requested; selected work will skip Review."
                                : "Cancellation requested; captured changes will remain available for Review.",
                            Attributes = new { skipReview = request.SkipReview }
                        });
                }
                if (request.TargetIds is null) {
                    EmitRequest(targetId: null);
                }
                else {
                    var targetIds = new HashSet<string>(request.TargetIds, StringComparer.OrdinalIgnoreCase);
                    foreach (var targetId in targetIds) EmitRequest(transform.GetTarget(targetId).Id);
                }
                foreach (var item in canceledItems) {
                    EmitCanceledQueueItem(sink, transform, item);
                    if (item.ItemKind is not TransformQueueItemKind.Target) continue;
                    sink.Emit(
                        TransformEventKinds.Target.Canceled,
                        new TransformEventEmitOptions {
                            IterationId = item.IterationId,
                            TargetId = item.TargetId,
                            QueueItemId = item.ItemId,
                            QueueAttempt = item.Attempt,
                            Severity = "warning",
                            Status = TransformQueueItemStatus.Canceled,
                            Summary = $"Target `{item.TargetId}` execution canceled",
                            Content = item.Summary
                        });
                }
            }
            return GetCancellationContext(idOrName);
        }

        /// <summary>
        /// Requires editing authorization and collects criteria diagnostics before resolving targets.
        /// </summary>
        private List<TransformDiagnostic> GetEditingIterationDiagnostics(
            Transform transform,
            bool acceptCriteria,
            bool dryRun)
        {
            if (!acceptCriteria && !dryRun) {
                throw new InvalidOperationException(
                    "Criteria must be acknowledged before running. Inspect readiness with `compose transform inspect <id> --json`, preview with `compose transform run <id> [--targets <selector>] --dry-run --json`, then rerun with `--accept-criteria`.");
            }
            return [.. GetCriteria(transform).Diagnostics ?? []];
        }

        /// <summary>
        /// Resolves editing capabilities without making existing-change analysis discover or authorize them.
        /// </summary>
        private async Task<(string CliPath, CopilotSessionCapabilities Capabilities)> PrepareEditingCapabilitiesAsync(
            Transform transform,
            List<TransformDiagnostic> diagnostics,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var contract = transform.LoadTransformContract();
            string cliPath = null;
            if (contract?.Execution is not null && transformTargetExecutor is null) {
                cliPath = await ResolveCapabilityDiscoveryCliPathAsync(transform, logger, cancellationToken);
                if (string.IsNullOrWhiteSpace(cliPath)) {
                    throw new InvalidOperationException("GitHub Copilot CLI is not available.");
                }
            }
            var resolution = await ResolveExecutionCapabilitiesAsync(contract, cliPath, cancellationToken);
            diagnostics.AddRange(resolution.Diagnostics);
            return (cliPath, resolution.Capabilities);
        }

        /// <summary>
        /// Checks imported-source freshness before allowing an editing iteration to use resolved guidance.
        /// </summary>
        private static async Task<bool> IsEditingIterationReadyAsync(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            IReadOnlyList<TransformDiagnostic> diagnostics,
            CancellationToken cancellationToken)
        {
            await ValidateExistingChangeFreshnessAsync(transform, targets, cancellationToken);
            return IsTransformExecutable(transform, diagnostics);
        }

        /// <summary>
        /// Runs one transform iteration from a validated selector or exact target ids.
        /// </summary>
        private async Task<TransformIterationResult> RunResolvedTransformIterationAsync(
            string idOrName,
            string targetSelector,
            IReadOnlyList<string> targetIds,
            string patternSelector,
            string guidance,
            bool acceptCriteria,
            bool dryRun,
            bool compactEvents,
            TransformReviewIterationRequest reviewRequest,
            TransformRunAgentOptions agentOptions,
            Action<long> onIterationStarted,
            TransformExistingChangesRequest existingChanges = null,
            TransformReviewRefinementRequest refinementRequest = null,
            long? retryIterationId = null,
            bool includeReviewFeedback = true,
            IReadOnlyList<string> initialContextKinds = null,
            string expectedContractDigest = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            InputValidation.ValidateMultilineTextArgument(guidance, "Guidance");
            var retrying = retryIterationId is not null;
            var transform = GetTransform(idOrName, useCurrentContract: !retrying && refinementRequest is null);
            var parallelDegree = retrying ? transform.QueueState.ConfiguredParallelism : settings.ParallelDegree;
            TransformReviewRefinementContext savedRefinement = null;
            TransformIterationGuidanceResolution retryGuidance = null;
            if (retryIterationId is long sourceIterationId) {
                TransformQueueStateSemantics.ValidateRetry(transform.QueueState, sourceIterationId);
                var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
                existingChanges = transform.QueueState.Startup.ExistingChanges;
                patternSelector = transform.QueueState.PatternSelector;
                retryGuidance = database.LoadRetryGuidance(transform);
                if (transform.QueueState.Startup.Kind is TransformIterationKind.Refine) {
                    savedRefinement = database.LoadReviewRefinementInputs(transform, sourceIterationId)
                        ?? throw new InvalidDataException("The iteration has no saved refinement inputs.");
                }
            }
            var refining = refinementRequest is not null || savedRefinement is not null;
            var startup = CreateIterationStartup(
                retrying ? transform.QueueState.Startup.Kind
                    : refining ? TransformIterationKind.Refine
                    : existingChanges is not null ? TransformIterationKind.Review
                    : reviewRequest is not null ? TransformIterationKind.Feedback : TransformIterationKind.Run,
                existingChanges: existingChanges,
                agentOptions: agentOptions ?? (retrying ? transform.QueueState.Startup.AgentOptions : null))
                with { RetryOfIterationId = retryIterationId };
            var model = startup.AgentOptions.Model;
            var reasoningEffort = startup.AgentOptions.ReasoningEffort;
            var preparedContractDigest = transform.ContractMetadata?.Digest;
            if (expectedContractDigest is not null
                && !string.Equals(expectedContractDigest, preparedContractDigest, StringComparison.Ordinal)) {
                throw new InvalidOperationException("The saved contract changed. Reopen Run and review it before starting.");
            }
            if (!includeReviewFeedback && reviewRequest is not null) {
                throw new ArgumentException("A review request cannot exclude review feedback.", nameof(reviewRequest));
            }
            var diagnostics = existingChanges is null && !refining
                ? GetEditingIterationDiagnostics(transform, acceptCriteria, dryRun)
                : [];
            var useReviewFeedback = !retrying && existingChanges is null && !refining && includeReviewFeedback;
            var patterns = new List<ChangePattern>();
            var decisionOptions = TransformDecisionAgent.ExecutionDecisionOptions.Resolve(
                settings.TransformNoProgressLimit,
                settings.TransformPassLimit);
            var targetResolution = refining || retrying
                ? TargetResolutionSuccess(
                    transform.QueueState.TargetSelector, transform.QueueState.TargetSelectionMode,
                    [.. LoadReviewIterationTargetIds(transform)
                        .Select(targetId => transform.GetTarget(targetId)
                            ?? throw new InvalidDataException($"Captured target `{targetId}` is missing."))],
                    catalogTargetCount: transform.QueueState.CatalogTargetCount)
                : targetIds is null
                    ? ResolveIterationTargetsWithDiagnostics(transform, targetSelector)
                    : ResolveIterationTargetsWithDiagnostics(transform, targetIds);
            var targets = targetResolution.Targets;
            targetSelector = targetResolution.TargetSelector;
            diagnostics.AddRange(targetResolution.Diagnostics);
            if (!targetResolution.Ok) {
                return new TransformIterationResult {
                    Ok = false,
                    DryRun = dryRun,
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    TargetSelector = targetResolution.TargetSelector,
                    TargetSelectionMode = targetResolution.TargetSelectionMode,
                    PatternSelector = string.IsNullOrWhiteSpace(patternSelector)
                        ? "all"
                        : StringUtils.ToKebabCase(patternSelector),
                    CriteriaAccepted = acceptCriteria,
                    Diagnostics = diagnostics,
                    MaxParallelism = 0,
                    GuidanceApplied = !string.IsNullOrWhiteSpace(guidance),
                    Targets = [],
                    NextActions = BuildIterationNextActions(transform.Name, dryRun: true, diagnostics, targetResolution.TargetSelector)
                };
            }
            if (existingChanges is not null) {
                var repositories = await GetExistingChangeRepositoriesAsync(
                    targets.Select(target => target.WorkspaceDirectory), stopAtMultipleRepositories: false, cancellationToken);
                ValidateExistingChangeRepositories(
                    repositories, existingChanges.FromCommit, existingChanges.ToCommit);
            }
            if (!refining) diagnostics.AddRange(GetIterationPreflightDiagnostics(transform, targets, out patterns));
            var (copilotCliPath, executionCapabilities) = existingChanges is null && !refining
                ? await PrepareEditingCapabilitiesAsync(transform, diagnostics, logger, cancellationToken)
                : (null, CopilotSessionCapabilities.Empty);
            string patternScope = ResolveIterationPatternSelector(patterns, patternSelector, transform.Name, diagnostics);
            var guidanceResolution = retryGuidance ?? ResolveIterationGuidance(
                transform,
                targets,
                guidance,
                reviewRequest,
                includeReviewFeedback: useReviewFeedback,
                initialContextKinds: initialContextKinds,
                diagnostics: diagnostics);
            if (dryRun) AddDryRunIssueDiagnostics(transform, targets, diagnostics);
            var allowsExecution = existingChanges is null && !refining
                ? await IsEditingIterationReadyAsync(transform, targets, diagnostics, cancellationToken)
                : !diagnostics.Any(diagnostic => diagnostic.Severity == "error");
            if (!dryRun && !allowsExecution) {
                var blocking = diagnostics.FirstOrDefault(diagnostic =>
                    string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
                if (blocking?.Code is "iteration-review-selection-stale"
                    or "iteration-review-stale"
                    or "iteration-review-target-selection-stale") {
                    throw new InvalidOperationException(blocking.Message);
                }
                throw new InvalidOperationException(
                    $"Transform iteration readiness check failed: {blocking?.Message ?? "diagnostics contain errors"}");
            }
            var results = new List<TransformTargetExecutionResult>();
            var targetsToExecute = new List<(TransformTarget Target, TransformTargetExecutionResult InitialResult)>();
            var snapshots = LoadTargetExecutionSnapshots(transform, targets);
            foreach (var target in !refining ? targets : []) {
                var snapshot = snapshots[target.Id];
                var previousStatus = snapshot.TargetStatus.ToBackgroundTaskStatus();
                var previousDecision = snapshot.State.DecisionKind;
                var accepted = new TransformTargetExecutionResult {
                    TargetId = target.Id,
                    WouldRun = true,
                    Accepted = true,
                    PatternSelector = patternScope ?? "all",
                    PreviousStatus = previousStatus,
                    PreviousDecision = previousDecision,
                    GuidanceApplied = guidanceResolution.Entries.Any(entry =>
                        entry.TargetId is null
                        || string.Equals(entry.TargetId, target.Id, StringComparison.OrdinalIgnoreCase)),
                    ReviewFeedbackCount = guidanceResolution.Entries.Count(entry =>
                        entry.Source is TransformIterationGuidanceSources.Review
                        && string.Equals(entry.TargetId, target.Id, StringComparison.OrdinalIgnoreCase))
                };
                results.Add(accepted);
                if (!dryRun) {
                    targetsToExecute.Add((target, accepted));
                }
            }
            int maxParallelism = ResolveTransformParallelDegree(targetsToExecute.Count);
            if (retrying && targetsToExecute.Count > 0) {
                maxParallelism = ResolveQueueParallelism(targetsToExecute.Count, parallelDegree);
            }
            if (dryRun) {
                return new TransformIterationResult {
                    ContractDigest = preparedContractDigest,
                    DryRun = true,
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    TargetSelector = targetSelector,
                    TargetSelectionMode = targetResolution.TargetSelectionMode,
                    PatternSelector = patternScope ?? "all",
                    CriteriaAccepted = acceptCriteria,
                    Diagnostics = diagnostics,
                    MaxParallelism = ResolveTransformParallelDegree(results.Count(result => result.WouldRun)),
                    GuidanceApplied = guidanceResolution.Entries.Count > 0,
                    ReviewFeedbackCount = guidanceResolution.ReviewFeedbackCount,
                    Targets = [.. results.Select(result => result.WouldRun
                        ? result with {
                            Accepted = allowsExecution,
                            Reason = allowsExecution
                                ? "Dry run: target would run."
                                : "Dry run: preflight diagnostics block execution."
                        }
                        : result)],
                    NextActions = BuildIterationNextActions(transform.Name, dryRun: true, diagnostics, targetSelector)
                };
            }
            IssueWorksetMaterializationResult issueWorksetMaterialization = null;
            TransformEventSink eventSink = null;
            bool iterationStarted = false;
            bool durableIterationChanged = false;
            long? startedIterationId = null;
            TransformContractMetadata usedContract = null;
            try {
                if (targetsToExecute.Count > 0 || refining) {
                    eventSink = CreateEventSink(
                        transform,
                        new TransformEventSinkOptions {
                            CompactEvents = compactEvents
                        });
                    ReconcileAbandonedIteration(transform.Id, eventSink: eventSink);
                    transform = GetTransform(transform.Id, useCurrentContract: !retrying && !refining);
                    if (retryIterationId is long retrySource) {
                        TransformQueueStateSemantics.ValidateRetry(transform.QueueState, retrySource);
                    }
                    if (!string.Equals(preparedContractDigest, transform.ContractMetadata?.Digest, StringComparison.Ordinal)) {
                        throw new InvalidOperationException("Contract changed while preparing the operation. Preview it again before starting.");
                    }
                    guidanceResolution = retryGuidance ?? ResolveIterationGuidance(
                        transform,
                        targets,
                        guidance,
                        reviewRequest,
                        includeReviewFeedback: useReviewFeedback,
                        initialContextKinds: initialContextKinds,
                        diagnostics: diagnostics);
                    var queueDiagnostics = new List<TransformDiagnostic>();
                    var queueInit = !refining
                        ? StartTransformQueueIteration(
                            transform, targetResolution, patternScope ?? "all", guidanceResolution,
                            startup,
                            parallelDegree, eventSink, emitInitializedEvent: false,
                            diagnostics: queueDiagnostics)
                        : StartSemanticReviewRefinement(transform, refinementRequest, savedRefinement, startup);
                    if (!queueInit.Ok) {
                        diagnostics.AddRange(queueInit.Diagnostics ?? []);
                        return new TransformIterationResult {
                            Ok = false,
                            TransformId = transform.Id,
                            TransformName = transform.Name,
                            TargetSelector = targetSelector,
                            TargetSelectionMode = targetResolution.TargetSelectionMode,
                            PatternSelector = patternScope ?? "all",
                            CriteriaAccepted = acceptCriteria,
                            Diagnostics = diagnostics,
                            MaxParallelism = 0,
                            GuidanceApplied = guidanceResolution.Entries.Count > 0,
                            ReviewFeedbackCount = guidanceResolution.ReviewFeedbackCount,
                            Targets = [.. results.Select(result => result with {
                                Accepted = false,
                                Reason = queueInit.Reason ?? "A transform iteration is already active."
                            })],
                            NextActions = BuildIterationNextActions(transform.Name, dryRun: false, diagnostics, targetSelector)
                        };
                    }
                    durableIterationChanged = true;
                    transform = GetTransform(transform.Id);
                    startedIterationId = transform.QueueState.IterationId
                        ?? throw new InvalidOperationException(
                            "The transform queue did not expose its durable iteration id after startup.");
                    usedContract = transform.ContractMetadata;
                    targets = [.. targetResolution.Targets.Select(target =>
                        transform.GetTarget(target.Id)
                        ?? throw new InvalidOperationException(
                            $"Target `{target.Id}` was not enrolled for transform iteration `{transform.QueueState.IterationId}`."))];
                    targetResolution = targetResolution with { Targets = targets };
                    if (workspaceMetadata is not null && !refining) {
                        transform.UpdateWorkspaceMetadata(workspaceMetadata);
                        TransformDatabase.Open(transform.DatabaseFilePath)
                            .SaveWorkspaceMetadata(transform, appendObservation: true);
                    }
                    UpsertCatalogTransform(transform);
                    var iterationAttributes = new Dictionary<string, object> {
                        ["selected"] = !refining ? results.Count : targets.Count,
                        ["accepted"] = targetsToExecute.Count,
                        ["skipped"] = results.Count - targetsToExecute.Count,
                        ["model"] = model
                    };
                    if (refining || existingChanges is not null) {
                        iterationAttributes["workload"] = "review-only";
                    }
                    if (refining) {
                        iterationAttributes["sourceReviewIterationId"] =
                            retryIterationId ?? refinementRequest.SourceIterationId;
                    }
                    if (reasoningEffort is not null) {
                        iterationAttributes["reasoningEffort"] =
                            reasoningEffort.Value.ToString().ToLowerInvariant();
                    }
                    eventSink.Emit(
                        TransformEventKinds.Iteration.Started,
                        new TransformEventEmitOptions {
                            IterationId = transform.QueueState.IterationId,
                            Summary = $"Iteration {transform.QueueState.IterationId} started",
                            Attributes = iterationAttributes
                        });
                    iterationStarted = true;
                    TransformDatabase.Open(transform.DatabaseFilePath).UpdateEventInsights(
                        transform,
                        transform.QueueState.IterationId.Value);
                    if (targetsToExecute.Count > 0) {
                        var reviewGuidedTargetIds = guidanceResolution.Entries
                            .Where(entry => entry.Source is TransformIterationGuidanceSources.Review
                                && !string.IsNullOrWhiteSpace(entry.TargetId))
                            .Select(entry => entry.TargetId)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        issueWorksetMaterialization = EnsureIssueWorksetForIteration(
                            transform,
                            [.. transform.Targets],
                            targets,
                            reviewGuidedTargetIds,
                            eventSink,
                            diagnostics);
                        EmitIterationIssueWorksetResult(transform, issueWorksetMaterialization, eventSink);
                        TransformCodeShapeStore.RecordIssueShapes(
                            TransformDatabase.Open(transform.DatabaseFilePath),
                            transform,
                            issueWorksetMaterialization?.Captures);
                    }
                    eventSink.Emit(
                        TransformEventKinds.Queue.Initialized,
                        new TransformEventEmitOptions {
                            IterationId = transform.QueueState.IterationId,
                            Status = transform.QueueState.State,
                            Summary = "Queue initialized.",
                            Attributes = CreateQueueEventCounts(transform)
                        });
                    if (targetsToExecute.Count > 0) {
                        EmitTargetIssueWorksetEvents(transform, targets, issueWorksetMaterialization?.Captures);
                    }
                    onIterationStarted?.Invoke(startedIterationId.Value);
                    if (transformTargetExecutor is null && string.IsNullOrWhiteSpace(copilotCliPath)) {
                        copilotCliPath = await CopilotResolver.TryInstallCliIfNeededAsync(
                            dataRoot: stateDirectory,
                            artifactDirectory: transform.StateDirectory,
                            logger: logger,
                            cancellationToken: cancellationToken);
                        if (string.IsNullOrWhiteSpace(copilotCliPath)) {
                            throw new InvalidOperationException("GitHub Copilot CLI is not available.");
                        }
                    }
                    await using var reviewClient = transformTargetExecutor is null
                        ? new Copilot(
                            cliPath: copilotCliPath,
                            workspaceDir: settings.WorkspaceDirectory,
                            hostSettings: settings.Copilot,
                            onSessionCreated: CreateSessionRegistration(transform),
                            onSessionEvent: evt => TransformPromptSupport.EmitSessionEvent(eventSink, transform, evt),
                            logDir: transform.LogsDirectory,
                            logger: logger)
                        : null;
                    var initialResults = targetsToExecute.ToDictionary(
                        entry => entry.Target.Id,
                        entry => entry.InitialResult,
                        StringComparer.OrdinalIgnoreCase);
                    var queueLock = new Lock();
                    var activeClaims = new Dictionary<string, (CancellationTokenSource Source, Task Cancellation)>(StringComparer.OrdinalIgnoreCase);
                    using var workersCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    using var notificationCts = CancellationTokenSource.CreateLinkedTokenSource(workersCts.Token);
                    var cancellationWakeups = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
                        SingleReader = true,
                        SingleWriter = false,
                        FullMode = BoundedChannelFullMode.DropWrite
                    });
                    var activeIterationId = transform.QueueState.IterationId
                        ?? throw new InvalidOperationException("Cancellation observation requires an active iteration.");
                    TransformDatabaseActivityWatcher cancellationWatcher = null;
                    Exception watcherError = null;
                    bool reviewAnalysisStarted = false;
                    var resultsLock = new Lock();
                    var reviewWakeups = Channel.CreateBounded<bool>(
                        new BoundedChannelOptions(1) {
                            SingleReader = true,
                            SingleWriter = false,
                            FullMode = BoundedChannelFullMode.DropWrite
                        });
                    // Wakes the existing analysis worker after target publication.
                    void SignalReviewWork() => reviewWakeups.Writer.TryWrite(true);
                    SignalReviewWork();
                    // Notifications are hints; durable cancellation remains authoritative.
                    // Coalesces notification activity without scheduling periodic reads.
                    void SignalCancellationWork() => cancellationWakeups.Writer.TryWrite(true);
                    // Keeps degraded notification delivery visible while lease renewal remains available.
                    void ReportCancellationWarning(string reason, string summary, Exception error = null)
                    {
                        eventSink.Emit(TransformEventKinds.Runtime.Warning, new TransformEventEmitOptions {
                            IterationId = activeIterationId,
                            Severity = "warning",
                            Status = "unavailable",
                            Summary = summary,
                            Reason = reason,
                            Attributes = new { errorType = error?.GetType().Name }
                        });
                    }
                    // Shares the database/WAL watcher used by dashboard invalidations.
                    void CreateCancellationWatcher()
                    {
                        cancellationWatcher?.Dispose();
                        cancellationWatcher = null;
                        try {
                            cancellationWatcher = new TransformDatabaseActivityWatcher(
                                transform.DatabaseFilePath,
                                SignalCancellationWork,
                                error => {
                                    Interlocked.Exchange(ref watcherError, error);
                                    SignalCancellationWork();
                                });
                        }
                        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) {
                            ReportCancellationWarning(
                                "cancellation-watcher-unavailable",
                                "Cancellation file notifications are unavailable; requests will still be checked during lease renewal.",
                                ex);
                        }
                    }
                    // Registration precedes the worker's initial durable cancellation read.
                    void RegisterClaim(TransformQueueClaim claim, CancellationTokenSource source)
                    {
                        lock (queueLock) {
                            activeClaims.Add(claim.ItemId, (source, Task.CompletedTask));
                        }
                    }
                    // Async callbacks cannot block the registry lock or race source disposal.
                    Task RequestClaimCancellation(string itemId)
                    {
                        lock (queueLock) {
                            if (!activeClaims.TryGetValue(itemId, out var active)) return Task.CompletedTask;
                            if (!active.Source.IsCancellationRequested) {
                                active = (active.Source, active.Source.CancelAsync());
                                activeClaims[itemId] = active;
                            }
                            return active.Cancellation;
                        }
                    }
                    // Remove ownership before draining callbacks and disposing the source.
                    async Task UnregisterClaimAsync(TransformQueueClaim claim)
                    {
                        Task pendingCancellation;
                        lock (queueLock) {
                            if (!activeClaims.Remove(claim.ItemId, out var active)) return;
                            pendingCancellation = active.Cancellation;
                        }
                        await pendingCancellation;
                    }
                    using var cancellationEvents = TransformEventNotifications.Subscribe(transform.Id);
                    CreateCancellationWatcher();
                    SignalCancellationWork();
                    // Request events accelerate delivery; the database watcher closes the commit/event gap.
                    async Task ObserveCancellationEventsAsync(CancellationToken token)
                    {
                        try {
                            await foreach (var notice in cancellationEvents.Reader.ReadAllAsync(token)) {
                                if (notice.Event?.Kind is TransformEventKinds.Iteration.CancelRequested
                                    or TransformEventKinds.Target.CancelRequested) SignalCancellationWork();
                            }
                            if (!token.IsCancellationRequested) {
                                ReportCancellationWarning(
                                    "cancellation-events-unavailable",
                                    "Cancellation event notifications ended; filesystem notifications and lease renewal remain active.");
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) {
                        }
                    }
                    // One read per coalesced notification resolves all local active claims.
                    async Task ObserveCancellationAsync(CancellationToken token)
                    {
                        var readWarningEmitted = false;
                        try {
                            await foreach (var wakeup in cancellationWakeups.Reader.ReadAllAsync(token)) {
                                await Task.Delay(TransformDatabaseActivityWatcher.DefaultDebounce, token);
                                while (cancellationWakeups.Reader.TryRead(out _)) {
                                }
                                if (Interlocked.Exchange(ref watcherError, null) is not null) {
                                    CreateCancellationWatcher();
                                }
                                bool hasClaims;
                                lock (queueLock) {
                                    hasClaims = activeClaims.Count > 0;
                                }
                                if (!hasClaims) continue;
                                IReadOnlyDictionary<string, TransformCancellation> requests;
                                try {
                                    requests = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                        .LoadRequestedCancellations(transform, activeIterationId);
                                    readWarningEmitted = false;
                                }
                                catch (Exception ex) when (ex is IOException or InvalidOperationException
                                    or Microsoft.Data.Sqlite.SqliteException) {
                                    if (!readWarningEmitted) {
                                        readWarningEmitted = true;
                                        ReportCancellationWarning(
                                            "cancellation-state-unavailable",
                                            "Cancellation notifications could not be reconciled; lease renewal will still check requests.",
                                            ex);
                                    }
                                    continue;
                                }
                                foreach (var request in requests) {
                                    await RequestClaimCancellation(request.Key);
                                }
                                if (requests.Count > 0) SignalReviewWork();
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) {
                        }
                    }
                    // Renewal already reads cancellation; it is also the missed-notification backstop.
                    async Task HeartbeatIterationClaimAsync(
                        TransformQueueClaim claim,
                        CancellationToken token)
                    {
                        while (!token.IsCancellationRequested) {
                            await Task.Delay(TimeSpan.FromSeconds(30), token);
                            TransformCancellation? cancellation;
                            lock (queueLock) {
                                token.ThrowIfCancellationRequested();
                                cancellation = HeartbeatTransformQueueItem(
                                    transform.Id,
                                    claim.ItemId,
                                    claim.ClaimToken);
                            }
                            if (cancellation is not null) await RequestClaimCancellation(claim.ItemId);
                        }
                    }
                    // Runs and terminalizes the targets claimed by one worker.
                    async Task RunQueueWorkerAsync(CancellationToken token)
                    {
                        while (true) {
                            token.ThrowIfCancellationRequested();
                            TransformQueueResponse claimResponse = null;
                            TransformTarget target = null;
                            TransformTargetExecutionResult initialResult = null;
                            lock (queueLock) {
                                while (true) {
                                    claimResponse = ClaimTransformQueue(
                                        transform.Id,
                                        TransformQueueItemKind.Target,
                                        "run",
                                        eventSink);
                                    if (claimResponse.Claim is null) {
                                        return;
                                    }
                                    target = transform.GetTarget(claimResponse.Claim.TargetId);
                                    if (target is not null && initialResults.TryGetValue(target.Id, out initialResult)) {
                                        if (existingChanges is not null && !reviewAnalysisStarted) {
                                            eventSink.Emit(
                                                TransformEventKinds.Review.AnalysisStarted,
                                                new TransformEventEmitOptions {
                                                    IterationId = transform.QueueState.IterationId,
                                                    Summary = "Started reviewing existing changes",
                                                    Attributes = CreateExistingChangeAnalysisAttributes(
                                                        transform, targets, existingChanges)
                                                });
                                            reviewAnalysisStarted = true;
                                        }
                                        break;
                                    }
                                    FailTransformQueueItem(
                                        transform.Id,
                                        claimResponse.Claim.ItemId,
                                        claimResponse.Claim.ClaimToken,
                                        $"Claimed queue item target `{claimResponse.Claim.TargetId}` is not part of this iteration.",
                                        eventSink: eventSink);
                                }
                            }
                            TransformTargetExecutionResult targetResult;
                            using (var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                            using (var targetCts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                                RegisterClaim(claimResponse.Claim, targetCts);
                                var heartbeatTask = HeartbeatIterationClaimAsync(
                                    claimResponse.Claim, heartbeatCts.Token);
                                Task<TransformTargetExecutionResult> targetTask = null;
                                try {
                                    var cancellation = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                        .LoadCancellation(transform, claimResponse.Claim);
                                    targetTask = cancellation is not null
                                        ? CancelTargetExecutionAsync(
                                            target, initialResult, claimResponse.Claim, cancellation,
                                            captureChanges: false, eventSink, token)
                                        : existingChanges is not null
                                        ? CaptureExistingTargetAsync(
                                            target, initialResult, existingChanges, claimResponse.Claim,
                                            reviewClient, model, reasoningEffort, eventSink, logger, targetCts.Token)
                                        : RunTargetAsync(
                                        target,
                                        copilotCliPath,
                                        patternScope,
                                        initialResult,
                                        model,
                                        reasoningEffort,
                                        decisionOptions,
                                        executionCapabilities,
                                        eventSink,
                                        claimResponse.Claim,
                                        SignalReviewWork,
                                        logger,
                                        targetCts.Token);
                                    var completedTask = await Task.WhenAny(targetTask, heartbeatTask);
                                    if (completedTask == heartbeatTask) {
                                        targetCts.Cancel();
                                        try {
                                            await targetTask;
                                        }
                                        catch (OperationCanceledException) when (targetCts.IsCancellationRequested) {
                                        }
                                        catch (Exception ex) {
                                            logger.LogDebug(ex, "Target execution ended while iteration queue heartbeat failed.");
                                        }
                                        await heartbeatTask;
                                        throw new InvalidOperationException("Queue heartbeat ended unexpectedly.");
                                    }
                                    targetResult = await targetTask;
                                    if (targetResult.FinalStatus is not (BackgroundTaskStatus.Failed or BackgroundTaskStatus.Canceled)) {
                                        cancellation = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                            .LoadCancellation(transform, claimResponse.Claim);
                                        if (cancellation is not null) {
                                            targetResult = await CancelTargetExecutionAsync(
                                                target, targetResult, claimResponse.Claim, cancellation,
                                                captureChanges: existingChanges is null, eventSink, token);
                                        }
                                    }
                                }
                                catch (OperationCanceledException) when (!token.IsCancellationRequested
                                    && targetCts.IsCancellationRequested) {
                                    var cancellation = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                        .LoadCancellation(transform, claimResponse.Claim);
                                    if (cancellation is null) throw;
                                    targetResult = await CancelTargetExecutionAsync(
                                        target, initialResult, claimResponse.Claim, cancellation,
                                        captureChanges: existingChanges is null, eventSink, token);
                                }
                                finally {
                                    try {
                                        await UnregisterClaimAsync(claimResponse.Claim);
                                    }
                                    finally {
                                        heartbeatCts.Cancel();
                                        try {
                                            await heartbeatTask;
                                        }
                                        catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested) {
                                        }
                                    }
                                }
                            }
                            lock (queueLock) {
                                try {
                                    targetResult = CompleteClaimedIterationQueueItem(
                                        transform,
                                        claimResponse,
                                        target,
                                        targetResult,
                                        requestFinalClassification: reviewClient is not null,
                                        eventSink: eventSink);
                                }
                                finally {
                                    SignalReviewWork();
                                }
                            }
                            lock (resultsLock) {
                                var resultIndex = results.FindIndex(result => string.Equals(
                                    result.TargetId,
                                    target.Id,
                                    StringComparison.OrdinalIgnoreCase));
                                if (resultIndex >= 0) {
                                    results[resultIndex] = targetResult;
                                }
                            }
                        }
                    }
                    // Processes classification and Review on the existing queue.
                    async Task RunReviewQueueWorkerAsync(CancellationToken token)
                    {
                        if (reviewClient is null) {
                            return;
                        }
                        while (true) {
                            token.ThrowIfCancellationRequested();
                            TransformQueueResponse claimResponse;
                            lock (queueLock) {
                                claimResponse = ClaimTransformQueue(
                                    transform.Id,
                                    TransformQueueItemKind.Classification,
                                    "analysis",
                                    eventSink);
                                if (claimResponse.Claim is null) {
                                    claimResponse = ClaimTransformQueue(
                                        transform.Id,
                                        TransformQueueItemKind.Review,
                                        "analysis",
                                        eventSink);
                                }
                            }
                            if (claimResponse.Claim is null) {
                                if (claimResponse.State is "completed" or "failed" or "canceled" or "blocked") {
                                    return;
                                }
                                await reviewWakeups.Reader.ReadAsync(token);
                                continue;
                            }
                            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                            using var reviewCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                            RegisterClaim(claimResponse.Claim, reviewCts);
                            var heartbeatTask = HeartbeatIterationClaimAsync(
                                claimResponse.Claim, heartbeatCts.Token);
                            Task<TransformQueueItemState> reviewTask = null;
                            var heartbeatObserved = false;
                            try {
                                if (TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                    .LoadCancellation(transform, claimResponse.Claim) is not null) {
                                    CancelReviewQueueClaim(transform, claimResponse.Claim, eventSink);
                                    continue;
                                }
                                reviewTask = claimResponse.Claim.ItemKind switch {
                                    TransformQueueItemKind.Classification =>
                                        RunSemanticClassificationGenerationAsync(
                                            transform,
                                            claimResponse.Claim,
                                            reviewClient,
                                            model,
                                            reasoningEffort,
                                            eventSink,
                                            logger,
                                            reviewCts.Token),
                                    TransformQueueItemKind.Review =>
                                        RunReviewGenerationAsync(
                                            transform,
                                            claimResponse.Claim,
                                            reviewClient,
                                            model,
                                            reasoningEffort,
                                            eventSink,
                                            logger,
                                            reviewCts.Token),
                                    _ => throw new InvalidDataException(
                                        $"Unsupported review queue item `{claimResponse.Claim.ItemKind}`.")
                                };
                                var completedTask = await Task.WhenAny(reviewTask, heartbeatTask);
                                if (completedTask == heartbeatTask) {
                                    Exception heartbeatFailure;
                                    try {
                                        heartbeatObserved = true;
                                        await heartbeatTask;
                                        heartbeatFailure = new InvalidOperationException(
                                            "Review queue heartbeat ended unexpectedly.");
                                    }
                                    catch (Exception ex) {
                                        heartbeatFailure = ex;
                                    }
                                    var database = TransformDatabase.Open(transform.DatabaseFilePath);
                                    var currentItem = claimResponse.Claim.ItemKind is TransformQueueItemKind.Classification
                                        ? database.LoadSemanticClassificationQueueItem(transform)
                                        : database.LoadReviewQueueItem(transform);
                                    var generationCompleted = heartbeatFailure is UnauthorizedAccessException
                                        && claimResponse.Claim.Generation is not null
                                        && currentItem.Status is not TransformQueueItemStatus.Claimed
                                        && currentItem.CompletedGeneration >= claimResponse.Claim.Generation.Value;
                                    if (!generationCompleted) {
                                        reviewCts.Cancel();
                                        var completedSuccessfully = false;
                                        try {
                                            await reviewTask;
                                            completedSuccessfully = true;
                                        }
                                        catch (OperationCanceledException) when (reviewCts.IsCancellationRequested) {
                                        }
                                        catch (Exception ex) {
                                            logger.LogDebug(ex, "Review work ended while its queue heartbeat failed.");
                                        }
                                        if (completedSuccessfully) {
                                            currentItem = claimResponse.Claim.ItemKind is TransformQueueItemKind.Classification
                                                ? database.LoadSemanticClassificationQueueItem(transform)
                                                : database.LoadReviewQueueItem(transform);
                                            generationCompleted = heartbeatFailure is UnauthorizedAccessException
                                                && claimResponse.Claim.Generation is not null
                                                && currentItem.Status is not TransformQueueItemStatus.Claimed
                                                && currentItem.CompletedGeneration >= claimResponse.Claim.Generation.Value;
                                        }
                                        if (!generationCompleted) {
                                            throw new InvalidOperationException(
                                                "Review queue heartbeat failed.",
                                                heartbeatFailure);
                                        }
                                    }
                                }
                                var completedItem = await reviewTask;
                                heartbeatCts.Cancel();
                                if (!heartbeatObserved) {
                                    try {
                                        heartbeatObserved = true;
                                        await heartbeatTask;
                                    }
                                    catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested) {
                                    }
                                    catch (UnauthorizedAccessException) when (claimResponse.Claim.Generation is int generation
                                        && completedItem.Status is not TransformQueueItemStatus.Claimed
                                        && completedItem.CompletedGeneration >= generation) {
                                        // Publication already released this generation's claim.
                                    }
                                }
                            }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested
                                && TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                                    .LoadCancellation(transform, claimResponse.Claim) is not null) {
                                try {
                                    await reviewClient.StopAfterCancellationAsync();
                                }
                                catch (Exception shutdownError) {
                                    TransformDatabase.Open(transform.DatabaseFilePath).FailReviewQueueInfrastructure(
                                        transform, claimResponse.Claim.ItemId, shutdownError.Message.TrimToNull() ?? shutdownError.GetType().Name);
                                    return;
                                }
                                CancelReviewQueueClaim(transform, claimResponse.Claim, eventSink);
                            }
                            catch (Exception ex) {
                                reviewCts.Cancel();
                                heartbeatCts.Cancel();
                                if (reviewTask is not null && !reviewTask.IsCompleted) {
                                    try {
                                        await reviewTask;
                                    }
                                    catch (OperationCanceledException) when (reviewCts.IsCancellationRequested) {
                                    }
                                    catch (Exception workException) {
                                        logger.LogDebug(
                                            workException,
                                            "Review work ended while its queue item was failing.");
                                    }
                                }
                                if (!heartbeatObserved) {
                                    try {
                                        heartbeatObserved = true;
                                        await heartbeatTask;
                                    }
                                    catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested) {
                                    }
                                    catch (Exception heartbeatException) {
                                        logger.LogDebug(
                                            heartbeatException,
                                            "Review heartbeat ended while its queue item was failing.");
                                    }
                                }
                                TransformDatabase.Open(transform.DatabaseFilePath)
                                .FailReviewQueueInfrastructure(
                                        transform,
                                        claimResponse.Claim.ItemId,
                                        ex.Message.TrimToNull() ?? ex.GetType().Name);
                                return;
                            }
                            finally {
                                try {
                                    await UnregisterClaimAsync(claimResponse.Claim);
                                }
                                finally {
                                    reviewCts.Cancel();
                                    heartbeatCts.Cancel();
                                    if (!heartbeatObserved) {
                                        try {
                                            await heartbeatTask;
                                        }
                                        catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested) {
                                        }
                                    }
                                }
                            }
                        }
                    }
                    // Releases peer workers only when shared infrastructure fails.
                    async Task RunWorkerAsync(Func<CancellationToken, Task> worker)
                    {
                        try {
                            await worker(workersCts.Token);
                        }
                        catch {
                            // Fatal worker failures must also release peers waiting for queue work.
                            workersCts.Cancel();
                            throw;
                        }
                    }
                    var workers = Enumerable.Range(0, maxParallelism)
                        .Select(_ => Task.Run(() => RunWorkerAsync(RunQueueWorkerAsync), cancellationToken))
                        .ToList();
                    workers.Add(Task.Run(
                        () => RunWorkerAsync(RunReviewQueueWorkerAsync),
                        cancellationToken));
                    var cancellationEventTask = RunWorkerAsync(_ => ObserveCancellationEventsAsync(notificationCts.Token));
                    var cancellationTask = RunWorkerAsync(_ => ObserveCancellationAsync(notificationCts.Token));
                    try {
                        await Task.WhenAll(workers);
                    }
                    finally {
                        notificationCts.Cancel();
                        cancellationEvents.Dispose();
                        cancellationWatcher?.Dispose();
                        cancellationWakeups.Writer.TryComplete();
                        await Task.WhenAll(cancellationEventTask, cancellationTask);
                    }
                    transform = GetTransform(transform.Id);
                    foreach (var item in transform.QueueState.Items) {
                        if (item.ItemKind is not TransformQueueItemKind.Target
                            || item.Status is not TransformQueueItemStatus.Canceled) continue;
                        var resultIndex = results.FindIndex(result =>
                            string.Equals(result.TargetId, item.TargetId, StringComparison.OrdinalIgnoreCase));
                        if (resultIndex < 0 || results[resultIndex].FinalStatus is BackgroundTaskStatus.Canceled) continue;
                        results[resultIndex] = results[resultIndex] with {
                            Completed = false,
                            FinalStatus = BackgroundTaskStatus.Canceled,
                            FinalDecision = ExecutionDecisionKind.Canceled,
                            Reason = item.Summary,
                            Error = null
                        };
                    }
                }
                var iterationResult = new TransformIterationResult {
                    ContractRevision = usedContract?.Revision,
                    ContractDigest = usedContract?.Digest,
                    TransformId = transform.Id,
                    IterationId = startedIterationId,
                    TransformName = transform.Name,
                    TargetSelector = targetSelector,
                    TargetSelectionMode = targetResolution.TargetSelectionMode,
                    PatternSelector = patternScope ?? "all",
                    CriteriaAccepted = acceptCriteria,
                    Diagnostics = diagnostics,
                    MaxParallelism = maxParallelism,
                    GuidanceApplied = guidanceResolution.Entries.Count > 0,
                    ReviewFeedbackCount = guidanceResolution.ReviewFeedbackCount,
                    Targets = results,
                    NextActions = BuildIterationNextActions(transform.Name, dryRun: false, diagnostics, targetSelector)
                };
                if (iterationStarted) {
                    var completedCount = iterationResult.Targets.Count(target => string.IsNullOrWhiteSpace(target.Error)
                        && (target.FinalDecision is ExecutionDecisionKind.Done
                            || target.FinalStatus is BackgroundTaskStatus.Completed));
                    var failedCount = iterationResult.Targets.Count(target => !string.IsNullOrWhiteSpace(target.Error)
                        || target.FinalDecision is ExecutionDecisionKind.Failed
                        || target.FinalStatus is BackgroundTaskStatus.Failed);
                    var blockedCount = iterationResult.Targets.Count(target => target.FinalDecision is ExecutionDecisionKind.Blocked
                        || target.FinalStatus is BackgroundTaskStatus.Blocked);
                    var canceledCount = iterationResult.Targets.Count(target => target.FinalDecision is ExecutionDecisionKind.Canceled
                        || target.FinalStatus is BackgroundTaskStatus.Canceled);
                    var rootQueueState = TransformQueueStateSemantics.ResolveRootState(transform.QueueState);
                    if (rootQueueState is not ("completed" or "failed" or "canceled" or "blocked")) {
                        throw new InvalidOperationException(
                            $"Iteration workers exited while the root queue was `{rootQueueState}`: "
                            + string.Join(", ", transform.QueueState.Items.Select(item =>
                                $"{item.ItemKind}:{item.ItemId}={item.Status} "
                                + $"({item.CompletedGeneration}/{item.RequestedGeneration})")));
                    }
                    var iterationCompletionStatus = rootQueueState switch {
                        "failed" => "failed",
                        "canceled" => "canceled",
                        "blocked" => "blocked",
                        _ => "passed"
                    };
                    iterationResult = iterationResult with {
                        Ok = iterationCompletionStatus is not "failed"
                    };
                    var queueCounts = TransformQueueStateSemantics.CountItems(transform.QueueState);
                    eventSink.Emit(
                        iterationCompletionStatus is "canceled"
                            ? TransformEventKinds.Iteration.Canceled
                            : TransformEventKinds.Iteration.Completed,
                        new TransformEventEmitOptions {
                            IterationId = transform.QueueState.IterationId,
                            Severity = iterationCompletionStatus is "failed"
                                ? "error"
                                : iterationCompletionStatus is "blocked" or "canceled" ? "warning" : "info",
                            Status = iterationCompletionStatus,
                            Summary = iterationCompletionStatus switch {
                                "failed" => $"Iteration {transform.QueueState.IterationId} completed with failures",
                                "canceled" => $"Iteration {transform.QueueState.IterationId} canceled",
                                "blocked" => $"Iteration {transform.QueueState.IterationId} completed with blocked work",
                                _ => $"Iteration {transform.QueueState.IterationId} completed"
                            },
                            Attributes = new Dictionary<string, int> {
                                ["completed"] = completedCount,
                                ["failed"] = failedCount,
                                ["canceled"] = canceledCount,
                                ["blocked"] = blockedCount,
                                ["total"] = iterationResult.Targets.Count,
                                ["workItemsCompleted"] = queueCounts.Done,
                                ["workItemsFailed"] = queueCounts.Failed,
                                ["workItemsCanceled"] = queueCounts.Canceled,
                                ["workItemsBlocked"] = queueCounts.Blocked
                            }
                        });
                    TransformDatabase.Open(transform.DatabaseFilePath).UpdateEventInsights(
                        transform,
                        transform.QueueState.IterationId ?? 0);
                    TransformDatabase.Open(transform.DatabaseFilePath)
                        .UpdateEventInsightsCurrentProjection(
                            transform,
                            transform.QueueState.IterationId ?? 0);
                }
                return iterationResult;
            }
            catch (Exception ex) when (durableIterationChanged && ex is not OperationCanceledException) {
                try {
                    TransformDatabase.Open(transform.DatabaseFilePath)
                        .FailQueueIteration(transform, ex.Message.TrimToNull() ?? ex.GetType().Name);
                }
                catch (Exception faultException) {
                    logger?.LogError(
                        faultException,
                        "Failed to transition transform iteration {IterationId} queue state after an iteration fault.",
                        transform.QueueState?.IterationId);
                }
                eventSink?.Emit(
                    TransformEventKinds.Iteration.Failed,
                    new TransformEventEmitOptions {
                        IterationId = transform.QueueState?.IterationId,
                        Severity = "error",
                        Status = "failed",
                        Summary = $"Iteration {transform.QueueState?.IterationId} failed",
                        Reason = ex.Message
                    });
                TransformDatabase.Open(transform.DatabaseFilePath).UpdateEventInsights(
                    transform,
                    transform.QueueState?.IterationId ?? 0);
                TransformDatabase.Open(transform.DatabaseFilePath)
                    .UpdateEventInsightsCurrentProjection(
                        transform,
                        transform.QueueState?.IterationId ?? 0);
                throw;
            }
            finally {
                if (durableIterationChanged) {
                    try {
                        FinalizeTransformIteration(transform.Id);
                    }
                    catch (Exception refreshException) {
                        logger?.LogWarning(refreshException, "Failed to refresh the transform catalog after a side-effecting iteration.");
                    }
                }
            }
        }

        /// <summary>
        /// Reloads durable transform state before refreshing its root catalog summary.
        /// </summary>
        internal void FinalizeTransformIteration(string transformId)
        {
            var refreshed = GetTransform(transformId, refreshWorkspaceMetadata: false);
            CarryForwardReviewDecisions(refreshed);
            UpsertCatalogTransform(refreshed);
        }

        /// <summary>
        /// Reconciles one abandoned durable iteration and publishes its terminal lifecycle.
        /// </summary>
        internal TransformAbandonedIterationRecovery ReconcileAbandonedIteration(
            string idOrName,
            DateTime? now = null,
            TransformEventSink eventSink = null)
        {
            var transform = GetTransform(idOrName);
            var recovery = TransformDatabase.Open(transform.DatabaseFilePath)
                .ReconcileAbandonedIteration(transform, now ?? DateTime.UtcNow);
            if (!recovery.Recovered && !recovery.RequiresFinalization) {
                return recovery;
            }
            transform = GetTransform(transform.Id);
            eventSink ??= CreateEventSink(transform);
            foreach (var recovered in recovery.Items) {
                var original = recovered.Original;
                var failed = recovered.Failed;
                var reasonCode = recovered.LeaseExpired
                    ? "lease-expired"
                    : "iteration-abandoned";
                if (recovered.LeaseExpired) {
                    eventSink.EmitOnce(
                        CreateAbandonedIterationEventId(
                            recovery.IterationId,
                            TransformEventKinds.Queue.Item.LeaseExpired,
                            original),
                        TransformEventKinds.Queue.Item.LeaseExpired,
                        new TransformEventEmitOptions {
                            IterationId = recovery.IterationId,
                            TargetId = original.TargetId,
                            QueueItemId = original.ItemId,
                            QueueAttempt = original.Attempt,
                            Severity = "warning",
                            Status = "expired",
                            Summary = CreateQueueWorkItemSummary(original, "claim lease expired"),
                            Attributes = new Dictionary<string, object> {
                                ["claimedBy"] = original.ClaimedBy,
                                ["claimedAt"] = original.ClaimedAt,
                                ["leaseExpiresAt"] = original.LeaseExpiresAt,
                                ["lastHeartbeatAt"] = original.LastHeartbeatAt
                            }
                        });
                }
                eventSink.EmitOnce(
                    CreateAbandonedIterationEventId(
                        recovery.IterationId,
                        TransformEventKinds.Queue.Item.Failed,
                        failed),
                    TransformEventKinds.Queue.Item.Failed,
                    new TransformEventEmitOptions {
                        IterationId = recovery.IterationId,
                        TargetId = failed.TargetId,
                        QueueItemId = failed.ItemId,
                        QueueAttempt = failed.Attempt,
                        Status = TransformQueueItemStatus.Failed,
                        Severity = "error",
                        Summary = CreateQueueWorkItemSummary(failed, "failed"),
                        Reason = reasonCode,
                        Attributes = CreateQueueItemEventAttributes(transform, failed)
                    });
                if (failed.ItemKind is TransformQueueItemKind.Target) {
                    eventSink.EmitOnce(
                        CreateAbandonedIterationEventId(
                            recovery.IterationId,
                            TransformEventKinds.Target.Failed,
                            failed),
                        TransformEventKinds.Target.Failed,
                        new TransformEventEmitOptions {
                            IterationId = recovery.IterationId,
                            TargetId = failed.TargetId,
                            QueueItemId = failed.ItemId,
                            QueueAttempt = failed.Attempt,
                            Decision = ExecutionDecisionKind.Failed.ToString(),
                            Status = BackgroundTaskStatus.Failed.ToString(),
                            Severity = "error",
                            Summary = $"Target `{failed.TargetId}` execution failed",
                            Reason = failed.FailureReason
                        });
                }
            }
            if (!recovery.TerminalEventExists && recovery.IterationId is long iterationId) {
                var counts = TransformQueueStateSemantics.CountItems(transform.QueueState);
                eventSink.EmitOnce(
                    CreateAbandonedIterationEventId(
                        iterationId,
                        TransformEventKinds.Iteration.Failed,
                        item: null),
                    TransformEventKinds.Iteration.Failed,
                    new TransformEventEmitOptions {
                        IterationId = iterationId,
                        Severity = "error",
                        Status = "failed",
                        Summary = $"Iteration {iterationId} failed",
                        Reason = "Worker ownership expired before the iteration completed.",
                        Attributes = new Dictionary<string, int> {
                            ["completed"] = counts.Done,
                            ["failed"] = counts.Failed,
                            ["blocked"] = counts.Blocked,
                            ["total"] = counts.Total
                        }
                    });
                TransformDatabase.Open(transform.DatabaseFilePath).UpdateEventInsights(
                    transform,
                    iterationId);
            }
            FinalizeTransformIteration(transform.Id);
            return recovery;
        }

        /// <summary>
        /// Creates one stable recovery event id so interrupted publication is safely retryable.
        /// </summary>
        private static string CreateAbandonedIterationEventId(
            long? iterationId,
            string kind,
            TransformQueueItemState item)
        {
            var identity = string.Join(
                '\n',
                iterationId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                kind,
                item?.ItemId ?? string.Empty,
                item?.Attempt.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            return $"evt_recovery_{HashUtils.GetSha256Hex(identity)}";
        }

        /// <summary>
        /// Previews issue workset materialization against resolved targets without mutating transform state.
        /// </summary>
        private void AddDryRunIssueDiagnostics(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            List<TransformDiagnostic> diagnostics)
        {
            if (transform.LoadTransformContract()?.Scope.HasIssueAuthority != true) {
                return;
            }
            var captures = TransformIssueImportService.Capture(
                transform.LoadTransformContract(),
                settings.WorkspaceDirectory,
                targets);
            AddIssueCaptureDiagnostics(captures, diagnostics);
        }

        /// <summary>
        /// Ensures a issue-focused transform has a durable, reusable workset before queue execution starts.
        /// </summary>
        private IssueWorksetMaterializationResult EnsureIssueWorksetForIteration(
            Transform transform,
            IReadOnlyList<TransformTarget> materializationTargets,
            IReadOnlyList<TransformTarget> selectedTargets,
            IReadOnlySet<string> reviewGuidedTargetIds,
            TransformEventSink eventSink,
            List<TransformDiagnostic> diagnostics)
        {
            if (transform.LoadTransformContract()?.Scope.HasIssueAuthority != true) {
                return null;
            }
            eventSink.Emit(
                TransformEventKinds.Iteration.Issue.WorksetStarted,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    Status = "started",
                    Summary = "Issue workset materialization started.",
                    Attributes = new Dictionary<string, int> {
                        ["selectedTargets"] = selectedTargets?.Count ?? 0,
                        ["materializationTargets"] = materializationTargets?.Count ?? 0
                    },
                    Severity = "debug"
                });
            var currentCaptures = TransformIssueSourceCapture.ResolveSourceText(
                TransformIssueImportService.Capture(
                    transform.LoadTransformContract(),
                    settings.WorkspaceDirectory,
                    materializationTargets),
                settings.WorkspaceDirectory);
            var currentFingerprint = ComputeIssueWorksetFingerprint(transform, currentCaptures);
            var latestCaptures = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadLatestScopeIssueCaptures(transform);
            if (latestCaptures.Count > 0
                && string.Equals(ComputeIssueWorksetFingerprint(transform, latestCaptures), currentFingerprint, StringComparison.Ordinal)) {
                AddIssueCaptureDiagnostics(latestCaptures, diagnostics);
                ValidateSelectedIssueAllocations(
                    selectedTargets,
                    latestCaptures,
                    reviewGuidedTargetIds,
                    diagnostics);
                ThrowIfIssueMaterializationBlocked(diagnostics, eventSink, transform.QueueState?.IterationId);
                return new IssueWorksetMaterializationResult {
                    Captures = latestCaptures,
                    Fingerprint = currentFingerprint,
                    Reused = true
                };
            }
            var recordedCaptures = TransformDatabase.Open(transform.DatabaseFilePath)
                .RecordScopeIssueCaptures(transform, transform.ContractMetadata, currentCaptures);
            AddIssueCaptureDiagnostics(recordedCaptures, diagnostics);
            ValidateSelectedIssueAllocations(
                selectedTargets,
                recordedCaptures,
                reviewGuidedTargetIds,
                diagnostics);
            ThrowIfIssueMaterializationBlocked(diagnostics, eventSink, transform.QueueState?.IterationId);
            return new IssueWorksetMaterializationResult {
                Captures = recordedCaptures,
                Fingerprint = currentFingerprint,
                Reused = false
            };
        }

        /// <summary>
        /// Emits an iteration-level terminal issue workset event after the iteration id is available.
        /// </summary>
        private static void EmitIterationIssueWorksetResult(
            Transform transform,
            IssueWorksetMaterializationResult result,
            TransformEventSink eventSink)
        {
            if (result is null) {
                return;
            }
            var summary = CreateIterationIssueWorksetEventSummary(result.Captures);
            eventSink.Emit(
                result.Reused
                    ? TransformEventKinds.Iteration.Issue.WorksetReused
                    : TransformEventKinds.Iteration.Issue.WorksetCompleted,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    Severity = "debug",
                    Status = result.Reused ? "reused" : "passed",
                    Summary = result.Reused
                        ? "Issue workset materialization reused."
                        : "Issue workset materialized.",
                    Attributes = summary with {
                        Fingerprint = result.Fingerprint
                    }
                });
        }

        /// <summary>
        /// Fails the pre-queue seed phase when capture or target allocation diagnostics block execution.
        /// </summary>
        private static void ThrowIfIssueMaterializationBlocked(
            IReadOnlyList<TransformDiagnostic> diagnostics,
            TransformEventSink eventSink,
            long? iterationId)
        {
            var blocker = diagnostics.FirstOrDefault(diagnostic =>
                string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase)
                && (diagnostic.Code?.StartsWith("seed-", StringComparison.OrdinalIgnoreCase) == true
                    || string.Equals(diagnostic.Code, "target-issue-workset-empty", StringComparison.OrdinalIgnoreCase)));
            if (blocker is null) {
                return;
            }
            eventSink.Emit(
                TransformEventKinds.Iteration.Issue.WorksetFailed,
                new TransformEventEmitOptions {
                    IterationId = iterationId,
                    Severity = "error",
                    Status = "failed",
                    Summary = "Issue workset materialization failed.",
                    Reason = blocker.Code,
                    Content = blocker.Message
                });
            throw new InvalidOperationException(
                $"Transform issue workset preflight failed: {blocker.Message}");
        }

        /// <summary>
        /// Adds target-level seed allocation blockers for selected targets without review guidance.
        /// </summary>
        private static void ValidateSelectedIssueAllocations(
            IReadOnlyList<TransformTarget> selectedTargets,
            IReadOnlyList<TransformIssueCapture> captures,
            IReadOnlySet<string> reviewGuidedTargetIds,
            List<TransformDiagnostic> diagnostics)
        {
            foreach (var target in selectedTargets ?? []) {
                if (reviewGuidedTargetIds?.Contains(target.Id) == true) {
                    continue;
                }
                var inScopeLocationCount = (captures ?? [])
                    .SelectMany(capture => capture.Issues ?? [])
                    .Count(location => location.InScope
                        && string.Equals(location.TargetId, target.Id, StringComparison.OrdinalIgnoreCase));
                if (inScopeLocationCount == 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "target-issue-workset-empty",
                        Message = $"Target `{target.Id}` has no in-scope issue spans and cannot run in issue-focused mode.",
                        Suggestion = "Check the issue input, target selector, target paths, and scope include/exclude rules."
                    });
                }
            }
        }

        /// <summary>
        /// Computes a deterministic fingerprint over the current seed materialization projection.
        /// </summary>
        private static string ComputeIssueWorksetFingerprint(
            Transform transform,
            IReadOnlyList<TransformIssueCapture> captures)
        {
            var contractMetadata = transform.ContractMetadata
                ?? throw new InvalidOperationException("Issue worksets require a contract.");
            var payload = new {
                version = 2,
                contractRevision = contractMetadata.Revision,
                contractDigest = contractMetadata.Digest,
                captures = (captures ?? [])
                    .OrderBy(capture => capture.IssueImportId, StringComparer.OrdinalIgnoreCase)
                    .Select(capture => new {
                        capture.IssueImportId,
                        capture.Importer,
                        capture.Source,
                        capture.SourcePath,
                        capture.SourceDigest,
                        capture.Status,
                        capture.ErrorCode,
                        records = (capture.Records ?? [])
                            .OrderBy(record => record.RowOrdinal)
                            .Select(record => new {
                                record.RowOrdinal,
                                record.IssueId,
                                record.Fingerprint,
                                record.TargetId,
                                record.FilePath,
                                record.StartLine,
                                record.StartColumn,
                                record.EndLine,
                                record.EndColumn,
                                record.Code,
                                record.Severity,
                                record.Category,
                                record.Message
                            }),
                        files = (capture.IssueFiles ?? [])
                            .OrderBy(file => file.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                            .Select(file => new {
                                file.TargetId,
                                file.FilePath,
                                file.InScope,
                                file.Reason,
                                file.IssueRecordCount
                            }),
                        locations = (capture.Issues ?? [])
                            .OrderBy(location => location.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(location => location.FilePath, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(location => location.StartLine ?? 0)
                            .ThenBy(location => location.RowOrdinal)
                            .Select(location => new {
                                location.TargetId,
                                location.RowOrdinal,
                                location.IssueId,
                                location.Fingerprint,
                                location.FilePath,
                                location.StartLine,
                                location.StartColumn,
                                location.EndLine,
                                location.EndColumn,
                                location.Code,
                                location.Severity,
                                location.Category,
                                location.Message,
                                location.InScope,
                                location.Reason
                            })
                    })
            };
            var json = JsonSerializer.Serialize(payload, Settings.DefaultSerializerOptions);
            return HashUtils.GetSha256Hex(json);
        }

        /// <summary>
        /// Builds compact iteration-level issue workset event attributes.
        /// </summary>
        private static RunIssueWorksetEventSummary CreateIterationIssueWorksetEventSummary(
            IReadOnlyList<TransformIssueCapture> captures)
        {
            var allCaptures = captures ?? [];
            return new RunIssueWorksetEventSummary {
                IssueImportIds = [.. allCaptures
                    .Select(capture => capture.IssueImportId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)],
                CaptureIds = [.. allCaptures
                    .Select(capture => capture.CaptureId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)],
                CaptureCount = allCaptures.Count,
                FailedCaptureCount = allCaptures.Count(capture =>
                    string.Equals(capture.Status, TransformIssueCapture.StatusFailed, StringComparison.OrdinalIgnoreCase)),
                IssueRecordCount = allCaptures.Sum(capture => capture.RowCount),
                IssueFileCount = allCaptures.Sum(capture => capture.IssueFileCount),
                IssueCount = allCaptures.Sum(capture => capture.IssueCount),
                FailedLocationCount = allCaptures
                    .SelectMany(capture => capture.Issues ?? [])
                    .Count(location => !location.InScope)
            };
        }

        /// <summary>
        /// Result of establishing a reusable issue workset for one iteration.
        /// </summary>
        private sealed record IssueWorksetMaterializationResult
        {
            /// <summary>
            /// Captured issue import snapshots.
            /// </summary>
            internal IReadOnlyList<TransformIssueCapture> Captures { get; init; } = [];

            /// <summary>
            /// Stable fingerprint for reusable materialized issue captures.
            /// </summary>
            internal string Fingerprint { get; init; }

            /// <summary>
            /// Whether the prior materialization matched the current fingerprint.
            /// </summary>
            internal bool Reused { get; init; }
        }

        /// <summary>
        /// Compact iteration-level issue workset event attributes.
        /// </summary>
        private sealed record RunIssueWorksetEventSummary
        {
            /// <summary>
            /// Issue import ids included in the workset.
            /// </summary>
            [JsonPropertyName("issueImportIds")]
            public IReadOnlyList<string> IssueImportIds { get; init; } = [];

            /// <summary>
            /// Capture ids included in the workset.
            /// </summary>
            [JsonPropertyName("captureIds")]
            public IReadOnlyList<string> CaptureIds { get; init; } = [];

            /// <summary>
            /// Stable materialization fingerprint.
            /// </summary>
            [JsonPropertyName("fingerprint")]
            public string Fingerprint { get; init; }

            /// <summary>
            /// Number of capture snapshots.
            /// </summary>
            [JsonPropertyName("captureCount")]
            public int CaptureCount { get; init; }

            /// <summary>
            /// Number of failed issue captures.
            /// </summary>
            [JsonPropertyName("failedCaptureCount")]
            public int FailedCaptureCount { get; init; }

            /// <summary>
            /// Number of imported issue rows.
            /// </summary>
            [JsonPropertyName("issueRecordCount")]
            public int IssueRecordCount { get; init; }

            /// <summary>
            /// Number of in-scope issue files.
            /// </summary>
            [JsonPropertyName("issueFileCount")]
            public int IssueFileCount { get; init; }

            /// <summary>
            /// Number of in-scope issue spans.
            /// </summary>
            [JsonPropertyName("issueCount")]
            public int IssueCount { get; init; }

            /// <summary>
            /// Number of issue locations that could not be scoped.
            /// </summary>
            [JsonPropertyName("failedLocationCount")]
            public int FailedLocationCount { get; init; }
        }

        /// <summary>
        /// Advances a claimed built-in iteration queue item through the shared Queue API transition.
        /// </summary>
        private TransformTargetExecutionResult CompleteClaimedIterationQueueItem(
            Transform transform,
            TransformQueueResponse claimResponse,
            TransformTarget target,
            TransformTargetExecutionResult targetResult,
            bool requestFinalClassification,
            TransformEventSink eventSink)
        {
            var claim = claimResponse.Claim;
            if (claim is null) {
                return targetResult;
            }
            if (targetResult.FinalStatus is BackgroundTaskStatus.Canceled) {
                var item = TransformDatabase.Open(transform.DatabaseFilePath).CancelQueueItem(
                    transform, claim, target, requestFinalClassification);
                EmitCanceledQueueItem(eventSink, transform, item);
                return targetResult;
            }
            if (!string.IsNullOrWhiteSpace(targetResult.Error)
                || targetResult.FinalDecision is ExecutionDecisionKind.Failed
                || targetResult.FinalStatus is BackgroundTaskStatus.Failed) {
                FailTransformQueueItem(
                    transform.Id,
                    claim.ItemId,
                    claim.ClaimToken,
                    targetResult.Error.TrimToNull()
                        ?? targetResult.Reason.TrimToNull()
                        ?? "Built-in iteration queue item failed.",
                    requestFinalClassification: requestFinalClassification,
                    eventSink: eventSink);
                return targetResult;
            }
            if (targetResult.FinalDecision is ExecutionDecisionKind.Blocked
                || targetResult.FinalStatus is BackgroundTaskStatus.Blocked) {
                FailTransformQueueItem(
                    transform.Id,
                    claim.ItemId,
                    claim.ClaimToken,
                    targetResult.Reason.TrimToNull()
                        ?? "Built-in iteration queue is blocked.",
                    blocked: true,
                    requestFinalClassification: requestFinalClassification,
                    eventSink: eventSink);
                return targetResult;
            }
            var snapshot = LoadTargetExecutionSnapshot(transform, target);
            CompleteTransformQueueItem(
                transform.Id,
                claim.ItemId,
                claim.ClaimToken,
                new TransformQueueCompletionSubmission {
                    SubmissionId = $"iteration-{target.Id}-{Guid.NewGuid():N}",
                    Summary = targetResult.Reason.TrimToNull() ?? "Built-in iteration queue item completed.",
                    ChangedFiles = [.. GetObservableChangedFilesForQueueCompletion(transform, target)
                        .Select(file => new TransformQueueChangedFile {
                            Path = GetRelativePath(target.WorkspaceDirectory, file.FilePath),
                            ChangeType = file.ChangeType
                        })],
                    Validation = new TransformQueueValidationSubmission {
                        Passed = !snapshot.ValidationResults.Any(result => !result.Passed),
                        Summary = snapshot.State.LastValidationSummary
                    }
                },
                updateTargetStatus: false,
                requestFinalClassification: requestFinalClassification,
                eventSink: eventSink);
            return targetResult;
        }

        /// <summary>
        /// Cancels one classification or Review claim without converting it to an infrastructure error.
        /// </summary>
        private static void CancelReviewQueueClaim(
            Transform transform,
            TransformQueueClaim claim,
            TransformEventSink eventSink)
        {
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var queue = database.ExecuteReadSnapshot(() => database.LoadQueueState(transform.Id));
            var item = queue.Items.Find(value => value.ItemId == claim.ItemId);
            if (item?.Status is not TransformQueueItemStatus.Claimed) return;
            var canceled = database.CancelQueueItem(transform, claim, target: null, requestFinalClassification: false);
            EmitCanceledQueueItem(eventSink, transform, canceled);
        }

        /// <summary>
        /// Emits the normal queue event envelope for canceled work.
        /// </summary>
        private static void EmitCanceledQueueItem(
            TransformEventSink eventSink,
            Transform transform,
            TransformQueueItemState item)
        {
            eventSink?.Emit(
                TransformEventKinds.Queue.Item.Canceled,
                new TransformEventEmitOptions {
                    IterationId = item.IterationId,
                    TargetId = item.TargetId,
                    QueueItemId = item.ItemId,
                    QueueAttempt = item.Attempt,
                    Severity = "warning",
                    Status = TransformQueueItemStatus.Canceled,
                    Summary = CreateQueueWorkItemSummary(item, "canceled"),
                    Attributes = CreateQueueItemEventAttributes(transform, item)
                });
        }

        /// <summary>
        /// Deletes one transform's durable artifacts. Source files changed by the transform are not reverted.
        /// </summary>
        internal TransformDeleteResult DeleteTransform(string idOrName, bool dryRun = false, bool confirmed = false)
        {
            Transform transform;
            try {
                transform = GetTransform(idOrName);
            }
            catch (TransformDatabaseSchemaIncompatibleException ex) {
                return DeleteIncompatibleTransform(idOrName, ex, dryRun, confirmed);
            }
            catch (TransformStateIncompatibleException ex) {
                return DeleteIncompatibleTransform(idOrName, ex, dryRun, confirmed);
            }
            var summary = CreateTransformReadModelContext(transform).Summary;
            var changedFileCount = LoadTargetExecutionSnapshots(transform, transform.Targets)
                .Values
                .Sum(snapshot => snapshot.ChangedFiles.Count);
            var stateDirectory = PathUtils.Normalize(transform.StateDirectory);
            ValidateDeleteStateDirectory(stateDirectory);
            if (!dryRun && !confirmed) {
                throw new InvalidOperationException(
                    "Deleting transform state requires --yes. Use --dry-run first to preview what would be deleted.");
            }
            if (!dryRun) {
                if (usesExplicitStateRoot) {
                    TransformDatabase.ClearConnectionPools();
                    FileUtils.DeleteDirectoryWithRetry(stateDirectory);
                }
                else {
                    var rootDatabase = OpenRootDatabase();
                    rootDatabase.MarkTransformDeletePending(CreatePendingTransformDeleteRecord(transform));
                    TransformCleanup.Signal(this.stateDirectory);
                }
            }
            return new TransformDeleteResult {
                DryRun = dryRun,
                TransformId = transform.Id,
                TransformName = transform.Name,
                CurrentStatus = summary.CurrentStatus,
                StateDirectory = stateDirectory,
                RelativeFilePath = GetRelativePath(Directory.GetCurrentDirectory(), transform.StateDirectory),
                TargetCount = transform.Targets.Count,
                ChangedFileCount = changedFileCount,
                WouldDelete = true,
                Deleted = !dryRun,
                Warning = "This deletes saved Compose transform state only. It does not revert source file changes.",
                NextActions = BuildDeleteNextActions(transform.Name, dryRun)
            };
        }

        /// <summary>
        /// Deletes an incompatible transform using catalog metadata without loading its DB.
        /// </summary>
        private TransformDeleteResult DeleteIncompatibleTransform(
            string idOrName,
            Exception exception,
            bool dryRun,
            bool confirmed)
        {
            if (usesExplicitStateRoot || databasePath is not null || workspaceMetadata is null) {
                throw exception;
            }
            var record = OpenRootDatabase().ResolveTransform(idOrName);
            if (!dryRun && !confirmed) {
                throw new InvalidOperationException(
                    "Deleting transform state requires --yes. Use --dry-run first to preview what would be deleted.");
            }
            var stateDirectory = PathUtils.Normalize(record.StateDirectory);
            ValidateDeleteStateDirectory(stateDirectory);
            if (!dryRun) {
                var rootDatabase = OpenRootDatabase();
                rootDatabase.MarkTransformDeletePending(record);
                TransformCleanup.Signal(this.stateDirectory);
            }
            _ = Enum.TryParse<BackgroundTaskStatus>(record.CurrentStatus, ignoreCase: true, out var currentStatus);
            return new TransformDeleteResult {
                DryRun = dryRun,
                TransformId = record.Id,
                TransformName = record.Name,
                CurrentStatus = currentStatus,
                StateDirectory = stateDirectory,
                RelativeFilePath = GetRelativePath(Directory.GetCurrentDirectory(), record.StateDirectory),
                TargetCount = record.TargetCount,
                ChangedFileCount = record.ChangedFileCount,
                WouldDelete = true,
                Deleted = !dryRun,
                Warning = "This deletes incompatible saved Compose transform state only. It does not revert source file changes.",
                NextActions = BuildDeleteNextActions(record.Name, dryRun)
            };
        }

        /// <summary>
        /// Creates the canonical read-model context for a transform and its targets.
        /// </summary>
        private static TransformReadModelContext CreateTransformReadModelContext(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var snapshots = LoadTargetExecutionSnapshots(transform, transform.Targets);
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            var activities = database.LoadLatestTargetActivities(transform, transform.Targets.Select(target => target.Id));
            var recentEvents = database.LoadRecentEvents(transform, 1);
            DateTimeOffset? lastEventAt = recentEvents.Count == 0 ? null : recentEvents[0].Timestamp;
            var contractMetadata = database.LoadContractMetadataOrDefault();
            var contract = contractMetadata is null ? null : TransformContract.Parse(contractMetadata.Json);
            var baseTargets = transform.Targets
                .Select(target => CreateTargetSummary(
                    transform,
                    target,
                    snapshots[target.Id],
                    activities.GetValueOrDefault(target.Id)))
                .ToList();
            var targetState = transform.TargetStatus?.Normalize() ?? new TransformTargetStatusIndex();
            var targetStatusCounts = CountTargetStatuses(targetState);
            var currentStatus = GetCurrentAggregateStatus(targetState, transform.QueueState);
            var readiness = CreateReadinessSummary(transform, baseTargets, currentStatus);
            var targetGroups = ListTargetGroups(transform, snapshots);
            var targets = baseTargets
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var failedValidationCount = targets.Sum(target => target.FailedValidationCount);
            var issueEvidenceAttentionCount = targets.Sum(target =>
                target.IssueEvidenceUnresolvedCount + target.IssueEvidenceUnverifiedCount);
            var degradedFileEvidenceCount = targets.Count(target =>
                string.Equals(target.FileEvidenceHealth?.Status, TransformFileEvidence.StatusDegraded, StringComparison.OrdinalIgnoreCase));
            var existingChangesOnly = snapshots.Count > 0;
            foreach (var snapshot in snapshots.Values) {
                if (snapshot.FileEvidenceCapture?.Source != TransformFileEvidence.SourceExistingChanges) {
                    existingChangesOnly = false;
                    break;
                }
            }
            var summary = new TransformSummary {
                Id = transform.Id,
                Name = transform.Name,
                LastUsedContractRevision = contractMetadata?.Revision,
                ContractDigest = contractMetadata?.Digest,
                Status = transform.Status,
                CurrentStatus = currentStatus,
                StatusPresentation = TransformStatusPresentations.ForTransform(
                    currentStatus,
                    targetStatusCounts,
                    failedValidationCount,
                    issueEvidenceAttentionCount,
                    degradedFileEvidenceCount,
                    existingChangesOnly),
                Readiness = readiness,
                StateDirectory = transform.StateDirectory,
                DatabaseFilePath = transform.DatabaseFilePath,
                RelativeFilePath = GetRelativePath(Directory.GetCurrentDirectory(), transform.StateDirectory),
                TargetCount = targetState.Counts.Total,
                ProgressPercentage = targetState.Counts.Total == 0
                    ? 0
                    : Math.Min((double)targetState.Counts.Completed / targetState.Counts.Total * 100.0, 100.0),
                TargetStatusCounts = targetStatusCounts,
                TargetStatus = targetState,
                QueueState = CreateQueueStateSummary(transform.QueueState),
                TargetActivities = [.. activities.Values.OrderBy(activity => activity.TargetId, StringComparer.OrdinalIgnoreCase)],
                CreatedAt = transform.CreatedAt,
                UpdatedAt = transform.UpdatedAt,
                LastEventAt = lastEventAt
            };
            return new TransformReadModelContext {
                Transform = transform,
                Contract = contract,
                TargetSnapshots = snapshots,
                TargetActivities = activities,
                Targets = targets,
                TargetGroups = targetGroups,
                TargetStatus = targetState,
                TargetStatusCounts = targetStatusCounts,
                CurrentStatus = currentStatus,
                Readiness = readiness,
                Summary = summary
            };
        }

        /// <summary>
        /// Canonical read-model context shared by transform summary, target list, and dashboard snapshot surfaces.
        /// </summary>
        private sealed record TransformReadModelContext
        {
            /// <summary>
            /// Loaded transform root.
            /// </summary>
            public Transform Transform { get; init; }

            /// <summary>
            /// Loaded transform contract.
            /// </summary>
            public TransformContract Contract { get; init; }

            /// <summary>
            /// Current execution snapshots keyed by target id.
            /// </summary>
            public IReadOnlyDictionary<string, TargetExecutionSnapshot> TargetSnapshots { get; init; }

            /// <summary>
            /// Latest target activities keyed by target id.
            /// </summary>
            public IReadOnlyDictionary<string, TransformTargetActivity> TargetActivities { get; init; }

            /// <summary>
            /// Target read models ordered by target id.
            /// </summary>
            public IReadOnlyList<TransformTargetSummary> Targets { get; init; }

            /// <summary>
            /// Target group read models built from the same target snapshots.
            /// </summary>
            public IReadOnlyList<TransformTargetGroupSummary> TargetGroups { get; init; }

            /// <summary>
            /// Current target-status index.
            /// </summary>
            public TransformTargetStatusIndex TargetStatus { get; init; }

            /// <summary>
            /// Current target-status counts.
            /// </summary>
            public TransformTargetStatusCounts TargetStatusCounts { get; init; }

            /// <summary>
            /// Current aggregate status for the transform.
            /// </summary>
            public BackgroundTaskStatus CurrentStatus { get; init; }

            /// <summary>
            /// Readiness summary derived from current status and contract diagnostics.
            /// </summary>
            public TransformReadinessSummary Readiness { get; init; }

            /// <summary>
            /// Transform summary read model.
            /// </summary>
            public TransformSummary Summary { get; init; }
        }

        /// <summary>
        /// Creates the lifecycle readiness summary for a transform.
        /// </summary>
        private static TransformReadinessSummary CreateReadinessSummary(
            Transform transform,
            IReadOnlyList<TransformTargetSummary> targets,
            BackgroundTaskStatus currentStatus)
        {
            var diagnostics = new List<TransformDiagnostic>();
            if (currentStatus is BackgroundTaskStatus.Running or BackgroundTaskStatus.Queued) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "transform-execution-active",
                    Message = $"Transform execution status is `{currentStatus}`.",
                    Suggestion = "Inspect transform status before starting another iteration."
                });
            }
            if (currentStatus is BackgroundTaskStatus.Blocked or BackgroundTaskStatus.Failed or BackgroundTaskStatus.Canceled) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "transform-execution-needs-attention",
                    Message = $"Transform execution status is `{currentStatus}`.",
                    Suggestion = "Inspect transform status and evidence before retrying or recovering execution."
                });
            }
            var blockers = diagnostics
                .Where(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var warnings = diagnostics
                .Where(diagnostic => string.Equals(diagnostic.Severity, "warning", StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool completed = targets.Count > 0 && targets.All(target => target.CurrentStatus == BackgroundTaskStatus.Completed);
            string state = blockers.Count > 0
                ? "blocked"
                : completed
                    ? "completed"
                    : warnings.Count > 0
                        ? "warning"
                        : "ready";
            return new TransformReadinessSummary {
                ReadyToRun = state is "ready" or "warning",
                State = state,
                Blockers = blockers,
                Warnings = warnings,
                NextActions = BuildReadinessNextActions(transform.Name, state, blockers)
            };
        }

        /// <summary>
        /// Derives aggregate status, with iteration queues as the authority for active work.
        /// </summary>
        private static BackgroundTaskStatus GetCurrentAggregateStatus(
            TransformTargetStatusIndex targetState,
            TransformQueueState queueState)
        {
            var queueStatus = TransformQueueStateSemantics.ResolveRootState(queueState);
            if (queueStatus is "running") return BackgroundTaskStatus.Running;
            var counts = targetState?.Counts ?? new TransformTargetStatusIndexCounts();
            if (queueStatus is "failed" || counts.Failed > 0) return BackgroundTaskStatus.Failed;
            if (queueStatus is "canceled" || counts.Canceled > 0) return BackgroundTaskStatus.Canceled;
            if (queueStatus is "blocked" || counts.Blocked > 0) return BackgroundTaskStatus.Blocked;
            if (counts.Total == 0) {
                return BackgroundTaskStatus.Planned;
            }
            if (counts.Completed == counts.Total) {
                return BackgroundTaskStatus.Completed;
            }
            // Saved target activity without queue work is resumable, not running.
            if (counts.Idle > 0 || counts.Running > 0 || counts.Queued > 0) {
                return BackgroundTaskStatus.Idle;
            }
            return BackgroundTaskStatus.Planned;
        }

        /// <summary>
        /// Creates the read-model summary for one target using a preloaded execution snapshot.
        /// </summary>
        private static TransformTargetSummary CreateTargetSummary(
            Transform transform,
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            TransformTargetActivity activity = null)
            => CreateTargetSummary(transform, target, ToTargetOutcomeFacts(snapshot), activity);

        /// <summary>
        /// Projects a complete execution snapshot into current target outcome facts.
        /// </summary>
        private static TargetOutcomeFacts ToTargetOutcomeFacts(TargetExecutionSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));
            var (resolved, unresolved, unverified) = CountNormalizedIssueEvidence(snapshot.IssueEvidenceCapture);
            return new TargetOutcomeFacts {
                TargetId = snapshot.TargetId,
                ExecutionRevision = snapshot.ExecutionRevision,
                State = snapshot.State,
                TargetStatus = snapshot.TargetStatus,
                ChangedFileCount = snapshot.ChangedFiles.Count,
                ValidationResults = snapshot.ValidationResults,
                FileEvidenceHealth = snapshot.FileEvidenceHealth,
                ResolvedIssueCount = resolved,
                UnresolvedIssueCount = unresolved,
                UnverifiedIssueCount = unverified,
                PatternInstances = snapshot.PatternInstances
            };
        }

        /// <summary>
        /// Creates the read-model summary for one target using preloaded current outcome facts.
        /// </summary>
        private static TransformTargetSummary CreateTargetSummary(
            Transform transform,
            TransformTarget target,
            TargetOutcomeFacts facts,
            TransformTargetActivity activity = null)
        {
            ArgumentNullException.ThrowIfNull(facts, nameof(facts));
            var state = facts.State ?? new TargetExecutionState();
            var validationResults = facts.ValidationResults ?? [];
            var issueEvidenceCount = facts.ResolvedIssueCount
                + facts.UnresolvedIssueCount
                + facts.UnverifiedIssueCount;
            var currentStatus = facts.TargetStatus.ToBackgroundTaskStatus();
            return new() {
                TransformId = transform.Id,
                TransformName = transform.Name,
                TargetId = target.Id,
                WorkspaceDirectory = target.WorkspaceDirectory,
                ProjectPath = target.ProjectPath,
                CurrentStatus = currentStatus,
                StatusPresentation = TransformStatusPresentations.ForTarget(
                    currentStatus,
                    state.DecisionKind,
                    validationResults.Count(result => !result.Passed),
                    issueEvidenceAttentionCount: facts.UnresolvedIssueCount + facts.UnverifiedIssueCount,
                    fileEvidenceDegraded: string.Equals(
                        facts.FileEvidenceHealth?.Status,
                        TransformFileEvidence.StatusDegraded,
                        StringComparison.OrdinalIgnoreCase)),
                DecisionKind = state.DecisionKind,
                DecisionOutcome = state.DecisionOutcome,
                DecisionTags = [.. (state.DecisionTags ?? [])
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Distinct(StringComparer.OrdinalIgnoreCase)],
                CompletedPassCount = state.CompletedPassCount,
                ProgressPercentage = GetTargetProgressPercentage(
                    state,
                    facts.ChangedFileCount,
                    validationResults.Count),
                FailedValidationCount = validationResults.Count(result => !result.Passed),
                LastValidationSummary = state.LastValidationSummary,
                ChangedFileCount = facts.ChangedFileCount,
                PatternCount = CountPatternsWithInstances(facts.PatternInstances),
                FileEvidenceHealth = facts.FileEvidenceHealth,
                IssueEvidenceCount = issueEvidenceCount,
                IssueEvidenceResolvedCount = facts.ResolvedIssueCount,
                IssueEvidenceUnresolvedCount = facts.UnresolvedIssueCount,
                IssueEvidenceUnverifiedCount = facts.UnverifiedIssueCount,
                Activity = activity,
                StartedAt = state.StartedAt ?? transform.UpdatedAt,
                CompletedAt = state.CompletedAt,
                CanResumeOrRetry = state.DecisionKind is ExecutionDecisionKind.Blocked
                    or ExecutionDecisionKind.Failed
                    or ExecutionDecisionKind.Canceled
            };
        }

        /// <summary>
        /// Counts patterns with current instances in one target snapshot.
        /// </summary>
        private static int CountPatternsWithInstances(IReadOnlyList<ChangePatternInstance> patternInstances) =>
            (patternInstances ?? [])
                .Where(instance => instance is not null && !string.IsNullOrWhiteSpace(instance.PatternId))
                .Select(instance => instance.PatternId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

        /// <summary>
        /// Counts cumulative target status entries by status.
        /// </summary>
        private static TransformTargetStatusCounts CountTargetStatuses(TransformTargetStatusIndex targetState)
        {
            var counts = targetState?.Counts ?? new TransformTargetStatusIndexCounts();
            return new TransformTargetStatusCounts {
                Planned = counts.Planned,
                Idle = counts.Idle,
                Queued = counts.Queued,
                Running = counts.Running,
                Completed = counts.Completed,
                Blocked = counts.Blocked,
                Failed = counts.Failed,
                Canceled = counts.Canceled
            };
        }

        /// <summary>
        /// Creates the status read model for the current or latest queue state.
        /// </summary>
        private static TransformQueueStateSummary CreateQueueStateSummary(TransformQueueState queueState)
        {
            queueState = queueState?.Normalize() ?? new TransformQueueState();
            var effectiveState = TransformQueueStateSemantics.ResolveRootState(queueState);
            var counts = TransformQueueStateSemantics.CountItems(queueState);
            var claimHealth = TransformQueueStateSemantics.CreateClaimHealth(queueState);
            return new TransformQueueStateSummary {
                State = effectiveState,
                TargetSelector = queueState.TargetSelector,
                TargetSelectionMode = queueState.TargetSelectionMode,
                PatternSelector = queueState.PatternSelector,
                StateVersion = queueState.StateVersion,
                ResolvedParallelism = queueState.ResolvedParallelism,
                StartedAt = queueState.StartedAt,
                UpdatedAt = queueState.UpdatedAt,
                Counts = counts,
                ClaimHealth = claimHealth,
                Presentation = TransformQueuePresentations.ForQueue(effectiveState, counts, claimHealth)
            };
        }

        /// <summary>
        /// Reports the contract revision committed by this save, not a later concurrent edit.
        /// </summary>
        private static TransformAuthoringResult BuildAuthoringResult(
            string operation,
            Transform transform,
            TransformContract contract,
            TransformContractMetadata saved,
            string target = null)
        {
            var nextActions = BuildAuthoringNextActions(
                transform.Name);
            return new TransformAuthoringResult {
                Operation = operation,
                TransformId = transform.Id,
                TransformName = transform.Name,
                Status = transform.Status,
                StateDirectory = transform.StateDirectory,
                Target = target,
                LastUsedContractRevision = saved.Revision,
                ContractDigest = saved.Digest,
                PatternCount = contract.ExpectedPatterns.Count,
                ValidationCount = contract.Validations.Count,
                NextActions = nextActions
            };
        }

        /// <summary>
        /// Captures issue imports against the saved digest without attributing them to a past iteration revision.
        /// </summary>
        private void CaptureAuthoringIssueWorkset(
            Transform transform, TransformContract contract, TransformContractMetadata savedContract)
        {
            if (!contract.Scope.HasIssueAuthority) {
                return;
            }
            var captures = TransformIssueSourceCapture.ResolveSourceText(
                TransformIssueImportService.Capture(
                    contract,
                    settings.WorkspaceDirectory,
                    [.. transform.Targets]),
                settings.WorkspaceDirectory);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var recorded = database.RecordScopeIssueCaptures(
                transform, savedContract with { Revision = null }, captures);
            TransformCodeShapeStore.RecordIssueShapes(
                database,
                transform,
                recorded);
        }

        /// <summary>
        /// Creates a dry-run authoring result without writing transform files.
        /// </summary>
        private static TransformAuthoringResult BuildAuthoringPreviewResult(
            string operation,
            string transformName,
            TransformContract contract,
            Transform existingTransform = null,
            string target = null,
            string expectedDigest = null)
        {
            IReadOnlyList<string> nextActions = existingTransform is null
                ? ["compose transform create --contract-file <path|-> --json"]
                : [$"compose transform revise {existingTransform.Name} --expected-digest {expectedDigest} --contract-file <path|-> --json"];
            return new TransformAuthoringResult {
                Operation = operation,
                DryRun = true,
                TransformId = existingTransform?.Id,
                TransformName = transformName,
                Status = existingTransform?.Status ?? TransformLifecycleStatus.Pending,
                StateDirectory = existingTransform?.StateDirectory,
                Target = target,
                LastUsedContractRevision = existingTransform?.ContractMetadata?.Revision,
                ContractDigest = expectedDigest,
                PatternCount = contract.ExpectedPatterns?.Count ?? 0,
                ValidationCount = contract.Validations?.Count ?? 0,
                NextActions = nextActions
            };
        }

        /// <summary>
        /// Builds valid follow-up commands after an authoring operation.
        /// </summary>
        private static IReadOnlyList<string> BuildAuthoringNextActions(string transformName)
        {
            var nextActions = new List<string> {
                $"compose transform inspect {transformName} --json",
                $"compose transform inspect {transformName} --section all --json",
                $"compose transform run {transformName} --dry-run --json",
                $"compose transform run {transformName} --accept-criteria --json"
            };
            return nextActions;
        }

        /// <summary>
        /// Builds valid follow-up commands after reading criteria.
        /// </summary>
        private static IReadOnlyList<string> BuildCriteriaNextActions(string transformName)
        {
            var nextActions = new List<string> {
                $"compose transform run {transformName} --dry-run --json",
                $"compose transform run {transformName} --accept-criteria --json",
                $"compose transform inspect {transformName} --section all --json"
            };
            return nextActions;
        }

        /// <summary>
        /// Builds valid follow-up commands after reading readiness.
        /// </summary>
        private static IReadOnlyList<string> BuildReadinessNextActions(
            string transformName,
            string state,
            IReadOnlyList<TransformDiagnostic> blockers)
        {
            if (state == "blocked") {
                var nextActions = new List<string>();
                if (blockers.Any(blocker => blocker.Code is "transform-execution-needs-attention")) {
                    nextActions.Add($"compose transform inspect {transformName} --target-groups --json");
                    nextActions.Add($"compose transform inspect {transformName} --section all --json");
                }
                nextActions.Add($"compose transform inspect {transformName} --json");
                return nextActions;
            }
            if (state == "completed") {
                return [
                    $"compose transform review {transformName} --json",
                    $"compose transform inspect {transformName} --section all --json",
                    $"compose transform inspect {transformName} --json"
                ];
            }
            return [
                $"compose transform run {transformName} --dry-run --json",
                $"compose transform run {transformName} --accept-criteria --json",
                $"compose transform inspect {transformName} --section all --json"
            ];
        }

        /// <summary>
        /// Builds valid follow-up commands after an iteration or run preview.
        /// </summary>
        private static IReadOnlyList<string> BuildIterationNextActions(
            string transformName,
            bool dryRun,
            IReadOnlyList<TransformDiagnostic> diagnostics,
            string targetSelector)
        {
            if (!dryRun) {
                return [
                    $"compose transform review {transformName} --json",
                    $"compose transform inspect {transformName} --json",
                    $"compose transform inspect {transformName} --target-groups --json",
                    $"compose transform inspect {transformName} --section all --json"
                ];
            }
            if (diagnostics?.Any(diagnostic =>
                string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase)) == true) {
                if (diagnostics.Any(IsTargetGroupSelectorDiagnostic)) {
                    return [$"compose transform inspect {transformName} --target-groups --json"];
                }
                if (diagnostics.Any(IsTargetSelectionDiagnostic)) {
                    return [
                        "compose targets validate --json",
                        "compose targets list --json",
                        $"compose transform run {transformName} --targets <selector> --dry-run --json"
                    ];
                }
                return [
                    $"compose transform inspect {transformName} --json",
                    $"compose transform revise {transformName} --expected-digest <sha256> --contract-file <path|-> --dry-run --json",
                    $"compose transform revise {transformName} --expected-digest <sha256> --contract-file <path|-> --json"
                ];
            }
            return [
                $"compose transform inspect {transformName} --json",
                $"compose transform run {transformName} --targets {targetSelector} --accept-criteria --json"
            ];
        }

        /// <summary>
        /// Returns whether a diagnostic came from target-group selector resolution.
        /// </summary>
        private static bool IsTargetGroupSelectorDiagnostic(TransformDiagnostic diagnostic) =>
            diagnostic?.Code is "unknown-target-group-selector" or "invalid-target-group-selector";

        /// <summary>
        /// Returns whether a diagnostic requires correcting current target selection or catalog state.
        /// </summary>
        private static bool IsTargetSelectionDiagnostic(TransformDiagnostic diagnostic) =>
            diagnostic?.Code is "invalid-target-catalog"
                or "no-targets-configured"
                or "target-selector-required"
                or "invalid-target-selector"
                or "no-targets-matched"
                or "target-identity-conflict";

        /// <summary>
        /// Builds follow-up commands after a delete preview or delete operation.
        /// </summary>
        private static IReadOnlyList<string> BuildDeleteNextActions(string transformName, bool dryRun) =>
            dryRun
                ? [
                    $"compose transform delete {transformName} --yes --json",
                    "compose transform list --json"
                ]
                : [
                    "compose transform list --json"
                ];

        /// <summary>
        /// Validates that a delete target is a child transform state directory.
        /// </summary>
        private void ValidateDeleteStateDirectory(string stateDirectoryToDelete, bool requireExists = true)
        {
            var root = PathUtils.Normalize(stateDirectory);
            if (string.Equals(stateDirectoryToDelete, root, StringComparison.OrdinalIgnoreCase)
                || !PathUtils.IsUnderDirectory(stateDirectoryToDelete, root)) {
                throw new InvalidOperationException(
                    $"Refusing to delete `{stateDirectoryToDelete}` because it is not transform state under `{root}`.");
            }
            if (requireExists && !Directory.Exists(stateDirectoryToDelete)) {
                throw new DirectoryNotFoundException($"Transform state directory `{stateDirectoryToDelete}` was not found.");
            }
        }

        /// <summary>
        /// Creates a durable pending-delete catalog row for one transform.
        /// </summary>
        private static TransformRecord CreatePendingTransformDeleteRecord(Transform transform) =>
            new() {
                Id = transform.Id,
                WorkspaceId = transform.WorkspaceMetadata?.WorkspaceKey,
                Name = transform.Name,
                StateDirectory = transform.StateDirectory,
                DatabasePath = transform.DatabaseFilePath,
                CurrentStatus = transform.Status.ToString(),
                TargetCount = transform.Targets.Count,
                CreatedAt = transform.CreatedAt,
                UpdatedAt = transform.UpdatedAt,
                LastOpenedAt = DateTime.UtcNow
            };

        /// <summary>
        /// Retries cleanup for catalog-backed optimistic deletes and returns ids that should stay hidden.
        /// </summary>
        private ISet<string> RetryPendingTransformDeletes()
        {
            if (databasePath is not null || usesExplicitStateRoot || workspaceMetadata is null) {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            var rootDatabase = OpenRootDatabase();
            var pendingDeletes = rootDatabase.LoadPendingTransformDeletes(workspaceMetadata.WorkspaceKey);
            if (pendingDeletes.Count == 0) {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            TransformCleanup.Signal(stateDirectory);
            var pendingIds = pendingDeletes
                .Select(record => record.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return pendingIds;
        }

        /// <summary>
        /// Returns whether the transform is ready and free of blocking diagnostics.
        /// </summary>
        private static bool IsTransformExecutable(
            Transform transform,
            IReadOnlyList<TransformDiagnostic> diagnostics) =>
            transform.Status is TransformLifecycleStatus.Ready
                && !diagnostics.Any(diagnostic =>
                    string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Normalizes the requested transform name to the persisted transform-name form.
        /// </summary>
        private static string NormalizeTransformName(string name)
        {
            var normalized = StringUtils.ToKebabCase(name);
            InputValidation.ValidateResourceToken(normalized, "Transform name");
            if (string.IsNullOrWhiteSpace(normalized)) {
                throw new InvalidOperationException("Transform name is required.");
            }
            return normalized;
        }

        /// <summary>
        /// Ensures no existing transform already uses the requested name.
        /// </summary>
        private void EnsureTransformNameAvailable(string name)
        {
            if (databasePath is not null) {
                var transform = Transform.LoadDatabase(databasePath, useCurrentContract: true);
                var namingScope = new TransformService(new Settings {
                    WorkspaceDirectory = transform.WorkspaceMetadata.WorkspaceRoot,
                    DataRoot = string.IsNullOrWhiteSpace(settings.DataRoot)
                        ? TransformDataPaths.GetOwningWorkspaceStateDirectory(transform.StateDirectory)
                        : settings.DataRoot
                }, stateDirectory: usesExplicitStateRoot ? stateDirectory : null);
                namingScope.EnsureTransformNameAvailable(name);
                return;
            }
            var loadErrors = new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
            var transforms = LoadTransforms((id, error) => loadErrors[id] = error, refreshWorkspaceMetadata: false);
            var candidates = CreateTransformSelectorCandidates(transforms, loadErrors);
            if (candidates.Any(candidate =>
                string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))) {
                throw new TransformNameConflictException(name);
            }
            var unidentified = candidates.FirstOrDefault(candidate =>
                candidate.Transform is null
                && candidate.LoadError is not null
                && string.IsNullOrWhiteSpace(candidate.Name));
            if (unidentified is not null) {
                _ = ResolveTransformCandidate(unidentified.Id, unidentified);
            }
        }

        /// <summary>
        /// Finds a transform target by id within a transform.
        /// </summary>
        private static TransformTarget GetTarget(Transform transform, string targetId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            InputValidation.ValidateResourceToken(targetId.Trim(), "Target id");
            var target = transform.Targets.FirstOrDefault(target =>
                string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase));
            return target ?? throw new FileNotFoundException(
                $"Target `{targetId}` was not found in transform `{transform.Name}`.");
        }

        /// <summary>
        /// Resolves inspect and explain selectors against append-only historical transform targets.
        /// </summary>
        private static TransformTargetResolutionResult ResolveHistoricalTargetsWithDiagnostics(
            Transform transform,
            string targetSelector)
        {
            var normalizedSelector = targetSelector?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedSelector)
                || string.Equals(normalizedSelector, "all", StringComparison.OrdinalIgnoreCase)) {
                return TargetResolutionSuccess(
                    "all",
                    TargetSelectionModes.Selector,
                    [.. transform.Targets.OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)],
                    catalogTargetCount: transform.Targets.Count);
            }
            if (normalizedSelector.StartsWith("status:", StringComparison.OrdinalIgnoreCase)) {
                var statusTokens = normalizedSelector["status:".Length..]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                if (statusTokens.Count == 0) {
                    return TargetResolutionFailure(
                        targetSelector,
                        "invalid-target-selector",
                        "Target status selector cannot be empty.",
                        "Use a status such as `status:blocked`, `status:failed`, or `status:completed`.");
                }
                var statuses = new HashSet<BackgroundTaskStatus>();
                foreach (var status in statusTokens) {
                    if (!TryValidateResourceToken(status, "Target status selector", out var statusDiagnostic)) {
                        return TargetResolutionFailure(normalizedSelector, statusDiagnostic);
                    }
                    if (!TryParseTargetStatusSelector(status, out var parsedStatus)) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "invalid-target-selector",
                            $"Target status selector `{status}` is invalid.",
                            "Use one of the BackgroundTaskStatus values, such as planned, queued, running, completed, blocked, or failed.");
                    }
                    statuses.Add(parsedStatus);
                }
                var selectedTargetIds = (transform.TargetStatus?.Targets ?? [])
                    .Where(target => statuses.Contains(target.ToBackgroundTaskStatus()))
                    .Select(target => target.TargetId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return TargetResolutionSuccess(
                    normalizedSelector,
                    TargetSelectionModes.Selector,
                    [.. transform.Targets
                        .Where(target => selectedTargetIds.Contains(target.Id))
                        .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)],
                    catalogTargetCount: transform.Targets.Count);
            }
            if (normalizedSelector.StartsWith("target-group:", StringComparison.OrdinalIgnoreCase)) {
                var targetGroupId = normalizedSelector["target-group:".Length..].Trim();
                if (string.IsNullOrWhiteSpace(targetGroupId)) {
                    return TargetResolutionFailure(
                        normalizedSelector,
                        "invalid-target-group-selector",
                        "Target group selector cannot be empty.",
                        $"Run `compose transform inspect {transform.Name} --target-groups --json` and use one of the returned `targetSelector` values.");
                }
                var targetGroup = ListTargetGroups(transform)
                    .FirstOrDefault(group => string.Equals(group.Id, targetGroupId, StringComparison.OrdinalIgnoreCase));
                if (targetGroup is null) {
                    return TargetResolutionFailure(
                        normalizedSelector,
                        "unknown-target-group-selector",
                        $"Target group `{targetGroupId}` was not found in the current target group projection for transform `{transform.Name}`.",
                        $"Run `compose transform inspect {transform.Name} --target-groups --json` and use one of the returned `targetSelector` values.");
                }
                var targetsById = transform.Targets.ToDictionary(target => target.Id, StringComparer.OrdinalIgnoreCase);
                var resolvedTargets = targetGroup.TargetIds
                    .Where(targetsById.ContainsKey)
                    .Select(targetId => targetsById[targetId])
                    .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var unresolvedTargetIds = targetGroup.TargetIds
                    .Where(targetId => !targetsById.ContainsKey(targetId))
                    .ToList();
                var diagnostics = unresolvedTargetIds.Count == 0
                    ? []
                    : new List<TransformDiagnostic> {
                        new() {
                            Severity = "warning",
                            Code = "target-group-targets-unresolved",
                            Message = $"Target group `{targetGroupId}` references {unresolvedTargetIds.Count} missing historical target(s): {FormatTargetGroupTargetList(unresolvedTargetIds)}.",
                            Suggestion = "Inspect the remaining resolved evidence and repair transform state if the missing targets should still exist."
                        }
                    };
                return TargetResolutionSuccess(
                    normalizedSelector,
                    TargetSelectionModes.Selector,
                    resolvedTargets,
                    targetGroup,
                    diagnostics,
                    unresolvedTargetIds,
                    transform.Targets.Count);
            }
            var catalog = new TargetCatalog {
                Targets = [.. transform.Targets.Select(target => new TargetEntry {
                    Id = target.Id,
                    LocalPath = target.WorkspaceDirectory,
                    Project = target.ProjectPath,
                    Kind = target.Kind,
                    Labels = [.. target.Labels],
                    WriteBoundary = target.WriteBoundary
                })]
            };
            try {
                var selectedIds = TargetCatalogSelectors.Resolve(catalog, normalizedSelector)
                    .Select(target => target.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var selectedTargets = transform.Targets
                    .Where(target => selectedIds.Contains(target.Id))
                    .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return TargetResolutionSuccess(
                    CanonicalizeEffectiveTargetSelector(normalizedSelector, selectedTargets),
                    TargetSelectionModes.Selector,
                    selectedTargets,
                    catalogTargetCount: transform.Targets.Count);
            }
            catch (FileNotFoundException ex) {
                return TargetResolutionFailure(
                    normalizedSelector,
                    "no-targets-matched",
                    ex.Message,
                    "Inspect transform targets and retry with a selector that matches historical state.");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                return TargetResolutionFailure(
                    normalizedSelector,
                    "invalid-target-selector",
                    ex.Message,
                    "Use a valid transform target selector.");
            }
        }

        /// <summary>
        /// Validates exact iteration target ids against the current workspace catalog.
        /// </summary>
        private TransformTargetResolutionResult ResolveIterationTargetsWithDiagnostics(
            Transform transform,
            IReadOnlyList<string> targetIds)
        {
            TargetCatalog catalog;
            try {
                catalog = settings.LoadCurrentTargetCatalog();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException) {
                return TargetResolutionFailure(
                    targetSelector: null,
                    "invalid-target-catalog",
                    ex.Message,
                    "Fix `.compose.targets.json`, then run `compose targets validate --json` before retrying.");
            }
            var catalogEntries = (catalog.Targets ?? [])
                .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var normalizedIds = (targetIds ?? [])
                .Select(targetId => targetId.TrimToNull())
                .Where(targetId => targetId is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (normalizedIds.Count == 0) {
                return TargetResolutionFailure(
                    targetSelector: null,
                    "no-targets-selected",
                    "At least one target must be selected.",
                    "Select one or more targets from the current target catalog.");
            }
            var unknownIds = normalizedIds
                .Where(targetId => catalogEntries.All(entry =>
                    !string.Equals(entry.Id, targetId, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unknownIds.Count > 0) {
                return TargetResolutionFailure(
                    targetSelector: null,
                    "unknown-targets",
                    $"Selected target(s) were not found in the current catalog: {string.Join(", ", unknownIds.Select(targetId => $"`{targetId}`"))}.",
                    "Reload the current target catalog and select targets again.");
            }
            var selectedEntries = catalogEntries
                .Where(entry => normalizedIds.Contains(entry.Id))
                .ToList();
            return ResolveIterationTargetEntriesWithDiagnostics(
                transform,
                catalogEntries,
                selectedEntries,
                targetSelector: null,
                TargetSelectionModes.Exact);
        }

        /// <summary>
        /// Resolves an iteration selector against the current workspace catalog.
        /// </summary>
        private TransformTargetResolutionResult ResolveIterationTargetsWithDiagnostics(Transform transform, string targetSelector)
        {
            var normalizedSelector = targetSelector?.Trim();
            TargetCatalog catalog;
            try {
                catalog = settings.LoadCurrentTargetCatalog();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException) {
                return TargetResolutionFailure(
                    targetSelector,
                    "invalid-target-catalog",
                    ex.Message,
                    "Fix `.compose.targets.json`, then run `compose targets validate --json` before retrying.");
            }
            var catalogEntries = (catalog.Targets ?? [])
                .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var selectionMode = TargetSelectionModes.Selector;
            IReadOnlyList<TargetEntry> selectedEntries;
            TransformTargetGroupSummary targetGroup = null;
            var diagnostics = new List<TransformDiagnostic>();
            var unresolvedTargetIds = new List<string>();
            if (string.IsNullOrWhiteSpace(normalizedSelector)) {
                if (catalogEntries.Count == 0) {
                    return TargetResolutionFailure(
                        normalizedSelector,
                        "no-targets-configured",
                        "The current target catalog does not contain any targets.",
                        "Add at least one target to `.compose.targets.json`, or remove the empty catalog file to use the implicit workspace target.");
                }
                if (catalogEntries.Count > 1) {
                    return TargetResolutionFailure(
                        normalizedSelector,
                        "target-selector-required",
                        $"The current target catalog contains {catalogEntries.Count} targets, so `--targets <selector>` is required. {FormatCatalogExamples(catalogEntries)}",
                        "Run `compose targets list --json` or `compose targets resolve --selector <selector> --json`, then retry with `--targets <selector>`.");
                }
                selectedEntries = [catalogEntries[0]];
                normalizedSelector = $"name:{catalogEntries[0].Id}";
                selectionMode = TargetSelectionModes.Implicit;
            }
            else {
                try {
                    InputValidation.ValidateTextArgument(normalizedSelector, "Target selector");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                    return TargetResolutionFailure(normalizedSelector, "invalid-target-selector", ex.Message,
                        "Use a plain target selector returned by Compose, without control characters or invalid text.");
                }
                if (normalizedSelector.StartsWith("status:", StringComparison.OrdinalIgnoreCase)) {
                    var statusTokens = normalizedSelector["status:".Length..]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();
                    if (statusTokens.Count == 0) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "invalid-target-selector",
                            "Target status selector cannot be empty.",
                            "Use a status such as `status:blocked`, `status:failed`, or `status:completed`.");
                    }
                    var statuses = new HashSet<BackgroundTaskStatus>();
                    foreach (var status in statusTokens) {
                        if (!TryValidateResourceToken(status, "Target status selector", out var statusDiagnostic)) {
                            return TargetResolutionFailure(normalizedSelector, statusDiagnostic);
                        }
                        if (!TryParseTargetStatusSelector(status, out var parsedStatus)) {
                            return TargetResolutionFailure(
                                normalizedSelector,
                                "invalid-target-selector",
                                $"Target status selector `{status}` is invalid.",
                                "Use one of the BackgroundTaskStatus values, such as planned, queued, running, completed, blocked, or failed.");
                        }
                        statuses.Add(parsedStatus);
                    }
                    var selectedTargetIds = (transform.TargetStatus?.Targets ?? [])
                        .Where(target => statuses.Contains(target.ToBackgroundTaskStatus()))
                        .Select(target => target.TargetId)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    selectedEntries = [.. catalogEntries.Where(target => selectedTargetIds.Contains(target.Id))];
                }
                else if (normalizedSelector.StartsWith("target-group:", StringComparison.OrdinalIgnoreCase)) {
                    var targetGroupId = normalizedSelector["target-group:".Length..].Trim();
                    if (string.IsNullOrWhiteSpace(targetGroupId)) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "invalid-target-group-selector",
                            "Target group selector cannot be empty.",
                            $"Run `compose transform inspect {transform.Name} --target-groups --json` and use one of the returned `targetSelector` values.");
                    }
                    targetGroup = ListTargetGroups(transform)
                        .FirstOrDefault(group => string.Equals(group.Id, targetGroupId, StringComparison.OrdinalIgnoreCase));
                    if (targetGroup is null) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "unknown-target-group-selector",
                            $"Target group `{targetGroupId}` was not found in the current target group projection for transform `{transform.Name}`.",
                            $"Run `compose transform inspect {transform.Name} --target-groups --json` and use one of the returned `targetSelector` values.");
                    }
                    var catalogIds = catalogEntries
                        .Select(target => target.Id)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    unresolvedTargetIds.AddRange(targetGroup.TargetIds.Where(targetId => !catalogIds.Contains(targetId)));
                    selectedEntries = [.. catalogEntries.Where(target => targetGroup.TargetIds.Contains(
                        target.Id,
                        StringComparer.OrdinalIgnoreCase))];
                    if (unresolvedTargetIds.Count > 0) {
                        diagnostics.Add(new TransformDiagnostic {
                            Severity = "warning",
                            Code = "target-group-targets-unavailable",
                            Message = $"Target group `{targetGroupId}` includes {unresolvedTargetIds.Count} historical target(s) that are not in the current catalog: {FormatTargetGroupTargetList(unresolvedTargetIds)}.",
                            Suggestion = "Update `.compose.targets.json` if those targets should be eligible for this iteration."
                        });
                    }
                }
                else {
                    try {
                        selectedEntries = TargetCatalogSelectors.Resolve(catalog, normalizedSelector);
                    }
                    catch (FileNotFoundException ex) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "no-targets-matched",
                            $"{ex.Message} {FormatCatalogExamples(catalogEntries)}",
                            "Run `compose targets list --json` or `compose targets resolve --selector <selector> --json`, then retry with a selector that matches the current catalog.");
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                        return TargetResolutionFailure(
                            normalizedSelector,
                            "invalid-target-selector",
                            ex.Message,
                            "Fix the selector, then preview it with `compose targets resolve --selector <selector> --json`.");
                    }
                }
            }
            return ResolveIterationTargetEntriesWithDiagnostics(
                transform,
                catalogEntries,
                selectedEntries,
                normalizedSelector,
                selectionMode,
                targetGroup,
                diagnostics,
                unresolvedTargetIds);
        }

        /// <summary>
        /// Materializes one validated catalog subset into exact transform targets.
        /// </summary>
        private static TransformTargetResolutionResult ResolveIterationTargetEntriesWithDiagnostics(
            Transform transform,
            IReadOnlyList<TargetEntry> catalogEntries,
            IReadOnlyList<TargetEntry> selectedEntries,
            string targetSelector,
            string selectionMode,
            TransformTargetGroupSummary targetGroup = null,
            List<TransformDiagnostic> diagnostics = null,
            IReadOnlyList<string> unresolvedTargetIds = null)
        {
            diagnostics ??= [];
            unresolvedTargetIds ??= [];
            if (selectedEntries.Count == 0) {
                diagnostics.Add(CreateTargetSelectorDiagnostic(
                    "no-targets-matched",
                    targetSelector is null
                        ? "No targets were selected from the current catalog."
                        : $"Target selector `{targetSelector}` did not match any targets in the current catalog. {FormatCatalogExamples(catalogEntries)}",
                    "Run `compose targets list --json` or `compose targets resolve --selector <selector> --json`, then retry with a selector that matches the current catalog."));
                return new TransformTargetResolutionResult {
                    TargetSelector = targetSelector,
                    TargetSelectionMode = selectionMode,
                    CatalogTargetCount = catalogEntries.Count,
                    TargetGroup = targetGroup,
                    UnresolvedTargetIds = unresolvedTargetIds,
                    Diagnostics = diagnostics
                };
            }
            IReadOnlyList<TransformTarget> resolvedTargets;
            try {
                resolvedTargets = transform.ResolveCatalogTargets(new TargetCatalog {
                    Targets = [.. selectedEntries]
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException) {
                return TargetResolutionFailure(
                    targetSelector,
                    "invalid-target-catalog",
                    ex.Message,
                    "Fix the selected target metadata in `.compose.targets.json`, then run `compose targets validate --json`.");
            }
            var identityConflict = resolvedTargets.FirstOrDefault(target => {
                var persisted = transform.GetTarget(target.Id);
                return persisted is not null && !TargetSourceIdentityMatches(persisted, target);
            });
            if (identityConflict is not null) {
                var persisted = transform.GetTarget(identityConflict.Id);
                return TargetResolutionFailure(
                    targetSelector,
                    "target-identity-conflict",
                    $"Target id `{identityConflict.Id}` is already enrolled for `{persisted.WorkspaceDirectory}` with write boundary `{persisted.WriteBoundary ?? "(workspace)"}`, but the current catalog maps it to `{identityConflict.WorkspaceDirectory}` with write boundary `{identityConflict.WriteBoundary ?? "(workspace)"}`.",
                    "Restore the original target identity or assign a new target id before retrying.");
            }
            targetSelector = targetSelector is null
                ? null
                : CanonicalizeEffectiveTargetSelector(targetSelector, resolvedTargets);
            return TargetResolutionSuccess(
                targetSelector,
                selectionMode,
                resolvedTargets,
                targetGroup,
                diagnostics,
                unresolvedTargetIds,
                catalogEntries.Count);
        }

        /// <summary>
        /// Compares the immutable source identity for two target snapshots.
        /// </summary>
        private static bool TargetSourceIdentityMatches(TransformTarget left, TransformTarget right)
        {
            var leftPath = string.IsNullOrWhiteSpace(left?.WorkspaceDirectory)
                ? null
                : PathUtils.Normalize(left.WorkspaceDirectory);
            var rightPath = string.IsNullOrWhiteSpace(right?.WorkspaceDirectory)
                ? null
                : PathUtils.Normalize(right.WorkspaceDirectory);
            return string.Equals(leftPath, rightPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    left?.WriteBoundary?.Trim(),
                    right?.WriteBoundary?.Trim(),
                    StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Creates a successful target selector resolution.
        /// </summary>
        private static TransformTargetResolutionResult TargetResolutionSuccess(
            string targetSelector,
            string selectionMode,
            IReadOnlyList<TransformTarget> targets,
            TransformTargetGroupSummary targetGroup = null,
            IReadOnlyList<TransformDiagnostic> diagnostics = null,
            IReadOnlyList<string> unresolvedTargetIds = null,
            int? catalogTargetCount = null) =>
            new() {
                TargetSelector = targetSelector,
                TargetSelectionMode = selectionMode,
                Targets = targets,
                CatalogTargetCount = catalogTargetCount ?? targets.Count,
                TargetGroup = targetGroup,
                UnresolvedTargetIds = unresolvedTargetIds ?? [],
                Diagnostics = diagnostics ?? []
            };

        /// <summary>
        /// Canonicalizes selectors whose effective form is independent of caller shorthand.
        /// </summary>
        private static string CanonicalizeEffectiveTargetSelector(
            string selector,
            IReadOnlyList<TransformTarget> targets)
        {
            if (string.Equals(selector, "all", StringComparison.OrdinalIgnoreCase)) {
                return "all";
            }
            if (selector.StartsWith("name:", StringComparison.OrdinalIgnoreCase)) {
                return $"name:{targets[0].Id}";
            }
            return selector;
        }

        /// <summary>
        /// Formats representative catalog ids and labels for selector diagnostics.
        /// </summary>
        private static string FormatCatalogExamples(IReadOnlyList<TargetEntry> targets)
        {
            if (targets.Count == 0) {
                return "The catalog is empty.";
            }
            var ids = targets.Take(5).Select(target => target.Id).ToList();
            var labels = targets
                .SelectMany(target => target.Labels ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();
            var result = $"Available target examples: `{string.Join("`, `", ids)}`.";
            return labels.Count > 0
                ? $"{result} Available label examples: `{string.Join("`, `", labels)}`."
                : result;
        }

        /// <summary>
        /// Formats a compact target id list for selector diagnostics.
        /// </summary>
        private static string FormatTargetGroupTargetList(IReadOnlyList<string> targetIds)
        {
            const int limit = 5;
            var selected = targetIds
                .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .ToList();
            var suffix = targetIds.Count > limit
                ? $", and {targetIds.Count - limit} more"
                : string.Empty;
            return $"`{string.Join("`, `", selected)}`{suffix}";
        }

        /// <summary>
        /// Creates a failed target selector resolution with one diagnostic.
        /// </summary>
        private static TransformTargetResolutionResult TargetResolutionFailure(
            string targetSelector,
            string code,
            string message,
            string suggestion) =>
            TargetResolutionFailure(targetSelector, CreateTargetSelectorDiagnostic(code, message, suggestion));

        /// <summary>
        /// Creates a failed target selector resolution with one diagnostic.
        /// </summary>
        private static TransformTargetResolutionResult TargetResolutionFailure(
            string targetSelector,
            TransformDiagnostic diagnostic) =>
            new() {
                TargetSelector = targetSelector,
                Targets = [],
                Diagnostics = [diagnostic]
            };

        /// <summary>
        /// Creates a target selector diagnostic.
        /// </summary>
        private static TransformDiagnostic CreateTargetSelectorDiagnostic(
            string code,
            string message,
            string suggestion) =>
            new() {
                Severity = "error",
                Code = code,
                Message = message,
                Suggestion = suggestion
            };

        /// <summary>
        /// Validates a resource token for selector use without throwing expected user-input errors.
        /// </summary>
        private static bool TryValidateResourceToken(
            string value,
            string description,
            out TransformDiagnostic diagnostic)
        {
            try {
                InputValidation.ValidateResourceToken(value, description);
                diagnostic = null;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                diagnostic = CreateTargetSelectorDiagnostic(
                    "invalid-target-selector",
                    ex.Message,
                    "Use selector values returned by Compose or simple resource tokens without invalid characters.");
                return false;
            }
        }

        /// <summary>
        /// Performs cheap non-mutating checks that real execution depends on.
        /// </summary>
        private static IReadOnlyList<TransformDiagnostic> GetIterationPreflightDiagnostics(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            out List<ChangePattern> patterns)
        {
            var diagnostics = new List<TransformDiagnostic>();
            patterns = [];
            try {
                patterns = transform.LoadTransformPatterns();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-patterns-invalid",
                    Message = ex.Message,
                    Suggestion = "Revise the transform plan so executable patterns are valid before running."
                });
            }
            foreach (var target in targets ?? []) {
                if (string.IsNullOrWhiteSpace(target.WorkspaceDirectory)
                    || !Directory.Exists(target.WorkspaceDirectory)) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "iteration-target-workspace-missing",
                        Message = $"Target `{target.Id}` workspace directory `{target.WorkspaceDirectory ?? "(null)"}` was not found.",
                        Suggestion = "Fix the target catalog or run from the workspace where the target path exists."
                    });
                }
            }
            return diagnostics;
        }

        /// <summary>
        /// Parses one target status selector value without throwing.
        /// </summary>
        private static bool TryParseTargetStatusSelector(string status, out BackgroundTaskStatus parsed) =>
            Enum.TryParse(status, ignoreCase: true, out parsed);

        /// <summary>
        /// Resolves and validates the optional iteration pattern selector.
        /// </summary>
        private static string ResolveIterationPatternSelector(
            IReadOnlyList<ChangePattern> patterns,
            string patternSelector,
            string transformName,
            List<TransformDiagnostic> diagnostics)
        {
            if (string.IsNullOrWhiteSpace(patternSelector)
                || string.Equals(patternSelector, "all", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }
            var normalizedPatternId = StringUtils.ToKebabCase(patternSelector);
            InputValidation.ValidateResourceToken(normalizedPatternId, "Pattern selector");
            try {
                ResolvePattern(patterns ?? [], normalizedPatternId, transformName);
            }
            catch (FileNotFoundException ex) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-pattern-selector-invalid",
                    Message = ex.Message,
                    Suggestion = "Choose a pattern id listed by `compose transform inspect <id> --section patterns --json` or omit the pattern selector."
                });
            }
            return normalizedPatternId;
        }

        /// <summary>
        /// Resolves the effective bounded parallelism for a headless iteration.
        /// </summary>
        private int ResolveTransformParallelDegree(int executionTargetCount)
        {
            if (executionTargetCount <= 0) {
                return 0;
            }
            var configuredParallelDegree = settings.ParallelDegree > 0
                ? settings.ParallelDegree
                : ResolveAutoParallelDegree();
            return Math.Min(Math.Max(1, configuredParallelDegree), executionTargetCount);
        }

        /// <summary>
        /// Resolves the parallel degree based on the current environment, capped to avoid resource exhaustion.
        /// </summary>
        private static int ResolveAutoParallelDegree() => Math.Max(1, Math.Min(Environment.ProcessorCount, AutoParallelDegreeCap));

        /// <summary>
        /// Runs one selected transform target and returns its final durable state.
        /// </summary>
        private async Task<TransformTargetExecutionResult> RunTargetAsync(
            TransformTarget target,
            string copilotCliPath,
            string patternScope,
            TransformTargetExecutionResult initialResult,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformDecisionAgent.ExecutionDecisionOptions decisionOptions,
            CopilotSessionCapabilities capabilities,
            TransformEventSink eventSink,
            TransformQueueClaim queueClaim,
            Action onClassificationRequested,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(queueClaim, nameof(queueClaim));
            var queueItemId = queueClaim.ItemId;
            var attempt = queueClaim.Attempt;
            var startedAt = DateTimeOffset.UtcNow;
            bool resume = initialResult.PreviousStatus is BackgroundTaskStatus.Blocked or BackgroundTaskStatus.Failed
                or BackgroundTaskStatus.Canceled
                || initialResult.PreviousDecision is ExecutionDecisionKind.Blocked or ExecutionDecisionKind.Failed or ExecutionDecisionKind.Canceled;
            TransformDatabase.Open(target.Root.DatabaseFilePath).SetExecutionTaskTimeline(
                target.Root,
                target,
                startedAt: DateTime.UtcNow,
                resetExecutionState: !resume,
                resetProgressState: true,
                claim: queueClaim);
            eventSink?.Emit(
                TransformEventKinds.Target.Started,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Status = BackgroundTaskStatus.Running.ToString(),
                    Summary = $"Target `{target.Id}` execution started"
                });
            try {
                if (transformTargetExecutor is not null) {
                    var iterationGuidance = TransformDatabase.Open(target.Root.DatabaseFilePath)
                        .LoadIterationGuidance(
                            target.Root,
                            target.Root.QueueState?.IterationId
                                ?? throw new InvalidOperationException("Target execution requires an active transform iteration."),
                            target.Id);
                    await transformTargetExecutor(
                        target,
                        resume,
                        TransformPromptSupport.BuildTargetExecutorInstructions(iterationGuidance),
                        patternScope,
                        model,
                        queueClaim,
                        logger,
                        cancellationToken);
                }
                else {
                    var client = new Copilot(
                        cliPath: copilotCliPath,
                        workspaceDir: settings.WorkspaceDirectory,
                        hostSettings: settings.Copilot,
                        onSessionCreated: CreateSessionRegistration(target.Root),
                        onSessionEvent: evt => TransformPromptSupport.EmitSessionEvent(
                            eventSink, target, evt, queueItemId, attempt),
                        logDir: target.Root.LogsDirectory,
                        logger: logger);
                    try {
                        await RunTargetAgentLoopAsync(
                            target: target,
                            client: client,
                            resume: resume,
                            model: model,
                            reasoningEffort: reasoningEffort,
                            decisionOptions: decisionOptions,
                            capabilities: capabilities,
                            onActivityChanged: activity => EmitTargetActivityChanged(
                                eventSink,
                                target,
                                queueItemId,
                                attempt,
                                activity),
                            onPolicyEvent: policyEvent => EmitAgentPolicyEvent(
                                eventSink,
                                target,
                                queueItemId,
                                attempt,
                                policyEvent),
                            patternScope: patternScope,
                            onPassCompleted: passTarget => EmitTargetPassCompleted(eventSink, passTarget, queueItemId, attempt),
                            onDecisionKind: (decisionTarget, decision, reason, tags) => EmitDecisionKind(
                                eventSink,
                                decisionTarget,
                                queueItemId,
                                attempt,
                                TransformDatabase.Open(decisionTarget.Root.DatabaseFilePath)
                                    .LoadTargetExecutionSnapshot(decisionTarget.Root, decisionTarget.Id)
                                    .State
                                    .CompletedPassCount,
                                decision,
                                reason,
                                tags),
                            onClassificationRequested: onClassificationRequested,
                            queueItemId: queueItemId,
                            queueAttempt: attempt,
                            queueClaim: queueClaim,
                            eventSink: eventSink,
                            logger: logger,
                            cancellationToken: cancellationToken);
                    }
                    finally {
                        await client.DisposeAfterExecutionAsync(() =>
                            TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                                .LoadCancellation(target.Root, queueClaim) is not null);
                    }
                }
                var completedSnapshot = TransformDatabase.Open(target.Root.DatabaseFilePath).SetExecutionTaskTimeline(
                    target.Root,
                    target,
                    completedAt: DateTime.UtcNow,
                    claim: queueClaim);
                var result = initialResult with {
                    Started = true,
                    Completed = true,
                    FinalStatus = GetTerminalEventOutcomeStatus(target.Id, completedSnapshot.State),
                    FinalDecision = completedSnapshot.State.DecisionKind,
                    Reason = completedSnapshot.State.DecisionOutcome
                };
                EmitTargetTerminalEvent(eventSink, target, queueItemId, attempt, result);
                EmitTargetActivityChanged(
                    eventSink,
                    target,
                    queueItemId,
                    attempt,
                    result.FinalDecision == ExecutionDecisionKind.Failed
                        ? "Execution failed"
                        : "Awaiting review");
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (Exception ex) {
                TransformDatabase.Open(target.Root.DatabaseFilePath).SetExecutionTaskTimeline(
                    target.Root,
                    target,
                    completedAt: DateTime.UtcNow,
                    claim: queueClaim);
                return RecordTargetFailure(target, initialResult, queueClaim, eventSink, ex);
            }
        }

        /// <summary>
        /// Preserves stable partial changes after execution and client cleanup have stopped.
        /// </summary>
        private static async Task<TransformTargetExecutionResult> CancelTargetExecutionAsync(
            TransformTarget target,
            TransformTargetExecutionResult initial,
            TransformQueueClaim claim,
            TransformCancellation? cancellation,
            bool captureChanges,
            TransformEventSink eventSink,
            CancellationToken cancellationToken)
        {
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            if (captureChanges && cancellation is not TransformCancellation.SkipReview) {
                try {
                    var snapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
                    var capture = await TransformFileEvidence.CaptureWorkingCurrentAsync(
                        claim.IterationId, target, snapshot.State.CompletedPassCount + 1, paths: null, cancellationToken);
                    capture = capture with { Status = TransformFileEvidence.StatusCaptured };
                    database.RecordCanceledCapture(target.Root, target, capture, claim);
                    database.MaterializeTargetEditGroups(target.Root, target, claim: claim);
                    database.MarkCurrentFileDiffOverlaysReady(target.Root, target, claim);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    return RecordTargetFailure(target, initial, claim, eventSink, ex);
                }
            }
            var result = initial with {
                Completed = false,
                FinalStatus = BackgroundTaskStatus.Canceled,
                FinalDecision = ExecutionDecisionKind.Canceled,
                Reason = cancellation is TransformCancellation.SkipReview
                    ? "Execution canceled by user; this work is excluded from Review."
                    : "Execution canceled by user; captured changes remain available for Review.",
                Error = null
            };
            EmitTargetTerminalEvent(eventSink, target, claim.ItemId, claim.Attempt, result);
            EmitTargetActivityChanged(eventSink, target, claim.ItemId, claim.Attempt, "Execution canceled");
            return result;
        }

        /// <summary>
        /// Records a target failure for the shared queue transition, whether execution or capture failed.
        /// </summary>
        private static TransformTargetExecutionResult RecordTargetFailure(
            TransformTarget target,
            TransformTargetExecutionResult initialResult,
            TransformQueueClaim claim,
            TransformEventSink eventSink,
            Exception exception)
        {
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            var faultSnapshot = database.SetDecisionKind(
                target.Root,
                target,
                new TargetExecutionDecisionUpdate {
                    Claim = claim,
                    Decision = ExecutionDecisionKind.Failed,
                    Reason = exception.Message,
                    Tags = database.LoadTargetExecutionSnapshot(target.Root, target.Id)
                        .State
                        .DecisionTags
                });
            var result = initialResult with {
                Started = true,
                Completed = false,
                FinalStatus = GetTerminalEventOutcomeStatus(target.Id, faultSnapshot.State),
                FinalDecision = faultSnapshot.State.DecisionKind,
                Reason = faultSnapshot.State.DecisionOutcome,
                Error = exception.Message
            };
            EmitTargetTerminalEvent(eventSink, target, claim.ItemId, claim.Attempt, result);
            EmitTargetActivityChanged(eventSink, target, claim.ItemId, claim.Attempt, "Execution failed");
            return result;
        }

        /// <summary>
        /// Executes and atomically publishes one claimed semantic classification generation.
        /// </summary>
        internal static async Task<TransformQueueItemState> RunSemanticClassificationGenerationAsync(
            Transform transform,
            TransformQueueClaim claim,
            ICopilotSessionHost classifierClient,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(claim, nameof(claim));
            var claimedGeneration = claim.Generation
                ?? throw new InvalidDataException("A classification queue claim must own a generation.");
            var classificationStartedAt = DateTimeOffset.UtcNow;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            transform = database.ExecuteReadSnapshot(() =>
                database.LoadTransformSnapshot(transform.StateDirectory, transform.Id));
            var refinementContext = database.LoadReviewRefinementInputs(transform, claim.IterationId);
            var startedAt = DateTimeOffset.UtcNow;
            var initialSnapshot = database.LoadSemanticClassification(transform);
            var groupPlan = BuildSemanticGroupPlan(database, transform, refinementContext, initialSnapshot);
            var knownGroups = groupPlan.ExistingGroups.ToDictionary(group => group.Id, StringComparer.OrdinalIgnoreCase);
            var classifications = groupPlan.CarriedClassifications.ToList();
            var groupBatchCount = 0;
            var repairCount = 0;
            Exception resultFailure = null;
            var failurePhase = default(string);
            try {
                foreach (var batch in SemanticGroupClassifier.CreateBatches(groupPlan.DirtyEditGroups)) {
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = await TransformSemanticGroupClassifierAgent.RunAsync(
                        classifierClient,
                        transform,
                        batch,
                        [.. knownGroups.Values],
                        refinementContext,
                        model,
                        reasoningEffort,
                        eventSink,
                        logger,
                        cancellationToken);
                    groupBatchCount++;
                    repairCount += result.RepairCount;
                    foreach (var group in result.NewGroups ?? []) {
                        knownGroups.TryAdd(group.Id, group);
                    }
                    classifications.AddRange(result.Classifications ?? []);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (SemanticGroupClassifierException ex) {
                resultFailure = ex;
                failurePhase = "semantic-groups";
            }
            var reconciledSnapshot = database.LoadSemanticClassification(transform);
            var reconciledGroupPlan = BuildSemanticGroupPlan(database, transform, refinementContext, reconciledSnapshot);
            foreach (var group in reconciledGroupPlan.ExistingGroups) {
                knownGroups.TryAdd(group.Id, group);
            }
            var currentClassifications = ReconcileSemanticClassifications(
                classifications,
                reconciledGroupPlan);
            var acceptedGroups = SelectSemanticGroups(
                knownGroups.Values,
                currentClassifications);
            var missingClassificationCount = Math.Max(
                0,
                reconciledGroupPlan.EditGroups.Count - currentClassifications.Count);
            var hierarchyPlan = TransformSemanticHierarchyPlanner.Build(
                refinementContext is null ? reconciledSnapshot.State : null,
                acceptedGroups,
                currentClassifications,
                reconciledGroupPlan.EditGroups,
                additionalContext: transform.LoadAnalysisContext(refinementContext),
                refinementInstructions: refinementContext?.Instructions);
            var allTargetsTerminal = refinementContext is not null || database.AreAllTargetQueueItemsTerminal(transform);
            var hierarchyClassified = false;
            if (allTargetsTerminal && resultFailure is null && missingClassificationCount == 0) {
                try {
                    if (hierarchyPlan.RequiresClassification) {
                        cancellationToken.ThrowIfCancellationRequested();
                        var result = await TransformSemanticHierarchyClassifierAgent.RunAsync(
                            classifierClient,
                            transform,
                            hierarchyPlan.SemanticGroups,
                            hierarchyPlan.ExistingGroups,
                            refinementContext,
                            model,
                            reasoningEffort,
                            eventSink,
                            logger,
                            cancellationToken);
                        repairCount += result.RepairCount;
                        acceptedGroups = ApplySemanticGroupPlacements(
                            acceptedGroups,
                            result.NewGroups,
                            result.Placements);
                        hierarchyClassified = true;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (SemanticHierarchyClassifierException ex) {
                    resultFailure = ex;
                    failurePhase = "semantic-hierarchy";
                }
            }
            var finalSnapshot = database.LoadSemanticClassification(transform);
            var latestQueueItem = database.LoadSemanticClassificationQueueItem(transform);
            var finalGroupPlan = BuildSemanticGroupPlan(database, transform, refinementContext, finalSnapshot);
            var newerGenerationRequested =
                latestQueueItem.RequestedGeneration > claimedGeneration;
            var inputsChangedDuringHierarchyClassification = !string.Equals(
                reconciledGroupPlan.InputHash,
                finalGroupPlan.InputHash,
                StringComparison.Ordinal);
            if (inputsChangedDuringHierarchyClassification) {
                if (!newerGenerationRequested) {
                    resultFailure ??= new SemanticHierarchyClassifierException(
                        "Semantic inputs changed without requesting a newer classification generation.");
                    failurePhase ??= "freshness";
                }
                currentClassifications = ReconcileSemanticClassifications(
                    classifications,
                    finalGroupPlan);
                acceptedGroups = SelectSemanticGroups(
                    knownGroups.Values.Concat(finalSnapshot.Groups),
                    currentClassifications);
                hierarchyPlan = TransformSemanticHierarchyPlanner.Build(
                    refinementContext is null ? finalSnapshot.State : null,
                    acceptedGroups,
                    currentClassifications,
                    finalGroupPlan.EditGroups,
                    additionalContext: transform.LoadAnalysisContext(refinementContext),
                    refinementInstructions: refinementContext?.Instructions);
                hierarchyClassified = false;
            }
            var missingFinalClassificationCount = Math.Max(
                0,
                finalGroupPlan.EditGroups.Count - currentClassifications.Count);
            var retryableStaleness = IsRetryableSemanticClassificationStaleness(
                claimedGeneration,
                latestQueueItem.RequestedGeneration,
                missingFinalClassificationCount,
                inputsChangedDuringHierarchyClassification);
            const string retryableStalenessReason =
                "Semantic inputs changed while classification was running; a newer generation will classify the remaining current edit groups.";
            var hierarchyComplete = !hierarchyPlan.RequiresClassification || hierarchyClassified;
            var classificationComplete = resultFailure is null
                && missingFinalClassificationCount == 0;
            var isComplete = classificationComplete
                && hierarchyComplete;
            if (!classificationComplete
                && resultFailure is null
                && !retryableStaleness) {
                resultFailure = missingFinalClassificationCount > 0
                    ? new SemanticGroupClassifierException(
                        $"{missingFinalClassificationCount} current edit group(s) were not classified and no newer generation was requested.")
                    : new SemanticHierarchyClassifierException(
                        "The current semantic groups were not organized into a complete hierarchy.");
                failurePhase = "semantic-groups";
            }
            var existingGroupIds = finalSnapshot.Groups
                .Select(group => group.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newGroupCount = acceptedGroups.Count(group => !existingGroupIds.Contains(group.Id));
            var state = new TransformSemanticClassificationState {
                Status = isComplete
                    ? TransformSemanticClassificationState.Completed
                    : TransformSemanticClassificationState.Partial,
                IterationId = transform.QueueState?.IterationId,
                InputHash = finalGroupPlan.InputHash,
                HierarchyInputHash = isComplete
                    ? hierarchyPlan.InputHash
                    : finalSnapshot.State?.HierarchyInputHash,
                EditGroupCount = finalGroupPlan.EditGroups.Count,
                ClassifiedEditGroupCount = currentClassifications.Count,
                SemanticGroupCount = CountActiveSemanticGroups(hierarchyPlan, acceptedGroups),
                Reason = resultFailure?.Message
                    ?? (retryableStaleness
                        ? retryableStalenessReason
                        : isComplete || allTargetsTerminal
                            ? null
                            : "Hierarchy classification is waiting for all target items to become terminal."),
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow
            };
            if (resultFailure is not null) {
                TransformSemanticClassificationEvents.EmitFailed(
                    eventSink,
                    transform,
                    finalGroupPlan,
                    hierarchyPlan,
                    failurePhase,
                    resultFailure);
            }
            else if (retryableStaleness) {
                TransformSemanticClassificationEvents.EmitCompleted(
                    eventSink,
                    transform,
                    finalGroupPlan,
                    hierarchyPlan,
                    currentClassifications,
                    acceptedGroups,
                    newGroupCount,
                    groupBatchCount,
                    hierarchyClassified: false,
                    repairCount,
                    status: TransformSemanticClassificationState.Partial,
                    reason: retryableStalenessReason);
            }
            else {
                TransformSemanticClassificationEvents.EmitCompleted(
                    eventSink,
                    transform,
                    finalGroupPlan,
                    hierarchyPlan,
                    currentClassifications,
                    acceptedGroups,
                    newGroupCount,
                    groupBatchCount,
                    hierarchyClassified,
                    repairCount);
            }
            var completionPreview = latestQueueItem with {
                ClaimedGeneration = null,
                CompletedGeneration = Math.Max(latestQueueItem.CompletedGeneration, claimedGeneration),
                Summary = CreateQueueWorkItemSummary(latestQueueItem, "completed")
            };
            eventSink.Emit(
                TransformEventKinds.Queue.Item.Completed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState.IterationId,
                    QueueItemId = completionPreview.ItemId,
                    QueueAttempt = completionPreview.Attempt,
                    Severity = "info",
                    Status = "completed",
                    Summary = completionPreview.Summary,
                    Attributes = new {
                        itemKind = completionPreview.ItemKind,
                        requestedGeneration = completionPreview.RequestedGeneration,
                        completedGeneration = completionPreview.CompletedGeneration
                    }
                });
            database.UpdateEventInsights(
                transform,
                transform.QueueState?.IterationId ?? 0,
                new TransformEventInsightInterval(
                    TransformEventInsightInterval.ClassificationPhase,
                    classificationStartedAt,
                    DateTimeOffset.UtcNow));
            var previousReviewGeneration = database
                .LoadReviewQueueItem(transform)
                .RequestedGeneration;
            var completedClassification = database.CompleteSemanticClassification(
                transform,
                claim.ItemId,
                HashClaimToken(claim.ClaimToken),
                claimedGeneration,
                latestQueueItem.RequestedGeneration,
                state,
                acceptedGroups,
                currentClassifications);
            try {
                var requestedReview = database.LoadReviewQueueItem(transform);
                if (requestedReview.RequestedGeneration > previousReviewGeneration) {
                    eventSink?.Emit(
                        TransformEventKinds.Queue.Item.Requested,
                        new TransformEventEmitOptions {
                            IterationId = transform.QueueState?.IterationId,
                            QueueItemId = requestedReview.ItemId,
                            QueueAttempt = requestedReview.Attempt,
                            Severity = "info",
                            Status = requestedReview.Status,
                            Summary = CreateQueueWorkItemRequestSummary(requestedReview),
                            Attributes = CreateQueueItemEventAttributes(transform, requestedReview)
                        });
                }
            }
            catch (Exception ex) {
                logger?.LogWarning(ex, "Review was queued, but its request event could not be emitted.");
            }
            return completedClassification;
        }

        /// <summary>
        /// Generates and atomically publishes one claimed review summary.
        /// </summary>
        internal async Task<TransformQueueItemState> RunReviewGenerationAsync(
            Transform transform,
            TransformQueueClaim claim,
            ICopilotSessionHost client,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(claim, nameof(claim));
            var claimedGeneration = claim.Generation
                ?? throw new InvalidDataException("A review queue claim must own a generation.");
            var startedAt = DateTimeOffset.UtcNow;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            transform = database.ExecuteReadSnapshot(() =>
                database.LoadTransformSnapshot(transform.StateDirectory, transform.Id));
            var refinementContext = database.LoadReviewRefinementInputs(transform, claim.IterationId);
            TransformQueueItemState completedItem = null;
            TransformReviewSummaryEvents.EmitStarted(eventSink, transform, claim);
            try {
                var (Review, Findings, Examples) = database.ExecuteReadSnapshot(() => {
                    var editGroups = database.LoadReviewEditGroups(transform);
                    var currentFileDiffs = database.LoadReviewCurrentFileDiffs(
                        transform,
                        includePatchContent: true);
                    var review = BuildCurrentTransformReviewIndex(
                        transform,
                        database,
                        editGroups,
                        currentFileDiffs);
                    var findings = CreateTransformReviewFindingTree(
                        transform,
                        review.LastEventSequence,
                        LoadTransformReviewValidationFindings(
                            database,
                            transform,
                            validationId: null,
                            targetIds: null)) with {
                                SourceIterationId = review.SourceIterationId
                            };
                    var examples = TransformSemanticGroupPlanner.BuildRepresentativeExamples(
                        editGroups,
                        currentFileDiffs);
                    return (Review: review, Findings: findings, Examples: examples);
                });
                var summary = await TransformReviewSummaryAgent.RunAsync(
                    client,
                    transform,
                    Review,
                    Findings,
                    Examples,
                    refinementContext,
                    includeTargetCounts: !UsesImplicitTarget(transform),
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    cancellationToken);
                summary = summary with {
                    SourceIterationId = claim.IterationId,
                    ReviewRevision = Review.ReviewRevision,
                    FindingsRevision = Findings.FindingsRevision
                };
                completedItem = database.CompleteReview(
                    transform,
                    claim.ItemId,
                    HashClaimToken(claim.ClaimToken),
                    claimedGeneration,
                    expectedRequestedGeneration: claimedGeneration,
                    summary: summary);
                eventSink?.Emit(
                    TransformEventKinds.Queue.Item.Completed,
                    new TransformEventEmitOptions {
                        IterationId = transform.QueueState?.IterationId,
                        QueueItemId = completedItem.ItemId,
                        QueueAttempt = completedItem.Attempt,
                        Severity = "info",
                        Status = "completed",
                        Summary = completedItem.Summary,
                        Attributes = CreateQueueItemEventAttributes(transform, completedItem)
                    });
                TransformReviewSummaryEvents.EmitCompleted(
                    eventSink,
                    transform,
                    claim,
                    summary);
                return completedItem;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested
                || database.LoadCancellation(transform, claim) is not null) {
                throw;
            }
            catch (Exception ex) {
                if (completedItem?.Status is TransformQueueItemStatus.Done) {
                    logger?.LogWarning(ex, "Review summary committed, but the local completion event could not be saved.");
                    return completedItem;
                }
                TransformReviewSummaryEvents.EmitFailed(eventSink, transform, claim, ex);
                throw;
            }
            finally {
                try {
                    database.UpdateEventInsights(
                        transform,
                        transform.QueueState?.IterationId ?? claim.IterationId,
                        new TransformEventInsightInterval(
                            TransformEventInsightInterval.ReviewPhase,
                            startedAt,
                            DateTimeOffset.UtcNow));
                }
                catch (Exception ex) when (completedItem?.Status is TransformQueueItemStatus.Done) {
                    logger?.LogWarning(ex, "Review summary committed, but review phase timing could not be recorded.");
                }
            }
        }

        /// <summary>
        /// Returns whether incomplete current results are safely superseded by durable newer work.
        /// </summary>
        internal static bool IsRetryableSemanticClassificationStaleness(
            int claimedGeneration,
            int requestedGeneration,
            int missingClassificationCount,
            bool inputsChanged) =>
            requestedGeneration > claimedGeneration
            && (missingClassificationCount > 0 || inputsChanged);

        /// <summary>
        /// Builds the current semantic plan from one consistent set of persisted transform projections.
        /// </summary>
        private static TransformSemanticGroupPlan BuildSemanticGroupPlan(
            TransformDatabase database,
            Transform transform,
            TransformReviewRefinementContext refinementContext,
            TransformSemanticClassificationSnapshot previous = null)
        {
            var correlation = database.LoadReviewCorrelationReport(transform);
            var includedTargetIds = database.LoadReviewTargetIds(transform);
            var snapshots = database.LoadTargetExecutionSnapshots(
                transform,
                includedTargetIds);
            var assessments = transform.Targets
                .Where(target => includedTargetIds.Contains(target.Id))
                .Select(target => database.LoadLatestEvidenceAssessment(transform, target.Id))
                .Where(assessment => assessment is not null)
                .ToList();
            var plan = TransformSemanticGroupPlanner.Build(
                transform,
                database.LoadReviewEditGroups(transform),
                correlation,
                [.. snapshots.SelectMany(snapshot => snapshot.CurrentFileDiffs ?? [])],
                TransformSemanticGroupPlanner.BuildEvidenceSummaries(correlation, snapshots, assessments),
                refinementContext is null ? previous ?? database.LoadSemanticClassification(transform) : refinementContext.Grouping,
                refinementContext: refinementContext);
            return refinementContext is null ? plan : plan with {
                DirtyEditGroups = plan.EditGroups,
                CarriedClassifications = []
            };
        }

        /// <summary>
        /// Keeps only classifications whose content hashes match the latest edit-group inputs.
        /// </summary>
        private static IReadOnlyList<SemanticClassification> ReconcileSemanticClassifications(
            IEnumerable<SemanticClassification> classifications,
            TransformSemanticGroupPlan plan)
        {
            var inputs = (plan?.EditGroups ?? [])
                .ToDictionary(group => group.EditGroupId, StringComparer.Ordinal);
            return [.. (classifications ?? [])
                .Concat(plan?.CarriedClassifications ?? [])
                .Where(classification => classification is not null
                    && inputs.TryGetValue(classification.EditGroupId, out var input)
                    && string.Equals(classification.InputHash, input.InputHash, StringComparison.Ordinal))
                .DistinctBy(classification => classification.EditGroupId)
                .OrderBy(classification => classification.EditGroupId, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Retains persisted groups and newly proposed groups referenced by current classifications.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> SelectSemanticGroups(
            IEnumerable<SemanticGroup> candidates,
            IReadOnlyList<SemanticClassification> classifications)
        {
            var byId = (candidates ?? [])
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .GroupBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var referencedIds = (classifications ?? [])
                .Where(classification => classification is not null)
                .Select(classification => classification.SemanticGroupId)
                .Where(groupId => !string.IsNullOrWhiteSpace(groupId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var groupId in referencedIds.ToList()) {
                if (byId.TryGetValue(groupId, out var group)
                    && !string.IsNullOrWhiteSpace(group.ParentId)) {
                    referencedIds.Add(group.ParentId);
                }
            }
            return [.. byId.Values
                .Where(group => referencedIds.Contains(group.Id))
                .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Id, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Applies one complete hierarchy classifier result to active leaf groups.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> ApplySemanticGroupPlacements(
            IReadOnlyList<SemanticGroup> groups,
            IReadOnlyList<SemanticGroup> newParentGroups,
            IReadOnlyList<SemanticGroupPlacement> placements)
        {
            var byId = (groups ?? [])
                .Concat(newParentGroups ?? [])
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .GroupBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var placement in placements ?? []) {
                if (placement is null
                    || !byId.TryGetValue(placement.SemanticGroupId, out var group)) {
                    throw new InvalidDataException(
                        $"Semantic group placement references unknown group `{placement?.SemanticGroupId}`.");
                }
                if (!string.IsNullOrWhiteSpace(placement.ParentId)) {
                    if (!byId.TryGetValue(placement.ParentId, out var parent)) {
                        throw new InvalidDataException(
                            $"Semantic group `{placement.SemanticGroupId}` references unknown parent `{placement.ParentId}`.");
                    }
                    if (!string.IsNullOrWhiteSpace(parent.ParentId)) {
                        throw new InvalidDataException(
                            $"Semantic group `{placement.SemanticGroupId}` cannot use nested parent `{placement.ParentId}` in this phase.");
                    }
                }
                byId[group.Id] = group with {
                    ParentId = placement.ParentId
                };
            }
            return [.. byId.Values
                .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Id, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Counts active leaf groups and their distinct active parents.
        /// </summary>
        private static int CountActiveSemanticGroups(
            TransformSemanticHierarchyPlan plan,
            IReadOnlyList<SemanticGroup> groups)
        {
            var byId = (groups ?? [])
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .ToDictionary(group => group.Id, StringComparer.Ordinal);
            var active = (plan?.SemanticGroups ?? [])
                .Select(group => group.SemanticGroupId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var leafId in active.ToList()) {
                if (byId.TryGetValue(leafId, out var leaf)
                    && !string.IsNullOrWhiteSpace(leaf.ParentId)) {
                    active.Add(leaf.ParentId);
                }
            }
            return active.Count;
        }

        /// <summary>
        /// Alternates execution-agent passes with decision proposals until the target reaches a terminal decision.
        /// </summary>
        internal static async Task RunTargetAgentLoopAsync(
            TransformTarget target,
            ICopilotSessionHost client,
            bool resume = false,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            TransformDecisionAgent.ExecutionDecisionOptions decisionOptions = null,
            CopilotSessionCapabilities capabilities = null,
            Action<string> onActivityChanged = null,
            Action<AgentPolicyEvent> onPolicyEvent = null,
            string patternScope = null,
            Action<TransformTarget> onPassCompleted = null,
            Action<TransformTarget, ExecutionDecisionKind, string, IReadOnlyList<string>> onDecisionKind = null,
            Action onClassificationRequested = null,
            string queueItemId = null,
            int? queueAttempt = null,
            TransformQueueClaim queueClaim = null,
            TransformEventSink eventSink = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            bool runPass = true;
            string agentContext = resume ? BuildTargetResumeContext(target) : null;
            var iterationStartPassCount = LoadTargetExecutionSnapshot(target.Root, target).State.CompletedPassCount;
            while (true) {
                cancellationToken.ThrowIfCancellationRequested();
                string executionFailure = null;
                TransformExecutionAgent.TargetPassOutcome agentOutcome = null;
                if (runPass) {
                    var executionStartedAt = DateTimeOffset.UtcNow;
                    var nextPass = LoadTargetExecutionSnapshot(target.Root, target).State.CompletedPassCount + 1;
                    var passContext = new TransformExecutionAgent.TargetPassExecutionContext(
                        Pass: nextPass,
                        Focus: agentContext,
                        PatternScope: patternScope);
                    agentOutcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                        client: client,
                        target: target,
                        passContext: passContext,
                        model: model,
                        reasoningEffort: reasoningEffort,
                        capabilities: capabilities,
                        queueItemId: queueItemId,
                        queueAttempt: queueAttempt,
                        queueClaim: queueClaim,
                        onActivityChanged: onActivityChanged,
                        onPolicyEvent: onPolicyEvent,
                        eventSink: eventSink,
                        logger: logger,
                        cancellationToken: cancellationToken);
                    TransformExecutionAgent.CompleteTargetPass(target, agentOutcome, queueClaim);
                    if (agentOutcome.Status is TransformExecutionAgent.TargetPassStatus.Failed) {
                        executionFailure = agentOutcome.Summary;
                    }
                    onPassCompleted?.Invoke(target);
                    TransformDatabase.Open(target.Root.DatabaseFilePath).UpdateEventInsights(
                        target.Root,
                        target.Root.QueueState?.IterationId ?? 0,
                        new TransformEventInsightInterval(
                            TransformEventInsightInterval.ExecutionPhase,
                            executionStartedAt,
                            DateTimeOffset.UtcNow));
                }
                var decisionPass = LoadTargetExecutionSnapshot(target.Root, target).State.CompletedPassCount;
                EmitDecisionStarted(eventSink, target, queueItemId, queueAttempt, decisionPass, patternScope);
                var classificationStartedAt = DateTimeOffset.UtcNow;
                TransformClassificationCorrelationSummary classificationSummary;
                var reviewMetrics = new TransformReviewPassMetrics();
                var patternReviewBudgetState = new TransformReviewBatchBudgetState(80, 20, 200, 20);
                TransformEvidenceAssessment evidenceAssessment;
                try {
                    var classificationDatabase = TransformDatabase.Open(target.Root.DatabaseFilePath);
                    classificationSummary = classificationDatabase.MaterializeTargetEditGroups(
                        target.Root,
                        target,
                        claim: queueClaim);
                    evidenceAssessment = TransformEvidenceAssessmentEngine.RunDecisionEvidenceAssessment(
                        target,
                        eventSink: eventSink,
                        queueItemId: queueItemId,
                        queueAttempt: queueAttempt,
                        pass: decisionPass,
                        patternScope: patternScope,
                        maxPatternReviewRequirementsPerRequest: patternReviewBudgetState.MaxItemsPerPacket);
                    EmitMechanicalClassificationCompleted(eventSink, target, classificationSummary, "completed", queueItemId, queueAttempt, decisionPass);
                    classificationDatabase.UpdateEventInsights(
                        target.Root,
                        target.Root.QueueState?.IterationId ?? 0,
                        new TransformEventInsightInterval(
                            TransformEventInsightInterval.ClassificationPhase,
                            classificationStartedAt,
                            DateTimeOffset.UtcNow));
                }
                catch (Exception ex) {
                    EmitMechanicalClassificationCompleted(eventSink, target, null, "failed", queueItemId, queueAttempt, decisionPass, ex);
                    throw;
                }
                if (executionFailure is not null) {
                    throw new InvalidOperationException(executionFailure);
                }
                TransformDecisionAgent.ExecutionDecisionResult acceptedDecision;
                TransformDecisionAgent.ExecutionDecisionPackage decisionPackage = null;
                string decisionStage = "prepare";
                try {
                    var reviewStartedAt = DateTimeOffset.UtcNow;
                    onActivityChanged?.Invoke("Reviewing changes");
                    evidenceAssessment = await RunPatternReviewEvidenceAsync(
                        target,
                        client,
                        evidenceAssessment,
                        patternReviewBudgetState,
                        model,
                        reasoningEffort,
                        onActivityChanged,
                        onPolicyEvent,
                        queueItemId,
                        queueAttempt,
                        decisionPass,
                        eventSink,
                        reviewMetrics,
                        logger,
                        cancellationToken);
                    var issueEvidence = await RunIssueReviewEvidenceAsync(
                        target,
                        client,
                        model,
                        reasoningEffort,
                        onActivityChanged,
                        onPolicyEvent,
                        queueItemId,
                        queueAttempt,
                        decisionPass,
                        eventSink,
                        reviewMetrics,
                        logger,
                        cancellationToken);
                    TransformDatabase.Open(target.Root.DatabaseFilePath).UpdateEventInsights(
                        target.Root,
                        target.Root.QueueState?.IterationId ?? 0,
                        new TransformEventInsightInterval(
                            TransformEventInsightInterval.ReviewPhase,
                            reviewStartedAt,
                            DateTimeOffset.UtcNow));
                    var requestedClassification = TransformDatabase.Open(target.Root.DatabaseFilePath)
                        .RequestSemanticClassification(target.Root, queueClaim);
                    onClassificationRequested?.Invoke();
                    eventSink?.Emit(
                        TransformEventKinds.Queue.Item.Requested,
                        new TransformEventEmitOptions {
                            IterationId = target.Root.QueueState?.IterationId,
                            QueueItemId = requestedClassification.ItemId,
                            Severity = "info",
                            Status = requestedClassification.Status,
                            Summary = CreateQueueWorkItemRequestSummary(requestedClassification),
                            Attributes = CreateQueueItemEventAttributes(target.Root, requestedClassification)
                        });
                    onActivityChanged?.Invoke("Deciding next step");
                    decisionPackage = TransformDecisionAgent.BuildExecutionDecisionPackage(
                        target,
                        executionOutcome: agentOutcome,
                        evidenceAssessment: evidenceAssessment,
                        patternScope: patternScope,
                        decisionOptions: decisionOptions,
                        iterationStartPassCount: iterationStartPassCount);
                    TransformDatabase.Open(target.Root.DatabaseFilePath)
                        .MarkCurrentFileDiffOverlaysReady(target.Root, target, queueClaim);
                    EmitReviewCompleted(
                        eventSink,
                        target,
                        classificationSummary,
                        evidenceAssessment,
                        issueEvidence,
                        reviewMetrics,
                        final: decisionPackage.DecisionEnvelope?.AllowedDecisions.Contains(ExecutionDecisionKind.Resume) != true,
                        queueItemId,
                        queueAttempt,
                        decisionPass);
                    EmitDecisionEvidence(eventSink, target, queueItemId, queueAttempt, decisionPass, decisionPackage);
                    EmitDecisionEvaluated(eventSink, target, queueItemId, queueAttempt, decisionPass, decisionPackage.DecisionEnvelope);
                    decisionStage = "evaluate";
                    if (decisionPackage.DecisionEnvelope?.AllowedDecisions.Count == 1) {
                        acceptedDecision = AcceptExecutionDecision(
                            decisionPackage,
                            CreateSingletonDecisionProposal(decisionPackage.DecisionEnvelope));
                    }
                    else {
                        var proposedDecision = await TransformDecisionAgent.ProposeExecutionDecisionAsync(
                            client,
                            target,
                            decisionPackage,
                            pass: decisionPass,
                            model: model,
                            reasoningEffort: reasoningEffort,
                            onActivityChanged: onActivityChanged,
                            onPolicyEvent: onPolicyEvent,
                            eventSink: eventSink,
                            logger: logger,
                            cancellationToken: cancellationToken);
                        EmitDecisionProposed(eventSink, target, queueItemId, queueAttempt, decisionPass, proposedDecision, decisionPackage.DecisionEnvelope);
                        acceptedDecision = AcceptExecutionDecision(decisionPackage, proposedDecision);
                        if (acceptedDecision.Decision != proposedDecision.Decision
                            || !string.Equals(acceptedDecision.Reason, proposedDecision.Reason, StringComparison.Ordinal)
                            || !acceptedDecision.Tags.SequenceEqual(proposedDecision.Tags ?? [], StringComparer.OrdinalIgnoreCase)) {
                            EmitDecisionConstrained(
                                eventSink,
                                target,
                                queueItemId,
                                queueAttempt,
                                decisionPass,
                                proposedDecision,
                                acceptedDecision,
                                decisionPackage.DecisionEnvelope);
                        }
                    }
                    decisionStage = "persist";
                    TransformDatabase.Open(target.Root.DatabaseFilePath).SetDecisionKind(
                        target.Root,
                        target,
                        new TargetExecutionDecisionUpdate {
                            Claim = queueClaim,
                            Decision = acceptedDecision.Decision,
                            Reason = acceptedDecision.Reason,
                            Tags = acceptedDecision.Tags,
                            DecisionProgressSignature = decisionPackage.DecisionEnvelope?.ProgressSignature,
                            NoProgressPassCount = decisionPackage.DecisionEnvelope?.NoProgressCount,
                            DecisionProgressBlockers = decisionPackage.DecisionEnvelope?.ProgressBlockers ?? []
                        });
                }
                catch (Exception ex) {
                    EmitDecisionFailed(eventSink, target, queueItemId, queueAttempt, decisionPass, decisionStage, ex);
                    throw;
                }
                onDecisionKind?.Invoke(
                    target,
                    acceptedDecision.Decision,
                    acceptedDecision.Reason,
                    acceptedDecision.Tags);
                switch (acceptedDecision.Decision) {
                case ExecutionDecisionKind.Resume:
                    onActivityChanged?.Invoke("Preparing next pass");
                    agentContext = acceptedDecision.Reason;
                    runPass = true;
                    continue;
                case ExecutionDecisionKind.Blocked:
                    return;
                case ExecutionDecisionKind.Done:
                    return;
                case ExecutionDecisionKind.Failed:
                    throw new InvalidOperationException(acceptedDecision.Reason);
                default:
                    throw new InvalidOperationException($"Unsupported decision `{acceptedDecision.Decision}`.");
                }
            }
        }

        /// <summary>
        /// Builds execution-agent context for a resumed target from the last decision.
        /// </summary>
        private static string BuildTargetResumeContext(TransformTarget target) =>
            LoadTargetExecutionSnapshot(target.Root, target).State.DecisionOutcome.TrimToNull();

        /// <summary>
        /// Emits a persisted pass completion event from the current target snapshot.
        /// </summary>
        private static void EmitTargetPassCompleted(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int attempt)
        {
            var snapshot = LoadTargetExecutionSnapshot(target.Root, target);
            eventSink?.Emit(
                TransformEventKinds.Target.Pass.Completed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = snapshot.State.CompletedPassCount,
                    Status = "completed",
                    Summary = $"Target `{target.Id}` pass {snapshot.State.CompletedPassCount} completed",
                    Content = snapshot.State.LastPassSummary
                });
        }

        /// <summary>
        /// Applies deterministic decision-envelope constraints to one LLM proposal.
        /// </summary>
        internal static TransformDecisionAgent.ExecutionDecisionResult AcceptExecutionDecision(
            TransformDecisionAgent.ExecutionDecisionPackage decisionPackage,
            TransformDecisionAgent.ExecutionDecisionProposal proposedDecision)
        {
            ArgumentNullException.ThrowIfNull(decisionPackage, nameof(decisionPackage));
            ArgumentNullException.ThrowIfNull(proposedDecision, nameof(proposedDecision));
            var envelope = decisionPackage.DecisionEnvelope;
            if (envelope is null) {
                return NormalizeDecisionProposal(proposedDecision);
            }
            var normalized = NormalizeDecisionProposal(proposedDecision);
            if (envelope.AllowedDecisions.Contains(normalized.Decision)) {
                return EnsureDecisionTags(normalized, envelope);
            }
            if (envelope.AllowedDecisions.Contains(ExecutionDecisionKind.Failed)) {
                return EnsureDecisionTags(new TransformDecisionAgent.ExecutionDecisionResult {
                    Decision = ExecutionDecisionKind.Failed,
                    Reason = BuildConstraintReason(normalized, "Decision envelope forced Failed because execution cannot continue safely."),
                    Tags = envelope.SuggestedIssueTags
                }, envelope);
            }
            if (envelope.AllowedDecisions.Contains(ExecutionDecisionKind.Done)) {
                return new TransformDecisionAgent.ExecutionDecisionResult {
                    Decision = ExecutionDecisionKind.Done,
                    Reason = BuildConstraintReason(normalized, "Deterministic evidence is clean, so the decision is Done."),
                    Tags = []
                };
            }
            if (envelope.AllowedDecisions.Contains(ExecutionDecisionKind.Resume)) {
                return EnsureDecisionTags(new TransformDecisionAgent.ExecutionDecisionResult {
                    Decision = ExecutionDecisionKind.Resume,
                    Reason = BuildConstraintReason(normalized, "Deterministic retryable work remains, so execution can resume."),
                    Tags = normalized.Tags.Count > 0 ? normalized.Tags : envelope.SuggestedIssueTags
                }, envelope);
            }
            return EnsureDecisionTags(new TransformDecisionAgent.ExecutionDecisionResult {
                Decision = ExecutionDecisionKind.Blocked,
                Reason = BuildConstraintReason(normalized, "Decision envelope requires review because autonomous resume is not allowed."),
                Tags = envelope.SuggestedIssueTags
            }, envelope);
        }

        /// <summary>
        /// Builds the deterministic reason for a singleton Blocked decision.
        /// </summary>
        private static string CreateBlockedDecisionReason(TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            var nonRetryable = envelope?.NonRetryableReasons?.Select(reason => reason.Summary).Where(summary => !string.IsNullOrWhiteSpace(summary)).ToList() ?? [];
            if (nonRetryable.Count > 0) {
                return string.Join(" ", nonRetryable);
            }
            var hardBlockers = envelope?.HardBlockers?.Select(reason => reason.Summary).Where(summary => !string.IsNullOrWhiteSpace(summary)).Take(3).ToList() ?? [];
            return hardBlockers.Count > 0
                ? $"Needs review: {string.Join(" ", hardBlockers)}"
                : "Needs review: autonomous resume is not allowed.";
        }

        /// <summary>
        /// Creates the deterministic proposal for an envelope with exactly one allowed decision.
        /// </summary>
        internal static TransformDecisionAgent.ExecutionDecisionProposal CreateSingletonDecisionProposal(
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            ArgumentNullException.ThrowIfNull(envelope, nameof(envelope));
            if (envelope.AllowedDecisions.Count != 1) {
                throw new InvalidOperationException("A singleton decision proposal requires exactly one allowed decision.");
            }
            var decision = envelope.AllowedDecisions[0];
            return new TransformDecisionAgent.ExecutionDecisionProposal {
                Decision = decision,
                Reason = decision switch {
                    ExecutionDecisionKind.Done => "All required checks passed, so the target is complete. Review any resulting changes.",
                    ExecutionDecisionKind.Blocked => CreateBlockedDecisionReason(envelope),
                    ExecutionDecisionKind.Failed => "Execution cannot continue safely because the current state is invalid.",
                    ExecutionDecisionKind.Resume => "Additional work remains. Continue the transformation.",
                    _ => throw new InvalidOperationException($"Unsupported singleton decision `{decision}`.")
                },
                Tags = decision is ExecutionDecisionKind.Done
                    ? []
                    : envelope.SuggestedIssueTags
            };
        }

        /// <summary>
        /// Normalizes decision proposal text and tags.
        /// </summary>
        private static TransformDecisionAgent.ExecutionDecisionResult NormalizeDecisionProposal(
            TransformDecisionAgent.ExecutionDecisionProposal proposal) =>
            new() {
                Decision = proposal.Decision,
                Reason = proposal.Reason.TrimToNull() ?? $"Decision outcome: {proposal.Decision}.",
                Tags = StringUtils.ToKebabCase(proposal.Tags)
            };

        /// <summary>
        /// Ensures non-Done terminal decisions have at least one grouped issue tag.
        /// </summary>
        private static TransformDecisionAgent.ExecutionDecisionResult EnsureDecisionTags(
            TransformDecisionAgent.ExecutionDecisionResult decision,
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            if (decision.Decision is ExecutionDecisionKind.Done) {
                return decision with {
                    Tags = []
                };
            }
            if (decision.Decision is ExecutionDecisionKind.Blocked or ExecutionDecisionKind.Failed
                && (decision.Tags is null || decision.Tags.Count == 0)) {
                var fallbackTags = envelope.SuggestedIssueTags.Count > 0
                    ? envelope.SuggestedIssueTags
                    : [decision.Decision is ExecutionDecisionKind.Failed ? "execution-fault" : "needs-review"];
                return decision with {
                    Tags = StringUtils.ToKebabCase(fallbackTags)
                };
            }
            return decision with {
                Tags = StringUtils.ToKebabCase(decision.Tags)
            };
        }

        /// <summary>
        /// Builds a concise constraint reason while preserving the proposal rationale.
        /// </summary>
        private static string BuildConstraintReason(
            TransformDecisionAgent.ExecutionDecisionResult proposedDecision,
            string constraintReason)
        {
            var proposedReason = proposedDecision.Reason.TrimToNull();
            if (proposedReason is null) {
                return constraintReason;
            }
            return $"{constraintReason} Proposal requested {proposedDecision.Decision}: {proposedReason}";
        }

        /// <summary>
        /// Emits a persisted decision envelope evaluation event.
        /// </summary>
        internal static void EmitDecisionEvaluated(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            if (envelope is null) {
                return;
            }
            eventSink?.Emit(
                TransformEventKinds.Decision.Evaluated,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "evaluated",
                    Severity = "debug",
                    Summary = $"Decision envelope allows {string.Join(", ", envelope.AllowedDecisions)}.",
                    Attributes = new Dictionary<string, object> {
                        ["allowedDecisions"] = envelope.AllowedDecisions.Select(decision => decision.ToString()).ToList(),
                        ["hardBlockerCount"] = envelope.HardBlockers.Count,
                        ["retryableReasonCount"] = envelope.RetryableReasons.Count,
                        ["nonRetryableReasonCount"] = envelope.NonRetryableReasons.Count,
                        ["semanticProgressSignature"] = envelope.ProgressSignature ?? "none",
                        ["noProgressCount"] = envelope.NoProgressCount,
                        ["noProgressLimit"] = envelope.NoProgressLimit,
                        ["staleBlockerCount"] = envelope.StaleProgressBlockers.Count,
                        ["maxStaleBlockerCount"] = envelope.MaxStaleBlockerCount,
                        ["staleBlockerLimit"] = envelope.StaleBlockerLimit,
                        ["progressBlockers"] = FormatDecisionProgressBlockers(envelope.ProgressBlockers),
                        ["staleBlockers"] = FormatDecisionProgressBlockers(envelope.StaleProgressBlockers),
                        ["iterationPassCount"] = envelope.IterationPassCount,
                        ["passLimit"] = envelope.PassLimit,
                        ["suggestedTags"] = envelope.SuggestedIssueTags
                    }
                });
        }

        /// <summary>
        /// Formats semantic progress blockers for compact event payloads.
        /// </summary>
        private static IReadOnlyList<Dictionary<string, object>> FormatDecisionProgressBlockers(
            IReadOnlyList<TargetDecisionProgressBlocker> blockers) =>
            [.. (blockers ?? [])
                .OrderByDescending(blocker => blocker.StaleCount)
                .ThenBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .Select(blocker => new Dictionary<string, object> {
                    ["key"] = blocker.Key,
                    ["code"] = blocker.Code,
                    ["score"] = blocker.Score,
                    ["staleCount"] = blocker.StaleCount,
                    ["issueTag"] = blocker.IssueTag ?? "none"
                })];

        /// <summary>
        /// Emits a persisted decision proposal event.
        /// </summary>
        internal static void EmitDecisionProposed(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            TransformDecisionAgent.ExecutionDecisionProposal proposedDecision,
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Proposed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Decision = proposedDecision.Decision.ToString(),
                    Status = "proposed",
                    Severity = "debug",
                    Summary = $"Decision proposal is {proposedDecision.Decision}.",
                    Reason = proposedDecision.Reason,
                    Attributes = new Dictionary<string, object> {
                        ["proposedDecision"] = proposedDecision.Decision.ToString(),
                        ["allowedDecisions"] = envelope?.AllowedDecisions.Select(decision => decision.ToString()).ToList() ?? [],
                        ["tags"] = proposedDecision.Tags
                    }
                });
        }

        /// <summary>
        /// Emits a persisted decision constraint event.
        /// </summary>
        internal static void EmitDecisionConstrained(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            TransformDecisionAgent.ExecutionDecisionProposal proposedDecision,
            TransformDecisionAgent.ExecutionDecisionResult acceptedDecision,
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Constrained,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Decision = acceptedDecision.Decision.ToString(),
                    Status = "constrained",
                    Severity = "warning",
                    Summary = $"Decision envelope constrained {proposedDecision.Decision} to {acceptedDecision.Decision}.",
                    Reason = acceptedDecision.Reason,
                    Attributes = new Dictionary<string, object> {
                        ["proposedDecision"] = proposedDecision.Decision.ToString(),
                        ["acceptedDecision"] = acceptedDecision.Decision.ToString(),
                        ["allowedDecisions"] = envelope?.AllowedDecisions.Select(decision => decision.ToString()).ToList() ?? [],
                        ["semanticProgressSignature"] = envelope?.ProgressSignature ?? "none",
                        ["noProgressCount"] = envelope?.NoProgressCount ?? 0,
                        ["noProgressLimit"] = envelope?.NoProgressLimit ?? 0,
                        ["staleBlockerCount"] = envelope?.StaleProgressBlockers.Count ?? 0,
                        ["maxStaleBlockerCount"] = envelope?.MaxStaleBlockerCount ?? 0,
                        ["staleBlockerLimit"] = envelope?.StaleBlockerLimit ?? 0,
                        ["progressBlockers"] = FormatDecisionProgressBlockers(envelope?.ProgressBlockers),
                        ["staleBlockers"] = FormatDecisionProgressBlockers(envelope?.StaleProgressBlockers),
                        ["iterationPassCount"] = envelope?.IterationPassCount ?? 0,
                        ["passLimit"] = envelope?.PassLimit ?? 0,
                        ["tags"] = acceptedDecision.Tags
                    }
                });
        }

        /// <summary>
        /// Emits a persisted decision started event.
        /// </summary>
        internal static void EmitDecisionStarted(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            string patternScope)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Started,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "started",
                    Severity = "debug",
                    Summary = "Decision evaluation started.",
                    Attributes = new Dictionary<string, object> {
                        ["patternScope"] = patternScope.TrimToNull() ?? "all"
                    }
                });
        }

        /// <summary>
        /// Emits a persisted decision evidence event.
        /// </summary>
        internal static void EmitDecisionEvidence(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            TransformDecisionAgent.ExecutionDecisionPackage decisionPackage)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Evidence,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "evidence",
                    Severity = "debug",
                    Summary = "Decision evidence collected.",
                    Attributes = new Dictionary<string, object> {
                        ["completedPassCount"] = decisionPackage.CompletedPassCount,
                        ["changedFiles"] = decisionPackage.ChangedFiles,
                        ["failedValidationCount"] = decisionPackage.FailedValidationCount,
                        ["requiredValidationCount"] = decisionPackage.RequiredValidationCount,
                        ["currentValidationCount"] = decisionPackage.CurrentValidationCount,
                        ["isValidationStale"] = decisionPackage.IsValidationStale,
                        ["evidenceAssessmentId"] = decisionPackage.EvidenceAssessmentId ?? "none",
                        ["requirementSetId"] = decisionPackage.RequirementSetId ?? "none",
                        ["evidenceStateResolvedCount"] = decisionPackage.EvidenceAssessmentResolvedCount,
                        ["evidenceStateUnresolvedCount"] = decisionPackage.EvidenceAssessmentUnresolvedCount,
                        ["evidenceStateUnverifiedCount"] = decisionPackage.EvidenceAssessmentUnverifiedCount,
                        ["evidenceAssessmentRejectedClaimCount"] = decisionPackage.EvidenceAssessmentRejectedClaimCount,
                        ["iterationPassCount"] = decisionPackage.IterationPassCount,
                        ["patternResolvedCount"] = decisionPackage.PatternResolvedCount,
                        ["patternUnresolvedCount"] = decisionPackage.PatternUnresolvedCount,
                        ["patternUnverifiedCount"] = decisionPackage.PatternUnverifiedCount,
                        ["allowedDecisions"] = decisionPackage.DecisionEnvelope?.AllowedDecisions.Select(decision => decision.ToString()).ToList() ?? [],
                        ["noProgressCount"] = decisionPackage.DecisionEnvelope?.NoProgressCount ?? 0,
                        ["noProgressLimit"] = decisionPackage.DecisionEnvelope?.NoProgressLimit ?? Settings.DefaultTransformNoProgressLimit,
                        ["passLimit"] = decisionPackage.DecisionEnvelope?.PassLimit ?? Settings.DefaultTransformPassLimit,
                        ["decisionTagCount"] = decisionPackage.DecisionTags.Count,
                        ["patternScope"] = decisionPackage.PatternScope ?? "all"
                    }
                });
        }

        /// <summary>
        /// Emits a persisted decision event.
        /// </summary>
        internal static void EmitDecisionKind(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            ExecutionDecisionKind decision,
            string reason,
            IReadOnlyList<string> tags = null)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Decided,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Decision = decision.ToString(),
                    Status = decision.ToString(),
                    Severity = "info",
                    Summary = reason.TrimToNull() ?? $"Decision outcome: {decision}.",
                    Reason = reason,
                    Attributes = new Dictionary<string, object> {
                        ["decisionTagCount"] = tags?.Count ?? 0,
                        ["tags"] = tags ?? []
                    }
                });
        }

        /// <summary>
        /// Emits a persisted decision failure event.
        /// </summary>
        internal static void EmitDecisionFailed(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            int pass,
            string stage,
            Exception exception)
        {
            eventSink?.Emit(
                TransformEventKinds.Decision.Failed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "failed",
                    Severity = "error",
                    Summary = "Decision evaluation failed.",
                    Reason = exception?.Message,
                    Attributes = new Dictionary<string, object> {
                        ["stage"] = stage.TrimToNull() ?? "unknown",
                        ["exceptionType"] = exception?.GetType().Name ?? "Exception"
                    }
                });
        }

        /// <summary>
        /// Emits the latest activity reported by the transform execution agent.
        /// </summary>
        private static void EmitTargetActivityChanged(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int attempt,
            string activity)
        {
            activity = activity.TrimToNull();
            if (activity is null) {
                return;
            }
            eventSink?.Emit(
                TransformEventKinds.Agent.ActivityChanged,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Summary = activity,
                    Attributes = new Dictionary<string, int> {
                        ["activityLength"] = activity.Length
                    }
                });
        }

        /// <summary>
        /// Emits a policy-hook observability event without changing hook behavior.
        /// </summary>
        private static void EmitAgentPolicyEvent(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int? attempt,
            AgentPolicyEvent policyEvent)
        {
            if (policyEvent is null || string.IsNullOrWhiteSpace(policyEvent.Kind)) {
                return;
            }
            var attributes = new Dictionary<string, object>();
            if (!string.IsNullOrWhiteSpace(policyEvent.ToolName)) {
                attributes["toolName"] = policyEvent.ToolName;
            }
            if (policyEvent.RemovedCount > 0) {
                attributes["removed"] = policyEvent.RemovedCount;
            }
            if (policyEvent.RemainingCount > 0) {
                attributes["remaining"] = policyEvent.RemainingCount;
            }
            if (policyEvent.RemovedPaths?.Count > 0) {
                attributes["removedPaths"] = policyEvent.RemovedPaths;
            }
            eventSink?.Emit(
                policyEvent.Kind,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Severity = policyEvent.Kind.StartsWith(TransformEventKinds.Agent.Policy.Prefix, StringComparison.Ordinal) ? "warning" : "info",
                    Summary = AgentPolicyEventSummary(policyEvent),
                    Reason = policyEvent.Reason,
                    Attributes = attributes
                });
        }

        /// <summary>
        /// Generates a summary of the agent policy event.
        /// </summary>
        private static string AgentPolicyEventSummary(AgentPolicyEvent policyEvent)
        {
            if (policyEvent.Kind is TransformEventKinds.Agent.Policy.Filtered) {
                var toolName = policyEvent.ToolName.TrimToNull() ?? "Tool";
                return $"Filtered `{toolName}` output.";
            }
            return string.IsNullOrWhiteSpace(policyEvent.ToolName)
                ? policyEvent.Kind
                : $"{policyEvent.ToolName}: {policyEvent.Kind}";
        }

        /// <summary>
        /// Gets the terminal event outcome status from the persisted execution state.
        /// </summary>
        private static BackgroundTaskStatus GetTerminalEventOutcomeStatus(string targetId, TargetExecutionState state) =>
            TransformTargetStatusEntry.FromExecutionState(targetId, state).ToBackgroundTaskStatus();

        /// <summary>
        /// Emits a target terminal event based on the persisted final state.
        /// </summary>
        private static void EmitTargetTerminalEvent(
            TransformEventSink eventSink,
            TransformTarget target,
            string queueItemId,
            int attempt,
            TransformTargetExecutionResult result)
        {
            var kind = result.FinalDecision switch {
                ExecutionDecisionKind.Blocked => TransformEventKinds.Target.Blocked,
                ExecutionDecisionKind.Failed => TransformEventKinds.Target.Failed,
                ExecutionDecisionKind.Canceled => TransformEventKinds.Target.Canceled,
                ExecutionDecisionKind.Done => TransformEventKinds.Target.Completed,
                _ when result.FinalStatus is BackgroundTaskStatus.Blocked => TransformEventKinds.Target.Blocked,
                _ when result.FinalStatus is BackgroundTaskStatus.Failed => TransformEventKinds.Target.Failed,
                _ when result.FinalStatus is BackgroundTaskStatus.Canceled => TransformEventKinds.Target.Canceled,
                _ => TransformEventKinds.Target.Completed
            };
            var severity = kind switch {
                TransformEventKinds.Target.Failed => "error",
                TransformEventKinds.Target.Canceled => "warning",
                TransformEventKinds.Target.Blocked => "warning",
                _ => "info"
            };
            eventSink?.Emit(
                kind,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Severity = severity,
                    Decision = result.FinalDecision?.ToString(),
                    Status = result.FinalStatus?.ToString(),
                    Summary = kind switch {
                        TransformEventKinds.Target.Blocked => $"Target `{target.Id}` execution needs review",
                        TransformEventKinds.Target.Failed => $"Target `{target.Id}` execution failed",
                        TransformEventKinds.Target.Canceled => $"Target `{target.Id}` execution canceled",
                        _ => $"Target `{target.Id}` execution completed"
                    },
                    Reason = result.Error.TrimToNull() ?? result.Reason.TrimToNull()
                });
        }

        /// <summary>
        /// Resolves a pattern by id from a criteria pattern set.
        /// </summary>
        private static ChangePattern ResolvePattern(
            IReadOnlyList<ChangePattern> patterns,
            string patternId,
            string transformName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(patternId, nameof(patternId));
            var pattern = patterns.FirstOrDefault(pattern =>
                string.Equals(pattern.Id, patternId, StringComparison.OrdinalIgnoreCase));
            return pattern ?? throw new FileNotFoundException(
                $"Pattern `{patternId}` was not found in transform `{transformName}`.");
        }

        /// <summary>
        /// Returns persisted changed files, or current Git changes when a target snapshot did not record them.
        /// </summary>
        private static IReadOnlyList<FileTransform> GetObservableChangedFilesForQueueCompletion(Transform transform, TransformTarget target)
        {
            var snapshot = LoadTargetExecutionSnapshot(transform, target);
            if (snapshot.ChangedFiles.Count > 0
                || TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadExistingChangeSource(transform.Id, target.Id) is not null) {
                return snapshot.ChangedFiles;
            }
            if (string.IsNullOrWhiteSpace(target.WorkspaceDirectory) || !Directory.Exists(target.WorkspaceDirectory)) {
                return [];
            }
            var excludedPaths = GetTransformStateRelativePaths(transform, target.WorkspaceDirectory);
            var gitChangedFiles = GitUtils.GetChangedFilesInPathAsync(
                    path: target.WorkspaceDirectory,
                    workingDirectory: target.WorkspaceDirectory,
                    excludedPaths: excludedPaths)
                .GetAwaiter()
                .GetResult();
            if (gitChangedFiles.Count == 0) {
                return [];
            }
            var stateDir = ResolveTransformWorkspaceStateDirectory(transform);
            var contractScope = transform.HasTransformContract()
                ? transform.LoadTransformContract().Scope
                : null;
            var scopeIncludedPatterns = contractScope?.Include ?? [];
            var scopeExcludedPatterns = contractScope?.Exclude ?? [];
            string[] includedPatterns = transform.FilterSettings.IncludedPatterns.Length > 0
                ? transform.FilterSettings.IncludedPatterns
                : [.. scopeIncludedPatterns];
            string[] excludedPatterns = transform.FilterSettings.ExcludedPatterns.Length > 0
                ? [.. transform.FilterSettings.ExcludedPatterns.Concat(scopeExcludedPatterns)]
                : [.. scopeExcludedPatterns];
            return [.. gitChangedFiles
                .Select(file => PathUtils.Normalize(Path.Combine(target.WorkspaceDirectory, file)))
                .Where(file => !TransformDataPaths.IsPathUnderDirectory(file, stateDir))
                .Select(file => (FilePath: file, RelativeFilePath: GetRelativePath(target.WorkspaceDirectory, file)))
                .Where(file => includedPatterns.Length == 0
                    || includedPatterns.Any(pattern => PathUtils.MatchesGlobPattern(file.RelativeFilePath, pattern)))
                .Where(file => !excludedPatterns.Any(pattern => PathUtils.MatchesGlobPattern(file.RelativeFilePath, pattern)))
                .Select(file => file.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(file => new FileTransform(
                    file,
                    File.Exists(file) ? FileChangeKind.Modified : FileChangeKind.Deleted))
                .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Loads the current DB-backed execution snapshot for a target.
        /// </summary>
        private static TargetExecutionSnapshot LoadTargetExecutionSnapshot(Transform transform, TransformTarget target) =>
            TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, target.Id);

        /// <summary>
        /// Returns target-directory-relative paths for configured transform state when it lives under that directory.
        /// </summary>
        private static IReadOnlyList<string> GetTransformStateRelativePaths(Transform transform, string directory)
        {
            var stateDirectory = ResolveTransformWorkspaceStateDirectory(transform);
            if (!PathUtils.TryGetRelativePathUnderDirectory(stateDirectory, directory, out var relativeStatePath)) {
                return [];
            }
            return string.IsNullOrWhiteSpace(relativeStatePath) || relativeStatePath is "."
                ? []
                : [relativeStatePath];
        }

        /// <summary>
        /// Loads current target execution snapshots keyed by target id.
        /// </summary>
        private static IReadOnlyDictionary<string, TargetExecutionSnapshot> LoadTargetExecutionSnapshots(
            Transform transform,
            IEnumerable<TransformTarget> targets)
        {
            return TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshots(transform, targets.Select(target => target.Id))
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Computes target progress from explicit current outcome fields.
        /// </summary>
        private static double GetTargetProgressPercentage(
            TargetExecutionState state,
            int changedFileCount,
            int validationCount)
        {
            if (state?.DecisionKind is ExecutionDecisionKind.Done) {
                return 100;
            }
            bool hasObservableExecutionState =
                state?.CompletedPassCount > 0
                || changedFileCount > 0
                || validationCount > 0
                || state?.LastValidationPassed is not null
                || state?.DecisionKind is not null;
            if (!hasObservableExecutionState) {
                return 0;
            }
            double progress = 0;
            if (state?.StartedAt is not null) {
                progress = 10;
            }
            if (state?.CompletedPassCount > 0) {
                progress = Math.Max(progress, 45);
            }
            if (changedFileCount > 0) {
                progress = Math.Max(progress, 70);
            }
            if (state?.LastValidationAt is not null || validationCount > 0) {
                progress = Math.Max(progress, 85);
            }
            return progress;
        }

        /// <summary>
        /// Creates target-group observations for incomplete changed-file evidence.
        /// </summary>
        private static IEnumerable<TransformTargetGroupObservation> CreateFileEvidenceTargetGroupObservations(TargetExecutionSnapshot target)
        {
            var health = target?.FileEvidenceHealth;
            if (!string.Equals(health?.Status, TransformFileEvidence.StatusDegraded, StringComparison.OrdinalIgnoreCase)) {
                yield break;
            }
            var reason = health.ReasonCode.TrimToNull() ?? "file-evidence-incomplete";
            yield return new TransformTargetGroupObservation {
                Category = "file-evidence",
                ScopeFacet = "health",
                ReasonCode = $"file-evidence.{NormalizeTargetGroupToken(reason)}",
                Title = "File evidence incomplete",
                Basis = health.Summary.TrimToNull() ?? "Changed-file evidence is incomplete.",
                TargetId = target.TargetId,
                Signal = new TransformTargetGroupSignal {
                    Kind = "file-evidence",
                    Status = health.Status,
                    Reason = reason
                }
            };
        }

        /// <summary>
        /// Creates target-group observations for a cumulative target-status entry that needs operator attention.
        /// </summary>
        private static IEnumerable<TransformTargetGroupObservation> CreateTargetGroupObservations(TransformTargetStatusEntry target)
        {
            var decision = target.DecisionKind?.ToString();
            var status = target.ToBackgroundTaskStatus().ToString();
            if (target.Tags is { Count: > 0 }) {
                foreach (var tag in target.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct(StringComparer.OrdinalIgnoreCase)) {
                    yield return new TransformTargetGroupObservation {
                        Category = "decision",
                        ScopeFacet = "tag",
                        ReasonCode = string.IsNullOrWhiteSpace(decision)
                            ? $"status.{NormalizeTargetGroupToken(status)}"
                            : $"decision.{NormalizeTargetGroupToken(decision)}",
                        Title = CreateTargetGroupTitle(tag),
                        Basis = string.IsNullOrWhiteSpace(decision)
                            ? $"Target status `{status}` includes tag `{tag}`"
                            : $"Execution decision `{decision}` includes tag `{tag}`",
                        TargetId = target.TargetId,
                        Signal = new TransformTargetGroupSignal {
                            Kind = "decision",
                            Decision = decision,
                            Status = status,
                            Tag = tag
                        }
                    };
                }
                yield break;
            }
            var fallback = decision ?? status;
            var normalizedFallback = NormalizeTargetGroupToken(fallback);
            yield return new TransformTargetGroupObservation {
                Category = "decision",
                ScopeFacet = "decision",
                ReasonCode = string.IsNullOrWhiteSpace(decision)
                    ? $"status.{normalizedFallback}"
                    : $"decision.{normalizedFallback}",
                Title = CreateTargetGroupTitle(fallback),
                Basis = string.IsNullOrWhiteSpace(decision)
                    ? $"Target status is `{status}`"
                    : $"Execution decision is `{decision}`",
                TargetId = target.TargetId,
                Signal = new TransformTargetGroupSignal {
                    Kind = "decision",
                    Decision = decision,
                    Status = status
                }
            };
        }

        /// <summary>
        /// Determines whether a cumulative target-status entry should appear in target groups.
        /// </summary>
        private static bool IsTargetGroupCandidate(TransformTargetStatusEntry target) =>
            target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Blocked or BackgroundTaskStatus.Failed or BackgroundTaskStatus.Canceled
            || target.DecisionKind is ExecutionDecisionKind.Blocked or ExecutionDecisionKind.Failed or ExecutionDecisionKind.Canceled;

        /// <summary>
        /// Creates exceptional queue-only target-group observations not represented in target status.
        /// </summary>
        private static IEnumerable<TransformTargetGroupObservation> CreateQueueTargetGroupObservations(
            Transform transform,
            IReadOnlySet<string> coveredTargetIds,
            IReadOnlyDictionary<string, TransformTargetStatusEntry> targetStates)
        {
            var queueState = transform.QueueState?.Normalize();
            if (queueState?.Items is not { Count: > 0 }) yield break;
            foreach (var item in queueState.Items.Where(item =>
                item.ItemKind is TransformQueueItemKind.Target
                && item.Status is TransformQueueItemStatus.Blocked or TransformQueueItemStatus.Failed
                    or TransformQueueItemStatus.Canceled)) {
                if (coveredTargetIds.Contains(item.TargetId)) continue;
                if (targetStates.ContainsKey(item.TargetId)) continue;
                yield return new TransformTargetGroupObservation {
                    Category = "queue",
                    ScopeFacet = "status",
                    ReasonCode = $"queue.{NormalizeTargetGroupToken(item.Status)}",
                    Title = CreateTargetGroupTitle($"queue {item.Status}"),
                    Basis = $"Queue item status is `{item.Status}` and no target outcome is available",
                    TargetId = item.TargetId,
                    Signal = new TransformTargetGroupSignal {
                        Kind = "queue",
                        Status = item.Status
                    }
                };
            }
        }

        /// <summary>
        /// Creates a target group summary from grouped observations.
        /// </summary>
        private static TransformTargetGroupSummary CreateTargetGroup(IGrouping<string, TransformTargetGroupObservation> group)
        {
            var first = group.OrderBy(observation => observation.TargetId, StringComparer.OrdinalIgnoreCase).First();
            var id = CreateTargetGroupId(first);
            return new TransformTargetGroupSummary {
                Id = id,
                TargetSelector = $"target-group:{id}",
                Title = first.Title,
                Basis = first.Basis,
                Signals = [.. group
                    .Select(observation => observation.Signal)
                    .DistinctBy(signal => JsonSerializer.Serialize(signal, Settings.DefaultSerializerOptions))
                    .OrderBy(signal => signal.Kind, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(signal => signal.Decision, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(signal => signal.Status, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(signal => signal.Tag, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(signal => signal.Reason, StringComparer.OrdinalIgnoreCase)],
                TargetIds = [.. group
                    .Select(observation => observation.TargetId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)]
            };
        }

        /// <summary>
        /// Creates a stable target group id from the grouping key.
        /// </summary>
        private static string CreateTargetGroupId(TransformTargetGroupObservation observation)
        {
            var scopeValue = observation.ScopeFacet is "tag"
                ? observation.Signal.Tag
                : observation.ScopeFacet is "status"
                    ? observation.Signal.Status
                    : observation.Signal.Decision ?? observation.Signal.Status;
            var slug = NormalizeTargetGroupToken(scopeValue ?? observation.ReasonCode);
            var fingerprint = HashUtils.GetSha256Hex(observation.GroupKey)[..12];
            return $"v1:{NormalizeTargetGroupToken(observation.Category)}:{NormalizeTargetGroupToken(observation.ScopeFacet)}:{slug}-{fingerprint}";
        }

        /// <summary>
        /// Creates a stable title from a persisted attention signal.
        /// </summary>
        private static string CreateTargetGroupTitle(string value)
        {
            value = value?.Trim();
            if (string.IsNullOrWhiteSpace(value)) return "Unclassified attention signal";
            var words = IssueTitleSeparatorRegexPattern().Split(value)
                .Where(word => !string.IsNullOrWhiteSpace(word))
                .Select(word => word.Length == 0
                    ? word
                    : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant());
            var title = string.Join(' ', words);
            return string.IsNullOrWhiteSpace(title)
                ? "Unclassified attention signal"
                : title;
        }

        /// <summary>
        /// Normalizes a value for deterministic issue ids.
        /// </summary>
        private static string NormalizeTargetGroupToken(string value)
        {
            value = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(value)) return "unknown";
            value = TargetGroupTokenSeparatorRegexPattern().Replace(value, "-").Trim('-');
            return string.IsNullOrWhiteSpace(value)
                ? "unknown"
                : value;
        }

        /// <summary>
        /// Returns a file path relative to a base directory when both paths are available.
        /// </summary>
        private static string GetRelativePath(string relativeTo, string filePath)
        {
            if (string.IsNullOrWhiteSpace(relativeTo) || string.IsNullOrWhiteSpace(filePath)) {
                return PathUtils.NormalizePathToUnixStyle(filePath);
            }
            if (!Path.IsPathRooted(filePath)) {
                return PathUtils.NormalizePathToUnixStyle(filePath);
            }
            return PathUtils.NormalizePathToUnixStyle(PathUtils.GetRelativePath(relativeTo, filePath));
        }

        /// <summary>
        /// Resolves the workspace-level transform state directory for conditional source-evidence filtering.
        /// </summary>
        private static string ResolveTransformWorkspaceStateDirectory(Transform transform)
            => TransformDataPaths.GetOwningWorkspaceStateDirectory(transform.StateDirectory);

        /// <summary>
        /// Emits one terminal issue-workset event per selected target after seed refresh.
        /// </summary>
        private void EmitTargetIssueWorksetEvents(
            Transform transform,
            IReadOnlyList<TransformTarget> targets,
            IReadOnlyList<TransformIssueCapture> captures)
        {
            if ((targets?.Count ?? 0) == 0 || (captures?.Count ?? 0) == 0) {
                return;
            }
            var eventSink = CreateEventSink(transform);
            foreach (var target in targets) {
                var summary = CreateTargetIssueWorksetEventSummary(target, captures);
                var failed = summary.FailedCaptureCount > 0 || summary.FailedLocationCount > 0;
                eventSink.Emit(
                    failed ? TransformEventKinds.Target.Issue.WorksetFailed : TransformEventKinds.Target.Issue.WorksetCompleted,
                    new TransformEventEmitOptions {
                        IterationId = transform.QueueState?.IterationId,
                        TargetId = target.Id,
                        Severity = failed ? "error" : "debug",
                        Status = failed ? "failed" : "passed",
                        Summary = failed
                            ? "Target issue workset materialization failed."
                            : "Target issue workset materialized.",
                        Reason = failed ? summary.FailureReason : null,
                        Attributes = summary
                    });
            }
        }

        /// <summary>
        /// Builds compact target issue workset event attributes.
        /// </summary>
        private static TargetIssueWorksetEventSummary CreateTargetIssueWorksetEventSummary(
            TransformTarget target,
            IReadOnlyList<TransformIssueCapture> captures)
        {
            var issueImportIds = (captures ?? [])
                .Select(capture => capture.IssueImportId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var captureIds = (captures ?? [])
                .Select(capture => capture.CaptureId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var targetLocations = (captures ?? [])
                .SelectMany(capture => capture.Issues ?? [])
                .Where(location => string.Equals(location.TargetId, target.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var targetFiles = (captures ?? [])
                .SelectMany(capture => capture.IssueFiles ?? [])
                .Where(seed => string.Equals(seed.TargetId, target.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var failedCaptures = (captures ?? [])
                .Where(capture => string.Equals(capture.Status, TransformIssueCapture.StatusFailed, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var failedLocations = (captures ?? [])
                .SelectMany(capture => capture.Issues ?? [])
                .Where(location => !location.InScope
                    && (string.IsNullOrWhiteSpace(location.TargetId)
                        || string.Equals(location.TargetId, target.Id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(location.Reason, "target-not-selected", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var reasons = failedCaptures
                .Select(capture => capture.ErrorCode.TrimToNull() ?? capture.ErrorMessage.TrimToNull())
                .Concat(failedLocations.Select(location => location.Reason.TrimToNull()))
                .Where(reason => reason is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(reason => reason, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new TargetIssueWorksetEventSummary {
                IssueImportIds = issueImportIds,
                CaptureIds = captureIds,
                IssueCount = targetLocations.Count(location => location.InScope),
                IssueFileCount = targetFiles.Count(seed => seed.InScope),
                FailedCaptureCount = failedCaptures.Count,
                FailedLocationCount = failedLocations.Count,
                OutOfScopeCount = failedLocations.Count(location => string.Equals(location.Reason, "outside-contract-scope", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(location.Reason, "outside-target-scope", StringComparison.OrdinalIgnoreCase)),
                AmbiguousCount = failedLocations.Count(location => string.Equals(location.Reason, "ambiguous-target-match", StringComparison.OrdinalIgnoreCase)),
                UnmatchedCount = failedLocations.Count(location => string.Equals(location.Reason, "no-target-match", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(location.Reason, "target-not-selected", StringComparison.OrdinalIgnoreCase)),
                FailureReason = reasons.Count == 0 ? null : string.Join("; ", reasons)
            };
        }

        /// <summary>
        /// Compact target issue workset event attributes.
        /// </summary>
        private sealed record TargetIssueWorksetEventSummary
        {
            /// <summary>
            /// Issue import ids included in the target workset.
            /// </summary>
            [JsonPropertyName("issueImportIds")]
            public IReadOnlyList<string> IssueImportIds { get; init; } = [];

            /// <summary>
            /// Capture ids included in the target workset.
            /// </summary>
            [JsonPropertyName("captureIds")]
            public IReadOnlyList<string> CaptureIds { get; init; } = [];

            /// <summary>
            /// Number of in-scope issue spans.
            /// </summary>
            [JsonPropertyName("issueCount")]
            public int IssueCount { get; init; }

            /// <summary>
            /// Number of in-scope issue files.
            /// </summary>
            [JsonPropertyName("issueFileCount")]
            public int IssueFileCount { get; init; }

            /// <summary>
            /// Number of failed issue captures.
            /// </summary>
            [JsonPropertyName("failedCaptureCount")]
            public int FailedCaptureCount { get; init; }

            /// <summary>
            /// Number of issue locations that could not be scoped.
            /// </summary>
            [JsonPropertyName("failedLocationCount")]
            public int FailedLocationCount { get; init; }

            /// <summary>
            /// Number of out-of-scope issue rows.
            /// </summary>
            [JsonPropertyName("outOfScopeCount")]
            public int OutOfScopeCount { get; init; }

            /// <summary>
            /// Number of ambiguous issue rows.
            /// </summary>
            [JsonPropertyName("ambiguousCount")]
            public int AmbiguousCount { get; init; }

            /// <summary>
            /// Number of unmatched issue rows.
            /// </summary>
            [JsonPropertyName("unmatchedCount")]
            public int UnmatchedCount { get; init; }

            /// <summary>
            /// Failure reason when materialization failed.
            /// </summary>
            [JsonPropertyName("failureReason")]
            public string FailureReason { get; init; }
        }
    }
}
