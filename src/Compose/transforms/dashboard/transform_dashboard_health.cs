////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_health.cs
//
//  Abstract:
//      Health status for the compose dashboard.
//

using System;
using System.IO;
using System.Linq;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Dashboard health read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Resolves one server-owned or server-validated dashboard path location.
        /// </summary>
        internal string GetTransformDashboardOpenLocation(
            string idOrName,
            string kind,
            string selectorId = null)
        {
            return ReadTransformSnapshot(idOrName, (transform, _) => {
                var path = kind?.Trim().ToLowerInvariant() switch {
                    "workspace" => settings.WorkspaceDirectory,
                    "compose-home" => TransformDataPaths.ResolveDataRoot(settings),
                    "compose-cli" => Path.GetDirectoryName(VersionUtils.GetComposeCliPath()),
                    "issue-import" => ResolveDashboardIssueImportPath(transform, selectorId),
                    "validation-output" => ResolveValidationOutputPath(transform, selectorId),
                    _ => throw new ArgumentException("Unsupported dashboard path kind.", nameof(kind))
                };
                path = PathUtils.Normalize(path);
                if (!Directory.Exists(path) && !File.Exists(path)) {
                    throw new FileNotFoundException($"Dashboard path location `{path}` does not exist.", path);
                }
                return path;
            });
        }

        /// <summary>
        /// Resolves one validation output artifact beneath the transform validation directory.
        /// </summary>
        private static string ResolveValidationOutputPath(
            Transform transform,
            string path)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            var validationDirectory = PathUtils.Normalize(Path.Combine(
                transform.StateDirectory,
                "validations"));
            path = PathUtils.Normalize(Path.IsPathRooted(path)
                ? path
                : Path.Combine(
                    transform.StateDirectory,
                    PathUtils.NormalizePathToUnixStyle(path)
                        .Replace('/', Path.DirectorySeparatorChar)));
            if (!PathUtils.IsWithin(path, validationDirectory)) {
                throw new ArgumentException(
                    "Validation output path escapes the transform validation directory.",
                    nameof(path));
            }
            if (!File.Exists(path)) {
                throw new FileNotFoundException("Validation output was not found.", path);
            }
            RejectLinkedArtifact(new DirectoryInfo(validationDirectory));
            RejectLinkedArtifact(new FileInfo(path));
            return path;
        }

        /// <summary>
        /// Resolves one contract-owned issue import path from persisted capture or contract configuration.
        /// </summary>
        private string ResolveDashboardIssueImportPath(Transform transform, string selectorId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(selectorId, nameof(selectorId));
            var capture = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadLatestScopeIssueCaptures(transform)
                .FirstOrDefault(candidate => string.Equals(
                    candidate.IssueImportId,
                    selectorId,
                    StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(capture?.SourcePath)) {
                return capture.SourcePath;
            }
            var selector = transform.LoadTransformContract()?.Scope.Issues?.Imports?
                .FirstOrDefault(candidate => string.Equals(
                    candidate.Id,
                    selectorId,
                    StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Issue import `{selectorId}` was not found.");
            if (!string.IsNullOrWhiteSpace(selector.Env)) {
                return Environment.GetEnvironmentVariable(selector.Env)
                    ?? throw new InvalidDataException(
                        $"Environment variable `{selector.Env}` for issue import `{selectorId}` is not set.");
            }
            return Path.Combine(settings.WorkspaceDirectory, selector.Path);
        }
    }
}
