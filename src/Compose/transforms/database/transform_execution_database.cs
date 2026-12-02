////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_execution_database.cs
//
//  Abstract:
//      Target execution, status, history, and changed-file persistence.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.Json;
using Compose.ChangeAnalysis;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// Target execution, status, history, and changed-file persistence.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Loads a target execution snapshot from SQLite.
        /// </summary>
        internal TargetExecutionState LoadTargetExecutionState(Transform transform, string targetId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            return LoadTargetExecutionState(connection, transform.Id, targetId);
        }

        /// <summary>
        /// Loads the current DB read model for one target execution.
        /// </summary>
        internal TargetExecutionSnapshot LoadTargetExecutionSnapshot(
            Transform transform,
            string targetId,
            bool includePatchContent = true)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var snapshotResult = LoadTargetExecutionSnapshot(connection, transform.Id, targetId, includePatchContent);
            snapshot.Commit();
            return snapshotResult;
        }

        /// <summary>
        /// Loads the execution state and guidance needed to build one target prompt.
        /// </summary>
        internal (
            TargetExecutionSnapshot Snapshot,
            IReadOnlyList<TransformIterationGuidance> Guidance,
            IReadOnlyList<string> InitialContextKinds) LoadTargetExecutionPromptContext(
            Transform transform,
            string targetId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var executionSnapshot = LoadTargetExecutionSnapshot(connection, transform.Id, targetId);
            var guidance = executionSnapshot.State.IterationId is long iterationId
                ? LoadIterationGuidance(
                    connection,
                    transaction: null,
                    transform.Id,
                    iterationId,
                    targetId)
                : [];
            IReadOnlyList<string> initialContextKinds = TransformIterationContextKinds.All;
            if (executionSnapshot.State.IterationId is long currentIterationId) {
                using var iterationCommand = connection.CreateCommand();
                iterationCommand.CommandText = """
                    SELECT initial_context_kinds_json
                    FROM transform_iterations
                    WHERE transform_id = $transform_id
                        AND iteration_id = $iteration_id;
                    """;
                AddParameter(iterationCommand, "$transform_id", transform.Id);
                AddParameter(iterationCommand, "$iteration_id", currentIterationId);
                var contextJson = iterationCommand.ExecuteScalar()?.ToString();
                initialContextKinds = string.IsNullOrWhiteSpace(contextJson)
                    ? TransformIterationContextKinds.All
                    : TransformIterationContextKinds.Normalize(
                        JsonSerializer.Deserialize<List<string>>(
                            contextJson,
                            Settings.DefaultSerializerOptions));
                if (executionSnapshot.ValidationResults.Count == 0
                    && initialContextKinds.Contains(
                        TransformIterationContextKinds.ValidationResults,
                        StringComparer.Ordinal)) {
                    var previousValidationResults = LoadLatestValidationResultsBeforeIteration(
                        connection,
                        transform.Id,
                        targetId,
                        currentIterationId);
                    if (previousValidationResults.Count > 0) {
                        executionSnapshot = executionSnapshot with {
                            PriorIterationValidationResults = previousValidationResults
                        };
                    }
                }
            }
            snapshot.Commit();
            return (executionSnapshot, guidance, initialContextKinds);
        }

        /// <summary>
        /// Loads the latest durable validation snapshot from an earlier iteration.
        /// </summary>
        private static IReadOnlyList<TransformValidationResult> LoadLatestValidationResultsBeforeIteration(
            SqliteConnection connection,
            string transformId,
            string targetId,
            long iterationId)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT state_json
                FROM target_execution_history
                WHERE transform_id = $transform_id
                    AND target_id = $target_id COLLATE NOCASE
                    AND validation_count > 0
                    AND (iteration_id IS NULL OR iteration_id < $iteration_id)
                ORDER BY COALESCE(iteration_id, 0) DESC, execution_revision DESC
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$iteration_id", iterationId);
            var stateJson = command.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(stateJson)) {
                return [];
            }
            return JsonSerializer.Deserialize<TargetExecutionState>(
                stateJson,
                TargetExecutionState.SerializerOptions)?.LatestValidationResults ?? [];
        }

        /// <summary>
        /// Loads only the target revision and validation rows needed by one validation detail.
        /// </summary>
        internal TargetExecutionSnapshot LoadEvidenceValidationSnapshot(
            Transform transform,
            string targetId,
            string validationId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(validationId, nameof(validationId));
            return LoadEvidenceValidationSnapshots(
                transform,
                [targetId],
                validationId,
                validationCommand: null,
                includeOutput: true).Single();
        }

        /// <summary>
        /// Loads only target revisions and validation rows for the requested targets in one read snapshot.
        /// </summary>
        internal IReadOnlyList<TargetExecutionSnapshot> LoadEvidenceValidationSnapshots(
            Transform transform,
            IEnumerable<string> targetIds) =>
            LoadEvidenceValidationSnapshots(
                transform,
                targetIds,
                validationId: null,
                validationCommand: null,
                includeOutput: true);

        /// <summary>
        /// Loads the batched validation projection with optional identity and output detail.
        /// </summary>
        internal IReadOnlyList<TargetExecutionSnapshot> LoadEvidenceValidationSnapshots(
            Transform transform,
            IEnumerable<string> targetIds,
            string validationId,
            string validationCommand,
            bool includeOutput)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var ids = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var revisions = LoadEvidenceValidationRevisions(connection, transform.Id, ids);
            var validations = LoadValidationResults(
                connection,
                transform.Id,
                ids.ToHashSet(StringComparer.OrdinalIgnoreCase),
                validationId,
                validationCommand,
                includeOutput);
            var results = ids.Select(id => {
                var (SourceRevision, ExecutionRevision) = revisions.GetValueOrDefault(id);
                return new TargetExecutionSnapshot {
                    TargetId = id,
                    ExecutionRevision = ExecutionRevision,
                    State = new TargetExecutionState {
                        SourceRevision = SourceRevision
                    },
                    ValidationResults = validations.GetValueOrDefault(id) ?? []
                };
            }).ToList();
            snapshot.Commit();
            return results;
        }

        /// <summary>
        /// Checks failed or missing validations without constructing target snapshots or a findings matrix.
        /// </summary>
        internal bool HasReviewValidationFindings(
            string transformId,
            IReadOnlyList<TransformContractValidation> validations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId);
            ArgumentNullException.ThrowIfNull(validations);
            using var connectionLease = OpenConnectionLease();
            using var command = connectionLease.Connection.CreateCommand();
            AddParameter(command, "$transform_id", transformId);
            if (validations.Count == 0) {
                // Observed-only review includes recorded failures regardless of source revision.
                command.CommandText = """
                    SELECT EXISTS (
                        SELECT 1 FROM target_validations
                        WHERE transform_id = $transform_id AND passed = 0);
                    """;
                return Convert.ToInt64(command.ExecuteScalar()) != 0;
            }
            command.CommandText = """
                SELECT target.target_id, MAX(0, COALESCE(state.source_revision, 0)),
                    result.ordinal, result.validation_id, result.contract_command, result.command, result.passed
                FROM targets target
                LEFT JOIN target_execution_state state
                    ON state.transform_id = target.transform_id AND state.target_id = target.target_id
                LEFT JOIN target_validations result
                    ON result.transform_id = target.transform_id AND result.target_id = target.target_id
                    AND result.source_revision = MAX(0, COALESCE(state.source_revision, 0))
                WHERE target.transform_id = $transform_id
                ORDER BY target.target_id, result.ordinal;
                """;
            using var reader = command.ExecuteReader();
            string currentTargetId = null;
            var sourceRevision = 0;
            var results = new List<TransformValidationResult>();
            while (reader.Read()) {
                var targetId = reader.GetString(0);
                if (currentTargetId is not null
                    && !string.Equals(currentTargetId, targetId, StringComparison.OrdinalIgnoreCase)) {
                    if (HasValidationFindings(sourceRevision, validations, results)) return true;
                    results.Clear();
                }
                currentTargetId = targetId;
                sourceRevision = reader.GetInt32(1);
                if (!reader.IsDBNull(2)) {
                    results.Add(new TransformValidationResult {
                        SourceRevision = sourceRevision,
                        ValidationId = reader.IsDBNull(3) ? null : reader.GetString(3),
                        ContractCommand = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Command = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Passed = reader.GetBoolean(6)
                    });
                }
            }
            return currentTargetId is not null && HasValidationFindings(sourceRevision, validations, results);
        }

        /// <summary>
        /// Checks whether a configured validation lacks a passing result for the current source revision.
        /// </summary>
        private static bool HasValidationFindings(
            int sourceRevision,
            IReadOnlyList<TransformContractValidation> validations,
            IReadOnlyList<TransformValidationResult> results)
        {
            var currentResults = new TransformCurrentValidationResultIndex(sourceRevision, results);
            foreach (var validation in validations) {
                if (currentResults.Find(validation.Id, validation.Command)?.Passed != true) return true;
            }
            return false;
        }

        /// <summary>
        /// Loads source and execution revisions for a batch validation projection.
        /// </summary>
        private static IReadOnlyDictionary<string, (int SourceRevision, int ExecutionRevision)> LoadEvidenceValidationRevisions(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var revisions = new Dictionary<string, (int SourceRevision, int ExecutionRevision)>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id, source_revision, execution_revision
                    FROM target_execution_state
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}};
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    revisions[reader.GetString(0)] = (
                        reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                        reader.IsDBNull(2) ? 0 : reader.GetInt32(2));
                }
            }
            return revisions;
        }

        /// <summary>
        /// Loads current DB read models for the requested target executions using one database connection.
        /// </summary>
        internal IReadOnlyList<TargetExecutionSnapshot> LoadTargetExecutionSnapshots(
            Transform transform,
            IEnumerable<string> targetIds,
            bool includePatchContent = true)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var ids = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var patternInstances = LoadCurrentPatternChangeInstances(
                connection,
                transform.Id,
                ids);
            var executionRows = LoadTargetExecutionRows(connection, transform.Id, ids);
            var states = HydrateTargetExecutionStates(connection, transform.Id, executionRows);
            var targetStates = LoadTargetStatusEntries(connection, transform.Id, ids);
            var fileEvidenceHealth = LoadLatestFileEvidenceHealth(connection, transform.Id, ids);
            var fileEvidenceCaptures = LoadLatestFileEvidenceCaptures(
                connection,
                transform.Id,
                ids,
                includeHistoricalRows: true,
                includePatchContent: includePatchContent);
            var currentFileDiffs = LoadCurrentFileDiffRows(
                connection,
                transform.Id,
                ids,
                includePatchContent)
                .GroupBy(file => file.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    files => files.Key,
                    files => (IReadOnlyList<TransformCurrentFileDiff>)[.. files],
                    StringComparer.OrdinalIgnoreCase);
            var issueEvidenceCaptures = LoadLatestIssueEvidenceCaptures(
                connection,
                transaction: null,
                transform.Id,
                ids);
            var snapshots = ids.Select(id => CreateTargetExecutionSnapshot(
                id,
                states.GetValueOrDefault(id) ?? new TargetExecutionState(),
                targetStates.GetValueOrDefault(id),
                fileEvidenceHealth.GetValueOrDefault(id),
                fileEvidenceCaptures.GetValueOrDefault(id),
                issueEvidenceCaptures.GetValueOrDefault(id),
                patternInstances.GetValueOrDefault(id),
                executionRows.GetValueOrDefault(id).ExecutionRevision,
                currentFileDiffs.GetValueOrDefault(id))).ToList();
            snapshot.Commit();
            return snapshots;
        }

        /// <summary>
        /// Loads current target outcome facts without historical, evidence, patch, or detail payloads.
        /// </summary>
        internal IReadOnlyList<TargetOutcomeFacts> LoadTargetOutcomeFacts(
            Transform transform,
            IEnumerable<string> targetIds,
            bool includeIssueEvidenceCounts = true)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var ids = (targetIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var patternInstances = LoadCurrentPatternChangeInstances(
                connection,
                transform.Id,
                ids);
            var executionRows = LoadTargetExecutionRows(connection, transform.Id, ids);
            var wanted = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var validations = LoadValidationResults(
                connection,
                transform.Id,
                wanted,
                includeOutput: false);
            var changedFileCounts = LoadChangedFileCounts(connection, transform.Id, wanted);
            var targetStates = LoadTargetStatusEntries(connection, transform.Id, ids);
            var fileEvidenceHealth = LoadLatestFileEvidenceHealth(connection, transform.Id, ids);
            var issueEvidenceCounts = includeIssueEvidenceCounts
                ? LoadLatestIssueEvidenceCounts(connection, transform.Id, ids)
                : new Dictionary<string, (int Resolved, int Unresolved, int Unverified)>(
                    StringComparer.OrdinalIgnoreCase);
            var facts = ids.Select(id => CreateTargetOutcomeFacts(
                id,
                executionRows.GetValueOrDefault(id),
                targetStates.GetValueOrDefault(id),
                changedFileCounts.GetValueOrDefault(id),
                validations.GetValueOrDefault(id),
                fileEvidenceHealth.GetValueOrDefault(id),
                issueEvidenceCounts.GetValueOrDefault(id),
                patternInstances.GetValueOrDefault(id))).ToList();
            snapshot.Commit();
            return facts;
        }

        /// <summary>
        /// Loads current changed-file rows without constructing target execution snapshots.
        /// </summary>
        internal IReadOnlyList<TransformCurrentFileDiff> LoadTransformCurrentFileDiffs(
            Transform transform,
            string targetId = null,
            bool includePatchContent = false)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var targetIds = transform.Targets
                .Where(target => string.IsNullOrWhiteSpace(targetId)
                    || string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase))
                .Select(target => target.Id)
                .ToList();
            return LoadCurrentFileDiffs(transform, targetIds, includePatchContent);
        }

        /// <summary>
        /// Loads current changed-file rows for a selected set of targets in one read.
        /// </summary>
        internal IReadOnlyList<TransformCurrentFileDiff> LoadCurrentFileDiffs(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            bool includePatchContent = false)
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
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var files = LoadCurrentFileDiffRows(connection, transform.Id, ids, includePatchContent);
            snapshot.Commit();
            return files;
        }

        /// <summary>
        /// Loads authoritative current diff rows using the caller's read snapshot.
        /// </summary>
        private static IReadOnlyList<TransformCurrentFileDiff> LoadCurrentFileDiffRows(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds,
            bool includePatchContent,
            SqliteTransaction transaction = null)
        {
            var files = new List<TransformCurrentFileDiff>();
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                var diffColumn = includePatchContent ? "diff" : "NULL";
                command.CommandText = $$"""
                    SELECT target_id,
                        path,
                        old_path,
                        change_type,
                        evidence_capture_id,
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
                        attributes_json,
                        iteration_id,
                        pass,
                        execution_revision,
                        event_sequence,
                        source,
                        status,
                        base_branch,
                        captured_at
                    FROM changed_files
                    WHERE transform_id = $transform_id
                      AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE, path COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    files.Add(ReadCurrentFileDiff(reader));
                }
            }
            return files;
        }

        /// <summary>
        /// Loads one current changed-file row and only its matching patch evidence.
        /// </summary>
        internal TransformCurrentFileDiff LoadDashboardCurrentFileDiff(
            Transform transform,
            string targetId,
            string filePath,
            string alternatePath = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            return LoadCurrentFileDiffPairs(
                transform,
                [new CurrentFileDiffRequest(targetId, filePath, alternatePath)],
                includePatchContent: true).SingleOrDefault();
        }

        /// <summary>
        /// Loads only selected current target/file rows and their matching evidence in one read snapshot.
        /// </summary>
        internal IReadOnlyList<TransformCurrentFileDiff> LoadCurrentFileDiffs(
            Transform transform,
            IReadOnlyCollection<(string TargetId, string FilePath)> filePairs,
            bool includePatchContent = false)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(filePairs, nameof(filePairs));
            var requests = filePairs
                .Where(pair =>
                    !string.IsNullOrWhiteSpace(pair.TargetId)
                    && !string.IsNullOrWhiteSpace(pair.FilePath))
                .Select(pair => {
                    var target = transform.GetTarget(pair.TargetId);
                    if (target is null) {
                        return null;
                    }
                    var filePath = pair.FilePath.Trim();
                    var alternatePath = Path.IsPathRooted(filePath)
                        || string.IsNullOrWhiteSpace(target.WorkspaceDirectory)
                            ? null
                            : Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, filePath));
                    return new CurrentFileDiffRequest(target.Id, filePath, alternatePath);
                })
                .Where(request => request is not null)
                .GroupBy(
                    request => string.Join(
                        '\u001f',
                        request.TargetId,
                        request.FilePath,
                        request.AlternatePath ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase)
                .Select(requests => requests.First())
                .ToList();
            return LoadCurrentFileDiffPairs(transform, requests, includePatchContent);
        }

        /// <summary>
        /// Loads selected current file rows using one connection, snapshot, and pair-filtered query.
        /// </summary>
        private IReadOnlyList<TransformCurrentFileDiff> LoadCurrentFileDiffPairs(
            Transform transform,
            IReadOnlyList<CurrentFileDiffRequest> requests,
            bool includePatchContent)
        {
            if (requests.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            using var command = connection.CreateCommand();
            var diffColumn = includePatchContent ? "changed.diff" : "NULL";
            command.CommandText = $$"""
                WITH requested(target_id, file_path, alternate_path) AS (
                    SELECT json_extract(value, '$[0]'),
                        json_extract(value, '$[1]'),
                        json_extract(value, '$[2]')
                    FROM json_each($file_pairs_json)
                )
                SELECT changed.target_id,
                    changed.path,
                    changed.old_path,
                    changed.change_type,
                    changed.evidence_capture_id,
                    {{diffColumn}},
                    changed.diff_digest,
                    changed.hunks_json,
                    changed.added_line_count,
                    changed.deleted_line_count,
                    changed.file_sha256,
                    changed.file_size,
                    changed.language,
                    changed.extension,
                    changed.evidence_status,
                    changed.reason_code,
                    changed.attributes_json,
                    changed.iteration_id,
                    changed.pass,
                    changed.execution_revision,
                    changed.event_sequence,
                    changed.source,
                    changed.status,
                    changed.base_branch,
                    changed.captured_at
                FROM requested
                INNER JOIN changed_files AS changed
                    ON changed.transform_id = $transform_id
                    AND changed.target_id = requested.target_id COLLATE NOCASE
                    AND (REPLACE(changed.path, '\', '/')
                            = REPLACE(requested.file_path, '\', '/') COLLATE NOCASE
                        OR (requested.alternate_path IS NOT NULL
                            AND REPLACE(changed.path, '\', '/')
                                = REPLACE(requested.alternate_path, '\', '/') COLLATE NOCASE))
                ORDER BY changed.target_id COLLATE NOCASE, changed.path COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(
                command,
                "$file_pairs_json",
                JsonSerializer.Serialize(
                    requests.Select(request => new[] {
                        request.TargetId,
                        request.FilePath,
                        request.AlternatePath
                    }),
                    Settings.DefaultSerializerOptions));
            var files = new List<TransformCurrentFileDiff>();
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    files.Add(ReadCurrentFileDiff(reader));
                }
            }
            snapshot.Commit();
            return files;
        }

        /// <summary>
        /// Materializes one pair-filtered current file and evidence row.
        /// </summary>
        private static TransformCurrentFileDiff ReadCurrentFileDiff(SqliteDataReader reader)
        {
            var changeType = Enum.TryParse<FileChangeKind>(reader.GetString(3), ignoreCase: true, out var parsedChangeType)
                ? parsedChangeType
                : FileChangeKind.Modified;
            var source = reader.IsDBNull(21) ? null : reader.GetString(21);
            var status = reader.IsDBNull(22) ? null : reader.GetString(22);
            var captured = (string.Equals(source, TransformFileEvidence.SourceWorkspaceDiff, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(source, TransformFileEvidence.SourceExistingChanges, StringComparison.OrdinalIgnoreCase))
                && (string.Equals(status, TransformFileEvidence.StatusCaptured, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(status, TransformFileEvidence.StatusWorking, StringComparison.OrdinalIgnoreCase));
            return new TransformCurrentFileDiff {
                TargetId = reader.GetString(0),
                FilePath = reader.GetString(1),
                OldPath = reader.IsDBNull(2) ? null : reader.GetString(2),
                ChangeType = changeType,
                RawPatch = captured && !reader.IsDBNull(5) ? reader.GetString(5) : null,
                DiffDigest = captured && !reader.IsDBNull(6) ? reader.GetString(6) : null,
                HunksJson = captured && !reader.IsDBNull(7) ? reader.GetString(7) : null,
                AddedLineCount = captured ? reader.GetInt32(8) : 0,
                DeletedLineCount = captured ? reader.GetInt32(9) : 0,
                FileSha256 = reader.IsDBNull(10) ? null : reader.GetString(10),
                FileSize = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                Language = reader.IsDBNull(12) ? null : reader.GetString(12),
                Extension = reader.IsDBNull(13) ? null : reader.GetString(13),
                EvidenceStatus = reader.IsDBNull(14) ? null : reader.GetString(14),
                ReasonCode = reader.IsDBNull(15) ? null : reader.GetString(15),
                CaptureId = reader.IsDBNull(4) ? null : reader.GetString(4),
                IterationId = reader.IsDBNull(17) ? null : reader.GetInt64(17),
                Pass = reader.IsDBNull(18) ? null : reader.GetInt32(18),
                ExecutionRevision = reader.GetInt32(19),
                EventSequence = reader.IsDBNull(20) ? null : reader.GetInt64(20),
                Source = source,
                Status = status,
                BaseBranch = reader.IsDBNull(23) ? null : reader.GetString(23),
                CapturedAt = reader.IsDBNull(24) ? DateTime.UtcNow : DateTime.Parse(reader.GetString(24))
            };
        }

        /// <summary>
        /// One requested target/file identity with its resolved workspace path.
        /// </summary>
        private sealed record CurrentFileDiffRequest(
            string TargetId,
            string FilePath,
            string AlternatePath);

        /// <summary>
        /// Loads page presence without materializing diffs, review trees, or evidence bodies.
        /// </summary>
        internal TransformDashboardContent LoadDashboardContent(string transformId, bool iterationRunning)
        {
            using var connectionLease = OpenConnectionLease();
            using var command = connectionLease.Connection.CreateCommand();
            command.CommandText = """
                WITH latest_issue_evidence AS (
                    SELECT capture_id,
                        ROW_NUMBER() OVER (
                            PARTITION BY target_id COLLATE NOCASE
                            ORDER BY execution_revision DESC, captured_at DESC, capture_id DESC) AS rank
                    FROM issue_evidence_captures
                    WHERE transform_id = $transform_id
                ),
                latest_issue_sources AS (
                    SELECT capture_id, status,
                        ROW_NUMBER() OVER (
                            PARTITION BY source_id
                            ORDER BY captured_at DESC, capture_id DESC) AS rank
                    FROM issue_captures
                    WHERE transform_id = $transform_id
                )
                SELECT
                    EXISTS (SELECT 1 FROM changed_files WHERE transform_id = $transform_id),
                    (NOT $running AND EXISTS (SELECT 1 FROM edit_group WHERE transform_id = $transform_id))
                        OR ($running AND (
                            EXISTS (SELECT 1 FROM transform_review_published_groups WHERE transform_id = $transform_id)
                            OR EXISTS (SELECT 1 FROM transform_review_published_validations WHERE transform_id = $transform_id))),
                    EXISTS (SELECT 1 FROM target_validations WHERE transform_id = $transform_id)
                        OR EXISTS (
                            SELECT 1 FROM pattern_change_instance instance
                            JOIN target_execution_state current_state
                                ON current_state.transform_id = instance.transform_id
                                AND current_state.target_id = instance.target_id
                                AND current_state.source_revision = instance.source_revision
                            WHERE instance.transform_id = $transform_id)
                        OR EXISTS (
                            SELECT 1 FROM edit_evidence evidence
                            JOIN edit ON edit.transform_id = evidence.transform_id
                                AND edit.target_id = evidence.target_id AND edit.edit_key = evidence.edit_key
                            JOIN target_execution_state current_state
                                ON current_state.transform_id = edit.transform_id
                                AND current_state.target_id = edit.target_id
                                AND current_state.source_revision = edit.source_revision
                            WHERE evidence.transform_id = $transform_id)
                        OR EXISTS (
                            SELECT 1 FROM target_issues issue
                            JOIN latest_issue_sources source ON source.capture_id = issue.issue_capture_id
                            WHERE issue.transform_id = $transform_id AND issue.in_scope = 1
                                AND source.rank = 1 AND source.status = $captured)
                        OR EXISTS (
                            SELECT 1 FROM issue_evidence_rows evidence
                            JOIN latest_issue_evidence capture ON capture.capture_id = evidence.capture_id
                            WHERE evidence.transform_id = $transform_id AND capture.rank = 1);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$running", iterationRunning);
            AddParameter(command, "$captured", TransformIssueCapture.StatusCaptured);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                throw new InvalidDataException("Dashboard content availability could not be read.");
            }
            return new TransformDashboardContent {
                Diff = reader.GetBoolean(0),
                Review = reader.GetBoolean(1),
                Evidence = reader.GetBoolean(2)
            };
        }

        /// <summary>
        /// Loads compact warning counts used by transform catalog presentation.
        /// </summary>
        internal (int FailedValidations, int IssueEvidenceAttention, int DegradedFileEvidence)
            LoadDashboardAttentionCounts(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var failedValidations = ExecuteDashboardCount(connection, """
                SELECT COUNT(*)
                FROM target_validations
                WHERE transform_id = $transform_id
                    AND passed = 0;
                """, transform.Id);
            var issueEvidenceAttention = ExecuteDashboardCount(connection, """
                WITH latest_capture AS (
                    SELECT capture_id,
                        ROW_NUMBER() OVER (
                            PARTITION BY target_id
                            ORDER BY execution_revision DESC,
                                captured_at DESC,
                                capture_id DESC) AS capture_rank
                    FROM issue_evidence_captures
                    WHERE transform_id = $transform_id
                )
                SELECT COUNT(*)
                FROM issue_evidence_rows AS evidence
                INNER JOIN latest_capture AS capture
                    ON capture.capture_id = evidence.capture_id
                    AND capture.capture_rank = 1
                WHERE evidence.transform_id = $transform_id
                    AND evidence.status IN ($unresolved, $unverified);
                """, transform.Id, command => {
                AddParameter(command, "$unresolved", TransformIssueEvidenceStatuses.Unresolved);
                AddParameter(command, "$unverified", TransformIssueEvidenceStatuses.Unverified);
            });
            var degradedFileEvidence = ExecuteDashboardCount(connection, """
                WITH latest_capture AS (
                    SELECT status,
                        ROW_NUMBER() OVER (
                            PARTITION BY target_id
                            ORDER BY COALESCE(event_sequence, 0) DESC,
                                captured_at DESC,
                                capture_id DESC) AS capture_rank
                    FROM file_evidence_captures
                    WHERE transform_id = $transform_id
                )
                SELECT COUNT(*)
                FROM latest_capture
                WHERE capture_rank = 1
                    AND status = $degraded COLLATE NOCASE;
                """, transform.Id, command =>
                    AddParameter(command, "$degraded", TransformFileEvidence.StatusDegraded));
            snapshot.Commit();
            return (failedValidations, issueEvidenceAttention, degradedFileEvidence);
        }

        /// <summary>
        /// Executes one transform-scoped dashboard count query.
        /// </summary>
        private static int ExecuteDashboardCount(
            SqliteConnection connection,
            string sql,
            string transformId,
            Action<SqliteCommand> configure = null)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameter(command, "$transform_id", transformId);
            configure?.Invoke(command);
            return Convert.ToInt32(command.ExecuteScalar() ?? 0);
        }

        /// <summary>
        /// Saves a target execution snapshot and its query indexes into SQLite.
        /// </summary>
        internal void SaveTargetExecutionState(
            Transform transform,
            TransformTarget target,
            TargetExecutionState state)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            state ??= new TargetExecutionState();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            SaveTargetExecutionState(connection, transaction, transform, target, state);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
        }

        /// <summary>
        /// Publishes externally produced changes without recording an execution pass.
        /// </summary>
        private TargetExecutionSnapshot RecordExistingChanges(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TransformFileEvidenceCapture capture)
        {
            var previous = LoadTargetExecutionState(connection, transform.Id, target.Id) ?? new TargetExecutionState();
            var snapshot = SaveTargetExecutionState(
                connection, transaction, transform, target,
                previous with {
                    DecisionKind = null,
                    LatestValidationResults = [],
                    SourceRevision = previous.SourceRevision + 1,
                    LastActivityAt = capture.CapturedAt,
                    UpdatedAt = capture.CapturedAt
                },
                new TargetPassUpdate { CurrentFileEvidenceCapture = capture });
            var savedCapture = InsertFileEvidenceCapture(connection, transaction, transform, target, capture, snapshot.ExecutionRevision);
            var issueEvidence = CreateExistingChangeIssueEvidence(connection, transform, target, snapshot.ExecutionRevision);
            if (issueEvidence is not null) {
                InsertIssueEvidenceCapture(connection, transaction, transform.Id,
                    issueEvidence with { FileEvidenceCaptureId = savedCapture.CaptureId });
            }
            return snapshot;
        }

        /// <summary>
        /// Existing changes start from pending issue locations, without carrying forward an earlier review.
        /// </summary>
        private static TransformIssueEvidenceCapture CreateExistingChangeIssueEvidence(
            SqliteConnection connection,
            Transform transform,
            TransformTarget target,
            int executionRevision)
        {
            if (transform.LoadTransformContract()?.Scope.HasIssueAuthority != true) return null;
            var captures = LoadLatestScopeIssueCaptures(
                connection, transform.Id, transform.ContractMetadata, includeSourceRecords: false);
            var evidence = TransformIssueEvidence.CreateCapture(
                target, transform.ContractMetadata?.Revision, captures, null, executionRevision, []);
            return evidence.IssueCount > 0 ? evidence : null;
        }

        /// <summary>
        /// Records one target execution pass as an operation-sized DB command.
        /// </summary>
        internal TargetExecutionSnapshot RecordTargetPass(
            Transform transform,
            TransformTarget target,
            TargetPassUpdate update)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            update ??= new TargetPassUpdate();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, update.Claim);
            bool hasIssueAuthority = transform.LoadTransformContract()?.Scope.HasIssueAuthority == true;
            if (hasIssueAuthority
                && update.FileEvidenceCapture is not null
                && update.BaselineFileDiffs is null) {
                throw new InvalidOperationException(
                    "Issue-authority pass persistence requires baseline file diffs.");
            }
            var previousState = LoadTargetExecutionState(connection, transform.Id, target.Id);
            var state = ApplyTargetPassUpdate(previousState, update);
            var snapshot = SaveTargetExecutionState(
                connection,
                transaction,
                transform,
                target,
                state,
                update);
            if (update.FileEvidenceCapture is not null) {
                var fileEvidenceCapture = InsertFileEvidenceCapture(
                    connection,
                    transaction,
                    transform,
                    target,
                    update.FileEvidenceCapture,
                    snapshot.ExecutionRevision);
                if (hasIssueAuthority) {
                    RecordIssueEvidenceForCapture(
                        connection, transaction, transform, target, fileEvidenceCapture,
                        snapshot.ExecutionRevision, update.BaselineFileDiffs);
                }
            }
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return snapshot;
        }

        /// <summary>
        /// Saves a confirmed stopped workspace without claiming a completed editing pass.
        /// </summary>
        internal void RecordCanceledCapture(
            Transform transform,
            TransformTarget target,
            TransformFileEvidenceCapture capture,
            TransformQueueClaim claim)
        {
            var baseline = LoadTargetExecutionSnapshot(transform, target.Id).CurrentFileDiffs;
            using var lease = OpenConnectionLease();
            using var transaction = lease.Connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(lease.Connection, transaction, transform.Id);
            ValidateExecutionClaim(lease.Connection, transaction, transform.Id, target.Id, claim);
            var previous = LoadTargetExecutionState(lease.Connection, transform.Id, target.Id) ?? new TargetExecutionState();
            var saved = SaveTargetExecutionState(
                lease.Connection, transaction, transform, target,
                previous with {
                    SourceRevision = previous.SourceRevision + 1,
                    LastActivityAt = capture.CapturedAt,
                    UpdatedAt = capture.CapturedAt
                },
                new TargetPassUpdate { CurrentFileEvidenceCapture = capture });
            var persisted = InsertFileEvidenceCapture(
                lease.Connection, transaction, transform, target, capture, saved.ExecutionRevision);
            if (transform.LoadTransformContract()?.Scope.HasIssueAuthority == true) {
                RecordIssueEvidenceForCapture(
                    lease.Connection, transaction, transform, target, persisted, saved.ExecutionRevision, baseline);
            }
            transaction.Commit();
            ApplyPersistedRootState(lease.Connection, transform);
        }

        /// <summary>
        /// Records issue evidence using the capture's diff delta and pinned contract.
        /// </summary>
        private void RecordIssueEvidenceForCapture(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TransformFileEvidenceCapture capture,
            int executionRevision,
            IReadOnlyList<TransformCurrentFileDiff> baselineDiffs)
        {
            var issueCaptures = LoadLatestScopeIssueCaptures(connection, transform.Id, transform.ContractMetadata);
            var previousCapture = LoadLatestIssueEvidenceCaptures(
                connection, transaction, transform.Id, [target.Id]).GetValueOrDefault(target.Id);
            var currentDiffs = LoadCurrentFileDiffRows(
                connection, transform.Id, [target.Id], includePatchContent: true, transaction: transaction);
            var contractRevision = transform.ContractMetadata?.Revision;
            var carryForward = string.Equals(capture.Status, TransformFileEvidence.StatusCaptured, StringComparison.OrdinalIgnoreCase)
                && capture.Source is not TransformFileEvidence.SourceExistingChanges
                    ? previousCapture
                    : null;
            var issueEvidence = TransformIssueEvidence.CreateCapture(
                target, contractRevision, issueCaptures, capture.CaptureId, executionRevision,
                TransformIssueEvidence.CreateDeltaChanges(baselineDiffs, currentDiffs), carryForward);
            if (issueEvidence.IssueCount > 0) {
                InsertIssueEvidenceCapture(connection, transaction, transform.Id, issueEvidence);
            }
        }

        /// <summary>
        /// Refreshes pure current diffs for explicit edit paths without changing target execution state.
        /// </summary>
        internal void RefreshWorkingCurrentFileDiffs(
            Transform transform,
            TransformTarget target,
            IReadOnlyCollection<string> refreshedPaths,
            TransformFileEvidenceCapture capture,
            TransformQueueClaim claim)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(capture, nameof(capture));
            if (refreshedPaths is not { Count: > 0 }) {
                return;
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
            ReconcileCurrentFileDiffs(
                connection,
                transaction,
                transform,
                target,
                capture,
                LoadCurrentTargetExecutionRevision(connection, transaction, transform.Id, target.Id),
                refreshedPaths,
                TransformFileEvidence.StatusWorking);
            transaction.Commit();
        }

        /// <summary>
        /// Marks current rows ready for evidence overlays after review completes.
        /// </summary>
        internal void MarkCurrentFileDiffOverlaysReady(
            Transform transform,
            TransformTarget target,
            TransformQueueClaim claim)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE changed_files
                SET status = $captured
                WHERE transform_id = $transform_id
                  AND target_id = $target_id COLLATE NOCASE
                  AND status = $working;
                """;
            AddParameter(command, "$captured", TransformFileEvidence.StatusCaptured);
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", target.Id);
            AddParameter(command, "$working", TransformFileEvidence.StatusWorking);
            command.ExecuteNonQuery();
            transaction.Commit();
        }

        /// <summary>
        /// Sets a target decision and active decision tags in one DB transaction.
        /// </summary>
        internal TargetExecutionSnapshot SetDecisionKind(
            Transform transform,
            TransformTarget target,
            TargetExecutionDecisionUpdate update)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            update ??= new TargetExecutionDecisionUpdate();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, update.Claim);
            var snapshot = ApplyTargetExecutionUpdates(
                connection,
                transaction,
                transform,
                target,
                passUpdate: null,
                decisionUpdate: update);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return snapshot;
        }

        /// <summary>
        /// Sets the persisted execution-agent session id for one target.
        /// </summary>
        internal TargetExecutionSnapshot SetAgentSessionId(
            Transform transform,
            TransformTarget target,
            string sessionId,
            TransformQueueClaim claim = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
            var state = LoadTargetExecutionState(connection, transform.Id, target.Id) with {
                AgentSessionId = sessionId.TrimToNull(),
                UpdatedAt = DateTime.UtcNow
            };
            var snapshot = SaveTargetExecutionState(connection, transaction, transform, target, state);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return snapshot;
        }

        /// <summary>
        /// Sets target execution task timeline timestamps.
        /// </summary>
        internal TargetExecutionSnapshot SetExecutionTaskTimeline(
            Transform transform,
            TransformTarget target,
            DateTime? startedAt = null,
            DateTime? completedAt = null,
            bool resetExecutionState = false,
            bool resetProgressState = false,
            TransformQueueClaim claim = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
            var state = LoadTargetExecutionState(connection, transform.Id, target.Id);
            if (startedAt is not null && resetExecutionState) {
                state = ResetTargetIterationState(state);
            }
            else if (startedAt is not null && resetProgressState) {
                state = ResetTargetProgressState(state);
            }
            state = state with {
                StartedAt = startedAt ?? state.StartedAt,
                CompletedAt = completedAt,
                UpdatedAt = DateTime.UtcNow
            };
            var snapshot = SaveTargetExecutionState(connection, transaction, transform, target, state);
            transaction.Commit();
            ApplyPersistedRootState(connection, transform);
            return snapshot;
        }

        /// <summary>
        /// Clears iteration-local execution state while preserving cumulative source and changed-file state.
        /// </summary>
        private static TargetExecutionState ResetTargetIterationState(TargetExecutionState state)
        {
            state ??= new TargetExecutionState();
            return state with {
                AgentSessionId = null,
                DecisionKind = null,
                DecisionOutcome = null,
                DecisionTags = [],
                CompletedPassCount = 0,
                LastActivityAt = null,
                LastChangeAt = null,
                LastPassSummary = null,
                LatestValidationResults = [],
                LastValidationAt = null,
                LastValidationPassed = null,
                LastValidationSummary = null,
                DecisionProgressSignature = null,
                NoProgressPassCount = 0,
                DecisionProgressBlockers = [],
                LastProgressSignatureAt = null
            };
        }

        /// <summary>
        /// Clears iteration-local no-progress budget state while preserving historical execution state.
        /// </summary>
        private static TargetExecutionState ResetTargetProgressState(TargetExecutionState state)
        {
            state ??= new TargetExecutionState();
            return state with {
                DecisionProgressSignature = null,
                NoProgressPassCount = 0,
                DecisionProgressBlockers = [],
                LastProgressSignatureAt = null
            };
        }

        /// <summary>
        /// Loads the latest reported agent activity per requested target.
        /// </summary>
        internal IReadOnlyDictionary<string, TransformTargetActivity> LoadLatestTargetActivities(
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
                return new Dictionary<string, TransformTargetActivity>(StringComparer.OrdinalIgnoreCase);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var result = LoadLatestTargetActivities(connection, transform.Id, ids);
            snapshot.Commit();
            return result;
        }

        /// <summary>
        /// Builds one target execution read model from the current database rows.
        /// </summary>
        private static TargetExecutionSnapshot LoadTargetExecutionSnapshot(
            SqliteConnection connection,
            string transformId,
            string targetId,
            bool includePatchContent = true)
        {
            var executionRows = LoadTargetExecutionRows(connection, transformId, [targetId]);
            var states = HydrateTargetExecutionStates(connection, transformId, executionRows);
            var state = states.GetValueOrDefault(targetId) ?? new TargetExecutionState();
            var fileEvidenceHealth = LoadLatestFileEvidenceHealth(connection, transformId, [targetId]);
            var fileEvidenceCaptures = LoadLatestFileEvidenceCaptures(
                connection,
                transformId,
                [targetId],
                includeHistoricalRows: true,
                includePatchContent: includePatchContent);
            var issueEvidenceCaptures = LoadLatestIssueEvidenceCaptures(
                connection,
                transaction: null,
                transformId,
                [targetId]);
            var patternInstances = LoadCurrentPatternChangeInstances(
                connection,
                transformId,
                [targetId]);
            var currentFileDiffs = LoadCurrentFileDiffRows(
                connection,
                transformId,
                [targetId],
                includePatchContent);
            return CreateTargetExecutionSnapshot(
                targetId,
                state,
                LoadTargetStatusEntry(connection, transformId, targetId),
                fileEvidenceHealth.GetValueOrDefault(targetId),
                fileEvidenceCaptures.GetValueOrDefault(targetId),
                issueEvidenceCaptures.GetValueOrDefault(targetId),
                patternInstances.GetValueOrDefault(targetId),
                executionRows.GetValueOrDefault(targetId).ExecutionRevision,
                currentFileDiffs);
        }

        /// <summary>
        /// Loads one target execution snapshot from normalized rows.
        /// </summary>
        private static TargetExecutionState LoadTargetExecutionState(
            SqliteConnection connection,
            string transformId,
            string targetId)
        {
            return LoadTargetExecutionStates(connection, transformId, [targetId])
                .GetValueOrDefault(targetId)
                ?? new();
        }

        /// <summary>
        /// Loads target execution snapshots for a batch of target ids from normalized rows.
        /// </summary>
        private static IReadOnlyDictionary<string, TargetExecutionState> LoadTargetExecutionStates(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var rows = LoadTargetExecutionRows(connection, transformId, targetIds);
            return HydrateTargetExecutionStates(connection, transformId, rows);
        }

        /// <summary>
        /// Loads current execution-state columns and revisions without dependent row collections.
        /// </summary>
        private static IReadOnlyDictionary<string, (TargetExecutionState State, int ExecutionRevision)> LoadTargetExecutionRows(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var rows = new Dictionary<string, (TargetExecutionState State, int ExecutionRevision)>(
                StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) {
                return rows;
            }
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id,
                        iteration_id,
                        agent_session_id,
                        decision_kind,
                        decision_outcome,
                        decision_tags_json,
                        completed_pass_count,
                        source_revision,
                        last_activity_at,
                        last_change_at,
                        last_pass_summary,
                        last_validation_at,
                        last_validation_passed,
                        last_validation_summary,
                        decision_progress_signature,
                        no_progress_pass_count,
                        decision_progress_blockers_json,
                        last_progress_signature_at,
                        started_at,
                        completed_at,
                        updated_at,
                        execution_revision
                    FROM target_execution_state
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}};
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    rows[targetId] = (
                        ReadTargetExecutionState(reader),
                        reader.IsDBNull(21) ? 0 : reader.GetInt32(21));
                }
            }
            return rows;
        }

        /// <summary>
        /// Adds current validation and changed-file rows to execution-state columns.
        /// </summary>
        private static IReadOnlyDictionary<string, TargetExecutionState> HydrateTargetExecutionStates(
            SqliteConnection connection,
            string transformId,
            IReadOnlyDictionary<string, (TargetExecutionState State, int ExecutionRevision)> rows)
        {
            var wanted = rows.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var states = rows.ToDictionary(
                row => row.Key,
                row => row.Value.State,
                StringComparer.OrdinalIgnoreCase);
            var validations = LoadValidationResults(connection, transformId, wanted);
            var changedFiles = LoadChangedFiles(connection, transformId, wanted);
            foreach (var targetId in states.Keys.ToList()) {
                states[targetId] = states[targetId] with {
                    LatestValidationResults = validations.GetValueOrDefault(targetId) ?? [],
                    ChangedFiles = changedFiles.GetValueOrDefault(targetId) ?? []
                };
            }
            return states;
        }

        /// <summary>
        /// Creates a target execution snapshot from normalized target_execution_state columns.
        /// </summary>
        private static TargetExecutionState ReadTargetExecutionState(SqliteDataReader reader) =>
            new() {
                IterationId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                AgentSessionId = reader.IsDBNull(2) ? null : reader.GetString(2),
                DecisionKind = ParseDecisionKind(reader.IsDBNull(3) ? null : reader.GetString(3)),
                DecisionOutcome = reader.IsDBNull(4) ? null : reader.GetString(4),
                DecisionTags = DeserializeOrNull<List<string>>(
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    Settings.DefaultSerializerOptions) ?? [],
                CompletedPassCount = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
                SourceRevision = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
                LastActivityAt = ReadDateTime(reader, 8),
                LastChangeAt = ReadDateTime(reader, 9),
                LastPassSummary = reader.IsDBNull(10) ? null : reader.GetString(10),
                LastValidationAt = ReadDateTime(reader, 11),
                LastValidationPassed = reader.IsDBNull(12) ? null : reader.GetBoolean(12),
                LastValidationSummary = reader.IsDBNull(13) ? null : reader.GetString(13),
                DecisionProgressSignature = reader.IsDBNull(14) ? null : reader.GetString(14),
                NoProgressPassCount = reader.IsDBNull(15) ? 0 : reader.GetInt32(15),
                DecisionProgressBlockers = DeserializeOrNull<List<TargetDecisionProgressBlocker>>(
                    reader.IsDBNull(16) ? null : reader.GetString(16),
                    TargetExecutionState.SerializerOptions) ?? [],
                LastProgressSignatureAt = ReadDateTime(reader, 17),
                StartedAt = ReadDateTime(reader, 18),
                CompletedAt = ReadDateTime(reader, 19),
                UpdatedAt = ReadDateTime(reader, 20)
            };

        /// <summary>
        /// Loads normalized changed-file rows for requested targets.
        /// </summary>
        private static IReadOnlyDictionary<string, List<FileTransform>> LoadChangedFiles(
            SqliteConnection connection,
            string transformId,
            IReadOnlySet<string> targetIds)
        {
            var results = new Dictionary<string, List<FileTransform>>(StringComparer.OrdinalIgnoreCase);
            if (targetIds.Count == 0) {
                return results;
            }
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id,
                        path,
                        change_type,
                        old_path,
                        evidence_capture_id
                    FROM changed_files
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    if (reader.IsDBNull(1)) {
                        continue;
                    }
                    if (!results.TryGetValue(targetId, out var targetResults)) {
                        targetResults = [];
                        results[targetId] = targetResults;
                    }
                    targetResults.Add(new FileTransform(
                        reader.GetString(1),
                        Enum.TryParse<FileChangeKind>(reader.IsDBNull(2) ? null : reader.GetString(2), out var changeType)
                            ? changeType
                            : FileChangeKind.Modified,
                        oldPath: reader.IsDBNull(3) ? null : reader.GetString(3),
                        evidenceCaptureId: reader.IsDBNull(4) ? null : reader.GetString(4)));
                }
            }
            return results;
        }

        /// <summary>
        /// Counts current changed files for requested targets without materializing file rows.
        /// </summary>
        private static IReadOnlyDictionary<string, int> LoadChangedFileCounts(
            SqliteConnection connection,
            string transformId,
            IReadOnlySet<string> targetIds)
        {
            var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id, COUNT(*)
                    FROM changed_files
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    GROUP BY target_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    results[reader.GetString(0)] = reader.GetInt32(1);
                }
            }
            return results;
        }

        /// <summary>
        /// Loads the compact target-status index rows using the caller's transaction.
        /// </summary>
        private static TransformTargetStatusIndex LoadTargetStatusIndex(
            SqliteConnection connection,
            SqliteTransaction transaction = null)
        {
            var entries = new List<TransformTargetStatusEntry>();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT target_id, status, decision_kind, tags_json, updated_at
                FROM target_status
                ORDER BY target_id COLLATE NOCASE;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                entries.Add(ReadTargetStatusEntry(reader));
            }
            return new TransformTargetStatusIndex {
                Targets = entries
            }.Normalize();
        }

        /// <summary>
        /// Loads one compact target-status row using the caller's connection.
        /// </summary>
        private static TransformTargetStatusEntry LoadTargetStatusEntry(
            SqliteConnection connection,
            string transformId,
            string targetId,
            SqliteTransaction transaction = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT target_id, status, decision_kind, tags_json, updated_at
                FROM target_status
                WHERE transform_id = $transform_id AND target_id = $target_id COLLATE NOCASE
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadTargetStatusEntry(reader) : null;
        }

        /// <summary>
        /// Loads compact target-status rows for a batch of target ids.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformTargetStatusEntry> LoadTargetStatusEntries(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> targetIds)
        {
            var wanted = new HashSet<string>(targetIds ?? [], StringComparer.OrdinalIgnoreCase);
            var entries = new Dictionary<string, TransformTargetStatusEntry>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) {
                return entries;
            }
            foreach (var chunk in ChunkTargetIds(wanted)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk);
                command.CommandText = $$"""
                    SELECT target_id, status, decision_kind, tags_json, updated_at
                    FROM target_status
                    WHERE transform_id = $transform_id
                        AND {{targetPredicate}}
                    ORDER BY target_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    entries[targetId] = ReadTargetStatusEntry(reader);
                }
            }
            return entries;
        }

        /// <summary>
        /// Creates a target-status entry from normalized target_status columns.
        /// </summary>
        private static TransformTargetStatusEntry ReadTargetStatusEntry(SqliteDataReader reader) =>
            new TransformTargetStatusEntry {
                TargetId = reader.IsDBNull(0) ? null : reader.GetString(0),
                Status = reader.IsDBNull(1) ? null : reader.GetString(1),
                DecisionKind = ParseDecisionKind(reader.IsDBNull(2) ? null : reader.GetString(2)),
                Tags = DeserializeOrNull<List<string>>(
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    Settings.DefaultSerializerOptions) ?? [],
                UpdatedAt = ReadDateTime(reader, 4)
            }.Normalize();

        /// <summary>
        /// Parses a persisted decision token.
        /// </summary>
        private static ExecutionDecisionKind? ParseDecisionKind(string value) =>
            Enum.TryParse<ExecutionDecisionKind>(value, ignoreCase: true, out var decision)
                ? decision
                : null;

        /// <summary>
        /// Creates one target execution snapshot from preloaded DB rows.
        /// </summary>
        private static TargetExecutionSnapshot CreateTargetExecutionSnapshot(
            string targetId,
            TargetExecutionState state,
            TransformTargetStatusEntry persistedTargetStatus,
            TransformFileEvidenceHealth fileEvidenceHealth,
            TransformFileEvidenceSnapshot fileEvidenceCapture,
            TransformIssueEvidenceCapture issueEvidenceCapture,
            IReadOnlyList<ChangePatternInstance> patternInstances,
            int executionRevision = 0,
            IReadOnlyList<TransformCurrentFileDiff> currentFileDiffs = null)
        {
            state ??= new TargetExecutionState();
            var targetState = ResolveTargetStatusEntry(targetId, state, persistedTargetStatus);
            return new TargetExecutionSnapshot {
                TargetId = targetId,
                ExecutionRevision = executionRevision,
                State = state,
                TargetStatus = targetState,
                ChangedFiles = state.ChangedFiles ?? [],
                CurrentFileDiffs = currentFileDiffs ?? [],
                ValidationResults = state.LatestValidationResults ?? [],
                PatternInstances = patternInstances ?? [],
                FileEvidenceHealth = fileEvidenceHealth,
                FileEvidenceCapture = fileEvidenceCapture,
                IssueEvidenceCapture = issueEvidenceCapture
            };
        }

        /// <summary>
        /// Creates compact current target outcome facts from preloaded rows.
        /// </summary>
        private static TargetOutcomeFacts CreateTargetOutcomeFacts(
            string targetId,
            (TargetExecutionState State, int ExecutionRevision) execution,
            TransformTargetStatusEntry persistedTargetStatus,
            int changedFileCount,
            IReadOnlyList<TransformValidationResult> validationResults,
            TransformFileEvidenceHealth fileEvidenceHealth,
            (int Resolved, int Unresolved, int Unverified) issueEvidenceCounts,
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            var state = execution.State ?? new TargetExecutionState();
            return new TargetOutcomeFacts {
                TargetId = targetId,
                ExecutionRevision = execution.ExecutionRevision,
                State = state,
                TargetStatus = ResolveTargetStatusEntry(targetId, state, persistedTargetStatus),
                ChangedFileCount = changedFileCount,
                ValidationResults = validationResults ?? [],
                FileEvidenceHealth = fileEvidenceHealth,
                ResolvedIssueCount = issueEvidenceCounts.Resolved,
                UnresolvedIssueCount = issueEvidenceCounts.Unresolved,
                UnverifiedIssueCount = issueEvidenceCounts.Unverified,
                PatternInstances = patternInstances ?? []
            };
        }

        /// <summary>
        /// Saves one target execution snapshot and refreshes its derived rows in the current transaction.
        /// </summary>
        private static TargetExecutionSnapshot SaveTargetExecutionState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TargetExecutionState state,
            TargetPassUpdate passUpdate = null)
        {
            var executionRevision = QueryNextTargetExecutionRevision(connection, transaction, transform.Id, target.Id);
            DeleteRowsForTarget(connection, transaction, "target_validations", transform.Id, target.Id);
            InsertTargetExecution(connection, transaction, transform, target, state, executionRevision);
            InsertTargetExecutionIndexes(connection, transaction, transform, target, state, executionRevision);
            var currentCapture = passUpdate?.CurrentFileEvidenceCapture;
            if (string.Equals(
                currentCapture?.Status,
                TransformFileEvidence.StatusCaptured,
                StringComparison.OrdinalIgnoreCase)) {
                ReconcileCurrentFileDiffs(
                    connection,
                    transaction,
                    transform,
                    target,
                    currentCapture,
                    executionRevision,
                    rowStatus: TransformFileEvidence.StatusWorking);
            }
            else if (passUpdate is not null) {
                ReconcileChangedFileOwnershipFallback(
                    connection,
                    transaction,
                    transform,
                    target,
                    state,
                    executionRevision);
            }
            var changedFiles = LoadChangedFiles(
                    connection,
                    transform.Id,
                    new HashSet<string>([target.Id], StringComparer.OrdinalIgnoreCase))
                .GetValueOrDefault(target.Id) ?? [];
            state = state with {
                ChangedFiles = changedFiles
            };
            InsertTargetExecutionHistory(connection, transaction, transform.Id, target.Id, state, executionRevision);
            var currentTargetStatus = LoadTargetStatusIndex(connection, transaction);
            var nextTargetStatusEntry = ResolveTargetStatusEntry(
                target.Id,
                state,
                currentTargetStatus.GetTarget(target.Id));
            var targetState = currentTargetStatus.Upsert(nextTargetStatusEntry);
            var updatedAt = DateTime.UtcNow;
            var rootState = LoadRootState(connection, transaction) ?? CreateRootState(transform);
            var nextRootState = rootState with {
                UpdatedAt = updatedAt,
                TargetStatus = TransformTargetStatusIndex.Reconcile(
                    targetState,
                    transform.Targets,
                    rootState.QueueState)
            };
            var persistedTargetStatusEntry = nextRootState.TargetStatus.GetTarget(target.Id) ?? nextTargetStatusEntry;
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertChangedTargetStatusEntries(connection, transaction, transform.Id, currentTargetStatus, nextRootState.TargetStatus);
            return new TargetExecutionSnapshot {
                TargetId = target.Id,
                ExecutionRevision = executionRevision,
                State = state,
                TargetStatus = persistedTargetStatusEntry,
                ChangedFiles = state.ChangedFiles ?? [],
                ValidationResults = state.LatestValidationResults ?? [],
            };
        }

        /// <summary>
        /// Applies pass updates to one target execution snapshot inside the current transaction.
        /// </summary>
        private TargetExecutionSnapshot ApplyTargetExecutionUpdates(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TargetPassUpdate passUpdate,
            TargetExecutionDecisionUpdate decisionUpdate)
        {
            var state = LoadTargetExecutionState(connection, transform.Id, target.Id);
            if (passUpdate is not null) {
                state = ApplyTargetPassUpdate(state, passUpdate);
            }
            List<string> decisionTags = null;
            if (decisionUpdate is not null) {
                var normalizedTags = StringUtils.ToKebabCase(decisionUpdate.Tags);
                decisionTags = decisionUpdate.Decision is null or ExecutionDecisionKind.Done
                    ? []
                    : normalizedTags;
                var nextProgressSignature = decisionUpdate.DecisionProgressSignature.TrimToNull() ?? state.DecisionProgressSignature;
                state = state with {
                    DecisionKind = decisionUpdate.Decision,
                    DecisionOutcome = decisionUpdate.Reason,
                    DecisionTags = decisionTags,
                    DecisionProgressSignature = nextProgressSignature,
                    NoProgressPassCount = decisionUpdate.NoProgressPassCount ?? state.NoProgressPassCount,
                    DecisionProgressBlockers = [.. (decisionUpdate.DecisionProgressBlockers ?? state.DecisionProgressBlockers ?? [])],
                    LastProgressSignatureAt = !string.Equals(
                        nextProgressSignature,
                        state.DecisionProgressSignature.TrimToNull(),
                        StringComparison.Ordinal)
                        ? DateTime.UtcNow
                        : state.LastProgressSignatureAt,
                    UpdatedAt = DateTime.UtcNow
                };
            }
            var snapshot = SaveTargetExecutionState(
                connection,
                transaction,
                transform,
                target,
                state,
                passUpdate);
            return snapshot;
        }

        /// <summary>
        /// Starts a fresh iteration-local execution while retaining cumulative source and changed-file state.
        /// </summary>
        private TargetExecutionSnapshot ResetTargetExecutionForIteration(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            long iterationId,
            DateTime startedAt)
        {
            var previous = LoadTargetExecutionState(connection, transform.Id, target.Id);
            var state = ResetTargetIterationState(previous) with {
                IterationId = iterationId,
                StartedAt = startedAt,
                CompletedAt = null,
                UpdatedAt = startedAt
            };
            return SaveTargetExecutionState(connection, transaction, transform, target, state);
        }

        /// <summary>
        /// Applies an execution-pass command payload to an existing target execution snapshot.
        /// </summary>
        private static TargetExecutionState ApplyTargetPassUpdate(
            TargetExecutionState state,
            TargetPassUpdate update)
        {
            state ??= new TargetExecutionState();
            update ??= new TargetPassUpdate();
            var timestamp = update.ObservedAt == default
                ? DateTime.UtcNow
                : update.ObservedAt.ToUniversalTime();
            var currentCapture = update.CurrentFileEvidenceCapture;
            var currentChangedFiles = string.Equals(
                    currentCapture?.Status,
                    TransformFileEvidence.StatusCaptured,
                    StringComparison.OrdinalIgnoreCase)
                ? TransformFileEvidence.ToChangedFiles(currentCapture)
                : null;
            var changedFiles = currentChangedFiles is not null
                ? [.. currentChangedFiles]
                : MergeChangedFiles(state.ChangedFiles, update.ChangedFiles);
            var sourceRevision = Math.Max(0, state.SourceRevision) + (update.HadChanges ? 1 : 0);
            return state with {
                ChangedFiles = changedFiles,
                CompletedPassCount = Math.Max(0, state.CompletedPassCount) + 1,
                SourceRevision = sourceRevision,
                LastActivityAt = timestamp,
                LastChangeAt = update.HadChanges ? timestamp : state.LastChangeAt,
                LastPassSummary = update.PassSummary.TrimToNull(),
                UpdatedAt = timestamp
            };
        }

        /// <summary>
        /// Merges pass-local changed-file evidence into the persisted target/iteration aggregate.
        /// </summary>
        private static List<FileTransform> MergeChangedFiles(
            IEnumerable<FileTransform> current,
            IEnumerable<FileTransform> updates)
        {
            var files = new Dictionary<string, FileTransform>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in current ?? []) {
                if (string.IsNullOrWhiteSpace(file?.FilePath)) {
                    continue;
                }
                files[NormalizeChangedFileKey(file.FilePath)] = CopyFileTransform(file);
            }
            foreach (var update in updates ?? []) {
                if (string.IsNullOrWhiteSpace(update?.FilePath)) {
                    continue;
                }
                var normalizedUpdate = CopyFileTransform(update);
                var key = NormalizeChangedFileKey(normalizedUpdate.FilePath);
                if (normalizedUpdate.ChangeType is FileChangeKind.Renamed
                    && !string.IsNullOrWhiteSpace(normalizedUpdate.OldPath)) {
                    var oldKey = NormalizeChangedFileKey(normalizedUpdate.OldPath);
                    if (files.TryGetValue(oldKey, out var oldFile)) {
                        files.Remove(oldKey);
                        var renameFold = FoldChangedFile(oldFile, normalizedUpdate);
                        if (renameFold is not null) {
                            files[NormalizeChangedFileKey(renameFold.FilePath)] = renameFold;
                        }
                        continue;
                    }
                }
                if (!files.TryGetValue(key, out var existing)) {
                    files[key] = normalizedUpdate;
                    continue;
                }
                var folded = FoldChangedFile(existing, normalizedUpdate);
                if (folded is null) {
                    files.Remove(key);
                }
                else {
                    files[NormalizeChangedFileKey(folded.FilePath)] = folded;
                }
            }
            return [.. files.Values.OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Folds two observations for the same logical file into one net target/iteration change.
        /// </summary>
        private static FileTransform FoldChangedFile(FileTransform current, FileTransform update)
        {
            current = CopyFileTransform(current);
            update = CopyFileTransform(update);
            return (current.ChangeType, update.ChangeType) switch {
                (FileChangeKind.Created, FileChangeKind.Deleted) => null,
                (FileChangeKind.Created, FileChangeKind.Modified) => update with {
                    ChangeType = FileChangeKind.Created,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Created, FileChangeKind.Renamed) => update with {
                    ChangeType = FileChangeKind.Created,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Deleted, FileChangeKind.Created) => update with {
                    ChangeType = FileChangeKind.Modified,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Deleted, FileChangeKind.Modified) => update with {
                    ChangeType = FileChangeKind.Modified,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Modified, FileChangeKind.Created) => update with {
                    ChangeType = FileChangeKind.Modified,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Modified, FileChangeKind.Deleted) => update,
                (FileChangeKind.Modified, FileChangeKind.Renamed) => update with {
                    ChangeType = FileChangeKind.Renamed,
                    OldPath = current.OldPath.TrimToNull() ?? update.OldPath
                },
                (FileChangeKind.Renamed, FileChangeKind.Modified) => update with {
                    ChangeType = FileChangeKind.Renamed,
                    OldPath = current.OldPath
                },
                (FileChangeKind.Renamed, FileChangeKind.Deleted) => update with {
                    OldPath = current.OldPath
                },
                (FileChangeKind.Renamed, FileChangeKind.Renamed) => update with {
                    OldPath = current.OldPath.TrimToNull() ?? update.OldPath
                },
                _ => update with {
                    OldPath = update.OldPath.TrimToNull() ?? current.OldPath
                }
            };
        }

        /// <summary>
        /// Copies changed-file projection metadata into a fresh record.
        /// </summary>
        private static FileTransform CopyFileTransform(FileTransform file) =>
            new(
                file.FilePath,
                file.ChangeType,
                file.OldPath,
                file.EvidenceCaptureId);

        /// <summary>
        /// Normalizes a changed-file key for case-insensitive net-change folding.
        /// </summary>
        private static string NormalizeChangedFileKey(string filePath) =>
            PathUtils.Normalize(filePath);

        /// <summary>
        /// Resolves the target status entry using one central precedence rule.
        /// </summary>
        private static TransformTargetStatusEntry ResolveTargetStatusEntry(
            string targetId,
            TargetExecutionState state,
            TransformTargetStatusEntry persisted)
        {
            var executionEntry = TransformTargetStatusEntry.FromExecutionState(targetId, state);
            persisted = persisted?.Normalize();
            if (persisted is null) {
                return executionEntry;
            }
            var persistedStatus = persisted.ToBackgroundTaskStatus();
            if (state?.CompletedAt is not null
                && state.DecisionKind is (ExecutionDecisionKind.Blocked or ExecutionDecisionKind.Failed or ExecutionDecisionKind.Canceled or ExecutionDecisionKind.Done)
                && persistedStatus is not (BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running)) {
                return executionEntry;
            }
            if (persistedStatus is BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running) {
                return (persisted with {
                    DecisionKind = executionEntry.DecisionKind ?? persisted.DecisionKind,
                    Tags = executionEntry.DecisionKind is null ? persisted.Tags : executionEntry.Tags
                }).Normalize();
            }
            if (state?.DecisionKind is ExecutionDecisionKind.Blocked
                or ExecutionDecisionKind.Failed
                or ExecutionDecisionKind.Canceled
                or ExecutionDecisionKind.Done) {
                return executionEntry;
            }
            if (persistedStatus is BackgroundTaskStatus.Blocked
                or BackgroundTaskStatus.Failed
                or BackgroundTaskStatus.Canceled
                or BackgroundTaskStatus.Completed) {
                return persisted;
            }
            return executionEntry;
        }

        /// <summary>
        /// Inserts compact target status index rows.
        /// </summary>
        private static void InsertTargetStatus(SqliteConnection connection, SqliteTransaction transaction, Transform transform)
        {
            InsertTargetStatus(connection, transaction, transform.Id, transform.TargetStatus);
        }

        /// <summary>
        /// Inserts compact target status index rows for a transform id.
        /// </summary>
        private static void InsertTargetStatus(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformTargetStatusIndex targetState)
        {
            foreach (var entry in targetState?.Normalize().Targets ?? []) {
                InsertTargetStatusEntry(connection, transaction, transformId, entry);
            }
        }

        /// <summary>
        /// Upserts only target-status entries that changed between two indexes.
        /// </summary>
        private static void UpsertChangedTargetStatusEntries(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformTargetStatusIndex current,
            TransformTargetStatusIndex next)
        {
            current = current?.Normalize() ?? new TransformTargetStatusIndex();
            next = next?.Normalize() ?? new TransformTargetStatusIndex();
            var currentEntries = current.Targets.ToDictionary(entry => entry.TargetId, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in next.Targets) {
                if (!currentEntries.TryGetValue(entry.TargetId, out var currentEntry)
                    || !string.Equals(Serialize(currentEntry), Serialize(entry), StringComparison.Ordinal)) {
                    InsertTargetStatusEntry(connection, transaction, transformId, entry);
                }
            }
        }

        /// <summary>
        /// Inserts or updates a compact target status row.
        /// </summary>
        private static void InsertTargetStatusEntry(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformTargetStatusEntry entry)
        {
            entry = entry?.Normalize();
            if (entry is null || string.IsNullOrWhiteSpace(entry.TargetId)) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO target_status (transform_id, target_id, status, decision_kind, tags_json, updated_at)
                VALUES ($transform_id, $target_id, $status, $decision_kind, $tags_json, $updated_at)
                ON CONFLICT(transform_id, target_id) DO UPDATE SET
                    status = excluded.status,
                    decision_kind = excluded.decision_kind,
                    tags_json = excluded.tags_json,
                    updated_at = excluded.updated_at;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", entry.TargetId);
            AddParameter(command, "$status", entry.Status);
            AddParameter(command, "$decision_kind", entry.DecisionKind?.ToString());
            AddParameter(command, "$tags_json", JsonSerializer.Serialize(entry.Tags ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$updated_at", entry.UpdatedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts the target execution snapshot row.
        /// </summary>
        private static void InsertTargetExecution(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TargetExecutionState executionState,
            int executionRevision)
        {
            executionState ??= new TargetExecutionState();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO target_execution_state (
                    transform_id,
                    target_id,
                    execution_revision,
                    iteration_id,
                    agent_session_id,
                    decision_kind,
                    decision_outcome,
                    decision_tags_json,
                    completed_pass_count,
                    source_revision,
                    last_activity_at,
                    last_change_at,
                    last_pass_summary,
                    last_validation_at,
                    last_validation_passed,
                    last_validation_summary,
                    decision_progress_signature,
                    no_progress_pass_count,
                    decision_progress_blockers_json,
                    last_progress_signature_at,
                    started_at,
                    completed_at,
                    updated_at)
                VALUES (
                    $transform_id,
                    $target_id,
                    $execution_revision,
                    $iteration_id,
                    $agent_session_id,
                    $decision_kind,
                    $decision_outcome,
                    $decision_tags_json,
                    $completed_pass_count,
                    $source_revision,
                    $last_activity_at,
                    $last_change_at,
                    $last_pass_summary,
                    $last_validation_at,
                    $last_validation_passed,
                    $last_validation_summary,
                    $decision_progress_signature,
                    $no_progress_pass_count,
                    $decision_progress_blockers_json,
                    $last_progress_signature_at,
                    $started_at,
                    $completed_at,
                    $updated_at)
                ON CONFLICT(transform_id, target_id) DO UPDATE SET
                    execution_revision = excluded.execution_revision,
                    iteration_id = excluded.iteration_id,
                    agent_session_id = excluded.agent_session_id,
                    decision_kind = excluded.decision_kind,
                    decision_outcome = excluded.decision_outcome,
                    decision_tags_json = excluded.decision_tags_json,
                    completed_pass_count = excluded.completed_pass_count,
                    source_revision = excluded.source_revision,
                    last_activity_at = excluded.last_activity_at,
                    last_change_at = excluded.last_change_at,
                    last_pass_summary = excluded.last_pass_summary,
                    last_validation_at = excluded.last_validation_at,
                    last_validation_passed = excluded.last_validation_passed,
                    last_validation_summary = excluded.last_validation_summary,
                    decision_progress_signature = excluded.decision_progress_signature,
                    no_progress_pass_count = excluded.no_progress_pass_count,
                    decision_progress_blockers_json = excluded.decision_progress_blockers_json,
                    last_progress_signature_at = excluded.last_progress_signature_at,
                    started_at = excluded.started_at,
                    completed_at = excluded.completed_at,
                    updated_at = excluded.updated_at;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", target.Id);
            AddParameter(command, "$execution_revision", executionRevision);
            AddParameter(command, "$iteration_id", executionState?.IterationId ?? transform.QueueState?.IterationId);
            AddParameter(command, "$agent_session_id", executionState?.AgentSessionId);
            AddParameter(command, "$decision_kind", executionState?.DecisionKind?.ToString());
            AddParameter(command, "$decision_outcome", executionState?.DecisionOutcome);
            AddParameter(command, "$decision_tags_json", JsonSerializer.Serialize(executionState?.DecisionTags ?? [], Settings.DefaultSerializerOptions));
            AddParameter(command, "$completed_pass_count", executionState?.CompletedPassCount ?? 0);
            AddParameter(command, "$source_revision", Math.Max(0, executionState?.SourceRevision ?? 0));
            AddParameter(command, "$last_activity_at", executionState?.LastActivityAt);
            AddParameter(command, "$last_change_at", executionState?.LastChangeAt);
            AddParameter(command, "$last_pass_summary", executionState?.LastPassSummary);
            AddParameter(command, "$last_validation_at", executionState?.LastValidationAt);
            AddParameter(command, "$last_validation_passed", executionState?.LastValidationPassed);
            AddParameter(command, "$last_validation_summary", executionState?.LastValidationSummary);
            AddParameter(command, "$decision_progress_signature", executionState?.DecisionProgressSignature);
            AddParameter(command, "$no_progress_pass_count", executionState?.NoProgressPassCount ?? 0);
            AddParameter(command, "$decision_progress_blockers_json", JsonSerializer.Serialize(executionState?.DecisionProgressBlockers ?? [], TargetExecutionState.SerializerOptions));
            AddParameter(command, "$last_progress_signature_at", executionState?.LastProgressSignatureAt);
            AddParameter(command, "$started_at", executionState?.StartedAt);
            AddParameter(command, "$completed_at", executionState?.CompletedAt);
            AddParameter(command, "$updated_at", executionState?.UpdatedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts queryable index rows derived from target execution snapshots.
        /// </summary>
        private static void InsertTargetExecutionIndexes(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TargetExecutionState state,
            int executionRevision)
        {
            if (state is null) {
                return;
            }
            InsertTargetValidationIndexes(
                connection,
                transaction,
                transform,
                target,
                state,
                executionRevision);
        }

        /// <summary>
        /// Replaces one target's authoritative current diff from a complete current workspace capture.
        /// </summary>
        private static void ReconcileCurrentFileDiffs(
                SqliteConnection connection,
                SqliteTransaction transaction,
                Transform transform,
                TransformTarget target,
                TransformFileEvidenceCapture capture,
                int executionRevision,
                IReadOnlyCollection<string> refreshedPaths = null,
                string rowStatus = null)
            {
                if (refreshedPaths is null) {
                    DeleteRowsForTarget(connection, transaction, "changed_files", transform.Id, target.Id);
                }
                else {
                    foreach (var path in refreshedPaths
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .Select(PathUtils.Normalize)
                        .Distinct(StringComparer.OrdinalIgnoreCase)) {
                        using var delete = connection.CreateCommand();
                        delete.Transaction = transaction;
                        delete.CommandText = """
                            DELETE FROM changed_files
                            WHERE transform_id = $transform_id
                              AND target_id = $target_id COLLATE NOCASE
                              AND path = $path COLLATE NOCASE;
                            """;
                        AddParameter(delete, "$transform_id", transform.Id);
                        AddParameter(delete, "$target_id", target.Id);
                        AddParameter(delete, "$path", path);
                        delete.ExecuteNonQuery();
                    }
                }
                foreach (var change in (capture.Changes ?? []).OrderBy(change => change.Ordinal)) {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO changed_files (
                            transform_id,
                            target_id,
                            execution_revision,
                            ordinal,
                            path,
                            old_path,
                            change_type,
                            evidence_capture_id,
                            iteration_id,
                            pass,
                            event_sequence,
                            source,
                            status,
                            base_branch,
                            captured_at,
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
                            $target_id,
                            $execution_revision,
                            $ordinal,
                            $path,
                            $old_path,
                            $change_type,
                            $evidence_capture_id,
                            $iteration_id,
                            $pass,
                            $event_sequence,
                            $source,
                            $status,
                            $base_branch,
                            $captured_at,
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
                    AddParameter(command, "$transform_id", transform.Id);
                    AddParameter(command, "$target_id", target.Id);
                    AddParameter(command, "$execution_revision", executionRevision);
                    AddParameter(command, "$ordinal", change.Ordinal);
                    AddParameter(command, "$path", change.Path);
                    AddParameter(command, "$old_path", change.OldPath);
                    AddParameter(command, "$change_type", change.ChangeType.ToString());
                    AddParameter(command, "$evidence_capture_id", capture.CaptureId);
                    AddParameter(command, "$iteration_id", capture.IterationId);
                    AddParameter(command, "$pass", capture.Pass);
                    AddParameter(command, "$event_sequence", capture.EventSequence);
                    AddParameter(command, "$source", capture.Source);
                    AddParameter(command, "$status", rowStatus.TrimToNull() ?? capture.Status);
                    AddParameter(command, "$base_branch", capture.BaseBranch);
                    AddParameter(command, "$captured_at", capture.CapturedAt);
                    AddParameter(command, "$diff", change.Diff);
                    AddParameter(command, "$diff_digest", change.DiffDigest);
                    AddParameter(command, "$hunks_json", change.HunksJson);
                    AddParameter(command, "$added_line_count", change.AddedLineCount);
                    AddParameter(command, "$deleted_line_count", change.DeletedLineCount);
                    AddParameter(command, "$file_sha256", change.FileSha256);
                    AddParameter(command, "$file_size", change.FileSize);
                    AddParameter(command, "$language", change.Language);
                    AddParameter(command, "$extension", change.Extension);
                    AddParameter(command, "$evidence_status", change.EvidenceStatus);
                    AddParameter(command, "$reason_code", change.ReasonCode);
                    AddParameter(command, "$attributes_json", change.AttributesJson);
                    command.ExecuteNonQuery();
                }
            }

            /// <summary>
            /// Loads the current target execution revision for claim-bound projection writes.
            /// </summary>
            private static int LoadCurrentTargetExecutionRevision(
                SqliteConnection connection,
                SqliteTransaction transaction,
                string transformId,
                string targetId)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT execution_revision
                    FROM target_execution_state
                    WHERE transform_id = $transform_id
                      AND target_id = $target_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$target_id", targetId);
                return Convert.ToInt32(command.ExecuteScalar() ?? 0);
            }

            /// <summary>
            /// Reconciles pass-reported ownership when no rich current capture is available.
            /// </summary>
            private static void ReconcileChangedFileOwnershipFallback(
                    SqliteConnection connection,
                    SqliteTransaction transaction,
                    Transform transform,
                    TransformTarget target,
                    TargetExecutionState state,
                    int executionRevision)
                {
                    var current = (state.ChangedFiles ?? [])
                        .Where(file => !string.IsNullOrWhiteSpace(file?.FilePath))
                        .ToDictionary(
                            file => NormalizeChangedFileKey(file.FilePath),
                            StringComparer.OrdinalIgnoreCase);
                    using (var load = connection.CreateCommand()) {
                        load.Transaction = transaction;
                        load.CommandText = """
                            SELECT path
                            FROM changed_files
                            WHERE transform_id = $transform_id AND target_id = $target_id COLLATE NOCASE;
                            """;
                        AddParameter(load, "$transform_id", transform.Id);
                        AddParameter(load, "$target_id", target.Id);
                        var removed = new List<string>();
                        using (var reader = load.ExecuteReader()) {
                            while (reader.Read()) {
                                var path = reader.GetString(0);
                                if (!current.ContainsKey(NormalizeChangedFileKey(path))) {
                                    removed.Add(path);
                                }
                                }
                        }
                        foreach (var path in removed) {
                            using var delete = connection.CreateCommand();
                            delete.Transaction = transaction;
                            delete.CommandText = """
                                DELETE FROM changed_files
                                WHERE transform_id = $transform_id
                                  AND target_id = $target_id COLLATE NOCASE
                                  AND path = $path COLLATE NOCASE;
                                """;
                            AddParameter(delete, "$transform_id", transform.Id);
                            AddParameter(delete, "$target_id", target.Id);
                            AddParameter(delete, "$path", path);
                            delete.ExecuteNonQuery();
                        }
                    }
                    var ordinal = 0;
                    foreach (var file in current.Values.OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)) {
                        using var command = connection.CreateCommand();
                        command.Transaction = transaction;
                        command.CommandText = """
                            INSERT INTO changed_files (
                                transform_id,
                                target_id,
                                execution_revision,
                                ordinal,
                                path,
                                old_path,
                                change_type,
                                evidence_capture_id)
                            VALUES (
                                $transform_id,
                                $target_id,
                                $execution_revision,
                                $ordinal,
                                $path,
                                $old_path,
                                $change_type,
                                $evidence_capture_id)
                            ON CONFLICT(transform_id, target_id, path) DO UPDATE SET
                                ordinal = excluded.ordinal,
                                old_path = excluded.old_path,
                                change_type = excluded.change_type,
                                evidence_capture_id = COALESCE(excluded.evidence_capture_id, changed_files.evidence_capture_id);
                            """;
                        AddParameter(command, "$transform_id", transform.Id);
                        AddParameter(command, "$target_id", target.Id);
                        AddParameter(command, "$execution_revision", executionRevision);
                        AddParameter(command, "$ordinal", ordinal++);
                        AddParameter(command, "$path", file.FilePath);
                        AddParameter(command, "$old_path", file.OldPath);
                        AddParameter(command, "$change_type", file.ChangeType.ToString());
                        AddParameter(command, "$evidence_capture_id", file.EvidenceCaptureId);
                        command.ExecuteNonQuery();
                    }
                }

        /// <summary>
        /// Inserts current validation indexes derived from one target execution state.
        /// </summary>
        private static void InsertTargetValidationIndexes(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            TransformTarget target,
            TargetExecutionState state,
            int executionRevision)
        {
            for (var index = 0; index < (state.LatestValidationResults?.Count ?? 0); index++) {
                var validation = state.LatestValidationResults[index];
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO target_validations (
                        transform_id,
                        target_id,
                        execution_revision,
                        ordinal,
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
                        output,
                        output_path)
                    VALUES (
                        $transform_id,
                        $target_id,
                        $execution_revision,
                        $ordinal,
                        $source_observation_id,
                        $source_event_sequence,
                        $source_revision,
                        $pass,
                        $status,
                        $validation_id,
                        $name,
                        $contract_command,
                        $command,
                        $passed,
                        $exit_code,
                        $completed_at,
                        $match_method,
                        $output,
                        $output_path);
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$target_id", target.Id);
                AddParameter(command, "$execution_revision", executionRevision);
                AddParameter(command, "$ordinal", index);
                AddParameter(command, "$source_observation_id", validation.SourceObservationId);
                AddParameter(command, "$source_event_sequence", validation.SourceEventSequence);
                AddParameter(command, "$source_revision", validation.SourceRevision);
                AddParameter(command, "$pass", validation.Pass);
                AddParameter(command, "$status", validation.Status ?? (validation.Passed ? "passed" : "failed"));
                AddParameter(command, "$validation_id", validation.ValidationId);
                AddParameter(command, "$name", validation.Name);
                AddParameter(command, "$contract_command", validation.ContractCommand);
                AddParameter(command, "$command", validation.Command);
                AddParameter(command, "$passed", validation.Passed);
                AddParameter(command, "$exit_code", validation.ExitCode);
                AddParameter(command, "$completed_at", validation.CompletedAt);
                AddParameter(command, "$match_method", validation.MatchMethod);
                AddParameter(command, "$output", validation.Output);
                AddParameter(command, "$output_path", validation.OutputPath);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Returns the next append-only execution revision for a target.
        /// </summary>
        private static int QueryNextTargetExecutionRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT COALESCE(MAX(execution_revision), 0) + 1
                FROM target_execution_history
                WHERE transform_id = $transform_id AND target_id = $target_id COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            return Convert.ToInt32(command.ExecuteScalar());
        }

        /// <summary>
        /// Appends a compact audit row for one target execution revision.
        /// </summary>
        private static void InsertTargetExecutionHistory(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            TargetExecutionState state,
            int executionRevision)
        {
            state ??= new TargetExecutionState();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO target_execution_history (
                    transform_id,
                    target_id,
                    execution_revision,
                    iteration_id,
                    updated_at,
                    decision_kind,
                    decision_outcome,
                    summary,
                    completed_pass_count,
                    changed_file_count,
                    validation_count,
                    validation_failed_count,
                    decision_progress_signature,
                    no_progress_pass_count,
                    decision_progress_blockers_json,
                    state_json)
                VALUES (
                    $transform_id,
                    $target_id,
                    $execution_revision,
                    $iteration_id,
                    $updated_at,
                    $decision_kind,
                    $decision_outcome,
                    $summary,
                    $completed_pass_count,
                    $changed_file_count,
                    $validation_count,
                    $validation_failed_count,
                    $decision_progress_signature,
                    $no_progress_pass_count,
                    $decision_progress_blockers_json,
                    $state_json);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$execution_revision", executionRevision);
            AddParameter(command, "$iteration_id", state.IterationId);
            AddParameter(command, "$updated_at", state.UpdatedAt);
            AddParameter(command, "$decision_kind", state.DecisionKind?.ToString());
            AddParameter(command, "$decision_outcome", state.DecisionOutcome);
            AddParameter(command, "$summary", state.LastPassSummary ?? state.LastValidationSummary ?? state.DecisionOutcome);
            AddParameter(command, "$completed_pass_count", state.CompletedPassCount);
            AddParameter(command, "$changed_file_count", state.ChangedFiles?.Count ?? 0);
            AddParameter(command, "$validation_count", state.LatestValidationResults?.Count ?? 0);
            AddParameter(command, "$validation_failed_count", state.LatestValidationResults?.Count(result => !result.Passed) ?? 0);
            AddParameter(command, "$decision_progress_signature", state.DecisionProgressSignature);
            AddParameter(command, "$no_progress_pass_count", state.NoProgressPassCount);
            AddParameter(command, "$decision_progress_blockers_json", JsonSerializer.Serialize(state.DecisionProgressBlockers ?? [], TargetExecutionState.SerializerOptions));
            AddParameter(command, "$state_json", JsonSerializer.Serialize(state, TargetExecutionState.SerializerOptions));
            try {
                command.ExecuteNonQuery();
            }
            catch (SqliteException ex) when (IsDatabaseConstraint(ex)) {
                throw new InvalidOperationException(
                    $"Could not append target execution history revision {executionRevision} for transform `{transformId}`, target `{targetId}`. The transform database rejected the history row with a constraint violation; reload the target execution state and retry the write if another worker just committed a revision.",
                    ex);
            }
        }

        /// <summary>
        /// Loads latest reported target activity rows for a batch of targets.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformTargetActivity> LoadLatestTargetActivities(
            SqliteConnection connection,
            string transformId,
            IReadOnlyList<string> targetIds)
        {
            var results = new Dictionary<string, TransformTargetActivity>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(command, chunk, "e.target_id");
                command.CommandText = $$"""
                    SELECT e.target_id,
                        e.iteration_id,
                        e.summary,
                        e.timestamp
                    FROM events e
                    JOIN (
                        SELECT target_id, MAX(sequence) AS sequence
                        FROM events
                        WHERE transform_id = $transform_id
                            AND kind = 'agent.activity.changed'
                            AND target_id IS NOT NULL
                            AND {{targetPredicate.Replace("e.target_id", "target_id")}}
                        GROUP BY target_id
                    ) latest ON latest.target_id = e.target_id
                        AND latest.sequence = e.sequence
                    WHERE e.transform_id = $transform_id
                        AND e.kind = 'agent.activity.changed'
                    ORDER BY e.target_id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    results[targetId] = new TransformTargetActivity {
                        IterationId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                        TargetId = targetId,
                        Summary = reader.IsDBNull(2) ? null : reader.GetString(2),
                        UpdatedAt = ReadDateTimeOffset(reader, 3) ?? DateTimeOffset.UtcNow
                    };
                }
            }
            return results;
        }
    }
}
