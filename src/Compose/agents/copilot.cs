////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      copilot.cs
//
//  Abstract:
//      Client for interacting with the GitHub Copilot agent.
//

using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Storage;
using Compose.Utils;
using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Compose.Agents
{
    /// <summary>
    /// Client for interacting with the GitHub Copilot agent.
    /// </summary>
    public sealed class Copilot : ICopilotSessionHost, IAsyncDisposable
    {
        /// <summary>
        /// The name of the Copilot CLI executable.
        /// </summary>
        public const string CopilotCliName = "copilot";

        /// <summary>
        /// The URL to the GitHub Copilot CLI repository.
        /// </summary>
        public const string CopilotCliUrl = "https://github.com/github/copilot-cli";

        /// <summary>
        /// The Copilot client instance.
        /// </summary>
        private CopilotClient client;

        /// <summary>
        /// The Copilot client options.
        /// </summary>
        private readonly CopilotClientOptions clientOptions;

        /// <summary>
        /// Copilot host settings resolved from <c>.compose.settings.json</c>.
        /// </summary>
        private readonly CopilotHostSettings hostSettings;

        /// <summary>
        /// Sensitive Copilot state roots protected from model tool access.
        /// </summary>
        private readonly IReadOnlyList<string> protectedDirectories;

        /// <summary>
        /// Optional observer invoked after a session is created or resumed.
        /// </summary>
        private readonly Action<string> onSessionCreated;

        /// <summary>
        /// Sink for host lifecycle failures and SDK diagnostics.
        /// </summary>
        private readonly Action<CopilotSessionEventRecord> onSessionEvent;

        /// <summary>
        /// Logger for logging Copilot CLI activities.
        /// </summary>
        private readonly ILogger logger;

        /// <summary>
        /// Maximum wait for one SDK cleanup operation.
        /// </summary>
        private static readonly TimeSpan cleanupTimeout = TimeSpan.FromSeconds(30);

        /// <inheritdoc/>
        IReadOnlyList<string> ICopilotSessionHost.ProtectedDirectories => protectedDirectories;

        /// <summary>
        /// Creates a new instance of the <see cref="Copilot"/> agent.
        /// </summary>
        /// <param name="cliPath">Optional path to the Copilot executable.</param>
        /// <param name="workspaceDir">Optional working directory for the Copilot CLI process.</param>
        /// <param name="hostSettings">Optional Copilot host settings.</param>
        /// <param name="onSessionCreated">Optional observer for durable session registration.</param>
        /// <param name="onSessionEvent">Optional sink for lifecycle failures and SDK warnings/errors.</param>
        /// <param name="logDir">Optional directory for logging Copilot CLI activities.</param>
        /// <param name="logLevel">Optional log level for Copilot CLI logging.</param>
        /// <param name="logger">Optional logger to use for Copilot CLI logging.</param>
        public Copilot(
            string cliPath = null,
            string workspaceDir = null,
            CopilotHostSettings hostSettings = null,
            Action<string> onSessionCreated = null,
            Action<CopilotSessionEventRecord> onSessionEvent = null,
            string logDir = null,
            LogLevel logLevel = LogLevel.Information,
            ILogger logger = null)
        {
            this.logger = logger ?? NullLogger.Instance;
            this.hostSettings = hostSettings;
            this.onSessionCreated = onSessionCreated;
            this.onSessionEvent = onSessionEvent;
            var defaultCopilotDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".copilot");
            protectedDirectories =
                [.. new[] {
                    defaultCopilotDirectory,
                    hostSettings?.ConfigDirectory
                }
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(PathUtils.Normalize)
                .Distinct(PathUtils.PathComparison)];
            // Configure the client CLI arguments.
            var cliArgs = ConfigureCliArgs(logDir);
            var sdkLogger = logLevel <= LogLevel.Debug ? logger : null;
            if (onSessionEvent is not null) {
                sdkLogger = new SdkEventLogger(onSessionEvent, sdkLogger);
            }
            // Create the underlying Copilot client.
            this.clientOptions = new CopilotClientOptions {
                Connection = CopilotResolver.CreateRuntimeConnection(
                    path: string.IsNullOrWhiteSpace(cliPath) ? null : cliPath,
                    args: cliArgs.Count > 0 ? [.. cliArgs] : null),
                WorkingDirectory = string.IsNullOrWhiteSpace(workspaceDir) ? null : workspaceDir,
                Logger = sdkLogger,
                LogLevel = logLevel <= LogLevel.Debug ? CopilotLogLevel.Debug : null
            };
            this.client = new CopilotClient(this.clientOptions);
        }

        /// <summary>
        /// Creates or resumes a Copilot session.
        /// </summary>
        /// <param name="sessionId">The session ID to use.</param>
        /// <param name="resumeSession">Whether to resume an existing session.</param>
        /// <param name="systemMessage">Optional system message to configure the session behavior.</param>
        /// <param name="model">Optional model to use for the session.</param>
        /// <param name="reasoningEffort">Optional reasoning effort to use for the session.</param>
        /// <param name="capabilities">Optional session capabilities.</param>
        /// <param name="tools">Optional custom tools as callbacks that the model can invoke.</param>
        /// <param name="hooks">Optional session hooks for intercepting lifecycle events.</param>
        /// <param name="onInputRequest">Optional handler for input requests from the agent.</param>
        /// <param name="enableStreaming">If true, enables streaming of response chunks.</param>
        /// <param name="logger">Optional logger for session activities.</param>
        /// <param name="cancellationToken">Cancellation token for the operation.</param>
        /// <returns>The created or resumed session handle.</returns>
        async Task<ICopilotSession> ICopilotSessionHost.CreateOrResumeSessionAsync(
            string sessionId,
            bool resumeSession,
            string systemMessage,
            string model,
            ReasoningEffort? reasoningEffort,
            CopilotSessionCapabilities capabilities,
            IEnumerable<AIFunction> tools,
            SessionHooks hooks,
            Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onInputRequest,
            bool enableStreaming,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var toolArray = tools?.ToArray();
            for (int attempt = 0; ; attempt++) {
                try {
                    CopilotSession session;
                    var eventRouter = new Session.SessionEventRouter();
                    var sessionReasoningEffort = GetCompatibleReasoningEffort(model, reasoningEffort);
                    if (resumeSession && !string.IsNullOrWhiteSpace(sessionId)) {
                        this.logger.LogDebug("Resuming Copilot session `{SessionId}`", sessionId);
                        var resumeConfig = ConfigureResumedSession(
                            model: model,
                            reasoningEffort: sessionReasoningEffort,
                            systemMessage: systemMessage,
                            capabilities: capabilities,
                            tools: toolArray,
                            hooks: hooks,
                            onUserInputRequest: onInputRequest,
                            enableStreaming: enableStreaming,
                            hostSettings: this.hostSettings);
                        resumeConfig.OnEvent = eventRouter.Observe;
                        session = await client.ResumeSessionAsync(sessionId, config: resumeConfig, cancellationToken);
                    }
                    else {
                        var sessionConfig = ConfigureNewSession(
                            sessionId: sessionId,
                            model: model,
                            reasoningEffort: sessionReasoningEffort,
                            systemMessage: systemMessage,
                            capabilities: capabilities,
                            tools: toolArray,
                            hooks: hooks,
                            onUserInputRequest: onInputRequest,
                            enableStreaming: enableStreaming,
                            hostSettings: this.hostSettings);
                        sessionConfig.OnEvent = eventRouter.Observe;
                        session = await client.CreateSessionAsync(sessionConfig, cancellationToken);
                    }
                    await RegisterSessionAsync(session, resumeSession);
                    return new Session(session, eventRouter, capabilities?.CustomAgents, onSessionEvent, logger);
                }
                catch (IOException ex) when (attempt == 0 && IsConnectionLoss(ex)) {
                    // Connection lost (e.g., CLI killed by ctrl+c). Recreate and retry once.
                    cancellationToken.ThrowIfCancellationRequested();
                    onSessionEvent?.Invoke(CreateLifecycleEvent(
                        sessionId, "connect", "warning", "connection-lost",
                        "Copilot connection lost; reconnecting before session startup.", ex));
                    await RecreateClientAsync();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    onSessionEvent?.Invoke(CreateLifecycleEvent(
                        sessionId, "start-session", "error", "session-start-failed",
                        "Copilot session startup failed.", ex));
                    throw;
                }
            }
        }

        /// <summary>
        /// Registers a usable SDK session and compensates when durable ownership cannot be recorded.
        /// </summary>
        private async Task RegisterSessionAsync(
            CopilotSession session,
            bool resumed)
        {
            if (onSessionCreated is null) return;
            try {
                onSessionCreated(session.SessionId);
            }
            catch (Exception registrationError) {
                try {
                    if (resumed) {
                        await session.DisposeAsync().AsTask().WaitAsync(cleanupTimeout);
                    }
                    else {
                        using var timeout = new CancellationTokenSource(cleanupTimeout);
                        await client.DeleteSessionAsync(
                            session.SessionId,
                            timeout.Token).WaitAsync(cleanupTimeout);
                    }
                }
                catch (Exception cleanupError) {
                    throw new AggregateException(
                        $"Failed to register Copilot session `{session.SessionId}` and compensate its SDK state.",
                        registrationError,
                        cleanupError);
                }
                throw;
            }
        }

        /// <inheritdoc/>
        async Task ICopilotSessionHost.DeleteSessionIfExistsAsync(
            string sessionId,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId, nameof(sessionId));
            try {
                await client.DeleteSessionAsync(sessionId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (Exception deleteError) {
                GitHub.Copilot.SessionMetadata metadata;
                try {
                    metadata = await client.GetSessionMetadataAsync(
                        sessionId,
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception probeError) {
                    throw new AggregateException(
                        $"Failed to delete Copilot session `{sessionId}` and determine whether it still exists.",
                        deleteError,
                        probeError);
                }
                if (metadata is null) return;
                ExceptionDispatchInfo.Capture(deleteError).Throw();
            }
        }

        /// <summary>
        /// Lists the models available from the Copilot service.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token for the operation.</param>
        /// <returns>A list of available models.</returns>
        public async Task<List<ModelDescriptor>> ListModelsAsync(CancellationToken cancellationToken = default)
        {
            try {
                var models = await client.ListModelsAsync(cancellationToken);
                if (models is { Count: > 0 }) {
                    return [.. models
                        .Select(m => new ModelDescriptor {
                            Id = m.Id,
                            DisplayName = !string.IsNullOrWhiteSpace(m.Name) ? m.Name : m.Id,
                            BillingMultiplier = m.Billing?.Multiplier,
                            SupportsReasoningEffort = m.Capabilities?.Supports?.ReasoningEffort == true,
                            SupportedReasoningEfforts = [.. (m.SupportedReasoningEfforts ?? [])],
                            DefaultReasoningEffort = m.DefaultReasoningEffort,
                            MaxPromptTokens = m.Capabilities?.Limits?.MaxPromptTokens,
                            MaxContextWindowTokens = m.Capabilities?.Limits?.MaxContextWindowTokens > 0
                                ? m.Capabilities.Limits.MaxContextWindowTokens
                                : null
                        })
                        .OrderBy(m => m.DisplayName)];
                }
            }
            catch (Exception ex) {
                throw new InvalidOperationException("Failed to list models from Copilot", ex);
            }
            return [];
        }

        /// <summary>
        /// Returns the reasoning effort that can be sent for the requested model.
        /// </summary>
        /// <param name="model">The requested Copilot model id.</param>
        /// <param name="reasoningEffort">The requested reasoning effort.</param>
        /// <returns>A compatible reasoning effort, or null when the model does not support it.</returns>
        internal static ReasoningEffort? GetCompatibleReasoningEffort(
            string model,
            ReasoningEffort? reasoningEffort)
        {
            if (reasoningEffort is null ||
                string.IsNullOrWhiteSpace(model) ||
                ModelDescriptor.IsAutoModelId(model)) {
                return null;
            }
            return reasoningEffort;
        }

        /// <summary>
        /// Checks whether the Copilot CLI is available on the current system.
        /// </summary>
        /// <param name="timeout">Optional timeout for the check. Null means no timeout.</param>
        /// <returns>True if the Copilot CLI is available, false otherwise.</returns>
        public static Task<bool> IsAvailableAsync(TimeSpan? timeout = null)
        {
            return ProcessUtils.IsCommandAvailableAsync(CopilotCliName, timeout);
        }

        /// <summary>
        /// Configures the Copilot client arguments with the specified options.
        /// </summary>
        private List<string> ConfigureCliArgs(string logDir)
        {
            var args = new List<string>();
            // Add logging flags if specified.
            if (!string.IsNullOrWhiteSpace(logDir)) {
                args.Add("--log-dir");
                args.Add(logDir);
            }
            logger.LogDebug("Configured Copilot agent with args: {Args}", args);
            return args;
        }

        /// <summary>
        /// Applies host settings to an SDK session.
        /// </summary>
        internal static void ApplyHostSettings(
            SessionConfigBase config,
            CopilotHostSettings hostSettings)
        {
            ArgumentNullException.ThrowIfNull(config, nameof(config));
            config.EnableSessionTelemetry = false;
            bool enableCustomInstructions = hostSettings?.EnableCustomInstructions ?? false;
            config.SkipCustomInstructions = !enableCustomInstructions;
            config.EnableOnDemandInstructionDiscovery = enableCustomInstructions;
            config.EnableConfigDiscovery = false;
            config.EnableFileHooks = false;
            config.CustomAgentsLocalOnly = true;
            if (!string.IsNullOrWhiteSpace(hostSettings?.ConfigDirectory)) {
                config.ConfigDirectory = PathUtils.Normalize(hostSettings.ConfigDirectory);
            }
            if (enableCustomInstructions && hostSettings?.InstructionDirectories is { Count: > 0 }) {
                config.InstructionDirectories = [.. StringUtils.NormalizeDistinctValuesInOrder(
                    hostSettings.InstructionDirectories,
                    PathUtils.PathComparison)];
            }
        }

        /// <summary>
        /// Applies execution capabilities to an SDK session.
        /// </summary>
        internal static void ApplySessionCapabilities(
            SessionConfigBase config,
            CopilotSessionCapabilities capabilities)
        {
            ArgumentNullException.ThrowIfNull(config, nameof(config));
            if (capabilities is null) {
                return;
            }
            if (capabilities.AvailableTools is not null) {
                config.AvailableTools = [.. StringUtils.NormalizeDistinctValuesInOrder(
                    capabilities.AvailableTools,
                    StringComparer.Ordinal)];
            }
            if (capabilities.ExcludedTools is { Count: > 0 }) {
                config.ExcludedTools = [.. StringUtils.NormalizeDistinctValuesInOrder(
                    capabilities.ExcludedTools,
                    StringComparer.Ordinal)];
            }
            if (capabilities.SkillDirectories is { Count: > 0 }) {
                config.EnableSkills = true;
                config.SkillDirectories = [.. StringUtils.NormalizeDistinctValuesInOrder(
                    (config.SkillDirectories ?? []).Concat(capabilities.SkillDirectories),
                    PathUtils.PathComparison)];
            }
            if (capabilities.PluginDirectories is { Count: > 0 }) {
                config.PluginDirectories = [.. StringUtils.NormalizeDistinctValuesInOrder(
                    capabilities.PluginDirectories,
                    PathUtils.PathComparison)];
            }
            if (capabilities.CustomAgents is { Count: > 0 }) {
                config.CustomAgents = [.. capabilities.CustomAgents];
            }
            if (capabilities.McpServers is { Count: > 0 }) {
                config.McpServers = capabilities.McpServers.ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value,
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Creates a permission handler that allows only selected read-only MCP servers.
        /// </summary>
#pragma warning disable GHCP001
        internal static Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>>
            CreatePermissionHandler(CopilotSessionCapabilities capabilities)
        {
            return (request, invocation) => {
                if (request is not PermissionRequestMcp mcp) {
                    return PermissionHandler.ApproveAll(request, invocation);
                }
                if (capabilities?.AllowedMcpServers.Contains(mcp.ServerName) != true) {
                    return Task.FromResult(PermissionDecision.Reject(
                        $"MCP server `{mcp.ServerName}` is not allowed for this execution."));
                }
                if (!mcp.ReadOnly) {
                    return Task.FromResult(PermissionDecision.Reject(
                        $"Write-capable MCP tool `{mcp.ServerName}/{mcp.ToolName}` is not allowed for this execution."));
                }
                return Task.FromResult(PermissionDecision.ApproveOnce());
            };
        }
#pragma warning restore GHCP001

        /// <summary>
        /// Configures a new Copilot session with the specified options.
        /// </summary>
        private static SessionConfig ConfigureNewSession(
            string sessionId,
            string model,
            ReasoningEffort? reasoningEffort,
            string systemMessage,
            CopilotSessionCapabilities capabilities,
            IEnumerable<AIFunction> tools,
            SessionHooks hooks,
            Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onUserInputRequest,
            bool enableStreaming,
            CopilotHostSettings hostSettings)
        {
            var config = new SessionConfig {
                Streaming = enableStreaming
            };
            ApplyCommonSessionConfiguration(
                config,
                model,
                reasoningEffort,
                systemMessage,
                capabilities,
                tools,
                hooks,
                onUserInputRequest,
                hostSettings);
            // Set session ID, if specified.
            if (!string.IsNullOrWhiteSpace(sessionId)) {
                config.SessionId = sessionId;
            }
            return config;
        }

        /// <summary>
        /// Configures a resumed Copilot session with the specified options.
        /// </summary>
        private static ResumeSessionConfig ConfigureResumedSession(
            string model,
            ReasoningEffort? reasoningEffort,
            string systemMessage,
            CopilotSessionCapabilities capabilities,
            IEnumerable<AIFunction> tools,
            SessionHooks hooks,
            Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onUserInputRequest,
            bool enableStreaming,
            CopilotHostSettings hostSettings)
        {
            var config = new ResumeSessionConfig {
                Streaming = enableStreaming
            };
            ApplyCommonSessionConfiguration(
                config,
                model,
                reasoningEffort,
                systemMessage,
                capabilities,
                tools,
                hooks,
                onUserInputRequest,
                hostSettings);
            return config;
        }

        /// <summary>
        /// Applies settings shared by new and resumed Copilot sessions.
        /// </summary>
        private static void ApplyCommonSessionConfiguration(
            SessionConfigBase config,
            string model,
            ReasoningEffort? reasoningEffort,
            string systemMessage,
            CopilotSessionCapabilities capabilities,
            IEnumerable<AIFunction> tools,
            SessionHooks hooks,
            Func<UserInputRequest, UserInputInvocation, Task<UserInputResponse>> onUserInputRequest,
            CopilotHostSettings hostSettings)
        {
            ApplyHostSettings(config, hostSettings);
            ApplySessionCapabilities(config, capabilities);
            if (!string.IsNullOrWhiteSpace(model)) {
                config.Model = model;
            }
            var reasoningEffortString = ModelDescriptor.GetReasoningEffortToken(reasoningEffort);
            if (!string.IsNullOrWhiteSpace(reasoningEffortString)) {
                config.ReasoningEffort = reasoningEffortString;
            }
            if (!string.IsNullOrWhiteSpace(systemMessage)) {
                config.SystemMessage = new SystemMessageConfig {
                    Mode = SystemMessageMode.Append,
                    Content = systemMessage
                };
            }
            if (tools is not null) {
                config.Tools = [.. tools];
                if (config.AvailableTools is not null) {
                    config.AvailableTools = [.. StringUtils.NormalizeDistinctValuesInOrder(
                        config.AvailableTools.Concat(
                            config.Tools.Select(tool => tool.Name)),
                        StringComparer.Ordinal)];
                }
            }
            if (hooks is not null) {
                config.Hooks = hooks;
            }
            config.OnPermissionRequest = CreatePermissionHandler(capabilities);
            if (onUserInputRequest is not null) {
                config.OnUserInputRequest = onUserInputRequest;
            }
        }

        /// <summary>
        /// Recreates the Copilot client after a connection loss.
        /// </summary>
        private async Task RecreateClientAsync()
        {
            await DisposeClientAsync(client);
            client = new CopilotClient(clientOptions);
        }

        /// <summary>
        /// Distinguishes wrapped SDK transport loss from ordinary IO errors and server rejections.
        /// </summary>
        private static bool IsConnectionLoss(IOException error) =>
            error.InnerException?.GetType().FullName is "GitHub.Copilot.ConnectionLostException";

        /// <summary>
        /// Emits content-safe SDK warnings/errors while preserving explicitly enabled logging.
        /// </summary>
        /// <param name="onSessionEvent">Sink for SDK diagnostic events.</param>
        /// <param name="inner">Optional explicitly enabled diagnostic logger.</param>
        private sealed class SdkEventLogger(
            Action<CopilotSessionEventRecord> onSessionEvent,
            ILogger inner) : ILogger
        {
            /// <inheritdoc/>
            public IDisposable BeginScope<TState>(TState state) where TState : notnull =>
                inner?.BeginScope(state);

            /// <inheritdoc/>
            public bool IsEnabled(LogLevel logLevel) =>
                logLevel != LogLevel.None
                && (logLevel is LogLevel.Warning or LogLevel.Error or LogLevel.Critical
                    || inner?.IsEnabled(logLevel) == true);

            /// <inheritdoc/>
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.None) return;
                if (logLevel is LogLevel.Warning or LogLevel.Error or LogLevel.Critical) {
                    string sessionId = null;
                    string requestId = null;
                    string agentId = null;
                    // Log formatting and arbitrary state/exception text can contain prompts or credentials.
                    if (state is IEnumerable<KeyValuePair<string, object>> fields) {
                        foreach (var field in fields) {
                            if (field.Value is not string value) continue;
                            if (string.Equals(field.Key, "SessionId", StringComparison.OrdinalIgnoreCase)) {
                                sessionId = value;
                            }
                            else if (string.Equals(field.Key, "RequestId", StringComparison.OrdinalIgnoreCase)) {
                                requestId = value;
                            }
                            else if (string.Equals(field.Key, "AgentId", StringComparison.OrdinalIgnoreCase)) {
                                agentId = value;
                            }
                        }
                    }
                    var severity = logLevel == LogLevel.Warning ? "warning" : "error";
                    onSessionEvent(new CopilotSessionEventRecord {
                        SessionId = sessionId,
                        AgentId = agentId,
                        Kind = severity == "warning"
                            ? CopilotSessionEventKinds.Session.Warning
                            : CopilotSessionEventKinds.Session.Error,
                        Severity = severity,
                        Status = severity,
                        Reason = "sdk-diagnostic",
                        Summary = string.IsNullOrWhiteSpace(eventId.Name)
                            ? $"Copilot SDK reported a {severity}."
                            : $"Copilot SDK reported a {severity}: {eventId.Name}.",
                        Attributes = new Dictionary<string, object> {
                            ["source"] = "copilot-sdk",
                            ["sdkLogLevel"] = logLevel.ToString(),
                            ["sdkEventId"] = eventId.Id,
                            ["sdkEventName"] = eventId.Name,
                            ["requestId"] = requestId,
                            ["exceptionType"] = exception?.GetType().Name,
                            ["remoteErrorCode"] = (exception?.InnerException as RemoteRpcException)?.ErrorCode
                                ?? (exception as RemoteRpcException)?.ErrorCode
                        }
                    });
                }
                if (inner?.IsEnabled(logLevel) == true) {
                    inner.Log(logLevel, eventId, state, exception, formatter);
                }
            }
        }

        /// <summary>
        /// Builds a host lifecycle diagnostic without copying exception messages or payloads.
        /// </summary>
        private static CopilotSessionEventRecord CreateLifecycleEvent(
            string sessionId,
            string operation,
            string severity,
            string reason,
            string summary,
            Exception error) => new() {
                SessionId = sessionId,
                Kind = severity == "error"
                    ? CopilotSessionEventKinds.Session.Error
                    : CopilotSessionEventKinds.Session.Warning,
                Severity = severity,
                Status = severity,
                Reason = reason,
                Summary = summary,
                Attributes = new Dictionary<string, object> {
                    ["operation"] = operation,
                    ["timeoutSeconds"] = operation is "abort" or "detach" or "dispose-client" or "stop-client" or "force-stop-client"
                        ? cleanupTimeout.TotalSeconds : (double?)null,
                    ["exceptionType"] = error.GetType().Name,
                    ["remoteErrorCode"] = (error.InnerException as RemoteRpcException)?.ErrorCode
                        ?? (error as RemoteRpcException)?.ErrorCode
                }
            };

        /// <summary>
        /// Reports a lifecycle failure while retaining errors from diagnostic publication.
        /// </summary>
        private static IOException ReportLifecycleFailure(
            Exception error,
            CopilotSessionEventRecord diagnostic,
            Action<CopilotSessionEventRecord> onSessionEvent)
        {
            try {
                onSessionEvent?.Invoke(diagnostic);
            }
            catch (Exception diagnosticError) {
                error = new AggregateException(error, diagnosticError);
            }
            return new IOException(diagnostic.Summary, error);
        }

        /// <summary>
        /// Confirms owned-runtime shutdown after explicit user cancellation.
        /// </summary>
        internal async Task StopAfterCancellationAsync()
        {
            var safeClient = client ?? throw new InvalidOperationException("The Copilot client is disposed.");
            try {
                await safeClient.StopAsync().WaitAsync(cleanupTimeout);
            }
            catch (Exception gracefulError) {
                await ForceStopClientAsync(safeClient, gracefulError);
            }
        }

        /// <summary>
        /// Escalates explicit cancellation to the SDK-owned runtime, not unrelated processes.
        /// </summary>
        private async Task ForceStopClientAsync(CopilotClient safeClient, Exception gracefulError)
        {
            try {
                await safeClient.ForceStopAsync().WaitAsync(cleanupTimeout);
            }
            catch (Exception forceError) {
                const string summary = "Canceled Copilot runtime shutdown could not be confirmed; partial changes will not be captured.";
                throw ReportLifecycleFailure(
                    new AggregateException(gracefulError, forceError),
                    CreateLifecycleEvent(
                        null, "force-stop-client", "error", "client-stop-unconfirmed", summary, forceError),
                    onSessionEvent);
            }
            onSessionEvent?.Invoke(CreateLifecycleEvent(
                null, "stop-client", "warning", "graceful-stop-unconfirmed",
                "Graceful shutdown could not be confirmed; the SDK forced the canceled client's runtime to stop.", gracefulError));
        }

        /// <summary>
        /// Bounds client disposal and reports incomplete cleanup.
        /// </summary>
        private async Task DisposeClientAsync(CopilotClient safeClient, Func<bool> isCancellationRequested = null)
        {
            try {
                await safeClient.DisposeAsync().AsTask().WaitAsync(cleanupTimeout);
            }
            catch (Exception ex) {
                if (isCancellationRequested is not null) {
                    if (isCancellationRequested()) {
                        await ForceStopClientAsync(safeClient, ex);
                        return;
                    }
                    const string summary = "Copilot runtime shutdown could not be confirmed.";
                    throw ReportLifecycleFailure(
                        ex,
                        CreateLifecycleEvent(
                            null, "dispose-client", "error", "client-stop-unconfirmed", summary, ex),
                        onSessionEvent);
                }
                if (onSessionEvent is null) throw;
                onSessionEvent(CreateLifecycleEvent(
                    null, "dispose-client", "warning", "client-cleanup-incomplete",
                    "Copilot client cleanup could not be confirmed.", ex));
            }
        }

        /// <summary>
        /// Requires confirmed owned-runtime termination before a target can publish its final result.
        /// </summary>
        internal async Task DisposeAfterExecutionAsync(Func<bool> isCancellationRequested)
        {
            ArgumentNullException.ThrowIfNull(isCancellationRequested);
            var safeClient = Interlocked.Exchange(ref client, null);
            if (safeClient is not null) await DisposeClientAsync(safeClient, isCancellationRequested);
        }

        /// <summary>
        /// Disposes the Copilot client and releases resources.
        /// </summary>
        /// <returns>A task representing the asynchronous dispose operation.</returns>
        public async ValueTask DisposeAsync()
        {
            var safeClient = Interlocked.Exchange(ref this.client, null);
            if (safeClient is not null) {
                await DisposeClientAsync(safeClient);
            }
        }

        /// <summary>
        /// Represents a session for interacting with Copilot agents.
        /// </summary>
        private sealed class Session : ICopilotSession
        {
            /// <summary>
            /// The underlying session object.
            /// </summary>
            private CopilotSession session;

            /// <summary>
            /// Session-scoped SDK event router.
            /// </summary>
            private readonly SessionEventRouter eventRouter;

            /// <summary>
            /// Explicit custom agents keyed by exact invocation name.
            /// </summary>
            private readonly IReadOnlyDictionary<string, CustomAgentConfig> customAgents;

            /// <summary>
            /// Prevents reuse after an interrupted or failed send.
            /// </summary>
            private bool failed;

            /// <summary>
            /// Current observer for local session events and cleanup diagnostics.
            /// </summary>
            private Action<CopilotSessionEventRecord> onSessionEvent;

            /// <summary>
            /// Logger for wait diagnostics, if available.
            /// </summary>
            private readonly ILogger logger;

            /// <summary>
            /// Wait tracking and warning deduplication retained across session sends.
            /// </summary>
            private readonly SessionDiagnostics diagnostics = new();

            /// <summary>
            /// Initializes a new instance of the <see cref="Session"/> class.
            /// </summary>
            internal Session(
                CopilotSession session,
                SessionEventRouter eventRouter,
                IEnumerable<CustomAgentConfig> customAgents = null,
                Action<CopilotSessionEventRecord> onSessionEvent = null,
                ILogger logger = null)
            {
                this.session = session;
                this.eventRouter = eventRouter ?? throw new ArgumentNullException(nameof(eventRouter));
                this.customAgents = (customAgents ?? [])
                    .Where(agent => !string.IsNullOrWhiteSpace(agent?.Name))
                    .DistinctBy(agent => agent.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(agent => agent.Name, StringComparer.OrdinalIgnoreCase);
                this.logger = logger ?? NullLogger.Instance;
                this.onSessionEvent = onSessionEvent is null
                    ? null
                    : evt => onSessionEvent(evt with { SessionId = session.SessionId });
            }

            /// <inheritdoc/>
            public async Task<CopilotResponse> SendAsync(
                string prompt,
                IReadOnlyList<ContextAttachment> attachments = null,
                Action<CopilotSessionEventRecord> onSessionEvent = null,
                CancellationToken cancellationToken = default)
            {
                var safeSession = session
                    ?? throw new InvalidOperationException("Cannot send to a disposed Copilot session.");
                if (failed) {
                    throw new InvalidOperationException("Cannot reuse a Copilot session after an interrupted or failed send.");
                }
                cancellationToken.ThrowIfCancellationRequested();
                var callback = onSessionEvent;
                if (callback is not null) {
                    this.onSessionEvent = evt => callback(evt with { SessionId = safeSession.SessionId });
                }
                onSessionEvent = this.onSessionEvent;
                bool sent = false;
                bool stopped = false;
                bool errorReported = false;
                try {
                    // The SDK reports completion and result details through callbacks.
                    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    string modelId = null;
                    string response = null;
                    var hookSubjects = new Dictionary<string, HookSubject>(StringComparer.Ordinal);
                    var toolSubjects = new Dictionary<string, ToolSubject>(StringComparer.Ordinal);
                    var permissionSubjects = new Dictionary<string, ToolSubject>(StringComparer.Ordinal);
                    // Fold the event stream into the send-local result while
                    // diagnostics keep the wait observable.
                    using var _ = eventRouter.Subscribe((evt, isActiveTurn) => {
                        try {
                            bool isRootAgentEvent = string.IsNullOrEmpty(evt.AgentId);
                            switch (evt) {
                        case AssistantMessageEvent msg:
                            if (isActiveTurn && isRootAgentEvent) {
                                response = msg.Data.Content;
                            }
                            break;
                        case AssistantTurnStartEvent turnStart:
                            onSessionEvent?.Invoke(CreateAssistantTurnStartEventRecord(turnStart));
                            break;
                        case AssistantTurnRetryEvent turnRetry:
                            onSessionEvent?.Invoke(CreateAssistantTurnRetryEventRecord(turnRetry));
                            break;
                        case AssistantTurnEndEvent turnEnd:
                            onSessionEvent?.Invoke(CreateAssistantTurnEndEventRecord(turnEnd));
                            break;
                        case AssistantIntentEvent intent:
                            onSessionEvent?.Invoke(CreateAssistantIntentEventRecord(intent));
                            break;
                        case AssistantServerToolProgressEvent serverToolProgress:
                            onSessionEvent?.Invoke(CreateAssistantServerToolProgressEventRecord(serverToolProgress));
                            break;
                        case AssistantUsageEvent usage:
                            if (isRootAgentEvent) {
                                UpdateModel(ref modelId, usage.Data.Model);
                            }
                            onSessionEvent?.Invoke(CreateAssistantUsageEventRecord(usage));
                            break;
                        case ToolExecutionStartEvent toolStarted:
                            var toolSubject = CreateToolSubject(
                                toolStarted.Data.ToolCallId,
                                toolStarted.Data.ToolName,
                                toolStarted.Data.Arguments,
                                toolStarted.Data.McpServerName,
                                toolStarted.Data.McpToolName);
                            RememberToolSubject(toolSubjects, toolSubject);
                            if (isActiveTurn) {
                                diagnostics.TrackToolStarted(
                                    toolStarted.Data.ToolCallId,
                                    toolStarted.Data.ToolName,
                                    toolSubject.ToolFamily,
                                    toolStarted.AgentId,
                                    toolSubject.ToolFamily != CopilotToolFamilies.Mcp
                                        && (toolStarted.Data.ShellToolInfo is not null
                                            || toolStarted.Data.ToolName is CopilotTools.Bash
                                                or CopilotTools.PowerShell or "local_shell"));
                            }
                            onSessionEvent?.Invoke(CreateToolStartedEventRecord(
                                toolStarted,
                                toolSubject,
                                customAgents));
                            break;
                        case ToolExecutionProgressEvent toolProgress:
                            onSessionEvent?.Invoke(CreateToolProgressEventRecord(toolProgress, toolSubjects));
                            break;
                        case ToolExecutionPartialResultEvent toolPartial:
                            onSessionEvent?.Invoke(CreateToolPartialResultEventRecord(toolPartial, toolSubjects));
                            break;
                        case ToolUserRequestedEvent toolUserRequested:
                            onSessionEvent?.Invoke(CreateToolUserRequestedEventRecord(toolUserRequested));
                            break;
                        case ToolSearchActivatedEvent toolSearchActivated:
                            onSessionEvent?.Invoke(CreateToolSearchActivatedEventRecord(toolSearchActivated));
                            break;
                        case ToolExecutionCompleteEvent toolCompleted:
                            if (isActiveTurn) {
                                diagnostics.TrackToolCompleted(toolCompleted.Data.ToolCallId);
                            }
                            var completedSubject = FindToolSubject(
                                toolSubjects,
                                toolCompleted.Data.ToolCallId);
                            onSessionEvent?.Invoke(CreateToolCompletedEventRecord(
                                toolCompleted,
                                completedSubject));
                            break;
                        case PermissionRequestedEvent permissionRequested:
                            onSessionEvent?.Invoke(CreatePermissionRequestedEventRecord(
                                permissionRequested,
                                permissionSubjects,
                                toolSubjects));
                            break;
                        case PermissionCompletedEvent permissionCompleted:
                            onSessionEvent?.Invoke(CreatePermissionCompletedEventRecord(
                                permissionCompleted,
                                permissionSubjects,
                                toolSubjects));
                            break;
                        case UserInputRequestedEvent userInputRequested:
                            onSessionEvent?.Invoke(CreateUserInputRequestedEventRecord(userInputRequested));
                            break;
                        case UserInputCompletedEvent userInputCompleted:
                            onSessionEvent?.Invoke(CreateUserInputCompletedEventRecord(userInputCompleted));
                            break;
                        case ElicitationRequestedEvent elicitationRequested:
                            onSessionEvent?.Invoke(CreateElicitationRequestedEventRecord(elicitationRequested));
                            break;
                        case ElicitationCompletedEvent elicitationCompleted:
                            onSessionEvent?.Invoke(CreateElicitationCompletedEventRecord(elicitationCompleted));
                            break;
                        case HookStartEvent hookStart:
                            onSessionEvent?.Invoke(CreateHookStartEventRecord(hookStart, hookSubjects));
                            break;
                        case HookProgressEvent hookProgress:
                            onSessionEvent?.Invoke(CreateHookProgressEventRecord(hookProgress));
                            break;
                        case HookEndEvent hookEnd:
                            onSessionEvent?.Invoke(CreateHookEndEventRecord(hookEnd, hookSubjects));
                            break;
                        case ModelCallStartEvent modelStarted:
                            onSessionEvent?.Invoke(CreateModelStartedEventRecord(modelStarted));
                            break;
                        case ModelCallFailureEvent modelFailure:
                            onSessionEvent?.Invoke(CreateModelFailureEventRecord(modelFailure));
                            break;
                        case AbortEvent aborted:
                            onSessionEvent?.Invoke(CreateAssistantTurnAbortedEventRecord(aborted));
                            break;
                        case SessionWarningEvent warning:
                            onSessionEvent?.Invoke(CreateSessionWarningEventRecord(warning));
                            break;
                        case SessionInfoEvent info:
                            onSessionEvent?.Invoke(CreateSessionInfoEventRecord(info));
                            break;
                        case SessionUsageInfoEvent usageInfo:
                            onSessionEvent?.Invoke(CreateSessionUsageEventRecord(usageInfo));
                            if (isActiveTurn
                                && isRootAgentEvent
                                && usageInfo.Data.TokenLimit > 0
                                && usageInfo.Data.CurrentTokens > usageInfo.Data.TokenLimit) {
                                completion.TrySetException(new ContextLimitExceededException(
                                    checked((int)usageInfo.Data.CurrentTokens),
                                    checked((int)usageInfo.Data.TokenLimit)));
                            }
                            break;
                        case SessionCompactionStartEvent compactionStart:
                            onSessionEvent?.Invoke(CreateSessionCompactionStartEventRecord(compactionStart));
                            break;
                        case SessionCompactionCompleteEvent compactionComplete:
                            onSessionEvent?.Invoke(CreateSessionCompactionCompleteEventRecord(compactionComplete));
                            break;
                        case SessionTruncationEvent truncation:
                            onSessionEvent?.Invoke(CreateSessionTruncationEventRecord(truncation));
                            break;
                        case SessionSnapshotRewindEvent snapshotRewind:
                            onSessionEvent?.Invoke(CreateSessionSnapshotRewindEventRecord(snapshotRewind));
                            break;
                        case SessionUsageCheckpointEvent usageCheckpoint:
                            onSessionEvent?.Invoke(CreateSessionUsageCheckpointEventRecord(usageCheckpoint));
                            break;
                        case SessionContextChangedEvent contextChanged:
                            onSessionEvent?.Invoke(CreateSessionContextChangedEventRecord(contextChanged));
                            break;
                        case SessionTaskCompleteEvent taskCompleted:
                            onSessionEvent?.Invoke(CreateSessionTaskCompletedEventRecord(taskCompleted));
                            break;
                        case SubagentSelectedEvent subagentSelected:
                            onSessionEvent?.Invoke(CreateSubagentSelectedEventRecord(subagentSelected));
                            break;
                        case SubagentDeselectedEvent subagentDeselected:
                            onSessionEvent?.Invoke(CreateSubagentDeselectedEventRecord(subagentDeselected));
                            break;
                        case SubagentStartedEvent subagentStarted:
                            onSessionEvent?.Invoke(CreateSubagentStartedEventRecord(
                                subagentStarted,
                                FindToolSubject(toolSubjects, subagentStarted.Data.ToolCallId),
                                customAgents));
                            break;
                        case SubagentCompletedEvent subagentCompleted:
                            onSessionEvent?.Invoke(CreateSubagentCompletedEventRecord(subagentCompleted));
                            break;
                        case SubagentFailedEvent subagentFailed:
                            onSessionEvent?.Invoke(CreateSubagentFailedEventRecord(subagentFailed));
                            break;
                        case McpAppToolCallCompleteEvent mcpToolCompleted:
                            onSessionEvent?.Invoke(CreateMcpToolCompletedEventRecord(mcpToolCompleted));
                            break;
                        case McpOauthRequiredEvent mcpOauthRequired:
                            onSessionEvent?.Invoke(CreateMcpOauthRequiredEventRecord(mcpOauthRequired));
                            break;
                        case McpOauthCompletedEvent mcpOauthCompleted:
                            onSessionEvent?.Invoke(CreateMcpOauthCompletedEventRecord(mcpOauthCompleted));
                            break;
                        case SessionMcpServersLoadedEvent mcpServersLoaded:
                            onSessionEvent?.Invoke(CreateMcpServersLoadedEventRecord(mcpServersLoaded));
                            break;
                        case SessionMcpServerStatusChangedEvent mcpServerStatus:
                            onSessionEvent?.Invoke(CreateMcpServerStatusEventRecord(mcpServerStatus));
                            break;
                        case SessionToolsUpdatedEvent toolsUpdated:
                            onSessionEvent?.Invoke(CreateSessionToolsUpdatedEventRecord(toolsUpdated));
                            break;
                        case SessionBackgroundTasksChangedEvent:
                            diagnostics.TrackBackgroundTasksChanged();
                            break;
#pragma warning disable GHCP001
                        case SessionPermissionsChangedEvent permissionsChanged:
                            onSessionEvent?.Invoke(CreateSessionPermissionsChangedEventRecord(permissionsChanged));
                            break;
#pragma warning restore GHCP001
                        case SessionSkillsLoadedEvent skillsLoaded:
                            onSessionEvent?.Invoke(CreateSessionSkillsLoadedEventRecord(skillsLoaded));
                            break;
                        case SkillInvokedEvent skillInvoked:
                            onSessionEvent?.Invoke(CreateSkillInvokedEventRecord(skillInvoked));
                            break;
                        case SessionExtensionsLoadedEvent extensionsLoaded:
                            onSessionEvent?.Invoke(CreateSessionExtensionsLoadedEventRecord(extensionsLoaded));
                            break;
                        case SessionWorkspaceFileChangedEvent workspaceFileChanged:
                            onSessionEvent?.Invoke(CreateWorkspaceFileChangedEventRecord(workspaceFileChanged));
                            break;
                        case SessionStartEvent sessionStart:
                            UpdateModel(ref modelId, sessionStart.Data.SelectedModel);
                            break;
                        case SessionResumeEvent sessionResume:
                            UpdateModel(ref modelId, sessionResume.Data.SelectedModel);
                            break;
                        case SessionModelChangeEvent modelChange:
                            UpdateModel(ref modelId, modelChange.Data.NewModel);
                            onSessionEvent?.Invoke(CreateModelChangedEventRecord(modelChange));
                            break;
#pragma warning disable GHCP001
                        case SessionAutoModeResolvedEvent autoModeResolved:
                            onSessionEvent?.Invoke(CreateModelResolvedEventRecord(autoModeResolved));
                            break;
#pragma warning restore GHCP001
                        case SessionErrorEvent err:
                            onSessionEvent?.Invoke(CreateSessionErrorEventRecord(err));
                            if (isActiveTurn && isRootAgentEvent) {
                                errorReported = true;
                                completion.TrySetException(new InvalidOperationException(
                                    $"Copilot session failed: {err.Data.Message}"));
                            }
                            break;
                        case SessionIdleEvent idle:
                            if (isActiveTurn && isRootAgentEvent
                                && (idle.Data.Aborted == true || idle.Data.Mode != SessionMode.Autopilot)) {
                                stopped = true;
                                if (idle.Data.Aborted == true) {
                                    if (cancellationToken.IsCancellationRequested) {
                                        completion.TrySetCanceled(cancellationToken);
                                    }
                                    else {
                                        completion.TrySetException(new IOException(
                                            "Copilot operation was aborted before completion."));
                                    }
                                }
                                else {
                                    completion.TrySetResult();
                                }
                            }
                            break;
                        case SessionShutdownEvent:
                            if (isActiveTurn && isRootAgentEvent) {
                                stopped = true;
                                completion.TrySetException(new IOException(
                                    "Copilot runtime shut down before the operation completed."));
                            }
                            break;
                            }
                        }
                        catch (Exception ex) {
                            completion.TrySetException(ex);
                        }
                    });
                    // Send the prompt to the session.
                    eventRouter.Activate();
                    sent = true;
                    await safeSession.SendAsync(new MessageOptions {
                        Prompt = prompt,
                        Attachments = attachments?
                            .Where(attachment => attachment is not null
                                && !string.IsNullOrWhiteSpace(attachment.Path))
                            .Select(attachment => (Attachment)new AttachmentFile {
                                Path = attachment.Path,
                                DisplayName = attachment.DisplayName
                            })
                            .ToList()
                    }, cancellationToken);
                    // Session completion is signaled by a terminal lifecycle event,
                    // not by SendAsync returning.
                    await diagnostics.WaitForIdleAsync(
                        completion.Task,
                        safeSession.SessionId,
#pragma warning disable GHCP001
                        token => safeSession.Rpc.Tasks.ListAsync(token),
#pragma warning restore GHCP001
                        onSessionEvent,
                        logger,
                        cancellationToken);
                    return new CopilotResponse {
                        SessionId = safeSession.SessionId,
                        ModelId = modelId,
                        Success = true,
                        Response = response
                    };
                }
                catch (Exception ex) {
                    failed = true;
                    var cancelled = ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
                    if (sent && !stopped) {
                        try {
                            await AbortAsync(safeSession);
                        }
                        catch (IOException abortError) {
                            if (cancelled) throw new CancellationFailedException(abortError, cancellationToken);
                            throw new IOException(abortError.Message, new AggregateException(ex, abortError));
                        }
                    }
                    if (!errorReported && !cancelled) {
                        onSessionEvent?.Invoke(CreateLifecycleEvent(
                            safeSession.SessionId, "send", "error", "send-failed",
                            "Copilot operation failed.", ex));
                    }
                    if (cancelled || ex is ContextLimitExceededException) throw;
                    return new CopilotResponse {
                        SessionId = safeSession.SessionId,
                        Success = false,
                        ErrorMessage = ex.Message
                    };
                }
            }

            /// <summary>
            /// Awaits bounded abort confirmation before the failed session can be detached.
            /// </summary>
            private async Task AbortAsync(CopilotSession safeSession)
            {
                using var timeout = new CancellationTokenSource(cleanupTimeout);
                try {
                    await safeSession.AbortAsync(timeout.Token).WaitAsync(cleanupTimeout);
                }
                catch (Exception ex) {
                    const string message = "Copilot abort could not be confirmed; remote work may still be running.";
                    throw ReportLifecycleFailure(
                        ex,
                        CreateLifecycleEvent(
                            safeSession.SessionId, "abort", "error", "abort-unconfirmed", message, ex),
                        onSessionEvent);
                }
            }

            /// <inheritdoc/>
            public async Task<IReadOnlyList<SessionEvent>> GetMessagesAsync(CancellationToken cancellationToken = default)
            {
                var safeSession = session
                    ?? throw new InvalidOperationException("Cannot read messages from a disposed Copilot session.");
                return await safeSession.GetEventsAsync(cancellationToken);
            }

            /// <inheritdoc/>
            public async Task<CopilotWorkspaceInfo> GetWorkspaceAsync(CancellationToken cancellationToken = default)
            {
                var safeSession = session
                    ?? throw new InvalidOperationException("Cannot read workspace metadata from a disposed Copilot session.");
                var result = await safeSession.Rpc.Workspaces.GetWorkspaceAsync(cancellationToken);
                var workspace = result?.Workspace;
                return new CopilotWorkspaceInfo {
                    SessionId = safeSession.SessionId,
                    Path = result?.Path,
                    WorkspaceId = workspace?.Id,
                    Name = workspace?.Name,
                    Repository = workspace?.Repository,
                    Branch = workspace?.Branch,
                    Cwd = workspace?.Cwd,
                    GitRoot = workspace?.GitRoot,
                    HostType = workspace?.HostType.ToString(),
                    ClientName = workspace?.ClientName,
                    McSessionId = workspace?.McSessionId,
                    McTaskId = workspace?.McTaskId
                };
            }

            /// <inheritdoc/>
            public async Task<WorkspaceDiffResult> DiffWorkspaceAsync(
                WorkspaceDiffMode mode = WorkspaceDiffMode.Unstaged,
                CancellationToken cancellationToken = default)
            {
                var safeSession = session
                    ?? throw new InvalidOperationException("Cannot compute a workspace diff from a disposed Copilot session.");
                var result = await safeSession.Rpc.Workspaces.DiffAsync(ToSdkWorkspaceDiffMode(mode), null, cancellationToken);
                if (result is null) {
                    return null;
                }
                return new WorkspaceDiffResult {
                    RequestedMode = result.RequestedMode.Value,
                    Mode = result.Mode.Value,
                    BaseBranch = result.BaseBranch,
                    IsFallback = result.IsFallback,
                    UnavailableReason = result.UnavailableReason?.Value,
                    Changes = result.Changes?
                        .Select(change => new WorkspaceDiffFileChange {
                            Path = change.Path,
                            OldPath = change.OldPath,
                            ChangeType = change.ChangeType.Value,
                            Diff = change.Diff,
                            IsTruncated = change.IsTruncated == true
                        })
                        .ToList() ?? []
                };
            }

            /// <summary>
            /// Updates the model for the current session.
            /// </summary>
            private static void UpdateModel(
                ref string modelId,
                string nextModelId)
            {
                if (string.IsNullOrEmpty(nextModelId) || nextModelId == modelId) return;
                modelId = nextModelId;
            }

            /// <summary>
            /// Creates a content-safe event record for assistant turn start boundaries.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantTurnStartEventRecord(AssistantTurnStartEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.TurnStarted,
                    evt,
                    status: "started",
                    summary: "Assistant turn started.",
                    attributes: Attr(
                        ("interactionId", evt.Data.InteractionId),
                        ("turnId", evt.Data.TurnId)));

            /// <summary>
            /// Creates a content-safe event record for assistant turn retries.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantTurnRetryEventRecord(AssistantTurnRetryEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.TurnRetried,
                    evt,
                    severity: "warning",
                    status: "retried",
                    summary: "Assistant turn retried.",
                    reason: evt.Data.Reason,
                    attributes: Attr(
                        ("turnId", evt.Data.TurnId),
                        ("model", evt.Data.Model),
                        ("reason", evt.Data.Reason)));

            /// <summary>
            /// Creates a content-safe event record for assistant turn completion boundaries.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantTurnEndEventRecord(AssistantTurnEndEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.TurnCompleted,
                    evt,
                    status: "completed",
                    summary: "Assistant turn completed.",
                    attributes: Attr(("turnId", evt.Data.TurnId)));

            /// <summary>
            /// Creates a content-safe event record for assistant intent updates.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantIntentEventRecord(AssistantIntentEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.Intent,
                    evt,
                    status: "updated",
                    summary: "Assistant intent updated.",
                    attributes: Attr(("intentLength", evt.Data.Intent?.Length)));

            /// <summary>
            /// Creates a content-safe event record for provider-hosted tool progress.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantServerToolProgressEventRecord(
                AssistantServerToolProgressEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.ServerToolProgress,
                    evt,
                    status: evt.Data.Status,
                    summary: $"{FormatIdentifierLabel(evt.Data.Kind, "Server tool")} reported {evt.Data.Status}.",
                    attributes: Attr(
                        ("kind", evt.Data.Kind),
                        ("outputIndex", evt.Data.OutputIndex),
                        ("status", evt.Data.Status)));

            /// <summary>
            /// Creates a content-safe event record for an aborted assistant turn.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantTurnAbortedEventRecord(AbortEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.TurnAborted,
                    evt,
                    severity: "warning",
                    status: "aborted",
                    summary: "Assistant turn aborted.",
                    reason: evt.Data.Reason.ToString(),
                    attributes: Attr(("reason", evt.Data.Reason.ToString())));

            /// <summary>
            /// Creates an attributed content-safe event record for a subagent tool start.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolStartedEventRecord(
                ToolExecutionStartEvent evt,
                ToolSubject subject,
                IReadOnlyDictionary<string, CustomAgentConfig> customAgents) =>
                CreateEventRecord(
                    ToolStartedEventKind(subject),
                    evt,
                    status: "started",
                    summary: ToolStartedSummary(subject),
                    attributes: ToolAttributes(
                        subject,
                        ("model", evt.Data.Model),
                        ("turnId", evt.Data.TurnId),
                        ("displayVerbatim", evt.Data.DisplayVerbatim)),
                    contentArtifacts: CreateSubagentContentArtifacts(subject, customAgents));

            /// <summary>
            /// Creates an attributed content-safe event record for a subagent tool completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolCompletedEventRecord(
                ToolExecutionCompleteEvent evt,
                ToolSubject subject)
            {
                var denied = !evt.Data.Success
                    && string.Equals(
                        evt.Data.Error?.Code,
                        "denied",
                        StringComparison.OrdinalIgnoreCase);
                return CreateEventRecord(
                    ToolCompletedEventKind(subject),
                    evt,
                    severity: evt.Data.Success ? "debug" : "warning",
                    status: evt.Data.Success ? "completed" : denied ? "denied" : "failed",
                    summary: ToolCompletedSummary(subject, evt.Data.Success, denied),
                    reason: evt.Data.Success ? null : evt.Data.Error?.Code ?? "tool-error",
                    attributes: ToolAttributes(
                        subject,
                        ("model", evt.Data.Model),
                        ("turnId", evt.Data.TurnId),
                        ("success", evt.Data.Success),
                        ("sandboxed", evt.Data.Sandboxed),
                        ("isUserRequested", evt.Data.IsUserRequested),
                        ("interactionId", evt.Data.InteractionId),
                        ("resultLength", evt.Data.Result?.Content?.Length),
                        ("detailedResultLength", evt.Data.Result?.DetailedContent?.Length),
                        ("errorCode", evt.Data.Error?.Code),
                        ("errorMessage", ToolErrorMessage(evt, subject)),
                        ("errorLength", evt.Data.Error?.Message?.Length)));
            }

            /// <summary>
            /// Adds the requested view path to the SDK's otherwise generic missing-path error.
            /// </summary>
            private static string ToolErrorMessage(
                ToolExecutionCompleteEvent evt,
                ToolSubject subject)
            {
                var message = evt?.Data?.Error?.Message.TrimToNull();
                if (message is null
                    || subject?.ToolName is not CopilotTools.View
                    || subject.Path is not { Length: > 0 } path
                    || !string.Equals(message, "Path does not exist", StringComparison.OrdinalIgnoreCase)) {
                    return message;
                }
                return $"Path `{path}` does not exist.";
            }

            /// <summary>
            /// Creates a content-safe event record for SDK tool progress.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolProgressEventRecord(
                ToolExecutionProgressEvent evt,
                IReadOnlyDictionary<string, ToolSubject> toolSubjects)
            {
                var subject = FindToolSubject(toolSubjects, evt.Data.ToolCallId);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Tool.Progress,
                    evt,
                    status: "progress",
                    summary: $"{ToolSubjectLabel(subject)} reported progress.",
                    attributes: ToolAttributes(
                        subject,
                        ("toolCallId", evt.Data.ToolCallId),
                        ("progressMessageLength", evt.Data.ProgressMessage?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record for SDK tool partial output.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolPartialResultEventRecord(
                ToolExecutionPartialResultEvent evt,
                IReadOnlyDictionary<string, ToolSubject> toolSubjects)
            {
                var subject = FindToolSubject(toolSubjects, evt.Data.ToolCallId);
                var length = evt.Data.PartialOutput?.Length;
                return CreateEventRecord(
                    CopilotSessionEventKinds.Tool.Progress,
                    evt,
                    status: "partial-result",
                    summary: $"{ToolSubjectLabel(subject)} streamed {FormatCount(length, "char")}.",
                    attributes: ToolAttributes(
                        subject,
                        ("toolCallId", evt.Data.ToolCallId),
                        ("partialOutputLength", length)));
            }

            /// <summary>
            /// Creates a content-safe event record for a user-requested tool call.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolUserRequestedEventRecord(ToolUserRequestedEvent evt)
            {
                var subject = CreateToolSubject(evt.Data.ToolCallId, evt.Data.ToolName, evt.Data.Arguments);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Tool.UserRequested,
                    evt,
                    status: "requested",
                    summary: $"{ToolSubjectLabel(subject)} was requested by the user.",
                    attributes: ToolAttributes(
                        subject,
                        ("toolCallId", evt.Data.ToolCallId),
                        ("toolName", evt.Data.ToolName),
                        ("argumentsLength", evt.Data.Arguments?.ToString()?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record when SDK tool search activates definitions.
            /// </summary>
            private static CopilotSessionEventRecord CreateToolSearchActivatedEventRecord(ToolSearchActivatedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Tool.SearchActivated,
                    evt,
                    status: "activated",
                    summary: $"Tool search activated {FormatCount(evt.Data.ToolNames?.Length, "tool")}.",
                    attributes: Attr(
                        ("strategy", evt.Data.Strategy),
                        ("toolCount", evt.Data.ToolNames?.Length)));

            /// <summary>
            /// Creates a content-safe event record for a permission request.
            /// </summary>
            private static CopilotSessionEventRecord CreatePermissionRequestedEventRecord(
                PermissionRequestedEvent evt,
                IDictionary<string, ToolSubject> permissionSubjects,
                IReadOnlyDictionary<string, ToolSubject> toolSubjects)
            {
                var subject = CreatePermissionSubject(evt.Data.PermissionRequest, evt.Data.PromptRequest, toolSubjects);
                RememberRequestSubject(permissionSubjects, evt.Data.RequestId, subject);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Permission.Requested,
                    evt,
                    status: "requested",
                    summary: $"Permission requested for {ToolSubjectLabel(subject)}.",
                    attributes: ToolAttributes(
                        subject,
                        ("requestId", evt.Data.RequestId),
                        ("resolvedByHook", evt.Data.ResolvedByHook),
                        ("permissionCommandHash", GetPermissionCommandHash(evt.Data.PermissionRequest))));
            }

            /// <summary>
            /// Creates a content-safe event record for a completed permission request.
            /// </summary>
            private static CopilotSessionEventRecord CreatePermissionCompletedEventRecord(
                PermissionCompletedEvent evt,
                IDictionary<string, ToolSubject> permissionSubjects,
                IReadOnlyDictionary<string, ToolSubject> toolSubjects)
            {
                var result = evt.Data.Result.ToString();
                var denied = IsDeniedResult(result);
                var subject = TakeRequestSubject(permissionSubjects, evt.Data.RequestId)
                    ?? FindToolSubject(toolSubjects, evt.Data.ToolCallId);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Permission.Completed,
                    evt,
                    severity: denied ? "warning" : "debug",
                    status: denied ? "denied" : "completed",
                    summary: denied
                        ? $"Permission denied for {ToolSubjectLabel(subject)}."
                        : $"Permission approved for {ToolSubjectLabel(subject)}.",
                    reason: result,
                    attributes: ToolAttributes(
                        subject,
                        ("requestId", evt.Data.RequestId),
                        ("toolCallId", evt.Data.ToolCallId),
                        ("result", result)));
            }

            /// <summary>
            /// Creates a content-safe event record for user input requests.
            /// </summary>
            private static CopilotSessionEventRecord CreateUserInputRequestedEventRecord(UserInputRequestedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Input.UserRequested,
                    evt,
                    status: "requested",
                    summary: "User input requested.",
                    attributes: Attr(
                        ("requestId", evt.Data.RequestId),
                        ("toolCallId", evt.Data.ToolCallId),
                        ("questionLength", evt.Data.Question?.Length),
                        ("choicesCount", CountOf(evt.Data.Choices)),
                        ("allowFreeform", evt.Data.AllowFreeform)));

            /// <summary>
            /// Creates a content-safe event record for completed user input requests.
            /// </summary>
            private static CopilotSessionEventRecord CreateUserInputCompletedEventRecord(UserInputCompletedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Input.UserCompleted,
                    evt,
                    status: "completed",
                    summary: "User input completed.",
                    attributes: Attr(
                        ("requestId", evt.Data.RequestId),
                        ("answerLength", evt.Data.Answer?.Length),
                        ("wasFreeform", evt.Data.WasFreeform)));

            /// <summary>
            /// Creates a content-safe event record for elicitation requests.
            /// </summary>
            private static CopilotSessionEventRecord CreateElicitationRequestedEventRecord(ElicitationRequestedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Input.ElicitationRequested,
                    evt,
                    status: "requested",
                    summary: "Elicitation requested.",
                    attributes: Attr(
                        ("requestId", evt.Data.RequestId),
                        ("toolCallId", evt.Data.ToolCallId),
                        ("elicitationSource", evt.Data.ElicitationSource),
                        ("mode", evt.Data.Mode),
                        ("messageLength", evt.Data.Message?.Length),
                        ("requestedSchemaLength", evt.Data.RequestedSchema?.ToString()?.Length),
                        ("hasUrl", !string.IsNullOrWhiteSpace(evt.Data.Url))));

            /// <summary>
            /// Creates a content-safe event record for completed elicitation requests.
            /// </summary>
            private static CopilotSessionEventRecord CreateElicitationCompletedEventRecord(ElicitationCompletedEvent evt)
            {
                var action = evt.Data.Action.ToString().ToLowerInvariant();
                var warning = action is "decline" or "cancel";
                return CreateEventRecord(
                    CopilotSessionEventKinds.Input.ElicitationCompleted,
                    evt,
                    severity: warning ? "warning" : "debug",
                    status: action,
                    summary: warning ? "Elicitation did not provide accepted input." : "Elicitation completed.",
                    reason: warning ? action : null,
                    attributes: Attr(
                        ("requestId", evt.Data.RequestId),
                        ("action", evt.Data.Action),
                        ("contentLength", evt.Data.Content?.ToString()?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record for SDK hook start.
            /// </summary>
            private static CopilotSessionEventRecord CreateHookStartEventRecord(
                HookStartEvent evt,
                IDictionary<string, HookSubject> hookSubjects)
            {
                var subject = GetHookSubject(evt.Data.HookType, evt.Data.Input);
                RememberHookSubject(hookSubjects, evt.Data.HookInvocationId, subject);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Hook.Started,
                    evt,
                    status: "started",
                    summary: HookSummary(subject, "started"),
                    attributes: HookAttributes(
                        evt.Data.HookInvocationId,
                        evt.Data.HookType,
                        evt.Data.Input,
                        subject,
                        ("inputLength", evt.Data.Input?.ToString()?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record for SDK hook progress.
            /// </summary>
            private static CopilotSessionEventRecord CreateHookProgressEventRecord(HookProgressEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Hook.Progress,
                    evt,
                    status: "progress",
                    summary: "Hook reported progress.",
                    attributes: Attr(
                        ("messageLength", evt.Data.Message?.Length),
                        ("temporary", evt.Data.Temporary)));

            /// <summary>
            /// Creates a content-safe event record for SDK hook completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateHookEndEventRecord(
                HookEndEvent evt,
                IDictionary<string, HookSubject> hookSubjects)
            {
                var subject = TakeHookSubject(hookSubjects, evt.Data.HookInvocationId)
                    ?? GetHookSubject(evt.Data.HookType, evt.Data.Output);
                var status = evt.Data.Success ? "completed" : "failed";
                return CreateEventRecord(
                    CopilotSessionEventKinds.Hook.Completed,
                    evt,
                    severity: evt.Data.Success ? "debug" : "warning",
                    status: status,
                    summary: HookSummary(subject, status),
                    reason: evt.Data.Success ? null : "hook-error",
                    attributes: HookAttributes(
                        evt.Data.HookInvocationId,
                        evt.Data.HookType,
                        evt.Data.Output,
                        subject,
                        ("success", evt.Data.Success),
                        ("outputLength", evt.Data.Output?.ToString()?.Length),
                        ("errorLength", evt.Data.Error?.ToString()?.Length)));
            }

            /// <summary>
            /// Remembers structured hook context so completion events can name the same subject.
            /// </summary>
            private static void RememberHookSubject(
                IDictionary<string, HookSubject> hookSubjects,
                string hookInvocationId,
                HookSubject subject)
            {
                if (hookSubjects is null
                    || string.IsNullOrWhiteSpace(hookInvocationId)
                    || subject is null
                    || !subject.HasSubject) {
                    return;
                }
                hookSubjects[hookInvocationId] = subject;
            }

            /// <summary>
            /// Takes remembered hook context for a completed hook invocation.
            /// </summary>
            private static HookSubject TakeHookSubject(
                IDictionary<string, HookSubject> hookSubjects,
                string hookInvocationId)
            {
                if (hookSubjects is null || string.IsNullOrWhiteSpace(hookInvocationId)) {
                    return null;
                }
                if (!hookSubjects.TryGetValue(hookInvocationId, out var subject)) {
                    return null;
                }
                hookSubjects.Remove(hookInvocationId);
                return subject;
            }

            /// <summary>
            /// Creates readable hook summaries without exposing raw hook input or output payloads.
            /// </summary>
            private static string HookSummary(HookSubject subject, string status)
            {
                var hookLabel = subject?.HookLabel ?? "Hook";
                var suffix = subject?.SubjectLabel is { Length: > 0 } label
                    ? $" for {label}"
                    : string.Empty;
                return $"{hookLabel}{suffix} {status}.";
            }

            /// <summary>
            /// Builds content-safe hook attributes with structured subject metadata when present.
            /// </summary>
            private static IReadOnlyDictionary<string, object> HookAttributes(
                string hookInvocationId,
                string hookType,
                object payload,
                HookSubject subject,
                params (string Key, object Value)[] values)
            {
                var attributes = new List<(string Key, object Value)> {
                    ("hookInvocationId", hookInvocationId),
                    ("hookType", hookType),
                    ("hookLabel", subject?.HookLabel),
                    ("toolName", subject?.ToolName),
                    ("toolFamily", subject?.ToolFamily),
                    ("mcpServerName", subject?.McpServerName),
                    ("toolCallId", subject?.ToolCallId),
                    ("workingDirectoryLength", subject?.WorkingDirectoryLength),
                    ("argumentsLength", subject?.ArgumentsLength),
                    ("payloadLength", payload?.ToString()?.Length)
                };
                attributes.AddRange(values);
                return Attr([.. attributes]);
            }

            /// <summary>
            /// Extracts the hook subject from known SDK hook input payloads without persisting content.
            /// </summary>
            private static HookSubject GetHookSubject(string hookType, object payload)
            {
                var hookLabel = FormatHookType(hookType);
                var toolName = TryGetHookPayloadString(payload, "toolName", "ToolName");
                var serverName = TryGetHookPayloadString(payload, "serverName", "ServerName");
                var toolCallId = TryGetHookPayloadString(payload, "toolCallId", "ToolCallId");
                var argumentsLength = TryGetHookPayloadLength(payload, "toolArgs", "ToolArgs", "arguments", "Arguments");
                var workingDirectoryLength = TryGetHookPayloadLength(payload, "workingDirectory", "WorkingDirectory");
                return new HookSubject(
                    hookLabel,
                    toolName,
                    GetHookToolFamily(toolName),
                    serverName,
                    toolCallId,
                    argumentsLength,
                    workingDirectoryLength);
            }

            /// <summary>
            /// Formats raw SDK hook type identifiers for display.
            /// </summary>
            private static string FormatHookType(string hookType)
            {
                var normalized = hookType.TrimToNull();
                return normalized switch {
                    "preToolUse" => "Pre-tool hook",
                    "postToolUse" => "Post-tool hook",
                    "preMcpToolCall" => "Pre-MCP tool hook",
                    "postMcpToolCall" => "Post-MCP tool hook",
                    "sessionStart" => "Session start hook",
                    "sessionEnd" => "Session end hook",
                    _ => normalized is null ? "Hook" : $"{SplitIdentifierWords(normalized)} hook"
                };
            }

            /// <summary>
            /// Splits a camel-case or separator-delimited identifier into readable words.
            /// </summary>
            private static string SplitIdentifierWords(string value)
            {
                var chars = new List<char>(value.Length + 4);
                char previous = default;
                foreach (var ch in value) {
                    if (ch is '-' or '_' or '.') {
                        chars.Add(' ');
                    }
                    else {
                        if (chars.Count > 0
                            && char.IsUpper(ch)
                            && (char.IsLower(previous) || char.IsDigit(previous))) {
                            chars.Add(' ');
                        }
                        chars.Add(char.ToLowerInvariant(ch));
                    }
                    previous = ch;
                }
                var text = new string([.. chars]).Trim();
                return string.IsNullOrWhiteSpace(text)
                    ? "Hook"
                    : char.ToUpperInvariant(text[0]) + text[1..];
            }

            /// <summary>
            /// Extracts a string field from known SDK hook input payload shapes.
            /// </summary>
            private static string TryGetHookPayloadString(object payload, params string[] names)
            {
                var element = JsonUtils.TryGetObjectElement(payload);
                return JsonUtils.TryGetString(element, names);
            }

            /// <summary>
            /// Returns the serialized length of a known SDK hook input field.
            /// </summary>
            private static int? TryGetHookPayloadLength(object payload, params string[] names)
            {
                var element = JsonUtils.TryGetObjectElement(payload);
                return JsonUtils.TryGetSerializedLength(element, names);
            }

            /// <summary>
            /// Maps raw tool names into low-cardinality hook subject families.
            /// </summary>
            private static string GetHookToolFamily(string toolName) =>
                toolName switch {
                    CopilotTools.ApplyPatch or CopilotTools.Edit => CopilotToolFamilies.Edit,
                    CopilotTools.Skill => CopilotToolFamilies.Skill,
                    CopilotTools.Task => CopilotToolFamilies.Subagent,
                    CopilotTools.Bash or CopilotTools.PowerShell
                        or CopilotTools.ReadBash or CopilotTools.ReadPowerShell
                        or CopilotTools.WriteBash or CopilotTools.WritePowerShell
                        or CopilotTools.StopBash or CopilotTools.StopPowerShell
                        or CopilotTools.ListBash or CopilotTools.ListPowerShell => CopilotToolFamilies.Shell,
                    CopilotTools.Rg or CopilotTools.Glob => CopilotToolFamilies.Search,
                    CopilotTools.View => CopilotToolFamilies.Read,
                    "compose" => CopilotToolFamilies.Compose,
                    { } value when value.StartsWith("compose-", StringComparison.Ordinal) => CopilotToolFamilies.Compose,
                    { Length: > 0 } => CopilotToolFamilies.Other,
                    _ => null
                };

            /// <summary>
            /// Content-safe hook subject projection.
            /// </summary>
            private sealed record HookSubject(
                string HookLabel,
                string ToolName,
                string ToolFamily,
                string McpServerName,
                string ToolCallId,
                int? ArgumentsLength,
                int? WorkingDirectoryLength)
            {
                public bool HasSubject => ToolName is { Length: > 0 } || McpServerName is { Length: > 0 };

                public string SubjectLabel =>
                    ToolName is { Length: > 0 } && McpServerName is { Length: > 0 }
                        ? $"MCP tool `{McpServerName}/{ToolName}`"
                        : ToolName is { Length: > 0 }
                            ? $"tool `{ToolName}`"
                            : McpServerName is { Length: > 0 }
                                ? $"MCP server `{McpServerName}`"
                                : null;
            }

            /// <summary>
            /// Remembers structured tool context by tool call id for later SDK events.
            /// </summary>
            private static void RememberToolSubject(IDictionary<string, ToolSubject> toolSubjects, ToolSubject subject)
            {
                if (toolSubjects is null || subject?.ToolCallId is not { Length: > 0 } toolCallId) {
                    return;
                }
                toolSubjects[toolCallId] = subject;
            }

            /// <summary>
            /// Finds structured tool context by tool call id.
            /// </summary>
            private static ToolSubject FindToolSubject(IReadOnlyDictionary<string, ToolSubject> toolSubjects, string toolCallId)
            {
                if (toolSubjects is null || string.IsNullOrWhiteSpace(toolCallId)) {
                    return null;
                }
                return toolSubjects.TryGetValue(toolCallId, out var subject) ? subject : null;
            }

            /// <summary>
            /// Remembers a request-scoped tool subject for completion-only SDK events.
            /// </summary>
            private static void RememberRequestSubject(
                IDictionary<string, ToolSubject> subjects,
                string requestId,
                ToolSubject subject)
            {
                if (subjects is null || string.IsNullOrWhiteSpace(requestId) || subject is null) {
                    return;
                }
                subjects[requestId] = subject;
            }

            /// <summary>
            /// Takes a request-scoped tool subject for a completion event.
            /// </summary>
            private static ToolSubject TakeRequestSubject(IDictionary<string, ToolSubject> subjects, string requestId)
            {
                if (subjects is null || string.IsNullOrWhiteSpace(requestId)) {
                    return null;
                }
                if (!subjects.TryGetValue(requestId, out var subject)) {
                    return null;
                }
                subjects.Remove(requestId);
                return subject;
            }

            /// <summary>
            /// Creates a content-safe tool subject projection.
            /// </summary>
            private static ToolSubject CreateToolSubject(
                string toolCallId,
                string toolName,
                object arguments = null,
                string mcpServerName = null,
                string mcpToolName = null,
                string workingDirectory = null,
                string toolFamily = null,
                PermissionAccessSummary permissionAccess = null)
            {
                var skillName = toolName is CopilotTools.Skill
                    ? ToolCallParser.TryGetSkillName(arguments).TrimToNull()
                    : null;
                var subagentType = toolName is CopilotTools.Task
                    ? ToolCallParser.TryGetSubagentType(arguments).TrimToNull()
                    : null;
                var subagentName = toolName is CopilotTools.Task
                    ? ToolCallParser.TryGetSubagentName(arguments).TrimToNull()
                    : null;
                var subagentMode = toolName is CopilotTools.Task
                    ? ToolCallParser.TryGetSubagentMode(arguments).TrimToNull()
                    : null;
                var subagentDescription = toolName is CopilotTools.Task
                    ? ToolCallParser.TryGetSubagentDescription(arguments).TrimToNull()
                    : null;
                var subagentPrompt = toolName is CopilotTools.Task
                    ? ToolCallParser.TryGetSubagentPrompt(arguments).TrimToNull()
                    : null;
                var path = toolName is CopilotTools.View
                    ? ToolCallParser.TryGetPathArg(arguments).TrimToNull()
                    : null;
                var family = mcpServerName.TrimToNull() is not null
                    ? CopilotToolFamilies.Mcp
                    : toolFamily.TrimToNull()
                        ?? GetHookToolFamily(toolName.TrimToNull() ?? mcpToolName.TrimToNull());
                return new(
                    toolCallId,
                    toolName.TrimToNull() ?? mcpToolName.TrimToNull(),
                    family,
                    mcpServerName.TrimToNull(),
                    mcpToolName.TrimToNull(),
                    skillName,
                    subagentType,
                    subagentName,
                    subagentMode,
                    subagentDescription,
                    subagentPrompt,
                    path,
                    arguments?.ToString()?.Length,
                    workingDirectory?.Length,
                    permissionAccess?.PermissionKind,
                    permissionAccess?.WriteCapability,
                    permissionAccess?.MayWrite,
                    permissionAccess?.CommandCount,
                    permissionAccess?.ReadOnlyCommandCount,
                    permissionAccess?.HasWriteFileRedirection,
                    permissionAccess?.PossiblePathCount);
            }

            /// <summary>
            /// Creates a content-safe tool subject projection from a permission request.
            /// </summary>
            private static ToolSubject CreatePermissionSubject(
                PermissionRequest permissionRequest,
                object promptRequest,
                IReadOnlyDictionary<string, ToolSubject> toolSubjects)
            {
                var toolCallId = TryGetHookPayloadString(promptRequest, "toolCallId", "ToolCallId");
                var existing = FindToolSubject(toolSubjects, toolCallId);
                var permissionAccess = ClassifyPermissionAccess(permissionRequest);
                if (existing is not null) {
                    return existing with {
                        PermissionKind = permissionAccess.PermissionKind,
                        WriteCapability = permissionAccess.WriteCapability,
                        MayWrite = permissionAccess.MayWrite,
                        CommandCount = permissionAccess.CommandCount,
                        ReadOnlyCommandCount = permissionAccess.ReadOnlyCommandCount,
                        HasWriteFileRedirection = permissionAccess.HasWriteFileRedirection,
                        PossiblePathCount = permissionAccess.PossiblePathCount
                    };
                }
                var toolName = GetPermissionToolName(permissionRequest).TrimToNull()
                    ?? TryGetHookPayloadString(promptRequest, "toolName", "ToolName");
                return CreateToolSubject(
                    toolCallId,
                    toolName,
                    mcpServerName: TryGetHookPayloadString(promptRequest, "serverName", "ServerName"),
                    mcpToolName: TryGetHookPayloadString(promptRequest, "mcpToolName", "McpToolName"),
                    toolFamily: GetPermissionToolFamily(permissionRequest, toolName),
                    permissionAccess: permissionAccess);
            }

            /// <summary>
            /// Builds content-safe tool attributes for tool-correlated SDK events.
            /// </summary>
            private static IReadOnlyDictionary<string, object> ToolAttributes(
                ToolSubject subject,
                params (string Key, object Value)[] values)
            {
                var attributes = new List<(string Key, object Value)> {
                    ("toolCallId", subject?.ToolCallId),
                    ("toolName", subject?.ToolName),
                    ("toolFamily", subject?.ToolFamily),
                    ("mcpServerName", subject?.McpServerName),
                    ("mcpToolName", subject?.McpToolName),
                    ("skillName", subject?.SkillName),
                    ("subagentType", subject?.SubagentType),
                    ("subagentName", subject?.SubagentName),
                    ("subagentMode", subject?.SubagentMode),
                    ("subagentDescription", subject?.SubagentDescription),
                    ("path", subject?.Path),
                    ("argumentsLength", subject?.ArgumentsLength),
                    ("workingDirectoryLength", subject?.WorkingDirectoryLength),
                    ("permissionKind", subject?.PermissionKind),
                    ("writeCapability", subject?.WriteCapability),
                    ("mayWrite", subject?.MayWrite),
                    ("commandCount", subject?.CommandCount),
                    ("readOnlyCommandCount", subject?.ReadOnlyCommandCount),
                    ("hasWriteFileRedirection", subject?.HasWriteFileRedirection),
                    ("possiblePathCount", subject?.PossiblePathCount)
                };
                attributes.AddRange(values);
                return Attr([.. attributes]);
            }

            /// <summary>
            /// Formats a tool subject for embedded summaries.
            /// </summary>
            private static string ToolSubjectLabel(ToolSubject subject)
            {
                if (subject?.McpServerName is { Length: > 0 } server
                    && (subject.McpToolName ?? subject.ToolName) is { Length: > 0 } mcpTool) {
                    return $"MCP tool `{server}/{mcpTool}`";
                }
                if (subject?.SkillName is { Length: > 0 } skillName) {
                    return $"Skill `{skillName}`";
                }
                if ((subject?.SubagentType ?? subject?.SubagentName) is { Length: > 0 } subagent) {
                    return $"Subagent `{subagent}`";
                }
                if (subject?.ToolFamily is CopilotToolFamilies.Edit
                    && subject.ToolName is { Length: > 0 } editTool) {
                    return $"Edit tool `{editTool}`";
                }
                if (subject?.ToolName is { Length: > 0 } toolName) {
                    return $"Tool `{toolName}`";
                }
                return "tool call";
            }

            /// <summary>
            /// Returns the user-facing name for a subagent lifecycle event.
            /// </summary>
            private static string GetSubagentDisplayName(string displayName, string agentName) =>
                displayName.TrimToNull() ?? agentName.TrimToNull() ?? "unknown";

            /// <summary>
            /// Returns the specialized started event kind for a tool subject.
            /// </summary>
            private static string ToolStartedEventKind(ToolSubject subject) =>
                subject?.ToolFamily switch {
                    CopilotToolFamilies.Edit => CopilotSessionEventKinds.Tool.Edit.Started,
                    CopilotToolFamilies.Skill => CopilotSessionEventKinds.Tool.Skill.Started,
                    CopilotToolFamilies.Mcp => CopilotSessionEventKinds.Tool.Mcp.Started,
                    CopilotToolFamilies.Subagent => CopilotSessionEventKinds.Tool.Subagent.Started,
                    _ => CopilotSessionEventKinds.Tool.Started
                };

            /// <summary>
            /// Returns the specialized completed event kind for a tool subject.
            /// </summary>
            private static string ToolCompletedEventKind(ToolSubject subject) =>
                subject?.ToolFamily switch {
                    CopilotToolFamilies.Edit => CopilotSessionEventKinds.Tool.Edit.Completed,
                    CopilotToolFamilies.Skill => CopilotSessionEventKinds.Tool.Skill.Completed,
                    CopilotToolFamilies.Mcp => CopilotSessionEventKinds.Tool.Mcp.Completed,
                    CopilotToolFamilies.Subagent => CopilotSessionEventKinds.Tool.Subagent.Completed,
                    _ => CopilotSessionEventKinds.Tool.Completed
                };

            /// <summary>
            /// Formats the started summary for a tool subject.
            /// </summary>
            private static string ToolStartedSummary(ToolSubject subject) =>
                subject?.ToolFamily switch {
                    CopilotToolFamilies.Edit => $"{ToolSubjectLabel(subject)} started.",
                    CopilotToolFamilies.Skill => $"{ToolSubjectLabel(subject)} invocation started.",
                    CopilotToolFamilies.Mcp => $"{ToolSubjectLabel(subject)} invocation started.",
                    CopilotToolFamilies.Subagent => $"{ToolSubjectLabel(subject)} launch started.",
                    _ => $"{ToolSubjectLabel(subject)} started."
                };

            /// <summary>
            /// Formats the completed or failed summary for a tool subject.
            /// </summary>
            private static string ToolCompletedSummary(
                ToolSubject subject,
                bool success,
                bool denied)
            {
                var outcome = success ? "completed" : denied ? "denied" : "failed";
                return
                subject?.ToolFamily switch {
                    CopilotToolFamilies.Edit => $"{ToolSubjectLabel(subject)} {outcome}.",
                    CopilotToolFamilies.Skill when success => $"{ToolSubjectLabel(subject)} invoked.",
                    CopilotToolFamilies.Skill => $"{ToolSubjectLabel(subject)} invocation {outcome}.",
                    CopilotToolFamilies.Mcp => $"{ToolSubjectLabel(subject)} {outcome}.",
                    CopilotToolFamilies.Subagent => $"{ToolSubjectLabel(subject)} launch {outcome}.",
                    _ => $"{ToolSubjectLabel(subject)} {outcome}."
                };
            }

            /// <summary>
            /// Extracts a low-cardinality permission subject name without persisting request contents.
            /// </summary>
            private static string GetPermissionToolName(PermissionRequest request) => request switch {
                PermissionRequestMcp r => string.IsNullOrWhiteSpace(r.ToolTitle) ? r.ToolName : r.ToolTitle,
                PermissionRequestUrl => "web fetch",
                PermissionRequestMemory r => $"memory {r.Action}",
                PermissionRequestCustomTool r => r.ToolName,
                PermissionRequestHook r => r.ToolName,
                _ => request?.Kind
            };

            /// <summary>
            /// Maps SDK permission request types to tool families.
            /// </summary>
            private static string GetPermissionToolFamily(PermissionRequest request, string toolName) => request switch {
                PermissionRequestWrite => CopilotToolFamilies.Edit,
                PermissionRequestRead => CopilotToolFamilies.Read,
                PermissionRequestShell => CopilotToolFamilies.Shell,
                _ => GetHookToolFamily(toolName)
            };

            /// <summary>
            /// Classifies whether a permission request can mutate workspace state.
            /// </summary>
            private static PermissionAccessSummary ClassifyPermissionAccess(PermissionRequest request)
            {
                var permissionKind = request?.Kind.TrimToNull();
                return request switch {
                    PermissionRequestRead => new(permissionKind, "none", false),
                    PermissionRequestWrite => new(permissionKind, "file-write", true),
                    PermissionRequestShell shell => ClassifyShellPermission(permissionKind, shell),
                    PermissionRequestMcp mcp => new(
                        permissionKind,
                        mcp.ReadOnly ? "none" : "mcp",
                        !mcp.ReadOnly),
                    null => new(null, "unknown-write-capable", true),
                    _ => new(permissionKind, "unknown-write-capable", true)
                };
            }

            /// <summary>
            /// Classifies shell command permissions using the SDK read-only metadata.
            /// </summary>
            private static PermissionAccessSummary ClassifyShellPermission(string permissionKind, PermissionRequestShell shell)
            {
                var commands = shell.Commands ?? [];
                var commandCount = commands.Length;
                var readOnlyCommandCount = commands.Count(command => command.ReadOnly);
                var mayWrite = shell.HasWriteFileRedirection
                    || commandCount == 0
                    || readOnlyCommandCount != commandCount;
                return new PermissionAccessSummary(
                    permissionKind,
                    mayWrite ? "shell" : "none",
                    mayWrite,
                    commandCount,
                    readOnlyCommandCount,
                    shell.HasWriteFileRedirection,
                    shell.PossiblePaths?.Length);
            }

            /// <summary>
            /// Returns a content-safe command hash for correlating shell permissions with tool hooks.
            /// </summary>
            private static string GetPermissionCommandHash(PermissionRequest request) =>
                request is PermissionRequestShell shell && !string.IsNullOrWhiteSpace(shell.FullCommandText)
                    ? HashUtils.GetSha256Digest(shell.FullCommandText)
                    : null;

            /// <summary>
            /// Formats identifiers for short content-safe summaries.
            /// </summary>
            private static string FormatIdentifierLabel(string value, string fallback)
            {
                var normalized = value.TrimToNull();
                return normalized is null ? fallback : SplitIdentifierWords(normalized);
            }

            /// <summary>
            /// Formats a count with compact thousands and simple pluralization.
            /// </summary>
            private static string FormatCount(long? count, string unit)
            {
                if (count is null) {
                    return $"unknown {StringUtils.Pluralize(0, unit)}";
                }
                var value = count.Value >= 1000
                    ? $"{count.Value / 1000.0:0.#}k"
                    : count.Value.ToString();
                return $"{value} {StringUtils.Pluralize(count.Value, unit)}";
            }

            /// <summary>
            /// Formats an integer count with compact thousands and simple pluralization.
            /// </summary>
            private static string FormatCount(int? count, string unit) =>
                FormatCount(count.HasValue ? (long?)count.Value : null, unit);

            /// <summary>
            /// Content-safe tool subject projection.
            /// </summary>
            private sealed record ToolSubject(
                string ToolCallId,
                string ToolName,
                string ToolFamily,
                string McpServerName,
                string McpToolName,
                string SkillName,
                string SubagentType,
                string SubagentName,
                string SubagentMode,
                string SubagentDescription,
                string SubagentPrompt,
                string Path,
                int? ArgumentsLength,
                int? WorkingDirectoryLength,
                string PermissionKind,
                string WriteCapability,
                bool? MayWrite,
                int? CommandCount,
                int? ReadOnlyCommandCount,
                bool? HasWriteFileRedirection,
                int? PossiblePathCount);

            /// <summary>
            /// Content-safe permission capability projection.
            /// </summary>
            private sealed record PermissionAccessSummary(
                string PermissionKind,
                string WriteCapability,
                bool MayWrite,
                int? CommandCount = null,
                int? ReadOnlyCommandCount = null,
                bool? HasWriteFileRedirection = null,
                int? PossiblePathCount = null);

            /// <summary>
            /// Creates a content-safe event record when a model call starts.
            /// </summary>
            private static CopilotSessionEventRecord CreateModelStartedEventRecord(ModelCallStartEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Model.Started,
                    evt,
                    status: "started",
                    summary: $"Model call started for {evt.Data.Model ?? "unknown model"}.",
                    attributes: Attr(
                        ("model", evt.Data.Model),
                        ("turnId", evt.Data.TurnId)));

            /// <summary>
            /// Creates a content-safe event record for session model changes.
            /// </summary>
            private static CopilotSessionEventRecord CreateModelChangedEventRecord(SessionModelChangeEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Model.Changed,
                    evt,
                    status: "changed",
                    summary: $"Session model changed to {evt.Data.NewModel}.",
                    reason: evt.Data.Cause,
                    attributes: Attr(
                        ("previousModel", evt.Data.PreviousModel),
                        ("newModel", evt.Data.NewModel),
                        ("cause", evt.Data.Cause),
                        ("contextTier", evt.Data.ContextTier?.ToString()),
                        ("previousReasoningEffort", evt.Data.PreviousReasoningEffort),
                        ("reasoningEffort", evt.Data.ReasoningEffort),
                        ("previousReasoningSummary", evt.Data.PreviousReasoningSummary?.ToString()),
                        ("reasoningSummary", evt.Data.ReasoningSummary?.ToString()),
                        ("previousVerbosity", evt.Data.PreviousVerbosity?.ToString()),
                        ("verbosity", evt.Data.Verbosity?.ToString())));

            /// <summary>
            /// Creates a content-safe event record for automatic model resolution.
            /// </summary>
#pragma warning disable GHCP001
            private static CopilotSessionEventRecord CreateModelResolvedEventRecord(SessionAutoModeResolvedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Model.Resolved,
                    evt,
                    status: "resolved",
                    summary: $"Automatic model selection resolved to {evt.Data.ChosenModel}.",
                    attributes: Attr(
                        ("chosenModel", evt.Data.ChosenModel),
                        ("confidence", evt.Data.Confidence),
                        ("predictedLabel", evt.Data.PredictedLabel),
                        ("reasoningBucket", evt.Data.ReasoningBucket?.ToString()),
                        ("candidateModelCount", evt.Data.CandidateModels?.Length),
                        ("categoryScoreCount", evt.Data.CategoryScores?.Count)));
#pragma warning restore GHCP001

            /// <summary>
            /// Creates a content-safe event record for model-call failures.
            /// </summary>
            private static CopilotSessionEventRecord CreateModelFailureEventRecord(ModelCallFailureEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Model.Failure,
                    evt,
                    severity: "error",
                    status: "failed",
                    summary: $"Model call failed for {evt.Data.Model ?? "unknown model"}.",
                    reason: evt.Data.StatusCode?.ToString(),
                    attributes: Attr(
                        ("model", evt.Data.Model),
                        ("initiator", evt.Data.Initiator),
                        ("statusCode", evt.Data.StatusCode),
                        ("source", evt.Data.Source.ToString()),
                        ("apiCallId", evt.Data.ApiCallId),
                        ("providerCallId", evt.Data.ProviderCallId),
                        ("serviceRequestId", evt.Data.ServiceRequestId),
                        ("duration", evt.Data.Duration),
                        ("errorMessageLength", evt.Data.ErrorMessage?.Length)));

            /// <summary>
            /// Creates a content-safe event record for session warnings.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionWarningEventRecord(SessionWarningEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Warning,
                    evt,
                    severity: "warning",
                    status: "warning",
                    summary: "Copilot session warning.",
                    reason: evt.Data.WarningType,
                    attributes: Attr(
                        ("warningType", evt.Data.WarningType),
                        ("messageLength", evt.Data.Message?.Length),
                        ("hasUrl", !string.IsNullOrWhiteSpace(evt.Data.Url))));

            /// <summary>
            /// Creates a content-safe event record for session info messages.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionInfoEventRecord(SessionInfoEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Info,
                    evt,
                    status: "info",
                    summary: $"{FormatIdentifierLabel(evt.Data.InfoType, "Session")} info received ({FormatCount(evt.Data.Message?.Length, "char")}).",
                    reason: evt.Data.InfoType,
                    attributes: Attr(
                        ("infoType", evt.Data.InfoType),
                        ("messageLength", evt.Data.Message?.Length),
                        ("hasTip", !string.IsNullOrWhiteSpace(evt.Data.Tip)),
                        ("hasUrl", !string.IsNullOrWhiteSpace(evt.Data.Url))));

            /// <summary>
            /// Creates a content-safe event record for assistant API token usage.
            /// </summary>
            private static CopilotSessionEventRecord CreateAssistantUsageEventRecord(AssistantUsageEvent evt)
            {
                var data = JsonUtils.TryGetObjectElement(evt.Data);
                var inputTokens = JsonUtils.TryGetInt64(data, "inputTokens", "InputTokens");
                var outputTokens = JsonUtils.TryGetInt64(data, "outputTokens", "OutputTokens");
                var reasoningTokens = JsonUtils.TryGetInt64(data, "reasoningTokens", "ReasoningTokens");
                var cacheReadTokens = JsonUtils.TryGetInt64(data, "cacheReadTokens", "CacheReadTokens");
                var cacheWriteTokens = JsonUtils.TryGetInt64(data, "cacheWriteTokens", "CacheWriteTokens");
                var duration = JsonUtils.TryGetInt64(data, "duration", "Duration");
                return CreateEventRecord(
                    CopilotSessionEventKinds.Assistant.Usage,
                    evt,
                    status: "usage",
                    summary: "Assistant usage metrics captured",
                    attributes: Attr(
                        ("model", evt.Data.Model),
                        ("inputTokens", inputTokens),
                        ("outputTokens", outputTokens),
                        ("reasoningTokens", reasoningTokens),
                        ("cacheReadTokens", cacheReadTokens),
                        ("cacheWriteTokens", cacheWriteTokens),
                        ("totalNanoAiu", evt.Data.CopilotUsage?.TotalNanoAiu),
                        ("durationMs", duration),
                        ("timeToFirstTokenMs", JsonUtils.TryGetDouble(data, "timeToFirstTokenMs", "TimeToFirstTokenMs")),
                        ("interTokenLatencyMs", JsonUtils.TryGetDouble(data, "interTokenLatencyMs", "InterTokenLatencyMs")),
                        ("finishReason", JsonUtils.TryGetString(data, "finishReason", "FinishReason")),
                        ("reasoningEffort", JsonUtils.TryGetString(data, "reasoningEffort", "ReasoningEffort")),
                        ("apiCallId", JsonUtils.TryGetString(data, "apiCallId", "ApiCallId")),
                        ("serviceRequestId", JsonUtils.TryGetString(data, "serviceRequestId", "ServiceRequestId")),
                        ("providerCallId", JsonUtils.TryGetString(data, "providerCallId", "ProviderCallId")),
                        ("apiEndpoint", JsonUtils.TryGetString(data, "apiEndpoint", "ApiEndpoint")),
                        ("initiator", JsonUtils.TryGetString(data, "initiator", "Initiator"))));
            }

            /// <summary>
            /// Creates a content-safe event record for session token usage.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionUsageEventRecord(SessionUsageInfoEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Health,
                    evt,
                    status: "usage",
                    summary: "Session usage metrics captured",
                    attributes: Attr(
                        ("currentTokens", evt.Data.CurrentTokens),
                        ("conversationTokens", evt.Data.ConversationTokens),
                        ("systemTokens", evt.Data.SystemTokens),
                        ("toolDefinitionsTokens", evt.Data.ToolDefinitionsTokens),
                        ("tokenLimit", evt.Data.TokenLimit),
                        ("messagesLength", evt.Data.MessagesLength),
                        ("isInitial", evt.Data.IsInitial)));

            /// <summary>
            /// Creates a content-safe event record for session compaction start.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionCompactionStartEventRecord(SessionCompactionStartEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Health,
                    evt,
                    status: "compaction-started",
                    summary: "Copilot session compaction started.",
                    attributes: Attr(
                        ("conversationTokens", evt.Data.ConversationTokens),
                        ("systemTokens", evt.Data.SystemTokens),
                        ("toolDefinitionsTokens", evt.Data.ToolDefinitionsTokens)));

            /// <summary>
            /// Creates a content-safe event record for session compaction completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionCompactionCompleteEventRecord(SessionCompactionCompleteEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Health,
                    evt,
                    severity: evt.Data.Success ? "debug" : "warning",
                    status: evt.Data.Success ? "compaction-completed" : "compaction-failed",
                    summary: evt.Data.Success
                        ? "Copilot session compaction completed."
                        : "Copilot session compaction failed.",
                    reason: evt.Data.Success ? null : "compaction-error",
                    attributes: Attr(
                        ("success", evt.Data.Success),
                        ("requestId", evt.Data.RequestId),
                        ("serviceRequestId", evt.Data.ServiceRequestId),
                        ("checkpointNumber", evt.Data.CheckpointNumber),
                        ("messagesRemoved", evt.Data.MessagesRemoved),
                        ("tokensRemoved", evt.Data.TokensRemoved),
                        ("preCompactionTokens", evt.Data.PreCompactionTokens),
                        ("postCompactionTokens", evt.Data.PostCompactionTokens),
                        ("errorLength", evt.Data.Error?.Length)));

            /// <summary>
            /// Creates a content-safe event record for session truncation.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionTruncationEventRecord(SessionTruncationEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Health,
                    evt,
                    status: "truncated",
                    summary: "Copilot session context was truncated.",
                    attributes: Attr(
                        ("performedBy", evt.Data.PerformedBy),
                        ("tokenLimit", evt.Data.TokenLimit),
                        ("tokensRemovedDuringTruncation", evt.Data.TokensRemovedDuringTruncation),
                        ("messagesRemovedDuringTruncation", evt.Data.MessagesRemovedDuringTruncation),
                        ("preTruncationTokensInMessages", evt.Data.PreTruncationTokensInMessages),
                        ("postTruncationTokensInMessages", evt.Data.PostTruncationTokensInMessages)));

            /// <summary>
            /// Creates a content-safe event record for session snapshot rewinds.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionSnapshotRewindEventRecord(SessionSnapshotRewindEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.SnapshotRewound,
                    evt,
                    severity: "warning",
                    status: "rewound",
                    summary: $"Session snapshot rewound {FormatCount(evt.Data.EventsRemoved, "event")}.",
                    attributes: Attr(
                        ("eventsRemoved", evt.Data.EventsRemoved),
                        ("upToEventId", evt.Data.UpToEventId)));

            /// <summary>
            /// Creates a content-safe event record for session usage checkpoints.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionUsageCheckpointEventRecord(SessionUsageCheckpointEvent evt)
            {
                var data = JsonUtils.TryGetObjectElement(evt.Data);
                return CreateEventRecord(
                    CopilotSessionEventKinds.Session.UsageCheckpoint,
                    evt,
                    status: "checkpointed",
                    summary: "Session usage checkpoint recorded.",
                    attributes: Attr(
                        ("totalNanoAiu", evt.Data.TotalNanoAiu),
                        ("totalPremiumRequests", JsonUtils.TryGetInt64(
                            data,
                            "totalPremiumRequests",
                            "TotalPremiumRequests"))));
            }

            /// <summary>
            /// Creates a content-safe event record for session context changes.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionContextChangedEventRecord(SessionContextChangedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.ContextChanged,
                    evt,
                    status: "changed",
                    summary: "Session repository context changed.",
                    attributes: Attr(
                        ("cwdHash", HashUtils.GetSha256DigestOrNull(evt.Data.Cwd)),
                        ("gitRootHash", HashUtils.GetSha256DigestOrNull(evt.Data.GitRoot)),
                        ("repositoryHash", HashUtils.GetSha256DigestOrNull(evt.Data.Repository)),
                        ("repositoryHostHash", HashUtils.GetSha256DigestOrNull(evt.Data.RepositoryHost)),
                        ("branchHash", HashUtils.GetSha256DigestOrNull(evt.Data.Branch)),
                        ("baseCommit", evt.Data.BaseCommit),
                        ("headCommit", evt.Data.HeadCommit),
                        ("hostType", evt.Data.HostType?.ToString())));

            /// <summary>
            /// Creates a content-safe event record for SDK task completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionTaskCompletedEventRecord(SessionTaskCompleteEvent evt)
            {
                var failed = evt.Data.Success is false;
                return CreateEventRecord(
                    CopilotSessionEventKinds.Session.TaskCompleted,
                    evt,
                    severity: failed ? "warning" : "info",
                    status: failed ? "failed" : "completed",
                    summary: failed ? "SDK task failed." : "SDK task completed.",
                    reason: failed ? "task-failed" : null,
                    attributes: Attr(
                        ("success", evt.Data.Success),
                        ("summaryLength", evt.Data.Summary?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record when a custom subagent is selected.
            /// </summary>
            private static CopilotSessionEventRecord CreateSubagentSelectedEventRecord(SubagentSelectedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Subagent.Selected,
                    evt,
                    status: "selected",
                    summary: $"Subagent `{GetSubagentDisplayName(evt.Data.AgentDisplayName, evt.Data.AgentName)}` selected",
                    attributes: Attr(
                        ("agentName", evt.Data.AgentName),
                        ("agentDisplayName", evt.Data.AgentDisplayName),
                        ("toolCount", evt.Data.Tools?.Length)));

            /// <summary>
            /// Creates a content-safe event record when the active custom subagent is deselected.
            /// </summary>
            private static CopilotSessionEventRecord CreateSubagentDeselectedEventRecord(SubagentDeselectedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Subagent.Deselected,
                    evt,
                    status: "deselected",
                    summary: "Subagent deselected");

            /// <summary>
            /// Creates a content-bearing event record for subagent start.
            /// </summary>
            private static CopilotSessionEventRecord CreateSubagentStartedEventRecord(
                SubagentStartedEvent evt,
                ToolSubject subject,
                IReadOnlyDictionary<string, CustomAgentConfig> customAgents) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Subagent.Started,
                    evt,
                    severity: "info",
                    status: "started",
                    summary: $"Subagent `{GetSubagentDisplayName(evt.Data.AgentDisplayName, evt.Data.AgentName)}` started",
                    attributes: Attr(
                        ("agentName", evt.Data.AgentName),
                        ("agentDisplayName", evt.Data.AgentDisplayName),
                        ("agentDescription", evt.Data.AgentDescription),
                        ("model", evt.Data.Model),
                        ("toolCallId", evt.Data.ToolCallId)),
                    contentArtifacts: CreateSubagentContentArtifacts(subject, customAgents));

            /// <summary>
            /// Creates a content-safe event record for subagent completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateSubagentCompletedEventRecord(SubagentCompletedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Subagent.Completed,
                    evt,
                    severity: "info",
                    status: "completed",
                    summary: $"Subagent `{GetSubagentDisplayName(evt.Data.AgentDisplayName, evt.Data.AgentName)}` completed",
                    attributes: Attr(
                        ("agentName", evt.Data.AgentName),
                        ("agentDisplayName", evt.Data.AgentDisplayName),
                        ("model", evt.Data.Model),
                        ("toolCallId", evt.Data.ToolCallId),
                        ("duration", evt.Data.Duration),
                        ("totalTokens", evt.Data.TotalTokens),
                        ("totalToolCalls", evt.Data.TotalToolCalls)));

            /// <summary>
            /// Creates a content-safe event record for subagent failure.
            /// </summary>
            private static CopilotSessionEventRecord CreateSubagentFailedEventRecord(SubagentFailedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Subagent.Failed,
                    evt,
                    severity: "warning",
                    status: "failed",
                    summary: $"Subagent `{GetSubagentDisplayName(evt.Data.AgentDisplayName, evt.Data.AgentName)}` failed",
                    reason: "subagent-error",
                    attributes: Attr(
                        ("agentName", evt.Data.AgentName),
                        ("agentDisplayName", evt.Data.AgentDisplayName),
                        ("model", evt.Data.Model),
                        ("toolCallId", evt.Data.ToolCallId),
                        ("duration", evt.Data.Duration),
                        ("totalTokens", evt.Data.TotalTokens),
                        ("totalToolCalls", evt.Data.TotalToolCalls),
                        ("errorLength", evt.Data.Error?.Length)));

            /// <summary>
            /// Creates a content-safe event record for MCP app tool completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateMcpToolCompletedEventRecord(McpAppToolCallCompleteEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.External.McpToolCompleted,
                    evt,
                    severity: evt.Data.Success ? "debug" : "warning",
                    status: evt.Data.Success ? "completed" : "failed",
                    summary: $"MCP tool `{evt.Data.ServerName ?? "unknown"}/{evt.Data.ToolName ?? "unknown"}` {(evt.Data.Success ? "completed" : "failed")}.",
                    reason: evt.Data.Success ? null : "mcp-tool-error",
                    attributes: Attr(
                        ("serverName", evt.Data.ServerName),
                        ("toolName", evt.Data.ToolName),
                        ("success", evt.Data.Success),
                        ("durationMs", evt.Data.DurationMs),
                        ("errorLength", evt.Data.Error?.ToString()?.Length)));

            /// <summary>
            /// Creates a content-safe event record for MCP OAuth requirements.
            /// </summary>
            private static CopilotSessionEventRecord CreateMcpOauthRequiredEventRecord(McpOauthRequiredEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.External.McpOauth,
                    evt,
                    severity: "warning",
                    status: "required",
                    summary: $"{evt.Data.ServerName ?? "MCP server"} requires OAuth.",
                    attributes: Attr(
                        ("requestId", evt.Data.RequestId),
                        ("serverName", evt.Data.ServerName),
                        ("serverUrl", evt.Data.ServerUrl)));

            /// <summary>
            /// Creates a content-safe event record for MCP OAuth completion.
            /// </summary>
            private static CopilotSessionEventRecord CreateMcpOauthCompletedEventRecord(McpOauthCompletedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.External.McpOauth,
                    evt,
                    status: "completed",
                    summary: "MCP OAuth completed.",
                    attributes: Attr(("requestId", evt.Data.RequestId)));

            /// <summary>
            /// Creates a content-safe event record for loaded MCP server summaries.
            /// </summary>
            private static CopilotSessionEventRecord CreateMcpServersLoadedEventRecord(SessionMcpServersLoadedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.External.McpServersLoaded,
                    evt,
                    status: "loaded",
                    summary: "MCP servers loaded.",
                    attributes: Attr(("serversCount", CountOf(evt.Data.Servers))));

            /// <summary>
            /// Creates a content-safe event record for MCP server status changes.
            /// </summary>
            private static CopilotSessionEventRecord CreateMcpServerStatusEventRecord(SessionMcpServerStatusChangedEvent evt)
            {
                var status = evt.Data.Status.ToString();
                var warning = status.Contains("error", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("failed", StringComparison.OrdinalIgnoreCase);
                return CreateEventRecord(
                    CopilotSessionEventKinds.External.McpServerStatus,
                    evt,
                    severity: warning ? "warning" : "debug",
                    status: status,
                    summary: $"MCP server `{evt.Data.ServerName ?? "unknown"}` is {status}.",
                    reason: warning ? status : null,
                    attributes: Attr(
                        ("serverName", evt.Data.ServerName),
                        ("status", status),
                        ("errorLength", evt.Data.Error?.Length)));
            }

            /// <summary>
            /// Creates a content-safe event record for session errors.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionErrorEventRecord(SessionErrorEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Session.Error,
                    evt,
                    severity: "error",
                    status: "error",
                    summary: "Copilot session error.",
                    reason: evt.Data.ErrorCode ?? evt.Data.ErrorType,
                    attributes: Attr(
                        ("errorCode", evt.Data.ErrorCode),
                        ("errorType", evt.Data.ErrorType),
                        ("statusCode", evt.Data.StatusCode),
                        ("providerCallId", evt.Data.ProviderCallId),
                        ("serviceRequestId", evt.Data.ServiceRequestId),
                        ("messageLength", evt.Data.Message?.Length),
                        ("stackLength", evt.Data.Stack?.Length)));

            /// <summary>
            /// Creates the shared event record envelope for a handled SDK event.
            /// </summary>
            private static CopilotSessionEventRecord CreateEventRecord(
                string kind,
                SessionEvent evt,
                string severity = "debug",
                string status = null,
                string summary = null,
                string reason = null,
                IReadOnlyDictionary<string, object> attributes = null,
                IReadOnlyList<CopilotSessionContentArtifact> contentArtifacts = null) =>
                new() {
                    AgentId = evt.AgentId.TrimToNull(),
                    Kind = kind,
                    Severity = severity,
                    Status = status,
                    Summary = summary,
                    Reason = reason,
                    Attributes = AddSourceAttributes(attributes, evt.GetType().Name),
                    ContentArtifacts = contentArtifacts ?? []
                };

            /// <summary>
            /// Creates content artifacts for one subagent launch or lifecycle start.
            /// </summary>
            private static IReadOnlyList<CopilotSessionContentArtifact> CreateSubagentContentArtifacts(
                ToolSubject subject,
                IReadOnlyDictionary<string, CustomAgentConfig> customAgents)
            {
                var artifacts = new List<CopilotSessionContentArtifact>();
                if (subject?.SubagentType is { Length: > 0 } subagentType
                    && customAgents?.TryGetValue(subagentType, out var customAgent) == true
                    && customAgent.Prompt.TrimToNull() is { } instructions) {
                    artifacts.Add(new(
                        CopilotSessionContentRoles.AgentInstructions,
                        instructions));
                }
                if (subject?.SubagentPrompt.TrimToNull() is { } taskPrompt) {
                    artifacts.Add(new(
                        CopilotSessionContentRoles.TaskPrompt,
                        taskPrompt));
                }
                return artifacts;
            }

            /// <summary>
            /// Creates one content artifact when content is present.
            /// </summary>
            private static IReadOnlyList<CopilotSessionContentArtifact> CreateContentArtifacts(
                string role,
                string content) =>
                content.TrimToNull() is { } normalized
                    ? [new(role, normalized)]
                    : [];

            /// <summary>
            /// Adds SDK provenance attributes to every projected event record.
            /// </summary>
            private static IReadOnlyDictionary<string, object> AddSourceAttributes(
                IReadOnlyDictionary<string, object> attributes,
                string sdkEvent)
            {
                var result = new Dictionary<string, object> {
                    ["source"] = "copilot-sdk",
                    ["sdkEvent"] = sdkEvent
                };
                if (attributes is not null) {
                    foreach (var item in attributes) {
                        result[item.Key] = item.Value;
                    }
                }
                return result;
            }

            /// <summary>
            /// Builds a compact attribute map while skipping null values.
            /// </summary>
            private static IReadOnlyDictionary<string, object> Attr(params (string Key, object Value)[] values)
            {
                var result = new Dictionary<string, object>();
                foreach (var (key, value) in values) {
                    if (string.IsNullOrWhiteSpace(key) || value is null) {
                        continue;
                    }
                    result[key] = value;
                }
                return result;
            }

            /// <summary>
            /// Creates a content-safe event record for session tool-resolution updates.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionToolsUpdatedEventRecord(SessionToolsUpdatedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Environment.ToolsUpdated,
                    evt,
                    status: "updated",
                    summary: "Session tools updated.",
                    attributes: Attr(("model", evt.Data.Model)));

            /// <summary>
            /// Creates a content-safe event record for session permission-mode changes.
            /// </summary>
#pragma warning disable GHCP001
            private static CopilotSessionEventRecord CreateSessionPermissionsChangedEventRecord(SessionPermissionsChangedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Environment.PermissionsChanged,
                    evt,
                    status: "changed",
                    summary: "Session permissions changed.",
                    attributes: Attr(
                        ("mode", evt.Data.Mode?.ToString()),
                        ("previousMode", evt.Data.PreviousMode?.ToString())));
#pragma warning restore GHCP001

            /// <summary>
            /// Creates a content-safe event record for loaded session skills.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionSkillsLoadedEventRecord(SessionSkillsLoadedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Environment.SkillsLoaded,
                    evt,
                    status: "loaded",
                    summary: "Session skills loaded.",
                    attributes: Attr(("skillsCount", CountOf(evt.Data.Skills))));

            /// <summary>
            /// Creates a content-safe event record when a skill is invoked.
            /// </summary>
            private static CopilotSessionEventRecord CreateSkillInvokedEventRecord(SkillInvokedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Skill.Invoked,
                    evt,
                    severity: "info",
                    status: "invoked",
                    summary: $"Skill `{evt.Data.Name}` invoked.",
                    attributes: Attr(
                        ("name", evt.Data.Name),
                        ("source", evt.Data.Source),
                        ("trigger", evt.Data.Trigger?.ToString()),
                        ("model", evt.Data.Model),
                        ("pluginName", evt.Data.PluginName),
                        ("pluginVersion", evt.Data.PluginVersion),
                        ("allowedToolCount", evt.Data.AllowedTools?.Length),
                        ("contentLength", evt.Data.Content?.Length),
                        ("descriptionLength", evt.Data.Description?.Length)),
                    contentArtifacts: CreateContentArtifacts(
                        CopilotSessionContentRoles.Skill,
                        evt.Data.Content));

            /// <summary>
            /// Creates a content-safe event record for loaded session extensions.
            /// </summary>
            private static CopilotSessionEventRecord CreateSessionExtensionsLoadedEventRecord(SessionExtensionsLoadedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Environment.ExtensionsLoaded,
                    evt,
                    status: "loaded",
                    summary: "Session extensions loaded.",
                    attributes: Attr(("extensionsCount", CountOf(evt.Data.Extensions))));

            /// <summary>
            /// Creates a content-safe event record for SDK workspace file changes.
            /// </summary>
            private static CopilotSessionEventRecord CreateWorkspaceFileChangedEventRecord(SessionWorkspaceFileChangedEvent evt) =>
                CreateEventRecord(
                    CopilotSessionEventKinds.Workspace.FileChanged,
                    evt,
                    status: evt.Data.Operation.ToString(),
                    summary: "Workspace file changed.",
                    attributes: Attr(
                        ("operation", evt.Data.Operation),
                        ("path", evt.Data.Path)));

            /// <summary>
            /// Counts collection-like SDK payload fields without persisting their contents.
            /// </summary>
            private static int? CountOf<T>(IEnumerable<T> values) => values?.Count();

            /// <summary>
            /// Detects denied/cancelled permission outcomes from SDK result text.
            /// </summary>
            private static bool IsDeniedResult(string result) =>
                result.Contains("denied", StringComparison.OrdinalIgnoreCase)
                || result.Contains("reject", StringComparison.OrdinalIgnoreCase)
                || result.Contains("cancel", StringComparison.OrdinalIgnoreCase);

            /// <summary>
            /// Converts the Compose-facing diff mode into the SDK wire type.
            /// </summary>
#pragma warning disable GHCP001
            private static GitHub.Copilot.Rpc.WorkspaceDiffMode ToSdkWorkspaceDiffMode(WorkspaceDiffMode mode) =>
                mode is WorkspaceDiffMode.Branch
                    ? GitHub.Copilot.Rpc.WorkspaceDiffMode.Branch
                    : GitHub.Copilot.Rpc.WorkspaceDiffMode.Unstaged;
#pragma warning restore GHCP001

            /// <inheritdoc/>
            public async Task SetModelAsync(
                string model,
                ReasoningEffort? reasoningEffort = null,
                CancellationToken cancellationToken = default)
            {
                var reasoningEffortString = ModelDescriptor.GetReasoningEffortToken(reasoningEffort);
                if (!string.IsNullOrWhiteSpace(reasoningEffortString)) {
                    await session.SetModelAsync(
                        model,
                        reasoningEffortString,
                        cancellationToken: cancellationToken);
                }
                else {
                    await session.SetModelAsync(model, cancellationToken);
                }
            }

            /// <inheritdoc/>
            public async ValueTask DisposeAsync()
            {
                var safeSession = Interlocked.Exchange(ref this.session, null);
                if (safeSession is not null) {
                    try {
                        await safeSession.DisposeAsync().AsTask().WaitAsync(cleanupTimeout);
                    }
                    catch (Exception ex) {
                        if (onSessionEvent is null) throw;
                        onSessionEvent(CreateLifecycleEvent(
                            safeSession.SessionId, "detach", "warning", "detach-unconfirmed",
                            "Copilot session detach could not be confirmed; this does not invalidate completed work.", ex));
                    }
                }
            }

            /// <summary>
            /// Buffers SDK events until one send operation owns the session dispatcher.
            /// </summary>
            internal sealed class SessionEventRouter
            {
                /// <summary>
                /// Synchronizes event buffering and subscription changes.
                /// </summary>
                private readonly Lock gate = new();

                /// <summary>
                /// Events observed before a send-local dispatcher is available.
                /// </summary>
                private readonly Queue<SessionEvent> pending = new();

                /// <summary>
                /// Dispatcher owned by the active send operation.
                /// </summary>
                private Action<SessionEvent, bool> handler;

                /// <summary>
                /// Whether queued events are currently replaying.
                /// </summary>
                private bool draining;

                /// <summary>
                /// Whether newly observed events belong to the active send.
                /// </summary>
                private bool active;

                /// <summary>
                /// Receives events from the SDK callback installed during session creation.
                /// </summary>
                internal void Observe(SessionEvent evt)
                {
                    if (evt is null) return;
                    Action<SessionEvent, bool> next;
                    bool isActive;
                    lock (gate) {
                        if (handler is null || draining) {
                            pending.Enqueue(evt);
                            return;
                        }
                        next = handler;
                        isActive = active;
                    }
                    next(evt, isActive);
                }

                /// <summary>
                /// Assigns one send-local dispatcher and replays queued events in arrival order.
                /// </summary>
                internal IDisposable Subscribe(Action<SessionEvent, bool> next)
                {
                    ArgumentNullException.ThrowIfNull(next);
                    lock (gate) {
                        if (handler is not null) {
                            throw new InvalidOperationException("A Copilot session send is already active.");
                        }
                        handler = next;
                        draining = true;
                    }
                    try {
                        while (true) {
                            SessionEvent[] events;
                            lock (gate) {
                                if (pending.Count == 0) {
                                    draining = false;
                                    break;
                                }
                                events = [.. pending];
                                pending.Clear();
                            }
                            foreach (var evt in events) next(evt, false);
                        }
                    }
                    catch {
                        Unsubscribe(next);
                        throw;
                    }
                    return new RouterSubscription(this, next);
                }

                /// <summary>
                /// Marks subsequent events as belonging to the active send.
                /// </summary>
                internal void Activate()
                {
                    lock (gate) {
                        if (handler is null || draining) {
                            throw new InvalidOperationException("A Copilot session send is not ready for activation.");
                        }
                        active = true;
                    }
                }

                /// <summary>
                /// Releases the active send-local dispatcher.
                /// </summary>
                private void Unsubscribe(Action<SessionEvent, bool> current)
                {
                    lock (gate) {
                        if (ReferenceEquals(handler, current)) {
                            handler = null;
                            draining = false;
                            active = false;
                        }
                    }
                }

                /// <summary>
                /// Owns one router subscription.
                /// </summary>
                private sealed class RouterSubscription(
                    SessionEventRouter owner,
                    Action<SessionEvent, bool> handler) : IDisposable
                {
                    /// <summary>
                    /// Router that still owns this subscription.
                    /// </summary>
                    private SessionEventRouter owner = owner;

                    /// <inheritdoc/>
                    public void Dispose() => Interlocked.Exchange(ref owner, null)?.Unsubscribe(handler);
                }
            }
        }
    }

    /// <summary>
    /// Copilot host settings.
    /// </summary>
    public sealed record CopilotHostSettings
    {
        /// <summary>
        /// JSON settings for the <c>copilot</c> block.
        /// </summary>
        internal static JsonSerializerOptions SerializerOptions { get; } = new() {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true
        };

        /// <summary>
        /// Whether workspace and explicit custom instruction sources may be loaded. Default: false.
        /// </summary>
        public bool EnableCustomInstructions { get; init; }

        /// <summary>
        /// Additional directories to search for custom instruction files when instructions are allowed.
        /// </summary>
        public List<string> InstructionDirectories { get; init; } = [];

        /// <summary>
        /// Additional directories to load skills from.
        /// </summary>
        public List<string> SkillDirectories { get; init; } = [];

        /// <summary>
        /// Explicit Open Plugins-format directories to load.
        /// </summary>
        public List<string> PluginDirectories { get; init; } = [];

        /// <summary>
        /// Optional Copilot configuration and state directory override.
        /// </summary>
        public string ConfigDirectory { get; init; }
    }

    /// <summary>
    /// Point-in-time capabilities visible to one configured Copilot host.
    /// </summary>
