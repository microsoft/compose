////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_evidence_scenarios.cs
//
//  Abstract:
//      Tests for transform validation and changed-file evidence.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Tests
{
    /// <summary>
    /// Executes authored transform evidence scenarios with isolated test resources.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Runs one authored transform evidence scenario.
        /// </summary>
        private async Task<string> ExecuteTransformEvidenceScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "validation-identity" => ExecuteTransformValidationEvidenceIdentity(testCase),
                "validation-control-plane" => await ExecuteTransformValidationControlPlaneRerunsMissingAndStale(testCase),
                "validation-freshness" => ExecuteTransformValidationFreshnessUsesSourceRevision(testCase),
                "validation-shell-quotes" => await ExecuteTransformValidationProcessRunnerPreservesShellQuotes(testCase),
                "workspace-diff-workflow" => await ExecuteTransformWorkspaceDiffEvidenceWorkflow(testCase),
                "shape-store" => ExecuteTransformShapeStoreRecordsPatternsAndIssues(testCase),
                "git-workspace-workflow" => await ExecuteTransformGitBackedWorkspaceEvidenceWorkflow(testCase),
                "readonly-skip" => await ExecuteTransformExecutionReadOnlyPermissionSkipsWorkspaceDiff(testCase),
                "opaque-write" => await ExecuteTransformExecutionCapturesOpaqueShellWrite(testCase),
                "hook-synthesized" => await ExecuteTransformExecutionHookSynthesizedFileEvidenceCapture(testCase),
                "current-projection-ownership" => ExecuteCurrentChangedFileProjectionOwnership(testCase),
                "evidence-locations" => await ExecuteTransformPatternChangeLocations(testCase),
                "pattern-target-isolation" => await ExecuteTransformPatternTargetIsolation(testCase),
                "contract-optional-details" => await ExecuteContractOptionalEvidenceDetails(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform evidence operation `{operation}`.")
            };
        }

        /// <summary>
        /// Immutable Git repository seed shared by evidence workflows; every scenario receives a private clone.
        /// </summary>
        private static readonly TransformFixtureDefinition transformEvidenceRepositoryFixture =
            new(
                TransformFixtureSeed.Create(BuildTransformEvidenceRepositorySeed),
                "repo",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    ["default"] = "repo"
                },
                Path.Combine("state", "base"),
                "default");

        /// <summary>
        /// Reads captured built-in evidence with and without a transform contract.
        /// </summary>
        private async Task<string> ExecuteContractOptionalEvidenceDetails(MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var results = new StringBuilder();
            foreach (var hasContract in testCase.DeserializeInput<List<bool>>("contract modes")) {
                var transform = hasContract ? fixture.Transform : Transform.Create(
                    CreateTempDirectory(),
                    new TargetCatalog {
                        Targets = [
                            new TargetEntry { Id = fixture.Target.Id, LocalPath = fixture.TargetDirectory }
                        ]
                    },
                    fixture.Transform.WorkspaceMetadata,
                    filterSettings: null);
                if (!hasContract) {
                    transform.SaveRootState();
                }
                var target = transform.GetFirstTarget();
                var database = TransformDatabase.Open(transform.DatabaseFilePath);
                var capture = DeserializeAuthoredFileEvidenceCapture(testCase, "capture") with {
                    TargetId = target.Id
                };
                capture = capture with {
                    Changes = [.. capture.Changes.Select(change => {
                        var path = Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, change.Path));
                        var patch = testCase.RequireInput($"diff {change.Path}").Text;
                        return change with {
                            Path = path,
                            Diff = patch
                        };
                    })]
                };
                await database.MaterializeExistingChangesAsync(transform, target, analyzeFile => {
                    foreach (var change in capture.Changes) {
                        var path = Path.GetRelativePath(target.WorkspaceDirectory, change.Path).Replace('\\', '/');
                        analyzeFile(new FileChange {
                            WorkspacePath = change.Path,
                            ChangeKind = change.ChangeType,
                            RawPatch = change.Diff,
                            AfterSourceText = testCase.RequireInput($"source {path}").Text
                        });
                    }
                    return Task.FromResult(capture);
                });
                var service = new TransformService(fixture.Settings, databasePath: transform.DatabaseFilePath);
                var patternId = testCase.RequireString("patternId");
                var catalog = service.GetTransformEvidenceCatalog(transform.Id);
                var pattern = catalog.Evidence.Patterns.Single(row => row.PatternId == patternId);
                var files = service.GetTransformEvidencePatternFiles(transform.Id, patternId);
                var detail = service.GetTransformEvidenceEntryBatch(
                    transform.Id, TransformEvidenceKinds.Pattern, patternId, targetId: target.Id);
                var filtered = service.GetTransformEvidencePatternFiles(
                    transform.Id, patternId, search: testCase.RequireString("emptySearch"));
                results.AppendLine($"Contract={database.LoadContractMetadataOrDefault() is not null}");
                results.AppendLine(
                    $"Catalog: Instances={pattern.InstanceCount}; Files={pattern.FileCount}; Locations={pattern.LocationCount}");
                results.AppendLine(
                    $"File page: Files={files.Items.Count}; Locations={files.Items.Sum(file => file.LocationCount)}");
                results.AppendLine(
                    $"Details: Targets={detail.Rows.Count}; Files={detail.Rows.Sum(row => row.Locations.Count)}; " +
                    $"Locations={detail.Rows.Sum(row => row.Locations.Sum(file => file.Locations.Count))}; " +
                    $"Diffs={detail.Rows.Sum(row => row.CurrentFileDiffs.Count)}");
                results.AppendLine($"No matches: Files={filtered.Items.Count}");
                var observation = testCase.DeserializeInput<TransformValidationObservation>("validation observation") with {
                    TargetId = target.Id,
                    WorkingDirectory = target.WorkspaceDirectory
                };
                database.RecordValidationObservation(transform, target, observation);
                var validation = service.GetTransformEvidenceEntryBatch(
                    transform.Id, TransformEvidenceKinds.Validation, observation.ValidationId, targetId: target.Id);
                results.AppendLine(
                    $"Observed validation: Targets={validation.Rows.Count}; Status={validation.Rows.Single().Validation.Status}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that pass evidence exclusively owns current changed-file projection updates.
        /// </summary>
        private string ExecuteCurrentChangedFileProjectionOwnership(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var database = fixture.Database;
            var file = fixture.File("file1.cs");
            var fallback = fixture.File("fallback.cs");
            SetContractValidations(
                target,
                testCase.DeserializeInput<TransformContractValidation>(
                    "validation contract"));
            var authoredCaptures = DeserializeFileEvidenceCaptures(
                    testCase,
                    "file evidence captures")
                .Select(authored => authored with {
                    Capture = authored.Capture with {
                        TargetId = target.Id,
                        Changes = [.. authored.Capture.Changes.Select(change => change with {
                            Path = fixture.File(change.Path),
                            Diff = testCase.RequireInput($"diff {change.Path}").Text,
                            DiffDigest = HashUtils.GetSha256Digest(fixture.File(change.Path))
                        })]
                    }
                })
                .ToDictionary(
                    authored => authored.Role,
                    authored => authored.Capture,
                    StringComparer.OrdinalIgnoreCase);
            var results = new StringBuilder();
            void Observe(string label, TargetExecutionSnapshot snapshot)
            {
                var current = database.LoadTransformCurrentFileDiffs(
                    transform,
                    target.Id,
                    includePatchContent: true);
                results.AppendLine(
                    $"{label}: Snapshot={snapshot.ChangedFiles.Count}, Current={current.Count}, " +
                    $"History={QueryLatestChangedFileHistoryCount(transform.DatabaseFilePath, target.Id)}, " +
                    $"Paths={string.Join(",", current.Select(item => Path.GetFileName(item.FilePath)).Order())}");
            }
            var passOneCurrent = authoredCaptures["pass-one-current"];
            var passOneUpdate = testCase.DeserializeInput<TargetPassUpdate>("pass one");
            var passOne = database.RecordTargetPass(
                transform,
                target,
                passOneUpdate with {
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(passOneCurrent),
                    FileEvidenceCapture = passOneCurrent,
                    CurrentFileEvidenceCapture = passOneCurrent
                });
            Observe("Pass1", passOne);
            var passTwoDelta = authoredCaptures["pass-two-delta"];
            var passTwoCurrent = authoredCaptures["pass-two-current"];
            var passTwoUpdate = testCase.DeserializeInput<TargetPassUpdate>("pass two");
            var passTwo = database.RecordTargetPass(
                transform,
                target,
                passTwoUpdate with {
                    FileEvidenceCapture = passTwoDelta,
                    CurrentFileEvidenceCapture = passTwoCurrent
                });
            Observe("Pass2", passTwo);
            var validationObservation =
                testCase.DeserializeInput<TransformValidationObservation>(
                    "validation observation");
            database.RecordValidationObservation(
                transform,
                target,
                validationObservation with {
                    TargetId = target.Id,
                });
            Observe(
                "Validation",
                database.LoadTargetExecutionSnapshot(transform, target.Id));
            var decision = database.SetDecisionKind(
                transform,
                target,
                testCase.DeserializeInput<TargetExecutionDecisionUpdate>(
                    "resume decision"));
            Observe("Decision", decision);
            var revertCurrent = authoredCaptures["revert-current"];
            var revertUpdate = testCase.DeserializeInput<TargetPassUpdate>("revert pass");
            var revert = database.RecordTargetPass(
                transform,
                target,
                revertUpdate with {
                    FileEvidenceCapture = revertCurrent,
                    CurrentFileEvidenceCapture = revertCurrent
                });
            Observe("Revert", revert);
            var fallbackUpdate = testCase.DeserializeInput<TargetPassUpdate>(
                "fallback pass");
            var fallbackPass = database.RecordTargetPass(
                transform,
                target,
                fallbackUpdate with {
                    ChangedFiles = [new FileTransform(fallback, FileChangeKind.Modified)],
                });
            Observe("Fallback", fallbackPass);
            var fallbackDecision = database.SetDecisionKind(
                transform,
                target,
                testCase.DeserializeInput<TargetExecutionDecisionUpdate>(
                    "done decision"));
            Observe("FallbackDecision", fallbackDecision);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Runs compatible workspace-diff evidence cases in one private repository.
        /// </summary>
        private async Task<string> ExecuteTransformWorkspaceDiffEvidenceWorkflow(
            MarkdownScenarioCase testCase)
        {
            var repository = AcquireTransformFixture(
                transformEvidenceRepositoryFixture);
            var stages = testCase.DeserializeInput<List<TransformEvidenceWorkflowStage>>("workflow stages");
            var results = new StringBuilder();
            AppendEvidenceWorkflowResult(
                results,
                stages[0].Title,
                await ExecuteTransformWorkspaceDiffDelta(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[0]),
                    stages[0]));
            AppendEvidenceWorkflowResult(
                results,
                stages[1].Title,
                await ExecuteTransformWorkspaceDiffEvidenceCapture(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[1]),
                    testCase));
            AppendEvidenceWorkflowResult(
                results,
                stages[2].Title,
                await ExecuteTransformWorkspaceDiffAggregateSurvivesFinalNoop(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[2]),
                    stages[2]));
            AppendEvidenceWorkflowResult(
                results,
                stages[3].Title,
                await ExecuteTransformWorkspaceDiffAggregateResetsForFreshRun(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[3]),
                    stages[3]));
            AppendEvidenceWorkflowResult(
                results,
                stages[4].Title,
                await ExecuteTransformWorkspaceDiffFailureDoesNotProjectChangedFiles(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[4]),
                    stages[4]));
            AppendEvidenceWorkflowResult(
                results,
                stages[5].Title,
                await ExecuteTransformEmptyDiffWithObservedEditsRecordsErrorEvent(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[5]),
                    stages[5]));
            AppendEvidenceWorkflowResult(
                results,
                stages[6].Title,
                await ExecuteTransformWorkspaceDiffChangeTypes(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[6]),
                    stages[6]));
            AppendEvidenceWorkflowResult(
                results,
                stages[7].Title,
                await ExecuteTransformWorkspaceDiffWindowsMetadataPathResolution(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[7]),
                    stages[7]));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Runs compatible Git-backed evidence cases sequentially in one private repository.
        /// </summary>
        private async Task<string> ExecuteTransformGitBackedWorkspaceEvidenceWorkflow(
            MarkdownScenarioCase testCase)
        {
            var repository = AcquireTransformFixture(
                transformEvidenceRepositoryFixture);
            var stages = testCase.DeserializeInput<List<TransformEvidenceWorkflowStage>>("workflow stages");
            var results = new StringBuilder();
            AppendEvidenceWorkflowResult(
                results,
                stages[0].Title,
                await ExecuteTransformWorkspaceDiffScopedNamesFirstCapturesTrackedAndUntrackedPaths(
                    repository,
                    stages[0],
                    testCase));
            ResetTransformEvidenceRepository(repository);
            AppendEvidenceWorkflowResult(
                results,
                stages[1].Title,
                await ExecuteTransformWorkingCurrentDiffProjection(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[1]),
                    testCase));
            ResetTransformEvidenceRepository(repository);
            AppendEvidenceWorkflowResult(
                results,
                stages[2].Title,
                await ExecuteTransformWorkspaceDiffScopedCaptureOmitsUnscopedChanges(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[2]),
                    stages[2]));
            ResetTransformEvidenceRepository(repository);
            AppendEvidenceWorkflowResult(
                results,
                stages[3].Title,
                await ExecuteTransformWorkspaceDiffExcludesRepoLocalStateRoot(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[3]),
                    stages[3]));
            ResetTransformEvidenceRepository(repository);
            AppendEvidenceWorkflowResult(
                results,
                stages[4].Title,
                await ExecuteTransformWorkspaceDiffCapturesIncludedRecursiveSubmodules(
                    CreateTransformEvidenceStageFixture(
                        repository,
                        stages[4]),
                    testCase,
                    stages[4]));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Authored label and filesystem-layout inputs for one workflow stage.
        /// </summary>
        /// <param name="Title">Heading emitted for the workflow stage.</param>
        /// <param name="Id">Stable identifier used for the stage fixture.</param>
        /// <param name="NestedWorkspace">Whether the target is nested under the workspace.</param>
        /// <param name="IsolatedWorkspace">Whether the stage receives an isolated workspace.</param>
        /// <param name="StateUnderWorkspace">Whether state is stored under the repository workspace.</param>
        /// <param name="StateUnderTarget">Whether state is stored under the target directory.</param>
        /// <param name="IterationId">Iteration associated with the stage.</param>
        /// <param name="Pass">Primary evidence pass associated with the stage.</param>
        /// <param name="NextPass">Optional subsequent evidence pass associated with the stage.</param>
        /// <param name="QueueAttempt">Queue claim attempt associated with the stage.</param>
        private sealed record TransformEvidenceWorkflowStage(
            string Title,
            string Id,
            bool NestedWorkspace = false,
            bool IsolatedWorkspace = false,
            bool StateUnderWorkspace = false,
            bool StateUnderTarget = false,
            long IterationId = 0,
            int Pass = 0,
            int NextPass = 0,
            int QueueAttempt = 0);

        /// <summary>
        /// Authored workspace metadata, source-path, and pass inputs for workspace capture.
        /// </summary>
        /// <param name="WindowsWorkspacePath">Copilot workspace path used on Windows.</param>
        /// <param name="UnixWorkspacePath">Copilot workspace path used on Unix.</param>
        /// <param name="Branch">Authored workspace branch.</param>
        /// <param name="FilePath">Relative path changed during capture.</param>
        /// <param name="Pass">Execution pass associated with the capture.</param>
        private sealed record TransformEvidenceCaptureMetadata(
            string WindowsWorkspacePath,
            string UnixWorkspacePath,
            string Branch,
            string FilePath,
            int Pass);

        /// <summary>
        /// Authored paths, revisions, and source inputs for current-diff projection.
        /// </summary>
        /// <param name="IterationId">Iteration associated with captured diffs.</param>
        /// <param name="FirstPass">Pass associated with the initial capture.</param>
        /// <param name="SecondPass">Pass associated with working refreshes.</param>
        /// <param name="File1">First target-relative source path.</param>
        /// <param name="File2">Second target-relative source path.</param>
        private sealed record TransformWorkingProjectionInput(
            long IterationId,
            int FirstPass,
            int SecondPass,
            string File1,
            string File2);

        /// <summary>
        /// Authored queue coordinates for one execution evidence workflow.
        /// </summary>
        /// <param name="IterationId">Iteration associated with the execution.</param>
        /// <param name="Pass">Execution pass associated with the evidence.</param>
        /// <param name="QueueAttempt">Queue claim attempt associated with the execution.</param>
        private sealed record TransformEvidenceExecutionInput(
            long IterationId,
            int Pass,
            int QueueAttempt);

        /// <summary>
        /// Authored iteration and pass for a file-evidence capture.
        /// </summary>
        /// <param name="IterationId">Iteration associated with the capture.</param>
        /// <param name="Pass">Execution pass associated with the capture.</param>
        private sealed record TransformEvidencePassInput(
            long IterationId,
            int Pass);

        /// <summary>
        /// Authored pass sequence for a two-stage execution workflow.
        /// </summary>
        /// <param name="FirstPass">Pass associated with the first stage.</param>
        /// <param name="SecondPass">Pass associated with the second stage.</param>
        private sealed record TransformEvidencePassSequenceInput(
            int FirstPass,
            int SecondPass);

        /// <summary>
        /// Builds the immutable repository seed used by the sequential evidence workflows.
        /// </summary>
        private static void BuildTransformEvidenceRepositorySeed(string seedRoot)
        {
            var repositoryDirectory = Path.Combine(seedRoot, "repo");
            var nestedTargetDirectory = Path.Combine(repositoryDirectory, "target");
            Directory.CreateDirectory(nestedTargetDirectory);
            RunGit(repositoryDirectory, "init");
            WriteTransformEvidenceBaseline(repositoryDirectory);
            WriteTransformEvidenceBaseline(nestedTargetDirectory);
            CommitAll(repositoryDirectory);
            CreateContractTransform(
                "Replace OldMethod with NewMethod.",
                Path.Combine(seedRoot, "state", "base"),
                new TargetCatalog {
                    Targets = [
                        new TargetEntry {
                            Id = "default",
                            LocalPath = repositoryDirectory
                        }
                    ]
                },
                workspaceRoot: repositoryDirectory);
        }

        /// <summary>
        /// Writes the two-file baseline used by one evidence target.
        /// </summary>
        private static void WriteTransformEvidenceBaseline(string targetDirectory)
        {
            Directory.CreateDirectory(targetDirectory);
            FileUtils.WriteFile(
                Path.Combine(targetDirectory, "file1.cs"),
                "public class A { public void OldMethod() { } }\n");
            FileUtils.WriteFile(
                Path.Combine(targetDirectory, "file2.cs"),
                "public class B { public void OldMethod() { } }\n");
        }

        /// <summary>
        /// Creates fresh transform state over the current workflow's private repository.
        /// </summary>
        private static TransformTestFixture CreateTransformEvidenceStageFixture(
            TransformTestFixture repository,
            TransformEvidenceWorkflowStage stage)
        {
            ArgumentNullException.ThrowIfNull(stage, nameof(stage));
            return CreateTransformEvidenceStageFixture(
                repository,
                stage.Id,
                stage.NestedWorkspace,
                stage.IsolatedWorkspace,
                stage.StateUnderWorkspace,
                stage.StateUnderTarget);
        }

        /// <summary>
        /// Creates fresh transform state over the current workflow's private repository.
        /// </summary>
        private static TransformTestFixture CreateTransformEvidenceStageFixture(
            TransformTestFixture repository,
            string stageId,
            bool nestedWorkspace = false,
            bool isolatedWorkspace = false,
            bool stateUnderWorkspace = false,
            bool stateUnderTarget = false)
        {
            ArgumentNullException.ThrowIfNull(repository, nameof(repository));
            ArgumentException.ThrowIfNullOrWhiteSpace(stageId, nameof(stageId));
            var repositoryDirectory = repository.WorkspaceDirectory;
            var workspaceDirectory = isolatedWorkspace
                ? Path.Combine(repositoryDirectory, ".evidence-workflows", stageId)
                : repositoryDirectory;
            var targetDirectory = nestedWorkspace
                ? Path.Combine(workspaceDirectory, "target")
                : workspaceDirectory;
            if (isolatedWorkspace) {
                WriteTransformEvidenceBaseline(targetDirectory);
            }
            var stateRoot = stateUnderTarget
                ? targetDirectory
                : stateUnderWorkspace
                ? Path.Combine(repositoryDirectory, ".compose-state")
                : Path.Combine(repository.RootDirectory, "state", stageId);
            var transform = CreateContractTransform(
                "Replace OldMethod with NewMethod.",
                stateRoot,
                new TargetCatalog {
                    Targets = [
                        new TargetEntry {
                            Id = "default",
                            LocalPath = targetDirectory
                        }
                    ]
                },
                workspaceRoot: workspaceDirectory);
            return new TransformTestFixture(
                repository.RootDirectory,
                workspaceDirectory,
                stateRoot,
                targetCatalogPath: null,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    ["default"] = targetDirectory
                },
                "default",
                transform);
        }

        /// <summary>
        /// Restores the private workflow repository to its immutable baseline.
        /// </summary>
        private static void ResetTransformEvidenceRepository(TransformTestFixture repository)
        {
            ArgumentNullException.ThrowIfNull(repository, nameof(repository));
            TestRunDiagnostics.ClearDatabasePools();
            RunGit(repository.WorkspaceDirectory, "reset --hard HEAD");
            RunGit(repository.WorkspaceDirectory, "clean -fd");
        }

        /// <summary>
        /// Appends one preserved scenario result to a sequential workflow digest.
        /// </summary>
        private static void AppendEvidenceWorkflowResult(
            StringBuilder results,
            string title,
            string output)
        {
            results.AppendLine($"# {title}");
            results.AppendLine(output);
        }

        /// <summary>
        /// Tests validation evidence resolves the latest result by id and command identity.
        /// </summary>
        private static string ExecuteTransformValidationEvidenceIdentity(
            MarkdownScenarioCase testCase)
        {
            var results = testCase.DeserializeInput<List<TransformValidationResult>>(
                "validation results");
            var probes = testCase.DeserializeInput<List<TransformContractValidation>>(
                "validation probes");
            var byId = TransformValidationEvidence.FindLatestValidationResult(
                results,
                probes[0]);
            var byCommand = TransformValidationEvidence.FindLatestValidationResult(
                results,
                probes[1]);
            var missing = TransformValidationEvidence.FindLatestValidationResult(
                results,
                probes[2]);
            var digest = new StringBuilder();
            digest.AppendLine($"ById={byId?.Output ?? "none"}");
            digest.AppendLine($"ByCommand={byCommand?.Output ?? "none"}");
            digest.AppendLine($"Missing={missing?.Output ?? "none"}");
            return digest.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that the control plane reruns missing validations and validations made stale by later changes.
        /// </summary>
        private async Task<string> ExecuteTransformValidationControlPlaneRerunsMissingAndStale(
            MarkdownScenarioCase testCase)
        {
            var contracts = testCase.DeserializeInput<List<TransformContractValidation>>(
                "validation contracts");
            var response = testCase.DeserializeInput<TransformValidationObservation>(
                "validation response");
            var executionPasses =
                testCase.DeserializeInput<TransformEvidencePassSequenceInput>(
                    "execution passes");
            var missing = CreateEngineFixture();
            var missingTransform = missing.Transform;
            var missingTarget = missingTransform.GetFirstTarget();
            SetContractValidations(missingTarget, contracts[0]);
            var missingRunner = new ScriptedValidationRunner(response);
            var missingClient = new ScriptedCopilotHost();
            missingClient.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = missing.Settings.WorkspaceDirectory,
                GitRoot = missing.Settings.WorkspaceDirectory,
                Branch = testCase.RequireString("missingBranch")
            });
            missingClient.OnNextSend(() => Task.CompletedTask);
            missingClient.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            missingClient.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            var missingOutcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                missingClient,
                missingTarget,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: executionPasses.FirstPass),
                eventSink: new TransformEventSink(missingTransform),
                validationRunner: missingRunner);
            TransformExecutionAgent.CompleteTargetPass(missingTarget, missingOutcome);
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var staleTransform = transform;
            var staleTarget = staleTransform.GetFirstTarget();
            SetContractValidations(staleTarget, contracts[1]);
            var staleObservation = testCase.DeserializeInput<TransformValidationObservation>(
                "stale validation") with {
                TargetId = staleTarget.Id,
                WorkingDirectory = staleTarget.WorkspaceDirectory
            };
            TransformDatabase.Open(staleTransform.DatabaseFilePath).RecordValidationObservation(
                staleTransform,
                staleTarget,
                staleObservation);
            var staleRunner = new ScriptedValidationRunner(response);
            var staleClient = new ScriptedCopilotHost();
            staleClient.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = testCase.RequireString("staleBranch")
            });
            staleClient.OnNextSend(() => {
                FileUtils.WriteFile(
                    file1,
                    testCase.RequireInput("source final").Text + "\n");
                return Task.CompletedTask;
            });
            staleClient.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            var staleDiff = testCase.DeserializeInput<WorkspaceDiffResult>("workspace diff");
            staleClient.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = staleDiff.RequestedMode,
                Mode = staleDiff.Mode,
                BaseBranch = staleDiff.BaseBranch,
                Changes = [
                    new WorkspaceDiffFileChange {
                        Path = testCase.RequireString("stalePath"),
                        ChangeType = "modified",
                        Diff = testCase.RequireInput("diff stale").Text
                    }
                ]
            });
            var staleOutcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                staleClient,
                staleTarget,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: executionPasses.SecondPass),
                eventSink: new TransformEventSink(staleTransform),
                validationRunner: staleRunner);
            TransformExecutionAgent.CompleteTargetPass(staleTarget, staleOutcome);
            var results = new StringBuilder();
            results.AppendLine($"# MissingRunnerCalls={string.Join(",", missingRunner.Calls)}");
            results.AppendLine($"MissingHadChanges={missingOutcome.HadChanges}");
            AppendValidationEvidenceSummary(results, "Missing", missingTransform, missingTarget);
            results.AppendLine($"# StaleRunnerCalls={string.Join(",", staleRunner.Calls)}");
            results.AppendLine($"StaleHadChanges={staleOutcome.HadChanges}");
            AppendValidationEvidenceSummary(results, "Stale", staleTransform, staleTarget);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that validation freshness follows source revisions instead of persistence timestamps.
        /// </summary>
        private string ExecuteTransformValidationFreshnessUsesSourceRevision(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            SetContractValidations(
                target,
                testCase.DeserializeInput<TransformContractValidation>("validation contract"));
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var observation = testCase.DeserializeInput<TransformValidationObservation>(
                "validation observation") with {
                TargetId = target.Id,
                WorkingDirectory = target.WorkspaceDirectory
            };
            database.RecordValidationObservation(
                transform,
                target,
                observation);
            var passUpdates = testCase.DeserializeInput<List<TargetPassUpdate>>("pass updates");
            TargetPassUpdate BindPaths(TargetPassUpdate update) =>
                update with {
                    ChangedFiles = [.. update.ChangedFiles.Select(file =>
                        new FileTransform(
                            fixture.File(file.FilePath),
                            file.ChangeType,
                            file.OldPath,
                            file.EvidenceCaptureId))]
                };
            database.RecordTargetPass(
                transform,
                target,
                BindPaths(passUpdates[0]));
            var sameRevisionDecision = TransformDecisionAgent.BuildExecutionDecisionPackage(target);
            database.RecordTargetPass(
                transform,
                target,
                BindPaths(passUpdates[1]));
            var laterRevisionDecision = TransformDecisionAgent.BuildExecutionDecisionPackage(target);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var results = new StringBuilder();
            AppendValidationRevisionDecisionSummary(results, "SameRevision", sameRevisionDecision);
            AppendValidationRevisionDecisionSummary(results, "LaterRevision", laterRevisionDecision);
            AppendValidationEvidenceSummary(results, "Persisted", transform, target);
            results.AppendLine($"LastChangeAfterValidation={snapshot.State.LastChangeAt > snapshot.State.LastValidationAt}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that process-backed validation preserves quotes inside contract shell commands.
        /// </summary>
        private async Task<string> ExecuteTransformValidationProcessRunnerPreservesShellQuotes(
            MarkdownScenarioCase testCase)
        {
            var scriptPath = GetScenarioFilePath(
                testCase,
                "directory with spaces/probe.ps1");
            var workspaceDirectory = Path.GetDirectoryName(scriptPath)
                ?? throw new InvalidDataException(
                    "Validation script workspace was not found.");
            var target = new TransformTarget {
                Id = "validation-shell-quotes",
                WorkspaceDirectory = workspaceDirectory,
                WorkspaceRoot = workspaceDirectory
            };
            var argument = testCase.RequireString("argument");
            var validation = testCase.DeserializeInput<TransformContractValidation>(
                "validation contract") with {
                Command = $"pwsh -NoProfile -File \"{scriptPath}\" \"{argument}\""
            };
            var execution =
                testCase.DeserializeInput<TransformEvidencePassInput>(
                    "execution coordinates");
            var observation = await ProcessTransformValidationRunner.Instance.RunAsync(
                iterationId: execution.IterationId,
                target,
                validation,
                pass: execution.Pass,
                captureSource: "test",
                logger: null,
                cancellationToken: CancellationToken.None);
            return $"""
                Status={observation.Status}
                ExitCode={observation.ExitCode}
                OutputContainsSpacedArgument={observation.Output.Contains($"probe:{argument}", StringComparison.Ordinal)}
                ActualCommandHasDoubleQuote={observation.ActualCommand.Contains('"')}
                """;
        }

        /// <summary>
        /// Tests workspace-diff capture, filtering, persistence, and projection metadata.
        /// </summary>
        private async Task<string> ExecuteTransformWorkspaceDiffEvidenceCapture(
            TransformTestFixture fixture,
            MarkdownScenarioCase testCase)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var capture = testCase.DeserializeInput<TransformEvidenceCaptureMetadata>(
                "capture metadata");
            var file1 = fixture.File(capture.FilePath);
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                    ? capture.WindowsWorkspacePath
                    : capture.UnixWorkspacePath,
                Cwd = settings.WorkspaceDirectory,
                Branch = capture.Branch
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(
                    file1,
                    testCase.RequireInput("source capture file1 after").Text + "\n");
                return Task.CompletedTask;
            });
            var diffs = testCase.DeserializeInput<List<WorkspaceDiffResult>>(
                "capture workspace diffs");
            var changes = testCase.DeserializeInput<List<WorkspaceDiffFileChange>>(
                "capture workspace changes");
            client.OnNextWorkspaceDiff(diffs[0]);
            client.OnNextWorkspaceDiff(diffs[1] with {
                Changes = [
                    changes[0] with { Diff = testCase.RequireInput("diff capture file1").Text + "\n" },
                    changes[1] with { Diff = testCase.RequireInput("diff capture file2").Text + "\n" },
                    changes[2] with { Diff = testCase.RequireInput("diff capture unrelated").Text + "\n" }
                ]
            });
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: capture.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var results = new StringBuilder();
            results.AppendLine("# Outcome");
            results.AppendLine($"HadChanges={outcome.HadChanges}");
            results.AppendLine($"ChangedFiles={outcome.ChangedFiles.Count}");
            results.AppendLine($"Summary={outcome.Summary}");
            AppendExecutionAgentSessionEventSummary(results, transform, target);
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("capture patterns"));
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.MaterializeTargetEditGroups(transform, target);
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var statusTarget = service.ListTransformTargets(transform.Name)
                .Single(item => item.TargetId == target.Id);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            results.AppendLine("# Snapshot");
            results.AppendLine($"FileEvidenceStatus={snapshot.FileEvidenceCapture?.Status ?? "none"}");
            results.AppendLine($"FileEvidenceChanges={snapshot.FileEvidenceCapture?.Changes.Count ?? 0}");
            results.AppendLine($"FileEvidenceHealth={snapshot.FileEvidenceHealth?.Status ?? "none"}");
            results.AppendLine($"PatternInstances={snapshot.PatternInstances.Count}");
            results.AppendLine($"PatternOccurrences={snapshot.PatternInstances.Sum(instance => instance.Occurrences.Count)}");
            results.AppendLine(
                $"PatternStatuses={string.Join(",", snapshot.PatternInstances
                    .GroupBy(instance => instance.Status, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"))}");
            results.AppendLine($"StatusLatestEvidenceFiles={statusTarget.FileEvidenceHealth?.ChangedFileCount ?? 0}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that pre-analysis records pattern and original issue shapes while classification records diff shapes.
        /// </summary>
        private string ExecuteTransformShapeStoreRecordsPatternsAndIssues(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var filePath = fixture.File("file1.cs");
            var insertionFilePath = fixture.File("file2.cs");
            FileUtils.WriteFile(filePath, testCase.RequireInput("file file1.cs").Text);
            FileUtils.WriteFile(insertionFilePath, testCase.RequireInput("file file2.cs").Text);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var issueCaptures = testCase.DeserializeInput<List<TransformIssueCapture>>(
                    "issue captures")
                .Select(capture => capture with {
                    Records = [.. capture.Records.Select(record => record with {
                        TargetId = target.Id,
                        FilePath = fixture.File(record.FilePath)
                    })],
                    Issues = [.. capture.Issues.Select(issue => issue with {
                        TargetId = target.Id,
                        FilePath = fixture.File(issue.FilePath)
                    })]
                })
                .ToArray();
            var recordedIssueCaptures = database.RecordScopeIssueCaptures(
                transform, transform.ContractMetadata, issueCaptures);
            TransformCodeShapeStore.RecordIssueShapes(
                database,
                transform,
                recordedIssueCaptures);
            var originalIssueShapeKey = database.LoadIssueCaptureCodeShapes(
                    transform,
                    [target.Id])
                [new TransformIssueCaptureShapeKey(
                    recordedIssueCaptures[0].CaptureId,
                    1)]
                .Shapes
                .Single(shape => shape.Name == CodeShapeNames.Concrete)
                .Key;
            database.PersistCodeShapes(
                transform,
                [new TransformCodeShapeSubjectRow("unselected-issue-subject", "csharp")],
                [new TransformCodeShapeRow(
                    "unselected-issue-subject",
                    CodeShapeNames.Concrete,
                    "unselected-issue-key",
                    "UnselectedIssue")],
                [new TransformCodeShapeBinding(
                    TransformCodeShapeRoles.IssueLocation,
                    "unselected-capture",
                    1,
                    null,
                    "unselected-issue-subject")]);
            var authoredFileEvidence =
                DeserializeAuthoredFileEvidenceCapture(testCase, "file evidence");
            var fileEvidence = authoredFileEvidence with {
                TargetId = target.Id,
                Changes = [.. authoredFileEvidence.Changes.Select(change => change with {
                    Path = fixture.File(change.Path),
                    Diff = testCase.RequireInput($"diff {change.Path}").Text
                })]
            };
            database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(fileEvidence),
                    HadChanges = true,
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var authoredIssueEvidence =
                testCase.DeserializeInput<TransformIssueEvidenceCapture>("issue evidence");
            database.RecordIssueEvidenceCapture(
                transform,
                authoredIssueEvidence with {
                    IssueCaptureId = recordedIssueCaptures[0].CaptureId,
                    FileEvidenceCaptureId = fileEvidence.CaptureId,
                    TargetId = target.Id,
                    ExecutionRevision = snapshot.ExecutionRevision,
                    Rows = [.. authoredIssueEvidence.Rows.Select(row => row with {
                            TargetId = target.Id,
                            IssueCaptureId = recordedIssueCaptures[0].CaptureId,
                            FilePath = fixture.File(row.FilePath)
                        })]
                });
            var classification = database.MaterializeTargetEditGroups(transform, target);
            TransformService.EmitMechanicalClassificationCompleted(
                new TransformEventSink(transform),
                target,
                classification,
                "completed",
                "shape-store",
                1,
                1);
            var classifiedState = database.LoadTargetExecutionSnapshot(transform, target.Id).State;
            var classifiedInstanceIds = database.LoadTargetExecutionSnapshot(transform, target.Id)
                .PatternInstances
                .Select(instance => instance.InstanceId)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            database.SaveTargetExecutionState(transform, target, classifiedState);
            database.SaveTargetExecutionState(transform, target, classifiedState);
            var statusOnlyInstanceIds = database.LoadTargetExecutionSnapshot(transform, target.Id)
                .PatternInstances
                .Select(instance => instance.InstanceId)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            var issueShapes = database.LoadIssueCaptureCodeShapes(
                transform,
                [target.Id]);
            var persistedIssueShape = issueShapes[new TransformIssueCaptureShapeKey(
                recordedIssueCaptures[0].CaptureId,
                1)];
            var hasInsertionOnlyIssueShape = issueShapes.ContainsKey(new TransformIssueCaptureShapeKey(
                recordedIssueCaptures[0].CaptureId,
                3));
            var hasUnselectedIssueShape = issueShapes.ContainsKey(new TransformIssueCaptureShapeKey(
                "unselected-capture",
                1));
            var caseInsensitiveSources = database.LoadIssueEvidenceSources(
                transform,
                [target.Id.ToUpperInvariant()],
                "CS0000");
            var correlationReport = database.LoadTransformCorrelationReport(transform);
            var issueFactIds = correlationReport.Edges
                .Where(edge => string.Equals(
                        edge.EvidenceKind,
                        TransformEvidenceKinds.Issue,
                        StringComparison.Ordinal)
                    && string.Equals(edge.EvidenceId, "issue-1", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(edge.FactId))
                .Select(edge => edge.FactId)
                .Distinct(StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal);
            var patternFindFactIds = correlationReport.Edges
                .Where(edge => string.Equals(
                        edge.EvidenceKind,
                        TransformEvidenceKinds.Pattern,
                        StringComparison.Ordinal)
                    && string.Equals(edge.EvidenceId, "rename-oldmethod", StringComparison.Ordinal)
                    && string.Equals(
                        edge.EvidenceRole,
                        ChangePatternRules.FindFormName,
                        StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(edge.FactId))
                .Select(edge => edge.FactId)
                .Distinct(StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal);
            var sharedIssuePatternFacts = issueFactIds
                .Intersect(patternFindFactIds, StringComparer.Ordinal)
                .ToList();
            var results = new StringBuilder();
            var caseInsensitiveSource = caseInsensitiveSources.Count > 0
                ? caseInsensitiveSources[0]
                : null;
            using (var shapeConnection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}")) {
                shapeConnection.Open();
                static long Scalar(SqliteConnection connection, string sql)
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = sql;
                    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                static string ScalarText(SqliteConnection connection, string sql)
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = sql;
                    return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                results.AppendLine("# Shapes");
                results.AppendLine(
                    $"IssueSourceCaseInsensitive={caseInsensitiveSources.Count}/" +
                    $"{caseInsensitiveSource?.Records.Count ?? 0}/" +
                    $"{caseInsensitiveSource?.Issues.Count ?? 0}");
                results.AppendLine($"ShapeSubjects={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_subjects")}");
                results.AppendLine($"ShapeRows={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shapes")}");
                results.AppendLine($"PatternFindBindings={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_bindings WHERE role = 'pattern-find'")}");
                results.AppendLine($"PatternEnsureBindings={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_bindings WHERE role = 'pattern-ensure'")}");
                results.AppendLine($"IssueLocationBindings={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_bindings WHERE role = 'issue-location'")}");
                results.AppendLine($"ScopedIssueBindings={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_bindings WHERE role = 'issue-location' AND target_id IS NOT NULL")}");
                results.AppendLine($"IssueSourceTextRows={Scalar(shapeConnection, "SELECT COUNT(*) FROM issues WHERE source_text IS NOT NULL")}");
                results.AppendLine($"ChangeFactEdges={Scalar(shapeConnection, "SELECT COUNT(*) FROM edit_evidence WHERE method = 'change-fact-correlation'")}");
                results.AppendLine(
                    $"ChangeFactRole={ScalarText(shapeConnection, "SELECT evidence_role FROM edit_evidence WHERE method = 'change-fact-correlation' LIMIT 1")}");
                results.AppendLine(
                    $"PersistedIssueMatches={Scalar(shapeConnection, "SELECT COUNT(*) FROM edit_evidence WHERE evidence_kind = 'issue' AND method = 'change-fact-correlation'")}");
                results.AppendLine(
                    $"IssuePatternSharedFacts={sharedIssuePatternFacts.Count} " +
                    $"Consistent={issueFactIds.SetEquals(patternFindFactIds)}");
                results.AppendLine(
                    $"IssueShapeSets={issueShapes.Count} language={persistedIssueShape.Language} " +
                    $"names={string.Join(",", persistedIssueShape.Shapes.Select(shape => shape.Name))}");
                results.AppendLine(
                    $"OriginalIssueShapePreserved={originalIssueShapeKey == persistedIssueShape.Shapes.Single(shape => shape.Name == CodeShapeNames.Concrete).Key}");
                results.AppendLine($"InsertionOnlyIssueShape={hasInsertionOnlyIssueShape}");
                results.AppendLine($"UnselectedIssueShape={hasUnselectedIssueShape}");
                results.AppendLine(
                    $"StatusOnlyInstancesPreserved={classifiedInstanceIds.SequenceEqual(statusOnlyInstanceIds)}");
                results.AppendLine(
                    $"AuthoritativeFactEdges={correlationReport.Edges.Count(edge =>
                        string.Equals(edge.Method, TransformEvidenceCorrelationMethods.ChangeFactCorrelation, StringComparison.Ordinal))}");
                results.AppendLine($"HasCoreShapes={Scalar(shapeConnection, "SELECT COUNT(DISTINCT name) FROM code_shapes WHERE name IN ('abstract', 'syntax', 'concrete')") == 3}");
                var sourceChangingCapture = DeserializeAuthoredFileEvidenceCapture(
                    testCase,
                    "source changing file evidence") with {
                    TargetId = target.Id
                };
                database.RecordTargetPass(
                    transform,
                    target,
                    testCase.DeserializeInput<TargetPassUpdate>("source changing pass") with {
                        FileEvidenceCapture = sourceChangingCapture,
                        CurrentFileEvidenceCapture = sourceChangingCapture
                    });
                results.AppendLine(
                    $"SourceChangeClearsCurrentInstances={database.LoadTargetExecutionSnapshot(transform, target.Id).PatternInstances.Count == 0}");
                var sourceRevision = database.LoadTargetExecutionSnapshot(transform, target.Id)
                    .State
                    .SourceRevision;
                results.AppendLine(
                    $"SourceChangeCarriesForwardInstances={Scalar(shapeConnection, $"SELECT COUNT(*) FROM pattern_change_instance WHERE source_revision = {sourceRevision}") > 0}");
                transform.SaveTransformPatterns([]);
                database.MaterializeTargetEditGroups(transform, target);
                results.AppendLine($"PatternBindingsAfterClear={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_bindings WHERE role LIKE 'pattern-%'")}");
                results.AppendLine($"SubjectsAfterClear={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shape_subjects")}");
                results.AppendLine($"ShapesAfterClear={Scalar(shapeConnection, "SELECT COUNT(*) FROM code_shapes")}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests scoped git-backed workspace diff capture covers tracked edits, renames, and untracked files.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffScopedNamesFirstCapturesTrackedAndUntrackedPaths(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage,
            MarkdownScenarioCase testCase)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            transform.QueueState = transform.QueueState with {
                IterationId = stage.IterationId
            };
            var target = fixture.Target;
            var targetRoot = Path.GetDirectoryName(file1);
            var createdPath = Path.Combine(targetRoot, "created.cs");
            var renamedPath = Path.Combine(targetRoot, "renamed.cs");
            FileUtils.WriteFile(
                Path.Combine(settings.WorkspaceDirectory, ".git", "info", "attributes"),
                testCase.RequireInput("source scoped attributes").Text);
            var cleanWorkspaceChanges = TransformFileEvidence.CreateWorkspaceChangeProvider(target);
            await cleanWorkspaceChanges.CaptureBaselineAsync(CancellationToken.None);
            FileUtils.WriteFile(file1, DecodeScenarioLineEndings(testCase.RequireInput("source scoped file1").Text));
            FileUtils.WriteFile(createdPath, DecodeScenarioLineEndings(testCase.RequireInput("source scoped created").Text));
            RunGit(settings.WorkspaceDirectory, $"mv \"{Path.GetRelativePath(settings.WorkspaceDirectory, file2).Replace('\\', '/')}\" \"{Path.GetRelativePath(settings.WorkspaceDirectory, renamedPath).Replace('\\', '/')}\"");
            var cleanBaselineChanges = (await cleanWorkspaceChanges.DetectChangesAsync(CancellationToken.None)).ChangedPaths;
            var client = new MockCopilotHost(CreateWorkspaceInfo(settings.WorkspaceDirectory, "feature/scoped-names-first"));
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "scoped-names-first-session");
            var eventSink = new TransformEventSink(transform);
            var captureScope = new TransformFileEvidence.WorkspaceDiffCaptureScope {
                ConcreteCapturePaths = [
                    Path.GetRelativePath(target.WorkspaceDirectory, file1),
                    Path.GetRelativePath(target.WorkspaceDirectory, file2),
                    Path.GetRelativePath(target.WorkspaceDirectory, createdPath),
                    Path.GetRelativePath(target.WorkspaceDirectory, renamedPath)
                ]
            };
            var finalDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: eventSink,
                pass: stage.Pass,
                queueItemId: "queue-git-capture",
                queueAttempt: stage.QueueAttempt,
                phase: "final",
                required: true,
                captureScope: captureScope,
                cancellationToken: CancellationToken.None);
            var capture = await TransformFileEvidence.CaptureDeltaAsync(
                session,
                iterationId: stage.IterationId,
                target,
                baselineDiff: CreateEmptyWorkspaceDiff(),
                finalDiff,
                pass: stage.Pass,
                cancellationToken: CancellationToken.None);
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = new DateTime(2026, 6, 2, 10, 0, 0, DateTimeKind.Utc),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                    HadChanges = TransformFileEvidence.ToChangedFiles(capture).Count > 0,
                    PassSummary = "Recorded scoped git evidence.",
                    FileEvidenceCapture = capture,
                    CurrentFileEvidenceCapture = capture
                });
            var reusableCurrentDiffs = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadTransformCurrentFileDiffs(transform, target.Id, includePatchContent: true);
            var reusedDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: eventSink,
                pass: stage.Pass,
                queueItemId: "queue-git-capture",
                queueAttempt: stage.QueueAttempt,
                phase: "final-reuse",
                required: true,
                captureScope: captureScope,
                reusableCurrentDiffs: reusableCurrentDiffs,
                cancellationToken: CancellationToken.None);
            var dirtyWorkspaceChanges = TransformFileEvidence.CreateWorkspaceChangeProvider(target);
            await dirtyWorkspaceChanges.CaptureBaselineAsync(CancellationToken.None);
            FileUtils.WriteFile(file1, "public class A { public void NewerMethod() { } }\n");
            var dirtyBaselineChanges = (await dirtyWorkspaceChanges.DetectChangesAsync(CancellationToken.None)).ChangedPaths;
            _ = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: eventSink,
                pass: stage.Pass,
                queueItemId: "queue-git-capture",
                queueAttempt: stage.QueueAttempt,
                phase: "final-refresh",
                required: true,
                captureScope: captureScope,
                reusableCurrentDiffs: reusableCurrentDiffs,
                cancellationToken: CancellationToken.None);
            var results = new StringBuilder();
            results.AppendLine($"SessionDiffCalls={client.DiffWorkspaceCallCount}");
            results.AppendLine($"CleanBaselineChanges={string.Join(",", cleanBaselineChanges)}");
            results.AppendLine($"DirtyBaselineChanges={string.Join(",", dirtyBaselineChanges)}");
            results.AppendLine($"FinalMode={finalDiff.Mode}");
            results.AppendLine($"FinalChanges={finalDiff.Changes.Count}");
            foreach (var change in finalDiff.Changes.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {change.Path}: Old={change.OldPath ?? "null"}, Type={change.ChangeType}, HasDiff={!string.IsNullOrWhiteSpace(change.Diff)}");
                if (change.Path is "file1.cs" or "created.cs") {
                    var addedLines = new List<string>();
                    foreach (var line in change.Diff.Split('\n')) {
                        if (line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal)) {
                            addedLines.Add(line[1..]);
                        }
                    }
                    var stored = reusableCurrentDiffs.Single(file => Path.GetFileName(file.FilePath) == change.Path);
                    var reused = reusedDiff.Changes.Single(file => file.Path == change.Path);
                    results.AppendLine($"    RawAdded={JsonSerializer.Serialize(addedLines)}");
                    results.AppendLine($"    StoredPatchMatches={change.Diff == stored.RawPatch}");
                    results.AppendLine($"    ReusedPatchMatches={change.Diff == reused.Diff}");
                }
            }
            foreach (var evt in TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform, targetId: target.Id)
                .Where(evt => ReadEventStringAttribute(evt, "phase") is "final-reuse" or "final-refresh")
                .OrderBy(evt => evt.Sequence)) {
                results.AppendLine(
                    $"{ReadEventStringAttribute(evt, "phase")}: Reused={ReadEventIntAttribute(evt, "reusedDiffCount")} Generated={ReadEventIntAttribute(evt, "generatedDiffCount")}");
            }
            AppendWorkspaceDiffLifecycleSummary(results, transform, target, settings.WorkspaceDirectory);
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests in-progress current diffs replace only dirty paths, hide stale overlays, and remove reverted rows.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkingCurrentDiffProjection(
            TransformTestFixture fixture,
            MarkdownScenarioCase testCase)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var input = testCase.DeserializeInput<TransformWorkingProjectionInput>(
                "working projection");
            var file1 = fixture.File(input.File1);
            var file2 = fixture.File(input.File2);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>(
                    "working projection patterns"));
            transform.QueueState = transform.QueueState with { IterationId = input.IterationId };
            var target = fixture.Target;
            FileUtils.WriteFile(
                file1,
                testCase.RequireInput("source working file1 captured").Text + "\n");
            FileUtils.WriteFile(
                file2,
                testCase.RequireInput("source working file2 captured").Text + "\n");
            var paths = new[] { file1, file2 };
            var captured = await TransformFileEvidence.CaptureWorkingCurrentAsync(
                iterationId: input.IterationId,
                target,
                pass: input.FirstPass,
                paths,
                CancellationToken.None);
            captured = captured with {
                Status = TransformFileEvidence.StatusCaptured
            };
            var database = fixture.Database;
            var passUpdate = testCase.DeserializeInput<TargetPassUpdate>(
                "working projection pass");
            database.RecordTargetPass(
                transform,
                target,
                passUpdate with {
                    FileEvidenceCapture = captured,
                    CurrentFileEvidenceCapture = captured
                });
            database.MaterializeTargetEditGroups(transform, target);
            var instanceIds = database.LoadTargetExecutionSnapshot(transform, target.Id)
                .PatternInstances
                .Select(instance => instance.InstanceId)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            database.SaveTargetExecutionState(
                transform,
                target,
                database.LoadTargetExecutionSnapshot(transform, target.Id).State);
            var statusOnlyInstanceIds = database.LoadTargetExecutionSnapshot(transform, target.Id)
                .PatternInstances
                .Select(instance => instance.InstanceId)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            database.MarkCurrentFileDiffOverlaysReady(transform, target, claim: null);
            var dataRoot = TransformDataPaths.GetOwningWorkspaceStateDirectory(transform.StateDirectory);
            var service = new TransformService(settings, dataRoot);
            var results = new StringBuilder();
            results.AppendLine(
                $"StatusOnlyInstancesPreserved={instanceIds.SequenceEqual(statusOnlyInstanceIds)}");
            AppendWorkingProjectionStage(results, "captured", service, transform);
            FileUtils.WriteFile(
                file1,
                testCase.RequireInput("source working file1 refreshed").Text + "\n");
            var working = await TransformFileEvidence.CaptureWorkingCurrentAsync(
                iterationId: input.IterationId,
                target,
                pass: input.SecondPass,
                [file1],
                CancellationToken.None);
            database.RefreshWorkingCurrentFileDiffs(transform, target, [file1], working, claim: null);
            database.MaterializeTargetEditGroups(transform, target);
            AppendWorkingProjectionStage(results, "working", service, transform);
            FileUtils.WriteFile(
                file1,
                testCase.RequireInput("source working file1 reverted").Text + "\n");
            var reverted = await TransformFileEvidence.CaptureWorkingCurrentAsync(
                iterationId: input.IterationId,
                target,
                pass: input.SecondPass,
                [file1],
                CancellationToken.None);
            database.RefreshWorkingCurrentFileDiffs(transform, target, [file1], reverted, claim: null);
            database.MaterializeTargetEditGroups(transform, target);
            AppendWorkingProjectionStage(results, "reverted", service, transform);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests git-backed workspace diff capture excludes configured transform state when it lives under the workspace.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffExcludesRepoLocalStateRoot(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var repoDir = fixture.WorkspaceDirectory;
            var file1 = fixture.File("file1.cs");
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            FileUtils.WriteFile(file1, "public class A { public void NewMethod() { } }\n");
            FileUtils.WriteFile(Path.Combine(transform.StateDirectory, "workspace.json"), "{}\n");
            var client = new MockCopilotHost(CreateWorkspaceInfo(repoDir, "feature/state-exclude"));
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "state-exclude-session");
            var captureScope = new TransformFileEvidence.WorkspaceDiffCaptureScope {
                ConcreteCapturePaths = ["file1.cs"]
            };
            var finalDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: new TransformEventSink(transform),
                pass: stage.Pass,
                queueItemId: "queue-state-exclude",
                queueAttempt: stage.QueueAttempt,
                phase: "final",
                required: true,
                captureScope: captureScope,
                cancellationToken: CancellationToken.None);
            var results = new StringBuilder();
            results.AppendLine($"StateUnderWorkspace={PathUtils.IsUnderDirectory(transform.StateDirectory, repoDir)}");
            results.AppendLine($"FinalMode={finalDiff.Mode}");
            results.AppendLine($"FinalChanges={finalDiff.Changes.Count}");
            foreach (var change in finalDiff.Changes.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {change.Path}: Type={change.ChangeType}, HasDiff={!string.IsNullOrWhiteSpace(change.Diff)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests included initialized submodules contribute recursively prefixed file changes.
        /// </summary>
        private async Task<string> ExecuteTransformWorkspaceDiffCapturesIncludedRecursiveSubmodules(
            TransformTestFixture fixture,
            MarkdownScenarioCase testCase,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var target = transform.GetFirstTarget();
            transform.QueueState = transform.QueueState with {
                IterationId = stage.IterationId
            };
            target.FilterSettings = target.FilterSettings with { ExcludeNestedRepos = false };
            var fixtureRoot = Path.GetDirectoryName(settings.WorkspaceDirectory);
            var grandchildSource = Path.Combine(fixtureRoot, "grandchild-source");
            Directory.CreateDirectory(grandchildSource);
            RunGit(grandchildSource, "init");
            FileUtils.WriteFile(
                Path.Combine(grandchildSource, "grandchild.txt"),
                File.ReadAllText(GetScenarioFilePath(
                    testCase,
                    "grandchild-source/grandchild.txt")));
            CommitAll(grandchildSource);
            var childSource = Path.Combine(fixtureRoot, "child-source");
            Directory.CreateDirectory(childSource);
            RunGit(childSource, "init");
            FileUtils.WriteFile(
                Path.Combine(childSource, "child.txt"),
                File.ReadAllText(GetScenarioFilePath(
                    testCase,
                    "child-source/child.txt")));
            CommitAll(childSource);
            RunGit(
                childSource,
                $"-c protocol.file.allow=always submodule add \"{grandchildSource}\" nested/grandchild");
            CommitAll(childSource);
            RunGit(
                settings.WorkspaceDirectory,
                $"-c protocol.file.allow=always submodule add \"{childSource}\" modules/child");
            CommitAll(settings.WorkspaceDirectory);
            RunGit(
                settings.WorkspaceDirectory,
                "-c protocol.file.allow=always submodule update --init --recursive");
            var workspaceChanges = TransformFileEvidence.CreateWorkspaceChangeProvider(target);
            await workspaceChanges.CaptureBaselineAsync(CancellationToken.None);
            FileUtils.WriteFile(
                Path.Combine(settings.WorkspaceDirectory, "modules", "child", "child.txt"),
                testCase.RequireInput("source child changed").Text);
            FileUtils.WriteFile(
                Path.Combine(
                    settings.WorkspaceDirectory,
                    "modules",
                    "child",
                    "nested",
                    "grandchild",
                    "grandchild.txt"),
                testCase.RequireInput("source grandchild changed").Text);
            var detected = await workspaceChanges.DetectChangesAsync(CancellationToken.None);
            var client = new MockCopilotHost(CreateWorkspaceInfo(
                settings.WorkspaceDirectory,
                "feature/included-submodules"));
            await using var session = await client.CreateOrResumeSessionAsync(
                sessionId: "included-submodules-session");
            var finalDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: new TransformEventSink(transform),
                pass: stage.Pass,
                queueItemId: "queue-included-submodules",
                queueAttempt: stage.QueueAttempt,
                phase: "final",
                required: true,
                captureScope: TransformFileEvidence.CreateWorkspaceDiffCaptureScope(
                    target,
                    observedWritePaths: [],
                    workspaceChanges: detected),
                cancellationToken: CancellationToken.None);
            var unchangedWorkspaceChanges = TransformFileEvidence.CreateWorkspaceChangeProvider(target);
            await unchangedWorkspaceChanges.CaptureBaselineAsync(CancellationToken.None);
            var unchangedDetected = await unchangedWorkspaceChanges.DetectChangesAsync(CancellationToken.None);
            var unchangedPathCount = unchangedDetected.ChangedPaths.Count;
            var results = new StringBuilder();
            results.AppendLine($"Detected={string.Join(",", detected.ChangedPaths)}");
            results.AppendLine($"CurrentNested={string.Join(",", detected.CurrentGitChanges.Select(change => change.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))}");
            results.AppendLine($"FinalChanges={finalDiff.Changes.Count}");
            foreach (var change in finalDiff.Changes.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  {change.Path}: Type={change.ChangeType}, HasDiff={!string.IsNullOrWhiteSpace(change.Diff)}");
            }
            results.AppendLine($"UnchangedSecondPassChanges={unchangedPathCount}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests scoped git capture omits changed files outside its candidate paths.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffScopedCaptureOmitsUnscopedChanges(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            transform.QueueState = transform.QueueState with {
                IterationId = stage.IterationId
            };
            var target = transform.GetFirstTarget();
            FileUtils.WriteFile(file1, "public class A { public void NewMethod() { } }\n");
            FileUtils.WriteFile(file2, "public class B { public void CollateralChange() { } }\n");
            var client = new MockCopilotHost(CreateWorkspaceInfo(settings.WorkspaceDirectory, "feature/scoped-default"));
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "scoped-default-session");
            var finalDiff = await TransformFileEvidence.CaptureWorkspaceDiffSnapshotAsync(
                session,
                target,
                eventSink: new TransformEventSink(transform),
                pass: stage.Pass,
                queueItemId: "queue-scoped-default",
                queueAttempt: stage.QueueAttempt,
                phase: "final",
                required: true,
                captureScope: new TransformFileEvidence.WorkspaceDiffCaptureScope {
                    ConcreteCapturePaths = [
                        Path.GetRelativePath(target.WorkspaceDirectory, file1)
                    ],
                    PolicyFilterPaths = [
                        "**/*.cs",
                    ]
                },
                cancellationToken: CancellationToken.None);
            var results = new StringBuilder();
            results.AppendLine($"FinalChanges={finalDiff.Changes.Count}");
            foreach (var change in finalDiff.Changes.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {change.Path}: Type={change.ChangeType}");
            }
            AppendWorkspaceDiffLifecycleSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests read-only permission activity records a no-write skip instead of diffing the workspace.
        /// </summary>
        private async Task<string> ExecuteTransformExecutionReadOnlyPermissionSkipsWorkspaceDiff(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture(externalState: true);
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var execution =
                testCase.DeserializeInput<TransformEvidenceExecutionInput>(
                    "execution coordinates");
            transform.QueueState = transform.QueueState with {
                IterationId = execution.IterationId
            };
            var target = transform.GetFirstTarget();
            var command = testCase.RequireString("command");
            var client = new MockCopilotHost(CreateWorkspaceInfo(
                settings.WorkspaceDirectory,
                testCase.RequireString("branch"))) {
                SendAction = (_, onSessionEvent, _) => {
                    onSessionEvent?.Invoke(CreatePermissionEvent(command, mayWrite: false, status: "completed"));
                    return Task.CompletedTask;
                }
            };
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    execution.Pass),
                queueItemId: testCase.RequireString("queueItemId"),
                queueAttempt: execution.QueueAttempt,
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var results = new StringBuilder();
            results.AppendLine($"HadChanges={outcome.HadChanges}");
            results.AppendLine($"ChangedFiles={outcome.ChangedFiles.Count}");
            results.AppendLine($"SessionDiffCalls={client.DiffWorkspaceCallCount}");
            AppendWorkspaceDiffLifecycleSummary(results, transform, target, settings.WorkspaceDirectory);
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests target-scoped Git reconciliation captures a path written by an opaque shell command.
        /// </summary>
        private async Task<string> ExecuteTransformExecutionCapturesOpaqueShellWrite(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture(externalState: true);
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var execution =
                testCase.DeserializeInput<TransformEvidenceExecutionInput>(
                    "execution coordinates");
            transform.QueueState = transform.QueueState with {
                IterationId = execution.IterationId
            };
            var target = transform.GetFirstTarget();
            var command = testCase.RequireString("command");
            var client = new MockCopilotHost(CreateWorkspaceInfo(
                settings.WorkspaceDirectory,
                testCase.RequireString("branch"))) {
                SendAction = (_, onSessionEvent, _) => {
                    onSessionEvent?.Invoke(CreatePermissionEvent(command, mayWrite: true, status: "completed"));
                    FileUtils.WriteFile(
                        file1,
                        testCase.RequireInput("source final").Text + "\n");
                    return Task.CompletedTask;
                }
            };
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    execution.Pass),
                queueItemId: testCase.RequireString("queueItemId"),
                queueAttempt: execution.QueueAttempt,
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var results = new StringBuilder();
            results.AppendLine($"HadChanges={outcome.HadChanges}");
            results.AppendLine($"ChangedFiles={outcome.ChangedFiles.Count}");
            results.AppendLine($"SessionDiffCalls={client.DiffWorkspaceCallCount}");
            AppendWorkspaceDiffLifecycleSummary(results, transform, target, settings.WorkspaceDirectory);
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests workspace-diff-blind snapshots become canonical evidence while reverted edits do not.
        /// </summary>
        private async Task<string> ExecuteTransformExecutionHookSynthesizedFileEvidenceCapture(
            MarkdownScenarioCase testCase)
        {
            var baselineSource = testCase.RequireInput("source baseline").Text;
            var finalSource = testCase.RequireInput("source final").Text;
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var synthesizedExecution =
                testCase.DeserializeInput<TransformEvidencePassInput>(
                    "synthesized execution coordinates");
            transform.QueueState = transform.QueueState with {
                IterationId = synthesizedExecution.IterationId
            };
            var target = transform.GetFirstTarget();
            FileUtils.WriteFile(file1, baselineSource);
            SeedEditSnapshot(
                transform,
                target,
                file1,
                synthesizedExecution.Pass);
            FileUtils.WriteFile(file1, finalSource);
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = testCase.RequireString("synthesizedBranch")
            });
            await using var session = await client.CreateOrResumeSessionAsync(
                sessionId: testCase.RequireString("synthesizedSession"));
            var captures = await TransformFileEvidence.CaptureDeltaAndCurrentAsync(
                session,
                iterationId: synthesizedExecution.IterationId,
                target,
                baselineDiff: CreateEmptyWorkspaceDiff(),
                finalDiff: CreateEmptyWorkspaceDiff(),
                pass: synthesizedExecution.Pass,
                cancellationToken: default);
            var capture = captures.Delta;
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = DateTime.Parse(
                        testCase.RequireString("synthesizedObservedAt"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                    HadChanges = TransformFileEvidence.ToChangedFiles(capture).Count > 0,
                    PassSummary = "Recorded workspace-diff-blind synthesized evidence.",
                    FileEvidenceCapture = capture,
                    CurrentFileEvidenceCapture = captures.Current
                });
            var revertedFixture = CreateEngineFixture();
            var revertedTransform = revertedFixture.Transform;
            var revertedSettings = revertedFixture.Settings;
            var revertedFile = revertedFixture.File("file1.cs");
            var revertedExecution =
                testCase.DeserializeInput<TransformEvidencePassInput>(
                    "reverted execution coordinates");
            revertedTransform.QueueState = revertedTransform.QueueState with {
                IterationId = revertedExecution.IterationId
            };
            var revertedTarget = revertedTransform.GetFirstTarget();
            FileUtils.WriteFile(revertedFile, baselineSource);
            SeedEditSnapshot(
                revertedTransform,
                revertedTarget,
                revertedFile,
                revertedExecution.Pass);
            var revertedClient = new ScriptedCopilotHost();
            revertedClient.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = revertedSettings.WorkspaceDirectory,
                GitRoot = revertedSettings.WorkspaceDirectory,
                Branch = testCase.RequireString("revertedBranch")
            });
            await using var revertedSession = await revertedClient.CreateOrResumeSessionAsync(
                sessionId: testCase.RequireString("revertedSession"));
            var revertedCapture = await TransformFileEvidence.CaptureDeltaAsync(
                revertedSession,
                iterationId: revertedExecution.IterationId,
                revertedTarget,
                baselineDiff: CreateEmptyWorkspaceDiff(),
                finalDiff: CreateEmptyWorkspaceDiff(),
                pass: revertedExecution.Pass,
                cancellationToken: default);
            TransformDatabase.Open(revertedTransform.DatabaseFilePath).RecordTargetPass(
                revertedTransform,
                revertedTarget,
                new TargetPassUpdate {
                    ObservedAt = DateTime.Parse(
                        testCase.RequireString("revertedObservedAt"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(revertedCapture),
                    HadChanges = TransformFileEvidence.ToChangedFiles(revertedCapture).Count > 0,
                    PassSummary = "Recorded reverted hook evidence.",
                    FileEvidenceCapture = revertedCapture
                });
            var results = new StringBuilder();
            var synthesizedChange = capture.Changes.Count > 0
                ? capture.Changes[0]
                : null;
            results.AppendLine("# Synthesized outcome");
            results.AppendLine($"ChangedFiles={TransformFileEvidence.ToChangedFiles(capture).Count}");
            results.AppendLine($"SynthesizedRows={capture.SynthesizedDiffCount}");
            results.AppendLine(
                $"WorkspaceDiffMissedHookFiles={capture.WorkspaceDiffMissedHookFileCount}");
            results.AppendLine(
                $"SynthesizedLines=+{synthesizedChange?.AddedLineCount ?? 0}/-{synthesizedChange?.DeletedLineCount ?? 0}");
            results.AppendLine(
                $"SynthesizedHunks={TransformIssueEvidence.ParseHunks(synthesizedChange?.HunksJson).Count}");
            results.AppendLine($"CurrentChangedFiles={captures.Current.Changes.Count}");
            results.AppendLine($"CurrentContainsHookFile={captures.Current.Changes.Any(change => string.Equals(change.Path, file1, StringComparison.OrdinalIgnoreCase))}");
            results.AppendLine($"TransientSnapshots={CountEditSnapshots(transform)}");
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            results.AppendLine("# Reverted outcome");
            results.AppendLine($"ChangedFiles={TransformFileEvidence.ToChangedFiles(revertedCapture).Count}");
            results.AppendLine($"SynthesizedRows={revertedCapture.SynthesizedDiffCount}");
            results.AppendLine($"UnchangedHookFiles={revertedCapture.UnchangedHookFileCount}");
            results.AppendLine($"TransientSnapshots={CountEditSnapshots(revertedTransform)}");
            AppendFileEvidenceSummary(results, revertedTransform, revertedTarget, revertedSettings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that generic Evidence entry batches expose backend-normalized latest locations.
        /// </summary>
        private async Task<string> ExecuteTransformPatternChangeLocations(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var precisionFilePath = testCase.RequireString("precisionFilePath");
            var precisionFile = fixture.File(precisionFilePath);
            transform.Name = testCase.RequireString("transformName");
            FileUtils.WriteFile(file1, testCase.RequireInput("source initial").Text);
            FileUtils.WriteFile(
                precisionFile,
                testCase.RequireInput("precision source initial").Text);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var target = transform.GetFirstTarget();
            var execution =
                testCase.DeserializeInput<TransformEvidencePassInput>(
                    "execution coordinates");
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = testCase.RequireString("branch")
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, testCase.RequireInput("source final").Text);
                FileUtils.WriteFile(
                    precisionFile,
                    testCase.RequireInput("precision source final").Text);
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            var workspaceDiff =
                testCase.DeserializeInput<WorkspaceDiffResult>("workspace diff");
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = workspaceDiff.RequestedMode,
                Mode = workspaceDiff.Mode,
                BaseBranch = workspaceDiff.BaseBranch,
                Changes = [
                    new WorkspaceDiffFileChange {
                        Path = "file1.cs",
                        ChangeType = "modified",
                        Diff = testCase.RequireInput("diff file1.cs").Text
                    },
                    new WorkspaceDiffFileChange {
                        Path = precisionFilePath,
                        ChangeType = "modified",
                        Diff = testCase.RequireInput("diff precision source").Text
                    }
                ]
            });
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: execution.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.MaterializeTargetEditGroups(transform, target);
            var assessment =
                testCase.DeserializeInput<TransformEvidenceAssessment>("evidence assessment");
            database.RecordEvidenceAssessment(
                transform,
                assessment with {
                    TransformId = transform.Id,
                    TargetId = target.Id,
                });
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var results = new StringBuilder();
            var reportedPatternIds = testCase
                .DeserializeInput<List<string>>("reported pattern ids")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var locationPatternIds =
                testCase.DeserializeInput<List<string>>("location pattern ids");
            var patternInstances = database.LoadCurrentPatternChangeInstances(
                    transform,
                    [target.Id])
                .GetValueOrDefault(target.Id, []);
            var catalog = service.GetTransformEvidenceCatalog(transform.Name);
            results.AppendLine("# Pattern change locations");
            foreach (var row in catalog.Evidence.Patterns
                .Where(row => reportedPatternIds.Contains(row.PatternId))
                .OrderBy(row => row.PatternId, StringComparer.Ordinal)) {
                results.AppendLine(
                    $"Metrics {row.PatternId}:instances={row.InstanceCount} targets={row.TargetCount} files={row.FileCount} locations={row.LocationCount} " +
                    $"statuses={string.Join(",", row.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))} " +
                    $"verdict={(row.InstanceStatuses.Count == 0 ? "none" : "present")} provenance={string.Join(",", row.Provenance)}");
            }
            foreach (var instance in patternInstances
                .OrderBy(instance => instance.PatternId, StringComparer.Ordinal)
                .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                results.AppendLine(
                    $"Instance {instance.PatternId}:status={instance.Status} reason={instance.Reason} occurrences={instance.Occurrences.Count}");
            }
            var precisionPatternId = testCase.RequireString("precisionPatternId");
            var precisionInstances = patternInstances
                .Where(instance => string.Equals(
                    instance.PatternId,
                    precisionPatternId,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            var physicalOccurrences = precisionInstances
                .SelectMany(instance => instance.Occurrences)
                .Select(occurrence => (
                    occurrence.FilePath,
                    occurrence.Side,
                    occurrence.StartLine,
                    occurrence.StartColumn,
                    occurrence.EndLine,
                    occurrence.EndColumn,
                    occurrence.SelectedFactId))
                .Distinct()
                .Count();
            var precisionRow = catalog.Evidence.Patterns.Single(row =>
                string.Equals(
                    row.PatternId,
                    precisionPatternId,
                    StringComparison.OrdinalIgnoreCase));
            var precisionEdges = database.LoadTransformCorrelationReport(transform).Edges
                .Count(edge =>
                    string.Equals(
                        edge.EvidenceKind,
                        TransformEvidenceKinds.Pattern,
                        StringComparison.Ordinal)
                    && string.Equals(
                        edge.EvidenceId,
                        precisionPatternId,
                        StringComparison.OrdinalIgnoreCase)
                    && edge.FactId is not null);
            results.AppendLine(
                $"Precision {precisionPatternId}:instances={precisionInstances.Count} persistedOccurrences={precisionInstances.Sum(instance => instance.Occurrences.Count)} " +
                $"physicalOccurrences={physicalOccurrences} outerMatches={precisionRow.LocationCount} factEdges={precisionEdges}");
            var precedencePatternId = testCase.RequireString("precedencePatternId");
            var precedenceInstances = patternInstances
                .Where(instance => string.Equals(
                    instance.PatternId,
                    precedencePatternId,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            var precedenceStatuses = string.Join(
                ",",
                precedenceInstances
                    .GroupBy(instance => instance.Status, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"));
            var precedenceReasons = string.Join(
                ",",
                precedenceInstances
                    .GroupBy(instance => instance.Reason, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"));
            results.AppendLine(
                $"Precedence {precedencePatternId}:statuses={precedenceStatuses} reasons={precedenceReasons}");
            foreach (var patternId in locationPatternIds) {
                AppendPatternChangeLocations(
                    results,
                    service.GetTransformEvidenceEntryBatch(
                        transform.Name,
                        TransformEvidenceKinds.Pattern,
                        patternId,
                        targetId: target.Id));
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests aggregate and target-scoped evidence retain isolated pattern occurrence identities.
        /// </summary>
        private async Task<string> ExecuteTransformPatternTargetIsolation(
            MarkdownScenarioCase testCase)
        {
            var fixture = await PreparePatternTargetIsolation(testCase);
            var service = new TransformService(
                fixture.Settings,
                fixture.StateDirectory);
            var catalog = service.GetTransformEvidenceCatalog(fixture.Transform.Id);
            var summary = catalog.Evidence.Patterns.Single(pattern =>
                string.Equals(
                    pattern.PatternId,
                    fixture.PatternId,
                    StringComparison.OrdinalIgnoreCase));
            var ambiguousPatternId = testCase.RequireString("ambiguousPatternId");
            var ordinalPatternId = testCase.RequireString("ordinalPatternId");
            var remainderPatternId = testCase.RequireString("remainderPatternId");
            var ambiguousSummary = catalog.Evidence.Patterns.Single(pattern =>
                string.Equals(
                    pattern.PatternId,
                    ambiguousPatternId,
                    StringComparison.OrdinalIgnoreCase));
            var ordinalSummary = catalog.Evidence.Patterns.Single(pattern =>
                string.Equals(
                    pattern.PatternId,
                    ordinalPatternId,
                    StringComparison.OrdinalIgnoreCase));
            var remainderSummary = catalog.Evidence.Patterns.Single(pattern =>
                string.Equals(
                    pattern.PatternId,
                    remainderPatternId,
                    StringComparison.OrdinalIgnoreCase));
            var results = new StringBuilder();
            var detailInstanceIds = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.OrdinalIgnoreCase);
            var detailOccurrenceIds = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.OrdinalIgnoreCase);
            results.AppendLine("# Pattern target evidence");
            results.AppendLine(
                $"CatalogTargets={summary.TargetCount} Instances={summary.InstanceCount} Files={summary.FileCount} Locations={summary.LocationCount}");
            results.AppendLine(
                $"AmbiguousTargets={ambiguousSummary.TargetCount} Instances={ambiguousSummary.InstanceCount} " +
                $"Locations={ambiguousSummary.LocationCount} Statuses={string.Join(",", ambiguousSummary.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))}");
            results.AppendLine(
                $"OrdinalTargets={ordinalSummary.TargetCount} Instances={ordinalSummary.InstanceCount} " +
                $"Locations={ordinalSummary.LocationCount} Statuses={string.Join(",", ordinalSummary.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))}");
            results.AppendLine(
                $"RemainderTargets={remainderSummary.TargetCount} Instances={remainderSummary.InstanceCount} " +
                $"Locations={remainderSummary.LocationCount} Statuses={string.Join(",", remainderSummary.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))}");
            foreach (var target in fixture.Targets) {
                var batch = service.GetTransformEvidenceEntryBatch(
                    fixture.Transform.Id,
                    TransformEvidenceKinds.Pattern,
                    fixture.PatternId,
                    targetId: target.Id);
                var files = batch.Rows.SelectMany(row => row.Locations).ToList();
                var locations = files.SelectMany(file => file.Locations).ToList();
                var instanceIds = locations
                    .Select(location => location.InstanceId)
                    .Where(instanceId => !string.IsNullOrWhiteSpace(instanceId))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(instanceId => instanceId, StringComparer.Ordinal)
                    .ToList();
                var occurrenceIds = locations
                    .Select(location => location.Key)
                    .Where(occurrenceId => !string.IsNullOrWhiteSpace(occurrenceId))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(occurrenceId => occurrenceId, StringComparer.Ordinal)
                    .ToList();
                detailInstanceIds[target.Id] = instanceIds;
                detailOccurrenceIds[target.Id] = occurrenceIds;
                results.AppendLine(
                    $"{target.Id}:Rows={batch.Rows.Count} Files={files.Count} Locations={locations.Count} " +
                    $"Instances={instanceIds.Count} Occurrences={occurrenceIds.Count} " +
                    $"Shapes={locations.Count(location => location.Shapes is not null)}");
            }
            var targetIds = fixture.Targets.Select(target => target.Id).ToList();
            var detailIdsDisjoint = !detailInstanceIds[targetIds[0]]
                .Intersect(detailInstanceIds[targetIds[1]], StringComparer.Ordinal)
                .Any();
            var occurrenceIdsDisjoint = !detailOccurrenceIds[targetIds[0]]
                .Intersect(detailOccurrenceIds[targetIds[1]], StringComparer.Ordinal)
                .Any();
            var targetTotalsConsistent = summary.TargetCount == fixture.Targets.Count
                && summary.InstanceCount == detailInstanceIds.Values.Sum(ids => ids.Count);
            results.AppendLine($"DetailInstanceIdsDisjoint={detailIdsDisjoint}");
            results.AppendLine($"DetailOccurrenceIdsDisjoint={occurrenceIdsDisjoint}");
            results.AppendLine($"TargetTotalsConsistent={targetTotalsConsistent}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that a final zero-delta workspace diff preserves aggregate evidence.
        /// </summary>
        private async Task<string> ExecuteTransformWorkspaceDiffAggregateSurvivesFinalNoop(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            var target = transform.GetFirstTarget();
            var movedFile = Path.Combine(target.WorkspaceDirectory, "moved-file2.cs");
            var transientFile = Path.Combine(target.WorkspaceDirectory, "transient.cs");
            var createdFile = Path.Combine(target.WorkspaceDirectory, "created.cs");
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/evidence-aggregate"
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, "public class A { public void PassOne() { } }\n");
                FileUtils.WriteFile(transientFile, "public class Transient { }\n");
                FileUtils.WriteFile(createdFile, "public class Created { public void PassOne() { } }\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void PassOne() { } }"),
                    CreateWorkspaceDiffChange(
                        "transient.cs",
                        "",
                        "public class Transient { }",
                        "added"),
                    CreateWorkspaceDiffChange(
                        "created.cs",
                        "",
                        "public class Created { public void PassOne() { } }",
                        "added")
                ]
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, "public class A { public void PassTwo() { } }\n");
                FileUtils.WriteFile(createdFile, "public class Created { public void PassTwo() { } }\n");
                File.Delete(transientFile);
                File.Move(file2, movedFile);
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void PassOne() { } }",
                        "public class A { public void PassTwo() { } }"),
                    CreateWorkspaceDiffChange(
                        "transient.cs",
                        "public class Transient { }",
                        "",
                        "deleted"),
                    CreateWorkspaceDiffChange(
                        "created.cs",
                        "",
                        "public class Created { public void PassTwo() { } }",
                        "added"),
                    CreateWorkspaceDiffChange(
                        "moved-file2.cs",
                        "public class B { public void OldMethod() { } }",
                        "public class B { public void OldMethod() { } }",
                        "renamed",
                        oldPath: "file2.cs")
                ]
            });
            var finalCurrentDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void PassTwo() { } }"),
                    CreateWorkspaceDiffChange(
                        "created.cs",
                        "",
                        "public class Created { public void PassTwo() { } }",
                        "added"),
                    CreateWorkspaceDiffChange(
                        "moved-file2.cs",
                        "public class B { public void OldMethod() { } }",
                        "public class B { public void OldMethod() { } }",
                        "renamed",
                        oldPath: "file2.cs")
                ]
            };
            client.OnNextSend(() => Task.CompletedTask);
            client.OnNextWorkspaceDiff(finalCurrentDiff);
            client.OnNextWorkspaceDiff(finalCurrentDiff);
            for (var pass = stage.Pass; pass <= stage.NextPass; pass++) {
                var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                    client,
                    target,
                    passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: pass),
                    eventSink: new TransformEventSink(transform));
                TransformExecutionAgent.CompleteTargetPass(target, outcome);
            }
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var inspection = await service.InspectTransformAsync(new TransformInspectRequest {
                Transform = transform.Name,
                TargetSelector = "name:default",
                Kind = TransformInspectKinds.Changes
            }, logger);
            var statusTarget = service.ListTransformTargets(transform.Name).Single(item => item.TargetId == target.Id);
            var snapshot = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, target.Id);
            var dashboard = service.GetTransformDashboardChanges(transform.Name);
            var file1Detail = service.GetTransformDashboardChangedFile(
                transform.Name,
                target.Id,
                "file1.cs");
            var createdDetail = service.GetTransformDashboardChangedFile(
                transform.Name,
                target.Id,
                "created.cs");
            var results = new StringBuilder();
            results.AppendLine("# Aggregate no-op regression");
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            results.AppendLine("# Check");
            results.AppendLine($"ChangedFiles={inspection.Targets.Single().ChangedFiles.Count}");
            foreach (var file in inspection.Targets.Single().ChangedFiles) {
                results.AppendLine($"  {file.RelativeFilePath}: {file.ChangeType}");
            }
            results.AppendLine($"ChangesTotal={inspection.Changes.TotalCount}");
            results.AppendLine($"ChangesNotes={string.Join(" | ", inspection.Changes.Notes)}");
            results.AppendLine("# Status");
            results.AppendLine($"ChangedFileCount={statusTarget.ChangedFileCount}");
            results.AppendLine($"LatestEvidenceStatus={statusTarget.FileEvidenceHealth?.Status ?? "none"}");
            results.AppendLine($"LatestEvidenceFiles={statusTarget.FileEvidenceHealth?.ChangedFileCount ?? 0}");
            results.AppendLine("# Snapshot");
            results.AppendLine($"SnapshotChangedFiles={snapshot.ChangedFiles.Count}");
            results.AppendLine($"SnapshotLatestEvidenceFiles={snapshot.FileEvidenceCapture?.ChangedFileCount ?? 0}");
            results.AppendLine($"SnapshotLatestEvidenceChanges={snapshot.FileEvidenceCapture?.Changes.Count ?? 0}");
            results.AppendLine("# Dashboard current diff");
            results.AppendLine($"SnapshotRows={dashboard.Files.Count}");
            results.AppendLine($"IndexChangedFiles={dashboard.Files.Count}");
            results.AppendLine("DetailRows=2");
            var file1Patch = file1Detail.File.RawPatch ?? string.Empty;
            var createdPatch = createdDetail.File.RawPatch ?? string.Empty;
            results.AppendLine($"File1PatchHasPassOne={file1Patch.Contains("PassOne", StringComparison.Ordinal)}");
            results.AppendLine($"File1PatchHasPassTwo={file1Patch.Contains("PassTwo", StringComparison.Ordinal)}");
            results.AppendLine($"CreatedPatchHasPassOne={createdPatch.Contains("PassOne", StringComparison.Ordinal)}");
            results.AppendLine($"CreatedPatchHasPassTwo={createdPatch.Contains("PassTwo", StringComparison.Ordinal)}");
            var review = service.GetTransformReviewIndex(transform.Name);
            results.AppendLine($"ReviewGroups={review.ChangeCount}");
            var changeKey = review.Groups.Values
                .SelectMany(group => group.ChangeKeys)
                .FirstOrDefault();
            if (changeKey is not null) {
                var changeDetail = service.GetTransformReviewNode(transform.Name, changeKey);
                results.AppendLine(
                    $"ReviewGroup={changeDetail.Change.EditGroupId}; " +
                    $"Edges={changeDetail.Change.IssueKeys.Count + changeDetail.Change.PatternKeys.Count}");
                var children = service.GetTransformReviewChildren(
                    transform.Name,
                    changeKey,
                    targetId: null,
                    cursor: null,
                    limit: 1);
                if (children.Items.FirstOrDefault()?.Location is { } location) {
                    var locationDetail = service.GetTransformReviewNode(transform.Name, location.Key);
                    results.AppendLine(
                        $"ReviewLocation={locationDetail.Location.EditKey}; RegionDiff={locationDetail.Diff is not null}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that a fresh target start resets run-local aggregate changed-file evidence.
        /// </summary>
        private async Task<string> ExecuteTransformWorkspaceDiffAggregateResetsForFreshRun(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/evidence-rerun"
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, "public class A { public void FirstIteration() { } }\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void FirstIteration() { } }")
                ]
            });
            var firstOutcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: stage.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, firstOutcome);
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            database.SetDecisionKind(
                transform,
                target,
                new TargetExecutionDecisionUpdate {
                    Decision = ExecutionDecisionKind.Done,
                    Reason = "First iteration complete."
                });
            database.SetExecutionTaskTimeline(transform, target, completedAt: DateTime.UtcNow);
            var startedSnapshot = database.SetExecutionTaskTimeline(
                transform,
                target,
                startedAt: DateTime.UtcNow,
                resetExecutionState: true);
            client.OnNextSend(() => {
                FileUtils.WriteFile(file2, "public class B { public void FreshIteration() { } }\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file2.cs",
                        "public class B { public void OldMethod() { } }",
                        "public class B { public void FreshIteration() { } }")
                ]
            });
            var secondOutcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: stage.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, secondOutcome);
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var inspection = await service.InspectTransformAsync(new TransformInspectRequest {
                Transform = transform.Name,
                TargetSelector = "name:default",
                Kind = TransformInspectKinds.Changes
            }, logger);
            var finalSnapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var results = new StringBuilder();
            results.AppendLine("# Aggregate fresh-run reset");
            results.AppendLine($"StartChangedFiles={startedSnapshot.ChangedFiles.Count}");
            results.AppendLine($"StartCompletedPassCount={startedSnapshot.State.CompletedPassCount}");
            results.AppendLine($"StartDecisionKind={startedSnapshot.State.DecisionKind?.ToString() ?? "null"}");
            results.AppendLine("# Final snapshot");
            results.AppendLine($"CompletedPassCount={finalSnapshot.State.CompletedPassCount}");
            results.AppendLine($"SnapshotChangedFiles={finalSnapshot.ChangedFiles.Count}");
            foreach (var file in finalSnapshot.ChangedFiles) {
                results.AppendLine($"  {NormalizeEvidencePath(file.FilePath, settings.WorkspaceDirectory)}: {file.ChangeType}");
            }
            results.AppendLine("# Check");
            results.AppendLine($"ChangedFiles={inspection.Targets.Single().ChangedFiles.Count}");
            foreach (var file in inspection.Targets.Single().ChangedFiles) {
                results.AppendLine($"  {file.RelativeFilePath}: {file.ChangeType}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that a failed workspace diff does not project changed files as truth.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffFailureDoesNotProjectChangedFiles(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/evidence"
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, "public class A { public void NewMethod() { } }\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            Exception failure = null;
            try {
                await TransformExecutionAgent.ExecuteTargetPassAsync(
                    client,
                    target,
                    passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: stage.Pass),
                    eventSink: new TransformEventSink(transform));
            }
            catch (Exception ex) {
                failure = ex;
            }
            var results = new StringBuilder();
            results.AppendLine("# Outcome");
            results.AppendLine($"Threw={failure is not null}");
            results.AppendLine($"Error={NormalizeEventText(failure?.Message ?? "none", settings.WorkspaceDirectory)}");
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that an empty Copilot workspace diff with observed target edits records incomplete evidence warnings.
        /// </summary>
        private async Task<string> ExecuteTransformEmptyDiffWithObservedEditsRecordsErrorEvent(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/evidence"
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, "public class A { public void NewMethod() { } }\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = []
            });
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: stage.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var inspection = await service.InspectTransformAsync(new TransformInspectRequest {
                Transform = transform.Name,
                TargetSelector = "name:default",
                Kind = TransformInspectKinds.Changes
            }, logger);
            var statusTarget = service.ListTransformTargets(transform.Name).Single(item => item.TargetId == target.Id);
            var fileEvidenceGroups = service.ListTargetGroups(transform.Name)
                .Where(group => string.Equals(group.Title, "File evidence incomplete", StringComparison.Ordinal))
                .ToList();
            var userFacingText = string.Join("\n",
                inspection.Diagnostics.Select(diagnostic => diagnostic.Message)
                    .Concat(inspection.Changes?.Notes ?? [])
                    .Concat(fileEvidenceGroups.Select(group => group.Title)));
            var results = new StringBuilder();
            results.AppendLine("# Outcome");
            results.AppendLine($"HadChanges={outcome.HadChanges}");
            results.AppendLine($"ChangedFiles={outcome.ChangedFiles.Count}");
            results.AppendLine($"Summary={outcome.Summary}");
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            results.AppendLine("# Check");
            results.AppendLine($"SummaryStatus={inspection.Summary.Status}");
            results.AppendLine($"ChangesStatus={inspection.Changes.Status}");
            results.AppendLine($"Warnings={inspection.Changes.WarningCount}");
            results.AppendLine(
                $"UserFacingTextMentionsProvider={userFacingText.Contains("sdk", StringComparison.OrdinalIgnoreCase)}");
            foreach (var diagnostic in inspection.Diagnostics) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}: {FormatServiceText(diagnostic.Message)}");
            }
            foreach (var note in inspection.Changes.Notes) {
                results.AppendLine($"  Note: {FormatServiceText(note)}");
            }
            var inspectionEvidence = inspection.Targets.Single().FileEvidenceHealth;
            results.AppendLine($"  TargetEvidence: Status={inspectionEvidence.Status}, Reason={inspectionEvidence.ReasonCode}, Files={inspectionEvidence.ChangedFileCount}");
            results.AppendLine("# Status");
            results.AppendLine($"TargetEvidence: Status={statusTarget.FileEvidenceHealth.Status}, Reason={statusTarget.FileEvidenceHealth.ReasonCode}");
            foreach (var group in fileEvidenceGroups) {
                results.AppendLine($"  Group {group.Id}: Title={group.Title}, Count={group.TargetCount}, Selector={group.TargetSelector}");
                foreach (var signal in group.Signals) {
                    results.AppendLine($"    Signal {signal.Kind}: Status={signal.Status}, Reason={signal.Reason}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that before/after workspace snapshots capture deltas without hook provenance.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffDelta(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            var target = transform.GetFirstTarget();
            var preexistingPath = Path.Combine(target.WorkspaceDirectory, "preexisting.cs");
            FileUtils.WriteFile(file1, "public class A { public void BaselineDirty() { } public void NewMethod() { } }\n");
            FileUtils.WriteFile(file2, "public class B { public void AgentChanged() { } }\n");
            FileUtils.WriteFile(preexistingPath, "public class Preexisting { }\n");
            var baselineDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void BaselineDirty() { } }"),
                    CreateWorkspaceDiffChange(
                        "preexisting.cs",
                        string.Empty,
                        "public class Preexisting { }",
                        changeType: "created")
                ]
            };
            var finalDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void BaselineDirty() { } public void NewMethod() { } }"),
                    CreateWorkspaceDiffChange(
                        "file2.cs",
                        "public class B { public void OldMethod() { } }",
                        "public class B { public void AgentChanged() { } }"),
                    CreateWorkspaceDiffChange(
                        "preexisting.cs",
                        string.Empty,
                        "public class Preexisting { }",
                        changeType: "created")
                ]
            };
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/evidence"
            });
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "evidence-session");
            var captures = await TransformFileEvidence.CaptureDeltaAndCurrentAsync(
                session,
                iterationId: stage.IterationId,
                target,
                baselineDiff,
                finalDiff,
                pass: stage.Pass,
                cancellationToken: default);
            var capture = captures.Delta;
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                    HadChanges = TransformFileEvidence.ToChangedFiles(capture).Count > 0,
                    PassSummary = "Recorded workspace diff delta file evidence.",
                    FileEvidenceCapture = capture,
                    CurrentFileEvidenceCapture = captures.Current
                });
            var results = new StringBuilder();
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests Copilot diff change-type mapping for create, delete, and rename evidence.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffChangeTypes(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            var target = transform.GetFirstTarget();
            var createdPath = Path.Combine(target.WorkspaceDirectory, "created.cs");
            var renamedPath = Path.Combine(target.WorkspaceDirectory, "renamed.cs");
            FileUtils.WriteFile(createdPath, "public class Created { }\n");
            File.Delete(file2);
            File.Move(file1, renamedPath);
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = "feature/change-types"
            });
            var finalDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                Changes = [
                    CreateWorkspaceDiffChange(
                        "created.cs",
                        string.Empty,
                        "public class Created { }",
                        changeType: "created"),
                    CreateWorkspaceDiffChange(
                        "file2.cs",
                        "public class B { public void OldMethod() { } }",
                        string.Empty,
                        changeType: "removed"),
                    CreateWorkspaceDiffChange(
                        "renamed.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void OldMethod() { } }",
                        changeType: "moved",
                        oldPath: "file1.cs")
                ]
            };
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "change-types-session");
            var capture = await TransformFileEvidence.CaptureDeltaAsync(
                session,
                iterationId: stage.IterationId,
                target,
                baselineDiff: null,
                finalDiff: finalDiff,
                pass: stage.Pass,
                cancellationToken: default);
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = new DateTime(2026, 6, 1, 12, 30, 0, DateTimeKind.Utc),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                    HadChanges = true,
                    PassSummary = "Recorded workspace change-type file evidence.",
                    FileEvidenceCapture = capture,
                    CurrentFileEvidenceCapture = capture
                });
            var results = new StringBuilder();
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that drive-rooted Copilot workspace metadata does not displace the transform workspace.
        /// </summary>
        private static async Task<string> ExecuteTransformWorkspaceDiffWindowsMetadataPathResolution(
            TransformTestFixture fixture,
            TransformEvidenceWorkflowStage stage)
        {
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            FileUtils.WriteFile(file1, "public class A { public void NewMethod() { } }\n");
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = @"C:\copilot-workspace",
                Cwd = settings.WorkspaceDirectory,
                Branch = "feature/windows-metadata"
            });
            var finalDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                Changes = [
                    CreateWorkspaceDiffChange(
                        "target/file1.cs",
                        "public class A { public void OldMethod() { } }",
                        "public class A { public void NewMethod() { } }")
                ]
            };
            await using var session = await client.CreateOrResumeSessionAsync(sessionId: "windows-metadata-session");
            var capture = await TransformFileEvidence.CaptureDeltaAsync(
                session,
                iterationId: stage.IterationId,
                target,
                baselineDiff: null,
                finalDiff: finalDiff,
                pass: stage.Pass,
                cancellationToken: default);
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = new DateTime(2026, 6, 1, 13, 0, 0, DateTimeKind.Utc),
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(capture),
                    HadChanges = true,
                    PassSummary = "Recorded Windows workspace metadata path-resolution evidence.",
                    FileEvidenceCapture = capture,
                    CurrentFileEvidenceCapture = capture
                });
            var results = new StringBuilder();
            AppendFileEvidenceSummary(results, transform, target, settings.WorkspaceDirectory);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Seeds one captured pre-edit snapshot for workspace-diff-blind reconciliation.
        /// </summary>
        private static void SeedEditSnapshot(
            Transform transform,
            TransformTarget target,
            string path,
            int pass)
        {
            var bytes = File.ReadAllBytes(path);
            TransformDatabase.Open(transform.DatabaseFilePath).TryRecordEditSnapshot(
                transform,
                target,
                new TransformEditSnapshot {
                    IterationId = transform.QueueState?.IterationId,
                    TargetId = target.Id,
                    Pass = pass,
                    Path = path,
                    Operation = "modified",
                    ToolName = CopilotTools.ApplyPatch,
                    Status = "captured",
                    BaselineContent = bytes,
                    BaselineExists = true,
                    BaselineSha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    BaselineSize = bytes.Length,
                    LimitBytes = TransformFileEvidence.MaxEditSnapshotBytes,
                    CapturedAt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc)
                });
        }

        /// <summary>
        /// Counts transient edit snapshots left in the transform database.
        /// </summary>
        private static int CountEditSnapshots(Transform transform)
        {
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM edit_snapshots WHERE transform_id = $transform_id;";
            command.Parameters.AddWithValue("$transform_id", transform.Id);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Appends the execution agent session boundary events for digest comparison.
        /// </summary>
        private static void AppendExecutionAgentSessionEventSummary(
            StringBuilder results,
            Transform transform,
            TransformTarget target)
        {
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Agent.Session.Prefix, StringComparison.Ordinal))
                .OrderBy(evt => evt.Sequence)
                .ToList();
            results.AppendLine("# Agent session events");
            foreach (var evt in events) {
                results.AppendLine($"  {evt.Kind}: Severity={evt.Severity}, Status={evt.Status}, Pass={evt.Pass}");
            }
            if (events.Count == 0) {
                results.AppendLine("  none");
            }
        }

        /// <summary>
        /// Creates workspace metadata for production-like fake Copilot sessions.
        /// </summary>
        private static CopilotWorkspaceInfo CreateWorkspaceInfo(string workspaceDirectory, string branchName) =>
            new() {
                SessionId = "production-like-session",
                Path = workspaceDirectory,
                Cwd = workspaceDirectory,
                GitRoot = workspaceDirectory,
                Branch = branchName
            };

        /// <summary>
        /// Creates content-safe permission telemetry for write-activity tracking tests.
        /// </summary>
        private static CopilotSessionEventRecord CreatePermissionEvent(string command, bool mayWrite, string status) =>
            new() {
                Kind = CopilotSessionEventKinds.Permission.Completed,
                Status = status,
                Attributes = new Dictionary<string, object> {
                    ["permissionKind"] = "shell",
                    ["mayWrite"] = mayWrite,
                    ["writeCapability"] = mayWrite ? "shell" : "none",
                    ["permissionCommandHash"] = HashUtils.GetSha256Digest(command)
                }
            };

        /// <summary>
        /// Appends workspace-diff lifecycle events for digest comparison.
        /// </summary>
        private static void AppendWorkspaceDiffLifecycleSummary(
            StringBuilder results,
            Transform transform,
            TransformTarget target,
            string workspaceDirectory)
        {
            _ = workspaceDirectory;
            results.AppendLine("WorkspaceDiffEvents:");
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind is TransformEventKinds.Evidence.Workspace.Diff.Completed
                    or TransformEventKinds.Evidence.Workspace.Diff.Failed)
                .OrderBy(evt => evt.Sequence)
                .ToList();
            if (events.Count == 0) {
                results.AppendLine("  <none>");
                return;
            }
            foreach (var evt in events) {
                results.AppendLine(
                    $"  {evt.Sequence}: {evt.Kind} Phase={ReadEventStringAttribute(evt, "phase")} Backend={ReadEventStringAttribute(evt, "captureBackend")} ActualMode={ReadEventStringAttribute(evt, "actualMode")} Reason={ReadEventStringAttribute(evt, "reason")} Changes={ReadEventIntAttribute(evt, "changeCount")} Evidence={ReadEventIntAttribute(evt, "evidenceCount")}");
                results.AppendLine(
                    $"    Concrete={ReadEventIntAttribute(evt, "concreteCapturePathCount")} Policy={ReadEventIntAttribute(evt, "policyFilterCount")} PathSpecs={ReadEventIntAttribute(evt, "scopedPathSpecCount")} SkippedBroad={ReadEventIntAttribute(evt, "skippedBroadCandidateCount")}");
            }
        }

        /// <summary>
        /// Appends exact current pattern instance locations, fact identities, and persisted shapes.
        /// </summary>
        /// <param name="results">Destination deterministic output.</param>
        /// <param name="detail">Pattern entry batch to project.</param>
        private static void AppendPatternChangeLocations(
            StringBuilder results,
            TransformEvidenceEntryBatch detail)
        {
            var files = detail.Rows.SelectMany(row => row.Locations)
                .OrderByDescending(file => file.HasDiff)
                .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            results.AppendLine($"Files={files.Count}");
            foreach (var file in files) {
                results.AppendLine(
                    $"File={file.FilePath}, HasDiff={file.HasDiff}, Change={file.ChangeType?.ToString() ?? "none"}, Locations={file.Locations.Count}");
                foreach (var location in file.Locations
                    .OrderBy(location => location.StartLineNumber ?? int.MaxValue)
                    .ThenBy(location => location.StartColumnNumber ?? int.MaxValue)
                    .ThenBy(location => location.InstanceId, StringComparer.Ordinal)) {
                    var range = location.StartLineNumber is null
                        ? "none"
                        : $"{location.StartLineNumber}:{location.StartColumnNumber}-{location.EndLineNumber}:{location.EndColumnNumber}";
                    var shapes = location.Shapes is null
                        ? "none"
                        : string.Join(",", location.Shapes.Shapes.Select(shape => $"{shape.Name}:{shape.Key}"));
                    results.AppendLine(
                        $"  Instance={location.InstanceId}, Status={location.Status}, Reason={location.Reason}, Side={location.Side ?? "none"}, " +
                        $"Range={range}, Edit={location.EditKey ?? "none"}, Fact={location.FactId ?? "none"}, Shapes={shapes}");
                }
            }
        }

        /// <summary>
        /// Appends the current diff and overlay state for one working-projection checkpoint.
        /// </summary>
        private static void AppendWorkingProjectionStage(
            StringBuilder results,
            string label,
            TransformService service,
            Transform transform)
        {
            var files = service.GetTransformDashboardChanges(transform.Id).Files
                .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            results.AppendLine($"# {label}: files={files.Count}");
            foreach (var file in files) {
                results.AppendLine(
                    $"  {file.FilePath}: patterns={file.PatternInstances.Count} " +
                    $"issues={file.IssueEvidence.Count} correlations={file.Correlations.Count} digest={file.DiffDigest?.Length ?? 0}");
            }
        }

        /// <summary>
        /// Appends source-revision validation freshness decision fields.
        /// </summary>
        private static void AppendValidationRevisionDecisionSummary(
            StringBuilder results,
            string label,
            TransformDecisionAgent.ExecutionDecisionPackage decisionPackage)
        {
            results.AppendLine($"# {label}Decision");
            results.AppendLine($"SourceRevision={decisionPackage.SourceRevision}");
            results.AppendLine($"RequiredValidationCount={decisionPackage.RequiredValidationCount}");
            results.AppendLine($"CurrentValidationCount={decisionPackage.CurrentValidationCount}");
            results.AppendLine($"FailedValidationCount={decisionPackage.FailedValidationCount}");
            results.AppendLine($"LastValidationPassed={decisionPackage.LastValidationPassed?.ToString() ?? "none"}");
            results.AppendLine($"IsValidationStale={decisionPackage.IsValidationStale}");
            results.AppendLine($"ProgressBlockers={string.Join(",", (decisionPackage.ProgressBlockers ?? []).Select(blocker => blocker.Code).OrderBy(value => value, StringComparer.OrdinalIgnoreCase))}");
        }

        /// <summary>
        /// Reads an optional string attribute from an event.
        /// </summary>
        private static string ReadEventStringAttribute(TransformEvent evt, string key)
        {
            if (string.IsNullOrWhiteSpace(evt.AttributesJson)) {
                return string.Empty;
            }
            using var document = JsonDocument.Parse(evt.AttributesJson);
            if (!document.RootElement.TryGetProperty(key, out var value)) {
                return string.Empty;
            }
            return value.ValueKind switch {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => string.Empty
            };
        }

        /// <summary>
        /// Reads an optional integer attribute from an event.
        /// </summary>
        private static int ReadEventIntAttribute(TransformEvent evt, string key)
        {
            if (string.IsNullOrWhiteSpace(evt.AttributesJson)) {
                return 0;
            }
            using var document = JsonDocument.Parse(evt.AttributesJson);
            if (!document.RootElement.TryGetProperty(key, out var value)) {
                return 0;
            }
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed) ? parsed : 0;
        }

        /// <summary>
        /// Reads the changed-file count from the latest target execution history row.
        /// </summary>
        private static int QueryLatestChangedFileHistoryCount(
            string databasePath,
            string targetId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT changed_file_count
                FROM target_execution_history
                WHERE target_id = $target_id COLLATE NOCASE
                ORDER BY execution_revision DESC
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$target_id", targetId);
            return Convert.ToInt32(command.ExecuteScalar() ?? 0);
        }

        /// <summary>
        /// Fake non-scripted Copilot session so production git-backed capture is selected in tests.
        /// </summary>
        /// <remarks>
        /// Initializes the mock host with deterministic workspace metadata.
        /// </remarks>
        private sealed class MockCopilotHost(CopilotWorkspaceInfo workspaceInfo) : ICopilotSessionHost, ICopilotSession
        {
            /// <summary>
            /// Workspace metadata used to seed the mock session.
            /// </summary>
            private readonly CopilotWorkspaceInfo workspaceInfo = workspaceInfo;

            /// <summary>
            /// Number of session-provider diff calls made by the capture path.
            /// </summary>
            public int DiffWorkspaceCallCount { get; private set; }

            /// <inheritdoc/>
            public IReadOnlyList<string> ProtectedDirectories => [];

            /// <summary>
            /// Tools registered for the current scripted session.
            /// </summary>
            public IReadOnlyList<AIFunction> Tools { get; private set; } = [];

            /// <summary>
            /// Scripted send behavior used to emit permission telemetry and mutate files.
            /// </summary>
            public Func<string, Action<CopilotSessionEventRecord>, CancellationToken, Task> SendAction { get; init; } =
                (_, _, _) => Task.CompletedTask;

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
                _ = capabilities;
                Tools = [.. tools ?? []];
                return Task.FromResult<ICopilotSession>(this);
            }

            /// <inheritdoc/>
            public Task DeleteSessionIfExistsAsync(
                string sessionId,
                CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            /// <inheritdoc/>
            public Task<List<ModelDescriptor>> ListModelsAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(new List<ModelDescriptor>());

            /// <inheritdoc/>
            public async Task<CopilotResponse> SendAsync(
                string prompt,
                IReadOnlyList<ContextAttachment> attachments = null,
                Action<CopilotSessionEventRecord> onSessionEvent = null,
                CancellationToken cancellationToken = default)
            {
                await SendAction(prompt, onSessionEvent, cancellationToken);
                return new CopilotResponse { Success = true, SessionId = workspaceInfo.SessionId };
            }

            /// <inheritdoc/>
            public Task<IReadOnlyList<SessionEvent>> GetMessagesAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<SessionEvent>>([]);

            /// <inheritdoc/>
            public Task<CopilotWorkspaceInfo> GetWorkspaceAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(workspaceInfo);

            /// <inheritdoc/>
            public Task<WorkspaceDiffResult> DiffWorkspaceAsync(
                WorkspaceDiffMode mode = WorkspaceDiffMode.Unstaged,
                CancellationToken cancellationToken = default)
            {
                DiffWorkspaceCallCount++;
                return Task.FromResult(CreateEmptyWorkspaceDiff());
            }

            /// <inheritdoc/>
            public Task SetModelAsync(
                string model,
                ReasoningEffort? reasoningEffort = null,
                CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            /// <inheritdoc/>
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        /// <summary>
        /// Appends a stable digest summary of persisted file evidence, projection rows, and capture events.
        /// </summary>
        private static void AppendFileEvidenceSummary(
            StringBuilder results,
            Transform transform,
            TransformTarget target,
            string workspaceRoot)
        {
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var events = database.LoadEvents(transform, targetId: target.Id)
                .Where(evt => string.Equals(evt.Kind, TransformEventKinds.Evidence.Diff.ReconcileCompleted, StringComparison.Ordinal))
                .ToList();
            var captureAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string AliasCapture(string captureId)
            {
                if (string.IsNullOrWhiteSpace(captureId)) {
                    return "none";
                }
                if (!captureAliases.TryGetValue(captureId, out var alias)) {
                    alias = $"capture-{captureAliases.Count + 1}";
                    captureAliases[captureId] = alias;
                }
                return alias;
            }
            results.AppendLine("# Snapshot");
            results.AppendLine($"ExecutionRevision={snapshot.ExecutionRevision}");
            results.AppendLine($"CompletedPassCount={snapshot.State.CompletedPassCount}");
            results.AppendLine($"SnapshotChangedFiles={snapshot.ChangedFiles.Count}");
            foreach (var file in snapshot.ChangedFiles.OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  {NormalizeEvidencePath(file.FilePath, workspaceRoot)}: Type={file.ChangeType}, Old={NormalizeEvidencePath(file.OldPath, workspaceRoot)}, Capture={AliasCapture(file.EvidenceCaptureId)}");
            }
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            results.AppendLine("# Captures");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT capture_id,
                        iteration_id,
                        pass,
                        execution_revision,
                        source,
                        status,
                        changed_file_count,
                        baseline_change_count,
                        final_change_count,
                        preexisting_unchanged_count,
                        error_code,
                        event_sequence
                    FROM file_evidence_captures
                    WHERE target_id = $target_id COLLATE NOCASE
                    ORDER BY captured_at, capture_id;
                    """;
                command.Parameters.AddWithValue("$target_id", target.Id);
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine(
                        $"  {AliasCapture(reader.GetString(0))}: Iteration={ReadNullableString(reader, 1) ?? "null"}, Pass={ReadNullableInt(reader, 2)}, Revision={reader.GetInt32(3)}, Source={reader.GetString(4)}, Status={reader.GetString(5)}, Files={reader.GetInt32(6)}, Baseline={reader.GetInt32(7)}, Final={reader.GetInt32(8)}, PreexistingUnchanged={reader.GetInt32(9)}, Error={ReadNullableString(reader, 10) ?? "none"}, HasEvent={!reader.IsDBNull(11)}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("# Current diff rows");
            if (snapshot.CurrentFileDiffs.Count == 0) {
                results.AppendLine("  none");
            }
            foreach (var file in snapshot.CurrentFileDiffs.OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  Path={NormalizeEvidencePath(file.FilePath, workspaceRoot)}, Old={NormalizeEvidencePath(file.OldPath, workspaceRoot)}, Type={file.ChangeType}, DiffHash={file.DiffDigest is not null}, Lines=+{file.AddedLineCount}/-{file.DeletedLineCount}, Capture={AliasCapture(file.CaptureId)}, Source={file.Source}, Status={file.Status}");
            }
            results.AppendLine("# Evidence changes");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT ch.capture_id,
                        ch.ordinal,
                        ch.path,
                        ch.old_path,
                        ch.change_type,
                        ch.diff_digest,
                        ch.hunks_json,
                        ch.added_line_count,
                        ch.deleted_line_count,
                        ch.file_sha256,
                        ch.file_size,
                        ch.language,
                        ch.extension,
                        ch.evidence_status,
                        ch.reason_code,
                        ch.attributes_json
                    FROM file_evidence_changes ch
                    JOIN file_evidence_captures c
                        ON c.transform_id = ch.transform_id
                        AND c.capture_id = ch.capture_id
                    WHERE ch.transform_id = $transform_id
                    ORDER BY COALESCE(c.pass, 0),
                        c.execution_revision,
                        c.captured_at,
                        ch.ordinal;
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    var resolution = FormatFileEvidenceResolutionAttributes(ReadNullableString(reader, 15), workspaceRoot);
                    var resolutionSuffix = resolution is null ? string.Empty : $", Resolution={resolution}";
                    results.AppendLine(
                        $"  {AliasCapture(reader.GetString(0))}[{reader.GetInt32(1)}]: Path={NormalizeEvidencePath(reader.GetString(2), workspaceRoot)}, Old={NormalizeEvidencePath(ReadNullableString(reader, 3), workspaceRoot)}, Type={reader.GetString(4)}, DiffHash={!reader.IsDBNull(5)}, Hunks={!reader.IsDBNull(6)}, Lines=+{reader.GetInt32(7)}/-{reader.GetInt32(8)}, FileHash={!reader.IsDBNull(9)}, Size={(reader.IsDBNull(10) ? "null" : reader.GetInt64(10).ToString())}, Lang={ReadNullableString(reader, 11) ?? "null"}, Ext={ReadNullableString(reader, 12) ?? "null"}, EvidenceStatus={reader.GetString(13)}, Reason={ReadNullableString(reader, 14) ?? "none"}{resolutionSuffix}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("# Projection rows");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT ordinal,
                        path,
                        old_path,
                        change_type,
                        evidence_capture_id
                    FROM changed_files
                    WHERE transform_id = $transform_id
                        AND target_id = $target_id COLLATE NOCASE
                    ORDER BY ordinal;
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.Parameters.AddWithValue("$target_id", target.Id);
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine(
                        $"  [{reader.GetInt32(0)}]: Path={NormalizeEvidencePath(reader.GetString(1), workspaceRoot)}, Old={NormalizeEvidencePath(ReadNullableString(reader, 2), workspaceRoot)}, Type={reader.GetString(3)}, Capture={AliasCapture(ReadNullableString(reader, 4))}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("# Events");
            foreach (var evt in events) {
                results.AppendLine($"  {evt.Severity}:{evt.Status}:{evt.Reason}:{evt.Summary}");
            }
            if (events.Count == 0) {
                results.AppendLine("  none");
            }
        }

        /// <summary>
        /// Formats persisted path-resolution attributes into stable digest text.
        /// </summary>
        private static string FormatFileEvidenceResolutionAttributes(string attributesJson, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(attributesJson)) {
                return null;
            }
            using var document = JsonDocument.Parse(attributesJson);
            var root = document.RootElement;
            var rawPath = ReadStringAttribute(root, "rawPath") ?? "null";
            if (string.Equals(rawPath, "null", StringComparison.Ordinal)) {
                return null;
            }
            var rawOldPath = ReadStringAttribute(root, "rawOldPath") ?? "null";
            var selectedRootKind = ReadStringAttribute(root, "selectedRootKind") ?? "null";
            var selectedRootPath = NormalizeResolutionPath(ReadStringAttribute(root, "selectedRootPath"), workspaceRoot);
            var resolutionReason = ReadStringAttribute(root, "resolutionReason") ?? "null";
            var oldSelectedRootKind = ReadStringAttribute(root, "oldSelectedRootKind") ?? "null";
            var oldSelectedRootPath = NormalizeResolutionPath(ReadStringAttribute(root, "oldSelectedRootPath"), workspaceRoot);
            var oldResolutionReason = ReadStringAttribute(root, "oldResolutionReason") ?? "null";
            return $"Raw={rawPath}, OldRaw={rawOldPath}, Root={selectedRootKind}:{selectedRootPath}, Reason={resolutionReason}, OldRoot={oldSelectedRootKind}:{oldSelectedRootPath}, OldReason={oldResolutionReason}";
        }

        /// <summary>
        /// Reads an optional string attribute from a JSON object.
        /// </summary>
        private static string ReadStringAttribute(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
                ? value.GetString()
                : null;

        /// <summary>
        /// Normalizes a persisted root path for stable digest output.
        /// </summary>
        private static string NormalizeResolutionPath(string path, string workspaceRoot) =>
            string.IsNullOrWhiteSpace(path)
                ? "null"
                : NormalizeMaybeRelativePath(path, workspaceRoot);

        /// <summary>
        /// Builds internal file-evidence DTOs from an authored JSON array.
        /// </summary>
        private static List<AuthoredFileEvidenceCapture> DeserializeFileEvidenceCaptures(
            MarkdownScenarioCase testCase,
            string inputName)
        {
            using var document = JsonDocument.Parse(
                testCase.RequireInput(inputName).Text);
            return [.. document.RootElement.EnumerateArray()
                .Select(element => new AuthoredFileEvidenceCapture(
                    element.GetProperty("role").GetString(),
                    BuildAuthoredFileEvidenceCapture(element)))];
        }

        /// <summary>
        /// Authored role paired with one typed file-evidence capture.
        /// </summary>
        /// <param name="Role">Stable scenario role used to select the capture.</param>
        /// <param name="Capture">Typed capture persisted by the scenario.</param>
        private sealed record AuthoredFileEvidenceCapture(
            string Role,
            TransformFileEvidenceCapture Capture);

        /// <summary>
        /// Scripted validation runner for post-pass control-plane validation tests.
        /// </summary>
        /// <param name="response">Observation returned for each validation request.</param>
        private sealed class ScriptedValidationRunner(
            TransformValidationObservation response) : ITransformValidationRunner
        {
            /// <summary>
            /// Validation ids that the runner was asked to execute.
            /// </summary>
            internal List<string> Calls { get; } = [];

            /// <inheritdoc/>
            public Task<TransformValidationObservation> RunAsync(
                long? iterationId,
                TransformTarget target,
                TransformContractValidation validation,
                int? pass,
                string captureSource,
                ILogger logger,
                CancellationToken cancellationToken)
            {
                Calls.Add(validation.Id);
                var startedAt = response.StartedAt == default
                    ? DateTime.UtcNow
                    : response.StartedAt;
                var completedAt = response.CompletedAt == default
                    ? startedAt.AddMilliseconds(response.DurationMs)
                    : response.CompletedAt;
                return Task.FromResult(response with {
                    IterationId = iterationId,
                    TargetId = target.Id,
                    Pass = pass,
                    ValidationId = validation.Id,
                    Name = validation.Id,
                    ContractCommand = validation.Command,
                    ActualCommand = validation.Command,
                    NormalizedCommand = validation.Command,
                    WorkingDirectory = target.WorkspaceDirectory,
                    StartedAt = startedAt,
                    CompletedAt = completedAt,
                    CaptureSource = captureSource
                });
            }
        }
    }
}
