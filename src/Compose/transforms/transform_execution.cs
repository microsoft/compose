////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_execution.cs
//
//  Abstract:
//      Transform execution, decision governance, policies, prompts, and agent tools.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Storage;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Review disposition requested when iteration or target execution is canceled.
    /// </summary>
    internal enum TransformCancellation
    {
        /// <summary>
        /// Review safely captured changes after canceling execution.
        /// </summary>
        ReviewChanges,
        /// <summary>
        /// Exclude canceled work from this iteration's Review.
        /// </summary>
        SkipReview
    }

    /// <summary>
    /// Cancellation request bound to the iteration shown in the overlay.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record TransformCancellationRequest
    {
        /// <summary>
        /// Iteration the user intends to cancel.
        /// </summary>
        public long IterationId { get; init; }
        /// <summary>
        /// Selected target ids; null selects the entire iteration.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; }
        /// <summary>
        /// Whether the selected work is excluded from Review.
        /// </summary>
        public bool SkipReview { get; init; }
    }

    /// <summary>
    /// Current cancellation scope without loading target evidence or source.
    /// </summary>
    internal sealed record TransformCancellationContext
    {
        /// <summary>
        /// Current iteration identity.
        /// </summary>
        public long? IterationId { get; init; }
        /// <summary>
        /// Current queued or running targets.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; } = [];
        /// <summary>
        /// Whether current queue work is active.
        /// </summary>
        public bool Running { get; init; }
    }

    /// <summary>
    /// Runs source-editing transform execution passes for one target.
    /// </summary>
    internal static class TransformExecutionAgent
    {
        /// <summary>
        /// The name of the tool for declaring that transform progress is blocked.
        /// </summary>
        internal const string DeclareBlockedToolName = "compose-declare-blocked";
        /// <summary>
        /// Description for the progress-blocking report tool.
        /// </summary>
        private const string DeclareBlockedDescription = "Marks this transform as blocked, halting execution " +
            "until the cause is resolved externally.";

        /// <summary>
        /// Terminal status for one target execution pass.
        /// </summary>
        internal enum TargetPassStatus
        {
            /// <summary>
            /// The pass completed successfully.
            /// </summary>
            Done,
            /// <summary>
            /// The pass failed.
            /// </summary>
            Failed,
            /// <summary>
            /// The pass reported a blocking condition.
            /// </summary>
            Blocked
        }

        /// <summary>
        /// Immutable inputs that identify and focus one target execution pass.
        /// </summary>
        /// <param name="Pass">One-based target pass number.</param>
        /// <param name="Focus">Current decision-derived focus, when continuing.</param>
        /// <param name="PatternScope">Optional pattern selector applied to the iteration.</param>
        /// <param name="HasRetainedSessionContext">Whether the execution session retained prior pass context.</param>
        internal sealed record TargetPassExecutionContext(
            int Pass,
            string Focus = null,
            string PatternScope = null,
            bool HasRetainedSessionContext = false)
        {
            /// <summary>
            /// Whether this is the first execution turn for the target.
            /// </summary>
            internal bool IsStarting => Pass <= 1 && string.IsNullOrWhiteSpace(Focus);
        }

        /// <summary>
        /// Compact observed outcome of one target execution pass.
        /// </summary>
        internal sealed record TargetPassOutcome(
            TargetPassStatus Status,
            string Summary,
            bool HadChanges,
            IReadOnlyList<FileTransform> ChangedFiles,
            IReadOnlyList<TransformCurrentFileDiff> BaselineFileDiffs,
            TransformFileEvidenceCapture FileEvidenceCapture,
            TransformFileEvidenceCapture CurrentFileEvidenceCapture,
            string BlockedReason);

        /// <summary>
        /// Captures the observable outputs of a single target pass.
        /// </summary>
        private sealed record TargetPassResult(
            IReadOnlyList<TransformCurrentFileDiff> BaselineFileDiffs,
            TransformFileEvidenceCapture FileEvidenceCapture,
            TransformFileEvidenceCapture CurrentFileEvidenceCapture,
            CopilotResponse Response,
            string BlockedReason);

        /// <summary>
        /// The system prompt for the transform execution agent.
        /// </summary>
        private const string ExecutionAgentSystemPrompt = """
            You are carrying out a source-code transformation.

            Your working directory is `{0}`. Edit only source files under this directory and its subdirectories.

            Use the available tools as needed to inspect code, search, edit files, run commands,
            gather context, and continue until the transformation is complete or blocked.

            {2}

            # Critical rules
            - These critical rules take precedence over any saved contract and the current task.
            - When a contract is supplied, its goal, scope, requirements, patterns, and validations are mandatory.
            - Use the current task to decide what to work on now. It may clarify, but never override,
              a supplied contract.
            - Without a contract, work only on the current task's explicit guidance and review feedback.
              Do not infer a broader transformation from existing changes or create a contract yourself.
            - Never read or write `{1}`; Compose manages this file.
            - You may inspect git state, but never use git commands to change the working tree, index,
              branches, refs, remotes, configuration, or history.
            - For each validation requirement, determine the equivalent command for the current target.
              Prefer the listed command when it is valid for that target.
            - If you cannot continue safely because context is missing, the environment is misconfigured,
              an external decision is required, or further edits would be guesswork, call `compose-declare-blocked`
              with a concise reason, then stop.
            {3}
            """;

        /// <summary>
        /// Returns the execution-agent tool for declaring blocked progress.
        /// </summary>
        internal static AIFunction GetDeclareProgressBlockedTool(
            Action<string> onProgressBlocked)
        {
            return CopilotTools.CreateNonDeferred((
                [Description("What is blocking the transform and what the user needs to do or provide to unblock it.")] string reason,
                [Description("Optional candidate tag. ComposeDecision assigns canonical issue tags.")] string tag = null) => {
                    _ = tag;
                    if (string.IsNullOrWhiteSpace(reason)) {
                        return "Error: reason is required.";
                    }
                    onProgressBlocked(reason);
                    return "Transform declared blocked. Do not add more execution steps — stop planning now.";
                },
                DeclareBlockedToolName,
                DeclareBlockedDescription);
        }

        /// <summary>
        /// Builds the system prompt for the execution agent.
        /// </summary>
        internal static string BuildExecutionAgentSystemPrompt(TransformTarget target)
        {
            var contract = target.Root.LoadTransformContract();
            return string.Format(
                CultureInfo.InvariantCulture,
                ExecutionAgentSystemPrompt,
                target.WorkspaceDirectory,
                target.Root.DatabaseFilePath,
                contract is null
                    ? "No transform contract is supplied."
                    : $"# Saved contract\n\n{contract.ToExecutionInstructionsMarkdown()}",
                BuildExecutionCapabilitySystemInstructions(contract?.Execution))
                .TrimEnd();
        }

        /// <summary>
        /// Builds conditional system instructions for contract-selected capabilities.
        /// </summary>
        private static string BuildExecutionCapabilitySystemInstructions(
            TransformContractExecution execution)
        {
            var instructions = new List<string>();
            if (execution?.Skills is { Count: > 0 }) {
                instructions.Add(
                    """
                    - When a skill listed in the Contract's Skills section applies, you must invoke it by its
                      exact name and follow its instructions rather than recreating its workflow. Never invoke
                      an unlisted skill.
                    """);
            }
            if (execution?.Subagents is { Count: > 0 }) {
                instructions.Add(
                    """
                    - When a subagent listed in the Contract's Subagents section has relevant specialization,
                      you must delegate that work to the corresponding subagent and use its completed result
                      before finishing the task. Never delegate to an unlisted subagent.
                    """);
            }
            if (execution?.McpServers is { Count: > 0 }) {
                instructions.Add(
                    """
                    - When an MCP server listed in the Contract's MCP Servers section applies, you may use its
                      read-only tools for context. Never use an unlisted MCP server. Write-capable MCP tools are
                      not supported.
                    """);
            }
            return string.Join(Environment.NewLine, instructions);
        }

        /// <summary>
        /// Builds the prompt for the execution agent.
        /// </summary>
        internal static string BuildExecutionAgentPrompt(
            TransformTarget target,
            string promptContextDirectory,
            TargetPassExecutionContext passContext = null,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts = null)
        {
            TransformPromptSupport.EnsurePromptContextDirectory(promptContextDirectory);
            passContext ??= new TargetPassExecutionContext(Pass: 0);
            var normalizedPatternScope = StringUtils.ToKebabCase(passContext.PatternScope);
            var (Snapshot, Guidance, InitialContextKinds) = TransformDatabase.Open(target.Root.DatabaseFilePath)
                .LoadTargetExecutionPromptContext(target.Root, target.Id);
            return TransformPromptSupport.BuildTargetTaskPrompt(
                target,
                promptContextDirectory,
                Snapshot,
                Guidance,
                InitialContextKinds,
                passContext with {
                    PatternScope = normalizedPatternScope
                },
                contextArtifacts);
        }

        /// <summary>
        /// Executes one target pass using the full Copilot tool surface.
        /// </summary>
        internal static async Task<TargetPassOutcome> ExecuteTargetPassAsync(
            ICopilotSessionHost client,
            TransformTarget target,
            TargetPassExecutionContext passContext,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            CopilotSessionCapabilities capabilities = null,
            string queueItemId = null,
            int? queueAttempt = null,
            TransformQueueClaim queueClaim = null,
            Action<string> onActivityChanged = null,
            Action<AgentPolicyEvent> onPolicyEvent = null,
            TransformEventSink eventSink = null,
            ITransformValidationRunner validationRunner = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(passContext, nameof(passContext));
            if (passContext.Pass <= 0) {
                throw new ArgumentOutOfRangeException(nameof(passContext), "Target pass number must be greater than zero.");
            }
            var passResult = await RunCopilotTargetPassAsync(
                client: client,
                target: target,
                passContext: passContext,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: capabilities,
                queueItemId: queueItemId,
                queueAttempt: queueAttempt,
                queueClaim: queueClaim,
                onActivityChanged: onActivityChanged,
                onPolicyEvent: onPolicyEvent,
                eventSink: eventSink,
                logger: logger,
                cancellationToken: cancellationToken);
            var changedFiles = BuildChangedFiles(passResult);
            bool hadChanges = changedFiles.Count > 0;
            await TransformValidationEvidence.ReconcilePostPassAsync(
                target,
                passContext.Pass,
                passHadChanges: hadChanges,
                queueClaim: queueClaim,
                runner: validationRunner,
                logger: logger,
                cancellationToken: cancellationToken);
            var (transformStatus, transformResult) = BuildTargetPassResult(passResult);
            return new TargetPassOutcome(
                transformStatus,
                transformResult,
                HadChanges: hadChanges,
                ChangedFiles: changedFiles,
                BaselineFileDiffs: passResult.BaselineFileDiffs,
                FileEvidenceCapture: passResult.FileEvidenceCapture,
                CurrentFileEvidenceCapture: passResult.CurrentFileEvidenceCapture,
                BlockedReason: passResult.BlockedReason);
        }

        /// <summary>
        /// Excludes capability tools whose corresponding contract selection is empty.
        /// </summary>
        internal static string[] BuildExecutionExcludedTools(TransformContractExecution execution)
        {
            var excluded = new List<string> {
                CopilotTools.WriteAgent
            };
            if (execution?.Skills is not { Count: > 0 }) {
                excluded.Add(CopilotTools.Skill);
            }
            if (execution?.Subagents is not { Count: > 0 }) {
                excluded.AddRange(CopilotTools.Profiles.Delegation);
            }
            return [.. excluded.Distinct(StringComparer.Ordinal)];
        }

        /// <summary>
        /// Runs one Copilot execution session turn and captures file evidence.
        /// </summary>
        private static async Task<TargetPassResult> RunCopilotTargetPassAsync(
            ICopilotSessionHost client,
            TransformTarget target,
            TargetPassExecutionContext passContext,
            string model,
            ReasoningEffort? reasoningEffort,
            CopilotSessionCapabilities capabilities,
            string queueItemId,
            int? queueAttempt,
            TransformQueueClaim queueClaim,
            Action<string> onActivityChanged,
            Action<AgentPolicyEvent> onPolicyEvent,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var pass = passContext.Pass;
            TransformHooks.ValidationTracker validationTracker = null;
            var validationHooks = eventSink is null
                ? null
                : TransformHooks.CreateValidationCaptureHooks(
                    target,
                    eventSink,
                    pass,
                    queueClaim,
                    out validationTracker);
            var activityHook = TransformHooks.CreateActivityHook(onActivityChanged);
            var execution = target.Root.LoadTransformContract()?.Execution;
            var capabilityHooks = TransformHooks.CreateExecutionCapabilityHooks(
                capabilities is null ? execution?.Skills : capabilities.AllowedSkillInvocations,
                capabilities is null ? execution?.Subagents : capabilities.AllowedSubagentTypes);
            var excludedTools = BuildExecutionExcludedTools(execution);
            capabilities = (capabilities ?? CopilotSessionCapabilities.Empty) with {
                ExcludedTools = excludedTools
            };
            var priorSnapshot = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(target.Root, target.Id, includePatchContent: true);
            var priorChangedPaths = priorSnapshot.ChangedFiles
                .Select(file => file.FilePath)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            WorkspaceDiffResult baselineDiff = null;
            var workspaceChangeProvider = TransformFileEvidence.CreateWorkspaceChangeProvider(target);
            bool baselineCaptureAttempted = false;
            ICopilotSession activeSession = null;
            var baselineCaptureGate = new SemaphoreSlim(1, 1);
            var workingDiffGate = new SemaphoreSlim(1, 1);
            // Capture the pre-edit workspace diff once, immediately before the first write-capable tool runs.
            async Task EnsureBaselineDiffCapturedAsync(string trigger)
            {
                if (baselineCaptureAttempted) {
                    return;
                }
                await baselineCaptureGate.WaitAsync(cancellationToken);
                try {
                    if (!baselineCaptureAttempted && activeSession is not null) {
                        baselineCaptureAttempted = true;
                        try {
                            await workspaceChangeProvider.CaptureBaselineAsync(cancellationToken);
                        }
                        catch (OperationCanceledException) {
                            throw;
                        }
                        catch (Exception ex) {
                            logger?.LogWarning(
                                ex,
                                "Could not capture pre-write workspace state for target {TargetId}; final discovery will include every dirty path",
                                target.Id);
                        }
                        var baselineCaptureScope = TransformFileEvidence.CreateWorkspaceDiffCaptureScope(
                            target,
                            observedWritePaths: priorChangedPaths,
                            workspaceChanges: workspaceChangeProvider.BaselineChanges);
                        baselineDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                            activeSession,
                            target,
                            eventSink: eventSink,
                            pass: pass,
                            queueItemId: queueItemId,
                            queueAttempt: queueAttempt,
                            phase: "baseline",
                            required: false,
                            captureScope: baselineCaptureScope,
                            reusableCurrentDiffs: priorSnapshot.CurrentFileDiffs,
                            cancellationToken: cancellationToken);
                    }
                }
                finally {
                    baselineCaptureGate.Release();
                }
            }
            // Publish pure current patches after each explicit edit while review overlays are still stale.
            async Task RefreshWorkingCurrentDiffsAsync(IReadOnlyList<string> paths)
            {
                await workingDiffGate.WaitAsync(cancellationToken);
                try {
                    var capture = await TransformFileEvidence.CaptureWorkingCurrentAsync(
                        target.Root.QueueState?.IterationId,
                        target,
                        pass,
                        paths,
                        cancellationToken);
                    TransformDatabase.Open(target.Root.DatabaseFilePath).RefreshWorkingCurrentFileDiffs(
                        target.Root,
                        target,
                        paths,
                        capture,
                        queueClaim);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                }
                catch (Exception ex) {
                    logger?.LogWarning(
                        ex,
                        "Could not refresh in-progress diffs for target {TargetId}",
                        target.Id);
                }
                finally {
                    workingDiffGate.Release();
                }
            }
            var writeActivityHooks = TransformHooks.CreateWriteActivityHooks(
                EnsureBaselineDiffCapturedAsync,
                validationTracker is null ? null : validationTracker.IsValidationToolUse,
                target.WorkspaceDirectory,
                out var writeActivityTracker);
            string blockedReason = null;
            var tools = new List<AIFunction> {
                GetDeclareProgressBlockedTool(
                    reason => blockedReason = reason?.Trim())
            };
            var systemPrompt = BuildExecutionAgentSystemPrompt(target);
            eventSink?.Emit(
                TransformEventKinds.Agent.Session.Started,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass,
                    Severity = "debug",
                    Status = "started",
                    Summary = "Execution agent session initialization started.",
                    Attributes = new Dictionary<string, object> {
                        ["model"] = model,
                        ["reasoningEffort"] = reasoningEffort?.ToString()
                    }
                });
            var sessionContext = await CreateOrResumeExecutionAgentSessionAsync(
                target: target,
                client: client,
                systemMessage: systemPrompt,
                model: model,
                reasoningEffort: reasoningEffort,
                queueClaim: queueClaim,
                capabilities: capabilities,
                tools: tools,
                createHooks: sessionId => PolicyEnforcer.MergeHooks(
                    PolicyEnforcer.CreateHooks(
                        TransformExecutionPolicy.WithTransformContextAccess(
                            TransformExecutionPolicy.FromTransform(
                                target.Root,
                                target,
                                readOnly: false,
                                allowGitWrites: false,
                                allowReadsOutsideBoundary: true),
                            target.Root,
                            sessionId,
                            client.ProtectedDirectories),
                        logger,
                        onPolicyEvent),
                    capabilityHooks,
                    writeActivityHooks,
                    validationHooks,
                    TransformHooks.CreateRootOnlyToolHooks(
                        sessionId,
                        tools.Select(tool => tool.Name)),
                    TransformHooks.CreateEditToolHooks(
                        target,
                        eventSink,
                        pass,
                        RefreshWorkingCurrentDiffsAsync),
                    activityHook),
                enableStreaming: true,
                logger: logger,
                cancellationToken: cancellationToken);
            await using var session = sessionContext.Session;
            activeSession = session;
            eventSink?.Emit(
                TransformEventKinds.Agent.Session.Ready,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass,
                    Severity = "debug",
                    Status = "ready",
                    Summary = "Execution agent session ready.",
                    Attributes = new Dictionary<string, object> {
                        ["sessionId"] = sessionContext.SessionId,
                        ["model"] = model,
                        ["reasoningEffort"] = reasoningEffort?.ToString()
                    }
                });
            var promptContextArtifacts = new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var prompt = BuildExecutionAgentPrompt(
                target,
                sessionContext.ContextDirectory,
                passContext with {
                    HasRetainedSessionContext = sessionContext.Resumed
                },
                promptContextArtifacts);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: TransformAgentPromptKinds.Target,
                sessionId: sessionContext.SessionId,
                systemPrompt: systemPrompt,
                prompt: prompt,
                model: model,
                reasoningEffort: reasoningEffort,
                queueItemId: queueItemId,
                queueAttempt: queueAttempt,
                pass: pass,
                promptContextArtifacts: promptContextArtifacts);
            onActivityChanged?.Invoke("Working on changes");
            CopilotResponse response = await session.SendAsync(
                prompt: prompt,
                onSessionEvent: evt => {
                    writeActivityTracker.ObserveSessionEvent(evt);
                    TransformPromptSupport.EmitSessionEvent(
                        eventSink,
                        target,
                        evt,
                        queueItemId,
                        queueAttempt,
                        pass);
                },
                cancellationToken: cancellationToken);
            onActivityChanged?.Invoke("Capturing changes");
            TransformFileEvidenceCapture fileEvidence;
            TransformFileEvidenceCapture currentFileEvidence = null;
            if (!writeActivityTracker.SawWriteCapableActivity) {
                fileEvidence = await TransformFileEvidence.CaptureNoWriteActivityAsync(
                    session,
                    target.Root.QueueState?.IterationId,
                    target,
                    pass,
                    eventSink,
                    queueItemId,
                    queueAttempt,
                    cancellationToken);
            }
            else {
                await workingDiffGate.WaitAsync(cancellationToken);
                workingDiffGate.Release();
                var reusableCurrentDiffs = TransformDatabase.OpenReadOnly(target.Root.DatabaseFilePath)
                    .LoadTransformCurrentFileDiffs(
                        target.Root,
                        target.Id,
                        includePatchContent: true);
                TransformFileEvidence.WorkspaceChangeSet workspaceChanges;
                try {
                    workspaceChanges = await workspaceChangeProvider.DetectChangesAsync(cancellationToken);
                }
                catch (OperationCanceledException) {
                    throw;
                }
                catch (Exception ex) {
                    logger?.LogWarning(
                        ex,
                        "Could not reconcile post-write workspace state for target {TargetId}; using explicit write paths only",
                        target.Id);
                    workspaceChanges = new TransformFileEvidence.WorkspaceChangeSet([], []);
                }
                var finalCaptureScope = TransformFileEvidence.CreateWorkspaceDiffCaptureScope(
                    target,
                    [
                        .. priorChangedPaths,
                        .. writeActivityTracker.ObservedWritePaths
                    ],
                    workspaceChanges);
                var finalDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                    session,
                    target,
                    eventSink: eventSink,
                    pass: pass,
                    queueItemId: queueItemId,
                    queueAttempt: queueAttempt,
                    phase: "final",
                    required: true,
                    captureScope: finalCaptureScope,
                    reusableCurrentDiffs: reusableCurrentDiffs,
                    cancellationToken: cancellationToken);
                var captures = await TransformFileEvidence.CaptureDeltaAndCurrentAsync(
                    session,
                    target.Root.QueueState?.IterationId,
                    target,
                    baselineDiff,
                    finalDiff,
                    pass,
                    cancellationToken);
                fileEvidence = captures.Delta;
                currentFileEvidence = captures.Current;
            }
            return new TargetPassResult(
                priorSnapshot.CurrentFileDiffs,
                fileEvidence,
                currentFileEvidence,
                response,
                blockedReason);
        }

        /// <summary>
        /// Holds an open transform execution session and its durable identifiers.
        /// </summary>
        /// <param name="Session">Open Copilot session.</param>
        /// <param name="SessionId">Durable session id.</param>
        /// <param name="ContextDirectory">Transform-readable context directory.</param>
        /// <param name="Resumed">Whether prior session context was restored.</param>
        private sealed record ExecutionAgentSessionContext(
            ICopilotSession Session,
            string SessionId,
            string ContextDirectory,
            bool Resumed);

        /// <summary>
        /// Creates or resumes the persistent agent session used by transform execution.
        /// </summary>
        private static async Task<ExecutionAgentSessionContext> CreateOrResumeExecutionAgentSessionAsync(
            TransformTarget target,
            ICopilotSessionHost client,
            string systemMessage,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformQueueClaim queueClaim = null,
            CopilotSessionCapabilities capabilities = null,
            IEnumerable<AIFunction> tools = null,
            Func<string, SessionHooks> createHooks = null,
            SessionHooks hooks = null,
            bool enableStreaming = false,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            string persistedSessionId = database
                .LoadTargetExecutionSnapshot(target.Root, target.Id)
                .State
                .AgentSessionId;
            bool resumeSession = IsValidExecutionAgentSessionId(persistedSessionId);
            if (!string.IsNullOrWhiteSpace(persistedSessionId) && !resumeSession) {
                logger?.LogWarning(
                    "Ignoring invalid persisted transform agent session id `{SessionId}` for target `{Target}`",
                    persistedSessionId,
                    target.Id);
                database.SetAgentSessionId(target.Root, target, null, queueClaim);
                persistedSessionId = null;
            }
            string sessionId = persistedSessionId ?? CreateExecutionAgentSessionId();
            // Keep session creation and one-time resume fallback on the same fully configured path.
            async Task<ICopilotSession> OpenSessionAsync(string nextSessionId, bool shouldResume)
            {
                return await client.CreateOrResumeSessionAsync(
                    sessionId: nextSessionId,
                    resumeSession: shouldResume,
                    systemMessage: systemMessage,
                    model: model,
                    reasoningEffort: reasoningEffort,
                    capabilities: capabilities,
                    tools: tools,
                    hooks: createHooks?.Invoke(nextSessionId) ?? hooks,
                    onInputRequest: null,
                    enableStreaming: enableStreaming,
                    logger: logger,
                    cancellationToken: cancellationToken);
            }
            ICopilotSession session;
            try {
                session = await OpenSessionAsync(sessionId, resumeSession);
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (Exception ex) when (resumeSession) {
                logger?.LogWarning(ex,
                    "Failed to resume transform agent session `{SessionId}` for target `{Target}`; starting a fresh agent session",
                    sessionId,
                    target.Id);
                database.SetAgentSessionId(target.Root, target, null, queueClaim);
                sessionId = CreateExecutionAgentSessionId();
                session = await OpenSessionAsync(sessionId, shouldResume: false);
                resumeSession = false;
            }
            if (!string.Equals(persistedSessionId, sessionId, StringComparison.Ordinal)) {
                database.SetAgentSessionId(target.Root, target, sessionId, queueClaim);
            }
            return new ExecutionAgentSessionContext(
                session,
                sessionId,
                target.Root.ContextDirectory,
                resumeSession);
        }

        /// <summary>
        /// Creates a durable Copilot session id for a transform execution agent.
        /// </summary>
        private static string CreateExecutionAgentSessionId() =>
            $"transform_agent_{Guid.NewGuid():N}";

        /// <summary>
        /// Returns whether a persisted execution agent session id is safe to reuse.
        /// </summary>
        private static bool IsValidExecutionAgentSessionId(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) {
                return false;
            }
            foreach (char ch in sessionId) {
                if (!char.IsLetterOrDigit(ch) && ch is not '_' and not '-') {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Builds the target result tuple for one execution pass.
        /// </summary>
        private static (TargetPassStatus Status, string Result) BuildTargetPassResult(TargetPassResult passResult)
        {
            var result = FormatFileEvidenceSummary(passResult.FileEvidenceCapture)
                ?? "No file changes detected.";
            if (!passResult.Response.Success) {
                return (TargetPassStatus.Failed,
                    $"Execution agent did not complete successfully: {passResult.Response.ErrorMessage}");
            }
            if (!string.IsNullOrWhiteSpace(passResult.BlockedReason)) {
                result = passResult.FileEvidenceCapture?.ChangedFileCount is not > 0
                    ? $"Needs review: {passResult.BlockedReason}"
                    : $"{result} Needs review: {passResult.BlockedReason}";
                return (TargetPassStatus.Blocked, result);
            }
            if (passResult.FileEvidenceCapture?.ChangedFileCount is not > 0
                && !string.IsNullOrWhiteSpace(passResult.Response.Response)
                && !string.Equals(passResult.Response.Response.Trim(), "Done", StringComparison.OrdinalIgnoreCase)) {
                result = $"{result} Execution note: {TransformStatusText.Truncate(passResult.Response.Response, 240)}";
            }
            var suffix = result.EndsWith('.') ? string.Empty : ".";
            return (TargetPassStatus.Done, $"Execution finished: {result}{suffix}");
        }

        /// <summary>
        /// Converts tracked file operations into changed-file records.
        /// </summary>
        private static List<FileTransform> BuildChangedFiles(TargetPassResult passResult) =>
            [.. TransformFileEvidence.ToChangedFiles(passResult.FileEvidenceCapture)];

        /// <summary>
        /// Formats the file evidence capture summary for pass status.
        /// </summary>
        private static string FormatFileEvidenceSummary(TransformFileEvidenceCapture capture)
        {
            if (capture is null) {
                return null;
            }
            if (string.Equals(capture.Status, TransformFileEvidence.StatusDegraded, StringComparison.OrdinalIgnoreCase)) {
                return capture.ErrorMessage ?? "Changed-file evidence is incomplete.";
            }
            if (!string.Equals(capture.Status, TransformFileEvidence.StatusCaptured, StringComparison.OrdinalIgnoreCase)) {
                var failure = capture.ErrorMessage ?? capture.ErrorCode ?? "unknown error";
                var suffix = failure.EndsWith('.') ? string.Empty : ".";
                return $"Changed-file evidence capture failed: {failure}{suffix}";
            }
            if (capture.ChangedFileCount == 0) {
                return "No file changes detected.";
            }
            var statsInfo = string.Empty;
            var added = capture.Changes.Sum(change => change.AddedLineCount);
            var deleted = capture.Changes.Sum(change => change.DeletedLineCount);
            if (added > 0 && deleted > 0) {
                statsInfo = $" (`+{added}` `-{deleted}`)";
            }
            else if (added > 0) {
                statsInfo = $" (`+{added}`)";
            }
            else if (deleted > 0) {
                statsInfo = $" (`-{deleted}`)";
            }
            return $"Detected `{capture.ChangedFileCount}` currently changed file(s){statsInfo}";
        }

        /// <summary>
        /// Persists the execution snapshot and captured evidence for one observed agent pass.
        /// </summary>
        internal static void CompleteTargetPass(
            TransformTarget target,
            TargetPassOutcome outcome,
            TransformQueueClaim queueClaim = null)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(outcome, nameof(outcome));
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            database.RecordTargetPass(
                target.Root,
                target,
                new TargetPassUpdate {
                    Claim = queueClaim,
                    ObservedAt = DateTime.UtcNow,
                    ChangedFiles = outcome.ChangedFiles,
                    HadChanges = outcome.HadChanges,
                    PassSummary = outcome.Summary,
                    BaselineFileDiffs = outcome.BaselineFileDiffs,
                    FileEvidenceCapture = outcome.FileEvidenceCapture,
                    CurrentFileEvidenceCapture = outcome.CurrentFileEvidenceCapture
                });
        }
    }

    /// <summary>
    /// Formats text values embedded in readable execution status summaries.
    /// </summary>
    internal static class TransformStatusText
    {
        /// <summary>
        /// Truncates long decision strings to a stable single value.
        /// </summary>
        internal static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                return "no output";
            }
            var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            if (normalized.Length <= maxLength) {
                return normalized;
            }
            return normalized[..maxLength] + "...";
        }
    }

    /// <summary>
    /// Evaluates target execution decisions and decides the next action.
    /// </summary>
    internal static class TransformDecisionAgent
    {
        /// <summary>
        /// The name of the tool for reporting sparse-decision proposals.
        /// </summary>
        internal const string ProposeExecutionDecisionToolName = "compose-propose-execution-decision";

        /// <summary>
        /// Description for the decision report tool.
        /// </summary>
        private const string ReportDecisionKindDescription =
            "Report the single best next action with one plain-language reason and canonical issue tags. " +
            "Call this tool exactly once.";

        /// <summary>
        /// Returns the decision-agent tool for reporting one sparse proposal.
        /// </summary>
        internal static AIFunction GetProposeExecutionDecisionTool(
            Action<ExecutionDecisionKind, string, List<string>> onDecision)
        {
            ArgumentNullException.ThrowIfNull(onDecision, nameof(onDecision));
            return CopilotTools.CreateNonDeferred((
                [Description("The single best next action. Must be one of Resume, Blocked, Failed, or Done.")] string decision,
                [Description("A concise explanation of why this should happen next.")] string reason,
                [Description("Canonical kebab-case issue tags for Compose status grouping. Required for Blocked and Failed; empty for Done.")] string[] tags = null) => {
                    if (!Enum.TryParse<ExecutionDecisionKind>(decision, ignoreCase: true, out var parsedDecision)) {
                        return "Error: invalid decision.";
                    }
                    if (parsedDecision is not (
                        ExecutionDecisionKind.Resume
                        or ExecutionDecisionKind.Blocked
                        or ExecutionDecisionKind.Failed
                        or ExecutionDecisionKind.Done)) {
                        return "Error: invalid decision.";
                    }
                    var normalizedTags = StringUtils.ToKebabCase(tags);
                    if (parsedDecision is ExecutionDecisionKind.Blocked or ExecutionDecisionKind.Failed
                        && normalizedTags.Count == 0) {
                        return "Error: at least one issue tag is required for Blocked or Failed.";
                    }
                    if (parsedDecision is ExecutionDecisionKind.Done && normalizedTags.Count > 0) {
                        return "Error: Done cannot include active issue tags.";
                    }
                    onDecision(parsedDecision, reason?.Trim(), normalizedTags);
                    var tagSuffix = normalizedTags.Count == 0
                        ? string.Empty
                        : $" with tag(s) `{string.Join(", ", normalizedTags)}`";
                    return $"Recorded decision `{parsedDecision}`{tagSuffix}.";
                },
                ProposeExecutionDecisionToolName,
                ReportDecisionKindDescription);
        }

        /// <summary>
        /// Durable decision package handed from the agent loop to the sparse decision agent.
        /// </summary>
        internal sealed record ExecutionDecisionPackage
        {
            /// <summary>
            /// Whether imported issues define the authoritative workset.
            /// </summary>
            public bool HasIssueAuthority { get; init; }

            /// <summary>
            /// Decision agent session id.
            /// </summary>
            public string AgentSessionId { get; init; }

            /// <summary>
            /// Number of completed execution passes.
            /// </summary>
            public int CompletedPassCount { get; init; }

            /// <summary>
            /// Number of completed execution passes in the current iteration.
            /// </summary>
            public int IterationPassCount { get; init; }

            /// <summary>
            /// Current target-local source revision.
            /// </summary>
            public int SourceRevision { get; init; }

            /// <summary>
            /// Most recent observed agent activity time.
            /// </summary>
            public DateTime? LastActivityAt { get; init; }

            /// <summary>
            /// Most recent observed workspace change time.
            /// </summary>
            public DateTime? LastChangeAt { get; init; }

            /// <summary>
            /// Number of changed files in the current target workspace.
            /// </summary>
            public int ChangedFiles { get; init; }

            /// <summary>
            /// Most recent validation event record time.
            /// </summary>
            public DateTime? LastValidationAt { get; init; }

            /// <summary>
            /// Whether the latest validation attempt passed.
            /// </summary>
            public bool? LastValidationPassed { get; init; }

            /// <summary>
            /// Number of failed validation event records.
            /// </summary>
            public int FailedValidationCount { get; init; }

            /// <summary>
            /// Number of validation commands required by the transform contract.
            /// </summary>
            public int RequiredValidationCount { get; init; }

            /// <summary>
            /// Number of current validation event records.
            /// </summary>
            public int CurrentValidationCount { get; init; }

            /// <summary>
            /// Whether validation evidence is for an older target source revision.
            /// </summary>
            public bool IsValidationStale { get; init; }

            /// <summary>
            /// Pattern evidence scope used for decision reasoning.
            /// </summary>
            public string PatternScope { get; init; }

            /// <summary>
            /// Tags supplied by the decision.
            /// </summary>
            public List<string> DecisionTags { get; init; } = [];

            /// <summary>
            /// Full changed-file context written as a decision evidence file.
            /// </summary>
            public string FullTransformContext { get; init; }

            /// <summary>
            /// Full validation context written as a decision evidence file.
            /// </summary>
            public string FullValidationContext { get; init; }

            /// <summary>
            /// Full pattern evidence context written as a decision evidence file.
            /// </summary>
            public string FullPatternEvidenceContext { get; init; }

            /// <summary>
            /// Number of pattern evidence rows in the full context.
            /// </summary>
            public int PatternEvidenceContextCount { get; init; }

            /// <summary>
            /// Full issue evidence context written as a decision evidence file.
            /// </summary>
            public string FullIssueEvidenceContext { get; init; }

            /// <summary>
            /// Number of issue evidence rows in the full context.
            /// </summary>
            public int IssueEvidenceContextCount { get; init; }

            /// <summary>
            /// Number of resolved issue evidence rows.
            /// </summary>
            public int IssueEvidenceResolvedCount { get; init; }

            /// <summary>
            /// Number of unresolved issue evidence rows.
            /// </summary>
            public int IssueEvidenceUnresolvedCount { get; init; }

            /// <summary>
            /// Number of current-diff issue evidence rows.
            /// </summary>
            public int IssueEvidenceDiffCount { get; init; }

            /// <summary>
            /// Number of issue evidence rows produced by review evidence.
            /// </summary>
            public int IssueEvidenceReviewCount { get; init; }

            /// <summary>
            /// Number of uncertain issue evidence rows.
            /// </summary>
            public int IssueEvidenceUncertainCount { get; init; }

            /// <summary>
            /// Number of unverified issue evidence rows.
            /// </summary>
            public int IssueEvidenceUnverifiedCount { get; init; }

            /// <summary>
            /// Full evidence requirement context written as a decision evidence file.
            /// </summary>
            public string FullEvidenceAssessmentContext { get; init; }

            /// <summary>
            /// Number of evidence requirements in the full context.
            /// </summary>
            public int EvidenceAssessmentContextCount { get; init; }

            /// <summary>
            /// Latest evidence assessment id included in this decision package.
            /// </summary>
            public string EvidenceAssessmentId { get; init; }

            /// <summary>
            /// Stable id for the requirement set used by the evidence assessment.
            /// </summary>
            public string RequirementSetId { get; init; }

            /// <summary>
            /// Hash of evidence inputs used for pattern-review claim validation.
            /// </summary>
            public string EvidenceAssessmentInputHash { get; init; }

            /// <summary>
            /// Number of resolved requirements in the assessment.
            /// </summary>
            public int EvidenceAssessmentResolvedCount { get; init; }

            /// <summary>
            /// Number of unresolved requirements in the assessment.
            /// </summary>
            public int EvidenceAssessmentUnresolvedCount { get; init; }

            /// <summary>
            /// Number of requirements that remain unverified.
            /// </summary>
            public int EvidenceAssessmentUnverifiedCount { get; init; }

            /// <summary>
            /// Number of pattern-review claims rejected by mechanical validation.
            /// </summary>
            public int EvidenceAssessmentRejectedClaimCount { get; init; }

            /// <summary>
            /// Number of resolved current pattern instances.
            /// </summary>
            public int PatternResolvedCount { get; init; }

            /// <summary>
            /// Number of unresolved current pattern instances.
            /// </summary>
            public int PatternUnresolvedCount { get; init; }

            /// <summary>
            /// Number of unverified current pattern instances.
            /// </summary>
            public int PatternUnverifiedCount { get; init; }

            /// <summary>
            /// External blocker declared by the current execution pass.
            /// </summary>
            public string ExecutionBlockedReason { get; init; }

            /// <summary>
            /// Stable actionable blockers used for semantic no-progress detection.
            /// </summary>
            public List<ExecutionProgressBlocker> ProgressBlockers { get; init; } = [];

            /// <summary>
            /// Deterministic envelope that constrains this decision.
            /// </summary>
            public ExecutionDecisionEnvelope DecisionEnvelope { get; init; }
        }

        /// <summary>
        /// Advisory decision proposed by the sparse decision agent.
        /// </summary>
        internal sealed record ExecutionDecisionProposal
        {
            /// <summary>
            /// Proposed next execution decision.
            /// </summary>
            public ExecutionDecisionKind Decision { get; init; }

            /// <summary>
            /// Explanation for the proposed decision.
            /// </summary>
            public string Reason { get; init; }

            /// <summary>
            /// Machine-readable proposed decision tags.
            /// </summary>
            public List<string> Tags { get; init; } = [];
        }

        /// <summary>
        /// Accepted decision after deterministic constraints are applied.
        /// </summary>
        internal sealed record ExecutionDecisionResult
        {
            /// <summary>
            /// Accepted next execution decision.
            /// </summary>
            public ExecutionDecisionKind Decision { get; init; }

            /// <summary>
            /// Explanation for the accepted decision.
            /// </summary>
            public string Reason { get; init; }

            /// <summary>
            /// Machine-readable accepted decision tags.
            /// </summary>
            public List<string> Tags { get; init; } = [];
        }

        /// <summary>
        /// Compact current pattern instance counts used by the decision agent.
        /// </summary>
        internal readonly record struct PatternEvidenceMetrics(
            int ResolvedCount,
            int UnresolvedCount,
            int UnverifiedCount);

        /// <summary>
        /// Stable actionable blocker used for semantic no-progress detection.
        /// </summary>
        internal sealed record ExecutionProgressBlocker
        {
            /// <summary>
            /// Stable blocker identity.
            /// </summary>
            public string Key { get; init; }

            /// <summary>
            /// Decision reason code associated with the blocker.
            /// </summary>
            public string Code { get; init; }

            /// <summary>
            /// Canonical issue tag associated with the blocker.
            /// </summary>
            public string IssueTag { get; init; }

            /// <summary>
            /// Remaining blocker severity score.
            /// </summary>
            public int Score { get; init; }

            /// <summary>
            /// Human-readable blocker summary.
            /// </summary>
            public string Summary { get; init; }
        }

        /// <summary>
        /// Deterministic decision envelope used to constrain a proposal.
        /// </summary>
        internal sealed record ExecutionDecisionEnvelope
        {
            /// <summary>
            /// Decision kinds currently allowed by deterministic evidence.
            /// </summary>
            public List<ExecutionDecisionKind> AllowedDecisions { get; init; } = [];

            /// <summary>
            /// Reasons that prevent accepting Done.
            /// </summary>
            public List<ExecutionDecisionReason> HardBlockers { get; init; } = [];

            /// <summary>
            /// Reasons that can still be retried autonomously.
            /// </summary>
            public List<ExecutionDecisionReason> RetryableReasons { get; init; } = [];

            /// <summary>
            /// Reasons that require external attention.
            /// </summary>
            public List<ExecutionDecisionReason> NonRetryableReasons { get; init; } = [];

            /// <summary>
            /// Canonical issue tags suggested by deterministic evidence.
            /// </summary>
            public List<string> SuggestedIssueTags { get; init; } = [];

            /// <summary>
            /// Compact signature of the current blocker identity set.
            /// </summary>
            public string ProgressSignature { get; init; }

            /// <summary>
            /// Active semantic progress blockers.
            /// </summary>
            public List<TargetDecisionProgressBlocker> ProgressBlockers { get; init; } = [];

            /// <summary>
            /// Semantic progress blockers that reached the stale limit.
            /// </summary>
            public List<TargetDecisionProgressBlocker> StaleProgressBlockers { get; init; } = [];

            /// <summary>
            /// Highest per-blocker stale count.
            /// </summary>
            public int MaxStaleBlockerCount { get; init; }

            /// <summary>
            /// Per-blocker stale decision limit.
            /// </summary>
            public int StaleBlockerLimit { get; init; }

            /// <summary>
            /// Number of consecutive no-progress decisions.
            /// </summary>
            public int NoProgressCount { get; init; }

            /// <summary>
            /// Consecutive no-progress decision limit.
            /// </summary>
            public int NoProgressLimit { get; init; }

            /// <summary>
            /// Number of target passes completed in this iteration.
            /// </summary>
            public int IterationPassCount { get; init; }

            /// <summary>
            /// Per-iteration target pass limit.
            /// </summary>
            public int PassLimit { get; init; }
        }

        /// <summary>
        /// Compact deterministic reason carried in the decision envelope.
        /// </summary>
        internal sealed record ExecutionDecisionReason
        {
            /// <summary>
            /// Stable kebab-case reason code.
            /// </summary>
            public string Code { get; init; }

            /// <summary>
            /// Human-readable reason summary.
            /// </summary>
            public string Summary { get; init; }

            /// <summary>
            /// Canonical issue tag associated with the reason.
            /// </summary>
            public string IssueTag { get; init; }
        }

        /// <summary>
        /// Resolved deterministic decision options for one iteration.
        /// </summary>
        internal sealed record ExecutionDecisionOptions
        {
            /// <summary>
            /// Consecutive no-progress decision limit.
            /// </summary>
            public int NoProgressLimit { get; init; } = Settings.DefaultTransformNoProgressLimit;

            /// <summary>
            /// Per-iteration target pass limit.
            /// </summary>
            public int PassLimit { get; init; } = Settings.DefaultTransformPassLimit;

            /// <summary>
            /// Resolves nullable settings into concrete iteration options.
            /// </summary>
            internal static ExecutionDecisionOptions Resolve(int? noProgressLimit, int? passLimit) =>
                new() {
                    NoProgressLimit = noProgressLimit is > 0 ? noProgressLimit.Value : Settings.DefaultTransformNoProgressLimit,
                    PassLimit = passLimit is > 0 ? passLimit.Value : Settings.DefaultTransformPassLimit
                };
        }

        /// <summary>
        /// The system prompt template for the sparse decision agent.
        /// </summary>
        private const string ExecutionDecisionSystemPromptTemplate = """
            You are overseeing a transform target.

            Your job is to inspect the current execution state and choose exactly one next action by calling
            `compose-propose-execution-decision` once.

            You are advisory inside the deterministic DecisionEnvelope. Choose only from AllowedDecisions.
            Do not edit source files, do not run commands, and do not ask the user directly.

            Decision contract:
            - Done: choose only when AllowedDecisions contains Done.
            - Resume: choose only when AllowedDecisions contains Resume; let the execution agent decide implementation details.
            - Blocked: choose when work needs external attention or an iteration-local progress/pass budget is exhausted.
            - Failed: choose only for corrupt state, impossible decision proposal, or harness/runtime failure.

            Use deterministic blockers first. Validation failures, stale or missing required validations, evidence requirements
            whose find matcher still matches, unsatisfied fix criteria, evidence assessment errors, unresolved issue evidence,
            and introduced forbidden patterns block Done. Semantic-only uncertainty is not a reason to loop when
            deterministic blockers are clean.

            Assign canonical kebab-case issue tags for active grouped issues. Use no tags for Done. Blocked and
            Failed require at least one issue tag. Prefer SuggestedIssueTags when they fit; otherwise create the
            smallest accurate tag.

            Write the reason in plain language. Never mention DecisionEnvelope, AllowedDecisions, property names,
            context-file mechanics, or other internal implementation terms.
            """;

        /// <summary>
        /// The prompt template for the sparse decision agent.
        /// </summary>
        private const string ExecutionDecisionPromptTemplate = """
            Review the latest execution state for target `{0}` and report the single best next action.

            Execution summary:
            {1}

            Use the grounded execution summary as authoritative. Do not inspect transform state
            directly, including `transform.db` or generated JSON; report the decision from the summary.

            The EvidenceContextFiles section lists files containing the complete decision context.
            Read every listed file before choosing Done, Blocked, Resume, or Failed; those files
            are part of the summary.

            Call `compose-propose-execution-decision` exactly once with the single best next action
            and any canonical issue tags for that decision.
            """;

        /// <summary>
        /// Builds the system prompt for the sparse decision agent.
        /// </summary>
        internal static string BuildExecutionDecisionSystemPrompt() =>
            ExecutionDecisionSystemPromptTemplate;

        /// <summary>
        /// Builds the sparse decision agent prompt.
        /// </summary>
        internal static string BuildExecutionDecisionPrompt(
            TransformTarget target,
            ExecutionDecisionPackage decisionPackage,
            string promptContextDirectory,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts = null)
        {
            TransformPromptSupport.EnsurePromptContextDirectory(promptContextDirectory);
            return string.Format(
                CultureInfo.InvariantCulture,
                ExecutionDecisionPromptTemplate,
                target.Id,
                BuildExecutionDecisionPackageSummary(
                    decisionPackage,
                    promptContextDirectory,
                    contextArtifacts));
        }

        /// <summary>
        /// Converts the decision package into a stable decision-facing text summary.
        /// </summary>
        private static string BuildExecutionDecisionPackageSummary(
            ExecutionDecisionPackage decisionPackage,
            string promptContextDirectory,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts)
        {
            var lines = new List<string> {
                $"- SessionId: {decisionPackage.AgentSessionId ?? "none"}",
                $"- CompletedPassCount: {decisionPackage.CompletedPassCount}",
                $"- IterationPassCount: {decisionPackage.IterationPassCount}",
                $"- SourceRevision: {decisionPackage.SourceRevision}",
                $"- LastActivityAt: {decisionPackage.LastActivityAt?.ToString("O", CultureInfo.InvariantCulture) ?? "none"}",
                $"- LastChangeAt: {decisionPackage.LastChangeAt?.ToString("O", CultureInfo.InvariantCulture) ?? "none"}",
                $"- ChangedFiles: {decisionPackage.ChangedFiles}",
                $"- LastValidationAt: {decisionPackage.LastValidationAt?.ToString("O", CultureInfo.InvariantCulture) ?? "none"}",
                $"- LastValidationPassed: {decisionPackage.LastValidationPassed?.ToString() ?? "none"}",
                $"- FailedValidationCount: {decisionPackage.FailedValidationCount}",
                $"- RequiredValidationCount: {decisionPackage.RequiredValidationCount}",
                $"- CurrentValidationCount: {decisionPackage.CurrentValidationCount}",
                $"- IsValidationStale: {decisionPackage.IsValidationStale}",
                $"- PatternScope: {decisionPackage.PatternScope ?? "all"}",
                $"- EvidenceAssessmentId: {decisionPackage.EvidenceAssessmentId ?? "none"}",
                $"- RequirementSetId: {decisionPackage.RequirementSetId ?? "none"}",
                $"- EvidenceAssessmentInputHash: {decisionPackage.EvidenceAssessmentInputHash ?? "none"}",
                $"- EvidenceAssessmentResolvedCount: {decisionPackage.EvidenceAssessmentResolvedCount}",
                $"- EvidenceAssessmentUnresolvedCount: {decisionPackage.EvidenceAssessmentUnresolvedCount}",
                $"- EvidenceAssessmentUnverifiedCount: {decisionPackage.EvidenceAssessmentUnverifiedCount}",
                $"- EvidenceAssessmentRejectedClaimCount: {decisionPackage.EvidenceAssessmentRejectedClaimCount}",
                $"- IssueEvidenceResolvedCount: {decisionPackage.IssueEvidenceResolvedCount}",
                $"- IssueEvidenceUnresolvedCount: {decisionPackage.IssueEvidenceUnresolvedCount}",
                $"- IssueEvidenceDiffCount: {decisionPackage.IssueEvidenceDiffCount}",
                $"- IssueEvidenceReviewCount: {decisionPackage.IssueEvidenceReviewCount}",
                $"- IssueEvidenceUncertainCount: {decisionPackage.IssueEvidenceUncertainCount}",
                $"- IssueEvidenceUnverifiedCount: {decisionPackage.IssueEvidenceUnverifiedCount}",
                $"- PatternResolvedCount: {decisionPackage.PatternResolvedCount}",
                $"- PatternUnresolvedCount: {decisionPackage.PatternUnresolvedCount}",
                $"- PatternUnverifiedCount: {decisionPackage.PatternUnverifiedCount}",
                $"- CurrentIssueTags: {(decisionPackage.DecisionTags.Count == 0 ? "none" : string.Join(", ", decisionPackage.DecisionTags))}"
            };
            if (!string.IsNullOrWhiteSpace(decisionPackage.ExecutionBlockedReason)) {
                lines.Add($"- ExecutionBlockedReason: {decisionPackage.ExecutionBlockedReason}");
            }
            if (decisionPackage.DecisionEnvelope is { } envelope) {
                lines.Add("- DecisionEnvelope:");
                lines.Add($"  - AllowedDecisions: {string.Join(", ", envelope.AllowedDecisions)}");
                lines.Add($"  - NoProgress: {envelope.NoProgressCount}/{envelope.NoProgressLimit}");
                lines.Add($"  - RunPasses: {envelope.IterationPassCount}/{envelope.PassLimit}");
                lines.Add($"  - SuggestedIssueTags: {(envelope.SuggestedIssueTags.Count == 0 ? "none" : string.Join(", ", envelope.SuggestedIssueTags))}");
                AppendDecisionReasonLines(lines, "HardBlockers", envelope.HardBlockers);
                AppendDecisionReasonLines(lines, "RetryableReasons", envelope.RetryableReasons);
                AppendDecisionReasonLines(lines, "NonRetryableReasons", envelope.NonRetryableReasons);
            }
            lines.Add("- EvidenceContextFiles:");
            AppendDecisionContextReferenceLines(
                lines,
                "FullChangedFilesContext",
                decisionPackage.FullTransformContext,
                promptContextDirectory,
                "decision-changed-files",
                "Read before deciding whether all changed files are accounted for.",
                "Changed files",
                contextArtifacts);
            AppendDecisionContextReferenceLines(
                lines,
                "FullValidationContext",
                decisionPackage.FullValidationContext,
                promptContextDirectory,
                "decision-validations",
                "Read before deciding whether validation evidence blocks Done.",
                "Validation results",
                contextArtifacts);
            AppendDecisionContextReferenceLines(
                lines,
                "FullPatternEvidenceContext",
                decisionPackage.FullPatternEvidenceContext,
                promptContextDirectory,
                "decision-pattern-evidence",
                "Read before deciding whether expected or forbidden pattern evidence blocks Done.",
                "Pattern evidence",
                contextArtifacts);
            AppendDecisionContextReferenceLines(
                lines,
                "FullIssueEvidenceContext",
                decisionPackage.FullIssueEvidenceContext,
                promptContextDirectory,
                "decision-issue-evidence",
                "Read before deciding whether imported issue evidence blocks Done.",
                "Issue evidence",
                contextArtifacts);
            AppendDecisionContextReferenceLines(
                lines,
                "FullEvidenceAssessmentContext",
                decisionPackage.FullEvidenceAssessmentContext,
                promptContextDirectory,
                "decision-evidence-assessment",
                "Read before deciding whether evidence requirements block Done.",
                "Evidence assessment",
                contextArtifacts);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Appends a full decision context file reference to the evidence index.
        /// </summary>
        private static void AppendDecisionContextReferenceLines(
            List<string> lines,
            string label,
            string content,
            string promptContextDirectory,
            string filePrefix,
            string readInstruction,
            string artifactLabel,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts)
        {
            if (string.IsNullOrWhiteSpace(content)) {
                return;
            }
            var fileName = TransformPromptSupport.BuildContentAddressedPromptContextFileName(
                "decision-context",
                filePrefix,
                content,
                "md");
            var reference = TransformPromptSupport.FormatPromptContextFileReference(
                content,
                promptContextDirectory,
                fileName,
                "decision context",
                readInstruction,
                artifactLabel,
                contextArtifacts);
            lines.Add($"- {label}:");
            lines.AddRange(reference.Split('\n').Select(line => $"  {line}"));
        }

        /// <summary>
        /// Appends deterministic decision reason lines.
        /// </summary>
        private static void AppendDecisionReasonLines(
            List<string> lines,
            string label,
            IReadOnlyList<ExecutionDecisionReason> reasons)
        {
            if (reasons is null || reasons.Count == 0) {
                lines.Add($"  - {label}: none");
                return;
            }
            lines.Add($"  - {label}:");
            lines.AddRange(reasons.Select(reason =>
                $"    - {reason.Code}: {reason.Summary} (tag={reason.IssueTag ?? "none"})"));
        }

        /// <summary>
        /// Runs the sparse decision proposal evaluation for the current target status.
        /// </summary>
        internal static async Task<ExecutionDecisionProposal> ProposeExecutionDecisionAsync(
            ICopilotSessionHost client,
            TransformTarget target,
            ExecutionDecisionPackage decisionPackage,
            int pass = 0,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            Action<string> onActivityChanged = null,
            Action<AgentPolicyEvent> onPolicyEvent = null,
            TransformEventSink eventSink = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ExecutionDecisionProposal decision = null;
            string sessionId = $"transform_decision_{Guid.NewGuid():N}";
            var policyHooks = PolicyEnforcer.CreateHooks(
                TransformExecutionPolicy.WithTransformContextAccess(
                    TransformExecutionPolicy.FromTransform(
                        target.Root,
                        target,
                        readOnly: true),
                    target.Root,
                    sessionId,
                    client.ProtectedDirectories),
                logger,
                onPolicyEvent);
            var activityHook = TransformHooks.CreateActivityHook(onActivityChanged);
            var toolAuditHook = TransformHooks.CreateEditToolHooks(
                target,
                eventSink,
                pass);
            var systemPrompt = BuildExecutionDecisionSystemPrompt();
            await using var session = await CreateExecutionDecisionSessionAsync(
                target,
                client,
                sessionId,
                systemMessage: systemPrompt,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: new CopilotSessionCapabilities {
                    AvailableTools = CopilotTools.Profiles.ReadOnly
                },
                tools: [
                    GetProposeExecutionDecisionTool((nextDecision, reason, tags) => decision = new ExecutionDecisionProposal {
                        Decision = nextDecision,
                        Reason = reason,
                        Tags = tags
                    })
                ],
                hooks: PolicyEnforcer.MergeHooks(policyHooks, toolAuditHook, activityHook),
                enableStreaming: true,
                logger: logger,
                cancellationToken: cancellationToken);
            var promptContextArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var prompt = BuildExecutionDecisionPrompt(
                target,
                decisionPackage,
                target.Root.ContextDirectory,
                promptContextArtifacts);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: TransformAgentPromptKinds.Decision,
                sessionId: sessionId,
                systemPrompt: systemPrompt,
                prompt: prompt,
                model: model,
                reasoningEffort: reasoningEffort,
                queueItemId: null,
                queueAttempt: null,
                pass: pass,
                promptContextArtifacts: promptContextArtifacts);
            var response = await session.SendAsync(
                prompt: prompt,
                onSessionEvent: evt => TransformPromptSupport.EmitSessionEvent(
                    eventSink,
                    target,
                    evt,
                    queueItemId: null,
                    queueAttempt: null,
                    pass),
                cancellationToken: cancellationToken);
            if (!response.Success) {
                throw new InvalidOperationException(
                    $"Execution decision agent did not complete successfully: {response.ErrorMessage}");
            }
            if (decision is null) {
                throw new InvalidOperationException("Execution decision agent did not report a decision.");
            }
            return decision with {
                Reason = string.IsNullOrWhiteSpace(decision.Reason)
                    ? "No decision reason provided."
                    : decision.Reason.Trim(),
                Tags = StringUtils.ToKebabCase(decision.Tags)
            };
        }

        /// <summary>
        /// Builds the decision package used by the sparse decision agent to propose the next execution action.
        /// </summary>
        internal static ExecutionDecisionPackage BuildExecutionDecisionPackage(
            TransformTarget target,
            TransformExecutionAgent.TargetPassOutcome executionOutcome = null,
            TransformEvidenceAssessment evidenceAssessment = null,
            string patternScope = null,
            ExecutionDecisionOptions decisionOptions = null,
            int iterationStartPassCount = 0)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            if (executionOutcome?.Status is TransformExecutionAgent.TargetPassStatus.Blocked) {
                ArgumentException.ThrowIfNullOrWhiteSpace(executionOutcome.BlockedReason);
            }
            decisionOptions ??= ExecutionDecisionOptions.Resolve(null, null);
            var normalizedPatternScope = StringUtils.ToKebabCase(patternScope);
            var snapshot = TransformDatabase.Open(target.Root.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(target.Root, target.Id);
            var state = snapshot.State;
            var selectedPatternIds = SelectExecutionPatterns(target.Root.LoadTransformPatterns(), normalizedPatternScope)
                .Select(pattern => pattern.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var patternInstances = (snapshot.PatternInstances ?? [])
                .Where(instance => selectedPatternIds.Contains(instance.PatternId))
                .ToList();
            var patternMetrics = BuildExecutionPatternEvidenceMetrics(target, normalizedPatternScope);
            var issueEvidence = snapshot.IssueEvidenceCapture;
            var issueRows = NormalizeExecutionIssueEvidenceRows(issueEvidence);
            var (Resolved, Unresolved, Diff, Review, Uncertain, Unverified) = BuildExecutionIssueEvidenceMetrics(issueRows);
            var contract = target.Root?.HasTransformContract() == true
                ? target.Root.LoadTransformContract()
                : null;
            var requiredValidations = contract?.Validations ?? [];
            var latestRequiredValidations = requiredValidations
                .Select(validation => TransformValidationEvidence.FindLatestValidationResult(snapshot.ValidationResults, validation))
                .Where(result => result is not null)
                .ToList();
            var isValidationStale = requiredValidations.Count > 0
                && latestRequiredValidations.Count > 0
                && latestRequiredValidations.Any(result => result.SourceRevision != state.SourceRevision);
            var fullPatternEvidenceContext = BuildDecisionPatternEvidenceContext(patternInstances);
            var patternEvidenceContextCount = patternInstances.Count;
            var decisionPackage = new ExecutionDecisionPackage {
                HasIssueAuthority = contract?.Scope.HasIssueAuthority == true,
                AgentSessionId = state.AgentSessionId,
                CompletedPassCount = state.CompletedPassCount,
                IterationPassCount = Math.Max(0, state.CompletedPassCount - Math.Max(0, iterationStartPassCount)),
                SourceRevision = state.SourceRevision,
                LastActivityAt = state.LastActivityAt,
                LastChangeAt = state.LastChangeAt,
                ChangedFiles = snapshot.ChangedFiles.Count,
                LastValidationAt = state.LastValidationAt,
                LastValidationPassed = latestRequiredValidations.Count == 0 ? null : latestRequiredValidations.All(v => v.Passed),
                FailedValidationCount = latestRequiredValidations.Count(v => !v.Passed),
                RequiredValidationCount = requiredValidations.Count,
                CurrentValidationCount = latestRequiredValidations.Count,
                IsValidationStale = isValidationStale,
                PatternScope = string.IsNullOrWhiteSpace(normalizedPatternScope) ? null : normalizedPatternScope,
                DecisionTags = StringUtils.ToKebabCase(state.DecisionTags),
                FullTransformContext = BuildDecisionChangedFilesContext(snapshot.ChangedFiles),
                FullValidationContext = BuildDecisionValidationContext(target, snapshot.ValidationResults),
                FullPatternEvidenceContext = fullPatternEvidenceContext,
                PatternEvidenceContextCount = patternEvidenceContextCount,
                FullIssueEvidenceContext = BuildDecisionIssueEvidenceContext(issueRows),
                IssueEvidenceContextCount = issueRows.Count,
                IssueEvidenceResolvedCount = Resolved,
                IssueEvidenceUnresolvedCount = Unresolved,
                IssueEvidenceDiffCount = Diff,
                IssueEvidenceReviewCount = Review,
                IssueEvidenceUncertainCount = Uncertain,
                IssueEvidenceUnverifiedCount = Unverified,
                FullEvidenceAssessmentContext = BuildDecisionEvidenceAssessmentContext(evidenceAssessment),
                EvidenceAssessmentContextCount = evidenceAssessment?.RequirementCount ?? 0,
                EvidenceAssessmentId = evidenceAssessment?.EvidenceAssessmentId,
                RequirementSetId = evidenceAssessment?.RequirementSetId,
                EvidenceAssessmentInputHash = evidenceAssessment?.InputHash,
                EvidenceAssessmentResolvedCount = evidenceAssessment?.ResolvedCount ?? 0,
                EvidenceAssessmentUnresolvedCount = evidenceAssessment?.UnresolvedCount ?? 0,
                EvidenceAssessmentUnverifiedCount = evidenceAssessment?.UnverifiedCount ?? 0,
                EvidenceAssessmentRejectedClaimCount = evidenceAssessment?.RejectedClaimCount ?? 0,
                PatternResolvedCount = patternMetrics.ResolvedCount,
                PatternUnresolvedCount = patternMetrics.UnresolvedCount,
                PatternUnverifiedCount = patternMetrics.UnverifiedCount,
                ExecutionBlockedReason = executionOutcome?.Status is TransformExecutionAgent.TargetPassStatus.Blocked
                    ? executionOutcome.BlockedReason
                    : null
            };
            decisionPackage = decisionPackage with {
                ProgressBlockers = BuildExecutionProgressBlockers(
                    decisionPackage,
                    issueRows,
                    patternInstances)
            };
            return decisionPackage with {
                DecisionEnvelope = BuildExecutionDecisionEnvelope(decisionPackage, state, decisionOptions)
            };
        }


        /// <summary>
        /// Builds stable actionable blocker identities for semantic no-progress detection.
        /// </summary>
        private static List<ExecutionProgressBlocker> BuildExecutionProgressBlockers(
            ExecutionDecisionPackage decisionPackage,
            IReadOnlyList<TransformIssueEvidenceRow> issueRows,
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            var blockers = new List<ExecutionProgressBlocker>();
            AddValidationProgressBlockers(decisionPackage, blockers);
            AddIssueProgressBlockers(issueRows, blockers);
            AddPatternProgressBlockers(patternInstances, blockers);
            return [.. blockers
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Key))
                .GroupBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var first = group.OrderBy(blocker => blocker.Code, StringComparer.OrdinalIgnoreCase).First();
                    return first with {
                        Score = Math.Max(1, group.Sum(blocker => Math.Max(1, blocker.Score))),
                        Summary = first.Summary
                    };
                })
                .OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Adds validation blockers that represent actionable validation progress.
        /// </summary>
        private static void AddValidationProgressBlockers(
            ExecutionDecisionPackage decisionPackage,
            List<ExecutionProgressBlocker> blockers)
        {
            if (decisionPackage.RequiredValidationCount > 0
                && decisionPackage.CurrentValidationCount < decisionPackage.RequiredValidationCount) {
                blockers.Add(ProgressBlocker(
                    "validation:missing:required",
                    TransformEvidenceObservationKinds.ValidationMissing,
                    "validation",
                    Math.Max(1, decisionPackage.RequiredValidationCount - decisionPackage.CurrentValidationCount),
                    "Required validation evidence is missing."));
            }
            if (decisionPackage.IsValidationStale) {
                blockers.Add(ProgressBlocker(
                    "validation:stale:required",
                    "validation-stale",
                    "validation",
                    1,
                    "Validation evidence is for an older source revision."));
            }
            if (decisionPackage.CurrentValidationCount > 0 && decisionPackage.LastValidationPassed != true) {
                blockers.Add(ProgressBlocker(
                    "validation:failed:latest",
                    TransformEvidenceObservationKinds.ValidationFailed,
                    "validation",
                    Math.Max(1, decisionPackage.FailedValidationCount),
                    "Latest validation evidence failed or is unknown."));
            }
        }

        /// <summary>
        /// Adds unresolved issue blockers keyed by stable issue identity.
        /// </summary>
        private static void AddIssueProgressBlockers(
            IReadOnlyList<TransformIssueEvidenceRow> issueRows,
            List<ExecutionProgressBlocker> blockers)
        {
            foreach (var row in issueRows ?? []) {
                if (!string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                blockers.Add(ProgressBlocker(
                    $"issue:unresolved:{IssueProgressKey(row)}",
                    "issue-evidence-unresolved",
                    "issue-evidence",
                    1,
                    $"{row.Code ?? row.IssueId ?? "issue"} remains unresolved at {row.FilePath}:{TransformIssueEvidencePresentation.FormatSpan(row)}."));
            }
        }

        /// <summary>
        /// Adds pattern-evidence blockers keyed by current unresolved instance.
        /// </summary>
        private static void AddPatternProgressBlockers(
            IReadOnlyList<ChangePatternInstance> patternInstances,
            List<ExecutionProgressBlocker> blockers)
        {
            foreach (var instance in patternInstances ?? []) {
                if (!string.Equals(instance.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal)) {
                    continue;
                }
                blockers.Add(ProgressBlocker(
                    $"pattern:unresolved:{instance.InstanceId}",
                    ChangePatternEvidenceVocabulary.UnresolvedReasonCode,
                    ChangePatternEvidenceVocabulary.Kind,
                    1,
                    $"{instance.PatternId} is unresolved at {instance.FilePath}: {instance.Reason}."));
            }
        }

        /// <summary>
        /// Creates one normalized progress blocker.
        /// </summary>
        private static ExecutionProgressBlocker ProgressBlocker(
            string key,
            string code,
            string issueTag,
            int score,
            string summary) =>
            new() {
                Key = NormalizeProgressKey(key),
                Code = StringUtils.ToKebabCase(code).TrimToNull(),
                IssueTag = StringUtils.ToKebabCase(issueTag).TrimToNull(),
                Score = Math.Max(1, score),
                Summary = summary.TrimToNull() ?? key
            };

        /// <summary>
        /// Normalizes a semantic progress key without collapsing its namespace separators.
        /// </summary>
        private static string NormalizeProgressKey(string key) =>
            string.Join(':', (key ?? string.Empty)
                .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => StringUtils.ToKebabCase(part).TrimToNull())
                .Where(part => !string.IsNullOrWhiteSpace(part)))
            .TrimToNull();

        /// <summary>
        /// Returns a stable issue key that excludes review and hunk-classification churn.
        /// </summary>
        private static string IssueProgressKey(TransformIssueEvidenceRow row)
        {
            var fingerprint = row.Fingerprint.TrimToNull();
            if (!string.IsNullOrWhiteSpace(fingerprint)) {
                return StableProgressKeyHash("fingerprint", fingerprint);
            }
            var issueId = row.IssueId.TrimToNull();
            if (!string.IsNullOrWhiteSpace(issueId)) {
                return StableProgressKeyHash("issue-id", issueId);
            }
            return StableProgressKeyHash(
                "issue-shape",
                row.FilePath.TrimToNull() ?? string.Empty,
                row.StartLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                row.EndLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                row.Code.TrimToNull() ?? string.Empty,
                row.Message.TrimToNull() ?? string.Empty);
        }

        /// <summary>
        /// Builds the deterministic decision proposal envelope for a decision.
        /// </summary>
        internal static ExecutionDecisionEnvelope BuildExecutionDecisionEnvelope(
            ExecutionDecisionPackage decisionPackage,
            TargetExecutionState state = null,
            ExecutionDecisionOptions decisionOptions = null)
        {
            ArgumentNullException.ThrowIfNull(decisionPackage, nameof(decisionPackage));
            state ??= new TargetExecutionState();
            decisionOptions ??= ExecutionDecisionOptions.Resolve(null, null);
            var hardBlockers = new List<ExecutionDecisionReason>();
            var retryableReasons = new List<ExecutionDecisionReason>();
            var nonRetryableReasons = new List<ExecutionDecisionReason>();
            var executionBlocked = !string.IsNullOrWhiteSpace(decisionPackage.ExecutionBlockedReason);
            if (executionBlocked) {
                var reason = Reason("execution-blocked", decisionPackage.ExecutionBlockedReason, "needs-review");
                hardBlockers.Add(reason);
                nonRetryableReasons.Add(reason);
            }
            AddValidationReasons(decisionPackage, hardBlockers, retryableReasons);
            AddIssueReasons(decisionPackage, hardBlockers, retryableReasons);
            AddPatternReasons(decisionPackage, hardBlockers, retryableReasons);
            var activeProgressBlockers = NormalizeProgressBlockers(decisionPackage.ProgressBlockers, hardBlockers);
            var nextProgressBlockers = UpdateProgressBlockerState(state.DecisionProgressBlockers, activeProgressBlockers);
            var progressSignature = CreateProgressSignature(nextProgressBlockers);
            var hasScoreImprovement = HasProgressScoreImprovement(state.DecisionProgressBlockers, nextProgressBlockers);
            var hasHardBlockers = hardBlockers.Count > 0;
            var noProgressCount = hasHardBlockers && string.Equals(
                state.DecisionProgressSignature,
                progressSignature,
                StringComparison.Ordinal)
                && !hasScoreImprovement
                ? Math.Max(0, state.NoProgressPassCount) + 1
                : 0;
            var passLimitReached = hasHardBlockers && decisionPackage.IterationPassCount >= decisionOptions.PassLimit;
            if (passLimitReached) {
                nonRetryableReasons.Add(Reason(
                    "pass-limit",
                    $"Current iteration completed {decisionPackage.IterationPassCount} target pass(es) and reached pass limit {decisionOptions.PassLimit}.",
                    "pass-limit"));
            }
            var staleProgressBlockers = nextProgressBlockers
                .Where(blocker => blocker.StaleCount >= decisionOptions.NoProgressLimit)
                .OrderByDescending(blocker => blocker.StaleCount)
                .ThenBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var noProgressExhausted = hasHardBlockers && noProgressCount >= decisionOptions.NoProgressLimit;
            if (noProgressExhausted) {
                nonRetryableReasons.Add(Reason(
                    "no-progress",
                    $"No deterministic progress for {noProgressCount} decision(s).",
                    "no-progress"));
            }
            if (staleProgressBlockers.Count > 0) {
                nonRetryableReasons.Add(Reason(
                    "stale-blocker",
                    $"Semantic blocker(s) remained stale for {decisionOptions.NoProgressLimit} decision(s): {FormatStaleProgressBlockers(staleProgressBlockers)}.",
                    "no-progress"));
            }
            var completionAllowed = !hasHardBlockers;
            var staleBlockerExhausted = staleProgressBlockers.Count > 0;
            var continuationAllowed = !completionAllowed
                && !executionBlocked
                && !passLimitReached
                && !noProgressExhausted
                && !staleBlockerExhausted
                && retryableReasons.Count > 0;
            List<ExecutionDecisionKind> allowedDecisions = completionAllowed
                ? [ExecutionDecisionKind.Done]
                : continuationAllowed
                    ? [ExecutionDecisionKind.Resume]
                    : [ExecutionDecisionKind.Blocked];
            var suggestedTags = StringUtils.ToKebabCase(hardBlockers
                .Concat(nonRetryableReasons)
                .Select(reason => reason.IssueTag)
                .Where(tag => !string.IsNullOrWhiteSpace(tag)));
            if (noProgressExhausted) {
                suggestedTags = StringUtils.ToKebabCase(suggestedTags.Concat(["no-progress", "needs-review"]));
            }
            if (staleBlockerExhausted) {
                suggestedTags = StringUtils.ToKebabCase(suggestedTags.Concat(["stale-blocker", "no-progress", "needs-review"]));
            }
            if (passLimitReached) {
                suggestedTags = StringUtils.ToKebabCase(suggestedTags.Concat(["pass-limit", "needs-review"]));
            }
            return new ExecutionDecisionEnvelope {
                AllowedDecisions = allowedDecisions,
                HardBlockers = hardBlockers,
                RetryableReasons = retryableReasons,
                NonRetryableReasons = nonRetryableReasons,
                SuggestedIssueTags = suggestedTags,
                ProgressSignature = progressSignature,
                ProgressBlockers = nextProgressBlockers,
                StaleProgressBlockers = staleProgressBlockers,
                MaxStaleBlockerCount = nextProgressBlockers.Count == 0 ? 0 : nextProgressBlockers.Max(blocker => blocker.StaleCount),
                StaleBlockerLimit = decisionOptions.NoProgressLimit,
                NoProgressCount = noProgressCount,
                NoProgressLimit = decisionOptions.NoProgressLimit,
                IterationPassCount = decisionPackage.IterationPassCount,
                PassLimit = decisionOptions.PassLimit
            };
        }

        /// <summary>
        /// Adds deterministic validation reasons to the decision envelope.
        /// </summary>
        private static void AddValidationReasons(
            ExecutionDecisionPackage decisionPackage,
            List<ExecutionDecisionReason> hardBlockers,
            List<ExecutionDecisionReason> retryableReasons)
        {
            if (decisionPackage.RequiredValidationCount <= 0) {
                return;
            }
            if (decisionPackage.CurrentValidationCount < decisionPackage.RequiredValidationCount) {
                AddRetryableHardBlocker(
                    hardBlockers,
                    retryableReasons,
                    TransformEvidenceObservationKinds.ValidationMissing,
                    $"Validation evidence covers {decisionPackage.CurrentValidationCount}/{decisionPackage.RequiredValidationCount} required command(s).",
                    "validation");
            }
            if (decisionPackage.IsValidationStale) {
                AddRetryableHardBlocker(
                    hardBlockers,
                    retryableReasons,
                    "validation-stale",
                    "Validation evidence is not for the current source revision.",
                    "validation");
            }
            if (decisionPackage.CurrentValidationCount > 0 && decisionPackage.LastValidationPassed != true) {
                AddRetryableHardBlocker(
                    hardBlockers,
                    retryableReasons,
                    TransformEvidenceObservationKinds.ValidationFailed,
                    "Latest validation evidence is failed or unknown.",
                    "validation");
            }
        }

        /// <summary>
        /// Adds deterministic issue evidence reasons to the decision envelope.
        /// </summary>
        private static void AddIssueReasons(
            ExecutionDecisionPackage decisionPackage,
            List<ExecutionDecisionReason> hardBlockers,
            List<ExecutionDecisionReason> retryableReasons)
        {
            AddCountReason(decisionPackage.IssueEvidenceUnresolvedCount, "issue-evidence-unresolved", "issue-evidence", "Issue evidence row(s) remain unresolved.", hardBlockers, retryableReasons);
            AddCountReason(decisionPackage.IssueEvidenceUnverifiedCount, "issue-evidence-unverified", "issue-evidence", "Issue evidence row(s) remain unverified.", hardBlockers, retryableReasons);
        }

        /// <summary>
        /// Adds deterministic pattern evidence reasons to the decision envelope.
        /// </summary>
        private static void AddPatternReasons(
            ExecutionDecisionPackage decisionPackage,
            List<ExecutionDecisionReason> hardBlockers,
            List<ExecutionDecisionReason> retryableReasons)
        {
            AddCountReason(
                decisionPackage.PatternUnresolvedCount,
                ChangePatternEvidenceVocabulary.UnresolvedReasonCode,
                ChangePatternEvidenceVocabulary.Kind,
                "Pattern instance(s) remain unresolved.",
                hardBlockers,
                retryableReasons);
            if (decisionPackage.PatternUnverifiedCount > 0) {
                hardBlockers.Add(Reason(
                    ChangePatternEvidenceVocabulary.UnverifiedReasonCode,
                    $"Pattern evidence is limited for {decisionPackage.PatternUnverifiedCount} current instance(s).",
                    ChangePatternEvidenceVocabulary.Kind));
            }
        }

        /// <summary>
        /// Adds a count-backed deterministic reason when count is non-zero.
        /// </summary>
        private static void AddCountReason(
            int count,
            string code,
            string issueTag,
            string summary,
            List<ExecutionDecisionReason> hardBlockers,
            List<ExecutionDecisionReason> retryableReasons)
        {
            if (count <= 0) {
                return;
            }
            AddRetryableHardBlocker(
                hardBlockers,
                retryableReasons,
                code,
                $"{summary} Count={count}.",
                issueTag);
        }

        /// <summary>
        /// Adds the same deterministic reason as both a Done blocker and autonomous retry reason.
        /// </summary>
        private static void AddRetryableHardBlocker(
            List<ExecutionDecisionReason> hardBlockers,
            List<ExecutionDecisionReason> retryableReasons,
            string code,
            string summary,
            string issueTag)
        {
            var reason = Reason(code, summary, issueTag);
            hardBlockers.Add(reason);
            retryableReasons.Add(reason);
        }

        /// <summary>
        /// Creates a deterministic decision reason.
        /// </summary>
        private static ExecutionDecisionReason Reason(string code, string summary, string issueTag) =>
            new() {
                Code = StringUtils.ToKebabCase(code),
                Summary = summary.TrimToNull() ?? code,
                IssueTag = StringUtils.ToKebabCase(issueTag).TrimToNull()
            };

        /// <summary>
        /// Returns semantic progress blockers from the decision package, or a coarse fallback for direct envelope callers.
        /// </summary>
        private static List<ExecutionProgressBlocker> NormalizeProgressBlockers(
            IReadOnlyList<ExecutionProgressBlocker> progressBlockers,
            IReadOnlyList<ExecutionDecisionReason> hardBlockers)
        {
            var blockers = (progressBlockers ?? [])
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Key))
                .Select(blocker => ProgressBlocker(
                    blocker.Key,
                    blocker.Code,
                    blocker.IssueTag,
                    blocker.Score,
                    blocker.Summary))
                .ToList();
            if (blockers.Count > 0 || hardBlockers is null || hardBlockers.Count == 0) {
                return [.. blockers.OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)];
            }
            return [.. hardBlockers
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Code))
                .Select(blocker => ProgressBlocker(
                    $"reason:{blocker.Code}",
                    blocker.Code,
                    blocker.IssueTag,
                    1,
                    blocker.Summary))
                .OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Updates persisted per-blocker stale counters from active blockers.
        /// </summary>
        private static List<TargetDecisionProgressBlocker> UpdateProgressBlockerState(
            IReadOnlyList<TargetDecisionProgressBlocker> previous,
            IReadOnlyList<ExecutionProgressBlocker> active)
        {
            var now = DateTime.UtcNow;
            var previousByKey = (previous ?? [])
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Key))
                .GroupBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(blocker => blocker.LastSeenAt).First(), StringComparer.OrdinalIgnoreCase);
            return [.. (active ?? [])
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Key))
                .GroupBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var current = group.OrderBy(blocker => blocker.Code, StringComparer.OrdinalIgnoreCase).First();
                    var score = Math.Max(1, group.Sum(blocker => Math.Max(1, blocker.Score)));
                    if (!previousByKey.TryGetValue(current.Key, out var prior)) {
                        return new TargetDecisionProgressBlocker {
                            Key = current.Key,
                            Code = current.Code,
                            IssueTag = current.IssueTag,
                            Score = score,
                            StaleCount = 0,
                            Summary = current.Summary,
                            FirstSeenAt = now,
                            LastSeenAt = now
                        };
                    }
                    var improved = score < Math.Max(1, prior.Score);
                    return new TargetDecisionProgressBlocker {
                        Key = current.Key,
                        Code = current.Code,
                        IssueTag = current.IssueTag,
                        Score = score,
                        StaleCount = improved ? 0 : Math.Max(0, prior.StaleCount) + 1,
                        Summary = current.Summary,
                        FirstSeenAt = improved ? now : prior.FirstSeenAt,
                        LastSeenAt = now
                    };
                })
                .OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns true when at least one persisted blocker has a lower score in the current decision.
        /// </summary>
        private static bool HasProgressScoreImprovement(
            IReadOnlyList<TargetDecisionProgressBlocker> previous,
            IReadOnlyList<TargetDecisionProgressBlocker> current)
        {
            var currentByKey = (current ?? [])
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker?.Key))
                .ToDictionary(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var prior in previous ?? []) {
                if (string.IsNullOrWhiteSpace(prior?.Key)) {
                    continue;
                }
                if (currentByKey.TryGetValue(prior.Key, out var next)
                    && Math.Max(1, next.Score) < Math.Max(1, prior.Score)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Formats stale blocker diagnostics for decision reasons.
        /// </summary>
        private static string FormatStaleProgressBlockers(IReadOnlyList<TargetDecisionProgressBlocker> blockers) =>
            string.Join(", ", (blockers ?? [])
                .OrderByDescending(blocker => blocker.StaleCount)
                .ThenBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Select(blocker => $"{blocker.Key} score={blocker.Score} stale={blocker.StaleCount}"));

        /// <summary>
        /// Creates a compact semantic progress signature from active blocker identities.
        /// </summary>
        private static string CreateProgressSignature(IReadOnlyList<TargetDecisionProgressBlocker> blockers)
        {
            var builder = new StringBuilder();
            builder.AppendLine("decision-progress:v2");
            foreach (var blocker in (blockers ?? []).OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)) {
                builder.AppendLine($"blocker:{blocker.Key}");
            }
            return HashUtils.GetHash(builder.ToString());
        }

        /// <summary>
        /// Hashes stable progress-key parts.
        /// </summary>
        private static string StableProgressKeyHash(params string[] parts) =>
            HashUtils.GetSha256Hex(string.Join(
                '\u001f',
                parts.Select(part => part.TrimToNull() ?? string.Empty)))[..20];

        /// <summary>
        /// Builds full changed-file decision context.
        /// </summary>
        private static string BuildDecisionChangedFilesContext(IReadOnlyList<FileTransform> changedFiles)
        {
            if (changedFiles is null || changedFiles.Count == 0) {
                return null;
            }
            var lines = new List<string> {
                $"Changed files: {changedFiles.Count.ToString(CultureInfo.InvariantCulture)}"
            };
            lines.AddRange(changedFiles
                .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(file => $"- {file.ChangeType}: {file.FilePath}"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Builds full validation decision context.
        /// </summary>
        private static string BuildDecisionValidationContext(
            TransformTarget target,
            IReadOnlyList<TransformValidationResult> validationResults)
        {
            if (validationResults is null || validationResults.Count == 0) {
                return null;
            }
            var lines = new List<string> {
                $"Validation event records: {validationResults.Count.ToString(CultureInfo.InvariantCulture)}"
            };
            foreach (var validation in validationResults.OrderBy(validation => validation.Command, StringComparer.OrdinalIgnoreCase)) {
                var label = validation.Name.TrimToNull() ?? validation.ValidationId.TrimToNull() ?? validation.Command;
                var status = validation.Status.TrimToNull() ?? (validation.Passed ? "passed" : "failed");
                lines.Add($"- {status}: {label} (exit {validation.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})");
                lines.Add($"  command: {validation.Command ?? validation.ContractCommand ?? "none"}");
                if (string.IsNullOrWhiteSpace(validation.Output)
                    && !string.IsNullOrWhiteSpace(validation.OutputPath)) {
                    lines.Add($"  outputPath: {PathUtils.Normalize(Path.Combine(target.Root.StateDirectory, validation.OutputPath))}");
                }
                if (!string.IsNullOrWhiteSpace(validation.Output)) {
                    lines.Add("  output:");
                    lines.AddRange(IndentDecisionContextBlock(validation.Output));
                }
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Builds full pattern evidence decision context.
        /// </summary>
        private static string BuildDecisionPatternEvidenceContext(
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            if (patternInstances is null || patternInstances.Count == 0) {
                return null;
            }
            var lines = new List<string> {
                $"Pattern instances: {patternInstances.Count.ToString(CultureInfo.InvariantCulture)}"
            };
            foreach (var instance in patternInstances
                .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                lines.Add($"- [{instance.PatternId}] {instance.Status}: {instance.Reason} at {instance.FilePath} (edit={instance.EditKey ?? "none"}, instance={instance.InstanceId})");
                foreach (var occurrence in instance.Occurrences ?? []) {
                    lines.Add($"  - {occurrence.FormName}/{occurrence.FormRole} {occurrence.Side} {occurrence.FilePath}:{occurrence.StartLine}:{occurrence.StartColumn}-{occurrence.EndLine}:{occurrence.EndColumn} (fact={occurrence.SelectedFactId ?? "none"})");
                }
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Builds full issue evidence decision context.
        /// </summary>
        private static string BuildDecisionIssueEvidenceContext(IReadOnlyList<TransformIssueEvidenceRow> rows)
        {
            if (rows is null || rows.Count == 0) {
                return null;
            }
            var (Resolved, Unresolved, Diff, Review, Uncertain, Unverified) = BuildExecutionIssueEvidenceMetrics(rows);
            var lines = new List<string> {
                $"Issue evidence rows: {rows.Count.ToString(CultureInfo.InvariantCulture)}",
                $"Counts: resolved={Resolved}, unresolved={Unresolved}, diff={Diff}, review={Review}, uncertain={Uncertain}, unverified={Unverified}"
            };
            lines.AddRange(rows
                .OrderBy(row => TransformIssueEvidencePresentation.StatusRank(row.Status))
                .ThenBy(row => row.Ordinal)
                .Select(row => $"- {FormatIssueEvidenceRow(row)}"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Builds the full evidence assessment decision context.
        /// </summary>
        private static string BuildDecisionEvidenceAssessmentContext(TransformEvidenceAssessment evidenceAssessment)
        {
            if (evidenceAssessment is null) {
                return null;
            }
            var lines = new List<string> {
                $"EvidenceAssessmentId: {evidenceAssessment.EvidenceAssessmentId ?? "none"}",
                $"InputHash: {evidenceAssessment.InputHash ?? "none"}",
                $"Requirements: {evidenceAssessment.RequirementCount.ToString(CultureInfo.InvariantCulture)}",
                $"Results: {(evidenceAssessment.Results?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}",
                $"ReviewClaims: {(evidenceAssessment.ReviewClaims?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}"
            };
            foreach (var requirement in (evidenceAssessment.Requirements ?? []).OrderBy(requirement => requirement.Ordinal)) {
                lines.Add($"- requirement {requirement.RequirementId}: status={requirement.Status}, pattern={requirement.PatternId}/{requirement.Form}, basis={requirement.Basis ?? "none"}");
                lines.Add($"  role: {requirement.PatternRole ?? "none"}/{requirement.FormRole ?? "none"}");
                lines.Add($"  expected: {requirement.ExpectedPresence ?? "none"}, capability={requirement.Capability ?? "none"}");
                lines.Add($"  summary: {requirement.Summary ?? requirement.Reason ?? "none"}");
            }
            var requirementOrder = (evidenceAssessment.Requirements ?? [])
                .GroupBy(requirement => requirement.RequirementId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Min(requirement => requirement.Ordinal), StringComparer.OrdinalIgnoreCase);
            foreach (var result in (evidenceAssessment.Results ?? [])
                .OrderBy(result => requirementOrder.GetValueOrDefault(result.RequirementId, int.MaxValue))
                .ThenBy(result => result.RequirementId, StringComparer.OrdinalIgnoreCase)) {
                lines.Add($"- result {result.RequirementId}: status={result.Status}, basis={result.Basis ?? "none"}, matches={result.MatchCount.ToString(CultureInfo.InvariantCulture)} in {result.FileCount.ToString(CultureInfo.InvariantCulture)} file(s), summary={result.Summary ?? "none"}");
            }
            foreach (var claim in (evidenceAssessment.ReviewClaims ?? [])
                .OrderBy(claim => requirementOrder.GetValueOrDefault(claim.RequirementId, int.MaxValue))
                .ThenBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                lines.Add($"- review claim {claim.ClaimId}: requirement={claim.RequirementId}, status={claim.Status}, validation={claim.ValidationStatus ?? "none"}, rejection={claim.RejectionReason ?? "none"}");
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Indents a full context block for markdown prompt readability.
        /// </summary>
        private static IEnumerable<string> IndentDecisionContextBlock(string value) =>
            StringUtils.NormalizeLineEndings(value)
                .Split('\n')
                .Select(line => $"    {line.TrimEnd('\r')}");

        /// <summary>
        /// Normalizes issue evidence rows to location-level decision evidence.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceRow> NormalizeExecutionIssueEvidenceRows(
            TransformIssueEvidenceCapture issueEvidence)
        {
            if (issueEvidence is null || issueEvidence.Rows.Count == 0) {
                return [];
            }
            return [.. issueEvidence.Rows
                .GroupBy(TransformIssueEvidenceIdentity.CreateLocationKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var ordered = group
                        .OrderBy(row => TransformIssueEvidencePresentation.StatusRank(row.Status))
                        .ThenBy(row => row.Ordinal)
                        .ToList();
                    var representative = ordered[0];
                    var status = ordered.Any(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase))
                        ? TransformIssueEvidenceStatuses.Unresolved
                        : ordered.Any(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unverified, StringComparison.OrdinalIgnoreCase))
                            ? TransformIssueEvidenceStatuses.Unverified
                            : TransformIssueEvidenceStatuses.Resolved;
                    return representative with {
                        Status = status,
                        Ordinal = ordered.Min(row => row.Ordinal)
                    };
                })];
        }

        /// <summary>
        /// Builds normalized issue evidence metrics for execution context.
        /// </summary>
        private static (int Resolved, int Unresolved, int Diff, int Review, int Uncertain, int Unverified)
            BuildExecutionIssueEvidenceMetrics(IReadOnlyList<TransformIssueEvidenceRow> rows) =>
            (
                rows?.Count(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Resolved, StringComparison.OrdinalIgnoreCase)) ?? 0,
                rows?.Count(row => string.Equals(row.Status, TransformIssueEvidenceStatuses.Unresolved, StringComparison.OrdinalIgnoreCase)) ?? 0,
                rows?.Count(row => string.Equals(row.EvidenceKind, TransformIssueEvidenceKinds.Diff, StringComparison.OrdinalIgnoreCase)) ?? 0,
                rows?.Count(row => string.Equals(row.EvidenceKind, TransformIssueEvidenceKinds.Review, StringComparison.OrdinalIgnoreCase)) ?? 0,
                rows?.Count(row => string.Equals(row.Certainty, TransformIssueEvidenceCertainties.Uncertain, StringComparison.OrdinalIgnoreCase)) ?? 0,
                rows?.Count(row => string.Equals(row.Certainty, TransformIssueEvidenceCertainties.Unverified, StringComparison.OrdinalIgnoreCase)) ?? 0
            );

        /// <summary>
        /// Formats one issue evidence row for execution prompts.
        /// </summary>
        private static string FormatIssueEvidenceRow(TransformIssueEvidenceRow row)
        {
            var line = TransformIssueEvidencePresentation.FormatSpan(row);
            var label = row.Code.TrimToNull() ?? row.Message.TrimToNull() ?? $"{row.FilePath}:{line}";
            var review = row.ReviewMode.TrimToNull() is null ? "" : $", review={row.ReviewMode}";
            return $"{row.Status}: {label} at {row.FilePath}:{line} ({row.Certainty}, {row.Reason}{review})";
        }

        /// <summary>
        /// Creates a fresh execution decision session.
        /// </summary>
        private static async Task<ICopilotSession> CreateExecutionDecisionSessionAsync(
            TransformTarget target,
            ICopilotSessionHost client,
            string sessionId,
            string systemMessage,
            string model,
            ReasoningEffort? reasoningEffort,
            CopilotSessionCapabilities capabilities = null,
            IEnumerable<AIFunction> tools = null,
            SessionHooks hooks = null,
            bool enableStreaming = false,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            return await client.CreateOrResumeSessionAsync(
                sessionId: sessionId,
                resumeSession: false,
                systemMessage: systemMessage,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: capabilities,
                tools: tools,
                hooks: hooks,
                enableStreaming: enableStreaming,
                logger: logger,
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Builds structured pattern evidence counts for decision grounding.
        /// </summary>
        internal static PatternEvidenceMetrics BuildExecutionPatternEvidenceMetrics(TransformTarget target, string patternScope = null)
        {
            return LoadExecutionPatternEvidenceMetrics(target, patternScope);
        }

        /// <summary>
        /// Builds pattern evidence metrics from the current target snapshot.
        /// </summary>
        private static PatternEvidenceMetrics LoadExecutionPatternEvidenceMetrics(
            TransformTarget target,
            string patternScope)
        {
            if (target?.Root is null || !target.Root.HasTransformContract()) {
                return new PatternEvidenceMetrics();
            }
            var patterns = SelectExecutionPatterns(target.Root.LoadTransformPatterns(), patternScope);
            var patternIds = patterns
                .Select(pattern => pattern.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var snapshot = TransformDatabase.Open(target.Root.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(target.Root, target.Id);
            var instances = (snapshot.PatternInstances ?? [])
                .Where(instance => patternIds.Contains(instance.PatternId))
                .ToList();
            return new PatternEvidenceMetrics(
                instances.Count(instance => string.Equals(instance.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal)),
                instances.Count(instance => string.Equals(instance.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal)),
                instances.Count(instance => string.Equals(instance.Status, ChangePatternInstanceStatuses.Unverified, StringComparison.Ordinal)));
        }

        /// <summary>
        /// Applies the optional execution pattern scope to a pattern set.
        /// </summary>
        internal static List<ChangePattern> SelectExecutionPatterns(
            IReadOnlyList<ChangePattern> patterns,
            string patternScope)
        {
            if (patterns is null || patterns.Count == 0) {
                return [];
            }
            var normalizedPatternScope = StringUtils.ToKebabCase(patternScope);
            if (string.IsNullOrWhiteSpace(normalizedPatternScope)) {
                return [.. patterns];
            }
            return [.. patterns.Where(pattern => string.Equals(
                pattern.Id,
                normalizedPatternScope,
                StringComparison.OrdinalIgnoreCase))];
        }
    }

    /// <summary>
    /// Builds execution policies for transform agent sessions.
    /// </summary>
    internal static class TransformExecutionPolicy
    {
        /// <summary>
        /// Extends an execution policy with transform context and current-session scratch access.
        /// </summary>
        internal static ExecutionPolicy WithTransformContextAccess(
            ExecutionPolicy policy,
            Transform transform,
            string sessionId,
            IReadOnlyList<string> protectedDirectories)
        {
            ArgumentNullException.ThrowIfNull(policy);
            if (transform is null || string.IsNullOrWhiteSpace(sessionId)) {
                return policy;
            }
            var scratchDirectory = transform.GetScratchDirectory(sessionId);
            Directory.CreateDirectory(scratchDirectory);
            return policy with {
                ContextDirectory = transform.ContextDirectory,
                ScratchDirectory = scratchDirectory,
                ProtectedDirectories = [..
                    (policy.ProtectedDirectories ?? [])
                    .Concat([
                        TransformDataPaths.GetOwningWorkspaceStateDirectory(transform.StateDirectory),
                        StorageUtils.GetDefaultDataRoot()
                    ])
                    .Concat(protectedDirectories ?? [])
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(PathUtils.PathComparison)]
            };
        }

        /// <summary>
        /// Creates an execution policy for a target-level agent.
        /// </summary>
        internal static ExecutionPolicy FromTransform(
            Transform transform,
            TransformTarget target,
            bool readOnly = false,
            bool allowGitWrites = false,
            bool allowReadsOutsideBoundary = true,
            bool allowReadsInNestedRepos = true)
        {
            var access = transform.LoadTransformContract()?.Access ?? new();
            return new ExecutionPolicy {
                WorkspaceBoundary = target?.WorkspaceDirectory
                    ?? transform.WorkspaceMetadata?.WorkspaceRoot,
                RootWorkspaceBoundary = ResolveRootWorkspace(transform),
                StateDirectory = transform.StateDirectory,
                Filters = target?.FilterSettings,
                RootFilters = transform.FilterSettings,
                DeniedPaths = access.Deny,
                ReadOnly = readOnly,
                AllowGitWrites = allowGitWrites,
                AllowReadsOutsideBoundary = allowReadsOutsideBoundary && access.AllowExternalReads,
                AllowReadsInNestedRepos = allowReadsInNestedRepos
            };
        }

        /// <summary>
        /// Resolves the root workspace directory from persisted transform metadata.
        /// </summary>
        private static string ResolveRootWorkspace(Transform transform)
        {
            return transform.WorkspaceMetadata?.WorkspaceRoot;
        }
    }

    /// <summary>
    /// Owns the shared read-only Copilot session lifecycle for structured transform reports.
    /// </summary>
    internal static class TransformReportSession
    {
        /// <summary>
        /// Runs one fresh read-only session and requires an accepted tool result.
        /// </summary>
        internal static async Task<TResult> RunAsync<TResult>(
            ICopilotSessionHost client,
            Transform transform,
            string systemPrompt,
            ContextPackage context,
            AIFunction reportTool,
            Func<TResult> getReported,
            Func<string, Exception> createException,
            string promptKind,
            string sessionPrefix,
            string operationName,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
            where TResult : class
        {
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(context, nameof(context));
            ArgumentNullException.ThrowIfNull(reportTool, nameof(reportTool));
            ArgumentNullException.ThrowIfNull(getReported, nameof(getReported));
            ArgumentNullException.ThrowIfNull(createException, nameof(createException));
            var sessionId = $"{sessionPrefix}_{Guid.NewGuid():N}";
            var policyHooks = PolicyEnforcer.CreateHooks(
                TransformExecutionPolicy.WithTransformContextAccess(
                    TransformExecutionPolicy.FromTransform(
                        transform,
                        target: null,
                        readOnly: true),
                    transform,
                    sessionId,
                    client.ProtectedDirectories),
                logger);
            await using var session = await client.CreateOrResumeSessionAsync(
                sessionId: sessionId,
                resumeSession: false,
                systemMessage: systemPrompt,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: new CopilotSessionCapabilities {
                    AvailableTools = context.RequiresView ? ["view"] : []
                },
                tools: [reportTool],
                hooks: policyHooks,
                enableStreaming: true,
                logger: logger,
                cancellationToken: cancellationToken);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                transform,
                promptKind,
                sessionId,
                systemPrompt,
                context.Prompt,
                model,
                reasoningEffort,
                promptContextArtifacts: [.. context.Artifacts.Select(artifact =>
                    new TransformPromptSupport.TransformPromptContextArtifact(
                        artifact.Label,
                        artifact.Content))]);
            CopilotResponse response;
            try {
                response = await session.SendAsync(
                    context.Prompt,
                    attachments: context.Attachments,
                    onSessionEvent: evt => TransformPromptSupport.EmitSessionEvent(
                        eventSink,
                        transform,
                        evt),
                    cancellationToken: cancellationToken);
            }
            catch (ContextLimitExceededException) when (getReported() is TResult accepted) {
                return accepted;
            }
            if (!response.Success) {
                throw createException(
                    $"{operationName} did not complete successfully: {response.ErrorMessage}");
            }
            return getReported() ?? throw createException(
                $"{operationName} did not submit a complete accepted report.");
        }
    }

    /// <summary>
    /// Shared prompt formatting helpers for transform agents.
    /// </summary>
    internal static class TransformPromptSupport
    {
        /// <summary>
        /// Metadata for one content-addressed agent content artifact.
        /// </summary>
        internal sealed record TransformContentArtifact(
            string Hash,
            string Path,
            int CharacterCount,
            int LineCount);

        /// <summary>
        /// One named context body spilled out of a user prompt.
        /// </summary>
        internal sealed record TransformPromptContextArtifact(string Label, string Content);

        /// <summary>
        /// Emits an agent prompt event and persists content-addressed prompt artifacts for observability.
        /// </summary>
        internal static void EmitPromptSentEvent(
            TransformEventSink eventSink,
            TransformTarget target,
            string promptKind,
            string sessionId,
            string systemPrompt,
            string prompt,
            string model,
            ReasoningEffort? reasoningEffort,
            string queueItemId,
            int? queueAttempt,
            int pass,
            IReadOnlyList<TransformPromptContextArtifact> promptContextArtifacts = null)
        {
            if (eventSink is null || target?.Root is null) {
                return;
            }
            EmitPromptSentEvent(
                eventSink,
                target.Root,
                promptKind,
                sessionId,
                systemPrompt,
                prompt,
                model,
                reasoningEffort,
                target.Id,
                queueItemId,
                queueAttempt,
                pass,
                promptContextArtifacts);
        }

        /// <summary>
        /// Emits a transform-scoped agent prompt event for work that spans all targets.
        /// </summary>
        internal static void EmitPromptSentEvent(
            TransformEventSink eventSink,
            Transform transform,
            string promptKind,
            string sessionId,
            string systemPrompt,
            string prompt,
            string model,
            ReasoningEffort? reasoningEffort,
            IReadOnlyList<TransformPromptContextArtifact> promptContextArtifacts = null)
        {
            EmitPromptSentEvent(
                eventSink,
                transform,
                promptKind,
                sessionId,
                systemPrompt,
                prompt,
                model,
                reasoningEffort,
                targetId: null,
                queueItemId: null,
                queueAttempt: null,
                pass: 0,
                promptContextArtifacts);
        }

        /// <summary>
        /// Emits the shared target-optional prompt event projection.
        /// </summary>
        private static void EmitPromptSentEvent(
            TransformEventSink eventSink,
            Transform transform,
            string promptKind,
            string sessionId,
            string systemPrompt,
            string prompt,
            string model,
            ReasoningEffort? reasoningEffort,
            string targetId,
            string queueItemId,
            int? queueAttempt,
            int pass,
            IReadOnlyList<TransformPromptContextArtifact> promptContextArtifacts)
        {
            if (eventSink is null || transform is null) {
                return;
            }
            var promptArtifact = WriteContentArtifact(transform, prompt);
            var systemPromptArtifact = WriteContentArtifact(transform, systemPrompt);
            var attributes = new Dictionary<string, object> {
                ["promptKind"] = promptKind,
                ["promptContentPath"] = promptArtifact.Path,
                ["promptContentHash"] = promptArtifact.Hash,
                ["promptContentChars"] = promptArtifact.CharacterCount,
                ["promptContentLines"] = promptArtifact.LineCount,
                ["systemPromptContentPath"] = systemPromptArtifact.Path,
                ["systemPromptContentHash"] = systemPromptArtifact.Hash,
                ["systemPromptContentChars"] = systemPromptArtifact.CharacterCount,
                ["systemPromptContentLines"] = systemPromptArtifact.LineCount
            };
            if (!string.IsNullOrWhiteSpace(sessionId)) {
                attributes["sessionId"] = sessionId;
            }
            if (!string.IsNullOrWhiteSpace(model)) {
                attributes["model"] = model;
            }
            if (reasoningEffort is not null) {
                attributes["reasoningEffort"] = reasoningEffort.ToString().ToLowerInvariant();
            }
            var contextArtifacts = (promptContextArtifacts ?? [])
                .Where(artifact =>
                    artifact is not null
                    && !string.IsNullOrWhiteSpace(artifact.Label)
                    && !string.IsNullOrWhiteSpace(artifact.Content))
                .DistinctBy(
                    artifact => string.Join(
                        '\u001f',
                        artifact.Label,
                        HashUtils.GetSha256Hex(StringUtils.NormalizeLineEndings(artifact.Content))),
                    StringComparer.Ordinal)
                .Select(artifact => {
                    var contentArtifact = WriteContentArtifact(transform, artifact.Content);
                    return new Dictionary<string, object> {
                        ["label"] = artifact.Label,
                        ["path"] = contentArtifact.Path,
                        ["hash"] = contentArtifact.Hash,
                        ["chars"] = contentArtifact.CharacterCount,
                        ["lines"] = contentArtifact.LineCount
                    };
                })
                .ToList();
            if (contextArtifacts.Count > 0) {
                attributes["promptContextArtifacts"] = contextArtifacts;
            }
            eventSink.Emit(
                TransformEventKinds.AgentPrompt.Sent,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    TargetId = targetId,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass,
                    SessionId = sessionId,
                    Status = "sent",
                    Severity = "info",
                    Summary = $"Sent `{promptKind}` prompt.",
                    Attributes = attributes
                });
        }

        /// <summary>
        /// Emits one content-safe Copilot SDK session event record into the transform timeline.
        /// </summary>
        internal static void EmitSessionEvent(
            TransformEventSink eventSink,
            TransformTarget target,
            CopilotSessionEventRecord evt,
            string queueItemId,
            int? queueAttempt,
            int? pass = null)
        {
            if (eventSink is null || target?.Root is null || evt is null || string.IsNullOrWhiteSpace(evt.Kind)) {
                return;
            }
            EmitSessionEvent(
                eventSink,
                target.Root,
                evt,
                target.Id,
                queueItemId,
                queueAttempt,
                pass);
        }

        /// <summary>
        /// Emits one transform-scoped Copilot SDK session event.
        /// </summary>
        internal static void EmitSessionEvent(
            TransformEventSink eventSink,
            Transform transform,
            CopilotSessionEventRecord evt)
        {
            EmitSessionEvent(
                eventSink,
                transform,
                evt,
                targetId: null,
                queueItemId: null,
                queueAttempt: null,
                pass: null);
        }

        /// <summary>
        /// Emits the shared target-optional Copilot session event projection.
        /// </summary>
        private static void EmitSessionEvent(
            TransformEventSink eventSink,
            Transform transform,
            CopilotSessionEventRecord evt,
            string targetId,
            string queueItemId,
            int? queueAttempt,
            int? pass)
        {
            if (eventSink is null || transform is null || evt is null || string.IsNullOrWhiteSpace(evt.Kind)) {
                return;
            }
            var attributes = evt.Attributes?.ToDictionary(
                entry => entry.Key,
                entry => entry.Value,
                StringComparer.Ordinal)
                ?? new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var content in evt.ContentArtifacts ?? []) {
                var artifact = WriteContentArtifact(transform, content.Content);
                AddContentArtifactAttributes(attributes, content.Role, artifact);
            }
            eventSink.Emit(
                evt.Kind,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    TargetId = targetId,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass,
                    AgentId = evt.AgentId,
                    SessionId = evt.SessionId,
                    Severity = evt.Severity ?? "debug",
                    Status = evt.Status,
                    Summary = evt.Summary,
                    Reason = evt.Reason,
                    Attributes = attributes
                });
        }

        /// <summary>
        /// Writes one body to the transform content-addressed agent content store.
        /// </summary>
        internal static TransformContentArtifact WriteContentArtifact(Transform transform, string content)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var normalized = StringUtils.NormalizeLineEndings(content ?? string.Empty);
            var hash = HashUtils.GetSha256Hex(normalized);
            var path = PathUtils.Normalize(Path.Combine(transform.ContentArtifactsDirectory, $"{hash}.md"));
            if (!File.Exists(path)) {
                FileUtils.WriteFileAtomic(path, normalized);
            }
            var relativePath = PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(transform.StateDirectory, path));
            return new TransformContentArtifact(
                hash,
                relativePath,
                normalized.Length,
                CountPromptLines(normalized));
        }

        /// <summary>
        /// Adds one content artifact's portable metadata to durable event attributes.
        /// </summary>
        private static void AddContentArtifactAttributes(
            IDictionary<string, object> attributes,
            string role,
            TransformContentArtifact artifact)
        {
            string prefix = role switch {
                CopilotSessionContentRoles.AgentInstructions => "agentInstructionsContent",
                CopilotSessionContentRoles.TaskPrompt => "taskPromptContent",
                CopilotSessionContentRoles.Skill => "skillContent",
                _ => throw new InvalidDataException($"Unsupported session content role `{role}`.")
            };
            attributes[$"{prefix}Path"] = artifact.Path;
            attributes[$"{prefix}Hash"] = artifact.Hash;
            attributes[$"{prefix}Chars"] = artifact.CharacterCount;
            attributes[$"{prefix}Lines"] = artifact.LineCount;
        }

        /// <summary>
        /// Counts logical prompt lines after line-ending normalization.
        /// </summary>
        private static int CountPromptLines(string normalized)
        {
            if (string.IsNullOrEmpty(normalized)) {
                return 0;
            }
            return normalized.Count(c => c == '\n') + (normalized.EndsWith('\n') ? 0 : 1);
        }

        /// <summary>
        /// Formats prompt context as an absolute file reference.
        /// </summary>
        internal static string FormatPromptContextFileReference(
            string content,
            string promptContextDirectory,
            string fileName,
            string contextName,
            string readInstruction,
            string artifactLabel,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            if (string.IsNullOrWhiteSpace(content)) {
                return null;
            }
            var artifact = ContextPackage.MaterializeArtifact(
                promptContextDirectory,
                fileName,
                artifactLabel.TrimToNull() ?? contextName.TrimToNull() ?? "Prompt context",
                content,
                appendFinalNewLine: true);
            contextArtifacts?.Add(new TransformPromptContextArtifact(
                artifact.Label,
                artifact.Content));
            return ContextPackage.BuildReadReference(
                artifact: artifact,
                contextName: contextName,
                mustRead: true,
                attachmentInstruction: readInstruction);
        }

        /// <summary>
        /// Builds a stable content-addressed context file name.
        /// </summary>
        internal static string BuildContentAddressedPromptContextFileName(
            string category,
            string prefix,
            string content,
            string extension) =>
            ContextPackage.BuildContentAddressedFileName(
                category,
                prefix,
                content,
                extension);

        /// <summary>
        /// Builds the current task prompt for one target execution pass.
        /// </summary>
        internal static string BuildTargetTaskPrompt(
            TransformTarget target,
            string promptContextDirectory,
            TargetExecutionSnapshot snapshot = null,
            IReadOnlyList<TransformIterationGuidance> guidance = null,
            IReadOnlyList<string> initialContextKinds = null,
            TransformExecutionAgent.TargetPassExecutionContext passContext = null,
            ICollection<TransformPromptContextArtifact> contextArtifacts = null)
        {
            EnsurePromptContextDirectory(promptContextDirectory);
            passContext ??= new TransformExecutionAgent.TargetPassExecutionContext(Pass: 0);
            snapshot ??= TransformDatabase.Open(target.Root.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(target.Root, target.Id);
            var sb = new StringBuilder();
            sb.AppendLine("## Focus");
            sb.AppendLine();
            sb.AppendLine($"Complete the transformation for `{target.Id}`.");
            if (!passContext.IsStarting && !string.IsNullOrWhiteSpace(passContext.Focus)) {
                sb.AppendLine();
                sb.AppendLine(passContext.Focus.Trim());
            }
            sb.AppendLine();
            sb.AppendLine("Work from the code as it is now. Preserve completed work and address only remaining gaps.");
            var runGuidance = BuildRunGuidance(guidance);
            if (!string.IsNullOrWhiteSpace(runGuidance)) {
                sb.AppendLine();
                sb.AppendLine("## Guidance");
                sb.AppendLine();
                sb.AppendLine(runGuidance);
            }
            var reviewFeedback = BuildReviewFeedbackReference(
                guidance,
                promptContextDirectory,
                passContext,
                hasRunGuidance: !string.IsNullOrWhiteSpace(runGuidance),
                contextArtifacts);
            if (!string.IsNullOrWhiteSpace(reviewFeedback)) {
                sb.AppendLine();
                sb.AppendLine(reviewFeedback);
            }
            var contextKinds = passContext.IsStarting
                ? TransformIterationContextKinds.Normalize(initialContextKinds)
                    .ToHashSet(StringComparer.Ordinal)
                : TransformIterationContextKinds.All.ToHashSet(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(passContext.PatternScope)) {
                sb.AppendLine();
                sb.AppendLine("## Pattern");
                sb.AppendLine();
                sb.AppendLine($"Work only on `{passContext.PatternScope}`. If a direct dependency requires broader changes, report the blocker instead of expanding scope.");
            }
            var remainingIssueWork = passContext.IsStarting
                ? null
                : BuildRemainingIssueWorkContext(
                    target,
                    snapshot,
                    promptContextDirectory,
                    contextArtifacts);
            if (!string.IsNullOrWhiteSpace(remainingIssueWork)) {
                sb.AppendLine();
                sb.AppendLine("## Remaining issue work");
                sb.AppendLine();
                sb.AppendLine(remainingIssueWork);
            }
            var issueFindings = contextKinds.Contains(TransformIterationContextKinds.IssueFindings)
                ? BuildIssueFindingsContext(
                    snapshot,
                    promptContextDirectory,
                    contextArtifacts)
                : null;
            if (!string.IsNullOrWhiteSpace(issueFindings)) {
                sb.AppendLine();
                sb.AppendLine("## Issue findings");
                sb.AppendLine();
                sb.AppendLine(issueFindings);
            }
            var patternFindings = contextKinds.Contains(TransformIterationContextKinds.PatternFindings)
                ? BuildPatternFindingsContext(
                    target,
                    snapshot,
                    passContext.PatternScope,
                    promptContextDirectory,
                    contextArtifacts)
                : null;
            if (!string.IsNullOrWhiteSpace(patternFindings)) {
                sb.AppendLine();
                sb.AppendLine("## Pattern findings");
                sb.AppendLine();
                sb.AppendLine(patternFindings);
            }
            var validationResults = contextKinds.Contains(TransformIterationContextKinds.ValidationResults)
                ? BuildValidationResultsContext(
                    target,
                    passContext.IsStarting
                        && snapshot.ValidationResults.Count == 0
                        && snapshot.PriorIterationValidationResults.Count > 0
                            ? snapshot with {
                                ValidationResults = snapshot.PriorIterationValidationResults
                            }
                            : snapshot,
                    promptContextDirectory,
                    contextArtifacts)
                : null;
            if (!string.IsNullOrWhiteSpace(validationResults)) {
                sb.AppendLine();
                sb.AppendLine("## Validation results");
                sb.AppendLine();
                sb.AppendLine(validationResults);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats complete inline run guidance in stable ordinal order.
        /// </summary>
        internal static string BuildRunGuidance(
            IReadOnlyList<TransformIterationGuidance> guidance) =>
            string.Join(
                "\n\n",
                (guidance ?? [])
                    .Where(entry =>
                        entry?.Source is TransformIterationGuidanceSources.Run
                        && !string.IsNullOrWhiteSpace(entry.Content))
                    .OrderBy(entry => entry.Ordinal)
                    .Select(entry => entry.Content.Trim()))
                .TrimToNull();

        /// <summary>
        /// Formats the complete review feedback document spilled out of the user prompt.
        /// </summary>
        internal static string BuildReviewFeedbackDocument(
            IReadOnlyList<TransformIterationGuidance> guidance)
        {
            var packages = BuildReviewFeedbackPackages(guidance);
            if (packages.Count == 0) return null;
            var builder = new StringBuilder();
            builder.AppendLine("# Review feedback");
            for (int index = 0; index < packages.Count; index++) {
                var package = packages[index];
                builder.AppendLine();
                builder.AppendLine($"## Request {index + 1}");
                builder.AppendLine();
                builder.AppendLine(package.Feedback);
                if (package.Applications.Count > 0) {
                    builder.AppendLine();
                    builder.AppendLine("### Applies to");
                    builder.AppendLine();
                    foreach (var application in package.Applications) {
                        builder.AppendLine(application);
                    }
                }
            }
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Groups identical review instructions and deduplicates their target-local applications.
        /// </summary>
        private static IReadOnlyList<ReviewFeedbackPackage> BuildReviewFeedbackPackages(
            IReadOnlyList<TransformIterationGuidance> guidance)
        {
            return [.. (guidance ?? [])
                .Where(entry =>
                    entry?.Source is TransformIterationGuidanceSources.Review
                    && !string.IsNullOrWhiteSpace(entry.Content))
                .GroupBy(
                    entry => StringUtils.NormalizeLineEndings(entry.Content).Trim(),
                    StringComparer.Ordinal)
                .OrderBy(group => group.Min(entry => entry.Ordinal))
                .Select(group => new ReviewFeedbackPackage(
                    group.Key,
                    [.. group
                        .OrderBy(entry => entry.Ordinal)
                        .Select(entry => entry.ReviewContext.TrimToNull())
                        .Where(context => context is not null)
                        .Distinct(StringComparer.Ordinal)]))];
        }

        /// <summary>
        /// Formats complete guidance and review feedback for non-agent target executors.
        /// </summary>
        internal static string BuildTargetExecutorInstructions(
            IReadOnlyList<TransformIterationGuidance> guidance)
        {
            var runGuidance = BuildRunGuidance(guidance);
            var reviewFeedback = BuildReviewFeedbackDocument(guidance);
            if (runGuidance is null) return reviewFeedback;
            if (reviewFeedback is null) return runGuidance;
            return $"""
                ## Guidance

                {runGuidance}

                {reviewFeedback}

                Additional guidance takes precedence if it conflicts with review feedback. Otherwise, satisfy both. Explicitly report any review feedback that could not be addressed because of a conflict.
                """.TrimEnd();
        }

        /// <summary>
        /// Writes complete review feedback and returns its compact session-aware prompt section.
        /// </summary>
        private static string BuildReviewFeedbackReference(
            IReadOnlyList<TransformIterationGuidance> guidance,
            string promptContextDirectory,
            TransformExecutionAgent.TargetPassExecutionContext passContext,
            bool hasRunGuidance,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            var content = BuildReviewFeedbackDocument(guidance);
            if (content is null) return null;
            var reviewCount = BuildReviewFeedbackPackages(guidance).Count;
            var fileName = BuildContentAddressedPromptContextFileName(
                "review-feedback",
                "review-feedback",
                content,
                "md");
            var readInstruction = passContext.HasRetainedSessionContext
                ? "Consult when retained session context or the current focus is insufficient. Do not repeat completed work."
                : "Read before addressing requested changes. Original locations are anchors from the completed review and may have changed.";
            var artifact = ContextPackage.MaterializeArtifact(
                promptContextDirectory,
                fileName,
                "Review feedback",
                content,
                appendFinalNewLine: true);
            contextArtifacts?.Add(new TransformPromptContextArtifact(
                artifact.Label,
                artifact.Content));
            var reference = ContextPackage.BuildReadReference(
                artifact: artifact,
                contextName: "review feedback",
                mustRead: !passContext.HasRetainedSessionContext,
                attachmentInstruction: readInstruction);
            var section = new StringBuilder();
            section.AppendLine("## Review feedback");
            section.AppendLine();
            section.AppendLine(
                $"{reviewCount} review feedback {StringUtils.Pluralize(reviewCount, "request", "requests")} " +
                $"{(reviewCount == 1 ? "applies" : "apply")} to this target.");
            section.AppendLine(reference);
            if (hasRunGuidance) {
                section.AppendLine();
                section.AppendLine("Additional guidance takes precedence if it conflicts with review feedback. Otherwise, satisfy both. Explicitly report any review feedback that could not be addressed because of a conflict.");
            }
            return section.ToString().TrimEnd();
        }

        /// <summary>
        /// One unique review instruction and every context where it applies.
        /// </summary>
        private sealed record ReviewFeedbackPackage(
            string Feedback,
            IReadOnlyList<string> Applications);

        /// <summary>
        /// Builds a bounded front-loaded handoff for unresolved issue-authority work.
        /// </summary>
        private static string BuildRemainingIssueWorkContext(
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            string promptContextDirectory,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            if (target?.Root?.HasTransformContract() != true
                || target.Root.LoadTransformContract()?.Scope?.HasIssueAuthority != true) {
                return null;
            }
            var remaining = (snapshot?.IssueEvidenceCapture?.Rows ?? [])
                .Where(row => row?.Status is TransformIssueEvidenceStatuses.Unresolved
                    or TransformIssueEvidenceStatuses.Unverified)
                .OrderBy(row => row.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.StartLine)
                .ThenBy(row => row.IssueRowOrdinal)
                .ToList();
            if (remaining.Count == 0) {
                return null;
            }
            var fullContext = new StringBuilder();
            fullContext.AppendLine($"{remaining.Count} issue row(s) still require a code change or clear confirmation that no change is needed.");
            fullContext.AppendLine("Resolve these rows before expanding the work. Do not skip an imported issue because it points to protected syntax; use a behavior-preserving refactor when needed.");
            foreach (var fileGroup in remaining.GroupBy(
                row => row.FilePath ?? "(unknown file)",
                StringComparer.OrdinalIgnoreCase)) {
                fullContext.AppendLine($"- `{fileGroup.Key}` ({fileGroup.Count()} remaining)");
                foreach (var row in fileGroup) {
                    var location = row.StartLine is > 0 ? $"line {row.StartLine}" : $"row {row.IssueRowOrdinal}";
                    var code = row.Code.TrimToNull() is { } issueCode ? $" [{issueCode}]" : string.Empty;
                    var message = NormalizeRemainingIssueText(row.Message);
                    fullContext.AppendLine($"  - {location}{code}: {message ?? "Issue remains unresolved."}");
                    var review = NormalizeRemainingIssueText(row.ReviewExplanation.TrimToNull() ?? row.Reason);
                    if (review is not null) {
                        fullContext.AppendLine($"    Previous review: {review}");
                    }
                }
            }
            var normalized = fullContext.ToString().TrimEnd();
            var fileName = BuildContentAddressedPromptContextFileName(
                "execution-context",
                "remaining-issue-work",
                normalized,
                "md");
            var reference = FormatPromptContextFileReference(
                normalized,
                promptContextDirectory,
                fileName,
                "remaining issue work",
                "Read before continuing the transformation.",
                "Remaining issue work",
                contextArtifacts);
            return $"""
                {remaining.Count} issue row(s) remain across {remaining.Select(row => row.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()} file(s).
                {reference}
                """.TrimEnd();
        }

        /// <summary>
        /// Normalizes one issue-handoff text value.
        /// </summary>
        private static string NormalizeRemainingIssueText(string value)
        {
            value = value.TrimToNull();
            if (value is null) {
                return null;
            }
            return string.Join(" ", value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Resolves a transform-state relative path for agent-readable prompt context.
        /// </summary>
        private static string ResolveTransformStatePath(TransformTarget target, string relativePath) =>
            PathUtils.Normalize(Path.Combine(target.Root.StateDirectory, relativePath));

        /// <summary>
        /// Builds current pattern findings for the execution agent.
        /// </summary>
        private static string BuildPatternFindingsContext(
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            string patternScope,
            string promptContextDirectory,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            if (target?.Root is null || !target.Root.HasTransformContract()) {
                return null;
            }
            var patterns = TransformDecisionAgent.SelectExecutionPatterns(target.Root.LoadTransformPatterns(), patternScope);
            if (patterns.Count == 0) {
                return null;
            }
            var patternIds = patterns
                .Select(pattern => pattern.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var patternInstances = (snapshot.PatternInstances ?? [])
                .Where(instance => patternIds.Contains(instance.PatternId))
                .ToList();
            var sb = new StringBuilder();
            sb.AppendLine("Use counts only for orientation; read the complete findings before relying on specific entries or locations.");
            sb.AppendLine($"Pattern instances: {patternInstances.Count.ToString(CultureInfo.InvariantCulture)}.");
            AppendExecutionEvidenceContext(
                sb,
                "pattern findings",
                BuildFullPatternFindingsContext(patternInstances),
                promptContextDirectory,
                "execution-pattern-evidence",
                "Read before deciding which pattern work remains.",
                "Pattern findings",
                contextArtifacts);
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Builds complete pattern findings for execution context.
        /// </summary>
        private static string BuildFullPatternFindingsContext(
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            if (patternInstances is null || patternInstances.Count == 0) {
                return null;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"Pattern instances: {patternInstances.Count.ToString(CultureInfo.InvariantCulture)}");
            foreach (var instance in patternInstances
                .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                sb.AppendLine($"- [{instance.PatternId}] {instance.Status}: {instance.Reason} at {instance.FilePath} (edit={instance.EditKey ?? "none"})");
                foreach (var occurrence in instance.Occurrences ?? []) {
                    sb.AppendLine($"  - {occurrence.FormName}/{occurrence.FormRole} {occurrence.Side} {occurrence.StartLine}:{occurrence.StartColumn}-{occurrence.EndLine}:{occurrence.EndColumn}");
                }
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Builds current validation results for the execution agent.
        /// </summary>
        private static string BuildValidationResultsContext(
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            string promptContextDirectory,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            var latestValidationResults = snapshot?.ValidationResults ?? [];
            if (latestValidationResults.Count == 0) {
                return null;
            }
            var passedCount = latestValidationResults.Count(validation => validation.Passed);
            var failedCount = latestValidationResults.Count - passedCount;
            var sb = new StringBuilder();
            sb.AppendLine("Use counts only for orientation; read the complete results before repairing failures.");
            sb.AppendLine($"Total={latestValidationResults.Count.ToString(CultureInfo.InvariantCulture)}, passed={passedCount.ToString(CultureInfo.InvariantCulture)}, failed={failedCount.ToString(CultureInfo.InvariantCulture)}.");
            AppendExecutionEvidenceContext(
                sb,
                "validation results",
                BuildFullValidationResultsContext(target, latestValidationResults),
                promptContextDirectory,
                "execution-validations",
                "Read before deciding how to repair current validation failures.",
                "Validation results",
                contextArtifacts);
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends a compact validation result row.
        /// </summary>
        private static void AppendValidationResultSummary(StringBuilder sb, TransformValidationResult validation)
        {
            var label = validation.Name.TrimToNull() ?? validation.Command;
            sb.AppendLine($"- {(validation.Passed ? "passed" : "failed")}: {label} (exit {validation.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})");
            if (!string.IsNullOrWhiteSpace(validation.ValidationId)) {
                sb.AppendLine($"  Validation id: {validation.ValidationId}");
            }
            if (!string.IsNullOrWhiteSpace(validation.ContractCommand)
                && !string.Equals(validation.ContractCommand, validation.Command, StringComparison.Ordinal)) {
                sb.AppendLine($"  Listed command: {validation.ContractCommand}");
            }
        }

        /// <summary>
        /// Builds complete validation result context for execution prompts.
        /// </summary>
        private static string BuildFullValidationResultsContext(
            TransformTarget target,
            IReadOnlyList<TransformValidationResult> validationResults)
        {
            if (validationResults is null || validationResults.Count == 0) {
                return null;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"Validation results: {validationResults.Count.ToString(CultureInfo.InvariantCulture)}");
            foreach (var validation in validationResults) {
                AppendValidationResultSummary(sb, validation);
                if (!validation.Passed
                    && string.IsNullOrWhiteSpace(validation.Output)
                    && !string.IsNullOrWhiteSpace(validation.OutputPath)) {
                    sb.AppendLine($"  Full output: `{ResolveTransformStatePath(target, validation.OutputPath)}`");
                }
                if (!validation.Passed && !string.IsNullOrWhiteSpace(validation.Output)) {
                    sb.AppendLine("  Output:");
                    sb.AppendLine(IndentPromptContextBlock(validation.Output));
                }
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Builds current issue findings for follow-up passes.
        /// </summary>
        private static string BuildIssueFindingsContext(
            TargetExecutionSnapshot snapshot,
            string promptContextDirectory,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            var issueEvidence = snapshot?.IssueEvidenceCapture;
            if (issueEvidence is null || issueEvidence.IssueCount == 0) {
                return null;
            }
            var orderedRows = issueEvidence.Rows
                .OrderBy(row => TransformIssueEvidencePresentation.StatusRank(row.Status))
                .ThenBy(row => row.Ordinal)
                .ToList();
            var sb = new StringBuilder();
            sb.AppendLine("Work only on imported issues; read the complete findings before relying on specific entries.");
            sb.AppendLine($"Counts: resolved={issueEvidence.ResolvedCount}, unresolved={issueEvidence.UnresolvedCount}, diff={issueEvidence.DiffCount}, review={issueEvidence.ReviewCount}, uncertain={issueEvidence.UncertainCount}, unverified={issueEvidence.UnverifiedCount}.");
            AppendExecutionEvidenceContext(
                sb,
                "issue findings",
                BuildFullIssueFindingsContext(issueEvidence, orderedRows),
                promptContextDirectory,
                "execution-issue-evidence",
                "Read before deciding which imported issues still need repair.",
                "Issue findings",
                contextArtifacts);
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Builds complete issue findings for execution prompts.
        /// </summary>
        private static string BuildFullIssueFindingsContext(
            TransformIssueEvidenceCapture issueEvidence,
            IReadOnlyList<TransformIssueEvidenceRow> orderedRows)
        {
            if (issueEvidence is null || orderedRows is null || orderedRows.Count == 0) {
                return null;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"Issue findings: {orderedRows.Count.ToString(CultureInfo.InvariantCulture)}");
            sb.AppendLine($"Counts: resolved={issueEvidence.ResolvedCount}, unresolved={issueEvidence.UnresolvedCount}, diff={issueEvidence.DiffCount}, review={issueEvidence.ReviewCount}, uncertain={issueEvidence.UncertainCount}, unverified={issueEvidence.UnverifiedCount}.");
            foreach (var row in orderedRows) {
                sb.AppendLine($"- {FormatFullIssueEvidenceRow(row)}");
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats one complete issue evidence row for full execution context.
        /// </summary>
        private static string FormatFullIssueEvidenceRow(TransformIssueEvidenceRow row)
        {
            var line = TransformIssueEvidencePresentation.FormatSpan(row);
            return $"{row.Status}: code={row.Code ?? "none"}, message={row.Message ?? "none"}, file={row.FilePath}:{line}, evidence={row.EvidenceKind ?? "none"}, certainty={row.Certainty ?? "none"}, reason={row.Reason ?? "none"}";
        }

        /// <summary>
        /// Appends full execution evidence context as a session-readable context file reference.
        /// </summary>
        private static void AppendExecutionEvidenceContext(
            StringBuilder sb,
            string contextName,
            string content,
            string promptContextDirectory,
            string filePrefix,
            string readInstruction,
            string artifactLabel,
            ICollection<TransformPromptContextArtifact> contextArtifacts)
        {
            if (string.IsNullOrWhiteSpace(content)) {
                return;
            }
            var fileName = BuildContentAddressedPromptContextFileName(
                "execution-context",
                filePrefix,
                content,
                "md");
            var reference = FormatPromptContextFileReference(
                content,
                promptContextDirectory,
                fileName,
                contextName,
                readInstruction,
                artifactLabel,
                contextArtifacts);
            sb.AppendLine();
            sb.AppendLine(reference);
        }

        /// <summary>
        /// Indents a context block for markdown readability.
        /// </summary>
        private static string IndentPromptContextBlock(string value) =>
            string.Join(
                "\n",
                StringUtils.NormalizeLineEndings(value)
                    .Split('\n')
                    .Select(line => $"    {line}"));

        /// <summary>
        /// Ensures prompt context has an agent session directory.
        /// </summary>
        internal static void EnsurePromptContextDirectory(string promptContextDirectory)
        {
            if (string.IsNullOrWhiteSpace(promptContextDirectory)) {
                throw new ArgumentException("Agentic prompt context requires an agent session directory.", nameof(promptContextDirectory));
            }
        }

        /// <summary>
        /// Writes prompt context markdown into the session-readable prompt context directory.
        /// </summary>
        internal static string WritePromptContextFile(string promptContextDirectory, string fileName, string content)
        {
            return ContextPackage.MaterializeArtifact(
                promptContextDirectory,
                fileName,
                "Prompt context",
                content,
                appendFinalNewLine: true).Path;
        }
    }
}
