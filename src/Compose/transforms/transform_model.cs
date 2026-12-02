////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_model.cs
//
//  Abstract:
//      The source code transform domain model.
//


using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.Agents;
using Compose.CodeAnalysis;
using Compose.Logging;
using Compose.Targets;
using Compose.Utils;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Compose.Transforms
{
    /// <summary>
    /// Represents the lifecycle status of a transform.
    /// </summary>
    public enum TransformLifecycleStatus
    {
        /// <summary>
        /// The transform is being created.
        /// </summary>
        Pending,

        /// <summary>
        /// The transform creation was canceled.
        /// </summary>
        Canceled,

        /// <summary>
        /// The transform creation failed.
        /// </summary>
        Failed,

        /// <summary>
        /// The transform is ready for execution.
        /// </summary>
        Ready
    }

    /// <summary>
    /// Minimal persisted transform identity required by read-only projections.
    /// </summary>
    internal sealed record TransformReadContext(
        string Id,
        string Name,
        string StateDirectory,
        string DatabaseFilePath)
    {
        /// <summary>
        /// Directory containing content-addressed prompt artifacts.
        /// </summary>
        internal string ContentArtifactsDirectory =>
            Path.Combine(StateDirectory, Transform.PromptsDirectory);
    }

    /// <summary>
    /// Represents an individual transform target.
    /// </summary>
    public sealed record TransformTarget : ResolvedTarget
    {
        /// <summary>
        /// The root transform for the target.
        /// </summary>
        public Transform Root { get; init; }
        /// <summary>
        /// The filter settings for the target scope.
        /// </summary>
        public FilterSettings FilterSettings { get; internal set; } = new();

    }

    /// <summary>
    /// Represents an executable transform specification.
    /// </summary>
    public sealed partial record Transform
    {
        /// <summary>
        /// The default directory for the transform.
        /// </summary>
        internal const string DefaultDirectory = "transforms";
        /// <summary>
        /// The default directory for model-readable transform context.
        /// </summary>
        internal const string ContextDirectoryName = "context";
        /// <summary>
        /// The default directory for model-writable per-session scratch data.
        /// </summary>
        internal const string ScratchDirectoryName = "scratch";
        /// <summary>
        /// The default directory for content-addressed agent content.
        /// </summary>
        internal const string PromptsDirectory = "prompts";

        /// <summary>
        /// The unique id for the transform.
        /// </summary>
        public string Id { get; init; }
        /// <summary>
        /// The user-friendly name for the transform.
        /// </summary>
        public string Name { get; internal set; }
        /// <summary>
        /// The lifecycle status of the transform.
        /// </summary>
        public TransformLifecycleStatus Status { get; internal set; }
        /// <summary>
        /// The directory where Compose stores transform state.
        /// </summary>
        public string StateDirectory { get; init; }
        /// <summary>
        /// The directory where the transform logs are stored.
        /// </summary>
        public string LogsDirectory { get; init; }
        /// <summary>
        /// The directory containing model-readable transform context.
        /// </summary>
        public string ContextDirectory => Path.Combine(StateDirectory, ContextDirectoryName);

        /// <summary>
        /// Returns the model-writable scratch directory for one Copilot session.
        /// </summary>
        internal string GetScratchDirectory(string sessionId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId, nameof(sessionId));
            var sanitized = string.Concat(sessionId.Select(ch =>
                char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.'
                    ? ch
                    : '_'));
            return Path.Combine(StateDirectory, ScratchDirectoryName, sanitized);
        }

        /// <summary>
        /// The directory where content-addressed agent content is stored for this transform.
        /// </summary>
        public string ContentArtifactsDirectory => Path.Combine(StateDirectory, PromptsDirectory);

        /// <summary>
        /// The file path of the transform SQLite database.
        /// </summary>
        internal string DatabaseFilePath { get; init; }

        /// <summary>
        /// Workspace metadata persisted with the transform database.
        /// </summary>
        internal TransformWorkspaceMetadata WorkspaceMetadata { get; private set; }

        /// <summary>
        /// The transform targets, keyed by target id.
        /// </summary>
        private OrderedDictionary<string, TransformTarget> transformTargets { get; init; }

        /// <summary>
        /// Gets all transform targets.
        /// </summary>
        public IReadOnlyCollection<TransformTarget> Targets => transformTargets.Values;

        /// <summary>
        /// The filter settings for the transform scope.
        /// </summary>
        public FilterSettings FilterSettings { get; private set; }

        /// <summary>
        /// Whether files under nested git repositories (submodules) are excluded for this transform.
        /// </summary>
        public bool ExcludeNestedRepos { get; internal set; }

        /// <summary>
        /// The timestamp when the transform was created (in UTC).
        /// </summary>
        public DateTime CreatedAt { get; private set; }

        /// <summary>
        /// The timestamp when the transform was last edited (in UTC).
        /// </summary>
        public DateTime UpdatedAt { get; private set; }

        /// <summary>
        /// Compose-managed root queue state for this transform.
        /// </summary>
        internal TransformQueueState QueueState { get; set; } = new();

        /// <summary>
        /// Contract captured by this loaded operation or editable authoring view.
        /// </summary>
        internal TransformContractMetadata ContractMetadata { get; private set; }

        /// <summary>
        /// Compiled access denial for the loaded contract snapshot.
        /// </summary>
        private AccessDenialCache accessDenialCache;

        /// <summary>
        /// Binds the compiled denial matcher to its contract snapshot.
        /// </summary>
        /// <param name="ContractDigest">Digest identifying the approved contract.</param>
        /// <param name="Matcher">Compiled denials, or null when none are configured.</param>
        private sealed record AccessDenialCache(string ContractDigest, Matcher Matcher);

        /// <summary>
        /// Prevents denied source content from entering new agent evidence packages.
        /// </summary>
        internal bool IsAccessDenied(string absolutePath)
        {
            var contract = ContractMetadata;
            if (contract is null) return false;
            var cached = accessDenialCache;
            if (cached?.ContractDigest != contract.Digest) {
                cached = new AccessDenialCache(
                    contract.Digest,
                    PolicyEnforcer.BuildAccessDenyMatcher(
                        TransformContract.Parse(contract.Json).Access.Deny,
                        WorkspaceMetadata.WorkspaceRoot));
                accessDenialCache = cached;
            }
            return PolicyEnforcer.IsAccessDenied(cached.Matcher, absolutePath);
        }

        /// <summary>
        /// Whether this view follows authoring edits instead of an operation's snapshot.
        /// </summary>
        private bool usesCurrentContract;

        /// <summary>
        /// Refreshes authoring content without changing an operation's pinned snapshot.
        /// </summary>
        internal void ApplySavedContract(TransformContractMetadata contract)
        {
            if (usesCurrentContract || QueueState.IterationId is null) {
                ContractMetadata = contract;
            }
        }

        /// <summary>
        /// Cumulative latest target outcomes for this transform.
        /// </summary>
        internal TransformTargetStatusIndex TargetStatus { get; private set; } = new();

        /// <summary>
        /// Applies queue and target-status snapshots loaded or written by the transform database.
        /// </summary>
        internal void ApplyPersistedQueueSnapshot(
            TransformQueueState queueState,
            TransformTargetStatusIndex targetState,
            DateTime? updatedAt = null)
        {
            if (queueState?.IterationId is not null && queueState.IterationId != QueueState?.IterationId) {
                ContractMetadata = TransformDatabase.OpenReadOnly(DatabaseFilePath)
                    .LoadContractMetadataOrDefault(queueState.IterationId);
                usesCurrentContract = false;
            }
            QueueState = queueState?.Normalize() ?? new TransformQueueState();
            TargetStatus = targetState?.Normalize() ?? new TransformTargetStatusIndex();
            if (updatedAt is not null) {
                UpdatedAt = updatedAt.Value.ToUniversalTime();
            }
        }

        /// <summary>
        /// Process-wide guards for transform root state writes.
        /// </summary>
        private static readonly ConcurrentDictionary<string, object> StateLocks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Guards this transform root state across loaded transform instances.
        /// </summary>
        private object StateLock =>
            StateLocks.GetOrAdd(DatabaseFilePath, _ => new object());

        /// <summary>
        /// Initializes a new instance of the <see cref="Transform"/> record.
        /// </summary>
        internal Transform(
            string id,
            string name,
            string stateDir,
            string databasePath,
            TargetCatalog targetCatalog,
            TransformWorkspaceMetadata workspaceMetadata,
            TransformLifecycleStatus status = TransformLifecycleStatus.Pending,
            FilterSettings filterSettings = null,
            DateTime createdAt = default,
            DateTime updatedAt = default,
            TransformQueueState queueState = null,
            TransformTargetStatusIndex targetState = null,
            TransformContractMetadata contractMetadata = null,
            bool useCurrentContract = false)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Name = string.IsNullOrWhiteSpace(name) ? id : name;
            Status = status;
            StateDirectory = PathUtils.Normalize(stateDir ?? throw new ArgumentNullException(nameof(stateDir)));
            DatabaseFilePath = PathUtils.Normalize(databasePath ?? TransformDatabasePaths.GetDatabasePath(StateDirectory));
            ArgumentNullException.ThrowIfNull(targetCatalog, nameof(targetCatalog));
            WorkspaceMetadata = (workspaceMetadata ?? throw new InvalidDataException("Transform database does not contain workspace metadata.")).Normalize();
            ContractMetadata = contractMetadata;
            usesCurrentContract = useCurrentContract;
            LogsDirectory = Path.Combine(StateDirectory, "logs");
            FilterSettings = filterSettings ?? new();
            ExcludeNestedRepos = FilterSettings.ExcludeNestedRepos;
            // Build a transform target from each target entry.
            transformTargets = ResolveTransformTargets(targetCatalog);
            CreatedAt = createdAt == default ? DateTime.UtcNow : createdAt.ToUniversalTime();
            UpdatedAt = updatedAt == default ? CreatedAt : updatedAt.ToUniversalTime();
            QueueState = queueState?.Normalize() ?? new TransformQueueState();
            TargetStatus = TransformTargetStatusIndex.Reconcile(
                targetState,
                transformTargets.Values,
                QueueState);
        }

        /// <summary>
        /// Creates a new transform backed by the default SQLite store.
        /// </summary>
        internal static Transform Create(
            string stateDir,
            TargetCatalog targetCatalog,
            TransformWorkspaceMetadata workspaceMetadata,
            FilterSettings filterSettings = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stateDir, nameof(stateDir));
            ArgumentNullException.ThrowIfNull(targetCatalog, nameof(targetCatalog));
            ArgumentNullException.ThrowIfNull(workspaceMetadata, nameof(workspaceMetadata));
            var id = Guid.CreateVersion7().ToString();
            var transform = new Transform(
                id: id,
                name: string.Empty,
                stateDir: TransformDataPaths.GetTransformStateDirectory(stateDir, id),
                databasePath: null,
                targetCatalog: targetCatalog,
                workspaceMetadata: workspaceMetadata,
                filterSettings: filterSettings);
            TransformDatabase.CreateForTransform(transform);
            return transform;
        }

        /// <summary>
        /// Returns the first transform target, or null if none exist.
        /// </summary>
        public TransformTarget GetFirstTarget() =>
            transformTargets.Count > 0 ? transformTargets.GetAt(0).Value : null;

        /// <summary>
        /// Returns the transform target with the specified id, or null if not found.
        /// </summary>
        public TransformTarget GetTarget(string id) =>
            transformTargets.TryGetValue(id, out var target) ? target : null;

        /// <summary>
        /// Resolves current catalog entries into executable transform targets.
        /// </summary>
        internal IReadOnlyList<TransformTarget> ResolveCatalogTargets(TargetCatalog targetCatalog)
        {
            ArgumentNullException.ThrowIfNull(targetCatalog, nameof(targetCatalog));
            return [.. ResolveTransformTargets(targetCatalog).Values];
        }

        /// <summary>
        /// Adds or refreshes resolved targets without removing historical targets.
        /// </summary>
        internal void MergeResolvedTargets(IEnumerable<TransformTarget> targets)
        {
            foreach (var target in targets ?? []) {
                transformTargets[target.Id] = target;
            }
            TargetStatus = TransformTargetStatusIndex.Reconcile(TargetStatus, transformTargets.Values, QueueState);
        }

        /// <summary>
        /// Updates persisted workspace metadata for the loaded transform.
        /// </summary>
        internal void UpdateWorkspaceMetadata(TransformWorkspaceMetadata metadata)
        {
            WorkspaceMetadata = (metadata ?? throw new ArgumentNullException(nameof(metadata))).Normalize();
        }

        /// <summary>
        /// Loads the transform from the specified state directory.
        /// </summary>
        public static Transform Load(string stateDir, string id = null, bool useCurrentContract = false)
        {
            // Compute the transform-specific state directory.
            stateDir = id is not null
                ? TransformDataPaths.GetTransformStateDirectory(stateDir, id)
                : stateDir;
            if (TransformDatabase.Exists(stateDir)) {
                return LoadFromDatabasePath(
                    databasePath: TransformDatabasePaths.GetDatabasePath(stateDir),
                    stateDir: stateDir,
                    id: id,
                    useCurrentContract: useCurrentContract);
            }
            throw new FileNotFoundException("Transform database not found.", TransformDatabasePaths.GetDatabasePath(stateDir));
        }

        /// <summary>
        /// Loads a transform from an explicit SQLite database path.
        /// </summary>
        internal static Transform LoadDatabase(string databasePath, string id = null, bool useCurrentContract = false)
        {
            var normalizedDatabasePath = PathUtils.Normalize(databasePath);
            if (!File.Exists(normalizedDatabasePath)) {
                throw new FileNotFoundException("Transform database not found.", normalizedDatabasePath);
            }
            var stateDir = Path.GetDirectoryName(normalizedDatabasePath) ?? Environment.CurrentDirectory;
            return LoadFromDatabasePath(normalizedDatabasePath, stateDir, id, useCurrentContract);
        }

        /// <summary>
        /// Loads a transform from the supplied database path while preserving its logical state directory.
        /// </summary>
        internal static Transform LoadFromDatabasePath(
            string databasePath,
            string stateDir,
            string id = null,
            bool useCurrentContract = false)
        {
            var database = TransformDatabase.OpenReadOnly(databasePath);
            return database.ExecuteReadSnapshot(() => database.LoadTransformSnapshot(stateDir, id, useCurrentContract));
        }

        /// <summary>
        /// Loads all transforms from the specified state directory and fails when any saved state is unavailable.
        /// </summary>
        /// <param name="stateDir">The state directory to search.</param>
        /// <returns>A list of all transforms found in the directory.</returns>
        public static List<Transform> LoadAll(string stateDir) =>
            LoadAll(stateDir, onLoadError: null);

        /// <summary>
        /// Loads transforms using current or pinned contracts, optionally reporting unavailable state.
        /// </summary>
        /// <param name="stateDir">State directory to search.</param>
        /// <param name="onLoadError">Callback for best-effort reads; null makes unavailable state fail the load.</param>
        /// <param name="useCurrentContract">Whether to load editable content instead of the operation's snapshot.</param>
        /// <returns>Readable transforms found in the directory.</returns>
        internal static List<Transform> LoadAll(
            string stateDir,
            Action<string, Exception> onLoadError,
            bool useCurrentContract = false)
        {
            var transformDir = TransformDataPaths.GetTransformCollectionDirectory(stateDir);
            if (!Directory.Exists(transformDir)) {
                return [];
            }
            // Each subdirectory contains a different transform.
            var ids = Directory.GetDirectories(transformDir)
                .Select(Path.GetFileName)
                .Where(name => Guid.TryParse(name, out _));
            var transforms = new List<Transform>();
            foreach (var id in ids) {
                try {
                    var transform = Load(stateDir, id, useCurrentContract);
                    transforms.Add(transform);
                }
                catch (Exception ex) {
                    if (onLoadError is null) throw new TransformStateIncompatibleException(id, ex);
                    onLoadError(id, ex);
                }
            }
            return transforms;
        }

        /// <summary>
        /// Loads the most recently edited transform from the specified state directory.
        /// </summary>
        /// <param name="stateDir">The state directory to search.</param>
        /// <returns>The most recently edited transform, or null if no transforms exist.</returns>
        public static Transform LoadLastEdited(string stateDir)
        {
            var transforms = LoadAll(stateDir);
            if (transforms.Count == 0) {
                return null;
            }
            // Find the transform with the most recent update timestamp.
            return transforms.OrderByDescending(p => p.UpdatedAt).FirstOrDefault();
        }

        /// <summary>
        /// Saves the transform root state.
        /// </summary>
        /// <returns>The saved transform.</returns>
        public Transform Save()
        {
            // Update the last edited timestamp.
            UpdatedAt = DateTime.UtcNow;
            SaveRootMetadata(updateTimestamp: false);
            return this;
        }

        /// <summary>
        /// Persists only the root state for this transform.
        /// </summary>
        internal void SaveRootState(bool updateTimestamp = true)
        {
            lock (StateLock) {
                SaveRootStateUnsafe(updateTimestamp);
            }
        }

        /// <summary>
        /// Saves transform root metadata without rewriting projection tables.
        /// </summary>
        internal void SaveRootMetadata(bool updateTimestamp = true)
        {
            lock (StateLock) {
                if (updateTimestamp) {
                    UpdatedAt = DateTime.UtcNow;
                }
                TransformDatabase.Open(DatabaseFilePath).SaveRootMetadata(this);
            }
        }

        /// <summary>
        /// Applies a transform root-state transition and persists it atomically under the root state lock.
        /// </summary>
        internal void UpdateRootState(Action update, bool updateTimestamp = true)
        {
            lock (StateLock) {
                update?.Invoke();
                SaveRootStateUnsafe(updateTimestamp);
            }
        }

        /// <summary>
        /// Persists root state while the caller owns the transform root state lock.
        /// </summary>
        private void SaveRootStateUnsafe(bool updateTimestamp)
        {
            if (updateTimestamp) {
                UpdatedAt = DateTime.UtcNow;
            }
            if (TransformDatabase.Exists(this)) {
                var persistedState = TransformDatabase.LoadStateFromDatabasePath(DatabaseFilePath);
                if (persistedState?.QueueState is not null) {
                    QueueState = persistedState.QueueState.Normalize();
                }
                if (persistedState?.TargetStatus is not null) {
                    TargetStatus = persistedState.TargetStatus.Merge(TargetStatus);
                }
            }
            else {
                TransformDatabase.CreateForTransform(this);
            }
            var normalizedDbTargetStatus = TargetStatus?.Normalize() ?? new TransformTargetStatusIndex();
            TargetStatus = normalizedDbTargetStatus;
            TransformDatabase.Open(DatabaseFilePath).SaveState(this);
        }

        /// <summary>
        /// Creates effective runtime filter settings from the canonical contract scope.
        /// </summary>
        internal static FilterSettings CreateFilterSettings(TransformContractScope scope) =>
            new() {
                IncludedPatterns = [.. scope?.Include ?? []],
                ExcludedPatterns = [.. scope?.Exclude ?? []],
                ExcludeNestedRepos = scope?.IncludeNestedRepos != true,
                ExcludeTemp = scope?.IncludeTemp != true
            };

        /// <summary>
        /// Resolves all individual transform targets from the specified target entries,
        /// loading existing artifacts from disk when available.
        /// </summary>
        private OrderedDictionary<string, TransformTarget> ResolveTransformTargets(
            TargetCatalog targetCatalog)
        {
            var workspaceRoot = WorkspaceMetadata.WorkspaceRoot;
            var result = new OrderedDictionary<string, TransformTarget>();
            foreach (var entry in targetCatalog.Targets) {
                var localPath = TargetPathResolver.ResolveTargetLocalPath(entry.LocalPath, workspaceRoot);
                var resolvedPath = TargetPathResolver.ResolveTransformProjectPath(entry, localPath, workspaceRoot);
                var transformTarget = new TransformTarget {
                    Root = this,
                    Id = entry.Id,
                    Kind = entry.Kind,
                    Labels = [.. entry.Labels],
                    WriteBoundary = entry.WriteBoundary,
                    WorkspaceDirectory = localPath,
                    WorkspaceRoot = workspaceRoot,
                    ProjectPath = resolvedPath,
                    FilterSettings = new() {
                        ExcludeNestedRepos = FilterSettings.ExcludeNestedRepos,
                        ExcludeTemp = FilterSettings.ExcludeTemp
                    }
                };
                result[entry.Id] = transformTarget;
            }
            return result;
        }

    }
}
