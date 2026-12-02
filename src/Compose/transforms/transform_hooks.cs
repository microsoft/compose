////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_hooks.cs
//
//  Abstract:
//      Transform agent execution hooks.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.Utils;
using GitHub.Copilot;

namespace Compose.Transforms
{
    /// <summary>
    /// Hooks for monitoring agent tool usage during transforms.
    /// </summary>
    internal static partial class TransformHooks
    {
        /// <summary>
        /// Matches the truncation notice emitted by the GitHub Copilot SDK when a tool result
        /// is too large to inline. The notice form is
        /// <c>Output too large to read at once (N.N KB). Saved to: &lt;path&gt;</c>.
        /// </summary>
        [GeneratedRegex(@"Output too large to read at once \([0-9.]+ [KMG]B\)\. Saved to: (?<path>\S+)")]
        private static partial Regex TruncationNoticeRegex();

        /// <summary>
        /// Matches the canonical Copilot SDK truncation temp file name
        /// (e.g. <c>copilot-tool-output-1779933968243-zo4r5z.txt</c>).
        /// </summary>
        [GeneratedRegex(@"^copilot-tool-output-\d+-[a-z0-9]+\.txt$")]
        private static partial Regex CopilotTempFileNameRegex();

        /// <summary>
        /// Matches sentinel exit-code markers such as <c>exit=0</c> or <c>exitCode=0</c>.
        /// </summary>
        [GeneratedRegex(@"\bexit(?:Code)?\s*=\s*(?<exitCode>-?\d+)\b", RegexOptions.IgnoreCase)]
        private static partial Regex ValidationSentinelExitRegex();

        /// <summary>
        /// Matches named aggregate exit-code markers such as <c>build_exit:0</c>.
        /// </summary>
        [GeneratedRegex(@"\b(?<validation>[A-Za-z0-9][A-Za-z0-9_\-\s]*?)[-_\s]*exit(?:Code)?\s*[:=]\s*(?<exitCode>-?\d+)\b", RegexOptions.IgnoreCase)]
        private static partial Regex NamedValidationExitMarkerRegex();

        /// <summary>
        /// Matches section-local exit-code markers such as <c>exit:0</c>.
        /// </summary>
        [GeneratedRegex(@"\bexit(?:Code)?\s*[:=]\s*(?<exitCode>-?\d+)\b", RegexOptions.IgnoreCase)]
        private static partial Regex SectionValidationExitMarkerRegex();

        /// <summary>
        /// Matches validation id tokens in aggregate sentinel lines.
        /// </summary>
        [GeneratedRegex(@"\b(?:id|validation)\s*=\s*(?<validation>[A-Za-z0-9][A-Za-z0-9_\-\s]*?)(?=\s+(?:exit(?:Code)?\s*=|status\b|duration\b)|[;,\]]|$)", RegexOptions.IgnoreCase)]
        private static partial Regex ValidationSentinelIdRegex();

        /// <summary>
        /// Matches separators that are equivalent in validation ids and labels.
        /// </summary>
        [GeneratedRegex(@"[-_\s]+", RegexOptions.CultureInvariant)]
        private static partial Regex ValidationLabelSeparatorRegex();

        /// <summary>
        /// Creates session hooks that intercept the <c>report_intent</c> tool and forward its
        /// activity text to the supplied callback. Returns null when no callback is provided.
        /// </summary>
        internal static SessionHooks CreateActivityHook(Action<string> onActivityChanged)
        {
            if (onActivityChanged is null) return null;
            return new SessionHooks {
                OnPostToolUse = (input, _) => {
                    if (input.ToolName == CopilotTools.ReportIntent && input.ToolArgs is not null) {
                        try {
                            var argsStr = input.ToolArgs.ToString();
                            using var doc = JsonDocument.Parse(argsStr);
                            if (doc.RootElement.TryGetProperty("intent", out var val)
                                && val.ValueKind == JsonValueKind.String) {
                                onActivityChanged(val.GetString());
                            }
                        }
                        catch { /* best-effort */ }
                    }
                    return Task.FromResult<PostToolUseHookOutput>(null);
                }
            };
        }

        /// <summary>
        /// Restricts skill and subagent invocation to contract-selected runtime identifiers.
        /// </summary>
        internal static SessionHooks CreateExecutionCapabilityHooks(
            IEnumerable<string> allowedSkillInvocations,
            IEnumerable<string> allowedSubagentTypes)
        {
            var skills = new HashSet<string>(
                allowedSkillInvocations ?? [],
                StringComparer.OrdinalIgnoreCase);
            var subagentTypes = new HashSet<string>(
                allowedSubagentTypes ?? [],
                StringComparer.OrdinalIgnoreCase);
            return new SessionHooks {
                OnPreToolUse = (input, _) => {
                    if (input?.ToolName is CopilotTools.Skill) {
                        return Task.FromResult(AuthorizeSkill(input.ToolArgs, skills));
                    }
                    if (input?.ToolName is CopilotTools.Task) {
                        return Task.FromResult(AuthorizeSubagent(input.ToolArgs, subagentTypes));
                    }
                    return Task.FromResult(new PreToolUseHookOutput());
                }
            };
        }

        /// <summary>
        /// Creates hooks that deny the specified tools outside the designated root session.
        /// </summary>
        internal static SessionHooks CreateRootOnlyToolHooks(
            string rootSessionId,
            IEnumerable<string> rootOnlyTools)
        {
            rootSessionId = rootSessionId.TrimToNull();
            var tools = new HashSet<string>(
                rootOnlyTools ?? [],
                StringComparer.OrdinalIgnoreCase);
            if (rootSessionId is null || tools.Count == 0) {
                return null;
            }
            return new SessionHooks {
                OnPreToolUse = (input, _) => {
                    if (input?.ToolName is { Length: > 0 } toolName
                        && tools.Contains(toolName)
                        && !string.Equals(
                            input.SessionId,
                            rootSessionId,
                            StringComparison.Ordinal)) {
                        return Task.FromResult(DenyCapability(
                            $"Tool `{toolName}` is available only to the root Compose agent."));
                    }
                    return Task.FromResult(new PreToolUseHookOutput());
                }
            };
        }

        /// <summary>
        /// Checks one skill invocation against the exact contract selection.
        /// </summary>
        private static PreToolUseHookOutput AuthorizeSkill(
            object toolArgs,
            IReadOnlySet<string> allowedSkillInvocations)
        {
            string skill = ToolCallParser.TryGetStringArg(toolArgs, "skill").TrimToNull();
            if (skill is null) {
                return DenyCapability("The skill invocation is missing its required `skill` name.");
            }
            if (!allowedSkillInvocations.Contains(skill)) {
                return DenyCapability(
                    $"Skill `{skill}` is not selected by the saved transform contract.");
            }
            return new PreToolUseHookOutput();
        }

        /// <summary>
        /// Checks one task invocation against the exact host-resolved subagent identifiers.
        /// </summary>
        private static PreToolUseHookOutput AuthorizeSubagent(
            object toolArgs,
            IReadOnlySet<string> allowedSubagentTypes)
        {
            string agentType = ToolCallParser.TryGetStringArg(toolArgs, "agent_type").TrimToNull();
            if (agentType is null) {
                return DenyCapability("The delegated task is missing its required `agent_type` name.");
            }
            if (!allowedSubagentTypes.Contains(agentType)) {
                return DenyCapability(
                    $"Subagent `{agentType}` is not selected by the saved transform contract.");
            }
            return new PreToolUseHookOutput();
        }

