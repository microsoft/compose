////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      types.cs
//
//  Abstract:
//      Shared types, interfaces, and tools for Copilot sessions.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Copilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Agents
{
    /// <summary>
    /// Policy controlling whether an <see cref="ICopilotSession"/> should be created fresh or reused.
    /// </summary>
    public enum ChatSessionPolicy
    {
        /// <summary>
        /// Start a new chat session, discarding any prior conversation state.
        /// </summary>
        New,

        /// <summary>
        /// Reuse the current chat session, preserving conversation state.
        /// </summary>
        Reuse
    }

    /// <summary>
    /// Represents a model available to be used by Copilot.
    /// </summary>
    public sealed record ModelDescriptor
    {
        /// <summary>
        /// Copilot model selector that lets the agent harness choose the best available model.
        /// </summary>
        internal const string AutoModelId = "auto";

        /// <summary>
        /// Descriptor for the implicit auto model selection.
        /// </summary>
        internal static ModelDescriptor Auto { get; } = new() {
            Id = AutoModelId,
            DisplayName = "Auto"
        };

        /// <summary>
        /// The model identifier used in API calls.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// The display name for the model.
        /// </summary>
        public string DisplayName { get; init; }

        /// <summary>
        /// The billing multiplier for premium requests.
        /// </summary>
        public double? BillingMultiplier { get; init; }

        /// <summary>
        /// Whether the model accepts an explicit reasoning effort.
        /// </summary>
        public bool SupportsReasoningEffort { get; init; }

        /// <summary>
        /// Supported reasoning effort values advertised by Copilot.
        /// </summary>
        public IReadOnlyList<string> SupportedReasoningEfforts { get; init; } = [];

        /// <summary>
        /// Default reasoning effort advertised by Copilot.
        /// </summary>
        public string DefaultReasoningEffort { get; init; }

        /// <summary>
        /// Maximum prompt/input tokens advertised for the model, when known.
        /// </summary>
        public int? MaxPromptTokens { get; init; }

        /// <summary>
        /// Maximum context window tokens advertised for the model, when known.
        /// </summary>
        public int? MaxContextWindowTokens { get; init; }

        /// <summary>
        /// Converts one reasoning effort to its Copilot model token.
        /// </summary>
        internal static string GetReasoningEffortToken(ReasoningEffort? effort) => effort switch {
            ReasoningEffort.None => "none",
            ReasoningEffort.Low => "low",
            ReasoningEffort.Medium => "medium",
            ReasoningEffort.High => "high",
            ReasoningEffort.ExtraHigh => "xhigh",
            _ => null
        };

        /// <summary>
        /// Returns whether the model id is Copilot's auto selector.
        /// </summary>
        internal static bool IsAutoModelId(string modelId) =>
            string.Equals(modelId, AutoModelId, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns whether the descriptor represents Copilot's auto selector.
        /// </summary>
        internal static bool IsAuto(ModelDescriptor model) => IsAutoModelId(model?.Id);
    }

    /// <summary>
    /// Represents the result of a Copilot turn.
    /// </summary>
    public sealed record CopilotResponse
    {
        /// <summary>
        /// The session ID associated with this operation.
        /// </summary>
        public string SessionId { get; init; }

        /// <summary>
        /// The model id used for this operation, if known.
        /// </summary>
        public string ModelId { get; init; }

        /// <summary>
        /// Indicates whether the operation completed successfully.
        /// </summary>
        public bool Success { get; init; }

        /// <summary>
        /// The response content from the assistant.
        /// </summary>
        public string Response { get; init; }

        /// <summary>
        /// The error message if the operation failed.
        /// </summary>
        public string ErrorMessage { get; init; }
    }

    /// <summary>
    /// Content-safe event record from a Copilot session or its host.
    /// </summary>
    public sealed record CopilotSessionEventRecord
    {
        /// <summary>
        /// Copilot session that emitted this event.
        /// </summary>
        public string SessionId { get; init; }

        /// <summary>
        /// Subagent instance id.
        /// </summary>
        /// <remarks>
        /// Null identifies the root agent or a session-level event.
        /// </remarks>
        public string AgentId { get; init; }

        /// <summary>
        /// Semantic event kind, independent from the SDK class name.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Event severity. Defaults to debug at the transform layer.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Compact status value for the event.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Human-readable summary with no raw prompt/tool/result content.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Optional machine-readable reason, error code, or warning type.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Content-safe event attributes.
        /// </summary>
        public IReadOnlyDictionary<string, object> Attributes { get; init; }

        /// <summary>
        /// Content bodies consumed by the transform artifact writer before persistence.
        /// </summary>
        internal IReadOnlyList<CopilotSessionContentArtifact> ContentArtifacts { get; init; } = [];
    }

    /// <summary>
    /// One transient content body attached to an SDK event before transform persistence.
    /// </summary>
    /// <param name="Role">Semantic content role.</param>
    /// <param name="Content">Raw content written to the content-addressed transform store.</param>
    internal sealed record CopilotSessionContentArtifact(string Role, string Content);

    /// <summary>
    /// Semantic roles for transient Copilot session content.
    /// </summary>
    internal static class CopilotSessionContentRoles
    {
        internal const string AgentInstructions = "agent-instructions";
        internal const string TaskPrompt = "task-prompt";
        internal const string Skill = "skill";
    }

    /// <summary>
    /// Stable semantic kinds emitted by the Copilot SDK adapter.
    /// </summary>
    internal static class CopilotSessionEventKinds
    {
        internal const string Prefix = "agent.";

        /// <summary>
        /// Permission request and completion events.
        /// </summary>
        internal static class Permission
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "permission.";
            internal const string Requested = Prefix + "requested";
            internal const string Completed = Prefix + "completed";
        }

        /// <summary>
        /// Assistant lifecycle and usage events.
        /// </summary>
        internal static class Assistant
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "assistant.";
            internal const string TurnStarted = Prefix + "turn.started";
            internal const string TurnCompleted = Prefix + "turn.completed";
            internal const string TurnRetried = Prefix + "turn.retried";
            internal const string TurnAborted = Prefix + "turn.aborted";
            internal const string Intent = Prefix + "intent";
            internal const string Usage = Prefix + "usage";
            internal const string ServerToolProgress = Prefix + "server.tool.progress";
        }

        /// <summary>
        /// Interactive input events.
        /// </summary>
        internal static class Input
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "input.";
            internal const string UserRequested = Prefix + "user.requested";
            internal const string UserCompleted = Prefix + "user.completed";
            internal const string ElicitationRequested = Prefix + "elicitation.requested";
            internal const string ElicitationCompleted = Prefix + "elicitation.completed";
        }

        /// <summary>
        /// Session environment events.
        /// </summary>
        internal static class Environment
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "environment.";
            internal const string ToolsUpdated = Prefix + "tools.updated";
            internal const string PermissionsChanged = Prefix + "permissions.changed";
            internal const string SkillsLoaded = Prefix + "skills.loaded";
            internal const string ExtensionsLoaded = Prefix + "extensions.loaded";
        }

        /// <summary>
        /// Skill invocation events.
        /// </summary>
        internal static class Skill
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "skill.";
            internal const string Invoked = Prefix + "invoked";
        }

        /// <summary>
        /// Workspace notification events.
        /// </summary>
        internal static class Workspace
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "workspace.";
            internal const string FileChanged = Prefix + "file.changed";
        }

        /// <summary>
        /// SDK hook lifecycle events.
        /// </summary>
        internal static class Hook
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "hook.";
            internal const string Started = Prefix + "started";
            internal const string Progress = Prefix + "progress";
            internal const string Completed = Prefix + "completed";
        }

        /// <summary>
        /// Model-provider events.
        /// </summary>
        internal static class Model
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "model.";
            internal const string Started = Prefix + "started";
            internal const string Changed = Prefix + "changed";
            internal const string Resolved = Prefix + "resolved";
            internal const string Failure = Prefix + "failure";
        }

        /// <summary>
        /// Session health and state events.
        /// </summary>
        internal static class Session
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "session.";
            internal const string Warning = Prefix + "warning";
            /// <summary>
            /// Session or host failures requiring attention.
            /// </summary>
            internal const string Error = Prefix + "error";
            internal const string Info = Prefix + "info";
            internal const string Health = Prefix + "health";
            internal const string SnapshotRewound = Prefix + "snapshot.rewound";
            internal const string UsageCheckpoint = Prefix + "usage.checkpoint";
            internal const string ContextChanged = Prefix + "context.changed";
            internal const string TaskCompleted = Prefix + "task.completed";
        }

        /// <summary>
        /// Subagent routing and lifecycle events.
        /// </summary>
        internal static class Subagent
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "subagent.";
            internal const string Selected = Prefix + "selected";
            internal const string Deselected = Prefix + "deselected";
            internal const string Started = Prefix + "started";
            internal const string Completed = Prefix + "completed";
            internal const string Failed = Prefix + "failed";
        }

        /// <summary>
        /// Tool lifecycle and progress events.
        /// </summary>
        internal static class Tool
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "tool.";
            internal const string Started = Prefix + "started";
            internal const string Completed = Prefix + "completed";
            internal const string Progress = Prefix + "progress";
            internal const string UserRequested = Prefix + "user.requested";
            internal const string SearchActivated = Prefix + "search.activated";

            /// <summary>
            /// Edit tool invocation and evidence events.
            /// </summary>
            internal static class Edit
            {
                internal const string Prefix = Tool.Prefix + "edit.";
                internal const string Started = Prefix + "started";
                internal const string Completed = Prefix + "completed";
                internal const string ParseIssue = Prefix + "parse.issue";
                internal const string File = Prefix + "file";
            }

            /// <summary>
            /// Skill tool invocation events.
            /// </summary>
            internal static class Skill
            {
                internal const string Prefix = Tool.Prefix + "skill.";
                internal const string Started = Prefix + "started";
                internal const string Completed = Prefix + "completed";
            }

            /// <summary>
            /// MCP tool invocation events.
            /// </summary>
            internal static class Mcp
            {
                internal const string Prefix = Tool.Prefix + "mcp.";
                internal const string Started = Prefix + "started";
                internal const string Completed = Prefix + "completed";
            }

            /// <summary>
            /// Subagent launch tool events.
            /// </summary>
            internal static class Subagent
            {
                internal const string Prefix = Tool.Prefix + "subagent.";
                internal const string Started = Prefix + "started";
                internal const string Completed = Prefix + "completed";
            }
        }

        /// <summary>
        /// External MCP events.
        /// </summary>
        internal static class External
        {
            internal const string Prefix = CopilotSessionEventKinds.Prefix + "external.";
            internal const string McpToolCompleted = Prefix + "mcp.tool.completed";
            internal const string McpOauth = Prefix + "mcp.oauth";
            internal const string McpServersLoaded = Prefix + "mcp.servers.loaded";
            internal const string McpServerStatus = Prefix + "mcp.server.status";
        }
    }

    /// <summary>
    /// Workspace diff mode requested from a workspace-diff provider.
    /// </summary>
    public enum WorkspaceDiffMode
    {
        /// <summary>
        /// Return all current git working-tree changes, including staged, unstaged, and untracked files.
        /// </summary>
        Unstaged,

        /// <summary>
        /// Return git changes compared with the repository's default branch.
        /// </summary>
        Branch
    }

    /// <summary>
    /// Copilot session workspace metadata used for evidence capture.
    /// </summary>
    public sealed record CopilotWorkspaceInfo
    {
        /// <summary>
        /// Copilot session id associated with the workspace.
        /// </summary>
        public string SessionId { get; init; }

        /// <summary>
        /// Absolute workspace path, when available.
        /// </summary>
        public string Path { get; init; }

        /// <summary>
        /// Copilot workspace id.
        /// </summary>
        public string WorkspaceId { get; init; }

        /// <summary>
        /// Human-readable workspace name.
        /// </summary>
        public string Name { get; init; }

        /// <summary>
        /// Repository identifier associated with the workspace.
        /// </summary>
        public string Repository { get; init; }

        /// <summary>
        /// Current workspace branch.
        /// </summary>
        public string Branch { get; init; }

        /// <summary>
        /// Current working directory for the session.
        /// </summary>
        public string Cwd { get; init; }

        /// <summary>
        /// Git repository root for the workspace.
        /// </summary>
        public string GitRoot { get; init; }

        /// <summary>
        /// Copilot host type.
        /// </summary>
        public string HostType { get; init; }

        /// <summary>
        /// Copilot client name.
        /// </summary>
        public string ClientName { get; init; }

        /// <summary>
        /// Remote model-context session id, when available.
        /// </summary>
        public string McSessionId { get; init; }

        /// <summary>
        /// Remote task id, when available.
        /// </summary>
        public string McTaskId { get; init; }
    }

    /// <summary>
    /// A single file change returned by a workspace diff.
    /// </summary>
    public sealed record WorkspaceDiffFileChange
    {
        /// <summary>
        /// Path to the changed file relative to the workspace root.
        /// </summary>
        public string Path { get; init; }

        /// <summary>
        /// Previous path for renamed files.
        /// </summary>
        public string OldPath { get; init; }

        /// <summary>
        /// Provider-specific change type value.
        /// </summary>
        public string ChangeType { get; init; }

        /// <summary>
        /// Unified diff content for this file.
        /// </summary>
        public string Diff { get; init; }

        /// <summary>
        /// Whether <see cref="Diff"/> was omitted because the provider's per-file diff limit was exceeded.
        /// </summary>
        /// <remarks>
        /// This does not report files skipped during change capture, such as files excluded by tracking limits.
        /// </remarks>
        public bool IsTruncated { get; init; }
    }

    /// <summary>
    /// Workspace diff result returned by a workspace-diff provider.
    /// </summary>
    public sealed record WorkspaceDiffResult
    {
        /// <summary>
        /// Absolute directory against which relative changed-file paths are resolved, when known.
        /// </summary>
        public string PathRoot { get; init; }

        /// <summary>
        /// Diff mode requested by Compose.
        /// </summary>
        public string RequestedMode { get; init; }

        /// <summary>
        /// Effective diff mode used by the provider.
        /// </summary>
        public string Mode { get; init; }

        /// <summary>
        /// Base branch used for branch diffs.
        /// </summary>
        public string BaseBranch { get; init; }

        /// <summary>
        /// Whether the provider returned a different diff mode because the requested mode was unavailable.
        /// </summary>
        /// <remarks>
        /// Inspect <see cref="Mode"/> for the effective mode and <see cref="UnavailableReason"/> for
        /// provider-specific details.
        /// </remarks>
        public bool IsFallback { get; init; }

        /// <summary>
        /// Provider reason that the requested diff mode could not be produced.
        /// </summary>
        /// <remarks>
        /// The Copilot SDK currently supplies this for unavailable session-mode diffs. Branch and
        /// unstaged requests normally leave it <see langword="null"/>.
        /// </remarks>
        public string UnavailableReason { get; init; }

        /// <summary>
        /// Changed files returned by the provider.
        /// </summary>
        public IReadOnlyList<WorkspaceDiffFileChange> Changes { get; init; } = [];
    }

    /// <summary>
    /// Resolved skills, subagents, and MCP servers allowed during session execution.
    /// </summary>
    public sealed record CopilotSessionCapabilities
    {
        /// <summary>
        /// Empty capability selection with an unrestricted built-in tool surface.
        /// </summary>
        internal static CopilotSessionCapabilities Empty { get; } = new();

        /// <summary>
        /// Optional built-in tool allowlist; null leaves the tool surface unrestricted.
        /// </summary>
        public IReadOnlyList<string> AvailableTools { get; init; }

        /// <summary>
        /// Built-in tools excluded from this execution.
        /// </summary>
        public IReadOnlyList<string> ExcludedTools { get; init; } = [];

        /// <summary>
        /// Exact skill invocation names allowed for this execution.
        /// </summary>
        public IReadOnlySet<string> AllowedSkillInvocations { get; init; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Exact subagent type names allowed for this execution.
        /// </summary>
        public IReadOnlySet<string> AllowedSubagentTypes { get; init; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Exact MCP server names allowed for read-only tool use.
        /// </summary>
        public IReadOnlySet<string> AllowedMcpServers { get; init; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Selected skill directories that must be loaded into the session.
        /// </summary>
        public IReadOnlyList<string> SkillDirectories { get; init; } = [];

        /// <summary>
        /// Selected plugin directories that must be loaded into the session.
        /// </summary>
        public IReadOnlyList<string> PluginDirectories { get; init; } = [];

        /// <summary>
        /// Selected standalone custom agents loaded explicitly into the session.
        /// </summary>
        public IReadOnlyList<GitHub.Copilot.CustomAgentConfig> CustomAgents { get; init; } = [];

        /// <summary>
        /// Selected MCP server configurations loaded explicitly into the session.
        /// </summary>
        public IReadOnlyDictionary<string, GitHub.Copilot.McpServerConfig> McpServers { get; init; } =
            new Dictionary<string, GitHub.Copilot.McpServerConfig>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Copilot-specific host seam used by production runtime and scripted tests.
    /// </summary>
    internal interface ICopilotSessionHost : IAsyncDisposable
    {
        /// <summary>
        /// Sensitive Copilot state roots protected from model tool access.
        /// </summary>
        IReadOnlyList<string> ProtectedDirectories { get; }

        /// <summary>
        /// Creates or resumes an <see cref="ICopilotSession"/>.
        /// </summary>
        /// <param name="sessionId">Optional session identifier to create or resume.</param>
        /// <param name="resumeSession">Whether to resume an existing session.</param>
        /// <param name="systemMessage">Optional system message appended to the session instructions.</param>
        /// <param name="model">Optional model identifier to use.</param>
        /// <param name="reasoningEffort">Optional reasoning effort hint for the model.</param>
        /// <param name="capabilities">Optional session capabilities.</param>
        /// <param name="tools">Optional custom tools exposed to the session.</param>
        /// <param name="hooks">Optional Copilot SDK session hooks.</param>
        /// <param name="onInputRequest">Optional Copilot SDK user-input request handler.</param>
        /// <param name="enableStreaming">Whether response streaming is enabled.</param>
        /// <param name="logger">Optional session logger.</param>
        /// <param name="cancellationToken">Cancellation token for session creation.</param>
        /// <returns>The created or resumed Copilot session.</returns>
        Task<ICopilotSession> CreateOrResumeSessionAsync(
            string sessionId = null,
            bool resumeSession = false,
            string systemMessage = null,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            CopilotSessionCapabilities capabilities = null,
            IEnumerable<AIFunction> tools = null,
            SessionHooks hooks = null,
            Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onInputRequest = null,
            bool enableStreaming = false,
            ILogger logger = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Permanently deletes one persisted Copilot session when it still exists.
        /// </summary>
        Task DeleteSessionIfExistsAsync(
            string sessionId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists the available models.
        /// </summary>
        Task<List<ModelDescriptor>> ListModelsAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Represents a Copilot session.
    /// </summary>
    internal interface ICopilotSession : IAsyncDisposable
    {
        /// <summary>
        /// Sends a prompt to the session.
        /// </summary>
        /// <param name="prompt">Prompt text to send.</param>
        /// <param name="attachments">Optional context files attached to the message.</param>
        /// <param name="onSessionEvent">Optional callback for content-safe SDK session event records.</param>
        /// <param name="cancellationToken">Cancellation token for the send operation.</param>
        Task<CopilotResponse> SendAsync(
            string prompt,
            IReadOnlyList<ContextAttachment> attachments = null,
            Action<CopilotSessionEventRecord> onSessionEvent = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets the persisted conversation events for this session.
        /// </summary>
        Task<IReadOnlyList<SessionEvent>> GetMessagesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets workspace metadata for this session, when available.
        /// </summary>
        Task<CopilotWorkspaceInfo> GetWorkspaceAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Computes a workspace diff for this session.
        /// </summary>
        Task<WorkspaceDiffResult> DiffWorkspaceAsync(
            WorkspaceDiffMode mode = WorkspaceDiffMode.Unstaged,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Changes the model for this session. The new model takes effect for the next prompt.
        /// </summary>
        Task SetModelAsync(
            string model,
            ReasoningEffort? reasoningEffort = null,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Requested cancellation whose session stop could not be confirmed.
    /// </summary>
    internal sealed class CancellationFailedException : OperationCanceledException
    {
        /// <summary>
        /// Preserves the cancellation token and failed stop diagnostic.
        /// </summary>
        internal CancellationFailedException(Exception stopError, CancellationToken cancellationToken)
            : base("Copilot cancellation requested; runtime shutdown must still be confirmed.", stopError, cancellationToken)
        {
        }
    }

    /// <summary>
    /// Low-cardinality semantic families for Copilot tool observability.
    /// </summary>
    internal static class CopilotToolFamilies
    {
        internal const string Edit = "edit";
        internal const string Skill = "skill";
        internal const string Mcp = "mcp";
        internal const string Subagent = "subagent";
        internal const string Shell = "shell";
        internal const string Search = "search";
        internal const string Read = "read";
        internal const string Compose = "compose";
        internal const string Other = "other";
    }

    /// <summary>
    /// Built-in tool names available in the Copilot agent harness.
    /// </summary>
    public static class CopilotTools
    {
        /// <summary>
        /// Runs a Bash command in an interactive Bash session.
        /// </summary>
        /// <remarks>
        /// This is a Unix-only tool.
        /// </remarks>
        public const string Bash = "bash";

        /// <summary>
        /// Reads output from a Bash command.
        /// </summary>
        /// <remarks>
        /// This is a Unix-only tool.
        /// </remarks>
        public const string ReadBash = "read_bash";

        /// <summary>
        /// Sends input to the specified command or Bash session.
        /// </summary>
        /// <remarks>
        /// This is a Unix-only tool.
        /// </remarks>
        public const string WriteBash = "write_bash";

        /// <summary>
        /// Stops a running Bash command.
        /// </summary>
        /// <remarks>
        /// This is a Unix-only tool.
        /// </remarks>
        public const string StopBash = "stop_bash";

        /// <summary>
        /// Lists all active Bash sessions.
        /// </summary>
        /// <remarks>
        /// This is a Unix-only tool.
        /// </remarks>
        public const string ListBash = "list_bash";

        /// <summary>
        /// Runs a PowerShell command in an interactive PowerShell session.
        /// </summary>
        /// <remarks>
        /// This is a Windows-only tool.
        /// </remarks>
        public const string PowerShell = "powershell";

        /// <summary>
        /// Reads output from a PowerShell command.
        /// </summary>
        /// <remarks>
        /// This is a Windows-only tool.
        /// </remarks>
        public const string ReadPowerShell = "read_powershell";

        /// <summary>
        /// Sends input to the specified command or PowerShell session.
        /// </summary>
        /// <remarks>
        /// This is a Windows-only tool.
        /// </remarks>
        public const string WritePowerShell = "write_powershell";

        /// <summary>
        /// Stops a running PowerShell command.
        /// </summary>
        /// <remarks>
        /// This is a Windows-only tool.
        /// </remarks>
        public const string StopPowerShell = "stop_powershell";

        /// <summary>
        /// Lists all active PowerShell sessions.
        /// </summary>
        /// <remarks>
        /// This is a Windows-only tool.
        /// </remarks>
        public const string ListPowerShell = "list_powershell";

        /// <summary>
        /// Returns the platform-appropriate terminal tool.
        /// </summary>
        public static string Terminal => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? PowerShell : Bash;

        /// <summary>
        /// Returns the platform-appropriate terminal read tool.
        /// </summary>
        public static string ReadTerminal => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ReadPowerShell : ReadBash;

        /// <summary>
        /// Returns the platform-appropriate terminal write tool.
        /// </summary>
        public static string WriteTerminal => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? WritePowerShell : WriteBash;

        /// <summary>
        /// Returns the platform-appropriate terminal stop tool.
        /// </summary>
        public static string StopTerminal => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StopPowerShell : StopBash;

        /// <summary>
        /// Returns the platform-appropriate terminal list tool.
        /// </summary>
        public static string ListTerminal => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ListPowerShell : ListBash;

        /// <summary>
        /// Fast file pattern matching using glob patterns.
        /// </summary>
        public const string Glob = "glob";

        /// <summary>
        /// Fast and precise code search using <c>rg</c>.
        /// </summary>
        public const string Rg = "rg";

        /// <summary>
        /// Tool for viewing files and directories.
        /// </summary>
        public const string View = "view";

        /// <summary>
        /// Applies a freeform patch to one or more files.
        /// </summary>
        public const string ApplyPatch = "apply_patch";

        /// <summary>
        /// Tool for making string replacements in files.
        /// </summary>
        public const string Edit = "edit";

        /// <summary>
        /// Asks the user a question and waits for a response.
        /// </summary>
        public const string AskUser = "ask_user";

        /// <summary>
        /// Updates the current intent displayed in the UI.
        /// </summary>
        public const string ReportIntent = "report_intent";

        /// <summary>
        /// Invokes an available skill.
        /// </summary>
        public const string Skill = "skill";

        /// <summary>
        /// Retrieves the status and results of a background agent.
        /// </summary>
        public const string ReadAgent = "read_agent";

        /// <summary>
        /// Sends a follow-up message to a running or idle background agent.
        /// </summary>
        public const string WriteAgent = "write_agent";

        /// <summary>
        /// Lists all background agents and their current status.
        /// </summary>
        public const string ListAgents = "list_agents";

        /// <summary>
        /// Launches specialized sub-agents for specific tasks.
        /// </summary>
        public const string Task = "task";

        /// <summary>
        /// Marks the current task as complete.
        /// </summary>
        public const string TaskComplete = "task_complete";

        /// <summary>
        /// Executes SQL queries against the session SQLite database.
        /// </summary>
        public const string Sql = "sql";

        /// <summary>
        /// Updates the to-do list with new items or changes to existing items.
        /// </summary>
        public const string UpdateTodo = "update_todo";

        /// <summary>
        /// Fetches a URL from the internet.
        /// </summary>
        public const string WebFetch = "web_fetch";

        /// <summary>
        /// Fetches documentation about the Copilot CLI.
        /// </summary>
        public const string FetchDocs = "fetch_copilot_cli_documentation";

        /// <summary>
        /// Pre-built tool allowlists for common agent roles.
        /// </summary>
        public static class Profiles
        {
            /// <summary>
            /// Read-only: view and search the codebase. No writes, no shell.
            /// </summary>
            public static readonly string[] ReadOnly = [Glob, Rg, View, ReportIntent];

            /// <summary>
            /// Read and modify existing files. No create, no shell.
            /// </summary>
            public static readonly string[] ReadWrite = [Glob, Rg, View, ApplyPatch, Edit, ReportIntent];

            /// <summary>
            /// Tools for interacting with the user.
            /// </summary>
            public static readonly string[] Interactive = [AskUser];

            /// <summary>
            /// Full access to terminal commands for complex tasks.
            /// </summary>
            public static readonly string[] TerminalAccess = [
                Terminal, ReadTerminal, WriteTerminal, StopTerminal, ListTerminal
            ];

            /// <summary>
            /// Tools that delegate work to sub-agents.
            /// </summary>
            public static readonly string[] Delegation = [Task, ReadAgent, WriteAgent, ListAgents, TaskComplete];
        }

        /// <summary>
        /// Creates a tool that remains directly available when tool search is active.
        /// </summary>
        internal static AIFunction CreateNonDeferred(
            Delegate method,
            string name,
            string description) =>
            CopilotTool.DefineTool(
                method,
                new CopilotToolOptions { Defer = CopilotToolDefer.Never },
                new AIFunctionFactoryOptions {
                    Name = name,
                    Description = description
                });

        /// <summary>
        /// Returns a new array combining one or more profiles and additional tools.
        /// </summary>
        /// <param name="profilesAndTools">Profiles (string[]) and individual tool names (string) to combine.</param>
        /// <returns>A new array containing all tools from the given profiles and extras.</returns>
        public static string[] With(params object[] profilesAndTools)
        {
            var result = new List<string>();
            foreach (var item in profilesAndTools) {
                if (item is string[] arr) {
                    result.AddRange(arr);
                }
                else if (item is string str) {
                    result.Add(str);
                }
            }
            return [.. result.Distinct()];
        }
    }

    /// <summary>
    /// Normalized file target extracted from a write tool call.
    /// </summary>
    internal readonly record struct ToolWriteTarget(string Path, bool Creates = false, bool Deletes = false);

    /// <summary>
    /// Parses <c>apply_patch</c> payloads into write targets.
    /// </summary>
    internal static class ApplyPatchParser
    {
        /// <summary>
        /// Extracts write targets from <c>apply_patch</c> tool arguments.
        /// </summary>
        public static IReadOnlyList<ToolWriteTarget> TryGetWriteTargets(object toolArgs)
        {
            // Read the raw patch text first so malformed payloads fail closed to an empty target list.
            var patchText = ToolCallParser.TryGetRawToolText(toolArgs);
            if (string.IsNullOrWhiteSpace(patchText)) {
                return [];
            }
            // Walk patch headers and convert them into create/update/delete targets.
            var targets = new List<ToolWriteTarget>();
            string pendingUpdatePath = null;
            using var reader = new StringReader(patchText);
            string line;
            while ((line = reader.ReadLine()) is not null) {
                if (line.StartsWith("*** Update File: ", StringComparison.Ordinal)) {
                    FlushPendingUpdateTarget(targets, ref pendingUpdatePath);
                    pendingUpdatePath = ExtractPath(line, "*** Update File: ");
                    continue;
                }
                if (line.StartsWith("*** Move to: ", StringComparison.Ordinal)) {
                    var destinationPath = ExtractPath(line, "*** Move to: ");
                    if (!string.IsNullOrWhiteSpace(pendingUpdatePath)) {
                        targets.Add(new ToolWriteTarget(pendingUpdatePath, Deletes: true));
                        if (!string.IsNullOrWhiteSpace(destinationPath)) {
                            targets.Add(new ToolWriteTarget(destinationPath, Creates: true));
                        }
                        pendingUpdatePath = null;
                    }
                    continue;
                }
                if (line.StartsWith("*** Add File: ", StringComparison.Ordinal)) {
                    FlushPendingUpdateTarget(targets, ref pendingUpdatePath);
                    var path = ExtractPath(line, "*** Add File: ");
                    if (!string.IsNullOrWhiteSpace(path)) {
                        targets.Add(new ToolWriteTarget(path, Creates: true));
                    }
                    continue;
                }
                if (line.StartsWith("*** Delete File: ", StringComparison.Ordinal)) {
                    FlushPendingUpdateTarget(targets, ref pendingUpdatePath);
                    var path = ExtractPath(line, "*** Delete File: ");
                    if (!string.IsNullOrWhiteSpace(path)) {
                        targets.Add(new ToolWriteTarget(path, Deletes: true));
                    }
                    continue;
                }
                if (line.StartsWith("*** End Patch", StringComparison.Ordinal)) {
                    FlushPendingUpdateTarget(targets, ref pendingUpdatePath);
                    break;
                }
            }
            // Flush any trailing update target once parsing completes.
            FlushPendingUpdateTarget(targets, ref pendingUpdatePath);
            if (targets.Count == 0) {
                return [];
            }
            // Merge repeated targets so combined operations collapse to one effective write target.
            var merged = new Dictionary<string, ToolWriteTarget>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets) {
                if (string.IsNullOrWhiteSpace(target.Path)) {
                    continue;
                }
                var key = target.Path.Trim();
                if (!merged.TryGetValue(key, out var existing)) {
                    merged[key] = target with { Path = key };
                    continue;
                }
                bool creates = existing.Creates || target.Creates;
                bool deletes = existing.Deletes || target.Deletes;
                merged[key] = new ToolWriteTarget(
                    key,
                    Creates: creates && !deletes,
                    Deletes: deletes && !creates);
            }
            return [.. merged.Values];
        }

        /// <summary>
        /// Extracts a file path from a patch header with a known prefix.
        /// </summary>
        private static string ExtractPath(string line, string prefix)
        {
            if (string.IsNullOrEmpty(line) || !line.StartsWith(prefix, StringComparison.Ordinal)) {
                return null;
            }
            var path = line[prefix.Length..].Trim();
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        /// <summary>
        /// Moves a pending update target into the extracted target list and clears it.
        /// </summary>
        private static void FlushPendingUpdateTarget(
            List<ToolWriteTarget> targets, ref string pendingUpdatePath)
        {
            if (!string.IsNullOrWhiteSpace(pendingUpdatePath)) {
                targets.Add(new ToolWriteTarget(pendingUpdatePath));
                pendingUpdatePath = null;
            }
        }
    }

    /// <summary>
    /// Parses generic tool call payloads into structured paths, text, and write targets.
    /// </summary>
    internal static class ToolCallParser
    {
        /// <summary>
        /// Extracts the path argument from tool arguments.
        /// </summary>
        internal static string TryGetPathArg(object toolArgs) => TryGetStringArg(toolArgs, "path");

        /// <summary>
        /// Extracts a shell command argument from tool arguments.
        /// </summary>
        internal static string TryGetCommandArg(object toolArgs) => TryGetStringArg(toolArgs, "command");

        /// <summary>
        /// Extracts the selected skill name from a skill tool invocation.
        /// </summary>
        internal static string TryGetSkillName(object toolArgs) => TryGetStringArg(toolArgs, "skill");

        /// <summary>
        /// Extracts the requested subagent type from a task tool invocation.
        /// </summary>
        internal static string TryGetSubagentType(object toolArgs) => TryGetStringArg(toolArgs, "agent_type");

        /// <summary>
        /// Extracts the requested subagent instance name from a task tool invocation.
        /// </summary>
        internal static string TryGetSubagentName(object toolArgs) => TryGetStringArg(toolArgs, "name");

        /// <summary>
        /// Extracts the requested subagent execution mode from a task tool invocation.
        /// </summary>
        internal static string TryGetSubagentMode(object toolArgs) => TryGetStringArg(toolArgs, "mode");

        /// <summary>
        /// Extracts the requested subagent task description.
        /// </summary>
        internal static string TryGetSubagentDescription(object toolArgs) => TryGetStringArg(toolArgs, "description");

        /// <summary>
        /// Extracts the requested subagent task prompt.
        /// </summary>
        internal static string TryGetSubagentPrompt(object toolArgs) => TryGetStringArg(toolArgs, "prompt");

        /// <summary>
        /// Extracts one named string argument from a tool payload.
        /// </summary>
        internal static string TryGetStringArg(object toolArgs, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(propertyName) || toolArgs is not JsonElement json) {
                return null;
            }
            try {
                if (json.ValueKind is JsonValueKind.String) {
                    var str = json.GetString();
                    if (string.IsNullOrEmpty(str)) {
                        return null;
                    }
                    using var doc = JsonDocument.Parse(str);
                    return TryGetStringProperty(doc.RootElement, propertyName);
                }
                if (json.ValueKind is JsonValueKind.Object) {
                    return TryGetStringProperty(json, propertyName);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) {
            }
            return null;
        }

        /// <summary>
        /// Extracts write targets from tool arguments for tools that modify files.
        /// </summary>
        internal static IReadOnlyList<ToolWriteTarget> TryGetWriteTargets(string toolName, object toolArgs)
        {
            // apply_patch can touch multiple files, so parse its full target list first.
            if (toolName is CopilotTools.ApplyPatch) {
                return ApplyPatchParser.TryGetWriteTargets(toolArgs);
            }
            // Other write tools reduce to a single explicit path target.
            var path = TryGetPathArg(toolArgs);
            if (string.IsNullOrWhiteSpace(path)) {
                return [];
            }
            return toolName switch {
                CopilotTools.Edit => [new(path)],
                _ => Array.Empty<ToolWriteTarget>()
            };
        }

        /// <summary>
        /// Attempts to extract a raw text representation from tool arguments.
        /// </summary>
        internal static string TryGetRawToolText(object toolArgs)
        {
            // Accept raw text payloads directly before falling back to JSON rendering.
            if (toolArgs is string text) {
                return text;
            }
            if (toolArgs is not JsonElement json) {
                return null;
            }
            return json.ValueKind switch {
                JsonValueKind.String => json.GetString(),
                JsonValueKind.Object or JsonValueKind.Array => json.ToString(),
                _ => null
            };
        }

        /// <summary>
        /// Extracts the static directory prefix from a glob-style pattern argument.
        /// Returns null if no meaningful static prefix can be derived.
        /// </summary>
        internal static string TryGetStaticPrefixFromGlobPattern(
            object toolArgs, string normalizedWorkspace, string propertyName = "pattern")
        {
            try {
                // Unwrap the payload until we have an object with the requested pattern property.
                if (toolArgs is not JsonElement json) return null;
                if (json.ValueKind is JsonValueKind.String) {
                    var str = json.GetString();
                    if (string.IsNullOrEmpty(str)) return null;
                    using var doc = JsonDocument.Parse(str);
                    json = doc.RootElement.Clone();
                }
                if (json.ValueKind is not JsonValueKind.Object) return null;
                if (!json.TryGetProperty(propertyName, out var patternProp) ||
                    patternProp.ValueKind is not JsonValueKind.String) {
                    return null;
                }
                // Extract the literal prefix before the first wildcard.
                var pattern = patternProp.GetString();
                if (string.IsNullOrWhiteSpace(pattern)) return null;
                int wildcardIdx = pattern.IndexOfAny(['*', '?', '{', '[']);
                if (wildcardIdx <= 0) return null;
                var staticPrefix = pattern[..wildcardIdx].TrimEnd('/', '\\');
                if (string.IsNullOrWhiteSpace(staticPrefix)) return null;
                // Resolve relative prefixes against the workspace boundary before returning.
                if (!Path.IsPathRooted(staticPrefix) && normalizedWorkspace is not null) {
                    staticPrefix = Path.Combine(normalizedWorkspace, staticPrefix);
                }
                return staticPrefix;
            }
            catch {
                return null;
            }
        }

        /// <summary>
        /// Extracts the <c>textResultForLlm</c> field from a tool result object.
        /// </summary>
        internal static string TryGetTextResultForModel(object toolResult)
        {
            try {
                // Only JsonElement results participate in structured LLM text extraction.
                if (toolResult is not JsonElement json) {
                    return null;
                }
                // Unwrap double-serialized SDK payloads before reading the result field.
                if (json.ValueKind is JsonValueKind.String) {
                    var str = json.GetString();
                    if (string.IsNullOrEmpty(str)) return null;
                    using var doc = JsonDocument.Parse(str);
                    if (doc.RootElement.TryGetProperty("textResultForLlm", out var nested) &&
                        nested.ValueKind is JsonValueKind.String) {
                        return nested.GetString();
                    }
                    return null;
                }
                // Read the direct field from a normal object payload.
                if (json.ValueKind is not JsonValueKind.Object) {
                    return null;
                }
                if (json.TryGetProperty("textResultForLlm", out var prop) &&
                    prop.ValueKind is JsonValueKind.String) {
                    return prop.GetString();
                }
            }
            catch {
                // Best-effort extraction.
            }
            return null;
        }

        /// <summary>
        /// Reads a string property from a JSON object.
        /// </summary>
        private static string TryGetStringProperty(JsonElement json, string propertyName) =>
            json.ValueKind is JsonValueKind.Object
                && json.TryGetProperty(propertyName, out var prop)
                && prop.ValueKind is JsonValueKind.String
                    ? prop.GetString()
                    : null;
    }

}
