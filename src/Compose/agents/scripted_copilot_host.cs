////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      scripted_copilot_host.cs
//
//  Abstract:
//      Scripted Copilot host for testing without a real Copilot connection.
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Copilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Agents
{
    /// <summary>
    /// A scripted Copilot host that executes scripted actions during SendAsync calls.
    /// Each call to <see cref="ICopilotSession.SendAsync"/> dequeues and executes the
    /// next scripted action, then returns a successful <see cref="CopilotResponse"/>.
    /// </summary>
    internal sealed class ScriptedCopilotHost : ICopilotSessionHost
    {
        /// <inheritdoc/>
        public IReadOnlyList<string> ProtectedDirectories => [];
        /// <summary>
        /// Scripted actions consumed in send order.
        /// </summary>
        private readonly Queue<Func<IEnumerable<AIFunction>, Task>> actions = new();
        /// <summary>
        /// Workspace diff results consumed in request order.
        /// </summary>
        private readonly Queue<WorkspaceDiffResult> workspaceDiffs = new();
        /// <summary>
        /// Model descriptors returned by the scripted host.
        /// </summary>
        private readonly List<ModelDescriptor> models = [];
        /// <summary>
        /// Workspace metadata returned by scripted sessions.
        /// </summary>
        private CopilotWorkspaceInfo workspaceInfo;

        /// <summary>
        /// Recorded session creation and resume requests observed by the mock client.
        /// </summary>
        public List<SessionRequest> SessionRequests { get; } = [];

        /// <summary>
        /// Context attachments observed for each scripted send.
        /// </summary>
        public List<IReadOnlyList<ContextAttachment>> AttachmentRequests { get; } = [];

        /// <summary>
        /// Represents a session creation or resume request issued to the mock client.
        /// </summary>
        public sealed record SessionRequest(
            string SessionId,
            bool ResumeSession,
            IReadOnlyList<string> AvailableTools);

        /// <summary>
        /// Sets workspace metadata returned by scripted sessions.
        /// </summary>
        public void SetWorkspaceInfo(CopilotWorkspaceInfo info) => workspaceInfo = info;

        /// <summary>
        /// Sets model descriptors returned by <see cref="ListModelsAsync"/>.
        /// </summary>
        public void SetModels(IEnumerable<ModelDescriptor> descriptors)
        {
            models.Clear();
            models.AddRange(descriptors ?? []);
        }

        /// <summary>
        /// Enqueues a scripted action that does not need access to registered tools.
        /// </summary>
        public void OnNextSend(Func<Task> action) => actions.Enqueue(_ => action());

        /// <summary>
        /// Enqueues a scripted action to execute on the next <see cref="ICopilotSession.SendAsync"/> call.
        /// The action receives the tools registered on the session.
        /// </summary>
        public void OnNextSend(Func<IEnumerable<AIFunction>, Task> action) => actions.Enqueue(action);

        /// <summary>
        /// Enqueues a workspace diff result returned by the next diff request.
        /// </summary>
        public void OnNextWorkspaceDiff(WorkspaceDiffResult diff) => workspaceDiffs.Enqueue(diff);

        /// <inheritdoc/>
        public Task<ICopilotSession> CreateOrResumeSessionAsync(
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
            CancellationToken cancellationToken = default)
        {
            SessionRequests.Add(new SessionRequest(
                sessionId,
                resumeSession,
                capabilities?.AvailableTools ?? []));
            _ = capabilities;
            return Task.FromResult<ICopilotSession>(new Session(
                this,
                sessionId,
                capabilities?.AvailableTools?.ToArray(),
                capabilities?.ExcludedTools?.ToArray(),
                tools,
                hooks,
                onInputRequest));
        }

        /// <inheritdoc/>
        public Task DeleteSessionIfExistsAsync(
            string sessionId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc/>
        public Task<List<ModelDescriptor>> ListModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(models.ToList());

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => default;

        /// <summary>
        /// A scripted Copilot session.
        /// </summary>
        public sealed class Session : ICopilotSession
        {
            /// <summary>
            /// Synthetic tool used to represent one scripted send action.
            /// </summary>
            private const string ScriptedActionToolName = "scripted_action";

            /// <summary>
            /// Fallback identifier for scripted sessions without an explicit id.
            /// </summary>
            private const string MockSessionId = "mock-session";

            /// <summary>
            /// Owning scripted host.
            /// </summary>
            private readonly ScriptedCopilotHost client;

            /// <summary>
            /// Hooks configured for the scripted session.
            /// </summary>
            private readonly SessionHooks hooks;

            /// <summary>
            /// Optional explicit session identifier.
            /// </summary>
            private readonly string sessionId;

            /// <summary>
            /// The tools registered with this session, wrapped to fire hooks.
            /// </summary>
            private readonly IEnumerable<AIFunction> tools;

            /// <summary>
            /// Initializes a new instance of the <see cref="Session"/> class.
            /// </summary>
            internal Session(
                ScriptedCopilotHost client,
                string sessionId,
                string[] availableTools,
                string[] excludedTools,
                IEnumerable<AIFunction> tools,
                SessionHooks hooks,
                Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onInputRequest)
            {
                this.client = client;
                this.hooks = hooks;
                this.sessionId = sessionId;
                var sessionTools = BuildSessionTools(availableTools, excludedTools, tools, onInputRequest);
                // Wrap each tool so invocations fire SDK pre/post hooks.
                this.tools = hooks is not null
                    && (hooks.OnPreToolUse is not null
                        || hooks.OnPostToolUse is not null
                        || hooks.OnPostToolUseFailure is not null)
                    && sessionTools.Count > 0
                    ? WrapToolsWithHooks(sessionTools, hooks, sessionId)
                    : sessionTools;
            }

            /// <inheritdoc/>
            public async Task<CopilotResponse> SendAsync(
                string prompt,
                IReadOnlyList<ContextAttachment> attachments = null,
                Action<CopilotSessionEventRecord> onSessionEvent = null,
                CancellationToken cancellationToken = default)
            {
                client.AttachmentRequests.Add(attachments ?? []);
                if (!client.actions.TryDequeue(out var action)) {
                    throw new InvalidOperationException(
                        $"ScriptedCopilotHost: unexpected SendAsync call with no queued action. " +
                        $"Prompt: {prompt[..Math.Min(80, prompt.Length)]}");
                }
                var resolvedSessionId = sessionId ?? MockSessionId;
                if (hooks?.OnPreToolUse is not null) {
                    var preResult = await hooks.OnPreToolUse(new PreToolUseHookInput {
                        SessionId = resolvedSessionId,
                        ToolName = ScriptedActionToolName
                    }, new HookInvocation { SessionId = resolvedSessionId });
                    if (string.Equals(preResult?.PermissionDecision, "deny", StringComparison.OrdinalIgnoreCase)) {
                        return new CopilotResponse {
                            Success = false,
                            ErrorMessage = preResult.PermissionDecisionReason,
                            SessionId = resolvedSessionId
                        };
                    }
                }
                try {
                    await action(tools);
                }
                catch (Exception ex) {
                    if (hooks?.OnPostToolUseFailure is not null) {
                        await hooks.OnPostToolUseFailure(new PostToolUseFailureHookInput {
                            SessionId = resolvedSessionId,
                            ToolName = ScriptedActionToolName,
                            Error = ex.Message
                        }, new HookInvocation { SessionId = resolvedSessionId });
                    }
                    throw;
                }
                if (hooks?.OnPostToolUse is not null) {
                    await hooks.OnPostToolUse(new PostToolUseHookInput {
                        SessionId = resolvedSessionId,
                        ToolName = ScriptedActionToolName,
                        ToolResult = System.Text.Json.JsonSerializer.SerializeToElement("completed")
                    }, new HookInvocation { SessionId = resolvedSessionId });
                }
                return new CopilotResponse {
                    Success = true,
                    Response = "Done",
                    SessionId = resolvedSessionId
                };
            }

            /// <summary>
            /// Wraps tools so each invocation fires the session's SDK pre/post hooks.
            /// </summary>
            private static List<AIFunction> WrapToolsWithHooks(
                IEnumerable<AIFunction> tools,
                SessionHooks hooks,
                string sessionId)
            {
                var wrapped = new List<AIFunction>();
                var resolvedSessionId = sessionId ?? MockSessionId;
                foreach (var tool in tools) {
                    wrapped.Add(AIFunctionFactory.Create(
                        async (AIFunctionArguments args) => {
                            var jsonArgs = System.Text.Json.JsonSerializer.SerializeToElement(
                                args.ToDictionary(kvp => kvp.Key, kvp => kvp.Value));
                            if (hooks.OnPreToolUse is not null) {
                                var preResult = await hooks.OnPreToolUse(new PreToolUseHookInput {
                                    SessionId = resolvedSessionId,
                                    ToolName = tool.Name,
                                    ToolArgs = jsonArgs
                                }, new HookInvocation { SessionId = resolvedSessionId });
                                if (string.Equals(preResult?.PermissionDecision, "deny", StringComparison.OrdinalIgnoreCase)) {
                                    return preResult.PermissionDecisionReason ?? "Tool call denied.";
                                }
                            }
                            object result;
                            try {
                                result = await tool.InvokeAsync(args);
                            }
                            catch (Exception ex) {
                                if (hooks.OnPostToolUseFailure is not null) {
                                    await hooks.OnPostToolUseFailure(new PostToolUseFailureHookInput {
                                        SessionId = resolvedSessionId,
                                        ToolName = tool.Name,
                                        ToolArgs = jsonArgs,
                                        Error = ex.Message
                                    }, new HookInvocation { SessionId = resolvedSessionId });
                                }
                                throw;
                            }
                            if (hooks.OnPostToolUse is not null) {
                                var postResult = await hooks.OnPostToolUse(new PostToolUseHookInput {
                                    SessionId = resolvedSessionId,
                                    ToolName = tool.Name,
                                    ToolArgs = jsonArgs,
                                    ToolResult = System.Text.Json.JsonSerializer.SerializeToElement(result)
                                }, new HookInvocation { SessionId = resolvedSessionId });
                                if (postResult?.ModifiedResult is not null) {
                                    return postResult.ModifiedResult;
                                }
                            }
                            return result;
                        },
                        tool.Name,
                        tool.Description));
                }
                return wrapped;
            }

            /// <summary>
            /// Builds the tool set exposed to the scripted mock session, including synthetic built-ins.
            /// </summary>
            private static List<AIFunction> BuildSessionTools(
                string[] availableTools,
                string[] excludedTools,
                IEnumerable<AIFunction> tools,
                Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onInputRequest)
            {
                var sessionTools = tools?.ToList() ?? [];
                if (onInputRequest is not null
                    && (availableTools is null
                        || availableTools.Contains(CopilotTools.AskUser, StringComparer.Ordinal))
                    && !(excludedTools?.Contains(CopilotTools.AskUser, StringComparer.Ordinal) == true)) {
                    sessionTools.Add(CreateAskUserTool(onInputRequest));
                }
                return sessionTools;
            }

            /// <summary>
            /// Creates a synthetic <c>ask_user</c> tool for tests that exercise interactive agent flows.
            /// </summary>
            private static AIFunction CreateAskUserTool(
                Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onInputRequest)
            {
                return AIFunctionFactory.Create(
                    async (AIFunctionArguments args) => {
                        var values = args.ToDictionary(
                            kvp => kvp.Key,
                            kvp => kvp.Value,
                            StringComparer.OrdinalIgnoreCase);
                        values.TryGetValue("question", out var questionValue);
                        values.TryGetValue("choices", out var choicesValue);
                        values.TryGetValue("allow_freeform", out var allowFreeformValue);
                        var response = await onInputRequest(new UserInputRequest {
                            Question = questionValue?.ToString(),
                            Choices = ParseChoices(choicesValue),
                            AllowFreeform = ParseNullableBool(allowFreeformValue)
                        }, null);
                        return response?.Answer ?? string.Empty;
                    },
                    CopilotTools.AskUser,
                    "Asks the user a question and waits for a response.");
            }

            /// <summary>
            /// Converts tool-call values into a string choice list.
            /// </summary>
            private static List<string> ParseChoices(object value)
            {
                return value switch {
                    null => null,
                    string text => [text],
                    IEnumerable<string> strings => [.. strings],
                    System.Collections.IEnumerable sequence => [.. sequence
                        .Cast<object>()
                        .Select(item => item?.ToString())
                        .Where(item => !string.IsNullOrWhiteSpace(item))],
                    _ => [value.ToString()]
                };
            }

            /// <summary>
            /// Converts a tool-call value into a nullable boolean.
            /// </summary>
            private static bool? ParseNullableBool(object value)
            {
                return value switch {
                    null => null,
                    bool flag => flag,
                    string text when bool.TryParse(text, out var parsed) => parsed,
                    _ => null
                };
            }

            /// <inheritdoc/>
            public Task<IReadOnlyList<SessionEvent>> GetMessagesAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<SessionEvent>>([]);

            /// <inheritdoc/>
            public Task<CopilotWorkspaceInfo> GetWorkspaceAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(client.workspaceInfo is null
                    ? new CopilotWorkspaceInfo { SessionId = sessionId ?? MockSessionId }
                    : client.workspaceInfo with { SessionId = client.workspaceInfo.SessionId ?? sessionId ?? MockSessionId });

            /// <inheritdoc/>
            public Task<WorkspaceDiffResult> DiffWorkspaceAsync(
                WorkspaceDiffMode mode = WorkspaceDiffMode.Unstaged,
                CancellationToken cancellationToken = default)
            {
                if (client.workspaceDiffs.TryDequeue(out var diff)) {
                    return Task.FromResult(diff);
                }
                return Task.FromResult<WorkspaceDiffResult>(null);
            }

            /// <inheritdoc/>
            public Task SetModelAsync(
                string model,
                ReasoningEffort? reasoningEffort = null,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            /// <inheritdoc/>
            public ValueTask DisposeAsync() => default;
        }
    }
}
