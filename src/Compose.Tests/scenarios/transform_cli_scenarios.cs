////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_cli_scenarios.cs
//
//  Abstract:
//      Authored transform CLI scenario execution.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored Compose transform CLI scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored CLI scenario.
        /// </summary>
        private async Task<string> ExecuteCliScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "command-surface" => await ExecuteCommandSurfaceCliAsync(testCase),
                "package-version" => await ExecutePackageVersionAsync(testCase),
                "transform-review" => await ExecuteTransformReviewCliAsync(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported CLI operation `{operation}`.")
            };
        }

        /// <summary>
        /// Exercises command discovery and settings installation.
        /// </summary>
        private async Task<string> ExecuteCommandSurfaceCliAsync(MarkdownScenarioCase testCase)
        {
            var commands = testCase.DeserializeInput<string[]>("commands");
            var invocations = testCase.DeserializeInput<Dictionary<string, List<string>>>(
                "cli invocations");
            var branding = testCase.DeserializeInput<Dictionary<string, string>>("branding");
            var existingSettings = testCase.RequireInput("existing settings").Text;
            var result = new StringBuilder();
            var help = await RunComposeAsync([.. invocations["help"]]);
            var helpText = Regex.Replace(help.Stdout, @"\x1b\[[0-9;]*m", string.Empty);
            var listedCommands = helpText.Split('\n')
                .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                .ToHashSet(StringComparer.Ordinal);
            result.AppendLine($"Help=Exit:{help.ExitCode}");
            var version = await RunComposeAsync([.. invocations["version"]]);
            var versionAssembly = version.Stdout.Split('\n', 2)[0].Split(':', 2)[0].Trim();
            result.AppendLine($"Version=Exit:{version.ExitCode},Assembly:{versionAssembly}");
            var bannerFound = helpText.Contains(branding["banner"], StringComparison.Ordinal);
            var prefixed = helpText.Contains(branding["prefix"], StringComparison.Ordinal);
            result.AppendLine($"HelpBrand=Correct:{bannerFound},Prefixed:{prefixed}");
            foreach (var command in commands) {
                result.AppendLine($"{command}=Listed:{listedCommands.Contains(command)}");
            }
            var debugHelp = await RunComposeAsync([.. invocations["debugHelp"]]);
            result.AppendLine($"DebugHelp=Exit:{debugHelp.ExitCode}");
            var workspace = CreateTempDirectory();
            var installArguments = ExpandCliArguments(invocations["install"],
                new Dictionary<string, string> { ["<workspace>"] = workspace });
            var install = await RunComposeAsync(installArguments);
            var settingsPath = Path.Combine(workspace, Settings.DefaultFileName);
            var defaults = JsonUtils.ParseElement(File.ReadAllText(settingsPath));
            var files = Directory.GetFiles(workspace).Select(Path.GetFileName).Order(StringComparer.Ordinal);
            result.AppendLine(
                $"Install=Exit:{install.ExitCode},Files:{string.Join(",", files)},Defaults:{defaults.EnumerateObject().Count()}");
            File.WriteAllText(settingsPath, existingSettings);
            var reinstall = await RunComposeAsync(installArguments);
            result.AppendLine(
                $"Reinstall=Exit:{reinstall.ExitCode},Preserved:{File.ReadAllText(settingsPath) == existingSettings}");
            return result.ToString().TrimEnd();
        }

        /// <summary>
        /// Checks package versions for packing and project references.
        /// </summary>
        private static async Task<string> ExecutePackageVersionAsync(MarkdownScenarioCase testCase)
        {
            var invocations = testCase.DeserializeInput<Dictionary<string, List<string>>>(
                "msbuild invocations");
            var root = TestUtils.GetRepositoryRootDirPath();
            var version = JsonUtils.ParseElement(File.ReadAllText(Path.Combine(root, "version.json")));
            var releaseVersion = $"{version.GetProperty("major").GetInt32()}." +
                $"{version.GetProperty("minor").GetInt32()}.{version.GetProperty("patch").GetInt32()}";
            var overrideVersion = $"{releaseVersion}-test.1";
            var evaluation = await RunDotnetCliAsync("msbuild", root, [.. invocations["evaluate"]]);
            if (evaluation.ExitCode != 0) {
                throw new InvalidOperationException(
                    $"MSBuild `evaluate` failed with exit code {evaluation.ExitCode}: {evaluation.Stderr}{evaluation.Stdout}");
            }
            var sdkDefaultVersion = JsonUtils.ParseElement(evaluation.Stdout)
                .GetProperty("Properties").GetProperty("Version").GetString();
            if (string.IsNullOrEmpty(sdkDefaultVersion)) {
                throw new InvalidOperationException("MSBuild did not supply a default version.");
            }
            var values = new Dictionary<string, string> {
                ["<package-version-override>"] = $"-p:PackageVersion={overrideVersion}",
                ["<version-override>"] = $"-p:Version={overrideVersion}",
                ["<default-package-version-override>"] = $"-p:PackageVersion={sdkDefaultVersion}",
                ["<default-version-override>"] = $"-p:Version={sdkDefaultVersion}"
            };
            var output = new StringBuilder();
            foreach (var (name, arguments) in invocations.Where(pair => pair.Key != "evaluate")) {
                var result = await RunDotnetCliAsync(
                    "msbuild", root, ExpandCliArguments(arguments, values));
                if (result.ExitCode != 0) {
                    throw new InvalidOperationException(
                        $"MSBuild `{name}` failed with exit code {result.ExitCode}: {result.Stderr}{result.Stdout}");
                }
                var properties = JsonUtils.ParseElement(result.Stdout).GetProperty("Properties");
                var expectedPackage = name switch {
                    "override" or "versionOverride" => overrideVersion,
                    "defaultPackageOverride" or "defaultVersionOverride" => sdkDefaultVersion,
                    _ => releaseVersion
                };
                output.AppendLine(
                    $"{name}=Version:{properties.GetProperty("Version").GetString() == releaseVersion}," +
                    $"Package:{properties.GetProperty("PackageVersion").GetString() == expectedPackage}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises the unified review root, scoped finding reads, and exact mutations.
        /// </summary>
        private async Task<string> ExecuteTransformReviewCliAsync(
            MarkdownScenarioCase testCase)
        {
            var definition = testCase.Deserialize<TransformReviewCliDefinition>();
            var completion = testCase.DeserializeInput<TransformQueueCompletionSubmission>(
                "queue completion");
            var observation = testCase.DeserializeInput<TransformValidationObservation>(
                "validation observation");
            var invocations = testCase.DeserializeInput<Dictionary<string, List<string>>>(
                "cli invocations");
            var assertions = testCase.DeserializeInput<Dictionary<string, string>>(
                "cli assertions");
            var results = new StringBuilder();
            var serviceFixture = CreateTransformServiceContractFixture(
                definition.IncludeBlockedProject);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            service.InitTransformQueue(
                transform.Name,
                definition.TargetSelector,
                parallelDegree: definition.ParallelDegree);
            var claim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                definition.WorkerId).Claim;
            service.CompleteTransformQueueItem(
                transform.Name,
                claim.ItemId,
                claim.ClaimToken,
                completion);
            transform = service.GetTransform(transform.Name);
            var alphaTarget = transform.GetTarget(definition.TargetId);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, alphaTarget.Id);
            database.RecordValidationObservation(
                transform,
                alphaTarget,
                observation with {
                    TargetId = alphaTarget.Id,
                    Pass = snapshot.State?.CompletedPassCount,
                    SourceRevision = snapshot.State?.SourceRevision,
                    WorkingDirectory = alphaTarget.WorkspaceDirectory,
                });
            var findings = service.GetTransformReviewFindings(transform.Name);
            var validation = findings.Validations.Single(item =>
                item.ValidationId == observation.ValidationId);
            var validationScopeKey = validation.ScopeKey;
            var validationTargetScopeKey = validation.Targets
                .Single(item => item.TargetId == alphaTarget.Id)
                .ScopeKey;
            var workspace = Directory.GetParent(alphaTarget.WorkspaceDirectory)?.FullName
                ?? throw new InvalidOperationException("The CLI fixture workspace was not found.");
            var dataRoot = Directory.GetParent(transform.StateDirectory)?.Parent?.FullName
                ?? throw new InvalidOperationException("The CLI fixture data root was not found.");
            FileUtils.WriteFile(
                Path.Combine(workspace, Settings.DefaultFileName),
                JsonSerializer.Serialize(new Dictionary<string, string> {
                    [definition.DataRootSetting] = dataRoot
                }));
            var values = new Dictionary<string, string>(StringComparer.Ordinal) {
                ["<transform>"] = transform.Name,
                ["<workspace>"] = workspace,
                ["<target>"] = alphaTarget.Id,
                ["<validation-scope>"] = validationScopeKey,
                ["<validation-target-scope>"] = validationTargetScopeKey
            };
            var help = await RunComposeAsync(
                ExpandCliArguments(invocations["help"], values));
            results.AppendLine(
                $"Help=Exit:{help.ExitCode},Scope:{help.Stdout.Contains(assertions["helpScope"], StringComparison.Ordinal)}," +
                $"Target:{help.Stdout.Contains(assertions["helpTarget"], StringComparison.Ordinal)}," +
                $"Page:{help.Stdout.Contains(assertions["helpPage"], StringComparison.Ordinal)}," +
                $"Limit:{help.Stdout.Contains(assertions["helpLimit"], StringComparison.Ordinal)}," +
                $"Expand:{help.Stdout.Contains(assertions["helpExpand"], StringComparison.Ordinal)}," +
                $"Cluster:{help.Stdout.Contains(assertions["helpCluster"], StringComparison.Ordinal)}," +
                $"Change:{help.Stdout.Contains(assertions["helpChange"], StringComparison.Ordinal)}," +
                $"Location:{help.Stdout.Contains(assertions["helpLocation"], StringComparison.Ordinal)}," +
                $"Validation:{help.Stdout.Contains(assertions["helpValidation"], StringComparison.Ordinal)}");
            var root = await RunComposeAsync(
                ExpandCliArguments(invocations["root"], values));
            var rootJson = JsonUtils.ParseElement(root.Stdout);
            results.AppendLine(
                $"Root=Exit:{root.ExitCode},Operation:{rootJson.GetProperty(assertions["operationProperty"]).GetString()}," +
                $"Code:{rootJson.GetProperty(assertions["codeProperty"]).ValueKind},Findings:{rootJson.GetProperty(assertions["findingsProperty"]).ValueKind}," +
                $"TargetDetail:{rootJson.GetProperty(assertions["findingsProperty"]).GetRawText().Contains(assertions["targetIdJson"], StringComparison.Ordinal)}," +
                $"OutputBody:{root.Stdout.Contains(observation.Output, StringComparison.Ordinal)}," +
                $"OutputPath:{root.Stdout.Contains(assertions["outputPathJson"], StringComparison.Ordinal)}");
            var filteredFinding = await RunComposeAsync(
                ExpandCliArguments(invocations["filteredFinding"], values));
            var filteredFindingJson = JsonUtils.ParseElement(filteredFinding.Stdout);
            var filteredFindingItem = filteredFindingJson.GetProperty(assertions["itemsProperty"])[0];
            var filteredFindingTarget = filteredFindingItem.GetProperty("validationTarget");
            results.AppendLine(
                $"FilteredFinding=Exit:{filteredFinding.ExitCode}," +
                $"Items:{filteredFindingJson.GetProperty(assertions["itemsProperty"]).GetArrayLength()}," +
                $"Kind:{filteredFindingItem.GetProperty(assertions["kindProperty"]).GetString()}," +
                $"Scope:{filteredFindingItem.GetProperty(assertions["kindProperty"]).GetString()}," +
                $"Target:{filteredFindingTarget.GetProperty(assertions["targetIdProperty"]).GetString()}," +
                $"Page:1," +
                $"Size:{filteredFindingJson.GetProperty(assertions["pageSizeProperty"]).GetInt32()}");
            var expandedFinding = await RunComposeAsync(
                ExpandCliArguments(invocations["expandedFinding"], values));
            var expandedFindingJson = JsonUtils.ParseElement(expandedFinding.Stdout);
            var expandedChildren = expandedFindingJson.GetProperty("children");
            var expandedNodes = expandedFindingJson.GetProperty("nodes");
            results.AppendLine(
                $"ExpandedFinding=Exit:{expandedFinding.ExitCode}," +
                $"Level:{expandedFindingJson.GetProperty("level").GetString()}," +
                $"Collections:{expandedChildren.EnumerateObject().Count()}," +
                $"Children:{expandedChildren.EnumerateObject().Single().Value.GetProperty("items").GetArrayLength()}," +
                $"Nodes:{expandedNodes.EnumerateObject().Count()}");
            var targetRequest = await RunComposeAsync(
                ExpandCliArguments(invocations["targetRequest"], values));
            var targetRequestJson = JsonUtils.ParseElement(targetRequest.Stdout);
            results.AppendLine(
                $"TargetFeedback=Exit:{targetRequest.ExitCode}," +
                $"Decisions:{targetRequestJson.GetProperty(assertions["decisionsProperty"]).GetArrayLength()}," +
                $"Feedback:{FindDecisionFeedback(targetRequestJson, validationTargetScopeKey, assertions)}," +
                $"ScopeMatch:{targetRequestJson.GetProperty(assertions["decisionsProperty"])[0].GetProperty(assertions["scopeKeyProperty"]).GetString() == validationTargetScopeKey}");
            var clearTarget = await RunComposeAsync(
                ExpandCliArguments(invocations["clearTarget"], values));
            results.AppendLine(
                $"ClearTarget=Exit:{clearTarget.ExitCode},Value:{JsonUtils.ParseElement(clearTarget.Stdout).ValueKind}");
            var invalidApproval = await RunComposeAsync(
                ExpandCliArguments(invocations["invalidApproval"], values));
            results.AppendLine($"InvalidApproval={GetErrorCode(invalidApproval, assertions)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Finds the feedback saved for one exact decision key.
        /// </summary>
        private static string FindDecisionFeedback(
            JsonElement state,
            string scopeKey,
            IReadOnlyDictionary<string, string> assertions)
        {
            foreach (var decision in state.GetProperty(assertions["decisionsProperty"]).EnumerateArray()) {
                if (decision.GetProperty(assertions["scopeKeyProperty"]).GetString() == scopeKey) {
                    return decision.GetProperty(assertions["feedbackProperty"]).GetString();
                }
            }
            return null;
        }

        /// <summary>
        /// Returns one structured CLI error code.
        /// </summary>
        private static string GetErrorCode(
            CliResult result,
            IReadOnlyDictionary<string, string> assertions)
        {
            var code = JsonUtils.ParseElement(result.Stderr)
                .GetProperty(assertions["errorProperty"])
                .GetProperty(assertions["errorCodeProperty"])
                .GetString();
            return $"{result.ExitCode}:{code}";
        }

        /// <summary>
        /// Replaces authored CLI argument placeholders with runtime values.
        /// </summary>
        /// <param name="arguments">The authored arguments.</param>
        /// <param name="values">The placeholder replacement values.</param>
        /// <returns>The expanded arguments.</returns>
        private static string[] ExpandCliArguments(
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string> values) =>
            [.. arguments.Select(argument =>
                values.TryGetValue(argument, out var value)
                    ? value
                    : argument)];

        /// <summary>
        /// Authored transform review CLI scenario metadata.
        /// </summary>
        private sealed record TransformReviewCliDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets whether a blocked project is included.
            /// </summary>
            public bool IncludeBlockedProject { get; init; }
            /// <summary>
            /// Gets the target selector.
            /// </summary>
            public string TargetSelector { get; init; }
            /// <summary>
            /// Gets the queue parallelism.
            /// </summary>
            public int ParallelDegree { get; init; }
            /// <summary>
            /// Gets the queue worker identifier.
            /// </summary>
            public string WorkerId { get; init; }
            /// <summary>
            /// Gets the target identifier.
            /// </summary>
            public string TargetId { get; init; }
            /// <summary>
            /// Gets the data-root setting value.
            /// </summary>
            public string DataRootSetting { get; init; }
        }
    }
}