        /// <summary>
        /// Creates a denied capability-tool result with an actionable reason.
        /// </summary>
        private static PreToolUseHookOutput DenyCapability(string reason) => new() {
            PermissionDecision = "deny",
            PermissionDecisionReason = reason
        };

        /// <summary>
        /// Creates hooks that lazily capture baseline diff evidence before an allowed write-capable tool runs.
        /// </summary>
        internal static SessionHooks CreateWriteActivityHooks(
            Func<string, Task> ensureBaselineDiffCaptured,
            Func<PreToolUseHookInput, bool> isValidationToolUse,
            out WriteActivityTracker tracker) =>
            CreateWriteActivityHooks(
                ensureBaselineDiffCaptured,
                isValidationToolUse,
                workspaceDirectory: null,
                out tracker);

        /// <summary>
        /// Creates hooks that lazily capture baseline diff evidence before an allowed write-capable tool runs.
        /// </summary>
        internal static SessionHooks CreateWriteActivityHooks(
            Func<string, Task> ensureBaselineDiffCaptured,
            Func<PreToolUseHookInput, bool> isValidationToolUse,
            string workspaceDirectory,
            out WriteActivityTracker tracker)
        {
            ArgumentNullException.ThrowIfNull(ensureBaselineDiffCaptured, nameof(ensureBaselineDiffCaptured));
            tracker = new WriteActivityTracker(isValidationToolUse, workspaceDirectory);
            var capturedTracker = tracker;
            return new SessionHooks {
                OnPreToolUse = async (input, _) => {
                    var activity = capturedTracker.ObservePreToolUse(input);
                    if (activity.MayWrite) {
                        await ensureBaselineDiffCaptured(activity.Reason);
                    }
                    return new PreToolUseHookOutput();
                }
            };
        }

        /// <summary>
        /// Tracks whether allowed tool or permission activity could mutate workspace state.
        /// </summary>
        internal sealed class WriteActivityTracker
        {
            private readonly Dictionary<string, WriteActivity> shellPermissionsByCommandHash = new(StringComparer.Ordinal);
            private readonly Dictionary<string, HashSet<string>> permissionRequestIdsByCommandHash = new(StringComparer.Ordinal);
            private readonly HashSet<string> validationShellCommandHashes = new(StringComparer.Ordinal);
            private readonly HashSet<string> validationPermissionRequestIds = new(StringComparer.Ordinal);
            private readonly HashSet<string> writeCapablePermissionRequestIds = new(StringComparer.Ordinal);
            private readonly HashSet<string> observedWritePaths = new(StringComparer.OrdinalIgnoreCase);
            private readonly Func<PreToolUseHookInput, bool> isValidationToolUse;
            private readonly string workspaceDirectory;
            private int writeSignalCount;

            /// <summary>
            /// Initializes a new write activity tracker.
            /// </summary>
            internal WriteActivityTracker(
                Func<PreToolUseHookInput, bool> isValidationToolUse,
                string workspaceDirectory)
            {
                this.isValidationToolUse = isValidationToolUse;
                this.workspaceDirectory = string.IsNullOrWhiteSpace(workspaceDirectory)
                    ? null
                    : PathUtils.Normalize(workspaceDirectory);
            }

            /// <summary>
            /// True after an allowed tool invocation or approved permission can write workspace files.
            /// </summary>
            internal bool SawWriteCapableActivity => writeSignalCount > 0;

            /// <summary>
            /// Explicit write target paths observed from edit-tool arguments.
            /// </summary>
            internal IReadOnlyList<string> ObservedWritePaths => [.. observedWritePaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];

            /// <summary>
            /// Records content-safe permission metadata emitted from Copilot SDK session events.
            /// </summary>
            internal void ObserveSessionEvent(CopilotSessionEventRecord evt)
            {
                if (evt?.Attributes is null
                    || (evt.Kind is not CopilotSessionEventKinds.Permission.Requested
                        and not CopilotSessionEventKinds.Permission.Completed)) {
                    return;
                }
                var mayWrite = GetBoolAttribute(evt.Attributes, "mayWrite");
                var writeCapability = GetStringAttribute(evt.Attributes, "writeCapability").TrimToNull();
                var commandHash = GetStringAttribute(evt.Attributes, "permissionCommandHash").TrimToNull();
                var requestId = GetStringAttribute(evt.Attributes, "requestId").TrimToNull();
                if (commandHash is not null && mayWrite.HasValue) {
                    TrackPermissionRequest(evt.Kind, commandHash, requestId);
                    var validationCommand = validationShellCommandHashes.Contains(commandHash);
                    shellPermissionsByCommandHash[commandHash] = validationCommand
                        ? new WriteActivity(false, "validation")
                        : new WriteActivity(
                            mayWrite.Value,
                            writeCapability ?? (mayWrite.Value ? "shell" : "none"));
                    if (validationCommand && requestId is not null) {
                        MarkValidationPermissionRequest(requestId);
                    }
                }
                if (evt.Kind is CopilotSessionEventKinds.Permission.Completed
                    && !string.Equals(evt.Status, "denied", StringComparison.OrdinalIgnoreCase)
                    && (requestId is null || !validationPermissionRequestIds.Contains(requestId))
                    && mayWrite == true) {
                    AddWriteCapablePermission(requestId);
                }
            }

            /// <summary>
            /// Classifies one allowed pre-tool invocation and records write-capable activity.
            /// </summary>
            internal WriteActivity ObservePreToolUse(PreToolUseHookInput input)
            {
                ObserveWriteTargets(input);
                var activity = ClassifyPreToolUse(input);
                if (activity.MayWrite) {
                    writeSignalCount++;
                }
                return activity;
            }

            /// <summary>
            /// Captures structured edit-tool target paths for scoped final diff capture.
            /// </summary>
            private void ObserveWriteTargets(PreToolUseHookInput input)
            {
                if (input?.ToolName is not (CopilotTools.ApplyPatch or CopilotTools.Edit)) {
                    return;
                }
                foreach (var writeTarget in ToolCallParser.TryGetWriteTargets(input.ToolName, input.ToolArgs)) {
                    if (string.IsNullOrWhiteSpace(writeTarget.Path)) {
                        continue;
                    }
                    observedWritePaths.Add(ResolveWriteTargetPath(writeTarget.Path, workspaceDirectory));
                }
            }

            /// <summary>
            /// Uses explicit tool identity first, then permission hashes for shell commands when available.
            /// </summary>
            private WriteActivity ClassifyPreToolUse(PreToolUseHookInput input)
            {
                var toolName = input?.ToolName;
                if (toolName is CopilotTools.ApplyPatch or CopilotTools.Edit) {
                    return new WriteActivity(true, "explicit-edit");
                }
                if (toolName is CopilotTools.WriteBash or CopilotTools.WritePowerShell) {
                    return new WriteActivity(true, "shell");
                }
                if (toolName is CopilotTools.Bash or CopilotTools.PowerShell) {
                    var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
                    var commandHash = command is null ? null : HashUtils.GetSha256Digest(command);
                    if (commandHash is not null && IsValidationToolUse(input)) {
                        RecordValidationCommandHash(commandHash);
                        return new WriteActivity(false, "validation");
                    }
                    if (commandHash is not null
                        && shellPermissionsByCommandHash.TryGetValue(commandHash, out var permissionActivity)) {
                        return permissionActivity;
                    }
                    return new WriteActivity(true, "unknown-write-capable-shell");
                }
                if (IsKnownNonMutatingTool(toolName)) {
                    return new WriteActivity(false, "none");
                }
                return new WriteActivity(true, "unknown-write-capable");
            }

