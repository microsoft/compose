////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_review_database.cs
//
//  Abstract:
//      Durable review summaries, decisions, revisions, and published review snapshots.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using Compose.ChangeAnalysis;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// One complete published review read model retained across a later running iteration.
    /// </summary>
    /// <param name="Index">Compact published review index.</param>
    /// <param name="Findings">Published validation findings.</param>
    /// <param name="Summary">Optional generated summary for the published Review.</param>
    internal sealed record TransformReviewPublishedSnapshot(
        TransformReviewIndex Index,
        TransformReviewFindingTree Findings,
        TransformReviewSummary Summary);

    /// <summary>
    /// Raised when queue-start state moved beyond the snapshot prepared by the caller.
    /// </summary>
    internal sealed class TransformReviewPublishedSnapshotChangedException : InvalidOperationException
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="TransformReviewPublishedSnapshotChangedException"/> class.
        /// </summary>
        internal TransformReviewPublishedSnapshotChangedException()
            : base("Published review snapshot no longer matches the completed queue iteration.")
        {
        }
    }

    /// <summary>
    /// Provides normalized review persistence.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Trusted table names backing one normalized review-summary read/write path.
        /// </summary>
        /// <param name="Summaries">Summary-shell table.</param>
        /// <param name="Observations">Ordered observation table.</param>
        /// <param name="ObservationScopes">Ordered observation-scope table.</param>
        private sealed record ReviewSummaryTables(
            string Summaries,
            string Observations,
            string ObservationScopes);

        /// <summary>
        /// Table set for the current generated review summary.
        /// </summary>
        private static readonly ReviewSummaryTables CurrentReviewSummaryTables = new(
            "transform_review_summaries",
            "transform_review_summary_observations",
            "transform_review_summary_observation_scopes");

        /// <summary>
        /// Table set for the retained published review summary.
        /// </summary>
        private static readonly ReviewSummaryTables PublishedReviewSummaryTables = new(
            "transform_review_published_summaries",
            "transform_review_published_summary_observations",
            "transform_review_published_summary_observation_scopes");

        /// <summary>
        /// Loads the current generated review summary.
        /// </summary>
        internal TransformReviewSummary LoadReviewSummary(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var summary = LoadReviewSummary(connection, transaction: null, transform.Id, CurrentReviewSummaryTables);
            snapshot.Commit();
            return summary;
        }

        /// <summary>
        /// Loads one generated review summary from the caller's snapshot.
        /// </summary>
        private static TransformReviewSummary LoadReviewSummary(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            ReviewSummaryTables tables)
        {
            using var summaryCommand = connection.CreateCommand();
            summaryCommand.Transaction = transaction;
            summaryCommand.CommandText = $"""
                SELECT
                    source_iteration_id,
                    review_revision,
                    findings_revision,
                    summary_text
                FROM {tables.Summaries}
                WHERE transform_id = $transform_id
                LIMIT 1;
                """;
            AddParameter(summaryCommand, "$transform_id", transformId);
            using var summaryReader = summaryCommand.ExecuteReader();
            if (!summaryReader.Read()) {
                return null;
            }
            var summary = new TransformReviewSummary {
                SourceIterationId = summaryReader.GetInt64(0),
                ReviewRevision = summaryReader.GetString(1),
                FindingsRevision = summaryReader.GetString(2),
                Summary = summaryReader.GetString(3)
            };
            summaryReader.Close();
            using var observationCommand = connection.CreateCommand();
            observationCommand.Transaction = transaction;
            observationCommand.CommandText = $"""
                SELECT
                    o.ordinal,
                    o.text,
                    o.attention,
                    s.scope_kind,
                    s.scope_key
                FROM {tables.Observations} o
                LEFT JOIN {tables.ObservationScopes} s
                    ON s.transform_id = o.transform_id
                    AND s.observation_ordinal = o.ordinal
                WHERE o.transform_id = $transform_id
                ORDER BY o.ordinal, s.scope_ordinal;
                """;
            AddParameter(observationCommand, "$transform_id", transformId);
            var observations = new List<TransformReviewSummaryObservation>();
            using var observationReader = observationCommand.ExecuteReader();
            var currentOrdinal = 0;
            string currentText = null;
            var currentAttention = false;
            var currentScopes = new List<TransformReviewSummaryScope>();
            while (observationReader.Read()) {
                var ordinal = observationReader.GetInt32(0);
                if (currentOrdinal != 0 && ordinal != currentOrdinal) {
                    observations.Add(new TransformReviewSummaryObservation {
                        Text = currentText,
                        Attention = currentAttention,
                        Scopes = [.. currentScopes]
                    });
                    currentScopes.Clear();
                }
                currentOrdinal = ordinal;
                currentText = observationReader.GetString(1);
                currentAttention = observationReader.GetInt32(2) != 0;
                if (!observationReader.IsDBNull(3)) {
                    currentScopes.Add(new TransformReviewSummaryScope {
                        Kind = observationReader.GetString(3),
                        Key = observationReader.GetString(4)
                    });
                }
            }
            if (currentOrdinal != 0) {
                observations.Add(new TransformReviewSummaryObservation {
                    Text = currentText,
                    Attention = currentAttention,
                    Scopes = [.. currentScopes]
                });
            }
            return summary with { Observations = observations };
        }

        /// <summary>
        /// Resolves the current Review input boundary from explicit exclusions, not failure status.
        /// </summary>
        internal IReadOnlySet<string> LoadReviewTargetIds(Transform transform)
        {
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT i.cancellation, q.target_id, q.cancellation
                FROM transform_iterations i
                LEFT JOIN queue_items q ON q.transform_id = i.transform_id AND q.iteration_id = i.iteration_id
                    AND q.item_kind = 'target'
                WHERE i.transform_id = $transform_id
                    AND i.iteration_id = (SELECT MAX(iteration_id) FROM transform_iterations WHERE transform_id = $transform_id);
                """;
            AddParameter(command, "$transform_id", transform.Id);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                if (ReadCancellation(reader, 0) is TransformCancellation.SkipReview) return excluded;
                if (!reader.IsDBNull(1) && !reader.IsDBNull(2)
                    && ReadCancellation(reader, 2) is TransformCancellation.SkipReview) {
                    excluded.Add(reader.GetString(1));
                }
            }
            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            reader.Close();
            var savedTargets = transform.QueueState.IterationId is long iterationId
                ? LoadReviewRefinementTargets(lease.Connection, null, transform.Id, iterationId, "review") : null;
            foreach (var targetId in savedTargets ?? transform.Targets.Select(target => target.Id).ToList()) {
                if (!excluded.Contains(targetId)) included.Add(targetId);
            }
            return included;
        }

        /// <summary>
        /// Loads only edit occurrences eligible for the current Review.
        /// </summary>
        internal IReadOnlyList<EditGroup> LoadReviewEditGroups(Transform transform) =>
            LoadTransformEditGroups(transform, LoadReviewTargetIds(transform));

        /// <summary>
        /// Loads current patches inside the same explicit Review input boundary.
        /// </summary>
        internal IReadOnlyList<TransformCurrentFileDiff> LoadReviewCurrentFileDiffs(
            Transform transform,
            bool includePatchContent = false) =>
            LoadCurrentFileDiffs(transform, LoadReviewTargetIds(transform), includePatchContent);

        /// <summary>
        /// Keeps evidence relationships only for targets included in Review.
        /// </summary>
        internal TransformCorrelationReport LoadReviewCorrelationReport(Transform transform)
        {
            var targets = LoadReviewTargetIds(transform);
            var report = LoadTransformCorrelationReport(transform);
            var edges = new List<TransformEvidenceEdge>();
            var relations = new List<TransformDerivedEvidenceRelation>();
            foreach (var edge in report.Edges) {
                if (targets.Contains(edge.TargetId)) edges.Add(edge);
            }
            foreach (var relation in report.DerivedRelations) {
                if (targets.Contains(relation.TargetId)) relations.Add(relation);
            }
            return new TransformCorrelationReport(edges, relations);
        }

        /// <summary>
        /// Replaces the current generated review summary inside a caller-owned transaction.
        /// </summary>
        private static void PersistReviewSummary(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewSummary summary)
        {
            ArgumentNullException.ThrowIfNull(connection, nameof(connection));
            ArgumentNullException.ThrowIfNull(transaction, nameof(transaction));
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            ArgumentNullException.ThrowIfNull(summary, nameof(summary));
            if (summary.SourceIterationId <= 0
                || string.IsNullOrWhiteSpace(summary.ReviewRevision)
                || string.IsNullOrWhiteSpace(summary.FindingsRevision)
                || string.IsNullOrWhiteSpace(summary.Summary)) {
                throw new InvalidDataException("A complete review summary is required.");
            }
            using (var deleteCommand = connection.CreateCommand()) {
                deleteCommand.Transaction = transaction;
                deleteCommand.CommandText = """
                    DELETE FROM transform_review_summaries
                    WHERE transform_id = $transform_id;
                    """;
                AddParameter(deleteCommand, "$transform_id", transformId);
                deleteCommand.ExecuteNonQuery();
            }
            InsertReviewSummaryRows(connection, transaction, transformId, summary, CurrentReviewSummaryTables);
        }

        /// <summary>
        /// Inserts one normalized review summary shell with its deduplicated observations and scopes.
        /// </summary>
        private static void InsertReviewSummaryRows(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewSummary summary,
            ReviewSummaryTables tables)
        {
            using (var summaryCommand = connection.CreateCommand()) {
                summaryCommand.Transaction = transaction;
                summaryCommand.CommandText = $"""
                    INSERT INTO {tables.Summaries} (
                        transform_id,
                        source_iteration_id,
                        review_revision,
                        findings_revision,
                        summary_text)
                    VALUES (
                        $transform_id,
                        $source_iteration_id,
                        $review_revision,
                        $findings_revision,
                        $summary_text);
                    """;
                AddParameter(summaryCommand, "$transform_id", transformId);
                AddParameter(summaryCommand, "$source_iteration_id", summary.SourceIterationId);
                AddParameter(summaryCommand, "$review_revision", summary.ReviewRevision);
                AddParameter(summaryCommand, "$findings_revision", summary.FindingsRevision);
                AddParameter(summaryCommand, "$summary_text", summary.Summary.Trim());
                summaryCommand.ExecuteNonQuery();
            }
            using var observationCommand = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                $"""
                INSERT INTO {tables.Observations} (
                    transform_id,
                    ordinal,
                    text,
                    attention)
                VALUES (
                    $transform_id,
                    $ordinal,
                    $text,
                    $attention);
                """,
                "$transform_id", "$ordinal", "$text", "$attention");
            using var scopeCommand = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                $"""
                INSERT INTO {tables.ObservationScopes} (
                    transform_id,
                    observation_ordinal,
                    scope_ordinal,
                    scope_kind,
                    scope_key)
                VALUES (
                    $transform_id,
                    $observation_ordinal,
                    $scope_ordinal,
                    $scope_kind,
                    $scope_key);
                """,
                "$transform_id", "$observation_ordinal", "$scope_ordinal", "$scope_kind", "$scope_key");
            for (var observationIndex = 0; observationIndex < (summary.Observations?.Count ?? 0); observationIndex++) {
                var observation = summary.Observations[observationIndex]
                    ?? throw new InvalidDataException("Review summary observations must not be null.");
                if (string.IsNullOrWhiteSpace(observation.Text)) {
                    throw new InvalidDataException("Review summary observation text is required.");
                }
                var observationOrdinal = observationIndex + 1;
                SetPublishedReviewParameter(observationCommand, 0, transformId);
                SetPublishedReviewParameter(observationCommand, 1, observationOrdinal);
                SetPublishedReviewParameter(observationCommand, 2, observation.Text.Trim());
                SetPublishedReviewParameter(observationCommand, 3, observation.Attention ? 1 : 0);
                observationCommand.ExecuteNonQuery();
                var scopes = (observation.Scopes ?? [])
                    .Where(scope => scope is not null
                        && !string.IsNullOrWhiteSpace(scope.Kind)
                        && !string.IsNullOrWhiteSpace(scope.Key))
                    .Select(scope => new TransformReviewSummaryScope {
                        Kind = scope.Kind.Trim(),
                        Key = scope.Key.Trim()
                    })
                    .DistinctBy(scope => (scope.Kind, scope.Key))
                    .ToList();
                for (var scopeIndex = 0; scopeIndex < scopes.Count; scopeIndex++) {
                    SetPublishedReviewParameter(scopeCommand, 0, transformId);
                    SetPublishedReviewParameter(scopeCommand, 1, observationOrdinal);
                    SetPublishedReviewParameter(scopeCommand, 2, scopeIndex + 1);
                    SetPublishedReviewParameter(scopeCommand, 3, scopes[scopeIndex].Kind);
                    SetPublishedReviewParameter(scopeCommand, 4, scopes[scopeIndex].Key);
                    scopeCommand.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Returns whether one review source iteration accepts explicit decisions.
        /// </summary>
        internal bool ReviewSourceIterationAllowsDecisions(
            Transform transform,
            long sourceIterationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceIterationId);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM transform_iterations
                    WHERE transform_id = $transform_id
                      AND iteration_id = $source_iteration_id
                      AND state IN ('completed', 'failed', 'canceled', 'blocked')
                      AND (cancellation IS NULL OR cancellation <> 'skip-review')
                );
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$source_iteration_id", sourceIterationId);
            var allowed = Convert.ToBoolean(command.ExecuteScalar());
            snapshot.Commit();
            return allowed;
        }

        /// <summary>
        /// Loads one persisted review state.
        /// </summary>
        internal TransformReviewState LoadReviewState(Transform transform, long sourceIterationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceIterationId);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var review = LoadReviewState(connection, transaction: null, transform.Id, sourceIterationId);
            snapshot.Commit();
            return review;
        }

        /// <summary>
        /// Loads the latest review that has not yet been consumed by a later iteration.
        /// </summary>
        internal TransformReviewState LoadLatestUnconsumedReviewState(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT source_iteration_id
                FROM transform_reviews
                WHERE transform_id = $transform_id
                  AND consumed_by_iteration_id IS NULL
                ORDER BY source_iteration_id DESC
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            var value = command.ExecuteScalar();
            var review = value is null or DBNull
                ? null
                : LoadReviewState(connection, transaction: null, transform.Id, Convert.ToInt64(value));
            snapshot.Commit();
            return review;
        }

        /// <summary>
        /// Loads the review consumed when one iteration started.
        /// </summary>
        internal TransformReviewState LoadReviewConsumedByIteration(Transform transform, long iterationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterationId);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT source_iteration_id
                FROM transform_reviews
                WHERE transform_id = $transform_id
                  AND consumed_by_iteration_id = $iteration_id
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$iteration_id", iterationId);
            var value = command.ExecuteScalar();
            var review = value is null or DBNull
                ? null
                : LoadReviewState(connection, transaction: null, transform.Id, Convert.ToInt64(value));
            snapshot.Commit();
            return review;
        }

        /// <summary>
        /// Saves one explicit review decision while preserving valid hierarchy exceptions.
        /// </summary>
        internal TransformReviewState SaveReviewDecision(
            Transform transform,
            TransformReviewDecisionRequest request,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> ancestors,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> descendants,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> staleDecisions,
            string scopeRevision)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            EnsureReviewHeader(connection, transaction, transform.Id, request);
            DeleteReviewDecisions(
                connection,
                transaction,
                transform.Id,
                request.SourceIterationId,
                staleDecisions);
            var review = LoadReviewState(
                connection,
                transaction,
                transform.Id,
                request.SourceIterationId);
            EnsureReviewHierarchyAllowsDecision(
                review,
                request,
                ancestors,
                descendants);
            var descendantKeys = (descendants ?? []).ToHashSet();
            var shadowedApprovals = review.Decisions
                .Where(decision =>
                    decision.Decision is TransformReviewDecisionKinds.Approved
                    && descendantKeys.Contains((decision.ScopeKind, decision.ScopeKey)))
                .Select(decision => (decision.ScopeKind, decision.ScopeKey))
                .ToList();
            DeleteReviewDecisions(
                connection,
                transaction,
                transform.Id,
                request.SourceIterationId,
                shadowedApprovals);
            var now = DateTime.UtcNow;
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO transform_review_decisions (
                        transform_id,
                        source_iteration_id,
                        scope_kind,
                        scope_key,
                        scope_revision,
                        decision,
                        feedback,
                        created_at,
                        updated_at)
                    VALUES (
                        $transform_id,
                        $source_iteration_id,
                        $scope_kind,
                        $scope_key,
                        $scope_revision,
                        $decision,
                        $feedback,
                        $created_at,
                        $updated_at)
                    ON CONFLICT(transform_id, source_iteration_id, scope_kind, scope_key) DO UPDATE SET
                        decision = excluded.decision,
                        scope_revision = excluded.scope_revision,
                        feedback = excluded.feedback,
                        updated_at = excluded.updated_at;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$source_iteration_id", request.SourceIterationId);
                AddParameter(command, "$scope_kind", request.ScopeKind);
                AddParameter(command, "$scope_key", request.ScopeKey);
                AddParameter(command, "$scope_revision", scopeRevision);
                AddParameter(command, "$decision", request.Decision);
                AddParameter(command, "$feedback", request.Feedback);
                AddParameter(command, "$created_at", now);
                AddParameter(command, "$updated_at", now);
                command.ExecuteNonQuery();
            }
            AdvanceReviewDecisionRevision(connection, transaction, transform.Id, request.SourceIterationId, now);
            var updatedReview = LoadReviewState(connection, transaction, transform.Id, request.SourceIterationId);
            transaction.Commit();
            return updatedReview;
        }

        /// <summary>
        /// Creates a new review containing only exact unchanged code decisions.
        /// </summary>
        internal TransformReviewState CarryForwardReviewDecisions(
            Transform transform,
            long sourceIterationId,
            string reviewRevision,
            IReadOnlyList<TransformReviewDecision> decisions)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            if (decisions is null || decisions.Count == 0) {
                return null;
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var existing = LoadReviewState(connection, transaction, transform.Id, sourceIterationId);
            if (existing is not null) {
                transaction.Commit();
                return existing;
            }
            EnsureReviewHeader(
                connection,
                transaction,
                transform.Id,
                new TransformReviewDecisionRequest {
                    SourceIterationId = sourceIterationId,
                    ReviewRevision = reviewRevision
                });
            var now = DateTime.UtcNow;
            foreach (var decision in decisions) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO transform_review_decisions (
                        transform_id,
                        source_iteration_id,
                        scope_kind,
                        scope_key,
                        scope_revision,
                        decision,
                        feedback,
                        created_at,
                        updated_at)
                    VALUES (
                        $transform_id,
                        $source_iteration_id,
                        $scope_kind,
                        $scope_key,
                        $scope_revision,
                        $decision,
                        $feedback,
                        $created_at,
                        $updated_at);
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$source_iteration_id", sourceIterationId);
                AddParameter(command, "$scope_kind", decision.ScopeKind);
                AddParameter(command, "$scope_key", decision.ScopeKey);
                AddParameter(command, "$scope_revision", decision.ScopeRevision);
                AddParameter(command, "$decision", decision.Decision);
                AddParameter(command, "$feedback", decision.Feedback);
                AddParameter(command, "$created_at", now);
                AddParameter(command, "$updated_at", now);
                command.ExecuteNonQuery();
            }
            AdvanceReviewDecisionRevision(connection, transaction, transform.Id, sourceIterationId, now);
            var review = LoadReviewState(connection, transaction, transform.Id, sourceIterationId);
            transaction.Commit();
            return review;
        }

        /// <summary>
        /// Clears one explicit review decision.
        /// </summary>
        internal TransformReviewState ClearReviewDecisions(
            Transform transform,
            long sourceIterationId,
            string reviewRevision,
            int expectedDecisionRevision,
            string scopeKind = null,
            string scopeKey = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var review = LoadReviewState(connection, transaction, transform.Id, sourceIterationId)
                ?? throw new InvalidOperationException("The review has no persisted decisions.");
            EnsureMutableReview(review, reviewRevision);
            EnsureReviewDecisionRevision(review, expectedDecisionRevision);
            if (scopeKind is null) {
                using var clearReviewCommand = connection.CreateCommand();
                clearReviewCommand.Transaction = transaction;
                clearReviewCommand.CommandText = """
                    DELETE FROM transform_reviews
                    WHERE transform_id = $transform_id
                      AND source_iteration_id = $source_iteration_id
                      AND review_revision = $review_revision
                      AND decision_revision = $decision_revision
                      AND consumed_by_iteration_id IS NULL;
                    """;
                AddParameter(clearReviewCommand, "$transform_id", transform.Id);
                AddParameter(clearReviewCommand, "$source_iteration_id", sourceIterationId);
                AddParameter(clearReviewCommand, "$review_revision", reviewRevision);
                AddParameter(clearReviewCommand, "$decision_revision", expectedDecisionRevision);
                if (clearReviewCommand.ExecuteNonQuery() != 1) {
                    throw new InvalidOperationException(
                        "The review changed or was consumed before its feedback could be cleared.");
                }
                transaction.Commit();
                return null;
            }
            int deleted;
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM transform_review_decisions
                    WHERE transform_id = $transform_id
                      AND source_iteration_id = $source_iteration_id
                      AND ($scope_kind IS NULL OR (
                          scope_kind = $scope_kind
                          AND scope_key = $scope_key
                      ));
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$source_iteration_id", sourceIterationId);
                AddParameter(command, "$scope_kind", scopeKind);
                AddParameter(command, "$scope_key", scopeKey);
                deleted = command.ExecuteNonQuery();
            }
            if (deleted == 0) {
                throw new InvalidOperationException(scopeKind is null
                    ? "The review has no explicit decisions to clear."
                    : $"Review {scopeKind} `{scopeKey}` has no explicit decision to clear.");
            }
            using (var remainingCommand = connection.CreateCommand()) {
                remainingCommand.Transaction = transaction;
                remainingCommand.CommandText = """
                    SELECT COUNT(*)
                    FROM transform_review_decisions
                    WHERE transform_id = $transform_id
                      AND source_iteration_id = $source_iteration_id;
                    """;
                AddParameter(remainingCommand, "$transform_id", transform.Id);
                AddParameter(remainingCommand, "$source_iteration_id", sourceIterationId);
                if (Convert.ToInt32(remainingCommand.ExecuteScalar()) == 0) {
                    using var clearReviewCommand = connection.CreateCommand();
                    clearReviewCommand.Transaction = transaction;
                    clearReviewCommand.CommandText = """
                        DELETE FROM transform_reviews
                        WHERE transform_id = $transform_id
                          AND source_iteration_id = $source_iteration_id
                          AND consumed_by_iteration_id IS NULL;
                        """;
                    AddParameter(clearReviewCommand, "$transform_id", transform.Id);
                    AddParameter(clearReviewCommand, "$source_iteration_id", sourceIterationId);
                    clearReviewCommand.ExecuteNonQuery();
                    transaction.Commit();
                    return null;
                }
            }
            AdvanceReviewDecisionRevision(connection, transaction, transform.Id, sourceIterationId, DateTime.UtcNow);
            review = LoadReviewState(connection, transaction, transform.Id, sourceIterationId);
            transaction.Commit();
            return review;
        }

        /// <summary>
        /// Loads one review and its active explicit decisions from the caller's snapshot.
        /// </summary>
        private static TransformReviewState LoadReviewState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long sourceIterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT
                    review_revision,
                    decision_revision,
                    consumed_by_iteration_id,
                    created_at,
                    updated_at
                FROM transform_reviews
                WHERE transform_id = $transform_id
                  AND source_iteration_id = $source_iteration_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$source_iteration_id", sourceIterationId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var review = new TransformReviewState {
                TransformId = transformId,
                SourceIterationId = sourceIterationId,
                ReviewRevision = reader.GetString(0),
                DecisionRevision = reader.GetInt32(1),
                ConsumedByIterationId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                CreatedAt = ReadDateTime(reader, 3) ?? DateTime.MinValue,
                UpdatedAt = ReadDateTime(reader, 4) ?? DateTime.MinValue
            };
            reader.Close();
            using var decisionsCommand = connection.CreateCommand();
            decisionsCommand.Transaction = transaction;
            decisionsCommand.CommandText = """
                SELECT
                    scope_kind,
                    scope_key,
                    scope_revision,
                    decision,
                    feedback,
                    created_at,
                    updated_at
                FROM transform_review_decisions
                WHERE transform_id = $transform_id
                  AND source_iteration_id = $source_iteration_id
                ORDER BY scope_kind, scope_key;
                """;
            AddParameter(decisionsCommand, "$transform_id", transformId);
            AddParameter(decisionsCommand, "$source_iteration_id", sourceIterationId);
            var decisions = new List<TransformReviewDecision>();
            using var decisionsReader = decisionsCommand.ExecuteReader();
            while (decisionsReader.Read()) {
                decisions.Add(new TransformReviewDecision {
                    ScopeKind = decisionsReader.GetString(0),
                    ScopeKey = decisionsReader.GetString(1),
                    ScopeRevision = decisionsReader.IsDBNull(2) ? null : decisionsReader.GetString(2),
                    Decision = decisionsReader.GetString(3),
                    Feedback = decisionsReader.IsDBNull(4) ? null : decisionsReader.GetString(4),
                    CreatedAt = ReadDateTime(decisionsReader, 5) ?? DateTime.MinValue,
                    UpdatedAt = ReadDateTime(decisionsReader, 6) ?? DateTime.MinValue
                });
            }
            return review with { Decisions = decisions };
        }

        /// <summary>
        /// Creates the immutable review header or verifies its locked revision.
        /// </summary>
        private static void EnsureReviewHeader(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewDecisionRequest request)
        {
            EnsureReviewSourceIsLatestIteration(
                connection,
                transaction,
                transformId,
                request.SourceIterationId);
            using (var cancellationCommand = connection.CreateCommand()) {
                cancellationCommand.Transaction = transaction;
                cancellationCommand.CommandText = """
                    SELECT cancellation, state FROM transform_iterations
                    WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                    """;
                AddParameter(cancellationCommand, "$transform_id", transformId);
                AddParameter(cancellationCommand, "$iteration_id", request.SourceIterationId);
                using var reader = cancellationCommand.ExecuteReader();
                if (!reader.Read() || !IsTerminalQueueState(reader.GetString(1))) {
                    throw new InvalidOperationException("Review decisions require a terminal source iteration.");
                }
                if (ReadCancellation(reader, 0) is TransformCancellation.SkipReview) {
                    throw new InvalidOperationException("This iteration is excluded from Review.");
                }
            }
            var existing = LoadReviewState(connection, transaction, transformId, request.SourceIterationId);
            if (existing is not null) {
                EnsureMutableReview(existing, request.ReviewRevision);
                EnsureReviewDecisionRevision(existing, request.ExpectedDecisionRevision);
                return;
            }
            if (request.ExpectedDecisionRevision != 0) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.DecisionRevisionConflict,
                    $"Review decision version conflict: expected `{request.ExpectedDecisionRevision}`, current `0`.");
            }
            var now = DateTime.UtcNow;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transform_reviews (
                    transform_id,
                    source_iteration_id,
                    review_revision,
                    decision_revision,
                    consumed_by_iteration_id,
                    created_at,
                    updated_at)
                VALUES (
                    $transform_id,
                    $source_iteration_id,
                    $review_revision,
                    0,
                    NULL,
                    $created_at,
                    $updated_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$source_iteration_id", request.SourceIterationId);
            AddParameter(command, "$review_revision", request.ReviewRevision);
            AddParameter(command, "$created_at", now);
            AddParameter(command, "$updated_at", now);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Verifies that a review remains mutable at the expected projection revision.
        /// </summary>
        private static void EnsureMutableReview(
            TransformReviewState review,
            string reviewRevision)
        {
            if (review.ConsumedByIterationId is not null) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.Consumed,
                    $"Review feedback was already consumed by iteration `{review.ConsumedByIterationId}`.");
            }
            if (!string.Equals(review.ReviewRevision, reviewRevision, StringComparison.Ordinal)) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.ProjectionChanged,
                    "The review projection changed. Reload review before saving feedback.");
            }
        }

        /// <summary>
        /// Verifies optimistic concurrency for one explicit-decision mutation.
        /// </summary>
        private static void EnsureReviewDecisionRevision(
            TransformReviewState review,
            int expectedDecisionRevision)
        {
            if (review.DecisionRevision != expectedDecisionRevision) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.DecisionRevisionConflict,
                    $"Review decision version conflict: expected `{expectedDecisionRevision}`, current `{review.DecisionRevision}`.");
            }
        }

        /// <summary>
        /// Deletes explicit descendant decisions shadowed by a parent decision.
        /// </summary>
        private static void DeleteReviewDecisions(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long sourceIterationId,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> decisions)
        {
            foreach (var (ScopeKind, ScopeKey) in decisions ?? []) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM transform_review_decisions
                    WHERE transform_id = $transform_id
                      AND source_iteration_id = $source_iteration_id
                      AND scope_kind = $scope_kind
                      AND scope_key = $scope_key;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$source_iteration_id", sourceIterationId);
                AddParameter(command, "$scope_kind", ScopeKind);
                AddParameter(command, "$scope_key", ScopeKey);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Enforces non-destructive parent/child decision hierarchy rules.
        /// </summary>
        private static void EnsureReviewHierarchyAllowsDecision(
            TransformReviewState review,
            TransformReviewDecisionRequest request,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> ancestors,
            IReadOnlyList<(string ScopeKind, string ScopeKey)> descendants)
        {
            ArgumentNullException.ThrowIfNull(review, nameof(review));
            foreach (var (ScopeKind, ScopeKey) in ancestors ?? []) {
                var parent = review.Decisions.FirstOrDefault(decision =>
                    string.Equals(decision.ScopeKind, ScopeKind, StringComparison.Ordinal)
                    && string.Equals(decision.ScopeKey, ScopeKey, StringComparison.Ordinal));
                if (parent?.Decision is TransformReviewDecisionKinds.ChangesRequested) {
                    throw new TransformReviewConflictException(
                        TransformReviewErrorCodes.ParentFeedbackLock,
                        $"Review scope `{request.ScopeKey}` is locked by parent requested feedback. Clear parent feedback first.");
                }
                if (parent?.Decision is TransformReviewDecisionKinds.Approved
                    && request.Decision is TransformReviewDecisionKinds.Approved) {
                    throw new TransformReviewConflictException(
                        TransformReviewErrorCodes.ParentApprovalCoverage,
                        $"Review scope `{request.ScopeKey}` is already covered by parent approval.");
                }
            }
            if (request.Decision is not TransformReviewDecisionKinds.ChangesRequested) {
                return;
            }
            var descendantKeys = (descendants ?? []).ToHashSet();
            if (review.Decisions.Any(decision =>
                    decision.Decision is TransformReviewDecisionKinds.ChangesRequested
                    && descendantKeys.Contains((decision.ScopeKind, decision.ScopeKey)))) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.ChildFeedbackLock,
                    $"Review scope `{request.ScopeKey}` has requested child feedback. Clear child feedback first.");
            }
        }

        /// <summary>
        /// Verifies that review decisions still target the latest transform iteration.
        /// </summary>
        private static void EnsureReviewSourceIsLatestIteration(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long sourceIterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT MAX(iteration_id)
                FROM transform_iterations
                WHERE transform_id = $transform_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            var value = command.ExecuteScalar();
            var latestIterationId = value is null or DBNull ? 0 : Convert.ToInt64(value);
            if (latestIterationId != sourceIterationId) {
                throw new TransformReviewConflictException(
                    TransformReviewErrorCodes.SourceChanged,
                    $"Review source iteration changed from `{sourceIterationId}` to `{latestIterationId}`.");
            }
        }

        /// <summary>
        /// Advances review metadata after a decision mutation.
        /// </summary>
        private static void AdvanceReviewDecisionRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long sourceIterationId,
            DateTime updatedAt)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE transform_reviews
                SET decision_revision = decision_revision + 1,
                    updated_at = $updated_at
                WHERE transform_id = $transform_id
                  AND source_iteration_id = $source_iteration_id;
                """;
            AddParameter(command, "$updated_at", updatedAt);
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$source_iteration_id", sourceIterationId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Loads only the compact published review index.
        /// </summary>
        internal TransformReviewIndex LoadPublishedReviewIndex(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var metadata = LoadPublishedReviewMetadata(connection, transform.Id);
            var index = metadata is null
                ? null
                : LoadPublishedReviewIndex(connection, transform, metadata);
            snapshot.Commit();
            return index;
        }

        /// <summary>
        /// Loads only published validation findings for a retained review page.
        /// </summary>
        internal TransformReviewFindingTree LoadPublishedReviewFindings(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var metadata = LoadPublishedReviewMetadata(connection, transform.Id);
            var findings = metadata is null
                ? null
                : LoadPublishedReviewFindings(connection, transform, metadata);
            snapshot.Commit();
            return findings;
        }

        /// <summary>
        /// Loads the generated summary associated with the published Review.
        /// </summary>
        internal TransformReviewSummary LoadPublishedReviewSummary(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var summary = LoadPublishedReviewSummary(connection, transform.Id);
            snapshot.Commit();
            return summary;
        }

        /// <summary>
        /// Admits refinement and locks feedback in one write transaction.
        /// </summary>
        internal TransformQueueState StartReviewRefinement(
            Transform transform,
            TransformReviewRefinementRequest request,
            TransformReviewRefinementContext context,
            TransformIterationStartup startup,
            TransformReviewPublishedSnapshot previousReviewSnapshot)
        {
            ArgumentNullException.ThrowIfNull(startup);
            var retryIterationId = startup.RetryOfIterationId;
            return PersistQueueStateAndTargetExecution(transform, (current, connection, transaction) => {
                if (retryIterationId is long sourceIterationId) {
                    TransformQueueStateSemantics.ValidateRetry(current, sourceIterationId);
                }
                else if (current.IterationId != request.SourceIterationId
                    || !IsTerminalQueueState(current.State)
                    || current.Items.Any(item => !TransformQueueItemStatus.IsTerminal(item.Status))
                    || !HasIterationTerminalEvent(connection, transaction, transform.Id, request.SourceIterationId)
                        && HasIterationStartedEvent(connection, transaction, transform.Id, request.SourceIterationId)
                    || current.Cancellation is TransformCancellation.SkipReview
                    || previousReviewSnapshot.Index.SourceIterationId != current.IterationId
                    || previousReviewSnapshot.Index.ReviewRevision != request.ReviewRevision) {
                    throw new InvalidOperationException("The review changed or is not ready. Reopen Refine.");
                }
                var decisions = LoadReviewState(
                    connection, transaction, transform.Id, retryIterationId ?? request.SourceIterationId);
                if (decisions?.Decisions.Count > 0 || decisions?.ConsumedByIterationId is not null) {
                    throw new InvalidOperationException("Cannot refine while review decisions or feedback are present.");
                }
                if (retryIterationId is null && (decisions?.DecisionRevision ?? 0) != request.ExpectedDecisionRevision) {
                    throw new InvalidOperationException("Review decisions changed. Reopen Refine.");
                }
                var now = DateTime.UtcNow;
                if (retryIterationId is null) {
                    EnsureReviewHeader(connection, transaction, transform.Id, new TransformReviewDecisionRequest {
                        SourceIterationId = request.SourceIterationId,
                        ReviewRevision = request.ReviewRevision,
                        ExpectedDecisionRevision = request.ExpectedDecisionRevision
                    });
                    AdvanceReviewDecisionRevision(connection, transaction, transform.Id, request.SourceIterationId, now);
                }
                var generation = current.Items.Single(item => item.ItemKind is TransformQueueItemKind.Classification)
                    .RequestedGeneration + 1;
                var next = current with {
                    IterationId = null,
                    Startup = startup,
                    StateVersion = current.StateVersion + 1,
                    Cancellation = null,
                    Items = [
                        new TransformQueueItemState {
                            ItemId = "classification",
                            ItemKind = TransformQueueItemKind.Classification,
                            Status = TransformQueueItemStatus.Pending,
                            RequestedGeneration = generation
                        },
                        new TransformQueueItemState {
                            ItemId = "review",
                            ItemKind = TransformQueueItemKind.Review,
                            Status = TransformQueueItemStatus.Pending,
                            RequestedGeneration = generation
                        }
                    ],
                    StartedAt = now,
                    UpdatedAt = now
                };
                return next with { State = TransformQueueStateSemantics.ResolveRootState(next) };
            }, iterationTargets: [], iterationGuidance: new TransformIterationGuidanceResolution {
                IncludeReviewFeedback = false,
                ReviewSourceIterationId = retryIterationId is null ? request.SourceIterationId : null,
                ReviewRevision = retryIterationId is null ? request.ReviewRevision : null,
                ReviewDecisionRevision = retryIterationId is null ? request.ExpectedDecisionRevision + 1 : 0
            }, previousReviewSnapshot: previousReviewSnapshot,
                persistIterationInputs: (connection, transaction, iterationId) =>
                    PersistReviewRefinementInputs(connection, transaction, transform.Id, iterationId, context));
        }

        /// <summary>
        /// Loads only saved participants; null means no refinement inputs, not an empty selection.
        /// </summary>
        internal IReadOnlyList<string> LoadReviewRefinementTargetIds(Transform transform, long iterationId)
        {
            ArgumentNullException.ThrowIfNull(transform);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterationId);
            return ExecuteReadSnapshot(() => {
                using var lease = OpenConnectionLease();
                return LoadReviewRefinementTargets(lease.Connection, null, transform.Id, iterationId, "selected");
            });
        }

        /// <summary>
        /// Preserves the difference between missing inputs and an explicitly empty target scope.
        /// </summary>
        private static IReadOnlyList<string> LoadReviewRefinementTargets(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string scope)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT t.target_id FROM review_refinement_inputs i
                LEFT JOIN review_refinement_targets t ON t.transform_id = i.transform_id
                    AND t.iteration_id = i.iteration_id AND t.scope = $scope
                WHERE i.transform_id = $transform_id AND i.iteration_id = $iteration_id
                ORDER BY t.ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$scope", scope);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var targets = new List<string>();
            do {
                if (!reader.IsDBNull(0)) targets.Add(reader.GetString(0));
            } while (reader.Read());
            return targets;
        }

        /// <summary>
        /// Loads immutable refinement inputs for an explicitly selected iteration.
        /// </summary>
        internal TransformReviewRefinementContext LoadReviewRefinementInputs(Transform transform, long iterationId)
        {
            ArgumentNullException.ThrowIfNull(transform);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterationId);
            return ExecuteReadSnapshot(() => {
                using var lease = OpenConnectionLease();
                return LoadReviewRefinementInputs(lease.Connection, null, transform.Id, iterationId);
            });
        }

        /// <summary>
        /// Loads the immutable inputs owned by one refinement iteration.
        /// </summary>
        private static TransformReviewRefinementContext LoadReviewRefinementInputs(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            command.CommandText = """
                SELECT analysis_context, instructions, include_grouping, include_observations
                FROM review_refinement_inputs
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                """;
            string analysisContext;
            string instructions;
            bool includeGrouping;
            bool includeObservations;
            using (var reader = command.ExecuteReader()) {
                if (!reader.Read()) return null;
                analysisContext = reader.IsDBNull(0) ? null : reader.GetString(0);
                instructions = reader.IsDBNull(1) ? null : reader.GetString(1);
                includeGrouping = reader.GetInt32(2) != 0;
                includeObservations = reader.GetInt32(3) != 0;
            }
            var selectedTargets = new List<string>();
            var reviewTargets = new List<string>();
            command.CommandText = """
                SELECT scope, target_id FROM review_refinement_targets
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                ORDER BY scope, ordinal;
                """;
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    if (reader.GetString(0) == "selected") selectedTargets.Add(reader.GetString(1));
                    else reviewTargets.Add(reader.GetString(1));
                }
            }
            var groups = new List<SemanticGroup>();
            command.CommandText = """
                SELECT id, parent_id, label, description FROM review_refinement_groups
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                ORDER BY ordinal;
                """;
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    groups.Add(new SemanticGroup {
                        Id = reader.GetString(0),
                        ParentId = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Label = reader.GetString(2),
                        Description = reader.IsDBNull(3) ? null : reader.GetString(3)
                    });
                }
            }
            var memberships = new List<SemanticClassification>();
            command.CommandText = """
                SELECT edit_group_id, input_hash, semantic_group_id, change_label, rationale
                FROM review_refinement_memberships
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                ORDER BY ordinal;
                """;
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    memberships.Add(new SemanticClassification {
                        EditGroupId = reader.GetString(0),
                        InputHash = reader.GetString(1),
                        SemanticGroupId = reader.GetString(2),
                        ChangeLabel = reader.GetString(3),
                        Rationale = reader.GetString(4)
                    });
                }
            }
            var observations = new List<string>();
            command.CommandText = """
                SELECT text FROM review_refinement_observations
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                ORDER BY ordinal;
                """;
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) observations.Add(reader.GetString(0));
            }
            if (!includeGrouping && (groups.Count > 0 || memberships.Count > 0)
                || !includeObservations && observations.Count > 0) {
                throw new InvalidDataException("Excluded refinement context contains persisted hints.");
            }
            return new TransformReviewRefinementContext {
                AnalysisContext = analysisContext,
                Instructions = instructions,
                TargetIds = selectedTargets,
                ReviewTargetIds = reviewTargets,
                Grouping = includeGrouping ? new TransformSemanticClassificationSnapshot(null, groups, memberships) : null,
                Observations = includeObservations ? observations : null
            };
        }

        /// <summary>
        /// Saves refinement inputs once inside their iteration-start transaction.
        /// </summary>
        private static void PersistReviewRefinementInputs(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            TransformReviewRefinementContext context)
        {
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO review_refinement_inputs
                        (transform_id, iteration_id, analysis_context, instructions, include_grouping, include_observations)
                    VALUES ($transform_id, $iteration_id, $analysis_context, $instructions, $grouping, $observations);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$iteration_id", iterationId);
                AddParameter(command, "$analysis_context", context.AnalysisContext);
                AddParameter(command, "$instructions", context.Instructions);
                AddParameter(command, "$grouping", context.Grouping is not null);
                AddParameter(command, "$observations", context.Observations is not null);
                command.ExecuteNonQuery();
            }
            PersistReviewRefinementTargets(
                connection, transaction, transformId, iterationId, "selected", context.TargetIds);
            PersistReviewRefinementTargets(
                connection, transaction, transformId, iterationId, "review", context.ReviewTargetIds);
            if (context.Grouping is not null) {
                var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var index = 0; index < context.Grouping.Groups.Count; index++) {
                    ordinals.Add(context.Grouping.Groups[index].Id, index + 1);
                }
                foreach (var group in OrderSemanticGroupsForPersistence(context.Grouping.Groups)) {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO review_refinement_groups
                            (transform_id, iteration_id, id, ordinal, parent_id, label, description)
                        VALUES ($transform_id, $iteration_id, $id, $ordinal, $parent_id, $label, $description);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$iteration_id", iterationId);
                    AddParameter(command, "$id", group.Id);
                    AddParameter(command, "$ordinal", ordinals[group.Id]);
                    AddParameter(command, "$parent_id", group.ParentId);
                    AddParameter(command, "$label", group.Label);
                    AddParameter(command, "$description", group.Description);
                    command.ExecuteNonQuery();
                }
                for (var index = 0; index < context.Grouping.Classifications.Count; index++) {
                    var membership = context.Grouping.Classifications[index];
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO review_refinement_memberships
                            (transform_id, iteration_id, edit_group_id, ordinal, input_hash, semantic_group_id, change_label, rationale)
                        VALUES ($transform_id, $iteration_id, $edit_group_id, $ordinal, $input_hash, $group_id, $label, $rationale);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$iteration_id", iterationId);
                    AddParameter(command, "$edit_group_id", membership.EditGroupId);
                    AddParameter(command, "$ordinal", index + 1);
                    AddParameter(command, "$input_hash", membership.InputHash);
                    AddParameter(command, "$group_id", membership.SemanticGroupId);
                    AddParameter(command, "$label", membership.ChangeLabel);
                    AddParameter(command, "$rationale", membership.Rationale);
                    command.ExecuteNonQuery();
                }
            }
            if (context.Observations is not null) {
                for (var index = 0; index < context.Observations.Count; index++) {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO review_refinement_observations (transform_id, iteration_id, ordinal, text)
                        VALUES ($transform_id, $iteration_id, $ordinal, $text);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$iteration_id", iterationId);
                    AddParameter(command, "$ordinal", index + 1);
                    AddParameter(command, "$text", context.Observations[index]);
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Saves an ordered target set for one refinement input scope.
        /// </summary>
        private static void PersistReviewRefinementTargets(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string scope,
            IReadOnlyList<string> targets)
        {
            for (var index = 0; index < targets.Count; index++) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO review_refinement_targets (transform_id, iteration_id, scope, ordinal, target_id)
                    VALUES ($transform_id, $iteration_id, $scope, $ordinal, $target_id);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$iteration_id", iterationId);
                AddParameter(command, "$scope", scope);
                AddParameter(command, "$ordinal", index + 1);
                AddParameter(command, "$target_id", targets[index]);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Replaces the retained snapshot inside the queue-start transaction.
        /// </summary>
        private static void PersistPublishedReviewSnapshot(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformReviewPublishedSnapshot snapshot)
        {
            if (snapshot is null) {
                return;
            }
            ValidatePublishedReviewSnapshot(transform, snapshot);
            using (var delete = connection.CreateCommand()) {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM transform_review_published_indexes
                    WHERE transform_id = $transform_id;
                    """;
                AddParameter(delete, "$transform_id", transform.Id);
                delete.ExecuteNonQuery();
            }
            InsertPublishedReviewMetadata(connection, transaction, transform.Id, snapshot);
            var orderedGroups = OrderPublishedReviewGroups(snapshot.Index);
            InsertPublishedReviewGroups(connection, transaction, transform.Id, orderedGroups);
            var changeOwners = CreatePublishedReviewOwners(
                orderedGroups.Select(item => (item.Group.Key, item.Group.ChangeKeys)),
                snapshot.Index.Changes.Keys,
                "change");
            InsertPublishedReviewChanges(
                connection,
                transaction,
                transform.Id,
                snapshot.Index,
                changeOwners);
            var locationOwners = CreatePublishedReviewOwners(
                snapshot.Index.Changes.Values.Select(change => (change.Key, change.LocationKeys)),
                snapshot.Index.Locations.Keys,
                "location");
            InsertPublishedReviewLocations(
                connection,
                transaction,
                transform.Id,
                snapshot.Index,
                locationOwners);
            InsertPublishedReviewIssues(connection, transaction, transform.Id, snapshot.Index);
            InsertPublishedReviewPatterns(connection, transaction, transform.Id, snapshot.Index);
            InsertPublishedReviewRegions(connection, transaction, transform.Id, snapshot.Index);
            InsertPublishedReviewFindings(connection, transaction, transform.Id, snapshot.Findings);
            InsertPublishedReviewSummary(connection, transaction, transform.Id, snapshot.Summary);
        }

        /// <summary>
        /// Loads the normalized compact review index.
        /// </summary>
        private static TransformReviewIndex LoadPublishedReviewIndex(
            SqliteConnection connection,
            Transform transform,
            PublishedReviewMetadata metadata)
        {
            var groupRows = LoadPublishedReviewGroups(connection, transform.Id);
            var changeRows = LoadPublishedReviewChanges(connection, transform.Id);
            var locations = LoadPublishedReviewLocations(connection, transform.Id, changeRows);
            var issues = LoadPublishedReviewIssues(connection, transform.Id, changeRows);
            var patterns = LoadPublishedReviewPatterns(connection, transform.Id, changeRows);
            var regions = LoadPublishedReviewRegions(connection, transform.Id, changeRows);
            var changes = changeRows.ToDictionary(
                row => row.Change.Key,
                row => row.Change with {
                    LocationKeys = row.LocationKeys,
                    IssueKeys = row.IssueKeys,
                    PatternKeys = row.PatternKeys,
                    RegionKeys = row.RegionKeys
                },
                StringComparer.Ordinal);
            var childKeysByParent = groupRows
                .Where(row => row.Group.ParentKey is not null)
                .GroupBy(row => row.Group.ParentKey, StringComparer.Ordinal)
                .ToDictionary(
                    rows => rows.Key,
                    rows => (IReadOnlyList<string>)[.. rows
                        .OrderBy(row => row.Ordinal)
                        .Select(row => row.Group.Key)],
                    StringComparer.Ordinal);
            var changeKeysByGroup = changeRows
                .GroupBy(row => row.GroupKey, StringComparer.Ordinal)
                .ToDictionary(
                    rows => rows.Key,
                    rows => (IReadOnlyList<string>)[.. rows
                        .OrderBy(row => row.Ordinal)
                        .Select(row => row.Change.Key)],
                    StringComparer.Ordinal);
            var groups = groupRows.ToDictionary(
                row => row.Group.Key,
                row => row.Group with {
                    ChildGroupKeys = childKeysByParent.GetValueOrDefault(row.Group.Key) ?? [],
                    ChangeKeys = changeKeysByGroup.GetValueOrDefault(row.Group.Key) ?? []
                },
                StringComparer.Ordinal);
            return new TransformReviewIndex {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = metadata.LastEventSequence,
                SourceIterationId = metadata.SourceIterationId,
                DecisionsEnabled = false,
                ReviewRevision = metadata.ReviewRevision,
                Status = metadata.Status,
                Reason = metadata.Reason,
                RootGroupKeys = [.. groupRows
                    .Where(row => row.Group.ParentKey is null)
                    .OrderBy(row => row.Ordinal)
                    .Select(row => row.Group.Key)],
                Groups = groups,
                Changes = changes,
                Locations = locations,
                Issues = issues,
                Patterns = patterns,
                Regions = regions,
                DiffSummary = new TransformReviewDiffSummary {
                    ChangedFileCount = metadata.ChangedFileCount,
                    AddedLineCount = metadata.AddedLineCount,
                    DeletedLineCount = metadata.DeletedLineCount
                },
                ChangeCount = metadata.ChangeCount,
                EditCount = metadata.EditCount,
                FileCount = metadata.FileCount
            };
        }

        /// <summary>
        /// Validates one snapshot before replacing durable state.
        /// </summary>
        private static void ValidatePublishedReviewSnapshot(
            Transform transform,
            TransformReviewPublishedSnapshot snapshot)
        {
            var index = snapshot.Index
                ?? throw new ArgumentException("Published review snapshot requires an index.", nameof(snapshot));
            var findings = snapshot.Findings
                ?? throw new ArgumentException("Published review snapshot requires findings.", nameof(snapshot));
            if (index.SourceIterationId is not long sourceIterationId || sourceIterationId <= 0) {
                throw new ArgumentException("Published review snapshot requires a completed source iteration.", nameof(snapshot));
            }
            if (!string.Equals(index.TransformId, transform.Id, StringComparison.Ordinal)
                || !string.Equals(findings.TransformId, transform.Id, StringComparison.Ordinal)) {
                throw new ArgumentException("Published review snapshot belongs to another transform.", nameof(snapshot));
            }
            if (findings.SourceIterationId is long findingsIterationId
                && findingsIterationId != sourceIterationId) {
                throw new ArgumentException("Published review index and findings represent different iterations.", nameof(snapshot));
            }
            if (snapshot.Summary is not null
                && !TransformService.TransformReviewSummaryMatchesRevisions(
                    snapshot.Summary,
                    sourceIterationId,
                    index.ReviewRevision,
                    findings.FindingsRevision)) {
                throw new ArgumentException("Published review summary does not match its index and findings.", nameof(snapshot));
            }
            if (index.DiffsHydrated || index.Locations.Values.Any(location => location.Diff is not null)) {
                throw new ArgumentException("Published review snapshots must remain compact.", nameof(snapshot));
            }
        }

        /// <summary>
        /// Inserts the published snapshot root row.
        /// </summary>
        private static void InsertPublishedReviewMetadata(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewPublishedSnapshot snapshot)
        {
            var index = snapshot.Index;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transform_review_published_indexes (
                    transform_id, source_iteration_id, review_revision, findings_revision,
                    last_event_sequence, review_status, reason,
                    changed_file_count, added_line_count, deleted_line_count,
                    change_count, edit_count, file_count, published_at)
                VALUES (
                    $transform_id, $source_iteration_id, $review_revision, $findings_revision,
                    $last_event_sequence, $review_status, $reason,
                    $changed_file_count, $added_line_count, $deleted_line_count,
                    $change_count, $edit_count, $file_count, $published_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$source_iteration_id", index.SourceIterationId);
            AddParameter(command, "$review_revision", index.ReviewRevision);
            AddParameter(command, "$findings_revision", snapshot.Findings.FindingsRevision);
            AddParameter(command, "$last_event_sequence", index.LastEventSequence);
            AddParameter(command, "$review_status", index.Status);
            AddParameter(command, "$reason", index.Reason);
            AddParameter(command, "$changed_file_count", index.DiffSummary.ChangedFileCount);
            AddParameter(command, "$added_line_count", index.DiffSummary.AddedLineCount);
            AddParameter(command, "$deleted_line_count", index.DiffSummary.DeletedLineCount);
            AddParameter(command, "$change_count", index.ChangeCount);
            AddParameter(command, "$edit_count", index.EditCount);
            AddParameter(command, "$file_count", index.FileCount);
            AddParameter(command, "$published_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Returns groups in parent-before-child order with stable sibling ordinals.
        /// </summary>
        private static IReadOnlyList<PublishedReviewGroupRow> OrderPublishedReviewGroups(
            TransformReviewIndex index)
        {
            var rows = new List<PublishedReviewGroupRow>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            void Visit(string key, string parentKey, int ordinal)
            {
                if (!index.Groups.TryGetValue(key, out var group)) {
                    throw new InvalidOperationException($"Published review group `{key}` was not found.");
                }
                if (!visited.Add(key)) {
                    throw new InvalidOperationException($"Published review group `{key}` appears more than once.");
                }
                if (!string.Equals(group.ParentKey, parentKey, StringComparison.Ordinal)) {
                    throw new InvalidOperationException($"Published review group `{key}` has an inconsistent parent.");
                }
                rows.Add(new PublishedReviewGroupRow(group, ordinal));
                for (int childIndex = 0; childIndex < group.ChildGroupKeys.Count; childIndex++) {
                    Visit(group.ChildGroupKeys[childIndex], group.Key, childIndex + 1);
                }
            }
            for (int rootIndex = 0; rootIndex < index.RootGroupKeys.Count; rootIndex++) {
                Visit(index.RootGroupKeys[rootIndex], parentKey: null, rootIndex + 1);
            }
            if (visited.Count != index.Groups.Count) {
                throw new InvalidOperationException("Published review contains unreachable groups.");
            }
            return rows;
        }

        /// <summary>
        /// Resolves every child key to exactly one ordered owner.
        /// </summary>
        private static IReadOnlyDictionary<string, PublishedReviewOwner> CreatePublishedReviewOwners(
            IEnumerable<(string OwnerKey, IReadOnlyList<string> ChildKeys)> owners,
            IEnumerable<string> expectedKeys,
            string childKind)
        {
            var result = new Dictionary<string, PublishedReviewOwner>(StringComparer.Ordinal);
            foreach (var (ownerKey, childKeys) in owners) {
                for (int index = 0; index < childKeys.Count; index++) {
                    if (!result.TryAdd(childKeys[index], new PublishedReviewOwner(ownerKey, index + 1))) {
                        throw new InvalidOperationException(
                            $"Published review {childKind} `{childKeys[index]}` has multiple owners.");
                    }
                }
            }
            var expected = expectedKeys.ToHashSet(StringComparer.Ordinal);
            if (!expected.SetEquals(result.Keys)) {
                throw new InvalidOperationException(
                    $"Published review {childKind} ownership is incomplete.");
            }
            return result;
        }

        /// <summary>
        /// Inserts ordered review groups.
        /// </summary>
        private static void InsertPublishedReviewGroups(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<PublishedReviewGroupRow> rows)
        {
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_groups (
                    transform_id, group_key, parent_group_key, sibling_ordinal,
                    group_id, label, description, kind,
                    edit_count, file_count, location_count,
                    added_line_count, deleted_line_count, next_action)
                VALUES (
                    $transform_id, $group_key, $parent_group_key, $sibling_ordinal,
                    $group_id, $label, $description, $kind,
                    $edit_count, $file_count, $location_count,
                    $added_line_count, $deleted_line_count, $next_action);
                """,
                "$transform_id", "$group_key", "$parent_group_key", "$sibling_ordinal",
                "$group_id", "$label", "$description", "$kind",
                "$edit_count", "$file_count", "$location_count",
                "$added_line_count", "$deleted_line_count", "$next_action");
            foreach (var row in rows) {
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, row.Group.Key);
                SetPublishedReviewParameter(command, 2, row.Group.ParentKey);
                SetPublishedReviewParameter(command, 3, row.Ordinal);
                SetPublishedReviewParameter(command, 4, row.Group.GroupId);
                SetPublishedReviewParameter(command, 5, row.Group.Label);
                SetPublishedReviewParameter(command, 6, row.Group.Description);
                SetPublishedReviewParameter(command, 7, row.Group.Kind);
                SetPublishedReviewParameter(command, 8, row.Group.EditCount);
                SetPublishedReviewParameter(command, 9, row.Group.FileCount);
                SetPublishedReviewParameter(command, 10, row.Group.LocationCount);
                SetPublishedReviewParameter(command, 11, row.Group.AddedLineCount);
                SetPublishedReviewParameter(command, 12, row.Group.DeletedLineCount);
                SetPublishedReviewParameter(command, 13, row.Group.NextAction);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts ordered review changes.
        /// </summary>
        private static void InsertPublishedReviewChanges(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewIndex index,
            IReadOnlyDictionary<string, PublishedReviewOwner> owners)
        {
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_changes (
                    transform_id, change_key, group_key, group_ordinal,
                    edit_group_id, shape_name, removed, added,
                    label, rationale, is_unclassified, next_action)
                VALUES (
                    $transform_id, $change_key, $group_key, $group_ordinal,
                    $edit_group_id, $shape_name, $removed, $added,
                    $label, $rationale, $is_unclassified, $next_action);
                """,
                "$transform_id", "$change_key", "$group_key", "$group_ordinal",
                "$edit_group_id", "$shape_name", "$removed", "$added",
                "$label", "$rationale", "$is_unclassified", "$next_action");
            foreach (var change in index.Changes.Values.OrderBy(change => change.Key, StringComparer.Ordinal)) {
                var owner = owners[change.Key];
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, change.Key);
                SetPublishedReviewParameter(command, 2, owner.OwnerKey);
                SetPublishedReviewParameter(command, 3, owner.Ordinal);
                SetPublishedReviewParameter(command, 4, change.EditGroupId);
                SetPublishedReviewParameter(command, 5, change.ShapeName);
                SetPublishedReviewParameter(command, 6, change.Removed);
                SetPublishedReviewParameter(command, 7, change.Added);
                SetPublishedReviewParameter(command, 8, change.Label);
                SetPublishedReviewParameter(command, 9, change.Rationale);
                SetPublishedReviewParameter(command, 10, change.IsUnclassified ? 1 : 0);
                SetPublishedReviewParameter(command, 11, change.NextAction);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts ordered compact review locations.
        /// </summary>
        private static void InsertPublishedReviewLocations(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewIndex index,
            IReadOnlyDictionary<string, PublishedReviewOwner> owners)
        {
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_locations (
                    transform_id, location_key, change_key, change_ordinal,
                    edit_group_id, target_id, edit_key, file_path,
                    hunk_index, old_start, old_count, new_start, new_count, next_action)
                VALUES (
                    $transform_id, $location_key, $change_key, $change_ordinal,
                    $edit_group_id, $target_id, $edit_key, $file_path,
                    $hunk_index, $old_start, $old_count, $new_start, $new_count, $next_action);
                """,
                "$transform_id", "$location_key", "$change_key", "$change_ordinal",
                "$edit_group_id", "$target_id", "$edit_key", "$file_path",
                "$hunk_index", "$old_start", "$old_count", "$new_start", "$new_count", "$next_action");
            foreach (var location in index.Locations.Values.OrderBy(location => location.Key, StringComparer.Ordinal)) {
                var owner = owners[location.Key];
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, location.Key);
                SetPublishedReviewParameter(command, 2, owner.OwnerKey);
                SetPublishedReviewParameter(command, 3, owner.Ordinal);
                SetPublishedReviewParameter(command, 4, location.EditGroupId);
                SetPublishedReviewParameter(command, 5, location.TargetId);
                SetPublishedReviewParameter(command, 6, location.EditKey);
                SetPublishedReviewParameter(command, 7, location.File);
                SetPublishedReviewParameter(command, 8, location.HunkIndex);
                SetPublishedReviewParameter(command, 9, location.OldStart);
                SetPublishedReviewParameter(command, 10, location.OldCount);
                SetPublishedReviewParameter(command, 11, location.NewStart);
                SetPublishedReviewParameter(command, 12, location.NewCount);
                SetPublishedReviewParameter(command, 13, location.NextAction);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts compact issue evidence.
        /// </summary>
        private static void InsertPublishedReviewIssues(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewIndex index)
        {
            var owners = CreatePublishedReviewOwners(
                index.Changes.Values.Select(change => (change.Key, change.IssueKeys)),
                index.Issues.Keys,
                "issue");
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_issues (
                    transform_id, issue_key, change_key, change_ordinal,
                    location_key, target_id, evidence_count, issue_id, code, status)
                VALUES (
                    $transform_id, $issue_key, $change_key, $change_ordinal,
                    $location_key, $target_id, $evidence_count, $issue_id, $code, $status);
                """,
                "$transform_id", "$issue_key", "$change_key", "$change_ordinal",
                "$location_key", "$target_id", "$evidence_count", "$issue_id", "$code", "$status");
            foreach (var pair in index.Issues.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
                var owner = owners[pair.Key];
                var issue = pair.Value;
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, pair.Key);
                SetPublishedReviewParameter(command, 2, owner.OwnerKey);
                SetPublishedReviewParameter(command, 3, owner.Ordinal);
                SetPublishedReviewParameter(command, 4, issue.LocationKey);
                SetPublishedReviewParameter(command, 5, issue.TargetId);
                SetPublishedReviewParameter(command, 6, issue.Count);
                SetPublishedReviewParameter(command, 7, issue.IssueId);
                SetPublishedReviewParameter(command, 8, issue.Code);
                SetPublishedReviewParameter(command, 9, issue.Status);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts compact pattern evidence.
        /// </summary>
        private static void InsertPublishedReviewPatterns(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewIndex index)
        {
            var owners = CreatePublishedReviewOwners(
                index.Changes.Values.Select(change => (change.Key, change.PatternKeys)),
                index.Patterns.Keys,
                "pattern");
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_patterns (
                    transform_id, pattern_key, change_key, change_ordinal,
                    location_key, target_id, evidence_count,
                    pattern_id, title, description, role, status)
                VALUES (
                    $transform_id, $pattern_key, $change_key, $change_ordinal,
                    $location_key, $target_id, $evidence_count,
                    $pattern_id, $title, $description, $role, $status);
                """,
                "$transform_id", "$pattern_key", "$change_key", "$change_ordinal",
                "$location_key", "$target_id", "$evidence_count",
                "$pattern_id", "$title", "$description", "$role", "$status");
            foreach (var pair in index.Patterns.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
                var owner = owners[pair.Key];
                var pattern = pair.Value;
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, pair.Key);
                SetPublishedReviewParameter(command, 2, owner.OwnerKey);
                SetPublishedReviewParameter(command, 3, owner.Ordinal);
                SetPublishedReviewParameter(command, 4, pattern.LocationKey);
                SetPublishedReviewParameter(command, 5, pattern.TargetId);
                SetPublishedReviewParameter(command, 6, pattern.Count);
                SetPublishedReviewParameter(command, 7, pattern.PatternId);
                SetPublishedReviewParameter(command, 8, pattern.Title);
                SetPublishedReviewParameter(command, 9, pattern.Description);
                SetPublishedReviewParameter(command, 10, pattern.Role);
                SetPublishedReviewParameter(command, 11, pattern.Status);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts compact edit-region evidence.
        /// </summary>
        private static void InsertPublishedReviewRegions(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewIndex index)
        {
            var owners = CreatePublishedReviewOwners(
                index.Changes.Values.Select(change => (change.Key, change.RegionKeys)),
                index.Regions.Keys,
                "region");
            using var command = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_regions (
                    transform_id, region_key, change_key, change_ordinal,
                    location_key, hunk_index, added_line_count, deleted_line_count)
                VALUES (
                    $transform_id, $region_key, $change_key, $change_ordinal,
                    $location_key, $hunk_index, $added_line_count, $deleted_line_count);
                """,
                "$transform_id", "$region_key", "$change_key", "$change_ordinal",
                "$location_key", "$hunk_index", "$added_line_count", "$deleted_line_count");
            foreach (var pair in index.Regions.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
                var owner = owners[pair.Key];
                var region = pair.Value;
                SetPublishedReviewParameter(command, 0, transformId);
                SetPublishedReviewParameter(command, 1, pair.Key);
                SetPublishedReviewParameter(command, 2, owner.OwnerKey);
                SetPublishedReviewParameter(command, 3, owner.Ordinal);
                SetPublishedReviewParameter(command, 4, region.LocationKey);
                SetPublishedReviewParameter(command, 5, region.HunkIndex);
                SetPublishedReviewParameter(command, 6, region.AddedLineCount);
                SetPublishedReviewParameter(command, 7, region.DeletedLineCount);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts normalized validation findings and their target buckets.
        /// </summary>
        private static void InsertPublishedReviewFindings(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewFindingTree findings)
        {
            using var validationCommand = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_validations (
                    transform_id, validation_scope_key, ordinal, validation_id,
                    description, failed_target_count, missing_target_count,
                    direct_status, direct_exit_code, direct_search_text)
                VALUES (
                    $transform_id, $validation_scope_key, $ordinal, $validation_id,
                    $description, $failed_target_count, $missing_target_count,
                    $direct_status, $direct_exit_code, $direct_search_text);
                """,
                "$transform_id", "$validation_scope_key", "$ordinal", "$validation_id",
                "$description", "$failed_target_count", "$missing_target_count",
                "$direct_status", "$direct_exit_code", "$direct_search_text");
            using var groupCommand = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_validation_groups (
                    transform_id, group_scope_key, validation_scope_key, ordinal,
                    label, description, status, exit_code,
                    target_count, failed_target_count, missing_target_count, search_text)
                VALUES (
                    $transform_id, $group_scope_key, $validation_scope_key, $ordinal,
                    $label, $description, $status, $exit_code,
                    $target_count, $failed_target_count, $missing_target_count, $search_text);
                """,
                "$transform_id", "$group_scope_key", "$validation_scope_key", "$ordinal",
                "$label", "$description", "$status", "$exit_code",
                "$target_count", "$failed_target_count", "$missing_target_count", "$search_text");
            using var targetCommand = CreatePublishedReviewInsertCommand(
                connection,
                transaction,
                """
                INSERT INTO transform_review_published_validation_targets (
                    transform_id, validation_scope_key, target_id, ordinal,
                    group_scope_key, scope_key, status,
                    contract_command, executed_command, exit_code,
                    output_path, output_unavailable, content_revision)
                VALUES (
                    $transform_id, $validation_scope_key, $target_id, $ordinal,
                    $group_scope_key, $scope_key, $status,
                    $contract_command, $executed_command, $exit_code,
                    $output_path, $output_unavailable, $content_revision);
                """,
                "$transform_id", "$validation_scope_key", "$target_id", "$ordinal",
                "$group_scope_key", "$scope_key", "$status",
                "$contract_command", "$executed_command", "$exit_code",
                "$output_path", "$output_unavailable", "$content_revision");
            for (int validationIndex = 0; validationIndex < findings.Validations.Count; validationIndex++) {
                var validation = findings.Validations[validationIndex];
                SetPublishedReviewParameter(validationCommand, 0, transformId);
                SetPublishedReviewParameter(validationCommand, 1, validation.ScopeKey);
                SetPublishedReviewParameter(validationCommand, 2, validationIndex + 1);
                SetPublishedReviewParameter(validationCommand, 3, validation.ValidationId);
                SetPublishedReviewParameter(validationCommand, 4, validation.Description);
                SetPublishedReviewParameter(validationCommand, 5, validation.FailedTargetCount);
                SetPublishedReviewParameter(validationCommand, 6, validation.MissingTargetCount);
                SetPublishedReviewParameter(validationCommand, 7, validation.DirectStatus);
                SetPublishedReviewParameter(validationCommand, 8, validation.DirectExitCode);
                SetPublishedReviewParameter(validationCommand, 9, validation.DirectSearchText);
                validationCommand.ExecuteNonQuery();
                var targetGroups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int groupIndex = 0; groupIndex < validation.Groups.Count; groupIndex++) {
                    var group = validation.Groups[groupIndex];
                    SetPublishedReviewParameter(groupCommand, 0, transformId);
                    SetPublishedReviewParameter(groupCommand, 1, group.ScopeKey);
                    SetPublishedReviewParameter(groupCommand, 2, validation.ScopeKey);
                    SetPublishedReviewParameter(groupCommand, 3, groupIndex + 1);
                    SetPublishedReviewParameter(groupCommand, 4, group.Label);
                    SetPublishedReviewParameter(groupCommand, 5, group.Description);
                    SetPublishedReviewParameter(groupCommand, 6, group.Status);
                    SetPublishedReviewParameter(groupCommand, 7, group.ExitCode);
                    SetPublishedReviewParameter(groupCommand, 8, group.TargetCount);
                    SetPublishedReviewParameter(groupCommand, 9, group.FailedTargetCount);
                    SetPublishedReviewParameter(groupCommand, 10, group.MissingTargetCount);
                    SetPublishedReviewParameter(groupCommand, 11, group.SearchText);
                    groupCommand.ExecuteNonQuery();
                    foreach (var targetId in group.TargetIds) {
                        if (!targetGroups.TryAdd(targetId, group.ScopeKey)) {
                            throw new InvalidOperationException(
                                $"Published review validation target `{targetId}` belongs to multiple groups.");
                        }
                    }
                }
                for (int targetIndex = 0; targetIndex < validation.Targets.Count; targetIndex++) {
                    var target = validation.Targets[targetIndex];
                    targetGroups.TryGetValue(target.TargetId, out var groupScopeKey);
                    SetPublishedReviewParameter(targetCommand, 0, transformId);
                    SetPublishedReviewParameter(targetCommand, 1, validation.ScopeKey);
                    SetPublishedReviewParameter(targetCommand, 2, target.TargetId);
                    SetPublishedReviewParameter(targetCommand, 3, targetIndex + 1);
                    SetPublishedReviewParameter(targetCommand, 4, groupScopeKey);
                    SetPublishedReviewParameter(targetCommand, 5, target.ScopeKey);
                    SetPublishedReviewParameter(targetCommand, 6, target.Status);
                    SetPublishedReviewParameter(targetCommand, 7, target.ContractCommand);
                    SetPublishedReviewParameter(targetCommand, 8, target.ExecutedCommand);
                    SetPublishedReviewParameter(targetCommand, 9, target.ExitCode);
                    SetPublishedReviewParameter(targetCommand, 10, target.OutputPath);
                    SetPublishedReviewParameter(targetCommand, 11, target.OutputUnavailable ? 1 : 0);
                    SetPublishedReviewParameter(targetCommand, 12, target.ContentRevision);
                    targetCommand.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Inserts the optional generated summary and its normalized, deduplicated scope links.
        /// </summary>
        private static void InsertPublishedReviewSummary(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformReviewSummary summary)
        {
            if (summary is null) {
                return;
            }
            InsertReviewSummaryRows(connection, transaction, transformId, summary, PublishedReviewSummaryTables);
        }

        /// <summary>
        /// Loads the optional generated summary associated with the published Review.
        /// </summary>
        private static TransformReviewSummary LoadPublishedReviewSummary(
            SqliteConnection connection,
            string transformId) =>
            LoadReviewSummary(connection, transaction: null, transformId, PublishedReviewSummaryTables);

        /// <summary>
        /// Loads published snapshot metadata.
        /// </summary>
        private static PublishedReviewMetadata LoadPublishedReviewMetadata(
            SqliteConnection connection,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT source_iteration_id, review_revision, findings_revision,
                    last_event_sequence, review_status, reason,
                    changed_file_count, added_line_count, deleted_line_count,
                    change_count, edit_count, file_count
                FROM transform_review_published_indexes
                WHERE transform_id = $transform_id
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new PublishedReviewMetadata(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7),
                    reader.GetInt32(8),
                    reader.GetInt32(9),
                    reader.GetInt32(10),
                    reader.GetInt32(11))
                : null;
        }

        /// <summary>
        /// Loads normalized review groups.
        /// </summary>
        private static IReadOnlyList<PublishedReviewGroupRow> LoadPublishedReviewGroups(
            SqliteConnection connection,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT group_key, parent_group_key, sibling_ordinal,
                    group_id, label, description, kind,
                    edit_count, file_count, location_count,
                    added_line_count, deleted_line_count, next_action
                FROM transform_review_published_groups
                WHERE transform_id = $transform_id
                ORDER BY parent_group_key, sibling_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var rows = new List<PublishedReviewGroupRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new PublishedReviewGroupRow(
                    new TransformReviewGroup {
                        Key = reader.GetString(0),
                        ParentKey = reader.IsDBNull(1) ? null : reader.GetString(1),
                        GroupId = reader.GetString(3),
                        Label = reader.GetString(4),
                        Description = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Kind = reader.GetString(6),
                        EditCount = reader.GetInt32(7),
                        FileCount = reader.GetInt32(8),
                        LocationCount = reader.GetInt32(9),
                        AddedLineCount = reader.GetInt32(10),
                        DeletedLineCount = reader.GetInt32(11),
                        NextAction = reader.GetString(12)
                    },
                    reader.GetInt32(2)));
            }
            return rows;
        }

        /// <summary>
        /// Loads normalized review changes and their ordered child keys.
        /// </summary>
        private static IReadOnlyList<PublishedReviewChangeRow> LoadPublishedReviewChanges(
            SqliteConnection connection,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT change_key, group_key, group_ordinal,
                    edit_group_id, shape_name, removed, added,
                    label, rationale, is_unclassified, next_action
                FROM transform_review_published_changes
                WHERE transform_id = $transform_id
                ORDER BY group_key, group_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var rows = new List<PublishedReviewChangeRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new PublishedReviewChangeRow(
                    new TransformReviewChange {
                        Key = reader.GetString(0),
                        EditGroupId = reader.GetString(3),
                        ShapeName = reader.GetString(4),
                        Removed = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Added = reader.IsDBNull(6) ? null : reader.GetString(6),
                        Label = reader.GetString(7),
                        Rationale = reader.IsDBNull(8) ? null : reader.GetString(8),
                        IsUnclassified = reader.GetInt32(9) != 0,
                        NextAction = reader.GetString(10)
                    },
                    reader.GetString(1),
                    reader.GetInt32(2)));
            }
            return rows;
        }

        /// <summary>
        /// Loads compact locations and attaches their ordered keys to changes.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformReviewLocation> LoadPublishedReviewLocations(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<PublishedReviewChangeRow> changes)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT location_key, change_key, change_ordinal,
                    edit_group_id, target_id, edit_key, file_path,
                    hunk_index, old_start, old_count, new_start, new_count, next_action
                FROM transform_review_published_locations
                WHERE transform_id = $transform_id
                ORDER BY change_key, change_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var locations = new Dictionary<string, TransformReviewLocation>(StringComparer.Ordinal);
            var keys = changes.ToDictionary(
                row => row.Change.Key,
                _ => new List<string>(),
                StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = reader.GetString(0);
                var changeKey = reader.GetString(1);
                keys[changeKey].Add(key);
                locations.Add(key, new TransformReviewLocation {
                    Key = key,
                    EditGroupId = reader.GetString(3),
                    TargetId = reader.GetString(4),
                    EditKey = reader.GetString(5),
                    File = reader.GetString(6),
                    HunkIndex = reader.GetInt32(7),
                    OldStart = reader.GetInt32(8),
                    OldCount = reader.GetInt32(9),
                    NewStart = reader.GetInt32(10),
                    NewCount = reader.GetInt32(11),
                    NextAction = reader.GetString(12)
                });
            }
            foreach (var change in changes) change.LocationKeys.AddRange(keys[change.Change.Key]);
            return locations;
        }

        /// <summary>
        /// Loads compact issue evidence.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformReviewIssueSummary> LoadPublishedReviewIssues(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<PublishedReviewChangeRow> changes)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT issue_key, change_key, location_key, target_id,
                    evidence_count, issue_id, code, status
                FROM transform_review_published_issues
                WHERE transform_id = $transform_id
                ORDER BY change_key, change_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var result = new Dictionary<string, TransformReviewIssueSummary>(StringComparer.Ordinal);
            var keys = changes.ToDictionary(row => row.Change.Key, _ => new List<string>(), StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = reader.GetString(0);
                keys[reader.GetString(1)].Add(key);
                result.Add(key, new TransformReviewIssueSummary {
                    LocationKey = reader.GetString(2),
                    TargetId = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Count = reader.GetInt32(4),
                    IssueId = reader.GetString(5),
                    Code = reader.IsDBNull(6) ? null : reader.GetString(6),
                    Status = reader.GetString(7)
                });
            }
            foreach (var change in changes) change.IssueKeys.AddRange(keys[change.Change.Key]);
            return result;
        }

        /// <summary>
        /// Loads compact pattern evidence.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformReviewPatternSummary> LoadPublishedReviewPatterns(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<PublishedReviewChangeRow> changes)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT pattern_key, change_key, location_key, target_id,
                    evidence_count, pattern_id, title, description, role, status
                FROM transform_review_published_patterns
                WHERE transform_id = $transform_id
                ORDER BY change_key, change_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var result = new Dictionary<string, TransformReviewPatternSummary>(StringComparer.Ordinal);
            var keys = changes.ToDictionary(row => row.Change.Key, _ => new List<string>(), StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = reader.GetString(0);
                keys[reader.GetString(1)].Add(key);
                result.Add(key, new TransformReviewPatternSummary {
                    LocationKey = reader.GetString(2),
                    TargetId = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Count = reader.GetInt32(4),
                    PatternId = reader.GetString(5),
                    Title = reader.IsDBNull(6) ? null : reader.GetString(6),
                    Description = reader.IsDBNull(7) ? null : reader.GetString(7),
                    Role = reader.GetString(8),
                    Status = reader.GetString(9)
                });
            }
            foreach (var change in changes) change.PatternKeys.AddRange(keys[change.Change.Key]);
            return result;
        }

        /// <summary>
        /// Loads compact edit-region evidence.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformReviewRegionFact> LoadPublishedReviewRegions(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<PublishedReviewChangeRow> changes)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT region_key, change_key, location_key,
                    hunk_index, added_line_count, deleted_line_count
                FROM transform_review_published_regions
                WHERE transform_id = $transform_id
                ORDER BY change_key, change_ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var result = new Dictionary<string, TransformReviewRegionFact>(StringComparer.Ordinal);
            var keys = changes.ToDictionary(row => row.Change.Key, _ => new List<string>(), StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = reader.GetString(0);
                keys[reader.GetString(1)].Add(key);
                result.Add(key, new TransformReviewRegionFact {
                    LocationKey = reader.GetString(2),
                    HunkIndex = reader.GetInt32(3),
                    AddedLineCount = reader.GetInt32(4),
                    DeletedLineCount = reader.GetInt32(5)
                });
            }
            foreach (var change in changes) change.RegionKeys.AddRange(keys[change.Change.Key]);
            return result;
        }

        /// <summary>
        /// Loads normalized validation findings.
        /// </summary>
        private static TransformReviewFindingTree LoadPublishedReviewFindings(
            SqliteConnection connection,
            Transform transform,
            PublishedReviewMetadata metadata)
        {
            var groups = LoadPublishedReviewValidationGroups(connection, transform.Id);
            var targets = LoadPublishedReviewValidationTargets(connection, transform.Id);
            var groupsByValidation = groups
                .GroupBy(group => group.ValidationScopeKey, StringComparer.Ordinal)
                .ToDictionary(
                    rows => rows.Key,
                    rows => rows.OrderBy(row => row.Ordinal).ToList(),
                    StringComparer.Ordinal);
            var targetsByValidation = targets
                .GroupBy(target => target.ValidationScopeKey, StringComparer.Ordinal)
                .ToDictionary(
                    rows => rows.Key,
                    rows => rows.OrderBy(row => row.Ordinal).ToList(),
                    StringComparer.Ordinal);
            var targetsByGroup = targets
                .Where(target => target.GroupScopeKey is not null)
                .GroupBy(target => target.GroupScopeKey, StringComparer.Ordinal)
                .ToDictionary(
                    rows => rows.Key,
                    rows => rows.OrderBy(row => row.Ordinal).ToList(),
                    StringComparer.Ordinal);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT validation_scope_key, validation_id, description,
                    failed_target_count, missing_target_count,
                    direct_status, direct_exit_code, direct_search_text
                FROM transform_review_published_validations
                WHERE transform_id = $transform_id
                ORDER BY ordinal;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            var validations = new List<TransformReviewValidationFinding>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var scopeKey = reader.GetString(0);
                var validationTargets = (targetsByValidation.GetValueOrDefault(scopeKey) ?? [])
                    .Select(target => target.Target)
                    .ToList();
                var validationGroups = (groupsByValidation.GetValueOrDefault(scopeKey) ?? [])
                    .Select(group => group.Group with {
                        TargetIds = [.. (targetsByGroup.GetValueOrDefault(group.Group.ScopeKey) ?? [])
                            .Select(target => target.Target.TargetId)],
                        Targets = [.. (targetsByGroup.GetValueOrDefault(group.Group.ScopeKey) ?? [])
                            .Select(target => target.Target)]
                    })
                    .ToList();
                var directStatus = reader.IsDBNull(5) ? null : reader.GetString(5);
                validations.Add(new TransformReviewValidationFinding(
                    scopeKey,
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    directStatus,
                    reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    directStatus is null
                        ? null
                        : [.. validationTargets.Select(target => target.TargetId)],
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    validationGroups,
                    validationTargets));
            }
            return new TransformReviewFindingTree {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = metadata.LastEventSequence,
                SourceIterationId = metadata.SourceIterationId,
                FindingsRevision = metadata.FindingsRevision,
                Validations = validations
            };
        }

        /// <summary>
        /// Loads normalized validation groups.
        /// </summary>
        private static IReadOnlyList<PublishedReviewValidationGroupRow>
            LoadPublishedReviewValidationGroups(
                SqliteConnection connection,
                string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT group_scope_key, validation_scope_key, ordinal,
                    label, description, status, exit_code,
                    target_count, failed_target_count, missing_target_count, search_text
                FROM transform_review_published_validation_groups
                WHERE transform_id = $transform_id
                ORDER BY validation_scope_key, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var rows = new List<PublishedReviewValidationGroupRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new PublishedReviewValidationGroupRow(
                    new TransformReviewValidationGroup {
                        ScopeKey = reader.GetString(0),
                        ParentScopeKey = reader.GetString(1),
                        Label = reader.GetString(3),
                        Description = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Status = reader.GetString(5),
                        ExitCode = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        TargetCount = reader.GetInt32(7),
                        FailedTargetCount = reader.GetInt32(8),
                        MissingTargetCount = reader.GetInt32(9),
                        SearchText = reader.IsDBNull(10) ? null : reader.GetString(10)
                    },
                    reader.GetString(1),
                    reader.GetInt32(2)));
            }
            return rows;
        }

        /// <summary>
        /// Loads normalized validation targets.
        /// </summary>
        private static IReadOnlyList<PublishedReviewValidationTargetRow>
            LoadPublishedReviewValidationTargets(
                SqliteConnection connection,
                string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT validation_scope_key, ordinal, group_scope_key,
                    target_id, scope_key, status,
                    contract_command, executed_command, exit_code,
                    output_path, output_unavailable, content_revision
                FROM transform_review_published_validation_targets
                WHERE transform_id = $transform_id
                ORDER BY validation_scope_key, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            var rows = new List<PublishedReviewValidationTargetRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new PublishedReviewValidationTargetRow(
                    new TransformReviewValidationFindingTarget {
                        TargetId = reader.GetString(3),
                        ScopeKey = reader.GetString(4),
                        Status = reader.GetString(5),
                        ContractCommand = reader.IsDBNull(6) ? null : reader.GetString(6),
                        ExecutedCommand = reader.IsDBNull(7) ? null : reader.GetString(7),
                        ExitCode = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        OutputPath = reader.IsDBNull(9) ? null : reader.GetString(9),
                        OutputUnavailable = reader.GetInt32(10) != 0,
                        ContentRevision = reader.GetString(11)
                    },
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
            return rows;
        }

        /// <summary>
        /// Creates one prepared statement whose parameter objects are reused for every inserted row.
        /// </summary>
        private static SqliteCommand CreatePublishedReviewInsertCommand(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string commandText,
            params string[] parameterNames)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = commandText;
            foreach (var parameterName in parameterNames) {
                var parameter = command.CreateParameter();
                parameter.ParameterName = parameterName;
                parameter.Value = DBNull.Value;
                command.Parameters.Add(parameter);
            }
            command.Prepare();
            return command;
        }

        /// <summary>
        /// Updates one stable prepared-statement parameter.
        /// </summary>
        private static void SetPublishedReviewParameter(
            SqliteCommand command,
            int index,
            object value) =>
            command.Parameters[index].Value = value ?? DBNull.Value;

        /// <summary>
        /// Root metadata for one normalized published review snapshot.
        /// </summary>
        /// <param name="SourceIterationId">Durable iteration the snapshot was generated from.</param>
        /// <param name="ReviewRevision">Content revision of the published index.</param>
        /// <param name="FindingsRevision">Content revision of the published findings.</param>
        /// <param name="LastEventSequence">Highest event sequence reflected by the snapshot.</param>
        /// <param name="Status">Canonical resolved review status.</param>
        /// <param name="Reason">Optional narrative reason for the status.</param>
        /// <param name="ChangedFileCount">Files touched by the diff summary.</param>
        /// <param name="AddedLineCount">Added lines in the diff summary.</param>
        /// <param name="DeletedLineCount">Deleted lines in the diff summary.</param>
        /// <param name="ChangeCount">Total published changes.</param>
        /// <param name="EditCount">Total published edits.</param>
        /// <param name="FileCount">Total published files.</param>
        private sealed record PublishedReviewMetadata(
            long SourceIterationId,
            string ReviewRevision,
            string FindingsRevision,
            long LastEventSequence,
            string Status,
            string Reason,
            int ChangedFileCount,
            int AddedLineCount,
            int DeletedLineCount,
            int ChangeCount,
            int EditCount,
            int FileCount);

        /// <summary>
        /// Ordered parent ownership for one normalized child row.
        /// </summary>
        /// <param name="OwnerKey">Key of the owning parent row.</param>
        /// <param name="Ordinal">1-based position among the owner's children.</param>
        private sealed record PublishedReviewOwner(string OwnerKey, int Ordinal);

        /// <summary>
        /// Stored review group with its sibling position.
        /// </summary>
        /// <param name="Group">Normalized review group without child keys populated.</param>
        /// <param name="Ordinal">1-based sibling position under its parent.</param>
        private sealed record PublishedReviewGroupRow(
            TransformReviewGroup Group,
            int Ordinal);

        /// <summary>
        /// Stored review change with its owning group position.
        /// </summary>
        /// <param name="Change">Normalized review change without child keys populated.</param>
        /// <param name="GroupKey">Key of the owning review group.</param>
        /// <param name="Ordinal">1-based position within the owning group.</param>
        private sealed record PublishedReviewChangeRow(
            TransformReviewChange Change,
            string GroupKey,
            int Ordinal)
        {
            /// <summary>
            /// Ordered location keys collected while loading.
            /// </summary>
            internal List<string> LocationKeys { get; } = [];

            /// <summary>
            /// Ordered issue keys collected while loading.
            /// </summary>
            internal List<string> IssueKeys { get; } = [];

            /// <summary>
            /// Ordered pattern keys collected while loading.
            /// </summary>
            internal List<string> PatternKeys { get; } = [];

            /// <summary>
            /// Ordered region keys collected while loading.
            /// </summary>
            internal List<string> RegionKeys { get; } = [];
        }

        /// <summary>
        /// Stored validation group with its parent position.
        /// </summary>
        /// <param name="Group">Normalized validation group without target keys populated.</param>
        /// <param name="ValidationScopeKey">Key of the owning validation finding.</param>
        /// <param name="Ordinal">1-based position within the owning validation.</param>
        private sealed record PublishedReviewValidationGroupRow(
            TransformReviewValidationGroup Group,
            string ValidationScopeKey,
            int Ordinal);

        /// <summary>
        /// Stored validation target with its parent positions.
        /// </summary>
        /// <param name="Target">Normalized validation finding target.</param>
        /// <param name="ValidationScopeKey">Key of the owning validation finding.</param>
        /// <param name="Ordinal">1-based position within the owning validation.</param>
        /// <param name="GroupScopeKey">Optional key of the owning validation group.</param>
        private sealed record PublishedReviewValidationTargetRow(
            TransformReviewValidationFindingTarget Target,
            string ValidationScopeKey,
            int Ordinal,
            string GroupScopeKey);
    }
}
