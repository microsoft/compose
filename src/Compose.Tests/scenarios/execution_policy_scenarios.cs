////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      execution_policy_scenarios.cs
//
//  Abstract:
//      Authored execution policy scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.CodeAnalysis;
using Compose.Utils;
using GitHub.Copilot;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored execution policy test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one policy scenario definition.
        /// </summary>
        private async Task<string> ExecutePolicyDefinitionAsync(PolicyScenarioDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition, nameof(definition));
            var context = CreateFixture(definition.Fixture);
            var events = new List<AgentPolicyEvent>();
            var policy = CreatePolicy(definition.Policy, context);
            var hooks = PolicyEnforcer.CreateHooks(policy, null, events.Add);
            var results = new StringBuilder();
            foreach (var step in definition.Steps ?? []) {
                var stepHooks = step.Policy is null
                    ? hooks
                    : PolicyEnforcer.CreateHooks(CreatePolicy(step.Policy, context), null, events.Add);
                await ExecuteStepAsync(results, stepHooks, step, context);
            }
            AppendEventObservation(results, definition.ObserveEvents, events);
            return NormalizeOutput(results.ToString().TrimEnd(), context);
        }

        /// <summary>
        /// Creates the requested on-disk fixture and stable path substitutions.
        /// </summary>
        private PolicyScenarioContext CreateFixture(string fixture)
        {
            if (string.IsNullOrWhiteSpace(fixture)
                || string.Equals(fixture, "stable-paths", StringComparison.OrdinalIgnoreCase)) {
                var root = Path.GetPathRoot(Path.GetFullPath("."));
                var stableWorkspace = Path.Combine(root, "workspace", "project");
                var state = Path.Combine(stableWorkspace, ".state");
                return new PolicyScenarioContext(
                    stableWorkspace,
                    Path.Combine(root, "workspace"),
                    state,
                    Path.Combine(state, "targets", "myproj"),
                    Path.Combine(state, "transforms", "context"),
                    Path.Combine(state, "transforms", "scratch", "session-123"),
                    Path.Combine(root, "home", "user", ".compose"),
                    null);
            }
            if (!string.Equals(fixture, "nested-repository", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException($"Unsupported execution policy fixture `{fixture}`.");
            }
            var workspace = CreateTempDirectory();
            Directory.CreateDirectory(Path.Combine(workspace, ".git"));
            var sourceDirectory = Path.Combine(workspace, "src");
            Directory.CreateDirectory(sourceDirectory);
            FileUtils.WriteFile(Path.Combine(sourceDirectory, "root.cs"), "root");
            var nestedDirectory = Path.Combine(sourceDirectory, "vendor");
            Directory.CreateDirectory(nestedDirectory);
            FileUtils.WriteFile(
                Path.Combine(nestedDirectory, ".git"),
                "gitdir: ../.git/modules/vendor");
            FileUtils.WriteFile(Path.Combine(nestedDirectory, "lib.cs"), "nested");
            return new PolicyScenarioContext(
                workspace,
                workspace,
                Path.Combine(workspace, ".state"),
                Path.Combine(workspace, ".state", "targets", "myproj"),
                Path.Combine(workspace, ".state", "transforms", "context"),
                Path.Combine(workspace, ".state", "transforms", "scratch", "session-123"),
                Path.Combine(workspace, ".compose"),
                workspace);
        }

        /// <summary>
        /// Creates a production execution policy from authored values.
        /// </summary>
        private static ExecutionPolicy CreatePolicy(
            PolicyScenarioPolicy definition,
            PolicyScenarioContext context)
        {
            definition ??= new PolicyScenarioPolicy();
            return new ExecutionPolicy {
                WorkspaceBoundary = Expand(definition.WorkspaceBoundary, context),
                RootWorkspaceBoundary = Expand(definition.RootWorkspaceBoundary, context),
                StateDirectory = Expand(definition.StateDirectory, context),
                ContextDirectory = Expand(definition.ContextDirectory, context),
                ScratchDirectory = Expand(definition.ScratchDirectory, context),
                ProtectedDirectories = [.. definition.ProtectedDirectories.Select(path => Expand(path, context))],
                DeniedPaths = [.. definition.DeniedPaths.Select(path => Expand(path, context))],
                Filters = CreateFilters(definition.Filters),
                RootFilters = CreateFilters(definition.RootFilters),
                ReadOnly = definition.ReadOnly,
                AllowGitWrites = definition.AllowGitWrites,
                AllowReadsOutsideBoundary = definition.AllowReadsOutsideBoundary,
                AllowReadsInNestedRepos = definition.AllowReadsInNestedRepos,
                AllowWritesInNestedRepos = definition.AllowWritesInNestedRepos,
                NestedRepoExceptions = definition.NestedRepoExceptions is { Count: > 0 }
                    ? definition.NestedRepoExceptions
                        .Select(path => Expand(path, context))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : null
            };
        }

        /// <summary>
        /// Creates production filter settings from authored values.
        /// </summary>
        private static FilterSettings CreateFilters(PolicyScenarioFilters definition) =>
            definition is null
                ? null
                : new FilterSettings {
                    IncludedPatterns = [.. definition.IncludedPatterns],
                    ExcludedPatterns = [.. definition.ExcludedPatterns],
                    ExcludeNestedRepos = definition.ExcludeNestedRepos,
                    ExcludeTemp = definition.ExcludeTemp
                };

        /// <summary>
        /// Executes one authored pre- or post-hook step.
        /// </summary>
        private static async Task ExecuteStepAsync(
            StringBuilder results,
            SessionHooks hooks,
            PolicyScenarioStep step,
            PolicyScenarioContext context)
        {
            ArgumentNullException.ThrowIfNull(step, nameof(step));
            var toolName = GetToolName(step.Tool);
            switch (step.Hook?.Trim().ToLowerInvariant()) {
                case "pre":
                    var preResult = await hooks.OnPreToolUse(new PreToolUseHookInput {
                        ToolName = toolName,
                        ToolArgs = CreateToolArguments(step, toolName, context)
                    }, null);
                    results.AppendLine(FormatPre(step.Id, preResult));
                    break;
                case "post":
                    var postResult = await hooks.OnPostToolUse(new PostToolUseHookInput {
                        ToolName = toolName,
                        ToolResult = MakeToolResult(string.Join(
                            "\n",
                            (step.ResultLines ?? []).Select(line => Expand(line, context))))
                    }, null);
                    results.AppendLine(FormatPost(step.Id, postResult));
                    break;
                default:
                    throw new InvalidDataException($"Unsupported execution policy hook `{step.Hook}`.");
            }
        }

        /// <summary>
        /// Creates the tool arguments required by one authored step.
        /// </summary>
        private static JsonElement CreateToolArguments(
            PolicyScenarioStep step,
            string toolName,
            PolicyScenarioContext context)
        {
            if (step.MissingArguments) {
                return JsonSerializer.Deserialize<JsonElement>("{}");
            }
            if (string.Equals(toolName, CopilotTools.ApplyPatch, StringComparison.OrdinalIgnoreCase)) {
                return MakeTextArgs(BuildPatch(step.Patches, context));
            }
            if (string.Equals(toolName, CopilotTools.Bash, StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, CopilotTools.PowerShell, StringComparison.OrdinalIgnoreCase)) {
                return MakePolicyCommandArgs(Expand(step.Command, context));
            }
            if (string.Equals(toolName, CopilotTools.WriteBash, StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, CopilotTools.WritePowerShell, StringComparison.OrdinalIgnoreCase)) {
                return JsonSerializer.SerializeToElement(new {
                    input = Expand(step.Input, context)
                });
            }
            return MakePathArgs(Expand(step.Path, context));
        }

        /// <summary>
        /// Builds one apply-patch payload from authored file operations.
        /// </summary>
        private static string BuildPatch(
            IReadOnlyList<PolicyScenarioPatch> patches,
            PolicyScenarioContext context)
        {
            if (patches is not { Count: > 0 }) {
                throw new InvalidDataException("An apply-patch policy step requires patches.");
            }
            var result = new StringBuilder("*** Begin Patch\n");
            foreach (var patch in patches) {
                var path = Expand(patch.Path, context);
                switch (patch.Action?.Trim().ToLowerInvariant()) {
                    case "update":
                        result.AppendLine($"*** Update File: {path}");
                        result.AppendLine("@@");
                        result.AppendLine("-old");
                        result.AppendLine("+new");
                        break;
                    case "add":
                        result.AppendLine($"*** Add File: {path}");
                        result.AppendLine("+new file");
                        break;
                    case "delete":
                        result.AppendLine($"*** Delete File: {path}");
                        break;
                    default:
                        throw new InvalidDataException(
                            $"Unsupported execution policy patch action `{patch.Action}`.");
                }
            }
            result.Append("*** End Patch");
            return result.ToString();
        }

        /// <summary>
        /// Appends requested policy event observations.
        /// </summary>
        private static void AppendEventObservation(
            StringBuilder results,
            string observation,
            IReadOnlyList<AgentPolicyEvent> events)
        {
            switch (observation?.Trim().ToLowerInvariant()) {
                case null:
                case "":
                case "none":
                    return;
                case "details":
                    foreach (var policyEvent in events) {
                        var removedPaths = policyEvent.RemovedPaths?.Count > 0
                            ? $",RemovedPaths={string.Join(",", policyEvent.RemovedPaths.Select(NormalizePolicyEventPath))}"
                            : string.Empty;
                        results.AppendLine(
                            $"Event={policyEvent.Kind},Tool={policyEvent.ToolName},Removed={policyEvent.RemovedCount}," +
                            $"Remaining={policyEvent.RemainingCount}{removedPaths}," +
                            $"HasReason={!string.IsNullOrWhiteSpace(policyEvent.Reason)}");
                    }
                    return;
                case "summary":
                    results.AppendLine($"DeniedEvents={events.Count}");
                    results.AppendLine($"AllDeniedEventsHaveReasons={events.All(policyEvent =>
                        policyEvent.Kind == "agent.policy.denied"
                        && !string.IsNullOrWhiteSpace(policyEvent.Reason))}");
                    return;
                default:
                    throw new InvalidDataException(
                        $"Unsupported execution policy event observation `{observation}`.");
            }
        }

        /// <summary>
        /// Resolves one authored tool alias.
        /// </summary>
        private static string GetToolName(string tool) =>
            tool?.Trim().ToLowerInvariant() switch {
                "apply-patch" => CopilotTools.ApplyPatch,
                "bash" => CopilotTools.Bash,
                "edit" => CopilotTools.Edit,
                "glob" => CopilotTools.Glob,
                "powershell" => CopilotTools.PowerShell,
                "rg" => CopilotTools.Rg,
                "view" => CopilotTools.View,
                "write-bash" => CopilotTools.WriteBash,
                "write-powershell" => CopilotTools.WritePowerShell,
                "other" => "some_other_tool",
                _ => throw new InvalidDataException($"Unsupported execution policy tool `{tool}`.")
            };

        /// <summary>
        /// Expands stable fixture path tokens.
        /// </summary>
        private static string Expand(string value, PolicyScenarioContext context) =>
            value?
                .Replace("<workspace>", context.Workspace, StringComparison.Ordinal)
                .Replace("<root-workspace>", context.RootWorkspace, StringComparison.Ordinal)
                .Replace("<state>", context.StateDirectory, StringComparison.Ordinal)
                .Replace("<target>", context.TargetDirectory, StringComparison.Ordinal)
                .Replace("<context>", context.ContextDirectory, StringComparison.Ordinal)
                .Replace("<scratch>", context.ScratchDirectory, StringComparison.Ordinal)
                .Replace("<protected>", context.ProtectedDirectory, StringComparison.Ordinal);

        /// <summary>
        /// Normalizes fixture-specific output.
        /// </summary>
        private static string NormalizeOutput(string value, PolicyScenarioContext context)
        {
            var normalized = PathUtils.NormalizePathToUnixStyle(value);
            if (!string.IsNullOrWhiteSpace(context.TemporaryWorkspace)) {
                normalized = normalized.Replace(
                    PathUtils.NormalizePathToUnixStyle(context.TemporaryWorkspace),
                    "<workspace>",
                    StringComparison.OrdinalIgnoreCase);
            }
            else {
                normalized = normalized
                    .Replace(
                        PathUtils.NormalizePathToUnixStyle(context.RootWorkspace),
                        "/workspace",
                        PathUtils.PathStringComparison)
                    .Replace(
                        PathUtils.NormalizePathToUnixStyle(context.ProtectedDirectory),
                        "/home/user/.compose",
                        PathUtils.PathStringComparison);
            }
            return normalized;
        }

        /// <summary>
        /// Creates path-based tool arguments.
        /// </summary>
        private static JsonElement MakePathArgs(string path) =>
            JsonSerializer.SerializeToElement(new { path });

        /// <summary>
        /// Creates terminal command arguments.
        /// </summary>
        private static JsonElement MakePolicyCommandArgs(string command) =>
            JsonSerializer.SerializeToElement(new { command });

        /// <summary>
        /// Creates raw tool text arguments.
        /// </summary>
        private static JsonElement MakeTextArgs(string text) =>
            JsonSerializer.SerializeToElement(text);

        /// <summary>
        /// Creates search result arguments.
        /// </summary>
        private static JsonElement MakeToolResult(string textResultForLlm) =>
            JsonSerializer.SerializeToElement(new { textResultForLlm });

        /// <summary>
        /// Normalizes platform-specific policy event paths.
        /// </summary>
        private static string NormalizePolicyEventPath(string path)
        {
            var normalized = PathUtils.NormalizePathToUnixStyle(path);
            var rootLength = normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':'
                ? 2
                : 0;
            const string outsidePrefix = "/other/";
            return normalized.IndexOf(
                outsidePrefix,
                rootLength,
                StringComparison.OrdinalIgnoreCase) == rootLength
                ? "<outside>/" + normalized[(rootLength + outsidePrefix.Length)..]
                : normalized;
        }

        /// <summary>
        /// Formats one pre-hook result.
        /// </summary>
        private static string FormatPre(string label, PreToolUseHookOutput result) =>
            string.Equals(result?.PermissionDecision, "deny", StringComparison.OrdinalIgnoreCase)
                ? $"{label}: DENIED — {result.PermissionDecisionReason}"
                : $"{label}: ALLOWED";

        /// <summary>
        /// Formats one post-hook result.
        /// </summary>
        private static string FormatPost(string label, PostToolUseHookOutput result) =>
            result is null
                ? $"{label}: UNMODIFIED"
                : $"{label}: MODIFIED\n{result.ModifiedResult}";

        /// <summary>
        /// Authored execution policy scenario definition.
        /// </summary>
        private sealed record PolicyScenarioDefinition
        {
            /// <summary>
            /// Gets the fixture kind.
            /// </summary>
            public string Fixture { get; init; } = "stable-paths";
            /// <summary>
            /// Gets the default policy.
            /// </summary>
            public PolicyScenarioPolicy Policy { get; init; }
            /// <summary>
            /// Gets ordered hook steps.
            /// </summary>
            public List<PolicyScenarioStep> Steps { get; init; } = [];
            /// <summary>
            /// Gets optional policy event observation mode.
            /// </summary>
            public string ObserveEvents { get; init; }
        }

        /// <summary>
        /// Authored execution policy values.
        /// </summary>
        private sealed record PolicyScenarioPolicy
        {
            /// <summary>
            /// Gets the project workspace boundary.
            /// </summary>
            public string WorkspaceBoundary { get; init; }
            /// <summary>
            /// Gets the root workspace boundary.
            /// </summary>
            public string RootWorkspaceBoundary { get; init; }
            /// <summary>
            /// Gets the state directory.
            /// </summary>
            public string StateDirectory { get; init; }
            /// <summary>
            /// Gets the read-only transform context directory.
            /// </summary>
            public string ContextDirectory { get; init; }
            /// <summary>
            /// Gets the writable session scratch directory.
            /// </summary>
            public string ScratchDirectory { get; init; }
            /// <summary>
            /// Gets sensitive roots that remain denied outside explicit exceptions.
            /// </summary>
            public IReadOnlyList<string> ProtectedDirectories { get; init; } = [];
            /// <summary>
            /// Gets glob patterns denying both reads and writes.
            /// </summary>
            public IReadOnlyList<string> DeniedPaths { get; init; } = [];
            /// <summary>
            /// Gets project workspace filters.
            /// </summary>
            public PolicyScenarioFilters Filters { get; init; }
            /// <summary>
            /// Gets root workspace filters.
            /// </summary>
            public PolicyScenarioFilters RootFilters { get; init; }
            /// <summary>
            /// Gets whether writes are denied.
            /// </summary>
            public bool ReadOnly { get; init; }
            /// <summary>
            /// Gets whether Git writes are allowed.
            /// </summary>
            public bool AllowGitWrites { get; init; }
            /// <summary>
            /// Gets whether reads outside the project boundary are allowed.
            /// </summary>
            public bool AllowReadsOutsideBoundary { get; init; } = true;
            /// <summary>
            /// Gets whether nested repository reads are allowed.
            /// </summary>
            public bool AllowReadsInNestedRepos { get; init; } = true;
            /// <summary>
            /// Gets whether nested repository writes are allowed.
            /// </summary>
            public bool AllowWritesInNestedRepos { get; init; }
            /// <summary>
            /// Gets nested repository exceptions.
            /// </summary>
            public List<string> NestedRepoExceptions { get; init; } = [];
        }

        /// <summary>
        /// Authored execution policy filter values.
        /// </summary>
        private sealed record PolicyScenarioFilters
        {
            /// <summary>
            /// Gets included path patterns.
            /// </summary>
            public List<string> IncludedPatterns { get; init; } = [];
            /// <summary>
            /// Gets excluded path patterns.
            /// </summary>
            public List<string> ExcludedPatterns { get; init; } = [];
            /// <summary>
            /// Gets whether nested repositories are excluded.
            /// </summary>
            public bool ExcludeNestedRepos { get; init; }
            /// <summary>
            /// Gets whether the temporary directory is excluded.
            /// </summary>
            public bool ExcludeTemp { get; init; }
        }

        /// <summary>
        /// One authored policy hook step.
        /// </summary>
        private sealed record PolicyScenarioStep
        {
            /// <summary>
            /// Gets the stable output label.
            /// </summary>
            public string Id { get; init; }
            /// <summary>
            /// Gets the hook kind.
            /// </summary>
            public string Hook { get; init; } = "pre";
            /// <summary>
            /// Gets the tool alias.
            /// </summary>
            public string Tool { get; init; }
            /// <summary>
            /// Gets an optional path argument.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets an optional command argument.
            /// </summary>
            public string Command { get; init; }
            /// <summary>
            /// Gets optional interactive input.
            /// </summary>
            public string Input { get; init; }
            /// <summary>
            /// Gets whether the tool arguments are omitted.
            /// </summary>
            public bool MissingArguments { get; init; }
            /// <summary>
            /// Gets optional apply-patch operations.
            /// </summary>
            public List<PolicyScenarioPatch> Patches { get; init; } = [];
            /// <summary>
            /// Gets optional post-hook result lines.
            /// </summary>
            public List<string> ResultLines { get; init; } = [];
            /// <summary>
            /// Gets an optional complete policy override.
            /// </summary>
            public PolicyScenarioPolicy Policy { get; init; }
        }

        /// <summary>
        /// One authored apply-patch file operation.
        /// </summary>
        private sealed record PolicyScenarioPatch
        {
            /// <summary>
            /// Gets the patch action.
            /// </summary>
            public string Action { get; init; }
            /// <summary>
            /// Gets the affected file path.
            /// </summary>
            public string Path { get; init; }
        }

        /// <summary>
        /// Stable and temporary paths available to scenario definitions.
        /// </summary>
        /// <param name="Workspace">The active workspace boundary.</param>
        /// <param name="RootWorkspace">The root workspace boundary.</param>
        /// <param name="StateDirectory">The Compose state directory.</param>
        /// <param name="TargetDirectory">The target workspace directory.</param>
        /// <param name="ContextDirectory">The read-only transform context directory.</param>
        /// <param name="ScratchDirectory">The writable session scratch directory.</param>
        /// <param name="ProtectedDirectory">A sensitive protected root.</param>
        /// <param name="TemporaryWorkspace">The optional temporary workspace root.</param>
        private sealed record PolicyScenarioContext(
            string Workspace,
            string RootWorkspace,
            string StateDirectory,
            string TargetDirectory,
            string ContextDirectory,
            string ScratchDirectory,
            string ProtectedDirectory,
            string TemporaryWorkspace);
    }
}
