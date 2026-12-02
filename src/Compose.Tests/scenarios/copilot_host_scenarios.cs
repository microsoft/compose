////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      copilot_host_scenarios.cs
//
//  Abstract:
//      Authored Copilot host capability scenario execution.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Compose.Agents;
using GitHub.Copilot;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored Copilot host capability scenarios.
    /// </summary>
#pragma warning disable GHCP001
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Exercises host settings, selected capabilities, subagents, and permissions.
        /// </summary>
        private async Task<string> ExecuteCopilotHostCapabilitiesAsync(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<CopilotHostCapabilitiesInput>(
                "host capabilities");
            var permissionRequests =
                testCase.DeserializeInput<List<PermissionRequestMcp>>(
                    "permission requests");
            var results = new StringBuilder();
            foreach (var hostCase in input.HostSettings) {
                AppendAppliedRow(results, hostCase.Label, hostCase.Settings);
            }
            results.AppendLine(
                $"SkillExcludedByDelegationProfile: " +
                $"{Array.Exists(
                    CopilotTools.Profiles.Delegation,
                    tool => tool == CopilotTools.Skill)}");
            var composeTool = CopilotTools.CreateNonDeferred(
                () => input.ComposeToolResult,
                input.ComposeToolName,
                input.ComposeToolDescription);
            results.AppendLine(
                $"ComposeToolDefer: " +
                $"{composeTool.AdditionalProperties[input.ComposeToolDeferProperty]}");
            var executionConfig = new SessionConfig();
            Copilot.ApplyHostSettings(
                executionConfig,
                input.ExecutionHostSettings);
            var capabilities = new CopilotSessionCapabilities {
                AllowedMcpServers = new HashSet<string>(
                    input.AllowedMcpServers,
                    StringComparer.OrdinalIgnoreCase),
                SkillDirectories = input.SelectedSkillDirectories,
                CustomAgents = input.CustomAgents,
                McpServers = new Dictionary<string, GitHub.Copilot.McpServerConfig> {
                    [input.McpServerName] = new GitHub.Copilot.McpHttpServerConfig {
                        Url = input.McpServerUrl
                    }
                }
            };
            Copilot.ApplySessionCapabilities(executionConfig, capabilities);
            results.AppendLine(
                $"SkillsEnabled: {FormatBool(executionConfig.EnableSkills)}");
            results.AppendLine(
                $"SelectedSkillDirectories: " +
                $"{FormatList(executionConfig.SkillDirectories)}");
            results.AppendLine(
                $"SelectedCustomAgents: " +
                $"{string.Join(",", executionConfig.CustomAgents.Select(agent => agent.Name))}");
            results.AppendLine(
                $"SelectedMcpServers: " +
                $"{string.Join(",", executionConfig.McpServers.Keys)}");
            var agentDirectory = CreateTempDirectory();
            var agentPath = Path.Combine(
                agentDirectory,
                NormalizeScenarioFilePath(input.AgentFileName, testCase.Title)
                    .Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(
                agentPath,
                testCase.RequireInput("agent document").Text);
            var subagentInfo = new GitHub.Copilot.Rpc.AgentInfo {
                Id = input.AgentId,
                Name = input.AgentName,
                DisplayName = input.AgentDisplayName,
                Description = input.AgentDescription,
                Path = agentPath,
                Source = GitHub.Copilot.Rpc.AgentInfoSource.Project,
                Tools = input.AgentTools
            };
            var subagentCapability =
                CopilotHostCapabilityDiscovery.CreateAgentCapability(
                    subagentInfo,
                    agentDirectory);
            var subagentDefinition =
                CopilotHostCapabilityDiscovery.CreateSubagentDefinition(
                    subagentInfo,
                    subagentCapability);
            var subagentConfig = subagentDefinition.CreateSessionConfig([
                .. input.SubagentSkills
            ]);
            results.AppendLine(
                $"SubagentConfig: Name={subagentConfig.Name}, " +
                $"Tools={string.Join(",", subagentConfig.Tools ?? [])}, " +
                $"Skills={string.Join(",", subagentConfig.Skills ?? [])}, " +
                $"Prompt={subagentConfig.Prompt}");
            var malformedAgentPath = Path.Combine(
                agentDirectory,
                NormalizeScenarioFilePath(
                        input.MalformedAgentFileName,
                        testCase.Title)
                    .Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(
                malformedAgentPath,
                testCase.RequireInput("malformed agent document").Text);
            var malformedInfo = new GitHub.Copilot.Rpc.AgentInfo {
                Id = input.MalformedAgentId,
                Name = input.MalformedAgentName,
                Path = malformedAgentPath,
                Source = GitHub.Copilot.Rpc.AgentInfoSource.Project
            };
            var malformedCapability =
                CopilotHostCapabilityDiscovery.CreateAgentCapability(
                    malformedInfo,
                    agentDirectory);
            CopilotSubagentDefinition malformedDefinition = null;
            string malformedError = null;
            try {
                malformedDefinition =
                    CopilotHostCapabilityDiscovery.CreateSubagentDefinition(
                        malformedInfo,
                        malformedCapability);
            }
            catch (InvalidDataException exception) {
                malformedError = exception.Message;
            }
            results.AppendLine(
                $"MalformedSubagentDefinition: " +
                $"Configured={malformedDefinition is not null}, " +
                $"Error={malformedError}");
            var permissionHandler = Copilot.CreatePermissionHandler(capabilities);
            var selectedRead = await permissionHandler(
                permissionRequests[0],
                new PermissionInvocation());
            var selectedWrite = await permissionHandler(
                permissionRequests[1],
                new PermissionInvocation());
            var unselectedRead = await permissionHandler(
                permissionRequests[2],
                new PermissionInvocation());
            var defaultMcp = await Copilot.CreatePermissionHandler(null)(
                permissionRequests[3],
                new PermissionInvocation());
            results.AppendLine(
                $"McpPermissions: SelectedRead={selectedRead.Kind}, " +
                $"SelectedWrite={selectedWrite.Kind}, " +
                $"UnselectedRead={unselectedRead.Kind}, Default={defaultMcp.Kind}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends realized SDK settings for one host configuration.
        /// </summary>
        private static void AppendAppliedRow(
            StringBuilder builder,
            string scenario,
            CopilotHostSettings settings)
        {
            var config = new SessionConfig();
            Copilot.ApplyHostSettings(config, settings);
            var resumeConfig = new ResumeSessionConfig();
            Copilot.ApplyHostSettings(resumeConfig, settings);
            builder.AppendLine($"# {scenario}");
            builder.AppendLine(
                $"SessionTelemetryDisabled: {config.EnableSessionTelemetry is false && resumeConfig.EnableSessionTelemetry is false}");
            builder.AppendLine(
                $"SkipCustomInstructions: {FormatBool(config.SkipCustomInstructions)}");
            builder.AppendLine(
                $"EnableOnDemandInstructionDiscovery: " +
                $"{FormatBool(config.EnableOnDemandInstructionDiscovery)}");
            builder.AppendLine(
                $"EnableConfigDiscovery: {FormatBool(config.EnableConfigDiscovery)}");
            builder.AppendLine(
                $"CustomAgentsLocalOnly: {FormatBool(config.CustomAgentsLocalOnly)}");
            builder.AppendLine(
                $"InstructionDirectories: {FormatList(config.InstructionDirectories)}");
            builder.AppendLine(
                $"SkillDirectories: {FormatList(config.SkillDirectories)}");
            builder.AppendLine(
                $"PluginDirectories: {FormatList(config.PluginDirectories)}");
        }

        /// <summary>
        /// Formats one nullable scalar.
        /// </summary>
        private static string FormatBool<T>(T value) =>
            value is null ? "<null>" : value.ToString();

        /// <summary>
        /// Formats one optional string list.
        /// </summary>
        private static string FormatList(IList<string> values) =>
            values is null
                ? "<null>"
                : values.Count == 0
                    ? "[]"
                    : "[" + string.Join(", ", values) + "]";

        /// <summary>
        /// Authored Copilot host capability and configuration inputs.
        /// </summary>
        private sealed record CopilotHostCapabilitiesInput
        {
            /// <summary>
            /// Gets host settings variants to evaluate.
            /// </summary>
            public List<CopilotHostSettingsCase> HostSettings { get; init; } = [];
            /// <summary>
            /// Gets the Compose tool result text.
            /// </summary>
            public string ComposeToolResult { get; init; }
            /// <summary>
            /// Gets the Compose tool name.
            /// </summary>
            public string ComposeToolName { get; init; }
            /// <summary>
            /// Gets the Compose tool description.
            /// </summary>
            public string ComposeToolDescription { get; init; }
            /// <summary>
            /// Gets the property used to defer Compose tool execution.
            /// </summary>
            public string ComposeToolDeferProperty { get; init; }
            /// <summary>
            /// Gets host settings used to create the execution configuration.
            /// </summary>
            public CopilotHostSettings ExecutionHostSettings { get; init; }
            /// <summary>
            /// Gets allowed MCP server names.
            /// </summary>
            public List<string> AllowedMcpServers { get; init; } = [];
            /// <summary>
            /// Gets selected skill directories.
            /// </summary>
            public List<string> SelectedSkillDirectories { get; init; } = [];
            /// <summary>
            /// Gets custom agent configurations.
            /// </summary>
            public List<CustomAgentConfig> CustomAgents { get; init; } = [];
            /// <summary>
            /// Gets the selected MCP server name.
            /// </summary>
            public string McpServerName { get; init; }
            /// <summary>
            /// Gets the selected MCP server URL.
            /// </summary>
            public string McpServerUrl { get; init; }
            /// <summary>
            /// Gets the agent document file name.
            /// </summary>
            public string AgentFileName { get; init; }
            /// <summary>
            /// Gets the agent identifier.
            /// </summary>
            public string AgentId { get; init; }
            /// <summary>
            /// Gets the agent configuration name.
            /// </summary>
            public string AgentName { get; init; }
            /// <summary>
            /// Gets the agent display name.
            /// </summary>
            public string AgentDisplayName { get; init; }
            /// <summary>
            /// Gets the agent description.
            /// </summary>
            public string AgentDescription { get; init; }
            /// <summary>
            /// Gets tools assigned to the agent.
            /// </summary>
            public List<string> AgentTools { get; init; } = [];
            /// <summary>
            /// Gets skills assigned to the subagent.
            /// </summary>
            public List<string> SubagentSkills { get; init; } = [];
            /// <summary>
            /// Gets the malformed agent document file name.
            /// </summary>
            public string MalformedAgentFileName { get; init; }
            /// <summary>
            /// Gets the malformed agent identifier.
            /// </summary>
            public string MalformedAgentId { get; init; }
            /// <summary>
            /// Gets the malformed agent configuration name.
            /// </summary>
            public string MalformedAgentName { get; init; }
        }

        /// <summary>
        /// One labeled Copilot host settings variant.
        /// </summary>
        /// <param name="Label">The output label.</param>
        /// <param name="Settings">The host settings to evaluate.</param>
        private sealed record CopilotHostSettingsCase(
            string Label,
            CopilotHostSettings Settings);
    }
#pragma warning restore GHCP001
}
