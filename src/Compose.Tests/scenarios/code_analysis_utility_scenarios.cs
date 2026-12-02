////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_analysis_utility_scenarios.cs
//
//  Abstract:
//      Authored code analysis utility scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored code analysis utility test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored code analysis utility scenario.
        /// </summary>
        private string ExecuteCodeAnalysisUtilityScenario(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<CodeAnalysisUtilityScenarioDefinition>();
            var fixture = testCase.DeserializeInput<CodeAnalysisUtilityFixture>("utility fixture");
            var context = CreateCodeAnalysisUtilityContext(definition, fixture);
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "find-files" => ExecuteFindFiles(definition, context),
                "existing-files" => ExecuteExistingFiles(definition, context),
                "absolute-globs" => ExecuteAbsoluteGlobs(definition, context),
                "relative-globs" => ExecuteRelativeGlobs(definition, context),
                "path-equivalence" => ExecutePathEquivalence(definition, context),
                _ => throw new InvalidDataException(
                    $"Unsupported code analysis utility operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Creates one reusable file-search workspace.
        /// </summary>
        private CodeAnalysisUtilityContext CreateCodeAnalysisUtilityContext(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityFixture fixture)
        {
            var workspace = CreateTempDirectory();
            var external = NeedsExternalDirectory(definition)
                ? CreateTempDirectory()
                : null;
            foreach (var file in fixture.Files.Concat(definition.Files)) {
                FileUtils.WriteFile(
                    ResolveScenarioPath(file.Key, workspace, external),
                    file.Value);
            }
            return new CodeAnalysisUtilityContext(
                workspace,
                external,
                fixture.DefaultRoot);
        }

        /// <summary>
        /// Executes one rooted file search.
        /// </summary>
        private static string ExecuteFindFiles(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context)
        {
            var root = ResolveScenarioPath(
                definition.Root ?? context.DefaultRoot,
                context.Workspace,
                context.External);
            var includes = definition.Includes
                .Select(pattern => ResolveScenarioPattern(pattern, context))
                .ToArray();
            var excludes = definition.Excludes
                .Select(pattern => ResolveScenarioPattern(pattern, context))
                .ToArray();
            var results = FileUtils.FindFiles(root, includes, excludes);
            var output = new StringBuilder();
            output.AppendLine($"ResultsCount: {results.Count}");
            if (definition.ObserveEmpty) {
                output.AppendLine($"ResultsEmpty: {results.Count == 0}");
            }
            AppendPathObservations(
                output,
                definition.Observations,
                results,
                context);
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes exact absolute file discovery.
        /// </summary>
        private static string ExecuteExistingFiles(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context)
        {
            var inputs = definition.Includes
                .Select(path => ResolveScenarioPath(
                    path,
                    context.Workspace,
                    context.External))
                .ToArray();
            var results = FileUtils.FindExistingFilesFromAbsolutePaths(inputs);
            return FormatFileDiscovery(definition, context, results);
        }

        /// <summary>
        /// Executes absolute glob discovery.
        /// </summary>
        private static string ExecuteAbsoluteGlobs(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context)
        {
            var patterns = definition.Includes
                .Select(pattern => ResolveScenarioPattern(pattern, context))
                .ToArray();
            var results = FileUtils.FindFilesFromAbsoluteGlobs(patterns);
            return FormatFileDiscovery(definition, context, results);
        }

        /// <summary>
        /// Executes relative glob discovery across authored roots.
        /// </summary>
        private static string ExecuteRelativeGlobs(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context)
        {
            var roots = definition.Roots
                .Select(root => ResolveScenarioPath(
                    root,
                    context.Workspace,
                    context.External))
                .ToArray();
            var results = FileUtils.FindFilesForRelativeGlobs(
                roots,
                [.. definition.Includes]);
            return FormatFileDiscovery(definition, context, results);
        }

        /// <summary>
        /// Executes root-relative path equivalence checks.
        /// </summary>
        private static string ExecutePathEquivalence(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context)
        {
            var workspace = ResolveScenarioPath(
                definition.Root,
                context.Workspace,
                context.External);
            var relative = definition.Includes[0];
            var source = ResolveScenarioPath(definition.Observations[0].Path, workspace, null);
            var other = ResolveScenarioPath(definition.Observations[1].Path, workspace, null);
            return $"""
                SameWithRoot: {PathUtils.AreEquivalentPaths(
                    relative,
                    source,
                    roots: [workspace])}
                BasenameCollision: {PathUtils.AreEquivalentPaths(
                    relative,
                    other,
                    roots: [workspace])}
                """;
        }

        /// <summary>
        /// Formats matched and missing file discovery results.
        /// </summary>
        private static string FormatFileDiscovery(
            CodeAnalysisUtilityScenarioDefinition definition,
            CodeAnalysisUtilityContext context,
            FileUtils.FileSearchResult results)
        {
            var output = new StringBuilder();
            output.AppendLine($"MatchedFilesCount: {results.MatchedFiles.Count}");
            AppendPathObservations(
                output,
                definition.Observations,
                results.MatchedFiles,
                context);
            if (definition.ObserveMissingCount
                || definition.MissingObservations.Count > 0) {
                output.AppendLine(
                    $"NonExistentPathsCount: {results.NonExistentAbsolutePaths.Count}");
            }
            foreach (var observation in definition.MissingObservations) {
                var value = observation.Literal
                    ?? ResolveScenarioPath(
                        observation.Path,
                        context.Workspace,
                        context.External);
                output.AppendLine(
                    $"{observation.Label}: " +
                    $"{results.NonExistentAbsolutePaths.Contains(value)}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends rooted file membership observations.
        /// </summary>
        private static void AppendPathObservations(
            StringBuilder output,
            IReadOnlyList<CodeAnalysisUtilityObservation> observations,
            IReadOnlyList<string> results,
            CodeAnalysisUtilityContext context)
        {
            foreach (var observation in observations) {
                var path = PathUtils.Normalize(ResolveScenarioPath(
                    observation.Path,
                    context.Workspace,
                    context.External));
                output.AppendLine($"{observation.Label}: {results.Contains(path)}");
            }
        }

        /// <summary>
        /// Resolves one authored path token.
        /// </summary>
        private static string ResolveScenarioPath(
            string path,
            string workspace,
            string external)
        {
            if (path.StartsWith("<workspace>", StringComparison.Ordinal)) {
                return ResolveScenarioPathUnderRoot(
                    path["<workspace>".Length..],
                    workspace,
                    path);
            }
            if (path.StartsWith("<external>", StringComparison.Ordinal)) {
                if (external is null) {
                    throw new InvalidDataException(
                        $"Scenario path `{path}` requires an external workspace.");
                }
                return ResolveScenarioPathUnderRoot(
                    path["<external>".Length..],
                    external,
                    path);
            }
            if (PathUtils.IsAbsolute(path)) return PathUtils.Normalize(path);
            return ResolveScenarioPathUnderRoot(path, workspace, path);
        }

        /// <summary>
        /// Resolves and contains one authored relative path beneath a private root.
        /// </summary>
        private static string ResolveScenarioPathUnderRoot(
            string relativePath,
            string root,
            string authoredPath)
        {
            relativePath = relativePath.TrimStart('/', '\\');
            if (relativePath.Length == 0) return PathUtils.Normalize(root);
            var normalized = NormalizeScenarioFilePath(
                relativePath,
                nameof(CodeAnalysisUtilityScenarioDefinition));
            var resolved = PathUtils.Normalize(Path.Combine(
                root,
                normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathUtils.IsUnderDirectory(resolved, root)) {
                throw new InvalidDataException(
                    $"Scenario path `{authoredPath}` escapes its private workspace.");
            }
            return resolved;
        }

        /// <summary>
        /// Resolves one authored glob pattern.
        /// </summary>
        private static string ResolveScenarioPattern(
            string pattern,
            CodeAnalysisUtilityContext context) =>
            pattern
                .Replace("<workspace>", context.Workspace, StringComparison.Ordinal)
                .Replace("<external>", context.External ?? string.Empty, StringComparison.Ordinal);

        /// <summary>
        /// Determines whether the scenario needs an external directory.
        /// </summary>
        private static bool NeedsExternalDirectory(
            CodeAnalysisUtilityScenarioDefinition definition) =>
            definition.Files.Keys
                .Concat(definition.Includes)
                .Concat(definition.Roots)
                .Concat(definition.Observations.Select(item => item.Path))
                .Any(value => value?.Contains(
                    "<external>",
                    StringComparison.Ordinal) == true);

        /// <summary>
        /// Authored code analysis utility scenario definition.
        /// </summary>
        private sealed record CodeAnalysisUtilityScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets authored workspace files.
            /// </summary>
            public Dictionary<string, string> Files { get; init; } = [];
            /// <summary>
            /// Gets a rooted search directory.
            /// </summary>
            public string Root { get; init; }
            /// <summary>
            /// Gets multiple search roots.
            /// </summary>
            public List<string> Roots { get; init; } = [];
            /// <summary>
            /// Gets include paths or patterns.
            /// </summary>
            public List<string> Includes { get; init; } = [];
            /// <summary>
            /// Gets exclude patterns.
            /// </summary>
            public List<string> Excludes { get; init; } = [];
            /// <summary>
            /// Gets matched-file observations.
            /// </summary>
            public List<CodeAnalysisUtilityObservation> Observations { get; init; } = [];
            /// <summary>
            /// Gets missing-file observations.
            /// </summary>
            public List<CodeAnalysisUtilityObservation> MissingObservations { get; init; } = [];
            /// <summary>
            /// Gets whether an empty result observation is included.
            /// </summary>
            public bool ObserveEmpty { get; init; }
            /// <summary>
            /// Gets whether the missing path count is included.
            /// </summary>
            public bool ObserveMissingCount { get; init; }
        }

        /// <summary>
        /// One authored file discovery observation.
        /// </summary>
        private sealed record CodeAnalysisUtilityObservation
        {
            /// <summary>
            /// Gets the output label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets an authored path.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets an optional literal missing path.
            /// </summary>
            public string Literal { get; init; }
        }

        /// <summary>
        /// Paths owned by one code analysis utility scenario.
        /// </summary>
        /// <param name="Workspace">The private scenario workspace.</param>
        /// <param name="External">The optional external fixture directory.</param>
        /// <param name="DefaultRoot">The default authored search root.</param>
        private sealed record CodeAnalysisUtilityContext(
            string Workspace,
            string External,
            string DefaultRoot);

        /// <summary>
        /// Shared authored code analysis utility fixture.
        /// </summary>
        /// <param name="Files">The shared workspace files.</param>
        /// <param name="DefaultRoot">The default search root.</param>
        private sealed record CodeAnalysisUtilityFixture(
            IReadOnlyDictionary<string, string> Files,
            string DefaultRoot);
    }
}
