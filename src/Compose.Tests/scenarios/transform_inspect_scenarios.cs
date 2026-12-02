////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_inspect_scenarios.cs
//
//  Abstract:
//      Tests for transform inspection evidence and review APIs.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform inspection test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform inspection scenario.
        /// </summary>
        private async Task<string> ExecuteTransformInspectScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "service-api" => await ExecuteTransformServiceInspectApiContract(testCase),
                "review-evidence-surfaces" =>
                    await ExecuteTransformReviewEvidenceSurfaces(testCase),
                "validation-evidence-states" =>
                    await ExecuteTransformValidationInspectEvidenceStates(testCase),
                "issue-workset-iterations" =>
                    await ExecuteTransformIssueWorksetIterationEvents(testCase),
                "issue-workset-ledger" =>
                    await ExecuteTransformIssueWorksetEvidenceLedger(testCase),
                "pipeline-log-signatures" => ExecutePipelineLogSignatures(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform inspect operation `{operation}`.")
            };
        }

        /// <summary>
        /// Classifies pipeline messages with and without error markers.
        /// </summary>
        private static string ExecutePipelineLogSignatures(MarkdownScenarioCase testCase)
        {
            static string Classify(string output)
            {
                var signature = EvidenceSignatureBuilder.Create(new EvidenceSignatureEvidence {
                    Kind = TransformEvidenceObservationKinds.ValidationFailed,
                    Source = "validation-output",
                    ValidationStatus = "failed",
                    ExitCode = 1,
                    OutputSamples = [output]
                });
                return $"{signature.Recognizer}/{signature.Confidence}/{signature.Category}/{signature.ReasonCode}, LowSpecificity={signature.IsLowSpecificity}";
            }

            var results = new StringBuilder();
            var prefixes = testCase.DeserializeInput<List<string>>("name prefixes");
            var subjects = testCase.DeserializeInput<List<string>>("name subjects");
            var outcomes = testCase.DeserializeInput<List<string>>("outcomes");
            foreach (var prefix in prefixes) {
                foreach (var subject in subjects) {
                    foreach (var outcome in outcomes) {
                        results.AppendLine($"{prefix}+{subject}/{outcome}={Classify($"{prefix}{subject} task {outcome}")}");
                    }
                }
            }
            foreach (var output in testCase.DeserializeInput<List<string>>("marked output")) {
                results.AppendLine($"{output}={Classify(output)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes the shared transform inspection API.
        /// </summary>
        private async Task<string> ExecuteTransformServiceInspectApiContract(
            MarkdownScenarioCase testCase)
        {
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var results = new StringBuilder();
            results.AppendLine("# Inspect");
            AppendServiceInspectSummary(
                results,
                await service.InspectTransformAsync(
                    ResolveInspectRequest(testCase, "inspect request", transform.Name),
                    logger));
            results.AppendLine("# Target group drill-down");
            var targetGroupSelector = service.ListTargetGroups(transform.Name).Single().TargetSelector;
            AppendServiceInspectSummary(results, await service.InspectTransformAsync(
                ResolveInspectRequest(
                    testCase,
                    "target group request",
                    transform.Name,
                    targetGroupSelector),
                logger));
            results.AppendLine("# Limited target group drill-down");
            AppendServiceInspectSummary(results, await service.InspectTransformAsync(
                ResolveInspectRequest(
                    testCase,
                    "limited target group request",
                    transform.Name,
                    targetGroupSelector),
                logger));
            results.AppendLine("# All evidence clusters target group drill-down");
            AppendServiceInspectSummary(results, await service.InspectTransformAsync(
                ResolveInspectRequest(
                    testCase,
                    "all target group request",
                    transform.Name,
                    targetGroupSelector),
                logger));
            results.AppendLine("# Unknown target group selector");
            AppendServiceInspectSummary(
                results,
                await service.InspectTransformAsync(
                    ResolveInspectRequest(testCase, "unknown target group request", transform.Name),
                    logger));
            results.AppendLine("# Inspect validation evidence");
            var validationRequest = ResolveInspectRequest(
                testCase,
                "validation request",
                transform.Name);
            AppendServiceInspectSummary(
                results,
                await service.InspectTransformAsync(validationRequest, logger));
            var validationInspection = await service.InspectTransformAsync(
                validationRequest,
                logger);
            var validationJson = JsonSerializer.Serialize(validationInspection, Settings.DefaultSerializerOptions);
            results.AppendLine(
                $"ValidationJsonOmissions=Changes:{!validationJson.Contains("\"changes\"", StringComparison.Ordinal)}, " +
                $"Patterns:{!validationJson.Contains("\"patterns\"", StringComparison.Ordinal)}, " +
                $"TargetChanges:{!validationJson.Contains("\"changedFiles\"", StringComparison.Ordinal)}");
            results.AppendLine(
                $"ValidationSummaryComplete=Changes:{validationInspection.Summary.ChangedFileCount}, " +
                $"Patterns:{validationInspection.Summary.UnresolvedPatternCount}/{validationInspection.Summary.UnverifiedPatternCount}/{validationInspection.Summary.ResolvedPatternCount}");
            var draftServiceFixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var draftService = draftServiceFixture.Service;
            var draftTransform = draftServiceFixture.Transform;
            draftTransform.Status = TransformLifecycleStatus.Pending;
            draftTransform.SaveRootState();
            results.AppendLine("# Draft readiness");
            AppendServiceTransformSummary(results, draftService.GetTransformSummary(draftTransform.Name));
            results.AppendLine("# Draft inspect remains evidence review");
            AppendServiceInspectSummary(
                results,
                await draftService.InspectTransformAsync(
                    ResolveInspectRequest(
                        testCase,
                        "inspect request",
                        draftTransform.Name),
                    logger));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that review evidence surfaces project the same target-scoped facts across inspect, status, snapshot, and decision package reads.
        /// </summary>
        private async Task<string> ExecuteTransformReviewEvidenceSurfaces(
            MarkdownScenarioCase testCase)
        {
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("surface patterns"));
            SeedSurfacePatternInstances(transform, testCase);
            var inspection = await service.InspectTransformAsync(
                ResolveInspectRequest(testCase, "surface request", transform.Name),
                logger);
            var statusTargets = service.ListTransformTargets(transform.Name)
                .ToDictionary(target => target.TargetId, StringComparer.OrdinalIgnoreCase);
            var inspectionTargets = inspection.Targets.ToDictionary(target => target.TargetId, StringComparer.OrdinalIgnoreCase);
            var results = new StringBuilder();
            results.AppendLine("# Surface counts");
            results.AppendLine($"InspectTargets={inspection.Targets.Count}");
            results.AppendLine($"StatusTargets={statusTargets.Count}");
            results.AppendLine($"InspectSummary=Status:{inspection.Summary.Status}, Changes:{inspection.Summary.ChangedFileCount}, FailedValidations:{inspection.Summary.FailedValidationCount}, MissingValidations:{inspection.Summary.MissingValidationCount}, UnresolvedPatterns:{inspection.Summary.UnresolvedPatternCount}, UnverifiedPatterns:{inspection.Summary.UnverifiedPatternCount}, ResolvedPatterns:{inspection.Summary.ResolvedPatternCount}");
            foreach (var target in transform.Targets.OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)) {
                var snapshot = LoadTargetExecutionSnapshot(target);
                var package = TransformDecisionAgent.BuildExecutionDecisionPackage(target);
                var checkTarget = inspectionTargets[target.Id];
                var statusTarget = statusTargets[target.Id];
                results.AppendLine($"# {target.Id}");
                results.AppendLine($"  Snapshot: SourceRevision={snapshot.State?.SourceRevision ?? 0}, Changes={snapshot.ChangedFiles.Count}, Validations={snapshot.ValidationResults.Count}, Failed={snapshot.ValidationResults.Count(validation => !validation.Passed)}, PatternInstances={snapshot.PatternInstances.Count}, PatternOccurrences={snapshot.PatternInstances.Sum(instance => instance.Occurrences?.Count ?? 0)}");
                results.AppendLine($"  Inspect: Status={checkTarget.Status}, Changes={checkTarget.ChangedFileCount}, Validations={checkTarget.ValidationCount}, Failed={checkTarget.FailedValidationCount}, Missing={checkTarget.MissingValidationCount}, Patterns={checkTarget.PatternCount}, Unresolved={checkTarget.UnresolvedPatternCount}, Unverified={checkTarget.UnverifiedPatternCount}, Resolved={checkTarget.ResolvedPatternCount}");
                results.AppendLine($"  Status: Status={statusTarget.CurrentStatus}, Changes={statusTarget.ChangedFileCount}, Failed={statusTarget.FailedValidationCount}, Decision={statusTarget.DecisionKind?.ToString() ?? "none"}");
                results.AppendLine($"  Package: SourceRevision={package.SourceRevision}, Changes={package.ChangedFiles}, Failed={package.FailedValidationCount}, PatternInstances={package.PatternEvidenceContextCount}");
                results.AppendLine($"  InspectValidations={FormatValidationChecks(checkTarget.Validations)}");
                results.AppendLine($"  InspectPatterns={FormatPatternChecks(checkTarget.Patterns)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Materializes authored current diffs into canonical pattern instances for surface projections.
        /// </summary>
        private static void SeedSurfacePatternInstances(
            Transform transform,
            MarkdownScenarioCase testCase)
        {
            foreach (var input in testCase.InputsOfKind("surface file evidence")) {
                var targetId = input.Name["surface file evidence".Length..].Trim();
                var target = transform.GetTarget(targetId);
                var authoredCapture = JsonSerializer.Deserialize<InspectFileEvidence>(
                    input.Text,
                    ScenarioDocument.JsonOptions);
                var capture = CreateInspectFileEvidence(authoredCapture, target);
                foreach (var change in capture.Changes) {
                    FileUtils.WriteFile(
                        change.Path,
                        testCase.RequireInput($"source surface {targetId}").Text);
                    var database = TransformDatabase.Open(transform.DatabaseFilePath);
                    database.RefreshWorkingCurrentFileDiffs(
                        transform,
                        target,
                        [change.Path],
                        capture,
                        claim: null);
                    database.MaterializeTargetEditGroups(transform, target);
                }
            }
        }

        /// <summary>
        /// Tests validation evidence health states, including missing, stale, failed, passed, and no configured validations.
        /// </summary>
        private async Task<string> ExecuteTransformValidationInspectEvidenceStates(
            MarkdownScenarioCase testCase)
        {
            var fixture = testCase.DeserializeInput<ValidationEvidenceFixture>("validation fixture");
            var workspaceDir = CreateTempDirectory();
            var stateDir = Path.Combine(workspaceDir, Settings.ArtifactDirectoryPath);
            var targets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("validation catalog"),
                workspaceDir);
            var transform = CreateContractTransform(
                fixture.Goal,
                stateDir,
                targets);
            transform.Name = fixture.TransformName;
            transform.SaveRootMetadata();
            var authoredContract = testCase.DeserializeInput<TransformContract>("validation contract");
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Validations = authoredContract.Validations,
                Requirements = authoredContract.Requirements
            });
            var passedTarget = transform.GetTarget(fixture.PassedTargetId);
            SeedCompletedExecutionState(
                passedTarget,
                ResolveAuthoredScenarioPath(
                    passedTarget.WorkspaceDirectory,
                    fixture.PassedFileName,
                    "Passed validation file"));
            var failedTarget = transform.GetTarget(fixture.FailedTargetId);
            SeedFailedValidationExecutionState(
                failedTarget,
                ResolveAuthoredScenarioPath(
                    failedTarget.WorkspaceDirectory,
                    fixture.FailedFileName,
                    "Failed validation file"));
            var missingTarget = transform.GetTarget(fixture.MissingTargetId);
            SeedPendingValidationExecutionState(
                missingTarget,
                ResolveAuthoredScenarioPath(
                    missingTarget.WorkspaceDirectory,
                    fixture.MissingFileName,
                    "Missing validation file"));
            var staleTarget = transform.GetTarget(fixture.StaleTargetId);
            SeedStaleValidationExecutionState(
                staleTarget,
                ResolveAuthoredScenarioPath(
                    staleTarget.WorkspaceDirectory,
                    fixture.StaleFileName,
                    "Stale validation file"));
            var validatedAfterCaptureTarget = transform.GetTarget(
                fixture.ValidatedAfterCaptureTargetId);
            var validatedAfterCaptureEvidence = CreateInspectFileEvidence(
                testCase.DeserializeInput<InspectFileEvidence>("validation after capture evidence"),
                validatedAfterCaptureTarget);
            SeedValidationAfterCapturedChangeState(
                validatedAfterCaptureTarget,
                validatedAfterCaptureEvidence.Changes.Single().Path,
                testCase.DeserializeInput<TransformValidationObservation>("validation after capture observation"),
                testCase.DeserializeInput<TargetPassUpdate>("validation after capture pass"),
                validatedAfterCaptureEvidence);
            var targetsPath = WriteTargetCatalog(workspaceDir, targets);
            var service = new TransformService(new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            }, stateDir);
            var inspection = await service.InspectTransformAsync(
                ResolveInspectRequest(testCase, "validation inspect request", transform.Name),
                logger);
            var noValidationWorkspace = CreateTempDirectory();
            var noValidationStateDir = Path.Combine(noValidationWorkspace, Settings.ArtifactDirectoryPath);
            var noValidationTargets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("no validation catalog"),
                noValidationWorkspace);
            var noValidationTransform = CreateContractTransform(
                fixture.NoValidationGoal,
                noValidationStateDir,
                noValidationTargets);
            noValidationTransform.Name = fixture.NoValidationTransformName;
            noValidationTransform.SaveRootMetadata();
            var noValidationTarget = noValidationTransform.GetFirstTarget();
            RecordTargetPass(
                noValidationTarget,
                fixture.NoValidationObservedAt,
                hadChanges: true,
                passSummary: fixture.NoValidationPassSummary,
                changedFiles: [new FileTransform(ResolveAuthoredScenarioPath(
                    noValidationTarget.WorkspaceDirectory,
                    fixture.NoValidationFileName,
                    "No-validation changed file"))]);
            var noValidationService = new TransformService(new Settings {
                WorkspaceDirectory = noValidationWorkspace,
                TargetCatalogPath = WriteTargetCatalog(noValidationWorkspace, noValidationTargets)
            }, noValidationStateDir);
            var noValidationCheck = await noValidationService.InspectTransformAsync(
                ResolveInspectRequest(
                    testCase,
                    "no validation inspect request",
                    noValidationTransform.Name),
                logger);
            var results = new StringBuilder();
            AppendValidationStateInspectSummary(results, "configured validations", inspection);
            foreach (var target in transform.Targets.OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)) {
                AppendValidationEvidenceSummary(results, target.Id, transform, target);
            }
            AppendValidationStateInspectSummary(results, "no validations configured", noValidationCheck);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that issue worksets are materialized by run and read by inspect.
        /// </summary>
        private async Task<string> ExecuteTransformIssueWorksetIterationEvents(
            MarkdownScenarioCase testCase)
        {
            var runInput = testCase.DeserializeInput<IssueWorksetRunInput>("run input");
            var (service, transform) = CreateIssueWorksetIterationFixture(
                testCase,
                "issue-workset-events",
                includeIssueFile: true,
                transformTargetExecutor: (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => Task.CompletedTask);
            var scopeRequest = ResolveInspectRequest(
                testCase,
                "scope request",
                transform.Name);
            var checkBeforeRun = await service.InspectTransformAsync(scopeRequest, logger);
            var results = new StringBuilder();
            AppendIssueWorksetInspectionSummary(results, "inspect before run", transform, checkBeforeRun);
            AppendIssueWorksetEvents(results, transform);
            var firstIteration = await service.RunTransformAsync(
                transform.Name,
                runInput.FirstSelector,
                acceptCriteria: runInput.AcceptCriteria,
                logger: logger);
            AppendServiceIterationSummary(results, "first run", firstIteration);
            var checkAfterRun = await service.InspectTransformAsync(scopeRequest, logger);
            AppendIssueWorksetInspectionSummary(results, "inspect after run", transform, checkAfterRun);
            AppendIssueWorksetEvents(results, transform);
            var secondIteration = await service.RunTransformAsync(
                transform.Name,
                runInput.SecondSelector,
                acceptCriteria: runInput.AcceptCriteria,
                logger: logger);
            AppendServiceIterationSummary(results, "second run reuses issue workset", secondIteration);
            AppendIssueWorksetEvents(results, transform);
            var (failureService, failureTransform) = CreateIssueWorksetIterationFixture(
                testCase,
                "issue-workset-events-failed",
                includeIssueFile: false,
                transformTargetExecutor: (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => Task.CompletedTask);
            Exception failureException = null;
            try {
                await failureService.RunTransformAsync(
                    failureTransform.Name,
                    runInput.FailureSelector,
                    acceptCriteria: runInput.AcceptCriteria,
                    logger: logger);
            }
            catch (InvalidOperationException ex) {
                failureException = ex;
            }
            var failureCheck = await failureService.InspectTransformAsync(
                ResolveInspectRequest(testCase, "scope request", failureTransform.Name),
                logger);
            results.AppendLine("# missing issue import run");
            results.AppendLine($"Exception={failureException?.GetType().Name ?? "none"}");
            results.AppendLine($"MessageContainsPreflight={failureException?.Message?.Contains("Transform issue workset preflight failed", StringComparison.Ordinal) ?? false}");
            AppendIssueWorksetInspectionSummary(results, "missing issue import inspect", failureTransform, failureCheck);
            AppendIssueWorksetEvents(results, failureTransform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that issue worksets produce row-level issue evidence from current diff hunks.
        /// </summary>
        private async Task<string> ExecuteTransformIssueWorksetEvidenceLedger(
            MarkdownScenarioCase testCase)
        {
            var runInput = testCase.DeserializeInput<IssueWorksetRunInput>("run input");
            var (service, transform) = CreateIssueWorksetIterationFixture(
                testCase,
                "issue-workset-evidence-ledger",
                includeIssueFile: true,
                transformTargetExecutor: (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => Task.CompletedTask);
            var target = transform.GetTarget("alpha-api");
            var workspaceDir = Path.GetDirectoryName(target.WorkspaceDirectory);
            FileUtils.WriteFile(
                Path.Combine(workspaceDir, "diagnostics.csv"),
                testCase.RequireInput("ledger csv").Text);
            foreach (var input in testCase.InputsOfKind("source")) {
                var relativePath = input.Name["source".Length..].Trim();
                FileUtils.WriteFile(
                    ResolveAuthoredScenarioPath(
                        target.WorkspaceDirectory,
                        relativePath,
                        $"Issue workset source `{input.Name}` path"),
                    input.Text);
            }
            await service.RunTransformAsync(
                transform.Name,
                runInput.FirstSelector,
                acceptCriteria: runInput.AcceptCriteria,
                logger: logger);
            transform = service.GetTransform(transform.Id);
            target = transform.GetTarget(target.Id);
            var preEvidenceDashboard = service.GetTransformEvidenceCatalog(transform.Name);
            var alphaPath = Path.Combine(target.WorkspaceDirectory, "alpha.cs");
            var farPath = Path.Combine(target.WorkspaceDirectory, "far.cs");
            var truncatedPath = Path.Combine(target.WorkspaceDirectory, "truncated.cs");
            var extraPath = Path.Combine(target.WorkspaceDirectory, "extra.cs");
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var passStartCurrentFileDiffs = database
                .LoadTargetExecutionSnapshot(transform, target.Id)
                .CurrentFileDiffs;
            var authoredPass = testCase.DeserializeInput<TargetPassUpdate>("ledger pass");
            var authoredCapture = testCase.DeserializeInput<InspectFileEvidence>(
                "ledger file evidence");
            var fileEvidenceCapture = CreateInspectFileEvidence(authoredCapture, target);
            database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = authoredPass.ObservedAt,
                    HadChanges = true,
                    PassSummary = authoredPass.PassSummary,
                    ChangedFiles = [
                        new FileTransform(alphaPath, FileChangeKind.Modified),
                        new FileTransform(farPath, FileChangeKind.Modified),
                        new FileTransform(truncatedPath, FileChangeKind.Modified),
                        new FileTransform(extraPath, FileChangeKind.Modified)
                    ],
                    BaselineFileDiffs = passStartCurrentFileDiffs,
                    FileEvidenceCapture = fileEvidenceCapture,
                    CurrentFileEvidenceCapture = fileEvidenceCapture
                });
            database.MaterializeTargetEditGroups(transform, target);
            var inspection = await service.InspectTransformAsync(
                ResolveInspectRequest(testCase, "ledger inspect request", transform.Name),
                logger);
            var snapshot = LoadTargetExecutionSnapshot(target);
            var dashboard = service.GetTransformEvidenceCatalog(transform.Name);
            var package = TransformDecisionAgent.BuildExecutionDecisionPackage(target);
            var taskContext = testCase.DeserializeInput<InspectLedgerTaskContext>(
                "ledger task context");
            var taskPrompt = TransformPromptSupport.BuildTargetTaskPrompt(
                target,
                CreateTempDirectory(),
                snapshot,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: taskContext.Pass,
                    Focus: taskContext.Focus));
            var results = new StringBuilder();
            AppendDashboardIssueSummary(results, "before file evidence", preEvidenceDashboard);
            AppendIssueEvidenceCaptureSummary(results, "snapshot", snapshot.IssueEvidenceCapture);
            AppendIssueEvidenceCaptureSummary(results, "inspect", inspection.Targets.Single(item => item.TargetId == target.Id).IssueEvidence);
            results.AppendLine($"EvidenceStates={string.Join(",", inspection.EvidenceState.States.Select(state => $"{state.Name}:{state.Count}").OrderBy(item => item, StringComparer.OrdinalIgnoreCase))}");
            AppendDashboardIssueSummary(results, "after file evidence", dashboard);
            results.AppendLine($"PackageIssueCounts=Resolved:{package.IssueEvidenceResolvedCount}, Unresolved:{package.IssueEvidenceUnresolvedCount}, Diff:{package.IssueEvidenceDiffCount}, Review:{package.IssueEvidenceReviewCount}, Uncertain:{package.IssueEvidenceUncertainCount}, Unverified:{package.IssueEvidenceUnverifiedCount}");
            results.AppendLine($"PackageIssueContextLines={package.FullIssueEvidenceContext?.Split('\n').Length ?? 0}");
            results.AppendLine($"PromptContainsIssueFindings={taskPrompt.Contains("## Issue findings", StringComparison.Ordinal)}");
            var targetlessInput = testCase.DeserializeInput<InspectTargetlessEvidenceInput>(
                "targetless evidence");
            var targetlessCapture = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: targetlessInput.ContractRevision,
                issueCaptures: [
                    testCase.DeserializeInput<TransformIssueCapture>(
                        "targetless issue capture")
                ],
                fileEvidenceCaptureId: targetlessInput.FileEvidenceCaptureId,
                executionRevision: targetlessInput.ExecutionRevision,
                changes: []);
            results.AppendLine($"TargetlessIssueRows={targetlessCapture.Rows.Count}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Loads one authored inspect request and resolves fixture-owned selectors.
        /// </summary>
        private static TransformInspectRequest ResolveInspectRequest(
            MarkdownScenarioCase testCase,
            string inputName,
            string transformName,
            string targetGroupSelector = null)
        {
            var request = testCase.DeserializeInput<TransformInspectRequest>(inputName);
            return request with {
                Transform = transformName,
                TargetSelector = string.Equals(
                    request.TargetSelector,
                    "$target-group",
                    StringComparison.Ordinal)
                        ? targetGroupSelector
                        : request.TargetSelector
            };
        }

        /// <summary>
        /// Appends a stable inspect API summary.
        /// </summary>
        private static void AppendServiceInspectSummary(StringBuilder results, TransformInspectResult inspection)
        {
            results.AppendLine(
                $"{inspection.TransformName}: Ok={inspection.Ok}, Status={inspection.Summary.Status}, " +
                $"Targets={inspection.Summary.TargetCount}, Selector={inspection.TargetSelector}, Pattern={inspection.PatternSelector}");
            foreach (var diagnostic in inspection.Diagnostics) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}");
            }
            if (inspection.TargetGroup is not null) {
                var targetGroup = inspection.TargetGroup;
                results.AppendLine(
                    $"  TargetGroup: Id={targetGroup.Id}, Title={targetGroup.Title}, Count={targetGroup.TargetCount}, Resolved={targetGroup.ResolvedTargetCount}, " +
                    $"Coverage={targetGroup.Coverage}, Homogeneity={targetGroup.Homogeneity.Classification}, Dominant={targetGroup.Homogeneity.DominantTargetCount}");
                if (targetGroup.UnresolvedTargetIds.Count > 0) {
                    results.AppendLine($"    Unresolved={string.Join(",", targetGroup.UnresolvedTargetIds)}");
                }
                results.AppendLine($"    Representatives={string.Join(",", targetGroup.RepresentativeTargets)}");
                results.AppendLine(
                    $"    EvidenceClusters: Membership={targetGroup.EvidenceClusterMembership}, Count={targetGroup.EvidenceClusterCount}, " +
                    $"Truncated={targetGroup.EvidenceClustersTruncated}");
                if (targetGroup.EvidenceClusterCoverage is not null) {
                    var coverage = targetGroup.EvidenceClusterCoverage;
                    results.AppendLine(
                        $"    EvidenceClusterCoverage: Shown={coverage.ShownClusterCount}, Hidden={coverage.HiddenClusterCount}, " +
                        $"ClusteredTargets={coverage.ClusteredTargetCount}, ShownCovered={coverage.ShownClusterCoveredTargetCount}, " +
                        $"HiddenCovered={coverage.HiddenClusterCoveredTargetCount}, HiddenOnly={coverage.HiddenOnlyTargetCount}");
                    if (!string.IsNullOrWhiteSpace(coverage.SelectionNote)) {
                        results.AppendLine($"      SelectionNote={coverage.SelectionNote}");
                    }
                }
                if (targetGroup.HiddenClustersSummary is not null) {
                    var hiddenSummary = targetGroup.HiddenClustersSummary;
                    results.AppendLine($"    HiddenClustersByKind={FormatHiddenKindCounts(hiddenSummary.ByKind)}");
                    results.AppendLine($"    HiddenClustersBySpecificity={FormatHiddenSpecificityCounts(hiddenSummary.BySpecificity)}");
                    if (hiddenSummary.HiddenRankRange is not null) {
                        results.AppendLine($"    HiddenRankRange={hiddenSummary.HiddenRankRange.Min}-{hiddenSummary.HiddenRankRange.Max}");
                    }
                }
                foreach (var action in targetGroup.EvidenceClusterNextActions) {
                    results.AppendLine(
                        $"    EvidenceClusterNextAction {action.Kind}: Rationale={FormatServiceText(action.Rationale)}, Command={action.Command}");
                }
                foreach (var rollup in targetGroup.EvidenceRollups) {
                    results.AppendLine(
                        $"    EvidenceRollup {rollup.Key}: Kind={rollup.Kind}, Title={rollup.Title}, Targets={rollup.TargetCount}, " +
                        $"Clusters={rollup.ClusterCount}, Specificity={rollup.Specificity}, FirstRank={rollup.FirstRank}, Signals={FormatEvidenceRollupSignals(rollup.Signals)}");
                }
                foreach (var cluster in targetGroup.EvidenceClusters) {
                    results.AppendLine(
                        $"      EvidenceCluster {cluster.Id}: Kind={cluster.Kind}, Title={cluster.Title}, Targets={cluster.TargetCount}, " +
                        $"Reps={string.Join(",", cluster.RepresentativeTargets)}, Category={cluster.EvidenceCategory}, " +
                        $"Specificity={cluster.Specificity}, Rank={cluster.ExplanatoryRank}, Shared={cluster.SharedSignal}, Recovery={cluster.RecoveryClass}");
                    if (cluster.EvidenceSignature is not null) {
                        var signature = cluster.EvidenceSignature;
                        results.AppendLine(
                            $"        Signature Source={signature.Source}, Recognizer={signature.Recognizer}, Confidence={signature.Confidence}, " +
                            $"Category={signature.Category}, Reason={signature.ReasonCode}, Command={signature.CommandKey ?? "none"}, " +
                            $"Validation={signature.ValidationId ?? "none"}, ExitCode={signature.ExitCode?.ToString() ?? "none"}, Fingerprint={signature.Fingerprint}");
                        if (!string.IsNullOrWhiteSpace(signature.DisplayTitle)
                            || !string.IsNullOrWhiteSpace(signature.DisplaySummary)
                            || !string.IsNullOrWhiteSpace(signature.DisplayReason)) {
                            results.AppendLine(
                                $"        SignatureDisplay Title={signature.DisplayTitle ?? "none"}, Summary={signature.DisplaySummary ?? "none"}, Reason={signature.DisplayReason ?? "none"}");
                        }
                        if (!string.IsNullOrWhiteSpace(signature.NormalizedOutputSample)) {
                            results.AppendLine($"        SignatureSample={FormatServiceText(signature.NormalizedOutputSample)}");
                        }
                        if (signature.PathHints.Count > 0) {
                            results.AppendLine($"        SignaturePaths={string.Join(",", signature.PathHints)}");
                        }
                        if (signature.SymbolHints.Count > 0) {
                            results.AppendLine($"        SignatureSymbols={string.Join(",", signature.SymbolHints)}");
                        }
                    }
                    if (cluster.Overlap is not null) {
                        results.AppendLine(
                            $"        Overlap NotCoveredByStronger={cluster.Overlap.TargetsNotCoveredByStrongerClusters}, CoveredByStronger={cluster.Overlap.TargetsCoveredByStrongerClusters}, " +
                            $"Kinds={string.Join(",", cluster.Overlap.OverlapKinds)}");
                    }
                    if (cluster.Explanation is not null) {
                        results.AppendLine($"        WhyShown={cluster.Explanation.WhyShown}");
                        results.AppendLine($"        SharedEvidence={cluster.Explanation.SharedEvidence}");
                        results.AppendLine($"        Coverage={cluster.Explanation.Coverage}");
                        results.AppendLine($"        ExplanationOverlap={cluster.Explanation.Overlap}");
                        results.AppendLine($"        Interpretation={cluster.Explanation.Interpretation}");
                    }
                    if (!string.IsNullOrWhiteSpace(cluster.ValidationId)) {
                        results.AppendLine(
                            $"        Validation={cluster.ValidationId}/{cluster.ValidationStatus}, ExitCode={cluster.ExitCode?.ToString() ?? "none"}");
                    }
                    if (!string.IsNullOrWhiteSpace(cluster.PatternId)) {
                        results.AppendLine(
                            $"        Pattern={cluster.PatternId}, Status={cluster.PatternInstanceStatus}, OccurrenceForm={cluster.PatternForm}");
                    }
                    results.AppendLine($"        Basis={FormatServiceText(cluster.Basis)}");
                    foreach (var reason in cluster.ReasonSamples) {
                        results.AppendLine($"        Reason {reason.TargetId}: {FormatServiceText(reason.Reason)}");
                    }
                    foreach (var sample in cluster.OutputSamples) {
                        results.AppendLine($"        Output {sample.TargetId}: {FormatServiceText(sample.Output)}");
                    }
                    if (cluster.RepresentativeFiles.Count > 0) {
                        results.AppendLine($"        Files={string.Join(",", cluster.RepresentativeFiles)}");
                    }
                    foreach (var action in cluster.SuggestedActions) {
                        results.AppendLine(
                            $"        Action {action.Kind}: {action.Title}, Confirm={action.RequiresConfirmation}, Command={action.Command ?? "none"}");
                    }
                }
                results.AppendLine($"    Decisions={FormatIssueCounts(targetGroup.Decision.Decisions)}");
                results.AppendLine($"    Tags={FormatIssueCounts(targetGroup.Decision.Tags)}");
                foreach (var reason in targetGroup.Decision.ReasonSamples) {
                    results.AppendLine($"    Reason {reason.TargetId}: {FormatServiceText(reason.Reason)}");
                }
                foreach (var validation in targetGroup.Validations) {
                    results.AppendLine(
                        $"    ValidationSummary {validation.ValidationId}/{validation.Status}: Targets={validation.TargetCount}, " +
                        $"ExitCodes={FormatIssueExitCodes(validation.ExitCodes)}, Reps={string.Join(",", validation.RepresentativeTargets)}");
                    foreach (var sample in validation.OutputSamples) {
                        results.AppendLine($"      Output {sample.TargetId}: {FormatServiceText(sample.Output)}");
                    }
                }
                results.AppendLine(
                    $"    ChangedFiles: Targets={targetGroup.ChangedFiles.TargetCount}, Files={targetGroup.ChangedFiles.FileCount}, " +
                    $"Representatives={string.Join(",", targetGroup.ChangedFiles.RepresentativeFiles)}");
                results.AppendLine(
                    $"    Patterns: Unresolved={targetGroup.Patterns.UnresolvedCount}, Unverified={targetGroup.Patterns.UnverifiedCount}, " +
                    $"Resolved={targetGroup.Patterns.ResolvedCount}, Representatives={string.Join(",", targetGroup.Patterns.RepresentativePatterns)}");
            }
            foreach (var target in inspection.Targets) {
                results.AppendLine(
                    $"  Target {target.TargetId}: Status={target.Status}, Changes={target.ChangedFileCount?.ToString() ?? "not loaded"}, " +
                    $"Validations={target.ValidationCount?.ToString() ?? "not loaded"}, Failed={target.FailedValidationCount?.ToString() ?? "not loaded"}, " +
                    $"Missing={target.MissingValidationCount?.ToString() ?? "not loaded"}, Patterns={target.PatternCount?.ToString() ?? "not loaded"}");
                foreach (var validation in target.Validations ?? []) {
                    results.AppendLine($"    Validation {validation.ValidationId}: {validation.Status}, Freshness={validation.Freshness}");
                }
                foreach (var pattern in target.Patterns ?? []) {
                    results.AppendLine(
                        $"    Pattern {pattern.PatternId}: {pattern.Title}, Instances={pattern.Instances.Count}, " +
                        $"Unresolved={pattern.UnresolvedCount}, Unverified={pattern.UnverifiedCount}, Resolved={pattern.ResolvedCount}");
                    foreach (var instance in pattern.Instances
                        .OrderBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                        results.AppendLine(
                            $"      Instance={instance.InstanceId}, Status={instance.Status}, Reason={instance.Reason}, " +
                            $"File={instance.FilePath}, Edit={instance.EditKey ?? "none"}, Occurrences={instance.Occurrences.Count}");
                        foreach (var occurrence in instance.Occurrences
                            .OrderBy(occurrence => occurrence.Side, StringComparer.Ordinal)
                            .ThenBy(occurrence => occurrence.StartLine)
                            .ThenBy(occurrence => occurrence.StartColumn)) {
                            results.AppendLine(
                                $"        Occurrence={occurrence.OccurrenceId}, Form={occurrence.FormName}/{occurrence.FormRole}, " +
                                $"Side={occurrence.Side}, Span={occurrence.StartLine}:{occurrence.StartColumn}-{occurrence.EndLine}:{occurrence.EndColumn}");
                        }
                    }
                }
            }
            foreach (var next in inspection.NextActions) {
                results.AppendLine($"  Next: {next}");
            }
        }

        /// <summary>
        /// Creates an issue workset fixture for run materialization tests.
        /// </summary>
        private (TransformService Service, Transform Transform) CreateIssueWorksetIterationFixture(
            MarkdownScenarioCase testCase,
            string transformName,
            bool includeIssueFile,
            TransformService.TransformTargetExecutor transformTargetExecutor = null)
        {
            var tempDir = CreateTempDirectory();
            var workspaceDir = Path.Combine(tempDir, "workspace");
            var alphaDir = Path.Combine(workspaceDir, "alpha-api");
            var betaDir = Path.Combine(workspaceDir, "beta-worker");
            Directory.CreateDirectory(alphaDir);
            Directory.CreateDirectory(betaDir);
            FileUtils.WriteFile(
                Path.Combine(alphaDir, "alpha.cs"),
                testCase.RequireInput("fixture source alpha").Text);
            FileUtils.WriteFile(
                Path.Combine(betaDir, "beta.cs"),
                testCase.RequireInput("fixture source beta").Text);
            if (includeIssueFile) {
                FileUtils.WriteFile(
                    Path.Combine(workspaceDir, "diagnostics.csv"),
                    testCase.RequireInput("fixture csv").Text);
            }
            var stateDir = Path.Combine(tempDir, ".compose", "compose");
            var targets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("fixture catalog"),
                workspaceDir);
            var targetsPath = WriteTargetCatalog(workspaceDir, targets);
            var transform = CreateContractTransform(
                "Review issue workset events.",
                stateDir,
                targets,
                filterSettings: new FilterSettings {
                    IncludedPatterns = ["**/*.cs"]
                });
            transform.Name = transformName;
            transform.SaveRootMetadata();
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Name = transformName,
                Scope = testCase.DeserializeInput<TransformContractScope>(
                    includeIssueFile ? "fixture issue scope" : "missing issue scope")
            });
            return (new TransformService(new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            }, stateDir, transformTargetExecutor), transform);
        }

        /// <summary>
        /// Appends a compact issue workset inspection summary.
        /// </summary>
        private static void AppendIssueWorksetInspectionSummary(
            StringBuilder results,
            string label,
            Transform transform,
            TransformInspectResult inspection)
        {
            results.AppendLine($"# {label}");
            results.AppendLine($"Inspect: Ok={inspection.Ok}, ScopeStatus={inspection.Scope?.Status ?? "none"}, EvidenceStateHasIssues={inspection.EvidenceState?.HasIssues is true}:{inspection.EvidenceState?.RequirementCount ?? 0}");
            results.AppendLine($"IssueCaptures={inspection.IssueCaptures?.Count ?? 0}, Diagnostics={string.Join(",", inspection.Diagnostics.Select(diagnostic => diagnostic.Code).OrderBy(code => code, StringComparer.OrdinalIgnoreCase))}");
            var captures = inspection.IssueCaptures ?? [];
            foreach (var capture in captures.OrderBy(capture => capture.IssueImportId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  Capture {capture.IssueImportId}: Status={capture.Status}, Rows={capture.RowCount}, " +
                    $"IssueFiles={capture.IssueFileCount}, Issues={capture.IssueCount}, Error={capture.ErrorCode ?? "none"}");
            }
        }

        /// <summary>
        /// Appends a compact issue evidence capture summary.
        /// </summary>
        private static void AppendIssueEvidenceCaptureSummary(
            StringBuilder results,
            string label,
            TransformIssueEvidenceCapture capture)
        {
            results.AppendLine($"# issue evidence {label}");
            if (capture is null) {
                results.AppendLine("Capture=none");
                return;
            }
            results.AppendLine($"Capture={capture.Status}, Target={capture.TargetId}, Rows={capture.Rows.Count}, Resolved={capture.ResolvedCount}, Unresolved={capture.UnresolvedCount}, Diff={capture.DiffCount}, Review={capture.ReviewCount}, Uncertain={capture.UncertainCount}, Unverified={capture.UnverifiedCount}");
            foreach (var row in capture.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine(
                    $"  Row#{row.Ordinal}: IssueRow={row.IssueRowOrdinal}, Status={row.Status}, Evidence={row.EvidenceKind}, Certainty={row.Certainty}, " +
                    $"File={Path.GetFileName(row.FilePath)}, Span={FormatIssueSpan(row.StartLine, row.EndLine)}, " +
                    $"Reason={row.Reason}");
            }
        }

        /// <summary>
        /// Appends aggregate issue and pattern rows from the evidence ledger.
        /// </summary>
        private static void AppendDashboardIssueSummary(
            StringBuilder results,
            string label,
            TransformEvidenceCatalog dashboard)
        {
            results.AppendLine($"# evidence issues {label}");
            results.AppendLine(
                $"Rows={dashboard.Evidence.Issues.Count}, Resolved={dashboard.Evidence.IssueEvidenceResolvedCount}, " +
                $"Unresolved={dashboard.Evidence.IssueEvidenceUnresolvedCount}, Unverified={dashboard.Evidence.IssueEvidenceUnverifiedCount}, " +
                $"Attention={dashboard.Evidence.IssueEvidenceUnresolvedCount + dashboard.Evidence.IssueEvidenceUnverifiedCount}");
            foreach (var row in dashboard.Evidence.Issues.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  Group={row.Key}, Locations={row.IssueLocationCount}, Targets={row.TargetCount}, " +
                    $"Statuses={string.Join(",", row.Statuses.Select(status => status.Name).OrderBy(status => status, StringComparer.OrdinalIgnoreCase))}");
            }
            results.AppendLine($"# evidence patterns {label}");
            results.AppendLine($"Rows={dashboard.Evidence.Patterns.Count}");
            foreach (var row in dashboard.Evidence.Patterns.OrderBy(row => row.PatternId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  Pattern={row.PatternId}, Instances={row.InstanceCount}, Targets={row.TargetCount}, " +
                    $"Files={row.FileCount}, Locations={row.LocationCount}, " +
                    $"Statuses={string.Join(",", row.InstanceStatuses.Select(status => $"{status.Name}:{status.Count}").OrderBy(status => status, StringComparer.OrdinalIgnoreCase))}, " +
                    $"Provenance={string.Join(",", row.Provenance.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))}");
            }
        }

        /// <summary>
        /// Formats issue coordinates for digest output.
        /// </summary>
        private static string FormatIssueSpan(int? startLine, int? endLine) =>
            startLine is null
                ? "none"
                : endLine is not null && endLine != startLine
                    ? $"{startLine}-{endLine}"
                    : startLine.Value.ToString();

        /// <summary>
        /// Appends issue workset event rows with stable attribute summaries.
        /// </summary>
        private static void AppendIssueWorksetEvents(StringBuilder results, Transform transform)
        {
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Iteration.Issue.Prefix, StringComparison.Ordinal)
                    || evt.Kind.StartsWith(TransformEventKinds.Target.Issue.Prefix, StringComparison.Ordinal))
                .OrderBy(evt => evt.Sequence)
                .ToList();
            results.AppendLine($"IssueEvents={events.Count}");
            foreach (var evt in events) {
                var attributes = ReadIssueWorksetEventAttributes(evt.AttributesJson);
                results.AppendLine(
                    $"  {evt.Kind}: Iteration={evt.IterationId?.ToString() ?? "none"}, Category={evt.Category}, Severity={evt.Severity}, Status={evt.Status}, Target={evt.TargetId}, Reason={evt.Reason ?? "none"}");
                results.AppendLine(
                    $"    Imports={attributes.IssueImportIds}, Captures={attributes.CaptureCount}, " +
                    $"Locations={attributes.IssueCount}, Files={attributes.IssueFileCount}, " +
                    $"FailedCaptures={attributes.FailedCaptureCount}, FailedLocations={attributes.FailedLocationCount}, " +
                    $"OutOfScope={attributes.OutOfScopeCount}, Ambiguous={attributes.AmbiguousCount}, Unmatched={attributes.UnmatchedCount}");
            }
        }

        /// <summary>
        /// Reads stable issue workset event attributes from compact JSON.
        /// </summary>
        private static IssueWorksetEventAttributes ReadIssueWorksetEventAttributes(string attributesJson)
        {
            if (string.IsNullOrWhiteSpace(attributesJson)) {
                return new IssueWorksetEventAttributes();
            }
            using var document = JsonDocument.Parse(attributesJson);
            var root = document.RootElement;
            return new IssueWorksetEventAttributes {
                IssueImportIds = root.TryGetProperty("issueImportIds", out var issueImportIds) && issueImportIds.ValueKind is JsonValueKind.Array
                    ? string.Join(",", issueImportIds.EnumerateArray().Select(item => item.GetString()).Where(item => !string.IsNullOrWhiteSpace(item)).OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
                    : "",
                CaptureCount = root.TryGetProperty("captureIds", out var captureIds) && captureIds.ValueKind is JsonValueKind.Array
                    ? captureIds.GetArrayLength()
                    : 0,
                IssueCount = ReadIntAttribute(root, "issueCount"),
                IssueFileCount = ReadIntAttribute(root, "issueFileCount"),
                FailedCaptureCount = ReadIntAttribute(root, "failedCaptureCount"),
                FailedLocationCount = ReadIntAttribute(root, "failedLocationCount"),
                OutOfScopeCount = ReadIntAttribute(root, "outOfScopeCount"),
                AmbiguousCount = ReadIntAttribute(root, "ambiguousCount"),
                UnmatchedCount = ReadIntAttribute(root, "unmatchedCount")
            };
        }

        /// <summary>
        /// Reads an integer event attribute from compact JSON.
        /// </summary>
        private static int ReadIntAttribute(JsonElement root, string propertyName) =>
            root.TryGetProperty(propertyName, out var property) && property.ValueKind is JsonValueKind.Number
                ? property.GetInt32()
                : 0;

        /// <summary>
        /// Stable issue workset event attribute summary.
        /// </summary>
        /// <param name="FirstSelector">The selector for the first run.</param>
        /// <param name="SecondSelector">The selector for the second run.</param>
        /// <param name="FailureSelector">The selector for the failing run.</param>
        /// <param name="AcceptCriteria">Whether to accept the authored criteria.</param>
        private sealed record IssueWorksetRunInput(
            string FirstSelector,
            string SecondSelector,
            string FailureSelector,
            bool AcceptCriteria);

        /// <summary>
        /// Authored pass context used to build the ledger target prompt.
        /// </summary>
        /// <param name="Pass">The pass ordinal.</param>
        /// <param name="Focus">The pass focus.</param>
        private sealed record InspectLedgerTaskContext(
            int Pass,
            string Focus);

        /// <summary>
        /// Authored revisions and file-evidence identity for targetless issue evidence.
        /// </summary>
        /// <param name="ContractRevision">The contract revision.</param>
        /// <param name="FileEvidenceCaptureId">The file-evidence capture identifier.</param>
        /// <param name="ExecutionRevision">The execution revision.</param>
        private sealed record InspectTargetlessEvidenceInput(
            int ContractRevision,
            string FileEvidenceCaptureId,
            int ExecutionRevision);

        /// <summary>
        /// Stable issue workset event attribute summary.
        /// </summary>
        private sealed record IssueWorksetEventAttributes
        {
            /// <summary>
            /// Stable comma-separated issue import ids.
            /// </summary>
            public string IssueImportIds { get; init; } = "";
            /// <summary>
            /// Number of issue captures.
            /// </summary>
            public int CaptureCount { get; init; }
            /// <summary>
            /// Number of issue spans.
            /// </summary>
            public int IssueCount { get; init; }
            /// <summary>
            /// Number of issue files.
            /// </summary>
            public int IssueFileCount { get; init; }
            /// <summary>
            /// Number of failed captures.
            /// </summary>
            public int FailedCaptureCount { get; init; }
            /// <summary>
            /// Number of failed issue locations.
            /// </summary>
            public int FailedLocationCount { get; init; }
            /// <summary>
            /// Number of out-of-scope rows.
            /// </summary>
            public int OutOfScopeCount { get; init; }
            /// <summary>
            /// Number of ambiguous rows.
            /// </summary>
            public int AmbiguousCount { get; init; }
            /// <summary>
            /// Number of unmatched rows.
            /// </summary>
            public int UnmatchedCount { get; init; }
        }

        /// <summary>
        /// Seeds a target whose validation observes the source revision produced by its changed-file capture.
        /// </summary>
        private static void SeedValidationAfterCapturedChangeState(
            TransformTarget target,
            string filePath,
            TransformValidationObservation authoredObservation,
            TargetPassUpdate authoredPass,
            TransformFileEvidenceCapture authoredEvidence)
        {
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            database.RecordTargetPass(
                target.Root,
                target,
                authoredPass with {
                    ChangedFiles = [new FileTransform(filePath, FileChangeKind.Modified)],
                    FileEvidenceCapture = new TransformFileEvidenceCapture {
                        CaptureId = authoredEvidence.CaptureId,
                        TargetId = target.Id,
                        Source = authoredEvidence.Source,
                        Status = authoredEvidence.Status,
                        ChangedFileCount = authoredEvidence.ChangedFileCount,
                        FinalChangeCount = authoredEvidence.FinalChangeCount,
                        CapturedAt = authoredEvidence.CapturedAt,
                        Changes = [.. authoredEvidence.Changes.Select(change =>
                            new TransformFileEvidenceChange {
                                Ordinal = change.Ordinal,
                                Path = filePath,
                                ChangeType = change.ChangeType,
                                EvidenceStatus = change.EvidenceStatus,
                                ReasonCode = change.ReasonCode
                            })]
                    }
                });
            database.RecordValidationObservation(
                target.Root,
                target,
                authoredObservation with {
                    TargetId = target.Id,
                    WorkingDirectory = target.WorkspaceDirectory,
                });
        }

        /// <summary>
        /// Converts authored evidence into the production capture model with target-local paths.
        /// </summary>
        private static TransformFileEvidenceCapture CreateInspectFileEvidence(
            InspectFileEvidence authored,
            TransformTarget target) =>
            new() {
                CaptureId = authored.CaptureId,
                TargetId = target.Id,
                Source = authored.Source,
                Status = authored.Status,
                ChangedFileCount = authored.ChangedFileCount,
                FinalChangeCount = authored.FinalChangeCount,
                CapturedAt = authored.CapturedAt,
                Changes = [.. authored.Changes.Select(change =>
                    new TransformFileEvidenceChange {
                        Ordinal = change.Ordinal,
                        Path = ResolveAuthoredScenarioPath(
                            target.WorkspaceDirectory,
                            change.Path,
                            $"Inspect evidence `{authored.CaptureId}` change path"),
                        OldPath = string.IsNullOrWhiteSpace(change.OldPath)
                            ? change.OldPath
                            : ResolveAuthoredScenarioPath(
                                target.WorkspaceDirectory,
                                change.OldPath,
                                $"Inspect evidence `{authored.CaptureId}` old path"),
                        ChangeType = change.ChangeType,
                        Diff = change.Diff,
                        DiffDigest = change.DiffDigest,
                        HunksJson = change.HunksJson,
                        AddedLineCount = change.AddedLineCount,
                        DeletedLineCount = change.DeletedLineCount,
                        EvidenceStatus = change.EvidenceStatus,
                        ReasonCode = change.ReasonCode
                    })]
            };

        /// <summary>
        /// Writes a stable target catalog file for a service fixture.
        /// </summary>
        private static string WriteTargetCatalog(string workspaceDir, TargetCatalog targets)
        {
            var path = Path.Combine(workspaceDir, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(path, JsonSerializer.Serialize(targets, Settings.DefaultSerializerOptions));
            return path;
        }

        /// <summary>
        /// Appends a compact validation inspection matrix.
        /// </summary>
        private static void AppendValidationStateInspectSummary(
            StringBuilder results,
            string label,
            TransformInspectResult inspection)
        {
            results.AppendLine($"# {label}");
            results.AppendLine($"Summary: Status={inspection.Summary.Status}, Missing={inspection.Summary.MissingValidationCount}, Failed={inspection.Summary.FailedValidationCount}");
            results.AppendLine($"Validations: Status={inspection.Validations?.Status ?? "none"}, Freshness={inspection.Validations?.Freshness ?? "none"}, Total={inspection.Validations?.TotalCount ?? 0}, Passed={inspection.Validations?.PassedCount ?? 0}, Failed={inspection.Validations?.FailedCount ?? 0}, Missing={inspection.Validations?.UnknownCount ?? 0}, Authority={inspection.Validations?.Authority ?? "none"}");
            results.AppendLine($"Diagnostics={string.Join(",", inspection.Diagnostics.Select(diagnostic => diagnostic.Code).OrderBy(code => code, StringComparer.OrdinalIgnoreCase))}");
            foreach (var target in inspection.Targets.OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {target.TargetId}: {FormatValidationChecks(target.Validations)}");
            }
        }

        /// <summary>
        /// Formats validation inspections for stable digest output.
        /// </summary>
        private static string FormatValidationChecks(IReadOnlyList<TransformValidationCheck> validations) =>
            validations is null || validations.Count == 0
                ? "none"
                : string.Join("; ", validations
                    .OrderBy(validation => validation.ValidationId, StringComparer.OrdinalIgnoreCase)
                    .Select(validation =>
                        $"{validation.ValidationId}:{validation.Status}:{validation.Freshness}:exit={validation.LatestResult?.ExitCode.ToString() ?? "none"}"));

        /// <summary>
        /// Formats pattern inspections for stable digest output.
        /// </summary>
        private static string FormatPatternChecks(IReadOnlyList<TransformPatternEvidence> patterns) =>
            patterns is null || patterns.Count == 0
                ? "none"
                : string.Join("; ", patterns
                    .OrderBy(pattern => pattern.PatternId, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(pattern => pattern.Instances
                        .OrderBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)
                        .Select(instance =>
                            $"{pattern.PatternId}:{instance.Status}:{instance.Reason}:occurrences={instance.Occurrences.Count}")));

        /// <summary>
        /// Formats target-group count summaries for digest output.
        /// </summary>
        private static string FormatIssueCounts(IReadOnlyList<TransformInspectTargetGroupCount> counts) =>
            string.Join(",", counts.Select(count => $"{count.Value}:{count.TargetCount}"));

        /// <summary>
        /// Formats validation exit-code summaries for digest output.
        /// </summary>
        private static string FormatIssueExitCodes(IReadOnlyList<TransformInspectTargetGroupExitCodeSummary> counts) =>
            string.Join(",", counts.Select(count => $"{count.ExitCode?.ToString() ?? "none"}:{count.TargetCount}"));

        /// <summary>
        /// Formats hidden evidence-cluster kind counts for digest output.
        /// </summary>
        private static string FormatHiddenKindCounts(IReadOnlyList<TransformInspectTargetGroupHiddenClusterKindCount> counts) =>
            string.Join(",", counts.Select(count => $"{count.Kind}:{count.Count}"));

        /// <summary>
        /// Formats hidden evidence-cluster specificity counts for digest output.
        /// </summary>
        private static string FormatHiddenSpecificityCounts(IReadOnlyList<TransformInspectTargetGroupHiddenClusterSpecificityCount> counts) =>
            string.Join(",", counts.Select(count => $"{count.Specificity}:{count.Count}"));

        /// <summary>
        /// Formats evidence rollup signals for digest output.
        /// </summary>
        private static string FormatEvidenceRollupSignals(IReadOnlyList<TransformInspectTargetGroupEvidenceRollupSignal> signals) =>
            string.Join(",", signals.Select(signal => $"{signal.Label}:{signal.TargetCount}:{signal.ClusterCount}"));

        /// <summary>
        /// Authored changed-file evidence fixture.
        /// </summary>
        /// <param name="CaptureId">The evidence capture identifier.</param>
        /// <param name="Source">The evidence source.</param>
        /// <param name="Status">The evidence status.</param>
        /// <param name="ChangedFileCount">The number of changed files.</param>
        /// <param name="FinalChangeCount">The number of final changes.</param>
        /// <param name="CapturedAt">The capture timestamp.</param>
        /// <param name="Changes">The captured file changes.</param>
        private sealed record InspectFileEvidence(
            string CaptureId,
            string Source,
            string Status,
            int ChangedFileCount,
            int FinalChangeCount,
            DateTime CapturedAt,
            IReadOnlyList<InspectFileEvidenceChange> Changes);

        /// <summary>
        /// Authored changed-file portion of evidence.
        /// </summary>
        /// <param name="Ordinal">The stable change ordinal.</param>
        /// <param name="Path">The changed file path.</param>
        /// <param name="OldPath">The previous path for a renamed file.</param>
        /// <param name="ChangeType">The file change type.</param>
        /// <param name="Diff">The unified diff payload.</param>
        /// <param name="DiffDigest">The diff digest.</param>
        /// <param name="HunksJson">The serialized diff hunks.</param>
        /// <param name="AddedLineCount">The added line count.</param>
        /// <param name="DeletedLineCount">The deleted line count.</param>
        /// <param name="EvidenceStatus">The evidence status.</param>
        /// <param name="ReasonCode">The evidence reason code.</param>
        private sealed record InspectFileEvidenceChange(
            int Ordinal,
            string Path,
            string OldPath,
            FileChangeKind ChangeType,
            string Diff,
            string DiffDigest,
            string HunksJson,
            int AddedLineCount,
            int DeletedLineCount,
            string EvidenceStatus,
            string ReasonCode);

        /// <summary>
        /// Authored validation evidence fixture identity and no-validation pass metadata.
        /// </summary>
        /// <param name="Goal">The accepted transform goal.</param>
        /// <param name="TransformName">The accepted transform name.</param>
        /// <param name="NoValidationGoal">The no-validation transform goal.</param>
        /// <param name="NoValidationTransformName">The no-validation transform name.</param>
        /// <param name="NoValidationObservedAt">The no-validation observation timestamp.</param>
        /// <param name="NoValidationPassSummary">The no-validation pass summary.</param>
        /// <param name="PassedTargetId">The target with current passing validation evidence.</param>
        /// <param name="PassedFileName">The changed file for the passing target.</param>
        /// <param name="FailedTargetId">The target with current failed validation evidence.</param>
        /// <param name="FailedFileName">The changed file for the failed target.</param>
        /// <param name="MissingTargetId">The target with missing validation evidence.</param>
        /// <param name="MissingFileName">The changed file for the missing target.</param>
        /// <param name="StaleTargetId">The target with stale validation evidence.</param>
        /// <param name="StaleFileName">The changed file for the stale target.</param>
        /// <param name="ValidatedAfterCaptureTargetId">The target validated before its latest capture.</param>
        /// <param name="NoValidationFileName">The changed file for the target without configured validations.</param>
        private sealed record ValidationEvidenceFixture(
            string Goal,
            string TransformName,
            string NoValidationGoal,
            string NoValidationTransformName,
            DateTime NoValidationObservedAt,
            string NoValidationPassSummary,
            string PassedTargetId,
            string PassedFileName,
            string FailedTargetId,
            string FailedFileName,
            string MissingTargetId,
            string MissingFileName,
            string StaleTargetId,
            string StaleFileName,
            string ValidatedAfterCaptureTargetId,
            string NoValidationFileName);
    }
}