            /// <summary>
            /// Returns true when the current shell command is a configured validation command.
            /// </summary>
            private bool IsValidationToolUse(PreToolUseHookInput input) =>
                isValidationToolUse?.Invoke(input) == true;

            /// <summary>
            /// Records a shell command as validation-only and clears any permission signal for the same command.
            /// </summary>
            private void RecordValidationCommandHash(string commandHash)
            {
                validationShellCommandHashes.Add(commandHash);
                shellPermissionsByCommandHash[commandHash] = new WriteActivity(false, "validation");
                if (!permissionRequestIdsByCommandHash.TryGetValue(commandHash, out var requestIds)) {
                    return;
                }
                foreach (var requestId in requestIds) {
                    MarkValidationPermissionRequest(requestId);
                }
            }

            /// <summary>
            /// Tracks request ids emitted for command-hashed shell permissions.
            /// </summary>
            private void TrackPermissionRequest(string kind, string commandHash, string requestId)
            {
                if (requestId is null || kind is not "agent.permission.requested") {
                    return;
                }
                if (!permissionRequestIdsByCommandHash.TryGetValue(commandHash, out var requestIds)) {
                    requestIds = new HashSet<string>(StringComparer.Ordinal);
                    permissionRequestIdsByCommandHash[commandHash] = requestIds;
                }
                requestIds.Add(requestId);
            }

            /// <summary>
            /// Marks a permission request as validation-only and removes any prior write signal for it.
            /// </summary>
            private void MarkValidationPermissionRequest(string requestId)
            {
                validationPermissionRequestIds.Add(requestId);
                if (writeCapablePermissionRequestIds.Remove(requestId)) {
                    writeSignalCount = Math.Max(0, writeSignalCount - 1);
                }
            }

            /// <summary>
            /// Records one write-capable permission completion.
            /// </summary>
            private void AddWriteCapablePermission(string requestId)
            {
                if (requestId is not null) {
                    if (!writeCapablePermissionRequestIds.Add(requestId)) {
                        return;
                    }
                }
                writeSignalCount++;
            }

            /// <summary>
            /// Returns true for known tools that cannot mutate workspace files.
            /// </summary>
            private static bool IsKnownNonMutatingTool(string toolName) =>
                GetToolFamily(toolName) is CopilotToolFamilies.Read or CopilotToolFamilies.Search or CopilotToolFamilies.Compose
                || toolName is CopilotTools.ReadBash
                    or CopilotTools.ReadPowerShell
                    or CopilotTools.ListBash
                    or CopilotTools.ListPowerShell
                    or CopilotTools.StopBash
                    or CopilotTools.StopPowerShell
                    or CopilotTools.AskUser
                    or CopilotTools.ReportIntent
                    or CopilotTools.ReadAgent
                    or CopilotTools.ListAgents;

            private static string GetStringAttribute(IReadOnlyDictionary<string, object> attributes, string name) =>
                attributes.TryGetValue(name, out var value) ? value?.ToString() : null;

            private static bool? GetBoolAttribute(IReadOnlyDictionary<string, object> attributes, string name)
            {
                if (!attributes.TryGetValue(name, out var value) || value is null) {
                    return null;
                }
                if (value is bool boolean) {
                    return boolean;
                }
                return bool.TryParse(value.ToString(), out var parsed) ? parsed : null;
            }
        }

        /// <summary>
        /// Write capability classification for one tool invocation.
        /// </summary>
        internal sealed record WriteActivity(bool MayWrite, string Reason);

        /// <summary>
        /// Tracks validation shell commands observed through tool hooks.
        /// </summary>
        internal sealed class ValidationTracker
        {
            /// <summary>
            /// Candidate validation command captured by the pre-tool hook until measured completion arrives.
            /// </summary>
            private sealed record Candidate(
                string Command,
                string NormalizedCommand,
                string MatchMethod,
                TransformContractValidation ContractValidation,
                bool Rejected,
                string RejectionReason,
                DateTime StartedAt,
                TransformEvent StartedEvent);

            /// <summary>
            /// Target whose validation commands are being tracked.
            /// </summary>
            private readonly TransformTarget target;

            /// <summary>
            /// Event sink used to persist validation lifecycle events.
            /// </summary>
            private readonly TransformEventSink eventSink;

            /// <summary>
            /// Current target execution pass inside the agent loop.
            /// </summary>
            private readonly int pass;

            /// <summary>
            /// Contract validation requirements used for exact/equivalent matching.
            /// </summary>
            private readonly IReadOnlyList<TransformContractValidation> contractValidations;

            /// <summary>
            /// Queue claim authorizing validation projection writes.
            /// </summary>
            private readonly TransformQueueClaim queueClaim;

            /// <summary>
            /// Validation candidates keyed by normalized shell command.
            /// </summary>
            private readonly ConcurrentDictionary<string, IReadOnlyList<Candidate>> candidates = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// Initializes a new validation tracker.
            /// </summary>
            internal ValidationTracker(
                TransformTarget target,
                TransformEventSink eventSink,
                int pass,
                TransformQueueClaim queueClaim,
                IReadOnlyList<TransformContractValidation> contractValidations)
            {
                this.target = target;
                this.eventSink = eventSink;
                this.pass = pass;
                this.queueClaim = queueClaim;
                this.contractValidations = contractValidations ?? [];
            }

            /// <summary>
            /// Observes a shell command before execution and records validation starts when applicable.
            /// </summary>
            internal void OnPreToolUse(PreToolUseHookInput input)
            {
                if (input?.ToolName is not (CopilotTools.Bash or CopilotTools.PowerShell)) {
                    return;
                }
                var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
                if (command is null) {
                    return;
                }
                var commandCandidates = Classify(command);
                if (commandCandidates.Count == 0) {
                    return;
                }
                for (var index = 0; index < commandCandidates.Count; index++) {
                    var candidate = commandCandidates[index];
                    if (candidate.MatchMethod is "aggregate") {
                        continue;
                    }
                    if (!candidate.Rejected) {
                        var started = eventSink?.Emit(
                            TransformEventKinds.Evidence.Validation.Started,
                            new TransformEventEmitOptions {
                                IterationId = target.Root.QueueState?.IterationId,
                                TargetId = target.Id,
                                Pass = pass,
                                Status = "started",
                                Severity = "debug",
                                Summary = command,
                                Attributes = new Dictionary<string, int> {
                                    ["commandLength"] = command.Length
                                }
                            });
                        candidate = candidate with {
                            StartedEvent = started
                        };
                        commandCandidates = [.. commandCandidates.Select((existing, candidateIndex) => candidateIndex == index ? candidate : existing)];
                    }
                }
                candidates[NormalizeCommand(command)] = commandCandidates;
            }

            /// <summary>
            /// Returns true when the supplied tool use is a configured validation shell command.
            /// </summary>
            internal bool IsValidationToolUse(PreToolUseHookInput input)
            {
                if (input?.ToolName is not (CopilotTools.Bash or CopilotTools.PowerShell)) {
                    return false;
                }
                var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
                return command is not null && Classify(command).Any(candidate => !candidate.Rejected);
            }

