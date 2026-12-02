////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      diagnostics.cs
//
//  Abstract:
//      Diagnostics for helping monitor and debug the execution of agents.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Copilot.Rpc;
using Microsoft.Extensions.Logging;

namespace Compose.Agents
{
    /// <summary>
    /// Tracks unfinished commands and emits bounded wait diagnostics.
    /// </summary>
#pragma warning disable GHCP001
    internal sealed class SessionDiagnostics
    {
        /// <summary>
        /// Wait interval and timeout for read-only task-status requests.
        /// </summary>
        private static readonly TimeSpan heartbeatInterval = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Command age at which one advisory is emitted.
        /// </summary>
        private static readonly TimeSpan longRunningThreshold = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Active invocations, updated by SDK callbacks.
        /// </summary>
        private readonly ConcurrentDictionary<string, PendingTool> pendingTools = new();

        /// <summary>
        /// Shell executions already warned about across sends.
        /// </summary>
        private readonly HashSet<(string Id, DateTimeOffset StartedAt)> warnedShells = [];

        /// <summary>
        /// Clock used to measure command age.
        /// </summary>
        private readonly TimeProvider clock;

        /// <summary>
        /// Whether background work has been observed in this session.
        /// </summary>
        private int backgroundTasksObserved;

        /// <summary>
        /// Suppresses repeated status-read warnings until a successful read.
        /// </summary>
        private bool statusWarningEmitted;

        /// <summary>
        /// Creates session-scoped diagnostics with an optional clock.
        /// </summary>
        internal SessionDiagnostics(TimeProvider clock = null)
        {
            this.clock = clock ?? TimeProvider.System;
        }

        /// <summary>
        /// Records a tool start for pending-tool diagnostics.
        /// </summary>
        internal void TrackToolStarted(
            string toolCallId,
            string toolName,
            string toolFamily,
            string agentId,
            bool launchesShell)
        {
            var displayName = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName;
            pendingTools.TryAdd(toolCallId, new PendingTool(
                displayName, toolFamily, agentId, clock.GetUtcNow(), launchesShell));
            if (launchesShell) {
                TrackBackgroundTasksChanged();
            }
        }

        /// <summary>
        /// Records a tool completion for pending-tool diagnostics.
        /// </summary>
        internal void TrackToolCompleted(string toolCallId) => pendingTools.TryRemove(toolCallId, out _);

        /// <summary>
        /// Enables task-status reads after background work is observed.
        /// </summary>
        internal void TrackBackgroundTasksChanged() => Interlocked.Exchange(ref backgroundTasksObserved, 1);

        /// <summary>
        /// Emits one advisory per long-running tool or attached shell command.
        /// </summary>
        internal void EmitLongRunningWarnings(
            string sessionId,
            TaskList backgroundTasks,
            Action<CopilotSessionEventRecord> onSessionEvent,
            ILogger logger)
        {
            var now = clock.GetUtcNow();
            foreach (var (toolCallId, tool) in pendingTools) {
                // Shell invocations can return before the command exits. Use the runtime task
                // identity for those warnings, rather than warning for both lifetimes.
                if (tool.LaunchesShell || now - tool.StartedAt < longRunningThreshold
                    || Interlocked.Exchange(ref tool.WarningEmitted, 1) != 0) {
                    continue;
                }
                EmitLongRunningWarning(
                    sessionId, tool.AgentId, $"Tool `{tool.Name}`", now - tool.StartedAt,
                    new Dictionary<string, object> {
                        ["toolCallId"] = toolCallId,
                        ["toolName"] = tool.Name,
                        ["toolFamily"] = tool.Family
                    }, onSessionEvent, logger);
            }
            if (backgroundTasks is null) {
                return;
            }
            foreach (var task in backgroundTasks.Tasks) {
                if (task is not TaskInfoShell shell || !IsRunningAttachedShell(shell)
                    || now - shell.StartedAt < longRunningThreshold
                    || !warnedShells.Add((shell.Id, shell.StartedAt))) {
                    continue;
                }
                EmitLongRunningWarning(
                    sessionId, null, $"Shell task `{shell.Id}`", now - shell.StartedAt,
                    new Dictionary<string, object> {
                        ["taskId"] = shell.Id,
                        ["toolFamily"] = CopilotToolFamilies.Shell,
                        ["startedAt"] = shell.StartedAt
                    }, onSessionEvent, logger);
            }
        }

