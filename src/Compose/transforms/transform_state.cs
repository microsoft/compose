////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_state.cs
//
//  Abstract:
//      The source code transform state model.
//


using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Persisted root state for a transform.
    /// </summary>
    internal sealed record TransformState
    {
        /// <summary>
        /// The transform identifier.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// The friendly transform name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// The persisted creation/plan status.
        /// </summary>
        public TransformLifecycleStatus Status { get; init; } = TransformLifecycleStatus.Pending;

        /// <summary>
        /// The UTC creation timestamp.
        /// </summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>
        /// The UTC update timestamp.
        /// </summary>
        public DateTime UpdatedAt { get; init; }

        /// <summary>
        /// Compose-managed transform queue state.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformQueueState QueueState { get; init; }

        /// <summary>
        /// Cumulative latest outcome index for all known transform targets.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformTargetStatusIndex TargetStatus { get; init; }

        /// <summary>
        /// JSON serialization options for transform state projections.
        /// </summary>
        internal static JsonSerializerOptions SerializerOptions { get; } = new(Settings.DefaultSerializerOptions) {
            WriteIndented = true,
            Converters = {
                new JsonStringEnumConverter<ExecutionDecisionKind>(allowIntegerValues: false)
            }
        };

    }

    /// <summary>
    /// Derived current-status index for transform targets.
    /// </summary>
    internal sealed record TransformTargetStatusIndex
    {
        /// <summary>
        /// UTC timestamp when the target status index was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; init; }

        /// <summary>
        /// Compact current-state entries keyed by target id.
        /// </summary>
        public List<TransformTargetStatusEntry> Targets { get; init; } = [];

        /// <summary>
        /// Status counts derived from the target entries.
        /// </summary>
        [JsonIgnore]
        public TransformTargetStatusIndexCounts Counts => TransformTargetStatusIndexCounts.FromTargets(Targets);

        /// <summary>
        /// Returns a canonical copy suitable for deterministic persistence.
        /// </summary>
        internal TransformTargetStatusIndex Normalize() =>
            this with {
                UpdatedAt = UpdatedAt?.ToUniversalTime(),
                Targets = [.. (Targets ?? [])
                    .Where(target => target is not null && !string.IsNullOrWhiteSpace(target.TargetId))
                    .Select(target => target.Normalize())
                    .GroupBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.OrderByDescending(target => target.UpdatedAt ?? DateTime.MinValue).First())
                    .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)]
            };

        /// <summary>
        /// Returns a copy with the supplied entry replacing the current entry for that target.
        /// </summary>
        internal TransformTargetStatusIndex Upsert(TransformTargetStatusEntry entry)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.TargetId)) {
                return Normalize();
            }
            var normalizedEntry = entry.Normalize();
            var entries = new List<TransformTargetStatusEntry>((Targets ?? []).Where(target =>
                !string.Equals(target.TargetId, normalizedEntry.TargetId, StringComparison.OrdinalIgnoreCase)))
            {
              normalizedEntry
            };
            return (this with {
                UpdatedAt = DateTime.UtcNow,
                Targets = entries
            }).Normalize();
        }

        /// <summary>
        /// Merges another target-status index, keeping the newest row per target.
        /// </summary>
        internal TransformTargetStatusIndex Merge(TransformTargetStatusIndex other)
        {
            if (other is null) {
                return Normalize();
            }
            return new TransformTargetStatusIndex {
                UpdatedAt = new[] { UpdatedAt, other.UpdatedAt }
                    .Where(value => value is not null)
                    .OrderByDescending(value => value)
                    .FirstOrDefault(),
                Targets = [.. (Targets ?? []).Concat(other.Targets ?? [])]
            }.Normalize();
        }

        /// <summary>
        /// Rebuilds the compact current-state index from persisted target state, resolved targets, and the latest queue state.
        /// </summary>
        internal static TransformTargetStatusIndex Reconcile(
            TransformTargetStatusIndex existing,
            IEnumerable<TransformTarget> targets,
            TransformQueueState queueState)
        {
            var index = (existing ?? new TransformTargetStatusIndex()).Normalize();
            foreach (var target in targets ?? []) {
                var entry = TransformTargetStatusEntry.FromTarget(target);
                var existingEntry = index.GetTarget(target.Id);
                if (existingEntry is null
                    || entry.ToBackgroundTaskStatus() is not BackgroundTaskStatus.Planned
                    || entry.DecisionKind is not null) {
                    index = index.Upsert(entry);
                }
            }
            foreach (var item in (queueState?.Normalize().Items ?? [])
                .Where(item => item.ItemKind is TransformQueueItemKind.Target)) {
                index = index.Upsert(TransformTargetStatusEntry.FromQueueItem(
                    item,
                    index.GetTarget(item.TargetId)));
            }
            return index.Normalize();
        }

        /// <summary>
        /// Returns the target status entry with the supplied id, if present.
        /// </summary>
        internal TransformTargetStatusEntry GetTarget(string targetId) =>
            (Targets ?? []).FirstOrDefault(target =>
                string.Equals(target.TargetId, targetId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Compact derived current-state row for one transform target.
    /// </summary>
    internal sealed record TransformTargetStatusEntry
    {
        /// <summary>
        /// Stable target id.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Current target status as a normalized lower-case token.
        /// </summary>
        public string Status { get; init; } = "planned";

        /// <summary>
        /// Current decision, if any.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }

        /// <summary>
        /// Canonical issue tags attached to the latest target attention signal.
        /// </summary>
        public List<string> Tags { get; init; } = [];

        /// <summary>
        /// UTC timestamp when this entry was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; init; }

        /// <summary>
        /// Returns a canonical target status entry.
        /// </summary>
        internal TransformTargetStatusEntry Normalize() =>
            this with {
                TargetId = TargetId?.Trim(),
                Status = NormalizeStatus(Status),
                Tags = StringUtils.ToKebabCase(Tags),
                UpdatedAt = UpdatedAt?.ToUniversalTime()
            };

        /// <summary>
        /// Creates a target status entry from the resolved target's persisted execution snapshot.
        /// </summary>
        internal static TransformTargetStatusEntry FromTarget(TransformTarget target)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            return new TransformTargetStatusEntry {
                TargetId = target.Id,
                Status = ToStatusToken(BackgroundTaskStatus.Planned),
                DecisionKind = null,
                Tags = [],
                UpdatedAt = null
            }.Normalize();
        }

        /// <summary>
        /// Creates a target status entry from a target execution artifact.
        /// </summary>
        internal static TransformTargetStatusEntry FromExecutionState(string targetId, TargetExecutionState state)
        {
            var decision = state?.DecisionKind;
            return new TransformTargetStatusEntry {
                TargetId = targetId,
                Status = ToStatusToken(GetStatusFromDecision(decision, state)),
                DecisionKind = decision,
                Tags = state?.DecisionTags ?? [],
                UpdatedAt = state?.UpdatedAt
                    ?? state?.CompletedAt
                    ?? state?.LastActivityAt
                    ?? state?.StartedAt
            }.Normalize();
        }

        /// <summary>
        /// Creates a target status entry from a queue item transition.
        /// </summary>
        internal static TransformTargetStatusEntry FromQueueItem(
            TransformQueueItemState item,
            TransformTargetStatusEntry existing = null)
        {
            ArgumentNullException.ThrowIfNull(item, nameof(item));
            var queueStatus = item.Status?.Trim().ToLowerInvariant();
            var status = queueStatus switch {
                TransformQueueItemStatus.Pending => ToStatusToken(BackgroundTaskStatus.Queued),
                TransformQueueItemStatus.Claimed => TransformQueueStateSemantics.IsActiveClaim(item)
                    ? ToStatusToken(BackgroundTaskStatus.Running)
                    : ToStatusToken(BackgroundTaskStatus.Blocked),
                TransformQueueItemStatus.Done => ToStatusToken(BackgroundTaskStatus.Completed),
                TransformQueueItemStatus.Blocked => ToStatusToken(BackgroundTaskStatus.Blocked),
                TransformQueueItemStatus.Failed => ToStatusToken(BackgroundTaskStatus.Failed),
                TransformQueueItemStatus.Canceled => ToStatusToken(BackgroundTaskStatus.Canceled),
                _ => existing?.Status ?? ToStatusToken(BackgroundTaskStatus.Planned)
            };
            var decision = queueStatus switch {
                TransformQueueItemStatus.Done => ExecutionDecisionKind.Done,
                TransformQueueItemStatus.Blocked => ExecutionDecisionKind.Blocked,
                TransformQueueItemStatus.Failed => ExecutionDecisionKind.Failed,
                TransformQueueItemStatus.Canceled => ExecutionDecisionKind.Canceled,
                _ => existing?.DecisionKind
            };
            return new TransformTargetStatusEntry {
                TargetId = item.TargetId,
                Status = status,
                DecisionKind = decision,
                Tags = existing?.Tags ?? [],
                UpdatedAt = item.CompletedAt
                    ?? item.ClaimedAt
                    ?? DateTime.UtcNow
            }.Normalize();
        }

        /// <summary>
        /// Converts a persisted target status token into the shared status enum.
        /// </summary>
        internal BackgroundTaskStatus ToBackgroundTaskStatus() =>
            Status switch {
                "idle" => BackgroundTaskStatus.Idle,
                "queued" => BackgroundTaskStatus.Queued,
                "running" => BackgroundTaskStatus.Running,
                "completed" => BackgroundTaskStatus.Completed,
                "blocked" => BackgroundTaskStatus.Blocked,
                "failed" => BackgroundTaskStatus.Failed,
                "canceled" => BackgroundTaskStatus.Canceled,
                _ => BackgroundTaskStatus.Planned
            };

        /// <summary>
        /// Converts a shared background status into the persisted target-status status token.
        /// </summary>
        internal static string ToStatusToken(BackgroundTaskStatus status) =>
            status.ToString().ToLowerInvariant();

        /// <summary>
        /// Converts a decision and execution snapshot into the persisted target-status status.
        /// </summary>
        private static BackgroundTaskStatus GetStatusFromDecision(
            ExecutionDecisionKind? decision,
            TargetExecutionState state) =>
            decision switch {
                ExecutionDecisionKind.Failed => BackgroundTaskStatus.Failed,
                ExecutionDecisionKind.Canceled => BackgroundTaskStatus.Canceled,
                ExecutionDecisionKind.Blocked => BackgroundTaskStatus.Blocked,
                ExecutionDecisionKind.Done => BackgroundTaskStatus.Completed,
                _ when state?.CompletedAt is not null || state?.CompletedPassCount > 0 => BackgroundTaskStatus.Idle,
                _ => BackgroundTaskStatus.Planned
            };

        /// <summary>
        /// Normalizes a target-status status token for persistence and comparison.
        /// </summary>
        private static string NormalizeStatus(string status) =>
            status?.Trim().ToLowerInvariant() switch {
                "idle" => "idle",
                "queued" => "queued",
                "running" => "running",
                "completed" => "completed",
                "blocked" => "blocked",
                "failed" => "failed",
                "canceled" => "canceled",
                _ => "planned"
            };

    }

    /// <summary>
    /// Counts targets in the current-status index.
    /// </summary>
    internal sealed record TransformTargetStatusIndexCounts
    {
        /// <summary>
        /// Number of targets that have not started execution.
        /// </summary>
        public int Planned { get; init; }

        /// <summary>
        /// Number of targets with resumable persisted execution state but no active task.
        /// </summary>
        public int Idle { get; init; }

        /// <summary>
        /// Number of targets waiting in the current/latest queue execution.
        /// </summary>
        public int Queued { get; init; }

        /// <summary>
        /// Number of targets currently claimed or running.
        /// </summary>
        public int Running { get; init; }

        /// <summary>
        /// Number of targets that completed execution.
        /// </summary>
        public int Completed { get; init; }

        /// <summary>
        /// Number of targets blocked on operator or planner input.
        /// </summary>
        public int Blocked { get; init; }

        /// <summary>
        /// Number of targets that failed.
        /// </summary>
        public int Failed { get; init; }

        /// <summary>
        /// Number of targets intentionally stopped.
        /// </summary>
        public int Canceled { get; init; }

        /// <summary>
        /// Total number of counted target-status entries.
        /// </summary>
        public int Total => Planned + Idle + Queued + Running + Completed + Blocked + Failed + Canceled;

        /// <summary>
        /// Counts target-status entries by their persisted status.
        /// </summary>
        internal static TransformTargetStatusIndexCounts FromTargets(IEnumerable<TransformTargetStatusEntry> targets)
        {
            var entries = (targets ?? []).ToList();
            return new TransformTargetStatusIndexCounts {
                Planned = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Planned),
                Idle = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Idle),
                Queued = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Queued),
                Running = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Running),
                Completed = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Completed),
                Blocked = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Blocked),
                Failed = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Failed),
                Canceled = entries.Count(target => target.ToBackgroundTaskStatus() is BackgroundTaskStatus.Canceled)
            };
        }
    }

    /// <summary>
    /// Durable decision for target execution.
    /// </summary>
    internal enum ExecutionDecisionKind
    {
        /// <summary>
        /// Execution can continue autonomously from persisted state.
        /// </summary>
        Resume,

        /// <summary>
        /// Execution is blocked until additional user or operator attention is provided.
        /// </summary>
        Blocked,

        /// <summary>
        /// Execution failed unexpectedly.
        /// </summary>
        Failed,

        /// <summary>
        /// Execution drained cleanly.
        /// </summary>
        Done,

        /// <summary>
        /// Execution was intentionally stopped, rather than decided by the controller.
        /// </summary>
        Canceled
    }

    /// <summary>
    /// Persisted execution state for a single transform target.
    /// </summary>
    internal sealed record TargetExecutionState
    {
        /// <summary>
        /// Transform iteration that owns the current target execution state.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Persisted transformer agent session id, if any.
        /// </summary>
        public string AgentSessionId { get; init; }

        /// <summary>
        /// The last persisted decision for the current execution state.
        /// </summary>
        public ExecutionDecisionKind? DecisionKind { get; init; }

        /// <summary>
        /// Human-readable outcome reported by the persisted decision.
        /// </summary>
        public string DecisionOutcome { get; init; }

        /// <summary>
        /// Canonical issue tags assigned by the latest decision.
        /// </summary>
        public List<string> DecisionTags { get; init; } = [];

        /// <summary>
        /// The number of completed target execution passes captured in the current snapshot.
        /// </summary>
        public int CompletedPassCount { get; init; }

        /// <summary>
        /// Monotonic target-local source revision. It advances only when a target execution
        /// pass produces source changes.
        /// </summary>
        public int SourceRevision { get; init; }

        /// <summary>
        /// When the latest completed target execution pass finished.
        /// </summary>
        public DateTime? LastActivityAt { get; init; }

        /// <summary>
        /// When the latest target execution pass that produced code changes completed.
        /// </summary>
        public DateTime? LastChangeAt { get; init; }

        /// <summary>
        /// Human-readable summary of the latest completed target execution pass.
        /// </summary>
        public string LastPassSummary { get; init; }

        /// <summary>
        /// Durable changed-file ledger for the current execution snapshot.
        /// </summary>
        public List<FileTransform> ChangedFiles { get; init; } = [];

        /// <summary>
        /// The most recent structured validation results captured for the target.
        /// </summary>
        public List<TransformValidationResult> LatestValidationResults { get; init; } = [];

        /// <summary>
        /// When the latest validation pass completed.
        /// </summary>
        public DateTime? LastValidationAt { get; init; }

        /// <summary>
        /// Whether the latest validation pass completed successfully.
        /// </summary>
        public bool? LastValidationPassed { get; init; }

        /// <summary>
        /// Human-readable summary of the latest validation pass.
        /// </summary>
        public string LastValidationSummary { get; init; }

        /// <summary>
        /// Compact semantic progress signature for the latest decision blockers.
        /// </summary>
        public string DecisionProgressSignature { get; init; }

        /// <summary>
        /// Consecutive decision count with no semantic blocker progress.
        /// </summary>
        public int NoProgressPassCount { get; init; }

        /// <summary>
        /// Per-blocker semantic progress state from the latest decision.
        /// </summary>
        public List<TargetDecisionProgressBlocker> DecisionProgressBlockers { get; init; } = [];

        /// <summary>
        /// When the decision progress signature last changed.
        /// </summary>
        public DateTime? LastProgressSignatureAt { get; init; }

        /// <summary>
        /// When the current or last task instance started.
        /// </summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>
        /// When the current or last task instance completed.
        /// </summary>
        public DateTime? CompletedAt { get; init; }

        /// <summary>
        /// When this execution state snapshot was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; init; }

        /// <summary>
        /// JSON serialization options for target execution state projections.
        /// </summary>
        internal static JsonSerializerOptions SerializerOptions { get; } = new(Settings.DefaultSerializerOptions) {
            WriteIndented = true,
            Converters = {
                new JsonStringEnumConverter<ExecutionDecisionKind>(allowIntegerValues: false)
            }
        };
    }

    /// <summary>
    /// Persisted semantic no-progress state for one active decision blocker.
    /// </summary>
    internal sealed record TargetDecisionProgressBlocker
    {
        /// <summary>
        /// Stable blocker identity.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Decision reason code associated with the blocker.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Canonical issue tag associated with the blocker.
        /// </summary>
        public string IssueTag { get; init; }

        /// <summary>
        /// Remaining blocker severity score.
        /// </summary>
        public int Score { get; init; }

        /// <summary>
        /// Consecutive decisions where this blocker remained without a lower score.
        /// </summary>
        public int StaleCount { get; init; }

        /// <summary>
        /// Human-readable blocker summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// When this blocker key was first seen in the current progress window.
        /// </summary>
        public DateTime FirstSeenAt { get; init; }

        /// <summary>
        /// When this blocker key was last seen.
        /// </summary>
        public DateTime LastSeenAt { get; init; }
    }
}
