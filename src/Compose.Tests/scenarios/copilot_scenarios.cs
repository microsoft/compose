////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      copilot_scenarios.cs
//
//  Abstract:
//      Authored Copilot infrastructure scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.Storage;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored Copilot infrastructure test scenarios.
    /// </summary>
#pragma warning disable GHCP001
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored Copilot scenario.
        /// </summary>
        private async Task<string> ExecuteCopilotScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<CopilotScenarioDefinition>();
            if (string.Equals(
                definition.Operation?.Trim(),
                "host-capabilities",
                StringComparison.OrdinalIgnoreCase)) {
                return await ExecuteCopilotHostCapabilitiesAsync(testCase);
            }
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "resolver-cache" => ExecuteCopilotResolverCache(testCase, definition),
                "context-package" => await ExecuteCopilotContextPackageAsync(
                    testCase,
                    testCase.DeserializeInput<ContextPackageInput>("context package")),
                "reasoning-effort" => ExecuteReasoningEffortCompatibility(definition),
                "settings-block" => ExecuteCopilotSettingsBlock(
                    testCase.DeserializeInput<List<CopilotSettingsVariant>>(
                        "settings variants")),
                _ => throw new InvalidDataException(
                    $"Unsupported Copilot operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Exercises Copilot CLI cache path construction.
        /// </summary>
        private string ExecuteCopilotResolverCache(
            MarkdownScenarioCase testCase,
            CopilotScenarioDefinition definition)
        {
            var temporaryRoot = CreateTempDirectory();
            var dataRoot = ResolveCopilotTemporaryPath(
                temporaryRoot,
                definition.DataRootDirectory,
                testCase.Title);
            var root = CopilotResolver.GetCliCacheRoot(dataRoot);
            var directory = CopilotResolver.GetCliCacheDirectory(
                definition.Version,
                definition.Platform,
                dataRoot);
            var binary = CopilotResolver.GetCachedCliPath(
                definition.Version,
                definition.Platform,
                dataRoot);
            var connection = CopilotResolver.CreateRuntimeConnection(binary, ["--log-level", "debug"]);
            var inheritedTelemetryDisabled = connection.Environment["COPILOT_OTEL_ENABLED"] == "false"
                && connection.Environment["OTEL_SDK_DISABLED"] == "true"
                && !connection.Environment.Keys.Any(name =>
                    (name.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase)
                        && name != "OTEL_SDK_DISABLED")
                    || (name.StartsWith("COPILOT_OTEL_", StringComparison.OrdinalIgnoreCase)
                        && name != "COPILOT_OTEL_ENABLED"));
            return $"""
                Root={NormalizeTempPath(dataRoot, root, "<temp>")}
                Directory={NormalizeTempPath(dataRoot, directory, "<temp>")}
                Binary={NormalizeCopilotBinaryPath(binary, dataRoot)}
                RootUnderDataRoot={StorageUtils.IsPathUnderDirectory(root, dataRoot)}
                BinaryUnderDataRoot={StorageUtils.IsPathUnderDirectory(binary, dataRoot)}
                InheritedTelemetryDisabled={inheritedTelemetryDisabled}
                RuntimeArgumentsPreserved={connection.Args.Contains(CopilotResolver.NoAutoUpdateCliArg) && connection.Args.Contains("--log-level") && connection.Args.Contains("debug")}
                RuntimePathPreserved={connection.Environment.TryGetValue("PATH", out var path) && path == Environment.GetEnvironmentVariable("PATH")}
                """;
        }

        /// <summary>
        /// Exercises reusable context packaging, safe artifacts, and conservative capacity checks.
        /// </summary>
        private async Task<string> ExecuteCopilotContextPackageAsync(
            MarkdownScenarioCase testCase,
            ContextPackageInput input)
        {
            var contextDirectory = CreateTempDirectory();
            var inline = ContextPackage.Inline(input.Prompt);
            var complete = ContextPackage.WithCompleteContext(
                prompt: input.Prompt,
                completeContext: input.CompleteContent,
                contextLabel: input.Label,
                contextDirectory: contextDirectory,
                category: input.Category,
                filePrefix: input.FilePrefix,
                mustRead: false,
                attachmentInstruction: input.ReadInstruction);
            var repeated = ContextPackage.WithCompleteContext(
                prompt: input.Prompt,
                completeContext: input.CompleteContent,
                contextLabel: input.Label,
                contextDirectory: contextDirectory,
                category: input.Category,
                filePrefix: input.FilePrefix,
                mustRead: false,
                attachmentInstruction: input.ReadInstruction);
            var artifact = complete.Artifacts.Single();
            var budget = ContextBudget.Create(new ContextMetricsSnapshot {
                PromptTokenLimit = input.PromptTokenLimit,
                CurrentTokens = input.CurrentTokens,
                BufferTokens = input.BufferTokens
            });
            var tracker = ContextMetricsTracker.Create(model: null, models: []);
            tracker.Observe(new CopilotSessionEventRecord {
                Kind = CopilotSessionEventKinds.Session.Health,
                Status = "usage",
                Attributes = new Dictionary<string, object> {
                    ["currentTokens"] = input.OverflowCurrentTokens,
                    ["tokenLimit"] = input.OverflowTokenLimit
                }
            });
            var overflow = tracker.GetLimitExceededException();
            var client = new ScriptedCopilotHost();
            client.OnNextSend(() => Task.CompletedTask);
            await using (var session = await client.CreateOrResumeSessionAsync()) {
                await session.SendAsync(
                    complete.Prompt,
                    attachments: complete.Attachments);
            }
            return $"""
                Inline: attachments={inline.Attachments.Count} artifacts={inline.Artifacts.Count} view={inline.RequiresView}
                Complete: attachments={complete.Attachments.Count} artifacts={complete.Artifacts.Count} view={complete.RequiresView}
                ArtifactPath: {NormalizeTempPath(contextDirectory, artifact.Path, "<temp>")}
                ArtifactExists: {File.Exists(artifact.Path)}
                ArtifactContent: {File.ReadAllText(artifact.Path).Trim()}
                StablePath: {string.Equals(artifact.Path, repeated.Artifacts.Single().Path, StringComparison.Ordinal)}
                PromptReferencesArtifact: {complete.Prompt.Contains(artifact.Path, StringComparison.Ordinal)}
                AvailableTokens: {budget.AvailableTokens}
                SmallFits: {budget.FitsConservatively(input.SmallPrompt)}
                LargeFits: {budget.FitsConservatively(input.LargePrompt)}
                Overflow: {overflow?.CurrentTokens}/{overflow?.TokenLimit}
                ForwardedAttachments: {client.AttachmentRequests.Single().Count}
                """;
        }

        /// <summary>
        /// Resolves one safe authored path beneath a temporary root.
        /// </summary>
        /// <param name="root">The temporary root.</param>
        /// <param name="relativePath">The authored relative path.</param>
        /// <param name="title">The scenario title used for diagnostics.</param>
        /// <returns>The validated path beneath <paramref name="root"/>.</returns>
        private static string ResolveCopilotTemporaryPath(
            string root,
            string relativePath,
            string title)
        {
            var normalized = NormalizeScenarioFilePath(relativePath, title);
            var path = Path.Combine(
                root,
                normalized.Replace('/', Path.DirectorySeparatorChar));
            if (!StorageUtils.IsPathUnderDirectory(path, root)) {
                throw new InvalidDataException(
                    $"Scenario `{title}` path `{relativePath}` escapes its temporary directory.");
            }
            return path;
        }

        /// <summary>
        /// Exercises reasoning effort compatibility.
        /// </summary>
        private static string ExecuteReasoningEffortCompatibility(
            CopilotScenarioDefinition definition)
        {
            var results = new StringBuilder();
            foreach (var item in definition.ReasoningCases) {
                ReasoningEffort? effort = string.IsNullOrWhiteSpace(item.Effort)
                    ? null
                    : Enum.Parse<ReasoningEffort>(item.Effort, ignoreCase: true);
                var compatible = Copilot.GetCompatibleReasoningEffort(
                    item.Model,
                    effort);
                results.AppendLine(
                    $"{item.Label}: {FormatReasoningEffort(compatible)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Parses authored Copilot settings variants.
        /// </summary>
        private string ExecuteCopilotSettingsBlock(
            IReadOnlyList<CopilotSettingsVariant> variants)
        {
            var results = new StringBuilder();
            foreach (var variant in variants) {
                var directory = CreateTempDirectory();
                File.WriteAllText(
                    Path.Combine(directory, Settings.DefaultFileName),
                    variant.Json.GetRawText());
                var settings = new Settings { WorkspaceDirectory = directory };
                settings.Load();
                results.AppendLine($"# {variant.Label}");
                results.AppendLine(SerializeCopilotSettings(settings.Copilot));
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Normalizes the platform-specific Copilot executable name.
        /// </summary>
        private static string NormalizeCopilotBinaryPath(
            string binaryPath,
            string dataRoot)
        {
            var normalized = NormalizeTempPath(dataRoot, binaryPath, "<temp>");
            var fileName = Path.GetFileName(binaryPath);
            return string.IsNullOrWhiteSpace(fileName)
                ? normalized
                : $"{normalized[..^fileName.Length]}<copilot-cli>";
        }

        /// <summary>
        /// Formats optional reasoning effort.
        /// </summary>
        private static string FormatReasoningEffort(ReasoningEffort? effort) =>
            effort?.ToString() ?? "<null>";

        /// <summary>
        /// Serializes one Copilot host settings block.
        /// </summary>
        private static string SerializeCopilotSettings(CopilotHostSettings settings)
        {
            if (settings is null) return "<null>";
            return "{ "
                + $"enableCustomInstructions={settings.EnableCustomInstructions}, "
                + $"instructionDirectories={FormatList(settings.InstructionDirectories)}, "
                + $"skillDirectories={FormatList(settings.SkillDirectories)}, "
                + $"pluginDirectories={FormatList(settings.PluginDirectories)} }}";
        }

        /// <summary>
        /// Authored Copilot scenario definition.
        /// </summary>
        private sealed record CopilotScenarioDefinition
        {
            /// <summary>
            /// Gets the Copilot operation.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets the Copilot CLI cache data-root directory.
            /// </summary>
            public string DataRootDirectory { get; init; }
            /// <summary>
            /// Gets the cached Copilot CLI version.
            /// </summary>
            public string Version { get; init; }
            /// <summary>
            /// Gets the cached Copilot CLI platform.
            /// </summary>
            public string Platform { get; init; }
            /// <summary>
            /// Gets model reasoning compatibility cases.
            /// </summary>
            public List<ReasoningCompatibilityInput> ReasoningCases { get; init; } = [];
        }

        /// <summary>
        /// Authored context package and capacity inputs.
        /// </summary>
        private sealed record ContextPackageInput
        {
            /// <summary>
            /// Gets the original prompt.
            /// </summary>
            public string Prompt { get; init; }
            /// <summary>
            /// Gets the complete source content.
            /// </summary>
            public string CompleteContent { get; init; }
            /// <summary>
            /// Gets the context category.
            /// </summary>
            public string Category { get; init; }
            /// <summary>
            /// Gets the source file prefix.
            /// </summary>
            public string FilePrefix { get; init; }
            /// <summary>
            /// Gets the context label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets the source-reading instruction.
            /// </summary>
            public string ReadInstruction { get; init; }
            /// <summary>
            /// Gets the prompt token limit.
            /// </summary>
            public int PromptTokenLimit { get; init; }
            /// <summary>
            /// Gets the current token count.
            /// </summary>
            public int CurrentTokens { get; init; }
            /// <summary>
            /// Gets the reserved buffer token count.
            /// </summary>
            public int BufferTokens { get; init; }
            /// <summary>
            /// Gets the prompt that fits the available context.
            /// </summary>
            public string SmallPrompt { get; init; }
            /// <summary>
            /// Gets the prompt that exceeds the available context.
            /// </summary>
            public string LargePrompt { get; init; }
            /// <summary>
            /// Gets the current token count used by the overflow case.
            /// </summary>
            public int OverflowCurrentTokens { get; init; }
            /// <summary>
            /// Gets the token limit used by the overflow case.
            /// </summary>
            public int OverflowTokenLimit { get; init; }
        }

        /// <summary>
        /// One authored Copilot settings variant.
        /// </summary>
        private sealed record CopilotSettingsVariant
        {
            /// <summary>
            /// Gets the output label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets serialized settings JSON.
            /// </summary>
            public JsonElement Json { get; init; }
        }

        /// <summary>
        /// One authored model reasoning compatibility case.
        /// </summary>
        /// <param name="Label">The output label.</param>
        /// <param name="Model">The model name.</param>
        /// <param name="Effort">The requested reasoning effort.</param>
        private sealed record ReasoningCompatibilityInput(
            string Label,
            string Model,
            string Effort);
    }
#pragma warning restore GHCP001
}