            /// <summary>
            /// Observes a shell command after execution and records measured validation completion.
            /// </summary>
            internal void OnPostToolUse(PostToolUseHookInput input)
            {
                if (input?.ToolName is not (CopilotTools.Bash or CopilotTools.PowerShell)) {
                    return;
                }
                var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
                if (command is null || !candidates.TryRemove(NormalizeCommand(command), out var commandCandidates)) {
                    return;
                }
                var output = ToolCallParser.TryGetTextResultForModel(input.ToolResult)
                    ?? input.ToolResult?.ToString()
                    ?? string.Empty;
                var toolExitCode = TryGetShellExitCode(input.ToolResult);
                var resultType = TryGetResultType(input.ToolResult);
                foreach (var candidate in commandCandidates) {
                    RecordCompletedCandidate(input.ToolName, command, candidate, output, toolExitCode, resultType);
                }
            }

            /// <summary>
            /// Observes a failed shell command and records measured validation failure.
            /// </summary>
            internal void OnPostToolUseFailure(PostToolUseFailureHookInput input)
            {
                if (input?.ToolName is not (CopilotTools.Bash or CopilotTools.PowerShell)) {
                    return;
                }
                var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
                if (command is null || !candidates.TryRemove(NormalizeCommand(command), out var commandCandidates)) {
                    return;
                }
                foreach (var candidate in commandCandidates) {
                    RecordCompletedCandidate(
                        input.ToolName,
                        command,
                        candidate,
                        input.Error ?? string.Empty,
                        toolExitCode: null,
                        resultType: "failure",
                        forceFailure: true);
                }
            }

            /// <summary>
            /// Persists a completed validation candidate using exact or provable aggregate exit evidence.
            /// </summary>
            private void RecordCompletedCandidate(
                string toolName,
                string command,
                Candidate candidate,
                string output,
                int? toolExitCode,
                string resultType,
                bool forceFailure = false)
            {
                var exitCode = candidate.MatchMethod is "aggregate"
                    ? TryParseAggregateExitCode(candidate.ContractValidation, output)
                    : toolExitCode;
                var completedAt = DateTime.UtcNow;
                var status = forceFailure
                    ? "failed"
                    : candidate.MatchMethod is "aggregate" && !exitCode.HasValue
                    ? "unknown"
                    : ClassifyStatus(candidate.Rejected, exitCode, resultType);
                var spillPath = TrySpillTruncatedOutput(output);
                var inlineOutput = spillPath is null
                    ? (candidate.Rejected && candidate.RejectionReason is not null
                        ? $"[rejected: {candidate.RejectionReason}]\n{output}"
                        : output)
                    : null;
                TransformDatabase.Open(target.Root.DatabaseFilePath).RecordValidationObservation(
                    target.Root,
                    target,
                    new TransformValidationObservation {
                        StartedEventSequence = candidate.StartedEvent?.Sequence,
                        StartedEventId = candidate.StartedEvent?.EventId,
                        IterationId = candidate.StartedEvent?.IterationId ?? target.Root.QueueState?.IterationId,
                        ContractRevision = target.Root.ContractMetadata?.Revision,
                        TargetId = target.Id,
                        Pass = pass,
                        ValidationId = candidate.ContractValidation?.Id,
                        Name = candidate.ContractValidation?.Id,
                        ContractCommand = candidate.ContractValidation?.Command,
                        ActualCommand = command,
                        NormalizedCommand = candidate.NormalizedCommand,
                        WorkingDirectory = target.WorkspaceDirectory,
                        MatchMethod = candidate.Rejected ? "rejected" : candidate.MatchMethod,
                        Status = status,
                        ExitCode = exitCode,
                        StartedAt = candidate.StartedAt,
                        CompletedAt = completedAt,
                        DurationMs = Math.Max(0, (long)(completedAt - candidate.StartedAt).TotalMilliseconds),
                        Output = inlineOutput,
                        OutputPath = spillPath,
                        ToolName = toolName,
                        CaptureSource = "hook"
                    },
                    queueClaim);
            }

            /// <summary>
            /// Detects a Copilot SDK truncation notice in the supplied tool output, copies the
            /// referenced temp file into the transform state directory, and returns the relative
            /// spill path. Returns null when no notice is present or the spill fails for any reason
            /// (file missing, path validation failure, IO error) — the caller falls back to storing
            /// the inline tool output.
            /// </summary>
            private string TrySpillTruncatedOutput(string output)
            {
                if (string.IsNullOrEmpty(output)) {
                    return null;
                }
                var match = TruncationNoticeRegex().Match(output);
                if (!match.Success) {
                    return null;
                }
                var srcPath = match.Groups["path"].Value;
                if (!IsTrustedCopilotTempPath(srcPath) || !File.Exists(srcPath)) {
                    return null;
                }
                try {
                    var spillDir = Path.Combine(target.Root.StateDirectory, "validations");
                    Directory.CreateDirectory(spillDir);
                    var fileName = $"{Guid.NewGuid():N}.txt";
                    var destPath = Path.Combine(spillDir, fileName);
                    File.Copy(srcPath, destPath, overwrite: false);
                    return $"validations/{fileName}";
                }
                catch {
                    return null;
                }
            }

            /// <summary>
            /// Returns true when the supplied path is under the OS temp directory and the filename
            /// matches the canonical Copilot SDK truncation temp file pattern. Guards against
            /// crafted tool outputs that try to redirect the spill to arbitrary filesystem paths.
            /// </summary>
            private static bool IsTrustedCopilotTempPath(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) {
                    return false;
                }
                try {
                    var fullPath = Path.GetFullPath(path);
                    var tempDir = Path.GetFullPath(Path.GetTempPath());
                    if (!fullPath.StartsWith(tempDir, StringComparison.Ordinal)) {
                        return false;
                    }
                    return CopilotTempFileNameRegex().IsMatch(Path.GetFileName(fullPath));
                }
                catch {
                    return false;
                }
            }

            /// <summary>
            /// Classifies a shell command as one or more validation candidates.
            /// </summary>
            private IReadOnlyList<Candidate> Classify(string command)
            {
                var normalized = NormalizeCommand(command);
                var rejectionReason = GetValidationRejectionReason(normalized);
                foreach (var validation in contractValidations) {
                    var contractCommand = NormalizeCommand(validation.Command);
                    if (string.IsNullOrWhiteSpace(contractCommand)) {
                        continue;
                    }
                    if (string.Equals(normalized, contractCommand, StringComparison.OrdinalIgnoreCase)) {
                        return [CreateCandidate(command, normalized, "exact", validation, rejectionReason)];
                    }
                    if (string.Equals(RemoveLeadingCd(normalized), contractCommand, StringComparison.OrdinalIgnoreCase)) {
                        return [CreateCandidate(command, normalized, "equivalent", validation, rejectionReason)];
                    }
                }
                return HasMaskedSingleCommandExit(normalized)
                    ? []
                    : ClassifyAggregate(command, normalized);
            }

