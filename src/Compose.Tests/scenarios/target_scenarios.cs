////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      target_scenarios.cs
//
//  Abstract:
//      Authored target catalog scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Compose.Targets;
using Compose.Utils;
using ComposeSettings = Compose.Settings;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored target catalog test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one target scenario definition.
        /// </summary>
        private string ExecuteTargetDefinition(
            MarkdownScenarioCase testCase,
            TargetScenarioDefinition definition)
        {
            var workspaceDirectory = MaterializeScenarioFiles(testCase);
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "catalog-api" => ExecuteCatalogApi(
                    workspaceDirectory,
                    testCase.DeserializeInput<TargetCatalogQueries>("catalog queries")),
                "validation" => ExecuteValidation(workspaceDirectory),
                "default-catalog" => ExecuteDefaultCatalog(workspaceDirectory),
                "workspace-project-path" => ExecuteWorkspaceProjectPath(definition, workspaceDirectory),
                _ => throw new InvalidDataException(
                    $"Unsupported target scenario operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Exercises target listing and selector resolution.
        /// </summary>
        private static string ExecuteCatalogApi(
            string workspaceDirectory,
            TargetCatalogQueries queries)
        {
            var service = CreateTargetService(
                workspaceDirectory,
                Path.Combine(workspaceDirectory, TargetCatalog.DefaultFileName));
            var results = new StringBuilder();
            results.AppendLine("# List");
            AppendTargets(results, workspaceDirectory, service.ListTargets());
            results.AppendLine("# Resolve all");
            AppendTargetIds(results, service.ResolveTargets(queries.All));
            results.AppendLine("# Resolve default selector");
            AppendTargetIds(results, service.ResolveTargets(null));
            results.AppendLine("# Workspace anchored discovery");
            var originalDirectory = Directory.GetCurrentDirectory();
            var unrelatedDirectory = Path.Combine(
                workspaceDirectory,
                queries.UnrelatedDirectory);
            Directory.CreateDirectory(unrelatedDirectory);
            try {
                Directory.SetCurrentDirectory(unrelatedDirectory);
                var discovered = new TargetService(new ComposeSettings {
                    WorkspaceDirectory = workspaceDirectory
                }).ResolveTargets(queries.All);
                AppendTargetIds(results, discovered);
                var alpha = discovered.Single(target => target.Id == queries.AnchorTargetId);
                results.AppendLine($"AlphaPath: {NormalizeTempPath(workspaceDirectory, alpha.LocalPath)}");
                results.AppendLine($"AlphaProject: {NormalizeTempPath(workspaceDirectory, alpha.Project)}");
            }
            finally {
                Directory.SetCurrentDirectory(originalDirectory);
            }
            results.AppendLine("# Resolve name");
            AppendTargetIds(results, service.ResolveTargets(queries.Name));
            results.AppendLine("# Resolve label");
            AppendTargetIds(results, service.ResolveTargets(queries.Label));
            results.AppendLine("# Resolve regex");
            AppendTargetIds(results, service.ResolveTargets(queries.Regex));
            results.AppendLine("# Reject bare id");
            results.AppendLine(TestUtils.CaptureExceptionInAction(() =>
                service.ResolveTargets(queries.BareId)));
            results.AppendLine("# Reject glob");
            results.AppendLine(TestUtils.CaptureExceptionInAction(() =>
                service.ResolveTargets(queries.Glob)));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises target catalog validation.
        /// </summary>
        private static string ExecuteValidation(string workspaceDirectory)
        {
            var validation = CreateTargetService(
                workspaceDirectory,
                Path.Combine(workspaceDirectory, TargetCatalog.DefaultFileName))
                .ValidateTargets();
            var results = new StringBuilder();
            results.AppendLine($"TargetCount: {validation.TargetCount}");
            results.AppendLine($"Valid: {validation.Valid}");
            foreach (var diagnostic in validation.Diagnostics) {
                results.AppendLine($"- {diagnostic}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises the workspace-derived default catalog.
        /// </summary>
        private static string ExecuteDefaultCatalog(string workspaceDirectory)
        {
            var service = new TargetService(new ComposeSettings {
                WorkspaceDirectory = workspaceDirectory
            });
            var target = service.ListTargets().Single();
            var results = new StringBuilder();
            results.AppendLine($"Id: {target.Id}");
            results.AppendLine($"Path: {NormalizeTempPath(workspaceDirectory, target.LocalPath)}");
            results.AppendLine($"Project: {target.Project ?? "(null)"}");
            results.AppendLine(
                $"ResolvedProject: {NormalizeTempPath(workspaceDirectory, target.ResolvedProject)}");
            results.AppendLine($"ValidationValid: {service.ValidateTargets().Valid}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises workspace-anchored relative project resolution.
        /// </summary>
        private static string ExecuteWorkspaceProjectPath(
            TargetScenarioDefinition definition,
            string temporaryDirectory)
        {
            var workspaceDirectory = Path.Combine(
                temporaryDirectory,
                definition.WorkspaceDirectory);
            var targetLocalPath = definition.LocalPath
                ?? throw new InvalidDataException(
                    "A workspace-project-path scenario requires localPath.");
            var target = new TargetEntry {
                Id = definition.TargetId,
                LocalPath = targetLocalPath,
                Project = definition.Project
            };
            var unrelatedDirectory = Path.Combine(
                temporaryDirectory,
                definition.UnrelatedDirectory);
            Directory.CreateDirectory(unrelatedDirectory);
            var originalDirectory = Directory.GetCurrentDirectory();
            string localPath;
            string projectPath;
            try {
                Directory.SetCurrentDirectory(unrelatedDirectory);
                localPath = TargetPathResolver.ResolveTargetLocalPath(
                    target.LocalPath,
                    workspaceDirectory);
                projectPath = TargetPathResolver.ResolveTransformProjectPath(
                    target,
                    localPath,
                    workspaceDirectory);
            }
            finally {
                Directory.SetCurrentDirectory(originalDirectory);
            }
            var results = new StringBuilder();
            results.AppendLine("# Workspace anchored project path");
            AppendResolvedTarget(
                results,
                definition.ResolvedLabel,
                workspaceDirectory,
                localPath,
                projectPath);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Creates a target service for one authored catalog.
        /// </summary>
        private static TargetService CreateTargetService(
            string workspaceDirectory,
            string catalogPath) =>
            new(new ComposeSettings {
                WorkspaceDirectory = workspaceDirectory,
                TargetCatalogPath = catalogPath
            });

        /// <summary>
        /// Appends stable target catalog entries.
        /// </summary>
        private static void AppendTargets(
            StringBuilder results,
            string workspaceDirectory,
            IEnumerable<TargetEntry> targets)
        {
            foreach (var target in targets) {
                var labels = target.Labels.Count == 0
                    ? "(none)"
                    : string.Join(
                        ",",
                        target.Labels.OrderBy(label => label, StringComparer.OrdinalIgnoreCase));
                results.AppendLine(
                    $"{target.Id}: Kind={target.Kind ?? "(none)"}, " +
                    $"Path={NormalizeTempPath(workspaceDirectory, target.LocalPath)}, " +
                    $"Labels={labels}, WriteBoundary={target.WriteBoundary ?? "(none)"}, " +
                    $"Project={(string.IsNullOrWhiteSpace(target.Project)
                        ? "(none)"
                        : NormalizeTempPath(workspaceDirectory, target.Project))}");
            }
        }

        /// <summary>
        /// Appends stable target identifiers.
        /// </summary>
        private static void AppendTargetIds(
            StringBuilder results,
            IEnumerable<TargetEntry> targets) =>
            results.AppendLine(string.Join(", ", targets.Select(target => target.Id)));

        /// <summary>
        /// Appends one resolved target path pair.
        /// </summary>
        private static void AppendResolvedTarget(
            StringBuilder results,
            string label,
            string workspaceDirectory,
            string localPath,
            string projectPath)
        {
            results.AppendLine(
                $"{label}: TargetRelative={PathUtils.NormalizePathToUnixStyle(
                    Path.GetRelativePath(workspaceDirectory, localPath))}, " +
                $"ProjectRelative={PathUtils.NormalizePathToUnixStyle(
                    Path.GetRelativePath(workspaceDirectory, projectPath))}, " +
                $"ProjectIsAbsolute={PathUtils.IsAbsolute(projectPath)}, " +
                $"ProjectUnderWorkspace={projectPath.StartsWith(
                    PathUtils.Normalize(workspaceDirectory),
                    StringComparison.OrdinalIgnoreCase)}");
        }

        /// <summary>
        /// Authored target scenario definition.
        /// </summary>
        private sealed record TargetScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets an optional target identifier.
            /// </summary>
            public string TargetId { get; init; }
            /// <summary>
            /// Gets an optional target local path.
            /// </summary>
            public string LocalPath { get; init; }
            /// <summary>
            /// Gets an optional target project path.
            /// </summary>
            public string Project { get; init; }
            /// <summary>
            /// Gets the workspace directory relative to the private fixture root.
            /// </summary>
            public string WorkspaceDirectory { get; init; }
            /// <summary>
            /// Gets the unrelated directory used to test workspace anchoring.
            /// </summary>
            public string UnrelatedDirectory { get; init; }
            /// <summary>
            /// Gets the output label for the resolved project path.
            /// </summary>
            public string ResolvedLabel { get; init; }
        }

        /// <summary>
        /// Authored target catalog selectors and path fixtures.
        /// </summary>
        /// <param name="All">The selector resolving every target.</param>
        /// <param name="AnchorTargetId">The target anchoring workspace discovery.</param>
        /// <param name="UnrelatedDirectory">The unrelated workspace directory.</param>
        /// <param name="Name">The target name selector.</param>
        /// <param name="Label">The target label selector.</param>
        /// <param name="Regex">The target regular expression selector.</param>
        /// <param name="BareId">The unsupported bare target identifier.</param>
        /// <param name="Glob">The unsupported target glob selector.</param>
        private sealed record TargetCatalogQueries(
            string All,
            string AnchorTargetId,
            string UnrelatedDirectory,
            string Name,
            string Label,
            string Regex,
            string BareId,
            string Glob);
    }
}
