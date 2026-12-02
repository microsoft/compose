////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_queue_database.cs
//
//  Abstract:
//      Durable queue transactions for Compose transforms.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.Json;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// SQLite-backed transform queue transactions.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Updates queue state inside one SQLite transaction and refreshes the in-memory transform snapshot.
        /// </summary>
        internal TransformQueueState UpdateQueueState(
            Transform transform,
            Func<TransformQueueState, TransformQueueState> update)
        {
            return UpdateQueueStateAndTargetExecution(transform, update);
        }

        /// <summary>
        /// Starts one new iteration and resets only the selected targets' iteration-local execution state.
        /// </summary>
        internal TransformQueueState StartTransformIteration(
            Transform transform,
            IReadOnlyList<TransformTarget> iterationTargets,
            TransformIterationGuidanceResolution iterationGuidance,
            TransformReviewPublishedSnapshot previousReviewSnapshot,
            Func<TransformQueueState, bool, TransformQueueState> update)
        {
            ArgumentNullException.ThrowIfNull(iterationTargets, nameof(iterationTargets));
            ArgumentNullException.ThrowIfNull(iterationGuidance, nameof(iterationGuidance));
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            return PersistQueueStateAndTargetExecution(
                transform,
                (current, connection, transaction) => update(
                    current,
                    current.IterationId is not null
                        && HasIterationTerminalEvent(connection, transaction, transform.Id, current.IterationId.Value)),
                iterationTargets: iterationTargets,
                iterationGuidance: iterationGuidance,
                previousReviewSnapshot: previousReviewSnapshot);
        }

        /// <summary>
        /// Saves cancellation intent under the normal queue writer lock.
        /// </summary>
        internal bool RequestCancellation(
            Transform transform,
            TransformCancellationRequest request,
            out IReadOnlyList<TransformQueueItemState> canceledItems)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.IterationId <= 0) throw new ArgumentOutOfRangeException(nameof(request.IterationId));
            if (request.TargetIds is { Count: 0 }) throw new ArgumentException("Select at least one target.");
            var selected = request.TargetIds is null
                ? null
                : new HashSet<string>(request.TargetIds, StringComparer.OrdinalIgnoreCase);
            foreach (var id in selected ?? []) {
                InputValidation.ValidateResourceToken(id, "Target id");
            }
            var cancellation = request.SkipReview
                ? TransformCancellation.SkipReview
                : TransformCancellation.ReviewChanges;
            var changed = false;
            var canceled = new List<TransformQueueItemState>();
            UpdateQueueState(transform, current => {
                changed = false;
                canceled.Clear();
                if (current.IterationId != request.IterationId) {
                    throw new InvalidOperationException("The iteration changed. Reopen cancellation.");
                }
                if (!TransformQueueStateSemantics.IsRunning(current)) {
                    throw new InvalidOperationException("The iteration is no longer running.");
                }
                var activeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in current.Items) {
                    if (item.ItemKind is TransformQueueItemKind.Target
                        && item.Status is TransformQueueItemStatus.Pending or TransformQueueItemStatus.Claimed) {
                        activeTargets.Add(item.TargetId);
                    }
                }
                if (selected is not null && !selected.IsSubsetOf(activeTargets)) {
                    throw new InvalidOperationException("A selected target is no longer running or queued. Reopen cancellation.");
                }
                if (selected is null && !request.SkipReview && activeTargets.Count == 0) {
                    throw new InvalidOperationException("No target execution remains to cancel.");
                }
                var items = new List<TransformQueueItemState>(current.Items.Count);
                var now = DateTime.UtcNow;
                foreach (var item in current.Items) {
                    var nextCancellation = selected?.Contains(item.TargetId ?? "") == true
                        ? TransformQueueStateSemantics.MergeCancellation(item.Cancellation, cancellation)
                        : item.Cancellation;
                    changed |= nextCancellation != item.Cancellation;
                    var next = item with { Cancellation = nextCancellation };
                    if (item.ItemKind is TransformQueueItemKind.Target
                        && item.Status is TransformQueueItemStatus.Pending
                        && (selected is null || selected.Contains(item.TargetId))) {
                        next = next with {
                            Status = TransformQueueItemStatus.Canceled,
                            Cancellation = TransformQueueStateSemantics.MergeCancellation(item.Cancellation, cancellation),
                            Summary = "Execution canceled by user.",
                            CompletedAt = now
                        };
                        canceled.Add(next);
                        changed = true;
                    }
                    else if (selected is null && request.SkipReview
                        && TransformQueueItemKind.UsesGeneration(item.ItemKind)
                        && item.Status is TransformQueueItemStatus.Pending) {
                        next = next with {
                            Status = TransformQueueItemStatus.Canceled,
                            Cancellation = TransformCancellation.SkipReview,
                            Summary = "Analysis canceled by user.",
                            CompletedAt = now
                        };
                        canceled.Add(next);
                        changed = true;
                    }
                    items.Add(next);
                }
                var iterationCancellation = selected is null
                    ? TransformQueueStateSemantics.MergeCancellation(current.Cancellation, cancellation)
                    : current.Cancellation;
                changed |= iterationCancellation != current.Cancellation;
                if (!changed) return current;
                if (canceled.Count > 0 && iterationCancellation is not TransformCancellation.SkipReview) {
                    items = new List<TransformQueueItemState>(RequestFinalClassificationIfTargetsTerminal(
                        items, canceled[canceled.Count - 1], now));
                }
                if (selected is not null && request.SkipReview) {
                    for (var i = 0; i < items.Count; i++) {
                        if (items[i].ItemKind is TransformQueueItemKind.Classification
                            && items[i].RequestedGeneration > 0) {
                            items[i] = AdvanceClassificationGeneration(items[i], DateTime.UtcNow);
                        }
                    }
                }
                return current with {
                    StateVersion = current.StateVersion + 1,
                    Cancellation = iterationCancellation,
                    Items = items,
                    UpdatedAt = now
                };
            });
            canceledItems = canceled;
            return changed;
        }

        /// <summary>
        /// Fails every non-terminal item in the current iteration after iteration-level infrastructure faults.
        /// </summary>
        internal TransformQueueState FailQueueIteration(Transform transform, string reason)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(reason, nameof(reason));
            return UpdateQueueState(transform, current => {
                current = current?.Normalize() ?? new TransformQueueState();
                var now = DateTime.UtcNow;
                var changed = false;
                var items = current.Items.Select(item => {
                    if (TransformQueueItemStatus.IsTerminal(item.Status)) {
                        return item;
                    }
                    changed = true;
                    return (item with {
                        Status = TransformQueueItemStatus.Failed,
                        ClaimedGeneration = null,
                        ClaimedBy = null,
                        ClaimTokenHash = null,
                        FailureReason = reason.Trim(),
                        LeaseExpiresAt = null,
                        LastHeartbeatAt = null,
                        CompletedAt = now,
                        FailedAt = now
                    }).Normalize();
                }).ToList();
                if (!changed) {
                    return current;
                }
                var next = current with {
                    StateVersion = current.StateVersion + 1,
                    Items = [.. items],
                    UpdatedAt = now
                };
                return next with {
                    State = TransformQueueStateSemantics.ResolveRootState(next)
                };
            });
        }

        /// <summary>
        /// Updates queue state and an optional target execution snapshot in one SQLite transaction.
        /// </summary>
        internal TransformQueueState UpdateQueueStateAndTargetExecution(
            Transform transform,
            Func<TransformQueueState, TransformQueueState> update,
            TransformTarget target = null,
            TargetPassUpdate passUpdate = null,
            TargetExecutionDecisionUpdate decisionUpdate = null)
        {
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            return PersistQueueStateAndTargetExecution(
                transform,
                (current, _, _) => update(current),
                iterationTargets: null,
                iterationGuidance: null,
                target: target,
                passUpdate: passUpdate,
                decisionUpdate: decisionUpdate);
        }

        /// <summary>
        /// Applies a queue transition and optional iteration inputs in one write transaction.
        /// </summary>
        private TransformQueueState PersistQueueStateAndTargetExecution(
            Transform transform,
            Func<TransformQueueState, SqliteConnection, SqliteTransaction, TransformQueueState> update,
            IReadOnlyList<TransformTarget> iterationTargets,
            TransformIterationGuidanceResolution iterationGuidance,
            TransformReviewPublishedSnapshot previousReviewSnapshot = null,
            TransformTarget target = null,
            TargetPassUpdate passUpdate = null,
            TargetExecutionDecisionUpdate decisionUpdate = null,
            Action<SqliteConnection, SqliteTransaction, long> persistIterationInputs = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var rootState = LoadRootState(connection, transaction) ?? CreateRootState(transform);
            var currentQueue = rootState.QueueState?.Normalize() ?? new TransformQueueState();
            var nextQueue = update(currentQueue, connection, transaction)?.Normalize() ?? new TransformQueueState();
            var iterationStarted = false;
            if (nextQueue.IterationId is null && (nextQueue.Items?.Count ?? 0) > 0) {
                if (nextQueue.Startup?.RetryOfIterationId is long retryIterationId) {
                    TransformQueueStateSemantics.ValidateRetry(currentQueue, retryIterationId);
                    var review = LoadReviewState(connection, transaction, transform.Id, retryIterationId);
                    if (review?.Decisions.Count > 0) {
                        throw new InvalidOperationException(
                            "Review feedback has been added. Submit it from the Review page instead of retrying.");
                    }
                }
                var iterationId = AllocateIterationId(connection, transaction, transform.Id);
                iterationStarted = true;
                nextQueue = nextQueue with {
                    IterationId = iterationId,
                    ContractRevision = nextQueue.Startup?.RetryOfIterationId is not null
                        ? currentQueue.ContractRevision
                        : nextQueue.Items.Any(item => item.ItemKind is TransformQueueItemKind.Target)
                        ? CaptureContractForIteration(connection, transaction, transform)
                        : currentQueue.ContractRevision,
                    Items = [.. nextQueue.Items.Select(item => item with {
                        IterationId = iterationId
                    })]
};
            }
            else if (nextQueue.IterationId is not null) {
                nextQueue = nextQueue with {
                    Items = [.. (nextQueue.Items ?? []).Select(item => item with {
                        IterationId = item.IterationId ?? nextQueue.IterationId
                    })]
};
            }
            var queueChanged = !QueueStatesEquivalent(currentQueue, nextQueue);
            if (iterationStarted) {
                ValidateIterationTargetIdentity(
                    connection,
                    transaction,
                    transform.Id,
                    iterationTargets ?? []);
                InsertTargets(
                    connection,
                    transaction,
                    transform.Id,
                    iterationTargets ?? []);
            }
            var nextTargetStatus = TransformTargetStatusIndex.Reconcile(
                rootState.TargetStatus,
                transform.Targets,
                nextQueue);
            if (iterationStarted) {
                foreach (var iterationTarget in iterationTargets ?? []) {
                    nextTargetStatus = nextTargetStatus.Upsert(new TransformTargetStatusEntry {
                        TargetId = iterationTarget.Id,
                        Status = "queued",
                        DecisionKind = null,
                        Tags = [],
                        UpdatedAt = nextQueue.StartedAt ?? DateTime.UtcNow
                    });
                }
            }
            var updatedAt = DateTime.UtcNow;
            var nextRootState = rootState with {
                UpdatedAt = updatedAt,
                QueueState = nextQueue,
                TargetStatus = nextTargetStatus
            };
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertQueueState(connection, transaction, transform.Id, currentQueue, nextQueue);
            if (iterationStarted) {
                persistIterationInputs?.Invoke(connection, transaction, nextQueue.IterationId.Value);
                if (previousReviewSnapshot?.Index.SourceIterationId != currentQueue.IterationId) {
                    throw new TransformReviewPublishedSnapshotChangedException();
                }
                PersistPublishedReviewSnapshot(
                    connection,
                    transaction,
                    transform,
                    previousReviewSnapshot);
                PersistIterationGuidance(
                    connection,
                    transaction,
                    transform.Id,
                    nextQueue.IterationId.Value,
                    iterationGuidance,
                    nextQueue.StartedAt ?? updatedAt);
            }
            UpsertChangedTargetStatusEntries(connection, transaction, transform.Id, rootState.TargetStatus, nextTargetStatus);
            if (iterationStarted) {
                var startedAt = nextQueue.StartedAt ?? updatedAt;
                foreach (var iterationTarget in iterationTargets ?? []) {
                    ResetTargetExecutionForIteration(
                        connection,
                        transaction,
                        transform,
                        iterationTarget,
                        nextQueue.IterationId.Value,
                        startedAt);
                }
            }
            if (queueChanged && target is not null && (passUpdate is not null || decisionUpdate is not null)) {
                ApplyTargetExecutionUpdates(
                    connection,
                    transaction,
                    transform,
                    target,
                    passUpdate,
                    decisionUpdate);
            }
            if (queueChanged) {
                foreach (var item in nextQueue.Items) {
                    if (item.ItemKind is not TransformQueueItemKind.Target
                        || item.Status is not TransformQueueItemStatus.Canceled) continue;
                    var previous = currentQueue.Items.Find(value => value.ItemId == item.ItemId);
                    if (previous?.Status is not TransformQueueItemStatus.Pending) continue;
                    var canceledTarget = transform.GetTarget(item.TargetId)
                        ?? throw new InvalidDataException($"Canceled queue target `{item.TargetId}` was not found.");
                    ApplyTargetExecutionUpdates(
                        connection, transaction, transform, canceledTarget, passUpdate: null,
                        new TargetExecutionDecisionUpdate {
                            Decision = ExecutionDecisionKind.Canceled,
                            Reason = item.Summary,
                            Tags = ["user-stopped"]
                        });
                }
            }
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return nextQueue;
        }

        /// <summary>
        /// Prevents a durable target id from being rebound to a different source boundary.
        /// </summary>
        private static void ValidateIterationTargetIdentity(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<TransformTarget> targets)
        {
            foreach (var target in targets) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT path, write_boundary
                    FROM targets
                    WHERE transform_id = $transform_id AND target_id = $target_id
                    LIMIT 1;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$target_id", target.Id);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) {
                    continue;
                }
                var persistedPath = reader.IsDBNull(0) ? null : reader.GetString(0);
                var persistedBoundary = reader.IsDBNull(1) ? null : reader.GetString(1);
                var normalizedPersistedPath = string.IsNullOrWhiteSpace(persistedPath)
                    ? null
                    : PathUtils.Normalize(persistedPath);
                var normalizedCurrentPath = string.IsNullOrWhiteSpace(target.WorkspaceDirectory)
                    ? null
                    : PathUtils.Normalize(target.WorkspaceDirectory);
                if (!string.Equals(
                        normalizedPersistedPath,
                        normalizedCurrentPath,
                        StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(
                        persistedBoundary?.Trim(),
                        target.WriteBoundary?.Trim(),
                        StringComparison.OrdinalIgnoreCase)) {
                    throw new InvalidOperationException(
                        $"Target id `{target.Id}` is already enrolled with source `{persistedPath}` and write boundary `{persistedBoundary ?? "(workspace)"}`; it cannot be rebound to `{target.WorkspaceDirectory}` and `{target.WriteBoundary ?? "(workspace)"}`.");
                }
            }
        }

        /// <summary>
        /// Returns whether an iteration already has a durable terminal event.
        /// </summary>
        internal bool HasIterationTerminalEvent(Transform transform, long iterationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            return HasIterationTerminalEvent(
                connectionLease.Connection,
                null,
                transform.Id,
                iterationId);
        }

        /// <summary>
        /// Returns whether this iteration lifecycle has a recorded start.
        /// </summary>
        private static bool HasIterationStartedEvent(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT EXISTS (
                    SELECT 1 FROM events
                    WHERE transform_id = $transform_id AND iteration_id = $iteration_id AND kind = $kind
                );
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$kind", TransformEventKinds.Iteration.Started);
            return Convert.ToInt32(command.ExecuteScalar()) != 0;
        }

        /// <summary>
        /// Returns whether the current iteration has a durable terminal event.
        /// </summary>
        private static bool HasIterationTerminalEvent(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM events
                    WHERE transform_id = $transform_id
                      AND iteration_id = $iteration_id
                      AND kind IN ($completed_kind, $failed_kind, $canceled_kind)
                    LIMIT 1
                );
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$completed_kind", TransformEventKinds.Iteration.Completed);
            AddParameter(command, "$failed_kind", TransformEventKinds.Iteration.Failed);
            AddParameter(command, "$canceled_kind", TransformEventKinds.Iteration.Canceled);
            return Convert.ToInt32(command.ExecuteScalar()) != 0;
        }

        /// <summary>
        /// Allocates the next monotonic per-transform iteration id inside the caller's write transaction.
        /// </summary>
        private static long AllocateIterationId(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT COALESCE(MAX(iteration_id), 0) + 1
                FROM transform_iterations
                WHERE transform_id = $transform_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>
        /// Loads live queue claim capacity from the current DB queue snapshot.
        /// </summary>
        internal TransformQueueCapacity LoadQueueCapacity(Transform transform, string itemKind)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var state = LoadQueueState(connection, transaction: null, transform.Id);
            var capacity = CreateQueueCapacity(transform, state, itemKind);
            snapshot.Commit();
            return capacity;
        }

        /// <summary>
        /// Loads the singleton semantic classification queue item from a consistent read snapshot.
        /// </summary>
        internal TransformQueueItemState LoadSemanticClassificationQueueItem(Transform transform) =>
            LoadVersionedQueueItem(transform, TransformQueueItemKind.Classification);

        /// <summary>
        /// Loads the singleton review queue item from a consistent read snapshot.
        /// </summary>
        internal TransformQueueItemState LoadReviewQueueItem(Transform transform) =>
            LoadVersionedQueueItem(transform, TransformQueueItemKind.Review);

        /// <summary>
        /// Loads one singleton versioned queue item from a consistent read snapshot.
        /// </summary>
        private TransformQueueItemState LoadVersionedQueueItem(
            Transform transform,
            string itemKind)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var item = LoadQueueState(connection, transaction: null, transform.Id)
                .Items
                .SingleOrDefault(candidate => candidate.ItemKind == itemKind)
                ?? throw new InvalidDataException($"The queue does not contain its singleton `{itemKind}` item.");
            snapshot.Commit();
            return item;
        }

        /// <summary>
        /// Reads the cancellation request for one running claim.
        /// </summary>
        internal TransformCancellation? LoadCancellation(Transform transform, TransformQueueClaim claim)
        {
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT i.cancellation, q.cancellation, q.item_kind
                FROM transform_iterations i
                JOIN queue_items q ON q.transform_id = i.transform_id AND q.iteration_id = i.iteration_id
                WHERE i.transform_id = $transform_id AND i.iteration_id = $iteration_id AND q.item_id = $item_id;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$iteration_id", claim.IterationId);
            AddParameter(command, "$item_id", claim.ItemId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("The execution claim no longer exists.");
            var iterationCancellation = ReadCancellation(reader, 0);
            var itemCancellation = ReadCancellation(reader, 1);
            return TransformQueueStateSemantics.ResolveCancellation(iterationCancellation, itemCancellation, reader.GetString(2));
        }

        /// <summary>
        /// Reads cancellation for active claims in one notification-triggered query.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformCancellation> LoadRequestedCancellations(Transform transform, long iterationId)
        {
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT q.item_id, q.item_kind, i.cancellation, q.cancellation
                FROM transform_iterations i
                JOIN queue_items q ON q.transform_id = i.transform_id AND q.iteration_id = i.iteration_id
                WHERE i.transform_id = $transform_id AND i.iteration_id = $iteration_id
                    AND q.status = 'claimed' AND (i.cancellation IS NOT NULL OR q.cancellation IS NOT NULL);
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$iteration_id", iterationId);
            var requests = new Dictionary<string, TransformCancellation>(StringComparer.OrdinalIgnoreCase);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var cancellation = TransformQueueStateSemantics.ResolveCancellation(
                    ReadCancellation(reader, 2), ReadCancellation(reader, 3), reader.GetString(1));
                if (cancellation is not null) requests.Add(reader.GetString(0), cancellation.Value);
            }
            return requests;
        }

        /// <summary>
        /// Claims the next eligible queue item in a DB transaction and returns the claimed row.
        /// </summary>
        internal TransformQueueItemState ClaimNextQueueItem(
            Transform transform,
            string itemKind,
            string claimTokenHash,
            string claimedBy)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(claimTokenHash, nameof(claimTokenHash));
            TransformQueueItemState claimedItem = null;
            UpdateQueueState(transform, current => {
                current = current?.Normalize() ?? new TransformQueueState();
                if (CreateQueueCapacity(transform, current, itemKind).Available <= 0) {
                    return current;
                }
                var item = FindClaimableQueueItem(transform, current, itemKind);
                if (item is null) {
                    return current;
                }
                var now = DateTime.UtcNow;
                claimedItem = (item with {
                    Status = TransformQueueItemStatus.Claimed,
                    Attempt = item.Attempt + 1,
                    ClaimedGeneration = TransformQueueItemKind.UsesGeneration(item.ItemKind)
                        ? item.RequestedGeneration
                        : null,
                    ClaimedBy = claimedBy,
                    ClaimTokenHash = claimTokenHash,
                    SubmissionId = null,
                    Summary = null,
                    FailureReason = null,
                    ClaimedAt = now,
                    LeaseExpiresAt = now.Add(TransformQueueStateSemantics.ClaimLeaseDuration),
                    LastHeartbeatAt = now,
                    CompletedAt = null,
                    FailedAt = null
                }).Normalize();
                var items = current.Items.Select(entry =>
                    string.Equals(entry.ItemId, claimedItem.ItemId, StringComparison.OrdinalIgnoreCase)
                        ? claimedItem
                        : entry).ToList();
                return current with {
                    StateVersion = current.StateVersion + 1,
                    State = "running",
                    Items = [.. items],
                    UpdatedAt = now
                };
            });
            return claimedItem;
        }

        /// <summary>
        /// Advances the singleton semantic classification generation without interrupting an active claim.
        /// </summary>
        internal TransformQueueItemState RequestSemanticClassification(Transform transform)
        {
            return RequestSemanticClassification(transform, claim: null);
        }

        /// <summary>
        /// Advances the singleton semantic classification generation for a claimed target execution.
        /// </summary>
        internal TransformQueueItemState RequestSemanticClassification(
            Transform transform,
            TransformQueueClaim claim)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            TransformQueueItemState requestedItem = null;
            UpdateQueueState(transform, current => {
                current = current?.Normalize() ?? new TransformQueueState();
                ValidateExecutionClaim(current, transform.Id, claim?.TargetId, claim);
                var item = current.Items.SingleOrDefault(candidate =>
                    candidate.ItemKind is TransformQueueItemKind.Classification)
                    ?? throw new InvalidDataException("The queue does not contain its singleton classification item.");
                var now = DateTime.UtcNow;
                requestedItem = AdvanceClassificationGeneration(item, now);
                var items = current.Items.Select(candidate =>
                    candidate.ItemKind is TransformQueueItemKind.Classification
                        ? requestedItem
                        : candidate).ToList();
                var next = current with {
                    StateVersion = current.StateVersion + 1,
                    Items = [.. items],
                    UpdatedAt = now
                };
                return next with {
                    State = TransformQueueStateSemantics.ResolveRootState(next)
                };
            });
            return requestedItem;
        }

        /// <summary>
        /// Returns whether every durable target queue item has reached a terminal state.
        /// </summary>
        internal bool AreAllTargetQueueItemsTerminal(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return ExecuteReadSnapshot(() => {
                var queue = LoadQueueState(transform.Id)?.Normalize() ?? new TransformQueueState();
                var targetItems = queue.Items.Where(item => item.ItemKind is TransformQueueItemKind.Target).ToList();
                return targetItems.Count > 0
                    && targetItems.All(item => TransformQueueItemStatus.IsTerminal(item.Status));
            });
        }

        /// <summary>
        /// Advances one classification item while preserving active claims and terminal infrastructure failures.
        /// </summary>
        private static TransformQueueItemState AdvanceClassificationGeneration(
            TransformQueueItemState item,
            DateTime now) =>
            RequestGeneration(item, item.RequestedGeneration + 1, now);

        /// <summary>
        /// Requests one newer generation while preserving active claims and terminal failures.
        /// </summary>
        private static TransformQueueItemState RequestGeneration(
            TransformQueueItemState item,
            int generation,
            DateTime now)
        {
            var isClaimed = item.Status is TransformQueueItemStatus.Claimed;
            var isTerminalFailure = item.Status is TransformQueueItemStatus.Failed
                or TransformQueueItemStatus.Canceled
                or TransformQueueItemStatus.Blocked;
            return (item with {
                Status = isClaimed || isTerminalFailure
                    ? item.Status
                    : TransformQueueItemStatus.Pending,
                RequestedGeneration = generation,
                ClaimedGeneration = isClaimed ? item.ClaimedGeneration : null,
                ClaimedBy = isClaimed ? item.ClaimedBy : null,
                ClaimTokenHash = isClaimed ? item.ClaimTokenHash : null,
                SubmissionId = null,
                Summary = isTerminalFailure ? item.Summary : null,
                FailureReason = isTerminalFailure ? item.FailureReason : null,
                ChangedFiles = [],
                ClaimedAt = isClaimed ? item.ClaimedAt : null,
                LeaseExpiresAt = isClaimed ? item.LeaseExpiresAt : null,
                LastHeartbeatAt = isClaimed ? item.LastHeartbeatAt : null,
                CompletedAt = isTerminalFailure ? item.CompletedAt : null,
                FailedAt = isTerminalFailure ? item.FailedAt : null
            }).Normalize();
        }

        /// <summary>
        /// Requests final classification of captured changes once all targets have reached a terminal state.
        /// </summary>
        private static IReadOnlyList<TransformQueueItemState> RequestFinalClassificationIfTargetsTerminal(
            IReadOnlyList<TransformQueueItemState> items,
            TransformQueueItemState transitionedItem,
            DateTime now)
        {
            if (transitionedItem?.ItemKind is not TransformQueueItemKind.Target
                || (items ?? []).Any(item =>
                    item.ItemKind is TransformQueueItemKind.Target
                    && !TransformQueueItemStatus.IsTerminal(item.Status))) {
                return items ?? [];
            }
            var classification = items.Single(item =>
                item.ItemKind is TransformQueueItemKind.Classification);
            var requested = AdvanceClassificationGeneration(classification, now);
            return [.. items.Select(item =>
                item.ItemKind is TransformQueueItemKind.Classification
                    ? requested
                    : item)];
        }

        /// <summary>
        /// Fails one versioned review queue item after an executor infrastructure exception.
        /// </summary>
        internal TransformQueueItemState FailReviewQueueInfrastructure(
            Transform transform,
            string itemId,
            string reason)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(itemId, nameof(itemId));
            ArgumentException.ThrowIfNullOrWhiteSpace(reason, nameof(reason));
            TransformQueueItemState failedItem = null;
            UpdateQueueState(transform, current => {
                current = current?.Normalize() ?? new TransformQueueState();
                var item = current.Items.SingleOrDefault(candidate =>
                    string.Equals(candidate.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
                if (!TransformQueueItemKind.UsesGeneration(item.ItemKind)) {
                    throw new InvalidDataException($"Queue item `{itemId}` is not versioned review work.");
                }
                if (TransformQueueItemStatus.IsTerminal(item.Status)) {
                    failedItem = item;
                    return current;
                }
                var now = DateTime.UtcNow;
                failedItem = (item with {
                    Status = TransformQueueItemStatus.Failed,
                    ClaimedGeneration = null,
                    ClaimedBy = null,
                    ClaimTokenHash = null,
                    Summary = $"Queue `{item.ItemKind}` infrastructure failed.",
                    FailureReason = reason.Trim(),
                    ClaimedAt = null,
                    LeaseExpiresAt = null,
                    LastHeartbeatAt = null,
                    CompletedAt = now,
                    FailedAt = now
                }).Normalize();
                var next = current with {
                    StateVersion = current.StateVersion + 1,
                    Items = [.. current.Items.Select(candidate =>
                        string.Equals(candidate.ItemId, itemId, StringComparison.OrdinalIgnoreCase)
                            ? failedItem
                            : candidate)],
                    UpdatedAt = now
                };
                return next with {
                    State = TransformQueueStateSemantics.ResolveRootState(next)
                };
            });
            return failedItem;
        }

        /// <summary>
        /// Extends the lease for a claimed queue item.
        /// </summary>
        internal TransformQueueItemState HeartbeatQueueItem(
            Transform transform,
            string itemId,
            string claimTokenHash)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(itemId, nameof(itemId));
            ArgumentException.ThrowIfNullOrWhiteSpace(claimTokenHash, nameof(claimTokenHash));
            TransformQueueItemState heartbeatItem = null;
            UpdateQueueState(transform, current => {
                current = current?.Normalize() ?? new TransformQueueState();
                var currentItem = current.Items.FirstOrDefault(item =>
                    string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
                ValidateClaimHash(currentItem, claimTokenHash, itemId);
                if (currentItem.Status is not TransformQueueItemStatus.Claimed) {
                    throw new InvalidOperationException($"Queue item `{itemId}` is `{currentItem.Status}` and cannot be heartbeated.");
                }
                var now = DateTime.UtcNow;
                heartbeatItem = currentItem with {
                    LeaseExpiresAt = now.AddMinutes(30),
                    LastHeartbeatAt = now
                };
                var items = current.Items.Select(item =>
                    string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase)
                        ? heartbeatItem
                        : item).ToList();
                return current with {
                    StateVersion = current.StateVersion + 1,
                    Items = [.. items],
                    UpdatedAt = now
                };
            });
            return heartbeatItem;
        }

        /// <summary>
        /// Completes one claimed queue item and optionally records coupled target execution updates.
        /// </summary>
        internal TransformQueueItemState CompleteQueueItem(
            Transform transform,
            TransformTarget target,
            string itemId,
            string claimTokenHash,
            string submissionId,
            string summary,
            IReadOnlyList<string> changedFiles,
            bool validationFailed,
            string failureReason,
            TargetPassUpdate passUpdate,
            TargetExecutionDecisionUpdate decisionUpdate,
            bool requestFinalClassification)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(itemId, nameof(itemId));
            ArgumentException.ThrowIfNullOrWhiteSpace(submissionId, nameof(submissionId));
            TransformQueueItemState completedItem = null;
            UpdateQueueStateAndTargetExecution(
                transform,
                currentState => {
                    currentState = currentState?.Normalize() ?? new TransformQueueState();
                    var currentItem = currentState.Items.FirstOrDefault(item =>
                        string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
                    if (string.Equals(currentItem.SubmissionId, submissionId, StringComparison.OrdinalIgnoreCase)
                        && currentItem.Status is TransformQueueItemStatus.Done or TransformQueueItemStatus.Failed) {
                        completedItem = currentItem;
                        return currentState;
                    }
                    ValidateClaimHash(currentItem, claimTokenHash, itemId);
                    if (currentItem.Status is not TransformQueueItemStatus.Claimed) {
                        throw new InvalidOperationException($"Queue item `{itemId}` is `{currentItem.Status}` and cannot be completed.");
                    }
                    var now = DateTime.UtcNow;
                    completedItem = (validationFailed
                        ? currentItem with {
                            Status = TransformQueueItemStatus.Failed,
                            ClaimedBy = null,
                            ClaimTokenHash = null,
                            SubmissionId = submissionId,
                            Summary = summary,
                            FailureReason = failureReason,
                            ChangedFiles = [.. (changedFiles ?? [])],
                            LeaseExpiresAt = null,
                            LastHeartbeatAt = null,
                            CompletedAt = now,
                            FailedAt = now
                        }
                        : currentItem with {
                            Status = TransformQueueItemStatus.Done,
                            ClaimedBy = null,
                            ClaimTokenHash = null,
                            SubmissionId = submissionId,
                            Summary = summary,
                            ChangedFiles = [.. (changedFiles ?? [])],
                            LeaseExpiresAt = null,
                            LastHeartbeatAt = null,
                            CompletedAt = now,
                            FailedAt = null
                        }).Normalize();
                    IReadOnlyList<TransformQueueItemState> items = [.. currentState.Items.Select(item =>
                        string.Equals(item.ItemId, completedItem.ItemId, StringComparison.OrdinalIgnoreCase)
                            ? completedItem
                            : item)];
                    if (requestFinalClassification
                        && currentState.Cancellation is not TransformCancellation.SkipReview) {
                        items = RequestFinalClassificationIfTargetsTerminal(
                            items, completedItem, now);
                    }
                    var nextState = currentState with {
                        StateVersion = currentState.StateVersion + 1,
                        Items = [.. items],
                        UpdatedAt = now
                    };
                    return nextState with {
                        State = TransformQueueStateSemantics.ResolveRootState(nextState)
                    };
                },
                target,
                passUpdate,
                decisionUpdate);
            return completedItem;
        }

        /// <summary>
        /// Fails or blocks one claimed queue item and records the coupled target decision.
        /// </summary>
        internal TransformQueueItemState FailQueueItem(
            Transform transform,
            TransformTarget target,
            string itemId,
            string claimTokenHash,
            string reason,
            bool blocked,
            bool requestFinalClassification)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(itemId, nameof(itemId));
            ArgumentException.ThrowIfNullOrWhiteSpace(reason, nameof(reason));
            var status = blocked ? TransformQueueItemStatus.Blocked : TransformQueueItemStatus.Failed;
            var decision = blocked ? ExecutionDecisionKind.Blocked : ExecutionDecisionKind.Failed;
            TransformQueueItemState failedItem = null;
            UpdateQueueStateAndTargetExecution(
                transform,
                currentState => {
                    currentState = currentState?.Normalize() ?? new TransformQueueState();
                    var currentItem = currentState.Items.FirstOrDefault(item =>
                        string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
                    if (currentItem.ItemKind is TransformQueueItemKind.Target && target is null) {
                        throw new InvalidDataException($"Target queue item `{itemId}` requires its target.");
                    }
                    ValidateClaimHash(currentItem, claimTokenHash, itemId);
                    if (currentItem.Status is not TransformQueueItemStatus.Claimed) {
                        throw new InvalidOperationException($"Queue item `{itemId}` is `{currentItem.Status}` and cannot be failed.");
                    }
                    var now = DateTime.UtcNow;
                    failedItem = (currentItem with {
                        Status = status,
                        ClaimedGeneration = null,
                        ClaimedBy = null,
                        ClaimTokenHash = null,
                        FailureReason = reason.Trim(),
                        LeaseExpiresAt = null,
                        LastHeartbeatAt = null,
                        CompletedAt = now,
                        FailedAt = now
                    }).Normalize();
                    IReadOnlyList<TransformQueueItemState> items = [.. currentState.Items.Select(item =>
                        string.Equals(item.ItemId, failedItem.ItemId, StringComparison.OrdinalIgnoreCase)
                            ? failedItem
                            : item)];
                    if (requestFinalClassification
                        && currentState.Cancellation is not TransformCancellation.SkipReview) {
                        items = RequestFinalClassificationIfTargetsTerminal(items, failedItem, now);
                    }
                    var nextState = currentState with {
                        StateVersion = currentState.StateVersion + 1,
                        Items = [.. items],
                        UpdatedAt = now
                    };
                    return nextState with {
                        State = TransformQueueStateSemantics.ResolveRootState(nextState)
                    };
                },
                target,
                passUpdate: null,
                decisionUpdate: target is null
                    ? null
                    : new TargetExecutionDecisionUpdate {
                        Decision = decision,
                        Reason = reason,
                        Tags = blocked ? ["blocked"] : ["failed"]
                    });
            return failedItem;
        }

        /// <summary>
        /// Cancels one owned item using the existing terminal queue transition.
        /// </summary>
        internal TransformQueueItemState CancelQueueItem(
            Transform transform,
            TransformQueueClaim claim,
            TransformTarget target,
            bool requestFinalClassification)
        {
            TransformQueueItemState canceled = null;
            UpdateQueueStateAndTargetExecution(
                transform,
                current => {
                    var item = current.Items.Find(value => value.ItemId == claim.ItemId)
                        ?? throw new InvalidOperationException("The execution claim no longer exists.");
                    ValidateClaimHash(item, HashUtils.GetSha256Hex(claim.ClaimToken), item.ItemId);
                    canceled = item with {
                        Status = TransformQueueItemStatus.Canceled,
                        ClaimedGeneration = null,
                        ClaimedBy = null,
                        ClaimTokenHash = null,
                        Summary = "Execution canceled by user.",
                        FailureReason = null,
                        LeaseExpiresAt = null,
                        LastHeartbeatAt = null,
                        CompletedAt = DateTime.UtcNow
                    };
                    var items = new List<TransformQueueItemState>(current.Items.Count);
                    foreach (var value in current.Items) items.Add(value.ItemId == item.ItemId ? canceled : value);
                    IReadOnlyList<TransformQueueItemState> nextItems = items;
                    if (requestFinalClassification
                        && current.Cancellation is not TransformCancellation.SkipReview) {
                        nextItems = RequestFinalClassificationIfTargetsTerminal(nextItems, canceled, DateTime.UtcNow);
                    }
                    var next = current with {
                        StateVersion = current.StateVersion + 1,
                        Items = new List<TransformQueueItemState>(nextItems),
                        UpdatedAt = DateTime.UtcNow
                    };
                    return next with { State = TransformQueueStateSemantics.ResolveRootState(next) };
                },
                target,
                passUpdate: null,
                decisionUpdate: target is null ? null : new TargetExecutionDecisionUpdate {
                    Decision = ExecutionDecisionKind.Canceled,
                    Reason = "Execution canceled by user.",
                    Tags = ["user-stopped"]
                });
            return canceled;
        }

        /// <summary>
        /// Atomically terminates an iteration only after its durable ownership has expired.
        /// </summary>
        internal TransformAbandonedIterationRecovery ReconcileAbandonedIteration(
            Transform transform,
            DateTime now)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            now = now.ToUniversalTime();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var rootState = LoadRootState(connection, transaction) ?? CreateRootState(transform);
            var currentState = rootState.QueueState?.Normalize() ?? new TransformQueueState();
            if (currentState.IterationId is not long iterationId) {
                transaction.Commit();
                return new TransformAbandonedIterationRecovery();
            }
            var unfinished = currentState.Items
                .Where(item => item.Status is TransformQueueItemStatus.Pending
                    or TransformQueueItemStatus.Claimed)
                .ToList();
            var terminalEventExists = HasIterationTerminalEvent(
                connection,
                transaction,
                transform.Id,
                iterationId);
            if (unfinished.Count == 0) {
                var persistedRecoveryItems = LoadPersistedAbandonedIterationItems(currentState);
                var requiresFinalization = persistedRecoveryItems.Count > 0
                    && !terminalEventExists;
                transaction.Commit();
                return new TransformAbandonedIterationRecovery {
                    IterationId = iterationId,
                    RequiresFinalization = requiresFinalization,
                    TerminalEventExists = terminalEventExists,
                    Items = requiresFinalization ? persistedRecoveryItems : []
                };
            }
            var activeClaims = unfinished
                .Where(item => item.Status is TransformQueueItemStatus.Claimed
                    && item.LeaseExpiresAt is DateTime leaseExpiresAt
                    && leaseExpiresAt > now)
                .ToList();
            var expiredClaims = unfinished
                .Where(item => TransformQueueStateSemantics.IsStaleClaim(item, now))
                .ToList();
            var inactivityBase = currentState.UpdatedAt
                ?? currentState.StartedAt
                ?? rootState.UpdatedAt;
            var inactivityDeadline = inactivityBase.Add(
                TransformQueueStateSemantics.ClaimLeaseDuration);
            var malformedClaims = unfinished
                .Where(item => item.Status is TransformQueueItemStatus.Claimed
                    && item.LeaseExpiresAt is null)
                .ToList();
            var recover = terminalEventExists
                || (activeClaims.Count == 0
                    && (expiredClaims.Count > 0
                        || (malformedClaims.Count > 0 && inactivityDeadline <= now)
                        || (unfinished.All(item => item.Status is TransformQueueItemStatus.Pending)
                            && inactivityDeadline <= now)));
            if (!recover) {
                var nextClaimExpiry = activeClaims
                    .Select(item => item.LeaseExpiresAt)
                    .Where(expiry => expiry is not null)
                    .Min();
                var nextCheckAt = nextClaimExpiry is null
                    ? inactivityDeadline
                    : nextClaimExpiry < inactivityDeadline
                        ? nextClaimExpiry
                        : inactivityDeadline;
                transaction.Commit();
                return new TransformAbandonedIterationRecovery {
                    IterationId = iterationId,
                    NextCheckAt = nextCheckAt,
                    TerminalEventExists = terminalEventExists
                };
            }
            var expiredIds = expiredClaims
                .Select(item => item.ItemId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var recoveredItems = unfinished.Select(item => {
                var leaseExpired = expiredIds.Contains(item.ItemId);
                var reason = leaseExpired
                    ? TransformQueueStateSemantics.ExpiredClaimFailureReason
                    : TransformQueueStateSemantics.AbandonedIterationFailureReason;
                var failed = (item with {
                        Status = TransformQueueItemStatus.Failed,
                        ClaimedGeneration = null,
                        ClaimTokenHash = null,
                        FailureReason = reason,
                        CompletedAt = now,
                        FailedAt = now
                }).Normalize();
                return new TransformAbandonedQueueItem(item, failed, leaseExpired);
            }).ToList();
            var failedById = recoveredItems.ToDictionary(
                item => item.Failed.ItemId,
                item => item.Failed,
                StringComparer.OrdinalIgnoreCase);
            var nextState = currentState with {
                StateVersion = currentState.StateVersion + 1,
                State = "failed",
                Items = [.. currentState.Items.Select(item =>
                    failedById.GetValueOrDefault(item.ItemId) ?? item)],
                UpdatedAt = now
            };
            var nextTargetStatus = TransformTargetStatusIndex.Reconcile(
                rootState.TargetStatus,
                transform.Targets,
                nextState);
            var nextRootState = rootState with {
                UpdatedAt = now,
                QueueState = nextState,
                TargetStatus = nextTargetStatus
            };
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertQueueState(connection, transaction, transform.Id, currentState, nextState);
            UpsertChangedTargetStatusEntries(
                connection,
                transaction,
                transform.Id,
                rootState.TargetStatus,
                nextTargetStatus);
            foreach (var recovered in recoveredItems.Where(item =>
                item.Failed.ItemKind is TransformQueueItemKind.Target)) {
                var target = transform.GetTarget(recovered.Failed.TargetId)
                    ?? throw new InvalidDataException(
                        $"Queue recovery target `{recovered.Failed.TargetId}` was not found.");
                ApplyTargetExecutionUpdates(
                    connection,
                    transaction,
                    transform,
                    target,
                    passUpdate: null,
                    new TargetExecutionDecisionUpdate {
                        Decision = ExecutionDecisionKind.Failed,
                        Reason = recovered.Failed.FailureReason,
                        Tags = [recovered.LeaseExpired ? "lease-expired" : "iteration-abandoned"]
                    });
            }
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return new TransformAbandonedIterationRecovery {
                Recovered = true,
                RequiresFinalization = true,
                IterationId = iterationId,
                TerminalEventExists = terminalEventExists,
                Items = recoveredItems
            };
        }

        /// <summary>
        /// Reconstructs recovery publication work from already-terminal durable queue rows.
        /// </summary>
        private static IReadOnlyList<TransformAbandonedQueueItem> LoadPersistedAbandonedIterationItems(
            TransformQueueState state)
        {
            return [.. (state?.Items ?? [])
                .Where(item => item.Status is TransformQueueItemStatus.Failed)
                .Select(item => {
                    var leaseExpired = string.Equals(
                        item.FailureReason,
                        TransformQueueStateSemantics.ExpiredClaimFailureReason,
                        StringComparison.Ordinal);
                    var abandoned = string.Equals(
                        item.FailureReason,
                        TransformQueueStateSemantics.AbandonedIterationFailureReason,
                        StringComparison.Ordinal);
                    return leaseExpired || abandoned
                        ? new TransformAbandonedQueueItem(item, item, leaseExpired)
                        : null;
                })
                .Where(item => item is not null)];
        }

        /// <summary>
        /// Publishes a classification generation and releases its queue claim in one transaction.
        /// </summary>
        internal TransformQueueItemState CompleteSemanticClassification(
            Transform transform,
            string itemId,
            string claimTokenHash,
            int claimedGeneration,
            int expectedRequestedGeneration,
            TransformSemanticClassificationState state,
            IReadOnlyList<SemanticGroup> groups,
            IReadOnlyList<SemanticClassification> classifications)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(state, nameof(state));
            return CompleteGeneration(
                transform,
                itemId,
                TransformQueueItemKind.Classification,
                claimTokenHash,
                claimedGeneration,
                expectedRequestedGeneration,
                (connection, transaction) => PersistSemanticClassification(
                    connection,
                    transaction,
                    transform.Id,
                    state,
                    groups,
                    classifications),
                (items, now) => RequestReviewIfTargetsTerminal(
                    items,
                    claimedGeneration,
                    now),
                "Queue `classification` work item completed.");
        }

        /// <summary>
        /// Publishes the current review summary and releases its queue claim in one transaction.
        /// </summary>
        internal TransformQueueItemState CompleteReview(
            Transform transform,
            string itemId,
            string claimTokenHash,
            int claimedGeneration,
            int expectedRequestedGeneration,
            TransformReviewSummary summary)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(summary, nameof(summary));
            return CompleteGeneration(
                transform,
                itemId,
                TransformQueueItemKind.Review,
                claimTokenHash,
                claimedGeneration,
                expectedRequestedGeneration,
                (connection, transaction) => PersistReviewSummary(
                    connection,
                    transaction,
                    transform.Id,
                    summary),
                updateDependents: null,
                completionSummary: "Queue `review` work item completed.");
        }

        /// <summary>
        /// Publishes one versioned queue item through the shared completion transition.
        /// </summary>
        private TransformQueueItemState CompleteGeneration(
            Transform transform,
            string itemId,
            string itemKind,
            string claimTokenHash,
            int claimedGeneration,
            int expectedRequestedGeneration,
            Action<SqliteConnection, SqliteTransaction> persist,
            Func<IReadOnlyList<TransformQueueItemState>, DateTime, IReadOnlyList<TransformQueueItemState>> updateDependents,
            string completionSummary)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(itemId, nameof(itemId));
            ArgumentException.ThrowIfNullOrWhiteSpace(itemKind, nameof(itemKind));
            ArgumentNullException.ThrowIfNull(persist, nameof(persist));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var rootState = LoadRootState(connection, transaction) ?? CreateRootState(transform);
            var currentQueue = rootState.QueueState?.Normalize() ?? new TransformQueueState();
            if (currentQueue.Cancellation is TransformCancellation.SkipReview) {
                throw new OperationCanceledException("Review canceled by user.");
            }
            var currentItem = currentQueue.Items.SingleOrDefault(item =>
                string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Queue item `{itemId}` was not found.");
            if (!string.Equals(currentItem.ItemKind, itemKind, StringComparison.Ordinal)) {
                throw new InvalidDataException($"Queue item `{itemId}` is not `{itemKind}` work.");
            }
            ValidateClaimHash(currentItem, claimTokenHash, itemId);
            if (currentItem.Status is not TransformQueueItemStatus.Claimed) {
                throw new InvalidOperationException($"Queue item `{itemId}` is `{currentItem.Status}` and cannot be completed.");
            }
            if (currentItem.ClaimedGeneration != claimedGeneration) {
                throw new InvalidOperationException(
                    $"Queue item `{itemId}` owns generation {currentItem.ClaimedGeneration}, not {claimedGeneration}.");
            }
            if (currentItem.RequestedGeneration == expectedRequestedGeneration) {
                persist(connection, transaction);
            }
            var now = DateTime.UtcNow;
            var hasNewerGeneration = currentItem.RequestedGeneration > claimedGeneration;
            var completedItem = (currentItem with {
                Status = hasNewerGeneration ? TransformQueueItemStatus.Pending : TransformQueueItemStatus.Done,
                ClaimedGeneration = null,
                CompletedGeneration = Math.Max(currentItem.CompletedGeneration, claimedGeneration),
                ClaimedBy = null,
                ClaimTokenHash = null,
                Summary = completionSummary,
                FailureReason = null,
                ClaimedAt = null,
                LeaseExpiresAt = null,
                LastHeartbeatAt = null,
                CompletedAt = hasNewerGeneration ? null : now,
                FailedAt = null
            }).Normalize();
            IReadOnlyList<TransformQueueItemState> items = [.. currentQueue.Items.Select(item =>
                string.Equals(item.ItemId, itemId, StringComparison.OrdinalIgnoreCase)
                    ? completedItem
                    : item)];
            if (!hasNewerGeneration && updateDependents is not null) {
                items = updateDependents(items, now);
            }
            var nextQueue = currentQueue with {
                StateVersion = currentQueue.StateVersion + 1,
                Items = [.. items],
                UpdatedAt = now
            };
            nextQueue = nextQueue with {
                State = TransformQueueStateSemantics.ResolveRootState(nextQueue)
            };
            var nextTargetStatus = TransformTargetStatusIndex.Reconcile(
                rootState.TargetStatus,
                transform.Targets,
                nextQueue);
            var nextRootState = rootState with {
                UpdatedAt = now,
                QueueState = nextQueue,
                TargetStatus = nextTargetStatus
            };
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertQueueState(connection, transaction, transform.Id, currentQueue, nextQueue);
            UpsertChangedTargetStatusEntries(
                connection,
                transaction,
                transform.Id,
                rootState.TargetStatus,
                nextTargetStatus);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return completedItem;
        }

        /// <summary>
        /// Requests review for the final current semantic classification.
        /// </summary>
        private static IReadOnlyList<TransformQueueItemState> RequestReviewIfTargetsTerminal(
            IReadOnlyList<TransformQueueItemState> items,
            int classificationGeneration,
            DateTime now)
        {
            if ((items ?? []).Any(item =>
                item.ItemKind is TransformQueueItemKind.Target
                && !TransformQueueItemStatus.IsTerminal(item.Status))) {
                return items ?? [];
            }
            var review = items.Single(item =>
                item.ItemKind is TransformQueueItemKind.Review);
            if (review.RequestedGeneration >= classificationGeneration) {
                return items;
            }
            var requested = RequestGeneration(review, classificationGeneration, now);
            return [.. items.Select(item =>
                item.ItemKind is TransformQueueItemKind.Review
                    ? requested
                    : item)];
        }

        /// <summary>
        /// Loads model defaults from authoritative startup settings without loading target state.
        /// </summary>
        internal TransformRunAgentSelection LoadLatestRunAgentSelection(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId);
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT startup_json FROM transform_iterations
                WHERE transform_id = $transform_id ORDER BY iteration_id DESC LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            var json = command.ExecuteScalar() as string;
            var options = json is null ? null
                : JsonSerializer.Deserialize<TransformIterationStartup>(json, Settings.DefaultSerializerOptions)?.AgentOptions;
            return options is null ? null
                : new TransformRunAgentSelection(options.Model, options.ReasoningEffort?.ToString().ToLowerInvariant());
        }

        /// <summary>
        /// Loads the current queue iteration and queue item rows.
        /// </summary>
        private static TransformQueueState LoadQueueState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            TransformQueueState state = null;
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT iteration_id,
                        state_version,
                        state,
                        target_selector,
                        target_selection_mode,
                        catalog_target_count,
                        initial_context_kinds_json,
                        pattern_selector,
                        configured_parallelism,
                        resolved_parallelism,
                        started_at,
                        completed_at,
                        updated_at,
                        contract_revision,
                        cancellation,
                        startup_json
                    FROM transform_iterations
                    WHERE transform_id = $transform_id
                    ORDER BY iteration_id DESC
                    LIMIT 1;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                if (reader.Read()) {
                    state = new TransformQueueState {
                        IterationId = reader.IsDBNull(0) ? null : reader.GetInt64(0),
                        ContractRevision = reader.IsDBNull(13) ? null : reader.GetInt32(13),
                        Startup = reader.IsDBNull(15) ? null
                            : JsonSerializer.Deserialize<TransformIterationStartup>(
                                reader.GetString(15), Settings.DefaultSerializerOptions),
                        StateVersion = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                        TargetSelector = reader.IsDBNull(3) ? null : reader.GetString(3),
                        TargetSelectionMode = reader.IsDBNull(4)
                            ? TargetSelectionModes.Selector
                            : reader.GetString(4),
                        CatalogTargetCount = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                        PatternSelector = reader.IsDBNull(7) ? "all" : reader.GetString(7),
                        InitialContextKinds = reader.IsDBNull(6)
                            ? TransformIterationContextKinds.All
                            : JsonSerializer.Deserialize<List<string>>(
                                reader.GetString(6),
                                Settings.DefaultSerializerOptions) ?? TransformIterationContextKinds.All,
                        ConfiguredParallelism = reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
                        ResolvedParallelism = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
                        State = reader.IsDBNull(2) ? "idle" : reader.GetString(2),
                        Cancellation = ReadCancellation(reader, 14),
                        Items = [],
                        StartedAt = ReadDateTime(reader, 10),
                        UpdatedAt = ReadDateTime(reader, 12)
                    };
                }
            }
            state ??= new TransformQueueState();
            var items = new List<TransformQueueItemState>();
            if (state.IterationId is not null) {
                using (var command = connection.CreateCommand()) {
                    command.Transaction = transaction;
                    command.CommandText = """
                        SELECT iteration_id,
                            item_id,
                            item_kind,
                            target_id,
                            status,
                            attempt,
                            requested_generation,
                            claimed_generation,
                            completed_generation,
                            claim_token_hash,
                            claimed_by,
                            claimed_at,
                            lease_expires_at,
                            last_heartbeat_at,
                            completed_at,
                            failed_at,
                            submission_id,
                            summary,
                            failure_reason,
                            cancellation
                        FROM queue_items
                        WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                        ORDER BY item_id COLLATE NOCASE;
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$iteration_id", state.IterationId);
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) {
                        items.Add(ReadQueueItemState(reader));
                    }
                }
            }
            var changedFilesByItemId = state.IterationId is null
                ? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                : LoadQueueItemChangedFiles(connection, transaction, transformId, state.IterationId.Value);
            items = [.. items.Select(item => item with {
                ChangedFiles = changedFilesByItemId.GetValueOrDefault(item.ItemId) ?? []
            })];
            return state with {
                State = TransformQueueStateSemantics.ResolveRootState(state with { Items = items }),
                Items = items
};
        }

        /// <summary>
        /// Creates a queue item from normalized queue item columns.
        /// </summary>
        private static TransformQueueItemState ReadQueueItemState(SqliteDataReader reader) =>
            new TransformQueueItemState {
                IterationId = reader.IsDBNull(0) ? null : reader.GetInt64(0),
                ItemId = reader.IsDBNull(1) ? null : reader.GetString(1),
                ItemKind = reader.IsDBNull(2) ? null : reader.GetString(2),
                TargetId = reader.IsDBNull(3) ? null : reader.GetString(3),
                Status = reader.IsDBNull(4) ? TransformQueueItemStatus.Pending : reader.GetString(4),
                Cancellation = ReadCancellation(reader, 19),
                Attempt = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                RequestedGeneration = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
                ClaimedGeneration = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                CompletedGeneration = reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
                ClaimedBy = reader.IsDBNull(10) ? null : reader.GetString(10),
                ClaimTokenHash = reader.IsDBNull(9) ? null : reader.GetString(9),
                SubmissionId = reader.IsDBNull(16) ? null : reader.GetString(16),
                Summary = reader.IsDBNull(17) ? null : reader.GetString(17),
                FailureReason = reader.IsDBNull(18) ? null : reader.GetString(18),
                ClaimedAt = ReadDateTime(reader, 11),
                LeaseExpiresAt = ReadDateTime(reader, 12),
                LastHeartbeatAt = ReadDateTime(reader, 13),
                CompletedAt = ReadDateTime(reader, 14),
                FailedAt = ReadDateTime(reader, 15)
            }.Normalize();

        /// <summary>
        /// Reads a nullable cancellation disposition from SQLite.
        /// </summary>
        private static TransformCancellation? ReadCancellation(SqliteDataReader reader, int ordinal) =>
            ParseCancellation(reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal));

        /// <summary>
        /// Rejects unknown persisted cancellation dispositions.
        /// </summary>
        private static TransformCancellation? ParseCancellation(string value) => value switch {
            null => null,
            "review-changes" => TransformCancellation.ReviewChanges,
            "skip-review" => TransformCancellation.SkipReview,
            _ => throw new InvalidDataException($"Unknown cancellation disposition `{value}`.")
        };

        /// <summary>
        /// Writes a typed cancellation disposition as a SQLite value.
        /// </summary>
        private static string SerializeCancellation(TransformCancellation? cancellation) => cancellation switch {
            null => null,
            TransformCancellation.ReviewChanges => "review-changes",
            TransformCancellation.SkipReview => "skip-review",
            _ => throw new InvalidDataException($"Unknown cancellation disposition `{cancellation}`.")
        };

        /// <summary>
        /// Loads normalized queue changed-file rows keyed by queue item id.
        /// </summary>
        private static IReadOnlyDictionary<string, List<string>> LoadQueueItemChangedFiles(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            var changedFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT item_id, path
                FROM queue_item_changed_files
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                ORDER BY item_id COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var itemId = reader.GetString(0);
                if (!changedFiles.TryGetValue(itemId, out var paths)) {
                    paths = [];
                    changedFiles[itemId] = paths;
                }
                paths.Add(reader.GetString(1));
            }
            return changedFiles;
        }

        /// <summary>
        /// Loads current row versions for queue items before replacing the queue item rows.
        /// </summary>
        private static IReadOnlyDictionary<string, int> LoadQueueItemVersions(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long? iterationId)
        {
            var versions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (iterationId is null) {
                return versions;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT item_id, row_version
                FROM queue_items
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                versions[reader.GetString(0)] = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
            }
            return versions;
        }

        /// <summary>
        /// Upserts the queue iteration and only the queue item rows that changed.
        /// </summary>
        private static void UpsertQueueState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformQueueState currentQueue,
            TransformQueueState nextQueue,
            IReadOnlyDictionary<string, int> existingVersions = null)
        {
            currentQueue = currentQueue?.Normalize() ?? new TransformQueueState();
            nextQueue = nextQueue?.Normalize() ?? new TransformQueueState();
            if (currentQueue.IterationId is not null && currentQueue.IterationId == nextQueue.IterationId
                && (currentQueue.ContractRevision != nextQueue.ContractRevision
                    || !string.Equals(Serialize(currentQueue.Startup), Serialize(nextQueue.Startup), StringComparison.Ordinal))) {
                throw new InvalidOperationException("An iteration's startup settings and contract snapshot cannot be changed.");
            }
            if (nextQueue.IterationId is null) {
                return;
            }
            var iterationId = nextQueue.IterationId.Value;
            using (var runCommand = connection.CreateCommand()) {
                runCommand.Transaction = transaction;
                runCommand.CommandText = """
                    INSERT INTO transform_iterations (
                        transform_id,
                        iteration_id,
                        contract_revision,
                        startup_json,
                        state_version,
                        state,
                        target_selector,
                        target_selection_mode,
                        selected_target_count,
                        catalog_target_count,
                        initial_context_kinds_json,
                        pattern_selector,
                        configured_parallelism,
                        resolved_parallelism,
                        started_at,
                        completed_at,
                        updated_at,
                        cancellation)
                    VALUES (
                        $transform_id,
                        $iteration_id,
                        $contract_revision,
                        $startup_json,
                        $state_version,
                        $state,
                        $target_selector,
                        $target_selection_mode,
                        $selected_target_count,
                        $catalog_target_count,
                        $initial_context_kinds_json,
                        $pattern_selector,
                        $configured_parallelism,
                        $resolved_parallelism,
                        $started_at,
                        $completed_at,
                        $updated_at,
                        $cancellation)
                    ON CONFLICT(transform_id, iteration_id) DO UPDATE SET
                        state_version = excluded.state_version,
                        state = excluded.state,
                        target_selector = excluded.target_selector,
                        target_selection_mode = excluded.target_selection_mode,
                        selected_target_count = excluded.selected_target_count,
                        catalog_target_count = excluded.catalog_target_count,
                        initial_context_kinds_json = excluded.initial_context_kinds_json,
                        pattern_selector = excluded.pattern_selector,
                        configured_parallelism = excluded.configured_parallelism,
                        resolved_parallelism = excluded.resolved_parallelism,
                        started_at = excluded.started_at,
                        completed_at = excluded.completed_at,
                        updated_at = excluded.updated_at,
                        cancellation = excluded.cancellation;
                    """;
                AddParameter(runCommand, "$transform_id", transformId);
                AddParameter(runCommand, "$iteration_id", iterationId);
                AddParameter(runCommand, "$contract_revision", nextQueue.ContractRevision);
                AddParameter(runCommand, "$startup_json", nextQueue.Startup is null ? null : Serialize(nextQueue.Startup));
                AddParameter(runCommand, "$state_version", nextQueue.StateVersion);
                AddParameter(runCommand, "$state", nextQueue.State);
                AddParameter(runCommand, "$cancellation", SerializeCancellation(nextQueue.Cancellation));
                AddParameter(runCommand, "$target_selector", nextQueue.TargetSelector);
                AddParameter(runCommand, "$target_selection_mode", nextQueue.TargetSelectionMode);
                AddParameter(
                    runCommand,
                    "$selected_target_count",
                    LoadSelectedTargetCount(connection, transaction, transformId, currentQueue, nextQueue));
                AddParameter(runCommand, "$catalog_target_count", nextQueue.CatalogTargetCount);
                AddParameter(
                    runCommand,
                    "$initial_context_kinds_json",
                    JsonSerializer.Serialize(
                        nextQueue.InitialContextKinds,
                        Settings.DefaultSerializerOptions));
                AddParameter(runCommand, "$pattern_selector", nextQueue.PatternSelector);
                AddParameter(runCommand, "$configured_parallelism", nextQueue.ConfiguredParallelism);
                AddParameter(runCommand, "$resolved_parallelism", nextQueue.ResolvedParallelism);
                AddParameter(runCommand, "$started_at", nextQueue.StartedAt);
                AddParameter(runCommand, "$completed_at", IsTerminalQueueState(nextQueue.State) ? nextQueue.UpdatedAt : null);
                AddParameter(runCommand, "$updated_at", nextQueue.UpdatedAt);
                runCommand.ExecuteNonQuery();
            }
            existingVersions ??= LoadQueueItemVersions(connection, transaction, transformId, iterationId);
            var currentItems = currentQueue.Items?
                .Where(item => !string.IsNullOrWhiteSpace(item.ItemId))
                .ToDictionary(item => item.ItemId, item => item.Normalize(), StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, TransformQueueItemState>(StringComparer.OrdinalIgnoreCase);
            var nextItems = nextQueue.Items?
                .Where(item => !string.IsNullOrWhiteSpace(item.ItemId))
                .ToDictionary(item => item.ItemId, item => item.Normalize(), StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, TransformQueueItemState>(StringComparer.OrdinalIgnoreCase);
            foreach (var removedItemId in currentItems.Keys.Except(nextItems.Keys, StringComparer.OrdinalIgnoreCase)) {
                DeleteRowsForQueueItem(connection, transaction, transformId, iterationId, removedItemId);
            }
            foreach (var item in nextItems.Values.OrderBy(item => item.ItemId, StringComparer.OrdinalIgnoreCase)) {
                currentItems.TryGetValue(item.ItemId, out var currentItem);
                if (currentItem is not null && QueueItemsEquivalent(currentItem, item)) {
                    continue;
                }
                var rowVersion = (existingVersions.TryGetValue(item.ItemId, out var existingVersion) ? existingVersion : 0) + 1;
                UpsertQueueItem(connection, transaction, transformId, iterationId, item, rowVersion);
            }
        }

        /// <summary>
        /// Keeps the saved participant count when an iteration has no target jobs.
        /// </summary>
        private static int LoadSelectedTargetCount(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformQueueState currentQueue,
            TransformQueueState nextQueue)
        {
            var count = nextQueue.Items.Count(item => item.ItemKind is TransformQueueItemKind.Target);
            if (count > 0) return count;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT selected_target_count FROM transform_iterations
                WHERE transform_id = $transform_id AND iteration_id IN ($current_iteration_id, $next_iteration_id)
                ORDER BY iteration_id DESC LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$current_iteration_id", currentQueue.IterationId);
            AddParameter(command, "$next_iteration_id", nextQueue.IterationId);
            var value = command.ExecuteScalar();
            return value is null or DBNull
                ? throw new InvalidDataException("A queue without target jobs requires a saved target selection.")
                : Convert.ToInt32(value);
        }

        /// <summary>
        /// Returns whether a queue state is terminal for an iteration.
        /// </summary>
        private static bool IsTerminalQueueState(string state) =>
            string.Equals(state, "completed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "canceled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "blocked", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Deletes one queue item row.
        /// </summary>
        private static void DeleteRowsForQueueItem(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string itemId)
        {
            DeleteRowsForQueueItemChangedFiles(connection, transaction, transformId, iterationId, itemId);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM queue_items WHERE transform_id = $transform_id AND iteration_id = $iteration_id AND item_id = $item_id COLLATE NOCASE;";
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$item_id", itemId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Deletes changed-file rows for one queue item.
        /// </summary>
        private static void DeleteRowsForQueueItemChangedFiles(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string itemId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM queue_item_changed_files WHERE transform_id = $transform_id AND iteration_id = $iteration_id AND item_id = $item_id COLLATE NOCASE;";
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$item_id", itemId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts or updates one queue item row with the supplied row version.
        /// </summary>
        private static void UpsertQueueItem(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            TransformQueueItemState item,
            int rowVersion)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO queue_items (
                    transform_id,
                    iteration_id,
                    item_id,
                    item_kind,
                    target_id,
                    status,
                    attempt,
                    requested_generation,
                    claimed_generation,
                    completed_generation,
                    row_version,
                    claim_token_hash,
                    claimed_by,
                    claimed_at,
                    lease_expires_at,
                    last_heartbeat_at,
                    completed_at,
                    failed_at,
                    submission_id,
                    summary,
                    failure_reason,
                    updated_at,
                    cancellation)
                VALUES (
                    $transform_id,
                    $iteration_id,
                    $item_id,
                    $item_kind,
                    $target_id,
                    $status,
                    $attempt,
                    $requested_generation,
                    $claimed_generation,
                    $completed_generation,
                    $row_version,
                    $claim_token_hash,
                    $claimed_by,
                    $claimed_at,
                    $lease_expires_at,
                    $last_heartbeat_at,
                    $completed_at,
                    $failed_at,
                    $submission_id,
                    $summary,
                    $failure_reason,
                    $updated_at,
                    $cancellation)
                ON CONFLICT(transform_id, iteration_id, item_id) DO UPDATE SET
                    item_kind = excluded.item_kind,
                    target_id = excluded.target_id,
                    status = excluded.status,
                    attempt = excluded.attempt,
                    requested_generation = excluded.requested_generation,
                    claimed_generation = excluded.claimed_generation,
                    completed_generation = excluded.completed_generation,
                    row_version = excluded.row_version,
                    claim_token_hash = excluded.claim_token_hash,
                    claimed_by = excluded.claimed_by,
                    claimed_at = excluded.claimed_at,
                    lease_expires_at = excluded.lease_expires_at,
                    last_heartbeat_at = excluded.last_heartbeat_at,
                    completed_at = excluded.completed_at,
                    failed_at = excluded.failed_at,
                    submission_id = excluded.submission_id,
                    summary = excluded.summary,
                    failure_reason = excluded.failure_reason,
                    updated_at = excluded.updated_at,
                    cancellation = excluded.cancellation;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$item_id", item.ItemId);
            AddParameter(command, "$item_kind", item.ItemKind);
            AddParameter(command, "$target_id", item.TargetId);
            AddParameter(command, "$status", item.Status);
            AddParameter(command, "$attempt", item.Attempt);
            AddParameter(command, "$requested_generation", item.RequestedGeneration);
            AddParameter(command, "$claimed_generation", item.ClaimedGeneration);
            AddParameter(command, "$completed_generation", item.CompletedGeneration);
            AddParameter(command, "$row_version", rowVersion);
            AddParameter(command, "$claim_token_hash", item.ClaimTokenHash);
            AddParameter(command, "$claimed_by", item.ClaimedBy);
            AddParameter(command, "$claimed_at", item.ClaimedAt);
            AddParameter(command, "$lease_expires_at", item.LeaseExpiresAt);
            AddParameter(command, "$last_heartbeat_at", item.LastHeartbeatAt);
            AddParameter(command, "$completed_at", item.CompletedAt);
            AddParameter(command, "$failed_at", item.FailedAt);
            AddParameter(command, "$submission_id", item.SubmissionId);
            AddParameter(command, "$summary", item.Summary);
            AddParameter(command, "$failure_reason", item.FailureReason);
            AddParameter(command, "$cancellation", SerializeCancellation(item.Cancellation));
            AddParameter(command, "$updated_at", item.CompletedAt ?? item.ClaimedAt);
            command.ExecuteNonQuery();
            UpsertQueueItemChangedFiles(connection, transaction, transformId, iterationId, item);
        }

        /// <summary>
        /// Replaces normalized changed-file rows for one queue item.
        /// </summary>
        private static void UpsertQueueItemChangedFiles(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            TransformQueueItemState item)
        {
            DeleteRowsForQueueItemChangedFiles(connection, transaction, transformId, iterationId, item.ItemId);
            var files = item.ChangedFiles ?? [];
            for (var index = 0; index < files.Count; index++) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO queue_item_changed_files (transform_id, iteration_id, item_id, ordinal, path)
                    VALUES ($transform_id, $iteration_id, $item_id, $ordinal, $path);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$iteration_id", iterationId);
                AddParameter(command, "$item_id", item.ItemId);
                AddParameter(command, "$ordinal", index);
                AddParameter(command, "$path", files[index]);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Returns whether two normalized queue item snapshots are equivalent for persistence.
        /// </summary>
        private static bool QueueItemsEquivalent(TransformQueueItemState left, TransformQueueItemState right) =>
            string.Equals(Serialize(left?.Normalize()), Serialize(right?.Normalize()), StringComparison.Ordinal);

        /// <summary>
        /// Returns whether two normalized queue snapshots are equivalent for command side effects.
        /// </summary>
        private static bool QueueStatesEquivalent(TransformQueueState left, TransformQueueState right) =>
            string.Equals(Serialize(left?.Normalize()), Serialize(right?.Normalize()), StringComparison.Ordinal);

        /// <summary>
        /// Validates a queue claim token hash against a claimed queue item.
        /// </summary>
        private static void ValidateClaimHash(TransformQueueItemState item, string claimTokenHash, string itemId)
        {
            if (string.IsNullOrWhiteSpace(item?.ClaimTokenHash)
                || !string.Equals(item.ClaimTokenHash, claimTokenHash, StringComparison.Ordinal)) {
                throw new UnauthorizedAccessException($"Claim token does not match queue item `{itemId}`.");
            }
            if (item.LeaseExpiresAt is not null
                && item.LeaseExpiresAt <= DateTime.UtcNow) {
                throw new UnauthorizedAccessException($"Queue item `{itemId}` claim lease has expired.");
            }
        }

        /// <summary>
        /// Validates that a runtime write still belongs to the active claimed target item.
        /// </summary>
        private static void ValidateExecutionClaim(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            TransformQueueClaim claim)
        {
            if (claim is null) {
                return;
            }
            var queueState = LoadQueueState(connection, transaction, transformId);
            ValidateExecutionClaim(queueState, transformId, targetId, claim);
        }

        /// <summary>
        /// Validates a runtime write against an already loaded queue snapshot.
        /// </summary>
        private static void ValidateExecutionClaim(
            TransformQueueState queueState,
            string transformId,
            string targetId,
            TransformQueueClaim claim)
        {
            if (claim is null) {
                return;
            }
            if (claim.IterationId <= 0 || queueState.IterationId != claim.IterationId) {
                throw new InvalidOperationException(
                    $"Execution claim for iteration `{claim.IterationId}` no longer owns transform `{transformId}`.");
            }
            var item = queueState.Items.SingleOrDefault(candidate =>
                string.Equals(candidate.ItemId, claim.ItemId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(
                    $"Execution claim queue item `{claim.ItemId}` no longer exists.");
            if (item.ItemKind is not TransformQueueItemKind.Target
                || !string.Equals(item.TargetId, targetId, StringComparison.OrdinalIgnoreCase)
                || item.IterationId != claim.IterationId
                || item.Attempt != claim.Attempt) {
                throw new InvalidOperationException(
                    $"Execution claim no longer owns target `{targetId}` for iteration `{claim.IterationId}`.");
            }
            ValidateClaimHash(item, HashUtils.GetSha256Hex(claim.ClaimToken), claim.ItemId);
            if (item.Status is not TransformQueueItemStatus.Claimed) {
                throw new InvalidOperationException(
                    $"Queue item `{claim.ItemId}` is `{item.Status}` and no longer accepts execution writes.");
            }
        }

        /// <summary>
        /// Computes claim capacity from a queue snapshot.
        /// </summary>
        private static TransformQueueCapacity CreateQueueCapacity(
            Transform transform,
            TransformQueueState state,
            string itemKind)
        {
            state = state?.Normalize() ?? new TransformQueueState();
            itemKind = itemKind?.Trim().ToLowerInvariant();
            if (itemKind is not (TransformQueueItemKind.Target
                or TransformQueueItemKind.Classification
                or TransformQueueItemKind.Review)) {
                throw new InvalidDataException($"Unsupported queue capacity kind `{itemKind ?? "null"}`.");
            }
            var claimed = state.Items.Count(item =>
                item.ItemKind == itemKind
                && TransformQueueStateSemantics.IsActiveClaim(item));
            var pending = state.Items.Count(item =>
                item.ItemKind == itemKind
                &&
                item.Status is TransformQueueItemStatus.Pending
                && IsQueueBoundaryAvailable(transform, state, item));
            var parallelism = TransformQueueItemKind.UsesGeneration(itemKind)
                ? 1
                : state.ResolvedParallelism;
            return new TransformQueueCapacity {
                ItemKind = itemKind,
                Parallelism = parallelism,
                Active = claimed,
                Available = Math.Max(0, Math.Min(pending, parallelism - claimed))
            };
        }

        /// <summary>
        /// Finds the first pending item whose write boundary is not already claimed.
        /// </summary>
        private static TransformQueueItemState FindClaimableQueueItem(
            Transform transform,
            TransformQueueState state,
            string itemKind) =>
            state?.Items?.FirstOrDefault(item =>
                item.ItemKind == itemKind
                &&
                item.Status is TransformQueueItemStatus.Pending
                && IsQueueBoundaryAvailable(transform, state, item));

        /// <summary>
        /// Checks a pending item's dependencies and write boundary in the locked snapshot.
        /// </summary>
        private static bool IsQueueBoundaryAvailable(
            Transform transform,
            TransformQueueState state,
            TransformQueueItemState pendingItem)
        {
            if (pendingItem.ItemKind is TransformQueueItemKind.Review) {
                var classification = state.Items.Single(item => item.ItemKind is TransformQueueItemKind.Classification);
                return classification.Status is TransformQueueItemStatus.Done
                    && classification.CompletedGeneration >= pendingItem.RequestedGeneration
                    && classification.CompletedGeneration == classification.RequestedGeneration;
            }
            if (TransformQueueItemKind.UsesGeneration(pendingItem.ItemKind)) {
                return true;
            }
            var pendingTarget = transform.GetTarget(pendingItem.TargetId);
            if (pendingTarget is null) {
                return false;
            }
            return (state?.Items ?? [])
                .Where(item => item.ItemKind is TransformQueueItemKind.Target
                    && TransformQueueStateSemantics.IsActiveClaim(item))
                .Select(item => transform.GetTarget(item.TargetId))
                .Where(target => target is not null)
                .All(activeTarget => AreDisjointQueueBoundaries(
                    GetEffectiveQueueBoundary(activeTarget),
                    GetEffectiveQueueBoundary(pendingTarget)));
        }

        /// <summary>
        /// Returns the queue write boundary used for conflict detection.
        /// </summary>
        private static string GetEffectiveQueueBoundary(TransformTarget target)
        {
            if (!string.IsNullOrWhiteSpace(target?.WriteBoundary)) {
                return NormalizeQueueBoundaryPrefix(target.WriteBoundary);
            }
            return target?.WorkspaceDirectory;
        }

        /// <summary>
        /// Converts a glob-like write boundary into the stable non-wildcard prefix used for overlap checks.
        /// </summary>
        private static string NormalizeQueueBoundaryPrefix(string boundary)
        {
            boundary = PathUtils.NormalizePathSeparators(boundary?.Trim() ?? string.Empty);
            var wildcardIndex = boundary.IndexOfAny(['*', '?']);
            if (wildcardIndex >= 0) {
                boundary = boundary[..wildcardIndex];
            }
            return boundary.TrimEnd('/', '\\');
        }

        /// <summary>
        /// Returns whether two workspace directories can be edited concurrently without overlap.
        /// </summary>
        private static bool AreDisjointQueueBoundaries(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) {
                return false;
            }
            left = PathUtils.NormalizePathToUnixStyle(PathUtils.Normalize(left)).TrimEnd('/');
            right = PathUtils.NormalizePathToUnixStyle(PathUtils.Normalize(right)).TrimEnd('/');
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            return !left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase)
                && !right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads guidance applicable to one target in one persisted iteration.
        /// </summary>
        internal IReadOnlyList<TransformIterationGuidance> LoadIterationGuidance(
            Transform transform,
            long iterationId,
            string targetId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterationId);
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var guidance = LoadIterationGuidance(
                connection,
                transaction: null,
                transform.Id,
                iterationId,
                targetId);
            snapshot.Commit();
            return guidance;
        }

        /// <summary>
        /// Loads saved guidance without consuming the original feedback again.
        /// </summary>
        internal TransformIterationGuidanceResolution LoadRetryGuidance(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform);
            var queue = transform.QueueState;
            var iterationId = queue.IterationId
                ?? throw new InvalidOperationException("Retry guidance requires a saved iteration.");
            using var lease = OpenConnectionLease();
            using var snapshot = BeginReadSnapshot(lease.Connection);
            var entries = LoadIterationGuidance(
                lease.Connection, null, transform.Id, iterationId, null);
            var inputs = new List<TransformIterationGuidanceInput>();
            var feedbackScopes = new HashSet<(long? SourceIterationId, string ScopeKind, string ScopeKey)>();
            foreach (var entry in entries) {
                if (entry.Source is TransformIterationGuidanceSources.Review) {
                    feedbackScopes.Add((entry.SourceIterationId, entry.ReviewScopeKind, entry.ReviewScopeKey));
                }
                inputs.Add(new TransformIterationGuidanceInput {
                    Source = entry.Source,
                    TargetId = entry.TargetId,
                    Content = entry.Content,
                    ReviewContext = entry.ReviewContext,
                    SourceIterationId = entry.SourceIterationId,
                    ReviewRevision = entry.ReviewRevision,
                    ReviewScopeKind = entry.ReviewScopeKind,
                    ReviewScopeKey = entry.ReviewScopeKey
                });
            }
            snapshot.Commit();
            return new TransformIterationGuidanceResolution {
                IncludeReviewFeedback = false,
                InitialContextKinds = queue.InitialContextKinds,
                Entries = inputs,
                ReviewFeedbackCount = feedbackScopes.Count
            };
        }

        /// <summary>
        /// Loads target-relevant guidance from the caller's read snapshot.
        /// </summary>
        private static IReadOnlyList<TransformIterationGuidance> LoadIterationGuidance(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string targetId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT
                    iteration_id,
                    ordinal,
                    source,
                    target_id,
                    content,
                    review_context,
                    source_iteration_id,
                    review_revision,
                    review_scope_kind,
                    review_scope_key,
                    created_at
                FROM transform_iteration_guidance
                WHERE transform_id = $transform_id
                  AND iteration_id = $iteration_id
                  AND ($target_id IS NULL OR target_id IS NULL OR target_id = $target_id COLLATE NOCASE)
                ORDER BY ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$target_id", targetId);
            var guidance = new List<TransformIterationGuidance>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                guidance.Add(new TransformIterationGuidance {
                    IterationId = reader.GetInt64(0),
                    Ordinal = reader.GetInt32(1),
                    Source = reader.GetString(2),
                    TargetId = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Content = reader.GetString(4),
                    ReviewContext = reader.IsDBNull(5) ? null : reader.GetString(5),
                    SourceIterationId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    ReviewRevision = reader.IsDBNull(7) ? null : reader.GetString(7),
                    ReviewScopeKind = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ReviewScopeKey = reader.IsDBNull(9) ? null : reader.GetString(9),
                    CreatedAt = ReadDateTime(reader, 10) ?? DateTime.MinValue
                });
            }
            return guidance;
        }

        /// <summary>
        /// Persists immutable guidance and consumes its source review inside iteration allocation.
        /// </summary>
        private static void PersistIterationGuidance(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            TransformIterationGuidanceResolution resolution,
            DateTime createdAt)
        {
            resolution ??= new TransformIterationGuidanceResolution();
            var entries = (resolution.Entries ?? [])
                .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Content))
                .OrderBy(entry => entry.Source is TransformIterationGuidanceSources.Run ? 0 : 1)
                .ThenBy(entry => entry.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.ReviewScopeKind, StringComparer.Ordinal)
                .ThenBy(entry => entry.ReviewScopeKey, StringComparer.Ordinal)
                .ToList();
            for (int index = 0; index < entries.Count; index++) {
                var entry = entries[index];
                var content = StringUtils.NormalizeLineEndings(entry.Content).Trim();
                var reviewContext = entry.Source is TransformIterationGuidanceSources.Review
                    ? entry.ReviewContext.TrimToNull()
                    : null;
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO transform_iteration_guidance (
                        transform_id,
                        iteration_id,
                        ordinal,
                        source,
                        target_id,
                        content,
                        review_context,
                        source_iteration_id,
                        review_revision,
                        review_scope_kind,
                        review_scope_key,
                        created_at)
                    VALUES (
                        $transform_id,
                        $iteration_id,
                        $ordinal,
                        $source,
                        $target_id,
                        $content,
                        $review_context,
                        $source_iteration_id,
                        $review_revision,
                        $review_scope_kind,
                        $review_scope_key,
                        $created_at);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$iteration_id", iterationId);
                AddParameter(command, "$ordinal", index + 1);
                AddParameter(command, "$source", entry.Source);
                AddParameter(command, "$target_id", entry.TargetId);
                AddParameter(command, "$content", content);
                AddParameter(command, "$review_context", reviewContext);
                AddParameter(command, "$source_iteration_id", entry.SourceIterationId);
                AddParameter(command, "$review_revision", entry.ReviewRevision);
                AddParameter(command, "$review_scope_kind", entry.ReviewScopeKind);
                AddParameter(command, "$review_scope_key", entry.ReviewScopeKey);
                AddParameter(command, "$created_at", createdAt);
                command.ExecuteNonQuery();
            }
            if (resolution.ReviewSourceIterationId is not long sourceIterationId) {
                if (resolution.IncludeReviewFeedback) {
                    EnsureNoUnconsumedReview(connection, transaction, transformId);
                }
                return;
            }
            using var consumeCommand = connection.CreateCommand();
            consumeCommand.Transaction = transaction;
            consumeCommand.CommandText = """
                UPDATE transform_reviews
                SET consumed_by_iteration_id = $iteration_id,
                    updated_at = $updated_at
                WHERE transform_id = $transform_id
                  AND source_iteration_id = $source_iteration_id
                  AND review_revision = $review_revision
                  AND decision_revision = $decision_revision
                  AND consumed_by_iteration_id IS NULL;
                """;
            AddParameter(consumeCommand, "$iteration_id", iterationId);
            AddParameter(consumeCommand, "$updated_at", createdAt);
            AddParameter(consumeCommand, "$transform_id", transformId);
            AddParameter(consumeCommand, "$source_iteration_id", sourceIterationId);
            AddParameter(consumeCommand, "$review_revision", resolution.ReviewRevision);
            AddParameter(consumeCommand, "$decision_revision", resolution.ReviewDecisionRevision);
            if (consumeCommand.ExecuteNonQuery() != 1) {
                throw new InvalidOperationException("The source review changed or was already consumed before the iteration started.");
            }
        }

        /// <summary>
        /// Prevents a newly created review from being bypassed after preflight observed none.
        /// </summary>
        private static void EnsureNoUnconsumedReview(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT source_iteration_id
                FROM transform_reviews
                WHERE transform_id = $transform_id
                  AND consumed_by_iteration_id IS NULL
                ORDER BY source_iteration_id DESC
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            var value = command.ExecuteScalar();
            if (value is null or DBNull) return;
            throw new InvalidOperationException(
                $"Review feedback for iteration `{Convert.ToInt64(value)}` was created after iteration preflight. Retry so it can be included.");
        }
    }
}
