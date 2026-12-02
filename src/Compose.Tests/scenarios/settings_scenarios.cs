////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      settings_scenarios.cs
//
//  Abstract:
//      Authored settings scenarios.
//

using System;
using System.IO;
using System.Text;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored settings test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored settings scenario.
        /// </summary>
        private string ExecuteSettingsScenario(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<SettingsScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "workspace-discovery" => ExecuteWorkspaceDiscovery(testCase),
                "transform-run-limits" => ExecuteTransformRunLimits(
                    testCase,
                    definition),
                _ => throw new InvalidDataException(
                    $"Unsupported settings operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Loads workspace-anchored settings while process cwd is unrelated.
        /// </summary>
        private string ExecuteWorkspaceDiscovery(MarkdownScenarioCase testCase)
        {
            var root = MaterializeScenarioFiles(testCase);
            var workspace = Path.Combine(root, "workspace");
            var unrelated = Path.Combine(root, "unrelated");
            Directory.CreateDirectory(unrelated);
            var original = Directory.GetCurrentDirectory();
            var results = new StringBuilder();
            try {
                Directory.SetCurrentDirectory(unrelated);
                var settings = new Settings { WorkspaceDirectory = workspace };
                settings.Load();
                results.AppendLine(
                    $"Workspace: {Path.GetFileName(settings.WorkspaceDirectory)}");
                results.AppendLine($"ParallelDegree: {settings.ParallelDegree}");
                results.AppendLine($"LanguageModel: {settings.LanguageModel}");
            }
            finally {
                Directory.SetCurrentDirectory(original);
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Loads transform run limit values from authored settings variants.
        /// </summary>
        private string ExecuteTransformRunLimits(
            MarkdownScenarioCase testCase,
            SettingsScenarioDefinition definition)
        {
            var loaded = definition.Variants.ConvertAll(variant => {
                var path = GetScenarioFilePath(testCase, variant);
                var settings = new Settings {
                    WorkspaceDirectory = Path.GetDirectoryName(path)
                };
                settings.Load();
                return settings;
            });
            return $"""
                SettingsNoProgressLimit: {loaded[0].TransformNoProgressLimit}
                SettingsPassLimit: {loaded[0].TransformPassLimit}
                CamelNoProgressLimit: {loaded[1].TransformNoProgressLimit}
                CamelPassLimit: {loaded[1].TransformPassLimit}
                InvalidNoProgressLimit: {loaded[2].TransformNoProgressLimit?.ToString() ?? "none"}
                InvalidPassLimit: {loaded[2].TransformPassLimit?.ToString() ?? "none"}
                """;
        }

        /// <summary>
        /// Authored settings scenario definition.
        /// </summary>
        private sealed record SettingsScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets authored settings variant paths.
            /// </summary>
            public System.Collections.Generic.List<string> Variants { get; init; } = [];
        }
    }
}
