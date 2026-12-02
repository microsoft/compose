////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_status.cs
//
//  Abstract:
//      Shared transform status values.
//

using System;
using System.Collections.Generic;
using System.Linq;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Shared named count.
    /// </summary>
    internal sealed record TransformCount
    {
        /// <summary>
        /// Count label.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Count value.
        /// </summary>
        public int Count { get; init; }
    }

    /// <summary>
    /// Current transform lifecycle status.
    /// </summary>
    internal sealed record TransformStatusSnapshot
    {
        /// <summary>
        /// Resource operation.
        /// </summary>
        public string Operation { get; init; } = "status";

        /// <summary>
        /// Transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Latest iteration represented by the aggregate status.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Total target count.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Whether Settings synthesized the sole target.
        /// </summary>
        public bool ImplicitTarget { get; init; }

        /// <summary>
        /// Aggregate status; Running reflects active iteration queue work.
        /// </summary>
        public BackgroundTaskStatus CurrentStatus { get; init; }

        /// <summary>
        /// Whether requested cancellation still has active queue work to stop.
        /// </summary>
        public bool CancellationPending { get; init; }

        /// <summary>
        /// Retry availability for the latest failed or canceled iteration; otherwise null.
        /// </summary>
        public TransformIterationRetryContext Retry { get; init; }

        /// <summary>
        /// Target status counts.
        /// </summary>
        public TransformTargetStatusCounts TargetStatusCounts { get; init; }

        /// <summary>
        /// Completed-target percentage.
        /// </summary>
        public double ProgressPercentage { get; init; }

        /// <summary>
        /// Unfiltered content availability for dashboard navigation.
        /// </summary>
        public TransformDashboardContent Content { get; init; }

        /// <summary>
        /// Highest event sequence included in this snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }
    }

    /// <summary>
    /// Content-backed dashboard pages, independent of execution mode.
    /// </summary>
    internal sealed record TransformDashboardContent
    {
        /// <summary>
        /// A saved contract exists.
        /// </summary>
        public bool Transform { get; init; }
        /// <summary>
        /// Changes or validation findings are available for review.
        /// </summary>
        public bool Review { get; init; }
        /// <summary>
        /// Captured changed files exist.
        /// </summary>
        public bool Diff { get; init; }
        /// <summary>
        /// Pattern, issue, or validation evidence exists.
        /// </summary>
        public bool Evidence { get; init; }
        /// <summary>
        /// Events, targets, or an iteration exist.
        /// </summary>
        public bool Progress { get; init; }
    }

    /// <summary>
    /// Transform status reads.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads current transform lifecycle status.
        /// </summary>
        internal TransformStatusSnapshot GetTransformStatus(string idOrName)
        {
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var targetStatus = database.LoadTargetStatusIndex();
                var queueState = transform.QueueState;
                var counts = CountTargetStatuses(targetStatus);
                var currentStatus = GetCurrentAggregateStatus(targetStatus, queueState);
                var running = currentStatus is BackgroundTaskStatus.Running;
                var lastEventSequence = database.LoadLastEventSequence(transform.Id);
                var hasCurrentContract = database.LoadContractMetadataOrDefault() is not null;
                var contract = transform.LoadTransformContract();
                var content = database.LoadDashboardContent(transform.Id, running);
                var validationFindings = !content.Review && !running && contract is not null
                    && database.HasReviewValidationFindings(transform.Id, contract.Validations);
                content = content with {
                    Transform = hasCurrentContract,
                    Review = content.Review || !running && content.Diff || validationFindings,
                    Evidence = content.Evidence || validationFindings
                        || (targetStatus.Counts.Total > 0 && contract is not null
                            && (contract.Validations.Count > 0
                                || contract.ExpectedPatterns.Count > 0
                                || contract.ForbiddenPatterns.Count > 0)),
                    Progress = lastEventSequence > 0 || targetStatus.Counts.Total > 0
                        || queueState?.IterationId is not null
                };
                if (!running && (queueState.Cancellation is TransformCancellation.SkipReview
                    || queueState.Items.Any(item => item.Cancellation is TransformCancellation.SkipReview))) {
                    var included = database.LoadReviewTargetIds(transform);
                    content = content with {
                        Review = included.Count > 0
                            && (database.LoadCurrentFileDiffs(transform, included).Count > 0
                                || LoadTransformReviewValidationFindings(database, transform, null, included).Count > 0)
                    };
                }
                return new TransformStatusSnapshot {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    IterationId = queueState?.IterationId,
                    TargetCount = targetStatus.Counts.Total,
                    ImplicitTarget = UsesImplicitTarget(
                        targetStatus.Targets.Select(target => target.TargetId)),
                    CurrentStatus = currentStatus,
                    CancellationPending = running && queueState.Items.Any(item =>
                        item.Status is TransformQueueItemStatus.Pending or TransformQueueItemStatus.Claimed
                        && (item.ItemKind is TransformQueueItemKind.Target
                            ? TransformQueueStateSemantics.MergeCancellation(queueState.Cancellation, item.Cancellation) is not null
                            : queueState.Cancellation is TransformCancellation.SkipReview)),
                    Retry = queueState?.IterationId is long iterationId
                        && TransformQueueStateSemantics.ResolveRootState(queueState) is "failed" or "canceled"
                        ? new TransformIterationRetryContext(
                            iterationId, TransformQueueStateSemantics.RetryUnavailableReason(queueState))
                        : null,
                    TargetStatusCounts = counts,
                    ProgressPercentage = targetStatus.Counts.Total == 0
                        ? 0
                        : Math.Min((double)targetStatus.Counts.Completed / targetStatus.Counts.Total * 100.0, 100.0),
                    Content = content,
                    LastEventSequence = lastEventSequence
                };
            });
        }
    }

    /// <summary>
    /// User-facing display status derived from raw transform execution state.
    /// </summary>
    internal sealed record TransformStatusPresentation
    {
        /// <summary>
        /// Stable normalized presentation state.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// User-facing display label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Visual tone for user interfaces.
        /// </summary>
        public string Tone { get; init; }

        /// <summary>
        /// Icon identifier for user interfaces.
        /// </summary>
        public string Icon { get; init; }

        /// <summary>
        /// Short explanatory summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Raw machine status this presentation was derived from.
        /// </summary>
        public string RawStatus { get; init; }
    }

    /// <summary>
    /// User-facing display status derived from raw queue state.
    /// </summary>
    internal sealed record TransformQueueStatePresentation
    {
        /// <summary>
        /// Stable normalized presentation state.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// User-facing display label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Compact display label for dense surfaces.
        /// </summary>
        public string ShortLabel { get; init; }

        /// <summary>
        /// Visual tone for user interfaces.
        /// </summary>
        public string Tone { get; init; }

        /// <summary>
        /// Short explanatory summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Raw machine state this presentation was derived from.
        /// </summary>
        public string RawState { get; init; }

        /// <summary>
        /// User-facing labels for raw queue counters.
        /// </summary>
        public IReadOnlyList<TransformQueueCountPresentation> Counts { get; init; }
    }

    /// <summary>
    /// User-facing label for one raw queue counter.
    /// </summary>
    internal sealed record TransformQueueCountPresentation
    {
        /// <summary>
        /// Raw counter key.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// User-facing counter label.
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// Current counter value.
        /// </summary>
        public int Count { get; init; }

        /// <summary>
        /// Visual tone for user interfaces.
        /// </summary>
        public string Tone { get; init; }
    }

    /// <summary>
    /// Shared queue status presentation rules.
    /// </summary>
    internal static class TransformQueuePresentations
    {
        /// <summary>
        /// Builds queue-level presentation from raw aggregate state and counters.
        /// </summary>
        public static TransformQueueStatePresentation ForQueue(
            string rawState,
            TransformQueueCounts counts,
            TransformQueueClaimHealth claimHealth)
        {
            counts ??= new TransformQueueCounts();
            claimHealth ??= new TransformQueueClaimHealth();
            if (rawState is "running") {
                return Create("active", "Active", "Active", "info",
                    "Iteration work is still running.", rawState, counts, claimHealth);
            }
            if (counts.Failed > 0) {
                return Create(
                    "failed",
                    "Failed",
                    "Failed",
                    "error",
                    $"{counts.Failed} queue work item(s) failed.",
                    rawState,
                    counts,
                    claimHealth);
            }
            if (counts.Canceled > 0 || rawState is "canceled") {
                return Create("canceled", "Canceled", "Canceled", "error",
                    "Execution work was stopped.", rawState, counts, claimHealth);
            }
            if (counts.Blocked > 0) {
                return Create(
                    "blocked",
                    "Blocked",
                    "Blocked",
                    "warning",
                    $"{counts.Blocked} queue item(s) blocked on user or planner guidance.",
                    rawState,
                    counts,
                    claimHealth);
            }
            if (claimHealth.StaleClaimCount > 0) {
                return Create(
                    "stale",
                    "Stale claims",
                    "Stale",
                    "warning",
                    $"{claimHealth.StaleClaimCount} claimed queue item(s) have expired leases.",
                    rawState,
                    counts,
                    claimHealth);
            }
            if (counts.Claimed > 0 || counts.Pending > 0) {
                return Create(
                    "active",
                    "Active",
                    "Active",
                    "info",
                    "The queue is actively processing or waiting to claim work items.",
                    rawState,
                    counts,
                    claimHealth);
            }
            if (counts.Done > 0) {
                return Create(
                    "complete",
                    "Complete",
                    "Complete",
                    "success",
                    "All queued work items completed.",
                    rawState,
                    counts,
                    claimHealth);
            }
            return Create(
                "idle",
                "Idle",
                "Idle",
                "neutral",
                "No queued work is active.",
                rawState,
                counts,
                claimHealth);
        }

        /// <summary>
        /// Creates a queue state presentation and attaches the shared counter presentations.
        /// </summary>
        private static TransformQueueStatePresentation Create(
            string state,
            string label,
            string shortLabel,
            string tone,
            string summary,
            string rawState,
            TransformQueueCounts counts,
            TransformQueueClaimHealth claimHealth) =>
            new() {
                State = state,
                Label = label,
                ShortLabel = shortLabel,
                Tone = tone,
                Summary = summary,
                RawState = rawState,
                Counts = [
                    Count("pending", "Pending", counts.Pending, counts.Pending > 0 ? "warning" : "neutral"),
                    Count("claimed", "Claimed", counts.Claimed, counts.Claimed > 0 ? "info" : "neutral"),
                    Count("done", "Done", counts.Done, counts.Done > 0 ? "success" : "neutral"),
                    Count("failed", "Failed", counts.Failed, counts.Failed > 0 ? "error" : "neutral"),
                    Count("canceled", "Canceled", counts.Canceled, counts.Canceled > 0 ? "error" : "neutral"),
                    Count("blocked", "Blocked", counts.Blocked, counts.Blocked > 0 ? "warning" : "neutral"),
                    Count("stale", "Stale", claimHealth.StaleClaimCount, claimHealth.StaleClaimCount > 0 ? "warning" : "neutral")
                ]
            };

        /// <summary>
        /// Creates a user-facing presentation for a raw queue counter.
        /// </summary>
        private static TransformQueueCountPresentation Count(
            string key,
            string label,
            int count,
            string tone) =>
            new() {
                Key = key,
                Label = label,
                Count = count,
                Tone = tone
            };
    }

    /// <summary>
    /// Shared transform status presentation rules.
    /// </summary>
    internal static class TransformStatusPresentations
    {
        /// <summary>
        /// Builds transform-level presentation from raw aggregate state.
        /// </summary>
        public static TransformStatusPresentation ForTransform(
            BackgroundTaskStatus currentStatus,
            TransformTargetStatusCounts counts = null,
            int failedValidationCount = 0,
            int issueEvidenceAttentionCount = 0,
            int degradedFileEvidenceCount = 0,
            bool existingChangesOnly = false)
        {
            if (currentStatus is BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running) {
                return Create("in_progress", "Transform in progress", "info", "play-circle",
                    "The transform is actively processing work items.", currentStatus.ToString());
            }
            return currentStatus switch {
                BackgroundTaskStatus.Planned => Create("ready", "Transform ready", "info", "checklist",
                    "The transform is ready to be queued or run.", currentStatus.ToString()),
                BackgroundTaskStatus.Idle => Create("idle", "Transform idle", "neutral", "pause-circle",
                    "The transform is not currently running.", currentStatus.ToString()),
                BackgroundTaskStatus.Failed => Create("failed", "Transform failed", "error", "x-circle",
                    "The transform ended with execution failures.", currentStatus.ToString()),
                BackgroundTaskStatus.Canceled => Create("canceled", "Transform canceled", "error", "stop-circle",
                    "Execution was stopped. Captured changes may still be available for review.", currentStatus.ToString()),
                _ when failedValidationCount > 0 => NeedsReview(currentStatus.ToString(),
                    "Review validation failures before considering the transform complete."),
                _ when issueEvidenceAttentionCount > 0 => NeedsReview(currentStatus.ToString(),
                    $"{StringUtils.CountedClause(issueEvidenceAttentionCount, "issue evidence row", "needs", "need")} attention."),
                _ when degradedFileEvidenceCount > 0 => NeedsReview(currentStatus.ToString(),
                    $"{StringUtils.CountedClause(degradedFileEvidenceCount, "target", "has", "have")} degraded file evidence."),
                BackgroundTaskStatus.Completed when existingChangesOnly => Create("completed", "Completed", "success", "check-circle",
                    "The existing changes have been analyzed and are ready for review.", currentStatus.ToString()),
                BackgroundTaskStatus.Completed => Create("completed", "Ready to review", "success", "check-circle",
                    "Processing finished for all selected targets. Review the changes.", currentStatus.ToString()),
                BackgroundTaskStatus.Blocked => NeedsReview(
                    currentStatus.ToString(),
                    BuildNeedsReviewSummary(currentStatus, counts)),
                _ => StatusUnavailable(currentStatus.ToString())
            };
        }

        /// <summary>
        /// Builds target-level presentation from raw target state.
        /// </summary>
        public static TransformStatusPresentation ForTarget(
            BackgroundTaskStatus status,
            ExecutionDecisionKind? decisionKind = null,
            int failedValidationCount = 0,
            int issueEvidenceAttentionCount = 0,
            bool fileEvidenceDegraded = false)
        {
            if (status is BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running) {
                return Create("in_progress", "in progress", "info", "play-circle",
                    "This target is actively processing.", status.ToString());
            }
            if (decisionKind is ExecutionDecisionKind.Failed
                || status is BackgroundTaskStatus.Failed) {
                return Create("failed", "failed", "error", "x-circle",
                    "Target execution failed.", status.ToString());
            }
            if (decisionKind is ExecutionDecisionKind.Canceled || status is BackgroundTaskStatus.Canceled) {
                return Create("canceled", "canceled", "error", "stop-circle",
                    "Target execution was stopped.", status.ToString());
            }
            if (failedValidationCount > 0) {
                return Create("needs_review", "needs review", "warning", "alert-circle",
                    "Review validation failures for this target.", status.ToString());
            }
            if (issueEvidenceAttentionCount > 0) {
                return Create("needs_review", "needs review", "warning", "metric-alert",
                    $"{StringUtils.CountedClause(issueEvidenceAttentionCount, "issue evidence row", "needs", "need")} attention.", status.ToString());
            }
            if (fileEvidenceDegraded) {
                return Create("needs_review", "needs review", "warning", "alert-circle",
                    "Review degraded file evidence for this target.", status.ToString());
            }
            if (decisionKind is ExecutionDecisionKind.Blocked || status is BackgroundTaskStatus.Blocked) {
                return Create("needs_review", "needs review", "warning", "alert-circle",
                    "Review the latest decision reason and target evidence.", status.ToString());
            }
            return status switch {
                BackgroundTaskStatus.Planned => Create("planned", "planned", "neutral", "checklist",
                    "This target has not started execution.", status.ToString()),
                BackgroundTaskStatus.Idle => Create("idle", "idle", "neutral", "pause-circle",
                    "This target is not currently running.", status.ToString()),
                BackgroundTaskStatus.Completed => Create("completed", "ready to review", "success", "check-circle",
                    "Processing finished for this target. Review the changes.", status.ToString()),
                _ => StatusUnavailable(status.ToString())
            };
        }

        /// <summary>
        /// Builds a display state for unavailable status data.
        /// </summary>
        public static TransformStatusPresentation StatusUnavailable(string rawStatus = null) =>
            Create("unavailable", "Status unavailable", "warning", "shield-alert",
                "Status data could not be loaded.", rawStatus);

        /// <summary>
        /// Creates the standard transform-level needs-review presentation.
        /// </summary>
        private static TransformStatusPresentation NeedsReview(string rawStatus, string summary) =>
            Create("needs_review", "Transform needs review", "warning", "alert-circle", summary, rawStatus);

        /// <summary>
        /// Builds the transform-level needs-review summary from target status counts.
        /// </summary>
        private static string BuildNeedsReviewSummary(
            BackgroundTaskStatus currentStatus,
            TransformTargetStatusCounts counts)
        {
            if (counts?.Blocked > 0 && counts.Failed > 0) {
                return $"Review {StringUtils.CountLabel(counts.Blocked, "target needing review", "targets needing review")} and "
                    + $"{StringUtils.CountLabel(counts.Failed, "failed target")} before continuing.";
            }
            if (counts?.Blocked > 0) {
                return $"Review {StringUtils.CountLabel(counts.Blocked, "target needing review", "targets needing review")} before continuing.";
            }
            if (counts?.Failed > 0) {
                return $"Review {StringUtils.CountLabel(counts.Failed, "failed target")} before continuing.";
            }
            return currentStatus is BackgroundTaskStatus.Failed
                ? "The latest transform iteration failed outside target execution. Review queue and iteration events before continuing."
                : "The latest transform iteration is blocked outside target execution. Review queue and iteration events before continuing.";
        }

        /// <summary>
        /// Creates a transform or target status presentation from normalized display fields.
        /// </summary>
        private static TransformStatusPresentation Create(
            string state,
            string label,
            string tone,
            string icon,
            string summary,
            string rawStatus) =>
            new() {
                State = state,
                Label = label,
                Tone = tone,
                Icon = icon,
                Summary = summary,
                RawStatus = rawStatus
            };
    }

    /// <summary>
    /// Durable status of a project transform execution.
    /// </summary>
    internal enum BackgroundTaskStatus
    {
        /// <summary>
        /// The execution is planned but has not run yet.
        /// </summary>
        Planned,

        /// <summary>
        /// The execution is tracked and resumable, but not currently running.
        /// </summary>
        Idle,

        /// <summary>
        /// The execution is queued and waiting for a concurrency slot.
        /// </summary>
        Queued,

        /// <summary>
        /// The execution is currently running.
        /// </summary>
        Running,

        /// <summary>
        /// The execution completed successfully.
        /// </summary>
        Completed,

        /// <summary>
        /// The execution is blocked and requires intervention to proceed.
        /// </summary>
        Blocked,

        /// <summary>
        /// The execution failed with an unhandled error.
        /// </summary>
        Failed,

        /// <summary>
        /// Execution was intentionally stopped.
        /// </summary>
        Canceled
    }
}
