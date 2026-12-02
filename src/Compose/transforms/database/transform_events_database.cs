////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_events_database.cs
//
//  Abstract:
//      Durable transform events, windows, and insight projections.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Compose.Agents;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// Durable transform events, windows, and insight projections.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Reads the latest optional review intent at or before the supplied iteration.
        /// </summary>
        internal (bool Exists, string Description) LoadExistingChangeReviewContext(string transformId, long? iterationId = null)
        {
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT json_extract(attributes_json, '$.goal')
                FROM events
                WHERE transform_id = $transform_id AND kind = $kind
                    AND ($iteration_id IS NULL OR iteration_id <= $iteration_id)
                ORDER BY sequence DESC LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$kind", TransformEventKinds.Review.AnalysisStarted);
            AddParameter(command, "$iteration_id", iterationId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? (true, reader.IsDBNull(0) ? null : reader.GetString(0)) : (false, null);
        }

        /// <summary>
        /// Maximum process-wide filtered event counts retained across database snapshots.
        /// </summary>
        private const int EventCountCacheEntryLimit = 512;

        /// <summary>
        /// Sequence-scoped filtered event counts retained with one weight unit per entry.
        /// </summary>
        private static readonly BoundedWeightedCache<string, EventCountCacheEntry> eventCountCache =
            new(
                budget: () => EventCountCacheEntryLimit,
                equalityComparer: StringComparer.Ordinal,
                keyComparer: StringComparer.Ordinal);

        /// <summary>
        /// One exact filtered event count for a database, sequence, and filter identity.
        /// </summary>
        private sealed record EventCountCacheEntry(long Count);

        /// <summary>
        /// Appends one transform event to the database timeline.
        /// </summary>
        internal TransformEvent AppendEvent(Transform transform, TransformEvent evt)
        {
            return AppendEvent(transform, evt, returnExisting: false).Event;
        }

        /// <summary>
        /// Appends one event unless its stable event id was already persisted.
        /// </summary>
        internal (TransformEvent Event, bool Inserted) AppendEventIfMissing(
            Transform transform,
            TransformEvent evt) =>
            AppendEvent(transform, evt, returnExisting: true);

        /// <summary>
        /// Appends one transform event with optional stable-id deduplication.
        /// </summary>
        private (TransformEvent Event, bool Inserted) AppendEvent(
            Transform transform,
            TransformEvent evt,
            bool returnExisting)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(evt, nameof(evt));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            if (returnExisting
                && LoadEventById(connection, transaction, transform, evt.EventId) is TransformEvent existing) {
                transaction.Commit();
                return (existing, false);
            }
            var nextSequence = QueryNextEventSequence(connection, transaction, transform.Id);
            var persisted = evt with {
                EventId = evt.EventId.TrimToNull() ?? $"evt_{Guid.NewGuid():N}",
                TransformId = transform.Id,
                TransformName = transform.Name,
                Sequence = nextSequence,
                Timestamp = evt.Timestamp == default ? DateTimeOffset.UtcNow : evt.Timestamp.ToUniversalTime(),
                Kind = evt.Kind.Trim(),
                Category = TransformEventTaxonomy.NormalizeCategory(evt.Category, evt.Kind),
                IterationId = evt.IterationId,
                TargetId = evt.TargetId.TrimToNull(),
                QueueItemId = evt.QueueItemId.TrimToNull(),
                AgentId = evt.AgentId.TrimToNull(),
                SessionId = evt.SessionId.TrimToNull(),
                Status = evt.Status.TrimToNull(),
                Decision = evt.Decision.TrimToNull(),
                Summary = NormalizeEventSummary(evt.Summary),
                Reason = evt.Reason.TrimToNull(),
                AttributesJson = evt.AttributesJson.TrimToNull(),
                Content = evt.Content.TrimToNull(),
                ContentTruncated = evt.ContentTruncated
            };
            persisted = InsertEvent(connection, transaction, persisted);
            if (persisted.IterationId is long iterationId) {
                var latestInsightsIterationId = LoadLatestEventInsightsIterationId(
                    connection,
                    transaction,
                    transform.Id);
                if (latestInsightsIterationId is null || iterationId >= latestInsightsIterationId.Value) {
                    var currentInsights = LoadEventInsightSeed(
                        connection,
                        transaction,
                        transform.Id,
                        iterationId);
                    var nextInsights = TransformEventInsightsReducer.Apply(
                        currentInsights,
                        transform.Id,
                        iterationId,
                        [persisted]);
                    if (persisted.Kind is TransformEventKinds.Iteration.Completed or TransformEventKinds.Iteration.Failed
                        or TransformEventKinds.Iteration.Canceled) {
                        nextInsights = nextInsights with {
                            PassCount = CountIterationEventsByKind(
                                connection,
                                transaction,
                                transform.Id,
                                iterationId,
                                TransformEventKinds.Target.Pass.Completed),
                            EventCount = CountIterationEvents(connection, transaction, transform.Id, iterationId),
                            WarningCount = CountIterationEventsBySeverity(connection, transaction, transform.Id, iterationId, "warning"),
                            ErrorCount = CountIterationEventsBySeverity(connection, transaction, transform.Id, iterationId, "error"),
                            ValidationCount = CountIterationEventsByKind(
                                connection,
                                transaction,
                                transform.Id,
                                iterationId,
                                TransformEventKinds.Evidence.Validation.Completed)
                        };
                    }
                    SaveEventInsights(connection, transaction, nextInsights);
                }
            }
            transaction.Commit();
            TransformEventNotifications.Publish(persisted);
            return (persisted, true);
        }

        /// <summary>
        /// Loads one event by stable identity from the caller's transaction.
        /// </summary>
        private static TransformEvent LoadEventById(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            string eventId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT event_id,
                    transform_id,
                    sequence,
                    iteration_id,
                    target_id,
                    queue_item_id,
                    queue_attempt,
                    pass,
                    agent_id,
                    session_id,
                    kind,
                    category,
                    severity,
                    timestamp,
                    status,
                    decision,
                    summary,
                    reason,
                    content,
                    content_truncated,
                    attributes_json
                FROM events
                WHERE transform_id = $transform_id AND event_id = $event_id
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$event_id", eventId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadTransformEvent(reader, transform.Name) : null;
        }

        /// <summary>
        /// Loads persisted transform events ordered by global sequence.
        /// </summary>
        internal IReadOnlyList<TransformEvent> LoadEvents(
            Transform transform,
            long? iterationId = null,
            string targetId = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            var predicates = new List<string> {
                "transform_id = $transform_id"
            };
            AddParameter(command, "$transform_id", transform.Id);
            if (iterationId is not null) {
                predicates.Add("iteration_id = $iteration_id");
                AddParameter(command, "$iteration_id", iterationId.Value);
            }
            if (!string.IsNullOrWhiteSpace(targetId)) {
                predicates.Add("target_id = $target_id COLLATE NOCASE");
                AddParameter(command, "$target_id", targetId.Trim());
            }
            command.CommandText = $$"""
                SELECT event_id,
                    transform_id,
                    sequence,
                    iteration_id,
                    target_id,
                    queue_item_id,
                    queue_attempt,
                    pass,
                    agent_id,
                    session_id,
                    kind,
                    category,
                    severity,
                    timestamp,
                    status,
                    decision,
                    summary,
                    reason,
                    content,
                    content_truncated,
                    attributes_json
                FROM events
                WHERE {{string.Join(" AND ", predicates)}}
                ORDER BY sequence;
                """;
            var events = new List<TransformEvent>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                events.Add(ReadTransformEvent(reader, transform.Name));
            }
            snapshot.Commit();
            return events;
        }

        /// <summary>
        /// Loads a bounded slice of persisted transform events after the supplied sequence.
        /// </summary>
        internal IReadOnlyList<TransformEvent> LoadEventsAfter(
            Transform transform,
            long afterSequence,
            int limit,
            long? iterationId = null,
            string targetId = null)
        {
            return LoadEventWindow(
                transform,
                new TransformEventQuery {
                    AfterSequence = afterSequence,
                    Limit = limit,
                    IterationId = iterationId,
                    TargetId = targetId
                }).Events;
        }

        /// <summary>
        /// Loads the most recent persisted transform events in chronological order.
        /// </summary>
        internal IReadOnlyList<TransformEvent> LoadRecentEvents(
            Transform transform,
            int limit,
            long? iterationId = null,
            string targetId = null)
        {
            return LoadEventWindow(
                transform,
                new TransformEventQuery {
                    Limit = limit,
                    IterationId = iterationId,
                    TargetId = targetId
                }).Events;
        }

        /// <summary>
        /// Loads the highest durable event sequence for a transform id.
        /// </summary>
        internal long LoadLastEventSequence(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            return LoadLastEventSequence(connectionLease.Connection, transformId);
        }

        /// <summary>
        /// Loads the highest durable event sequence through the caller's read snapshot.
        /// </summary>
        private static long LoadLastEventSequence(
            SqliteConnection connection,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MAX(sequence), 0) FROM events WHERE transform_id = $transform_id;";
            AddParameter(command, "$transform_id", transformId);
            return Convert.ToInt64(command.ExecuteScalar() ?? 0);
        }

        /// <summary>
        /// Loads targets whose latest classification event completed successfully.
        /// </summary>
        internal IReadOnlySet<string> LoadClassifiedTargetIds(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT latest.target_id
                FROM events latest
                WHERE latest.transform_id = $transform_id
                    AND latest.target_id IS NOT NULL
                    AND latest.kind = $completed_kind COLLATE NOCASE
                    AND latest.sequence = (
                        SELECT MAX(candidate.sequence)
                        FROM events candidate
                        WHERE candidate.transform_id = latest.transform_id
                            AND candidate.target_id = latest.target_id
                            AND candidate.kind IN ($completed_kind, $failed_kind)
                    );
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$completed_kind", TransformEventKinds.Classification.Mechanical.Completed);
            AddParameter(command, "$failed_kind", TransformEventKinds.Classification.Mechanical.Failed);
            using var reader = command.ExecuteReader();
            var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) {
                targetIds.Add(reader.GetString(0));
            }
            return targetIds;
        }

        /// <summary>
        /// Loads targets classified successfully for their latest file-evidence revision.
        /// </summary>
        internal IReadOnlySet<string> LoadCurrentClassifiedTargetIds(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT latest.target_id,
                    CAST(json_extract(latest.attributes_json, '$.executionRevision') AS INTEGER)
                FROM events latest
                WHERE latest.transform_id = $transform_id
                    AND latest.target_id IS NOT NULL
                    AND latest.kind = $completed_kind COLLATE NOCASE
                    AND latest.sequence = (
                        SELECT MAX(candidate.sequence)
                        FROM events candidate
                        WHERE candidate.transform_id = latest.transform_id
                            AND candidate.target_id = latest.target_id
                            AND candidate.kind IN ($completed_kind, $failed_kind)
                    );
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$completed_kind", TransformEventKinds.Classification.Mechanical.Completed);
            AddParameter(command, "$failed_kind", TransformEventKinds.Classification.Mechanical.Failed);
            var classifiedRevisions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    if (!reader.IsDBNull(1)) {
                        classifiedRevisions[reader.GetString(0)] = reader.GetInt32(1);
                    }
                }
            }
            var fileEvidenceRevisions = LoadLatestFileEvidenceRevisions(
                connection,
                transform.Id,
                [.. classifiedRevisions.Keys]);
            return classifiedRevisions
                .Where(pair => fileEvidenceRevisions.TryGetValue(pair.Key, out var revision)
                    && revision == pair.Value)
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads event filter facets for a transform id.
        /// </summary>
        internal TransformDashboardEventFacets LoadDashboardEventFacets(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var facets = new Dictionary<string, List<TransformDashboardEventFacet>>(
                StringComparer.Ordinal) {
                ["target"] = [],
                ["severity"] = [],
                ["kind"] = [],
                ["category"] = []
            };
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT dimension, value, count
                FROM event_facets
                WHERE transform_id = $transform_id
                ORDER BY dimension, count DESC, value COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var dimension = reader.GetString(0);
                if (facets.TryGetValue(dimension, out var values)) {
                    values.Add(new TransformDashboardEventFacet(
                        reader.GetString(1),
                        reader.GetInt64(2)));
                }
            }
            var targets = facets["target"];
            var severities = facets["severity"];
            var kinds = facets["kind"];
            var categories = facets["category"];
            var result = new TransformDashboardEventFacets {
                Targets = targets,
                Severities = severities,
                Kinds = kinds,
                Categories = categories,
                TotalCount = severities.Sum(facet => facet.Count)
            };
            snapshot.Commit();
            return result;
        }

        /// <summary>
        /// Loads compact event rows for stream invalidation by transform id.
        /// </summary>
        internal IReadOnlyList<TransformDashboardInvalidationSource> LoadDashboardInvalidationSources(
            string transformId,
            long afterSequence,
            int limit)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence,
                    kind,
                    category,
                    iteration_id,
                    target_id,
                    timestamp
                FROM events
                WHERE transform_id = $transform_id
                    AND sequence > $after_sequence
                ORDER BY sequence
                LIMIT $limit;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$after_sequence", Math.Max(0, afterSequence));
            AddParameter(command, "$limit", Math.Clamp(limit, 1, 1000));
            var rows = new List<TransformDashboardInvalidationSource>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new TransformDashboardInvalidationSource(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) || reader.GetInt64(3) == 0 ? null : reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    DateTimeOffset.Parse(reader.GetString(5))));
            }
            return rows;
        }

        /// <summary>
        /// Loads invalidation state by transform id.
        /// </summary>
        internal TransformDashboardInvalidationRead LoadDashboardInvalidationRead(
            string transformId,
            long afterSequence,
            int limit)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence,
                    kind,
                    category,
                    iteration_id,
                    target_id,
                    timestamp
                FROM events
                WHERE transform_id = $transform_id
                    AND sequence > $after_sequence
                ORDER BY sequence
                LIMIT $limit;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$after_sequence", Math.Max(0, afterSequence));
            AddParameter(command, "$limit", Math.Clamp(limit, 1, 1000));
            var invalidations = new List<TransformDashboardInvalidation>();
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    invalidations.Add(TransformService.CreateTransformDashboardInvalidation(new TransformEvent {
                        TransformId = transformId,
                        Sequence = reader.GetInt64(0),
                        Kind = reader.GetString(1),
                        Category = reader.GetString(2),
                        IterationId = reader.IsDBNull(3) || reader.GetInt64(3) == 0 ? null : reader.GetInt64(3),
                        TargetId = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Timestamp = DateTimeOffset.Parse(reader.GetString(5))
                    }));
                }
            }
            var insights = LoadEventInsights(connection, transformId);
            long reviewSourceIterationId = 0;
            long reviewDecisionRevision = 0;
            using (var reviewCommand = connection.CreateCommand()) {
                reviewCommand.CommandText = """
                    SELECT source_iteration_id,
                        decision_revision
                    FROM transform_reviews
                    WHERE transform_id = $transform_id
                    ORDER BY source_iteration_id DESC
                    LIMIT 1;
                    """;
                AddParameter(reviewCommand, "$transform_id", transformId);
                using var reviewReader = reviewCommand.ExecuteReader();
                if (reviewReader.Read()) {
                    reviewSourceIterationId = Math.Max(0, reviewReader.GetInt64(0));
                    reviewDecisionRevision = Math.Max(0, reviewReader.GetInt64(1));
                }
            }
            var result = new TransformDashboardInvalidationRead(
                invalidations,
                insights?.LastEventSequence ?? 0,
                insights?.UpdatedAt.ToUniversalTime().Ticks ?? 0,
                reviewSourceIterationId,
                reviewDecisionRevision);
            snapshot.Commit();
            return result;
        }

        /// <summary>
        /// Loads the latest transform-wide event insights projection by transform id.
        /// </summary>
        internal TransformEventInsights LoadEventInsights(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            return LoadEventInsights(connection, transformId);
        }

        /// <summary>
        /// Incrementally refreshes the current iteration's event insights projection.
        /// </summary>
        internal TransformEventInsights UpdateEventInsights(
                Transform transform,
                long iterationId,
                TransformEventInsightInterval interval = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var latestInsightsIterationId = LoadLatestEventInsightsIterationId(
                connection,
                transaction,
                transform.Id);
            if (latestInsightsIterationId is not null && iterationId < latestInsightsIterationId.Value) {
                var latest = LoadEventInsights(connection, transform.Id, transaction);
                transaction.Commit();
                return latest;
            }
            var current = LoadEventInsightSeed(
                connection,
                transaction,
                transform.Id,
                iterationId);
            if (current is not null && iterationId < current.IterationId) {
                transaction.Commit();
                return current;
            }
            var lastEventSequence = current?.IterationId == iterationId ? current.LastEventSequence : 0;
            var events = LoadInsightEvents(connection, transaction, transform, iterationId, lastEventSequence);
            var next = TransformEventInsightsReducer.Apply(
                current,
                transform.Id,
                iterationId,
                events) with {
                    PassCount = CountIterationEventsByKind(
                        connection,
                        transaction,
                        transform.Id,
                        iterationId,
                        TransformEventKinds.Target.Pass.Completed),
                    EventCount = CountIterationEvents(connection, transaction, transform.Id, iterationId),
                    WarningCount = CountIterationEventsBySeverity(connection, transaction, transform.Id, iterationId, "warning"),
                    ErrorCount = CountIterationEventsBySeverity(connection, transaction, transform.Id, iterationId, "error"),
                    ValidationCount = CountIterationEventsByKind(
                        connection,
                        transaction,
                        transform.Id,
                        iterationId,
                        TransformEventKinds.Evidence.Validation.Completed)
                };
            if (interval?.IsValid == true) {
                InsertEventInsightPhaseInterval(connection, transaction, transform.Id, iterationId, interval);
            }
            next = TransformEventInsightTimeline.Apply(
                next,
                LoadEventInsightPhaseIntervals(connection, transaction, transform.Id, iterationId));
            SaveEventInsights(connection, transaction, next);
            transaction.Commit();
            if (events.Count > 0 || interval is not null) {
                TransformEventNotifications.PublishProjectionRefresh(transform.Id, next.LastEventSequence);
            }
            return next;
        }

        /// <summary>
        /// Reconciles the current iteration row with authoritative transform-wide current-state scalars.
        /// </summary>
        internal void UpdateEventInsightsCurrentProjection(Transform transform, long iterationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var latestIterationId = LoadLatestEventInsightsIterationId(connection, transaction, transform.Id);
            if (iterationId <= 0 || latestIterationId != iterationId) {
                transaction.Commit();
                return;
            }
            var currentInsights = LoadEventInsights(connection, transform.Id, transaction, iterationId);
            if (currentInsights is null) {
                transaction.Commit();
                return;
            }
            var targetIds = transform.Targets.Select(target => target.Id).ToList();
            var currentFiles = LoadCurrentFileDiffRows(
                connection,
                transform.Id,
                targetIds,
                includePatchContent: true,
                transaction: transaction);
            var correlationEdges = ReadEvidenceEdges(
                connection,
                transaction,
                transform.Id,
                groupId: null);
            var issueCaptures = LoadLatestIssueEvidenceCaptures(
                connection,
                transaction,
                transform.Id,
                targetIds);
            var issueEdgesByTarget = correlationEdges
                .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal))
                .GroupBy(edge => edge.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .Select(edge => edge.EvidenceId)
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase);
            var matchedIssueCount = issueCaptures.Values.Sum(capture => {
                var matchedIds = issueEdgesByTarget.GetValueOrDefault(capture.TargetId)
                    ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                return capture.Rows.Count(row =>
                    matchedIds.Contains(row.IssueId ?? string.Empty)
                    || matchedIds.Contains(row.Fingerprint ?? string.Empty));
            });
            var issueRowCount = issueCaptures.Values.Sum(capture => capture.Rows.Count);
            var resolvedIssueCount = issueCaptures.Values.Sum(capture => capture.ResolvedCount);
            var unresolvedIssueCount = issueCaptures.Values.Sum(capture => capture.UnresolvedCount);
            var unverifiedIssueCount = issueCaptures.Values.Sum(capture => capture.UnverifiedCount);
            int editGroupCount;
            using (var countCommand = connection.CreateCommand()) {
                countCommand.Transaction = transaction;
                countCommand.CommandText = """
                    SELECT COUNT(DISTINCT id)
                    FROM edit_group
                    WHERE transform_id = $transform_id;
                    """;
                AddParameter(countCommand, "$transform_id", transform.Id);
                editGroupCount = Convert.ToInt32(countCommand.ExecuteScalar() ?? 0);
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var observedAt = DateTimeOffset.UtcNow;
            var updatedAt = observedAt > currentInsights.UpdatedAt
                ? observedAt
                : currentInsights.UpdatedAt.AddTicks(1);
            command.CommandText = """
                UPDATE event_insights
                SET classified_file_count = $classified_file_count,
                    diff_count = $diff_count,
                    added_line_count = $added_line_count,
                    deleted_line_count = $deleted_line_count,
                    edit_group_count = $edit_group_count,
                    correlation_edge_count = $correlation_edge_count,
                    matched_issue_count = $matched_issue_count,
                    unmatched_issue_count = $unmatched_issue_count,
                    resolved_issue_count = $resolved_issue_count,
                    unresolved_issue_count = $unresolved_issue_count,
                    unverified_issue_count = $unverified_issue_count,
                    updated_at = $updated_at
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                """;
            AddParameter(command, "$classified_file_count", currentFiles.Count);
            AddParameter(command, "$diff_count", currentFiles.Sum(file => CountDiffHunks(file.RawPatch)));
            AddParameter(command, "$added_line_count", currentFiles.Sum(file => file.AddedLineCount));
            AddParameter(command, "$deleted_line_count", currentFiles.Sum(file => file.DeletedLineCount));
            AddParameter(command, "$edit_group_count", editGroupCount);
            AddParameter(command, "$correlation_edge_count", correlationEdges.Count);
            AddParameter(command, "$matched_issue_count", matchedIssueCount);
            AddParameter(command, "$unmatched_issue_count", Math.Max(0, issueRowCount - matchedIssueCount));
            AddParameter(command, "$resolved_issue_count", resolvedIssueCount);
            AddParameter(command, "$unresolved_issue_count", unresolvedIssueCount);
            AddParameter(command, "$unverified_issue_count", unverifiedIssueCount);
            AddParameter(command, "$updated_at", updatedAt);
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$iteration_id", iterationId);
            var updated = command.ExecuteNonQuery();
            transaction.Commit();
            if (updated > 0) {
                TransformEventNotifications.PublishProjectionRefresh(
                    transform.Id,
                    currentInsights.LastEventSequence);
            }
        }

        /// <summary>
        /// Loads a bounded transform event window with optional cursor and display filters.
        /// </summary>
        internal TransformEventWindow LoadEventWindow(Transform transform, TransformEventQuery query)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return LoadEventWindow(transform.Id, transform.Name, query);
        }

        /// <summary>
        /// Loads a bounded event window from transform identity.
        /// </summary>
        internal TransformEventWindow LoadEventWindow(
            string transformId,
            string transformName,
            TransformEventQuery query)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            query ??= new TransformEventQuery();
            var limit = Math.Clamp(query.Limit, 1, 1000);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            // Build identical query predicates for the count and paged event commands.
            List<string> CreateBasePredicates(SqliteCommand command)
            {
                var predicates = new List<string> {
                    "transform_id = $transform_id"
                };
                AddParameter(command, "$transform_id", transformId);
                AddEventWindowPredicates(command, predicates, query);
                return predicates;
            }
            var lastEventSequence = LoadLastEventSequence(connection, transformId);
            var countKey = CreateEventCountCacheKey(transformId, lastEventSequence, query);
            var countSlot = eventCountCache.GetOrCreateSlot(countKey);
            long totalCount;
            lock (countSlot.SyncRoot) {
                if (countSlot.Value is not null) {
                    totalCount = countSlot.Value.Count;
                    eventCountCache.Touch(countKey, countSlot);
                }
                else {
                    using var countCommand = connection.CreateCommand();
                    var countPredicates = CreateBasePredicates(countCommand);
                    countCommand.CommandText = $$"""
                        SELECT COUNT(*)
                        FROM events
                        WHERE {{string.Join(" AND ", countPredicates)}};
                        """;
                    totalCount = Convert.ToInt64(countCommand.ExecuteScalar() ?? 0);
                    eventCountCache.Set(
                        countKey,
                        countSlot,
                        new EventCountCacheEntry(totalCount),
                        weight: 1);
                }
            }
            using var command = connection.CreateCommand();
            var predicates = CreateBasePredicates(command);
            AddParameter(command, "$limit", limit + 1);
            var descending = false;
            var hasOlder = false;
            var hasNewer = false;
            var offsetClause = string.Empty;
            var pageIndex = Math.Max(1, query.PageIndex ?? 1);
            var maxPageIndex = Math.Max(1, (int)Math.Ceiling(totalCount / (double)limit));
            if (query.EventSequence is > 0
                && query.AfterSequence is null
                && query.BeforeSequence is null) {
                using var containingPageCommand = connection.CreateCommand();
                var containingPredicates = CreateBasePredicates(containingPageCommand);
                containingPredicates.Add("sequence > $event_sequence");
                AddParameter(containingPageCommand, "$event_sequence", query.EventSequence.Value);
                containingPageCommand.CommandText = $$"""
                    SELECT COUNT(*)
                    FROM events
                    WHERE {{string.Join(" AND ", containingPredicates)}};
                    """;
                var newerCount = Convert.ToInt64(containingPageCommand.ExecuteScalar() ?? 0);
                pageIndex = checked((int)(newerCount / limit) + 1);
            }
            pageIndex = Math.Min(pageIndex, maxPageIndex);
            if (query.AfterSequence is not null) {
                predicates.Add("sequence > $after_sequence");
                AddParameter(command, "$after_sequence", Math.Max(0, query.AfterSequence.Value));
                hasOlder = query.AfterSequence.Value > 0;
                pageIndex = 1;
            }
            else if (query.BeforeSequence is > 0) {
                predicates.Add("sequence < $before_sequence");
                AddParameter(command, "$before_sequence", query.BeforeSequence.Value);
                descending = true;
                hasNewer = true;
                pageIndex = 1;
            }
            else if (query.PageIndex is > 0) {
                var offset = (pageIndex - 1) * limit;
                descending = true;
                hasNewer = offset > 0;
                hasOlder = offset + limit < totalCount;
                AddParameter(command, "$offset", offset);
                offsetClause = "OFFSET $offset";
            }
            else {
                descending = true;
                hasOlder = limit < totalCount;
            }
            var order = descending ? "DESC" : "ASC";
            command.CommandText = $$"""
                SELECT event_id,
                    transform_id,
                    sequence,
                    iteration_id,
                    target_id,
                    queue_item_id,
                    queue_attempt,
                    pass,
                    agent_id,
                    session_id,
                    kind,
                    category,
                    severity,
                    timestamp,
                    status,
                    decision,
                    summary,
                    reason,
                    content,
                    content_truncated,
                    attributes_json
                FROM events
                WHERE {{string.Join(" AND ", predicates)}}
                ORDER BY sequence {{order}}
                LIMIT $limit
                {{offsetClause}};
                """;
            var events = new List<TransformEvent>();
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    events.Add(ReadTransformEvent(reader, transformName));
                }
            }
            var hasMore = events.Count > limit;
            if (hasMore) {
                events.RemoveAt(events.Count - 1);
            }
            if (descending) {
                events.Reverse();
                hasOlder = hasOlder || hasMore;
            }
            else {
                hasNewer = hasNewer || hasMore;
            }
            snapshot.Commit();
            return new TransformEventWindow(events, hasOlder, hasNewer, totalCount, pageIndex);
        }

        /// <summary>
        /// Loads the complete persisted transform-wide Event Insights projection.
        /// </summary>
        private static TransformEventInsights LoadEventInsights(
            SqliteConnection connection,
            string transformId,
            SqliteTransaction transaction = null)
        {
            var iterations = LoadEventInsightRows(connection, transformId, transaction);
            if (iterations.Count == 0) {
                return null;
            }
            var intervalsByIteration = LoadEventInsightPhaseIntervalsByIteration(connection, transaction, transformId);
            iterations = [.. iterations.Select(iteration => TransformEventInsightTimeline.Apply(
                iteration,
                intervalsByIteration.GetValueOrDefault(iteration.IterationId) ?? []))];
            var latest = iterations[^1];
            var aggregate = latest with {
                IterationCount = iterations.Count,
                TargetExecutionCount = iterations.Sum(iteration => iteration.TargetExecutionCount),
                PassCount = iterations.Sum(iteration => iteration.PassCount),
                RequestedModel = latest.RequestedModel ?? ModelDescriptor.AutoModelId,
                WallClockMs = iterations.Sum(iteration => iteration.WallClockMs),
                LatestIterationWallClockMs = latest.WallClockMs,
                LatestIterationModelDurationMs = latest.ModelDurationMs,
                ExecutionMs = iterations.Sum(iteration => iteration.ExecutionMs),
                ReviewMs = iterations.Sum(iteration => iteration.ReviewMs),
                OtherMs = iterations.Sum(iteration => iteration.OtherMs),
                EventCount = iterations.Sum(iteration => iteration.EventCount),
                ExecutionEventCount = iterations.Sum(iteration => iteration.ExecutionEventCount),
                AgentEventCount = iterations.Sum(iteration => iteration.AgentEventCount),
                EvidenceEventCount = iterations.Sum(iteration => iteration.EvidenceEventCount),
                ClassificationEventCount = iterations.Sum(iteration => iteration.ClassificationEventCount),
                ReviewEventCount = iterations.Sum(iteration => iteration.ReviewEventCount),
                GovernanceEventCount = iterations.Sum(iteration => iteration.GovernanceEventCount),
                ContractEventCount = iterations.Sum(iteration => iteration.ContractEventCount),
                SystemEventCount = iterations.Sum(iteration => iteration.SystemEventCount),
                WarningCount = iterations.Sum(iteration => iteration.WarningCount),
                ErrorCount = iterations.Sum(iteration => iteration.ErrorCount),
                AssistantTurnCount = iterations.Sum(iteration => iteration.AssistantTurnCount),
                PromptCount = iterations.Sum(iteration => iteration.PromptCount),
                ModelCallCount = iterations.Sum(iteration => iteration.ModelCallCount),
                ModelDurationMs = iterations.Sum(iteration => iteration.ModelDurationMs),
                InputTokens = iterations.Sum(iteration => iteration.InputTokens),
                OutputTokens = iterations.Sum(iteration => iteration.OutputTokens),
                ModelUsage = LoadEventInsightModelUsage(connection, transaction, transformId),
                ToolCallCount = iterations.Sum(iteration => iteration.ToolCallCount),
                SubagentCount = iterations.Sum(iteration => iteration.SubagentCount),
                SkillInvocationCount = iterations.Sum(iteration => iteration.SkillInvocationCount),
                McpToolCallCount = iterations.Sum(iteration => iteration.McpToolCallCount),
                EditCount = iterations.Sum(iteration => iteration.EditCount),
                ValidationCount = iterations.Sum(iteration => iteration.ValidationCount)
            };
            return aggregate;
        }

        /// <summary>
        /// Loads materialized model usage across transform iterations.
        /// </summary>
        private static IReadOnlyList<TransformEventInsightModelUsage> LoadEventInsightModelUsage(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT model,
                    reasoning_effort,
                    SUM(call_count),
                    SUM(duration_ms),
                    SUM(input_tokens),
                    SUM(output_tokens),
                    SUM(ai_credits)
                FROM event_model_usage
                WHERE transform_id = $transform_id
                GROUP BY model_key, reasoning_effort
                ORDER BY model_key, reasoning_effort = '', reasoning_effort;
                """;
            AddParameter(command, "$transform_id", transformId);
            var usage = new List<TransformEventInsightModelUsage>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                usage.Add(new TransformEventInsightModelUsage {
                    Model = reader.GetString(0),
                    ReasoningEffort = reader.GetString(1).TrimToNull(),
                    CallCount = reader.GetInt64(2),
                    DurationMs = reader.GetInt64(3),
                    InputTokens = reader.GetInt64(4),
                    OutputTokens = reader.GetInt64(5),
                    AiCredits = reader.GetDouble(6)
                });
            }
            return usage;
        }

        /// <summary>
        /// Loads or creates one iteration projection seed.
        /// </summary>
        private static TransformEventInsights LoadEventInsightSeed(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            var current = LoadEventInsights(connection, transformId, transaction, iterationId);
            if (current is not null) {
                return current;
            }
            return new TransformEventInsights {
                TransformId = transformId,
                IterationId = iterationId
            };
        }

        /// <summary>
        /// Loads the latest iteration id represented by persisted insights.
        /// </summary>
        private static long? LoadLatestEventInsightsIterationId(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT MAX(iteration_id)
                FROM event_insights
                WHERE transform_id = $transform_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            var value = command.ExecuteScalar();
            return value is null or DBNull
                ? null
                : Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Loads one persisted iteration-level event insights projection.
        /// </summary>
        private static TransformEventInsights LoadEventInsights(
            SqliteConnection connection,
            string transformId,
            SqliteTransaction transaction,
            long iterationId)
        {
            var insight = LoadEventInsightRows(connection, transformId, transaction, iterationId).SingleOrDefault();
            return insight is null
                ? null
                : TransformEventInsightTimeline.Apply(
                    insight with {
                        IterationCount = 1,
                        LatestIterationWallClockMs = insight.WallClockMs,
                        LatestIterationModelDurationMs = insight.ModelDurationMs
                    },
                    LoadEventInsightPhaseIntervals(connection, transaction, transformId, iterationId));
        }

        /// <summary>
        /// Loads persisted iteration rows in iteration order.
        /// </summary>
        private static IReadOnlyList<TransformEventInsights> LoadEventInsightRows(
            SqliteConnection connection,
            string transformId,
            SqliteTransaction transaction,
            long? iterationId = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT insights.iteration_id, last_event_sequence, pass_count, target_execution_count,
                    iteration_started_at, iteration_completed_at, insights.updated_at,
                    wall_clock_ms,
                    event_count, execution_event_count, agent_event_count, evidence_event_count, classification_event_count,
                    review_event_count, governance_event_count, contract_event_count, system_event_count,
                    warning_count, error_count, assistant_turn_count, prompt_count, model_call_count, model_duration_ms,
                    input_tokens, output_tokens, tool_call_count, subagent_count, skill_invocation_count,
                    mcp_tool_call_count, edit_count, validation_count,
                    classified_file_count, diff_count, added_line_count, deleted_line_count,
                    edit_group_count, correlation_edge_count,
                    matched_issue_count, unmatched_issue_count, resolved_issue_count,
                    unresolved_issue_count, unverified_issue_count,
                    iterations.selected_target_count, iterations.catalog_target_count,
                    insights.requested_model, insights.requested_reasoning_effort
                FROM event_insights insights
                LEFT JOIN transform_iterations iterations
                    ON iterations.transform_id = insights.transform_id
                    AND iterations.iteration_id = insights.iteration_id
                WHERE insights.transform_id = $transform_id
                  AND ($iteration_id IS NULL OR insights.iteration_id = $iteration_id)
                ORDER BY insights.iteration_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            var insights = new List<TransformEventInsights>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                insights.Add(new TransformEventInsights {
                    TransformId = transformId,
                    IterationId = reader.GetInt64(0),
                    LastEventSequence = reader.GetInt64(1),
                    PassCount = reader.GetInt64(2),
                    TargetExecutionCount = reader.GetInt64(3),
                    IterationStartedAt = ReadDateTimeOffset(reader, 4),
                    IterationCompletedAt = ReadDateTimeOffset(reader, 5),
                    UpdatedAt = ReadDateTimeOffset(reader, 6) ?? DateTimeOffset.UtcNow,
                    WallClockMs = reader.GetInt64(7),
                    EventCount = reader.GetInt64(8),
                    ExecutionEventCount = reader.GetInt64(9),
                    AgentEventCount = reader.GetInt64(10),
                    EvidenceEventCount = reader.GetInt64(11),
                    ClassificationEventCount = reader.GetInt64(12),
                    ReviewEventCount = reader.GetInt64(13),
                    GovernanceEventCount = reader.GetInt64(14),
                    ContractEventCount = reader.GetInt64(15),
                    SystemEventCount = reader.GetInt64(16),
                    WarningCount = reader.GetInt64(17),
                    ErrorCount = reader.GetInt64(18),
                    AssistantTurnCount = reader.GetInt64(19),
                    PromptCount = reader.GetInt64(20),
                    ModelCallCount = reader.GetInt64(21),
                    ModelDurationMs = reader.GetInt64(22),
                    InputTokens = reader.GetInt64(23),
                    OutputTokens = reader.GetInt64(24),
                    ToolCallCount = reader.GetInt64(25),
                    SubagentCount = reader.GetInt64(26),
                    SkillInvocationCount = reader.GetInt64(27),
                    McpToolCallCount = reader.GetInt64(28),
                    EditCount = reader.GetInt64(29),
                    ValidationCount = reader.GetInt64(30),
                    ClassifiedFileCount = reader.GetInt32(31),
                    DiffCount = reader.GetInt32(32),
                    AddedLineCount = reader.GetInt32(33),
                    DeletedLineCount = reader.GetInt32(34),
                    EditGroupCount = reader.GetInt32(35),
                    CorrelationEdgeCount = reader.GetInt32(36),
                    MatchedIssueCount = reader.GetInt32(37),
                    UnmatchedIssueCount = reader.GetInt32(38),
                    ResolvedIssueCount = reader.GetInt32(39),
                    UnresolvedIssueCount = reader.GetInt32(40),
                    UnverifiedIssueCount = reader.GetInt32(41),
                    LatestSelectedTargetCount = reader.IsDBNull(42) ? 0 : reader.GetInt32(42),
                    LatestCatalogTargetCount = reader.IsDBNull(43) ? 0 : reader.GetInt32(43),
                    RequestedModel = reader.IsDBNull(44) ? null : reader.GetString(44).TrimToNull(),
                    RequestedReasoningEffort = reader.IsDBNull(45) ? null : reader.GetString(45).TrimToNull()
                });
            }
            return insights;
        }

        /// <summary>
        /// Persists one completed phase interval for the current iteration.
        /// </summary>
        private static void InsertEventInsightPhaseInterval(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            TransformEventInsightInterval interval)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_insight_phase_intervals (
                    transform_id, iteration_id, ordinal, phase, started_at, completed_at)
                VALUES (
                    $transform_id,
                    $iteration_id,
                    COALESCE((
                        SELECT MAX(ordinal) + 1
                        FROM event_insight_phase_intervals
                        WHERE transform_id = $transform_id AND iteration_id = $iteration_id
                    ), 0),
                    $phase,
                    $started_at,
                    $completed_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$phase", interval.Phase);
            AddParameter(command, "$started_at", interval.StartedAt);
            AddParameter(command, "$completed_at", interval.CompletedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Loads completed phase intervals for one transform iteration.
        /// </summary>
        private static IReadOnlyList<TransformEventInsightInterval> LoadEventInsightPhaseIntervals(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT phase, started_at, completed_at
                FROM event_insight_phase_intervals
                WHERE transform_id = $transform_id
                  AND iteration_id = $iteration_id
                ORDER BY ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            using var reader = command.ExecuteReader();
            var intervals = new List<TransformEventInsightInterval>();
            while (reader.Read()) {
                intervals.Add(new TransformEventInsightInterval(
                    reader.GetString(0),
                    DateTimeOffset.Parse(reader.GetString(1)),
                    DateTimeOffset.Parse(reader.GetString(2))));
            }
            return intervals;
        }

        /// <summary>
        /// Loads completed phase intervals for all transform iterations in one query.
        /// </summary>
        private static IReadOnlyDictionary<long, IReadOnlyList<TransformEventInsightInterval>> LoadEventInsightPhaseIntervalsByIteration(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            var intervals = new Dictionary<long, List<TransformEventInsightInterval>>();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT iteration_id, phase, started_at, completed_at
                FROM event_insight_phase_intervals
                WHERE transform_id = $transform_id
                ORDER BY iteration_id, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var iterationId = reader.GetInt64(0);
                if (!intervals.TryGetValue(iterationId, out var runIntervals)) {
                    runIntervals = [];
                    intervals[iterationId] = runIntervals;
                }
                runIntervals.Add(new TransformEventInsightInterval(
                    reader.GetString(1),
                    DateTimeOffset.Parse(reader.GetString(2)),
                    DateTimeOffset.Parse(reader.GetString(3))));
            }
            return intervals.ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<TransformEventInsightInterval>)entry.Value);
        }

        /// <summary>
        /// Loads only current-iteration events after the persisted insights watermark.
        /// </summary>
        private static IReadOnlyList<TransformEvent> LoadInsightEvents(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            long iterationId,
            long afterSequence)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT event_id, transform_id, sequence, iteration_id, target_id, queue_item_id,
                    queue_attempt, pass, agent_id, session_id, kind, category, severity, timestamp, status,
                    decision, summary, reason, content, content_truncated, attributes_json
                FROM events
                WHERE transform_id = $transform_id
                  AND iteration_id = $iteration_id
                  AND sequence > $after_sequence
                ORDER BY sequence;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$after_sequence", afterSequence);
            using var reader = command.ExecuteReader();
            var events = new List<TransformEvent>();
            while (reader.Read()) {
                events.Add(ReadTransformEvent(reader, transform.Name));
            }
            return events;
        }

        /// <summary>
        /// Counts durable events in one iteration using the iteration-sequence index.
        /// </summary>
        private static long CountIterationEvents(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT COUNT(*)
                FROM events
                WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Counts durable events of one kind in an iteration.
        /// </summary>
        private static long CountIterationEventsByKind(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string kind)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT COUNT(*)
                FROM events
                WHERE transform_id = $transform_id
                  AND iteration_id = $iteration_id
                  AND kind = $kind COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$kind", kind);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Counts durable events of one severity in an iteration.
        /// </summary>
        private static long CountIterationEventsBySeverity(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string severity)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT COUNT(*)
                FROM events
                WHERE transform_id = $transform_id
                  AND iteration_id = $iteration_id
                  AND severity = $severity COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$severity", severity);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Replaces one iteration-level event insights row.
        /// </summary>
        private static void SaveEventInsights(
            SqliteConnection connection,
            SqliteTransaction transaction,
            TransformEventInsights insights)
        {
            using (var delete = connection.CreateCommand()) {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM event_insights
                    WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                    """;
                AddParameter(delete, "$transform_id", insights.TransformId);
                AddParameter(delete, "$iteration_id", insights.IterationId);
                delete.ExecuteNonQuery();
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_insights (
                    transform_id, iteration_id, last_event_sequence, pass_count, target_execution_count,
                    iteration_started_at, iteration_completed_at, updated_at,
                    wall_clock_ms,
                    event_count, execution_event_count, agent_event_count, evidence_event_count, classification_event_count,
                    review_event_count, governance_event_count, contract_event_count, system_event_count,
                    warning_count, error_count, assistant_turn_count, prompt_count, model_call_count, model_duration_ms,
                    input_tokens, output_tokens, requested_model, requested_reasoning_effort,
                    tool_call_count, subagent_count, skill_invocation_count,
                    mcp_tool_call_count, edit_count, validation_count,
                    classified_file_count, diff_count, added_line_count, deleted_line_count,
                    edit_group_count, correlation_edge_count,
                    matched_issue_count, unmatched_issue_count, resolved_issue_count,
                    unresolved_issue_count, unverified_issue_count)
                VALUES (
                    $transform_id, $iteration_id, $last_event_sequence, $pass_count, $target_execution_count,
                    $iteration_started_at, $iteration_completed_at, $updated_at,
                    $wall_clock_ms,
                    $event_count, $execution_event_count, $agent_event_count, $evidence_event_count, $classification_event_count,
                    $review_event_count, $governance_event_count, $contract_event_count, $system_event_count,
                    $warning_count, $error_count, $assistant_turn_count, $prompt_count, $model_call_count, $model_duration_ms,
                    $input_tokens, $output_tokens, $requested_model, $requested_reasoning_effort,
                    $tool_call_count, $subagent_count, $skill_invocation_count,
                    $mcp_tool_call_count, $edit_count, $validation_count,
                    $classified_file_count, $diff_count, $added_line_count, $deleted_line_count,
                    $edit_group_count, $correlation_edge_count,
                    $matched_issue_count, $unmatched_issue_count, $resolved_issue_count,
                    $unresolved_issue_count, $unverified_issue_count);
                """;
            AddParameter(command, "$transform_id", insights.TransformId);
            AddParameter(command, "$iteration_id", insights.IterationId);
            AddParameter(command, "$last_event_sequence", insights.LastEventSequence);
            AddParameter(command, "$pass_count", insights.PassCount);
            AddParameter(command, "$target_execution_count", insights.TargetExecutionCount);
            AddParameter(command, "$iteration_started_at", insights.IterationStartedAt);
            AddParameter(command, "$iteration_completed_at", insights.IterationCompletedAt);
            AddParameter(command, "$updated_at", insights.UpdatedAt);
            AddParameter(command, "$wall_clock_ms", insights.WallClockMs);
            AddParameter(command, "$event_count", insights.EventCount);
            AddParameter(command, "$execution_event_count", insights.ExecutionEventCount);
            AddParameter(command, "$agent_event_count", insights.AgentEventCount);
            AddParameter(command, "$evidence_event_count", insights.EvidenceEventCount);
            AddParameter(command, "$classification_event_count", insights.ClassificationEventCount);
            AddParameter(command, "$review_event_count", insights.ReviewEventCount);
            AddParameter(command, "$governance_event_count", insights.GovernanceEventCount);
            AddParameter(command, "$contract_event_count", insights.ContractEventCount);
            AddParameter(command, "$system_event_count", insights.SystemEventCount);
            AddParameter(command, "$warning_count", insights.WarningCount);
            AddParameter(command, "$error_count", insights.ErrorCount);
            AddParameter(command, "$assistant_turn_count", insights.AssistantTurnCount);
            AddParameter(command, "$prompt_count", insights.PromptCount);
            AddParameter(command, "$model_call_count", insights.ModelCallCount);
            AddParameter(command, "$model_duration_ms", insights.ModelDurationMs);
            AddParameter(command, "$input_tokens", insights.InputTokens);
            AddParameter(command, "$output_tokens", insights.OutputTokens);
            AddParameter(command, "$requested_model", insights.RequestedModel);
            AddParameter(command, "$requested_reasoning_effort", insights.RequestedReasoningEffort);
            AddParameter(command, "$tool_call_count", insights.ToolCallCount);
            AddParameter(command, "$subagent_count", insights.SubagentCount);
            AddParameter(command, "$skill_invocation_count", insights.SkillInvocationCount);
            AddParameter(command, "$mcp_tool_call_count", insights.McpToolCallCount);
            AddParameter(command, "$edit_count", insights.EditCount);
            AddParameter(command, "$validation_count", insights.ValidationCount);
            AddParameter(command, "$classified_file_count", insights.ClassifiedFileCount);
            AddParameter(command, "$diff_count", insights.DiffCount);
            AddParameter(command, "$added_line_count", insights.AddedLineCount);
            AddParameter(command, "$deleted_line_count", insights.DeletedLineCount);
            AddParameter(command, "$edit_group_count", insights.EditGroupCount);
            AddParameter(command, "$correlation_edge_count", insights.CorrelationEdgeCount);
            AddParameter(command, "$matched_issue_count", insights.MatchedIssueCount);
            AddParameter(command, "$unmatched_issue_count", insights.UnmatchedIssueCount);
            AddParameter(command, "$resolved_issue_count", insights.ResolvedIssueCount);
            AddParameter(command, "$unresolved_issue_count", insights.UnresolvedIssueCount);
            AddParameter(command, "$unverified_issue_count", insights.UnverifiedIssueCount);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds optional event-window filters using the same category/search semantics as the dashboard.
        /// </summary>
        private static void AddEventWindowPredicates(SqliteCommand command, List<string> predicates, TransformEventQuery query)
        {
            if (query.IterationId is not null) {
                predicates.Add("iteration_id = $iteration_id");
                AddParameter(command, "$iteration_id", query.IterationId.Value);
            }
            if (!string.IsNullOrWhiteSpace(query.TargetId)) {
                predicates.Add("target_id = $target_id COLLATE NOCASE");
                AddParameter(command, "$target_id", query.TargetId.Trim());
            }
            AddEventSeverityPredicate(command, predicates, query.Severity);
            if (!string.IsNullOrWhiteSpace(query.Kind)) {
                AddEventKindPredicate(command, predicates, query.Kind);
            }
            if (!string.IsNullOrWhiteSpace(query.Category)) {
                predicates.Add("category = $category COLLATE NOCASE");
                AddParameter(command, "$category", query.Category.Trim().ToLowerInvariant());
            }
            if (!string.IsNullOrWhiteSpace(query.Search)) {
                predicates.Add("""
                    LOWER(
                        COALESCE(kind, '') || ' ' ||
                        COALESCE(target_id, '') || ' ' ||
                        COALESCE(summary, '') || ' ' ||
                        COALESCE(reason, '') || ' ' ||
                        COALESCE(content, '') || ' ' ||
                        COALESCE(status, '') || ' ' ||
                        COALESCE(decision, '') || ' ' ||
                        COALESCE(severity, '') || ' ' ||
                        COALESCE(iteration_id, '') || ' ' ||
                        COALESCE(queue_item_id, '') || ' ' ||
                        COALESCE(attributes_json, '')
                    ) LIKE $search ESCAPE '\'
                    """);
                AddParameter(command, "$search", $"%{EscapeLikePattern(query.Search.Trim().ToLowerInvariant())}%");
            }
        }

        /// <summary>
        /// Adds an event severity predicate. A trailing plus includes that severity and higher severities.
        /// </summary>
        private static void AddEventSeverityPredicate(SqliteCommand command, List<string> predicates, string severity)
        {
            severity = severity.TrimToNull()?.ToLowerInvariant();
            if (severity is null or "all" or "debug+") {
                return;
            }
            if (severity is "info+") {
                predicates.Add("(severity = 'info' COLLATE NOCASE OR severity = 'warning' COLLATE NOCASE OR severity = 'error' COLLATE NOCASE)");
                return;
            }
            if (severity is "warning+") {
                predicates.Add("(severity = 'warning' COLLATE NOCASE OR severity = 'error' COLLATE NOCASE)");
                return;
            }
            if (severity is "debug" or "info" or "warning" or "error") {
                predicates.Add("severity = $severity COLLATE NOCASE");
                AddParameter(command, "$severity", severity);
            }
        }

        /// <summary>
        /// Adds a durable event kind predicate using dashboard-facing kind groups.
        /// </summary>
        private static void AddEventKindPredicate(SqliteCommand command, List<string> predicates, string kind)
        {
            var normalized = kind.Trim().ToLowerInvariant();
            switch (normalized) {
            case "policy":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Policy.Prefix}%'");
                break;
            case "review":
                predicates.Add($"kind LIKE '{TransformEventKinds.Review.Prefix}%'");
                break;
            case "decision":
                predicates.Add($"kind LIKE '{TransformEventKinds.Decision.Prefix}%'");
                break;
            case "validation":
                predicates.Add($"kind LIKE '{TransformEventKinds.Evidence.Validation.Prefix}%'");
                break;
            case "classification":
                predicates.Add($"kind LIKE '{TransformEventKinds.Classification.Prefix}%'");
                break;
            case "diff":
                predicates.Add($"kind LIKE '{TransformEventKinds.Evidence.Workspace.Diff.Prefix}%'");
                break;
            case "queue":
                predicates.Add($"kind LIKE '{TransformEventKinds.Queue.Prefix}%'");
                break;
            case "activity":
                predicates.Add($"kind = '{TransformEventKinds.Agent.ActivityChanged}' COLLATE NOCASE");
                break;
            case "target":
                predicates.Add($"kind LIKE '{TransformEventKinds.Target.Prefix}%'");
                break;
            case "execution":
                predicates.Add($"kind = '{TransformEventKinds.Target.Started}' COLLATE NOCASE");
                break;
            case "pass":
                predicates.Add($"kind = '{TransformEventKinds.Target.Pass.Completed}' COLLATE NOCASE");
                break;
            case "iteration":
                predicates.Add($"kind LIKE '{TransformEventKinds.Iteration.Prefix}%'");
                break;
            case "health":
                predicates.Add($"kind LIKE '{TransformEventKinds.Health.Prefix}%'");
                break;
            case "tool":
                predicates.Add($"""
                    kind LIKE '{TransformEventKinds.Agent.Tool.Prefix}%'
                    AND kind NOT LIKE '{TransformEventKinds.Agent.Tool.Edit.Prefix}%'
                    AND kind NOT LIKE '{TransformEventKinds.Agent.Tool.Skill.Prefix}%'
                    AND kind NOT LIKE '{TransformEventKinds.Agent.Tool.Mcp.Prefix}%'
                    AND kind NOT LIKE '{TransformEventKinds.Agent.Tool.Subagent.Prefix}%'
                    """);
                break;
            case "prompt":
                predicates.Add($"kind LIKE '{TransformEventKinds.AgentPrompt.Prefix}%'");
                break;
            case "edit":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Tool.Edit.Prefix}%'");
                break;
            case "assistant":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Assistant.Prefix}%'");
                break;
            case "input":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Input.Prefix}%'");
                break;
            case "permission":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Permission.Prefix}%'");
                break;
            case "hook":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Hook.Prefix}%'");
                break;
            case "model":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Model.Prefix}%'");
                break;
            case "session":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Session.Prefix}%'");
                break;
            case "subagent":
                predicates.Add($"""
                    (kind LIKE '{TransformEventKinds.Agent.Subagent.Prefix}%'
                    OR kind LIKE '{TransformEventKinds.Agent.Tool.Subagent.Prefix}%')
                    """);
                break;
            case "skill":
                predicates.Add($"""
                    (kind LIKE '{TransformEventKinds.Agent.Skill.Prefix}%'
                    OR kind LIKE '{TransformEventKinds.Agent.Tool.Skill.Prefix}%')
                    """);
                break;
            case "environment":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Environment.Prefix}%'");
                break;
            case "workspace":
                predicates.Add($"kind LIKE '{TransformEventKinds.Agent.Workspace.Prefix}%'");
                break;
            case "mcp":
                predicates.Add($"""
                    (kind LIKE '{TransformEventKinds.Agent.External.Prefix}mcp.%'
                    OR kind LIKE '{TransformEventKinds.Agent.Tool.Mcp.Prefix}%')
                    """);
                break;
            case "contract":
                predicates.Add($"(kind LIKE '{TransformEventKinds.Contract.Prefix}%' OR kind IN ('{TransformEventKinds.Transform.Created}', '{TransformEventKinds.Transform.Revised}'))");
                break;
            case "unknown":
                predicates.Add("category = 'unknown' COLLATE NOCASE");
                break;
            default:
                predicates.Add("kind = $kind COLLATE NOCASE");
                AddParameter(command, "$kind", kind.Trim());
                break;
            }
        }

        /// <summary>
        /// Creates one exact filtered-count identity scoped to a durable event sequence.
        /// </summary>
        private string CreateEventCountCacheKey(
            string transformId,
            long lastEventSequence,
            TransformEventQuery query) =>
            JsonSerializer.Serialize(
                new[] {
                    databasePath,
                    transformId,
                    lastEventSequence.ToString(CultureInfo.InvariantCulture),
                    query.IterationId?.ToString(CultureInfo.InvariantCulture),
                    query.TargetId?.Trim().ToLowerInvariant(),
                    query.Severity?.Trim().ToLowerInvariant(),
                    query.Kind?.Trim().ToLowerInvariant(),
                    query.Category?.Trim().ToLowerInvariant(),
                    query.Search?.Trim().ToLowerInvariant()
                },
                Settings.DefaultSerializerOptions);

        /// <summary>
        /// Escapes a SQLite LIKE pattern while preserving a literal substring search.
        /// </summary>
        private static string EscapeLikePattern(string value) =>
            value
                .Replace(@"\", @"\\", StringComparison.Ordinal)
                .Replace("%", @"\%", StringComparison.Ordinal)
                .Replace("_", @"\_", StringComparison.Ordinal);

        /// <summary>
        /// Returns the next global event sequence for a transform.
        /// </summary>
        private static long QueryNextEventSequence(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT COALESCE(MAX(sequence), 0) + 1 FROM events WHERE transform_id = $transform_id;";
            AddParameter(command, "$transform_id", transformId);
            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>
        /// Inserts one transform event row with canonical severity.
        /// </summary>
        private static TransformEvent InsertEvent(
            SqliteConnection connection,
            SqliteTransaction transaction,
            TransformEvent evt)
        {
            evt = evt with {
                Severity = NormalizeEventSeverity(
                    evt.Kind,
                    evt.Severity,
                    evt.Status,
                    evt.Decision)
            };
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO events (
                    transform_id,
                    sequence,
                    event_id,
                    iteration_id,
                    target_id,
                    queue_item_id,
                    queue_attempt,
                    pass,
                    agent_id,
                    session_id,
                    kind,
                    category,
                    severity,
                    timestamp,
                    status,
                    decision,
                    summary,
                    reason,
                    content,
                    content_truncated,
                    attributes_json)
                VALUES (
                    $transform_id,
                    $sequence,
                    $event_id,
                    $iteration_id,
                    $target_id,
                    $queue_item_id,
                    $queue_attempt,
                    $pass,
                    $agent_id,
                    $session_id,
                    $kind,
                    $category,
                    $severity,
                    $timestamp,
                    $status,
                    $decision,
                    $summary,
                    $reason,
                    $content,
                    $content_truncated,
                    $attributes_json);
                """;
            AddParameter(command, "$transform_id", evt.TransformId);
            AddParameter(command, "$sequence", evt.Sequence);
            AddParameter(command, "$event_id", evt.EventId);
            AddParameter(command, "$iteration_id", evt.IterationId ?? 0);
            AddParameter(command, "$target_id", evt.TargetId);
            AddParameter(command, "$queue_item_id", evt.QueueItemId);
            AddParameter(command, "$queue_attempt", evt.QueueAttempt);
            AddParameter(command, "$pass", evt.Pass);
            AddParameter(command, "$agent_id", evt.AgentId);
            AddParameter(command, "$session_id", evt.SessionId);
            AddParameter(command, "$kind", evt.Kind);
            AddParameter(command, "$category", TransformEventTaxonomy.NormalizeCategory(evt.Category, evt.Kind));
            AddParameter(command, "$severity", evt.Severity);
            AddParameter(command, "$timestamp", evt.Timestamp);
            AddParameter(command, "$status", evt.Status);
            AddParameter(command, "$decision", evt.Decision);
            AddParameter(command, "$summary", evt.Summary);
            AddParameter(command, "$reason", evt.Reason);
            AddParameter(command, "$content", evt.Content);
            AddParameter(command, "$content_truncated", evt.ContentTruncated);
            AddParameter(command, "$attributes_json", evt.AttributesJson);
            command.ExecuteNonQuery();
            IncrementEventFacets(connection, transaction, evt);
            UpdateEventModelProjection(connection, transaction, evt);
            return evt;
        }

        /// <summary>
        /// Advances exact event-facet counts in the same transaction as the durable event.
        /// </summary>
        private static void IncrementEventFacets(
            SqliteConnection connection,
            SqliteTransaction transaction,
            TransformEvent evt)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_facets (transform_id, dimension, value, count)
                SELECT $transform_id, dimension, value, 1
                FROM (
                    SELECT 'target' AS dimension, $target AS value
                    UNION ALL SELECT 'severity', $severity
                    UNION ALL SELECT 'kind', $kind
                    UNION ALL SELECT 'category', $category
                )
                WHERE NULLIF(TRIM(value), '') IS NOT NULL
                ON CONFLICT(transform_id, dimension, value) DO UPDATE
                SET count = count + 1;
                """;
            AddParameter(command, "$transform_id", evt.TransformId);
            AddParameter(command, "$target", evt.TargetId);
            AddParameter(command, "$severity", evt.Severity);
            AddParameter(command, "$kind", evt.Kind);
            AddParameter(
                command,
                "$category",
                TransformEventTaxonomy.NormalizeCategory(evt.Category, evt.Kind));
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Advances model reasoning context and usage aggregates for relevant agent events.
        /// </summary>
        private static void UpdateEventModelProjection(
            SqliteConnection connection,
            SqliteTransaction transaction,
            TransformEvent evt)
        {
            if (evt.Kind == TransformEventKinds.Iteration.Started
                && evt.IterationId is long iterationId) {
                DeletePriorEventModelContexts(
                    connection,
                    transaction,
                    evt.TransformId,
                    iterationId);
            }
            if (string.IsNullOrWhiteSpace(evt.AttributesJson)
                || evt.Kind is not (
                    TransformEventKinds.AgentPrompt.Sent
                    or TransformEventKinds.Agent.Model.Resolved
                    or TransformEventKinds.Agent.Model.Changed
                    or TransformEventKinds.Agent.Assistant.Usage)) {
                return;
            }
            JsonElement attributes;
            try {
                attributes = JsonUtils.ParseElement(evt.AttributesJson);
            }
            catch (JsonException) {
                return;
            }
            if (attributes.ValueKind != JsonValueKind.Object) {
                return;
            }
            if (string.IsNullOrWhiteSpace(evt.SessionId)) {
                if (evt.Kind == TransformEventKinds.Agent.Assistant.Usage) {
                    IncrementEventModelUsage(
                        connection,
                        transaction,
                        evt,
                        attributes);
                }
                return;
            }
            if (evt.Kind == TransformEventKinds.AgentPrompt.Sent) {
                var model = JsonUtils.TryGetStringValue(attributes, "model");
                var reasoningEffort = JsonUtils.TryGetStringValue(attributes, "reasoningEffort");
                if (!string.Equals(model, ModelDescriptor.AutoModelId, StringComparison.OrdinalIgnoreCase)) {
                    UpsertEventModelContext(
                        connection,
                        transaction,
                        evt.TransformId,
                        evt.IterationId ?? 0,
                        evt.SessionId,
                        evt.AgentId,
                        model,
                        reasoningEffort,
                        evt.Sequence ?? 0);
                }
                return;
            }
            if (evt.Kind == TransformEventKinds.Agent.Model.Resolved) {
                UpsertEventModelContext(
                    connection,
                    transaction,
                    evt.TransformId,
                    evt.IterationId ?? 0,
                    evt.SessionId,
                    evt.AgentId,
                    JsonUtils.TryGetStringValue(attributes, "chosenModel"),
                    JsonUtils.TryGetStringValue(attributes, "reasoningBucket"),
                    evt.Sequence ?? 0);
                return;
            }
            if (evt.Kind == TransformEventKinds.Agent.Model.Changed) {
                MoveEventModelContext(
                    connection,
                    transaction,
                    evt.TransformId,
                    evt.IterationId ?? 0,
                    evt.SessionId,
                    evt.AgentId,
                    JsonUtils.TryGetStringValue(attributes, "previousModel"),
                    JsonUtils.TryGetStringValue(attributes, "newModel"),
                    JsonUtils.TryGetStringValue(attributes, "reasoningEffort"),
                    evt.Sequence ?? 0);
                return;
            }
            IncrementEventModelUsage(
                connection,
                transaction,
                evt,
                attributes);
        }

        /// <summary>
        /// Removes temporary model attribution state from completed prior iterations.
        /// </summary>
        private static void DeletePriorEventModelContexts(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM event_model_contexts
                WHERE transform_id = $transform_id
                    AND iteration_id < $iteration_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Stores the current reasoning selection for one agent-scoped model.
        /// </summary>
        private static void UpsertEventModelContext(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string sessionId,
            string agentId,
            string model,
            string reasoningEffort,
            long sequence)
        {
            var modelKey = NormalizeEventModelKey(model);
            reasoningEffort = reasoningEffort.TrimToNull()?.ToLowerInvariant();
            if (modelKey is null || reasoningEffort is null) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_model_contexts (
                    transform_id, iteration_id, session_id, agent_id, model_key, reasoning_effort, updated_sequence)
                VALUES (
                    $transform_id, $iteration_id, $session_id, $agent_id, $model_key, $reasoning_effort, $updated_sequence)
                ON CONFLICT(transform_id, iteration_id, session_id, agent_id, model_key) DO UPDATE
                SET reasoning_effort = excluded.reasoning_effort,
                    updated_sequence = excluded.updated_sequence;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", iterationId);
            AddParameter(command, "$session_id", sessionId);
            AddParameter(command, "$agent_id", agentId ?? string.Empty);
            AddParameter(command, "$model_key", modelKey);
            AddParameter(command, "$reasoning_effort", reasoningEffort);
            AddParameter(command, "$updated_sequence", sequence);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Carries or replaces one agent's reasoning selection during a model change.
        /// </summary>
        private static void MoveEventModelContext(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            long iterationId,
            string sessionId,
            string agentId,
            string previousModel,
            string newModel,
            string reasoningEffort,
            long sequence)
        {
            var previousModelKey = NormalizeEventModelKey(previousModel);
            var nextModelKey = NormalizeEventModelKey(newModel);
            if (nextModelKey is null) {
                return;
            }
            if (reasoningEffort.TrimToNull() is null && previousModelKey is not null) {
                using var lookup = connection.CreateCommand();
                lookup.Transaction = transaction;
                lookup.CommandText = """
                    SELECT reasoning_effort
                    FROM event_model_contexts
                    WHERE transform_id = $transform_id
                        AND iteration_id = $iteration_id
                        AND session_id = $session_id
                        AND agent_id = $agent_id
                        AND model_key = $model_key;
                    """;
                AddParameter(lookup, "$transform_id", transformId);
                AddParameter(lookup, "$iteration_id", iterationId);
                AddParameter(lookup, "$session_id", sessionId);
                AddParameter(lookup, "$agent_id", agentId ?? string.Empty);
                AddParameter(lookup, "$model_key", previousModelKey);
                reasoningEffort = Convert.ToString(
                    lookup.ExecuteScalar(),
                    CultureInfo.InvariantCulture).TrimToNull();
            }
            if (previousModelKey is not null) {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM event_model_contexts
                    WHERE transform_id = $transform_id
                        AND iteration_id = $iteration_id
                        AND session_id = $session_id
                        AND agent_id = $agent_id
                        AND model_key = $model_key;
                    """;
                AddParameter(delete, "$transform_id", transformId);
                AddParameter(delete, "$iteration_id", iterationId);
                AddParameter(delete, "$session_id", sessionId);
                AddParameter(delete, "$agent_id", agentId ?? string.Empty);
                AddParameter(delete, "$model_key", previousModelKey);
                delete.ExecuteNonQuery();
            }
            UpsertEventModelContext(
                connection,
                transaction,
                transformId,
                iterationId,
                sessionId,
                agentId,
                nextModelKey,
                reasoningEffort,
                sequence);
        }

        /// <summary>
        /// Advances one persisted model-usage group using session-scoped reasoning context.
        /// </summary>
        private static void IncrementEventModelUsage(
            SqliteConnection connection,
            SqliteTransaction transaction,
            TransformEvent evt,
            JsonElement attributes)
        {
            var model = JsonUtils.TryGetStringValue(attributes, "model");
            var modelKey = NormalizeEventModelKey(model);
            if (modelKey is null) {
                return;
            }
            string reasoningEffort = null;
            if (!string.IsNullOrWhiteSpace(evt.SessionId)) {
                using var context = connection.CreateCommand();
                context.Transaction = transaction;
                context.CommandText = """
                    SELECT reasoning_effort
                    FROM event_model_contexts
                    WHERE transform_id = $transform_id
                        AND iteration_id = $iteration_id
                        AND session_id = $session_id
                        AND agent_id = $agent_id
                        AND model_key = $model_key;
                    """;
                AddParameter(context, "$transform_id", evt.TransformId);
                AddParameter(context, "$iteration_id", evt.IterationId ?? 0);
                AddParameter(context, "$session_id", evt.SessionId);
                AddParameter(context, "$agent_id", evt.AgentId ?? string.Empty);
                AddParameter(context, "$model_key", modelKey);
                reasoningEffort = Convert.ToString(
                    context.ExecuteScalar(),
                    CultureInfo.InvariantCulture).TrimToNull();
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_model_usage (
                    transform_id, iteration_id, model_key, model, reasoning_effort,
                    call_count, duration_ms, input_tokens, output_tokens, ai_credits)
                VALUES (
                    $transform_id, $iteration_id, $model_key, $model, $reasoning_effort,
                    1, $duration_ms, $input_tokens, $output_tokens, $ai_credits)
                ON CONFLICT(transform_id, iteration_id, model_key, reasoning_effort) DO UPDATE
                SET call_count = call_count + 1,
                    duration_ms = duration_ms + excluded.duration_ms,
                    input_tokens = input_tokens + excluded.input_tokens,
                    output_tokens = output_tokens + excluded.output_tokens,
                    ai_credits = ai_credits + excluded.ai_credits;
                """;
            AddParameter(command, "$transform_id", evt.TransformId);
            AddParameter(command, "$iteration_id", evt.IterationId ?? 0);
            AddParameter(command, "$model_key", modelKey);
            AddParameter(command, "$model", model);
            AddParameter(command, "$reasoning_effort", reasoningEffort ?? string.Empty);
            AddParameter(command, "$duration_ms", JsonUtils.TryGetInt64(attributes, "durationMs") ?? 0);
            AddParameter(command, "$input_tokens", JsonUtils.TryGetInt64(attributes, "inputTokens") ?? 0);
            AddParameter(command, "$output_tokens", JsonUtils.TryGetInt64(attributes, "outputTokens") ?? 0);
            AddParameter(
                command,
                "$ai_credits",
                (JsonUtils.TryGetDouble(attributes, "totalNanoAiu") ?? 0) / 1_000_000_000.0);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Normalizes one model id for lookup and grouping.
        /// </summary>
        private static string NormalizeEventModelKey(string model) =>
            model.TrimToNull()?.ToLowerInvariant();

        /// <summary>
        /// Reads a transform event row.
        /// </summary>
        private static TransformEvent ReadTransformEvent(SqliteDataReader reader, string transformName) =>
            new() {
                EventId = reader.IsDBNull(0) ? null : reader.GetString(0),
                TransformId = reader.GetString(1),
                TransformName = transformName,
                Sequence = reader.GetInt64(2),
                IterationId = reader.IsDBNull(3) || reader.GetInt64(3) == 0 ? null : reader.GetInt64(3),
                TargetId = reader.IsDBNull(4) ? null : reader.GetString(4),
                QueueItemId = reader.IsDBNull(5) ? null : reader.GetString(5),
                QueueAttempt = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                Pass = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                AgentId = reader.IsDBNull(8) ? null : reader.GetString(8),
                SessionId = reader.IsDBNull(9) ? null : reader.GetString(9),
                Kind = reader.GetString(10),
                Category = reader.IsDBNull(11) ? TransformEventTaxonomy.GetCategory(reader.GetString(10)) : reader.GetString(11),
                Severity = reader.IsDBNull(12) ? "info" : reader.GetString(12),
                Timestamp = ReadDateTimeOffset(reader, 13) ?? DateTimeOffset.UtcNow,
                Status = reader.IsDBNull(14) ? null : reader.GetString(14),
                Decision = reader.IsDBNull(15) ? null : reader.GetString(15),
                Summary = reader.IsDBNull(16) ? null : reader.GetString(16),
                Reason = reader.IsDBNull(17) ? null : reader.GetString(17),
                Content = reader.IsDBNull(18) ? null : reader.GetString(18),
                ContentTruncated = !reader.IsDBNull(19) && reader.GetInt32(19) != 0,
                AttributesJson = reader.IsDBNull(20) ? null : reader.GetString(20)
            };

        /// <summary>
        /// Normalizes event summaries as concise title text with backtick-delimited identities
        /// and without a terminal full stop.
        /// </summary>
        private static string NormalizeEventSummary(string summary)
        {
            summary = summary.TrimToNull();
            summary = NormalizeEventSummaryIdentifiers(summary);
            if (summary?.EndsWith('.') == true
                && !summary.EndsWith("...", StringComparison.Ordinal)) {
                summary = summary[..^1].TrimEnd().TrimToNull();
            }
            return summary;
        }

        /// <summary>
        /// Rewrites paired single-quoted identity spans without changing apostrophes in prose.
        /// </summary>
        private static string NormalizeEventSummaryIdentifiers(string summary)
        {
            if (summary is null || summary.IndexOf('\'') < 0) {
                return summary;
            }
            StringBuilder normalized = null;
            var openingQuote = -1;
            for (var index = 0; index < summary.Length; index++) {
                if (summary[index] != '\'') {
                    continue;
                }
                if (openingQuote < 0) {
                    if (index == 0 || !char.IsLetterOrDigit(summary[index - 1])) {
                        openingQuote = index;
                    }
                    continue;
                }
                if (index + 1 < summary.Length && char.IsLetterOrDigit(summary[index + 1])) {
                    continue;
                }
                normalized ??= new StringBuilder(summary);
                normalized[openingQuote] = '`';
                normalized[index] = '`';
                openingQuote = -1;
            }
            return normalized?.ToString() ?? summary;
        }

        /// <summary>
        /// Normalizes event severity to the supported values.
        /// </summary>
        private static string NormalizeEventSeverity(
            string kind,
            string severity,
            string status,
            string decision)
        {
            severity = severity.TrimToNull()?.ToLowerInvariant() ?? "info";
            status = status.TrimToNull()?.ToLowerInvariant();
            decision = decision.TrimToNull()?.ToLowerInvariant();
            if (string.Equals(
                    kind,
                    TransformEventKinds.Review.Claim.Rejected,
                    StringComparison.Ordinal)
                && status == "rejected") {
                return "warning";
            }
            if (status is "failed" or "rejected" or "error"
                || decision is "failed" or "rejected") {
                return "error";
            }
            if (status is "warning" or "unknown" or "blocked" || decision == "blocked") {
                return severity == "error" ? "error" : "warning";
            }
            return severity is "debug" or "info" or "warning" or "error"
                ? severity
                : "info";
        }
    }
}