////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_workspace.cs
//
//  Abstract:
//      Workspace-local metadata and user-data paths for Compose transforms.
//

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.Storage;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Persisted workspace metadata for a transform database.
    /// </summary>
    internal sealed record TransformWorkspaceMetadata
    {
        /// <summary>
        /// Stable local workspace key derived from the canonical workspace root.
        /// </summary>
        public string WorkspaceKey { get; init; }

        /// <summary>
        /// Canonical local workspace root used for target and evidence paths.
        /// </summary>
        public string WorkspaceRoot { get; init; }

        /// <summary>
        /// Git worktree root for the workspace, when available.
        /// </summary>
        public string GitRoot { get; init; }

        /// <summary>
        /// Git common directory shared by linked worktrees, when available.
        /// </summary>
        public string GitCommonDirectory { get; init; }

        /// <summary>
        /// HEAD commit observed for the workspace, when available.
        /// </summary>
        public string HeadCommit { get; init; }

        /// <summary>
        /// Current branch observed for the workspace, when available.
        /// </summary>
        public string Branch { get; init; }

        /// <summary>
        /// Default branch inferred from the primary remote, when available.
        /// </summary>
        public string DefaultBranch { get; init; }

        /// <summary>
        /// Primary remote name used for default branch discovery.
        /// </summary>
        public string PrimaryRemoteName { get; init; }

        /// <summary>
        /// Primary remote URL captured for workspace identity diagnostics.
        /// </summary>
        public string PrimaryRemoteUrl { get; init; }

        /// <summary>
        /// UTC timestamp when the workspace metadata was observed.
        /// </summary>
        public DateTime ObservedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Returns canonicalized metadata suitable for persistence and comparison.
        /// </summary>
        internal TransformWorkspaceMetadata Normalize()
        {
            return this with {
                WorkspaceRoot = TransformDataPaths.CanonicalizeDirectory(WorkspaceRoot),
                WorkspaceKey = string.IsNullOrWhiteSpace(WorkspaceKey)
                    ? TransformDataPaths.CreateWorkspaceKey(WorkspaceRoot)
                    : WorkspaceKey,
                GitRoot = string.IsNullOrWhiteSpace(GitRoot) ? null : TransformDataPaths.CanonicalizeDirectory(GitRoot),
                GitCommonDirectory = string.IsNullOrWhiteSpace(GitCommonDirectory) ? null : TransformDataPaths.CanonicalizeDirectory(GitCommonDirectory),
                Branch = string.IsNullOrWhiteSpace(Branch) ? null : Branch,
                DefaultBranch = string.IsNullOrWhiteSpace(DefaultBranch) ? null : DefaultBranch,
                PrimaryRemoteName = string.IsNullOrWhiteSpace(PrimaryRemoteName) ? null : PrimaryRemoteName,
                PrimaryRemoteUrl = string.IsNullOrWhiteSpace(PrimaryRemoteUrl) ? null : PrimaryRemoteUrl,
                ObservedAt = ObservedAt == default ? DateTime.UtcNow : ObservedAt.ToUniversalTime()
            };
        }

        /// <summary>
        /// Returns whether the durable workspace identity fields match.
        /// </summary>
        internal bool EquivalentTo(TransformWorkspaceMetadata other)
        {
            if (other is null) {
                return false;
            }
            var current = Normalize();
            other = other.Normalize();
            return string.Equals(current.WorkspaceKey, other.WorkspaceKey, StringComparison.Ordinal)
                && string.Equals(current.WorkspaceRoot, other.WorkspaceRoot, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.GitRoot, other.GitRoot, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.GitCommonDirectory, other.GitCommonDirectory, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.HeadCommit, other.HeadCommit, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Branch, other.Branch, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.DefaultBranch, other.DefaultBranch, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.PrimaryRemoteName, other.PrimaryRemoteName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.PrimaryRemoteUrl, other.PrimaryRemoteUrl, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Resolves Compose transform user-data paths.
    /// </summary>
    internal static class TransformDataPaths
    {
        /// <summary>
        /// File name for persisted workspace metadata beside transform state.
        /// </summary>
        private const string WorkspaceMetadataFileName = "workspace.json";

        /// <summary>
        /// Resolves the transform user-data root using CLI, settings, then OS default precedence.
        /// </summary>
        internal static string ResolveDataRoot(Settings settings = null)
            => StorageUtils.ResolveDataRoot(settings);

        /// <summary>
        /// Gets the Compose data root for the configured workspace.
        /// </summary>
        internal static string GetWorkspaceStateDirectory(Settings settings) =>
            ResolveDataRoot(settings);

        /// <summary>
        /// Gets the Compose data root for a workspace.
        /// </summary>
        internal static string GetWorkspaceStateDirectory(string dataRoot, string workspaceRoot) =>
            CanonicalizeDirectory(dataRoot);

        /// <summary>
        /// Gets the directory that contains all transforms for one workspace.
        /// </summary>
        internal static string GetTransformCollectionDirectory(string workspaceStateDirectory) =>
            StorageUtils.GetTransformCollectionDirectory(workspaceStateDirectory);

        /// <summary>
        /// Gets the state directory for one transform under a workspace state directory.
        /// </summary>
        internal static string GetTransformStateDirectory(string workspaceStateDirectory, string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            return StorageUtils.GetTransformStateDirectory(workspaceStateDirectory, transformId);
        }

        /// <summary>
        /// Gets the workspace state directory that owns a transform state directory.
        /// </summary>
        internal static string GetOwningWorkspaceStateDirectory(string transformStateDirectory)
        {
            var stateDir = CanonicalizeDirectory(transformStateDirectory);
            var transformParent = Directory.GetParent(stateDir);
            if (string.Equals(transformParent?.Name, Transform.DefaultDirectory, StringComparison.OrdinalIgnoreCase)
                && transformParent.Parent is not null) {
                return CanonicalizeDirectory(transformParent.Parent.FullName);
            }
            return stateDir;
        }

        /// <summary>
        /// Gets the dashboard process state directory under the transform data root.
        /// </summary>
        internal static string GetDashboardDirectory(Settings settings = null) =>
            StorageUtils.GetDashboardDirectory(settings);

        /// <summary>
        /// Gets the dashboard process state directory under an already resolved data root.
        /// </summary>
        internal static string GetDashboardDirectoryForDataRoot(string dataRoot) =>
            StorageUtils.GetDashboardDirectoryForDataRoot(dataRoot);

        /// <summary>
        /// Creates a stable local workspace key from a canonical workspace root.
        /// </summary>
        internal static string CreateWorkspaceKey(string workspaceRoot)
            => StorageUtils.CreateWorkspaceKey(workspaceRoot);

        /// <summary>
        /// Converts a directory path into a full, separator-normalized path.
        /// </summary>
        internal static string CanonicalizeDirectory(string path)
            => StorageUtils.CanonicalizeDirectory(path);

        /// <summary>
        /// Creates the data root and applies owner-only permissions when supported.
        /// </summary>
        internal static void EnsureDataRoot(string dataRoot)
            => StorageUtils.EnsureDataRoot(dataRoot);

        /// <summary>
        /// Persists workspace metadata beside transform state for registry rebuilds.
        /// </summary>
        internal static void SaveWorkspaceJson(string workspaceStateDirectory, TransformWorkspaceMetadata metadata)
        {
            Directory.CreateDirectory(workspaceStateDirectory);
            TrySetOwnerOnlyPermissions(workspaceStateDirectory, isDirectory: true);
            File.WriteAllText(
                Path.Combine(workspaceStateDirectory, WorkspaceMetadataFileName),
                JsonSerializer.Serialize(metadata.Normalize(), JsonOptions));
        }

        /// <summary>
        /// Returns whether a path is equal to or contained by a parent directory.
        /// </summary>
        internal static bool IsPathUnderDirectory(string childPath, string parentDirectory)
            => StorageUtils.IsPathUnderDirectory(childPath, parentDirectory);

        /// <summary>
        /// Applies owner-only file-system permissions when the platform supports Unix modes.
        /// </summary>
        private static void TrySetOwnerOnlyPermissions(string path, bool isDirectory)
            => StorageUtils.TrySetOwnerOnlyPermissions(path, isDirectory);

        /// <summary>
        /// JSON options for persisted workspace metadata.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Converters = {
                new JsonStringEnumConverter()
            }
        };
    }

    /// <summary>
    /// Captures cheap workspace metadata for a transform.
    /// </summary>
    internal static class TransformWorkspaceMetadataProvider
    {
        /// <summary>
        /// Captures the current workspace metadata using cheap Git commands only.
        /// </summary>
        internal static TransformWorkspaceMetadata Capture(Settings settings)
        {
            var workspaceRoot = TransformDataPaths.CanonicalizeDirectory(settings?.WorkspaceDirectory);
            var git = GitUtils.CaptureRepositoryMetadata(workspaceRoot);
            return new TransformWorkspaceMetadata {
                WorkspaceRoot = workspaceRoot,
                WorkspaceKey = TransformDataPaths.CreateWorkspaceKey(workspaceRoot),
                GitRoot = git.GitRoot,
                GitCommonDirectory = git.GitCommonDirectory,
                HeadCommit = git.HeadCommit,
                Branch = git.Branch,
                DefaultBranch = git.DefaultBranch,
                PrimaryRemoteName = git.PrimaryRemoteName,
                PrimaryRemoteUrl = git.PrimaryRemoteUrl,
                ObservedAt = DateTime.UtcNow
            }.Normalize();
        }
    }
}
