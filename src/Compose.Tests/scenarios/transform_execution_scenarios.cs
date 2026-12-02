////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_execution_scenarios.cs
//
//  Abstract:
//      Tests for transform execution.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Transforms;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform execution test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform execution scenario.
        /// </summary>
        private async Task<string> ExecuteTransformExecutionScenarioAsync(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "decision-kinds" => ExecuteTransformExecutionDecisionKinds(testCase),
                "context-artifacts" => ExecuteTransformExecutionContextArtifacts(testCase),
                "governance-events" => ExecuteTransformDecisionGovernanceEvents(testCase),
                "decision-envelope" => ExecuteTransformDecisionKindEnvelopeGuard(testCase),
                "declared-block-workflow" => await ExecuteTransformDeclaredBlockWorkflowAsync(testCase),
                "semantic-no-progress" => ExecuteTransformSemanticNoProgressBlockers(testCase),
                "failure-governance" => ExecuteTransformDecisionFailureGovernanceEvents(testCase),
                "pattern-instance-locking" =>
                    ExecuteTransformExecutionDecisionPackagePatternInstanceLocking(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform execution operation `{operation}`.")
            };
        }

        /// <summary>
        /// Exercises declared blocking and resumption through the production target loop.
        /// </summary>
        private async Task<string> ExecuteTransformDeclaredBlockWorkflowAsync(MarkdownScenarioCase testCase)
        {
            var reason = testCase.RequireInput("blocked reason").Text.Trim();
            var fixture = CreateExecutionFixture();
            var transform = fixture.Transform;
            var target = fixture.Target;
            SeedCompletedExecutionState(target, fixture.File("file1.cs"));
            var service = new TransformService(fixture.Settings, fixture.StateRootDirectory);
            var initialized = service.InitTransformQueue(transform.Id, "all", emitInitializedEvent: false);
            if (!initialized.Ok) {
                throw new InvalidOperationException($"Could not initialize execution workflow: {initialized.Reason}");
            }
            fixture.Database.RecordValidationObservation(
                transform,
                target,
                testCase.DeserializeInput<TransformValidationObservation>("passed validation") with {
                    TargetId = target.Id,
                    WorkingDirectory = target.WorkspaceDirectory
                });
            var results = new StringBuilder();
            var activities = new List<string>();
            var turns = 0;
            var declareBlocked = true;
            MockCopilotHost client = null;
            client = new MockCopilotHost(CreateWorkspaceInfo(fixture.WorkspaceDirectory, "scenario")) {
                SendAction = async (_, _, token) => {
                    turns++;
                    if (!declareBlocked) return;
                    foreach (var tool in client.Tools) {
                        if (tool.Name != TransformExecutionAgent.DeclareBlockedToolName) continue;
                        await tool.InvokeAsync(new AIFunctionArguments { ["reason"] = reason }, token);
                        return;
                    }
                    throw new InvalidOperationException("Execution session did not expose the blocked declaration tool.");
                }
            };
            /// <summary>
            /// Summarizes the persisted outcome and work performed in one phase.
            /// </summary>
            void AppendPhase(string label, int initialPassCount, int initialTurnCount)
            {
                var snapshot = fixture.Database.LoadTargetExecutionSnapshot(transform, target.Id);
                var validation = TransformValidationEvidence.FindLatestValidationResult(
                    snapshot.ValidationResults,
                    transform.LoadTransformContract().Validations[0]);
                results.AppendLine($"{label}:");
                results.AppendLine($"  ValidationPassed: {validation?.Passed}");
                results.AppendLine($"  Decision: {snapshot.State.DecisionKind}");
                results.AppendLine($"  Reason: {snapshot.State.DecisionOutcome}");
                results.AppendLine($"  Tags: {FormatTags(snapshot.State.DecisionTags)}");
                results.AppendLine($"  ExecutionPasses: {snapshot.State.CompletedPassCount - initialPassCount}");
                results.AppendLine($"  ExecutionTurns: {turns - initialTurnCount}");
                results.AppendLine($"  Captured: {activities.Contains("Capturing changes")}");
                results.AppendLine($"  Reviewed: {activities.Contains("Reviewing changes")}");
            }
            var initialPassCount = fixture.Database.LoadTargetExecutionSnapshot(transform, target.Id).State.CompletedPassCount;
            await TransformService.RunTargetAgentLoopAsync(
                target,
                client,
                resume: true,
                onActivityChanged: activities.Add);
            AppendPhase("DeclaredBlock", initialPassCount, 0);
            initialPassCount = fixture.Database.LoadTargetExecutionSnapshot(transform, target.Id).State.CompletedPassCount;
            var initialTurnCount = turns;
            declareBlocked = false;
            activities.Clear();
            await TransformService.RunTargetAgentLoopAsync(
                target,
                client,
                resume: true,
                onActivityChanged: activities.Add);
            AppendPhase("Resumed", initialPassCount, initialTurnCount);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes the persisted execution decision contract.
        /// </summary>
        private string ExecuteTransformExecutionDecisionKinds(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<DecisionKindsInput>("decision cases");
            var results = new StringBuilder();
            var pendingValidationTransformFixture = CreateExecutionFixture();
            var pendingValidationTransform = pendingValidationTransformFixture.Transform;
            var pendingValidationFile = pendingValidationTransformFixture.File("file1.cs");
            var pendingValidationTarget = pendingValidationTransform.GetFirstTarget();
            SeedPendingValidationExecutionState(pendingValidationTarget, pendingValidationFile);
            AppendDecisionKindSummary(results, input.ValidationNextLabel, pendingValidationTarget);
            var validationTransformFixture = CreateExecutionFixture();
            var validationTransform = validationTransformFixture.Transform;
            var validationFile = validationTransformFixture.File("file1.cs");
            var validationTarget = validationTransform.GetFirstTarget();
            SeedFailedValidationExecutionState(validationTarget, validationFile);
            AppendDecisionKindSummary(results, input.ValidationFailedLabel, validationTarget);
            var inputTransformFixture = CreateExecutionFixture();
            var inputTransform = inputTransformFixture.Transform;
            var inputFile = inputTransformFixture.File("file1.cs");
            var inputTarget = inputTransform.GetFirstTarget();
            SeedBlockedExecutionState(inputTarget, inputFile);
            AppendDecisionKindSummary(results, input.BlockedLabel, inputTarget);
            var resumeTransformFixture = CreateExecutionFixture();
            var resumeTransform = resumeTransformFixture.Transform;
            var resumeFile = resumeTransformFixture.File("file1.cs");
            var resumeTarget = resumeTransform.GetFirstTarget();
            SeedResumeExecutionState(resumeTarget, resumeFile);
            AppendDecisionKindSummary(results, input.ResumeLabel, resumeTarget);
            var failedTransformFixture = CreateExecutionFixture();
            var failedTransform = failedTransformFixture.Transform;
            var failedFile = failedTransformFixture.File("file1.cs");
            var failedTarget = failedTransform.GetFirstTarget();
            SeedResumeExecutionState(failedTarget, failedFile);
            SetExecutionTaskTimeline(
                failedTarget,
                startedAt: input.FailedStartedAt,
                completedAt: input.FailedCompletedAt);
            SetDecisionKind(
                failedTarget,
                ParseDecision(input.FailedDecision.Decision),
                input.FailedDecision.Reason,
                input.FailedDecision.Tags);
            AppendDecisionKindSummary(results, input.FailedLabel, failedTarget);
            var doneTransformFixture = CreateExecutionFixture();
            var doneTransform = doneTransformFixture.Transform;
            var doneFile = doneTransformFixture.File("file1.cs");
            var doneTarget = doneTransform.GetFirstTarget();
            SeedCompletedExecutionState(doneTarget, doneFile);
            AppendDecisionKindSummary(results, input.DoneLabel, doneTarget);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that large execution and decision prompt inputs are spilled to agent-readable context files.
        /// </summary>
        private string ExecuteTransformExecutionContextArtifacts(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<PromptWorkloadInput>("prompt workload");
            var validation = testCase.DeserializeInput<TransformContractValidation>("validation contract");
            var results = new StringBuilder();
            var validationTransformFixture = CreateExecutionFixture();
            var validationTransform = validationTransformFixture.Transform;
            var validationFile = validationTransformFixture.File("file1.cs");
            var validationTarget = validationTransform.GetFirstTarget();
            SetContractValidations(validationTarget, validation);
            var validationOutput = GenerateLines(input.ValidationOutput);
            var validationTail = LastGeneratedLine(input.ValidationOutput);
            RecordTargetPass(
                validationTarget,
                input.ObservedAt,
                hadChanges: false,
                passSummary: input.ValidationPassSummary,
                hadValidation: true,
                changedFiles: [new FileTransform(validationFile, FileChangeKind.Modified)],
                validationResults: [new TransformValidationResult {
                    ValidationId = validation.Id,
                    Name = validation.Command,
                    ContractCommand = validation.Command,
                    Command = validation.Command,
                    Passed = input.ValidationPassed,
                    ExitCode = input.ValidationExitCode,
                    Output = validationOutput
                }]);
            var validationContextDirectory = Path.Combine(CreateTempDirectory(), "validation-session");
            var validationPromptArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var validationPrompt = TransformPromptSupport.BuildTargetTaskPrompt(
                validationTarget,
                validationContextDirectory,
                LoadTargetExecutionSnapshot(validationTarget),
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: 0,
                    Focus: input.Focus),
                contextArtifacts: validationPromptArtifacts);
            var validationSpill = Directory.GetFiles(Path.Combine(validationContextDirectory, "execution-context"), "execution-validations-*.md").Single();
            results.AppendLine($"ValidationPromptHasReference={validationPrompt.Contains("Read the complete validation results", StringComparison.Ordinal)}");
            results.AppendLine($"ValidationPromptReferenceIsAbsolute={validationPrompt.Contains(validationSpill, StringComparison.Ordinal)}");
            results.AppendLine($"ValidationPromptHasTail={validationPrompt.Contains(validationTail, StringComparison.Ordinal)}");
            results.AppendLine($"ValidationSpillFile={Path.GetFileName(validationSpill)}");
            results.AppendLine($"ValidationSpillHasTail={File.ReadAllText(validationSpill).Contains(validationTail, StringComparison.Ordinal)}");
            results.AppendLine(
                $"ValidationPromptArtifacts={string.Join(",", validationPromptArtifacts.Select(artifact => artifact.Label))}");
            var decisionContextDirectory = Path.Combine(CreateTempDirectory(), "decision-session");
            var changedFilesContext = GenerateLines(input.ChangedFilesContext);
            var validationContext = GenerateLines(input.ValidationContext);
            var patternContext = GenerateLines(input.PatternContext);
            var issueContext = GenerateLines(input.IssueContext);
            var evidenceAssessmentContext = GenerateLines(input.EvidenceAssessmentContext);
            var changedFilesTail = LastGeneratedLine(input.ChangedFilesContext);
            var validationContextTail = LastGeneratedLine(input.ValidationContext);
            var patternContextTail = LastGeneratedLine(input.PatternContext);
            var issueContextTail = LastGeneratedLine(input.IssueContext);
            var evidenceAssessmentContextTail = LastGeneratedLine(input.EvidenceAssessmentContext);
            var decisionPromptArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var decisionPrompt = TransformDecisionAgent.BuildExecutionDecisionPrompt(
                validationTarget,
                new TransformDecisionAgent.ExecutionDecisionPackage {
                    ChangedFiles = input.ChangedFilesContext.Count,
                    FailedValidationCount = input.FailedValidationCount,
                    FullTransformContext = changedFilesContext,
                    FullValidationContext = validationContext,
                    FullPatternEvidenceContext = patternContext,
                    PatternEvidenceContextCount = input.PatternContext.Count,
                    FullIssueEvidenceContext = issueContext,
                    IssueEvidenceContextCount = input.IssueContext.Count,
                    FullEvidenceAssessmentContext = evidenceAssessmentContext,
                    EvidenceAssessmentContextCount = input.EvidenceAssessmentContext.Count,
                    DecisionEnvelope = new TransformDecisionAgent.ExecutionDecisionEnvelope {
                        AllowedDecisions = [.. input.AllowedDecisions.Select(ParseDecision)],
                        PassLimit = input.PassLimit,
                        NoProgressLimit = input.NoProgressLimit
                    }
                },
                decisionContextDirectory,
                decisionPromptArtifacts);
            var decisionSpills = Directory.GetFiles(Path.Combine(decisionContextDirectory, "decision-context"), "*.md")
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            results.AppendLine($"DecisionPromptHasChangedFilesReference={decisionPrompt.Contains("FullChangedFilesContext", StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasValidationReference={decisionPrompt.Contains("FullValidationContext", StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasPatternReference={decisionPrompt.Contains("FullPatternEvidenceContext", StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasIssueReference={decisionPrompt.Contains("FullIssueEvidenceContext", StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasEvidenceAssessmentReference={decisionPrompt.Contains("FullEvidenceAssessmentContext", StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptReferencesAreAbsolute={decisionSpills.All(path => decisionPrompt.Contains(path, StringComparison.Ordinal))}");
            results.AppendLine($"DecisionPromptHasLastChangedFile={decisionPrompt.Contains(changedFilesTail, StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasLastValidation={decisionPrompt.Contains(validationContextTail, StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasLastPattern={decisionPrompt.Contains(patternContextTail, StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasLastIssue={decisionPrompt.Contains(issueContextTail, StringComparison.Ordinal)}");
            results.AppendLine($"DecisionPromptHasLastEvidenceAssessment={decisionPrompt.Contains(evidenceAssessmentContextTail, StringComparison.Ordinal)}");
            results.AppendLine($"DecisionSpillFiles={decisionSpills.Count}");
            results.AppendLine(
                $"DecisionPromptArtifacts={string.Join(",", decisionPromptArtifacts.Select(artifact => artifact.Label))}");
            results.AppendLine($"DecisionSpillHasLastChangedFile={decisionSpills.Any(path => File.ReadAllText(path).Contains(changedFilesTail, StringComparison.Ordinal))}");
            results.AppendLine($"DecisionSpillHasLastValidation={decisionSpills.Any(path => File.ReadAllText(path).Contains(validationContextTail, StringComparison.Ordinal))}");
            results.AppendLine($"DecisionSpillHasLastPattern={decisionSpills.Any(path => File.ReadAllText(path).Contains(patternContextTail, StringComparison.Ordinal))}");
            results.AppendLine($"DecisionSpillHasLastIssue={decisionSpills.Any(path => File.ReadAllText(path).Contains(issueContextTail, StringComparison.Ordinal))}");
            results.AppendLine($"DecisionSpillHasLastEvidenceAssessment={decisionSpills.Any(path => File.ReadAllText(path).Contains(evidenceAssessmentContextTail, StringComparison.Ordinal))}");
            var executionTransformFixture = CreateExecutionFixture();
            var executionTransform = executionTransformFixture.Transform;
            var executionContract = executionTransform.LoadTransformContract();
            executionTransform.SaveTransformContract(executionContract with {
                Scope = testCase.DeserializeInput<TransformContractScope>("issue scope")
            });
            var executionTarget = executionTransform.GetFirstTarget();
            executionTransform.SaveTransformPatterns([.. Enumerable.Range(0, input.ExecutionPatternCount).Select(i =>
                RegexPattern(
                    string.Format(input.PatternIdTemplate, i),
                    string.Format(input.PatternTitleTemplate, i),
                    string.Format(input.PatternDescriptionTemplate, i),
                    input.PatternFindExample,
                    input.PatternEnsureExample,
                    input.PatternRegex))]);
            var executionPadding = new string(input.ExecutionPaddingCharacter, input.ExecutionPaddingLength);
            var executionSnapshot = new TargetExecutionSnapshot {
                TargetId = executionTarget.Id,
                PatternInstances = CreatePromptPatternInstances(input),
                ValidationResults = [.. Enumerable.Range(0, input.ExecutionValidationCount).Select(i => new TransformValidationResult {
                    ValidationId = string.Format(input.ValidationIdTemplate, i),
                    Name = string.Format(input.ValidationNameTemplate, i),
                    Command = string.Format(input.ValidationCommandTemplate, i),
                    Passed = input.ExecutionValidationPassed,
                    ExitCode = input.ExecutionValidationExitCode,
                    Output = $"{string.Format(input.ValidationOutputTemplate, i)} {executionPadding}"
                })],
                IssueEvidenceCapture = new TransformIssueEvidenceCapture {
                    CaptureId = input.ExecutionIssueCaptureId,
                    TargetId = executionTarget.Id,
                    Rows = [.. Enumerable.Range(0, input.ExecutionIssueCount).Select(i => new TransformIssueEvidenceRow {
                        Ordinal = i,
                        TargetId = executionTarget.Id,
                        IssueRowOrdinal = i,
                        IssueId = string.Format(input.IssueIdTemplate, i),
                        FilePath = string.Format(input.IssueFileTemplate, i),
                        StartLine = i + 1,
                        Code = string.Format(input.IssueCodeTemplate, i),
                        Message = $"{string.Format(input.IssueMessageTemplate, i)} {executionPadding}",
                        Status = input.IssueStatus,
                        EvidenceKind = input.IssueEvidenceKind,
                        Certainty = input.IssueCertainty,
                        Reason = string.Format(input.IssueReasonTemplate, i)
                    })]
                }
            };
            var initialContextPrompt = TransformPromptSupport.BuildTargetTaskPrompt(
                executionTarget,
                Path.Combine(CreateTempDirectory(), "initial-context-session"),
                executionSnapshot,
                initialContextKinds: [TransformIterationContextKinds.IssueFindings],
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: input.InitialPass));
            var executionContextDirectory = Path.Combine(CreateTempDirectory(), "execution-session");
            var executionPrompt = TransformPromptSupport.BuildTargetTaskPrompt(
                executionTarget,
                executionContextDirectory,
                executionSnapshot,
                initialContextKinds: [TransformIterationContextKinds.IssueFindings],
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: input.ExecutionPass,
                    Focus: input.Focus));
            executionTransform.SaveTransformContract(executionContract with {
                Scope = testCase.DeserializeInput<TransformContractScope>("search scope")
            });
            var searchAuthorityPrompt = TransformPromptSupport.BuildTargetTaskPrompt(
                executionTarget,
                CreateTempDirectory(),
                executionSnapshot,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: input.SearchPass,
                    Focus: input.Focus));
            var executionSpills = Directory.GetFiles(Path.Combine(executionContextDirectory, "execution-context"), "*.md")
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var remainingIssueSpill = executionSpills.Single(path =>
                Path.GetFileName(path).StartsWith("remaining-issue-work-", StringComparison.OrdinalIgnoreCase));
            var firstIssueMessage = string.Format(input.IssueMessageTemplate, 0);
            var lastIssueMessage = string.Format(input.IssueMessageTemplate, input.ExecutionIssueCount - 1);
            var lastPatternId = string.Format(input.PatternIdTemplate, input.ExecutionPatternCount - 1);
            var lastPatternLocation = $"{input.PatternLineGroups[^1][^1]}:1-{input.PatternLineGroups[^1][^1]}:2";
            var lastValidationOutput = string.Format(
                input.ValidationOutputTemplate,
                input.ExecutionValidationCount - 1);
            results.AppendLine($"InitialContextHasIssue={initialContextPrompt.Contains("## Issue findings", StringComparison.Ordinal)}");
            results.AppendLine($"InitialContextOmitsPatterns={!initialContextPrompt.Contains("## Pattern findings", StringComparison.Ordinal)}");
            results.AppendLine($"InitialContextOmitsValidations={!initialContextPrompt.Contains("## Validation results", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasPatternReference={executionPrompt.Contains("Read the complete pattern findings", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasValidationReference={executionPrompt.Contains("Read the complete validation results", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasIssueReference={executionPrompt.Contains("Read the complete issue findings", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasRemainingIssueWork={executionPrompt.Contains("## Remaining issue work", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasRemainingIssueReference={executionPrompt.Contains("Read the complete remaining issue work", StringComparison.Ordinal)}");
            results.AppendLine($"RemainingIssueSpillHasFirstIssue={File.ReadAllText(remainingIssueSpill).Contains(firstIssueMessage, StringComparison.Ordinal)}");
            results.AppendLine($"RemainingIssueSpillHasLastIssue={File.ReadAllText(remainingIssueSpill).Contains(lastIssueMessage, StringComparison.Ordinal)}");
            results.AppendLine($"SearchAuthorityPromptOmitsRemainingIssueWork={!searchAuthorityPrompt.Contains("## Remaining issue work", StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptReferencesAreAbsolute={executionSpills.All(path => executionPrompt.Contains(path, StringComparison.Ordinal))}");
            results.AppendLine($"ExecutionPromptHasLastPattern={executionPrompt.Contains(lastPatternId, StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasLastPatternLocation={executionPrompt.Contains(lastPatternLocation, StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasLastValidation={executionPrompt.Contains(lastValidationOutput, StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionPromptHasLastIssue={executionPrompt.Contains(lastIssueMessage, StringComparison.Ordinal)}");
            results.AppendLine($"ExecutionSpillFiles={executionSpills.Count}");
            results.AppendLine($"ExecutionSpillHasLastPattern={executionSpills.Any(path => File.ReadAllText(path).Contains(lastPatternId, StringComparison.Ordinal))}");
            results.AppendLine($"ExecutionSpillHasLastPatternLocation={executionSpills.Any(path => File.ReadAllText(path).Contains(lastPatternLocation, StringComparison.Ordinal))}");
            results.AppendLine($"ExecutionSpillHasLastValidation={executionSpills.Any(path => File.ReadAllText(path).Contains(lastValidationOutput, StringComparison.Ordinal))}");
            results.AppendLine($"ExecutionSpillHasLastIssue={executionSpills.Any(path => File.ReadAllText(path).Contains(lastIssueMessage, StringComparison.Ordinal))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the decision governance event lifecycle emitted around decision proposals.
        /// </summary>
        private string ExecuteTransformDecisionGovernanceEvents(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<GovernanceInput>("decision script");
            var fixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var transform = fixture.Transform;
            var target = transform.GetTarget(input.TargetId);
            var sink = new TransformEventSink(transform);
            MaterializeCurrentPatternInstances(
                target,
                DeserializeAuthoredFileEvidenceCapture(testCase, "pattern instances"),
                testCase.RequireInput("diff current").Text);
            var package = TransformDecisionAgent.BuildExecutionDecisionPackage(target, patternScope: input.PatternScope);
            TransformService.EmitDecisionStarted(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                patternScope: input.PatternScope);
            TransformService.EmitDecisionEvidence(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                decisionPackage: package);
            TransformService.EmitDecisionKind(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                decision: ParseDecision(input.Decision.Decision),
                reason: input.Decision.Reason,
                tags: input.Decision.Tags);
            var results = new StringBuilder();
            AppendDecisionEventSummary(results, transform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests deterministic decision envelope decisions and constraints.
        /// </summary>
        private string ExecuteTransformDecisionKindEnvelopeGuard(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<DecisionEnvelopeInput>("decision script");
            var cleanProposal = CreateDecisionProposal(input.CleanProposal);
            var failedProposal = CreateDecisionProposal(input.FailedProposal);
            var retryProposal = CreateDecisionProposal(input.RetryProposal);
            var results = new StringBuilder();
            var doneTransformFixture = CreateExecutionFixture();
            var doneTransform = doneTransformFixture.Transform;
            var doneFile = doneTransformFixture.File("file1.cs");
            var doneTarget = doneTransform.GetFirstTarget();
            SeedCompletedExecutionState(doneTarget, doneFile);
            var donePackage = TransformDecisionAgent.BuildExecutionDecisionPackage(doneTarget);
            AppendDecisionEnvelopeSummary(results, "Clean", donePackage.DecisionEnvelope);
            var deterministicDone = TransformService.CreateSingletonDecisionProposal(donePackage.DecisionEnvelope);
            results.AppendLine(
                $"CleanSingleton: {deterministicDone.Decision}, Reason={deterministicDone.Reason}, Tags={FormatTags(deterministicDone.Tags)}");
            var unverifiedIssuePackage = donePackage with {
                IssueEvidenceUnverifiedCount = input.UnverifiedIssueEvidenceCount
            };
            unverifiedIssuePackage = unverifiedIssuePackage with {
                DecisionEnvelope = TransformDecisionAgent.BuildExecutionDecisionEnvelope(unverifiedIssuePackage)
            };
            AppendDecisionEnvelopeSummary(results, "UnverifiedIssueEvidence", unverifiedIssuePackage.DecisionEnvelope);
            var unsafeResume = TransformService.AcceptExecutionDecision(
                donePackage,
                cleanProposal);
            AppendAcceptedDecisionSummary(results, "CleanUnsafeResume", unsafeResume);
            var failedTransformFixture = CreateExecutionFixture();
            var failedTransform = failedTransformFixture.Transform;
            var failedFile = failedTransformFixture.File("file1.cs");
            var failedTarget = failedTransform.GetFirstTarget();
            SeedFailedValidationExecutionState(failedTarget, failedFile);
            var failedPackage = TransformDecisionAgent.BuildExecutionDecisionPackage(failedTarget);
            AppendDecisionEnvelopeSummary(results, "FailedValidation", failedPackage.DecisionEnvelope);
            var unsafeDone = TransformService.AcceptExecutionDecision(
                failedPackage,
                failedProposal);
            AppendAcceptedDecisionSummary(results, "FailedValidationUnsafeDone", unsafeDone);
            var exhaustedEnvelope = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                failedPackage,
                new TargetExecutionState {
                    DecisionProgressSignature = failedPackage.DecisionEnvelope.ProgressSignature,
                    NoProgressPassCount = input.ExhaustedPriorNoProgressCount
                });
            var exhaustedPackage = failedPackage with {
                DecisionEnvelope = exhaustedEnvelope
            };
            AppendDecisionEnvelopeSummary(results, "NoProgressExhausted", exhaustedPackage.DecisionEnvelope);
            var customLimitEnvelope = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                failedPackage,
                new TargetExecutionState {
                    DecisionProgressSignature = failedPackage.DecisionEnvelope.ProgressSignature,
                    NoProgressPassCount = input.CustomPriorNoProgressCount
                },
                TransformDecisionAgent.ExecutionDecisionOptions.Resolve(
                    noProgressLimit: input.CustomNoProgressLimit,
                    passLimit: input.CustomPassLimit));
            AppendDecisionEnvelopeSummary(results, "CustomLimitsStillRetryable", customLimitEnvelope);
            var passLimitEnvelope = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                failedPackage with {
                    IterationPassCount = input.CustomPassLimit
                },
                new TargetExecutionState(),
                TransformDecisionAgent.ExecutionDecisionOptions.Resolve(
                    noProgressLimit: input.CustomNoProgressLimit,
                    passLimit: input.CustomPassLimit));
            var passLimitPackage = failedPackage with {
                DecisionEnvelope = passLimitEnvelope
            };
            AppendDecisionEnvelopeSummary(results, "PassLimitReached", passLimitEnvelope);
            var unsafePassResume = TransformService.AcceptExecutionDecision(
                passLimitPackage,
                retryProposal);
            AppendAcceptedDecisionSummary(results, "PassLimitUnsafeResume", unsafePassResume);
            var unsafeExhaustedResume = TransformService.AcceptExecutionDecision(
                exhaustedPackage,
                retryProposal);
            AppendAcceptedDecisionSummary(results, "NoProgressUnsafeResume", unsafeExhaustedResume);
            var sink = new TransformEventSink(failedTransform);
            TransformService.EmitDecisionEvaluated(
                sink,
                failedTarget,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: exhaustedPackage.CompletedPassCount,
                envelope: exhaustedPackage.DecisionEnvelope);
            TransformService.EmitDecisionProposed(
                sink,
                failedTarget,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: exhaustedPackage.CompletedPassCount,
                proposedDecision: retryProposal,
                envelope: exhaustedPackage.DecisionEnvelope);
            TransformService.EmitDecisionConstrained(
                sink,
                failedTarget,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: exhaustedPackage.CompletedPassCount,
                proposedDecision: retryProposal,
                acceptedDecision: unsafeExhaustedResume,
                envelope: exhaustedPackage.DecisionEnvelope);
            AppendDecisionEventSummary(results, failedTransform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests semantic blocker progress tracking across volatile decision evidence.
        /// </summary>
        private string ExecuteTransformSemanticNoProgressBlockers(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<SemanticProgressInput>("progress script");
            var retryProposal = CreateDecisionProposal(input.RetryProposal);
            var results = new StringBuilder();
            var options = TransformDecisionAgent.ExecutionDecisionOptions.Resolve(
                noProgressLimit: input.NoProgressLimit,
                passLimit: input.PassLimit);
            var existingInstance = ProgressBlocker(
                input.ExistingBlocker.Key,
                input.ExistingBlocker.ReasonCode,
                input.ExistingBlocker.IssueTag,
                score: input.ExistingBlocker.InitialScore);
            var first = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(input.Steps[0].ChangedFiles, input.Steps[0].EvidenceInputHash, existingInstance),
                new TargetExecutionState(),
                options);
            AppendDecisionEnvelopeSummary(results, "InitialBlocker", first);
            var sameEvidenceChurn = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(
                    changedFiles: input.Steps[1].ChangedFiles,
                    evidenceInputHash: input.Steps[1].EvidenceInputHash,
                    existingInstance with {
                        Score = input.Steps[1].Score
                    }),
                StateFromEnvelope(first),
                options);
            AppendDecisionEnvelopeSummary(results, "SameBlockerWorseScoreEvidenceChurn", sameEvidenceChurn);
            var improved = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(
                    changedFiles: input.Steps[2].ChangedFiles,
                    evidenceInputHash: input.Steps[2].EvidenceInputHash,
                    existingInstance with {
                        Score = input.Steps[2].Score
                    }),
                StateFromEnvelope(sameEvidenceChurn),
                options);
            AppendDecisionEnvelopeSummary(results, "ScoreImproved", improved);
            var newInstance = ProgressBlocker(
                input.NewBlocker.Key,
                input.NewBlocker.ReasonCode,
                input.NewBlocker.IssueTag,
                score: input.NewBlocker.InitialScore);
            var newBlockerAppeared = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(
                    changedFiles: input.Steps[3].ChangedFiles,
                    evidenceInputHash: input.Steps[3].EvidenceInputHash,
                    existingInstance with {
                        Score = input.Steps[3].Score
                    },
                    newInstance),
                StateFromEnvelope(improved),
                options);
            AppendDecisionEnvelopeSummary(results, "PersistingBlockerWithNewBlocker", newBlockerAppeared);
            var newBlockerDisappeared = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(
                    changedFiles: input.Steps[4].ChangedFiles,
                    evidenceInputHash: input.Steps[4].EvidenceInputHash,
                    existingInstance with {
                        Score = input.Steps[4].Score
                    }),
                StateFromEnvelope(newBlockerAppeared),
                options);
            AppendDecisionEnvelopeSummary(results, "PersistingBlockerAfterChurn", newBlockerDisappeared);
            var staleExhausted = TransformDecisionAgent.BuildExecutionDecisionEnvelope(
                ProgressPackage(
                    changedFiles: input.Steps[5].ChangedFiles,
                    evidenceInputHash: input.Steps[5].EvidenceInputHash,
                    existingInstance with {
                        Score = input.Steps[5].Score
                    }),
                StateFromEnvelope(newBlockerDisappeared),
                options);
            AppendDecisionEnvelopeSummary(results, "StaleBlockerExhausted", staleExhausted);
            var stalePackage = ProgressPackage(
                changedFiles: input.Steps[5].ChangedFiles,
                evidenceInputHash: input.Steps[5].EvidenceInputHash,
                existingInstance with {
                    Score = input.Steps[5].Score
                }) with {
                DecisionEnvelope = staleExhausted
            };
            var unsafeResume = TransformService.AcceptExecutionDecision(
                stalePackage,
                retryProposal);
            AppendAcceptedDecisionSummary(results, "StaleBlockerUnsafeResume", unsafeResume);
            var eventTransformFixture = CreateExecutionFixture();
            var eventTransform = eventTransformFixture.Transform;
            var eventTarget = eventTransform.GetFirstTarget();
            var sink = new TransformEventSink(eventTransform);
            TransformService.EmitDecisionEvaluated(
                sink,
                eventTarget,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: stalePackage.CompletedPassCount,
                envelope: staleExhausted);
            TransformService.EmitDecisionConstrained(
                sink,
                eventTarget,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: stalePackage.CompletedPassCount,
                proposedDecision: retryProposal,
                acceptedDecision: unsafeResume,
                envelope: staleExhausted);
            AppendDecisionEventSummary(results, eventTransform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the decision failure event emitted when proposal evaluation fails before a decision.
        /// </summary>
        private string ExecuteTransformDecisionFailureGovernanceEvents(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<FailureGovernanceInput>("decision script");
            var fixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var transform = fixture.Transform;
            var target = transform.GetTarget(input.TargetId);
            var sink = new TransformEventSink(transform);
            MaterializeCurrentPatternInstances(
                target,
                DeserializeAuthoredFileEvidenceCapture(testCase, "pattern instances"),
                testCase.RequireInput("diff current").Text);
            var package = TransformDecisionAgent.BuildExecutionDecisionPackage(target, patternScope: input.PatternScope);
            TransformService.EmitDecisionStarted(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                patternScope: input.PatternScope);
            TransformService.EmitDecisionEvidence(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                decisionPackage: package);
            TransformService.EmitDecisionFailed(
                sink,
                target,
                queueItemId: input.QueueItemId,
                attempt: input.Attempt,
                pass: package.CompletedPassCount,
                stage: input.Stage,
                exception: new InvalidOperationException(input.ExceptionMessage));
            var results = new StringBuilder();
            AppendDecisionEventSummary(results, transform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that decision packaging can include pattern instances without recursively acquiring target locks.
        /// </summary>
        private string ExecuteTransformExecutionDecisionPackagePatternInstanceLocking(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<PatternInstanceLockingInput>("execution state");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var file1 = fixture.File("file1.cs");
            transform.Status = TransformLifecycleStatus.Ready;
            transform.Name = input.TransformName;
            var authoredPatterns = testCase.DeserializeInput<List<ChangePattern>>("pattern catalog");
            transform.SaveTransformPatterns(authoredPatterns);
            var target = transform.GetFirstTarget();
            var beforeSource = testCase.RequireInput("source before").Text;
            var afterSource = testCase.RequireInput("source after").Text;
            File.WriteAllText(file1, $"{beforeSource}\n");
            File.WriteAllText(file1, $"{afterSource}\n");
            var materializedInstances = MaterializeCurrentPatternInstances(
                target,
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                testCase.RequireInput("diff current").Text,
                input.ObservedAt,
                input.PassSummary);
            RecordTargetPass(
                target,
                input.ObservedAt,
                hadChanges: false,
                passSummary: input.PassSummary,
                hadValidation: true,
                validationResults: [
                    input.Validation
                ]);
            TransformDecisionAgent.ExecutionDecisionPackage package = null;
            var exception = TestUtils.CaptureExceptionInAction(() =>
                package = TransformDecisionAgent.BuildExecutionDecisionPackage(target));
            var results = new StringBuilder();
            results.AppendLine(exception);
            results.AppendLine($"MaterializedInstances: {materializedInstances.Count}");
            results.AppendLine($"ChangedFiles: {package?.ChangedFiles}");
            results.AppendLine($"FailedValidations: {package?.FailedValidationCount}");
            var patternInstanceLines = package?.FullPatternEvidenceContext?.Split('\n') ?? [];
            results.AppendLine($"PatternInstanceContextLines: {patternInstanceLines.Length}");
            results.AppendLine($"PatternResolvedCount: {package?.PatternResolvedCount}");
            results.AppendLine($"PatternUnresolvedCount: {package?.PatternUnresolvedCount}");
            results.AppendLine($"PatternUnverifiedCount: {package?.PatternUnverifiedCount}");
            foreach (var line in patternInstanceLines) {
                results.AppendLine($"  {line.Replace(transform.Id, "<transform-id>", StringComparison.OrdinalIgnoreCase)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends decision governance events as stable digest text.
        /// </summary>
        private static void AppendDecisionEventSummary(StringBuilder results, Transform transform)
        {
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Decision.Prefix, StringComparison.Ordinal))
                .ToList();
            results.AppendLine($"DecisionEvents={events.Count}");
            foreach (var evt in events) {
                results.AppendLine(
                    $"{evt.Kind}: Category={evt.Category}, Severity={evt.Severity}, Status={evt.Status}, " +
                    $"Decision={evt.Decision ?? "none"}, Target={evt.TargetId ?? "none"}, Item={evt.QueueItemId ?? "none"}, " +
                    $"Attempt={evt.QueueAttempt?.ToString() ?? "none"}, Pass={evt.Pass?.ToString() ?? "none"}, " +
                    $"Summary={evt.Summary ?? "none"}, Reason={evt.Reason ?? "none"}");
                results.AppendLine($"  Attributes={FormatDecisionEventAttributes(evt.AttributesJson)}");
            }
        }

        /// <summary>
        /// Formats decision event attributes for stable digest comparison.
        /// </summary>
        private static string FormatDecisionEventAttributes(string attributesJson)
        {
            if (string.IsNullOrWhiteSpace(attributesJson)) {
                return "null";
            }
            using var document = JsonDocument.Parse(attributesJson);
            var root = document.RootElement;
            var parts = new List<string>();
            AppendStringAttribute(parts, root, "patternScope");
            AppendNumberAttribute(parts, root, "completedPassCount");
            AppendNumberAttribute(parts, root, "changedFiles");
            AppendNumberAttribute(parts, root, "failedValidationCount");
            AppendNumberAttribute(parts, root, "requiredValidationCount");
            AppendNumberAttribute(parts, root, "currentValidationCount");
            AppendBooleanAttribute(parts, root, "isValidationStale");
            AppendNumberAttribute(parts, root, "patternResolvedCount");
            AppendNumberAttribute(parts, root, "patternUnresolvedCount");
            AppendNumberAttribute(parts, root, "patternUnverifiedCount");
            AppendArrayAttribute(parts, root, "allowedDecisions");
            AppendNumberAttribute(parts, root, "hardBlockerCount");
            AppendNumberAttribute(parts, root, "retryableReasonCount");
            AppendNumberAttribute(parts, root, "nonRetryableReasonCount");
            AppendStringPresenceAttribute(parts, root, "semanticProgressSignature");
            AppendNumberAttribute(parts, root, "noProgressCount");
            AppendNumberAttribute(parts, root, "noProgressLimit");
            AppendNumberAttribute(parts, root, "staleBlockerCount");
            AppendNumberAttribute(parts, root, "maxStaleBlockerCount");
            AppendNumberAttribute(parts, root, "staleBlockerLimit");
            AppendProgressBlockerArrayAttribute(parts, root, "progressBlockers");
            AppendProgressBlockerArrayAttribute(parts, root, "staleBlockers");
            AppendNumberAttribute(parts, root, "iterationPassCount");
            AppendNumberAttribute(parts, root, "passLimit");
            AppendStringAttribute(parts, root, "proposedDecision");
            AppendStringAttribute(parts, root, "acceptedDecision");
            AppendArrayAttribute(parts, root, "suggestedTags");
            AppendNumberAttribute(parts, root, "decisionTagCount");
            AppendStringAttribute(parts, root, "stage");
            AppendStringAttribute(parts, root, "exceptionType");
            if (root.TryGetProperty("tags", out var tags) && tags.ValueKind is JsonValueKind.Array) {
                parts.Add($"tags=[{string.Join(",", tags.EnumerateArray().Select(tag => tag.GetString()))}]");
            }
            return parts.Count == 0 ? "empty" : string.Join(", ", parts);
        }

        /// <summary>
        /// Appends a stable decision envelope summary.
        /// </summary>
        private static void AppendDecisionEnvelopeSummary(
            StringBuilder results,
            string label,
            TransformDecisionAgent.ExecutionDecisionEnvelope envelope)
        {
            results.AppendLine($"{label}:");
            results.AppendLine($"  Allowed: {string.Join(",", envelope.AllowedDecisions)}");
            results.AppendLine($"  ProgressSignature: {(string.IsNullOrWhiteSpace(envelope.ProgressSignature) ? "none" : "set")}");
            results.AppendLine($"  NoProgress: {envelope.NoProgressCount}/{envelope.NoProgressLimit}");
            results.AppendLine($"  StaleBlockers: {envelope.StaleProgressBlockers.Count}/{envelope.StaleBlockerLimit}");
            results.AppendLine($"  MaxStaleBlockerCount: {envelope.MaxStaleBlockerCount}");
            results.AppendLine($"  RunPasses: {envelope.IterationPassCount}/{envelope.PassLimit}");
            results.AppendLine($"  ProgressBlockers: {FormatProgressBlockers(envelope.ProgressBlockers)}");
            results.AppendLine($"  ExhaustedBlockers: {FormatProgressBlockers(envelope.StaleProgressBlockers)}");
            results.AppendLine($"  Tags: {FormatTags(envelope.SuggestedIssueTags)}");
            results.AppendLine($"  HardBlockers: {FormatReasons(envelope.HardBlockers)}");
            results.AppendLine($"  Retryable: {FormatReasons(envelope.RetryableReasons)}");
            results.AppendLine($"  NonRetryable: {FormatReasons(envelope.NonRetryableReasons)}");
        }

        /// <summary>
        /// Appends a stable accepted decision summary.
        /// </summary>
        private static void AppendAcceptedDecisionSummary(
            StringBuilder results,
            string label,
            TransformDecisionAgent.ExecutionDecisionResult decision)
        {
            results.AppendLine($"{label}:");
            results.AppendLine($"  Decision: {decision.Decision}");
            results.AppendLine($"  Reason: {decision.Reason}");
            results.AppendLine($"  Tags: {FormatTags(decision.Tags)}");
        }

        /// <summary>
        /// Formats deterministic decision reasons for digest comparison.
        /// </summary>
        private static string FormatReasons(IReadOnlyList<TransformDecisionAgent.ExecutionDecisionReason> reasons) =>
            reasons is null || reasons.Count == 0
                ? "none"
                : string.Join(" | ", reasons.Select(reason => $"{reason.Code}:{reason.IssueTag}"));

        /// <summary>
        /// Formats progress blockers for stable digest comparison.
        /// </summary>
        private static string FormatProgressBlockers(IReadOnlyList<TargetDecisionProgressBlocker> blockers) =>
            blockers is null || blockers.Count == 0
                ? "none"
                : string.Join(" | ", blockers
                    .OrderBy(blocker => blocker.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(blocker => $"{blocker.Key}:score={blocker.Score}:stale={blocker.StaleCount}"));

        /// <summary>
        /// Formats tags for digest comparison.
        /// </summary>
        private static string FormatTags(IReadOnlyList<string> tags) =>
            tags is null || tags.Count == 0 ? "none" : string.Join(",", tags);

        /// <summary>
        /// Generates deterministic workload lines from authored metadata.
        /// </summary>
        /// <param name="input">The line generation settings.</param>
        /// <returns>The generated lines.</returns>
        private static string GenerateLines(GeneratedLinesInput input)
        {
            var padding = new string(input.PaddingCharacter, input.PaddingLength);
            return string.Join("\n", Enumerable.Range(0, input.Count)
                .Select(index => string.Format(input.Template, index, padding)));
        }

        /// <summary>
        /// Generates the final deterministic workload line.
        /// </summary>
        /// <param name="input">The line generation settings.</param>
        /// <returns>The final generated line.</returns>
        private static string LastGeneratedLine(GeneratedLinesInput input)
        {
            var padding = new string(input.PaddingCharacter, input.PaddingLength);
            return string.Format(input.Template, input.Count - 1, padding);
        }

        /// <summary>
        /// Parses an authored execution decision.
        /// </summary>
        /// <param name="value">The authored decision name.</param>
        /// <returns>The execution decision kind.</returns>
        private static ExecutionDecisionKind ParseDecision(string value) =>
            Enum.Parse<ExecutionDecisionKind>(value, ignoreCase: true);

        /// <summary>
        /// Creates a production decision proposal from authored input.
        /// </summary>
        /// <param name="input">The authored decision.</param>
        /// <returns>The production decision proposal.</returns>
        private static TransformDecisionAgent.ExecutionDecisionProposal CreateDecisionProposal(
            DecisionInput input) =>
            new() {
                Decision = ParseDecision(input.Decision),
                Reason = input.Reason,
                Tags = input.Tags
            };

        /// <summary>
        /// Authored decision-kind labels, timing, and fault details.
        /// </summary>
        private sealed record DecisionKindsInput
        {
            /// <summary>
            /// Gets the pending-validation label.
            /// </summary>
            public string ValidationNextLabel { get; init; }
            /// <summary>
            /// Gets the failed-validation label.
            /// </summary>
            public string ValidationFailedLabel { get; init; }
            /// <summary>
            /// Gets the blocked-decision label.
            /// </summary>
            public string BlockedLabel { get; init; }
            /// <summary>
            /// Gets the resume-decision label.
            /// </summary>
            public string ResumeLabel { get; init; }
            /// <summary>
            /// Gets the failed-decision label.
            /// </summary>
            public string FailedLabel { get; init; }
            /// <summary>
            /// Gets the completed-decision label.
            /// </summary>
            public string DoneLabel { get; init; }
            /// <summary>
            /// Gets the failed task start time.
            /// </summary>
            public DateTime FailedStartedAt { get; init; }
            /// <summary>
            /// Gets the failed task completion time.
            /// </summary>
            public DateTime FailedCompletedAt { get; init; }
            /// <summary>
            /// Gets the authored fault decision.
            /// </summary>
            public DecisionInput FailedDecision { get; init; }
        }

        /// <summary>
        /// Authored execution decision content.
        /// </summary>
        private sealed record DecisionInput
        {
            /// <summary>
            /// Gets the decision name.
            /// </summary>
            public string Decision { get; init; }
            /// <summary>
            /// Gets the decision reason.
            /// </summary>
            public string Reason { get; init; }
            /// <summary>
            /// Gets the decision tags.
            /// </summary>
            public List<string> Tags { get; init; } = [];
        }

        /// <summary>
        /// Authored large prompt workload and execution context settings.
        /// </summary>
        private sealed record PromptWorkloadInput
        {
            /// <summary>
            /// Gets the observation time.
            /// </summary>
            public DateTime ObservedAt { get; init; }
            /// <summary>
            /// Gets the validation pass summary.
            /// </summary>
            public string ValidationPassSummary { get; init; }
            /// <summary>
            /// Gets the execution focus.
            /// </summary>
            public string Focus { get; init; }
            /// <summary>
            /// Gets whether the prompt validation passed.
            /// </summary>
            public bool ValidationPassed { get; init; }
            /// <summary>
            /// Gets the prompt validation exit code.
            /// </summary>
            public int ValidationExitCode { get; init; }
            /// <summary>
            /// Gets the validation output generator.
            /// </summary>
            public GeneratedLinesInput ValidationOutput { get; init; }
            /// <summary>
            /// Gets the changed-files context generator.
            /// </summary>
            public GeneratedLinesInput ChangedFilesContext { get; init; }
            /// <summary>
            /// Gets the validation context generator.
            /// </summary>
            public GeneratedLinesInput ValidationContext { get; init; }
            /// <summary>
            /// Gets the pattern context generator.
            /// </summary>
            public GeneratedLinesInput PatternContext { get; init; }
            /// <summary>
            /// Gets the issue context generator.
            /// </summary>
            public GeneratedLinesInput IssueContext { get; init; }
            /// <summary>
            /// Gets the evidence assessment context generator.
            /// </summary>
            public GeneratedLinesInput EvidenceAssessmentContext { get; init; }
            /// <summary>
            /// Gets the failed validation count.
            /// </summary>
            public int FailedValidationCount { get; init; }
            /// <summary>
            /// Gets the allowed decision names.
            /// </summary>
            public List<string> AllowedDecisions { get; init; } = [];
            /// <summary>
            /// Gets the execution pass limit.
            /// </summary>
            public int PassLimit { get; init; }
            /// <summary>
            /// Gets the no-progress limit.
            /// </summary>
            public int NoProgressLimit { get; init; }
            /// <summary>
            /// Gets the generated execution pattern count.
            /// </summary>
            public int ExecutionPatternCount { get; init; }
            /// <summary>
            /// Gets the generated execution validation count.
            /// </summary>
            public int ExecutionValidationCount { get; init; }
            /// <summary>
            /// Gets the generated execution issue count.
            /// </summary>
            public int ExecutionIssueCount { get; init; }
            /// <summary>
            /// Gets the execution issue capture identifier.
            /// </summary>
            public string ExecutionIssueCaptureId { get; init; }
            /// <summary>
            /// Gets the execution padding character.
            /// </summary>
            public char ExecutionPaddingCharacter { get; init; }
            /// <summary>
            /// Gets the execution padding length.
            /// </summary>
            public int ExecutionPaddingLength { get; init; }
            /// <summary>
            /// Gets the pattern identifier template.
            /// </summary>
            public string PatternIdTemplate { get; init; }
            /// <summary>
            /// Gets the pattern title template.
            /// </summary>
            public string PatternTitleTemplate { get; init; }
            /// <summary>
            /// Gets the pattern description template.
            /// </summary>
            public string PatternDescriptionTemplate { get; init; }
            /// <summary>
            /// Gets the pattern find example.
            /// </summary>
            public string PatternFindExample { get; init; }
            /// <summary>
            /// Gets the pattern ensure example.
            /// </summary>
            public string PatternEnsureExample { get; init; }
            /// <summary>
            /// Gets the pattern regular expression.
            /// </summary>
            public string PatternRegex { get; init; }
            /// <summary>
            /// Gets the pattern form name.
            /// </summary>
            public string PatternForm { get; init; }
            /// <summary>
            /// Gets the pattern status name.
            /// </summary>
            public string PatternStatus { get; init; }
            /// <summary>
            /// Gets the pattern-instance reason.
            /// </summary>
            public string PatternReason { get; init; }
            /// <summary>
            /// Gets the pattern file template.
            /// </summary>
            public string PatternFileTemplate { get; init; }
            /// <summary>
            /// Gets the pattern evidence line groups.
            /// </summary>
            public List<List<int>> PatternLineGroups { get; init; } = [];
            /// <summary>
            /// Gets the pattern-instance identifier template.
            /// </summary>
            public string PatternInstanceIdTemplate { get; init; }
            /// <summary>
            /// Gets the pattern-occurrence identifier template.
            /// </summary>
            public string PatternOccurrenceIdTemplate { get; init; }
            /// <summary>
            /// Gets the pattern edit-key template.
            /// </summary>
            public string PatternEditKeyTemplate { get; init; }
            /// <summary>
            /// Gets the selected change-fact identifier template.
            /// </summary>
            public string PatternFactIdTemplate { get; init; }
            /// <summary>
            /// Gets the exact occurrence form role.
            /// </summary>
            public string PatternFormRole { get; init; }
            /// <summary>
            /// Gets the exact occurrence source side.
            /// </summary>
            public string PatternSide { get; init; }
            /// <summary>
            /// Gets the validation identifier template.
            /// </summary>
            public string ValidationIdTemplate { get; init; }
            /// <summary>
            /// Gets the validation name template.
            /// </summary>
            public string ValidationNameTemplate { get; init; }
            /// <summary>
            /// Gets the validation command template.
            /// </summary>
            public string ValidationCommandTemplate { get; init; }
            /// <summary>
            /// Gets the validation output template.
            /// </summary>
            public string ValidationOutputTemplate { get; init; }
            /// <summary>
            /// Gets whether generated execution validations pass.
            /// </summary>
            public bool ExecutionValidationPassed { get; init; }
            /// <summary>
            /// Gets the generated execution validation exit code.
            /// </summary>
            public int ExecutionValidationExitCode { get; init; }
            /// <summary>
            /// Gets the issue identifier template.
            /// </summary>
            public string IssueIdTemplate { get; init; }
            /// <summary>
            /// Gets the issue file template.
            /// </summary>
            public string IssueFileTemplate { get; init; }
            /// <summary>
            /// Gets the issue code template.
            /// </summary>
            public string IssueCodeTemplate { get; init; }
            /// <summary>
            /// Gets the issue message template.
            /// </summary>
            public string IssueMessageTemplate { get; init; }
            /// <summary>
            /// Gets the issue reason template.
            /// </summary>
            public string IssueReasonTemplate { get; init; }
            /// <summary>
            /// Gets the issue status name.
            /// </summary>
            public string IssueStatus { get; init; }
            /// <summary>
            /// Gets the issue evidence kind.
            /// </summary>
            public string IssueEvidenceKind { get; init; }
            /// <summary>
            /// Gets the issue certainty name.
            /// </summary>
            public string IssueCertainty { get; init; }
            /// <summary>
            /// Gets the initial pass ordinal.
            /// </summary>
            public int InitialPass { get; init; }
            /// <summary>
            /// Gets the execution pass ordinal.
            /// </summary>
            public int ExecutionPass { get; init; }
            /// <summary>
            /// Gets the search pass ordinal.
            /// </summary>
            public int SearchPass { get; init; }
        }

        /// <summary>
        /// Authored deterministic line generation settings.
        /// </summary>
        private sealed record GeneratedLinesInput
        {
            /// <summary>
            /// Gets the line count.
            /// </summary>
            public int Count { get; init; }
            /// <summary>
            /// Gets the composite format template.
            /// </summary>
            public string Template { get; init; }
            /// <summary>
            /// Gets the padding character.
            /// </summary>
            public char PaddingCharacter { get; init; }
            /// <summary>
            /// Gets the padding length.
            /// </summary>
            public int PaddingLength { get; init; }
        }

        /// <summary>
        /// Authored governance event context and decision.
        /// </summary>
        private sealed record GovernanceInput
        {
            /// <summary>
            /// Gets the target identifier.
            /// </summary>
            public string TargetId { get; init; }
            /// <summary>
            /// Gets the queue item identifier.
            /// </summary>
            public string QueueItemId { get; init; }
            /// <summary>
            /// Gets the queue attempt.
            /// </summary>
            public int Attempt { get; init; }
            /// <summary>
            /// Gets the pattern scope.
            /// </summary>
            public string PatternScope { get; init; }
            /// <summary>
            /// Gets the authored decision.
            /// </summary>
            public DecisionInput Decision { get; init; }
        }

        /// <summary>
        /// Authored governance failure context.
        /// </summary>
        private sealed record FailureGovernanceInput
        {
            /// <summary>
            /// Gets the target identifier.
            /// </summary>
            public string TargetId { get; init; }
            /// <summary>
            /// Gets the queue item identifier.
            /// </summary>
            public string QueueItemId { get; init; }
            /// <summary>
            /// Gets the queue attempt.
            /// </summary>
            public int Attempt { get; init; }
            /// <summary>
            /// Gets the pattern scope.
            /// </summary>
            public string PatternScope { get; init; }
            /// <summary>
            /// Gets the failing stage.
            /// </summary>
            public string Stage { get; init; }
            /// <summary>
            /// Gets the exception message.
            /// </summary>
            public string ExceptionMessage { get; init; }
        }

        /// <summary>
        /// Authored decision envelope limits and proposals.
        /// </summary>
        private sealed record DecisionEnvelopeInput
        {
            /// <summary>
            /// Gets the unverified issue evidence count.
            /// </summary>
            public int UnverifiedIssueEvidenceCount { get; init; }
            /// <summary>
            /// Gets the exhausted prior no-progress count.
            /// </summary>
            public int ExhaustedPriorNoProgressCount { get; init; }
            /// <summary>
            /// Gets the custom prior no-progress count.
            /// </summary>
            public int CustomPriorNoProgressCount { get; init; }
            /// <summary>
            /// Gets the custom no-progress limit.
            /// </summary>
            public int CustomNoProgressLimit { get; init; }
            /// <summary>
            /// Gets the custom pass limit.
            /// </summary>
            public int CustomPassLimit { get; init; }
            /// <summary>
            /// Gets the queue item identifier.
            /// </summary>
            public string QueueItemId { get; init; }
            /// <summary>
            /// Gets the queue attempt.
            /// </summary>
            public int Attempt { get; init; }
            /// <summary>
            /// Gets the clean-state proposal.
            /// </summary>
            public DecisionInput CleanProposal { get; init; }
            /// <summary>
            /// Gets the failed-state proposal.
            /// </summary>
            public DecisionInput FailedProposal { get; init; }
            /// <summary>
            /// Gets the retry proposal.
            /// </summary>
            public DecisionInput RetryProposal { get; init; }
        }

        /// <summary>
        /// Authored semantic progress limits, blockers, and steps.
        /// </summary>
        private sealed record SemanticProgressInput
        {
            /// <summary>
            /// Gets the no-progress limit.
            /// </summary>
            public int NoProgressLimit { get; init; }
            /// <summary>
            /// Gets the execution pass limit.
            /// </summary>
            public int PassLimit { get; init; }
            /// <summary>
            /// Gets the existing pattern-instance blocker.
            /// </summary>
            public ProgressBlockerInput ExistingBlocker { get; init; }
            /// <summary>
            /// Gets the newly observed pattern-instance blocker.
            /// </summary>
            public ProgressBlockerInput NewBlocker { get; init; }
            /// <summary>
            /// Gets the authored progress steps.
            /// </summary>
            public List<ProgressStepInput> Steps { get; init; } = [];
            /// <summary>
            /// Gets the queue item identifier.
            /// </summary>
            public string QueueItemId { get; init; }
            /// <summary>
            /// Gets the queue attempt.
            /// </summary>
            public int Attempt { get; init; }
            /// <summary>
            /// Gets the retry proposal.
            /// </summary>
            public DecisionInput RetryProposal { get; init; }
        }

        /// <summary>
        /// Authored semantic progress blocker.
        /// </summary>
        private sealed record ProgressBlockerInput
        {
            /// <summary>
            /// Gets the blocker key.
            /// </summary>
            public string Key { get; init; }
            /// <summary>
            /// Gets the blocker reason code.
            /// </summary>
            public string ReasonCode { get; init; }
            /// <summary>
            /// Gets the issue tag.
            /// </summary>
            public string IssueTag { get; init; }
            /// <summary>
            /// Gets the initial blocker score.
            /// </summary>
            public int InitialScore { get; init; }
        }

        /// <summary>
        /// Authored semantic progress transition.
        /// </summary>
        private sealed record ProgressStepInput
        {
            /// <summary>
            /// Gets the changed file count.
            /// </summary>
            public int ChangedFiles { get; init; }
            /// <summary>
            /// Gets the evidence input hash.
            /// </summary>
            public string EvidenceInputHash { get; init; }
            /// <summary>
            /// Gets the blocker score.
            /// </summary>
            public int Score { get; init; }
        }

        /// <summary>
        /// Authored pattern-instance locking context.
        /// </summary>
        private sealed record PatternInstanceLockingInput
        {
            /// <summary>
            /// Gets the transform name.
            /// </summary>
            public string TransformName { get; init; }
            /// <summary>
            /// Gets the observation time.
            /// </summary>
            public DateTime ObservedAt { get; init; }
            /// <summary>
            /// Gets the pass summary.
            /// </summary>
            public string PassSummary { get; init; }
            /// <summary>
            /// Gets the validation result.
            /// </summary>
            public TransformValidationResult Validation { get; init; }
        }

        /// <summary>
        /// Appends a JSON array attribute.
        /// </summary>
        private static void AppendArrayAttribute(List<string> parts, JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Array) {
                parts.Add($"{name}=[{string.Join(",", value.EnumerateArray().Select(item => item.GetString()))}]");
            }
        }

        /// <summary>
        /// Appends whether a non-empty string attribute is present.
        /// </summary>
        private static void AppendStringPresenceAttribute(List<string> parts, JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String) {
                parts.Add($"{name}={(string.IsNullOrWhiteSpace(value.GetString()) ? "empty" : "set")}");
            }
        }

        /// <summary>
        /// Appends a stable progress-blocker object array attribute.
        /// </summary>
        private static void AppendProgressBlockerArrayAttribute(List<string> parts, JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind is not JsonValueKind.Array) {
                return;
            }
            parts.Add($"{name}=[{string.Join(";", value.EnumerateArray().Select(FormatProgressBlockerAttribute))}]");
        }

        /// <summary>
        /// Formats one progress-blocker event attribute object.
        /// </summary>
        private static string FormatProgressBlockerAttribute(JsonElement blocker)
        {
            var key = blocker.TryGetProperty("key", out var keyElement) ? keyElement.GetString() : "none";
            var score = blocker.TryGetProperty("score", out var scoreElement) && scoreElement.ValueKind is JsonValueKind.Number
                ? scoreElement.GetInt32().ToString()
                : "0";
            var stale = blocker.TryGetProperty("staleCount", out var staleElement) && staleElement.ValueKind is JsonValueKind.Number
                ? staleElement.GetInt32().ToString()
                : "0";
            return $"{key}:score={score}:stale={stale}";
        }

        /// <summary>
        /// Creates exact current pattern instances for the execution prompt workload.
        /// </summary>
        private static List<ChangePatternInstance> CreatePromptPatternInstances(
            PromptWorkloadInput input)
        {
            var instances = new List<ChangePatternInstance>();
            foreach (var patternIndex in Enumerable.Range(0, input.ExecutionPatternCount)) {
                var patternId = string.Format(input.PatternIdTemplate, patternIndex);
                for (var groupIndex = 0; groupIndex < input.PatternLineGroups.Count; groupIndex++) {
                    var suffix = ((char)('A' + groupIndex)).ToString();
                    var filePath = string.Format(input.PatternFileTemplate, patternIndex, suffix);
                    var editKey = string.Format(input.PatternEditKeyTemplate, patternIndex, suffix);
                    var occurrences = input.PatternLineGroups[groupIndex]
                        .Select(line => new ChangePatternOccurrence(
                            string.Format(input.PatternOccurrenceIdTemplate, patternIndex, suffix, line),
                            patternId,
                            input.PatternForm,
                            input.PatternFormRole,
                            input.PatternSide,
                            filePath,
                            line,
                            1,
                            line,
                            2,
                            editKey,
                            string.Format(input.PatternFactIdTemplate, patternIndex, suffix, line)))
                        .ToList();
                    instances.Add(new ChangePatternInstance(
                        string.Format(input.PatternInstanceIdTemplate, patternIndex, suffix),
                        patternId,
                        input.PatternStatus,
                        input.PatternReason,
                        filePath,
                        editKey,
                        occurrences));
                }
            }
            return instances;
        }

        /// <summary>
        /// Materializes exact pattern instances from an authored current diff, optionally recording a new pass.
        /// </summary>
        private static IReadOnlyList<ChangePatternInstance> MaterializeCurrentPatternInstances(
            TransformTarget target,
            TransformFileEvidenceCapture authored,
            string rawDiff,
            DateTime? observedAt = null,
            string passSummary = null)
        {
            var changes = authored.Changes.Select((change, index) => new TransformFileEvidenceChange {
                Ordinal = change.Ordinal,
                Path = change.Path,
                OldPath = change.OldPath,
                ChangeType = change.ChangeType,
                Diff = index == 0 ? rawDiff : change.Diff,
                DiffDigest = change.DiffDigest,
                HunksJson = change.HunksJson,
                AddedLineCount = change.AddedLineCount,
                DeletedLineCount = change.DeletedLineCount,
                FileSha256 = change.FileSha256,
                FileSize = change.FileSize,
                Language = change.Language,
                Extension = change.Extension,
                EvidenceStatus = change.EvidenceStatus,
                ReasonCode = change.ReasonCode,
                AttributesJson = change.AttributesJson
            }).ToList();
            var capture = new TransformFileEvidenceCapture {
                IterationId = authored.IterationId,
                TargetId = target.Id,
                Pass = authored.Pass,
                CaptureId = authored.CaptureId,
                ExecutionRevision = authored.ExecutionRevision,
                EventSequence = authored.EventSequence,
                Source = authored.Source,
                Status = authored.Status,
                RequestedMode = authored.RequestedMode,
                ActualMode = authored.ActualMode,
                BaseBranch = authored.BaseBranch,
                ChangedFileCount = changes.Count,
                BaselineChangeCount = authored.BaselineChangeCount,
                FinalChangeCount = authored.FinalChangeCount,
                PreexistingUnchangedCount = authored.PreexistingUnchangedCount,
                WorkspaceJson = authored.WorkspaceJson,
                ErrorCode = authored.ErrorCode,
                ErrorMessage = authored.ErrorMessage,
                CapturedAt = authored.CapturedAt,
                Changes = changes
            };
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            if (observedAt.HasValue) {
                database.RecordTargetPass(
                    target.Root,
                    target,
                    new TargetPassUpdate {
                        ObservedAt = observedAt.Value,
                        ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                        HadChanges = true,
                        PassSummary = passSummary,
                        FileEvidenceCapture = capture,
                        CurrentFileEvidenceCapture = capture
                    });
            }
            else {
                database.RefreshWorkingCurrentFileDiffs(
                    target.Root,
                    target,
                    [.. changes.SelectMany(change => new[] {
                        change.Path,
                        Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, change.Path))
                    })],
                    capture,
                    claim: null);
            }
            database.MaterializeTargetEditGroups(target.Root, target);
            return database.LoadCurrentPatternChangeInstances(target.Root, [target.Id])
                .GetValueOrDefault(target.Id) ?? [];
        }

        /// <summary>
        /// Creates a decision package with explicit semantic progress blockers.
        /// </summary>
        private static TransformDecisionAgent.ExecutionDecisionPackage ProgressPackage(
            int changedFiles,
            string evidenceInputHash,
            params TransformDecisionAgent.ExecutionProgressBlocker[] blockers)
        {
            var activeBlockers = blockers ?? [];
            return new() {
                ChangedFiles = changedFiles,
                EvidenceAssessmentInputHash = evidenceInputHash,
                CompletedPassCount = 1,
                IterationPassCount = 1,
                PatternUnresolvedCount = SumProgressBlockerScores(
                    activeBlockers,
                    ChangePatternEvidenceVocabulary.UnresolvedReasonCode),
                IssueEvidenceUnresolvedCount = SumProgressBlockerScores(activeBlockers, "issue-evidence-unresolved"),
                IssueEvidenceUnverifiedCount = SumProgressBlockerScores(activeBlockers, "issue-evidence-unverified"),
                ProgressBlockers = [.. activeBlockers]
            };
        }

        /// <summary>
        /// Sums scores for progress blockers with the specified code.
        /// </summary>
        private static int SumProgressBlockerScores(
            IReadOnlyList<TransformDecisionAgent.ExecutionProgressBlocker> blockers,
            string code) =>
            blockers?
                .Where(blocker => string.Equals(blocker.Code, code, StringComparison.OrdinalIgnoreCase))
                .Sum(blocker => Math.Max(1, blocker.Score)) ?? 0;

        /// <summary>
        /// Creates an explicit semantic progress blocker for envelope tests.
        /// </summary>
        private static TransformDecisionAgent.ExecutionProgressBlocker ProgressBlocker(
            string key,
            string code,
            string issueTag,
            int score) =>
            new() {
                Key = key,
                Code = code,
                IssueTag = issueTag,
                Score = score,
                Summary = key
            };

        /// <summary>
        /// Converts an envelope to the persisted state used by the next decision.
        /// </summary>
        private static TargetExecutionState StateFromEnvelope(TransformDecisionAgent.ExecutionDecisionEnvelope envelope) =>
            new() {
                DecisionProgressSignature = envelope.ProgressSignature,
                NoProgressPassCount = envelope.NoProgressCount,
                DecisionProgressBlockers = [.. envelope.ProgressBlockers]
            };
    }
}
