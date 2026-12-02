////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      catalog_models.cs
//
//  Abstract:
//      Root Compose catalog read and write models.
//

using System;
using System.Collections.Generic;

namespace Compose.Storage
{
    /// <summary>
    /// Root catalog row for a known source workspace.
    /// </summary>
    internal sealed record WorkspaceRecord
    {
        /// <summary>
        /// Stable workspace id derived from the canonical workspace root.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Canonical source workspace root.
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
        /// Current branch observed for the workspace, when available.
        /// </summary>
        public string Branch { get; init; }

        /// <summary>
        /// HEAD commit observed for the workspace, when available.
        /// </summary>
        public string HeadCommit { get; init; }

        /// <summary>
        /// Default branch inferred for the workspace, when available.
        /// </summary>
        public string DefaultBranch { get; init; }

        /// <summary>
        /// Primary git remote name, when available.
        /// </summary>
        public string PrimaryRemoteName { get; init; }

        /// <summary>
        /// Primary git remote URL, when available.
        /// </summary>
        public string PrimaryRemoteUrl { get; init; }

        /// <summary>
        /// Human-readable workspace display name.
        /// </summary>
        public string DisplayName { get; init; }

        /// <summary>
        /// UTC time when this workspace row was first created.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// UTC time when this workspace row was last updated.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// UTC time when this workspace was last observed by Compose.
        /// </summary>
        public DateTime LastSeenAt { get; init; }
    }

    /// <summary>
    /// Root catalog row for a known transform.
    /// </summary>
    internal sealed record TransformRecord
    {
        /// <summary>
        /// Stable UUIDv7 transform id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Owning workspace id, when known.
        /// </summary>
        public string WorkspaceId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Absolute directory containing this transform's state.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Absolute path to this transform's SQLite database.
        /// </summary>
        public string DatabasePath { get; init; }

        /// <summary>
        /// Cached aggregate transform status.
        /// </summary>
        public string CurrentStatus { get; init; }

        /// <summary>
        /// Cached user-facing status label.
        /// </summary>
        public string StatusLabel { get; init; }

        /// <summary>
        /// Cached user-facing status tone.
        /// </summary>
        public string StatusTone { get; init; }

        /// <summary>
        /// Cached number of transform targets.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Cached number of completed transform targets.
        /// </summary>
        public int CompletedTargetCount { get; init; }

        /// <summary>
        /// Cached number of changed files.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// UTC time when this transform row was first created.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// UTC time when this transform row was last updated.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// UTC time when this transform was last opened or refreshed.
        /// </summary>
        public DateTime LastOpenedAt { get; init; }
    }

    /// <summary>
    /// Root catalog ownership and cleanup state for one Copilot session.
    /// </summary>
    internal sealed record TransformSessionRecord(
        string TransformId,
        string SessionId,
        string ConfigDirectory,
        DateTime CreatedAt,
        DateTime? DeletePendingAt,
        int DeleteAttemptCount,
        string LastDeleteError);

    /// <summary>
    /// Root catalog snapshot used by dashboard and tests.
    /// </summary>
    internal sealed record CatalogSnapshot
    {
        /// <summary>
        /// Known workspace catalog rows.
        /// </summary>
        public IReadOnlyList<WorkspaceRecord> Workspaces { get; init; } = [];

        /// <summary>
        /// Known transform catalog rows.
        /// </summary>
        public IReadOnlyList<TransformRecord> Transforms { get; init; } = [];
    }
}