#pragma warning disable GHCP001
    internal sealed record CopilotHostCapabilitySnapshot
    {
        internal bool Succeeded { get; init; }
        internal IReadOnlyList<CopilotHostCapability> Skills { get; init; } = [];
        internal IReadOnlyList<CopilotHostCapability> Subagents { get; init; } = [];
        internal IReadOnlyDictionary<string, CopilotSubagentDefinition> SubagentDefinitions { get; init; } =
            new Dictionary<string, CopilotSubagentDefinition>(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyDictionary<string, string> SubagentDefinitionErrors { get; init; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyList<CopilotHostCapability> McpServers { get; init; } = [];
        internal IReadOnlyDictionary<string, JsonElement> McpServerConfigs { get; init; } =
            new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyList<string> DiscoveryErrors { get; init; } = [];
    }

    /// <summary>
    /// One discoverable capability name and exact tool invocation identifier.
    /// </summary>
    internal sealed record CopilotHostCapability(
        string Name,
        string InvocationName,
        string Path = null,
        string PluginDirectory = null);

    /// <summary>
    /// Discovered subagent metadata that can be materialized for one execution session.
    /// </summary>
    internal sealed record CopilotSubagentDefinition(
        string Name,
        string DisplayName,
        string Description,
        IReadOnlyList<string> Tools,
        string Prompt,
        string Model)
    {
        /// <summary>
        /// Creates the SDK configuration with the run-wide selected skill set.
        /// </summary>
        internal CustomAgentConfig CreateSessionConfig(IEnumerable<string> selectedSkills)
        {
            var skills = StringUtils.NormalizeDistinctValuesInOrder(
                selectedSkills ?? [],
                StringComparer.Ordinal).ToList();
            return new CustomAgentConfig {
                Name = Name,
                DisplayName = DisplayName,
                Description = Description,
                Tools = Tools is null ? null : [.. Tools],
                Prompt = Prompt,
                Skills = skills.Count > 0 ? skills : null,
                Model = Model
            };
        }
    }

    /// <summary>
    /// Uses the Copilot runtime discovery APIs plus explicit plugin manifests to resolve host capabilities.
    /// </summary>
    internal static class CopilotHostCapabilityDiscovery
    {
        /// <summary>
        /// Caches discovery results for one workspace and host-settings fingerprint.
        /// </summary>
        private static readonly ConcurrentDictionary<string, Lazy<Task<CopilotHostCapabilitySnapshot>>> cache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Provides a capability discovery result for one workspace and host configuration.
        /// </summary>
        internal delegate Task<CopilotHostCapabilitySnapshot> DiscoveryProvider(
            string workspaceDirectory,
            CopilotHostSettings hostSettings,
            CancellationToken cancellationToken);

        /// <summary>
        /// Optional fixed discovery result provider used by tests to avoid machine-dependent SDK discovery.
        /// </summary>
        internal static DiscoveryProvider DiscoverOverride { get; set; }

        /// <summary>
        /// Discovers and caches capabilities for one workspace and host-settings fingerprint.
        /// </summary>
        internal static Task<CopilotHostCapabilitySnapshot> DiscoverAsync(
            string workspaceDirectory,
            CopilotHostSettings hostSettings,
            string resolvedCliPath = null,
            bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            workspaceDirectory = PathUtils.Normalize(workspaceDirectory);
            hostSettings ??= new CopilotHostSettings();
            if (DiscoverOverride is not null) {
                return DiscoverOverride(workspaceDirectory, hostSettings, cancellationToken);
            }
            string key = CreateCacheKey(workspaceDirectory, resolvedCliPath, hostSettings);
            if (refresh) {
                cache.TryRemove(key, out _);
            }
            var lazy = cache.GetOrAdd(
                key,
                _ => new Lazy<Task<CopilotHostCapabilitySnapshot>>(
                    () => DiscoverCoreAsync(workspaceDirectory, resolvedCliPath, hostSettings),
                    LazyThreadSafetyMode.ExecutionAndPublication));
            return cancellationToken.CanBeCanceled
                ? lazy.Value.WaitAsync(cancellationToken)
                : lazy.Value;
        }

        /// <summary>
        /// Clears process-local discovery state for tests.
        /// </summary>
        internal static void Reset()
        {
            cache.Clear();
            DiscoverOverride = null;
        }

        /// <summary>
        /// Runs exact runtime discovery and supplements session-explicit plugin agent directories.
        /// </summary>
        private static async Task<CopilotHostCapabilitySnapshot> DiscoverCoreAsync(
            string workspaceDirectory,
            string resolvedCliPath,
            CopilotHostSettings hostSettings)
        {
            try {
                if (string.IsNullOrWhiteSpace(resolvedCliPath)) {
                    var cliHealth = await CopilotResolver.GetHealthStatusAsync();
                    if (cliHealth.Ready is not true || string.IsNullOrWhiteSpace(cliHealth.Path)) {
                        return new CopilotHostCapabilitySnapshot {
                            DiscoveryErrors = [cliHealth.Error ?? "GitHub Copilot CLI is not ready for capability discovery."]
                        };
                    }
                    resolvedCliPath = cliHealth.Path;
                }
                var pluginCapabilities = DiscoverExplicitPluginCapabilities(
                    workspaceDirectory,
                    hostSettings.PluginDirectories);
                var skillDirectories = hostSettings.SkillDirectories
                    .Concat(pluginCapabilities.SkillDirectories)
                    .Select(path => PathUtils.Normalize(path, workspaceDirectory).TrimToNull())
                    .Where(path => path is not null)
                    .Distinct(PathUtils.PathComparison)
                    .ToList();
                var projectPaths = new List<string> { workspaceDirectory };
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await using var client = new CopilotClient(new CopilotClientOptions {
                    Connection = CopilotResolver.CreateRuntimeConnection(resolvedCliPath),
                    WorkingDirectory = workspaceDirectory
                });
                await client.StartAsync(timeout.Token);
                var skillTask = client.Rpc.Skills.DiscoverAsync(
                    projectPaths: projectPaths,
                    skillDirectories: skillDirectories,
                    excludeHostSkills: false,
                    cancellationToken: timeout.Token);
                var agentTask = client.Rpc.Agents.DiscoverAsync(
                    projectPaths: projectPaths,
                    excludeHostAgents: false,
                    cancellationToken: timeout.Token);
                var mcpTask = client.Rpc.Mcp.DiscoverAsync(
                    workingDirectory: workspaceDirectory,
                    cancellationToken: timeout.Token);
                var mcpConfigTask = client.Rpc.Mcp.Config.ListAsync(timeout.Token);
                await Task.WhenAll(skillTask, agentTask, mcpTask, mcpConfigTask);
                var skillResult = await skillTask;
                var agentResult = await agentTask;
                var mcpResult = await mcpTask;
                var mcpConfigResult = await mcpConfigTask;
                var sdkSkills = (skillResult.Skills ?? [])
                    .Where(skill => skill.Enabled && !string.IsNullOrWhiteSpace(skill.Name))
                    .Select(skill => CreateSkillCapability(
                        skill.Name,
                        skill.Path))
                    .ToList();
                var skills = sdkSkills
                    .Concat(pluginCapabilities.Skills)
                    .DistinctBy(skill => skill.InvocationName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var sdkSubagents = new List<CopilotHostCapability>();
                var subagentDefinitions = new Dictionary<string, CopilotSubagentDefinition>(
                    StringComparer.OrdinalIgnoreCase);
                var subagentDefinitionErrors = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var agent in agentResult.Agents ?? []) {
                    if (agent.Source == AgentInfoSource.Remote
                        || (string.IsNullOrWhiteSpace(agent.Name)
                            && string.IsNullOrWhiteSpace(agent.Id))) {
                        continue;
                    }
                    var capability = CreateAgentCapability(agent, workspaceDirectory);
                    sdkSubagents.Add(capability);
                    if (capability.Path is null || capability.PluginDirectory is not null) {
                        continue;
                    }
                    try {
                        subagentDefinitions[capability.InvocationName] =
                            CreateSubagentDefinition(agent, capability);
                    }
                    catch (Exception ex) when (ex is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException) {
                        subagentDefinitionErrors[capability.InvocationName] = ex.Message;
                    }
                }
                var subagents = sdkSubagents
                    .Concat(pluginCapabilities.Subagents)
                    .DistinctBy(agent => agent.InvocationName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var mcpServers = (mcpResult.Servers ?? [])
                    .Where(server => server.Enabled && !string.IsNullOrWhiteSpace(server.Name))
                    .Select(server => CreateCapability(server.Name, server.Name))
                    .Concat(pluginCapabilities.McpServers)
                    .DistinctBy(server => server.InvocationName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var mcpServerConfigs = new Dictionary<string, JsonElement>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var entry in mcpConfigResult.Servers ?? new Dictionary<string, JsonElement>()) {
                    mcpServerConfigs[entry.Key] = entry.Value.Clone();
                }
                foreach (var entry in pluginCapabilities.McpServerConfigs) {
                    mcpServerConfigs[entry.Key] = entry.Value.Clone();
                }
                return new CopilotHostCapabilitySnapshot {
                    Succeeded = true,
                    Skills = skills,
                    Subagents = subagents,
                    SubagentDefinitions = subagentDefinitions,
                    SubagentDefinitionErrors = subagentDefinitionErrors,
                    McpServers = mcpServers,
                    McpServerConfigs = mcpServerConfigs,
                    DiscoveryErrors = [.. (skillResult.Errors ?? []), .. pluginCapabilities.Errors]
                };
            }
            catch (Exception ex) {
                return new CopilotHostCapabilitySnapshot {
                    DiscoveryErrors = [$"{ex.GetType().Name}: {ex.GetBaseException().Message}"]
                };
            }
        }

        /// <summary>
        /// Reads capabilities from explicit Open Plugins-format directories supplied to SDK sessions.
        /// </summary>
        private static ExplicitPluginCapabilities DiscoverExplicitPluginCapabilities(
            string workspaceDirectory,
            IEnumerable<string> pluginDirectories)
        {
            var skillDirectories = new List<string>();
            var skills = new List<CopilotHostCapability>();
            var subagents = new List<CopilotHostCapability>();
            var mcpServers = new List<CopilotHostCapability>();
            var mcpServerConfigs = new Dictionary<string, JsonElement>(
                StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            foreach (string configuredPath in pluginDirectories ?? []) {
                string pluginDirectory = PathUtils.Normalize(
                    configuredPath,
                    workspaceDirectory).TrimToNull();
                string manifestPath = pluginDirectory is null
                    ? null
                    : Path.Combine(pluginDirectory, "plugin.json");
                if (manifestPath is null || !File.Exists(manifestPath)) {
                    errors.Add($"Plugin manifest was not found for `{configuredPath}`.");
                    continue;
                }
                try {
                    using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    string pluginName = ReadManifestName(document.RootElement)
                        ?? Path.GetFileName(pluginDirectory);
                    foreach (string relativePath in ReadManifestPaths(document.RootElement, "skills")) {
                        string skillDirectory = PathUtils.Normalize(relativePath, pluginDirectory);
                        skillDirectories.Add(skillDirectory);
                        if (!Directory.Exists(skillDirectory)) {
                            errors.Add($"Plugin skill directory was not found: `{skillDirectory}`.");
                            continue;
                        }
                        foreach (string skillPath in Directory.EnumerateFiles(
                            skillDirectory,
                            "SKILL.md",
                            SearchOption.AllDirectories)) {
                            string name = ReadFrontmatterName(
                                skillPath,
                                Path.GetFileName(Path.GetDirectoryName(skillPath)));
                            if (!string.IsNullOrWhiteSpace(name)) {
                                skills.Add(new CopilotHostCapability(
                                    name,
                                    $"{pluginName}:{name}",
                                    skillPath,
                                    pluginDirectory));
                            }
                        }
                    }
                    foreach (string relativePath in ReadManifestPaths(document.RootElement, "agents")) {
                        string agentDirectory = PathUtils.Normalize(relativePath, pluginDirectory);
                        if (!Directory.Exists(agentDirectory)) {
                            errors.Add($"Plugin agent directory was not found: `{agentDirectory}`.");
                            continue;
                        }
                        foreach (string agentPath in Directory.EnumerateFiles(
                            agentDirectory,
                            "*.agent.md",
                            SearchOption.AllDirectories)) {
                            string name = ReadFrontmatterName(
                                agentPath,
                                Path.GetFileName(agentPath)[..^".agent.md".Length]);
                            if (!string.IsNullOrWhiteSpace(name)) {
                                subagents.Add(new CopilotHostCapability(
                                    name,
                                    $"{pluginName}:{name}",
                                    agentPath,
                                    pluginDirectory));
                            }
                        }
                    }
                    if (document.RootElement.TryGetProperty("mcpServers", out var mcpProperty)
                        && mcpProperty.ValueKind is JsonValueKind.Object) {
                        foreach (var server in mcpProperty.EnumerateObject()) {
                            mcpServers.Add(CreateCapability(
                                server.Name,
                                server.Name,
                                pluginDirectory: pluginDirectory));
                            mcpServerConfigs[server.Name] = server.Value.Clone();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
                    errors.Add($"Plugin `{configuredPath}` could not be inspected: {ex.Message}");
                }
            }
            return new ExplicitPluginCapabilities(
                skillDirectories,
                skills,
                subagents,
                mcpServers,
                mcpServerConfigs,
                errors);
        }

        /// <summary>
        /// Creates a capability descriptor from an SDK-discovered skill.
        /// </summary>
        private static CopilotHostCapability CreateSkillCapability(
            string name,
            string path)
        {
            string invocationName = name.TrimToNull();
            if (!invocationName.Contains(':', StringComparison.Ordinal)) {
                string pluginName = ReadNearestPluginName(path);
                if (pluginName is not null) {
                    invocationName = $"{pluginName}:{invocationName}";
                }
            }
            return CreateCapability(name, invocationName, path);
        }

        /// <summary>
        /// Creates one discovered subagent capability descriptor.
        /// </summary>
        internal static CopilotHostCapability CreateAgentCapability(
            AgentInfo agent,
            string workspaceDirectory)
        {
            ArgumentNullException.ThrowIfNull(agent, nameof(agent));
            string path = agent.Path.TrimToNull();
            if (path is not null) {
                path = PathUtils.Normalize(path, workspaceDirectory);
            }
            return CreateCapability(agent.Name, agent.Id, path);
        }

        /// <summary>
        /// Creates one session-independent discovered subagent definition.
        /// </summary>
        internal static CopilotSubagentDefinition CreateSubagentDefinition(
            AgentInfo agent,
            CopilotHostCapability capability)
        {
            ArgumentNullException.ThrowIfNull(agent, nameof(agent));
            ArgumentNullException.ThrowIfNull(capability, nameof(capability));
            string path = capability.Path.TrimToNull()
                ?? throw new InvalidDataException("The subagent path is missing.");
            return new CopilotSubagentDefinition(
                capability.InvocationName,
                agent.DisplayName.TrimToNull() ?? capability.Name,
                agent.Description.TrimToNull(),
                agent.Tools is null
                    ? null
                    : [.. StringUtils.NormalizeDistinctValuesInOrder(
                        agent.Tools,
                        StringComparer.Ordinal)],
                ReadAgentPrompt(path),
                agent.Model.TrimToNull());
        }

        /// <summary>
        /// Creates a shared logical-name and invocation-name descriptor.
        /// </summary>
        private static CopilotHostCapability CreateCapability(
            string name,
            string invocationName,
            string path = null,
            string pluginDirectory = null)
        {
            invocationName = invocationName.TrimToNull() ?? name.TrimToNull();
            name = name.TrimToNull() ?? invocationName;
            int separator = name.LastIndexOf(':');
            name = separator >= 0 && separator < name.Length - 1
                ? name[(separator + 1)..]
                : name;
            pluginDirectory ??= ReadNearestPluginDirectory(path);
            return new CopilotHostCapability(
                name,
                invocationName,
                path,
                pluginDirectory);
        }

        /// <summary>
        /// Finds the nearest plugin manifest owning one SDK-discovered capability path.
        /// </summary>
        private static string ReadNearestPluginName(string path)
        {
            string pluginDirectory = ReadNearestPluginDirectory(path);
            if (pluginDirectory is null) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(pluginDirectory, "plugin.json")));
            return ReadManifestName(document.RootElement);
        }

        /// <summary>
        /// Finds the nearest plugin directory owning one discovered capability path.
        /// </summary>
        private static string ReadNearestPluginDirectory(string path)
        {
            path = path.TrimToNull();
            if (path is null) return null;
            var directory = File.Exists(path)
                ? new FileInfo(path).Directory
                : new DirectoryInfo(path);
            while (directory is not null) {
                string manifestPath = Path.Combine(directory.FullName, "plugin.json");
                if (File.Exists(manifestPath)) {
                    return directory.FullName;
                }
                directory = directory.Parent;
            }
            return null;
        }

        /// <summary>
        /// Reads the plugin namespace used by the task tool.
        /// </summary>
        private static string ReadManifestName(JsonElement manifest)
        {
            if (!manifest.TryGetProperty("name", out var property)
                || property.ValueKind is not JsonValueKind.String) {
                return null;
            }
            return property.GetString().TrimToNull();
        }

        /// <summary>
        /// Reads one string or string-array path field from an Open Plugin manifest.
        /// </summary>
        private static IEnumerable<string> ReadManifestPaths(JsonElement manifest, string propertyName)
        {
            if (!manifest.TryGetProperty(propertyName, out var property)) {
                return [];
            }
            if (property.ValueKind == JsonValueKind.String) {
                string value = property.GetString();
                return string.IsNullOrWhiteSpace(value) ? [] : [value];
            }
            if (property.ValueKind == JsonValueKind.Array) {
                return [.. property.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    .Where(value => !string.IsNullOrWhiteSpace(value))];
            }
            return [];
        }

        /// <summary>
        /// Reads the YAML-frontmatter name used by the Copilot agent runtime.
        /// </summary>
        private static string ReadFrontmatterName(string path, string fallback)
        {
            using var reader = File.OpenText(path);
            if (!string.Equals(reader.ReadLine()?.Trim(), "---", StringComparison.Ordinal)) {
                return fallback;
            }
            string line;
            while ((line = reader.ReadLine()) is not null && !string.Equals(line.Trim(), "---", StringComparison.Ordinal)) {
                int separator = line.IndexOf(':');
                if (separator <= 0 || !string.Equals(line[..separator].Trim(), "name", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                return line[(separator + 1)..].Trim().Trim('"', '\'').TrimToNull() ?? fallback;
            }
            return fallback;
        }

        /// <summary>
        /// Reads the executable prompt body from one standalone custom-agent definition.
        /// </summary>
        private static string ReadAgentPrompt(string path)
        {
            string contents = File.ReadAllText(path);
            using var reader = new StringReader(contents);
            string firstLine = reader.ReadLine();
            if (!string.Equals(firstLine?.Trim(), "---", StringComparison.Ordinal)) {
                string prompt = contents.TrimToNull();
                return prompt ?? throw new InvalidDataException("The agent prompt body is empty.");
            }
            string line;
            while ((line = reader.ReadLine()) is not null
                && !string.Equals(line.Trim(), "---", StringComparison.Ordinal)) {
            }
            if (line is null) {
                throw new InvalidDataException("The agent YAML frontmatter is not terminated.");
            }
            string body = reader.ReadToEnd().TrimToNull();
            return body ?? throw new InvalidDataException("The agent prompt body is empty.");
        }

        /// <summary>
        /// Builds a stable process-cache key from settings that affect runtime discovery.
        /// </summary>
        private static string CreateCacheKey(
            string workspaceDirectory,
            string resolvedCliPath,
            CopilotHostSettings settings) =>
            string.Join(
                '\u001f',
                workspaceDirectory,
                string.Join('\u001e', settings.SkillDirectories ?? []),
                string.Join('\u001e', settings.PluginDirectories ?? []),
                resolvedCliPath.TrimToNull() ?? string.Empty);

        private sealed record ExplicitPluginCapabilities(
            IReadOnlyList<string> SkillDirectories,
            IReadOnlyList<CopilotHostCapability> Skills,
            IReadOnlyList<CopilotHostCapability> Subagents,
            IReadOnlyList<CopilotHostCapability> McpServers,
            IReadOnlyDictionary<string, JsonElement> McpServerConfigs,
            IReadOnlyList<string> Errors);
    }
#pragma warning restore GHCP001

    /// <summary>
    /// Resolves the required Copilot CLI, downloading and caching it as necessary.
    /// </summary>
    internal static class CopilotResolver
    {
        internal enum InstallPhase
        {
            CheckingCache,
            CheckingPath,
            Downloading,
            Extracting,
            Ready,
            Failed
        }

        internal sealed record InstallStatus
        {
            internal InstallPhase Phase { get; init; }
            internal bool IsUpdate { get; init; }
            internal string RequiredVersion { get; init; }
            internal string StatusMessage { get; init; }
            internal double? ProgressPercentage { get; init; }
            internal long? BytesReceived { get; init; }
            internal long? TotalBytes { get; init; }
            internal double? BytesPerSecond { get; init; }
            internal string ErrorMessage { get; init; }
        }

        /// <summary>
        /// Cached result of the Copilot CLI readiness probe.
        /// </summary>
        internal sealed record CliHealthStatus
        {
            internal string Path { get; init; }
            internal string Version { get; init; }
            internal bool? Ready { get; init; }
            internal string Error { get; init; }
        }

        /// <summary>
        /// The default npm registry used for Copilot CLI downloads.
        /// </summary>
        private const string DefaultCliRegistryUrl = "https://registry.npmjs.org";

        /// <summary>
        /// Official GitHub repository used for release archive fallback.
        /// </summary>
        private const string CliReleaseBaseUrl = "https://github.com/github/copilot-cli/releases/download";

        /// <summary>
        /// Flag that disables loader-based version redirection.
        /// </summary>
        internal const string NoAutoUpdateCliArg = "--no-auto-update";

        /// <summary>
        /// Starts a private runtime without inherited OTel exporter settings.
        /// </summary>
        internal static StdioRuntimeConnection CreateRuntimeConnection(
            string path,
            IList<string> args = null)
        {
            var connection = RuntimeConnection.ForStdio(
                path: path,
                args: [NoAutoUpdateCliArg, .. args ?? []]);
            connection.Environment = CreateRuntimeEnvironment();
            return connection;
        }

        /// <summary>
        /// Preserves process settings except telemetry exporter configuration.
        /// </summary>
        private static Dictionary<string, string> CreateRuntimeEnvironment()
        {
            var environment = new Dictionary<string, string>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables()) {
                var name = (string)entry.Key;
                if (!name.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("COPILOT_OTEL_", StringComparison.OrdinalIgnoreCase)) {
                    environment[name] = (string)entry.Value;
                }
            }
            environment["COPILOT_OTEL_ENABLED"] = "false";
            environment["OTEL_SDK_DISABLED"] = "true";
            return environment;
        }

        /// <summary>
        /// Minimum age of an unavailable CLI result before another probe.
        /// </summary>
        private const long UnavailableCliHealthRefreshIntervalMilliseconds = 30_000;

        /// <summary>
        /// Minimum age of a ready CLI result before a full readiness probe.
        /// </summary>
        private const long ReadyCliHealthRefreshIntervalMilliseconds = 5 * 60_000;

        /// <summary>
        /// Synchronizes startup of the process-wide CLI health probe.
        /// </summary>
        private static readonly Lock CliHealthLock = new();

        /// <summary>
        /// Current process-wide CLI health result.
        /// </summary>
        private static CliHealthStatus cliHealth = new();

        /// <summary>
        /// Background CLI health probe task.
        /// </summary>
        private static Task cliHealthTask;

        /// <summary>
        /// Monotonic time when the current CLI health result was recorded.
        /// </summary>
        private static long cliHealthCheckedAtMilliseconds;

        /// <summary>
        /// Starts the process-wide CLI health probe without blocking the caller.
        /// </summary>
        internal static void StartHealthProbe() => _ = GetOrStartHealthProbe();

        /// <summary>
        /// Returns the latest cached CLI health result.
        /// </summary>
        internal static CliHealthStatus GetHealthStatus()
        {
            lock (CliHealthLock) {
                return cliHealth;
            }
        }

        /// <summary>
        /// Waits for the process-wide CLI readiness probe and returns its cached result.
        /// </summary>
        internal static async Task<CliHealthStatus> GetHealthStatusAsync()
        {
            await GetOrStartHealthProbe();
            return GetHealthStatus();
        }

        /// <summary>
        /// Clears the process-wide CLI health result so the next read probes again.
        /// </summary>
        internal static void InvalidateHealthStatus()
        {
            lock (CliHealthLock) {
                cliHealthTask = null;
                cliHealth = new();
                cliHealthCheckedAtMilliseconds = 0;
            }
        }

        /// <summary>
        /// Returns the current probe or starts one when the cached result requires revalidation.
        /// </summary>
        private static Task GetOrStartHealthProbe()
        {
            lock (CliHealthLock) {
                if (ShouldStartHealthProbe()) {
                    cliHealthTask = ProbeCliHealthAsync();
                }
                return cliHealthTask;
            }
        }

        /// <summary>
        /// Reports whether the cached CLI health result requires a fresh probe.
        /// </summary>
        private static bool ShouldStartHealthProbe()
        {
            if (cliHealthTask is null) {
                return true;
            }
            if (!cliHealthTask.IsCompleted) {
                return false;
            }
            if (cliHealth.Ready is true
                && (string.IsNullOrWhiteSpace(cliHealth.Path) || !File.Exists(cliHealth.Path))) {
                return true;
            }
            long refreshInterval = cliHealth.Ready is true
                ? ReadyCliHealthRefreshIntervalMilliseconds
                : UnavailableCliHealthRefreshIntervalMilliseconds;
            return Environment.TickCount64 - cliHealthCheckedAtMilliseconds >= refreshInterval;
        }

        /// <summary>
        /// Resolves, starts, and pings the required CLI without downloading it.
        /// </summary>
        private static async Task ProbeCliHealthAsync()
        {
            string cliPath = null;
            string version = null;
            try {
                var requiredVersion = GetCliVersion();
                var platform = GetCliPlatformPackageName();
                var cachedPath = GetCachedCliPath(requiredVersion, platform);
                cliPath = File.Exists(cachedPath)
                    ? cachedPath
                    : await ProcessUtils.FindCommandPathAsync(Copilot.CopilotCliName, TimeSpan.FromSeconds(10));
                if (string.IsNullOrWhiteSpace(cliPath)) {
                    SetHealthStatus(new CliHealthStatus {
                        Ready = false,
                        Error = $"GitHub Copilot CLI {requiredVersion} is not available."
                    });
                    return;
                }
                version = await GetInstalledCliVersionAsync(cliPath, TimeSpan.FromSeconds(10));
                if (!VersionsMatch(version, requiredVersion)) {
                    SetHealthStatus(new CliHealthStatus {
                        Path = cliPath,
                        Version = version,
                        Ready = false,
                        Error = version is null
                            ? $"GitHub Copilot CLI at `{cliPath}` did not report a version."
                            : $"GitHub Copilot CLI {version} does not match required version {requiredVersion}."
                    });
                    return;
                }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var client = new CopilotClient(new CopilotClientOptions {
                    Connection = CreateRuntimeConnection(cliPath)
                });
                await client.StartAsync(timeout.Token);
                await client.PingAsync("compose-dashboard-health", timeout.Token);
                SetHealthStatus(new CliHealthStatus {
                    Path = cliPath,
                    Version = version,
                    Ready = true
                });
            }
            catch (Exception ex) {
                SetHealthStatus(new CliHealthStatus {
                    Path = cliPath,
                    Version = version,
                    Ready = false,
                    Error = ex.GetBaseException().Message
                });
            }
        }

        /// <summary>
        /// Replaces the cached CLI health result.
        /// </summary>
        private static void SetHealthStatus(CliHealthStatus status)
        {
            lock (CliHealthLock) {
                cliHealth = status;
                cliHealthCheckedAtMilliseconds = Environment.TickCount64;
            }
        }

        /// <summary>
        /// Resolves a usable Copilot CLI path, downloading the required version if needed.
        /// </summary>
        internal static async Task<string> TryInstallCliIfNeededAsync(
            string dataRoot = null,
            string artifactDirectory = null,
            Action<InstallStatus> onStatusChanged = null,
            bool allowPathFallback = true,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            var diagnostics = new Diagnostics(artifactDirectory, logger ?? NullLogger.Instance);
            string requiredVersion = GetCliVersion();
            if (string.IsNullOrWhiteSpace(requiredVersion)) {
                throw new InvalidOperationException("Compose does not contain the required Copilot CLI version metadata.");
            }
            string platform = GetCliPlatformPackageName();
            if (string.IsNullOrWhiteSpace(platform)) {
                throw new PlatformNotSupportedException("This platform is not supported by the Copilot CLI bootstrapper.");
            }
            bool isUpdate = HasOtherCachedCliVersion(requiredVersion, dataRoot);
            string cachedCliPath = GetCachedCliPath(requiredVersion, platform, dataRoot);
            bool cachedExists = File.Exists(cachedCliPath ?? "");
            diagnostics.Log("init",
                $"required={requiredVersion}, platform={platform}, isUpdate={isUpdate}, " +
                $"cachedPath={cachedCliPath}, exists={cachedExists}, cacheRoot={GetCliCacheRoot(dataRoot)}");
            // List cache root contents for diagnostics.
            try {
                string cacheRoot = GetCliCacheRoot(dataRoot);
                if (Directory.Exists(cacheRoot)) {
                    var dirs = Directory.EnumerateDirectories(cacheRoot).Select(Path.GetFileName);
                    diagnostics.Log("init", $"cacheRoot contents: [{string.Join(", ", dirs)}]");
                }
            }
            catch { }
            ReportStatus(onStatusChanged, InstallPhase.CheckingCache, requiredVersion, "Checking cached GitHub Copilot CLI...");
            if (!string.IsNullOrWhiteSpace(cachedCliPath) && cachedExists) {
                diagnostics.Log("cache_check", "cached binary exists, running version check");
                string cachedVersion = await GetInstalledCliVersionAsync(cachedCliPath);
                diagnostics.Log("cache_check",
                    $"version={cachedVersion ?? "(null)"}, matches={VersionsMatch(cachedVersion, requiredVersion)}");
                if (VersionsMatch(cachedVersion, requiredVersion)) {
                    diagnostics.Log("done", "returning cached path");
                    ReportStatus(onStatusChanged, InstallPhase.Ready, requiredVersion, null);
                    return cachedCliPath;
                }
            }
            if (allowPathFallback) {
                ReportStatus(onStatusChanged, InstallPhase.CheckingPath, requiredVersion, "Checking GitHub Copilot CLI on PATH...");
                var pathCandidates = await ProcessUtils.FindCommandPathsAsync(Copilot.CopilotCliName, TimeSpan.FromSeconds(10));
                diagnostics.Log("path_check", $"candidates=[{string.Join(", ", pathCandidates)}]");
                foreach (string pathCli in pathCandidates) {
                    string pathVersion = await GetInstalledCliVersionAsync(pathCli, TimeSpan.FromSeconds(10));
                    diagnostics.Log("path_check",
                        $"path={pathCli}, version={pathVersion ?? "(null)"}, matches={VersionsMatch(pathVersion, requiredVersion)}");
                    if (VersionsMatch(pathVersion, requiredVersion)) {
                        diagnostics.Log("done", "returning PATH binary");
                        ReportStatus(onStatusChanged, InstallPhase.Ready, requiredVersion, null);
                        return pathCli;
                    }
                    if (!string.IsNullOrWhiteSpace(pathVersion)) {
                        isUpdate = true;
                    }
                }
            }
            diagnostics.Log("download", "proceeding to download");
            try {
                string downloadedCliPath = await DownloadCliIfNeededAsync(
                    requiredVersion, platform, dataRoot, isUpdate, onStatusChanged, diagnostics, cancellationToken);
                diagnostics.Log("done", $"install complete: {downloadedCliPath}");
                ReportStatus(onStatusChanged, InstallPhase.Ready, requiredVersion, null);
                return downloadedCliPath;
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (Exception ex) {
                diagnostics.Log("error", "install failed", ex);
                diagnostics.Flush();
                string detail = ex is IOException
                    ? $"{ex.GetType().Name}: {ex.Message}"
                    : ex.Message;
                diagnostics.LogError(ex, "Failed to install GitHub Copilot CLI");
                ReportStatus(onStatusChanged, InstallPhase.Failed, requiredVersion, "Failed to install GitHub Copilot CLI.",
                    isUpdate: isUpdate, errorMessage: detail);
                return null;
            }
        }

        /// <summary>
        /// Downloads and extracts the required Copilot CLI version into the user cache.
        /// </summary>
        private static async Task<string> DownloadCliIfNeededAsync(
            string requiredVersion,
            string platform,
            string dataRoot,
            bool isUpdate,
            Action<InstallStatus> onStatusChanged,
            Diagnostics diagnostics,
            CancellationToken cancellationToken)
        {
            string cacheDirectory = GetCliCacheDirectory(requiredVersion, platform, dataRoot);
            string cliPath = GetCachedCliPath(requiredVersion, platform, dataRoot);
            string downloadUrl = GetCliDownloadUrl(platform: platform, version: requiredVersion);
            if (string.IsNullOrWhiteSpace(cacheDirectory) || string.IsNullOrWhiteSpace(cliPath) || string.IsNullOrWhiteSpace(downloadUrl)) {
                throw new InvalidOperationException("Compose could not determine the Copilot CLI download paths.");
            }
            diagnostics.Log("reset", $"target={cacheDirectory}");
            await ResetCacheDirectoriesAsync(
                requiredVersion,
                platform,
                dataRoot,
                diagnostics,
                cancellationToken);
            string archivePath = Path.Combine(cacheDirectory, "copilot.tgz");
            bool stripTopLevelDirectory = true;
            diagnostics.Log("download", $"url={downloadUrl}, dest={archivePath}");
            ReportStatus(onStatusChanged, InstallPhase.Downloading, requiredVersion, "Downloading archive...", isUpdate: isUpdate);
            Action<HttpUtils.DownloadProgress> reportProgress = progress => {
                double? percentage = progress.TotalBytes.HasValue && progress.TotalBytes.Value > 0
                    ? (double)progress.BytesReceived / progress.TotalBytes.Value * 100d
                    : null;
                ReportStatus(
                    onStatusChanged,
                    InstallPhase.Downloading,
                    requiredVersion,
                    progress.TotalBytes.HasValue ? "Downloading archive..." : "Downloading archive (size unknown)...",
                    isUpdate: isUpdate,
                    progressPercentage: percentage,
                    bytesReceived: progress.BytesReceived,
                    totalBytes: progress.TotalBytes,
                    bytesPerSecond: progress.BytesPerSecond);
            };
            try {
                await HttpUtils.DownloadFileAsync(
                    url: downloadUrl,
                    destinationPath: archivePath,
                    timeout: TimeSpan.FromMinutes(10),
                    onProgress: reportProgress,
                    cancellationToken: cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (Exception ex) {
                diagnostics.Log("download", "npm archive download failed; trying GitHub release fallback", ex);
                archivePath = await DownloadVerifiedReleaseArchiveAsync(
                    requiredVersion,
                    platform,
                    cacheDirectory,
                    reportProgress,
                    diagnostics,
                    cancellationToken);
                stripTopLevelDirectory = false;
            }
            long archiveSize = File.Exists(archivePath) ? new FileInfo(archivePath).Length : 0;
            diagnostics.Log("extract", $"archiveSize={archiveSize}, dest={cacheDirectory}");
            ReportStatus(onStatusChanged, InstallPhase.Extracting, requiredVersion, "Extracting archive...", isUpdate: isUpdate,
                progressPercentage: 100, bytesReceived: 0, totalBytes: null, bytesPerSecond: null);
            await ExtractCliArchiveAsync(archivePath, cacheDirectory, stripTopLevelDirectory, diagnostics);
            diagnostics.Log("verify", $"binaryExists={File.Exists(cliPath)}, path={cliPath}");
            if (!File.Exists(cliPath)) {
                throw new InvalidOperationException($"Failed to extract Copilot CLI binary to `{cliPath}`.");
            }
            string installedVersion = await GetInstalledCliVersionAsync(cliPath);
            diagnostics.Log("verify",
                $"installedVersion={installedVersion ?? "(null)"}, matches={VersionsMatch(installedVersion, requiredVersion)}");
            if (!VersionsMatch(installedVersion, requiredVersion)) {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(installedVersion)
                    ? $"Downloaded Copilot CLI at `{cliPath}` did not report a version."
                    : $"Downloaded Copilot CLI version `{installedVersion}` did not match required version `{requiredVersion}`.");
            }
            return cliPath;
        }

        /// <summary>
        /// Downloads an exact-version archive from GitHub Releases and verifies its published SHA-256 digest.
        /// </summary>
        private static async Task<string> DownloadVerifiedReleaseArchiveAsync(
            string version,
            string platform,
            string cacheDirectory,
            Action<HttpUtils.DownloadProgress> onProgress,
            Diagnostics diagnostics,
            CancellationToken cancellationToken)
        {
            string archiveName = GetCliReleaseArchiveName(platform);
            string releaseUrl = GetCliReleaseAssetUrl(version, archiveName);
            string checksumsUrl = GetCliReleaseAssetUrl(version, "SHA256SUMS.txt");
            string archivePath = Path.Combine(cacheDirectory, archiveName);
            string checksumsPath = Path.Combine(cacheDirectory, "SHA256SUMS.txt");
            diagnostics.Log("download_fallback", $"checksums={checksumsUrl}, archive={releaseUrl}");
            try {
                await HttpUtils.DownloadFileAsync(
                    checksumsUrl,
                    checksumsPath,
                    timeout: TimeSpan.FromMinutes(1),
                    cancellationToken: cancellationToken);
                string expectedHash = ParseReleaseChecksum(await File.ReadAllTextAsync(checksumsPath, cancellationToken), archiveName);
                if (string.IsNullOrWhiteSpace(expectedHash)) {
                    throw new InvalidDataException($"GitHub release checksums did not contain `{archiveName}`.");
                }
                await HttpUtils.DownloadFileAsync(
                    releaseUrl,
                    archivePath,
                    timeout: TimeSpan.FromMinutes(10),
                    onProgress: onProgress,
                    cancellationToken: cancellationToken);
                string actualHash;
                await using (var archive = File.OpenRead(archivePath)) {
                    actualHash = HashUtils.GetSha256Digest(archive);
                }
                string expectedDigest = "sha256:" + expectedHash;
                diagnostics.Log("download_fallback", $"expected={expectedDigest}, actual={actualHash}");
                if (!string.Equals(actualHash, expectedDigest, StringComparison.OrdinalIgnoreCase)) {
                    File.Delete(archivePath);
                    throw new InvalidDataException($"GitHub release archive checksum did not match for `{archiveName}`.");
                }
                return archivePath;
            }
            finally {
                if (File.Exists(checksumsPath)) {
                    File.Delete(checksumsPath);
                }
            }
        }

        /// <summary>
        /// Removes stale cached Copilot CLI versions and resets the target cache directory.
        /// </summary>
        private static async Task ResetCacheDirectoriesAsync(
            string requiredVersion,
            string platform,
            string dataRoot,
            Diagnostics diagnostics,
            CancellationToken cancellationToken)
        {
            string cacheRoot = GetCliCacheRoot(dataRoot);
            if (Directory.Exists(cacheRoot)) {
                // Snapshot the directory list to avoid directories deleted/renamed mid-iteration.
                string[] versionDirectories;
                try {
                    versionDirectories = Directory.GetDirectories(cacheRoot);
                }
                catch {
                    versionDirectories = [];
                }
                foreach (string versionDirectory in versionDirectories) {
                    string versionName = Path.GetFileName(versionDirectory);
                    if (string.Equals(versionName, requiredVersion, StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    await TryDeleteDirectoryWithRetryAsync(
                        versionDirectory,
                        diagnostics,
                        cancellationToken);
                }
                // Clean up stale files left over from prior failed installs.
                CleanStaleDownloadArtifacts(cacheRoot, diagnostics);
            }
            string cacheDirectory = GetCliCacheDirectory(requiredVersion, platform, dataRoot);
            if (Directory.Exists(cacheDirectory)) {
                if (!await TryDeleteDirectoryWithRetryAsync(
                    cacheDirectory,
                    diagnostics,
                    cancellationToken)) {
                    // Rename the parent version directory aside so a completely fresh path can be created.
                    string versionDirectory = Path.Combine(cacheRoot, requiredVersion);
                    TryRenameLockedDirectory(versionDirectory, diagnostics);
                }
            }
            diagnostics.Log("reset", $"creating dir: {cacheDirectory}");
            Directory.CreateDirectory(cacheDirectory);
        }

        /// <summary>
        /// Attempts to delete a directory with retry logic to handle transient locks.
        /// </summary>
        private static async Task<bool> TryDeleteDirectoryWithRetryAsync(
            string directory,
            Diagnostics diagnostics,
            CancellationToken cancellationToken)
        {
            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++) {
                try {
                    diagnostics.Log("reset", $"deleting dir (attempt {attempt + 1}): {directory}");
                    Directory.Delete(directory, recursive: true);
                    return true;
                }
                catch (Exception ex) when (attempt < maxAttempts - 1 && ex is IOException or UnauthorizedAccessException) {
                    diagnostics.Log("reset", $"delete attempt {attempt + 1} failed: {directory}", ex);
                    await Task.Delay(200 * (attempt + 1), cancellationToken);
                }
                catch (Exception ex) {
                    diagnostics.Log("reset", $"delete failed: {directory}", ex);
                    // Last resort: clear individual files then try rename.
                    TryClearDirectoryFiles(directory, diagnostics);
                    TryRenameLockedDirectory(directory, diagnostics);
                    return false;
                }
            }
            return false;
        }

        /// <summary>
        /// Attempts to delete individual files inside a directory when the directory itself
        /// cannot be removed. This reduces handle contention for a subsequent rename.
        /// </summary>
        private static void TryClearDirectoryFiles(string directory, Diagnostics diagnostics)
        {
            try {
                foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) {
                    try {
                        File.Delete(file);
                    }
                    catch (Exception ex) {
                        diagnostics.Log("reset", $"file delete failed: {file}", ex);
                    }
                }
            }
            catch (Exception ex) {
                diagnostics.Log("reset", $"clear files failed: {directory}", ex);
            }
        }

        /// <summary>
        /// Removes stale <c>.download</c> temp files left over from previous failed install attempts.
        /// </summary>
        private static void CleanStaleDownloadArtifacts(string cacheRoot, Diagnostics diagnostics)
        {
            try {
                foreach (string file in Directory.GetFiles(cacheRoot, "*.download", SearchOption.AllDirectories)) {
                    try {
                        diagnostics.Log("reset", $"removing stale download artifact: {file}");
                        File.Delete(file);
                    }
                    catch (Exception ex) {
                        diagnostics.Log("reset", $"stale artifact delete failed: {file}", ex);
                    }
                }
            }
            catch (Exception ex) {
                diagnostics.Log("reset", $"clean stale artifacts failed: {cacheRoot}", ex);
            }
        }

        /// <summary>
        /// Attempts to rename a locked directory aside by appending a unique suffix.
        /// </summary>
        /// <remarks>
        /// On Windows, renaming usually succeeds even when deletion fails due to file locking,
        /// because rename is a metadata-only operation that doesn't require releasing file handles.
        /// </remarks>
        private static void TryRenameLockedDirectory(string directory, Diagnostics diagnostics)
        {
            if (Path.GetFileName(directory).Contains(".old.", StringComparison.OrdinalIgnoreCase)) {
                return;
            }
            try {
                string renamedPath = directory + ".old." + Guid.NewGuid().ToString("N")[..8];
                diagnostics.Log("rename", $"{directory} -> {Path.GetFileName(renamedPath)}");
                Directory.Move(directory, renamedPath);
            }
            catch (Exception ex) {
                diagnostics.Log("rename", $"failed: {directory}", ex);
            }
        }

        /// <summary>
        /// Returns true when a different cached Copilot CLI version already exists.
        /// </summary>
        private static bool HasOtherCachedCliVersion(string requiredVersion, string dataRoot = null)
        {
            string cacheRoot = GetCliCacheRoot(dataRoot);
            return Directory.Exists(cacheRoot) &&
                Directory.EnumerateDirectories(cacheRoot)
                    .Select(Path.GetFileName)
                    .Any(version => !string.Equals(version, requiredVersion, StringComparison.OrdinalIgnoreCase)
                        && !version.Contains(".old.", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Extracts the downloaded Copilot archive using the same tar invocation as the SDK targets.
        /// </summary>
        private static async Task ExtractCliArchiveAsync(
            string archivePath,
            string cacheDirectory,
            bool stripTopLevelDirectory,
            Diagnostics diagnostics)
        {
            string tarCommand = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "tar.exe")
                : "tar";
            var arguments = new List<string> { "-xf", archivePath };
            if (stripTopLevelDirectory) {
                arguments.Add("--strip-components=1");
            }
            arguments.AddRange(["-C", cacheDirectory]);
            await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = tarCommand,
                Arguments = [.. arguments],
                Timeout = TimeSpan.FromMinutes(2),
                FailOnNonZeroExit = true
            }, diagnostics);
        }

        /// <summary>
        /// Gets the version of the Copilot CLI bundled with the SDK.
        /// </summary>
        internal static string GetCliVersion() =>
            GetAssemblyMetadataValue("CopilotCliVersion");

        /// <summary>
        /// Gets the npm registry URL configured for Copilot CLI downloads.
        /// </summary>
        private static string GetCliRegistryUrl() =>
            GetAssemblyMetadataValue("CopilotNpmRegistryUrl").TrimToNull() ?? DefaultCliRegistryUrl;

        /// <summary>
        /// Gets the platform package name used by the Copilot npm archives.
        /// </summary>
        private static string GetCliPlatformPackageName()
        {
            string arch = RuntimeInformation.OSArchitecture switch {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null
            };
            if (arch is null) return null;
            if (OperatingSystem.IsWindows()) return $"win32-{arch}";
            if (OperatingSystem.IsMacOS()) return $"darwin-{arch}";
            if (OperatingSystem.IsLinux()) return $"linux-{arch}";
            return null;
        }

        /// <summary>
        /// Gets the binary name for the Copilot CLI on the current platform.
        /// </summary>
        private static string GetCliBinaryName() => OperatingSystem.IsWindows() ? "copilot.exe" : Copilot.CopilotCliName;

        /// <summary>
        /// Returns the user-scoped cache root used for Copilot CLI downloads.
        /// </summary>
        internal static string GetCliCacheRoot(string dataRoot = null) =>
            Path.Combine(StorageUtils.CanonicalizeDirectory(dataRoot ?? StorageUtils.ResolveDataRoot()), "copilot");

        /// <summary>
        /// Returns the cache directory for the specified Copilot CLI version and platform.
        /// </summary>
        internal static string GetCliCacheDirectory(string version = null, string platform = null, string dataRoot = null)
        {
            version ??= GetCliVersion();
            platform ??= GetCliPlatformPackageName();
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(platform)) {
                return null;
            }
            return Path.Combine(GetCliCacheRoot(dataRoot), version, platform);
        }

        /// <summary>
        /// Returns the cached Copilot CLI executable path for the specified version and platform.
        /// </summary>
        internal static string GetCachedCliPath(string version = null, string platform = null, string dataRoot = null)
        {
            string directory = GetCliCacheDirectory(version, platform, dataRoot);
            return string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, GetCliBinaryName());
        }

        /// <summary>
        /// Builds the Copilot CLI archive URL for the specified registry, platform, and version.
        /// </summary>
        private static string GetCliDownloadUrl(string registryUrl = null, string platform = null, string version = null)
        {
            registryUrl = string.IsNullOrWhiteSpace(registryUrl) ? GetCliRegistryUrl() : registryUrl;
            platform ??= GetCliPlatformPackageName();
            version ??= GetCliVersion();
            if (string.IsNullOrWhiteSpace(registryUrl) || string.IsNullOrWhiteSpace(platform) || string.IsNullOrWhiteSpace(version)) {
                return null;
            }
            string normalized = registryUrl.TrimEnd('/');
            return $"{normalized}/@github/copilot-{platform}/-/copilot-{platform}-{version}.tgz";
        }

        /// <summary>
        /// Returns the official GitHub release archive name for a CLI version and platform.
        /// </summary>
        private static string GetCliReleaseArchiveName(string platform) =>
            platform.StartsWith("win32-", StringComparison.Ordinal)
                ? $"copilot-{platform}.zip"
                : $"copilot-{platform}.tar.gz";

        /// <summary>
        /// Returns an official GitHub release asset URL.
        /// </summary>
        private static string GetCliReleaseAssetUrl(string version, string assetName) =>
            $"{CliReleaseBaseUrl}/v{version}/{assetName}";

        /// <summary>
        /// Reads one archive digest from the GitHub release checksum manifest.
        /// </summary>
        private static string ParseReleaseChecksum(string contents, string archiveName)
        {
            foreach (string line in StringUtils.SplitLines(contents, StringSplitOptions.RemoveEmptyEntries)) {
                string[] parts = line.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 &&
                    string.Equals(parts[1].TrimStart('*'), archiveName, StringComparison.Ordinal)) {
                    return parts[0];
                }
            }
            return null;
        }
        /// <summary>
        /// Parses the output of `copilot version` and extracts the CLI version.
        /// </summary>
        private static string ParseCliVersion(string output)
        {
            const string prefix = "GitHub Copilot CLI ";
            foreach (var line in (output ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    return line[prefix.Length..].Trim();
                }
            }
            return null;
        }

        /// <summary>
        /// Returns the installed Copilot CLI version for the specified executable.
        /// </summary>
        internal static async Task<string> GetInstalledCliVersionAsync(string cliPath = null, TimeSpan? timeout = null)
        {
            try {
                var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                    CommandName = string.IsNullOrWhiteSpace(cliPath) ? Copilot.CopilotCliName : cliPath,
                    Arguments = [NoAutoUpdateCliArg, "version"],
                    EnvironmentVariables = CreateRuntimeEnvironment(),
                    Timeout = timeout ?? TimeSpan.FromSeconds(60)
                }, NullLogger.Instance);
                return result.ExitCode == 0 ? ParseCliVersion(result.Output) : null;
            }
            catch {
                return null;
            }
        }

        /// <summary>
        /// Reports installer status to the caller.
        /// </summary>
        private static void ReportStatus(
            Action<InstallStatus> onStatusChanged,
            InstallPhase phase,
            string requiredVersion,
            string statusMessage,
            bool isUpdate = false,
            double? progressPercentage = null,
            long? bytesReceived = null,
            long? totalBytes = null,
            double? bytesPerSecond = null,
            string errorMessage = null)
        {
            onStatusChanged?.Invoke(new InstallStatus {
                Phase = phase,
                IsUpdate = isUpdate,
                RequiredVersion = requiredVersion,
                StatusMessage = statusMessage,
                ProgressPercentage = progressPercentage,
                BytesReceived = bytesReceived,
                TotalBytes = totalBytes,
                BytesPerSecond = bytesPerSecond,
                ErrorMessage = errorMessage
            });
        }

        /// <summary>
        /// Gets an assembly metadata value from the current Compose assembly.
        /// </summary>
        private static string GetAssemblyMetadataValue(string key)
        {
            return typeof(Copilot).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == key)
                ?.Value;
        }

        /// <summary>
        /// Returns true when the installed Copilot CLI version can satisfy the required version.
        /// </summary>
        private static bool VersionsMatch(string installedVersion, string requiredVersion)
        {
            if (string.Equals(installedVersion?.Trim(), requiredVersion?.Trim(), StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
            if (!Version.TryParse(NormalizeCliVersion(installedVersion), out var installed)
                || !Version.TryParse(NormalizeCliVersion(requiredVersion), out var required)) {
                return false;
            }
            return installed.Major == required.Major
                && installed.Minor == required.Minor
                && installed.CompareTo(required) >= 0;
        }

        /// <summary>
        /// Removes package suffixes such as "-0" so CLI versions can be compared semantically.
        /// </summary>
        private static string NormalizeCliVersion(string version)
        {
            version = version?.Trim();
            if (string.IsNullOrWhiteSpace(version)) {
                return null;
            }
            var suffixIndex = version.IndexOfAny(['-', '+']);
            return suffixIndex < 0 ? version : version[..suffixIndex];
        }

        /// <summary>
        /// Collects structured diagnostic entries and writes them to disk if the install fails.
        /// </summary>
        private class Diagnostics : ILogger
        {
            private readonly string logPath;
            private readonly ILogger inner;
            private List<(DateTime Ts, string Phase, string Msg, Exception Error)> buffer = [];

            /// <summary>
            /// Creates a new diagnostics session. Wraps <paramref name="innerLogger"/> so
            /// all <see cref="ILogger"/> calls are both forwarded and buffered. When
            /// <paramref name="artifactDirectory"/> is provided, the log file is written
            /// there; otherwise falls back to the CLI cache parent directory.
            /// </summary>
            internal Diagnostics(string artifactDirectory = null, ILogger innerLogger = null)
            {
                inner = innerLogger ?? NullLogger.Instance;
                try {
                    string dir = !string.IsNullOrWhiteSpace(artifactDirectory)
                        ? artifactDirectory
                        : Path.GetDirectoryName(GetCliCacheRoot());
                    Directory.CreateDirectory(dir);
                    logPath = Path.Combine(dir, "copilot_cli_install.debug.jsonl");
                }
                catch {
                    logPath = null;
                }
                Log("session", "install diagnostics started");
            }

            /// <summary>
            /// Records a diagnostic entry in the in-memory buffer.
            /// </summary>
            internal void Log(string phase, string message, Exception error = null)
            {
                buffer?.Add((DateTime.UtcNow, phase, message, error));
            }

            /// <inheritdoc/>
            void ILogger.Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
                string message = formatter?.Invoke(state, exception);
                if (!string.IsNullOrEmpty(message)) {
                    Log(logLevel <= LogLevel.Debug ? "debug" : "info", message, exception);
                }
            }

            /// <inheritdoc/>
            bool ILogger.IsEnabled(LogLevel logLevel) => true;

            /// <inheritdoc/>
            IDisposable ILogger.BeginScope<TState>(TState state) => inner.BeginScope(state);

            /// <summary>
            /// Writes all buffered entries to the JSONL log file on disk.
            /// Should only be called when the install fails.
            /// </summary>
            internal void Flush()
            {
                if (logPath is null || buffer is null || buffer.Count == 0) return;
                try {
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > 512_000) {
                        File.Delete(logPath);
                    }
                    using var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    foreach (var (ts, phase, msg, error) in buffer) {
                        using var writer = new Utf8JsonWriter(stream);
                        writer.WriteStartObject();
                        writer.WriteString("ts", ts.ToString("o"));
                        writer.WriteString("phase", phase);
                        writer.WriteString("msg", msg);
                        if (error is not null) {
                            writer.WriteString("error", $"{error.GetType().Name}: {error.Message}");
                            if (error.StackTrace is not null) {
                                writer.WriteString("stack", error.StackTrace);
                            }
                            if (error.InnerException is not null) {
                                writer.WriteString("inner",
                                    $"{error.InnerException.GetType().Name}: {error.InnerException.Message}");
                            }
                        }
                        writer.WriteEndObject();
                        writer.Flush();
                        stream.WriteByte((byte)'\n');
                    }
                }
                catch { }
                finally {
                    buffer = [];
                }
            }
        }
    }
}
