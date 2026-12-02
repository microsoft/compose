////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      root_database.cs
//
//  Abstract:
//      The root compose database.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Storage
{
    /// <summary>
    /// Root Compose database for catalog rows and user-owned state.
    /// </summary>
    internal sealed class RootDatabase
    {
        /// <summary>
        /// Path to the root Compose database.
        /// </summary>
        private readonly string databasePath;

        /// <summary>
        /// Initializes a root database wrapper for the provided path.
        /// </summary>
        private RootDatabase(string databasePath)
        {
            this.databasePath = PathUtils.Normalize(databasePath);
        }

        /// <summary>
        /// Opens or creates the root database using Compose settings.
        /// </summary>
        internal static RootDatabase Open(Settings settings = null) =>
            OpenForDataRoot(StorageUtils.ResolveDataRoot(settings));

        /// <summary>
        /// Opens or creates the root database under the supplied data root.
        /// </summary>
        internal static RootDatabase OpenForDataRoot(string dataRoot)
        {
            var path = StorageUtils.GetRootDatabasePathForDataRoot(dataRoot);
            var database = new RootDatabase(path);
            database.EnsureCreated();
            return database;
        }

        /// <summary>
        /// Clears pooled handles before replacing the root database at a stable path.
        /// </summary>
        internal static void ClearPoolForDataRoot(string dataRoot)
        {
            var builder = new SqliteConnectionStringBuilder {
                DataSource = StorageUtils.GetRootDatabasePathForDataRoot(dataRoot)
            };
            using var connection = new SqliteConnection(builder.ToString());
            SqliteConnection.ClearPool(connection);
        }

        /// <summary>
        /// Creates the root database if needed and validates its schema.
        /// </summary>
        internal void EnsureCreated()
        {
            var dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(dir)) {
                Directory.CreateDirectory(dir);
                StorageUtils.TrySetOwnerOnlyPermissions(dir, isDirectory: true);
            }
            var exists = File.Exists(databasePath);
            using var connection = OpenConnection(validateSchema: false);
            if (exists) {
                EnsureTransformSessionSchema(connection);
                ValidateSchema(connection);
                return;
            }
            try {
                CreateSchema(connection);
            }
            catch (SqliteException ex) {
                throw CreateStorageException(ex);
            }
        }

        /// <summary>
        /// Upserts one known workspace.
        /// </summary>
        internal void UpsertWorkspace(WorkspaceRecord workspace)
        {
            ArgumentNullException.ThrowIfNull(workspace, nameof(workspace));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO workspaces (
                    id,
                    workspace_root,
                    git_root,
                    git_common_directory,
                    branch,
                    head_commit,
                    default_branch,
                    primary_remote_name,
                    primary_remote_url,
                    display_name,
                    created_at,
                    updated_at,
                    last_seen_at)
                VALUES (
                    $id,
                    $workspace_root,
                    $git_root,
                    $git_common_directory,
                    $branch,
                    $head_commit,
                    $default_branch,
                    $primary_remote_name,
                    $primary_remote_url,
                    $display_name,
                    $created_at,
                    $updated_at,
                    $last_seen_at)
                ON CONFLICT(id) DO UPDATE SET
                    workspace_root = excluded.workspace_root,
                    git_root = excluded.git_root,
                    git_common_directory = excluded.git_common_directory,
                    branch = excluded.branch,
                    head_commit = excluded.head_commit,
                    default_branch = excluded.default_branch,
                    primary_remote_name = excluded.primary_remote_name,
                    primary_remote_url = excluded.primary_remote_url,
                    display_name = excluded.display_name,
                    updated_at = excluded.updated_at,
                    last_seen_at = excluded.last_seen_at;
                """;
            AddWorkspaceParameters(command, workspace);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Upserts one known transform.
        /// </summary>
        internal void UpsertTransform(TransformRecord transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO transforms (
                    id,
                    workspace_id,
                    name,
                    state_directory,
                    database_path,
                    current_status,
                    status_label,
                    status_tone,
                    target_count,
                    completed_target_count,
                    changed_file_count,
                    created_at,
                    updated_at,
                    last_opened_at,
                    delete_pending_at)
                VALUES (
                    $id,
                    $workspace_id,
                    $name,
                    $state_directory,
                    $database_path,
                    $current_status,
                    $status_label,
                    $status_tone,
                    $target_count,
                    $completed_target_count,
                    $changed_file_count,
                    $created_at,
                    $updated_at,
                    $last_opened_at,
                    NULL)
                ON CONFLICT(id) DO UPDATE SET
                    workspace_id = excluded.workspace_id,
                    name = excluded.name,
                    state_directory = excluded.state_directory,
                    database_path = excluded.database_path,
                    current_status = excluded.current_status,
                    status_label = excluded.status_label,
                    status_tone = excluded.status_tone,
                    target_count = excluded.target_count,
                    completed_target_count = excluded.completed_target_count,
                    changed_file_count = excluded.changed_file_count,
                    updated_at = excluded.updated_at,
                    last_opened_at = excluded.last_opened_at,
                    delete_pending_at = NULL;
                """;
            AddTransformParameters(command, transform);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Loads all known workspace and transform catalog rows.
        /// </summary>
        internal CatalogSnapshot LoadSnapshot()
        {
            try {
                using var connection = OpenConnection();
                return new CatalogSnapshot {
                    Workspaces = LoadWorkspaces(connection),
                    Transforms = LoadTransforms(connection)
                };
            }
            catch (SqliteException ex) {
                throw CreateStorageException(ex);
            }
        }

        /// <summary>
        /// Loads queued/running transforms or every transform for a recovery safety sweep.
        /// </summary>
        internal CatalogSnapshot LoadRecoverySnapshot(bool includeAllTransforms)
        {
            try {
                using var connection = OpenConnection();
                return new CatalogSnapshot {
                    Workspaces = LoadWorkspaces(connection),
                    Transforms = LoadTransforms(connection, activeOnly: !includeAllTransforms)
                };
            }
            catch (SqliteException ex) {
                throw CreateStorageException(ex);
            }
        }

        /// <summary>
        /// Loads one user preference JSON value by its stable key.
        /// </summary>
        internal string LoadUserPreference(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(key));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT value_json
                FROM user_preferences
                WHERE key = $key;
                """;
            StorageUtils.AddParameter(command, "$key", key);
            return command.ExecuteScalar() as string;
        }

        /// <summary>
        /// Stores one user preference JSON value by its stable key.
        /// </summary>
        internal void UpsertUserPreference(string key, string valueJson)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(key));
            ArgumentException.ThrowIfNullOrWhiteSpace(valueJson, nameof(valueJson));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO user_preferences (key, value_json, updated_at)
                VALUES ($key, $value_json, $updated_at)
                ON CONFLICT(key) DO UPDATE SET
                    value_json = excluded.value_json,
                    updated_at = excluded.updated_at;
                """;
            StorageUtils.AddParameter(command, "$key", key);
            StorageUtils.AddParameter(command, "$value_json", valueJson);
            StorageUtils.AddParameter(command, "$updated_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Checks for visible catalog entries without opening transform databases.
        /// </summary>
        internal bool HasTransforms()
        {
            try {
                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT EXISTS (
                        SELECT 1
                        FROM transforms
                        JOIN workspaces ON workspaces.id = transforms.workspace_id
                        WHERE transforms.delete_pending_at IS NULL);
                    """;
                return (long)command.ExecuteScalar() != 0;
            }
            catch (SqliteException ex) {
                throw CreateStorageException(ex);
            }
        }

        /// <summary>
        /// Resolves one transform catalog row by id, id prefix, or friendly name.
        /// </summary>
        internal TransformRecord ResolveTransform(string idOrName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(idOrName, nameof(idOrName));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id,
                    workspace_id,
                    name,
                    state_directory,
                    database_path,
                    current_status,
                    status_label,
                    status_tone,
                    target_count,
                    completed_target_count,
                    changed_file_count,
                    created_at,
                    updated_at,
                    last_opened_at
                FROM transforms
                WHERE delete_pending_at IS NULL
                    AND (id = $value COLLATE NOCASE
                        OR name = $value COLLATE NOCASE
                        OR id LIKE $prefix)
                ORDER BY updated_at DESC, id COLLATE NOCASE;
                """;
            StorageUtils.AddParameter(command, "$value", idOrName.Trim());
            StorageUtils.AddParameter(command, "$prefix", idOrName.Trim() + "%");
            var matches = new List<TransformRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                matches.Add(ReadTransform(reader));
            }
            return matches.Count switch {
                1 => matches[0],
                0 => throw new FileNotFoundException($"Transform `{idOrName}` was not found in the Compose catalog."),
                _ => throw new InvalidOperationException($"Transform selector `{idOrName}` is ambiguous in the Compose catalog.")
            };
        }

        /// <summary>
        /// Deletes a transform catalog row only after its owned sessions have been removed.
        /// </summary>
        internal bool DeleteTransform(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM transforms
                WHERE id = $id COLLATE NOCASE
                    AND NOT EXISTS (
                        SELECT 1
                        FROM transform_sessions
                        WHERE transform_id = $id COLLATE NOCASE);
                """;
            StorageUtils.AddParameter(command, "$id", transformId.Trim());
            return command.ExecuteNonQuery() > 0;
        }

        /// <summary>
        /// Registers one Copilot session as owned by a visible transform.
        /// </summary>
        internal void RegisterTransformSession(
            string transformId,
            string sessionId,
            string configDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId, nameof(sessionId));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO transform_sessions (
                    transform_id,
                    session_id,
                    config_directory,
                    created_at,
                    delete_pending_at,
                    delete_attempt_count,
                    last_delete_error)
                SELECT id,
                    $session_id,
                    $config_directory,
                    $created_at,
                    NULL,
                    0,
                    NULL
                FROM transforms
                WHERE id = $transform_id COLLATE NOCASE
                    AND delete_pending_at IS NULL
                ON CONFLICT(transform_id, session_id) DO UPDATE SET
                    config_directory = excluded.config_directory;
                """;
            StorageUtils.AddParameter(command, "$transform_id", transformId.Trim());
            StorageUtils.AddParameter(command, "$session_id", sessionId.Trim());
            StorageUtils.AddParameter(command, "$config_directory", configDirectory);
            StorageUtils.AddParameter(command, "$created_at", DateTime.UtcNow);
            if (command.ExecuteNonQuery() == 0) {
                throw new InvalidOperationException(
                    $"Cannot register Copilot session `{sessionId}` because transform `{transformId}` is unavailable or pending deletion.");
            }
        }

        /// <summary>
        /// Loads sessions awaiting SDK deletion for one pending transform.
        /// </summary>
        internal IReadOnlyList<TransformSessionRecord> LoadPendingTransformSessions(
            string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT transform_id,
                    session_id,
                    config_directory,
                    created_at,
                    delete_pending_at,
                    delete_attempt_count,
                    last_delete_error
                FROM transform_sessions
                WHERE transform_id = $transform_id COLLATE NOCASE
                    AND delete_pending_at IS NOT NULL
                ORDER BY created_at, session_id COLLATE NOCASE;
                """;
            StorageUtils.AddParameter(command, "$transform_id", transformId.Trim());
            using var reader = command.ExecuteReader();
            var sessions = new List<TransformSessionRecord>();
            while (reader.Read()) {
                sessions.Add(new TransformSessionRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetDateTime(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    checked((int)reader.GetInt64(5)),
                    reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
            return sessions;
        }

        /// <summary>
        /// Removes one successfully deleted Copilot session registration.
        /// </summary>
        internal bool CompletePendingTransformSessionDelete(
            string transformId,
            string sessionId)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM transform_sessions
                WHERE transform_id = $transform_id COLLATE NOCASE
                    AND session_id = $session_id COLLATE NOCASE
                    AND delete_pending_at IS NOT NULL;
                """;
            StorageUtils.AddParameter(command, "$transform_id", transformId);
            StorageUtils.AddParameter(command, "$session_id", sessionId);
            return command.ExecuteNonQuery() > 0;
        }

        /// <summary>
        /// Retains one failed SDK session deletion for a later triggered retry.
        /// </summary>
        internal void RecordTransformSessionDeleteFailure(
            string transformId,
            string sessionId,
            string error)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE transform_sessions
                SET delete_attempt_count = delete_attempt_count + 1,
                    last_delete_error = $error
                WHERE transform_id = $transform_id COLLATE NOCASE
                    AND session_id = $session_id COLLATE NOCASE
                    AND delete_pending_at IS NOT NULL;
                """;
            StorageUtils.AddParameter(command, "$transform_id", transformId);
            StorageUtils.AddParameter(command, "$session_id", sessionId);
            StorageUtils.AddParameter(command, "$error", error.TrimToNull());
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Records an optimistic transform delete and removes the transform from visible catalog results.
        /// </summary>
        internal void MarkTransformDeletePending(TransformRecord record)
        {
            ArgumentNullException.ThrowIfNull(record, nameof(record));
            ArgumentException.ThrowIfNullOrWhiteSpace(record.Id, nameof(record.Id));
            ArgumentException.ThrowIfNullOrWhiteSpace(record.StateDirectory, nameof(record.StateDirectory));
            ArgumentException.ThrowIfNullOrWhiteSpace(record.DatabasePath, nameof(record.DatabasePath));
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO transforms (
                    id,
                    workspace_id,
                    name,
                    state_directory,
                    database_path,
                    current_status,
                    status_label,
                    status_tone,
                    target_count,
                    completed_target_count,
                    changed_file_count,
                    created_at,
                    updated_at,
                    last_opened_at,
                    delete_pending_at)
                VALUES (
                    $id,
                    $workspace_id,
                    $name,
                    $state_directory,
                    $database_path,
                    $current_status,
                    $status_label,
                    $status_tone,
                    $target_count,
                    $completed_target_count,
                    $changed_file_count,
                    $created_at,
                    $updated_at,
                    $last_opened_at,
                    $delete_pending_at)
                ON CONFLICT(id) DO UPDATE SET
                    workspace_id = excluded.workspace_id,
                    name = excluded.name,
                    state_directory = excluded.state_directory,
                    database_path = excluded.database_path,
                    updated_at = excluded.updated_at,
                    delete_pending_at = excluded.delete_pending_at;
                """;
            AddTransformParameters(command, record);
            var deletePendingAt = DateTime.UtcNow;
            StorageUtils.AddParameter(command, "$delete_pending_at", deletePendingAt);
            command.ExecuteNonQuery();
            using var sessions = connection.CreateCommand();
            sessions.Transaction = transaction;
            sessions.CommandText = """
                UPDATE transform_sessions
                SET delete_pending_at = $delete_pending_at,
                    last_delete_error = NULL
                WHERE transform_id = $transform_id COLLATE NOCASE;
                """;
            StorageUtils.AddParameter(sessions, "$delete_pending_at", deletePendingAt);
            StorageUtils.AddParameter(sessions, "$transform_id", record.Id);
            sessions.ExecuteNonQuery();
            transaction.Commit();
        }

        /// <summary>
        /// Loads pending transform state directory deletes, optionally scoped to one workspace.
        /// </summary>
        internal IReadOnlyList<TransformRecord> LoadPendingTransformDeletes(string workspaceId = null)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = string.IsNullOrWhiteSpace(workspaceId)
                ? """
                    SELECT id,
                        workspace_id,
                        name,
                        state_directory,
                        database_path,
                        current_status,
                        status_label,
                        status_tone,
                        target_count,
                        completed_target_count,
                        changed_file_count,
                        created_at,
                        updated_at,
                        last_opened_at
                    FROM transforms
                    WHERE delete_pending_at IS NOT NULL
                    ORDER BY delete_pending_at ASC, id COLLATE NOCASE;
                    """
                : """
                    SELECT id,
                        workspace_id,
                        name,
                        state_directory,
                        database_path,
                        current_status,
                        status_label,
                        status_tone,
                        target_count,
                        completed_target_count,
                        changed_file_count,
                        created_at,
                        updated_at,
                        last_opened_at
                    FROM transforms
                    WHERE workspace_id = $workspace_id COLLATE NOCASE
                        AND delete_pending_at IS NOT NULL
                    ORDER BY delete_pending_at ASC, id COLLATE NOCASE;
                    """;
            if (!string.IsNullOrWhiteSpace(workspaceId)) {
                StorageUtils.AddParameter(command, "$workspace_id", workspaceId.Trim());
            }
            var rows = new List<TransformRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(ReadTransform(reader));
            }
            return rows;
        }

        /// <summary>
        /// Opens a configured SQLite connection.
        /// </summary>
        private SqliteConnection OpenConnection(
            bool validateSchema = true,
            bool createIfMissing = true)
        {
            var builder = new SqliteConnectionStringBuilder {
                DataSource = databasePath,
                Mode = createIfMissing ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
            };
            var connection = new SqliteConnection(builder.ToString());
            try {
                connection.Open();
                StorageUtils.ConfigureConnection(connection);
                if (validateSchema) {
                    ValidateSchema(connection);
                }
                return connection;
            }
            catch (SqliteException ex) {
                connection.Dispose();
                throw CreateStorageException(ex);
            }
            catch {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Translates a provider failure into the root database storage contract.
        /// </summary>
        private InvalidDataException CreateStorageException(SqliteException exception) =>
            new($"Compose root database `{databasePath}` could not be read.", exception);

        /// <summary>
        /// Creates the root database schema.
        /// </summary>
        private static void CreateSchema(SqliteConnection connection)
        {
            StorageUtils.ConfigureConnection(connection);
            StorageUtils.CreateStorageMetadata(connection);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE TABLE workspaces (
                    id TEXT PRIMARY KEY,
                    workspace_root TEXT NOT NULL,
                    git_root TEXT NULL,
                    git_common_directory TEXT NULL,
                    branch TEXT NULL,
                    head_commit TEXT NULL,
                    default_branch TEXT NULL,
                    primary_remote_name TEXT NULL,
                    primary_remote_url TEXT NULL,
                    display_name TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    last_seen_at TEXT NOT NULL
                );
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE UNIQUE INDEX idx_workspaces_root
                ON workspaces(workspace_root);
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE TABLE transforms (
                    id TEXT PRIMARY KEY,
                    workspace_id TEXT NULL,
                    name TEXT NOT NULL,
                    state_directory TEXT NOT NULL,
                    database_path TEXT NOT NULL,
                    current_status TEXT NULL,
                    status_label TEXT NULL,
                    status_tone TEXT NULL,
                    target_count INTEGER NOT NULL DEFAULT 0,
                    completed_target_count INTEGER NOT NULL DEFAULT 0,
                    changed_file_count INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    last_opened_at TEXT NOT NULL,
                    delete_pending_at TEXT NULL,
                    FOREIGN KEY (workspace_id) REFERENCES workspaces(id) ON DELETE SET NULL
                );
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE INDEX idx_transforms_workspace_updated
                ON transforms(workspace_id, updated_at);
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE INDEX idx_transforms_name
                ON transforms(name);
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE UNIQUE INDEX idx_transforms_database_path
                ON transforms(database_path);
                """);
            EnsureTransformSessionSchema(connection);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE TABLE user_preferences (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """);
        }

        /// <summary>
        /// Ensures the additive transform-session registry exists in new and existing root databases.
        /// </summary>
        private static void EnsureTransformSessionSchema(SqliteConnection connection)
        {
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS transform_sessions (
                    transform_id TEXT NOT NULL,
                    session_id TEXT NOT NULL,
                    config_directory TEXT NULL,
                    created_at TEXT NOT NULL,
                    delete_pending_at TEXT NULL,
                    delete_attempt_count INTEGER NOT NULL DEFAULT 0,
                    last_delete_error TEXT NULL,
                    PRIMARY KEY (transform_id, session_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                ) WITHOUT ROWID;
                """);
            StorageUtils.ExecuteNonQuery(connection, """
                CREATE INDEX IF NOT EXISTS idx_transform_sessions_pending
                ON transform_sessions(delete_pending_at, transform_id);
                """);
        }

        /// <summary>
        /// Validates the root database schema.
        /// </summary>
        private void ValidateSchema(SqliteConnection connection)
        {
            StorageUtils.ValidateStorageMetadata(connection, databasePath, "Compose root database");
            foreach (var table in new[] {
                "workspaces",
                "transforms",
                "transform_sessions",
                "user_preferences"
            }) {
                ValidateRequiredTable(connection, table);
            }
            ValidateRequiredColumns(
                connection,
                "transform_sessions",
                "transform_id",
                "session_id",
                "config_directory",
                "created_at",
                "delete_pending_at",
                "delete_attempt_count",
                "last_delete_error");
            ValidateRequiredColumns(
                connection,
                "workspaces",
                "id",
                "workspace_root",
                "git_root",
                "git_common_directory",
                "branch",
                "head_commit",
                "default_branch",
                "primary_remote_name",
                "primary_remote_url",
                "display_name",
                "created_at",
                "updated_at",
                "last_seen_at");
            ValidateRequiredColumns(
                connection,
                "transforms",
                "id",
                "workspace_id",
                "name",
                "state_directory",
                "database_path",
                "current_status",
                "status_label",
                "status_tone",
                "target_count",
                "completed_target_count",
                "changed_file_count",
                "created_at",
                "updated_at",
                "last_opened_at",
                "delete_pending_at");
            ValidateRequiredColumns(
                connection,
                "user_preferences",
                "key",
                "value_json",
                "updated_at");
        }

        /// <summary>
        /// Rejects a root database missing a required table.
        /// </summary>
        private void ValidateRequiredTable(SqliteConnection connection, string table)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT 1
                FROM sqlite_master
                WHERE type = 'table'
                    AND name = $name
                LIMIT 1;
                """;
            StorageUtils.AddParameter(command, "$name", table);
            if (command.ExecuteScalar() is null) {
                throw new InvalidDataException($"Compose root database `{databasePath}` is missing required table `{table}`.");
            }
        }

        /// <summary>
        /// Rejects catalog tables that do not match the sole current storage shape.
        /// </summary>
        private void ValidateRequiredColumns(
            SqliteConnection connection,
            string tableName,
            params string[] requiredColumns)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({tableName});";
            using var reader = command.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) {
                columns.Add(reader.GetString(1));
            }
            var missing = requiredColumns.Where(column => !columns.Contains(column)).ToList();
            if (missing.Count > 0) {
                throw new InvalidDataException(
                    $"Compose root database `{databasePath}` does not match Compose storage version `{StorageUtils.Version}`. " +
                    $"Table `{tableName}` is missing required column(s): {string.Join(", ", missing.Select(column => $"`{column}`"))}. " +
                    "Recreate the Compose data root before using this build.");
            }
            var unexpected = columns.Except(requiredColumns, StringComparer.OrdinalIgnoreCase).Order().ToList();
            if (unexpected.Count > 0) {
                throw new InvalidDataException(
                    $"Compose root database `{databasePath}` does not match Compose storage version `{StorageUtils.Version}`. " +
                    $"Table `{tableName}` contains unexpected column(s): {string.Join(", ", unexpected.Select(column => $"`{column}`"))}. " +
                    "Recreate the Compose data root before using this build.");
            }
        }

        /// <summary>
        /// Loads workspace catalog rows.
        /// </summary>
        private static IReadOnlyList<WorkspaceRecord> LoadWorkspaces(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id,
                    workspace_root,
                    git_root,
                    git_common_directory,
                    branch,
                    head_commit,
                    default_branch,
                    primary_remote_name,
                    primary_remote_url,
                    display_name,
                    created_at,
                    updated_at,
                    last_seen_at
                FROM workspaces
                ORDER BY display_name COLLATE NOCASE, workspace_root COLLATE NOCASE;
                """;
            var rows = new List<WorkspaceRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new WorkspaceRecord {
                    Id = reader.GetString(0),
                    WorkspaceRoot = reader.GetString(1),
                    GitRoot = reader.IsDBNull(2) ? null : reader.GetString(2),
                    GitCommonDirectory = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Branch = reader.IsDBNull(4) ? null : reader.GetString(4),
                    HeadCommit = reader.IsDBNull(5) ? null : reader.GetString(5),
                    DefaultBranch = reader.IsDBNull(6) ? null : reader.GetString(6),
                    PrimaryRemoteName = reader.IsDBNull(7) ? null : reader.GetString(7),
                    PrimaryRemoteUrl = reader.IsDBNull(8) ? null : reader.GetString(8),
                    DisplayName = reader.IsDBNull(9) ? null : reader.GetString(9),
                    CreatedAt = StorageUtils.ReadDateTime(reader, 10) ?? DateTime.MinValue,
                    UpdatedAt = StorageUtils.ReadDateTime(reader, 11) ?? DateTime.MinValue,
                    LastSeenAt = StorageUtils.ReadDateTime(reader, 12) ?? DateTime.MinValue
                });
            }
            return rows;
        }

        /// <summary>
        /// Loads transform catalog rows.
        /// </summary>
        private static IReadOnlyList<TransformRecord> LoadTransforms(
            SqliteConnection connection,
            bool activeOnly = false)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id,
                    workspace_id,
                    name,
                    state_directory,
                    database_path,
                    current_status,
                    status_label,
                    status_tone,
                    target_count,
                    completed_target_count,
                    changed_file_count,
                    created_at,
                    updated_at,
                    last_opened_at
                FROM transforms
                WHERE delete_pending_at IS NULL
                  AND ($active_only = 0 OR current_status IN ($queued, $running))
                ORDER BY updated_at DESC, name COLLATE NOCASE;
                """;
            StorageUtils.AddParameter(command, "$active_only", activeOnly);
            StorageUtils.AddParameter(command, "$queued", "Queued");
            StorageUtils.AddParameter(command, "$running", "Running");
            var rows = new List<TransformRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(ReadTransform(reader));
            }
            return rows;
        }

        /// <summary>
        /// Reads one transform catalog row.
        /// </summary>
        private static TransformRecord ReadTransform(SqliteDataReader reader) =>
            new() {
                Id = reader.GetString(0),
                WorkspaceId = reader.IsDBNull(1) ? null : reader.GetString(1),
                Name = reader.GetString(2),
                StateDirectory = reader.GetString(3),
                DatabasePath = reader.GetString(4),
                CurrentStatus = reader.IsDBNull(5) ? null : reader.GetString(5),
                StatusLabel = reader.IsDBNull(6) ? null : reader.GetString(6),
                StatusTone = reader.IsDBNull(7) ? null : reader.GetString(7),
                TargetCount = reader.GetInt32(8),
                CompletedTargetCount = reader.GetInt32(9),
                ChangedFileCount = reader.GetInt32(10),
                CreatedAt = StorageUtils.ReadDateTime(reader, 11) ?? DateTime.MinValue,
                UpdatedAt = StorageUtils.ReadDateTime(reader, 12) ?? DateTime.MinValue,
                LastOpenedAt = StorageUtils.ReadDateTime(reader, 13) ?? DateTime.MinValue
            };

        /// <summary>
        /// Adds workspace row parameters.
        /// </summary>
        private static void AddWorkspaceParameters(SqliteCommand command, WorkspaceRecord workspace)
        {
            var now = DateTime.UtcNow;
            StorageUtils.AddParameter(command, "$id", workspace.Id);
            StorageUtils.AddParameter(command, "$workspace_root", workspace.WorkspaceRoot);
            StorageUtils.AddParameter(command, "$git_root", workspace.GitRoot);
            StorageUtils.AddParameter(command, "$git_common_directory", workspace.GitCommonDirectory);
            StorageUtils.AddParameter(command, "$branch", workspace.Branch);
            StorageUtils.AddParameter(command, "$head_commit", workspace.HeadCommit);
            StorageUtils.AddParameter(command, "$default_branch", workspace.DefaultBranch);
            StorageUtils.AddParameter(command, "$primary_remote_name", workspace.PrimaryRemoteName);
            StorageUtils.AddParameter(command, "$primary_remote_url", workspace.PrimaryRemoteUrl);
            StorageUtils.AddParameter(command, "$display_name", workspace.DisplayName);
            StorageUtils.AddParameter(command, "$created_at", workspace.CreatedAt == default ? now : workspace.CreatedAt);
            StorageUtils.AddParameter(command, "$updated_at", workspace.UpdatedAt == default ? now : workspace.UpdatedAt);
            StorageUtils.AddParameter(command, "$last_seen_at", workspace.LastSeenAt == default ? now : workspace.LastSeenAt);
        }

        /// <summary>
        /// Adds transform row parameters.
        /// </summary>
        private static void AddTransformParameters(SqliteCommand command, TransformRecord transform)
        {
            var now = DateTime.UtcNow;
            StorageUtils.AddParameter(command, "$id", transform.Id);
            StorageUtils.AddParameter(command, "$workspace_id", transform.WorkspaceId);
            StorageUtils.AddParameter(command, "$name", transform.Name);
            StorageUtils.AddParameter(command, "$state_directory", transform.StateDirectory);
            StorageUtils.AddParameter(command, "$database_path", transform.DatabasePath);
            StorageUtils.AddParameter(command, "$current_status", transform.CurrentStatus);
            StorageUtils.AddParameter(command, "$status_label", transform.StatusLabel);
            StorageUtils.AddParameter(command, "$status_tone", transform.StatusTone);
            StorageUtils.AddParameter(command, "$target_count", transform.TargetCount);
            StorageUtils.AddParameter(command, "$completed_target_count", transform.CompletedTargetCount);
            StorageUtils.AddParameter(command, "$changed_file_count", transform.ChangedFileCount);
            StorageUtils.AddParameter(command, "$created_at", transform.CreatedAt == default ? now : transform.CreatedAt);
            StorageUtils.AddParameter(command, "$updated_at", transform.UpdatedAt == default ? now : transform.UpdatedAt);
            StorageUtils.AddParameter(command, "$last_opened_at", transform.LastOpenedAt == default ? now : transform.LastOpenedAt);
        }
    }
}
