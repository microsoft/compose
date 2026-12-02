////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_evidence_database.cs
//
//  Abstract:
//      Validation, issue, pattern, file, review, and evidence assessment persistence.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Compose.ChangeAnalysis;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// Validation, issue, pattern, file, review, and evidence assessment persistence.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Loads the comparison source retained with the latest explicit existing-change intake.
        /// </summary>
        internal TransformExistingChangeSource LoadExistingChangeSource(string transformId, string targetId)
        {
            using var lease = OpenConnectionLease();
            using var command = lease.Connection.CreateCommand();
            command.CommandText = """
                SELECT workspace_json
                FROM file_evidence_captures
                WHERE transform_id = $transform_id AND target_id = $target_id COLLATE NOCASE
                    AND source = $source
                ORDER BY event_sequence DESC
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$source", TransformFileEvidence.SourceExistingChanges);
            var json = command.ExecuteScalar() as string;
            return json is null
                ? null
                : JsonSerializer.Deserialize<TransformExistingChangeSource>(json, Settings.DefaultSerializerOptions)
                    ?? throw new InvalidDataException("Existing-change evidence has no comparison source.");
        }

        /// <summary>
        /// Loads the latest preview issue imports for the current saved contract.
        /// </summary>
        internal IReadOnlyList<TransformIssueCapture> LoadLatestScopeIssueCaptures(
            string transformId,
            bool includeSourceRecords = true) =>
            LoadScopeIssueCaptures(transformId, LoadContractMetadataOrDefault() is { } metadata
                ? metadata with { Revision = null } : null, includeSourceRecords);

        /// <summary>
        /// Loads issue imports belonging to the operation's pinned contract.
        /// </summary>
        internal IReadOnlyList<TransformIssueCapture> LoadLatestScopeIssueCaptures(
            Transform transform,
            bool includeSourceRecords = true) =>
            LoadScopeIssueCaptures(transform.Id, transform.ContractMetadata, includeSourceRecords);

        /// <summary>
        /// Reads issue imports for one contract identity through a consistent snapshot.
        /// </summary>
        private IReadOnlyList<TransformIssueCapture> LoadScopeIssueCaptures(
            string transformId, TransformContractMetadata contractMetadata, bool includeSourceRecords)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var captures = LoadLatestScopeIssueCaptures(
                connection,
                transformId,
                contractMetadata,
                includeSourceRecords: includeSourceRecords);
            snapshot.Commit();
            return captures;
        }

        /// <summary>
        /// Loads compact current issue evidence summaries for selected targets in one read.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadCurrentIssueEvidenceSummaries(
            Transform transform,
            IReadOnlyCollection<string> targetIds) =>
            LoadCurrentIssueEvidence(transform, targetIds, IssueEvidenceProjection.Summary);

        /// <summary>
        /// Loads current issue evidence with index fields but without grounding, quote, digest, or review payloads.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadCurrentIssueEvidenceIndex(
            Transform transform,
            IReadOnlyCollection<string> targetIds) =>
            LoadCurrentIssueEvidence(transform, targetIds, IssueEvidenceProjection.Index);

        /// <summary>
        /// Loads exact current issue evidence for selected targets and one issue identity.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadIssueEvidenceEntries(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            string issueKey)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(targetIds, nameof(targetIds));
            ArgumentException.ThrowIfNullOrWhiteSpace(issueKey, nameof(issueKey));
            var selectedIds = targetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ids = transform.Targets
                .Where(target => selectedIds.Contains(target.Id))
                .Select(target => target.Id)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(id => id, StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0) {
                return new Dictionary<string, TransformIssueEvidenceCapture>(StringComparer.OrdinalIgnoreCase);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var captures = LoadLatestIssueEvidenceCaptures(
                connection,
                transaction: null,
                transform.Id,
                ids,
                issueKey,
                IssueEvidenceProjection.Detail,
                includeGroundingLocations: false);
            snapshot.Commit();
            return captures;
        }

        /// <summary>
        /// Loads exact imported issue sources for selected targets and one issue identity.
        /// </summary>
        internal IReadOnlyList<TransformIssueCapture> LoadIssueEvidenceSources(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            string issueKey)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(targetIds, nameof(targetIds));
            ArgumentException.ThrowIfNullOrWhiteSpace(issueKey, nameof(issueKey));
            var selectedIds = targetIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selectedIds.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var captures = LoadLatestScopeIssueCaptures(
                connection,
                transform.Id,
                transform.ContractMetadata,
                selectedIds,
                issueKey,
                includeSourceRecords: true);
            snapshot.Commit();
            return captures;
        }

        /// <summary>
        /// Loads one projection of current issue evidence for selected targets.
        /// </summary>
        private IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadCurrentIssueEvidence(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            IssueEvidenceProjection projection)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(targetIds, nameof(targetIds));
            var selectedIds = targetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ids = transform.Targets
                .Where(target => selectedIds.Contains(target.Id))
                .Select(target => target.Id)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(id => id, StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0) {
                return new Dictionary<string, TransformIssueEvidenceCapture>(StringComparer.OrdinalIgnoreCase);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var captures = LoadLatestIssueEvidenceCaptures(
                connection,
                transaction: null,
                transform.Id,
                ids,
                issueKey: null,
                projection: projection,
                includeGroundingLocations: false);
            snapshot.Commit();
            return captures;
        }


        /// <summary>
        /// Records one evidence assessment with requirement, result, review request, and claim detail rows.
        /// </summary>
        internal TransformEvidenceAssessment RecordEvidenceAssessment(Transform transform, TransformEvidenceAssessment evidenceAssessment)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(evidenceAssessment, nameof(evidenceAssessment));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            InsertEvidenceAssessment(connection, transaction, transform, evidenceAssessment);
            transaction.Commit();
            return evidenceAssessment;
        }

        /// <summary>
        /// Records one derived issue evidence capture.
        /// </summary>
        internal TransformIssueEvidenceCapture RecordIssueEvidenceCapture(Transform transform, TransformIssueEvidenceCapture issueEvidenceCapture)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(issueEvidenceCapture, nameof(issueEvidenceCapture));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            InsertIssueEvidenceCapture(connection, transaction, transform.Id, issueEvidenceCapture);
            transaction.Commit();
            return issueEvidenceCapture;
        }

        /// <summary>
        /// Checks whether the exact semantic issue review input already completed without applying evidence.
        /// </summary>
        internal bool HasNoOpIssueReviewAttempt(Transform transform, TransformIssueReviewRequest request)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT 1
                FROM issue_review_attempts
                WHERE transform_id = $transform_id
                    AND target_id = $target_id
                    AND capture_id = $capture_id
                    AND input_hash = $input_hash
                    AND row_ordinals_hash = $row_ordinals_hash
                    AND applied_claim_count = 0
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", request.TargetId);
            AddParameter(command, "$capture_id", request.CaptureId);
            AddParameter(command, "$input_hash", request.InputHash);
            AddParameter(command, "$row_ordinals_hash", request.RowOrdinalsHash);
            return command.ExecuteScalar() is not null;
        }

        /// <summary>
        /// Records one completed semantic issue-review attempt.
        /// </summary>
        internal TransformIssueReviewAttempt RecordIssueReviewAttempt(Transform transform, TransformIssueReviewAttempt attempt)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(attempt, nameof(attempt));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            InsertIssueReviewAttempt(connection, transaction, transform.Id, attempt);
            transaction.Commit();
            return attempt;
        }

        /// <summary>
        /// Loads the latest evidence assessment for one target, when available.
        /// </summary>
        internal TransformEvidenceAssessment LoadLatestEvidenceAssessment(Transform transform, string targetId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var evidenceAssessment = LoadLatestEvidenceAssessment(connection, transform.Id, targetId);
            snapshot.Commit();
            return evidenceAssessment;
        }

        /// <summary>
        /// Loads the latest pattern-review assessment projection for selected targets.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformEvidenceAssessment> LoadLatestEvidenceReviewAssessments(
            Transform transform,
            IEnumerable<string> targetIds)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var ids = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0) {
                return new Dictionary<string, TransformEvidenceAssessment>(StringComparer.OrdinalIgnoreCase);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var assessments = LoadLatestEvidenceReviewAssessments(
                connection,
                transform.Id,
                ids);
            snapshot.Commit();
            return assessments;
        }

        /// <summary>
        /// Records structured issue import captures and derived target issue files with explicit contract provenance.
        /// </summary>
        internal IReadOnlyList<TransformIssueCapture> RecordScopeIssueCaptures(
            Transform transform,
            TransformContractMetadata contractMetadata,
            IReadOnlyList<TransformIssueCapture> captures)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var normalizedCaptures = (captures ?? [])
                .Where(capture => capture is not null)
                .ToList();
            if (normalizedCaptures.Count == 0) {
                return [];
            }
            if (contractMetadata is null) {
                throw new InvalidOperationException("Issue inputs require a saved contract.");
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var recorded = new List<TransformIssueCapture>();
            foreach (var capture in normalizedCaptures) {
                recorded.Add(InsertScopeIssueCapture(connection, transaction, transform.Id, contractMetadata, capture));
            }
            transaction.Commit();
            return recorded;
        }

        /// <summary>
        /// Records one measured validation observation and refreshes the latest target validation projection.
        /// </summary>
        internal TransformValidationResult RecordValidationObservation(
            Transform transform,
            TransformTarget target,
            TransformValidationObservation observation,
            TransformQueueClaim claim = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(observation, nameof(observation));
            var output = observation.Output.TrimToNull();
            var outputPath = observation.OutputPath.TrimToNull();
            if (outputPath is null && output is not null) {
                outputPath = TransformValidationOutputPolicy.EnsureOutputArtifact(transform, output);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
            var now = DateTime.UtcNow;
            var currentState = LoadTargetExecutionState(connection, transform.Id, target.Id);
            var normalized = observation with {
                ObservationId = observation.ObservationId.TrimToNull() ?? $"val_{Guid.NewGuid():N}",
                IterationId = observation.IterationId,
                TargetId = target.Id,
                SourceRevision = Math.Max(0, observation.SourceRevision ?? currentState.SourceRevision),
                ValidationId = StringUtils.ToKebabCase(observation.ValidationId),
                Name = observation.Name.TrimToNull(),
                ContractCommand = observation.ContractCommand.TrimToNull(),
                ActualCommand = observation.ActualCommand.TrimToNull()
                    ?? throw new InvalidDataException("Validation observation command is required."),
                NormalizedCommand = observation.NormalizedCommand.TrimToNull(),
                WorkingDirectory = observation.WorkingDirectory.TrimToNull(),
                MatchMethod = NormalizeValidationMatchMethod(observation.MatchMethod),
                Status = ValidateValidationStatus(observation.Status),
                StartedAt = observation.StartedAt == default ? now : observation.StartedAt.ToUniversalTime(),
                CompletedAt = observation.CompletedAt == default ? now : observation.CompletedAt.ToUniversalTime(),
                Output = output,
                OutputPath = outputPath,
                ToolName = observation.ToolName.TrimToNull(),
                ToolCallId = observation.ToolCallId.TrimToNull(),
                CaptureSource = observation.CaptureSource.TrimToNull() ?? "hook",
                AttributesJson = observation.AttributesJson.TrimToNull()
            };
            var completionEvent = InsertValidationEvent(
                connection,
                transaction,
                transform,
                normalized,
                normalized.Status is "rejected" ? TransformEventKinds.Evidence.Validation.Rejected : TransformEventKinds.Evidence.Validation.Completed);
            normalized = normalized with {
                CompletedEventSequence = completionEvent.Sequence,
                CompletedEventId = completionEvent.EventId
            };
            InsertValidationObservation(connection, transaction, transform.Id, normalized);
            var projection = CreateValidationProjection(normalized);
            var nextResults = MergeValidationProjection(currentState.LatestValidationResults ?? [], projection);
            var nextState = currentState with {
                LatestValidationResults = nextResults,
                LastValidationAt = normalized.CompletedAt,
                LastValidationPassed = nextResults.All(result => result.Passed),
                LastValidationSummary = FormatValidationSummary(nextResults),
                UpdatedAt = DateTime.UtcNow
            };
            SaveTargetExecutionState(connection, transaction, transform, target, nextState);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return projection;
        }

        /// <summary>
        /// Records the first edit-tool baseline snapshot for a target path and pass.
        /// </summary>
        internal bool TryRecordEditSnapshot(
            Transform transform,
            TransformTarget target,
            TransformEditSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));
            if (string.IsNullOrWhiteSpace(snapshot.Path)) {
                throw new ArgumentException("Edit snapshot path is required.", nameof(snapshot));
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO edit_snapshots (
                    transform_id,
                    target_id,
                    iteration_id,
                    pass,
                    path,
                    operation,
                    tool_name,
                    status,
                    skip_reason,
                    baseline_content,
                    baseline_exists,
                    baseline_sha256,
                    baseline_size,
                    limit_bytes,
                    captured_at)
                VALUES (
                    $transform_id,
                    $target_id,
                    $iteration_id,
                    $pass,
                    $path,
                    $operation,
                    $tool_name,
                    $status,
                    $skip_reason,
                    $baseline_content,
                    $baseline_exists,
                    $baseline_sha256,
                    $baseline_size,
                    $limit_bytes,
                    $captured_at);
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", target.Id);
            AddParameter(command, "$iteration_id", snapshot.IterationId ?? 0);
            AddParameter(command, "$pass", snapshot.Pass);
            AddParameter(command, "$path", PathUtils.Normalize(snapshot.Path));
            AddParameter(command, "$operation", snapshot.Operation.TrimToNull() ?? "modified");
            AddParameter(command, "$tool_name", snapshot.ToolName.TrimToNull());
            AddParameter(command, "$status", snapshot.Status.TrimToNull() ?? "captured");
            AddParameter(command, "$skip_reason", snapshot.SkipReason.TrimToNull());
            AddParameter(command, "$baseline_content", snapshot.BaselineContent);
            AddParameter(command, "$baseline_exists", snapshot.BaselineExists);
            AddParameter(command, "$baseline_sha256", snapshot.BaselineSha256.TrimToNull());
            AddParameter(command, "$baseline_size", snapshot.BaselineSize);
            AddParameter(command, "$limit_bytes", snapshot.LimitBytes);
            AddParameter(command, "$captured_at", snapshot.CapturedAt == default ? DateTime.UtcNow : snapshot.CapturedAt);
            var inserted = command.ExecuteNonQuery() > 0;
            transaction.Commit();
            return inserted;
        }

        /// <summary>
        /// Loads transient edit snapshots for one target pass.
        /// </summary>
        internal IReadOnlyList<TransformEditSnapshot> LoadEditSnapshots(
            Transform transform,
            string targetId,
            long? iterationId,
            int pass)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT iteration_id,
                    target_id,
                    pass,
                    path,
                    operation,
                    tool_name,
                    status,
                    skip_reason,
                    baseline_content,
                    baseline_exists,
                    baseline_sha256,
                    baseline_size,
                    limit_bytes,
                    captured_at
                FROM edit_snapshots
                WHERE transform_id = $transform_id
                    AND target_id = $target_id COLLATE NOCASE
                    AND pass = $pass
                    AND iteration_id = $iteration_id
                ORDER BY path COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$iteration_id", iterationId ?? 0);
            AddParameter(command, "$pass", pass);
            var rows = new List<TransformEditSnapshot>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new TransformEditSnapshot {
                    IterationId = reader.GetInt64(0) == 0 ? null : reader.GetInt64(0),
                    TargetId = reader.GetString(1),
                    Pass = reader.GetInt32(2),
                    Path = reader.GetString(3),
                    Operation = reader.GetString(4),
                    ToolName = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Status = reader.GetString(6),
                    SkipReason = reader.IsDBNull(7) ? null : reader.GetString(7),
                    BaselineContent = reader.IsDBNull(8) ? null : (byte[])reader["baseline_content"],
                    BaselineExists = reader.GetBoolean(9),
                    BaselineSha256 = reader.IsDBNull(10) ? null : reader.GetString(10),
                    BaselineSize = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                    LimitBytes = reader.IsDBNull(12) ? null : reader.GetInt64(12),
                    CapturedAt = ReadDateTime(reader, 13) ?? DateTime.MinValue
                });
            }
            snapshot.Commit();
            return rows;
        }

        /// <summary>
        /// Deletes transient edit snapshots after changed-file reconciliation consumes them.
        /// </summary>
        internal void DeleteEditSnapshots(
            Transform transform,
            string targetId,
            long? iterationId,
            int pass)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM edit_snapshots
                WHERE transform_id = $transform_id
                    AND target_id = $target_id COLLATE NOCASE
                    AND pass = $pass
                    AND iteration_id = $iteration_id;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$iteration_id", iterationId ?? 0);
            AddParameter(command, "$pass", pass);
            command.ExecuteNonQuery();
            transaction.Commit();
        }

        /// <summary>
        /// Loads normalized validation rows for requested targets.
        /// </summary>
        private static IReadOnlyDictionary<string, List<TransformValidationResult>> LoadValidationResults(
            SqliteConnection connection,
            string transformId,
            IReadOnlySet<string> targetIds,
            string validationId = null,
            string validationCommand = null,
            bool includeOutput = true)
        {
            var results = new Dictionary<string, List<TransformValidationResult>>(StringComparer.OrdinalIgnoreCase);
            if (targetIds.Count == 0) {
                return results;
            }
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                var outputProjection = includeOutput
                    ? "output, output_path"
                    : "NULL AS output, output_path";
                command.CommandText = $$"""
                    SELECT target_id,
                        source_observation_id,
                        source_event_sequence,
                        source_revision,
                        pass,
                        status,
                        validation_id,
                        name,
                        contract_command,
                        command,
                        passed,
                        exit_code,
                        completed_at,
                        match_method,
                        {{outputProjection}},
                        (output IS NOT NULL OR output_path IS NOT NULL) AS has_output
                    FROM target_validations
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                        AND ($validation_id IS NULL
                            OR validation_id = $validation_id COLLATE NOCASE
                            OR validation_id = $validation_command COLLATE NOCASE
                            OR contract_command = $validation_id COLLATE NOCASE
                            OR contract_command = $validation_command COLLATE NOCASE
                            OR command = $validation_id COLLATE NOCASE
                            OR command = $validation_command COLLATE NOCASE)
                    ORDER BY target_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$validation_id", validationId);
                AddParameter(command, "$validation_command", validationCommand);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    if (!results.TryGetValue(targetId, out var targetResults)) {
                        targetResults = [];
                        results[targetId] = targetResults;
                    }
                    targetResults.Add(new TransformValidationResult {
                        SourceObservationId = reader.IsDBNull(1) ? null : reader.GetString(1),
                        SourceEventSequence = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                        SourceRevision = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                        Pass = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                        Status = reader.IsDBNull(5) ? null : reader.GetString(5),
                        ValidationId = reader.IsDBNull(6) ? null : reader.GetString(6),
                        Name = reader.IsDBNull(7) ? null : reader.GetString(7),
                        ContractCommand = reader.IsDBNull(8) ? null : reader.GetString(8),
                        Command = reader.IsDBNull(9) ? null : reader.GetString(9),
                        Passed = !reader.IsDBNull(10) && reader.GetBoolean(10),
                        ExitCode = reader.IsDBNull(11) ? null : reader.GetInt32(11),
                        CompletedAt = ReadDateTime(reader, 12),
                        MatchMethod = reader.IsDBNull(13) ? null : reader.GetString(13),
                        Output = reader.IsDBNull(14) ? null : reader.GetString(14),
                        OutputPath = reader.IsDBNull(15) ? null : reader.GetString(15),
                        HasOutput = !reader.IsDBNull(16) && reader.GetBoolean(16)
                    });
                }
            }
            return results;
        }

        /// <summary>
        /// Loads latest issue evidence captures for requested targets.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadLatestIssueEvidenceCaptures(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyCollection<string> targetIds,
            string issueKey = null,
            IssueEvidenceProjection projection = IssueEvidenceProjection.Detail,
            bool includeGroundingLocations = true)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var results = new Dictionary<string, TransformIssueEvidenceCapture>(StringComparer.OrdinalIgnoreCase);
            var capturesById = new Dictionary<string, TransformIssueEvidenceCapture>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) {
                return results;
            }
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var targetPredicate = AddTargetIdPredicate(command, chunk, "issue.target_id");
                command.CommandText = $$"""
                    SELECT issue.capture_id,
                        issue.contract_revision,
                        issue.issue_capture_id,
                        issue.file_evidence_capture_id,
                        issue.target_id,
                        issue.execution_revision,
                        issue.source,
                        issue.status,
                        issue.captured_at,
                        issue.attributes_json,
                        file.event_sequence
                    FROM issue_evidence_captures AS issue
                    LEFT JOIN file_evidence_captures AS file
                        ON file.transform_id = issue.transform_id
                        AND file.capture_id = issue.file_evidence_capture_id
                    WHERE issue.transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY issue.target_id COLLATE NOCASE,
                        issue.execution_revision DESC,
                        issue.captured_at DESC,
                        issue.capture_id DESC;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(4);
                    if (results.ContainsKey(targetId)) {
                        continue;
                    }
                    var capture = new TransformIssueEvidenceCapture {
                        CaptureId = reader.GetString(0),
                        ContractRevision = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                        IssueCaptureId = reader.IsDBNull(2) ? null : reader.GetString(2),
                        FileEvidenceCaptureId = reader.IsDBNull(3) ? null : reader.GetString(3),
                        TargetId = targetId,
                        ExecutionRevision = reader.GetInt32(5),
                        Source = reader.GetString(6),
                        Status = reader.GetString(7),
                        CapturedAt = ReadDateTime(reader, 8) ?? DateTime.UtcNow,
                        AttributesJson = reader.IsDBNull(9) ? null : reader.GetString(9),
                        SourceEventSequence = reader.IsDBNull(10) ? null : reader.GetInt64(10)
                    };
                    results[targetId] = capture;
                    capturesById[capture.CaptureId] = capture;
                }
            }
            if (capturesById.Count == 0) {
                return results;
            }
            var rowsByCapture = LoadIssueEvidenceRows(
                connection,
                transaction,
                transformId,
                capturesById.Keys,
                issueKey: issueKey,
                projection: projection,
                includeGroundingLocations: includeGroundingLocations);
            return results.ToDictionary(
                pair => pair.Key,
                pair => pair.Value with {
                    Rows = rowsByCapture.GetValueOrDefault(pair.Value.CaptureId) ?? []
                },
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Counts normalized issue locations from each target's latest evidence capture.
        /// </summary>
        private static IReadOnlyDictionary<string, (int Resolved, int Unresolved, int Unverified)>
            LoadLatestIssueEvidenceCounts(
                SqliteConnection connection,
                string transformId,
                IReadOnlyCollection<string> targetIds)
        {
            var results = new Dictionary<string, (int Resolved, int Unresolved, int Unverified)>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk, "capture.target_id");
                command.CommandText = $$"""
                    WITH ranked_captures AS (
                        SELECT capture.capture_id,
                            capture.target_id,
                            ROW_NUMBER() OVER (
                                PARTITION BY capture.target_id COLLATE NOCASE
                                ORDER BY capture.execution_revision DESC,
                                    capture.captured_at DESC,
                                    capture.capture_id COLLATE BINARY DESC
                            ) AS row_rank
                        FROM issue_evidence_captures AS capture
                        WHERE capture.transform_id = $transform_id
                            AND {{targetPredicate}}
                    ),
                    locations AS (
                        SELECT latest.target_id,
                            CASE
                                WHEN MAX(CASE WHEN evidence.status = $unresolved COLLATE NOCASE THEN 1 ELSE 0 END) > 0
                                    THEN $unresolved
                                WHEN MAX(CASE WHEN evidence.status = $unverified COLLATE NOCASE THEN 1 ELSE 0 END) > 0
                                    THEN $unverified
                                ELSE $resolved
                            END AS status
                        FROM ranked_captures AS latest
                        INNER JOIN issue_evidence_rows AS evidence
                            ON evidence.transform_id = $transform_id
                            AND evidence.capture_id = latest.capture_id COLLATE BINARY
                        WHERE latest.row_rank = 1
                        GROUP BY latest.target_id COLLATE NOCASE,
                            COALESCE(
                                NULLIF(TRIM(evidence.fingerprint), ''),
                                NULLIF(TRIM(evidence.issue_id), ''),
                                NULLIF(TRIM(evidence.code), ''),
                                NULLIF(TRIM(evidence.message), ''),
                                NULLIF(TRIM(evidence.reason), ''),
                                'issue') COLLATE NOCASE,
                            COALESCE(TRIM(evidence.file_path), '') COLLATE NOCASE,
                            evidence.start_line,
                            evidence.end_line,
                            COALESCE(TRIM(evidence.message), '') COLLATE NOCASE
                    )
                    SELECT target_id,
                        SUM(CASE WHEN status = $resolved THEN 1 ELSE 0 END),
                        SUM(CASE WHEN status = $unresolved THEN 1 ELSE 0 END),
                        SUM(CASE WHEN status = $unverified THEN 1 ELSE 0 END)
                    FROM locations
                    GROUP BY target_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$resolved", TransformIssueEvidenceStatuses.Resolved);
                AddParameter(command, "$unresolved", TransformIssueEvidenceStatuses.Unresolved);
                AddParameter(command, "$unverified", TransformIssueEvidenceStatuses.Unverified);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    results[reader.GetString(0)] = (
                        reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                        reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                        reader.IsDBNull(3) ? 0 : reader.GetInt32(3));
                }
            }
            return results;
        }

        /// <summary>
        /// Loads issue evidence rows for capture ids.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformIssueEvidenceRow>> LoadIssueEvidenceRows(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IEnumerable<string> captureIds,
            string issueKey = null,
            IssueEvidenceProjection projection = IssueEvidenceProjection.Detail,
            bool includeGroundingLocations = true)
        {
            var rawIssueKey = issueKey?.StartsWith("issue:", StringComparison.OrdinalIgnoreCase) is true
                ? issueKey["issue:".Length..]
                : issueKey?.StartsWith("fingerprint:", StringComparison.OrdinalIgnoreCase) is true
                    ? issueKey["fingerprint:".Length..]
                    : issueKey;
            var columns = projection switch {
                IssueEvidenceProjection.Detail => """
                    capture_id,
                    ordinal,
                    target_id,
                    issue_capture_id,
                    issue_row_ordinal,
                    issue_id,
                    fingerprint,
                    file_path,
                    start_line,
                    start_column,
                    end_line,
                    end_column,
                    code,
                    severity,
                    category,
                    message,
                    status,
                    evidence_kind,
                    certainty,
                    reason,
                    diff_digest,
                    review_mode,
                    evidence_file_path,
                    evidence_start_line,
                    evidence_end_line,
                    evidence_quote,
                    review_explanation
                    """,
                IssueEvidenceProjection.Index => """
                    capture_id,
                    ordinal,
                    target_id,
                    issue_capture_id,
                    issue_row_ordinal,
                    issue_id,
                    fingerprint,
                    file_path,
                    start_line,
                    NULL AS start_column,
                    end_line,
                    NULL AS end_column,
                    code,
                    severity,
                    category,
                    message,
                    status,
                    evidence_kind,
                    certainty,
                    reason,
                    NULL AS diff_digest,
                    review_mode,
                    evidence_file_path,
                    evidence_start_line,
                    evidence_end_line,
                    NULL AS evidence_quote,
                    NULL AS review_explanation
                    """,
                IssueEvidenceProjection.Summary => """
                    capture_id,
                    ordinal,
                    target_id,
                    issue_capture_id,
                    issue_row_ordinal,
                    issue_id,
                    fingerprint,
                    file_path,
                    start_line,
                    NULL AS start_column,
                    end_line,
                    NULL AS end_column,
                    code,
                    NULL AS severity,
                    NULL AS category,
                    message,
                    status,
                    NULL AS evidence_kind,
                    NULL AS certainty,
                    reason,
                    NULL AS diff_digest,
                    NULL AS review_mode,
                    NULL AS evidence_file_path,
                    NULL AS evidence_start_line,
                    NULL AS evidence_end_line,
                    NULL AS evidence_quote,
                    NULL AS review_explanation
                    """,
                _ => throw new ArgumentOutOfRangeException(nameof(projection), projection, null)
            };
            var rows = new Dictionary<string, List<TransformIssueEvidenceRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in (captureIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Chunk(TargetIdPredicateChunkSize)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var capturePredicate = AddCaptureIdPredicate(command, [.. chunk]);
                command.CommandText = $$"""
                    SELECT {{columns}}
                    FROM issue_evidence_rows
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                        AND ($issue_key IS NULL
                            OR code = $issue_key COLLATE NOCASE
                            OR issue_id = $raw_issue_key COLLATE NOCASE
                            OR fingerprint = $raw_issue_key COLLATE NOCASE)
                    ORDER BY capture_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$issue_key", issueKey);
                AddParameter(command, "$raw_issue_key", rawIssueKey);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!rows.TryGetValue(captureId, out var captureRows)) {
                        captureRows = [];
                        rows[captureId] = captureRows;
                    }
                    captureRows.Add(new TransformIssueEvidenceRow {
                        Ordinal = reader.GetInt32(1),
                        TargetId = reader.GetString(2),
                        IssueCaptureId = reader.GetString(3),
                        IssueRowOrdinal = reader.GetInt32(4),
                        IssueId = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Fingerprint = reader.IsDBNull(6) ? null : reader.GetString(6),
                        FilePath = reader.GetString(7),
                        StartLine = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        StartColumn = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        EndLine = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                        EndColumn = reader.IsDBNull(11) ? null : reader.GetInt32(11),
                        Code = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Severity = reader.IsDBNull(13) ? null : reader.GetString(13),
                        Category = reader.IsDBNull(14) ? null : reader.GetString(14),
                        Message = reader.IsDBNull(15) ? null : reader.GetString(15),
                        Status = reader.GetString(16),
                        EvidenceKind = reader.IsDBNull(17) ? TransformIssueEvidenceKinds.None : reader.GetString(17),
                        Certainty = reader.IsDBNull(18) ? null : reader.GetString(18),
                        Reason = reader.IsDBNull(19) ? null : reader.GetString(19),
                        DiffDigest = reader.IsDBNull(20) ? null : reader.GetString(20),
                        ReviewMode = reader.IsDBNull(21) ? TransformReviewModes.Deterministic : reader.GetString(21),
                        EvidenceFilePath = reader.IsDBNull(22) ? null : reader.GetString(22),
                        EvidenceStartLine = reader.IsDBNull(23) ? null : reader.GetInt32(23),
                        EvidenceEndLine = reader.IsDBNull(24) ? null : reader.GetInt32(24),
                        EvidenceQuote = reader.IsDBNull(25) ? null : reader.GetString(25),
                        ReviewExplanation = reader.IsDBNull(26) ? null : reader.GetString(26)
                    });
                }
            }
            var groundings = includeGroundingLocations
                ? LoadIssueEvidenceRowGroundings(connection, transformId, rows.Keys)
                : new Dictionary<string, IReadOnlyList<TransformIssueGroundingLocation>>(StringComparer.OrdinalIgnoreCase);
            return rows.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformIssueEvidenceRow>)[.. pair.Value.Select(row =>
                    row with {
                        GroundingLocations = groundings.GetValueOrDefault(IssueEvidenceRowGroundingKey(pair.Key, row.Ordinal)) ?? []
                    })],
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Issue-evidence SQL projection for current read models.
        /// </summary>
        private enum IssueEvidenceProjection
        {
            /// <summary>
            /// Identity, location, message, status, and reason fields used by aggregate summaries.
            /// </summary>
            Summary,

            /// <summary>
            /// Summary fields plus filter and presentation metadata used by evidence indexes.
            /// </summary>
            Index,

            /// <summary>
            /// Complete row fields used by focused details and execution workflows.
            /// </summary>
            Detail
        }

        /// <summary>
        /// Loads structured issue evidence row grounding dependencies.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformIssueGroundingLocation>> LoadIssueEvidenceRowGroundings(
            SqliteConnection connection,
            string transformId,
            IEnumerable<string> captureIds)
        {
            var results = new Dictionary<string, List<TransformIssueGroundingLocation>>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in (captureIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Chunk(TargetIdPredicateChunkSize)) {
                using var command = connection.CreateCommand();
                var capturePredicate = AddCaptureIdPredicate(command, [.. chunk]);
                command.CommandText = $$"""
                    SELECT capture_id,
                        evidence_row_ordinal,
                        ordinal,
                        grounding_location_id,
                        diff_id,
                        anchors_json,
                        diff_side,
                        file_path,
                        start_line,
                        end_line,
                        quote,
                        diff_digest
                    FROM issue_evidence_row_groundings
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                    ORDER BY capture_id COLLATE NOCASE, evidence_row_ordinal, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    var rowOrdinal = reader.GetInt32(1);
                    var key = IssueEvidenceRowGroundingKey(captureId, rowOrdinal);
                    if (!results.TryGetValue(key, out var locations)) {
                        locations = [];
                        results[key] = locations;
                    }
                    locations.Add(new TransformIssueGroundingLocation {
                        GroundingLocationId = reader.IsDBNull(3) ? null : reader.GetString(3),
                        DiffId = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Anchors = ReadJsonStringList(reader, 5),
                        DiffSide = reader.IsDBNull(6) ? null : reader.GetString(6),
                        FilePath = reader.IsDBNull(7) ? null : reader.GetString(7),
                        StartLine = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        EndLine = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        Quote = reader.IsDBNull(10) ? null : reader.GetString(10),
                        DiffDigest = reader.IsDBNull(11) ? null : reader.GetString(11)
                    });
                }
            }
            return results.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformIssueGroundingLocation>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Creates a key for issue evidence row grounding lookup.
        /// </summary>
        private static string IssueEvidenceRowGroundingKey(string captureId, int rowOrdinal) =>
            $"{captureId}\u001f{rowOrdinal.ToString(CultureInfo.InvariantCulture)}";

        /// <summary>
        /// Reads a serialized JSON string list from a result column.
        /// </summary>
        private static IReadOnlyList<string> ReadJsonStringList(SqliteDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal)
                ? []
                : JsonSerializer.Deserialize<List<string>>(reader.GetString(ordinal), Settings.DefaultSerializerOptions) ?? [];

        /// <summary>
        /// Loads compact health for the latest changed-file evidence capture per requested target.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformFileEvidenceHealth> LoadLatestFileEvidenceHealth(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var results = new Dictionary<string, TransformFileEvidenceHealth>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) {
                return results;
            }
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id,
                        source,
                        status,
                        error_code,
                        error_message,
                        changed_file_count,
                        baseline_change_count,
                        final_change_count,
                        preexisting_unchanged_count,
                        captured_at
                    FROM file_evidence_captures
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE,
                        COALESCE(event_sequence, 0) DESC,
                        captured_at DESC,
                        capture_id DESC;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    if (results.ContainsKey(targetId)) {
                        continue;
                    }
                    results[targetId] = new TransformFileEvidenceHealth {
                        Source = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Status = reader.IsDBNull(2) ? null : reader.GetString(2),
                        ReasonCode = reader.IsDBNull(3) ? null : reader.GetString(3),
                        Summary = reader.IsDBNull(4) ? null : reader.GetString(4),
                        ChangedFileCount = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                        BaselineChangeCount = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
                        FinalChangeCount = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
                        PreexistingUnchangedCount = reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
                        CapturedAt = ReadDateTime(reader, 9)
                    };
                }
            }
            return results;
        }

        /// <summary>
        /// Loads the latest file-evidence execution revision for each requested target.
        /// </summary>
        /// <param name="connection">Open transform database connection.</param>
        /// <param name="transformId">Transform whose evidence revisions are loaded.</param>
        /// <param name="targetIds">Targets whose latest revisions are loaded.</param>
        /// <returns>Latest file-evidence revision keyed by target id.</returns>
        private static IReadOnlyDictionary<string, int> LoadLatestFileEvidenceRevisions(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id, execution_revision
                    FROM file_evidence_captures
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE,
                        COALESCE(event_sequence, 0) DESC,
                        captured_at DESC,
                        capture_id DESC;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    if (!results.ContainsKey(targetId)) {
                        results[targetId] = reader.GetInt32(1);
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Loads latest changed-file evidence capture metadata with historical per-file rows for requested targets.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformFileEvidenceSnapshot> LoadLatestFileEvidenceCaptures(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds,
            bool includeHistoricalRows = false,
            bool includePatchContent = true)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var results = new Dictionary<string, TransformFileEvidenceSnapshot>(StringComparer.OrdinalIgnoreCase);
            var captureHeadersById = new Dictionary<string, TransformFileEvidenceSnapshot>(StringComparer.OrdinalIgnoreCase);
            var resultCapturesById = new Dictionary<string, TransformFileEvidenceSnapshot>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) {
                return results;
            }
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT capture_id,
                        target_id,
                        iteration_id,
                        pass,
                        execution_revision,
                        event_sequence,
                        source,
                        status,
                        requested_mode,
                        actual_mode,
                        base_branch,
                        changed_file_count,
                        baseline_change_count,
                        final_change_count,
                        preexisting_unchanged_count,
                        workspace_json,
                        error_code,
                        error_message,
                        captured_at
                    FROM file_evidence_captures
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE,
                        COALESCE(event_sequence, 0) DESC,
                        captured_at DESC,
                        capture_id DESC;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    var targetId = reader.GetString(1);
                    if (!includeHistoricalRows && results.ContainsKey(targetId)) {
                        continue;
                    }
                    var capture = CreateFileEvidenceSnapshot(reader);
                    if (!results.TryGetValue(targetId, out var resultCapture)) {
                        resultCapture = capture;
                        results[targetId] = resultCapture;
                    }
                    captureHeadersById[captureId] = capture;
                    resultCapturesById[captureId] = resultCapture;
                }
            }
            if (captureHeadersById.Count == 0) {
                return results;
            }
            foreach (var chunk in captureHeadersById.Keys.Chunk(TargetIdPredicateChunkSize)) {
                using var command = connection.CreateCommand();
                var capturePredicate = AddCaptureIdPredicate(command, [.. chunk]);
                var diffColumn = includePatchContent ? "diff" : "NULL";
                command.CommandText = $$"""
                    SELECT capture_id,
                        ordinal,
                        path,
                        old_path,
                        change_type,
                        {{diffColumn}},
                        diff_digest,
                        hunks_json,
                        added_line_count,
                        deleted_line_count,
                        file_sha256,
                        file_size,
                        language,
                        extension,
                        evidence_status,
                        reason_code,
                        attributes_json
                    FROM file_evidence_changes
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                    ORDER BY capture_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!captureHeadersById.TryGetValue(captureId, out var captureHeader)
                        || !resultCapturesById.TryGetValue(captureId, out var resultCapture)) {
                        continue;
                    }
                    resultCapture.Changes.Add(new TransformFileEvidenceSnapshotChange {
                        Ordinal = reader.GetInt32(1),
                        Path = reader.GetString(2),
                        OldPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                        ChangeType = Enum.TryParse<FileChangeKind>(reader.IsDBNull(4) ? null : reader.GetString(4), out var changeType)
                            ? changeType
                            : FileChangeKind.Modified,
                        Diff = reader.IsDBNull(5) ? null : reader.GetString(5),
                        DiffDigest = reader.IsDBNull(6) ? null : reader.GetString(6),
                        HunksJson = reader.IsDBNull(7) ? null : reader.GetString(7),
                        AddedLineCount = reader.GetInt32(8),
                        DeletedLineCount = reader.GetInt32(9),
                        FileSha256 = reader.IsDBNull(10) ? null : reader.GetString(10),
                        FileSize = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                        Language = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Extension = reader.IsDBNull(13) ? null : reader.GetString(13),
                        EvidenceStatus = reader.GetString(14),
                        ReasonCode = reader.IsDBNull(15) ? null : reader.GetString(15),
                        AttributesJson = reader.IsDBNull(16) ? null : reader.GetString(16),
                        CaptureId = captureId,
                        IterationId = captureHeader.IterationId,
                        Pass = captureHeader.Pass,
                        ExecutionRevision = captureHeader.ExecutionRevision,
                        EventSequence = captureHeader.EventSequence,
                        Source = captureHeader.Source,
                        Status = captureHeader.Status,
                        BaseBranch = captureHeader.BaseBranch,
                        CapturedAt = captureHeader.CapturedAt
                    });
                }
            }
            return results;
        }

        /// <summary>
        /// Creates one changed-file evidence capture header from the current reader row.
        /// </summary>
        private static TransformFileEvidenceSnapshot CreateFileEvidenceSnapshot(SqliteDataReader reader) =>
            new() {
                IterationId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                TargetId = reader.GetString(1),
                Pass = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                CaptureId = reader.GetString(0),
                ExecutionRevision = reader.GetInt32(4),
                EventSequence = reader.IsDBNull(5) ? null : reader.GetInt64(5),
                Source = reader.GetString(6),
                Status = reader.GetString(7),
                RequestedMode = reader.IsDBNull(8) ? null : reader.GetString(8),
                ActualMode = reader.IsDBNull(9) ? null : reader.GetString(9),
                BaseBranch = reader.IsDBNull(10) ? null : reader.GetString(10),
                ChangedFileCount = reader.GetInt32(11),
                BaselineChangeCount = reader.GetInt32(12),
                FinalChangeCount = reader.GetInt32(13),
                PreexistingUnchangedCount = reader.GetInt32(14),
                WorkspaceJson = reader.IsDBNull(15) ? null : reader.GetString(15),
                ErrorCode = reader.IsDBNull(16) ? null : reader.GetString(16),
                ErrorMessage = reader.IsDBNull(17) ? null : reader.GetString(17),
                CapturedAt = ReadDateTime(reader, 18) ?? DateTime.UtcNow,
                Changes = []
            };

        /// <summary>
        /// Loads only the assessment facts needed by the Evidence pattern projection.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformEvidenceAssessment>
            LoadLatestEvidenceReviewAssessments(
                SqliteConnection connection,
                string transformId,
                IReadOnlyCollection<string> targetIds)
        {
            var assessmentsById = new Dictionary<string, TransformEvidenceAssessment>(
                StringComparer.Ordinal);
            foreach (var chunk in ChunkOrdinalIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddOrdinalIdPredicate(
                    command,
                    chunk,
                    "target_id",
                    "review_assessment_target");
                command.CommandText = $$"""
                    WITH ranked AS (
                        SELECT evidence_assessment_id,
                               target_id,
                               iteration_id,
                               pass,
                               execution_revision,
                               requirement_set_id,
                               input_hash,
                               file_capture_id,
                               status,
                               requirement_count,
                               resolved_count,
                               unresolved_count,
                               unverified_count,
                               rejected_claim_count,
                               created_at,
                               ROW_NUMBER() OVER (
                                   PARTITION BY target_id
                                   ORDER BY execution_revision DESC, created_at DESC, rowid DESC
                               ) AS rank
                        FROM evidence_assessments
                        WHERE transform_id = $transform_id
                          AND {{targetPredicate}}
                    )
                    SELECT evidence_assessment_id,
                           iteration_id,
                           pass,
                           execution_revision,
                           requirement_set_id,
                           input_hash,
                           file_capture_id,
                           status,
                           requirement_count,
                           resolved_count,
                           unresolved_count,
                           unverified_count,
                           rejected_claim_count,
                           created_at,
                           target_id
                    FROM ranked
                    WHERE rank = 1;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var assessment = ReadEvidenceAssessmentHeader(
                        reader,
                        transformId,
                        reader.GetString(14));
                    assessmentsById[assessment.EvidenceAssessmentId] = assessment;
                }
            }
            if (assessmentsById.Count == 0) {
                return new Dictionary<string, TransformEvidenceAssessment>(
                    StringComparer.OrdinalIgnoreCase);
            }
            var requirementIdsByClaim = new Dictionary<(string AssessmentId, string ClaimId), List<string>>();
            var observationsByClaim = new Dictionary<
                (string AssessmentId, string ClaimId),
                List<TransformPatternReviewObservation>>();
            var anchorsByObservation = new Dictionary<
                (string AssessmentId, string ClaimId, string ObservationId),
                List<string>>();
            foreach (var chunk in ChunkOrdinalIds(assessmentsById.Keys)) {
                LoadEvidenceReviewAssessmentRequirements(
                    connection,
                    transformId,
                    chunk,
                    assessmentsById);
                LoadEvidenceReviewAssessmentClaims(
                    connection,
                    transformId,
                    chunk,
                    assessmentsById);
                LoadEvidenceReviewClaimRequirements(
                    connection,
                    transformId,
                    chunk,
                    requirementIdsByClaim);
                LoadEvidenceReviewObservationAnchors(
                    connection,
                    transformId,
                    chunk,
                    anchorsByObservation);
                LoadEvidenceReviewObservations(
                    connection,
                    transformId,
                    chunk,
                    observationsByClaim,
                    anchorsByObservation);
            }
            foreach (var assessment in assessmentsById.Values) {
                for (var index = 0; index < assessment.ReviewClaims.Count; index++) {
                    var claim = assessment.ReviewClaims[index];
                    var key = (assessment.EvidenceAssessmentId, claim.ClaimId);
                    var requirementIds = requirementIdsByClaim.GetValueOrDefault(key);
                    if (requirementIds is not { Count: > 0 }) {
                        requirementIds = [.. (claim.RequirementIds ?? [])
                            .Concat(string.IsNullOrWhiteSpace(claim.RequirementId)
                                ? Array.Empty<string>()
                                : [claim.RequirementId])
                            .Select(requirementId => requirementId?.Trim())
                            .Where(requirementId => !string.IsNullOrWhiteSpace(requirementId))
                            .Distinct(StringComparer.OrdinalIgnoreCase)];
                    }
                    assessment.ReviewClaims[index] = claim with {
                        RequirementId = requirementIds.FirstOrDefault(),
                        RequirementIds = requirementIds,
                        Observations = observationsByClaim.GetValueOrDefault(key) ?? []
                    };
                }
            }
            return assessmentsById.Values.ToDictionary(
                assessment => assessment.TargetId,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads evidence requirements for a bounded set of assessment identities.
        /// </summary>
        private static void LoadEvidenceReviewAssessmentRequirements(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> assessmentIds,
            IReadOnlyDictionary<string, TransformEvidenceAssessment> assessments)
        {
            using var command = connection.CreateCommand();
            var assessmentPredicate = AddOrdinalIdPredicate(
                command,
                assessmentIds,
                "evidence_assessment_id",
                "review_requirement_assessment");
            command.CommandText = $$"""
                SELECT evidence_assessment_id,
                       requirement_id,
                       ordinal,
                       pattern_instance_id,
                       pattern_id,
                       pattern_role,
                       operation,
                       form,
                       form_role,
                       kind,
                       expected_presence,
                       capability,
                       question,
                       status,
                       basis,
                       summary,
                       reason
                FROM evidence_assessment_requirements
                WHERE transform_id = $transform_id
                  AND {{assessmentPredicate}}
                ORDER BY evidence_assessment_id, ordinal, requirement_id COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                if (assessments.TryGetValue(reader.GetString(0), out var assessment)) {
                    assessment.Requirements.Add(ReadEvidenceRequirement(reader, offset: 1));
                }
            }
        }

        /// <summary>
        /// Loads pattern-review claims for a bounded set of assessment identities.
        /// </summary>
        private static void LoadEvidenceReviewAssessmentClaims(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> assessmentIds,
            IReadOnlyDictionary<string, TransformEvidenceAssessment> assessments)
        {
            using var command = connection.CreateCommand();
            var assessmentPredicate = AddOrdinalIdPredicate(
                command,
                assessmentIds,
                "evidence_assessment_id",
                "review_claim_assessment");
            command.CommandText = $$"""
                SELECT evidence_assessment_id,
                       claim_id,
                       request_id,
                       input_hash,
                       requirement_id,
                       requirement_ids_json,
                       status,
                       evidence_spans_json,
                       file_path,
                       line_number,
                       diff_side,
                       quote,
                       diff_digest,
                       rationale,
                       confidence,
                       validation_status,
                       rejection_reason
                FROM pattern_review_claims
                WHERE transform_id = $transform_id
                  AND {{assessmentPredicate}}
                ORDER BY evidence_assessment_id, claim_id COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var assessmentId = reader.GetString(0);
                if (assessments.TryGetValue(assessmentId, out var assessment)) {
                    assessment.ReviewClaims.Add(
                        ReadPatternReviewClaim(reader, assessmentId, offset: 1));
                }
            }
        }

        /// <summary>
        /// Loads normalized claim requirements for a bounded set of assessments.
        /// </summary>
        private static void LoadEvidenceReviewClaimRequirements(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> assessmentIds,
            IDictionary<(string AssessmentId, string ClaimId), List<string>> requirements)
        {
            using var command = connection.CreateCommand();
            var assessmentPredicate = AddOrdinalIdPredicate(
                command,
                assessmentIds,
                "evidence_assessment_id",
                "review_claim_scope_assessment");
            command.CommandText = $$"""
                SELECT evidence_assessment_id, claim_id, requirement_id
                FROM pattern_review_claim_requirements
                WHERE transform_id = $transform_id
                  AND {{assessmentPredicate}}
                ORDER BY evidence_assessment_id, claim_id COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!requirements.TryGetValue(key, out var values)) {
                    values = [];
                    requirements[key] = values;
                }
                values.Add(reader.GetString(2));
            }
        }

        /// <summary>
        /// Loads observation anchors for a bounded set of assessments.
        /// </summary>
        private static void LoadEvidenceReviewObservationAnchors(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> assessmentIds,
            IDictionary<(string AssessmentId, string ClaimId, string ObservationId), List<string>> anchors)
        {
            using var command = connection.CreateCommand();
            var assessmentPredicate = AddOrdinalIdPredicate(
                command,
                assessmentIds,
                "evidence_assessment_id",
                "review_anchor_assessment");
            command.CommandText = $$"""
                SELECT evidence_assessment_id, claim_id, observation_id, anchor
                FROM pattern_review_observation_anchors
                WHERE transform_id = $transform_id
                  AND {{assessmentPredicate}}
                ORDER BY evidence_assessment_id, claim_id COLLATE NOCASE,
                         observation_id COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = (
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2));
                if (!anchors.TryGetValue(key, out var values)) {
                    values = [];
                    anchors[key] = values;
                }
                values.Add(reader.GetString(3));
            }
        }

        /// <summary>
        /// Loads pattern-review observations for a bounded set of assessments.
        /// </summary>
        private static void LoadEvidenceReviewObservations(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> assessmentIds,
            IDictionary<(string AssessmentId, string ClaimId), List<TransformPatternReviewObservation>> observations,
            IReadOnlyDictionary<(string AssessmentId, string ClaimId, string ObservationId), List<string>> anchors)
        {
            using var command = connection.CreateCommand();
            var assessmentPredicate = AddOrdinalIdPredicate(
                command,
                assessmentIds,
                "evidence_assessment_id",
                "review_observation_assessment");
            command.CommandText = $$"""
                SELECT evidence_assessment_id,
                       claim_id,
                       observation_id,
                       requirement_id,
                       pattern_id,
                       pattern_role,
                       form,
                       form_role,
                       basis,
                       status,
                       diff_id,
                       file_path,
                       start_line,
                       end_line,
                       diff_side,
                       quote,
                       diff_digest,
                       rationale
                FROM pattern_review_observations
                WHERE transform_id = $transform_id
                  AND {{assessmentPredicate}}
                ORDER BY evidence_assessment_id, claim_id COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var assessmentId = reader.GetString(0);
                var claimId = reader.GetString(1);
                var observationId = reader.GetString(2);
                var key = (assessmentId, claimId);
                if (!observations.TryGetValue(key, out var values)) {
                    values = [];
                    observations[key] = values;
                }
                values.Add(ReadPatternReviewObservation(
                    reader,
                    observationId,
                    anchors.GetValueOrDefault((assessmentId, claimId, observationId)) ?? [],
                    offset: 3));
            }
        }

        /// <summary>
        /// Reads one assessment header from the shared query projection.
        /// </summary>
        private static TransformEvidenceAssessment ReadEvidenceAssessmentHeader(
            SqliteDataReader reader,
            string transformId,
            string targetId) =>
            new() {
                TransformId = transformId,
                EvidenceAssessmentId = reader.GetString(0),
                TargetId = targetId,
                IterationId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Pass = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                ExecutionRevision = reader.GetInt32(3),
                RequirementSetId = reader.GetString(4),
                InputHash = reader.GetString(5),
                FileCaptureId = reader.IsDBNull(6) ? null : reader.GetString(6),
                Status = reader.GetString(7),
                CreatedAt = ReadDateTime(reader, 13) ?? DateTime.UtcNow,
                Requirements = [],
                Results = [],
                ReviewRequests = [],
                ReviewClaims = []
            };

        /// <summary>
        /// Reads one evidence requirement from the shared query projection.
        /// </summary>
        private static TransformEvidenceRequirement ReadEvidenceRequirement(
            SqliteDataReader reader,
            int offset = 0) =>
            new() {
                RequirementId = reader.GetString(offset),
                Ordinal = reader.GetInt32(offset + 1),
                PatternInstanceId = reader.IsDBNull(offset + 2) ? null : reader.GetString(offset + 2),
                PatternId = reader.GetString(offset + 3),
                PatternRole = reader.IsDBNull(offset + 4) ? null : reader.GetString(offset + 4),
                Operation = reader.IsDBNull(offset + 5) ? null : reader.GetString(offset + 5),
                Form = reader.IsDBNull(offset + 6) ? null : reader.GetString(offset + 6),
                FormRole = reader.IsDBNull(offset + 7) ? null : reader.GetString(offset + 7),
                Kind = reader.IsDBNull(offset + 8) ? null : reader.GetString(offset + 8),
                ExpectedPresence = reader.IsDBNull(offset + 9) ? null : reader.GetString(offset + 9),
                Capability = reader.IsDBNull(offset + 10) ? null : reader.GetString(offset + 10),
                Question = reader.IsDBNull(offset + 11) ? null : reader.GetString(offset + 11),
                Status = reader.GetString(offset + 12),
                Basis = reader.IsDBNull(offset + 13) ? null : reader.GetString(offset + 13),
                Summary = reader.IsDBNull(offset + 14) ? null : reader.GetString(offset + 14),
                Reason = reader.IsDBNull(offset + 15) ? null : reader.GetString(offset + 15)
            };

        /// <summary>
        /// Reads one pattern-review claim from the shared query projection.
        /// </summary>
        private static TransformPatternReviewClaim ReadPatternReviewClaim(
            SqliteDataReader reader,
            string evidenceAssessmentId,
            int offset = 0) =>
            new() {
                ClaimId = reader.GetString(offset),
                RequestId = reader.IsDBNull(offset + 1) ? null : reader.GetString(offset + 1),
                InputHash = reader.IsDBNull(offset + 2) ? null : reader.GetString(offset + 2),
                RequirementId = reader.GetString(offset + 3),
                RequirementIds = reader.IsDBNull(offset + 4)
                    ? []
                    : JsonSerializer.Deserialize<List<string>>(
                        reader.GetString(offset + 4),
                        Settings.DefaultSerializerOptions) ?? [],
                Status = reader.IsDBNull(offset + 5) ? null : reader.GetString(offset + 5),
                EvidenceSpans = reader.IsDBNull(offset + 6)
                    ? []
                    : JsonSerializer.Deserialize<List<TransformPatternReviewEvidenceSpan>>(
                        reader.GetString(offset + 6),
                        Settings.DefaultSerializerOptions) ?? [],
                FilePath = reader.IsDBNull(offset + 7) ? null : reader.GetString(offset + 7),
                LineNumber = reader.IsDBNull(offset + 8) ? null : reader.GetInt32(offset + 8),
                DiffSide = reader.IsDBNull(offset + 9) ? null : reader.GetString(offset + 9),
                Quote = reader.IsDBNull(offset + 10) ? null : reader.GetString(offset + 10),
                DiffDigest = reader.IsDBNull(offset + 11) ? null : reader.GetString(offset + 11),
                Rationale = reader.IsDBNull(offset + 12) ? null : reader.GetString(offset + 12),
                Confidence = reader.IsDBNull(offset + 13) ? null : reader.GetString(offset + 13),
                ValidationStatus = reader.IsDBNull(offset + 14) ? null : reader.GetString(offset + 14),
                RejectionReason = reader.IsDBNull(offset + 15) ? null : reader.GetString(offset + 15),
                EvidenceAssessmentId = evidenceAssessmentId
            };

        /// <summary>
        /// Reads one pattern-review observation from the shared query projection.
        /// </summary>
        private static TransformPatternReviewObservation ReadPatternReviewObservation(
            SqliteDataReader reader,
            string observationId,
            IReadOnlyList<string> anchors,
            int offset = 0) =>
            new() {
                ObservationId = observationId,
                RequirementId = reader.IsDBNull(offset) ? null : reader.GetString(offset),
                PatternId = reader.IsDBNull(offset + 1) ? null : reader.GetString(offset + 1),
                PatternRole = reader.IsDBNull(offset + 2) ? null : reader.GetString(offset + 2),
                Form = reader.IsDBNull(offset + 3) ? null : reader.GetString(offset + 3),
                FormRole = reader.IsDBNull(offset + 4) ? null : reader.GetString(offset + 4),
                Basis = reader.IsDBNull(offset + 5) ? null : reader.GetString(offset + 5),
                Status = reader.IsDBNull(offset + 6) ? null : reader.GetString(offset + 6),
                EvidenceSpan = new TransformPatternReviewEvidenceSpan {
                    DiffId = reader.IsDBNull(offset + 7) ? null : reader.GetString(offset + 7),
                    Anchors = anchors,
                    FilePath = reader.IsDBNull(offset + 8) ? null : reader.GetString(offset + 8),
                    LineNumber = reader.IsDBNull(offset + 9) ? null : reader.GetInt32(offset + 9),
                    DiffSide = reader.IsDBNull(offset + 11) ? null : reader.GetString(offset + 11),
                    Quote = reader.IsDBNull(offset + 12) ? null : reader.GetString(offset + 12),
                    DiffDigest = reader.IsDBNull(offset + 13) ? null : reader.GetString(offset + 13)
                },
                FilePath = reader.IsDBNull(offset + 8) ? null : reader.GetString(offset + 8),
                StartLineNumber = reader.IsDBNull(offset + 9) ? null : reader.GetInt32(offset + 9),
                EndLineNumber = reader.IsDBNull(offset + 10) ? null : reader.GetInt32(offset + 10),
                DiffSide = reader.IsDBNull(offset + 11) ? null : reader.GetString(offset + 11),
                Quote = reader.IsDBNull(offset + 12) ? null : reader.GetString(offset + 12),
                DiffDigest = reader.IsDBNull(offset + 13) ? null : reader.GetString(offset + 13),
                Rationale = reader.IsDBNull(offset + 14) ? null : reader.GetString(offset + 14)
            };

        /// <summary>
        /// Loads the latest persisted evidence assessment and its detail rows.
        /// </summary>
        private static TransformEvidenceAssessment LoadLatestEvidenceAssessment(
            SqliteConnection connection,
            string transformId,
            string targetId,
            string patternId = null)
        {
            string evidenceAssessmentId = null;
            TransformEvidenceAssessment evidenceAssessment = null;
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT evidence_assessment_id, iteration_id, pass, execution_revision, requirement_set_id, input_hash, file_capture_id,
                           status, requirement_count, resolved_count, unresolved_count, unverified_count, rejected_claim_count, created_at
                    FROM evidence_assessments
                    WHERE transform_id = $transform_id
                      AND target_id = $target_id
                    ORDER BY execution_revision DESC, created_at DESC, rowid DESC
                    LIMIT 1;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$target_id", targetId);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) {
                    return null;
                }
                evidenceAssessmentId = reader.GetString(0);
                evidenceAssessment = ReadEvidenceAssessmentHeader(
                    reader,
                    transformId,
                    targetId);
            }
            if (evidenceAssessment is null) {
                return null;
            }
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT requirement_id, ordinal, pattern_instance_id, pattern_id, pattern_role, operation, form, form_role, kind,
                           expected_presence, capability, question, status, basis, summary, reason
                    FROM evidence_assessment_requirements
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                      AND ($pattern_id IS NULL OR pattern_id = $pattern_id COLLATE NOCASE)
                    ORDER BY ordinal, requirement_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$pattern_id", patternId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    evidenceAssessment.Requirements.Add(ReadEvidenceRequirement(reader));
                }
            }
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT result_id, requirement_id, result_kind, status, basis, match_count, file_count, summary, evidence_json
                    FROM evidence_assessment_results
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                      AND ($pattern_id IS NULL OR EXISTS (
                          SELECT 1
                          FROM evidence_assessment_requirements requirement
                          WHERE requirement.transform_id = evidence_assessment_results.transform_id
                            AND requirement.evidence_assessment_id = evidence_assessment_results.evidence_assessment_id
                            AND requirement.requirement_id = evidence_assessment_results.requirement_id
                            AND requirement.pattern_id = $pattern_id COLLATE NOCASE
                      ))
                    ORDER BY result_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$pattern_id", patternId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    evidenceAssessment.Results.Add(new TransformAssessmentResult {
                        ResultId = reader.GetString(0),
                        RequirementId = reader.GetString(1),
                        ResultKind = reader.GetString(2),
                        Status = reader.GetString(3),
                        Basis = reader.IsDBNull(4) ? null : reader.GetString(4),
                        MatchCount = reader.GetInt32(5),
                        FileCount = reader.GetInt32(6),
                        Summary = reader.IsDBNull(7) ? null : reader.GetString(7),
                        EvidenceJson = reader.IsDBNull(8) ? null : reader.GetString(8)
                    });
                }
            }
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT request_id, target_id, input_hash, reason, requirement_ids_json, status
                    FROM pattern_review_requests
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                    ORDER BY request_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var requirementIdsJson = reader.GetString(4);
                    evidenceAssessment.ReviewRequests.Add(new TransformPatternReviewRequest {
                        RequestId = reader.GetString(0),
                        TargetId = reader.GetString(1),
                        InputHash = reader.GetString(2),
                        Reason = reader.IsDBNull(3) ? null : reader.GetString(3),
                        RequirementIds = JsonSerializer.Deserialize<List<string>>(requirementIdsJson, Settings.DefaultSerializerOptions) ?? [],
                        Status = reader.GetString(5)
                    });
                }
            }
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id, request_id, input_hash, requirement_id, requirement_ids_json, status, evidence_spans_json, file_path, line_number, diff_side, quote, diff_digest,
                           rationale, confidence, validation_status, rejection_reason
                    FROM pattern_review_claims
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                      AND ($pattern_id IS NULL
                          OR EXISTS (
                              SELECT 1
                              FROM evidence_assessment_requirements requirement
                              WHERE requirement.transform_id = pattern_review_claims.transform_id
                                AND requirement.evidence_assessment_id = pattern_review_claims.evidence_assessment_id
                                AND requirement.requirement_id = pattern_review_claims.requirement_id
                                AND requirement.pattern_id = $pattern_id COLLATE NOCASE
                          )
                          OR EXISTS (
                              SELECT 1
                              FROM pattern_review_claim_requirements scope
                              JOIN evidence_assessment_requirements requirement
                                ON requirement.transform_id = scope.transform_id
                                AND requirement.evidence_assessment_id = scope.evidence_assessment_id
                                AND requirement.requirement_id = scope.requirement_id
                              WHERE scope.transform_id = pattern_review_claims.transform_id
                                AND scope.evidence_assessment_id = pattern_review_claims.evidence_assessment_id
                                AND scope.claim_id = pattern_review_claims.claim_id
                                AND requirement.pattern_id = $pattern_id COLLATE NOCASE
                          ))
                    ORDER BY claim_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$pattern_id", patternId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    evidenceAssessment.ReviewClaims.Add(
                        ReadPatternReviewClaim(reader, evidenceAssessmentId));
                }
            }
            LoadPatternReviewClaimRequirements(connection, transformId, evidenceAssessmentId, evidenceAssessment.ReviewClaims);
            LoadPatternReviewClaimObservations(connection, transformId, evidenceAssessmentId, evidenceAssessment.ReviewClaims);
            LoadPatternReviewClaimScopes(connection, transformId, evidenceAssessmentId, evidenceAssessment.ReviewClaims);
            return evidenceAssessment;
        }

        /// <summary>
        /// Loads normalized pattern-review claim scope rows.
        /// </summary>
        private static void LoadPatternReviewClaimRequirements(
            SqliteConnection connection,
            string transformId,
            string evidenceAssessmentId,
            IReadOnlyList<TransformPatternReviewClaim> claims)
        {
            if (claims is not { Count: > 0 }) {
                return;
            }
            var scopeMap = claims.ToDictionary(claim => claim.ClaimId, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id, requirement_id
                    FROM pattern_review_claim_requirements
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                    ORDER BY claim_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var claimId = reader.GetString(0);
                    if (scopeMap.TryGetValue(claimId, out var requirementIds)) {
                        requirementIds.Add(reader.GetString(1));
                    }
                }
            }
            for (var index = 0; index < claims.Count; index++) {
                var claim = claims[index];
                if (!scopeMap.TryGetValue(claim.ClaimId, out var requirementIds) || requirementIds.Count == 0) {
                    requirementIds = [.. (claim.RequirementIds ?? [])
                        .Concat(string.IsNullOrWhiteSpace(claim.RequirementId) ? Array.Empty<string>() : [claim.RequirementId])
                        .Select(requirementId => requirementId?.Trim())
                        .Where(requirementId => !string.IsNullOrWhiteSpace(requirementId))
                        .Distinct(StringComparer.OrdinalIgnoreCase)];
                }
                if (claims is List<TransformPatternReviewClaim> mutableClaims) {
                    mutableClaims[index] = claim with {
                        RequirementId = requirementIds.FirstOrDefault(),
                        RequirementIds = requirementIds
                    };
                }
            }
        }

        /// <summary>
        /// Loads normalized pattern-review observations and anchors.
        /// </summary>
        private static void LoadPatternReviewClaimObservations(
            SqliteConnection connection,
            string transformId,
            string evidenceAssessmentId,
            IReadOnlyList<TransformPatternReviewClaim> claims)
        {
            if (claims is not { Count: > 0 }) {
                return;
            }
            var observationMap = claims.ToDictionary(claim => claim.ClaimId, _ => new List<TransformPatternReviewObservation>(), StringComparer.OrdinalIgnoreCase);
            var anchorsByObservation = LoadPatternReviewObservationAnchors(connection, transformId, evidenceAssessmentId);
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id, observation_id, requirement_id, pattern_id, pattern_role, form, form_role, basis, status,
                           diff_id, file_path, start_line, end_line, diff_side, quote, diff_digest, rationale
                    FROM pattern_review_observations
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                    ORDER BY claim_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var claimId = reader.GetString(0);
                    if (!observationMap.TryGetValue(claimId, out var observations)) {
                        continue;
                    }
                    var observationId = reader.GetString(1);
                    var anchors = anchorsByObservation.GetValueOrDefault(CreatePatternReviewObservationKey(claimId, observationId)) ?? [];
                    observations.Add(ReadPatternReviewObservation(
                        reader,
                        observationId,
                        anchors,
                        offset: 2));
                }
            }
            if (claims is List<TransformPatternReviewClaim> mutableClaims) {
                for (var index = 0; index < mutableClaims.Count; index++) {
                    var claim = mutableClaims[index];
                    mutableClaims[index] = claim with {
                        Observations = observationMap.GetValueOrDefault(claim.ClaimId) ?? []
                    };
                }
            }
        }

        /// <summary>
        /// Loads pattern-review observation anchors keyed by claim and observation id.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<string>> LoadPatternReviewObservationAnchors(
            SqliteConnection connection,
            string transformId,
            string evidenceAssessmentId)
        {
            var anchors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT claim_id, observation_id, anchor
                FROM pattern_review_observation_anchors
                WHERE transform_id = $transform_id
                  AND evidence_assessment_id = $evidence_assessment_id
                ORDER BY claim_id COLLATE NOCASE, observation_id COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var key = CreatePatternReviewObservationKey(reader.GetString(0), reader.GetString(1));
                if (!anchors.TryGetValue(key, out var values)) {
                    values = [];
                    anchors[key] = values;
                }
                values.Add(reader.GetString(2));
            }
            return anchors.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads reviewed scopes for pattern-review claims.
        /// </summary>
        private static void LoadPatternReviewClaimScopes(
            SqliteConnection connection,
            string transformId,
            string evidenceAssessmentId,
            IReadOnlyList<TransformPatternReviewClaim> claims)
        {
            if (claims is not { Count: > 0 }) {
                return;
            }
            var scopeItems = LoadPatternReviewScopeItems(connection, transformId, evidenceAssessmentId);
            var scopes = new Dictionary<string, TransformPatternReviewScope>(StringComparer.OrdinalIgnoreCase);
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id, complete, rationale
                    FROM pattern_review_scopes
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id
                    ORDER BY claim_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var claimId = reader.GetString(0);
                    var items = scopeItems.GetValueOrDefault(claimId) ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    scopes[claimId] = new TransformPatternReviewScope {
                        Complete = reader.GetInt32(1) != 0,
                        Files = items.GetValueOrDefault("file") ?? [],
                        Globs = items.GetValueOrDefault("glob") ?? [],
                        Symbols = items.GetValueOrDefault("symbol") ?? [],
                        Searches = items.GetValueOrDefault("search") ?? [],
                        Rationale = reader.IsDBNull(2) ? null : reader.GetString(2)
                    };
                }
            }
            if (claims is List<TransformPatternReviewClaim> mutableClaims) {
                for (var index = 0; index < mutableClaims.Count; index++) {
                    var claim = mutableClaims[index];
                    mutableClaims[index] = claim with {
                        ReviewedScope = scopes.GetValueOrDefault(claim.ClaimId)
                    };
                }
            }
        }

        /// <summary>
        /// Loads reviewed-scope items grouped by claim id and kind.
        /// </summary>
        private static IReadOnlyDictionary<string, Dictionary<string, List<string>>> LoadPatternReviewScopeItems(
            SqliteConnection connection,
            string transformId,
            string evidenceAssessmentId)
        {
            var items = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT claim_id, item_kind, item_value
                FROM pattern_review_scope_items
                WHERE transform_id = $transform_id
                  AND evidence_assessment_id = $evidence_assessment_id
                ORDER BY claim_id COLLATE NOCASE, item_kind COLLATE NOCASE, ordinal;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                var claimId = reader.GetString(0);
                var kind = reader.GetString(1);
                if (!items.TryGetValue(claimId, out var byKind)) {
                    byKind = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    items[claimId] = byKind;
                }
                if (!byKind.TryGetValue(kind, out var values)) {
                    values = [];
                    byKind[kind] = values;
                }
                values.Add(reader.GetString(2));
            }
            return items;
        }

        /// <summary>
        /// Creates the grouping key for persisted pattern-review observation anchors.
        /// </summary>
        private static string CreatePatternReviewObservationKey(string claimId, string observationId) =>
            string.Join('\u001f', claimId ?? string.Empty, observationId ?? string.Empty);

        /// <summary>
        /// Inserts a validation lifecycle event row.
        /// </summary>
        private static TransformEvent InsertValidationEvent(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformValidationObservation observation,
            string kind)
        {
            var evt = new TransformEvent {
                EventId = $"evt_{Guid.NewGuid():N}",
                TransformId = transform.Id,
                TransformName = transform.Name,
                Sequence = QueryNextEventSequence(connection, transaction, transform.Id),
                Timestamp = DateTimeOffset.UtcNow,
                Kind = kind,
                Category = TransformEventTaxonomy.GetCategory(kind),
                IterationId = observation.IterationId,
                TargetId = observation.TargetId,
                Pass = observation.Pass,
                Severity = observation.Status is "passed" ? "debug" : "warning",
                Status = observation.Status,
                Summary = observation.ActualCommand,
                Reason = observation.Status is "passed"
                    ? "Validation passed"
                    : "Validation failed",
                AttributesJson = AddValidationEventAttributes(observation.AttributesJson, observation)
            };
            evt = InsertEvent(connection, transaction, evt);
            return evt;
        }

        /// <summary>
        /// Adds persisted validation metadata to the caller-provided event attribute payload.
        /// </summary>
        private static string AddValidationEventAttributes(string attributesJson, TransformValidationObservation observation)
        {
            var attributes = new JsonObject();
            var normalized = attributesJson.TrimToNull();
            if (normalized is not null) {
                var node = JsonNode.Parse(normalized);
                if (node is not JsonObject parsed) {
                    throw new InvalidDataException("Validation event attributes must be a JSON object.");
                }
                attributes = parsed;
            }
            attributes["sourceRevision"] = observation.SourceRevision;
            return attributes.ToJsonString(Settings.DefaultSerializerOptions);
        }

        /// <summary>
        /// Inserts a file evidence capture event, capture row, and per-file evidence rows.
        /// </summary>
        private static TransformFileEvidenceCapture InsertFileEvidenceCapture(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TransformFileEvidenceCapture capture,
            int executionRevision)
        {
            var normalized = capture with {
                CaptureId = capture.CaptureId.TrimToNull() ?? $"fec_{Guid.NewGuid():N}",
                IterationId = capture.IterationId,
                TargetId = target.Id,
                ExecutionRevision = executionRevision,
                Source = capture.Source.TrimToNull() ?? TransformFileEvidence.SourceWorkspaceDiff,
                Status = capture.Status.TrimToNull() ?? TransformFileEvidence.StatusCaptured,
                RequestedMode = capture.RequestedMode.TrimToNull(),
                ActualMode = capture.ActualMode.TrimToNull(),
                BaseBranch = capture.BaseBranch.TrimToNull(),
                WorkspaceJson = capture.WorkspaceJson.TrimToNull(),
                ErrorCode = capture.ErrorCode.TrimToNull(),
                ErrorMessage = capture.ErrorMessage.TrimToNull(),
                CapturedAt = capture.CapturedAt == default ? DateTime.UtcNow : capture.CapturedAt.ToUniversalTime(),
                Changes = capture.Changes ?? []
            };
            var evt = CreateFileEvidenceEvent(transform, normalized);
            evt = evt with {
                Sequence = QueryNextEventSequence(connection, transaction, transform.Id)
            };
            evt = InsertEvent(connection, transaction, evt);
            normalized = normalized with {
                EventSequence = evt.Sequence
            };
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO file_evidence_captures (
                        transform_id,
                        capture_id,
                        target_id,
                        iteration_id,
                        pass,
                        execution_revision,
                        event_sequence,
                        source,
                        status,
                        requested_mode,
                        actual_mode,
                        base_branch,
                        changed_file_count,
                        baseline_change_count,
                        final_change_count,
                        preexisting_unchanged_count,
                        workspace_json,
                        error_code,
                        error_message,
                        captured_at)
                    VALUES (
                        $transform_id,
                        $capture_id,
                        $target_id,
                        $iteration_id,
                        $pass,
                        $execution_revision,
                        $event_sequence,
                        $source,
                        $status,
                        $requested_mode,
                        $actual_mode,
                        $base_branch,
                        $changed_file_count,
                        $baseline_change_count,
                        $final_change_count,
                        $preexisting_unchanged_count,
                        $workspace_json,
                        $error_code,
                        $error_message,
                        $captured_at);
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$capture_id", normalized.CaptureId);
                AddParameter(command, "$target_id", normalized.TargetId);
                AddParameter(command, "$iteration_id", normalized.IterationId);
                AddParameter(command, "$pass", normalized.Pass);
                AddParameter(command, "$execution_revision", normalized.ExecutionRevision);
                AddParameter(command, "$event_sequence", normalized.EventSequence);
                AddParameter(command, "$source", normalized.Source);
                AddParameter(command, "$status", normalized.Status);
                AddParameter(command, "$requested_mode", normalized.RequestedMode);
                AddParameter(command, "$actual_mode", normalized.ActualMode);
                AddParameter(command, "$base_branch", normalized.BaseBranch);
                AddParameter(command, "$changed_file_count", normalized.ChangedFileCount);
                AddParameter(command, "$baseline_change_count", normalized.BaselineChangeCount);
                AddParameter(command, "$final_change_count", normalized.FinalChangeCount);
                AddParameter(command, "$preexisting_unchanged_count", normalized.PreexistingUnchangedCount);
                AddParameter(command, "$workspace_json", normalized.WorkspaceJson);
                AddParameter(command, "$error_code", normalized.ErrorCode);
                AddParameter(command, "$error_message", normalized.ErrorMessage);
                AddParameter(command, "$captured_at", normalized.CapturedAt);
                command.ExecuteNonQuery();
            }
            foreach (var change in normalized.Changes.OrderBy(change => change.Ordinal)) {
                InsertFileEvidenceChange(connection, transaction, transform.Id, normalized.CaptureId, change);
            }
            return normalized;
        }

        /// <summary>
        /// Inserts one issue evidence capture and its row-level projections.
        /// </summary>
        private static void InsertIssueEvidenceCapture(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformIssueEvidenceCapture capture)
        {
            var normalized = capture with {
                CaptureId = capture.CaptureId.TrimToNull() ?? $"sec_{Guid.NewGuid():N}",
                Source = capture.Source.TrimToNull() ?? "file-evidence",
                Status = capture.Status.TrimToNull() ?? TransformIssueEvidenceCaptureStatuses.Captured,
                CapturedAt = capture.CapturedAt == default ? DateTime.UtcNow : capture.CapturedAt.ToUniversalTime(),
                Rows = capture.Rows ?? []
            };
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO issue_evidence_captures (
                        transform_id,
                        capture_id,
                        contract_revision,
                        issue_capture_id,
                        file_evidence_capture_id,
                        target_id,
                        execution_revision,
                        source,
                        status,
                        issue_count,
                        unresolved_count,
                        diff_count,
                        review_count,
                        uncertain_count,
                        unverified_count,
                        captured_at,
                        attributes_json)
                    VALUES (
                        $transform_id,
                        $capture_id,
                        $contract_revision,
                        $issue_capture_id,
                        $file_evidence_capture_id,
                        $target_id,
                        $execution_revision,
                        $source,
                        $status,
                        $issue_count,
                        $unresolved_count,
                        $diff_count,
                        $review_count,
                        $uncertain_count,
                        $unverified_count,
                        $captured_at,
                        $attributes_json);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$capture_id", normalized.CaptureId);
                AddParameter(command, "$contract_revision", normalized.ContractRevision);
                AddParameter(command, "$issue_capture_id", normalized.IssueCaptureId);
                AddParameter(command, "$file_evidence_capture_id", normalized.FileEvidenceCaptureId);
                AddParameter(command, "$target_id", normalized.TargetId);
                AddParameter(command, "$execution_revision", normalized.ExecutionRevision);
                AddParameter(command, "$source", normalized.Source);
                AddParameter(command, "$status", normalized.Status);
                AddParameter(command, "$issue_count", normalized.IssueCount);
                AddParameter(command, "$unresolved_count", normalized.UnresolvedCount);
                AddParameter(command, "$diff_count", normalized.DiffCount);
                AddParameter(command, "$review_count", normalized.ReviewCount);
                AddParameter(command, "$uncertain_count", normalized.UncertainCount);
                AddParameter(command, "$unverified_count", normalized.UnverifiedCount);
                AddParameter(command, "$captured_at", normalized.CapturedAt);
                AddParameter(command, "$attributes_json", normalized.AttributesJson);
                command.ExecuteNonQuery();
            }
            foreach (var row in normalized.Rows.OrderBy(row => row.Ordinal)) {
                InsertIssueEvidenceRow(connection, transaction, transformId, normalized.CaptureId, row);
            }
        }

        /// <summary>
        /// Inserts one semantic issue-review attempt.
        /// </summary>
        private static void InsertIssueReviewAttempt(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformIssueReviewAttempt attempt)
        {
            var rowOrdinals = attempt.RowOrdinals ?? [];
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO issue_review_attempts (
                    transform_id,
                    request_id,
                    target_id,
                    capture_id,
                    input_hash,
                    row_ordinals_hash,
                    row_ordinals_json,
                    pass,
                    applied_claim_count,
                    rejected_claim_count,
                    unknown_claim_count,
                    completed_at)
                VALUES (
                    $transform_id,
                    $request_id,
                    $target_id,
                    $capture_id,
                    $input_hash,
                    $row_ordinals_hash,
                    $row_ordinals_json,
                    $pass,
                    $applied_claim_count,
                    $rejected_claim_count,
                    $unknown_claim_count,
                    $completed_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$request_id", attempt.RequestId);
            AddParameter(command, "$target_id", attempt.TargetId);
            AddParameter(command, "$capture_id", attempt.CaptureId);
            AddParameter(command, "$input_hash", attempt.InputHash);
            AddParameter(command, "$row_ordinals_hash", attempt.RowOrdinalsHash);
            AddParameter(command, "$row_ordinals_json", JsonSerializer.Serialize(rowOrdinals, Settings.DefaultSerializerOptions));
            AddParameter(command, "$pass", attempt.Pass);
            AddParameter(command, "$applied_claim_count", attempt.AppliedClaimCount);
            AddParameter(command, "$rejected_claim_count", attempt.RejectedClaimCount);
            AddParameter(command, "$unknown_claim_count", attempt.UnknownClaimCount);
            AddParameter(command, "$completed_at", attempt.CompletedAt == default ? DateTime.UtcNow : attempt.CompletedAt.ToUniversalTime());
            command.ExecuteNonQuery();
            DeleteIssueReviewLedgerForAttempt(connection, transaction, transformId, attempt.RequestId);
            InsertIssueReviewGroups(connection, transaction, transformId, attempt);
            InsertIssueReviewClaims(connection, transaction, transformId, attempt);
        }

        /// <summary>
        /// Deletes durable issue-review ledger rows for a replaced attempt.
        /// </summary>
        private static void DeleteIssueReviewLedgerForAttempt(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string requestId)
        {
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_claim_rows", transformId, requestId);
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_claim_row_groundings", transformId, requestId);
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_claim_locations", transformId, requestId);
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_claims", transformId, requestId);
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_group_rows", transformId, requestId);
            DeleteIssueReviewAttemptChildRows(connection, transaction, "issue_review_groups", transformId, requestId);
        }

        /// <summary>
        /// Deletes child ledger rows from a known issue-review table.
        /// </summary>
        private static void DeleteIssueReviewAttemptChildRows(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string tableName,
            string transformId,
            string requestId)
        {
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = $"""
                    DELETE FROM {tableName}
                    WHERE transform_id = $transform_id
                        AND request_id = $request_id;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$request_id", requestId);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts durable issue-review groups for one attempt.
        /// </summary>
        private static void InsertIssueReviewGroups(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformIssueReviewAttempt attempt)
        {
            foreach (var group in attempt.Groups ?? []) {
                if (group is null || string.IsNullOrWhiteSpace(group.GroupId)) {
                    continue;
                }
                using (var command = connection.CreateCommand()) {
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT OR REPLACE INTO issue_review_groups (
                            transform_id,
                            request_id,
                            group_id,
                            group_key,
                            row_ordinals_json,
                            sample_row_ordinals_json,
                            summary)
                        VALUES (
                            $transform_id,
                            $request_id,
                            $group_id,
                            $group_key,
                            $row_ordinals_json,
                            $sample_row_ordinals_json,
                            $summary);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$request_id", attempt.RequestId);
                    AddParameter(command, "$group_id", group.GroupId);
                    AddParameter(command, "$group_key", group.GroupKey.TrimToNull() ?? group.GroupId);
                    AddParameter(command, "$row_ordinals_json", JsonSerializer.Serialize(group.RowOrdinals ?? [], Settings.DefaultSerializerOptions));
                    AddParameter(command, "$sample_row_ordinals_json", JsonSerializer.Serialize(group.SampleRowOrdinals ?? [], Settings.DefaultSerializerOptions));
                    AddParameter(command, "$summary", group.Summary);
                    command.ExecuteNonQuery();
                }
                foreach (var rowOrdinal in group.RowOrdinals ?? []) {
                    InsertIssueReviewGroupRow(connection, transaction, transformId, attempt.RequestId, group.GroupId, rowOrdinal);
                }
            }
        }

        /// <summary>
        /// Inserts one durable issue-review group membership row.
        /// </summary>
        private static void InsertIssueReviewGroupRow(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string requestId,
            string groupId,
            int rowOrdinal)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO issue_review_group_rows (
                    transform_id,
                    request_id,
                    group_id,
                    row_ordinal)
                VALUES (
                    $transform_id,
                    $request_id,
                    $group_id,
                    $row_ordinal);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$request_id", requestId);
            AddParameter(command, "$group_id", groupId);
            AddParameter(command, "$row_ordinal", rowOrdinal);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts durable issue-review claims for one attempt.
        /// </summary>
        private static void InsertIssueReviewClaims(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformIssueReviewAttempt attempt)
        {
            foreach (var claim in attempt.Claims ?? []) {
                if (claim is null || string.IsNullOrWhiteSpace(claim.ClaimId)) {
                    continue;
                }
                using (var command = connection.CreateCommand()) {
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT OR REPLACE INTO issue_review_claims (
                            transform_id,
                            request_id,
                            claim_id,
                            target_id,
                            capture_id,
                            input_hash,
                            verdict,
                            row_ordinals_json,
                            validation_status,
                            rejection_reason,
                            explanation,
                            created_at)
                        VALUES (
                            $transform_id,
                            $request_id,
                            $claim_id,
                            $target_id,
                            $capture_id,
                            $input_hash,
                            $verdict,
                            $row_ordinals_json,
                            $validation_status,
                            $rejection_reason,
                            $explanation,
                            $created_at);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$request_id", attempt.RequestId);
                    AddParameter(command, "$claim_id", claim.ClaimId);
                    AddParameter(command, "$target_id", attempt.TargetId);
                    AddParameter(command, "$capture_id", claim.CaptureId.TrimToNull() ?? attempt.CaptureId);
                    AddParameter(command, "$input_hash", claim.InputHash.TrimToNull() ?? attempt.InputHash);
                    AddParameter(command, "$verdict", claim.Verdict.TrimToNull() ?? TransformReviewVerdicts.Unknown);
                    AddParameter(command, "$row_ordinals_json", JsonSerializer.Serialize(claim.RowOrdinals ?? [], Settings.DefaultSerializerOptions));
                    AddParameter(command, "$validation_status", claim.ValidationStatus);
                    AddParameter(command, "$rejection_reason", claim.RejectionReason);
                    AddParameter(command, "$explanation", claim.Explanation);
                    AddParameter(command, "$created_at", attempt.CompletedAt == default ? DateTime.UtcNow : attempt.CompletedAt.ToUniversalTime());
                    command.ExecuteNonQuery();
                }
                foreach (var rowOrdinal in claim.RowOrdinals ?? []) {
                    InsertIssueReviewClaimRow(connection, transaction, transformId, attempt.RequestId, claim.ClaimId, rowOrdinal);
                }
                foreach (var rowGrounding in claim.RowGroundings ?? []) {
                    InsertIssueReviewClaimRowGrounding(connection, transaction, transformId, attempt.RequestId, claim.ClaimId, rowGrounding);
                }
                var locations = claim.GroundingLocations ?? [];
                for (var index = 0; index < locations.Count; index++) {
                    InsertIssueReviewClaimLocation(connection, transaction, transformId, attempt.RequestId, claim.ClaimId, index, locations[index]);
                }
            }
        }

        /// <summary>
        /// Inserts one durable issue-review claim row scope.
        /// </summary>
        private static void InsertIssueReviewClaimRow(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string requestId,
            string claimId,
            int rowOrdinal)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO issue_review_claim_rows (
                    transform_id,
                    request_id,
                    claim_id,
                    row_ordinal)
                VALUES (
                    $transform_id,
                    $request_id,
                    $claim_id,
                    $row_ordinal);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$request_id", requestId);
            AddParameter(command, "$claim_id", claimId);
            AddParameter(command, "$row_ordinal", rowOrdinal);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one durable issue-review row grounding binding.
        /// </summary>
        private static void InsertIssueReviewClaimRowGrounding(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string requestId,
            string claimId,
            TransformIssueReviewRowGrounding rowGrounding)
        {
            if (rowGrounding is null) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO issue_review_claim_row_groundings (
                    transform_id,
                    request_id,
                    claim_id,
                    row_ordinal,
                    verdict,
                    grounding_location_ids_json,
                    primary_grounding_location_id,
                    explanation)
                VALUES (
                    $transform_id,
                    $request_id,
                    $claim_id,
                    $row_ordinal,
                    $verdict,
                    $grounding_location_ids_json,
                    $primary_grounding_location_id,
                    $explanation);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$request_id", requestId);
            AddParameter(command, "$claim_id", claimId);
            AddParameter(command, "$row_ordinal", rowGrounding.RowOrdinal);
            AddParameter(command, "$verdict", rowGrounding.Verdict.TrimToNull() ?? TransformReviewVerdicts.Unknown);
            AddParameter(command, "$grounding_location_ids_json", JsonSerializer.Serialize(rowGrounding.GroundingLocationIds ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$primary_grounding_location_id", rowGrounding.PrimaryGroundingLocationId);
            AddParameter(command, "$explanation", rowGrounding.Explanation);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one durable issue-review claim evidence location.
        /// </summary>
        private static void InsertIssueReviewClaimLocation(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string requestId,
            string claimId,
            int ordinal,
            TransformIssueGroundingLocation location)
        {
            if (location is null) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO issue_review_claim_locations (
                    transform_id,
                    request_id,
                    claim_id,
                    ordinal,
                    diff_id,
                    anchors_json,
                    diff_side,
                    file_path,
                    start_line,
                    end_line,
                    quote,
                    diff_digest)
                VALUES (
                    $transform_id,
                    $request_id,
                    $claim_id,
                    $ordinal,
                    $diff_id,
                    $anchors_json,
                    $diff_side,
                    $file_path,
                    $start_line,
                    $end_line,
                    $quote,
                    $diff_digest);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$request_id", requestId);
            AddParameter(command, "$claim_id", claimId);
            AddParameter(command, "$ordinal", ordinal);
            AddParameter(command, "$diff_id", location.DiffId);
            AddParameter(command, "$anchors_json", JsonSerializer.Serialize(location.Anchors ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$diff_side", location.DiffSide);
            AddParameter(command, "$file_path", location.FilePath);
            AddParameter(command, "$start_line", location.StartLine);
            AddParameter(command, "$end_line", location.EndLine);
            AddParameter(command, "$quote", location.Quote);
            AddParameter(command, "$diff_digest", location.DiffDigest);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one issue evidence row.
        /// </summary>
        private static void InsertIssueEvidenceRow(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string captureId,
            TransformIssueEvidenceRow row)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO issue_evidence_rows (
                    transform_id,
                    capture_id,
                    ordinal,
                    target_id,
                    issue_capture_id,
                    issue_row_ordinal,
                    issue_id,
                    fingerprint,
                    file_path,
                    start_line,
                    start_column,
                    end_line,
                    end_column,
                    code,
                    severity,
                    category,
                    message,
                    status,
                    evidence_kind,
                    certainty,
                    reason,
                    diff_digest,
                    review_mode,
                    evidence_file_path,
                    evidence_start_line,
                    evidence_end_line,
                    evidence_quote,
                    review_explanation)
                VALUES (
                    $transform_id,
                    $capture_id,
                    $ordinal,
                    $target_id,
                    $issue_capture_id,
                    $issue_row_ordinal,
                    $issue_id,
                    $fingerprint,
                    $file_path,
                    $start_line,
                    $start_column,
                    $end_line,
                    $end_column,
                    $code,
                    $severity,
                    $category,
                    $message,
                    $status,
                    $evidence_kind,
                    $certainty,
                    $reason,
                    $diff_digest,
                    $review_mode,
                    $evidence_file_path,
                    $evidence_start_line,
                    $evidence_end_line,
                    $evidence_quote,
                    $review_explanation);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$capture_id", captureId);
            AddParameter(command, "$ordinal", row.Ordinal);
            AddParameter(command, "$target_id", row.TargetId);
            AddParameter(command, "$issue_capture_id", row.IssueCaptureId);
            AddParameter(command, "$issue_row_ordinal", row.IssueRowOrdinal);
            AddParameter(command, "$issue_id", row.IssueId.TrimToNull());
            AddParameter(command, "$fingerprint", row.Fingerprint.TrimToNull());
            AddParameter(command, "$file_path", row.FilePath);
            AddParameter(command, "$start_line", row.StartLine);
            AddParameter(command, "$start_column", row.StartColumn);
            AddParameter(command, "$end_line", row.EndLine);
            AddParameter(command, "$end_column", row.EndColumn);
            AddParameter(command, "$code", row.Code);
            AddParameter(command, "$severity", row.Severity);
            AddParameter(command, "$category", row.Category);
            AddParameter(command, "$message", row.Message);
            AddParameter(command, "$status", row.Status);
            AddParameter(command, "$evidence_kind", row.EvidenceKind.TrimToNull() ?? TransformIssueEvidenceKinds.None);
            AddParameter(command, "$certainty", row.Certainty);
            AddParameter(command, "$reason", row.Reason);
            AddParameter(command, "$diff_digest", row.DiffDigest);
            AddParameter(command, "$review_mode", row.ReviewMode.TrimToNull() ?? TransformReviewModes.Deterministic);
            AddParameter(command, "$evidence_file_path", row.EvidenceFilePath);
            AddParameter(command, "$evidence_start_line", row.EvidenceStartLine);
            AddParameter(command, "$evidence_end_line", row.EvidenceEndLine);
            AddParameter(command, "$evidence_quote", row.EvidenceQuote);
            AddParameter(command, "$review_explanation", row.ReviewExplanation);
            command.ExecuteNonQuery();
            var locations = row.GroundingLocations ?? [];
            for (var index = 0; index < locations.Count; index++) {
                InsertIssueEvidenceRowGrounding(connection, transaction, transformId, captureId, row.Ordinal, index, locations[index]);
            }
        }

        /// <summary>
        /// Inserts one structured grounding dependency for an issue evidence row.
        /// </summary>
        private static void InsertIssueEvidenceRowGrounding(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string captureId,
            int evidenceRowOrdinal,
            int ordinal,
            TransformIssueGroundingLocation location)
        {
            if (location is null) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO issue_evidence_row_groundings (
                    transform_id,
                    capture_id,
                    evidence_row_ordinal,
                    ordinal,
                    grounding_location_id,
                    diff_id,
                    anchors_json,
                    diff_side,
                    file_path,
                    start_line,
                    end_line,
                    quote,
                    diff_digest)
                VALUES (
                    $transform_id,
                    $capture_id,
                    $evidence_row_ordinal,
                    $ordinal,
                    $grounding_location_id,
                    $diff_id,
                    $anchors_json,
                    $diff_side,
                    $file_path,
                    $start_line,
                    $end_line,
                    $quote,
                    $diff_digest);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$capture_id", captureId);
            AddParameter(command, "$evidence_row_ordinal", evidenceRowOrdinal);
            AddParameter(command, "$ordinal", ordinal);
            AddParameter(command, "$grounding_location_id", location.GroundingLocationId);
            AddParameter(command, "$diff_id", location.DiffId);
            AddParameter(command, "$anchors_json", JsonSerializer.Serialize(location.Anchors ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$diff_side", location.DiffSide);
            AddParameter(command, "$file_path", location.FilePath);
            AddParameter(command, "$start_line", location.StartLine);
            AddParameter(command, "$end_line", location.EndLine);
            AddParameter(command, "$quote", location.Quote);
            AddParameter(command, "$diff_digest", location.DiffDigest);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one evidence assessment and all durable assessment detail rows.
        /// </summary>
        private static void InsertEvidenceAssessment(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformEvidenceAssessment evidenceAssessment)
        {
            var normalized = evidenceAssessment with {
                EvidenceAssessmentId = evidenceAssessment.EvidenceAssessmentId.TrimToNull() ?? $"assessment_{Guid.NewGuid():N}",
                TransformId = transform.Id,
                TargetId = evidenceAssessment.TargetId.TrimToNull() ?? "unknown",
                RequirementSetId = evidenceAssessment.RequirementSetId.TrimToNull() ?? $"requirements_{Guid.NewGuid():N}",
                InputHash = evidenceAssessment.InputHash.TrimToNull() ?? "unknown",
                Status = evidenceAssessment.Status.TrimToNull() ?? "completed",
                CreatedAt = evidenceAssessment.CreatedAt == default ? DateTime.UtcNow : evidenceAssessment.CreatedAt.ToUniversalTime()
            };
            using (var deleteCommand = connection.CreateCommand()) {
                deleteCommand.Transaction = transaction;
                deleteCommand.CommandText = """
                    DELETE FROM evidence_assessments
                    WHERE transform_id = $transform_id
                      AND evidence_assessment_id = $evidence_assessment_id;
                    """;
                AddParameter(deleteCommand, "$transform_id", transform.Id);
                AddParameter(deleteCommand, "$evidence_assessment_id", normalized.EvidenceAssessmentId);
                deleteCommand.ExecuteNonQuery();
            }
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO evidence_assessments (
                        transform_id,
                        evidence_assessment_id,
                        target_id,
                        iteration_id,
                        pass,
                        execution_revision,
                        requirement_set_id,
                        input_hash,
                        file_capture_id,
                        status,
                        requirement_count,
                        resolved_count,
                        unresolved_count,
                        unverified_count,
                        rejected_claim_count,
                        created_at)
                    VALUES (
                        $transform_id,
                        $evidence_assessment_id,
                        $target_id,
                        $iteration_id,
                        $pass,
                        $execution_revision,
                        $requirement_set_id,
                        $input_hash,
                        $file_capture_id,
                        $status,
                        $requirement_count,
                        $resolved_count,
                        $unresolved_count,
                        $unverified_count,
                        $rejected_claim_count,
                        $created_at);
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$evidence_assessment_id", normalized.EvidenceAssessmentId);
                AddParameter(command, "$target_id", normalized.TargetId);
                AddParameter(command, "$iteration_id", normalized.IterationId);
                AddParameter(command, "$pass", normalized.Pass);
                AddParameter(command, "$execution_revision", normalized.ExecutionRevision);
                AddParameter(command, "$requirement_set_id", normalized.RequirementSetId);
                AddParameter(command, "$input_hash", normalized.InputHash);
                AddParameter(command, "$file_capture_id", normalized.FileCaptureId);
                AddParameter(command, "$status", normalized.Status);
                AddParameter(command, "$requirement_count", normalized.RequirementCount);
                AddParameter(command, "$resolved_count", normalized.ResolvedCount);
                AddParameter(command, "$unresolved_count", normalized.UnresolvedCount);
                AddParameter(command, "$unverified_count", normalized.UnverifiedCount);
                AddParameter(command, "$rejected_claim_count", normalized.RejectedClaimCount);
                AddParameter(command, "$created_at", normalized.CreatedAt);
                command.ExecuteNonQuery();
            }
            var requirements = (normalized.Requirements ?? [])
                .Select((requirement, index) => requirement with {
                    Ordinal = requirement.Ordinal > 0 ? requirement.Ordinal : index + 1
                })
                .ToList();
            foreach (var requirement in requirements) {
                InsertEvidenceRequirement(connection, transaction, transform.Id, normalized.EvidenceAssessmentId, requirement);
            }
            foreach (var result in normalized.Results ?? []) {
                InsertAssessmentResult(connection, transaction, transform.Id, normalized.EvidenceAssessmentId, result);
            }
            foreach (var request in normalized.ReviewRequests ?? []) {
                InsertPatternReviewRequest(connection, transaction, transform.Id, normalized.EvidenceAssessmentId, request);
            }
            foreach (var claim in normalized.ReviewClaims ?? []) {
                InsertPatternReviewClaim(connection, transaction, transform.Id, normalized.EvidenceAssessmentId, claim);
            }
        }

        /// <summary>
        /// Inserts one evidence requirement detail row.
        /// </summary>
        private static void InsertEvidenceRequirement(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformEvidenceRequirement requirement)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO evidence_assessment_requirements (
                    transform_id,
                    evidence_assessment_id,
                    requirement_id,
                    ordinal,
                    pattern_instance_id,
                    pattern_id,
                    pattern_role,
                    operation,
                    form,
                    form_role,
                    kind,
                    expected_presence,
                    capability,
                    question,
                    status,
                    basis,
                    summary,
                    reason)
                VALUES (
                    $transform_id,
                    $evidence_assessment_id,
                    $requirement_id,
                    $ordinal,
                    $pattern_instance_id,
                    $pattern_id,
                    $pattern_role,
                    $operation,
                    $form,
                    $form_role,
                    $kind,
                    $expected_presence,
                    $capability,
                    $question,
                    $status,
                    $basis,
                    $summary,
                    $reason);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            AddParameter(command, "$requirement_id", requirement.RequirementId);
            AddParameter(command, "$ordinal", requirement.Ordinal);
            AddParameter(command, "$pattern_instance_id", requirement.PatternInstanceId);
            AddParameter(command, "$pattern_id", requirement.PatternId);
            AddParameter(command, "$pattern_role", requirement.PatternRole);
            AddParameter(command, "$operation", requirement.Operation);
            AddParameter(command, "$form", requirement.Form);
            AddParameter(command, "$form_role", requirement.FormRole);
            AddParameter(command, "$kind", requirement.Kind);
            AddParameter(command, "$expected_presence", requirement.ExpectedPresence);
            AddParameter(command, "$capability", requirement.Capability);
            AddParameter(command, "$question", requirement.Question);
            AddParameter(command, "$status", requirement.Status);
            AddParameter(command, "$basis", requirement.Basis);
            AddParameter(command, "$summary", requirement.Summary);
            AddParameter(command, "$reason", requirement.Reason);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one assessment result detail row.
        /// </summary>
        private static void InsertAssessmentResult(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformAssessmentResult result)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO evidence_assessment_results (
                    transform_id,
                    evidence_assessment_id,
                    result_id,
                    requirement_id,
                    result_kind,
                    status,
                    basis,
                    match_count,
                    file_count,
                    summary,
                    evidence_json)
                VALUES (
                    $transform_id,
                    $evidence_assessment_id,
                    $result_id,
                    $requirement_id,
                    $result_kind,
                    $status,
                    $basis,
                    $match_count,
                    $file_count,
                    $summary,
                    $evidence_json);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            AddParameter(command, "$result_id", result.ResultId);
            AddParameter(command, "$requirement_id", result.RequirementId);
            AddParameter(command, "$result_kind", result.ResultKind);
            AddParameter(command, "$status", result.Status);
            AddParameter(command, "$basis", result.Basis);
            AddParameter(command, "$match_count", result.MatchCount);
            AddParameter(command, "$file_count", result.FileCount);
            AddParameter(command, "$summary", result.Summary);
            AddParameter(command, "$evidence_json", result.EvidenceJson);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one pattern-review request row.
        /// </summary>
        private static void InsertPatternReviewRequest(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformPatternReviewRequest request)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO pattern_review_requests (
                    transform_id,
                    evidence_assessment_id,
                    request_id,
                    target_id,
                    input_hash,
                    reason,
                    requirement_ids_json,
                    status)
                VALUES (
                    $transform_id,
                    $evidence_assessment_id,
                    $request_id,
                    $target_id,
                    $input_hash,
                    $reason,
                    $requirement_ids_json,
                    $status);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            AddParameter(command, "$request_id", request.RequestId);
            AddParameter(command, "$target_id", request.TargetId);
            AddParameter(command, "$input_hash", request.InputHash);
            AddParameter(command, "$reason", request.Reason);
            AddParameter(command, "$requirement_ids_json", JsonSerializer.Serialize(request.RequirementIds ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$status", request.Status);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one pattern-review claim row.
        /// </summary>
        private static void InsertPatternReviewClaim(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformPatternReviewClaim claim)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO pattern_review_claims (
                    transform_id,
                    evidence_assessment_id,
                    claim_id,
                    request_id,
                    input_hash,
                    requirement_id,
                    requirement_ids_json,
                    status,
                    evidence_spans_json,
                    file_path,
                    line_number,
                    diff_side,
                    quote,
                    diff_digest,
                    rationale,
                    confidence,
                    validation_status,
                    rejection_reason)
                VALUES (
                    $transform_id,
                    $evidence_assessment_id,
                    $claim_id,
                    $request_id,
                    $input_hash,
                    $requirement_id,
                    $requirement_ids_json,
                    $status,
                    $evidence_spans_json,
                    $file_path,
                    $line_number,
                    $diff_side,
                    $quote,
                    $diff_digest,
                    $rationale,
                    $confidence,
                    $validation_status,
                    $rejection_reason);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            AddParameter(command, "$claim_id", claim.ClaimId);
            AddParameter(command, "$request_id", claim.RequestId);
            AddParameter(command, "$input_hash", claim.InputHash);
            AddParameter(command, "$requirement_id", claim.RequirementId);
            AddParameter(command, "$requirement_ids_json", JsonSerializer.Serialize(NormalizePatternClaimRequirementIds(claim), Settings.DefaultSerializerOptions));
            AddParameter(command, "$status", claim.Status);
            AddParameter(command, "$evidence_spans_json", JsonSerializer.Serialize(claim.EvidenceSpans ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$file_path", claim.FilePath);
            AddParameter(command, "$line_number", claim.LineNumber);
            AddParameter(command, "$diff_side", claim.DiffSide);
            AddParameter(command, "$quote", claim.Quote);
            AddParameter(command, "$diff_digest", claim.DiffDigest);
            AddParameter(command, "$rationale", claim.Rationale);
            AddParameter(command, "$confidence", claim.Confidence);
            AddParameter(command, "$validation_status", claim.ValidationStatus);
            AddParameter(command, "$rejection_reason", claim.RejectionReason);
            command.ExecuteNonQuery();
            InsertPatternReviewClaimRequirements(connection, transaction, transformId, evidenceAssessmentId, claim);
            InsertPatternReviewObservations(connection, transaction, transformId, evidenceAssessmentId, claim);
            InsertPatternReviewScope(connection, transaction, transformId, evidenceAssessmentId, claim);
        }

        /// <summary>
        /// Inserts normalized pattern-review claim scope rows.
        /// </summary>
        private static void InsertPatternReviewClaimRequirements(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformPatternReviewClaim claim)
        {
            var requirementIds = NormalizePatternClaimRequirementIds(claim);
            for (var index = 0; index < requirementIds.Count; index++) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pattern_review_claim_requirements (
                        transform_id,
                        evidence_assessment_id,
                        claim_id,
                        ordinal,
                        requirement_id)
                    VALUES (
                        $transform_id,
                        $evidence_assessment_id,
                        $claim_id,
                        $ordinal,
                        $requirement_id);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$claim_id", claim.ClaimId);
                AddParameter(command, "$ordinal", index + 1);
                AddParameter(command, "$requirement_id", requirementIds[index]);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Normalizes the persisted claim requirement scope.
        /// </summary>
        private static List<string> NormalizePatternClaimRequirementIds(TransformPatternReviewClaim claim) =>
            [.. (claim?.RequirementIds ?? [])
                .Concat(string.IsNullOrWhiteSpace(claim?.RequirementId) ? Array.Empty<string>() : [claim.RequirementId])
                .Select(requirementId => requirementId?.Trim())
                .Where(requirementId => !string.IsNullOrWhiteSpace(requirementId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(requirementId => requirementId, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Inserts normalized pattern-review observations and anchors.
        /// </summary>
        private static void InsertPatternReviewObservations(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformPatternReviewClaim claim)
        {
            var observations = claim?.Observations ?? [];
            for (var index = 0; index < observations.Count; index++) {
                InsertPatternReviewObservation(connection, transaction, transformId, evidenceAssessmentId, claim.ClaimId, index + 1, observations[index]);
            }
        }

        /// <summary>
        /// Inserts one normalized pattern-review observation row.
        /// </summary>
        private static void InsertPatternReviewObservation(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            string claimId,
            int ordinal,
            TransformPatternReviewObservation observation)
        {
            var observationId = observation.ObservationId.TrimToNull() ?? $"obs_{ordinal.ToString(CultureInfo.InvariantCulture)}";
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO pattern_review_observations (
                    transform_id,
                    evidence_assessment_id,
                    claim_id,
                    observation_id,
                    ordinal,
                    requirement_id,
                    pattern_id,
                    pattern_role,
                    form,
                    form_role,
                    basis,
                    status,
                    diff_id,
                    file_path,
                    start_line,
                    end_line,
                    diff_side,
                    quote,
                    diff_digest,
                    rationale)
                VALUES (
                    $transform_id,
                    $evidence_assessment_id,
                    $claim_id,
                    $observation_id,
                    $ordinal,
                    $requirement_id,
                    $pattern_id,
                    $pattern_role,
                    $form,
                    $form_role,
                    $basis,
                    $status,
                    $diff_id,
                    $file_path,
                    $start_line,
                    $end_line,
                    $diff_side,
                    $quote,
                    $diff_digest,
                    $rationale);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
            AddParameter(command, "$claim_id", claimId);
            AddParameter(command, "$observation_id", observationId);
            AddParameter(command, "$ordinal", ordinal);
            AddParameter(command, "$requirement_id", observation.RequirementId);
            AddParameter(command, "$pattern_id", observation.PatternId);
            AddParameter(command, "$pattern_role", observation.PatternRole);
            AddParameter(command, "$form", observation.Form);
            AddParameter(command, "$form_role", observation.FormRole);
            AddParameter(command, "$basis", observation.Basis);
            AddParameter(command, "$status", observation.Status);
            AddParameter(command, "$diff_id", observation.EvidenceSpan?.DiffId);
            AddParameter(command, "$file_path", observation.FilePath);
            AddParameter(command, "$start_line", observation.StartLineNumber);
            AddParameter(command, "$end_line", observation.EndLineNumber);
            AddParameter(command, "$diff_side", observation.DiffSide);
            AddParameter(command, "$quote", observation.Quote);
            AddParameter(command, "$diff_digest", observation.DiffDigest);
            AddParameter(command, "$rationale", observation.Rationale);
            command.ExecuteNonQuery();
            InsertPatternReviewObservationAnchors(connection, transaction, transformId, evidenceAssessmentId, claimId, observationId, observation.EvidenceSpan?.Anchors);
        }

        /// <summary>
        /// Inserts normalized pattern-review observation anchors.
        /// </summary>
        private static void InsertPatternReviewObservationAnchors(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            string claimId,
            string observationId,
            IReadOnlyList<string> anchors)
        {
            var normalizedAnchors = (anchors ?? [])
                .Select(anchor => anchor?.Trim())
                .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (var index = 0; index < normalizedAnchors.Count; index++) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pattern_review_observation_anchors (
                        transform_id,
                        evidence_assessment_id,
                        claim_id,
                        observation_id,
                        ordinal,
                        anchor)
                    VALUES (
                        $transform_id,
                        $evidence_assessment_id,
                        $claim_id,
                        $observation_id,
                        $ordinal,
                        $anchor);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$claim_id", claimId);
                AddParameter(command, "$observation_id", observationId);
                AddParameter(command, "$ordinal", index + 1);
                AddParameter(command, "$anchor", normalizedAnchors[index]);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts reviewed-scope rows for a pattern-review claim.
        /// </summary>
        private static void InsertPatternReviewScope(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            TransformPatternReviewClaim claim)
        {
            if (claim?.ReviewedScope is null) {
                return;
            }
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pattern_review_scopes (
                        transform_id,
                        evidence_assessment_id,
                        claim_id,
                        complete,
                        rationale)
                    VALUES (
                        $transform_id,
                        $evidence_assessment_id,
                        $claim_id,
                        $complete,
                        $rationale);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$claim_id", claim.ClaimId);
                AddParameter(command, "$complete", claim.ReviewedScope.Complete ? 1 : 0);
                AddParameter(command, "$rationale", claim.ReviewedScope.Rationale);
                command.ExecuteNonQuery();
            }
            InsertPatternReviewScopeItems(connection, transaction, transformId, evidenceAssessmentId, claim.ClaimId, "file", claim.ReviewedScope.Files);
            InsertPatternReviewScopeItems(connection, transaction, transformId, evidenceAssessmentId, claim.ClaimId, "glob", claim.ReviewedScope.Globs);
            InsertPatternReviewScopeItems(connection, transaction, transformId, evidenceAssessmentId, claim.ClaimId, "symbol", claim.ReviewedScope.Symbols);
            InsertPatternReviewScopeItems(connection, transaction, transformId, evidenceAssessmentId, claim.ClaimId, "search", claim.ReviewedScope.Searches);
        }

        /// <summary>
        /// Inserts reviewed-scope items for one scope kind.
        /// </summary>
        private static void InsertPatternReviewScopeItems(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string evidenceAssessmentId,
            string claimId,
            string itemKind,
            IReadOnlyList<string> values)
        {
            var normalizedValues = (values ?? [])
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (var index = 0; index < normalizedValues.Count; index++) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pattern_review_scope_items (
                        transform_id,
                        evidence_assessment_id,
                        claim_id,
                        item_kind,
                        ordinal,
                        item_value)
                    VALUES (
                        $transform_id,
                        $evidence_assessment_id,
                        $claim_id,
                        $item_kind,
                        $ordinal,
                        $item_value);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$evidence_assessment_id", evidenceAssessmentId);
                AddParameter(command, "$claim_id", claimId);
                AddParameter(command, "$item_kind", itemKind);
                AddParameter(command, "$ordinal", index + 1);
                AddParameter(command, "$item_value", normalizedValues[index]);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts one issue import capture and its derived issue rows.
        /// </summary>
        private static TransformIssueCapture InsertScopeIssueCapture(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformContractMetadata contractMetadata,
            TransformIssueCapture capture)
        {
            var normalized = capture with {
                CaptureId = capture.CaptureId.TrimToNull() ?? $"sic_{Guid.NewGuid():N}",
                IssueImportId = capture.IssueImportId.TrimToNull() ?? "unknown",
                Importer = capture.Importer.TrimToNull() ?? TransformContractScope.TransformContractIssueImport.CsvImporter,
                Source = capture.Source.TrimToNull() ?? "source:unknown",
                SourcePath = capture.SourcePath.TrimToNull(),
                SourceDigest = capture.SourceDigest.TrimToNull(),
                Status = capture.Status.TrimToNull() ?? TransformIssueCapture.StatusCaptured,
                CapturedAt = capture.CapturedAt == default ? DateTime.UtcNow : capture.CapturedAt.ToUniversalTime(),
                ErrorCode = capture.ErrorCode.TrimToNull(),
                ErrorMessage = capture.ErrorMessage.TrimToNull(),
                Records = [.. (capture.Records ?? []).Where(record => !string.IsNullOrWhiteSpace(record?.FilePath))],
                IssueFiles = [.. (capture.IssueFiles ?? []).Where(seed => !string.IsNullOrWhiteSpace(seed?.FilePath))],
                Issues = [.. (capture.Issues ?? []).Where(seed => !string.IsNullOrWhiteSpace(seed?.FilePath))]
            };
            var contractRevision = contractMetadata.Revision;
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO issue_captures (
                        transform_id,
                        capture_id,
                        contract_revision,
                        contract_digest,
                        source_id,
                        importer,
                        source,
                        source_path,
                        source_digest,
                        status,
                        row_count,
                        issue_file_count,
                        issue_count,
                        captured_at,
                        error_code,
                        error_message)
                    VALUES (
                        $transform_id,
                        $capture_id,
                        $contract_revision,
                        $contract_digest,
                        $source_id,
                        $importer,
                        $source,
                        $source_path,
                        $source_digest,
                        $status,
                        $row_count,
                        $issue_file_count,
                        $issue_count,
                        $captured_at,
                        $error_code,
                        $error_message);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$capture_id", normalized.CaptureId);
                AddParameter(command, "$contract_revision", contractRevision);
                AddParameter(command, "$contract_digest", contractMetadata.Digest);
                AddParameter(command, "$source_id", normalized.IssueImportId);
                AddParameter(command, "$importer", normalized.Importer);
                AddParameter(command, "$source", normalized.Source);
                AddParameter(command, "$source_path", normalized.SourcePath);
                AddParameter(command, "$source_digest", normalized.SourceDigest);
                AddParameter(command, "$status", normalized.Status);
                AddParameter(command, "$row_count", normalized.RowCount);
                AddParameter(command, "$issue_file_count", normalized.IssueFileCount);
                AddParameter(command, "$issue_count", normalized.IssueCount);
                AddParameter(command, "$captured_at", normalized.CapturedAt);
                AddParameter(command, "$error_code", normalized.ErrorCode);
                AddParameter(command, "$error_message", normalized.ErrorMessage);
                command.ExecuteNonQuery();
            }
            foreach (var record in normalized.Records.OrderBy(record => record.RowOrdinal)) {
                InsertScopeIssueRecord(connection, transaction, transformId, normalized.CaptureId, record);
            }
            foreach (var location in normalized.Issues.OrderBy(issue => issue.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(issue => issue.FilePath, StringComparer.OrdinalIgnoreCase).ThenBy(issue => issue.StartLine ?? 0).ThenBy(issue => issue.RowOrdinal)) {
                InsertTargetIssue(connection, transaction, transformId, contractRevision, normalized.CaptureId, normalized.CapturedAt, location);
            }
            foreach (var seed in normalized.IssueFiles.OrderBy(issue => issue.TargetId ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(issue => issue.FilePath, StringComparer.OrdinalIgnoreCase)) {
                InsertTargetIssueFile(connection, transaction, transformId, contractRevision, normalized.CaptureId, normalized.CapturedAt, seed);
            }
            return normalized;
        }

        /// <summary>
        /// Loads the latest issue import capture for each input id.
        /// </summary>
        private static IReadOnlyList<TransformIssueCapture> LoadLatestScopeIssueCaptures(
            SqliteConnection connection,
            string transformId,
            TransformContractMetadata contractMetadata,
            IReadOnlyCollection<string> targetIds = null,
            string issueKey = null,
            bool includeSourceRecords = true)
        {
            if (contractMetadata is null) return [];
            var selectedTargetIds = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rawIssueKey = issueKey?.StartsWith("issue:", StringComparison.OrdinalIgnoreCase) is true
                ? issueKey["issue:".Length..]
                : issueKey?.StartsWith("fingerprint:", StringComparison.OrdinalIgnoreCase) is true
                    ? issueKey["fingerprint:".Length..]
                    : issueKey;
            var headers = new Dictionary<string, TransformIssueCapture>(StringComparer.OrdinalIgnoreCase);
            var targetChunks = selectedTargetIds.Count == 0
                ? new IReadOnlyList<string>[] { null }
                : [.. ChunkOrdinalIds(selectedTargetIds)];
            foreach (var targetChunk in targetChunks) {
                using var command = connection.CreateCommand();
                var targetPredicate = targetChunk is null
                    ? null
                    : AddOrdinalIdPredicate(
                        command,
                        targetChunk,
                        "issue.target_id COLLATE NOCASE",
                        "issue_source_target");
                var targetClause = targetPredicate is null
                    ? string.Empty
                    : $"""
                          AND (EXISTS (
                             SELECT 1
                             FROM issues issue
                             WHERE issue.transform_id = c.transform_id
                               AND issue.capture_id = c.capture_id
                               AND {targetPredicate}
                               AND ($issue_key IS NULL
                                   OR issue.code = $issue_key COLLATE NOCASE
                                   OR issue.issue_id = $raw_issue_key COLLATE NOCASE
                                   OR issue.fingerprint = $raw_issue_key COLLATE NOCASE)
                          ) OR EXISTS (
                             SELECT 1
                             FROM target_issues issue
                             WHERE issue.transform_id = c.transform_id
                               AND issue.issue_capture_id = c.capture_id
                               AND {targetPredicate}
                               AND ($issue_key IS NULL
                                   OR issue.code = $issue_key COLLATE NOCASE
                                   OR issue.issue_id = $raw_issue_key COLLATE NOCASE
                                   OR issue.fingerprint = $raw_issue_key COLLATE NOCASE)
                          ))
                        """;
                command.CommandText = $"""
                    SELECT
                        c.capture_id,
                        c.source_id,
                        c.importer,
                        c.source,
                        c.source_path,
                        c.source_digest,
                        c.status,
                        c.captured_at,
                        c.error_code,
                        c.error_message
                    FROM issue_captures c
                    WHERE c.transform_id = $transform_id
                      AND c.contract_digest = $contract_digest
                      AND c.contract_revision IS $contract_revision
                      AND c.capture_id = (
                          SELECT latest.capture_id
                          FROM issue_captures latest
                          WHERE latest.transform_id = c.transform_id
                            AND latest.source_id = c.source_id
                            AND latest.contract_digest = c.contract_digest
                            AND latest.contract_revision IS c.contract_revision
                          ORDER BY latest.captured_at DESC, latest.capture_id DESC
                          LIMIT 1
                      )
                      {targetClause}
                    ORDER BY c.source_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$contract_digest", contractMetadata.Digest);
                AddParameter(command, "$contract_revision", contractMetadata.Revision);
                AddParameter(command, "$issue_key", issueKey);
                AddParameter(command, "$raw_issue_key", rawIssueKey);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    headers[captureId] = new TransformIssueCapture {
                        CaptureId = captureId,
                        IssueImportId = reader.GetString(1),
                        Importer = reader.GetString(2),
                        Source = reader.GetString(3),
                        SourcePath = reader.IsDBNull(4) ? null : reader.GetString(4),
                        SourceDigest = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Status = reader.GetString(6),
                        CapturedAt = ReadDateTime(reader, 7) ?? DateTime.UtcNow,
                        ErrorCode = reader.IsDBNull(8) ? null : reader.GetString(8),
                        ErrorMessage = reader.IsDBNull(9) ? null : reader.GetString(9)
                    };
                }
            }
            var captureIds = headers.Keys.ToList();
            var recordsByCapture = includeSourceRecords
                ? LoadScopeIssueRecords(
                    connection,
                    transformId,
                    captureIds,
                    selectedTargetIds,
                    issueKey)
                : new Dictionary<string, IReadOnlyList<TransformIssueRecord>>(
                    StringComparer.OrdinalIgnoreCase);
            var issueFilesByCapture = selectedTargetIds.Count == 0
                ? LoadTargetIssueFiles(connection, transformId, captureIds)
                : new Dictionary<string, IReadOnlyList<TransformTargetIssueFile>>(
                    StringComparer.OrdinalIgnoreCase);
            var issuesByCapture = LoadTargetIssues(
                connection,
                transformId,
                captureIds,
                selectedTargetIds,
                issueKey);
            return [.. headers.Values
                .OrderBy(capture => capture.IssueImportId, StringComparer.OrdinalIgnoreCase)
                .Select(capture => capture with {
                    Records = recordsByCapture.GetValueOrDefault(capture.CaptureId) ?? [],
                    IssueFiles = issueFilesByCapture.GetValueOrDefault(capture.CaptureId) ?? [],
                    Issues = issuesByCapture.GetValueOrDefault(capture.CaptureId) ?? []
                })];
        }

        /// <summary>
        /// Loads captured issue input records for selected captures and targets.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformIssueRecord>>
            LoadScopeIssueRecords(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> captureIds,
            IReadOnlyCollection<string> targetIds,
            string issueKey)
        {
            var rawIssueKey = issueKey?.StartsWith("issue:", StringComparison.OrdinalIgnoreCase) is true
                ? issueKey["issue:".Length..]
                : issueKey?.StartsWith("fingerprint:", StringComparison.OrdinalIgnoreCase) is true
                    ? issueKey["fingerprint:".Length..]
                    : issueKey;
            var records = new Dictionary<string, List<TransformIssueRecord>>(
                StringComparer.OrdinalIgnoreCase);
            var selectedTargetIds = (targetIds ?? []).ToList();
            foreach (var captureChunk in ChunkOrdinalIds(captureIds)) {
                using var command = connection.CreateCommand();
                var capturePredicate = AddOrdinalIdPredicate(
                    command,
                    captureChunk,
                    "capture_id",
                    "issue_record_capture");
                var targetClause = selectedTargetIds.Count == 0
                    ? string.Empty
                    : $"AND {AddOrdinalIdPredicate(command, selectedTargetIds, "target_id COLLATE NOCASE", "issue_record_target")}";
                command.CommandText = $$"""
                    SELECT capture_id,
                        row_ordinal,
                        issue_id,
                        fingerprint,
                        target_id,
                        file_path,
                        start_line,
                        start_column,
                        end_line,
                        end_column,
                        source_text,
                        code,
                        severity,
                        category,
                        message
                    FROM issues
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                        {{targetClause}}
                        AND ($issue_key IS NULL
                            OR code = $issue_key COLLATE NOCASE
                            OR issue_id = $raw_issue_key COLLATE NOCASE
                            OR fingerprint = $raw_issue_key COLLATE NOCASE)
                    ORDER BY capture_id, row_ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$issue_key", issueKey);
                AddParameter(command, "$raw_issue_key", rawIssueKey);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!records.TryGetValue(captureId, out var rows)) {
                        rows = [];
                        records[captureId] = rows;
                    }
                    rows.Add(new TransformIssueRecord {
                        RowOrdinal = reader.GetInt32(1),
                        IssueId = reader.GetString(2),
                        Fingerprint = reader.GetString(3),
                        TargetId = reader.IsDBNull(4) ? null : reader.GetString(4),
                        FilePath = reader.GetString(5),
                        StartLine = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        StartColumn = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                        EndLine = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        EndColumn = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        SourceText = reader.IsDBNull(10) ? null : reader.GetString(10),
                        Code = reader.IsDBNull(11) ? null : reader.GetString(11),
                        Severity = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Category = reader.IsDBNull(13) ? null : reader.GetString(13),
                        Message = reader.IsDBNull(14) ? null : reader.GetString(14)
                    });
                }
            }
            return records.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformIssueRecord>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads target issue files for selected issue import captures.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformTargetIssueFile>>
            LoadTargetIssueFiles(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> captureIds)
        {
            var files = new Dictionary<string, List<TransformTargetIssueFile>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var captureChunk in ChunkOrdinalIds(captureIds)) {
                using var command = connection.CreateCommand();
                var capturePredicate = AddOrdinalIdPredicate(
                    command,
                    captureChunk,
                    "issue_capture_id",
                    "issue_file_capture");
                command.CommandText = $$"""
                    SELECT issue_capture_id,
                           target_id,
                           file_path,
                           in_scope,
                           reason,
                           issue_record_count
                    FROM target_issue_files
                    WHERE transform_id = $transform_id
                      AND {{capturePredicate}}
                    ORDER BY issue_capture_id, target_id COLLATE NOCASE, file_path COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!files.TryGetValue(captureId, out var rows)) {
                        rows = [];
                        files[captureId] = rows;
                    }
                    var targetId = reader.GetString(1);
                    rows.Add(new TransformTargetIssueFile {
                        TargetId = string.IsNullOrWhiteSpace(targetId) ? null : targetId,
                        FilePath = reader.GetString(2),
                        InScope = reader.GetInt32(3) != 0,
                        Reason = reader.IsDBNull(4) ? null : reader.GetString(4),
                        IssueRecordCount = reader.GetInt32(5)
                    });
                }
            }
            return files.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformTargetIssueFile>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads target issue spans for selected captures and targets.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformTargetIssue>>
            LoadTargetIssues(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> captureIds,
            IReadOnlyCollection<string> targetIds,
            string issueKey)
        {
            var rawIssueKey = issueKey?.StartsWith("issue:", StringComparison.OrdinalIgnoreCase) is true
                ? issueKey["issue:".Length..]
                : issueKey?.StartsWith("fingerprint:", StringComparison.OrdinalIgnoreCase) is true
                    ? issueKey["fingerprint:".Length..]
                    : issueKey;
            var issues = new Dictionary<string, List<TransformTargetIssue>>(
                StringComparer.OrdinalIgnoreCase);
            var selectedTargetIds = (targetIds ?? []).ToList();
            foreach (var captureChunk in ChunkOrdinalIds(captureIds)) {
                using var command = connection.CreateCommand();
                var capturePredicate = AddOrdinalIdPredicate(
                    command,
                    captureChunk,
                    "issue_capture_id",
                    "target_issue_capture");
                var targetClause = selectedTargetIds.Count == 0
                    ? string.Empty
                    : $"AND {AddOrdinalIdPredicate(command, selectedTargetIds, "target_id COLLATE NOCASE", "target_issue_target")}";
                command.CommandText = $$"""
                    SELECT issue_capture_id,
                        target_id,
                        issue_row_ordinal,
                        issue_id,
                        fingerprint,
                        file_path,
                        start_line,
                        start_column,
                        end_line,
                        end_column,
                        code,
                        severity,
                        category,
                        message,
                        in_scope,
                        reason
                    FROM target_issues
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                        {{targetClause}}
                        AND ($issue_key IS NULL
                            OR code = $issue_key COLLATE NOCASE
                            OR issue_id = $raw_issue_key COLLATE NOCASE
                            OR fingerprint = $raw_issue_key COLLATE NOCASE)
                    ORDER BY issue_capture_id, target_id COLLATE NOCASE,
                             file_path COLLATE NOCASE, start_line, issue_row_ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$issue_key", issueKey);
                AddParameter(command, "$raw_issue_key", rawIssueKey);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!issues.TryGetValue(captureId, out var rows)) {
                        rows = [];
                        issues[captureId] = rows;
                    }
                    var loadedTargetId = reader.GetString(1);
                    rows.Add(new TransformTargetIssue {
                        TargetId = string.IsNullOrWhiteSpace(loadedTargetId) ? null : loadedTargetId,
                        RowOrdinal = reader.GetInt32(2),
                        IssueId = reader.GetString(3),
                        Fingerprint = reader.GetString(4),
                        FilePath = reader.GetString(5),
                        StartLine = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        StartColumn = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                        EndLine = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        EndColumn = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        Code = reader.IsDBNull(10) ? null : reader.GetString(10),
                        Severity = reader.IsDBNull(11) ? null : reader.GetString(11),
                        Category = reader.IsDBNull(12) ? null : reader.GetString(12),
                        Message = reader.IsDBNull(13) ? null : reader.GetString(13),
                        InScope = reader.GetInt32(14) != 0,
                        Reason = reader.IsDBNull(15) ? null : reader.GetString(15)
                    });
                }
            }
            return issues.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformTargetIssue>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Inserts one issue import record row.
        /// </summary>
        private static void InsertScopeIssueRecord(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string captureId,
            TransformIssueRecord record)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO issues (
                    transform_id,
                    capture_id,
                    row_ordinal,
                    issue_id,
                    fingerprint,
                    target_id,
                    file_path,
                    start_line,
                    start_column,
                    end_line,
                    end_column,
                    source_text,
                    code,
                    severity,
                    category,
                    message)
                VALUES (
                    $transform_id,
                    $capture_id,
                    $row_ordinal,
                    $issue_id,
                    $fingerprint,
                    $target_id,
                    $file_path,
                    $start_line,
                    $start_column,
                    $end_line,
                    $end_column,
                    $source_text,
                    $code,
                    $severity,
                    $category,
                    $message);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$capture_id", captureId);
            AddParameter(command, "$row_ordinal", record.RowOrdinal);
            AddParameter(command, "$issue_id", record.IssueId.TrimToNull() ?? $"issue-{record.RowOrdinal}");
            AddParameter(command, "$fingerprint", record.Fingerprint.TrimToNull() ?? record.IssueId.TrimToNull() ?? $"issue-{record.RowOrdinal}");
            AddParameter(command, "$target_id", record.TargetId.TrimToNull());
            AddParameter(command, "$file_path", record.FilePath.Trim());
            AddParameter(command, "$start_line", record.StartLine);
            AddParameter(command, "$start_column", record.StartColumn);
            AddParameter(command, "$end_line", record.EndLine);
            AddParameter(command, "$end_column", record.EndColumn);
            AddParameter(command, "$source_text", record.SourceText.TrimToNull());
            AddParameter(command, "$code", record.Code.TrimToNull());
            AddParameter(command, "$severity", record.Severity.TrimToNull());
            AddParameter(command, "$category", record.Category.TrimToNull());
            AddParameter(command, "$message", record.Message.TrimToNull());
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one target issue file row.
        /// </summary>
        private static void InsertTargetIssueFile(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            int? contractRevision,
            string captureId,
            DateTime updatedAt,
            TransformTargetIssueFile seed)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO target_issue_files (
                    transform_id,
                    contract_revision,
                    target_id,
                    file_path,
                    issue_capture_id,
                    issue_record_count,
                    in_scope,
                    reason,
                    updated_at)
                VALUES (
                    $transform_id,
                    $contract_revision,
                    $target_id,
                    $file_path,
                    $issue_capture_id,
                    $issue_record_count,
                    $in_scope,
                    $reason,
                    $updated_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$contract_revision", contractRevision);
            AddParameter(command, "$target_id", seed.TargetId.TrimToNull() ?? string.Empty);
            AddParameter(command, "$file_path", seed.FilePath.Trim());
            AddParameter(command, "$issue_capture_id", captureId);
            AddParameter(command, "$issue_record_count", seed.IssueRecordCount);
            AddParameter(command, "$in_scope", seed.InScope ? 1 : 0);
            AddParameter(command, "$reason", seed.Reason.TrimToNull());
            AddParameter(command, "$updated_at", updatedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one target issue span row.
        /// </summary>
        private static void InsertTargetIssue(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            int? contractRevision,
            string captureId,
            DateTime updatedAt,
            TransformTargetIssue seed)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO target_issues (
                    transform_id,
                    contract_revision,
                    target_id,
                    issue_id,
                    fingerprint,
                    file_path,
                    start_line,
                    start_column,
                    end_line,
                    end_column,
                    issue_capture_id,
                    issue_row_ordinal,
                    code,
                    severity,
                    category,
                    message,
                    in_scope,
                    reason,
                    updated_at)
                VALUES (
                    $transform_id,
                    $contract_revision,
                    $target_id,
                    $issue_id,
                    $fingerprint,
                    $file_path,
                    $start_line,
                    $start_column,
                    $end_line,
                    $end_column,
                    $issue_capture_id,
                    $issue_row_ordinal,
                    $code,
                    $severity,
                    $category,
                    $message,
                    $in_scope,
                    $reason,
                    $updated_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$contract_revision", contractRevision);
            AddParameter(command, "$target_id", seed.TargetId.TrimToNull() ?? string.Empty);
            AddParameter(command, "$issue_id", seed.IssueId.TrimToNull() ?? $"issue-{seed.RowOrdinal}");
            AddParameter(command, "$fingerprint", seed.Fingerprint.TrimToNull() ?? seed.IssueId.TrimToNull() ?? $"issue-{seed.RowOrdinal}");
            AddParameter(command, "$file_path", seed.FilePath.Trim());
            AddParameter(command, "$start_line", seed.StartLine);
            AddParameter(command, "$start_column", seed.StartColumn);
            AddParameter(command, "$end_line", seed.EndLine);
            AddParameter(command, "$end_column", seed.EndColumn);
            AddParameter(command, "$issue_capture_id", captureId);
            AddParameter(command, "$issue_row_ordinal", seed.RowOrdinal);
            AddParameter(command, "$code", seed.Code.TrimToNull());
            AddParameter(command, "$severity", seed.Severity.TrimToNull());
            AddParameter(command, "$category", seed.Category.TrimToNull());
            AddParameter(command, "$message", seed.Message.TrimToNull());
            AddParameter(command, "$in_scope", seed.InScope ? 1 : 0);
            AddParameter(command, "$reason", seed.Reason.TrimToNull());
            AddParameter(command, "$updated_at", updatedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Creates the compact timeline event for one file evidence capture.
        /// </summary>
        private static TransformEvent CreateFileEvidenceEvent(Transform transform, TransformFileEvidenceCapture capture)
        {
            bool isCaptured = string.Equals(capture.Status, TransformFileEvidence.StatusCaptured, StringComparison.OrdinalIgnoreCase);
            bool isDegraded = string.Equals(capture.Status, TransformFileEvidence.StatusDegraded, StringComparison.OrdinalIgnoreCase);
            bool existingChanges = string.Equals(capture.Source, TransformFileEvidence.SourceExistingChanges, StringComparison.Ordinal);
            var severity = isDegraded
                ? "warning"
                : !isCaptured
                ? "error"
                : "debug";
            var status = isCaptured || isDegraded ? "completed" : "failed";
            var reason = !isCaptured && !isDegraded
                ? "Changed-file evidence missing"
                : isDegraded
                ? "Changed-file evidence degraded"
                : existingChanges ? "Existing changes captured" : "Changed-file evidence reconciled";
            var workspaceDiffChangedFileCount = capture.Changes?.Count(change =>
                string.Equals(change.EvidenceStatus, "workspace-diff-delta", StringComparison.OrdinalIgnoreCase)) ?? 0;
            var summary = isCaptured
                ? existingChanges
                    ? $"Captured {capture.ChangedFileCount} existing changed file(s) for review."
                    : $"Reconciled {capture.ChangedFileCount} new changed file(s) this pass; "
                    + $"current diff {capture.FinalChangeCount}; "
                    + $"preexisting unchanged {capture.PreexistingUnchangedCount}; "
                    + $"workspace diff {workspaceDiffChangedFileCount}; hook {capture.HookProjectedFileCount}; "
                    + $"synthesized {capture.SynthesizedDiffCount}; skipped {capture.SkippedSnapshotCount}."
                : isDegraded
                ? capture.ErrorMessage ?? "Changed-file evidence is incomplete."
                : CreateFileEvidenceFailureSummary(capture);
            return new TransformEvent {
                EventId = $"evt_{Guid.NewGuid():N}",
                TransformId = transform.Id,
                TransformName = transform.Name,
                Timestamp = DateTimeOffset.UtcNow,
                Kind = TransformEventKinds.Evidence.Diff.ReconcileCompleted,
                Category = TransformEventTaxonomy.Evidence,
                IterationId = capture.IterationId,
                TargetId = capture.TargetId,
                Pass = capture.Pass,
                Severity = severity,
                Status = status,
                Summary = summary,
                Reason = reason,
                AttributesJson = JsonSerializer.Serialize(new {
                    captureId = capture.CaptureId,
                    executionRevision = capture.ExecutionRevision,
                    source = capture.Source,
                    captureStatus = capture.Status,
                    evidenceHealth = capture.Status,
                    requestedMode = capture.RequestedMode,
                    actualMode = capture.ActualMode,
                    workspaceDiffChangedFileCount,
                    baselineChangeCount = capture.BaselineChangeCount,
                    finalChangeCount = capture.FinalChangeCount,
                    passChangedFileCount = capture.ChangedFileCount,
                    changedFileCount = capture.ChangedFileCount,
                    currentDiffFileCount = capture.FinalChangeCount,
                    preexistingUnchangedCount = capture.PreexistingUnchangedCount,
                    hookProjectedFileCount = capture.HookProjectedFileCount,
                    workspaceDiffMissedHookFileCount = capture.WorkspaceDiffMissedHookFileCount,
                    synthesizedDiffCount = capture.SynthesizedDiffCount,
                    skippedSnapshotCount = capture.SkippedSnapshotCount,
                    unchangedHookFileCount = capture.UnchangedHookFileCount,
                    degradationReason = capture.ErrorCode,
                    degradationDetail = capture.ErrorMessage
                }, Settings.DefaultSerializerOptions)
            };
        }

        /// <summary>
        /// Formats a failed file-evidence capture without duplicating sentence punctuation.
        /// </summary>
        private static string CreateFileEvidenceFailureSummary(TransformFileEvidenceCapture capture)
        {
            var failure = capture.ErrorMessage ?? capture.ErrorCode ?? "unknown error";
            var suffix = failure.EndsWith('.') ? string.Empty : ".";
            return $"Changed-file evidence capture failed: {failure}{suffix}";
        }

        /// <summary>
        /// Inserts one per-file evidence row.
        /// </summary>
        private static void InsertFileEvidenceChange(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string captureId,
            TransformFileEvidenceChange change)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO file_evidence_changes (
                    transform_id,
                    capture_id,
                    ordinal,
                    path,
                    old_path,
                    change_type,
                    diff,
                    diff_digest,
                    hunks_json,
                    added_line_count,
                    deleted_line_count,
                    file_sha256,
                    file_size,
                    language,
                    extension,
                    evidence_status,
                    reason_code,
                    attributes_json)
                VALUES (
                    $transform_id,
                    $capture_id,
                    $ordinal,
                    $path,
                    $old_path,
                    $change_type,
                    $diff,
                    $diff_digest,
                    $hunks_json,
                    $added_line_count,
                    $deleted_line_count,
                    $file_sha256,
                    $file_size,
                    $language,
                    $extension,
                    $evidence_status,
                    $reason_code,
                    $attributes_json);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$capture_id", captureId);
            AddParameter(command, "$ordinal", change.Ordinal);
            AddParameter(command, "$path", change.Path);
            AddParameter(command, "$old_path", change.OldPath);
            AddParameter(command, "$change_type", change.ChangeType.ToString());
            AddParameter(command, "$diff", change.Diff);
            AddParameter(command, "$diff_digest", change.DiffDigest);
            AddParameter(command, "$hunks_json", change.HunksJson);
            AddParameter(command, "$added_line_count", change.AddedLineCount);
            AddParameter(command, "$deleted_line_count", change.DeletedLineCount);
            AddParameter(command, "$file_sha256", change.FileSha256);
            AddParameter(command, "$file_size", change.FileSize);
            AddParameter(command, "$language", change.Language);
            AddParameter(command, "$extension", change.Extension);
            AddParameter(command, "$evidence_status", change.EvidenceStatus ?? "workspace-diff-delta");
            AddParameter(command, "$reason_code", change.ReasonCode);
            AddParameter(command, "$attributes_json", change.AttributesJson);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one canonical measured validation observation.
        /// </summary>
        private static void InsertValidationObservation(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformValidationObservation observation)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO validations (
                    transform_id,
                    observation_id,
                    started_event_sequence,
                    started_event_id,
                    completed_event_sequence,
                    completed_event_id,
                    iteration_id,
                    target_id,
                    pass,
                    source_revision,
                    validation_id,
                    name,
                    contract_revision,
                    contract_command,
                    actual_command,
                    normalized_command,
                    working_directory,
                    match_method,
                    status,
                    exit_code,
                    started_at,
                    completed_at,
                    duration_ms,
                    output,
                    output_path,
                    tool_name,
                    tool_call_id,
                    capture_source,
                    attributes_json,
                    created_at)
                VALUES (
                    $transform_id,
                    $observation_id,
                    $started_event_sequence,
                    $started_event_id,
                    $completed_event_sequence,
                    $completed_event_id,
                    $iteration_id,
                    $target_id,
                    $pass,
                    $source_revision,
                    $validation_id,
                    $name,
                    $contract_revision,
                    $contract_command,
                    $actual_command,
                    $normalized_command,
                    $working_directory,
                    $match_method,
                    $status,
                    $exit_code,
                    $started_at,
                    $completed_at,
                    $duration_ms,
                    $output,
                    $output_path,
                    $tool_name,
                    $tool_call_id,
                    $capture_source,
                    $attributes_json,
                    $created_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$observation_id", observation.ObservationId);
            AddParameter(command, "$started_event_sequence", observation.StartedEventSequence);
            AddParameter(command, "$started_event_id", observation.StartedEventId);
            AddParameter(command, "$completed_event_sequence", observation.CompletedEventSequence);
            AddParameter(command, "$completed_event_id", observation.CompletedEventId);
            AddParameter(command, "$iteration_id", observation.IterationId);
            AddParameter(command, "$target_id", observation.TargetId);
            AddParameter(command, "$pass", observation.Pass);
            AddParameter(command, "$source_revision", Math.Max(0, observation.SourceRevision ?? 0));
            AddParameter(command, "$validation_id", observation.ValidationId);
            AddParameter(command, "$name", observation.Name);
            AddParameter(command, "$contract_revision", observation.ContractRevision);
            AddParameter(command, "$contract_command", observation.ContractCommand);
            AddParameter(command, "$actual_command", observation.ActualCommand);
            AddParameter(command, "$normalized_command", observation.NormalizedCommand);
            AddParameter(command, "$working_directory", observation.WorkingDirectory);
            AddParameter(command, "$match_method", observation.MatchMethod);
            AddParameter(command, "$status", observation.Status);
            AddParameter(command, "$exit_code", observation.ExitCode);
            AddParameter(command, "$started_at", observation.StartedAt);
            AddParameter(command, "$completed_at", observation.CompletedAt);
            AddParameter(command, "$duration_ms", observation.DurationMs);
            AddParameter(command, "$output", observation.Output);
            AddParameter(command, "$output_path", observation.OutputPath);
            AddParameter(command, "$tool_name", observation.ToolName);
            AddParameter(command, "$tool_call_id", observation.ToolCallId);
            AddParameter(command, "$capture_source", observation.CaptureSource);
            AddParameter(command, "$attributes_json", observation.AttributesJson);
            AddParameter(command, "$created_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Creates a current validation projection row from a measured observation.
        /// </summary>
        private static TransformValidationResult CreateValidationProjection(TransformValidationObservation observation) =>
            new() {
                SourceObservationId = observation.ObservationId,
                SourceEventSequence = observation.CompletedEventSequence,
                SourceRevision = Math.Max(0, observation.SourceRevision ?? 0),
                Pass = observation.Pass,
                Status = observation.Status,
                ValidationId = observation.ValidationId,
                Name = observation.Name ?? observation.ValidationId ?? "validation",
                ContractCommand = observation.ContractCommand,
                Command = observation.ActualCommand,
                Passed = observation.Status is "passed",
                ExitCode = observation.ExitCode,
                CompletedAt = observation.CompletedAt,
                Output = observation.Output,
                OutputPath = observation.OutputPath,
                MatchMethod = observation.MatchMethod
            };

        /// <summary>
        /// Merges a latest validation projection into existing latest rows.
        /// </summary>
        private static List<TransformValidationResult> MergeValidationProjection(
            IReadOnlyList<TransformValidationResult> current,
            TransformValidationResult projection)
        {
            var rows = new List<TransformValidationResult>(current ?? []);
            if (!string.IsNullOrWhiteSpace(projection.ValidationId)) {
                rows.RemoveAll(row => string.Equals(row.ValidationId, projection.ValidationId, StringComparison.OrdinalIgnoreCase));
            }
            else if (!string.IsNullOrWhiteSpace(projection.Command)) {
                rows.RemoveAll(row => string.Equals(row.Command, projection.Command, StringComparison.OrdinalIgnoreCase));
            }
            rows.Add(projection);
            return [.. rows
                .OrderBy(row => row.ValidationId ?? row.Command, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Formats a compact validation summary for target execution state.
        /// </summary>
        private static string FormatValidationSummary(IReadOnlyList<TransformValidationResult> results)
        {
            var rows = (results ?? []).ToList();
            var passed = rows.Count(result => result.Passed);
            var failed = rows.Count - passed;
            return failed == 0
                ? $"{StringUtils.CountLabel(passed, "validation")} passed."
                : $"{StringUtils.CountLabel(passed, "validation")} passed, {failed} failed.";
        }

        /// <summary>
        /// Validates validation status against the supported measured values.
        /// </summary>
        private static string ValidateValidationStatus(string status)
        {
            status = status.TrimToNull()?.ToLowerInvariant()
                ?? throw new InvalidDataException("Validation observation status is required.");
            return status is "passed" or "failed" or "error" or "timeout" or "cancelled" or "rejected" or "unknown" or "observed"
                ? status
                : throw new InvalidDataException($"Unsupported validation observation status `{status}`.");
        }

        /// <summary>
        /// Normalizes validation command match method.
        /// </summary>
        private static string NormalizeValidationMatchMethod(string matchMethod)
        {
            matchMethod = matchMethod.TrimToNull()?.ToLowerInvariant() ?? "exact";
            return matchMethod is "exact" or "equivalent" or "aggregate" or "rejected"
                ? matchMethod
                : "exact";
        }

        /// <summary>
        /// Creates the current evidence assessment tables.
        /// </summary>
        private static void CreateEvidenceAssessmentSchema(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS evidence_assessments (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    iteration_id INTEGER NULL,
                    pass INTEGER NULL,
                    execution_revision INTEGER NOT NULL,
                    requirement_set_id TEXT NOT NULL,
                    input_hash TEXT NOT NULL,
                    file_capture_id TEXT NULL,
                    status TEXT NOT NULL,
                    requirement_count INTEGER NOT NULL,
                    resolved_count INTEGER NOT NULL,
                    unresolved_count INTEGER NOT NULL,
                    unverified_count INTEGER NOT NULL,
                    rejected_claim_count INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id) REFERENCES targets(transform_id, target_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS evidence_assessment_requirements (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    requirement_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    pattern_instance_id TEXT NULL,
                    pattern_id TEXT NOT NULL,
                    pattern_role TEXT NULL,
                    operation TEXT NULL,
                    form TEXT NULL,
                    form_role TEXT NULL,
                    kind TEXT NULL,
                    expected_presence TEXT NULL,
                    capability TEXT NULL,
                    question TEXT NULL,
                    status TEXT NOT NULL,
                    basis TEXT NULL,
                    summary TEXT NULL,
                    reason TEXT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, requirement_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id) REFERENCES evidence_assessments(transform_id, evidence_assessment_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS evidence_assessment_results (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    result_id TEXT NOT NULL,
                    requirement_id TEXT NOT NULL,
                    result_kind TEXT NOT NULL,
                    status TEXT NOT NULL,
                    basis TEXT NULL,
                    match_count INTEGER NOT NULL,
                    file_count INTEGER NOT NULL,
                    summary TEXT NULL,
                    evidence_json TEXT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, result_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id) REFERENCES evidence_assessments(transform_id, evidence_assessment_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, evidence_assessment_id, requirement_id) REFERENCES evidence_assessment_requirements(transform_id, evidence_assessment_id, requirement_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_requests (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    input_hash TEXT NOT NULL,
                    reason TEXT NULL,
                    requirement_ids_json TEXT NOT NULL,
                    status TEXT NOT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, request_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id) REFERENCES evidence_assessments(transform_id, evidence_assessment_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_claims (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    request_id TEXT NULL,
                    input_hash TEXT NULL,
                    requirement_id TEXT NOT NULL,
                    requirement_ids_json TEXT NOT NULL DEFAULT '[]',
                    status TEXT NULL,
                    evidence_spans_json TEXT NOT NULL DEFAULT '[]',
                    file_path TEXT NULL,
                    line_number INTEGER NULL,
                    diff_side TEXT NULL,
                    quote TEXT NULL,
                    diff_digest TEXT NULL,
                    rationale TEXT NULL,
                    confidence TEXT NULL,
                    validation_status TEXT NULL,
                    rejection_reason TEXT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id) REFERENCES evidence_assessments(transform_id, evidence_assessment_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_claim_requirements (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    requirement_id TEXT NOT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id, ordinal),
                    FOREIGN KEY (transform_id, evidence_assessment_id, claim_id) REFERENCES pattern_review_claims(transform_id, evidence_assessment_id, claim_id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, evidence_assessment_id, requirement_id) REFERENCES evidence_assessment_requirements(transform_id, evidence_assessment_id, requirement_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_observations (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    observation_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    requirement_id TEXT NULL,
                    pattern_id TEXT NULL,
                    pattern_role TEXT NULL,
                    form TEXT NULL,
                    form_role TEXT NULL,
                    basis TEXT NULL,
                    status TEXT NULL,
                    diff_id TEXT NULL,
                    file_path TEXT NULL,
                    start_line INTEGER NULL,
                    end_line INTEGER NULL,
                    diff_side TEXT NULL,
                    quote TEXT NULL,
                    diff_digest TEXT NULL,
                    rationale TEXT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id, observation_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id, claim_id) REFERENCES pattern_review_claims(transform_id, evidence_assessment_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_observation_anchors (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    observation_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    anchor TEXT NOT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id, observation_id, ordinal),
                    FOREIGN KEY (transform_id, evidence_assessment_id, claim_id, observation_id) REFERENCES pattern_review_observations(transform_id, evidence_assessment_id, claim_id, observation_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_scopes (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    complete INTEGER NOT NULL,
                    rationale TEXT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id),
                    FOREIGN KEY (transform_id, evidence_assessment_id, claim_id) REFERENCES pattern_review_claims(transform_id, evidence_assessment_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS pattern_review_scope_items (
                    transform_id TEXT NOT NULL,
                    evidence_assessment_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    item_kind TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    item_value TEXT NOT NULL,
                    PRIMARY KEY (transform_id, evidence_assessment_id, claim_id, item_kind, ordinal),
                    FOREIGN KEY (transform_id, evidence_assessment_id, claim_id) REFERENCES pattern_review_scopes(transform_id, evidence_assessment_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_evidence_assessments_target_latest
                ON evidence_assessments(transform_id, target_id, execution_revision, created_at);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_pattern_review_claim_requirements_requirement
                ON pattern_review_claim_requirements(transform_id, evidence_assessment_id, requirement_id);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_pattern_review_observations_requirement
                ON pattern_review_observations(transform_id, evidence_assessment_id, requirement_id);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS issue_review_claim_row_groundings (
                    transform_id TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    claim_id TEXT NOT NULL,
                    row_ordinal INTEGER NOT NULL,
                    verdict TEXT NOT NULL,
                    grounding_location_ids_json TEXT NOT NULL DEFAULT '[]',
                    primary_grounding_location_id TEXT NULL,
                    explanation TEXT NULL,
                    PRIMARY KEY (transform_id, request_id, claim_id, row_ordinal),
                    FOREIGN KEY (transform_id, request_id, claim_id) REFERENCES issue_review_claims(transform_id, request_id, claim_id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_issue_review_claim_row_groundings_row
                ON issue_review_claim_row_groundings(transform_id, request_id, row_ordinal);
                """);
        }
    }
}
