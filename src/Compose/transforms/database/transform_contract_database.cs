////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_contract_database.cs
//
//  Abstract:
//      Transform contract, target catalog, and workspace persistence.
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
    /// Transform contract, target catalog, and workspace persistence.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Loads editable current content or an iteration's immutable contract inside the active read snapshot.
        /// </summary>
        internal TransformContractMetadata LoadContractMetadataOrDefault(long? iterationId = null)
        {
            using var connectionLease = OpenConnectionLease();
            return LoadContractMetadataOrDefault(connectionLease.Connection, null, iterationId);
        }

        /// <summary>
        /// Reads current or pinned contract metadata through the caller's transaction.
        /// </summary>
        private static TransformContractMetadata LoadContractMetadataOrDefault(
            SqliteConnection connection, SqliteTransaction transaction, long? iterationId = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = iterationId is null
                ? "SELECT NULLIF(contract_revision, 0), contract_json FROM transforms LIMIT 1;"
                : """
                    SELECT iteration.contract_revision, contract.contract_json
                    FROM transform_iterations iteration
                    LEFT JOIN contracts contract
                        ON contract.transform_id = iteration.transform_id
                        AND contract.revision = iteration.contract_revision
                    WHERE iteration.iteration_id = $iteration_id;
                    """;
            if (iterationId is not null) AddParameter(command, "$iteration_id", iterationId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                if (iterationId is not null) throw new InvalidDataException($"Contract iteration `{iterationId}` does not exist.");
                return null;
            }
            if (reader.IsDBNull(1)) {
                if (iterationId is not null && !reader.IsDBNull(0)) {
                    throw new InvalidDataException($"Contract snapshot for iteration `{iterationId}` is missing.");
                }
                return null;
            }
            return new TransformContractMetadata(
                reader.IsDBNull(0) ? null : reader.GetInt32(0),
                HashUtils.GetSha256Digest(reader.GetString(1)),
                reader.GetString(1));
        }

        /// <summary>
        /// Loads persisted definition analysis for the supplied normalized patterns.
        /// </summary>
        internal IReadOnlyList<ChangePatternDefinitionAnalysis> LoadPatternDefinitionAnalyses(
            string transformId,
            IReadOnlyList<ChangePattern> patterns)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            var requested = (patterns ?? [])
                .Select(pattern => (
                    Pattern: ChangePatternRules.NormalizePatternArtifact(pattern),
                    Digest: ChangePatternDefinitionAnalyzer.DefinitionDigest(pattern)))
                .ToList();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT definition_digest, analysis_json
                FROM pattern_definition_analysis
                WHERE transform_id = $transform_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            var stored = new Dictionary<string, ChangePatternDefinitionAnalysis>(
                StringComparer.Ordinal);
            using (var reader = command.ExecuteReader()) {
                while (reader.Read()) {
                    stored[reader.GetString(0)] = JsonSerializer.Deserialize<ChangePatternDefinitionAnalysis>(
                        reader.GetString(1),
                        Settings.DefaultSerializerOptions)
                        ?? throw new InvalidDataException(
                            $"Pattern definition analysis `{reader.GetString(0)}` is invalid.");
                }
            }
            return [.. requested.Select(item =>
                stored.GetValueOrDefault(item.Digest)
                ?? throw new InvalidDataException(
                    $"Pattern definition `{item.Pattern.Id}` has not been analyzed for this contract."))];
        }

        /// <summary>
        /// Loads target metadata using the current read connection.
        /// </summary>
        internal TargetCatalog LoadTargetCatalog()
        {
            using var lease = OpenConnectionLease();
            var connection = lease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT target_id, path, project, kind, labels_json, write_boundary
                FROM targets
                ORDER BY target_id COLLATE NOCASE;
                """;
            using var reader = command.ExecuteReader();
            var targets = new List<TargetEntry>();
            while (reader.Read()) {
                var labels = DeserializeOrNull<List<string>>(
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    Settings.DefaultSerializerOptions) ?? [];
                targets.Add(new TargetEntry {
                    Id = reader.GetString(0),
                    LocalPath = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Project = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Kind = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Labels = [.. labels
                        .Where(label => !string.IsNullOrWhiteSpace(label))
                        .Select(label => label.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)],
                    WriteBoundary = reader.IsDBNull(5) ? null : reader.GetString(5)
                });
            }
            return new TargetCatalog { Targets = targets };
        }

        /// <summary>
        /// Saves transform root metadata without rewriting projection tables.
        /// </summary>
        internal void SaveRootMetadata(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            var nextRootState = CreateRootState(
                connection,
                transaction,
                transform,
                updatedAt: transform.UpdatedAt);
            UpsertTransform(connection, transaction, transform, nextRootState);
            UpsertWorkspaceMetadata(connection, transaction, transform, appendObservation: false);
            transaction.Commit();
        }

        /// <summary>
        /// Saves current workspace metadata, optionally appending an observation when fields changed.
        /// </summary>
        internal void SaveWorkspaceMetadata(Transform transform, bool appendObservation)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            UpsertWorkspaceMetadata(connection, transaction, transform, appendObservation);
            transaction.Commit();
        }

        /// <summary>
        /// Saves the transform contract into SQLite.
        /// </summary>
        internal TransformContractMetadata SaveContract(
            Transform transform,
            TransformContract contract,
            bool createOnly = false,
            string expectedDigest = null,
            bool requireIdle = false)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(contract, nameof(contract));
            contract = contract.NormalizeAndValidate();
            var patternAnalyses = AnalyzeMissingPatternDefinitions(transform.Id, contract);
            var contractJson = JsonSerializer.Serialize(contract, TransformContract.SerializerOptions);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            if (createOnly) {
                if (LoadContractMetadataOrDefault(connection, transaction) is not null) {
                    throw new InvalidOperationException("This review already has a contract.");
                }
                if (TransformQueueStateSemantics.IsRunning(LoadRootState(connection, transaction)?.QueueState)) {
                    throw new InvalidOperationException("Wait until the review finishes before creating its contract.");
                }
            }
            if (expectedDigest is not null || requireIdle) {
                VerifyContractDigest(connection, transaction, expectedDigest, requireIdle);
            }
            var nextRootState = CreateRootState(
                connection,
                transaction,
                transform,
                updatedAt: DateTime.UtcNow);
            UpsertTransform(connection, transaction, transform, nextRootState);
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = "UPDATE transforms SET contract_json = $json WHERE id = $id;";
                AddParameter(command, "$json", contractJson);
                AddParameter(command, "$id", transform.Id);
                command.ExecuteNonQuery();
            }
            InsertPatternDefinitionAnalyses(
                connection,
                transaction,
                transform.Id,
                patternAnalyses);
            var saved = LoadContractMetadataOrDefault(connection, transaction);
            transaction.Commit();
            transform.ApplySavedContract(saved);
            return saved;
        }

        /// <summary>
        /// Loads current workspace metadata.
        /// </summary>
        private static TransformWorkspaceMetadata LoadWorkspaceMetadata(
            SqliteConnection connection,
            SqliteTransaction transaction = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT workspace_key, workspace_root, git_root, git_common_dir, head_commit, branch, default_branch, primary_remote_name, primary_remote_url, observed_at
                FROM transform_workspace
                LIMIT 1;
                """;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                return null;
            }
            return new TransformWorkspaceMetadata {
                WorkspaceKey = reader.IsDBNull(0) ? null : reader.GetString(0),
                WorkspaceRoot = reader.IsDBNull(1) ? null : reader.GetString(1),
                GitRoot = reader.IsDBNull(2) ? null : reader.GetString(2),
                GitCommonDirectory = reader.IsDBNull(3) ? null : reader.GetString(3),
                HeadCommit = reader.IsDBNull(4) ? null : reader.GetString(4),
                Branch = reader.IsDBNull(5) ? null : reader.GetString(5),
                DefaultBranch = reader.IsDBNull(6) ? null : reader.GetString(6),
                PrimaryRemoteName = reader.IsDBNull(7) ? null : reader.GetString(7),
                PrimaryRemoteUrl = reader.IsDBNull(8) ? null : reader.GetString(8),
                ObservedAt = ReadDateTime(reader, 9) ?? DateTime.UtcNow
            }.Normalize();
        }

        /// <summary>
        /// Inserts or updates current workspace metadata.
        /// </summary>
        private static void UpsertWorkspaceMetadata(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            bool appendObservation)
        {
            var metadata = transform.WorkspaceMetadata.Normalize();
            var previous = LoadWorkspaceMetadata(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transform_workspace (
                    transform_id,
                    workspace_key,
                    workspace_root,
                    git_root,
                    git_common_dir,
                    head_commit,
                    branch,
                    default_branch,
                    primary_remote_name,
                    primary_remote_url,
                    observed_at)
                VALUES (
                    $transform_id,
                    $workspace_key,
                    $workspace_root,
                    $git_root,
                    $git_common_dir,
                    $head_commit,
                    $branch,
                    $default_branch,
                    $primary_remote_name,
                    $primary_remote_url,
                    $observed_at)
                ON CONFLICT(transform_id) DO UPDATE SET
                    workspace_key = excluded.workspace_key,
                    workspace_root = excluded.workspace_root,
                    git_root = excluded.git_root,
                    git_common_dir = excluded.git_common_dir,
                    head_commit = excluded.head_commit,
                    branch = excluded.branch,
                    default_branch = excluded.default_branch,
                    primary_remote_name = excluded.primary_remote_name,
                    primary_remote_url = excluded.primary_remote_url,
                    observed_at = excluded.observed_at;
                """;
            AddWorkspaceMetadataParameters(command, transform.Id, metadata);
            command.ExecuteNonQuery();
            if (appendObservation && !metadata.EquivalentTo(previous)) {
                InsertWorkspaceObservation(connection, transaction, transform.Id, metadata);
            }
        }

        /// <summary>
        /// Inserts a workspace metadata observation.
        /// </summary>
        private static void InsertWorkspaceObservation(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformWorkspaceMetadata metadata)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transform_workspace_observations (
                    transform_id,
                    observed_at,
                    workspace_key,
                    workspace_root,
                    git_root,
                    git_common_dir,
                    head_commit,
                    branch,
                    default_branch,
                    primary_remote_name,
                    primary_remote_url)
                VALUES (
                    $transform_id,
                    $observed_at,
                    $workspace_key,
                    $workspace_root,
                    $git_root,
                    $git_common_dir,
                    $head_commit,
                    $branch,
                    $default_branch,
                    $primary_remote_name,
                    $primary_remote_url);
                """;
            AddWorkspaceMetadataParameters(command, transformId, metadata.Normalize());
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds workspace metadata SQL parameters.
        /// </summary>
        private static void AddWorkspaceMetadataParameters(
            SqliteCommand command,
            string transformId,
            TransformWorkspaceMetadata metadata)
        {
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$workspace_key", metadata.WorkspaceKey);
            AddParameter(command, "$workspace_root", metadata.WorkspaceRoot);
            AddParameter(command, "$git_root", metadata.GitRoot);
            AddParameter(command, "$git_common_dir", metadata.GitCommonDirectory);
            AddParameter(command, "$head_commit", metadata.HeadCommit);
            AddParameter(command, "$branch", metadata.Branch);
            AddParameter(command, "$default_branch", metadata.DefaultBranch);
            AddParameter(command, "$primary_remote_name", metadata.PrimaryRemoteName);
            AddParameter(command, "$primary_remote_url", metadata.PrimaryRemoteUrl);
            AddParameter(command, "$observed_at", metadata.ObservedAt);
        }

        /// <summary>
        /// Analyzes only pattern definitions not already stored for this transform.
        /// </summary>
        private IReadOnlyList<ChangePatternDefinitionAnalysis> AnalyzeMissingPatternDefinitions(
            string transformId,
            TransformContract contract)
        {
            var patterns = contract.ToChangePatterns()
                .Select(ChangePatternRules.NormalizePatternArtifact)
                .Select(pattern => (
                    Pattern: pattern,
                    Digest: ChangePatternDefinitionAnalyzer.DefinitionDigest(pattern)))
                .DistinctBy(item => item.Digest, StringComparer.Ordinal)
                .ToList();
            var stored = LoadPatternDefinitionDigests(transformId);
            return [.. patterns
                .Where(item => !stored.Contains(item.Digest))
                .Select(item => ChangePatternDefinitionAnalyzer.Analyze(item.Pattern))];
        }

        /// <summary>
        /// Loads content identities already materialized for one transform.
        /// </summary>
        private HashSet<string> LoadPatternDefinitionDigests(string transformId)
        {
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT definition_digest
                FROM pattern_definition_analysis
                WHERE transform_id = $transform_id;
                """;
            AddParameter(command, "$transform_id", transformId);
            var digests = new HashSet<string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read()) digests.Add(reader.GetString(0));
            return digests;
        }

        /// <summary>
        /// Stores immutable content-addressed pattern definition analyses.
        /// </summary>
        private static void InsertPatternDefinitionAnalyses(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<ChangePatternDefinitionAnalysis> analyses)
        {
            foreach (var analysis in analyses ?? []) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT OR IGNORE INTO pattern_definition_analysis (
                        transform_id,
                        definition_digest,
                        analysis_json,
                        created_at)
                    VALUES (
                        $transform_id,
                        $definition_digest,
                        $analysis_json,
                        $created_at);
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$definition_digest", analysis.DefinitionDigest);
                AddParameter(command, "$analysis_json", JsonSerializer.Serialize(
                    analysis,
                    Settings.DefaultSerializerOptions));
                AddParameter(command, "$created_at", DateTimeOffset.UtcNow);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Inserts a new contract revision row.
        /// </summary>
        private static int InsertContractRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string contractJson)
        {
            var revision = QueryNextContractRevision(connection, transaction, transformId);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO contracts (transform_id, revision, contract_json, created_at)
                VALUES ($transform_id, $revision, $contract_json, $created_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$revision", revision);
            AddParameter(command, "$contract_json", contractJson);
            AddParameter(command, "$created_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
            return revision;
        }

        /// <summary>
        /// Returns the next contract revision number for a transform.
        /// </summary>
        private static int QueryNextContractRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT COALESCE(MAX(revision), 0) + 1 FROM contracts WHERE transform_id = $transform_id;";
            AddParameter(command, "$transform_id", transformId);
            return Convert.ToInt32(command.ExecuteScalar());
        }

        /// <summary>
        /// Checks the saved content digest before previewing an edit.
        /// </summary>
        internal void VerifyContractDigest(string expectedDigest, bool requireIdle = false)
        {
            using var lease = OpenConnectionLease();
            using var snapshot = requireIdle ? BeginReadSnapshot(lease.Connection) : null;
            VerifyContractDigest(lease.Connection, null, expectedDigest, requireIdle);
            snapshot?.Commit();
        }

        /// <summary>
        /// Rejects stale edits while holding the contract write transaction.
        /// </summary>
        private static void VerifyContractDigest(
            SqliteConnection connection, SqliteTransaction transaction, string expectedDigest, bool requireIdle = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedDigest);
            var current = LoadContractMetadataOrDefault(connection, transaction);
            if (!string.Equals(current?.Digest, expectedDigest, StringComparison.Ordinal)) {
                throw new InvalidOperationException("Contract changed. Inspect the current contract and reconcile your edit before saving.");
            }
            if (requireIdle && TransformQueueStateSemantics.IsRunning(LoadRootState(connection, transaction)?.QueueState)) {
                throw new InvalidOperationException("Wait until the transform's queues are idle before editing it.");
            }
        }

        /// <summary>
        /// Freezes the content validated for this operation while holding its startup transaction.
        /// </summary>
        private static int? CaptureContractForIteration(
            SqliteConnection connection, SqliteTransaction transaction, Transform transform)
        {
            var current = LoadContractMetadataOrDefault(connection, transaction);
            if (!string.Equals(current?.Digest, transform.ContractMetadata?.Digest, StringComparison.Ordinal)) {
                throw new InvalidOperationException("Contract changed while preparing the operation. Preview it again before starting.");
            }
            if (current is null) return null;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT contract_json FROM contracts ORDER BY revision DESC LIMIT 1;";
            if (string.Equals(command.ExecuteScalar() as string, current.Json, StringComparison.Ordinal)) {
                return current.Revision;
            }
            var revision = InsertContractRevision(connection, transaction, transform.Id, current.Json);
            SetContractRevision(connection, transaction, transform.Id, revision);
            return revision;
        }

        /// <summary>
        /// Updates the root transform contract revision pointer.
        /// </summary>
        private static void SetContractRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            int revision)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE transforms SET contract_revision = $revision WHERE id = $transform_id;";
            AddParameter(command, "$revision", revision);
            AddParameter(command, "$transform_id", transformId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts resolved transform targets into the normalized target table.
        /// </summary>
        private static void InsertTargets(SqliteConnection connection, SqliteTransaction transaction, Transform transform)
        {
            InsertTargets(connection, transaction, transform.Id, transform.Targets);
        }

        /// <summary>
        /// Inserts selected targets into the append-only transform target registry.
        /// </summary>
        private static void InsertTargets(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IEnumerable<TransformTarget> targets)
        {
            foreach (var target in targets ?? []) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO targets (transform_id, target_id, path, project, kind, labels_json, write_boundary, updated_at)
                    VALUES ($transform_id, $target_id, $path, $project, $kind, $labels_json, $write_boundary, $updated_at)
                    ON CONFLICT(transform_id, target_id) DO UPDATE SET
                        path = excluded.path,
                        project = excluded.project,
                        kind = excluded.kind,
                        labels_json = excluded.labels_json,
                        write_boundary = excluded.write_boundary,
                        updated_at = excluded.updated_at;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$target_id", target.Id);
                AddParameter(command, "$path", target.WorkspaceDirectory);
                AddParameter(command, "$project", target.ProjectPath);
                AddParameter(command, "$kind", target.Kind);
                AddParameter(command, "$labels_json", JsonSerializer.Serialize(target.Labels ?? [], Settings.DefaultSerializerOptions));
                AddParameter(command, "$write_boundary", target.WriteBoundary);
                AddParameter(command, "$updated_at", DateTime.UtcNow);
                command.ExecuteNonQuery();
            }
        }
    }
}
