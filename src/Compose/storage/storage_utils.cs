////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      storage_utils.cs
//
//  Abstract:
//      Product-level storage paths and metadata for Compose.
//

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Storage
{
    /// <summary>
    /// Product-level Compose storage constants, paths, and SQLite helpers.
    /// </summary>
    internal static class StorageUtils
    {
        /// <summary>
        /// Product marker stored in every Compose SQLite database.
        /// </summary>
        internal const string Product = "compose";

        /// <summary>
        /// Product storage version stored in every Compose SQLite database.
        /// </summary>
        internal const int Version = 1;

        /// <summary>
        /// Root Compose database filename.
        /// </summary>
        internal const string RootDatabaseFileName = "compose.db";

        /// <summary>
        /// Transform-local SQLite database filename.
        /// </summary>
        internal const string TransformDatabaseFileName = "transform.db";

        /// <summary>
        /// Directory name for Compose user-local product state.
        /// </summary>
        internal const string DataRootDirectoryName = ".compose";

        /// <summary>
        /// Directory name for transform state under the data root.
        /// </summary>
        internal const string TransformsDirectoryName = "transforms";

        /// <summary>
        /// Directory name for dashboard process state under the data root.
        /// </summary>
        internal const string DashboardDirectoryName = "dashboard";

        /// <summary>
        /// Number of digest characters used for stable local workspace keys.
        /// </summary>
        private const int WorkspaceKeyLength = 16;

        /// <summary>
        /// Resolves the Compose product data root using settings and OS default precedence.
        /// </summary>
        internal static string ResolveDataRoot(Settings settings = null)
        {
            var value = string.IsNullOrWhiteSpace(settings?.DataRoot)
                ? GetDefaultDataRoot()
                : settings.DataRoot;
            return CanonicalizeDirectory(value);
        }

        /// <summary>
        /// Gets the root Compose database path for the resolved data root.
        /// </summary>
        internal static string GetRootDatabasePath(Settings settings = null) =>
            GetRootDatabasePathForDataRoot(ResolveDataRoot(settings));

        /// <summary>
        /// Gets the root Compose database path for an already resolved data root.
        /// </summary>
        internal static string GetRootDatabasePathForDataRoot(string dataRoot) =>
            Path.Combine(CanonicalizeDirectory(dataRoot), RootDatabaseFileName);

        /// <summary>
        /// Gets the directory containing all transform state directories.
        /// </summary>
        internal static string GetTransformCollectionDirectory(string dataRoot) =>
            Path.Combine(CanonicalizeDirectory(dataRoot), TransformsDirectoryName);

        /// <summary>
        /// Gets the state directory for a transform id.
        /// </summary>
        internal static string GetTransformStateDirectory(string dataRoot, string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            return Path.Combine(GetTransformCollectionDirectory(dataRoot), transformId);
        }

        /// <summary>
        /// Gets the dashboard process state directory for the resolved data root.
        /// </summary>
        internal static string GetDashboardDirectory(Settings settings = null) =>
            GetDashboardDirectoryForDataRoot(ResolveDataRoot(settings));

        /// <summary>
        /// Gets the dashboard process state directory for an already resolved data root.
        /// </summary>
        internal static string GetDashboardDirectoryForDataRoot(string dataRoot) =>
            Path.Combine(CanonicalizeDirectory(dataRoot), DashboardDirectoryName);

        /// <summary>
        /// Creates the data root and applies owner-only permissions when supported.
        /// </summary>
        internal static void EnsureDataRoot(string dataRoot)
        {
            Directory.CreateDirectory(dataRoot);
            TrySetOwnerOnlyPermissions(dataRoot, isDirectory: true);
        }

        /// <summary>
        /// Creates a stable local workspace key from a canonical workspace root.
        /// </summary>
        internal static string CreateWorkspaceKey(string workspaceRoot)
        {
            workspaceRoot = CanonicalizeDirectory(workspaceRoot);
            var digest = HashUtils.GetSha256Digest(workspaceRoot).Split(':').Last();
            return digest[..Math.Min(WorkspaceKeyLength, digest.Length)];
        }

        /// <summary>
        /// Converts a directory path into a full, separator-normalized path.
        /// </summary>
        internal static string CanonicalizeDirectory(string path)
        {
            path = string.IsNullOrWhiteSpace(path)
                ? Directory.GetCurrentDirectory()
                : PathUtils.ExpandHome(Environment.ExpandEnvironmentVariables(path));
            path = Path.GetFullPath(path)
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar)
                .Trim();
            return Path.TrimEndingDirectorySeparator(path);
        }

        /// <summary>
        /// Returns whether a path is equal to or contained by a parent directory.
        /// </summary>
        internal static bool IsPathUnderDirectory(string childPath, string parentDirectory)
        {
            if (string.IsNullOrWhiteSpace(childPath) || string.IsNullOrWhiteSpace(parentDirectory)) {
                return false;
            }
            var child = CanonicalizeDirectory(childPath);
            var parent = CanonicalizeDirectory(parentDirectory);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (string.Equals(child, parent, comparison)) {
                return true;
            }
            var parentWithSeparator = Path.EndsInDirectorySeparator(parent)
                ? parent
                : parent + Path.DirectorySeparatorChar;
            return child.StartsWith(parentWithSeparator, comparison);
        }

        /// <summary>
        /// Applies common SQLite connection settings for Compose databases.
        /// </summary>
        internal static void ConfigureConnection(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, "PRAGMA journal_mode=WAL;");
            ExecuteNonQuery(connection, "PRAGMA foreign_keys=ON;");
            ExecuteNonQuery(connection, "PRAGMA busy_timeout=5000;");
        }

        /// <summary>
        /// Creates and seeds the shared Compose storage metadata table.
        /// </summary>
        internal static void CreateStorageMetadata(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE storage_metadata (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """);
            UpsertStorageMetadata(connection, "storage_product", Product);
            UpsertStorageMetadata(connection, "storage_version", Version.ToString());
        }

        /// <summary>
        /// Validates that a SQLite database belongs to the supported Compose storage format.
        /// </summary>
        internal static void ValidateStorageMetadata(SqliteConnection connection, string databasePath, string databaseKind)
        {
            var product = QuerySingleString(connection, "SELECT value FROM storage_metadata WHERE key = 'storage_product';");
            var version = QuerySingleString(connection, "SELECT value FROM storage_metadata WHERE key = 'storage_version';");
            if (!string.Equals(product, Product, StringComparison.Ordinal)) {
                throw new InvalidDataException($"{databaseKind} database `{databasePath}` is not a Compose storage database.");
            }
            if (!int.TryParse(version, out var parsedVersion) || parsedVersion != Version) {
                throw new InvalidDataException(
                    $"{databaseKind} database `{databasePath}` uses unsupported Compose storage version `{version ?? "missing"}`; expected `{Version}`.");
            }
        }

        /// <summary>
        /// Executes a SQL statement that does not return rows.
        /// </summary>
        internal static void ExecuteNonQuery(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds a SQLite parameter with normalized primitive values.
        /// </summary>
        internal static void AddParameter(SqliteCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value switch {
                null => DBNull.Value,
                DateTime dateTime => dateTime.ToUniversalTime().ToString("O"),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("O"),
                bool boolean => boolean ? 1 : 0,
                _ => value
            };
            command.Parameters.Add(parameter);
        }

        /// <summary>
        /// Reads a scalar text value from SQLite.
        /// </summary>
        internal static string QuerySingleString(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            var value = command.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToString(value);
        }

        /// <summary>
        /// Reads an optional ISO-8601 timestamp from a SQLite reader.
        /// </summary>
        internal static DateTime? ReadDateTime(SqliteDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) {
                return null;
            }
            return DateTime.TryParse(
                reader.GetString(ordinal),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var value)
                ? value.ToUniversalTime()
                : null;
        }

        /// <summary>
        /// Applies owner-only file-system permissions when the platform supports Unix modes.
        /// </summary>
        internal static void TrySetOwnerOnlyPermissions(string path, bool isDirectory)
        {
            if (OperatingSystem.IsWindows()) {
                return;
            }
            try {
                var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                if (isDirectory) {
                    mode |= UnixFileMode.UserExecute;
                }
                File.SetUnixFileMode(path, mode);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) {
                Trace.TraceWarning("Failed to set owner-only permissions for `{0}`: {1}", path, ex.Message);
            }
        }

        /// <summary>
        /// Gets the OS-specific default Compose user-data root.
        /// </summary>
        internal static string GetDefaultDataRoot()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                DataRootDirectoryName);
        }

        /// <summary>
        /// Inserts or replaces one shared storage metadata value.
        /// </summary>
        private static void UpsertStorageMetadata(SqliteConnection connection, string key, string value)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO storage_metadata (key, value)
                VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            AddParameter(command, "$key", key);
            AddParameter(command, "$value", value);
            command.ExecuteNonQuery();
        }
    }
}