        /// <summary>
        /// Waits for session completion while periodically checking command age.
        /// </summary>
        internal async Task WaitForIdleAsync(
            Task completion,
            string sessionId,
            Func<CancellationToken, Task<TaskList>> readBackgroundTasks,
            Action<CopilotSessionEventRecord> onSessionEvent,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            while (!completion.IsCompleted) {
                try {
                    await completion.WaitAsync(heartbeatInterval, cancellationToken);
                }
                catch (TimeoutException) {
                    TaskList backgroundTasks = null;
                    if (Volatile.Read(ref backgroundTasksObserved) != 0) {
                        backgroundTasks = await ReadBackgroundTasksAsync(
                            completion, sessionId, readBackgroundTasks,
                            onSessionEvent, logger, cancellationToken);
                    }
                    if (!completion.IsCompleted) {
                        EmitLongRunningWarnings(sessionId, backgroundTasks, onSessionEvent, logger);
                    }
                }
            }
            await completion;
        }

        /// <summary>
        /// Reads task state without delaying session completion or cancelling commands.
        /// </summary>
        private async Task<TaskList> ReadBackgroundTasksAsync(
            Task completion,
            string sessionId,
            Func<CancellationToken, Task<TaskList>> readBackgroundTasks,
            Action<CopilotSessionEventRecord> onSessionEvent,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            using var queryCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // One heartbeat interval bounds this read-only request, never the remote command.
            queryCancellation.CancelAfter(heartbeatInterval);
            try {
                var query = readBackgroundTasks(queryCancellation.Token);
                if (await Task.WhenAny(completion, query).WaitAsync(queryCancellation.Token) == completion) {
                    return null;
                }
                var tasks = await query;
                statusWarningEmitted = false;
                return tasks;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException
                or JsonException or OperationCanceledException) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!completion.IsCompleted && !statusWarningEmitted) {
                    statusWarningEmitted = true;
                    const string summary = "Could not inspect running shell tasks; command execution is unchanged.";
                    if (onSessionEvent is null) {
                        logger.LogWarning("{Summary} ({ErrorType})", summary, ex.GetType().Name);
                    }
                    onSessionEvent?.Invoke(new CopilotSessionEventRecord {
                        SessionId = sessionId,
                        Kind = CopilotSessionEventKinds.Session.Warning,
                        Severity = "warning",
                        Status = "unavailable",
                        Reason = "background-task-status-unavailable",
                        Summary = summary,
                        Attributes = new Dictionary<string, object> {
                            ["errorType"] = ex.GetType().Name
                        }
                    });
                }
                return null;
            }
            finally {
                queryCancellation.Cancel();
            }
        }

        /// <summary>
        /// Emits a content-safe advisory through the existing tool-progress event.
        /// </summary>
        private static void EmitLongRunningWarning(
            string sessionId,
            string agentId,
            string subject,
            TimeSpan elapsed,
            Dictionary<string, object> attributes,
            Action<CopilotSessionEventRecord> onSessionEvent,
            ILogger logger)
        {
            var summary = $"{subject} is still running after {FormatElapsed(elapsed)}; continuing to wait.";
            attributes["elapsedSeconds"] = (long)elapsed.TotalSeconds;
            attributes["thresholdSeconds"] = (long)longRunningThreshold.TotalSeconds;
            if (onSessionEvent is null) {
                logger.LogWarning("{Summary}", summary);
            }
            onSessionEvent?.Invoke(new CopilotSessionEventRecord {
                SessionId = sessionId,
                AgentId = agentId,
                Kind = CopilotSessionEventKinds.Tool.Progress,
                Severity = "warning",
                Status = "running",
                Reason = "long-running",
                Summary = summary,
                Attributes = attributes
            });
        }

        /// <summary>
        /// Identifies unfinished shell commands still attached to the session.
        /// </summary>
        private static bool IsRunningAttachedShell(TaskInfoShell shell) =>
            shell.Status == GitHub.Copilot.Rpc.TaskStatus.Running
            && shell.AttachmentMode == TaskShellInfoAttachmentMode.Attached
            && shell.CompletedAt is null;

        /// <summary>
        /// Formats command age for advisory events.
        /// </summary>
        private static string FormatElapsed(TimeSpan elapsed)
        {
            if (elapsed.TotalHours >= 1) return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s";
            if (elapsed.TotalMinutes >= 1) return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s";
            return $"{Math.Max(0, (int)elapsed.TotalSeconds)}s";
        }

        /// <summary>
        /// Invocation identity, start time, and one-time advisory state.
        /// </summary>
        private sealed record PendingTool(
            string Name,
            string Family,
            string AgentId,
            DateTimeOffset StartedAt,
            bool LaunchesShell)
        {
            /// <summary>
            /// Atomically records whether this invocation's warning was emitted.
            /// </summary>
            internal int WarningEmitted;
        }

    }
#pragma warning restore GHCP001
}