            /// <summary>
            /// Finds configured validations embedded inside a compound shell command.
            /// </summary>
            private IReadOnlyList<Candidate> ClassifyAggregate(string command, string normalized)
            {
                var unwrapped = RemoveLeadingCd(normalized);
                var matches = new List<Candidate>();
                foreach (var validation in contractValidations) {
                    var contractCommand = NormalizeCommand(validation.Command);
                    if (string.IsNullOrWhiteSpace(contractCommand)) {
                        continue;
                    }
                    if (ContainsCommandSpan(unwrapped, contractCommand)) {
                        matches.Add(CreateCandidate(
                            command,
                            normalized,
                            "aggregate",
                            validation,
                            rejectionReason: null));
                    }
                }
                return matches;
            }

            /// <summary>
            /// Returns true when a configured command appears as a shell-token-aligned span.
            /// </summary>
            private static bool ContainsCommandSpan(string aggregateCommand, string contractCommand)
            {
                if (string.IsNullOrWhiteSpace(aggregateCommand) || string.IsNullOrWhiteSpace(contractCommand)) {
                    return false;
                }
                var index = aggregateCommand.IndexOf(contractCommand, StringComparison.OrdinalIgnoreCase);
                if (index < 0) {
                    return false;
                }
                bool startsClean = index == 0 || IsShellBoundary(aggregateCommand[index - 1]);
                var end = index + contractCommand.Length;
                bool endsClean = end >= aggregateCommand.Length || IsShellBoundary(aggregateCommand[end]);
                return startsClean && endsClean;
            }

            /// <summary>
            /// Returns true for single-command validations whose exit code is intentionally masked.
            /// </summary>
            private static bool HasMaskedSingleCommandExit(string normalizedCommand) =>
                normalizedCommand?.Contains("|| true", StringComparison.OrdinalIgnoreCase) == true;

            /// <summary>
            /// Returns true for characters that delimit shell command spans.
            /// </summary>
            private static bool IsShellBoundary(char ch) =>
                char.IsWhiteSpace(ch) || ch is ';' or '&' or '|' or '(' or ')' or '\n' or '\r';

            /// <summary>
            /// Parses a provable per-validation exit code from aggregate command output.
            /// </summary>
            private static int? TryParseAggregateExitCode(
                TransformContractValidation validation,
                string output)
            {
                if (validation is null || string.IsNullOrWhiteSpace(output)) {
                    return null;
                }
                var id = validation.Id.TrimToNull();
                if (id is null) {
                    return null;
                }
                return TryParseValidationSentinelExit(id, output)
                    ?? TryParseNamedExitMarker(id, output)
                    ?? TryParseSectionExitMarker(id, output);
            }

