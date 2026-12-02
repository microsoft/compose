////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_queue.cs
//
//  Abstract:
//      Shared queue API state machine for Compose transforms.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Supported durable work-item kinds.
    /// </summary>
    internal static class TransformQueueItemKind
    {
        /// <summary>
        /// Target-scoped work.
        /// </summary>
        internal const string Target = "target";
        /// <summary>
        /// Transform-wide semantic classification work.
        /// </summary>
        internal const string Classification = "classification";
        /// <summary>
        /// Transform-wide review work.
        /// </summary>
        internal const string Review = "review";

        /// <summary>
        /// Returns whether the work kind uses coalesced request generations.
        /// </summary>
        internal static bool UsesGeneration(string itemKind) =>
            itemKind is Classification or Review;
    }

    /// <summary>
    /// Persisted transform queue status values.
    /// </summary>
    internal static class TransformQueueItemStatus
    {
        /// <summary>
        /// The queue item is available to be claimed by an executor.
        /// </summary>
        internal const string Pending = "pending";
        /// <summary>
        /// The queue item is assigned to an executor and protected by a claim token.
        /// </summary>
        internal const string Claimed = "claimed";
        /// <summary>
        /// The queue item completed successfully and was accepted by Compose.
        /// </summary>
        internal const string Done = "done";
        /// <summary>
        /// The queue item failed and can only proceed after explicit reset or a new execution.
        /// </summary>
        internal const string Failed = "failed";
        /// <summary>
        /// Work intentionally stopped by a cancellation request.
        /// </summary>
        internal const string Canceled = "canceled";
        /// <summary>
        /// The queue item needs user or planner input before it can safely continue.
        /// </summary>
        internal const string Blocked = "blocked";
        /// <summary>
        /// Reports whether queue work has reached an execution outcome.
        /// </summary>
        internal static bool IsTerminal(string status) =>
            status is Done or Failed or Canceled or Blocked;
    }

    /// <summary>
    /// Persisted operation kind used to restore iteration startup behavior.
    /// </summary>
    internal enum TransformIterationKind
    {
        /// <summary>
        /// Executes a saved transform contract.
        /// </summary>
        Run = 0,
        /// <summary>
        /// Executes captured review feedback.
        /// </summary>
        Feedback = 1,
        /// <summary>
        /// Captures and analyzes existing changes without editing source.
        /// </summary>
        Review = 2,
        /// <summary>
        /// Refines captured review inputs without recapture or source edits.
        /// </summary>
        Refine = 3
    }

    /// <summary>
    /// Original comparison endpoints and optional intent for an existing-change review.
    /// </summary>
    /// <param name="FromCommit">Requested baseline; null uses saved baselines or HEAD.</param>
    /// <param name="ToCommit">Requested endpoint; null preserves saved comparison or selects the working tree.</param>
    /// <param name="Description">Optional review intent captured before execution starts.</param>
    internal sealed record TransformExistingChangesRequest(string FromCommit, string ToCommit, string Description);

    /// <summary>
    /// Immutable startup settings; scope, contracts, guidance, and refinement inputs remain iteration-owned.
    /// </summary>
    internal sealed record TransformIterationStartup
    {
        /// <summary>
        /// Operation to repeat when this iteration is retried.
        /// </summary>
        public TransformIterationKind Kind { get; init; }

        /// <summary>
        /// Original intake parameters for existing-change analysis, when applicable.
        /// </summary>
        public TransformExistingChangesRequest ExistingChanges { get; init; }

        /// <summary>
        /// Resolved model and reasoning selection for this attempt.
        /// </summary>
        public TransformRunAgentOptions AgentOptions { get; init; }

        /// <summary>
        /// Failed or canceled source identity guarded during retry admission.
        /// </summary>
        public long? RetryOfIterationId { get; init; }
    }

    /// <summary>
    /// Latest failed or canceled iteration and its current retry availability.
    /// </summary>
    /// <param name="IterationId">Source identity required by retry submission.</param>
    /// <param name="UnavailableReason">Blocking reason, or null when retry can be requested.</param>
    internal sealed record TransformIterationRetryContext(
        long IterationId, string UnavailableReason);

    /// <summary>
    /// Persisted root queue state.
    /// </summary>
    internal sealed record TransformQueueState
    {
        /// <summary>
        /// Monotonic transform iteration id for this queue execution.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Immutable contract snapshot selected when this iteration started.
        /// </summary>
        public int? ContractRevision { get; init; }

        /// <summary>
        /// Immutable operation settings captured with iteration allocation.
        /// </summary>
        public TransformIterationStartup Startup { get; init; }

        /// <summary>
        /// Monotonic version incremented on every queue state transition.
        /// </summary>
        public int StateVersion { get; init; }

        /// <summary>
        /// The target selector used when the queue execution was started.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// How the exact target set was selected.
        /// </summary>
        public string TargetSelectionMode { get; init; } = TargetSelectionModes.Selector;

        /// <summary>
        /// Number of targets available in the catalog when the iteration started.
        /// </summary>
        public int CatalogTargetCount { get; init; }

        /// <summary>
        /// The pattern selector used when the queue execution was started.
        /// </summary>
        public string PatternSelector { get; init; } = "all";

        /// <summary>
        /// Evidence context selected for the first target pass.
        /// </summary>
        public IReadOnlyList<string> InitialContextKinds { get; init; } =
            TransformIterationContextKinds.All;

        /// <summary>
        /// The configured parallelism value requested by the caller or settings.
        /// </summary>
        public int ConfiguredParallelism { get; init; }

        /// <summary>
        /// The concrete parallelism cap after resolving auto parallelism and target count.
        /// </summary>
        public int ResolvedParallelism { get; init; }

        /// <summary>
        /// The aggregate queue execution state: idle, running, completed, failed, canceled, or blocked.
        /// </summary>
        public string State { get; init; } = "idle";

        /// <summary>
        /// Requested cancellation; null means no request.
        /// </summary>
        public TransformCancellation? Cancellation { get; init; }

        /// <summary>
        /// The persisted queue items participating in this execution.
        /// </summary>
        public List<TransformQueueItemState> Items { get; init; } = [];

        /// <summary>
        /// The UTC timestamp when this queue execution was started.
        /// </summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>
        /// The UTC timestamp when this queue execution was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; init; }

        /// <summary>
        /// Returns a canonical copy suitable for persistence and deterministic comparison.
        /// </summary>
        internal TransformQueueState Normalize() =>
            this with {
                TargetSelectionMode = TargetSelectionModes.Normalize(TargetSelectionMode),
                PatternSelector = string.IsNullOrWhiteSpace(PatternSelector) ? "all" : PatternSelector.Trim(),
                InitialContextKinds = TransformIterationContextKinds.Normalize(InitialContextKinds),
                State = string.IsNullOrWhiteSpace(State) ? "idle" : State.Trim().ToLowerInvariant(),
                Cancellation = TransformQueueStateSemantics.ValidateCancellation(Cancellation),
                Items = [.. (Items ?? [])
                    .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.ItemId))
                    .OrderBy(item => item.ItemId, StringComparer.OrdinalIgnoreCase)
                    .Select(item => item.Normalize())]
            };
    }

    /// <summary>
    /// Persisted state for one queue item.
    /// </summary>
    internal sealed record TransformQueueItemState
    {
        /// <summary>
        /// Monotonic transform iteration id this item belongs to.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Stable identifier for this queue item.
        /// </summary>
        public string ItemId { get; init; }

        /// <summary>
        /// Target, classification, or review work-item kind.
        /// </summary>
        public string ItemKind { get; init; } = TransformQueueItemKind.Target;

        /// <summary>
        /// Transform target this target item applies to.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Current queue status.
        /// </summary>
        public string Status { get; init; } = TransformQueueItemStatus.Pending;

        /// <summary>
        /// Requested cancellation; null means no request.
        /// </summary>
        public TransformCancellation? Cancellation { get; init; }

        /// <summary>
        /// Number of times this queue item has been claimed.
        /// </summary>
        public int Attempt { get; init; }

        /// <summary>
        /// Latest generation requested for this work item.
        /// </summary>
        public int RequestedGeneration { get; init; }

        /// <summary>
        /// Generation owned by the active claim.
        /// </summary>
        public int? ClaimedGeneration { get; init; }

        /// <summary>
        /// Latest generation accepted as complete.
        /// </summary>
        public int CompletedGeneration { get; init; }

        /// <summary>
        /// Optional executor name that owns or last owned the claim.
        /// </summary>
        public string ClaimedBy { get; init; }

        /// <summary>
        /// SHA-256 hash of the opaque claim token; raw tokens are never persisted.
        /// </summary>
        public string ClaimTokenHash { get; init; }

        /// <summary>
        /// Caller-provided idempotency key for a successful completion submission.
        /// </summary>
        public string SubmissionId { get; init; }

        /// <summary>
        /// Concise executor-provided completion summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Reason reported when the queue item failed or became blocked.
        /// </summary>
        public string FailureReason { get; init; }

        /// <summary>
        /// Normalized changed files accepted for this queue item.
        /// </summary>
        public List<string> ChangedFiles { get; init; } = [];

        /// <summary>
        /// UTC timestamp when the queue item was last claimed.
        /// </summary>
        public DateTime? ClaimedAt { get; init; }

        /// <summary>
        /// Optional expiration of the current or last claim lease.
        /// </summary>
        public DateTime? LeaseExpiresAt { get; init; }

        /// <summary>
        /// Last heartbeat timestamp for the current or last claim.
        /// </summary>
        public DateTime? LastHeartbeatAt { get; init; }

        /// <summary>
        /// The UTC timestamp when the queue item reached a terminal status.
        /// </summary>
        public DateTime? CompletedAt { get; init; }

        /// <summary>
        /// The UTC timestamp when the queue item failed or became blocked.
        /// </summary>
        public DateTime? FailedAt { get; init; }

        /// <summary>
        /// Returns a canonical copy with normalized status and changed-file ordering.
        /// </summary>
        internal TransformQueueItemState Normalize()
        {
            var itemKind = NormalizeKind(ItemKind);
            if (itemKind is TransformQueueItemKind.Target && string.IsNullOrWhiteSpace(TargetId)) {
                throw new InvalidDataException("Target queue items require a target id.");
            }
            if (TransformQueueItemKind.UsesGeneration(itemKind) && !string.IsNullOrWhiteSpace(TargetId)) {
                throw new InvalidDataException("Versioned queue items must not define a target id.");
            }
            var status = NormalizeStatus(Status);
            var usesGeneration = TransformQueueItemKind.UsesGeneration(itemKind);
            var requestedGeneration = usesGeneration
                ? Math.Max(0, RequestedGeneration)
                : 0;
            var claimedGeneration = usesGeneration
                ? ClaimedGeneration
                : null;
            var completedGeneration = usesGeneration
                ? Math.Max(0, CompletedGeneration)
                : 0;
            if (usesGeneration) {
                if (completedGeneration > requestedGeneration) {
                    throw new InvalidDataException("Completed generation cannot exceed requested generation.");
                }
                if (status is TransformQueueItemStatus.Claimed
                    && (claimedGeneration is null
                        || claimedGeneration <= completedGeneration
                        || claimedGeneration > requestedGeneration)) {
                    throw new InvalidDataException("A claimed versioned item must own one requested incomplete generation.");
                }
                if (status is not TransformQueueItemStatus.Claimed && claimedGeneration is not null) {
                    throw new InvalidDataException("Only a claimed versioned item may own a generation.");
                }
                if (status is TransformQueueItemStatus.Pending && requestedGeneration <= completedGeneration) {
                    throw new InvalidDataException("A pending versioned item must have an incomplete requested generation.");
                }
                if (status is TransformQueueItemStatus.Done && requestedGeneration != completedGeneration) {
                    throw new InvalidDataException("A done versioned item must complete its latest requested generation.");
                }
            }
            return this with {
                ItemId = ItemId.Trim(),
                ItemKind = itemKind,
                TargetId = itemKind is TransformQueueItemKind.Target ? TargetId.Trim() : null,
                Status = status,
                Cancellation = TransformQueueStateSemantics.ValidateCancellation(Cancellation),
                RequestedGeneration = requestedGeneration,
                ClaimedGeneration = claimedGeneration,
                CompletedGeneration = completedGeneration,
                ClaimedBy = ClaimedBy?.Trim(),
                ChangedFiles = [.. (ChangedFiles ?? [])
                    .Where(file => !string.IsNullOrWhiteSpace(file))
                    .Select(file => PathUtils.NormalizePathSeparators(file.Trim()))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)],
                CompletedAt = CompletedAt?.ToUniversalTime(),
                FailedAt = FailedAt?.ToUniversalTime()
            };
        }

        /// <summary>
        /// Normalizes and validates one supported work-item kind.
        /// </summary>
        private static string NormalizeKind(string itemKind)
        {
            itemKind = itemKind?.Trim().ToLowerInvariant();
            return itemKind is TransformQueueItemKind.Target
                or TransformQueueItemKind.Classification
                or TransformQueueItemKind.Review
                ? itemKind
                : throw new InvalidDataException($"Unsupported queue item kind `{itemKind ?? "null"}`.");
        }

        /// <summary>
        /// Normalizes a supported queue outcome.
        /// </summary>
        private static string NormalizeStatus(string status)
        {
            status = status?.Trim().ToLowerInvariant();
            return status is TransformQueueItemStatus.Pending
                or TransformQueueItemStatus.Claimed
                or TransformQueueItemStatus.Done
                or TransformQueueItemStatus.Failed
                or TransformQueueItemStatus.Canceled
                or TransformQueueItemStatus.Blocked
                    ? status
                    : TransformQueueItemStatus.Pending;
        }
    }

    /// <summary>
    /// Derived queue claim and lease health counters.
    /// </summary>
    internal sealed record TransformQueueClaimHealth
    {
        /// <summary>
        /// Number of claimed items that currently consume capacity and write-boundary space.
        /// </summary>
        public int ActiveClaimCount { get; init; }

        /// <summary>
        /// Number of claimed items whose lease has expired.
        /// </summary>
        public int StaleClaimCount { get; init; }

        /// <summary>
        /// Number of persisted queue items still in claimed status.
        /// </summary>
        public int PersistedClaimCount { get; init; }
    }

    /// <summary>
    /// One queue item terminalized while recovering an abandoned iteration.
    /// </summary>
    /// <param name="Original">Queue item state before recovery.</param>
    /// <param name="Failed">Queue item state failed by recovery.</param>
    /// <param name="LeaseExpired">Whether the item's claim lease had expired.</param>
    internal sealed record TransformAbandonedQueueItem(
        TransformQueueItemState Original,
        TransformQueueItemState Failed,
        bool LeaseExpired);

    /// <summary>
    /// Result of one race-safe abandoned-iteration reconciliation.
    /// </summary>
    internal sealed record TransformAbandonedIterationRecovery
    {
        /// <summary>
        /// Whether the abandoned iteration was terminated.
        /// </summary>
        public bool Recovered { get; init; }
        /// <summary>
        /// Whether durable recovery events or catalog state still require publication.
        /// </summary>
        public bool RequiresFinalization { get; init; }
        /// <summary>
        /// Durable iteration reconciled, if any.
        /// </summary>
        public long? IterationId { get; init; }
        /// <summary>
        /// When to re-check the iteration if it is not yet recoverable.
        /// </summary>
        public DateTime? NextCheckAt { get; init; }
        /// <summary>
        /// Whether a terminal lifecycle event was already recorded.
        /// </summary>
        public bool TerminalEventExists { get; init; }
        /// <summary>
        /// Queue items terminated by the recovery.
        /// </summary>
        public IReadOnlyList<TransformAbandonedQueueItem> Items { get; init; } = [];
    }

    /// <summary>
    /// Shared queue state derivation used by DB commands and read-model projections.
    /// </summary>
    internal static class TransformQueueStateSemantics
    {
        /// <summary>
        /// Durable failure reason for a queue item whose claim lease expired.
        /// </summary>
        internal const string ExpiredClaimFailureReason =
            "Queue item claim lease expired after its worker stopped heart-beating.";

        /// <summary>
        /// Durable failure reason for unfinished work in an abandoned iteration.
        /// </summary>
        internal const string AbandonedIterationFailureReason =
            "Iteration was abandoned before the queue item completed.";

        /// <summary>
        /// Maximum interval without a successful queue-item heartbeat.
        /// </summary>
        internal static readonly TimeSpan ClaimLeaseDuration = TimeSpan.FromMinutes(30);

        /// <summary>
        /// Counts queue items by persisted status.
        /// </summary>
        internal static TransformQueueCounts CountItems(TransformQueueState state) =>
            new() {
                Pending = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Pending) ?? 0,
                Claimed = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Claimed) ?? 0,
                Done = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Done) ?? 0,
                Failed = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Failed) ?? 0,
                Canceled = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Canceled) ?? 0,
                Blocked = state?.Items?.Count(item => item.Status is TransformQueueItemStatus.Blocked) ?? 0
            };

        /// <summary>
        /// Creates the derived claim-health counters for a queue snapshot.
        /// </summary>
        internal static TransformQueueClaimHealth CreateClaimHealth(TransformQueueState state, DateTime? now = null)
        {
            state = state?.Normalize() ?? new TransformQueueState();
            var timestamp = now ?? DateTime.UtcNow;
            var persistedClaims = state.Items.Where(item => item.Status is TransformQueueItemStatus.Claimed).ToList();
            var staleClaims = persistedClaims.Count(item => IsStaleClaim(item, timestamp));
            return new TransformQueueClaimHealth {
                ActiveClaimCount = persistedClaims.Count - staleClaims,
                StaleClaimCount = staleClaims,
                PersistedClaimCount = persistedClaims.Count
            };
        }

        /// <summary>
        /// Validates a typed cancellation request before queue publication.
        /// </summary>
        internal static TransformCancellation? ValidateCancellation(TransformCancellation? cancellation) =>
            cancellation is null || Enum.IsDefined(cancellation.Value)
                ? cancellation
                : throw new InvalidDataException($"Unknown cancellation disposition `{cancellation}`.");

        /// <summary>
        /// Preserves review exclusion when cancellation is repeated or broadened.
        /// </summary>
        internal static TransformCancellation? MergeCancellation(
            TransformCancellation? current,
            TransformCancellation? requested) =>
            current is TransformCancellation.SkipReview || requested is TransformCancellation.SkipReview
                ? TransformCancellation.SkipReview
                : requested ?? current;

        /// <summary>
        /// Resolves cancellation for one target or analysis claim.
        /// </summary>
        internal static TransformCancellation? ResolveCancellation(
            TransformCancellation? iteration,
            TransformCancellation? item,
            string itemKind) =>
            itemKind is TransformQueueItemKind.Target
                ? MergeCancellation(iteration, item)
                : iteration is TransformCancellation.SkipReview ? iteration : null;

        /// <summary>
        /// Derives the aggregate queue execution state from queue items and claim lease health.
        /// </summary>
        internal static string ResolveRootState(TransformQueueState state, DateTime? now = null)
        {
            state = state?.Normalize() ?? new TransformQueueState();
            var items = state.Items ?? [];
            if (items.Count == 0) {
                return "idle";
            }
            if (items.Any(item => item.Status is TransformQueueItemStatus.Pending)
                || items.Any(item => IsActiveClaim(item, now))) {
                return "running";
            }
            if (items.Any(item => item.Status is TransformQueueItemStatus.Failed)) {
                return "failed";
            }
            if (items.Any(item => item.Status is TransformQueueItemStatus.Canceled)
                || state.Cancellation is TransformCancellation.SkipReview) {
                return "canceled";
            }
            if (items.Any(item => item.Status is TransformQueueItemStatus.Blocked)) {
                return "blocked";
            }
            if (items.Any(item => IsStaleClaim(item, now))) {
                return "blocked";
            }
            if (items.All(item => item.Status is TransformQueueItemStatus.Done)) {
                return "completed";
            }
            return "running";
        }

        /// <summary>
        /// Returns whether the queue currently has active iteration work.
        /// </summary>
        internal static bool IsRunning(TransformQueueState state, DateTime? now = null) =>
            string.Equals(
                ResolveRootState(state, now),
                "running",
                StringComparison.Ordinal);

        /// <summary>
        /// Explains why the current queue cannot supply a new retry attempt.
        /// </summary>
        internal static string RetryUnavailableReason(TransformQueueState state)
        {
            if (state?.IterationId is null) return "No iteration is available to retry.";
            if (ResolveRootState(state) is not ("failed" or "canceled")
                || state.Items.Any(item => !TransformQueueItemStatus.IsTerminal(item.Status))) {
                return "Only a failed or canceled iteration with no active work can be retried.";
            }
            if (state.Startup?.AgentOptions is null || !Enum.IsDefined(state.Startup.Kind)) {
                return "The iteration has no saved startup settings.";
            }
            if (state.Startup.Kind is TransformIterationKind.Review && state.Startup.ExistingChanges is null) {
                return "The iteration has no saved review comparison.";
            }
            return null;
        }

        /// <summary>
        /// Rejects stale source identities and queues that are not safe to retry.
        /// </summary>
        internal static void ValidateRetry(TransformQueueState state, long iterationId)
        {
            if (state?.IterationId != iterationId) {
                throw new InvalidOperationException("The iteration changed. Reopen Retry.");
            }
            var reason = RetryUnavailableReason(state);
            if (reason is not null) throw new InvalidOperationException(reason);
        }

        /// <summary>
        /// Returns whether a queue item currently consumes claim capacity and write-boundary space.
        /// </summary>
        internal static bool IsActiveClaim(TransformQueueItemState item, DateTime? now = null) =>
            item?.Status is TransformQueueItemStatus.Claimed && !IsStaleClaim(item, now);

        /// <summary>
        /// Returns whether a queue item is an expired claim.
        /// </summary>
        internal static bool IsStaleClaim(TransformQueueItemState item, DateTime? now = null) =>
            item?.Status is TransformQueueItemStatus.Claimed
            && item.LeaseExpiresAt is not null
            && item.LeaseExpiresAt <= (now ?? DateTime.UtcNow);
    }

    /// <summary>
    /// Queue API capacity counters.
    /// </summary>
    internal sealed record TransformQueueCapacity
    {
        /// <summary>
        /// Work-item kind this capacity describes.
        /// </summary>
        public string ItemKind { get; init; }

        /// <summary>
        /// Resolved maximum number of concurrently claimed queue items.
        /// </summary>
        public int Parallelism { get; init; }

        /// <summary>
        /// Number of currently claimed queue items.
        /// </summary>
        public int Active { get; init; }

        /// <summary>
        /// Number of additional queue items currently safe to claim.
        /// </summary>
        public int Available { get; init; }
    }

    /// <summary>
    /// Queue API status counters.
    /// </summary>
    internal sealed record TransformQueueCounts
    {
        /// <summary>
        /// Number of queue items available to claim.
        /// </summary>
        public int Pending { get; init; }

        /// <summary>
        /// Number of queue items currently owned by executors.
        /// </summary>
        public int Claimed { get; init; }

        /// <summary>
        /// Number of queue items accepted as complete.
        /// </summary>
        public int Done { get; init; }

        /// <summary>
        /// Number of failed queue items.
        /// </summary>
        public int Failed { get; init; }

        /// <summary>
        /// Number of work items intentionally stopped.
        /// </summary>
        public int Canceled { get; init; }

        /// <summary>
        /// Number of queue items blocked on user or planner guidance.
        /// </summary>
        public int Blocked { get; init; }

        /// <summary>
        /// Total number of queue items represented by the counters.
        /// </summary>
        public int Total => Pending + Claimed + Done + Failed + Blocked + Canceled;
    }

    /// <summary>
    /// Claim payload returned once to an executor on a successful claim.
    /// </summary>
    internal sealed record TransformQueueClaim
    {
        /// <summary>
        /// Transform iteration that owns this claim.
        /// </summary>
        public long IterationId { get; init; }

        /// <summary>
        /// Kind of work owned by this claim.
        /// </summary>
        public string ItemKind { get; init; }

        /// <summary>
        /// The transform target assigned to this queue item.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Item id protected by this claim.
        /// </summary>
        public string ItemId { get; init; }

        /// <summary>
        /// Opaque token returned once to the executor and required for complete/fail.
        /// </summary>
        public string ClaimToken { get; init; }

        /// <summary>
        /// Current attempt number for this claim.
        /// </summary>
        public int Attempt { get; init; }

        /// <summary>
        /// Classification generation owned by this claim.
        /// </summary>
        public int? Generation { get; init; }
    }

    /// <summary>
    /// Queue API response.
    /// </summary>
    internal sealed record TransformQueueResponse
    {
        /// <summary>
        /// Whether the operation succeeded from the Queue API perspective.
        /// </summary>
        public bool Ok { get; init; } = true;

        /// <summary>
        /// Operation that produced this response.
        /// </summary>
        public string Operation { get; init; }

        /// <summary>
        /// Aggregate queue execution state after the operation.
        /// </summary>
        public string State { get; init; }

        /// <summary>
        /// Monotonic queue state version after the operation.
        /// </summary>
        public int StateVersion { get; init; }

        /// <summary>
        /// Current claim capacity.
        /// </summary>
        public TransformQueueCapacity Capacity { get; init; }

        /// <summary>
        /// Current queue status counts.
        /// </summary>
        public TransformQueueCounts Counts { get; init; }

        /// <summary>
        /// Current queue claim ownership and stale lease counters.
        /// </summary>
        public TransformQueueClaimHealth ClaimHealth { get; init; }

        /// <summary>
        /// Claim payload, present only on successful claim responses.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformQueueClaim Claim { get; init; }

        /// <summary>
        /// Target id affected by the operation, when applicable.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Item id affected by the operation, when applicable.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ItemId { get; init; }

        /// <summary>
        /// Completion submission id accepted or rejected by the operation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SubmissionId { get; init; }

        /// <summary>
        /// Failure, blocked, or rejection reason.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Reason { get; init; }

        /// <summary>
        /// Changed files accepted or reported by the operation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string> ChangedFiles { get; init; }

        /// <summary>
        /// Preflight or operation diagnostics.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; }
    }

    /// <summary>
    /// One changed file submitted by a queue executor.
    /// </summary>
    internal sealed record TransformQueueChangedFile
    {
        /// <summary>
        /// Path changed by the executor, relative to the target workspace.
        /// </summary>
        public string Path { get; init; }
        /// <summary>
        /// Kind of file change submitted by the executor.
        /// </summary>
        public FileChangeKind ChangeType { get; init; } = FileChangeKind.Modified;
    }

    /// <summary>
    /// Validation summary submitted by a queue executor.
    /// </summary>
    internal sealed record TransformQueueValidationSubmission
    {
        /// <summary>
        /// Whether submitted validation evidence passed.
        /// </summary>
        public bool Passed { get; init; } = true;

        /// <summary>
        /// Concise validation summary.
        /// </summary>
        public string Summary { get; init; }
    }

    /// <summary>
    /// Supported persisted iteration-guidance sources.
    /// </summary>
    internal static class TransformIterationGuidanceSources
    {
        /// <summary>
        /// Optional natural-language guidance supplied to the run operation.
        /// </summary>
        internal const string Run = "run";

        /// <summary>
        /// Requested changes materialized from a completed iteration review.
        /// </summary>
        internal const string Review = "review";
    }

    /// <summary>
    /// Optional execution-context sections that may be selected per iteration.
    /// </summary>
    internal static class TransformIterationContextKinds
    {
        /// <summary>
        /// Persisted issue findings from the completed iteration.
        /// </summary>
        internal const string IssueFindings = "issue-findings";

        /// <summary>
        /// Persisted pattern findings from the completed iteration.
        /// </summary>
        internal const string PatternFindings = "pattern-findings";

        /// <summary>
        /// Persisted validation results from the completed iteration.
        /// </summary>
        internal const string ValidationResults = "validation-results";

        /// <summary>
        /// Every supported initial context kind in stable display order.
        /// </summary>
        internal static IReadOnlyList<string> All =>
            [IssueFindings, PatternFindings, ValidationResults];

        /// <summary>
        /// Validates and orders selected initial context kinds.
        /// </summary>
        internal static IReadOnlyList<string> Normalize(IReadOnlyList<string> values)
        {
            if (values is null) return All;
            var selected = values
                .Select(value => value.TrimToNull())
                .Where(value => value is not null)
                .ToHashSet(StringComparer.Ordinal);
            var unknown = selected
                .Where(value => !All.Contains(value, StringComparer.Ordinal))
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            if (unknown.Count > 0) {
                throw new ArgumentException(
                    $"Iteration context kind(s) were not recognized: {string.Join(", ", unknown.Select(value => $"`{value}`"))}.",
                    nameof(values));
            }
            return [.. All.Where(selected.Contains)];
        }
    }

    /// <summary>
    /// One guidance entry owned by a transform iteration.
    /// </summary>
    internal sealed record TransformIterationGuidance
    {
        /// <summary>
        /// Owning transform iteration.
        /// </summary>
        public long IterationId { get; init; }

        /// <summary>
        /// Stable display order within the iteration.
        /// </summary>
        public int Ordinal { get; init; }

        /// <summary>
        /// Run or review source.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Target id for scoped review guidance, or null for universal guidance.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Natural-language guidance.
        /// </summary>
        public string Content { get; init; }

        /// <summary>
        /// Target-local applications for review feedback.
        /// </summary>
        public string ReviewContext { get; init; }

        /// <summary>
        /// Reviewed source iteration for review guidance.
        /// </summary>
        public long? SourceIterationId { get; init; }

        /// <summary>
        /// Exact source review projection revision.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Original review scope kind.
        /// </summary>
        public string ReviewScopeKind { get; init; }

        /// <summary>
        /// Original server-issued review scope key.
        /// </summary>
        public string ReviewScopeKey { get; init; }

        /// <summary>
        /// UTC timestamp when the iteration started.
        /// </summary>
        public DateTime CreatedAt { get; init; }
    }

    /// <summary>
    /// One guidance row prepared before the iteration id is allocated.
    /// </summary>
    internal sealed record TransformIterationGuidanceInput
    {
        /// <summary>
        /// Run or review source.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Target id for scoped review guidance, or null for universal guidance.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Natural-language guidance.
        /// </summary>
        public string Content { get; init; }

        /// <summary>
        /// Target-local applications for review feedback.
        /// </summary>
        public string ReviewContext { get; init; }

        /// <summary>
        /// Reviewed source iteration for review guidance.
        /// </summary>
        public long? SourceIterationId { get; init; }

        /// <summary>
        /// Exact source review projection revision.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Original review scope kind.
        /// </summary>
        public string ReviewScopeKind { get; init; }

        /// <summary>
        /// Original server-issued review scope key.
        /// </summary>
        public string ReviewScopeKey { get; init; }
    }

    /// <summary>
    /// Resolved guidance and review concurrency state for one atomic iteration start.
    /// </summary>
    internal sealed record TransformIterationGuidanceResolution
    {
        /// <summary>
        /// Whether iteration allocation must consume or guard against pending review feedback.
        /// </summary>
        public bool IncludeReviewFeedback { get; init; } = true;

        /// <summary>
        /// Evidence context selected for the first target pass.
        /// </summary>
        public IReadOnlyList<string> InitialContextKinds { get; init; } =
            TransformIterationContextKinds.All;

        /// <summary>
        /// Guidance rows to persist with the allocated iteration.
        /// </summary>
        public IReadOnlyList<TransformIterationGuidanceInput> Entries { get; init; } = [];

        /// <summary>
        /// Review source iteration to consume, when any.
        /// </summary>
        public long? ReviewSourceIterationId { get; init; }

        /// <summary>
        /// Exact source review projection revision to consume.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Exact source review decision revision to consume.
        /// </summary>
        public int ReviewDecisionRevision { get; init; }

        /// <summary>
        /// Number of review decisions that request changes.
        /// </summary>
        public int ReviewFeedbackCount { get; init; }
    }

    /// <summary>
    /// Completion payload submitted by a queue executor.
    /// </summary>
    internal sealed record TransformQueueCompletionSubmission
    {
        /// <summary>
        /// Caller-provided idempotency key for this completion attempt.
        /// </summary>
        public string SubmissionId { get; init; }

        /// <summary>
        /// Concise completion summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Files changed by this queue item, relative to the target workspace.
        /// </summary>
        public List<TransformQueueChangedFile> ChangedFiles { get; init; } = [];

        /// <summary>
        /// Validation evidence submitted with the completion.
        /// </summary>
        public TransformQueueValidationSubmission Validation { get; init; }
    }

    /// <summary>
    /// Shared Queue API implementation used by coordinated workers and the direct run path.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Identifies the singleton semantic classification queue item.
        /// </summary>
        private const string ClassificationItemId = "classification";
        /// <summary>
        /// Identifies the singleton review queue item.
        /// </summary>
        private const string ReviewItemId = "review";
        /// <summary>
        /// User-facing message for a stale review iteration submission.
        /// </summary>
        private const string ReviewSelectionChangedMessage =
            "Review feedback changed while preparing the next iteration. Please reload the page.";

        /// <summary>
        /// Resolves run guidance and the latest current review for one iteration start.
        /// </summary>
        private TransformIterationGuidanceResolution ResolveIterationGuidance(
            Transform transform,
            IReadOnlyList<TransformTarget> selectedTargets,
            string runGuidance,
            TransformReviewIterationRequest reviewRequest,
            bool includeReviewFeedback,
            IReadOnlyList<string> initialContextKinds,
            List<TransformDiagnostic> diagnostics)
        {
            var entries = new List<TransformIterationGuidanceInput>();
            initialContextKinds = TransformIterationContextKinds.Normalize(
                initialContextKinds ?? reviewRequest?.InitialContextKinds);
            runGuidance = runGuidance.TrimToNull();
            if (runGuidance is not null) {
                runGuidance = StringUtils.NormalizeLineEndings(runGuidance).Trim();
                entries.Add(new TransformIterationGuidanceInput {
                    Source = TransformIterationGuidanceSources.Run,
                    Content = runGuidance
                });
            }
            if (!includeReviewFeedback) {
                return new TransformIterationGuidanceResolution {
                    IncludeReviewFeedback = false,
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            var database = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            var review = database.LoadLatestUnconsumedReviewState(transform);
            if (review is null) {
                if (reviewRequest is not null) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "iteration-review-selection-stale",
                        Message = ReviewSelectionChangedMessage
                    });
                }
                return new TransformIterationGuidanceResolution {
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            if (reviewRequest is not null
                && (review.SourceIterationId != reviewRequest.SourceIterationId
                    || !string.Equals(review.ReviewRevision, reviewRequest.ReviewRevision, StringComparison.Ordinal)
                    || review.DecisionRevision != reviewRequest.ExpectedDecisionRevision)) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-review-selection-stale",
                    Message = ReviewSelectionChangedMessage
                });
                return new TransformIterationGuidanceResolution {
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            var index = GetTransformReviewIndex(transform.Id);
            if (index.SourceIterationId != review.SourceIterationId
                || !string.Equals(index.ReviewRevision, review.ReviewRevision, StringComparison.Ordinal)) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-review-stale",
                    Message = ReviewSelectionChangedMessage
                });
                return new TransformIterationGuidanceResolution {
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            var selectedIds = new HashSet<string>(
                (selectedTargets ?? []).Select(target => target.Id),
                StringComparer.OrdinalIgnoreCase);
            var requestedTargetIds = (reviewRequest?.SelectedTargetIds ?? [])
                .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (reviewRequest is not null && !selectedIds.SetEquals(requestedTargetIds ?? [])) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-review-target-selection-stale",
                    Message = ReviewSelectionChangedMessage
                });
                return new TransformIterationGuidanceResolution {
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            var reviewFindings = review.Decisions.Any(decision =>
                IsValidationReviewScope(decision.ScopeKind))
                    ? GetTransformReviewFindings(transform.Id)
                    : null;
            var selectedReviewScopeKeys = reviewRequest is null
                ? null
                : (reviewRequest.SelectedScopeKeys ?? [])
                .Where(key => !string.IsNullOrWhiteSpace(key))
                .ToHashSet(StringComparer.Ordinal);
            if (review.Decisions.Any(decision =>
                    decision.Decision is TransformReviewDecisionKinds.ChangesRequested
                    && (selectedReviewScopeKeys is null || selectedReviewScopeKeys.Contains(decision.ScopeKey))
                    && IsValidationReviewScope(decision.ScopeKind))
                && !initialContextKinds.Contains(TransformIterationContextKinds.ValidationResults, StringComparer.Ordinal)) {
                initialContextKinds = [
                    .. TransformIterationContextKinds.All.Where(kind =>
                        initialContextKinds.Contains(kind, StringComparer.Ordinal)
                        || kind is TransformIterationContextKinds.ValidationResults)
                ];
            }
            var requestedReviewScopeKeys = review.Decisions
                .Where(decision => decision.Decision is TransformReviewDecisionKinds.ChangesRequested)
                .Select(decision => decision.ScopeKey)
                .ToHashSet(StringComparer.Ordinal);
            var missingSelectedScopeKeys = selectedReviewScopeKeys?
                .Where(key => !requestedReviewScopeKeys.Contains(key))
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList() ?? [];
            if (missingSelectedScopeKeys.Count > 0) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "iteration-review-selection-stale",
                    Message = ReviewSelectionChangedMessage
                });
                return new TransformIterationGuidanceResolution {
                    Entries = entries,
                    InitialContextKinds = initialContextKinds
                };
            }
            int requestedChangesCount = 0;
            bool reviewInvalid = false;
            foreach (var decision in review.Decisions.Where(decision =>
                string.Equals(
                    decision.Decision,
                    TransformReviewDecisionKinds.ChangesRequested,
                    StringComparison.Ordinal)
                && (selectedReviewScopeKeys is null
                    || selectedReviewScopeKeys.Contains(decision.ScopeKey)))) {
                ResolvedReviewDecisionScope scope;
                try {
                    scope = ResolveReviewDecisionScope(
                        index,
                        reviewFindings,
                        decision.ScopeKind,
                        decision.ScopeKey);
                }
                catch (KeyNotFoundException) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "iteration-review-stale",
                        Message = ReviewSelectionChangedMessage
                    });
                    reviewInvalid = true;
                    continue;
                }
                var omittedTargets = scope.TargetIds
                    .Where(targetId => !selectedIds.Contains(targetId))
                    .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (reviewRequest is null && omittedTargets.Count > 0) {
                    diagnostics.Add(new TransformDiagnostic {
                        Severity = "error",
                        Code = "iteration-review-targets-omitted",
                        Message = $"Selected targets omit review feedback target(s): {string.Join(", ", omittedTargets.Select(targetId => $"`{targetId}`"))}.",
                        Suggestion = "Choose a target selector that includes every target owning requested review changes."
                    });
                    reviewInvalid = true;
                    continue;
                }
                var applicableTargetIds = scope.TargetIds
                    .Where(selectedIds.Contains)
                    .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (applicableTargetIds.Count == 0) {
                    continue;
                }
                requestedChangesCount++;
                foreach (var targetId in applicableTargetIds) {
                    var promptContext = scope.PromptContexts[targetId];
                    entries.Add(new TransformIterationGuidanceInput {
                        Source = TransformIterationGuidanceSources.Review,
                        TargetId = targetId,
                        Content = BuildReviewFeedbackContent(decision.Feedback),
                        ReviewContext = BuildReviewFeedbackApplications(promptContext),
                        SourceIterationId = review.SourceIterationId,
                        ReviewRevision = review.ReviewRevision,
                        ReviewScopeKind = decision.ScopeKind,
                        ReviewScopeKey = decision.ScopeKey
                    });
                }
            }
            if (reviewInvalid) {
                return new TransformIterationGuidanceResolution {
                    Entries = [.. entries.Where(entry => entry.Source is TransformIterationGuidanceSources.Run)],
                    InitialContextKinds = initialContextKinds
                };
            }
            return new TransformIterationGuidanceResolution {
                Entries = entries,
                InitialContextKinds = initialContextKinds,
                ReviewSourceIterationId = review.SourceIterationId,
                ReviewRevision = review.ReviewRevision,
                ReviewDecisionRevision = review.DecisionRevision,
                ReviewFeedbackCount = requestedChangesCount
            };
        }

        /// <summary>
        /// Initializes or replaces the root queue plan for a transform using the selected targets and patterns.
        /// </summary>
        /// <param name="idOrName">The transform id or name.</param>
        /// <param name="targetSelector">The target selector to resolve into queue items.</param>
        /// <param name="patternSelector">Optional pattern selector; defaults to all patterns.</param>
        /// <param name="parallelDegree">Explicit parallelism, zero for auto, or negative to use settings.</param>
        /// <param name="eventSink">Optional transform event sink used to emit queue transition events.</param>
        /// <param name="emitInitializedEvent">Whether to emit the queue initialized event from this method.</param>
        /// <returns>The init response including capacity, counts, diagnostics, and next actions.</returns>
        internal TransformQueueResponse InitTransformQueue(
            string idOrName,
            string targetSelector,
            string patternSelector = null,
            int parallelDegree = -1,
            TransformEventSink eventSink = null,
            bool emitInitializedEvent = true)
        {
            var transform = GetTransform(idOrName, useCurrentContract: true);
            var criteria = GetCriteria(transform);
            var diagnostics = new List<TransformDiagnostic>(criteria.Diagnostics ?? []);
            var targetResolution = ResolveIterationTargetsWithDiagnostics(transform, targetSelector);
            diagnostics.AddRange(targetResolution.Diagnostics);
            if (!targetResolution.Ok) {
                return CreateQueueResponse(
                    transform,
                    "init",
                    ok: false,
                    reason: diagnostics.FirstOrDefault(diagnostic =>
                        string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))?.Message,
                    diagnostics: diagnostics);
            }
            var targets = targetResolution.Targets;
            diagnostics.AddRange(GetIterationPreflightDiagnostics(transform, targets, out var patterns));
            var patternScope = ResolveIterationPatternSelector(patterns, patternSelector, transform.Name, diagnostics) ?? "all";
            var guidanceResolution = ResolveIterationGuidance(
                transform,
                targets,
                runGuidance: null,
                reviewRequest: null,
                includeReviewFeedback: true,
                initialContextKinds: null,
                diagnostics: diagnostics);
            if (!IsTransformExecutable(transform, diagnostics)) {
                var blocking = diagnostics.FirstOrDefault(diagnostic =>
                    string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
                throw new InvalidOperationException(
                    $"Transform queue preflight failed: {blocking?.Message ?? "diagnostics contain errors"}");
            }
            return StartTransformQueueIteration(
                transform,
                targetResolution,
                patternScope,
                guidanceResolution,
                CreateIterationStartup(TransformIterationKind.Run),
                parallelDegree,
                eventSink,
                emitInitializedEvent,
                diagnostics: diagnostics);
        }

        /// <summary>
        /// Persists one already-resolved iteration queue plan.
        /// </summary>
        private TransformQueueResponse StartTransformQueueIteration(
            Transform transform,
            TransformTargetResolutionResult targetResolution,
            string patternScope,
            TransformIterationGuidanceResolution guidanceResolution,
            TransformIterationStartup startup,
            int parallelDegree,
            TransformEventSink eventSink,
            bool emitInitializedEvent,
            List<TransformDiagnostic> diagnostics)
        {
            ArgumentNullException.ThrowIfNull(guidanceResolution, nameof(guidanceResolution));
            ArgumentNullException.ThrowIfNull(startup);
            if (startup.RetryOfIterationId is null && startup.Kind is TransformIterationKind.Run
                && guidanceResolution.ReviewFeedbackCount > 0) {
                startup = startup with { Kind = TransformIterationKind.Feedback };
            }
            var targets = targetResolution.Targets;
            transform.MergeResolvedTargets(targets);
            var configuredParallelism = parallelDegree >= 0 ? parallelDegree : settings.ParallelDegree;
            var resolvedParallelism = ResolveQueueParallelism(targets.Count, configuredParallelism);
            var now = DateTime.UtcNow;
            TransformQueueState nextQueueState = new TransformQueueState {
                Startup = startup,
                TargetSelector = targetResolution.TargetSelector,
                TargetSelectionMode = targetResolution.TargetSelectionMode,
                CatalogTargetCount = targetResolution.CatalogTargetCount,
                PatternSelector = patternScope,
                InitialContextKinds = guidanceResolution.InitialContextKinds,
                ConfiguredParallelism = configuredParallelism,
                ResolvedParallelism = resolvedParallelism,
                State = "running",
                Items = [.. targets.Select(target => new TransformQueueItemState {
                    ItemId = CreateItemId(target),
                    ItemKind = TransformQueueItemKind.Target,
                    TargetId = target.Id,
                    Status = TransformQueueItemStatus.Pending
                }).Append(new TransformQueueItemState {
                    ItemId = ClassificationItemId,
                    ItemKind = TransformQueueItemKind.Classification,
                    Status = TransformQueueItemStatus.Done
                }).Append(new TransformQueueItemState {
                    ItemId = ReviewItemId,
                    ItemKind = TransformQueueItemKind.Review,
                    Status = TransformQueueItemStatus.Done
                })],
                StartedAt = now,
                UpdatedAt = now
}.Normalize();
            nextQueueState = nextQueueState with {
                State = TransformQueueStateSemantics.ResolveRootState(nextQueueState)
            };
            bool rejectedCurrentIteration = false;
            try {
                StartTransformIteration(transform, targets, guidanceResolution, (current, currentIterationHasTerminalEvent) => {
                    var claimHealth = TransformQueueStateSemantics.CreateClaimHealth(current);
                    if (claimHealth.ActiveClaimCount > 0) {
                        rejectedCurrentIteration = true;
                        diagnostics.Add(new TransformDiagnostic {
                            Severity = "error",
                            Code = "queue-active-claims",
                            Message = $"Queue has {claimHealth.ActiveClaimCount} active claim(s) and cannot be reinitialized.",
                            Suggestion = "Wait for active workers to complete before initializing a new queue."
                        });
                        return current;
                    }
                    if (current.IterationId is not null
                        && HasUnpublishedAbandonedIterationRecovery(
                            current,
                            currentIterationHasTerminalEvent)) {
                        rejectedCurrentIteration = true;
                        diagnostics.Add(new TransformDiagnostic {
                            Severity = "error",
                            Code = "queue-recovery-pending",
                            Message = "The previous abandoned iteration is still publishing its terminal state.",
                            Suggestion = "Retry after abandoned-iteration recovery finishes."
                        });
                        return current;
                    }
                    var currentState = TransformQueueStateSemantics.ResolveRootState(current);
                    if (current.IterationId is not null
                        && !currentIterationHasTerminalEvent
                        && currentState is not ("idle" or "completed" or "failed" or "canceled" or "blocked")) {
                        rejectedCurrentIteration = true;
                        diagnostics.Add(new TransformDiagnostic {
                            Severity = "error",
                            Code = "queue-active-iteration",
                            Message = $"Queue is `{currentState}` and cannot be replaced by a follow-up iteration.",
                            Suggestion = "Wait for the current iteration to reach a terminal state."
                        });
                        return current;
                    }
                    return nextQueueState with {
                        StateVersion = (current?.StateVersion ?? 0) + 1
                    };
                });
            }
            catch (TransformReviewPublishedSnapshotChangedException) {
                rejectedCurrentIteration = true;
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "queue-review-snapshot-changed",
                    Message = "The completed review changed while the next iteration was being prepared.",
                    Suggestion = "Retry the iteration after reloading the current review."
                });
            }
            if (rejectedCurrentIteration) {
                return CreateQueueResponse(
                    transform,
                    "init",
                    ok: false,
                    reason: diagnostics.Last().Message,
                    diagnostics: diagnostics);
            }
            if (emitInitializedEvent) {
                (eventSink ?? CreateEventSink(transform)).Emit(
                    TransformEventKinds.Queue.Initialized,
                    new TransformEventEmitOptions {
                        IterationId = transform.QueueState.IterationId,
                        Status = transform.QueueState.State,
                        Summary = "Queue initialized.",
                        Attributes = CreateQueueEventCounts(transform)
                    });
            }
            return CreateQueueResponse(transform, "init", diagnostics: diagnostics);
        }

        /// <summary>
        /// Claims the next available queue item when capacity and write-boundary constraints allow it.
        /// </summary>
        /// <param name="idOrName">The transform id or name.</param>
        /// <param name="itemKind">The target or classification work kind to claim.</param>
        /// <param name="claimedBy">Optional executor identity to record in state.</param>
        /// <param name="eventSink">Optional transform event sink used to emit queue transition events.</param>
        /// <returns>A claim response. If no queue item is claimable, the response contains only current counts and capacity.</returns>
        internal TransformQueueResponse ClaimTransformQueue(
            string idOrName,
            string itemKind,
            string claimedBy = null,
            TransformEventSink eventSink = null)
        {
            var transform = GetTransform(idOrName);
            EnsureQueueInitialized(transform);
            return ClaimDatabaseBackedQueueItem(transform, itemKind, claimedBy, eventSink);
        }

        /// <summary>
        /// Extends an active queue claim lease.
        /// </summary>
        internal TransformCancellation? HeartbeatTransformQueueItem(
            string idOrName,
            string itemId,
            string claimToken)
        {
            var transform = GetTransform(idOrName);
            var item = TransformDatabase.Open(transform.DatabaseFilePath).HeartbeatQueueItem(
                transform,
                itemId,
                HashClaimToken(claimToken));
            return TransformQueueStateSemantics.ResolveCancellation(
                transform.QueueState.Cancellation, item.Cancellation, item.ItemKind);
        }

        /// <summary>
        /// Claims the next DB-backed queue item while the SQLite queue snapshot is write-locked.
        /// </summary>
        private TransformQueueResponse ClaimDatabaseBackedQueueItem(
            Transform transform,
            string itemKind,
            string claimedBy,
            TransformEventSink eventSink)
        {
            itemKind = itemKind?.Trim().ToLowerInvariant();
            if (itemKind is not (TransformQueueItemKind.Target
                or TransformQueueItemKind.Classification
                or TransformQueueItemKind.Review)) {
                throw new InvalidDataException($"Unsupported queue item kind `{itemKind ?? "null"}`.");
            }
            var token = CreateClaimToken();
            var item = TransformDatabase.Open(transform.DatabaseFilePath).ClaimNextQueueItem(
                transform,
                itemKind,
                HashClaimToken(token),
                claimedBy.TrimToNull() ?? "engine");
            if (item is null) {
                return CreateQueueResponse(transform, "claim", capacityItemKind: itemKind);
            }
            (eventSink ?? CreateEventSink(transform)).Emit(
                TransformEventKinds.Queue.Item.Claimed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState.IterationId,
                    TargetId = item.TargetId,
                    QueueItemId = item.ItemId,
                    QueueAttempt = item.Attempt,
                    Severity = "info",
                    Status = item.Status,
                    Summary = CreateQueueWorkItemSummary(item, "claimed"),
                    Attributes = CreateQueueItemEventAttributes(transform, item)
                });
            return CreateQueueResponse(
                transform,
                "claim",
                claim: new TransformQueueClaim {
                    IterationId = item.IterationId ?? transform.QueueState.IterationId ?? 0,
                    ItemKind = item.ItemKind,
                    TargetId = item.TargetId,
                    ItemId = item.ItemId,
                    ClaimToken = token,
                    Attempt = item.Attempt,
                    Generation = item.ClaimedGeneration
                },
                capacityItemKind: itemKind);
        }

        /// <summary>
        /// Completes a claimed queue item after validating the claim token, changed-file boundary, and submitted result.
        /// </summary>
        /// <param name="idOrName">The transform id or name.</param>
        /// <param name="itemId">The claimed item id.</param>
        /// <param name="claimToken">The opaque claim token returned by <see cref="ClaimTransformQueue"/>.</param>
        /// <param name="result">The executor completion payload.</param>
        /// <param name="updateTargetStatus">Whether to project accepted completion evidence into target execution state.</param>
        /// <param name="requestFinalClassification">Whether the last target transition requests a final classification generation.</param>
        /// <param name="eventSink">Optional transform event sink used to emit queue transition events.</param>
        /// <returns>The completion response, or a failed response when submitted validation failed.</returns>
        internal TransformQueueResponse CompleteTransformQueueItem(
            string idOrName,
            string itemId,
            string claimToken,
            TransformQueueCompletionSubmission result,
            bool updateTargetStatus = true,
            bool requestFinalClassification = false,
            TransformEventSink eventSink = null)
        {
            ArgumentNullException.ThrowIfNull(result, nameof(result));
            if (string.IsNullOrWhiteSpace(result.SubmissionId)) {
                throw new InvalidDataException("Queue completion result must include `submissionId`.");
            }
            var transform = GetTransform(idOrName);
            var response = CompleteDatabaseBackedQueueItem(
                transform,
                itemId,
                claimToken,
                result,
                updateTargetStatus,
                requestFinalClassification,
                eventSink);
            FinalizeTransformIteration(transform.Id);
            return response;
        }

        /// <summary>
        /// Completes a DB-backed queue item after validating ownership against the locked SQLite snapshot.
        /// </summary>
        private TransformQueueResponse CompleteDatabaseBackedQueueItem(
            Transform transform,
            string itemId,
            string claimToken,
            TransformQueueCompletionSubmission result,
            bool updateTargetStatus,
            bool requestFinalClassification,
            TransformEventSink eventSink)
        {
            var snapshotItem = GetQueueItem(transform, itemId);
            var target = GetTarget(transform, snapshotItem.TargetId);
            var changedFiles = NormalizeSubmittedChangedFiles(target, result.ChangedFiles);
            var validationFailed = result.Validation?.Passed == false;
            var failureReason = result.Validation?.Summary.TrimToNull() ?? "Submitted validation failed.";
            if (string.Equals(snapshotItem.SubmissionId, result.SubmissionId, StringComparison.OrdinalIgnoreCase)
                && snapshotItem.Status is TransformQueueItemStatus.Done) {
                return CreateQueueResponse(transform, "complete", targetId: snapshotItem.TargetId, itemId: snapshotItem.ItemId,
                    submissionId: result.SubmissionId, changedFiles: snapshotItem.ChangedFiles);
            }
            if (string.Equals(snapshotItem.SubmissionId, result.SubmissionId, StringComparison.OrdinalIgnoreCase)
                && snapshotItem.Status is TransformQueueItemStatus.Failed) {
                return CreateQueueResponse(transform, "complete", ok: false, targetId: snapshotItem.TargetId, itemId: snapshotItem.ItemId,
                    submissionId: result.SubmissionId, reason: snapshotItem.FailureReason ?? failureReason);
            }
            TargetPassUpdate passUpdate = null;
            TargetExecutionDecisionUpdate decisionUpdate = null;
            if (validationFailed) {
                decisionUpdate = new TargetExecutionDecisionUpdate {
                    Decision = ExecutionDecisionKind.Failed,
                    Reason = failureReason,
                    Tags = ["validation"]
                };
            }
            else if (updateTargetStatus) {
                passUpdate = new TargetPassUpdate {
                    ObservedAt = DateTime.UtcNow,
                    ChangedFiles = [.. changedFiles.Select(file => new FileTransform(file.Key, file.Value))],
                    HadChanges = changedFiles.Count > 0,
                    PassSummary = result.Summary.TrimToNull() ?? "External queue completed."
                };
                decisionUpdate = new TargetExecutionDecisionUpdate {
                    Decision = ExecutionDecisionKind.Done,
                    Reason = "Execution drained cleanly."
                };
            }
            var completedItem = TransformDatabase.Open(transform.DatabaseFilePath).CompleteQueueItem(
                transform,
                target,
                itemId,
                HashClaimToken(claimToken),
                result.SubmissionId,
                result.Summary.TrimToNull(),
                [.. changedFiles.Select(file => file.Key)],
                validationFailed,
                failureReason,
                passUpdate,
                decisionUpdate,
                requestFinalClassification);
            var item = transform.QueueState.Items.FirstOrDefault(entry =>
                string.Equals(entry.ItemId, completedItem?.ItemId, StringComparison.OrdinalIgnoreCase))
                ?? completedItem;
            target = GetTarget(transform, item.TargetId);
            if (item.Status is TransformQueueItemStatus.Failed) {
                (eventSink ?? CreateEventSink(transform)).Emit(
                    TransformEventKinds.Queue.Item.Failed,
                    new TransformEventEmitOptions {
                        IterationId = transform.QueueState.IterationId,
                        TargetId = item.TargetId,
                        QueueItemId = item.ItemId,
                        QueueAttempt = item.Attempt,
                        Severity = "error",
                        Status = TransformQueueItemStatus.Failed,
                        Summary = CreateQueueWorkItemSummary(item, "failed"),
                        Reason = item.FailureReason ?? failureReason,
                        Attributes = CreateQueueItemEventAttributes(transform, item)
                    });
                return CreateQueueResponse(transform, "complete", ok: false, targetId: item.TargetId, itemId: item.ItemId,
                    submissionId: result.SubmissionId, reason: item.FailureReason ?? failureReason);
            }
            (eventSink ?? CreateEventSink(transform)).Emit(
                TransformEventKinds.Queue.Item.Completed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState.IterationId,
                    TargetId = item.TargetId,
                    QueueItemId = item.ItemId,
                    QueueAttempt = item.Attempt,
                    Severity = "info",
                    Status = TransformQueueItemStatus.Done,
                    Summary = CreateQueueWorkItemSummary(item, "completed"),
                    Content = result.Summary.TrimToNull(),
                    Attributes = CreateQueueItemEventAttributes(transform, item, changedFiles.Count)
                });
            return CreateQueueResponse(transform, "complete", targetId: item.TargetId, itemId: item.ItemId,
                submissionId: result.SubmissionId, changedFiles: [.. changedFiles.Select(file => file.Key)]);
        }

        /// <summary>
        /// Marks a claimed queue item as failed or blocked after validating claim ownership.
        /// </summary>
        /// <param name="idOrName">The transform id or name.</param>
        /// <param name="itemId">The claimed item id.</param>
        /// <param name="claimToken">The opaque claim token returned by <see cref="ClaimTransformQueue"/>.</param>
        /// <param name="reason">Human-readable failure or blocked reason.</param>
        /// <param name="blocked">If true, records the queue item as blocked instead of failed.</param>
        /// <param name="requestFinalClassification">Whether the last target transition requests a final classification generation.</param>
        /// <param name="eventSink">Optional transform event sink used to emit queue transition events.</param>
        /// <returns>The fail response and updated aggregate queue state.</returns>
        internal TransformQueueResponse FailTransformQueueItem(
            string idOrName,
            string itemId,
            string claimToken,
            string reason,
            bool blocked = false,
            bool requestFinalClassification = false,
            TransformEventSink eventSink = null)
        {
            InputValidation.ValidateTextArgument(reason, "Queue failure reason");
            if (string.IsNullOrWhiteSpace(reason)) {
                throw new InvalidOperationException("Queue failure reason is required.");
            }
            var transform = GetTransform(idOrName);
            var response = FailDatabaseBackedQueueItem(
                transform,
                itemId,
                claimToken,
                reason,
                blocked,
                requestFinalClassification,
                eventSink);
            FinalizeTransformIteration(transform.Id);
            return response;
        }

        /// <summary>
        /// Fails or blocks a DB-backed queue item after validating ownership against the locked SQLite snapshot.
        /// </summary>
        private TransformQueueResponse FailDatabaseBackedQueueItem(
            Transform transform,
            string itemId,
            string claimToken,
            string reason,
            bool blocked,
            bool requestFinalClassification,
            TransformEventSink eventSink)
        {
            InputValidation.ValidateResourceToken(itemId?.Trim(), "Item id");
            var status = blocked ? TransformQueueItemStatus.Blocked : TransformQueueItemStatus.Failed;
            var snapshotItem = GetQueueItem(transform, itemId);
            var target = snapshotItem.ItemKind is TransformQueueItemKind.Target
                ? GetTarget(transform, snapshotItem.TargetId)
                : null;
            var failedItem = TransformDatabase.Open(transform.DatabaseFilePath).FailQueueItem(
                transform,
                target,
                itemId,
                HashClaimToken(claimToken),
                reason,
                blocked,
                requestFinalClassification);
            var item = transform.QueueState.Items.FirstOrDefault(entry =>
                string.Equals(entry.ItemId, failedItem?.ItemId, StringComparison.OrdinalIgnoreCase))
                ?? failedItem;
            (eventSink ?? CreateEventSink(transform)).Emit(
                blocked ? TransformEventKinds.Queue.Item.Blocked : TransformEventKinds.Queue.Item.Failed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState.IterationId,
                    TargetId = item.TargetId,
                    QueueItemId = item.ItemId,
                    QueueAttempt = item.Attempt,
                    Severity = blocked ? "warning" : "error",
                    Status = status,
                    Summary = CreateQueueWorkItemSummary(item, blocked ? "blocked" : "failed"),
                    Reason = reason.Trim(),
                    Attributes = CreateQueueItemEventAttributes(transform, item)
                });
            return CreateQueueResponse(transform, "fail", targetId: item.TargetId, itemId: item.ItemId,
                reason: reason.Trim());
        }

        /// <summary>
        /// Creates a stable item id from the target id.
        /// </summary>
        private static string CreateItemId(TransformTarget target) =>
            $"item_{StringUtils.ToKebabCase(target.Id)}";

        /// <summary>
        /// Resolves configured parallelism to a concrete cap for a queue execution.
        /// </summary>
        private static int ResolveQueueParallelism(int itemCount, int configuredParallelism)
        {
            if (itemCount <= 0) {
                return 0;
            }
            var resolved = configuredParallelism > 0
                ? configuredParallelism
                : ResolveAutoParallelDegree();
            return Math.Min(Math.Max(1, resolved), itemCount);
        }

        /// <summary>
        /// Creates a compact count bag for queue transition events.
        /// </summary>
        private static Dictionary<string, int> CreateQueueEventCounts(Transform transform)
        {
            var counts = TransformQueueStateSemantics.CountItems(transform?.QueueState);
            return new Dictionary<string, int> {
                ["total"] = counts.Total,
                ["pending"] = counts.Pending,
                ["claimed"] = counts.Claimed,
                ["completed"] = counts.Done,
                ["failed"] = counts.Failed,
                ["canceled"] = counts.Canceled,
                ["blocked"] = counts.Blocked
            };
        }

        /// <summary>
        /// Creates queue event attributes with work kind, generations, counts, and optional changed-file count.
        /// </summary>
        private static Dictionary<string, object> CreateQueueItemEventAttributes(
            Transform transform,
            TransformQueueItemState item,
            int? changedFiles = null)
        {
            var counts = CreateQueueEventCounts(transform);
            var attributes = counts.ToDictionary(entry => entry.Key, entry => (object)entry.Value);
            attributes["itemKind"] = item.ItemKind;
            if (TransformQueueItemKind.UsesGeneration(item.ItemKind)) {
                attributes["requestedGeneration"] = item.RequestedGeneration;
                attributes["claimedGeneration"] = item.ClaimedGeneration;
                attributes["completedGeneration"] = item.CompletedGeneration;
            }
            if (changedFiles is not null) {
                attributes["changedFiles"] = changedFiles.Value;
            }
            return attributes;
        }

        /// <summary>
        /// Creates a consistent human-facing queue work-item summary.
        /// </summary>
        private static string CreateQueueWorkItemSummary(TransformQueueItemState item, string action)
        {
            var workKind = item?.ItemKind switch {
                TransformQueueItemKind.Classification => "classification",
                TransformQueueItemKind.Review => "review",
                _ => "target"
            };
            return $"Queue `{workKind}` work item {action}.";
        }

        /// <summary>
        /// Describes the outcome of requesting another queue work-item generation.
        /// </summary>
        private static string CreateQueueWorkItemRequestSummary(TransformQueueItemState item) =>
            CreateQueueWorkItemSummary(
                item,
                item?.Status switch {
                    TransformQueueItemStatus.Failed => "request failed",
                    TransformQueueItemStatus.Blocked => "request blocked",
                    _ => "requested"
                });

        /// <summary>
        /// Creates a compact Queue API response from current persisted state and optional operation details.
        /// </summary>
        internal static TransformQueueResponse CreateQueueResponse(
            Transform transform,
            string operation,
            bool ok = true,
            TransformQueueClaim claim = null,
            string targetId = null,
            string itemId = null,
            string submissionId = null,
            string reason = null,
            IReadOnlyList<string> changedFiles = null,
            IReadOnlyList<TransformDiagnostic> diagnostics = null,
            string capacityItemKind = TransformQueueItemKind.Target)
        {
            transform.QueueState = transform.QueueState?.Normalize() ?? new TransformQueueState();
            var effectiveState = TransformQueueStateSemantics.ResolveRootState(transform.QueueState);
            var capacity = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadQueueCapacity(transform, capacityItemKind);
            var counts = TransformQueueStateSemantics.CountItems(transform.QueueState);
            var claimHealth = TransformQueueStateSemantics.CreateClaimHealth(transform.QueueState);
            diagnostics = AddQueueHealthDiagnostics(diagnostics, claimHealth);
            return new TransformQueueResponse {
                Ok = ok,
                Operation = operation,
                State = effectiveState,
                StateVersion = transform.QueueState.StateVersion,
                Capacity = capacity,
                Counts = counts,
                ClaimHealth = claimHealth,
                Claim = claim,
                TargetId = targetId,
                ItemId = itemId,
                SubmissionId = submissionId,
                Reason = reason,
                ChangedFiles = changedFiles is { Count: > 0 } ? changedFiles : null,
                Diagnostics = diagnostics is { Count: > 0 } ? diagnostics : null
            };
        }

        /// <summary>
        /// Adds queue-health diagnostics that explain capacity/state surprises.
        /// </summary>
        private static IReadOnlyList<TransformDiagnostic> AddQueueHealthDiagnostics(
            IReadOnlyList<TransformDiagnostic> diagnostics,
            TransformQueueClaimHealth claimHealth)
        {
            var list = diagnostics is null
                ? new List<TransformDiagnostic>()
                : [.. diagnostics];
            if ((claimHealth?.StaleClaimCount ?? 0) > 0
                && !list.Any(diagnostic => diagnostic.Code is "stale-claims")) {
                list.Add(new TransformDiagnostic {
                    Severity = "warning",
                    Code = "stale-claims",
                    Message = $"{claimHealth.StaleClaimCount} queue claim(s) have expired leases.",
                    Suggestion = "Inspect live workers; expired leases will be reclaimed by the next claim attempt."
                });
            }
            return list;
        }

        /// <summary>
        /// Creates an opaque claim token returned once to the executor.
        /// </summary>
        private static string CreateClaimToken() =>
            "ct_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

        /// <summary>
        /// Hashes a claim token for persisted comparison.
        /// </summary>
        private static string HashClaimToken(string token) =>
            HashUtils.GetSha256Hex(token);

        /// <summary>
        /// Returns whether abandoned recovery rows still await their terminal event.
        /// </summary>
        private static bool HasUnpublishedAbandonedIterationRecovery(
            TransformQueueState state,
            bool currentIterationHasTerminalEvent)
        {
            return !currentIterationHasTerminalEvent
                && (state?.Items ?? []).Any(item =>
                    item.Status is TransformQueueItemStatus.Failed
                    && (string.Equals(
                            item.FailureReason,
                            TransformQueueStateSemantics.ExpiredClaimFailureReason,
                            StringComparison.Ordinal)
                        || string.Equals(
                            item.FailureReason,
                            TransformQueueStateSemantics.AbandonedIterationFailureReason,
                            StringComparison.Ordinal)));
        }

        /// <summary>
        /// Ensures the transform has an active or historical queue execution.
        /// </summary>
        private static void EnsureQueueInitialized(Transform transform)
        {
            if (transform.QueueState?.Items is not { Count: > 0 }) {
                throw new InvalidOperationException(
                    $"Transform queue for `{transform.Name}` has not been initialized.");
            }
        }

        /// <summary>
        /// Finds a queue item by id after validating the id form.
        /// </summary>
        private static TransformQueueItemState GetQueueItem(Transform transform, string itemId)
        {
            EnsureQueueInitialized(transform);
            InputValidation.ValidateResourceToken(itemId?.Trim(), "Item id");
            return transform.QueueState.Items.FirstOrDefault(item =>
                string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
        }

        /// <summary>
        /// Starts and atomically persists one transform iteration.
        /// </summary>
        private void StartTransformIteration(
            Transform transform,
            IReadOnlyList<TransformTarget> iterationTargets,
            TransformIterationGuidanceResolution iterationGuidance,
            Func<TransformQueueState, bool, TransformQueueState> update)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(iterationTargets, nameof(iterationTargets));
            ArgumentNullException.ThrowIfNull(iterationGuidance, nameof(iterationGuidance));
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            TransformReviewPublishedSnapshot previousReviewSnapshot = null;
            if (transform.QueueState?.IterationId is long iterationId
                && (!TransformQueueStateSemantics.IsRunning(transform.QueueState)
                    || database.HasIterationTerminalEvent(transform, iterationId))) {
                previousReviewSnapshot = BuildCurrentReviewSnapshot(transform);
            }
            database.StartTransformIteration(
                transform,
                iterationTargets,
                iterationGuidance,
                previousReviewSnapshot,
                update);
        }

        /// <summary>
        /// Normalizes submitted changed files and rejects paths outside the permitted boundary.
        /// </summary>
        private static IReadOnlyList<KeyValuePair<string, FileChangeKind>> NormalizeSubmittedChangedFiles(
            TransformTarget target,
            IEnumerable<TransformQueueChangedFile> changedFiles)
        {
            var normalized = new List<KeyValuePair<string, FileChangeKind>>();
            foreach (var file in changedFiles ?? []) {
                var path = file.Path?.Trim();
                InputValidation.ValidateRelativePathLikeToken(path, "changedFiles[].path");
                if (string.IsNullOrWhiteSpace(path)) {
                    continue;
                }
                path = PathUtils.NormalizePathToUnixStyle(path);
                if (IsSubmittedComposeStatePath(target, path)
                    || path.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)) {
                    throw new UnauthorizedAccessException($"Changed file `{path}` is outside the permitted queue boundary.");
                }
                if (!IsWithinSubmittedWriteBoundary(target, path)) {
                    throw new UnauthorizedAccessException($"Changed file `{path}` is outside the permitted queue write boundary.");
                }
                normalized.Add(new KeyValuePair<string, FileChangeKind>(
                    PathUtils.Normalize(Path.Combine(target.WorkspaceDirectory, path)),
                    file.ChangeType));
            }
            return [.. normalized
                .GroupBy(file => file.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                .OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns whether a submitted target-relative file is inside the target write boundary.
        /// </summary>
        private static bool IsWithinSubmittedWriteBoundary(TransformTarget target, string targetRelativePath)
        {
            if (string.IsNullOrWhiteSpace(target?.WriteBoundary)) {
                return true;
            }
            var boundaryPrefix = NormalizeBoundaryPrefix(target.WriteBoundary);
            if (string.IsNullOrWhiteSpace(boundaryPrefix)) {
                return true;
            }
            return PathUtils.IsSameOrUnderRelativePath(targetRelativePath, boundaryPrefix);
        }

        /// <summary>
        /// Returns whether the submitted path points at this transform's configured state directory.
        /// </summary>
        private static bool IsSubmittedComposeStatePath(TransformTarget target, string path)
        {
            var stateDirectory = target?.Root?.StateDirectory;
            var workspaceRoot = target?.Root?.WorkspaceMetadata?.WorkspaceRoot;
            if (string.IsNullOrWhiteSpace(path)
                || !PathUtils.TryGetRelativePathUnderDirectory(stateDirectory, workspaceRoot, out var relativeStatePath)) {
                return false;
            }
            return !string.IsNullOrWhiteSpace(relativeStatePath)
                && PathUtils.IsSameOrUnderRelativePath(path, relativeStatePath);
        }

        /// <summary>
        /// Converts a glob-like write boundary into a non-wildcard path prefix.
        /// </summary>
        private static string NormalizeBoundaryPrefix(string boundary)
        {
            boundary = PathUtils.NormalizePathToUnixStyle(boundary?.Trim() ?? string.Empty).TrimStart('/');
            var wildcardIndex = boundary.IndexOfAny(['*', '?']);
            if (wildcardIndex >= 0) {
                boundary = boundary[..wildcardIndex];
            }
            return boundary.TrimEnd('/');
        }
    }
}
