////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_hook_scenarios.cs
//
//  Abstract:
//      Tests for transform validation and tool audit hooks.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform hook test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform hook scenario.
        /// </summary>
        private async Task<string> ExecuteTransformHookScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "validation-capture" => await ExecuteTransformValidationHookCapture(testCase),
                "structured-exit-capture" =>
                    await ExecuteStructuredValidationExitCapture(testCase),
                "aggregate-recovery" =>
                    await ExecuteTransformValidationAggregateHookRecovery(testCase),
                "shell-read-activity" =>
                    await ExecuteValidationShellCommandsDoNotArmWriteActivity(testCase),
                "edit-audit" => await ExecuteToolAuditHooksPersistEditToolAuditEvents(testCase),
                "snapshot-skip" =>
                    await ExecuteToolAuditHooksPersistEditSnapshotSkipEvents(testCase),
                "prompt-artifacts" => ExecuteTransformPromptSentEventPersistsArtifacts(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform hook operation `{operation}`.")
            };
        }

        /// <summary>
        /// Tests that validation shell hooks capture measured validation observations without agent self-reporting.
        /// </summary>
        private async Task<string> ExecuteTransformValidationHookCapture(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ValidationCaptureInput>("hook script");
            var fixture = CreateTransformServiceQueueFixture();
            var transform = fixture.Transform;
            var target = transform.GetTarget("alpha-api");
            var eventSink = new TransformEventSink(transform);
            var hooks = TransformHooks.CreateValidationCaptureHooks(
                target,
                eventSink,
                input.Pass,
                out _);
            foreach (var call in input.Calls) {
                await hooks.OnPreToolUse(new PreToolUseHookInput {
                    ToolName = call.ToolName,
                    ToolArgs = MakeCommandArgs(call.Command)
                }, null);
                await hooks.OnPostToolUse(new PostToolUseHookInput {
                    ToolName = call.ToolName,
                    ToolArgs = MakeCommandArgs(call.Command),
                    ToolResult = MakeCommandResult(
                        call.Output,
                        call.ExitCode,
                        call.ResultType,
                        call.ExitCodes,
                        call.ContentType)
                }, null);
            }
            var spillFileName = NormalizeScenarioFilePath(
                input.Spill.FileName,
                testCase.Title);
            var spillSrcPath = Path.Combine(
                CreateTempDirectory(),
                spillFileName.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(
                spillSrcPath,
                testCase.RequireInput("response spill").Text
                    + (input.Spill.AppendNewline ? "\n" : string.Empty));
            await hooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = input.Spill.ToolName,
                ToolArgs = MakeCommandArgs(input.Spill.Command)
            }, null);
            await hooks.OnPostToolUse(new PostToolUseHookInput {
                ToolName = input.Spill.ToolName,
                ToolArgs = MakeCommandArgs(input.Spill.Command),
                ToolResult = MakeTruncatedCommandResult(spillSrcPath, input.Spill.ExitCode)
            }, null);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var events = database.LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind.StartsWith("validation.", StringComparison.Ordinal))
                .Select(evt => $"{evt.Kind}:{evt.Status}:iteration={evt.IterationId}:pass={evt.Pass?.ToString() ?? "null"}:{evt.Summary}")
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"ValidationRows={snapshot.ValidationResults.Count}");
            foreach (var validation in snapshot.ValidationResults.OrderBy(row => row.Command, StringComparer.OrdinalIgnoreCase)) {
                var spillRelative = validation.OutputPath;
                var spillFileExists = spillRelative is not null
                    && File.Exists(Path.Combine(transform.StateDirectory, spillRelative));
                results.AppendLine(
                    $"{validation.Command}: Status={validation.Status}, Passed={validation.Passed}, Exit={validation.ExitCode?.ToString() ?? "none"}, Match={validation.MatchMethod}, HasSource={!string.IsNullOrWhiteSpace(validation.SourceObservationId)}, HasOutput={!string.IsNullOrEmpty(validation.Output)}, HasOutputPath={spillRelative is not null}, SpillFileExists={spillFileExists}");
            }
            results.AppendLine($"Events={string.Join("|", events)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that structured SDK shell results are the only process-status authority.
        /// </summary>
        private async Task<string> ExecuteStructuredValidationExitCapture(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ValidationCaptureInput>("hook script");
            var validations = testCase.DeserializeInput<List<TransformContractValidation>>("validation contract");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            SetContractValidations(target, [.. validations]);
            var hooks = TransformHooks.CreateValidationCaptureHooks(
                target,
                new TransformEventSink(transform),
                input.Pass,
                out _);
            foreach (var call in input.Calls) {
                await hooks.OnPreToolUse(new PreToolUseHookInput {
                    ToolName = call.ToolName,
                    ToolArgs = MakeCommandArgs(call.Command)
                }, null);
                await hooks.OnPostToolUse(new PostToolUseHookInput {
                    ToolName = call.ToolName,
                    ToolArgs = MakeCommandArgs(call.Command),
                    ToolResult = MakeCommandResult(
                        call.Output,
                        call.ExitCode,
                        call.ResultType,
                        call.ExitCodes,
                        call.ContentType)
                }, null);
            }
            var snapshot = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, target.Id);
            return string.Join(
                "\n",
                snapshot.ValidationResults
                    .OrderBy(validation => validation.ValidationId, StringComparer.Ordinal)
                    .Select(validation =>
                        $"{validation.ValidationId}: Status={validation.Status}, Passed={validation.Passed}, Exit={validation.ExitCode?.ToString() ?? "none"}, Match={validation.MatchMethod}"));
        }

        /// <summary>
        /// Tests aggregate validation hook recovery when a shell script runs multiple configured commands.
        /// </summary>
        private async Task<string> ExecuteTransformValidationAggregateHookRecovery(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<AggregateRecoveryInput>("hook script");
            var validations = testCase.DeserializeInput<List<TransformContractValidation>>("validation contract");
            var aggregateCommand = testCase.RequireInput("script aggregate").Text.TrimEnd();
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            SetContractValidations(target, [.. validations]);
            var eventSink = new TransformEventSink(transform);
            var hooks = TransformHooks.CreateValidationCaptureHooks(
                target,
                eventSink,
                input.RecoveredPass,
                out _);
            await hooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Bash,
                ToolArgs = MakeCommandArgs(aggregateCommand)
            }, null);
            await hooks.OnPostToolUse(new PostToolUseHookInput {
                ToolName = CopilotTools.Bash,
                ToolArgs = MakeCommandArgs(aggregateCommand),
                ToolResult = MakeCommandResult(
                    testCase.RequireInput("response recovered").Text,
                    input.RecoveredExitCode)
            }, null);
            var ambiguousTransform = CreateContractTransform(
                input.Goal,
                CreateTempDirectory(),
                new TargetCatalog { Targets = [new TargetEntry { Id = input.AmbiguousTargetId, LocalPath = CreateTempDirectory() }] });
            var ambiguousTarget = ambiguousTransform.GetTarget(input.AmbiguousTargetId);
            SetContractValidations(ambiguousTarget, [.. validations]);
            var ambiguousHooks = TransformHooks.CreateValidationCaptureHooks(
                ambiguousTarget,
                new TransformEventSink(ambiguousTransform),
                input.AmbiguousPass,
                out _);
            await ambiguousHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Bash,
                ToolArgs = MakeCommandArgs(aggregateCommand)
            }, null);
            await ambiguousHooks.OnPostToolUse(new PostToolUseHookInput {
                ToolName = CopilotTools.Bash,
                ToolArgs = MakeCommandArgs(aggregateCommand),
                ToolResult = MakeCommandResult(
                    testCase.RequireInput("response ambiguous").Text,
                    input.AmbiguousExitCode)
            }, null);
            var results = new StringBuilder();
            AppendValidationEvidenceSummary(results, "Recovered", transform, target);
            AppendValidationEvidenceSummary(results, "Ambiguous", ambiguousTransform, ambiguousTarget);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that validation-classified shell commands do not arm write activity diff capture.
        /// </summary>
        private async Task<string> ExecuteValidationShellCommandsDoNotArmWriteActivity(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ShellActivityInput>("hook script");
            var validations = testCase.DeserializeInput<List<TransformContractValidation>>("validation contract");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            SetContractValidations(target, [.. validations]);
            TransformHooks.CreateValidationCaptureHooks(
                target,
                new TransformEventSink(transform),
                input.Pass,
                out var validationTracker);
            var baselineTriggers = new List<string>();
            var writeHooks = TransformHooks.CreateWriteActivityHooks(
                reason => {
                    baselineTriggers.Add(reason);
                    return Task.CompletedTask;
                },
                validationTracker.IsValidationToolUse,
                out var writeTracker);
            await writeHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = input.ExactToolName,
                ToolArgs = MakeCommandArgs(input.ExactCommand)
            }, null);
            writeTracker.ObserveSessionEvent(MakePermissionEvent(
                input.ExactPermission.RequestedKind,
                input.ExactPermission.RequestedStatus,
                input.ExactPermission.RequestId,
                input.ExactCommand,
                mayWrite: true));
            writeTracker.ObserveSessionEvent(MakePermissionEvent(
                input.ExactPermission.CompletedKind,
                input.ExactPermission.CompletedStatus,
                input.ExactPermission.RequestId,
                command: null,
                mayWrite: true));
            var equivalentCommand = input.EquivalentCommand;
            writeTracker.ObserveSessionEvent(MakePermissionEvent(
                input.EquivalentPermission.RequestedKind,
                input.EquivalentPermission.RequestedStatus,
                input.EquivalentPermission.RequestId,
                equivalentCommand,
                mayWrite: true));
            writeTracker.ObserveSessionEvent(MakePermissionEvent(
                input.EquivalentPermission.CompletedKind,
                input.EquivalentPermission.CompletedStatus,
                input.EquivalentPermission.RequestId,
                command: null,
                mayWrite: true));
            await writeHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = input.EquivalentToolName,
                ToolArgs = MakeCommandArgs(equivalentCommand)
            }, null);
            await writeHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = input.AggregateToolName,
                ToolArgs = MakeCommandArgs(testCase.RequireInput("script aggregate").Text.TrimEnd())
            }, null);
            var validationOnlySawWrite = writeTracker.SawWriteCapableActivity;
            var validationOnlyBaselineCount = baselineTriggers.Count;
            await writeHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = input.WriteToolName,
                ToolArgs = MakeCommandArgs(input.WriteCommands[0])
            }, null);
            foreach (var command in input.WriteCommands.Skip(1)) {
                await writeHooks.OnPreToolUse(new PreToolUseHookInput {
                    ToolName = input.WriteToolName,
                    ToolArgs = MakeCommandArgs(command)
                }, null);
            }
            var results = new StringBuilder();
            results.AppendLine($"ValidationOnlySawWrite={validationOnlySawWrite}");
            results.AppendLine($"ValidationOnlyBaselineTriggers={validationOnlyBaselineCount}");
            results.AppendLine($"FinalSawWrite={writeTracker.SawWriteCapableActivity}");
            results.AppendLine($"BaselineTriggers={baselineTriggers.Count}:{string.Join("|", baselineTriggers)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that explicit edit tools produce audit-only timeline events without shell command inference.
        /// </summary>
        private async Task<string> ExecuteToolAuditHooksPersistEditToolAuditEvents(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<EditAuditInput>("hook script");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            transform.QueueState = transform.QueueState with { IterationId = input.IterationId };
            var target = transform.GetFirstTarget();
            var refreshedPathBatches = new List<string>();
            var hooks = TransformHooks.CreateEditToolHooks(
                target,
                eventSink: new TransformEventSink(transform),
                pass: input.Pass,
                refreshCurrentDiffs: paths => {
                    refreshedPathBatches.Add(string.Join(
                        ",",
                        paths.Select(path => NormalizeEventText(path, settings.WorkspaceDirectory)).Order()));
                    return Task.CompletedTask;
                });
            await EmitToolUseAsync(hooks, new PreToolUseHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(
                    testCase.RequireInput("patch edit").Text.Replace("<file1>", file1, StringComparison.Ordinal))
            }, new PostToolUseHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(
                    testCase.RequireInput("patch edit").Text.Replace("<file1>", file1, StringComparison.Ordinal)),
                ToolResult = JsonSerializer.SerializeToElement(input.SuccessResult)
            }, input.SessionId);
            await EmitToolUseAsync(hooks, new PreToolUseHookInput {
                ToolName = CopilotTools.Edit,
                ToolArgs = JsonSerializer.SerializeToElement(new { path = file1 })
            }, new PostToolUseHookInput {
                ToolName = CopilotTools.Edit,
                ToolArgs = JsonSerializer.SerializeToElement(new { path = file1 }),
                ToolResult = JsonSerializer.SerializeToElement(input.SuccessResult)
            }, input.SessionId);
            await EmitToolUseAsync(hooks, new PreToolUseHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(testCase.RequireInput("patch empty").Text)
            }, new PostToolUseHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(testCase.RequireInput("patch empty").Text),
                ToolResult = JsonSerializer.SerializeToElement(input.SuccessResult)
            }, input.SessionId);
            await EmitFailedToolUseAsync(hooks, new PreToolUseHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(testCase.RequireInput("patch failed").Text)
            }, new PostToolUseFailureHookInput {
                ToolName = CopilotTools.ApplyPatch,
                ToolArgs = JsonSerializer.SerializeToElement(testCase.RequireInput("patch failed").Text),
                Error = input.FailureResult
            }, input.SessionId);
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Agent.Tool.Prefix, StringComparison.Ordinal))
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"ToolEvents={events.Count}");
            results.AppendLine($"LiveDiffBatches={string.Join("|", refreshedPathBatches)}");
            foreach (var evt in events) {
                results.AppendLine(
                    $"{evt.Kind}: Category={evt.Category}, Status={evt.Status}, Severity={evt.Severity}, Pass={evt.Pass}, Reason={evt.Reason}, Summary={NormalizeEventText(evt.Summary, settings.WorkspaceDirectory)}");
                results.AppendLine($"  Attributes={FormatToolEventAttributes(evt.AttributesJson, settings.WorkspaceDirectory)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that oversized edit snapshot skips are persisted as evidence events.
        /// </summary>
        private async Task<string> ExecuteToolAuditHooksPersistEditSnapshotSkipEvents(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<SnapshotSkipInput>("file generator");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            transform.QueueState = transform.QueueState with { IterationId = input.IterationId };
            var target = transform.GetFirstTarget();
            FileUtils.WriteFile(file1, new string(input.FillCharacter, input.SizeBytes));
            var hooks = TransformHooks.CreateEditToolHooks(
                target,
                eventSink: new TransformEventSink(transform),
                pass: input.Pass);
            await hooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Edit,
                ToolArgs = JsonSerializer.SerializeToElement(new { path = file1 })
            }, null);
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind == TransformEventKinds.Evidence.Diff.SnapshotSkipped)
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"SnapshotSkipEvents={events.Count}");
            foreach (var evt in events) {
                results.AppendLine(
                    $"{evt.Kind}: Status={evt.Status}, Severity={evt.Severity}, Pass={evt.Pass}, Reason={evt.Reason}, Summary={NormalizeEventText(evt.Summary, settings.WorkspaceDirectory)}");
                results.AppendLine($"  Attributes={FormatToolEventAttributes(evt.AttributesJson, settings.WorkspaceDirectory)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Emits a tool use event before and after the tool is used.
        /// </summary>
        private static async Task EmitToolUseAsync(
            SessionHooks hooks,
            PreToolUseHookInput preInput,
            PostToolUseHookInput postInput,
            string sessionId)
        {
            preInput.SessionId = sessionId;
            postInput.SessionId = sessionId;
            if (hooks.OnPreToolUse is not null) {
                await hooks.OnPreToolUse(preInput, null);
            }
            if (hooks.OnPostToolUse is not null) {
                await hooks.OnPostToolUse(postInput, null);
            }
        }

        /// <summary>
        /// Emits a tool use event before and after a failed invocation.
        /// </summary>
        private static async Task EmitFailedToolUseAsync(
            SessionHooks hooks,
            PreToolUseHookInput preInput,
            PostToolUseFailureHookInput failureInput,
            string sessionId)
        {
            preInput.SessionId = sessionId;
            failureInput.SessionId = sessionId;
            if (hooks.OnPreToolUse is not null) {
                await hooks.OnPreToolUse(preInput, null);
            }
            if (hooks.OnPostToolUseFailure is not null) {
                await hooks.OnPostToolUseFailure(failureInput, null);
            }
        }

        /// <summary>
        /// Tests that prompt events persist content-addressed prompt artifacts and metadata.
        /// </summary>
        private string ExecuteTransformPromptSentEventPersistsArtifacts(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<PromptArtifactInput>("event script");
            var reasoningEffort = Enum.Parse<ReasoningEffort>(
                input.ReasoningEffort,
                ignoreCase: true);
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var target = transform.GetFirstTarget();
            var systemPrompt = testCase.RequireInput("prompt system").Text;
            var prompt = testCase.RequireInput("prompt target").Text;
            var eventSink = new TransformEventSink(transform);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: input.TargetPromptKind,
                sessionId: input.TargetSessionId,
                systemPrompt: systemPrompt,
                prompt: prompt,
                model: input.Model,
                reasoningEffort: reasoningEffort,
                queueItemId: input.QueueItemId,
                queueAttempt: input.QueueAttempt,
                pass: input.TargetPass,
                promptContextArtifacts: [.. input.ContextArtifacts.Select(artifact => new TransformPromptSupport.TransformPromptContextArtifact(artifact.Label, artifact.Content))]);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: input.DecisionPromptKind,
                sessionId: input.DecisionSessionId,
                systemPrompt: systemPrompt,
                prompt: testCase.RequireInput("prompt decision").Text,
                model: input.Model,
                reasoningEffort: reasoningEffort,
                queueItemId: null,
                queueAttempt: null,
                pass: input.DecisionPass);
            TransformPromptSupport.EmitSessionEvent(
                eventSink,
                target,
                new CopilotSessionEventRecord {
                    SessionId = input.TargetSessionId,
                    Kind = input.SubagentKind,
                    Status = input.SubagentStatus,
                    Summary = input.SubagentSummary,
                    ContentArtifacts = [
                        new(CopilotSessionContentRoles.AgentInstructions, systemPrompt),
                        new(CopilotSessionContentRoles.TaskPrompt, input.TaskPrompt)
                    ]
                },
                queueItemId: input.QueueItemId,
                queueAttempt: input.QueueAttempt,
                pass: input.TargetPass);
            TransformPromptSupport.EmitSessionEvent(
                eventSink,
                target,
                new CopilotSessionEventRecord {
                    SessionId = input.TargetSessionId,
                    Kind = input.SkillKind,
                    Status = input.SkillStatus,
                    Summary = input.SkillSummary,
                    ContentArtifacts = [
                        new(CopilotSessionContentRoles.Skill, systemPrompt)
                    ]
                },
                queueItemId: input.QueueItemId,
                queueAttempt: input.QueueAttempt,
                pass: input.TargetPass);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var events = database.LoadEvents(transform)
                .Where(evt => evt.Kind == TransformEventKinds.AgentPrompt.Sent)
                .OrderBy(evt => evt.Sequence)
                .ToList();
            var parsedAttributes = events
                .Select(evt => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(evt.AttributesJson))
                .ToList();
            var systemPaths = parsedAttributes
                .Select(attributes => attributes["systemPromptContentPath"].GetString())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var promptPaths = parsedAttributes
                .Select(attributes => attributes["promptContentPath"].GetString())
                .ToList();
            var promptContextArtifacts = parsedAttributes[0]["promptContextArtifacts"]
                .EnumerateArray()
                .Select(item => (
                    Label: item.GetProperty("label").GetString(),
                    Path: item.GetProperty("path").GetString(),
                    Characters: item.GetProperty("chars").GetInt32(),
                    Lines: item.GetProperty("lines").GetInt32()))
                .ToList();
            var contentEvents = database.LoadEvents(transform)
                .Where(evt => evt.Kind is CopilotSessionEventKinds.Tool.Subagent.Started
                    or CopilotSessionEventKinds.Skill.Invoked)
                .OrderBy(evt => evt.Sequence)
                .ToList();
            var contentAttributes = contentEvents
                .Select(evt => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(evt.AttributesJson))
                .ToList();
            var instructionPath = contentAttributes[0]["agentInstructionsContentPath"].GetString();
            var taskPromptPath = contentAttributes[0]["taskPromptContentPath"].GetString();
            var skillContentPath = contentAttributes[1]["skillContentPath"].GetString();
            var results = new StringBuilder();
            results.AppendLine($"PromptEvents={events.Count}");
            results.AppendLine(
                $"PromptSessions={string.Join(",", events.Select(evt => evt.SessionId))}");
            results.AppendLine(
                $"ContentEventSessions={string.Join(",", contentEvents.Select(evt => evt.SessionId).Distinct(StringComparer.Ordinal))}");
            results.AppendLine($"SystemPromptArtifactDedupe={systemPaths.Count == 1}");
            results.AppendLine($"CrossRoleArtifactDedupe={instructionPath == skillContentPath}");
            results.AppendLine($"TaskPromptArtifactExists={File.Exists(Path.Combine(transform.StateDirectory, taskPromptPath))}");
            results.AppendLine(
                $"PromptContextArtifacts={string.Join(",", promptContextArtifacts.Select(artifact => artifact.Label))}");
            results.AppendLine(
                $"PromptContextArtifactsExist={promptContextArtifacts.All(artifact => File.Exists(Path.Combine(transform.StateDirectory, artifact.Path)))}");
            results.AppendLine(
                $"PromptContextArtifactMetadata={promptContextArtifacts.All(artifact => artifact.Characters > 0 && artifact.Lines > 0)}");
            var dashboardArtifact = TransformService.ResolveDashboardContentArtifact(
                transform,
                promptPaths[0]);
            results.AppendLine($"DashboardArtifactAbsolute={Path.IsPathFullyQualified(dashboardArtifact.AbsolutePath)}");
            var artifactText = new TransformService(
                    settings,
                    databasePath: transform.DatabaseFilePath)
                .GetTransformDashboardContentArtifactText(transform.Id, promptPaths[0]);
            results.AppendLine(
                $"DashboardArtifactText=Path:{artifactText.RelativePath},Content:{artifactText.Content.Replace("\n", "\\n", StringComparison.Ordinal)}");
            try {
                TransformService.ResolveDashboardContentArtifact(transform, "../outside.md");
                results.AppendLine("DashboardArtifactTraversal=allowed");
            }
            catch (ArgumentException) {
                results.AppendLine("DashboardArtifactTraversal=rejected");
            }
            foreach (var evt in events) {
                var attributes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(evt.AttributesJson);
                var promptPath = attributes["promptContentPath"].GetString();
                var systemPromptPath = attributes["systemPromptContentPath"].GetString();
                var promptFile = Path.Combine(transform.StateDirectory, promptPath);
                var systemPromptFile = Path.Combine(transform.StateDirectory, systemPromptPath);
                results.AppendLine(
                    $"{evt.Kind}: Category={evt.Category}, Status={evt.Status}, Severity={evt.Severity}, Target={evt.TargetId}, Queue={evt.QueueItemId ?? "null"}, Attempt={evt.QueueAttempt?.ToString() ?? "null"}, Pass={evt.Pass}, Kind={attributes["promptKind"].GetString()}");
                results.AppendLine(
                    $"  PromptPath={promptPath}, PromptHashLen={attributes["promptContentHash"].GetString()?.Length}, PromptChars={attributes["promptContentChars"].GetInt32()}, PromptLines={attributes["promptContentLines"].GetInt32()}, PromptFileExists={File.Exists(promptFile)}");
                results.AppendLine(
                    $"  SystemPath={systemPromptPath}, SystemHashLen={attributes["systemPromptContentHash"].GetString()?.Length}, SystemChars={attributes["systemPromptContentChars"].GetInt32()}, SystemLines={attributes["systemPromptContentLines"].GetInt32()}, SystemFileExists={File.Exists(systemPromptFile)}");
            }
            foreach (var promptPath in promptPaths) {
                var promptFile = Path.Combine(transform.StateDirectory, promptPath);
                results.AppendLine($"ArtifactContent={File.ReadAllText(promptFile).Replace("\n", "\\n", StringComparison.Ordinal)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Authored validation hook capture inputs.
        /// </summary>
        private sealed record ValidationCaptureInput
        {
            /// <summary>
            /// Gets the execution pass.
            /// </summary>
            public int Pass { get; init; }
            /// <summary>
            /// Gets the shell calls to capture.
            /// </summary>
            public List<ShellCallInput> Calls { get; init; } = [];
            /// <summary>
            /// Gets the spilled shell call.
            /// </summary>
            public ShellCallInput Spill { get; init; }
        }

        /// <summary>
        /// Authored shell tool call and result.
        /// </summary>
        private sealed record ShellCallInput
        {
            /// <summary>
            /// Gets the tool name.
            /// </summary>
            public string ToolName { get; init; }
            /// <summary>
            /// Gets the shell command.
            /// </summary>
            public string Command { get; init; }
            /// <summary>
            /// Gets the tool output.
            /// </summary>
            public string Output { get; init; }
            /// <summary>
            /// Gets the process exit code.
            /// </summary>
            public int? ExitCode { get; init; }
            /// <summary>
            /// Gets structured terminal exit codes used to exercise ambiguous SDK payloads.
            /// </summary>
            public List<int> ExitCodes { get; init; } = [];
            /// <summary>
            /// Gets the SDK tool invocation result type.
            /// </summary>
            public string ResultType { get; init; }
            /// <summary>
            /// Gets the structured SDK result-content type.
            /// </summary>
            public string ContentType { get; init; }
            /// <summary>
            /// Gets the optional spill file name.
            /// </summary>
            public string FileName { get; init; }
            /// <summary>
            /// Gets whether to restore a trailing newline.
            /// </summary>
            public bool AppendNewline { get; init; }
        }

        /// <summary>
        /// Authored aggregate validation recovery inputs.
        /// </summary>
        private sealed record AggregateRecoveryInput
        {
            /// <summary>
            /// Gets the transform goal.
            /// </summary>
            public string Goal { get; init; }
            /// <summary>
            /// Gets the ambiguous target identifier.
            /// </summary>
            public string AmbiguousTargetId { get; init; }
            /// <summary>
            /// Gets the recovered execution pass.
            /// </summary>
            public int RecoveredPass { get; init; }
            /// <summary>
            /// Gets the ambiguous execution pass.
            /// </summary>
            public int AmbiguousPass { get; init; }
            /// <summary>
            /// Gets the recovered command exit code.
            /// </summary>
            public int RecoveredExitCode { get; init; }
            /// <summary>
            /// Gets the ambiguous command exit code.
            /// </summary>
            public int AmbiguousExitCode { get; init; }
        }

        /// <summary>
        /// Authored shell activity and permission inputs.
        /// </summary>
        private sealed record ShellActivityInput
        {
            /// <summary>
            /// Gets the execution pass.
            /// </summary>
            public int Pass { get; init; }
            /// <summary>
            /// Gets the exact validation tool name.
            /// </summary>
            public string ExactToolName { get; init; }
            /// <summary>
            /// Gets the exact validation command.
            /// </summary>
            public string ExactCommand { get; init; }
            /// <summary>
            /// Gets the exact validation permission events.
            /// </summary>
            public PermissionInput ExactPermission { get; init; }
            /// <summary>
            /// Gets the equivalent validation tool name.
            /// </summary>
            public string EquivalentToolName { get; init; }
            /// <summary>
            /// Gets the equivalent validation command.
            /// </summary>
            public string EquivalentCommand { get; init; }
            /// <summary>
            /// Gets the equivalent validation permission events.
            /// </summary>
            public PermissionInput EquivalentPermission { get; init; }
            /// <summary>
            /// Gets the aggregate validation tool name.
            /// </summary>
            public string AggregateToolName { get; init; }
            /// <summary>
            /// Gets the write-capable tool name.
            /// </summary>
            public string WriteToolName { get; init; }
            /// <summary>
            /// Gets the write-capable commands.
            /// </summary>
            public List<string> WriteCommands { get; init; } = [];
        }

        /// <summary>
        /// Authored permission request and completion event fields.
        /// </summary>
        private sealed record PermissionInput
        {
            /// <summary>
            /// Gets the requested event kind.
            /// </summary>
            public string RequestedKind { get; init; }
            /// <summary>
            /// Gets the requested event status.
            /// </summary>
            public string RequestedStatus { get; init; }
            /// <summary>
            /// Gets the completed event kind.
            /// </summary>
            public string CompletedKind { get; init; }
            /// <summary>
            /// Gets the completed event status.
            /// </summary>
            public string CompletedStatus { get; init; }
            /// <summary>
            /// Gets the permission request identifier.
            /// </summary>
            public string RequestId { get; init; }
        }

        /// <summary>
        /// Authored edit audit event inputs.
        /// </summary>
        private sealed record EditAuditInput
        {
            /// <summary>
            /// Gets the iteration identifier.
            /// </summary>
            public int IterationId { get; init; }
            /// <summary>
            /// Gets the execution pass.
            /// </summary>
            public int Pass { get; init; }
            /// <summary>
            /// Gets the session identifier.
            /// </summary>
            public string SessionId { get; init; }
            /// <summary>
            /// Gets the successful edit result.
            /// </summary>
            public string SuccessResult { get; init; }
            /// <summary>
            /// Gets the failed edit result.
            /// </summary>
            public string FailureResult { get; init; }
        }

        /// <summary>
        /// Authored oversized snapshot skip inputs.
        /// </summary>
        private sealed record SnapshotSkipInput
        {
            /// <summary>
            /// Gets the iteration identifier.
            /// </summary>
            public int IterationId { get; init; }
            /// <summary>
            /// Gets the execution pass.
            /// </summary>
            public int Pass { get; init; }
            /// <summary>
            /// Gets the snapshot fill character.
            /// </summary>
            public char FillCharacter { get; init; }
            /// <summary>
            /// Gets the snapshot size in bytes.
            /// </summary>
            public int SizeBytes { get; init; }
        }

        /// <summary>
        /// Authored prompt artifact and lifecycle event inputs.
        /// </summary>
        private sealed record PromptArtifactInput
        {
            /// <summary>
            /// Gets the target prompt kind.
            /// </summary>
            public string TargetPromptKind { get; init; }
            /// <summary>
            /// Gets the decision prompt kind.
            /// </summary>
            public string DecisionPromptKind { get; init; }
            /// <summary>
            /// Gets the target session identifier.
            /// </summary>
            public string TargetSessionId { get; init; }
            /// <summary>
            /// Gets the decision session identifier.
            /// </summary>
            public string DecisionSessionId { get; init; }
            /// <summary>
            /// Gets the model name.
            /// </summary>
            public string Model { get; init; }
            /// <summary>
            /// Gets the reasoning effort name.
            /// </summary>
            public string ReasoningEffort { get; init; }
            /// <summary>
            /// Gets the queue item identifier.
            /// </summary>
            public string QueueItemId { get; init; }
            /// <summary>
            /// Gets the queue attempt.
            /// </summary>
            public int QueueAttempt { get; init; }
            /// <summary>
            /// Gets the target execution pass.
            /// </summary>
            public int TargetPass { get; init; }
            /// <summary>
            /// Gets the decision execution pass.
            /// </summary>
            public int DecisionPass { get; init; }
            /// <summary>
            /// Gets the prompt context artifacts.
            /// </summary>
            public List<PromptContextArtifactInput> ContextArtifacts { get; init; } = [];
            /// <summary>
            /// Gets the subagent event kind.
            /// </summary>
            public string SubagentKind { get; init; }
            /// <summary>
            /// Gets the subagent event status.
            /// </summary>
            public string SubagentStatus { get; init; }
            /// <summary>
            /// Gets the subagent summary.
            /// </summary>
            public string SubagentSummary { get; init; }
            /// <summary>
            /// Gets the subagent task prompt.
            /// </summary>
            public string TaskPrompt { get; init; }
            /// <summary>
            /// Gets the skill event kind.
            /// </summary>
            public string SkillKind { get; init; }
            /// <summary>
            /// Gets the skill event status.
            /// </summary>
            public string SkillStatus { get; init; }
            /// <summary>
            /// Gets the skill summary.
            /// </summary>
            public string SkillSummary { get; init; }
        }

        /// <summary>
        /// Authored prompt context artifact.
        /// </summary>
        private sealed record PromptContextArtifactInput
        {
            /// <summary>
            /// Gets the artifact label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets the artifact content.
            /// </summary>
            public string Content { get; init; }
        }

        /// <summary>
        /// Builds a shell tool args payload with a single <c>command</c> field.
        /// </summary>
        private static JsonElement MakeCommandArgs(string command) =>
            JsonSerializer.SerializeToElement(new { command });

        /// <summary>
        /// Builds a content-safe permission session event for write activity tracking tests.
        /// </summary>
        private static CopilotSessionEventRecord MakePermissionEvent(
            string kind,
            string status,
            string requestId,
            string command,
            bool mayWrite)
        {
            var attributes = new Dictionary<string, object> {
                ["requestId"] = requestId,
                ["mayWrite"] = mayWrite,
                ["writeCapability"] = mayWrite ? "shell" : "none"
            };
            if (command is not null) {
                attributes["permissionCommandHash"] = HashUtils.GetSha256Digest(command);
            }
            return new CopilotSessionEventRecord {
                Kind = kind,
                Status = status,
                Attributes = attributes
            };
        }

        /// <summary>
        /// Builds a shell tool result payload with structured SDK result contents.
        /// </summary>
        private static JsonElement MakeCommandResult(
            string output,
            int? exitCode,
            string resultType = null,
            IReadOnlyList<int> exitCodes = null,
            string contentType = null)
        {
            IReadOnlyList<int> observedExitCodes = exitCodes is { Count: > 0 }
                ? exitCodes
                : exitCode is int value
                    ? [value]
                    : [];
            var type = contentType.TrimToNull() ?? "shell_exit";
            return JsonSerializer.SerializeToElement(new {
                textResultForLlm = output ?? string.Empty,
                resultType = resultType.TrimToNull() ?? "success",
                contents = observedExitCodes.Select(code => new {
                    type,
                    shellId = "0",
                    exitCode = code,
                    outputTruncated = false
                }).ToArray()
            });
        }

        /// <summary>
        /// Builds a shell tool result payload that simulates the Copilot SDK truncation notice
        /// when the real tool output is too large to inline. The notice references a temp file
        /// on disk that the validation hook is expected to spill into the transform state directory.
        /// </summary>
        private static JsonElement MakeTruncatedCommandResult(string spillPath, int? exitCode)
        {
            var notice = $"Output too large to read at once (172.3 KB). Saved to: {spillPath}\nConsider using tools like rg, head/tail, or jq to examine portions of the output.\n\nPreview (first 500 chars):\nbuild output preview...";
            return MakeCommandResult(notice, exitCode);
        }
    }
}