            /// <summary>
            /// Parses explicit COMPOSE_VALIDATION_END sentinel exit markers for one validation.
            /// </summary>
            private static int? TryParseValidationSentinelExit(string validationId, string output)
            {
                foreach (var line in EnumerateLines(output)) {
                    if (!line.Contains("COMPOSE_VALIDATION_END", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    if (!ContainsValidationIdToken(line, validationId)) {
                        continue;
                    }
                    var match = ValidationSentinelExitRegex().Match(line);
                    if (match.Success && int.TryParse(match.Groups["exitCode"].ValueSpan, out var exitCode)) {
                        return exitCode;
                    }
                }
                return null;
            }

            /// <summary>
            /// Parses named markers such as build_exit:0 from aggregate output.
            /// </summary>
            private static int? TryParseNamedExitMarker(string validationId, string output)
            {
                foreach (var line in EnumerateLines(output)) {
                    var match = NamedValidationExitMarkerRegex().Match(line);
                    if (!match.Success
                        || !string.Equals(
                            NormalizeValidationLabel(match.Groups["validation"].Value),
                            NormalizeValidationLabel(validationId),
                            StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    if (int.TryParse(match.Groups["exitCode"].ValueSpan, out var exitCode)) {
                        return exitCode;
                    }
                }
                return null;
            }

            /// <summary>
            /// Parses exit markers scoped under a validation section header.
            /// </summary>
            private static int? TryParseSectionExitMarker(string validationId, string output)
            {
                var inSection = false;
                foreach (var line in EnumerateLines(output)) {
                    var trimmed = line.Trim();
                    if (IsSectionLabel(trimmed, validationId)) {
                        inSection = true;
                        continue;
                    }
                    if (inSection && IsAnySectionLabel(trimmed)) {
                        return null;
                    }
                    if (!inSection) {
                        continue;
                    }
                    var match = SectionValidationExitMarkerRegex().Match(trimmed);
                    if (match.Success && int.TryParse(match.Groups["exitCode"].ValueSpan, out var exitCode)) {
                        return exitCode;
                    }
                }
                return null;
            }

            /// <summary>
            /// Returns true when a sentinel line names the requested validation id.
            /// </summary>
            private static bool ContainsValidationIdToken(string line, string validationId)
            {
                foreach (Match match in ValidationSentinelIdRegex().Matches(line)) {
                    if (string.Equals(
                        NormalizeValidationLabel(match.Groups["validation"].Value),
                        NormalizeValidationLabel(validationId),
                        StringComparison.OrdinalIgnoreCase)) {
                        return true;
                    }
                }
                return false;
            }

            /// <summary>
            /// Returns true when a line is the section label for the requested validation id.
            /// </summary>
            private static bool IsSectionLabel(string line, string validationId)
            {
                if (!line.StartsWith('[') || !line.EndsWith(']')) {
                    return false;
                }
                var label = line[1..^1].Trim();
                return string.Equals(NormalizeValidationLabel(label), NormalizeValidationLabel(validationId), StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>
            /// Returns true when a line looks like any bracketed section label.
            /// </summary>
            private static bool IsAnySectionLabel(string line) =>
                line.Length > 2
                && line.StartsWith('[')
                && line.EndsWith(']');

            /// <summary>
            /// Normalizes validation labels for loose marker matching.
            /// </summary>
            private static string NormalizeValidationLabel(string value) =>
                ValidationLabelSeparatorRegex().Replace(value ?? string.Empty, "-").Trim('-');

            /// <summary>
            /// Enumerates output text line by line without allocating a full split array.
            /// </summary>
            private static IEnumerable<string> EnumerateLines(string text)
            {
                using var reader = new StringReader(text ?? string.Empty);
                string line;
                while ((line = reader.ReadLine()) is not null) {
                    yield return line;
                }
            }

            /// <summary>
            /// Creates one candidate validation command record.
            /// </summary>
            private static Candidate CreateCandidate(
                string command,
                string normalized,
                string matchMethod,
                TransformContractValidation validation,
                string rejectionReason) =>
                new(
                    command,
                    normalized,
                    matchMethod,
                    validation,
                    Rejected: rejectionReason is not null,
                    RejectionReason: rejectionReason,
                    StartedAt: DateTime.UtcNow,
                    StartedEvent: null);
        }

        /// <summary>
        /// Creates session hooks that capture measured validation command execution.
        /// </summary>
        internal static SessionHooks CreateValidationCaptureHooks(
            TransformTarget target,
            TransformEventSink eventSink,
            int pass,
            out ValidationTracker tracker) =>
            CreateValidationCaptureHooks(target, eventSink, pass, queueClaim: null, out tracker);

        /// <summary>
        /// Creates claim-bound session hooks that capture measured validation command execution.
        /// </summary>
        internal static SessionHooks CreateValidationCaptureHooks(
            TransformTarget target,
            TransformEventSink eventSink,
            int pass,
            TransformQueueClaim queueClaim,
            out ValidationTracker tracker)
        {
            tracker = new ValidationTracker(
                target,
                eventSink,
                pass,
                queueClaim,
                target.Root.LoadTransformContract()?.Validations ?? []);
            var captured = tracker;
            return new SessionHooks {
                OnPreToolUse = (input, _) => {
                    captured.OnPreToolUse(input);
                    return Task.FromResult(new PreToolUseHookOutput());
                },
                OnPostToolUse = (input, _) => {
                    captured.OnPostToolUse(input);
                    return Task.FromResult<PostToolUseHookOutput>(null);
                },
                OnPostToolUseFailure = (input, _) => {
                    captured.OnPostToolUseFailure(input);
                    return Task.FromResult<PostToolUseFailureHookOutput>(null);
                }
            };
        }

        /// <summary>
        /// Creates session hooks for snapshots, current-diff refresh, and edit-tool audit events.
        /// </summary>
        internal static SessionHooks CreateEditToolHooks(
            TransformTarget target,
            TransformEventSink eventSink = null,
            int pass = 0,
            Func<IReadOnlyList<string>, Task> refreshCurrentDiffs = null)
        {
            if (eventSink is null && refreshCurrentDiffs is null) {
                return null;
            }
            var normalizedWorkspaceDir = !string.IsNullOrWhiteSpace(target?.WorkspaceDirectory)
                ? PathUtils.Normalize(target.WorkspaceDirectory)
                : null;
            return new SessionHooks {
                OnPreToolUse = (input, _) => {
                    CaptureEditSnapshots(
                        eventSink,
                        target,
                        pass,
                        normalizedWorkspaceDir,
                        input);
                    return Task.FromResult(new PreToolUseHookOutput());
                },
                OnPostToolUse = async (input, _) => {
                    if (IsEditTool(input?.ToolName)) {
                        var observation = CreateToolAuditObservation(input);
                        if (!observation.IsError && refreshCurrentDiffs is not null) {
                            var paths = ResolveSuccessfulEditPaths(
                                target,
                                normalizedWorkspaceDir,
                                observation.WriteTargets);
                            if (paths.Count > 0) {
                                await refreshCurrentDiffs(paths);
                            }
                        }
                        EmitToolAuditEvents(
                            eventSink,
                            target,
                            pass,
                            normalizedWorkspaceDir,
                            input?.ToolName,
                            input?.ToolArgs,
                            observation);
                    }
                    return null;
                },
                OnPostToolUseFailure = (input, _) => {
                    if (IsEditTool(input?.ToolName)) {
                        var observation = CreateToolAuditObservation(input);
                        EmitToolAuditEvents(
                            eventSink,
                            target,
                            pass,
                            normalizedWorkspaceDir,
                            input?.ToolName,
                            input?.ToolArgs,
                            observation);
                    }
                    return Task.FromResult<PostToolUseFailureHookOutput>(null);
                }
            };
        }

        /// <summary>
        /// Resolves successful explicit edit targets that are safe for scoped current-diff refresh.
        /// </summary>
        private static IReadOnlyList<string> ResolveSuccessfulEditPaths(
            TransformTarget target,
            string workspaceDir,
            IReadOnlyList<ToolWriteTarget> writeTargets) =>
            [.. (writeTargets ?? [])
                .Select(writeTarget => writeTarget.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => ResolveWriteTargetPath(path, workspaceDir))
                .Where(path => TransformFileEvidence.IsInTargetScope(target, path))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Captures first pre-edit content snapshots for in-scope explicit edit-tool targets.
        /// </summary>
        private static void CaptureEditSnapshots(
            TransformEventSink eventSink,
            TransformTarget target,
            int pass,
            string workspaceDir,
            PreToolUseHookInput input)
        {
            if (target?.Root is null || input?.ToolName is null || !IsEditTool(input.ToolName)) {
                return;
            }
            var writeTargets = ToolCallParser.TryGetWriteTargets(input.ToolName, input.ToolArgs)
                .Where(writeTarget => !string.IsNullOrWhiteSpace(writeTarget.Path))
                .ToList();
            if (writeTargets.Count == 0) {
                return;
            }
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            foreach (var writeTarget in writeTargets) {
                var absolutePath = ResolveWriteTargetPath(writeTarget.Path, workspaceDir);
                if (!TransformFileEvidence.IsInTargetScope(target, absolutePath)) {
                    continue;
                }
                var snapshot = CreateEditSnapshot(
                    target,
                    pass,
                    input.ToolName,
                    absolutePath,
                    GetWriteOperation(writeTarget));
                var inserted = database.TryRecordEditSnapshot(target.Root, target, snapshot);
                if (inserted && string.Equals(snapshot.Status, "skipped", StringComparison.OrdinalIgnoreCase)) {
                    EmitEditSnapshotSkippedEvent(eventSink, target, pass, input.ToolName, snapshot);
                }
            }
        }

        /// <summary>
        /// Creates one captured or skipped pre-edit snapshot row.
        /// </summary>
        private static TransformEditSnapshot CreateEditSnapshot(
            TransformTarget target,
            int pass,
            string toolName,
            string absolutePath,
            string operation)
        {
            var capturedAt = DateTime.UtcNow;
            var fileInfo = File.Exists(absolutePath) ? new FileInfo(absolutePath) : null;
            if (fileInfo is null) {
                return new TransformEditSnapshot {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    Pass = pass,
                    Path = absolutePath,
                    Operation = "created",
                    ToolName = toolName,
                    Status = "captured",
                    BaselineContent = [],
                    BaselineExists = false,
                    BaselineSha256 = HashUtils.GetSha256Digest([]),
                    BaselineSize = 0,
                    LimitBytes = TransformFileEvidence.MaxEditSnapshotBytes,
                    CapturedAt = capturedAt
                };
            }
            if (fileInfo.Length > TransformFileEvidence.MaxEditSnapshotBytes) {
                return CreateSkippedEditSnapshot(target, pass, toolName, absolutePath, operation, "too-large", fileInfo.Length, capturedAt);
            }
            try {
                var bytes = File.ReadAllBytes(absolutePath);
                if (DataUtils.IsBinary(bytes)) {
                    return CreateSkippedEditSnapshot(target, pass, toolName, absolutePath, operation, "binary", bytes.Length, capturedAt);
                }
                return new TransformEditSnapshot {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    Pass = pass,
                    Path = absolutePath,
                    Operation = operation,
                    ToolName = toolName,
                    Status = "captured",
                    BaselineContent = bytes,
                    BaselineExists = true,
                    BaselineSha256 = HashUtils.GetSha256Digest(bytes),
                    BaselineSize = bytes.Length,
                    LimitBytes = TransformFileEvidence.MaxEditSnapshotBytes,
                    CapturedAt = capturedAt
                };
            }
            catch (IOException) {
                return CreateSkippedEditSnapshot(target, pass, toolName, absolutePath, operation, "read-failed", fileInfo.Length, capturedAt);
            }
            catch (UnauthorizedAccessException) {
                return CreateSkippedEditSnapshot(target, pass, toolName, absolutePath, operation, "read-failed", fileInfo.Length, capturedAt);
            }
        }

        /// <summary>
        /// Creates a skipped snapshot row with stable reason metadata.
        /// </summary>
        private static TransformEditSnapshot CreateSkippedEditSnapshot(
            TransformTarget target,
            int pass,
            string toolName,
            string absolutePath,
            string operation,
            string reason,
            long? size,
            DateTime capturedAt) =>
            new() {
                IterationId = target.Root.QueueState?.IterationId,
                TargetId = target.Id,
                Pass = pass,
                Path = absolutePath,
                Operation = operation,
                ToolName = toolName,
                Status = "skipped",
                SkipReason = reason,
                BaselineExists = File.Exists(absolutePath),
                BaselineSize = size,
                LimitBytes = TransformFileEvidence.MaxEditSnapshotBytes,
                CapturedAt = capturedAt
            };

        /// <summary>
        /// Emits a debug event for skipped edit snapshot capture.
        /// </summary>
        private static void EmitEditSnapshotSkippedEvent(
            TransformEventSink eventSink,
            TransformTarget target,
            int pass,
            string toolName,
            TransformEditSnapshot snapshot)
        {
            eventSink?.Emit(
                TransformEventKinds.Evidence.Diff.SnapshotSkipped,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    Pass = pass,
                    Severity = "debug",
                    Status = "skipped",
                    Summary = $"Skipped edit snapshot for {FormatWorkspacePath(snapshot.Path, PathUtils.Normalize(target.WorkspaceDirectory))}.",
                    Reason = snapshot.SkipReason,
                    Attributes = new {
                        toolName,
                        path = FormatWorkspacePath(snapshot.Path, PathUtils.Normalize(target.WorkspaceDirectory)),
                        absolutePath = snapshot.Path,
                        operation = snapshot.Operation,
                        reason = snapshot.SkipReason,
                        sizeBytes = snapshot.BaselineSize,
                        limitBytes = snapshot.LimitBytes
                    }
                });
        }

        /// <summary>
        /// Captures normalized data needed to persist a tool execution audit event.
        /// </summary>
        private sealed record ToolAuditObservation(
            IReadOnlyList<ToolWriteTarget> WriteTargets,
            string Status,
            string ResultType,
            bool IsError,
            int ResultLength,
            int? ErrorLength);

        /// <summary>
        /// Builds normalized audit metadata from a post-tool-use hook payload.
        /// </summary>
        private static ToolAuditObservation CreateToolAuditObservation(PostToolUseHookInput input)
        {
            var result = input?.ToolResult?.ToString();
            var resultType = input is null ? null : TryGetResultType(input.ToolResult);
            var status = GetToolAuditStatus(IsErrorToolResult(result), resultType);
            var writeTargets = input is not null && IsEditTool(input.ToolName)
                ? ToolCallParser.TryGetWriteTargets(input.ToolName, input.ToolArgs)
                    .Where(writeTarget => !string.IsNullOrWhiteSpace(writeTarget.Path))
                    .ToList()
                : [];
            return new ToolAuditObservation(
                writeTargets,
                status,
                resultType,
                status is "failed",
                input?.ToolResult?.ToString()?.Length ?? 0,
                null);
        }

        /// <summary>
        /// Builds normalized audit metadata from a failed tool-use hook payload.
        /// </summary>
        private static ToolAuditObservation CreateToolAuditObservation(PostToolUseFailureHookInput input)
        {
            var writeTargets = input is not null && IsEditTool(input.ToolName)
                ? ToolCallParser.TryGetWriteTargets(input.ToolName, input.ToolArgs)
                    .Where(writeTarget => !string.IsNullOrWhiteSpace(writeTarget.Path))
                    .ToList()
                : [];
            return new ToolAuditObservation(
                writeTargets,
                "failed",
                "failure",
                true,
                0,
                input?.Error?.Length);
        }

        /// <summary>
        /// Emits audit-only timeline events for observed tool invocations.
        /// </summary>
        private static void EmitToolAuditEvents(
            TransformEventSink eventSink,
            TransformTarget target,
            int pass,
            string workspaceDir,
            string toolName,
            JsonElement? toolArgs,
            ToolAuditObservation observation)
        {
            if (eventSink is null || toolName is null || observation is null) {
                return;
            }
            if (!IsEditTool(toolName)) {
                return;
            }
            var targets = observation.WriteTargets ?? [];
            var parserSource = GetEditToolParserSource(toolName);
            var argumentLength = ToolCallParser.TryGetRawToolText(toolArgs)?.Length ?? 0;
            var isError = observation.IsError;
            if (!isError && targets.Count == 0) {
                eventSink.Emit(
                    TransformEventKinds.Agent.Tool.Edit.ParseIssue,
                    new TransformEventEmitOptions {
                        IterationId = target?.Root?.QueueState?.IterationId,
                        TargetId = target?.Id,
                        Pass = pass,
                        Severity = "warning",
                        Status = "unparsed",
                        Summary = $"{ToolAuditSubject(toolName)} completed but no write targets were parsed.",
                        Reason = "no-write-targets",
                        Attributes = new {
                            toolName,
                            toolFamily = CopilotToolFamilies.Edit,
                            parserSource,
                            argumentLength,
                            resultLength = observation.ResultLength,
                            resultType = observation.ResultType,
                            errorLength = observation.ErrorLength
                        }
                    });
                return;
            }
            for (var index = 0; index < targets.Count; index++) {
                var writeTarget = targets[index];
                var absolutePath = ResolveWriteTargetPath(writeTarget.Path, workspaceDir);
                var displayPath = FormatWorkspacePath(absolutePath, workspaceDir);
                var operation = GetWriteOperation(writeTarget);
                eventSink.Emit(
                    TransformEventKinds.Agent.Tool.Edit.File,
                    new TransformEventEmitOptions {
                        IterationId = target?.Root?.QueueState?.IterationId,
                        TargetId = target?.Id,
                        Pass = pass,
                        Severity = isError ? "warning" : "debug",
                        Status = observation.Status,
                        Summary = $"{ToolAuditSubject(toolName)} {operation} {displayPath}",
                        Reason = operation,
                        Attributes = new {
                            toolName,
                            toolFamily = CopilotToolFamilies.Edit,
                            parserSource,
                            confidence = "explicit-tool",
                            ordinal = index + 1,
                            operation,
                            originalPath = writeTarget.Path,
                            path = displayPath,
                            absolutePath,
                            isInTargetScope = IsInTargetWorkspace(target, absolutePath),
                            resultType = observation.ResultType,
                            errorLength = observation.ErrorLength
                        }
                    });
            }
        }

        /// <summary>
        /// Formats the readable subject used in persisted edit-tool summaries.
        /// </summary>
        private static string ToolAuditSubject(string toolName) => $"Tool `{toolName}`";

        /// <summary>
        /// Returns whether a tool name is an explicit built-in edit tool.
        /// </summary>
        private static bool IsEditTool(string toolName) =>
            toolName is CopilotTools.ApplyPatch or CopilotTools.Edit;

        /// <summary>
        /// Returns whether a tool name represents a shell/session command tool.
        /// </summary>
        private static bool IsShellTool(string toolName) =>
            toolName is CopilotTools.Bash or CopilotTools.PowerShell
                or CopilotTools.ReadBash or CopilotTools.ReadPowerShell
                or CopilotTools.WriteBash or CopilotTools.WritePowerShell
                or CopilotTools.StopBash or CopilotTools.StopPowerShell
                or CopilotTools.ListBash or CopilotTools.ListPowerShell;

        /// <summary>
        /// Returns whether a tool name represents a Compose tool.
        /// </summary>
        private static bool IsComposeTool(string toolName) =>
            toolName is TransformExecutionAgent.DeclareBlockedToolName
                or TransformDecisionAgent.ProposeExecutionDecisionToolName
                or TransformReviewTools.ReportPatternReviewEvidenceToolName
                or TransformReviewTools.ReportIssueReviewEvidenceToolName;

        /// <summary>
        /// Maps raw tool names into low-cardinality durable tool families.
        /// </summary>
        private static string GetToolFamily(string toolName) =>
            IsEditTool(toolName) ? CopilotToolFamilies.Edit :
            IsShellTool(toolName) ? CopilotToolFamilies.Shell :
            toolName is CopilotTools.Rg or CopilotTools.Glob ? CopilotToolFamilies.Search :
            toolName is CopilotTools.View ? CopilotToolFamilies.Read :
            IsComposeTool(toolName) ? CopilotToolFamilies.Compose :
            CopilotToolFamilies.Other;

        /// <summary>
        /// Classifies the persisted status for generic tool audit events.
        /// </summary>
        private static string GetToolAuditStatus(bool isErrorResult, string resultType)
        {
            if (isErrorResult || resultType is "failure" or "rejected" or "denied") {
                return "failed";
            }
            return "completed";
        }

        /// <summary>
        /// Returns whether the SDK tool result represents an error result.
        /// </summary>
        private static bool IsErrorToolResult(string result) =>
            result is not null && result.StartsWith("Error", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves a tool-reported path against the session workspace when it is relative.
        /// </summary>
        private static string ResolveWriteTargetPath(string path, string workspaceDir) =>
            workspaceDir is not null && !PathUtils.IsAbsolute(path)
                ? PathUtils.Normalize(path, workspaceDir)
                : PathUtils.Normalize(path);

        /// <summary>
        /// Returns the parser source label used for an edit tool audit event.
        /// </summary>
        private static string GetEditToolParserSource(string toolName) =>
            toolName is CopilotTools.ApplyPatch ? "apply-patch-header" : "tool-args";

        /// <summary>
        /// Converts a write target into the normalized operation label stored on audit events.
        /// </summary>
        private static string GetWriteOperation(ToolWriteTarget target) =>
            target.Creates ? "created" : target.Deletes ? "deleted" : "modified";

        /// <summary>
        /// Formats an absolute path relative to the workspace when possible.
        /// </summary>
        private static string FormatWorkspacePath(string path, string workspaceDir) =>
            workspaceDir is not null && PathUtils.IsUnderDirectory(path, workspaceDir)
                ? PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(workspaceDir, path))
                : path;

        /// <summary>
        /// Returns whether an audited file path falls inside the target workspace.
        /// </summary>
        private static bool? IsInTargetWorkspace(TransformTarget target, string path) =>
            target?.WorkspaceDirectory is null
                ? null
                : PathUtils.IsUnderDirectory(path, PathUtils.Normalize(target.WorkspaceDirectory));

        /// <summary>
        /// Normalizes shell command text for conservative validation matching.
        /// </summary>
        private static string NormalizeCommand(string command)
        {
            command = command.TrimToNull();
            if (command is null) {
                return null;
            }
            return string.Join(" ", command.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Trim();
        }

        /// <summary>
        /// Removes a leading <c>cd ... &amp;&amp;</c> wrapper used to run a target-local command from a chosen directory.
        /// </summary>
        private static string RemoveLeadingCd(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) {
                return command;
            }
            var marker = " && ";
            var index = command.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) {
                return command;
            }
            var prefix = command[..index].Trim();
            return prefix.StartsWith("cd ", StringComparison.OrdinalIgnoreCase)
                ? command[(index + marker.Length)..].Trim()
                : command;
        }

        /// <summary>
        /// Returns why a validation-like command cannot be accepted as measured validation evidence.
        /// </summary>
        private static string GetValidationRejectionReason(string normalizedCommand)
        {
            var lower = normalizedCommand?.ToLowerInvariant() ?? string.Empty;
            if (lower.Contains("|| true", StringComparison.Ordinal)
                || lower.Contains("; exit 0", StringComparison.Ordinal)) {
                return "validation command masks exit code";
            }
            if (lower.Contains("--watch", StringComparison.Ordinal)
                || lower.Contains(" watch", StringComparison.Ordinal)) {
                return "watch-mode validation command is not accepted";
            }
            return null;
        }

        /// <summary>
        /// Reads one unambiguous structured shell exit code from an SDK tool result.
        /// </summary>
        private static int? TryGetShellExitCode(object toolResult) =>
            ReadToolResult(toolResult, ReadShellExitCode);

        /// <summary>
        /// Reads the final shell status from the SDK result-content union.
        /// </summary>
        private static int? ReadShellExitCode(JsonElement element)
        {
            if (element.ValueKind is not JsonValueKind.Object
                || !element.TryGetProperty("contents", out var contents)
                || contents.ValueKind is not JsonValueKind.Array) {
                return null;
            }
            int? exitCode = null;
            foreach (var content in contents.EnumerateArray()) {
                if (content.ValueKind is not JsonValueKind.Object
                    || !content.TryGetProperty("type", out var typeProperty)
                    || typeProperty.ValueKind is not JsonValueKind.String) {
                    continue;
                }
                var type = typeProperty.GetString();
                if (type is not ("shell_exit" or "terminal")) {
                    continue;
                }
                if (exitCode.HasValue
                    || !content.TryGetProperty("exitCode", out var exitCodeProperty)
                    || !exitCodeProperty.TryGetInt32(out var value)) {
                    return null;
                }
                exitCode = value;
            }
            return exitCode;
        }

        /// <summary>
        /// Reads the SDK <c>resultType</c> field (<c>"success" | "failure" | "rejected" | "denied"</c>)
        /// from a tool result payload. This describes whether the tool invocation completed cleanly,
        /// not whether the underlying shell command exited zero.
        /// </summary>
        private static string TryGetResultType(object toolResult) =>
            ReadToolResult(toolResult, ReadResultTypeProperty);

        /// <summary>
        /// Reads a structured SDK tool result that may itself be JSON-encoded.
        /// </summary>
        private static T ReadToolResult<T>(object toolResult, Func<JsonElement, T> reader)
        {
            if (toolResult is not JsonElement json) {
                return default;
            }
            if (json.ValueKind is JsonValueKind.String) {
                var serialized = json.GetString();
                if (string.IsNullOrEmpty(serialized)) {
                    return default;
                }
                try {
                    using var doc = JsonDocument.Parse(serialized);
                    return reader(doc.RootElement);
                }
                catch (JsonException) {
                    return default;
                }
            }
            return reader(json);
        }

        /// <summary>
        /// Reads the <c>resultType</c> string property from a JSON object element.
        /// </summary>
        private static string ReadResultTypeProperty(JsonElement element)
        {
            if (element.ValueKind is JsonValueKind.Object &&
                element.TryGetProperty("resultType", out var prop) &&
                prop.ValueKind is JsonValueKind.String) {
                return prop.GetString()?.Trim().ToLowerInvariant();
            }
            return null;
        }

        /// <summary>
        /// Classifies validation status from contract rejection, structured process status, and
        /// tool-level failure. Successful tool invocation alone does not prove command success.
        /// </summary>
        private static string ClassifyStatus(bool rejected, int? exitCode, string resultType)
        {
            if (rejected) {
                return "rejected";
            }
            if (resultType is "rejected" or "denied" or "failure") {
                return "failed";
            }
            if (exitCode.HasValue) {
                return exitCode.Value == 0 ? "passed" : "failed";
            }
            return "unknown";
        }
    }
}
