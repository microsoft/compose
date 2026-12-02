////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_service_scenarios.cs
//
//  Abstract:
//      Tests for transform service read, run, delete, and authoring APIs.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Data.Sqlite;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform service test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform service scenario.
        /// </summary>
        private async Task<string> ExecuteTransformServiceScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "canonical-pattern-metadata" =>
                    ExecuteTransformCanonicalPatternMetadata(testCase),
                "reserved-pattern-ids" =>
                    ExecuteTransformContractReservedComposePatternIds(testCase),
                "scope-authority-validation" =>
                    ExecuteTransformContractScopeAuthorityValidation(testCase),
                "optional-authoring-sections" =>
                    ExecuteContractAllowsMissingOptionalAuthoringSections(testCase),
                "fixture-authorities" =>
                    ExecuteTransformContractFixtureAuthorities(testCase),
                "create-load" => ExecuteCreateAndLoadTransform(testCase),
                "read-api" => ExecuteTransformServiceReadApiContract(testCase),
                "run-api" => await ExecuteTransformServiceRunApiContract(testCase),
                "iteration-guidance" =>
                    await ExecuteTransformIterationGuidanceAndReviewFeedback(
                        testCase,
                        testCase.RequireInput("diff review-guidance").Text),
                "review-finding" =>
                    await ExecuteTransformReviewFindingHierarchyAndDetail(testCase),
                "iteration-selection" =>
                    await ExecuteTransformIterationOwnsCurrentCatalogSelection(testCase),
                "run-preflight-patterns" =>
                    await ExecuteTransformServiceRunPreflightPatterns(testCase),
                "delete-api" => await ExecuteTransformServiceDeleteApiContract(testCase),
                "authoring-api" =>
                    await ExecuteTransformServiceAuthoringApiContract(testCase),
                "database-authoring" =>
                    await ExecuteTransformServiceDatabaseBackedAuthoring(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform service operation `{operation}`.")
            };
        }

        /// <summary>
        /// Tests canonical pattern metadata and matcher forms are preserved by normalization.
        /// </summary>
        private static string ExecuteTransformCanonicalPatternMetadata(
            MarkdownScenarioCase testCase)
        {
            var results = new StringBuilder();
            var patterns = testCase.DeserializeInput<List<ChangePattern>>(
                "canonical patterns");
            var inferred = ChangePatternRules.NormalizePatternArtifact(patterns[0]);
            results.AppendLine($"PatternId={inferred.Id}");
            results.AppendLine($"PatternRole={inferred.PatternRole}");
            results.AppendLine($"PatternOperation={inferred.Operation}");
            results.AppendLine($"PatternTitle={inferred.Title}");
            results.AppendLine($"PatternDescription={inferred.Description}");
            results.AppendLine($"FindRuntimeKind={inferred.Find.Kind}");
            results.AppendLine($"FindRuntimePattern={inferred.Find.Pattern}");
            results.AppendLine($"FindRuntimeExample={inferred.Find.Example ?? "none"}");
            results.AppendLine($"FindRuntimePlaceholders={FormatValues(inferred.Find.Placeholders)}");
            results.AppendLine($"PatternRuntimeGlobs={FormatValues(inferred.Globs)}");
            results.AppendLine($"FixRuntimeKind={inferred.Ensure.Kind}");
            results.AppendLine($"FixRuntimePattern={inferred.Ensure.Pattern}");
            results.AppendLine($"FixRuntimeExample={inferred.Ensure.Example ?? "none"}");
            results.AppendLine($"FixRuntimePlaceholders={FormatValues(inferred.Ensure.Placeholders)}");
            var placeholderPattern = ChangePatternRules.NormalizePatternArtifact(patterns[1]);
            results.AppendLine($"PlaceholderId={placeholderPattern.Id}");
            results.AppendLine($"PlaceholderPatternRole={placeholderPattern.PatternRole}");
            results.AppendLine($"PlaceholderOperation={placeholderPattern.Operation}");
            results.AppendLine($"PlaceholderTitle={placeholderPattern.Title}");
            results.AppendLine($"PlaceholderDescription={placeholderPattern.Description}");
            results.AppendLine($"PlaceholderRuntimeKind={placeholderPattern.Find.Kind}");
            results.AppendLine($"PlaceholderRuntimePattern={placeholderPattern.Find.Pattern}");
            results.AppendLine($"PlaceholderRuntimeExample={placeholderPattern.Find.Example}");
            results.AppendLine($"PlaceholderRuntimePlaceholders={FormatValues(placeholderPattern.Find.Placeholders)}");
            results.AppendLine($"PlaceholderRuntimeGlobs={FormatValues(placeholderPattern.Globs)}");
            results.AppendLine(
                $"PlaceholderRuntimeMatches={Regex.IsMatch(patterns[1].Find.Example, placeholderPattern.Find.Pattern)}");
            return results.ToString().TrimEnd();
            static string FormatValues(IReadOnlyList<string> values) =>
                values is { Count: > 0 } ? string.Join(",", values) : "none";
        }

        /// <summary>
        /// Tests contract-authored pattern ids cannot use the Compose-owned evidence namespace.
        /// </summary>
        private static string ExecuteTransformContractReservedComposePatternIds(
            MarkdownScenarioCase testCase)
        {
            var results = new StringBuilder();
            foreach (var input in testCase.InputsOfKind("reserved contract")
                .OrderBy(input => input.Name, StringComparer.OrdinalIgnoreCase)) {
                var kind = input.Name["reserved contract".Length..].Trim();
                var contract = JsonSerializer.Deserialize<TransformContract>(
                    input.Text,
                    ScenarioDocument.JsonOptions);
                try {
                    contract.NormalizeAndValidate();
                    results.AppendLine($"{kind}: accepted");
                }
                catch (InvalidDataException ex) {
                    results.AppendLine($"{kind}: {ex.Message}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests scope authority is required and normalized by the transform contract schema.
        /// </summary>
        private static string ExecuteTransformContractScopeAuthorityValidation(
            MarkdownScenarioCase testCase)
        {
            var results = new StringBuilder();
            var schema = TransformService.GetContractSchema();
            results.AppendLine($"RequiredFields={string.Join(",", schema.RequiredFields)}");
            results.AppendLine($"AuthorityEnum={string.Join(",", schema.Enums["scope.authority"])}");
            var search = testCase.DeserializeInput<TransformContract>(
                "search authority contract").NormalizeAndValidate();
            results.AppendLine($"SearchAuthority={search.Scope.Authority}");
            var issue = testCase.DeserializeInput<TransformContract>(
                "issue authority contract").NormalizeAndValidate();
            results.AppendLine($"IssueAuthority={issue.Scope.Authority}");
            AppendContractException(results, "MissingAuthority",
                testCase.DeserializeInput<TransformContract>("missing authority contract"));
            AppendContractException(results, "InvalidAuthority",
                testCase.DeserializeInput<TransformContract>("invalid authority contract"));
            AppendContractException(results, "IssueWithoutImports",
                testCase.DeserializeInput<TransformContract>("issue without imports contract"));
            AppendContractException(results, "SearchWithIssues", issue with {
                Name = "Search With Issues",
                Scope = issue.Scope with {
                    Authority = TransformScopeAuthority.Search
                }
            });
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests missing optional authoring sections are allowed.
        /// </summary>
        private string ExecuteContractAllowsMissingOptionalAuthoringSections(
            MarkdownScenarioCase testCase)
        {
            var tempDir = CreateTempDirectory();
            var workspaceDir = Path.Combine(tempDir, "workspace");
            Directory.CreateDirectory(workspaceDir);
            FileUtils.WriteFile(Path.Combine(workspaceDir, TargetEntry.DefaultProjectFileName), "{}");
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                tempDir);
            FileUtils.WriteFile(
                targetsPath,
                JsonSerializer.Serialize(
                    catalog,
                    Settings.DefaultSerializerOptions));
            var service = new TransformService(
                new Settings {
                    WorkspaceDirectory = workspaceDir,
                    TargetCatalogPath = targetsPath
                },
                Path.Combine(tempDir, ".compose", "compose"));
            var create = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("saved contract"));
            var diagnosticCodes = create.Diagnostics
                .Select(diagnostic => diagnostic.Code)
                .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var results = new StringBuilder();
            results.AppendLine($"SaveOk={create.Ok}");
            results.AppendLine($"DiagnosticCount={create.Diagnostics.Count}");
            results.AppendLine($"Diagnostics={(diagnosticCodes.Length == 0 ? "none" : string.Join(",", diagnosticCodes))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests checked-in transform contract fixtures include both search and issue authority examples.
        /// </summary>
        private static string ExecuteTransformContractFixtureAuthorities(
            MarkdownScenarioCase testCase)
        {
            var results = new StringBuilder();
            var issueCount = 0;
            foreach (var input in testCase.InputsOfKind("contract")
                .OrderBy(input => input.Name, StringComparer.OrdinalIgnoreCase)) {
                if (!string.Equals(
                    input.Language,
                    "json",
                    StringComparison.OrdinalIgnoreCase)) {
                    throw new InvalidDataException(
                        $"Scenario input `## {input.Name}` must use a `json` fence.");
                }
                var fixtureName = input.Name["contract".Length..].Trim();
                var json = input.Text;
                var contract = TransformContract.Parse(json);
                var authority = contract.Scope.Authority;
                var selectorCount = contract.Scope.Issues?.Imports.Count ?? 0;
                if (TransformScopeAuthority.IsIssue(authority)) {
                    issueCount++;
                }
                results.AppendLine($"{fixtureName}: authority={authority}, issueImports={selectorCount}");
            }
            results.AppendLine($"IssueAuthorityFixtures={issueCount}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests creating a transform, saving it, and loading it back through the public transform model.
        /// </summary>
        private string ExecuteCreateAndLoadTransform(MarkdownScenarioCase testCase)
        {
            var tempDir = CreateTempDirectory();
            var input = testCase.DeserializeInput<CreateLoadInput>("create input");
            var authoredCatalog = testCase.DeserializeInput<TargetCatalog>("target catalog");
            var catalog = authoredCatalog with {
                Targets = [.. authoredCatalog.Targets.Select(target => target with {
                    LocalPath = ResolveAuthoredScenarioPath(
                        tempDir,
                        target.LocalPath,
                        $"Target `{target.Id}` local path"),
                    Project = ResolveAuthoredScenarioPath(
                        tempDir,
                        target.Project,
                        $"Target `{target.Id}` project path")
                })]
            };
            var results = new StringBuilder();
            var transform = CreateContractTransform(
                input.Instructions,
                tempDir,
                catalog,
                filterSettings: testCase.DeserializeInput<FilterSettings>("filter settings"),
                useBlankDatabaseTemplate: false);
            results.AppendLine("# After Create");
            results.AppendLine($"IdIsGuid: {Guid.TryParse(transform.Id, out _)}");
            results.AppendLine($"ContractPersisted: {transform.LoadTransformContract().Goal.Contains(input.Instructions)}");
            var target = transform.GetFirstTarget();
            results.AppendLine($"ProjectPath: {NormalizeTempPath(tempDir, target.ProjectPath)}");
            results.AppendLine($"RootIncludedPatterns: {string.Join(",", transform.FilterSettings.IncludedPatterns)}");
            results.AppendLine($"RootExcludedPatternsCount: {transform.FilterSettings.ExcludedPatterns.Length}");
            results.AppendLine($"ProjectIncludedPatterns: {string.Join(",", target.FilterSettings.IncludedPatterns)}");
            results.AppendLine($"ProjectExcludedPatternsCount: {target.FilterSettings.ExcludedPatterns.Length}");
            results.AppendLine($"Status: {transform.Status}");
            results.AppendLine($"DatabaseExists: {File.Exists(transform.DatabaseFilePath)}");
            transform.Status = TransformLifecycleStatus.Ready;
            results.AppendLine("# After Status = Ready");
            results.AppendLine($"Status: {transform.Status}");
            transform.Status = TransformLifecycleStatus.Pending;
            results.AppendLine("# After Status = Pending");
            results.AppendLine($"Status: {transform.Status}");
            transform.Status = TransformLifecycleStatus.Ready;
            transform.Save();
            var loadedTransform = Transform.Load(transform.StateDirectory);
            results.AppendLine("# After Save and Load");
            results.AppendLine($"IdPreserved: {transform.Id == loadedTransform.Id}");
            results.AppendLine($"ContractPreserved: {transform.LoadTransformContract().Goal == loadedTransform.LoadTransformContract().Goal}");
            results.AppendLine($"StatusPreserved: {transform.Status == loadedTransform.Status}");
            var loadedTarget = loadedTransform.GetFirstTarget();
            var loadedSnapshot = TransformDatabase.Open(loadedTransform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(loadedTransform, loadedTarget.Id);
            results.AppendLine("# DB runtime materialization");
            results.AppendLine($"TargetStatusLoaded: {loadedSnapshot.State is not null}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the shared transform service read API contract over a durable transform fixture.
        /// </summary>
        private string ExecuteTransformServiceReadApiContract(MarkdownScenarioCase testCase)
        {
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var activityEvent = new TransformEventSink(transform).Emit(
                testCase.RequireString("eventKind"),
                testCase.DeserializeInput<TransformEventEmitOptions>("activity event"));
            var results = new StringBuilder();
            results.AppendLine("# List");
            foreach (var summary in service.ListTransforms().OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)) {
                AppendServiceTransformSummary(results, summary);
            }
            results.AppendLine("# Status");
            var status = service.GetTransformSummary(transform.Name);
            AppendServiceTransformSummary(results, status);
            results.AppendLine($"LastEventMatches={status.LastEventAt == activityEvent.Timestamp}");
            results.AppendLine("# Targets");
            foreach (var target in service.ListTransformTargets(transform.Name)) {
                results.AppendLine(
                    $"{target.TargetId}: Status={target.CurrentStatus}, Decision={target.DecisionKind?.ToString() ?? "none"}, " +
                    $"CanResume={target.CanResumeOrRetry}, Changes={target.ChangedFileCount}, FailedValidations={target.FailedValidationCount}, " +
                    $"Activity={target.Activity?.Summary ?? "none"}");
            }
            results.AppendLine("# Target Groups");
            foreach (var targetGroup in service.ListTargetGroups(transform.Name)) {
                results.AppendLine(
                    $"{targetGroup.DisplayIndex}: Id={targetGroup.Id}, Selector={targetGroup.TargetSelector}, Title={targetGroup.Title}, " +
                    $"Basis={targetGroup.Basis}, TargetCount={targetGroup.TargetCount}, Targets={string.Join(",", targetGroup.TargetIds)}");
            }
            results.AppendLine("# Observe");
            AppendDashboardSnapshotSummary(results, service, transform.Name);
            results.AppendLine("# Observe Target");
            AppendDashboardTargetDetailSummary(
                results,
                service,
                transform.Name,
                testCase.RequireString("targetId"));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the shared transform service run API selection and acceptance contract without invoking Copilot.
        /// </summary>
        private async Task<string> ExecuteTransformServiceRunApiContract(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ServiceRunApiInput>("run selectors");
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var results = new StringBuilder();
            AppendServiceIterationSummary(results, "Dry-iteration selector", await service.RunTransformAsync(
                transform.Name,
                input.StatusSelector,
                dryRun: true,
                logger: logger));
            await AppendServiceExceptionSummary(results, "Missing acceptance", () =>
                service.RunTransformAsync(transform.Name, input.StatusSelector, logger: logger));
            AppendServiceIterationSummary(results, "Status selector", await service.RunTransformAsync(
                transform.Name,
                input.StatusSelector,
                acceptCriteria: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Name selector", await service.RunTransformAsync(
                transform.Name,
                input.NameSelector,
                patternSelector: input.PatternSelector,
                dryRun: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Regex selector", await service.RunTransformAsync(
                transform.Name,
                input.RegexSelector,
                guidance: input.Guidance,
                dryRun: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Label selector", await service.RunTransformAsync(
                transform.Name,
                input.LabelSelector,
                dryRun: true,
                logger: logger));
            var targetGroupServiceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var targetGroupService = targetGroupServiceFixture.Service;
            var targetGroupTransform = targetGroupServiceFixture.Transform;
            var targetGroup = targetGroupService.ListTargetGroups(targetGroupTransform.Name).Single();
            AppendServiceIterationSummary(results, "Target group selector", await targetGroupService.RunTransformAsync(
                targetGroupTransform.Name,
                targetGroup.TargetSelector,
                dryRun: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Raw target group id selector", await targetGroupService.RunTransformAsync(
                targetGroupTransform.Name,
                targetGroup.Id,
                dryRun: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Unknown target group selector", await targetGroupService.RunTransformAsync(
                targetGroupTransform.Name,
                input.UnknownTargetGroupSelector,
                dryRun: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Bad status selector", await service.RunTransformAsync(
                transform.Name,
                input.BadStatusSelector,
                acceptCriteria: true,
                logger: logger));
            AppendServiceIterationSummary(results, "Bad regex selector", await service.RunTransformAsync(
                transform.Name,
                input.BadRegexSelector,
                acceptCriteria: true,
                logger: logger));
            await AppendServiceExceptionSummary(results, "Bad pattern selector", () =>
                service.RunTransformAsync(transform.Name, input.StatusSelector, patternSelector: input.BadPatternSelector,
                    acceptCriteria: true, logger: logger));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Verifies durable run guidance and revision-bound review feedback across sequential iterations.
        /// </summary>
        private async Task<string> ExecuteTransformIterationGuidanceAndReviewFeedback(
            MarkdownScenarioCase testCase,
            string diff)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(diff, nameof(diff));
            var authoredFileEvidence = testCase.DeserializeInput<IterationFileEvidence>("file evidence");
            var authoredPass = testCase.DeserializeInput<TargetPassUpdate>("review pass");
            var authoredValidation = testCase.DeserializeInput<TransformValidationObservation>("validation observation");
            var feedback = testCase.DeserializeInput<IterationGuidanceFeedback>("review feedback");
            var scriptedPass = testCase.DeserializeInput<TargetPassUpdate>(
                "scripted guidance pass");
            var scriptedDecision = testCase.DeserializeInput<TargetExecutionDecisionUpdate>(
                "scripted guidance decision");
            var observedGuidance = new List<(string TargetId, string Guidance)>();
            var serviceFixture = CreateTransformServiceContractFixture(
                includeBlockedProject: false,
                transformTargetExecutor: (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => {
                    observedGuidance.Add((target.Id, guidance));
                    var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
                    database.RecordTargetPass(
                        target.Root,
                        target,
                        scriptedPass with { Claim = queueClaim });
                    database.SetDecisionKind(
                        target.Root,
                        target,
                        scriptedDecision with { Claim = queueClaim });
                    return Task.CompletedTask;
                });
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var results = new StringBuilder();
            var initial = await service.RunTransformAsync(
                transform.Name,
                feedback.InitialSelector,
                acceptCriteria: true,
                logger: logger);
            results.AppendLine($"InitialIteration={initial.IterationId}");
            transform = service.GetTransform(transform.Name);
            var alphaTarget = transform.GetTarget("alpha-api");
            var alphaFile = Path.Combine(alphaTarget.WorkspaceDirectory, "alpha.cs");
            var fileEvidence = new TransformFileEvidenceCapture {
                CaptureId = authoredFileEvidence.CaptureId,
                TargetId = alphaTarget.Id,
                Source = authoredFileEvidence.Source,
                Status = authoredFileEvidence.Status,
                CapturedAt = authoredFileEvidence.CapturedAt,
                Changes = [.. authoredFileEvidence.Changes.Select(change =>
                    new TransformFileEvidenceChange {
                        Ordinal = change.Ordinal,
                        Path = Path.Combine(alphaTarget.WorkspaceDirectory, change.Path),
                        ChangeType = change.ChangeType,
                        Diff = diff,
                        HunksJson = change.HunksJson
                    })]
            };
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordTargetPass(
                transform,
                alphaTarget,
                authoredPass with {
                    ChangedFiles = [new FileTransform(alphaFile, FileChangeKind.Modified)],
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            database.MaterializeTargetEditGroups(transform, alphaTarget);
            var reviewIndex = service.GetTransformReviewIndex(transform.Name);
            var groupKey = reviewIndex.RootGroupKeys[0];
            var reviewGroup = reviewIndex.Groups[groupKey];
            var locationKey = reviewGroup.ChangeKeys
                .SelectMany(changeKey => reviewIndex.Changes[changeKey].LocationKeys)
                .First(locationKey => reviewIndex.Locations[locationKey].TargetId == "alpha-api");
            var approved = service.SaveCurrentTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionInput(
                    groupKey,
                    TransformReviewDecisionKinds.Approved));
            var approvalDecisionFileCount = service.GetTransformReviewDecisions(transform.Name)
                .Decisions
                .Sum(decision => decision.Files.Count);
            results.AppendLine($"ApprovalDecisionFiles={approvalDecisionFileCount}");
            await AppendServiceExceptionSummary(results, "Stale decision revision", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = 0,
                        ScopeKey = locationKey,
                        Decision = TransformReviewDecisionKinds.Approved
                    })));
            var inferredScope = service.SaveCurrentTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionInput(
                    groupKey,
                    TransformReviewDecisionKinds.Approved));
            results.AppendLine(
                $"InferredReviewScope={inferredScope.Decisions.Single().ScopeKind}," +
                $"ScopeMatch={inferredScope.Decisions.Single().ScopeKey == groupKey}");
            var cleared = service.ClearCurrentTransformReviewDecision(
                transform.Name,
                new TransformReviewScope(groupKey));
            await AppendServiceExceptionSummary(results, "Missing explicit decision", () => Task.FromResult(
                service.ClearTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionClearRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = 0,
                        ScopeKey = groupKey
                    })));
            var nested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = 0,
                    ScopeKey = locationKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.Nested
                });
            var nestedDecision = service.GetTransformReviewDecisions(
                transform.Name,
                locationKey)
                .Decisions.Single();
            results.AppendLine(
                $"ReviewDecisionAncestors={string.Join(",", nestedDecision.Ancestors.Select(ancestor => ancestor.ScopeKind))}");
            results.AppendLine(
                $"ReviewDecisionFiles={nestedDecision.Files.Count}:{nestedDecision.Files.Single().TargetId}:{nestedDecision.Files.Single().File}");
            await AppendServiceExceptionSummary(results, "Conflicting parent feedback", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = nested.DecisionRevision,
                        ScopeKey = groupKey,
                        Decision = TransformReviewDecisionKinds.ChangesRequested,
                        Feedback = feedback.Parent
                    })));
            var parentApproved = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = nested.DecisionRevision,
                    ScopeKey = groupKey,
                    Decision = TransformReviewDecisionKinds.Approved
                });
            await AppendServiceExceptionSummary(results, "Redundant child approval", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = parentApproved.DecisionRevision,
                        ScopeKey = locationKey,
                        Decision = TransformReviewDecisionKinds.Approved
                    })));
            var clearedNested = service.ClearTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionClearRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = parentApproved.DecisionRevision,
                    ScopeKey = locationKey
                });
            var parentRequested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = clearedNested.DecisionRevision,
                    ScopeKey = groupKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.Parent
                });
            results.AppendLine(
                $"ReviewTransitions=approved:{approved.Decisions.Count}/v{approved.DecisionRevision}," +
                $"cleared:{cleared is null}," +
                $"nested:{nested.Decisions.Count}/v{nested.DecisionRevision}," +
                $"parent-approved:{parentApproved.Decisions.Count}/v{parentApproved.DecisionRevision}," +
                $"parent:{parentRequested.Decisions.Count}/v{parentRequested.DecisionRevision}");
            var reviewWithDecisions = service.GetTransformReviewIndex(
                transform.Name,
                includeDecisionState: true);
            var decisionSummary = service.GetTransformReviewDecisionSummary(
                transform.Name,
                reviewIndex.SourceIterationId.Value);
            var decisionList = service.GetTransformReviewDecisions(
                transform.Name,
                groupKey);
            var scopeSummary = service.GetTransformReviewScopeSummary(
                transform.Name,
                groupKey);
            results.AppendLine($"ReviewDecisionSummary={decisionSummary.ApprovedCount}/{decisionSummary.ChangesRequestedCount}/{decisionSummary.TotalCount}");
            results.AppendLine($"ReviewDecisionList={decisionList.Decisions.Count}:{decisionList.Decisions.Single().Label}:{decisionList.Decisions.Single().LocationCount}");
            results.AppendLine($"ReviewScopeSummary={scopeSummary.Label}:{scopeSummary.LocationCount}");
            results.AppendLine($"ReviewReadDecisions={reviewWithDecisions.DecisionState?.Decisions.Count ?? 0}");
            results.AppendLine($"ReviewReadFeedback={reviewWithDecisions.DecisionState?.Decisions.Single().Feedback}");
            results.AppendLine($"CachedReviewOmitsDecisions={service.GetTransformReviewIndex(transform.Name).DecisionState is null}");
            await AppendServiceExceptionSummary(results, "Locked descendant", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = parentRequested.DecisionRevision,
                        ScopeKey = locationKey,
                        Decision = TransformReviewDecisionKinds.Approved
                    })));
            var clearedAll = service.ClearAllTransformReviewDecisions(
                transform.Name,
                new TransformReviewDecisionClearRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = service.GetTransformReviewFindings(transform.Name).FindingsRevision,
                    ExpectedDecisionRevision = parentRequested.DecisionRevision
                });
            results.AppendLine($"ClearedAllReview={clearedAll is null}");
            var currentAlphaSnapshot = database.LoadTargetExecutionSnapshot(transform, alphaTarget.Id);
            database.RecordValidationObservation(
                transform,
                alphaTarget,
                authoredValidation with {
                    TargetId = alphaTarget.Id,
                    Pass = currentAlphaSnapshot.State?.CompletedPassCount,
                    SourceRevision = currentAlphaSnapshot.State?.SourceRevision,
                    WorkingDirectory = alphaTarget.WorkspaceDirectory,
                });
            var reviewFindings = service.GetTransformReviewFindings(transform.Name);
            var validationFinding = reviewFindings.Validations.Single(validation =>
                validation.ValidationId == "test");
            var validationTarget = validationFinding.Targets.Single(target =>
                target.TargetId == "alpha-api");
            var validationRequested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = reviewFindings.FindingsRevision,
                    ExpectedDecisionRevision = 0,
                    ScopeKey = validationFinding.ScopeKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.Validation
                });
            results.AppendLine($"ValidationFeedbackScope={validationRequested.Decisions.Single().ScopeKind}");
            await AppendServiceExceptionSummary(results, "Locked validation target feedback", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        FindingsRevision = reviewFindings.FindingsRevision,
                        ExpectedDecisionRevision = validationRequested.DecisionRevision,
                        ScopeKey = validationTarget.ScopeKey,
                        Decision = TransformReviewDecisionKinds.ChangesRequested,
                        Feedback = feedback.ValidationTarget
                    })));
            var buildFinding = reviewFindings.Validations.Single(validation =>
                validation.ValidationId == "build");
            var buildTarget = buildFinding.Targets.Single(target =>
                target.TargetId == "alpha-api");
            var validationTargetRequested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = reviewFindings.FindingsRevision,
                    ExpectedDecisionRevision = validationRequested.DecisionRevision,
                    ScopeKey = buildTarget.ScopeKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.FollowUp
                });
            await AppendServiceExceptionSummary(results, "Conflicting validation parent feedback", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        FindingsRevision = reviewFindings.FindingsRevision,
                        ExpectedDecisionRevision = validationTargetRequested.DecisionRevision,
                        ScopeKey = buildFinding.ScopeKey,
                        Decision = TransformReviewDecisionKinds.ChangesRequested,
                        Feedback = feedback.Validation
                    })));
            var validationDecisionList = service.GetTransformReviewDecisions(
                transform.Name,
                validationFinding.ScopeKey);
            var validationSelection = service.GetTransformReviewIterationSelection(transform.Name);
            results.AppendLine(
                $"ValidationFeedback={validationDecisionList.Decisions.Count}," +
                $"DecisionTargets={string.Join(",", validationDecisionList.Decisions.SelectMany(decision => decision.TargetIds).Distinct())}," +
                $"Targets={string.Join(",", validationSelection.TargetIds)}," +
                $"Locations={validationSelection.RequestedLocationCount}");
            parentRequested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = validationTargetRequested.DecisionRevision,
                    ScopeKey = groupKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.FollowUp
                });
            results.AppendLine(
                $"CodeFeedbackScope={parentRequested.Decisions.Single(decision => decision.ScopeKey == groupKey).ScopeKind}");
            var selectedRequest = new TransformReviewIterationRequest {
                SourceIterationId = reviewIndex.SourceIterationId.Value,
                ReviewRevision = reviewIndex.ReviewRevision,
                FindingsRevision = reviewFindings.FindingsRevision,
                ExpectedDecisionRevision = parentRequested.DecisionRevision,
                SelectedScopeKeys = [groupKey, buildTarget.ScopeKey],
                SelectedTargetIds = [feedback.TargetId],
                InitialContextKinds = [
                    TransformIterationContextKinds.IssueFindings,
                    TransformIterationContextKinds.PatternFindings
                ]
            };
            var selectedFeedback = service.GetTransformReviewIterationSelection(
                transform.Name,
                selectedRequest);
            results.AppendLine(
                $"SelectedFeedback={selectedFeedback.RequestedChangesCount}," +
                $"Targets={string.Join(",", selectedFeedback.TargetIds)}," +
                $"Locations={selectedFeedback.RequestedLocationCount}");
            var selectorRequest = new TransformReviewTargetSelectorRequest {
                SourceIterationId = selectedRequest.SourceIterationId,
                ReviewRevision = selectedRequest.ReviewRevision,
                FindingsRevision = selectedRequest.FindingsRevision,
                ExpectedDecisionRevision = selectedRequest.ExpectedDecisionRevision,
                SelectedScopeKeys = selectedRequest.SelectedScopeKeys,
                TargetSelector = feedback.EmptySelector
            };
            var emptySelector = service.ResolveTransformReviewTargetSelector(
                transform.Name,
                selectorRequest);
            results.AppendLine($"EmptyReviewSelector={emptySelector.TargetIds.Count}");
            await AppendServiceExceptionSummary(results, "Invalid review regex", () =>
                Task.FromResult(service.ResolveTransformReviewTargetSelector(
                    transform.Name,
                    selectorRequest with { TargetSelector = feedback.InvalidRegexSelector })));
            await AppendServiceExceptionSummary(results, "Unknown feedback package", () =>
                Task.FromResult(service.GetTransformReviewIterationSelection(
                    transform.Name,
                    selectedRequest with {
                        SelectedScopeKeys = [TransformReviewKeys.EncodeValidation(
                            "unknown")]
                    })));
            await AppendServiceExceptionSummary(results, "Stale feedback package selection", () =>
                Task.FromResult(service.GetTransformReviewIterationSelection(
                    transform.Name,
                    selectedRequest with {
                        ExpectedDecisionRevision = selectedRequest.ExpectedDecisionRevision - 1
                    })));
            await AppendServiceExceptionSummary(results, "Unknown feedback target", () =>
                Task.FromResult(service.GetTransformReviewIterationSelection(
                    transform.Name,
                    selectedRequest with {
                        SelectedTargetIds = [feedback.UnknownTarget]
                    })));
            await AppendServiceExceptionSummary(results, "Omitted review target", () =>
                service.RunTransformAsync(
                    transform.Name,
                    feedback.OmittedTargetSelector,
                    acceptCriteria: true,
                    logger: logger));
            results.AppendLine($"IterationAfterRejectedRun={service.GetTransform(transform.Name).QueueState.IterationId}");
            observedGuidance.Clear();
            long? startedIterationId = null;
            var publishedFindings = service.GetTransformReviewFindings(transform.Name);
            var publishedReviewRestartRetained = false;
            var guided = await service.RunTransformReviewIterationAsync(
                transform.Name,
                request: selectedRequest,
                guidance: feedback.Guidance,
                agentOptions: new TransformRunAgentOptions(
                    feedback.Model,
                    Enum.Parse<Microsoft.Extensions.AI.ReasoningEffort>(
                        feedback.ReasoningEffort,
                        ignoreCase: true)),
                onIterationStarted: iterationId => {
                    startedIterationId = iterationId;
                    TransformService.ResetTransformReviewIndexCache();
                    var retainedReview = service.GetTransformReviewIndex(transform.Name);
                    var retainedFindings = service.GetTransformReviewFindings(transform.Name);
                    publishedReviewRestartRetained =
                        retainedReview.ReviewRevision == reviewIndex.ReviewRevision
                        && retainedReview.RootGroupKeys.SequenceEqual(reviewIndex.RootGroupKeys)
                        && retainedReview.Changes.Count == reviewIndex.Changes.Count
                        && retainedReview.Groups.Count == reviewIndex.Groups.Count
                        && retainedReview.Locations.Count == reviewIndex.Locations.Count
                        && retainedReview.Issues.Count == reviewIndex.Issues.Count
                        && retainedReview.Patterns.Count == reviewIndex.Patterns.Count
                        && retainedReview.Regions.Count == reviewIndex.Regions.Count
                        && !retainedReview.DecisionsEnabled
                        && retainedFindings.FindingsRevision == publishedFindings.FindingsRevision
                        && retainedFindings.Validations.Count == publishedFindings.Validations.Count
                        && retainedFindings.Validations.Sum(item => item.Targets.Count)
                            == publishedFindings.Validations.Sum(item => item.Targets.Count);
                },
                logger: logger);
            results.AppendLine($"DurableStartAcknowledged={startedIterationId == guided.IterationId}");
            results.AppendLine($"PublishedReviewRestartRetained={publishedReviewRestartRetained}");
            AppendServiceIterationSummary(results, "Guided follow-up", guided);
            var current = service.GetTransform(transform.Name);
            results.AppendLine(
                $"GuidedSelection=Mode:{guided.TargetSelectionMode}," +
                $"Selector:{guided.TargetSelector ?? "none"}," +
                $"Selected:{guided.Targets.Count}," +
                $"Catalog:{current.QueueState.CatalogTargetCount}");
            results.AppendLine(
                $"InitialContext={string.Join(",", current.QueueState.InitialContextKinds)}");
            var latestAgentSelection = service.GetLatestTransformRunAgentSelection(transform.Name);
            var reviewState = service.GetTransformReviewState(transform.Name, reviewIndex.SourceIterationId.Value);
            var activeDecisionList = service.GetTransformReviewDecisions(transform.Name);
            var consumedDecisionSummary = service.GetTransformReviewDecisionSummary(
                transform.Name,
                reviewIndex.SourceIterationId.Value);
            var alphaGuidance = TransformDatabase.OpenReadOnly(current.DatabaseFilePath)
                .LoadIterationGuidance(current, guided.IterationId.Value, "alpha-api");
            var betaGuidance = TransformDatabase.OpenReadOnly(current.DatabaseFilePath)
                .LoadIterationGuidance(current, guided.IterationId.Value, "beta-worker");
            results.AppendLine($"ReviewConsumedBy={reviewState.ConsumedByIterationId}");
            results.AppendLine($"LatestAgentSelection={latestAgentSelection.Model}/{latestAgentSelection.ReasoningEffort}");
            results.AppendLine($"ActiveReviewDecisionsAfterCarry={activeDecisionList.Decisions.Count}");
            results.AppendLine($"ConsumedReviewSummary={consumedDecisionSummary.TotalCount}");
            results.AppendLine($"AlphaGuidance={string.Join(",", alphaGuidance.Select(entry => entry.Source))}");
            results.AppendLine($"BetaGuidance={string.Join(",", betaGuidance.Select(entry => entry.Source))}");
            var alphaReviewGuidance = alphaGuidance.Single(entry =>
                entry.Source is TransformIterationGuidanceSources.Review
                && entry.ReviewScopeKind is TransformReviewKeys.GroupKind);
            var validationTargetReviewGuidance = alphaGuidance.Single(entry =>
                entry.Source is TransformIterationGuidanceSources.Review
                && entry.ReviewScopeKind is TransformReviewKeys.ValidationTargetKind);
            var reviewLocations = reviewGroup.ChangeKeys
                .SelectMany(changeKey => reviewIndex.Changes[changeKey].LocationKeys)
                .Distinct(StringComparer.Ordinal)
                .Select(key => reviewIndex.Locations[key])
                .ToList();
            var alphaReviewLocations = reviewLocations
                .Where(location => location.TargetId == "alpha-api")
                .ToList();
            var otherReviewFiles = reviewLocations
                .Where(location => location.TargetId != "alpha-api")
                .Select(location => location.File)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            results.AppendLine($"ReviewGuidanceFeedback={alphaReviewGuidance.Content}");
            results.AppendLine($"ReviewGuidanceTargetLocations={alphaReviewLocations.Count(location => alphaReviewGuidance.ReviewContext.Contains($"`{location.File}", StringComparison.Ordinal))}/{alphaReviewLocations.Count}");
            results.AppendLine($"ReviewGuidanceOmitsOtherTargets={otherReviewFiles.All(file => !alphaReviewGuidance.ReviewContext.Contains($"`{file}", StringComparison.Ordinal))}");
            results.AppendLine($"ValidationTargetGuidanceFeedback={validationTargetReviewGuidance.Content}");
            results.AppendLine($"ValidationTargetGuidanceHasApplication={validationTargetReviewGuidance.ReviewContext.Contains("Validation `build` on target `alpha-api`", StringComparison.Ordinal)}");
            var promptDirectory = CreateTempDirectory();
            var startingPromptArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var startingPrompt = TransformExecutionAgent.BuildExecutionAgentPrompt(
                current.GetTarget("alpha-api"),
                promptDirectory,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: 1),
                contextArtifacts: startingPromptArtifacts);
            var continuedPromptArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var continuedPrompt = TransformExecutionAgent.BuildExecutionAgentPrompt(
                current.GetTarget("alpha-api"),
                promptDirectory,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(
                    Pass: 0,
                    Focus: "Continue from the latest decision.",
                    HasRetainedSessionContext: true),
                contextArtifacts: continuedPromptArtifacts);
            var reviewFeedbackFile = Directory
                .GetFiles(
                    Path.Combine(promptDirectory, "review-feedback"),
                    "review-feedback-*.md")
                .Single();
            var reviewFeedbackContent = File.ReadAllText(reviewFeedbackFile);
            var validationSpill = Directory
                .GetFiles(
                    Path.Combine(promptDirectory, "execution-context"),
                    "execution-validations-*.md")
                .Single();
            results.AppendLine($"StartingPromptStartsFocus={startingPrompt.StartsWith("## Focus", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptHasTask={startingPrompt.Contains("Complete the transformation", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptHasFocus={startingPrompt.Contains("## Focus", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptHasGuidance={startingPrompt.Contains("## Guidance", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptReferencesReviewFeedback={startingPrompt.Contains(reviewFeedbackFile, StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptHasValidation={startingPrompt.Contains("## Validation results", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptReferencesValidation={startingPrompt.Contains(validationSpill, StringComparison.Ordinal)}");
            results.AppendLine($"ValidationSpillHasPriorFailure={File.ReadAllText(validationSpill).Contains("Service contract tests failed.", StringComparison.Ordinal)}");
            results.AppendLine("ReviewFeedbackFile:");
            results.AppendLine(reviewFeedbackContent);
            results.AppendLine($"ReviewFeedbackFileOmitsGuidance={!reviewFeedbackContent.Contains("## Guidance", StringComparison.Ordinal)}");
            results.AppendLine($"ReviewFeedbackFileOmitsMetadata={!reviewFeedbackContent.Contains("Source iteration", StringComparison.Ordinal) && !reviewFeedbackContent.Contains("rv1.", StringComparison.Ordinal)}");
            results.AppendLine($"PromptHasGuidancePrecedence={startingPrompt.Contains("Additional guidance takes precedence", StringComparison.Ordinal)}");
            results.AppendLine($"StartingPromptArtifacts={string.Join(",", startingPromptArtifacts.Select(artifact => artifact.Label))}");
            results.AppendLine($"PromptIsInline={!continuedPrompt.Contains("pass-objective.md", StringComparison.Ordinal)}");
            results.AppendLine($"PromptHasFocus={continuedPrompt.Contains("## Focus", StringComparison.Ordinal)}");
            results.AppendLine($"PromptFocusPrecedesReviewFeedback={continuedPrompt.IndexOf("## Focus", StringComparison.Ordinal) < continuedPrompt.IndexOf("## Review feedback", StringComparison.Ordinal)}");
            results.AppendLine($"PromptReferencesReviewFeedback={continuedPrompt.Contains(reviewFeedbackFile, StringComparison.Ordinal)}");
            results.AppendLine($"PromptUsesRetainedContext={continuedPrompt.Contains("Consult when retained session context or the current focus is insufficient", StringComparison.Ordinal)}");
            results.AppendLine($"PromptKeepsFeedbackOutOfLine={alphaGuidance.Where(entry => entry.Source is TransformIterationGuidanceSources.Review).All(entry => !continuedPrompt.Contains(entry.Content, StringComparison.Ordinal))}");
            results.AppendLine($"ContinuedPromptArtifacts={string.Join(",", continuedPromptArtifacts.Select(artifact => artifact.Label))}");
            results.AppendLine($"GuidanceOnlyHasConflictRule={TransformPromptSupport.BuildTargetExecutorInstructions(betaGuidance).Contains("conflicts with review feedback", StringComparison.Ordinal)}");
            results.AppendLine($"ObservedGuidedTargets={observedGuidance.Count(entry => !string.IsNullOrWhiteSpace(entry.Guidance))}");
            await AppendServiceExceptionSummary(results, "Consumed review immutable", () => Task.FromResult(
                service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        ExpectedDecisionRevision = parentRequested.DecisionRevision,
                        ScopeKey = groupKey,
                        Decision = TransformReviewDecisionKinds.Approved
                    })));
            var approvalReviewIndex = service.GetTransformReviewIndex(
                transform.Name,
                includeDecisionState: true);
            var carriedRequested = approvalReviewIndex.DecisionState.Decisions
                .Where(decision => decision.Decision is TransformReviewDecisionKinds.ChangesRequested)
                .ToList();
            results.AppendLine(
                $"CarriedFeedback=Code:{carriedRequested.Count(decision => !decision.ScopeKind.StartsWith("validation", StringComparison.Ordinal))}," +
                $"Findings:{carriedRequested.Count(decision => decision.ScopeKind.StartsWith("validation", StringComparison.Ordinal))}," +
                $"Text:{carriedRequested.Single(decision => !decision.ScopeKind.StartsWith("validation", StringComparison.Ordinal)).Feedback}");
            service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = approvalReviewIndex.SourceIterationId.Value,
                    ReviewRevision = approvalReviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = approvalReviewIndex.DecisionState?.DecisionRevision ?? 0,
                    ScopeKey = groupKey,
                    Decision = TransformReviewDecisionKinds.Approved
                });
            observedGuidance.Clear();
            var unguided = await service.RunTransformAsync(
                transform.Name,
                feedback.InitialSelector,
                acceptCriteria: true,
                logger: logger);
            results.AppendLine($"NextIteration={unguided.IterationId},Guidance={unguided.GuidanceApplied},Observed={observedGuidance.Count(entry => !string.IsNullOrWhiteSpace(entry.Guidance))}");
            var completedTransform = service.GetTransform(transform.Name);
            var carriedReview = TransformDatabase.OpenReadOnly(completedTransform.DatabaseFilePath)
                .LoadReviewState(completedTransform, unguided.IterationId.Value);
            var queueReviewIndex = service.GetTransformReviewIndex(
                transform.Name,
                includeDecisionState: true);
            results.AppendLine(
                $"CarriedReview={carriedReview.Decisions.Count(decision => decision.Decision is TransformReviewDecisionKinds.Approved)}/" +
                $"{carriedReview.Decisions.Count(decision => decision.Decision is TransformReviewDecisionKinds.ChangesRequested)}/" +
                $"v{carriedReview.DecisionRevision}");
            var queueLocationKey = queueReviewIndex.Locations.Values
                .First(location => location.TargetId == "alpha-api").Key;
            var queueReview = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = queueReviewIndex.SourceIterationId.Value,
                    ReviewRevision = queueReviewIndex.ReviewRevision,
                    ExpectedDecisionRevision = queueReviewIndex.DecisionState?.DecisionRevision ?? 0,
                    ScopeKey = queueLocationKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = feedback.Queue
                });
            var queue = service.InitTransformQueue(transform.Name, feedback.InitialSelector);
            var queueTransform = service.GetTransform(transform.Name);
            var activeIterationReview = service.GetTransformReviewIndex(
                transform.Name,
                includeDecisionState: true);
            var queueReviewState = service.GetTransformReviewState(
                transform.Name,
                queueReviewIndex.SourceIterationId.Value);
            var queueGuidance = TransformDatabase.OpenReadOnly(queueTransform.DatabaseFilePath)
                .LoadIterationGuidance(queueTransform, queueTransform.QueueState.IterationId.Value, "alpha-api");
            var queueReviewGuidance = queueGuidance.Single(entry =>
                entry.Source is TransformIterationGuidanceSources.Review
                && entry.ReviewScopeKind is TransformReviewKeys.LocationKind);
            var carriedValidationGuidance = queueGuidance.Count(entry =>
                entry.Source is TransformIterationGuidanceSources.Review
                && entry.ReviewScopeKind is TransformReviewKeys.ValidationTargetKind);
            results.AppendLine(
                $"QueueReview=v{queueReview.DecisionRevision},Iteration={queueTransform.QueueState.IterationId}," +
                $"ConsumedBy={queueReviewState.ConsumedByIterationId},Guidance={string.Join(",", queueGuidance.Select(entry => entry.Source))}," +
                $"Ok={queue.Ok}");
            results.AppendLine(
                $"CarriedValidationGuidance={carriedValidationGuidance}");
            results.AppendLine($"ActiveIterationReviewDecisions={activeIterationReview.DecisionState?.Decisions.Count ?? 0}");
            results.AppendLine($"QueueReviewFeedback={queueReviewGuidance.Content}");
            results.AppendLine($"QueueReviewApplication={queueReviewGuidance.ReviewContext}");
            var deleted = service.DeleteTransform(transform.Name, confirmed: true);
            results.AppendLine($"DeletedGuidedTransform={deleted.Deleted}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Verifies compact finding summaries, paged target detail, and capture-time output artifacts.
        /// </summary>
        private async Task<string> ExecuteTransformReviewFindingHierarchyAndDetail(
            MarkdownScenarioCase testCase)
        {
            var failures = testCase.DeserializeInput<List<TransformValidationObservation>>("validation failures");
            var paging = testCase.DeserializeInput<ReviewFindingPaging>("review finding paging");
            var results = new StringBuilder();
            var serviceFixture = CreateTransformServiceQueueFixture(
                targetCount: 5,
                transformTargetExecutor: (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => {
                    var targetDatabase = TransformDatabase.Open(target.Root.DatabaseFilePath);
                    targetDatabase.RecordTargetPass(
                        target.Root,
                        target,
                        new TargetPassUpdate {
                            Claim = queueClaim,
                            ObservedAt = DateTime.UtcNow,
                            HadChanges = false,
                            PassSummary = "Prepared target for review finding selection."
                        });
                    targetDatabase.SetDecisionKind(
                        target.Root,
                        target,
                        new TargetExecutionDecisionUpdate {
                            Claim = queueClaim,
                            Decision = ExecutionDecisionKind.Done,
                            Reason = "Prepared target for review finding selection."
                        });
                    return Task.CompletedTask;
                });
            var service = serviceFixture.Service;
            var createdTransform = serviceFixture.Transform;
            await service.RunTransformAsync(
                createdTransform.Name,
                "all",
                acceptCriteria: true,
                logger: logger);
            var transform = service.GetTransform(createdTransform.Name);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            foreach (var failure in failures) {
                RecordValidationFailure(failure);
            }
            var outputDirectory = Path.Combine(transform.StateDirectory, "validations");
            var capturedOutputArtifactCount = CountOutputArtifacts();
            results.AppendLine($"CapturedOutputArtifacts={capturedOutputArtifactCount}");
            var reviewPage = service.GetTransformReviewPage(transform.Name);
            var findingTree = reviewPage.Findings;
            var finding = findingTree.Validations.Single();
            var findingsProjectionLoads = new List<(string ValidationId, int TargetCount)>();
            service.TransformReviewFindingsLoadObserver = (_, validationId, targetCount) =>
                findingsProjectionLoads.Add((validationId, targetCount));
            var decoded = TransformReviewKeys.Decode(finding.ScopeKey);
            var compactSnapshots = database.LoadEvidenceValidationSnapshots(
                transform,
                transform.Targets.Select(target => target.Id),
                validationId: null,
                validationCommand: null,
                includeOutput: false);
            results.AppendLine(
                $"Index={findingTree.Operation},Count={findingTree.Validations.Count},Kind=validation,Scope=validation," +
                $"Title={finding.ValidationId},Status={(finding.FailedTargetCount > 0 ? "failed" : "missing")}," +
                $"Affected={finding.Groups.Sum(group => group.TargetCount)}," +
                $"Failed={finding.FailedTargetCount},Missing={finding.MissingTargetCount},Groups={finding.Groups.Count}");
            results.AppendLine($"ResultGroups={string.Join(
                " | ",
                finding.Groups.Select(group => $"{group.Label}: {group.Description}"))}");
            results.AppendLine(
                $"Decoded={decoded.Kind}/{string.Join(",", decoded.Components)}," +
                $"CompactOutputBodies={compactSnapshots.SelectMany(item => item.ValidationResults).Count(item => item.Output is not null)}");
            var summaryJson = JsonSerializer.Serialize(findingTree, Settings.DefaultSerializerOptions);
            results.AppendLine(
                $"CompactPayload=Target:{summaryJson.Contains("targetId", StringComparison.OrdinalIgnoreCase)}," +
                $"Command:{summaryJson.Contains("contractCommand", StringComparison.OrdinalIgnoreCase)
                    || summaryJson.Contains("executedCommand", StringComparison.OrdinalIgnoreCase)}," +
                $"OutputPath:{summaryJson.Contains("outputPath", StringComparison.OrdinalIgnoreCase)}," +
                $"Artifacts:{CountOutputArtifacts()}");
            var missingGroup = finding.Groups.Single(group => group.Status == "missing");
            var firstPage = service.GetTransformReviewChildren(
                transform.Name,
                missingGroup.ScopeKey,
                targetId: null,
                cursor: null,
                limit: 2);
            var secondPage = service.GetTransformReviewChildren(
                transform.Name,
                missingGroup.ScopeKey,
                targetId: null,
                cursor: firstPage.NextCursor,
                limit: 2);
            results.AppendLine(
                $"Page={secondPage.Operation},Size={secondPage.PageSize},Total={secondPage.TotalCount}," +
                $"Items={secondPage.Items.Count},Next={secondPage.HasNext}," +
                $"Kinds={string.Join(",", secondPage.Items.Select(item => item.Kind).Distinct())}," +
                $"Outputs=0," +
                $"Artifacts={CountOutputArtifacts()}");
            var selectedGroup = finding.Groups.Single(group =>
                group.TargetIds.Contains(paging.Target, StringComparer.OrdinalIgnoreCase));
            var filtered = service.GetTransformReviewChildren(
                transform.Name,
                selectedGroup.ScopeKey,
                targetId: paging.Target,
                cursor: null,
                limit: paging.FilteredLimit);
            var selected = filtered.Items.Single().ValidationTarget;
            var childProjectionLoadCount = findingsProjectionLoads.Count;
            TransformService.ResetTransformReviewIndexCache();
            var selectedDetail = service.GetTransformReviewNode(
                transform.Name,
                selected.ScopeKey,
                contextLines: 0,
                expectedFindingsRevision: findingTree.FindingsRevision,
                expectedContentRevision: selected.ContentRevision);
            var overlayOutput = service.GetTransformDashboardValidationOutputText(
                transform.Name,
                selectedDetail.OutputPath);
            var detailProjectionLoads = findingsProjectionLoads
                .Skip(childProjectionLoadCount)
                .Select(load => $"{load.ValidationId}/{load.TargetCount}")
                .ToList();
            service.TransformReviewFindingsLoadObserver = null;
            results.AppendLine(
                $"Filtered=ScopeMatch:{filtered.ParentKey == selectedGroup.ScopeKey},Affected:{selectedGroup.TargetCount}," +
                $"Size:{filtered.PageSize},Total:{filtered.TotalCount}," +
                $"Kind:validation-target,Scope:validation-target,Target:{selected.TargetId}," +
                $"Contract:{selected.ContractCommand},Executed:{selected.ExecutedCommand},Exit:{selected.ExitCode}," +
                $"Output:{ReadOutput(selectedDetail.OutputPath)}," +
                $"OverlayOutput:{overlayOutput.Content},Artifacts:{CountOutputArtifacts()}");
            results.AppendLine(
                $"ProjectionLoads=Children:{childProjectionLoadCount}," +
                $"Detail:{string.Join(",", detailProjectionLoads)}");
            await AppendServiceExceptionSummary(results, "Oversized child page", () =>
                Task.FromResult(service.GetTransformReviewChildren(
                    transform.Name,
                    missingGroup.ScopeKey,
                    targetId: null,
                    cursor: null,
                    limit: paging.OversizedLimit)));
            var exactTargetSummary = finding.Groups
                .SelectMany(group => group.Targets)
                .Single(target => target.TargetId == "target-05");
            var targetScopeKey = exactTargetSummary.ScopeKey;
            var exactTarget = service.GetTransformReviewNode(
                transform.Name,
                targetScopeKey,
                contextLines: 0,
                expectedFindingsRevision: findingTree.FindingsRevision,
                expectedContentRevision: exactTargetSummary.ContentRevision);
            results.AppendLine(
                $"Exact=Scope:{exactTarget.ScopeKind},ScopeMatch:{exactTarget.ScopeKey == targetScopeKey}," +
                $"Target:{exactTarget.ValidationTarget.TargetId},Exit:{exactTarget.ValidationTarget.ExitCode}," +
                $"Output:{ReadOutput(exactTarget.OutputPath)}," +
                $"Artifacts:{CountOutputArtifacts()}");
            var reviewIndex = service.GetTransformReviewIndex(transform.Name);
            await AppendServiceExceptionSummary(results, "Stale findings revision", () =>
                Task.FromResult(service.SaveTransformReviewDecision(
                    transform.Name,
                    new TransformReviewDecisionRequest {
                        SourceIterationId = reviewIndex.SourceIterationId.Value,
                        ReviewRevision = reviewIndex.ReviewRevision,
                        FindingsRevision = $"{findingTree.FindingsRevision}-stale",
                        ExpectedDecisionRevision = 0,
                        ScopeKey = missingGroup.ScopeKey,
                        Decision = TransformReviewDecisionKinds.ChangesRequested,
                        Feedback = "Stale group feedback."
                    })));
            var groupRequested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = findingTree.FindingsRevision,
                    ExpectedDecisionRevision = 0,
                    ScopeKey = missingGroup.ScopeKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = "Re-run every missing build result."
                });
            var groupDecision = service.GetTransformReviewDecisions(
                transform.Name,
                missingGroup.ScopeKey).Decisions.Single();
            var groupCleared = service.ClearTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionClearRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = findingTree.FindingsRevision,
                    ExpectedDecisionRevision = groupRequested.DecisionRevision,
                    ScopeKey = missingGroup.ScopeKey
                });
            results.AppendLine(
                $"GroupFeedback=Targets:{groupDecision.TargetIds.Count},Cleared:{groupCleared is null}");
            var requested = service.SaveTransformReviewDecision(
                transform.Name,
                new TransformReviewDecisionRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = service.GetTransformReviewFindings(transform.Name).FindingsRevision,
                    ExpectedDecisionRevision = 0,
                    ScopeKey = targetScopeKey,
                    Decision = TransformReviewDecisionKinds.ChangesRequested,
                    Feedback = paging.Feedback
                });
            var subset = service.GetTransformReviewIterationSelection(
                transform.Name,
                new TransformReviewIterationRequest {
                    SourceIterationId = reviewIndex.SourceIterationId.Value,
                    ReviewRevision = reviewIndex.ReviewRevision,
                    FindingsRevision = service.GetTransformReviewFindings(transform.Name).FindingsRevision,
                    ExpectedDecisionRevision = requested.DecisionRevision,
                    SelectedScopeKeys = [targetScopeKey],
                    SelectedTargetIds = ["target-05"]
                });
            results.AppendLine(
                $"TargetSelection=Feedback:{subset.RequestedChangesCount},Targets:{string.Join(",", subset.TargetIds)}," +
                $"AllAffected:{finding.Groups.Sum(group => group.TargetCount)}");
            var output = new StringBuilder();
            output.AppendLine("# Given");
            output.AppendLine("Fixture: QueueService5");
            output.AppendLine($"Targets: {transform.Targets.Count}");
            output.AppendLine("Target target-04:");
            output.AppendLine("  Validation build: failed, exit=4");
            output.AppendLine("Target target-05:");
            output.AppendLine("  Validation build: failed, exit=5");
            output.AppendLine("# When");
            output.AppendLine("Read review finding hierarchy and selected target details");
            output.AppendLine("# Observed");
            foreach (var line in results.ToString().TrimEnd().Split('\n')) {
                output.AppendLine(line.StartsWith("# ", StringComparison.Ordinal)
                    ? $"#{line}"
                    : line.TrimEnd('\r'));
            }
            return output.ToString().TrimEnd();
            void RecordValidationFailure(TransformValidationObservation authored)
            {
                var target = transform.GetTarget(authored.TargetId);
                var snapshot = database.LoadTargetExecutionSnapshot(
                    transform,
                    target.Id);
                database.RecordValidationObservation(
                    transform,
                    target,
                    authored with {
                        TargetId = target.Id,
                        Pass = snapshot.State?.CompletedPassCount,
                        SourceRevision = snapshot.State?.SourceRevision,
                        WorkingDirectory = target.WorkspaceDirectory,
                    });
            }
            int CountOutputArtifacts() =>
                Directory.Exists(outputDirectory)
                    ? Directory.GetFiles(outputDirectory, "*.txt", SearchOption.TopDirectoryOnly).Length
                    : 0;
            string ReadOutput(string path) =>
                path is not null && File.Exists(path)
                    ? File.ReadAllText(path)
                    : "<missing>";
        }

        /// <summary>
        /// Tests iteration-owned catalog resolution and append-only historical target enrollment.
        /// </summary>
        private async Task<string> ExecuteTransformIterationOwnsCurrentCatalogSelection(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<IterationSelectionInput>("iteration selection");
            var tempDir = MaterializeScenarioFiles(testCase);
            var workspaceDir = Path.Combine(tempDir, "workspace");
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            WriteCatalog("initial catalog");
            TransformService.TransformTargetExecutor executor = (target, resume, guidance, patternScope, model, queueClaim, log, cancellationToken) => {
                var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
                database.RecordTargetPass(
                    target.Root,
                    target,
                    new TargetPassUpdate {
                        Claim = queueClaim,
                        ObservedAt = DateTime.UtcNow,
                        HadChanges = false,
                        PassSummary = $"{target.Id} completed."
                    });
                database.SetDecisionKind(
                    target.Root,
                    target,
                    new TargetExecutionDecisionUpdate {
                        Claim = queueClaim,
                        Decision = ExecutionDecisionKind.Done,
                        Reason = $"{target.Id} completed."
                    });
                return Task.CompletedTask;
            };
            var service = new TransformService(
                new Settings {
                    WorkspaceDirectory = workspaceDir,
                    TargetCatalogPath = targetsPath
                },
                Path.Combine(tempDir, ".compose", "compose"),
                executor);
            var created = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("iteration contract"));
            var results = new StringBuilder();
            results.AppendLine($"TargetsAfterAuthoring={service.GetTransform(created.TransformId).Targets.Count}");
            var first = await service.RunTransformAsync(
                created.TransformId,
                targetSelector: null,
                acceptCriteria: true,
                logger: logger);
            results.AppendLine($"Iteration1={first.IterationId},Selector={first.TargetSelector},Mode={first.TargetSelectionMode},Targets={string.Join(",", first.Targets.Select(target => target.TargetId))}");
            WriteCatalog("second catalog");
            var second = await service.RunTransformAsync(
                created.TransformId,
                targetSelector: null,
                acceptCriteria: true,
                logger: logger);
            results.AppendLine($"Iteration2={second.IterationId},Selector={second.TargetSelector},Mode={second.TargetSelectionMode},Targets={string.Join(",", second.Targets.Select(target => target.TargetId))}");
            var revised = service.ReviseTransformContract(
                created.TransformId,
                service.GetCriteria(created.TransformId).Contract with {
                    Goal = input.RevisedGoal
                }, expectedDigest: created.ContractDigest);
            results.AppendLine($"LastUsedRevision={revised.LastUsedContractRevision},HistoricalTargets={string.Join(",", service.GetTransform(created.TransformId).Targets.Select(target => target.Id))}");
            using (var connection = new SqliteConnection($"Data Source={service.GetTransform(created.TransformId).DatabaseFilePath}")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT ti.iteration_id,
                        ti.target_selector,
                        ti.target_selection_mode,
                        ti.selected_target_count,
                        ti.catalog_target_count,
                        ti.initial_context_kinds_json,
                        qi.target_id
                    FROM transform_iterations ti
                    JOIN queue_items qi
                      ON qi.transform_id = ti.transform_id
                     AND qi.iteration_id = ti.iteration_id
                     AND qi.item_kind = 'target'
                    ORDER BY ti.iteration_id, qi.target_id;
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    results.AppendLine(
                        $"History={reader.GetInt64(0)}:{reader.GetString(1)}:{reader.GetString(2)}:" +
                        $"{reader.GetInt32(3)}/{reader.GetInt32(4)}:{reader.GetString(5)}:{reader.GetString(6)}");
                }
            }
            WriteCatalog("conflicting catalog");
            var identityConflict = await service.RunTransformAsync(
                created.TransformId,
                targetSelector: null,
                dryRun: true,
                logger: logger);
            results.AppendLine($"IdentityConflict={identityConflict.Ok}:{string.Join(",", identityConflict.Diagnostics.Select(diagnostic => diagnostic.Code))}");
            WriteCatalog("multiple catalog");
            var missingSelector = await service.RunTransformAsync(
                created.TransformId,
                targetSelector: null,
                dryRun: true,
                logger: logger);
            results.AppendLine($"MissingSelector={missingSelector.Ok}:{string.Join(",", missingSelector.Diagnostics.Select(diagnostic => diagnostic.Code))}");
            var zeroMatch = await service.RunTransformAsync(
                created.TransformId,
                targetSelector: input.ZeroMatchSelector,
                dryRun: true,
                logger: logger);
            results.AppendLine($"ZeroMatch={zeroMatch.Ok}:{string.Join(",", zeroMatch.Diagnostics.Select(diagnostic => diagnostic.Code))}");
            using (var connection = new SqliteConnection($"Data Source={service.GetTransform(created.TransformId).DatabaseFilePath}")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM transform_iterations";
                results.AppendLine($"FinalIterationCount={Convert.ToInt32(command.ExecuteScalar())}");
            }
            return results.ToString().TrimEnd();
            void WriteCatalog(string name)
            {
                var relocated = RelocateTargetCatalog(
                    testCase.DeserializeInput<TargetCatalog>(name),
                    tempDir);
                FileUtils.WriteFile(
                    targetsPath,
                    JsonSerializer.Serialize(relocated, Settings.DefaultSerializerOptions));
            }
        }

        /// <summary>
        /// Tests delete-pattern semantics and run preflight validation.
        /// </summary>
        private async Task<string> ExecuteTransformServiceRunPreflightPatterns(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<RunPreflightInput>("preflight input");
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var results = new StringBuilder();
            var contract = transform.LoadTransformContract();
            transform.SaveTransformContract(contract with {
                ExpectedPatterns = testCase.DeserializeInput<List<TransformContractPattern>>(
                    "delete patterns")
            });
            AppendServiceIterationSummary(results, "Delete pattern dry run", await service.RunTransformAsync(
                transform.Name,
                input.TargetSelector,
                dryRun: true,
                logger: logger));
            var normalizedDelete = transform.LoadTransformPatterns().Single();
            results.AppendLine($"DeleteOperation={normalizedDelete.Operation}");
            results.AppendLine($"DeleteHasEnsureRuntimeForm={normalizedDelete.Ensure is not null}");
            await AppendServiceExceptionSummary(results, "Invalid replace contract", () => {
                transform.SaveTransformContract(contract with {
                    ExpectedPatterns = testCase.DeserializeInput<List<TransformContractPattern>>(
                        "invalid replace patterns")
                });
                return Task.CompletedTask;
            });
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the shared transform service delete API contract without reverting source changes.
        /// </summary>
        private async Task<string> ExecuteTransformServiceDeleteApiContract(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<DeleteApiInput>("delete input");
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: false);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var stateDirectory = transform.StateDirectory;
            var results = new StringBuilder();
            AppendServiceDeleteSummary(results, "Delete preview", service.DeleteTransform(transform.Name, dryRun: input.DryRun));
            results.AppendLine($"ExistsAfterPreview={Directory.Exists(stateDirectory)}");
            await AppendServiceExceptionSummary(results, "Missing confirmation", () => {
                service.DeleteTransform(transform.Name, confirmed: input.MissingConfirmation);
                return Task.CompletedTask;
            });
            AppendServiceDeleteSummary(results, "Delete confirmed", service.DeleteTransform(transform.Name, confirmed: input.Confirmed));
            results.AppendLine($"ExistsAfterDelete={Directory.Exists(stateDirectory)}");
            results.AppendLine("# Deleted transform lookup");
            try {
                service.GetTransform(transform.Name);
                results.AppendLine("Result: success");
            }
            catch (FileNotFoundException ex) {
                results.AppendLine($"Exception: {ex.GetType().Name}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the shared transform service contract-backed authoring API.
        /// </summary>
        private async Task<string> ExecuteTransformServiceAuthoringApiContract(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<AuthoringApiInput>("authoring input");
            var tempDir = MaterializeScenarioFiles(testCase);
            var workspaceDir = Path.Combine(tempDir, "workspace");
            var secondDir = Path.Combine(tempDir, "second");
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                tempDir);
            FileUtils.WriteFile(
                targetsPath,
                JsonSerializer.Serialize(
                    catalog,
                    Settings.DefaultSerializerOptions));
            var stateDir = Path.Combine(tempDir, ".compose", "compose");
            var service = new TransformService(
                new Settings {
                    WorkspaceDirectory = workspaceDir,
                    TargetCatalogPath = targetsPath
                },
                stateDir,
                transformTargetExecutor: (_, _, _, _, _, _, _, _) => Task.CompletedTask);
            File.WriteAllText(
                Path.Combine(workspaceDir, "diagnostics.csv"),
                testCase.RequireInput("csv diagnostics").Text);
            var results = new StringBuilder();
            var contract = testCase.DeserializeInput<TransformContract>("authoring contract");
            var contractCreate = service.CreateTransformFromContract(contract);
            results.AppendLine("# Contract Create");
            AppendAuthoringResultSummary(results, contractCreate);
            var contractCreatePreview = service.CreateTransformFromContract(contract with {
                Name = input.ContractPreviewName
            }, dryRun: true);
            results.AppendLine("# Contract Create Preview");
            AppendAuthoringResultSummary(results, contractCreatePreview);
            var contractCriteria = service.GetCriteria(contractCreate.TransformName);
            AppendServiceCriteriaSummary(results, contractCriteria);
            results.AppendLine($"ContractName={contractCriteria.Contract?.Name ?? "none"}, ContractValidations={contractCriteria.Contract?.Validations?.Count ?? 0}");
            results.AppendLine($"ContractHasIssues={contractCriteria.Contract?.Scope?.HasIssues is true}, Requirements={contractCriteria.Contract?.Requirements?.Count ?? 0}");
            results.AppendLine($"ContractExecutionSkills={string.Join(",", contractCriteria.Contract?.Execution?.Skills ?? [])}, Subagents={string.Join(",", contractCriteria.Contract?.Execution?.Subagents ?? [])}");
            var revisedContract = testCase.DeserializeInput<TransformContract>(
                "revised contract") with {
                Name = contractCreate.TransformName
            };
            var contractRevise = service.ReviseTransformContract(contractCreate.TransformName, revisedContract,
                contractCreate.ContractDigest);
            results.AppendLine("# Contract Revise");
            AppendAuthoringResultSummary(results, contractRevise);
            var revisedCriteria = service.GetCriteria(contractRevise.TransformName);
            results.AppendLine($"RevisedTargets={string.Join(",", revisedCriteria.Targets.Select(target => target.TargetId))}");
            results.AppendLine($"ContractRevisions={QueryContractRevisionSummary(contractRevise.TransformId, stateDir)}");
            var contractRevisePreview = service.ReviseTransformContract(
                contractCreate.TransformName,
                testCase.DeserializeInput<TransformContract>("preview revised contract") with {
                    Name = contractCreate.TransformName
                },
                expectedDigest: contractRevise.ContractDigest,
                dryRun: true);
            results.AppendLine("# Contract Revise Preview");
            AppendAuthoringResultSummary(results, contractRevisePreview);
            AppendServiceCriteriaSummary(results, revisedCriteria);
            var weakCreate = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("weak contract"));
            results.AppendLine("# Weak Contract Create");
            AppendAuthoringResultSummary(results, weakCreate);
            AppendServiceCriteriaSummary(results, service.GetCriteria(weakCreate.TransformName));
            var savedContract = testCase.DeserializeInput<TransformContract>(
                "saved contract");
            var savedCreate = service.CreateTransformFromContract(savedContract);
            results.AppendLine("# Saved Create");
            AppendAuthoringResultSummary(results, savedCreate);
            results.AppendLine($"ContractRows={QueryContractRevisionSummary(savedCreate.TransformId, stateDir)}");
            AppendServiceTransformSummary(results, service.GetTransformSummary(savedCreate.TransformName));
            var editedContract = testCase.DeserializeInput<TransformContract>(
                "saved revised contract") with {
                Name = savedCreate.TransformName,
            };
            var savedRevise = service.ReviseTransformContract(
                savedCreate.TransformName,
                editedContract,
                savedCreate.ContractDigest);
            results.AppendLine("# Saved Revise");
            AppendAuthoringResultSummary(results, savedRevise);
            results.AppendLine($"ContractRowsAfterRevise={QueryContractRevisionSummary(savedRevise.TransformId, stateDir)}");
            results.AppendLine("# Revise Conflict");
            try {
                service.ReviseTransformContract(savedCreate.TransformName, editedContract, savedCreate.ContractDigest);
                results.AppendLine("Result: success");
            }
            catch (InvalidOperationException ex) {
                results.AppendLine($"Exception: {ex.GetType().Name}");
                results.AppendLine($"Message: {FormatServiceText(ex.Message)}");
            }
            results.AppendLine("# Preview Revision Conflict");
            try {
                service.ReviseTransformContract(
                    savedCreate.TransformName, editedContract, savedCreate.ContractDigest, dryRun: true);
                results.AppendLine("Result: success");
            }
            catch (InvalidOperationException ex) {
                results.AppendLine($"Exception: {ex.GetType().Name}");
                results.AppendLine($"Message: {FormatServiceText(ex.Message)}");
            }
            results.AppendLine("# Run Requires Confirmation");
            try {
                await service.RunTransformAsync(savedCreate.TransformName, targetSelector: input.RunSelector);
                results.AppendLine("Result: success");
            }
            catch (InvalidOperationException ex) {
                results.AppendLine($"Message: {FormatServiceText(ex.Message)}");
            }
            TransformIterationResult availableCapabilities;
            TransformIterationResult ambiguousCapabilities;
            string blockedIterationResult;
            string blockedIterationQueueId;
            try {
                CopilotHostCapabilityDiscovery.DiscoverOverride = (_, _, _) =>
                    Task.FromResult(DeserializeCapabilitySnapshot(testCase, "missing capabilities"));
                var missingCapabilities = await service.RunTransformAsync(
                    savedCreate.TransformName,
                    targetSelector: input.RunSelector,
                    dryRun: true);
                AppendServiceIterationSummary(results, "Run Preview Missing Capabilities", missingCapabilities);
                foreach (var diagnostic in missingCapabilities.Diagnostics) {
                    results.AppendLine(
                        $"  {diagnostic.Code}: {FormatServiceText(diagnostic.Message)} Suggestion={FormatServiceText(diagnostic.Suggestion)}");
                }
                CopilotHostCapabilityDiscovery.DiscoverOverride = (_, _, _) =>
                    Task.FromResult(DeserializeCapabilitySnapshot(testCase, "ambiguous capabilities"));
                ambiguousCapabilities = await service.RunTransformAsync(
                    savedCreate.TransformName,
                    targetSelector: input.RunSelector,
                    dryRun: true);
                CopilotHostCapabilityDiscovery.DiscoverOverride = (_, _, _) =>
                    Task.FromResult(DeserializeCapabilitySnapshot(testCase, "available capabilities"));
                availableCapabilities = await service.RunTransformAsync(
                    savedCreate.TransformName,
                    targetSelector: input.RunSelector,
                    dryRun: true);
                CopilotHostCapabilityDiscovery.DiscoverOverride = (_, _, _) =>
                    Task.FromResult(DeserializeCapabilitySnapshot(testCase, "missing capabilities"));
                try {
                    await service.RunTransformAsync(
                        savedCreate.TransformName,
                        targetSelector: input.RunSelector,
                        acceptCriteria: true);
                    blockedIterationResult = "success";
                }
                catch (InvalidOperationException ex) {
                    blockedIterationResult = $"{ex.GetType().Name}: {FormatServiceText(ex.Message)}";
                }
                blockedIterationQueueId = service.GetTransform(savedCreate.TransformName).QueueState?.IterationId?.ToString() ?? "none";
            }
            finally {
                CopilotHostCapabilityDiscovery.Reset();
            }
            AppendServiceIterationSummary(results, "Run Preview Ambiguous Capabilities", ambiguousCapabilities);
            foreach (var diagnostic in ambiguousCapabilities.Diagnostics) {
                results.AppendLine(
                    $"  {diagnostic.Code}: {FormatServiceText(diagnostic.Message)} Suggestion={FormatServiceText(diagnostic.Suggestion)}");
            }
            AppendServiceIterationSummary(results, "Run Preview Available Capabilities", availableCapabilities);
            results.AppendLine($"RunWithMissingCapabilities={blockedIterationResult}");
            results.AppendLine($"RunQueueIdAfterCapabilityBlock={blockedIterationQueueId}");
            results.AppendLine($"ContractRowsAfterPreviews={QueryContractRevisionSummary(savedRevise.TransformId, stateDir)}");
            AppendServiceTransformSummary(results, service.GetTransformSummary(savedRevise.TransformName));
            var dashboardContract = service.GetTransformDashboardContract(savedRevise.TransformName);
            results.AppendLine($"DashboardLastUsedRevision={dashboardContract.LastUsedRevision}");
            var schema = TransformService.GetContractSchema();
            results.AppendLine("# Contract Schema");
            results.AppendLine($"Required={string.Join(",", schema.RequiredFields)}, ExecutionFields={string.Join(",", schema.ExecutionFields)}");
            results.AppendLine($"RequirementDescriptionField={schema.Fields["requirements[].description"]}");
            results.AppendLine($"ValidationDescriptionField={schema.Fields["validationCommands[].description"]}");
            results.AppendLine($"ExecutionSkillsField={schema.Fields["execution.skills"]}");
            results.AppendLine($"ExecutionSubagentsField={schema.Fields["execution.subagents"]}");
            results.AppendLine($"ExecutionMcpServersField={schema.Fields["execution.mcpServers"]}");
            results.AppendLine($"IssueImporters={string.Join(",", schema.Enums["scope.issues.imports[].importer"])}");
            results.AppendLine($"ExpectedPatternFindField={schema.Fields["expectedPatterns[].find"]}");
            results.AppendLine($"ExpectedPatternEnsureField={schema.Fields["expectedPatterns[].ensure"]}");
            results.AppendLine($"ForbiddenPatternDescriptionField={schema.Fields["forbiddenPatterns[].description"]}");
            results.AppendLine($"ForbiddenPatternForbidField={schema.Fields["forbiddenPatterns[].forbid"]}");
            var parsedSkeleton = TransformContract.Parse(JsonSerializer.Serialize(schema.Skeleton, TransformContract.SerializerOptions));
            var parsedExample = TransformContract.Parse(JsonSerializer.Serialize(schema.Example, TransformContract.SerializerOptions));
            results.AppendLine($"Skeleton={parsedSkeleton.Name}, HasIssues={parsedSkeleton.Scope?.HasIssues ?? false}, HasExecution={parsedSkeleton.Execution is not null}, Requirements={parsedSkeleton.Requirements.Count}, Patterns={parsedSkeleton.ExpectedPatterns.Count}, ForbiddenPatterns={parsedSkeleton.ForbiddenPatterns.Count}, Validations={parsedSkeleton.Validations.Count}");
            results.AppendLine($"Example={schema.Example.Name}, HasIssues={schema.Example.Scope?.HasIssues ?? false}, Skills={schema.Example.Execution?.Skills.Count ?? 0}, Subagents={schema.Example.Execution?.Subagents.Count ?? 0}, McpServers={schema.Example.Execution?.McpServers.Count ?? 0}, Requirements={schema.Example.Requirements.Count}, Patterns={schema.Example.ExpectedPatterns.Count}, ForbiddenPatterns={schema.Example.ForbiddenPatterns.Count}, Validations={schema.Example.Validations.Count}, ValidationDescription={schema.Example.Validations[0].Description}");
            results.AppendLine($"ParsedExample={parsedExample.Name}, Skills={parsedExample.Execution?.Skills.Count ?? 0}, Subagents={parsedExample.Execution?.Subagents.Count ?? 0}, McpServers={parsedExample.Execution?.McpServers.Count ?? 0}, Patterns={parsedExample.ExpectedPatterns.Count}, ForbiddenPatterns={parsedExample.ForbiddenPatterns.Count}");
            var projectedSkills = TransformService.ProjectExecutionCapabilities(
                input.RequestedSkills,
                [.. input.AvailableSkills.Select(name => new CopilotHostCapability(name, name))],
                discoverySucceeded: true);
            string selectedSkillPath = Path.Combine(tempDir, input.SelectedSkillPath);
            string resolvedSkillCatalog = TransformService.GetSkillCatalogDirectory(
                new CopilotHostCapability(
                    input.SelectedSkill,
                    input.SelectedSkill,
                    selectedSkillPath));
            var unknownSubagents = TransformService.ProjectExecutionCapabilities(
                input.RequestedSubagents,
                [],
                discoverySucceeded: false);
            results.AppendLine($"ExecutionSkillDiscovery={string.Join(",", projectedSkills.Select(resource => $"{resource.Name}:{resource.Discoverable}"))}");
            results.AppendLine($"ExecutionSkillCatalog={Path.GetFileName(resolvedSkillCatalog)}");
            results.AppendLine($"ExecutionSubagentDiscovery={string.Join(",", unknownSubagents.Select(resource => $"{resource.Name}:{resource.Discoverable?.ToString() ?? "unknown"}"))}");
            var projectedMcpServers = TransformService.ProjectExecutionCapabilities(
                input.RequestedMcpServers,
                [.. input.AvailableMcpServers.Select(name => new CopilotHostCapability(name, name))],
                discoverySucceeded: true);
            results.AppendLine($"ExecutionMcpDiscovery={string.Join(",", projectedMcpServers.Select(resource => $"{resource.Name}:{resource.Discoverable}"))}");
            var capabilityHooks = TransformHooks.CreateExecutionCapabilityHooks(
                input.AllowedSkills,
                input.AllowedSubagents);
            var allowedSkill = await capabilityHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Skill,
                ToolArgs = JsonSerializer.SerializeToElement(new { skill = input.AllowedSkill })
            }, null);
            var deniedSkill = await capabilityHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Skill,
                ToolArgs = JsonSerializer.SerializeToElement(new { skill = input.DeniedSkill })
            }, null);
            var allowedQualifiedSkill = await capabilityHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Skill,
                ToolArgs = JsonSerializer.SerializeToElement(new { skill = input.AllowedQualifiedSkill })
            }, null);
            var allowedSubagent = await capabilityHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Task,
                ToolArgs = JsonSerializer.SerializeToElement(new { agent_type = input.AllowedSubagent })
            }, null);
            var deniedShortSubagent = await capabilityHooks.OnPreToolUse(new PreToolUseHookInput {
                ToolName = CopilotTools.Task,
                ToolArgs = JsonSerializer.SerializeToElement(new { agent_type = input.DeniedSubagent })
            }, null);
            results.AppendLine(
                $"CapabilityHooks=SkillAllowed:{allowedSkill?.PermissionDecision ?? "allow"},QualifiedSkillAllowed:{allowedQualifiedSkill?.PermissionDecision ?? "allow"},SkillDenied:{deniedSkill?.PermissionDecision},SubagentAllowed:{allowedSubagent?.PermissionDecision ?? "allow"},ShortSubagentDenied:{deniedShortSubagent?.PermissionDecision}");
            var rootOnlyHooks = TransformHooks.CreateRootOnlyToolHooks(
                input.RootSession,
                [TransformExecutionAgent.DeclareBlockedToolName]);
            var rootComposeTool = await rootOnlyHooks.OnPreToolUse(new PreToolUseHookInput {
                SessionId = input.RootSession,
                ToolName = TransformExecutionAgent.DeclareBlockedToolName
            }, null);
            var childComposeTool = await rootOnlyHooks.OnPreToolUse(new PreToolUseHookInput {
                SessionId = input.ChildSession,
                ToolName = TransformExecutionAgent.DeclareBlockedToolName
            }, null);
            results.AppendLine(
                $"RootOnlyTool=Root:{rootComposeTool?.PermissionDecision ?? "allow"},Child:{childComposeTool?.PermissionDecision}");
            results.AppendLine(
                $"ExcludedTools=None:{string.Join(",", TransformExecutionAgent.BuildExecutionExcludedTools(null))};Skills:{string.Join(",", TransformExecutionAgent.BuildExecutionExcludedTools(new TransformContractExecution { Skills = [input.ExcludedSkill] }))};Subagents:{string.Join(",", TransformExecutionAgent.BuildExecutionExcludedTools(new TransformContractExecution { Subagents = [input.ExcludedSubagent] }))};Both:{string.Join(",", TransformExecutionAgent.BuildExecutionExcludedTools(new TransformContractExecution { Skills = [input.ExcludedSkill], Subagents = [input.ExcludedSubagent] }))}");
            foreach (var next in schema.NextActions) {
                results.AppendLine($"  Next: {next}");
            }
            foreach (var invalidInput in testCase.InputsOfKind("invalid contract")) {
                var label = invalidInput.Name["invalid contract".Length..].Trim();
                var json = invalidInput.Text;
                try {
                    TransformContract.Parse(json);
                    results.AppendLine($"{label}=success");
                }
                catch (InvalidDataException ex) {
                    results.AppendLine($"{label}={FormatServiceText(ex.Message)}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Deserializes authored host capabilities into the production snapshot.
        /// </summary>
        /// <param name="testCase">The Markdown scenario case.</param>
        /// <param name="inputName">The named capability snapshot input.</param>
        /// <returns>The production host capability snapshot.</returns>
        private static CopilotHostCapabilitySnapshot DeserializeCapabilitySnapshot(
            MarkdownScenarioCase testCase,
            string inputName)
        {
            var snapshot = testCase.DeserializeInput<AuthoringCapabilitySnapshot>(inputName);
            return new CopilotHostCapabilitySnapshot {
                Succeeded = snapshot.Succeeded,
                Skills = [.. snapshot.Skills.Select(ToCapability)],
                Subagents = [.. snapshot.Subagents.Select(ToCapability)],
                McpServers = [.. snapshot.McpServers.Select(ToCapability)],
                McpServerConfigs = snapshot.McpServerConfigs,
                DiscoveryErrors = snapshot.DiscoveryErrors
            };
            static CopilotHostCapability ToCapability(AuthoringCapability capability) =>
                new(
                    capability.Name,
                    capability.InvocationName,
                    capability.Path,
                    capability.PluginDirectory);
        }

        /// <summary>
        /// Tests that service-authored transforms use SQLite as their authoritative root storage.
        /// </summary>
        private async Task<string> ExecuteTransformServiceDatabaseBackedAuthoring(
            MarkdownScenarioCase testCase)
        {
            var tempDir = MaterializeScenarioFiles(testCase);
            var workspaceDir = Path.Combine(tempDir, "workspace");
            var sourceFile = Path.Combine(workspaceDir, "Program.cs");
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("database catalog"),
                tempDir);
            FileUtils.WriteFile(
                targetsPath,
                JsonSerializer.Serialize(catalog, Settings.DefaultSerializerOptions));
            var stateDir = Path.Combine(tempDir, ".compose", "compose");
            var service = new TransformService(
                new Settings {
                    WorkspaceDirectory = workspaceDir,
                    TargetCatalogPath = targetsPath
                },
                stateDir);
            var contract = testCase.DeserializeInput<TransformContract>("database contract");
            var createResult = service.CreateTransformFromContract(contract);
            var loaded = service.GetTransform(createResult.TransformId);
            var loadedContract = loaded.LoadTransformContract();
            var rawContractJson = QueryContractJson(createResult.TransformId, stateDir);
            var results = new StringBuilder();
            results.AppendLine("# DB-backed Create");
            AppendAuthoringResultSummary(results, createResult);
            AppendServiceTransformSummary(results, service.GetTransformSummary(createResult.TransformId));
            results.AppendLine($"DatabaseExists={File.Exists(loaded.DatabaseFilePath)}");
            results.AppendLine($"LoadedContractName={loadedContract.Name}");
            results.AppendLine($"LoadedHasIssues={loadedContract.Scope?.HasIssues is true}, Requirements={loadedContract.Requirements.Count}");
            results.AppendLine($"LoadedValidations={loadedContract.Validations.Count}");
            results.AppendLine($"LoadedValidationDescription={loadedContract.Validations[0].Description}");
            results.AppendLine($"DatabaseContractHasDescription={rawContractJson.Contains("\"description\"", StringComparison.Ordinal)}");
            results.AppendLine($"DatabaseContractHasRequirements={rawContractJson.Contains("\"requirements\"", StringComparison.Ordinal)}");
            results.AppendLine($"SnapshotsBeforeUse={QueryContractRevisionSummary(createResult.TransformId, stateDir)}");
            AppendTransformServiceDatabaseBackedTargetRuntime(
                results,
                service,
                createResult,
                sourceFile,
                testCase);
            await AppendConcurrentContractSavesAsync(results, loaded.DatabaseFilePath, stateDir, testCase);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Races independently loaded writers against one digest without allocating used revisions.
        /// </summary>
        private static async Task AppendConcurrentContractSavesAsync(
            StringBuilder results, string databasePath, string stateRoot, MarkdownScenarioCase testCase)
        {
            var goals = testCase.DeserializeInput<string[]>("concurrent contract goals");
            if (goals.Length != 2) throw new InvalidDataException("Concurrent contract saves require two authored goals.");
            var metadata = TransformDatabase.OpenReadOnly(databasePath).LoadContractMetadataOrDefault();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = new Task<string>[goals.Length];
            for (var index = 0; index < goals.Length; index++) {
                var writer = Transform.LoadDatabase(databasePath, useCurrentContract: true);
                writes[index] = SaveAsync(writer, writer.LoadTransformContract() with { Goal = goals[index] });
            }
            start.SetResult();
            var errors = await Task.WhenAll(writes);
            int savedCount = 0;
            string savedGoal = null;
            for (var index = 0; index < errors.Length; index++) {
                if (errors[index] is not null) continue;
                savedCount++;
                savedGoal = goals[index];
            }
            results.AppendLine($"ConcurrentSaves=Saved:{savedCount},Rejected:{errors.Length - savedCount}");
            foreach (var error in errors) {
                if (error is not null) results.AppendLine($"ConcurrentSaveRejected={error}");
            }
            var current = Transform.LoadDatabase(databasePath, useCurrentContract: true);
            results.AppendLine($"ConcurrentWinnerPersisted={savedCount == 1 && current.LoadTransformContract().Goal == savedGoal}");
            results.AppendLine($"SnapshotsAfterConcurrentSaves={QueryContractRevisionSummary(current.Id, stateRoot)}");
            // Release both writers together and capture the losing digest conflict.
            async Task<string> SaveAsync(Transform writer, TransformContract contract)
            {
                await start.Task;
                try {
                    TransformDatabase.Open(databasePath).SaveContract(writer, contract, expectedDigest: metadata.Digest);
                    return null;
                }
                catch (InvalidOperationException ex) {
                    return ex.Message;
                }
            }
        }

        /// <summary>
        /// Tests that DB-backed transforms persist and reload target execution state in SQLite.
        /// </summary>
        private void AppendTransformServiceDatabaseBackedTargetRuntime(
            StringBuilder results,
            TransformService service,
            TransformAuthoringResult createResult,
            string sourceFile,
            MarkdownScenarioCase testCase)
        {
            var runtime = testCase.DeserializeInput<DatabaseRuntimeInput>("database runtime");
            service.InitTransformQueue(createResult.TransformId, targetSelector: null);
            var claim = service.ClaimTransformQueue(
                createResult.TransformId,
                TransformQueueItemKind.Target,
                runtime.WorkerId);
            var executing = service.GetTransform(createResult.TransformId);
            var originalContract = executing.LoadTransformContract();
            var edited = service.ReviseTransformContract(createResult.TransformId, originalContract with {
                Goal = testCase.RequireInput("contract edited goal").Text.Trim()
            }, createResult.ContractDigest);
            results.AppendLine($"SnapshotOnFirstUse={executing.QueueState.ContractRevision}");
            results.AppendLine($"EditDuringClaimKeepsRevision={edited.LastUsedContractRevision}");
            results.AppendLine($"RunningContractUnchanged={service.GetTransform(createResult.TransformId).LoadTransformContract().Goal == originalContract.Goal}");
            results.AppendLine($"SavedContractChanged={service.GetCriteria(createResult.TransformId).Contract.Goal != originalContract.Goal}");
            service.FailTransformQueueItem(
                createResult.TransformId,
                claim.Claim.ItemId,
                claim.Claim.ClaimToken,
                runtime.FailureReason,
                blocked: runtime.Blocked);
            var transform = service.GetTransform(createResult.TransformId);
            var target = transform.GetTarget("default");
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            FileUtils.WriteFile(
                sourceFile,
                testCase.RequireInput("source database current").Text);
            var authoredFileEvidence = testCase.DeserializeInput<DatabaseFileEvidenceInput>(
                "database file evidence");
            var fileEvidence = new TransformFileEvidenceCapture {
                CaptureId = authoredFileEvidence.CaptureId,
                TargetId = target.Id,
                Source = authoredFileEvidence.Source,
                Status = authoredFileEvidence.Status,
                ChangedFileCount = authoredFileEvidence.ChangedFileCount,
                FinalChangeCount = authoredFileEvidence.FinalChangeCount,
                CapturedAt = authoredFileEvidence.CapturedAt,
                Changes = [.. authoredFileEvidence.Changes.Select(change =>
                    new TransformFileEvidenceChange {
                        Ordinal = change.Ordinal,
                        Path = Path.IsPathRooted(change.Path)
                            ? change.Path
                            : Path.Combine(target.WorkspaceDirectory, change.Path),
                        OldPath = string.IsNullOrWhiteSpace(change.OldPath) || Path.IsPathRooted(change.OldPath)
                            ? change.OldPath
                            : Path.Combine(target.WorkspaceDirectory, change.OldPath),
                        ChangeType = change.ChangeType,
                        Diff = change.Diff,
                        AddedLineCount = change.AddedLineCount,
                        DeletedLineCount = change.DeletedLineCount,
                        EvidenceStatus = change.EvidenceStatus
                    })]
            };
            database.RecordTargetPass(
                transform,
                target,
                testCase.DeserializeInput<TargetPassUpdate>("database pass") with {
                    ChangedFiles = [new FileTransform(sourceFile, FileChangeKind.Modified)],
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            database.MaterializeTargetEditGroups(transform, target);
            var validation = testCase.DeserializeInput<TransformValidationObservation>(
                "database validation");
            database.RecordValidationObservation(
                transform,
                target,
                validation with {
                    TargetId = target.Id,
                    WorkingDirectory = target.WorkspaceDirectory,
                });
            database.SetExecutionTaskTimeline(
                transform,
                target,
                startedAt: runtime.TimelineStartedAt);
            database.SetDecisionKind(
                transform,
                target,
                testCase.DeserializeInput<TargetExecutionDecisionUpdate>("database decision"));
            var reloaded = service.GetTransform(createResult.TransformName);
            var reloadedTarget = reloaded.GetTarget("default");
            results.AppendLine("# DB-backed Target Runtime");
            AppendServiceTransformSummary(results, service.GetTransformSummary(createResult.TransformName));
            var reloadedSnapshot = TransformDatabase.Open(reloaded.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(reloaded, reloadedTarget.Id);
            foreach (var summary in service.ListTransformTargets(createResult.TransformName)) {
                results.AppendLine(
                    $"{summary.TargetId}: Status={summary.CurrentStatus}, Decision={summary.DecisionKind?.ToString() ?? "none"}, " +
                    $"Passes={summary.CompletedPassCount}, Changes={summary.ChangedFileCount}, FailedValidations={summary.FailedValidationCount}, " +
                    $"Tags={string.Join(",", summary.DecisionTags)}");
            }
            results.AppendLine($"ReloadedAgentSession={reloadedSnapshot.State.AgentSessionId ?? "none"}");
            results.AppendLine($"ReloadedPasses={reloadedSnapshot.State.CompletedPassCount}");
            results.AppendLine($"ReloadedSourceRevision={reloadedSnapshot.State.SourceRevision}");
            results.AppendLine($"ReloadedChangedFiles={reloadedSnapshot.ChangedFiles.Count}");
            results.AppendLine($"ReloadedValidations={reloadedSnapshot.ValidationResults.Count}");
            results.AppendLine($"ReloadedPatternInstances={reloadedSnapshot.PatternInstances.Count}");
            results.AppendLine($"ReloadedPatternOccurrences={reloadedSnapshot.PatternInstances.Sum(instance => instance.Occurrences?.Count ?? 0)}");
            results.AppendLine($"ReloadedPatternStatuses={string.Join(",", reloadedSnapshot.PatternInstances.Select(instance => instance.Status).Distinct(StringComparer.Ordinal).OrderBy(status => status, StringComparer.Ordinal))}");
            var stateRoot = TransformDataPaths.GetOwningWorkspaceStateDirectory(reloaded.StateDirectory);
            foreach (var prepared in new[] {
                executing,
                service.GetTransform(createResult.TransformId, useCurrentContract: true)
            }) {
                try {
                    database.StartTransformIteration(
                        prepared, [target], new TransformIterationGuidanceResolution(), null,
                        (current, _) => current with { IterationId = null });
                    results.AppendLine("RejectedStartup=none");
                }
                catch (InvalidOperationException ex) {
                    results.AppendLine($"RejectedStartup={ex.GetType().Name}:{ex.Message}");
                }
                results.AppendLine($"SnapshotsAfterRejectedStartup={QueryContractRevisionSummary(reloaded.Id, stateRoot)}");
            }
            service.InitTransformQueue(createResult.TransformId, targetSelector: null);
            var next = service.GetTransform(createResult.TransformId);
            results.AppendLine($"SnapshotAfterEdit={next.QueueState.ContractRevision}");
            var nextClaim = service.ClaimTransformQueue(
                createResult.TransformId, TransformQueueItemKind.Target, runtime.WorkerId);
            service.FailTransformQueueItem(
                createResult.TransformId, nextClaim.Claim.ItemId, nextClaim.Claim.ClaimToken,
                runtime.FailureReason, blocked: runtime.Blocked);
            service.InitTransformQueue(createResult.TransformId, targetSelector: null);
            var repeated = service.GetTransform(createResult.TransformId);
            results.AppendLine($"UnchangedSnapshotReused={repeated.QueueState.ContractRevision == next.QueueState.ContractRevision}");
            results.AppendLine($"UsedSnapshots={QueryContractRevisionSummary(repeated.Id, stateRoot)}");
            results.AppendLine($"FirstSnapshotUnchanged={TransformContract.Parse(QueryContractJson(repeated.Id, stateRoot, 1)).Goal == originalContract.Goal}");
        }

        /// <summary>
        /// Reads the persisted contract revision pointer and row count for authoring regressions.
        /// </summary>
        private static string QueryContractRevisionSummary(string transformId, string stateRoot)
        {
            var databasePath = Path.Combine(stateRoot, Transform.DefaultDirectory, transformId, TransformDatabasePaths.DatabaseFileName);
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT t.contract_revision, COUNT(c.revision)
                FROM transforms t
                LEFT JOIN contracts c ON c.transform_id = t.id
                WHERE t.id = $transform_id
                GROUP BY t.contract_revision;
                """;
            command.Parameters.AddWithValue("$transform_id", transformId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? $"LastUsed:{reader.GetInt32(0)},Rows:{reader.GetInt32(1)}"
                : "missing";
        }

        /// <summary>
        /// Appends the validation exception produced by a contract.
        /// </summary>
        private static void AppendContractException(StringBuilder results, string label, TransformContract contract)
        {
            results.AppendLine($"# {label}");
            try {
                contract.NormalizeAndValidate();
                results.AppendLine("Result=success");
            }
            catch (InvalidDataException ex) {
                results.AppendLine($"Exception={ex.GetType().Name}");
                results.AppendLine($"Message={FormatServiceText(ex.Message)}");
            }
        }

        /// <summary>
        /// Reads current contract JSON or one immutable used snapshot.
        /// </summary>
        private static string QueryContractJson(string transformId, string stateRoot, int? revision = null)
        {
            var databasePath = Path.Combine(stateRoot, Transform.DefaultDirectory, transformId, TransformDatabasePaths.DatabaseFileName);
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = revision is null
                ? "SELECT contract_json FROM transforms WHERE id = $transform_id;"
                : "SELECT contract_json FROM contracts WHERE transform_id = $transform_id AND revision = $revision;";
            command.Parameters.AddWithValue("$transform_id", transformId);
            if (revision is not null) command.Parameters.AddWithValue("$revision", revision.Value);
            return Convert.ToString(command.ExecuteScalar());
        }

        /// <summary>
        /// Appends a stable observe snapshot summary for digest comparison.
        /// </summary>
        private static void AppendDashboardSnapshotSummary(
            StringBuilder results,
            TransformService service,
            string transform)
        {
            var status = service.GetTransformStatus(transform);
            var summary = service.GetTransformSummary(transform);
            var targets = service.ListTransformTargets(transform);
            var targetGroups = service.ListTargetGroups(transform);
            var events = service.GetTransformDashboardEventPage(transform, new TransformEventQuery { Limit = 5 }).Events;
            results.AppendLine(
                $"Operation={status.Operation}, IdMatches={status.TransformId == summary.Id}, " +
                $"Targets={targets.Count}, Groups={targetGroups.Count}, Events={events.Count}, " +
                $"LastSequence={status.LastEventSequence}");
            results.AppendLine($"Status={status.CurrentStatus}, Readiness={summary.Readiness.State}");
            results.AppendLine($"TargetStatuses={string.Join(",", targets.Select(target => $"{target.TargetId}:{target.CurrentStatus}"))}");
            results.AppendLine($"TargetGroups={string.Join(",", targetGroups.Select(group => $"{group.DisplayIndex}:{group.TargetCount}:{group.TargetSelector}"))}");
            foreach (var evt in events) {
                results.AppendLine($"Event#{evt.Sequence}:{evt.Kind}:{evt.TargetId ?? "root"}:{evt.Summary ?? evt.Reason ?? evt.Status ?? evt.Decision ?? "none"}");
            }
        }

        /// <summary>
        /// Appends a stable target observe detail summary for digest comparison.
        /// </summary>
        private static void AppendDashboardTargetDetailSummary(
            StringBuilder results,
            TransformService service,
            string transform,
            string targetId)
        {
            var detail = service.GetTransformDashboardTargetDetail(transform, targetId);
            var events = service.GetTransformDashboardEventPage(
                transform,
                new TransformEventQuery { Limit = 5, TargetId = targetId }).Events;
            results.AppendLine(
                $"Target={detail.TargetId}, Status={detail.Target.CurrentStatus}, Decision={detail.Target.DecisionKind?.ToString() ?? "none"}, " +
                $"ExecutionRevision={detail.Execution.ExecutionRevision}, Events={events.Count}, LastSequence={detail.LastEventSequence}");
            results.AppendLine(
                $"TargetStatus={detail.Execution.TargetStatus?.Status ?? "none"}, " +
                $"Changes={detail.Execution.ChangedFileCount}, Validations={detail.Execution.ValidationCount}");
            foreach (var evt in events) {
                results.AppendLine($"TargetEvent#{evt.Sequence}:{evt.Kind}:{evt.Summary ?? evt.Reason ?? evt.Status ?? evt.Decision ?? "none"}");
            }
        }

        /// <summary>
        /// Authored create/load fixture inputs.
        /// </summary>
        /// <param name="Instructions">The transform instructions.</param>
        private sealed record CreateLoadInput(string Instructions);

        /// <summary>
        /// Authored transform run selectors and guidance.
        /// </summary>
        /// <param name="StatusSelector">The status selector.</param>
        /// <param name="NameSelector">The name selector.</param>
        /// <param name="PatternSelector">The pattern selector.</param>
        /// <param name="RegexSelector">The regular-expression selector.</param>
        /// <param name="Guidance">The run guidance.</param>
        /// <param name="LabelSelector">The label selector.</param>
        /// <param name="UnknownTargetGroupSelector">The unknown target-group selector.</param>
        /// <param name="BadStatusSelector">The invalid status selector.</param>
        /// <param name="BadRegexSelector">The invalid regular-expression selector.</param>
        /// <param name="BadPatternSelector">The invalid pattern selector.</param>
        private sealed record ServiceRunApiInput(
            string StatusSelector,
            string NameSelector,
            string PatternSelector,
            string RegexSelector,
            string Guidance,
            string LabelSelector,
            string UnknownTargetGroupSelector,
            string BadStatusSelector,
            string BadRegexSelector,
            string BadPatternSelector);

        /// <summary>
        /// Authored feedback applied across review decision scopes.
        /// </summary>
        /// <param name="Nested">The nested-target feedback.</param>
        /// <param name="Parent">The parent-target feedback.</param>
        /// <param name="Validation">The validation feedback.</param>
        /// <param name="ValidationTarget">The validation target identifier.</param>
        /// <param name="FollowUp">The follow-up feedback.</param>
        /// <param name="Queue">The queue feedback.</param>
        /// <param name="InitialSelector">The initial target selector.</param>
        /// <param name="TargetId">The selected target identifier.</param>
        /// <param name="EmptySelector">The empty target selector.</param>
        /// <param name="InvalidRegexSelector">The invalid regular-expression selector.</param>
        /// <param name="UnknownTarget">The unknown target identifier.</param>
        /// <param name="OmittedTargetSelector">The omitted-target selector.</param>
        /// <param name="Guidance">The iteration guidance.</param>
        /// <param name="Model">The model identifier.</param>
        /// <param name="ReasoningEffort">The reasoning effort.</param>
        private sealed record IterationGuidanceFeedback(
            string Nested,
            string Parent,
            string Validation,
            string ValidationTarget,
            string FollowUp,
            string Queue,
            string InitialSelector,
            string TargetId,
            string EmptySelector,
            string InvalidRegexSelector,
            string UnknownTarget,
            string OmittedTargetSelector,
            string Guidance,
            string Model,
            string ReasoningEffort);

        /// <summary>
        /// Authored review file evidence whose production DTO exposes internal members.
        /// </summary>
        /// <param name="CaptureId">The evidence capture identifier.</param>
        /// <param name="Source">The evidence source.</param>
        /// <param name="Status">The evidence status.</param>
        /// <param name="CapturedAt">The capture timestamp.</param>
        /// <param name="Changes">The captured file changes.</param>
        private sealed record IterationFileEvidence(
            string CaptureId,
            string Source,
            string Status,
            DateTime CapturedAt,
            IReadOnlyList<IterationFileEvidenceChange> Changes);

        /// <summary>
        /// Authored changed-file portion of review evidence.
        /// </summary>
        /// <param name="Ordinal">The stable change ordinal.</param>
        /// <param name="Path">The changed file path.</param>
        /// <param name="ChangeType">The file change type.</param>
        /// <param name="HunksJson">The serialized diff hunks.</param>
        private sealed record IterationFileEvidenceChange(
            int Ordinal,
            string Path,
            FileChangeKind ChangeType,
            string HunksJson);

        /// <summary>
        /// Authored paging and feedback values for review finding reads.
        /// </summary>
        /// <param name="Page">The unfiltered page number.</param>
        /// <param name="Limit">The unfiltered page limit.</param>
        /// <param name="Target">The filtered target identifier.</param>
        /// <param name="FilteredPage">The filtered page number.</param>
        /// <param name="FilteredLimit">The filtered page limit.</param>
        /// <param name="OversizedLimit">The oversized page limit.</param>
        /// <param name="Feedback">The review finding feedback.</param>
        private sealed record ReviewFindingPaging(
            int Page,
            int Limit,
            string Target,
            int FilteredPage,
            int FilteredLimit,
            int OversizedLimit,
            string Feedback);

        /// <summary>
        /// Authored queue failure and timeline inputs for DB-backed runtime coverage.
        /// </summary>
        /// <param name="WorkerId">The worker identifier.</param>
        /// <param name="FailureReason">The queue failure reason.</param>
        /// <param name="Blocked">Whether the queue failure is blocked.</param>
        /// <param name="TimelineStartedAt">The timeline start timestamp.</param>
        private sealed record DatabaseRuntimeInput(
            string WorkerId,
            string FailureReason,
            bool Blocked,
            DateTime TimelineStartedAt);

        /// <summary>
        /// Authored DB-backed changed-file evidence.
        /// </summary>
        /// <param name="CaptureId">The capture identifier.</param>
        /// <param name="Source">The evidence source.</param>
        /// <param name="Status">The evidence status.</param>
        /// <param name="ChangedFileCount">The changed-file count.</param>
        /// <param name="FinalChangeCount">The final current-diff count.</param>
        /// <param name="CapturedAt">The capture timestamp.</param>
        /// <param name="Changes">The authored file evidence rows.</param>
        private sealed record DatabaseFileEvidenceInput(
            string CaptureId,
            string Source,
            string Status,
            int ChangedFileCount,
            int FinalChangeCount,
            DateTime CapturedAt,
            IReadOnlyList<DatabaseFileEvidenceChangeInput> Changes);

        /// <summary>
        /// One authored DB-backed changed-file evidence row.
        /// </summary>
        /// <param name="Ordinal">The stable row ordinal.</param>
        /// <param name="Path">The changed file path.</param>
        /// <param name="OldPath">The previous path for a rename.</param>
        /// <param name="ChangeType">The file change type.</param>
        /// <param name="Diff">The unified diff payload.</param>
        /// <param name="AddedLineCount">The added line count.</param>
        /// <param name="DeletedLineCount">The deleted line count.</param>
        /// <param name="EvidenceStatus">The evidence status.</param>
        private sealed record DatabaseFileEvidenceChangeInput(
            int Ordinal,
            string Path,
            string OldPath,
            FileChangeKind ChangeType,
            string Diff,
            int AddedLineCount,
            int DeletedLineCount,
            string EvidenceStatus);

        /// <summary>
        /// Authored catalog revision and zero-match inputs.
        /// </summary>
        /// <param name="RevisedGoal">The revised transform goal.</param>
        /// <param name="ZeroMatchSelector">The selector that matches no targets.</param>
        private sealed record IterationSelectionInput(
            string RevisedGoal,
            string ZeroMatchSelector);

        /// <summary>
        /// Authored selector for run preflight coverage.
        /// </summary>
        /// <param name="TargetSelector">The preflight target selector.</param>
        private sealed record RunPreflightInput(string TargetSelector);

        /// <summary>
        /// Authored delete confirmation flags.
        /// </summary>
        /// <param name="DryRun">Whether deletion is a dry run.</param>
        /// <param name="MissingConfirmation">Whether confirmation is omitted.</param>
        /// <param name="Confirmed">Whether deletion is confirmed.</param>
        private sealed record DeleteApiInput(
            bool DryRun,
            bool MissingConfirmation,
            bool Confirmed);

        /// <summary>
        /// Authored authoring selectors and capability projection inputs.
        /// </summary>
        /// <param name="ContractPreviewName">The contract preview name.</param>
        /// <param name="RunSelector">The authored run selector.</param>
        /// <param name="RequestedSkills">The requested skills.</param>
        /// <param name="AvailableSkills">The available skills.</param>
        /// <param name="SelectedSkill">The selected skill.</param>
        /// <param name="SelectedSkillPath">The selected skill path.</param>
        /// <param name="RequestedSubagents">The requested subagents.</param>
        /// <param name="RequestedMcpServers">The requested MCP servers.</param>
        /// <param name="AvailableMcpServers">The available MCP servers.</param>
        /// <param name="AllowedSkills">The allowed skills.</param>
        /// <param name="AllowedSubagents">The allowed subagents.</param>
        /// <param name="AllowedSkill">The allowed skill.</param>
        /// <param name="DeniedSkill">The denied skill.</param>
        /// <param name="AllowedQualifiedSkill">The allowed qualified skill.</param>
        /// <param name="AllowedSubagent">The allowed subagent.</param>
        /// <param name="DeniedSubagent">The denied subagent.</param>
        /// <param name="RootSession">The root session identifier.</param>
        /// <param name="ChildSession">The child session identifier.</param>
        /// <param name="ExcludedSkill">The excluded skill.</param>
        /// <param name="ExcludedSubagent">The excluded subagent.</param>
        private sealed record AuthoringApiInput(
            string ContractPreviewName,
            string RunSelector,
            string[] RequestedSkills,
            string[] AvailableSkills,
            string SelectedSkill,
            string SelectedSkillPath,
            string[] RequestedSubagents,
            string[] RequestedMcpServers,
            string[] AvailableMcpServers,
            string[] AllowedSkills,
            string[] AllowedSubagents,
            string AllowedSkill,
            string DeniedSkill,
            string AllowedQualifiedSkill,
            string AllowedSubagent,
            string DeniedSubagent,
            string RootSession,
            string ChildSession,
            string ExcludedSkill,
            string ExcludedSubagent);

        /// <summary>
        /// Authored host capability snapshot whose production DTO exposes internal members.
        /// </summary>
        /// <param name="Succeeded">Whether capability discovery succeeded.</param>
        /// <param name="Skills">The discovered skills.</param>
        /// <param name="Subagents">The discovered subagents.</param>
        /// <param name="McpServers">The discovered MCP servers.</param>
        /// <param name="McpServerConfigs">The discovered MCP server configurations.</param>
        /// <param name="DiscoveryErrors">The capability discovery errors.</param>
        private sealed record AuthoringCapabilitySnapshot(
            bool Succeeded,
            IReadOnlyList<AuthoringCapability> Skills,
            IReadOnlyList<AuthoringCapability> Subagents,
            IReadOnlyList<AuthoringCapability> McpServers,
            IReadOnlyDictionary<string, JsonElement> McpServerConfigs,
            IReadOnlyList<string> DiscoveryErrors)
        {
            /// <summary>
            /// Gets the discovered skills.
            /// </summary>
            public IReadOnlyList<AuthoringCapability> Skills { get; init; } = Skills ?? [];

            /// <summary>
            /// Gets the discovered subagents.
            /// </summary>
            public IReadOnlyList<AuthoringCapability> Subagents { get; init; } = Subagents ?? [];

            /// <summary>
            /// Gets the discovered MCP servers.
            /// </summary>
            public IReadOnlyList<AuthoringCapability> McpServers { get; init; } = McpServers ?? [];

            /// <summary>
            /// Gets the discovered MCP server configurations.
            /// </summary>
            public IReadOnlyDictionary<string, JsonElement> McpServerConfigs { get; init; } =
                McpServerConfigs ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// Gets the capability discovery errors.
            /// </summary>
            public IReadOnlyList<string> DiscoveryErrors { get; init; } = DiscoveryErrors ?? [];
        }

        /// <summary>
        /// Authored discoverable capability name and invocation identifier.
        /// </summary>
        /// <param name="Name">The capability name.</param>
        /// <param name="InvocationName">The capability invocation name.</param>
        /// <param name="Path">The capability path.</param>
        /// <param name="PluginDirectory">The capability plugin directory.</param>
        private sealed record AuthoringCapability(
            string Name,
            string InvocationName,
            string Path,
            string PluginDirectory);
    }
}
