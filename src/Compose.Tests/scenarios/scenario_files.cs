////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      scenario_files.cs
//
//  Abstract:
//      Safe materialization of collocated authored scenario files.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Materializes authored scenario files into one private test workspace.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Scenario whose authored files were materialized by this host.
        /// </summary>
        private MarkdownScenarioCase materializedFileScenario;

        /// <summary>
        /// Private root containing materialized authored files.
        /// </summary>
        private string materializedFileRoot;

        /// <summary>
        /// Materialized paths keyed by normalized authored relative path.
        /// </summary>
        private IReadOnlyDictionary<string, string> materializedFiles;

        /// <summary>
        /// Expands visible line-ending markers independently of the scenario document's own line endings.
        /// </summary>
        private static string DecodeScenarioLineEndings(string text) =>
            text.Replace("<CR>", "\r", StringComparison.Ordinal)
                .Replace("<LF>", "\n", StringComparison.Ordinal);

        /// <summary>
        /// Materializes every shared and case-local `file` input into a private workspace.
        /// </summary>
        private string MaterializeScenarioFiles(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            if (ReferenceEquals(materializedFileScenario, testCase)) {
                return materializedFileRoot;
            }
            if (materializedFileScenario is not null) {
                throw new InvalidOperationException(
                    "One scenario host cannot materialize files for multiple cases.");
            }
            var inputs = testCase.InputsOfKind("file");
            if (inputs.Count == 0) {
                throw new InvalidDataException(
                    $"Scenario `{testCase.Title}` has no authored `file` inputs.");
            }
            var root = CreateTempDirectory();
            var paths = new Dictionary<string, string>(
                PathUtils.PathComparison);
            foreach (var input in inputs) {
                var relativePath = NormalizeScenarioFilePath(
                    input.Name["file".Length..],
                    testCase.Title);
                if (!paths.TryAdd(
                    relativePath,
                    Path.Combine(
                        root,
                        relativePath.Replace('/', Path.DirectorySeparatorChar)))) {
                    throw new InvalidDataException(
                        $"Scenario `{testCase.Title}` contains duplicate file path `{relativePath}`.");
                }
                FileUtils.WriteFile(paths[relativePath], input.Text);
            }
            materializedFileScenario = testCase;
            materializedFileRoot = root;
            materializedFiles = paths;
            return root;
        }

        /// <summary>
        /// Gets one materialized authored file path.
        /// </summary>
        private string GetScenarioFilePath(
            MarkdownScenarioCase testCase,
            string relativePath)
        {
            _ = MaterializeScenarioFiles(testCase);
            var normalized = NormalizeScenarioFilePath(
                relativePath,
                testCase.Title);
            return materializedFiles.TryGetValue(normalized, out var path)
                ? path
                : throw new InvalidDataException(
                    $"Scenario `{testCase.Title}` has no authored file `{normalized}`.");
        }

        /// <summary>
        /// Resolves an authored relative path while containing it under the scenario root.
        /// </summary>
        private static string ResolveAuthoredScenarioPath(
            string scenarioRoot,
            string authoredPath,
            string fieldName)
        {
            var relativePath = PathUtils.NormalizePathSeparators(authoredPath?.Trim());
            InputValidation.ValidateRelativePathLikeToken(relativePath, fieldName);
            if (string.IsNullOrWhiteSpace(relativePath)) {
                return relativePath;
            }
            var resolvedPath = PathUtils.Normalize(relativePath, scenarioRoot);
            if (!PathUtils.IsWithin(resolvedPath, scenarioRoot)) {
                throw new InvalidDataException(
                    $"{fieldName} `{authoredPath}` must resolve within the scenario root.");
            }
            return resolvedPath;
        }

        /// <summary>
        /// Normalizes and validates one authored scenario file path.
        /// </summary>
        private static string NormalizeScenarioFilePath(
            string path,
            string title)
        {
            var normalized = PathUtils.NormalizePathToUnixStyle(
                path?.Trim() ?? string.Empty);
            if (normalized.Length == 0
                || PathUtils.IsAbsolute(normalized)
                || Path.IsPathRooted(normalized)
                || normalized.Split('/').Any(segment =>
                    segment.Length == 0
                    || segment is "." or "..")) {
                throw new InvalidDataException(
                    $"Scenario `{title}` contains unsafe file path `{path}`.");
            }
            return normalized;
        }
    }
}
