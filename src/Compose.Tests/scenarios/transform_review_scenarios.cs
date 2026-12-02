////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_review_scenarios.cs
//
//  Abstract:
//      Tests for transform reviewing.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Executes authored transform review scenarios with isolated test resources.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Matches generated issue review claim IDs.
        /// </summary>
        [GeneratedRegex(
            @"issue_review_[0-9a-f]+_claim_(\d+)",
            RegexOptions.IgnoreCase,
            "en-US")]
        private static partial Regex IssueReviewClaimIdRegex();

        /// <summary>
        /// Matches generated issue review IDs.
        /// </summary>
        [GeneratedRegex(
            @"issue_review_[0-9a-f]+",
            RegexOptions.IgnoreCase,
            "en-US")]
        private static partial Regex IssueReviewIdRegex();

        /// <summary>
        /// Matches generated issue row candidate IDs.
        /// </summary>
        [GeneratedRegex(
            @"issue-row-(\d+):([a-z-]+):[0-9a-f]+",
            RegexOptions.IgnoreCase,
            "en-US")]
        private static partial Regex IssueRowCandidateIdRegex();

        /// <summary>
        /// Matches generated issue snapshot IDs.
        /// </summary>
        [GeneratedRegex(
            @"issue_snapshot_[0-9a-f]+",
            RegexOptions.IgnoreCase,
            "en-US")]
        private static partial Regex IssueSnapshotIdRegex();

        /// <summary>
        /// Matches generated diff IDs.
        /// </summary>
        [GeneratedRegex(
            @"diff:[0-9a-f]{16}",
            RegexOptions.IgnoreCase,
            "en-US")]
        private static partial Regex ReviewDiffIdRegex();

        /// <summary>
        /// Runs one authored transform review scenario.
        /// </summary>
        private async Task<string> ExecuteTransformReviewScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "domain-helpers" => TestTransformReviewDomainHelpers(testCase),
                "final-event-taxonomy" => TestTransformReviewFinalEventTaxonomy(testCase),
                "semantic-plan-across-targets" =>
                    TestTransformSemanticClassificationPlanCarriesAcrossTargets(testCase),
                "refinement-workflow" => await TestReviewRefinementWorkflowAsync(testCase),
                "semantic-hierarchy-reduction" =>
                    await TestSemanticHierarchyReductionAsync(testCase),
                "semantic-group-overflow" =>
                    await TestSemanticGroupOverflowAsync(testCase),
                "semantic-representative-diversity" =>
                    await TestSemanticRepresentativeDiversityAsync(testCase),
                "scope-revision-stable" => TestTransformReviewScopeRevisionUsesStableIdentities(testCase),
                "summary-observation-ordering" =>
                    TestTransformReviewSummaryObservationOrdering(testCase),
                "recursive-groups" => TestTransformReviewRecursiveGroups(testCase),
                "plan-batches-locations" => TestTransformReviewPlanBatchesEveryLocation(testCase),
                "plan-evidence-assignments" => TestTransformReviewPlanCarriesEvidenceAndPendingAssignments(testCase),
                "issue-plan-adapter" => TestTransformIssueReviewPlanAdapterCoversMatchedAndUnmatchedRows(testCase),
                "issue-claim-default" => TestTransformIssueReviewClaimDefaultAndLocationExceptions(testCase),
                "issue-budget" => TestTransformIssueReviewEditGroupBudgetAdaptsWithinRun(testCase),
                "issue-sequential-batches" => await TestTransformIssueReviewRunsSequentialEditGroupBatchesOnce(testCase),
                "assessment-compilation" => TestTransformEvidenceRequirementCompilationMatrix(testCase),
                "assessment-status" => TestTransformEvidenceAssessmentDeterministicStatusMatrix(testCase),
                "source-revision-invalidation" => TestTransformSourceRevisionInvalidatesPatternInstances(testCase),
                "assessment-scheduling" => TestTransformEvidenceAssessmentReviewSchedulingAndClaimValidation(testCase),
                "pattern-normalized" => TestTransformPatternReviewNormalizedPersistence(testCase),
                "pattern-scope-validation" => TestTransformPatternReviewReviewedScopeValidation(testCase),
                "pattern-adaptive-batching" => TestTransformPatternReviewAdaptiveBatching(testCase),
                "diff-anchor" => TestTransformReviewDiffAnchorResolverShared(testCase),
                "partial-claims" => TestTransformPatternReviewRequestStaysScheduledForPartialClaims(testCase),
                "issue-grounding" => TestTransformIssueReviewGroundingAndRetryableRejections(testCase),
                "grouped-locations" => TestTransformIssueReviewGroupedMultiLocationClaims(testCase),
                "row-grounding-bindings" => TestTransformIssueReviewRowScopedGroundingBindings(testCase),
                "grounding-candidates" => await TestTransformIssueReviewGroundingCandidateReferences(testCase),
                "batch-lazy-tools" => await TestTransformIssueReviewBatchAndLazyDiffTools(testCase),
                "anchor-repair" => await TestTransformIssueReviewAnchorToolRepairAndDiffSides(testCase),
                "skip-prior-noop" => await TestTransformIssueReviewRuntimeSkipsPriorNoOpAttempt(testCase),
                "execution-pattern-assessment" => await TestTransformExecutionPatternAssessmentUsesCompleteCurrentDiff(testCase),
                "skip-stale-snapshot" => await TestTransformIssueReviewRuntimeSkipsStaleSnapshotAfterReview(testCase),
                "agent-repeated-tools" => await TestTransformPatternReviewAgentAccumulatesRepeatedToolCalls(testCase),
                "context-artifacts" => TestTransformPatternReviewContextArtifacts(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform review operation `{operation}`.")
            };
        }

        /// <summary>
        /// Tests shared review formatting, verdict normalization, and stable identity helpers.
        /// </summary>
        private static string TestTransformReviewDomainHelpers(MarkdownScenarioCase testCase)
        {
            var values = testCase.DeserializeInput<ReviewDomainHelperInput>("contract helpers");
            var results = new StringBuilder();
            results.AppendLine($"Indented={TransformReviewFormatting.IndentPatch(values.Patch).Replace("\n", "|", StringComparison.Ordinal)}");
            results.AppendLine($"Verdicts={string.Join(",", values.Verdicts.Select(verdict => TransformReviewVerdicts.Normalize(verdict) ?? "none"))}");
            results.AppendLine($"ShortHash={TransformReviewIds.ShortHash(values.Identity)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests deterministic built-in and validation observation text, scopes, attention, and ordering.
        /// </summary>
        private static string TestTransformReviewSummaryObservationOrdering(
            MarkdownScenarioCase testCase)
        {
            var semanticSummary = new TransformReviewSummary {
                Summary = testCase.RequireString("summary"),
                Observations = testCase.DeserializeInput<
                    IReadOnlyList<TransformReviewSummaryObservation>>(
                    "semantic observations")
            };
            var builtInGroup = testCase.DeserializeInput<TransformReviewGroup>(
                "built-in group");
            var builtInObservations = new[] {
                new TransformReviewSummaryObservation {
                    Text = TransformReviewSummaryAgent.BuildBuiltInObservationText(
                        builtInGroup),
                    Attention = true,
                    Scopes = [
                        new TransformReviewSummaryScope {
                            Kind = TransformReviewKeys.GroupKind,
                            Key = builtInGroup.Key
                        }
                    ]
                }
            };
            var validation = testCase.DeserializeInput<
                ReviewSummaryValidationObservationInput>(
                "validation finding");
            var findingTargets = validation.FailedTargetIds
                .Select(targetId => new TransformReviewValidationFindingTarget {
                    TargetId = targetId,
                    Status = "failed"
                })
                .Concat(validation.MissingTargetIds.Select(targetId =>
                    new TransformReviewValidationFindingTarget {
                        TargetId = targetId,
                        Status = "missing"
                    }))
                .ToList();
            var findings = new TransformReviewFindingTree {
                Validations = [
                    new TransformReviewValidationFinding(
                        validation.ScopeKey,
                        validation.ValidationId,
                        Description: null,
                        validation.FailedTargetIds.Count,
                        validation.MissingTargetIds.Count,
                        DirectStatus: null,
                        DirectExitCode: null,
                        DirectTargetIds: [],
                        DirectSearchText: null,
                        Groups: [],
                        Targets: findingTargets)
                ]
            };
            var attentionScopes = testCase.DeserializeInput<IReadOnlyList<string>>(
                "attention group scopes").ToHashSet(StringComparer.Ordinal);
            var summary = TransformReviewSummaryAgent.FinalizeSummary(
                semanticSummary,
                attentionScopes,
                builtInObservations,
                findings,
                includeTargetCounts: true);
            return string.Join(
                Environment.NewLine,
                new[] { $"Summary={summary.Summary}" }.Concat(
                    summary.Observations.Select((observation, index) =>
                    $"{index + 1}. {observation.Text}"
                    + $" attention={observation.Attention}"
                    + $" scopes={string.Join(",", observation.Scopes.Select(scope => scope.Kind))}")));
        }

        /// <summary>
        /// Authored validation facts for deterministic Review summary observation tests.
        /// </summary>
        /// <param name="ScopeKey">Validation Review scope key.</param>
        /// <param name="ValidationId">Validation identifier.</param>
        /// <param name="FailedTargetIds">Targets with failed validation results.</param>
        /// <param name="MissingTargetIds">Targets without current validation results.</param>
        private sealed record ReviewSummaryValidationObservationInput(
            string ScopeKey,
            string ValidationId,
            IReadOnlyList<string> FailedTargetIds,
            IReadOnlyList<string> MissingTargetIds);

        /// <summary>
        /// Tests Review projects recursive semantic groups and one explicit unclassified root.
        /// </summary>
        private static string TestTransformReviewRecursiveGroups(MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<OtherChangesInput>("contract grouping");
            var semanticGroups = testCase.DeserializeInput<SemanticGroup[]>("contract semantic groups");
            var classifications = testCase.DeserializeInput<SemanticClassification[]>("contract classifications");
            var classification = new TransformSemanticClassificationSnapshot(
                new TransformSemanticClassificationState {
                    Status = TransformSemanticClassificationState.Completed
                },
                semanticGroups,
                classifications);
            var editGroups = testCase.DeserializeInput<EditGroup[]>("contract edit groups");
            var review = TransformReviewProjector.Project(
                metadata.ReviewId,
                editGroups,
                classification,
                null,
                [],
                [],
                []);
            var groups = review.Groups;
            var unclassified = groups.Values.Single(group =>
                group.GroupId == TransformReviewProjector.UnclassifiedChangesGroupId);
            var decoded = TransformReviewKeys.Decode(
                unclassified.Key,
                TransformReviewKeys.GroupKind);
            var childGroupIds = unclassified.ChangeKeys
                .Select(key => TransformReviewKeys.Decode(
                    key,
                    TransformReviewKeys.ChangeKind).Components[0])
                .ToList();
            var unclassifiedChangeKey = unclassified.ChangeKeys.Single(key =>
                review.Changes[key].IsUnclassified);
            var unclassifiedChange = review.Changes[unclassifiedChangeKey];
            var safeguarded = TransformReviewProjector.Project(
                metadata.ReviewId,
                [.. editGroups.Where(group => group.Id != metadata.ExcludedGroupId)],
                classification,
                null,
                [],
                [],
                []);
            var rootGroupKey = review.RootGroupKeys.First(key =>
                review.Groups[key].GroupId == "semantic-group:root");
            var rootGroup = review.Groups[rootGroupKey];
            var pageSizes = new List<int>();
            var pagedLocations = new List<string>();
            string cursor = null;
            do {
                var page = TransformService.CreateTransformReviewCodeChildrenPage(
                    review,
                    TransformReviewKeys.GroupKind,
                    rootGroupKey,
                    targetId: null,
                    cursor: cursor,
                    limit: 3);
                pageSizes.Add(page.Items.Count);
                pagedLocations.AddRange(page.Items.Select(item =>
                    $"{review.Changes[item.ChangeKey].EditGroupId}:{item.Location.File}"));
                cursor = page.NextCursor;
            } while (cursor is not null);
            var firstPage = TransformService.CreateTransformReviewCodeChildrenPage(
                review,
                TransformReviewKeys.GroupKind,
                rootGroupKey,
                targetId: null,
                cursor: null,
                limit: 3);
            var repeatedGroup = review.Groups.Values.Single(group =>
                group.GroupId == "semantic-group:repeated");
            var repeatedChangeKey = repeatedGroup.ChangeKeys.Single();
            var repeatedChange = review.Changes[repeatedChangeKey];
            var diverseLocations = review.Locations.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal);
            var authoredRepresentatives = new[] {
                (TargetId: "target-a", File: "shared.cs", OldCount: 1, NewCount: 1),
                (TargetId: "target-a", File: "shared.cs", OldCount: 2, NewCount: 1),
                (TargetId: "target-b", File: "shared.cs", OldCount: 1, NewCount: 1),
                (TargetId: "target-a", File: "diverse.cs", OldCount: 1, NewCount: 1)
            };
            for (var index = 0; index < repeatedChange.LocationKeys.Count; index++) {
                var locationKey = repeatedChange.LocationKeys[index];
                var authored = authoredRepresentatives[index];
                diverseLocations[locationKey] = diverseLocations[locationKey] with {
                    TargetId = authored.TargetId,
                    File = authored.File,
                    OldCount = authored.OldCount,
                    NewCount = authored.NewCount
                };
            }
            var diverseReview = review with { Locations = diverseLocations };
            var representatives = TransformService.CreateTransformReviewCodeChildrenPage(
                diverseReview,
                TransformReviewKeys.ChangeKind,
                repeatedChangeKey,
                targetId: null,
                cursor: null,
                limit: 3,
                projection: "representatives");
            var targetRepresentatives = TransformService.CreateTransformReviewCodeChildrenPage(
                diverseReview,
                TransformReviewKeys.ChangeKind,
                repeatedChangeKey,
                targetId: "target-a",
                cursor: null,
                limit: 3,
                projection: "representatives");
            string RepresentativeText(TransformReviewChildPage page) =>
                string.Join(",", page.Items.Select(item =>
                    $"{item.Location.TargetId}:{item.Location.File}:{item.Location.OldCount}/{item.Location.NewCount}"));
            var staleCursorRejected = false;
            try {
                _ = TransformService.CreateTransformReviewCodeChildrenPage(
                    review with { ReviewRevision = $"{review.ReviewRevision}-changed" },
                    TransformReviewKeys.GroupKind,
                    rootGroupKey,
                    targetId: null,
                    cursor: firstPage.NextCursor,
                    limit: 3);
            }
            catch (TransformReviewConflictException ex) {
                staleCursorRejected = ex.Code == TransformReviewErrorCodes.ProjectionChanged;
            }
            var missingTargetPage = TransformService.CreateTransformReviewCodeChildrenPage(
                review,
                TransformReviewKeys.GroupKind,
                rootGroupKey,
                targetId: "missing",
                cursor: null,
                limit: 3);
            var targetCursorRejected = false;
            try {
                _ = TransformService.CreateTransformReviewCodeChildrenPage(
                    review,
                    TransformReviewKeys.GroupKind,
                    rootGroupKey,
                    targetId: "missing",
                    cursor: firstPage.NextCursor,
                    limit: 3);
            }
            catch (TransformReviewRequestException ex) {
                targetCursorRejected =
                    ex.Code == TransformReviewErrorCodes.ChildCursorInvalid;
            }
            string DescribeTree(TransformReviewIndex index, string key)
            {
                var group = index.Groups[key];
                return group.ChildGroupKeys.Count == 0
                    ? group.GroupId
                    : $"{group.GroupId}({string.Join(",", group.ChildGroupKeys.Select(childKey => DescribeTree(index, childKey)))})";
            }
            var results = new StringBuilder();
            results.AppendLine($"Groups={string.Join(" > ", review.RootGroupKeys.Select(key => DescribeTree(review, key)))}");
            results.AppendLine($"Status={review.Status}");
            results.AppendLine(
                $"Unclassified={unclassified.Label}|{unclassified.Description}|{unclassified.Kind}|" +
                $"Changes={unclassified.ChangeKeys.Count}|Edits={unclassified.EditCount}|" +
                $"Locations={unclassified.ChangeKeys.Sum(key => review.Changes[key].LocationKeys.Count)}");
            results.AppendLine($"Scope={decoded.Kind}:{string.Join(":", decoded.Components)}");
            results.AppendLine($"ChildGroups={string.Join(",", childGroupIds)}");
            results.AppendLine(
                $"UnclassifiedChanges={unclassified.ChangeKeys.Count(key => review.Changes[key].IsUnclassified)}:" +
                $"{unclassifiedChange.IsUnclassified}:{unclassifiedChange.IsUnclassified}");
            results.AppendLine(
                $"RootStats={rootGroup.LocationCount}:{rootGroup.FileCount}:" +
                $"{rootGroup.AddedLineCount}:{rootGroup.DeletedLineCount}");
            results.AppendLine($"PageSizes={string.Join(",", pageSizes)}");
            results.AppendLine($"PagedLocations={string.Join(",", pagedLocations)}");
            results.AppendLine(
                $"Representatives={RepresentativeText(representatives)}|" +
                $"Total={representatives.TotalCount}|Next={representatives.HasNext}");
            results.AppendLine(
                $"TargetRepresentatives={RepresentativeText(targetRepresentatives)}");
            results.AppendLine($"StaleCursorRejected={staleCursorRejected}");
            results.AppendLine(
                $"TargetFilter={missingTargetPage.TotalCount}:{missingTargetPage.Items.Count}:" +
                $"{missingTargetPage.HasNext}");
            results.AppendLine($"TargetCursorRejected={targetCursorRejected}");
            results.AppendLine(
                $"Safeguard={string.Join(" > ", safeguarded.RootGroupKeys.Select(key => DescribeTree(safeguarded, key)))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests classification and final review events use the clean evidence/review taxonomy.
        /// </summary>
        private string TestTransformReviewFinalEventTaxonomy(MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var sink = new TransformEventSink(transform);
            var classification = testCase.DeserializeInput<TransformClassificationCorrelationSummary>("contract classification");
            var metadata = testCase.DeserializeInput<ReviewEventMetadata>("contract events");
            TransformService.EmitMechanicalClassificationCompleted(sink, target, classification, metadata.Status, metadata.QueueItemId, metadata.QueueAttempt, metadata.Pass);
            var semanticGroup = new SemanticGroup {
                Id = "semantic-group:test",
                Label = "Test semantic group"
            };
            var semanticContext = new SemanticGroupContext {
                EditGroupId = "edit-group:test",
                InputHash = "input"
            };
            var semanticClassification = new SemanticClassification {
                EditGroupId = semanticContext.EditGroupId,
                InputHash = semanticContext.InputHash,
                SemanticGroupId = semanticGroup.Id,
                ChangeLabel = "Test change",
                Rationale = "Test rationale"
            };
            var hierarchyPlan = new TransformSemanticHierarchyPlan(
                "hierarchy",
                [semanticGroup],
                [new SemanticGroupSummary {
                    SemanticGroupId = semanticGroup.Id,
                    Label = semanticGroup.Label,
                    EditGroupCount = 1,
                    EditCount = 1
                }],
                RequiresClassification: false);
            TransformSemanticClassificationEvents.EmitCompleted(
                sink,
                transform,
                new TransformSemanticGroupPlan(
                    "updated",
                    [semanticGroup],
                    [semanticContext],
                    [semanticContext],
                    []),
                hierarchyPlan,
                [semanticClassification],
                [semanticGroup],
                newGroupCount: 1,
                groupBatchCount: 1,
                hierarchyClassified: false,
                repairCount: 0);
            TransformSemanticClassificationEvents.EmitCompleted(
                sink,
                transform,
                new TransformSemanticGroupPlan(
                    "synchronized",
                    [semanticGroup],
                    [semanticContext],
                    [],
                    [semanticClassification]),
                hierarchyPlan,
                [semanticClassification],
                [semanticGroup],
                newGroupCount: 0,
                groupBatchCount: 0,
                hierarchyClassified: false,
                repairCount: 0);
            TransformService.EmitReviewCompleted(
                sink,
                target,
                classification,
                new TransformEvidenceAssessment {
                    EvidenceAssessmentId = metadata.EvidenceAssessmentId,
                    TargetId = target.Id,
                    Requirements = []
                },
                new TransformIssueEvidenceCapture {
                    CaptureId = metadata.IssueCaptureId,
                    TargetId = target.Id,
                    Rows = []
                },
                new TransformReviewPassMetrics {
                    PatternBatchCount = metadata.PatternBatchCount,
                    IssueBatchCount = metadata.IssueBatchCount
                },
                final: true,
                metadata.QueueItemId,
                metadata.QueueAttempt,
                metadata.Pass);
            var results = new StringBuilder();
            foreach (var evt in TransformDatabase.Open(transform.DatabaseFilePath).LoadEvents(transform).OrderBy(evt => evt.Sequence)) {
                results.AppendLine($"{evt.Kind}: Category={evt.Category}, Severity={evt.Severity}, Status={evt.Status}, Summary={evt.Summary}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests transform-wide semantic plans carry unchanged assignments across targets and invalidate changed review context.
        /// </summary>
        private string TestTransformSemanticClassificationPlanCarriesAcrossTargets(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<SemanticPlanInput>("contract plan");
            var primaryEdit = testCase.DeserializeInput<EditOccurrence>("contract primary edit");
            var patch = testCase.RequireInput("diff current").Text;
            ArgumentException.ThrowIfNullOrWhiteSpace(primaryEdit.FilePath, nameof(primaryEdit.FilePath));
            ArgumentException.ThrowIfNullOrWhiteSpace(patch, nameof(patch));
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var editGroup = new EditGroup(
                metadata.EditGroupId,
                CodeShapeNames.Syntactic,
                "OLD",
                "NEW",
                [
                    primaryEdit with { ScopeId = target.Id },
                    EditMember(metadata.ParallelPath, metadata.ParallelTargetId, metadata.ParallelEditKey, metadata.ParallelLine)
                ]);
            var correlation = new TransformCorrelationReport([], []);
            var diffs = new[] {
                new TransformCurrentFileDiff {
                    TargetId = target.Id,
                    FilePath = Path.Combine(target.WorkspaceDirectory, primaryEdit.FilePath),
                    RawPatch = patch
                }
            };
            var reviews = new[] {
                new SemanticEvidenceSummary(editGroup.Id, metadata.ReviewKind, metadata.ReviewId, metadata.ReviewStatus, metadata.ReviewExplanation)
            };
            var initial = TransformSemanticGroupPlanner.Build(
                transform,
                [editGroup],
                correlation,
                diffs,
                reviews,
                previous: null);
            var assignment = new SemanticClassification {
                EditGroupId = editGroup.Id,
                InputHash = initial.EditGroups.Single().InputHash,
                SemanticGroupId = "semantic-group:change",
                ChangeLabel = metadata.ChangeLabel,
                Rationale = metadata.Rationale
            };
            var previous = new TransformSemanticClassificationSnapshot(
                new TransformSemanticClassificationState { Status = TransformSemanticClassificationState.Completed },
                [
                    new SemanticGroup {
                        Id = assignment.SemanticGroupId,
                        Label = "Change",
                        Description = "Related source changes."
                    }
                ],
                [assignment]);
            var carried = TransformSemanticGroupPlanner.Build(
                transform,
                [editGroup],
                correlation,
                diffs,
                reviews,
                previous);
            var invalidated = TransformSemanticGroupPlanner.Build(
                transform,
                [editGroup],
                correlation,
                diffs,
                [reviews[0] with { Explanation = metadata.ChangedReviewExplanation }],
                previous);
            var expandedEditGroup = new EditGroup(
                editGroup.Id,
                editGroup.ShapeName,
                editGroup.BeforeShape,
                editGroup.AfterShape,
                [
                    .. editGroup.Edits,
                    EditMember(metadata.AdditionalPath, target.Id, metadata.AdditionalEditKey, metadata.AdditionalLine)
                ]);
            var metricsInvalidated = TransformSemanticGroupPlanner.Build(
                transform,
                [expandedEditGroup],
                correlation,
                diffs,
                reviews,
                previous);
            var results = new StringBuilder();
            results.AppendLine($"Initial dirty={initial.DirtyEditGroups.Count} carried={initial.CarriedClassifications.Count} targets={initial.EditGroups.Single().ScopeCount} representatives={initial.EditGroups.Single().Representatives.Count}");
            results.AppendLine($"Unchanged dirty={carried.DirtyEditGroups.Count} carried={carried.CarriedClassifications.Count}");
            results.AppendLine($"Changed review dirty={invalidated.DirtyEditGroups.Count} carried={invalidated.CarriedClassifications.Count}");
            results.AppendLine($"Changed metrics dirty={metricsInvalidated.DirtyEditGroups.Count} carried={metricsInvalidated.CarriedClassifications.Count}");
            results.AppendLine($"ExistingGroups={string.Join(",", initial.ExistingGroups.Select(group => group.Id))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises refinement choices and lifecycle with captured fixture evidence.
        /// </summary>
        private async Task<string> TestReviewRefinementWorkflowAsync(MarkdownScenarioCase testCase)
        {
            var fixture = CreateTransformServiceQueueFixture();
            var service = fixture.Service;
            var originalCatalog = File.ReadAllText(fixture.State.TargetCatalogPath);
            service.InitTransformQueue(fixture.Transform.Name, testCase.RequireString("targetSelector"), parallelDegree: 1);
            var transform = service.GetTransform(fixture.Transform.Name);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var excludedTarget = testCase.RequireBoolean("excludeTarget")
                ? testCase.RequireString("excludedTarget") : null;
            if (excludedTarget is not null) {
                service.RequestCancellation(transform.Name, new TransformCancellationRequest {
                    IterationId = transform.QueueState.IterationId.Value,
                    TargetIds = [excludedTarget],
                    SkipReview = true
                });
                transform = service.GetTransform(transform.Name);
            }
            var fileName = testCase.RequireString("fileName");
            while (service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, "seed").Claim is { } claim) {
                var target = transform.GetTarget(claim.TargetId);
                if (target.Id == fixture.State.PrimaryTargetId) {
                    var path = Path.Combine(target.WorkspaceDirectory, fileName);
                    FileUtils.WriteFile(path, testCase.RequireInput("source current").Text);
                    var capture = new TransformFileEvidenceCapture {
                        CaptureId = $"refinement-{Guid.NewGuid():N}",
                        TargetId = target.Id,
                        Source = "workspace-diff",
                        Status = "captured",
                        CapturedAt = DateTime.UtcNow,
                        Changes = [new TransformFileEvidenceChange {
                            Ordinal = 0, Path = path, ChangeType = FileChangeKind.Modified,
                            Diff = testCase.RequireInput("diff current").Text
                        }]
                    };
                    database.RecordTargetPass(transform, target, new TargetPassUpdate {
                        Claim = claim, ObservedAt = DateTime.UtcNow, HadChanges = true,
                        PassSummary = "Captured authored source",
                        ChangedFiles = [new FileTransform(path, FileChangeKind.Modified)],
                        FileEvidenceCapture = capture, CurrentFileEvidenceCapture = capture
                    });
                    database.MaterializeTargetEditGroups(transform, target, claim);
                    var capturedState = database.LoadTargetExecutionSnapshot(transform, target.Id).State;
                    database.SaveTargetExecutionState(transform, target, capturedState with {
                        LatestValidationResults = testCase.DeserializeInput<List<TransformValidationResult>>("captured validations"),
                        LastValidationPassed = true,
                        LastValidationAt = DateTime.UtcNow
                    });
                }
                service.CompleteTransformQueueItem(transform.Name, claim.ItemId, claim.ClaimToken,
                    new TransformQueueCompletionSubmission { SubmissionId = claim.ItemId, Summary = "Captured" });
            }
            database.RequestSemanticClassification(transform);
            var seed = await RunAuthoredRefinementStagesAsync(testCase, service, transform, failSummary: false);
            var sink = new TransformEventSink(transform);
            sink.Emit(TransformEventKinds.Iteration.Completed, new TransformEventEmitOptions {
                IterationId = transform.QueueState.IterationId, Status = "passed", Summary = "Completed capture"
            });
            var sourceIteration = transform.QueueState.IterationId;
            var selectedTargets = transform.QueueState.Items.Where(item => item.ItemKind is TransformQueueItemKind.Target)
                .Select(item => item.TargetId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var reviewTargets = database.LoadReviewTargetIds(transform).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var capturedContract = transform.QueueState.ContractRevision;
            var evidence = ReviewRefinementEvidenceFingerprint(database, transform);
            var source = File.ReadAllText(Path.Combine(transform.GetTarget(fixture.State.PrimaryTargetId).WorkspaceDirectory, fileName));
            var requests = testCase.DeserializeInput<List<TransformReviewRefinementRequest>>("requests");
            var instructions = testCase.RequireInput("refinement instructions").Text.Trim();
            var invalidInstructions = testCase.DeserializeInput<string>("invalid instructions");
            var output = new StringBuilder();
            output.AppendLine($"SeedSessions={seed.Sessions}; PromptInputsSeparated={seed.PromptInputsSeparated}");
            foreach (var authored in requests) {
                var before = service.GetTransformReviewPage(transform.Name);
                var request = authored with {
                    SourceIterationId = before.Review.SourceIterationId.Value,
                    ReviewRevision = before.Review.ReviewRevision,
                    ExpectedDecisionRevision = before.DecisionState.DecisionRevision,
                    Instructions = instructions
                };
                var formattingAccepted = true;
                foreach (var formatted in new[] { instructions, instructions.ReplaceLineEndings("\r\n"), instructions.Replace('\n', '\t') }) {
                    var accepted = false;
                    try {
                        await service.RefineReviewAsync(transform.Name,
                            request with { SourceIterationId = -1, Instructions = formatted });
                    }
                    catch (InvalidOperationException error) when (error.Message.Contains("review changed", StringComparison.OrdinalIgnoreCase)) {
                        accepted = true;
                    }
                    formattingAccepted &= accepted;
                }
                var unsupportedControlsRejected = false;
                try {
                    await service.RefineReviewAsync(transform.Name, request with { Instructions = invalidInstructions });
                }
                catch (ArgumentException) {
                    unsupportedControlsRejected = true;
                }
                var expectedContext = new TransformReviewRefinementContext {
                    TargetIds = transform.LoadSemanticReviewContext()?.TargetIds
                        ?? [.. transform.QueueState.Items.Where(item => item.ItemKind is TransformQueueItemKind.Target)
                            .Select(item => item.TargetId)],
                    ReviewTargetIds = [.. database.LoadReviewTargetIds(transform)],
                    AnalysisContext = transform.LoadAnalysisContext(),
                    Instructions = instructions,
                    Grouping = request.IncludeCurrentGrouping
                        ? database.LoadSemanticClassification(transform) with { State = null } : null,
                    Observations = request.IncludeCurrentObservations && before.Summary is not null
                        ? [before.Summary.Summary, .. before.Summary.Observations.Select(observation => observation.Text)] : null
                };
                var inputFingerprint = JsonSerializer.Serialize(expectedContext, Settings.DefaultSerializerOptions);
                service.StartSemanticReviewRefinement(transform, request);
                transform = service.GetTransform(transform.Name);
                var context = transform.LoadSemanticReviewContext();
                var inputsRoundTripped = inputFingerprint == JsonSerializer.Serialize(context, Settings.DefaultSerializerOptions);
                var targetClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, "unexpected");
                var pendingRecovery = database.ReconcileAbandonedIteration(transform, DateTime.UtcNow.AddSeconds(1));
                var replacement = service.InitTransformQueue(transform.Name, "all", parallelDegree: 1);
                var earlySummary = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Review, "early");
                sink = new TransformEventSink(transform);
                sink.Emit(TransformEventKinds.Iteration.Started, new TransformEventEmitOptions {
                    IterationId = transform.QueueState.IterationId, Summary = "Refinement started"
                });
                var failedSummary = testCase.RequireBoolean("failSummary");
                var result = await RunAuthoredRefinementStagesAsync(testCase, service, transform, failSummary: failedSummary);
                var after = service.GetTransformReviewPage(transform.Name);
                var retainedInputs = service.GetTransform(transform.Name).LoadSemanticReviewContext();
                var inputsRetained = inputFingerprint == JsonSerializer.Serialize(retainedInputs, Settings.DefaultSerializerOptions);
                var terminalPublicationBlocked = false;
                try {
                    service.StartSemanticReviewRefinement(transform, request with {
                        SourceIterationId = after.Review.SourceIterationId.Value,
                        ReviewRevision = after.Review.ReviewRevision,
                        ExpectedDecisionRevision = after.DecisionState.DecisionRevision
                    });
                }
                catch (InvalidOperationException) {
                    terminalPublicationBlocked = true;
                }
                var staleChildren = false;
                try {
                    service.GetTransformReviewChildren(transform.Name, before.Review.RootGroupKeys.First(),
                        null, null, 10, before.Review.ReviewRevision);
                }
                catch (TransformReviewConflictException) {
                    staleChildren = true;
                }
                var staleFeedback = false;
                try {
                    service.SaveTransformReviewDecision(transform.Name, new TransformReviewDecisionRequest {
                        SourceIterationId = before.Review.SourceIterationId.Value,
                        ReviewRevision = before.Review.ReviewRevision,
                        ExpectedDecisionRevision = before.DecisionState.DecisionRevision,
                        ScopeKey = before.Review.RootGroupKeys.First(),
                        Decision = TransformReviewDecisionKinds.Approved
                    });
                }
                catch (TransformReviewConflictException) {
                    staleFeedback = true;
                }
                output.AppendLine($"Grouping={request.IncludeCurrentGrouping}; Observations={request.IncludeCurrentObservations}; GroupingHints={context.Grouping is not null}; ObservationHints={context.Observations is not null}");
                output.AppendLine($"InputsRoundTripped={inputsRoundTripped}; InputsRetainedAfterPublication={inputsRetained}");
                output.AppendLine($"InstructionFormattingAccepted={formattingAccepted}; UnsupportedControlsRejected={unsupportedControlsRejected}; InstructionsPreserved={context.Instructions == instructions}");
                output.AppendLine($"NewIteration={transform.QueueState.IterationId == request.SourceIterationId + 1}; SemanticItems={transform.QueueState.Items.Count}; TargetClaimed={targetClaim.Claim is not null}; SelectionPreserved={context.TargetIds.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(selectedTargets)}; ScopePreserved={database.LoadReviewTargetIds(transform).OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(reviewTargets)}; ContractPreserved={transform.QueueState.ContractRevision == capturedContract}; TerminalPublicationBlocked={terminalPublicationBlocked}");
                output.AppendLine($"Sessions={result.Sessions}; PromptInputsSeparated={result.PromptInputsSeparated}; PendingRecovered={pendingRecovery.Recovered}; ReplacementAccepted={replacement.Ok}; EarlySummaryClaimed={earlySummary.Claim is not null}; ActiveRecovered={result.ActiveRecovered}");
                output.AppendLine($"RevisionChanged={before.Review.ReviewRevision != after.Review.ReviewRevision}; StaleChildrenRejected={staleChildren}; StaleFeedbackRejected={staleFeedback}; SummaryInvalidated={result.SummaryInvalidated}; SummaryPresent={after.Summary is not null}");
                output.AppendLine($"SameIteration={transform.QueueState.IterationId == sourceIteration}; EvidenceUnchanged={evidence == ReviewRefinementEvidenceFingerprint(database, transform)}; SourceUnchanged={source == File.ReadAllText(Path.Combine(transform.GetTarget(fixture.State.PrimaryTargetId).WorkspaceDirectory, fileName))}");
                sink.Emit(failedSummary ? TransformEventKinds.Iteration.Failed : TransformEventKinds.Iteration.Completed,
                    new TransformEventEmitOptions { IterationId = transform.QueueState.IterationId, Status = failedSummary ? "failed" : "passed" });
            }
            if (testCase.RequireBoolean("checkLifecycle")) {
                var contract = transform.LoadTransformContract();
                var capturedContext = transform.LoadAnalysisContext();
                database.SaveContract(transform, contract with { Goal = testCase.RequireInput("edited goal").Text.Trim() },
                    expectedDigest: transform.ContractMetadata.Digest, requireIdle: true);
                FileUtils.WriteFile(fixture.State.TargetCatalogPath, testCase.RequireInput("changed catalog").Text);
                var entryService = new TransformService(fixture.Settings, fixture.State.StateRootDirectory,
                    transformTargetExecutor: (_, _, _, _, _, _, _, _) =>
                        throw new InvalidOperationException("Review-only iterations must not execute targets."));
                var entryPage = entryService.GetTransformReviewPage(transform.Name);
                var entryRequest = new TransformReviewRefinementRequest {
                    SourceIterationId = entryPage.Review.SourceIterationId.Value,
                    ReviewRevision = entryPage.Review.ReviewRevision,
                    ExpectedDecisionRevision = entryPage.DecisionState.DecisionRevision,
                    Instructions = instructions
                };
                var entrySessions = 0;
                var entryContextReused = false;
                var startedAfterEvent = false;
                var previousMetrics = database.LoadEventInsights(transform.Id);
                var agentOptions = new TransformRunAgentOptions(testCase.RequireString("model"),
                    Enum.Parse<ReasoningEffort>(testCase.RequireString("reasoningEffort"), ignoreCase: true));
                var entry = await entryService.RefineReviewAsync(transform.Name, entryRequest,
                    agentOptions: agentOptions,
                    onIterationStarted: iterationId => {
                        var active = entryService.GetTransform(transform.Name);
                        entryContextReused = active.LoadSemanticReviewContext()?.AnalysisContext == capturedContext;
                        startedAfterEvent = database.LoadRecentEvents(active, 1).Any(evt =>
                            evt.IterationId == iterationId && evt.Kind == TransformEventKinds.Queue.Initialized);
                        entrySessions = RunAuthoredRefinementStagesAsync(
                            testCase, entryService, active, failSummary: false, agentOptions: agentOptions)
                            .GetAwaiter().GetResult().Sessions;
                    });
                transform = entryService.GetTransform(transform.Name);
                output.AppendLine($"PublicEntryOk={entry.Ok}; PublicEntrySessions={entrySessions}; StartedAfterQueueEvent={startedAfterEvent}; PublicEntryIteration={entry.IterationId}; PublicEntryState={transform.QueueState.State}; ContractReused={transform.QueueState.ContractRevision == capturedContract}; ContextReused={entryContextReused}");
                var metrics = database.LoadEventInsights(transform.Id);
                output.AppendLine($"IterationCount={metrics.IterationCount}; SelectedTargets={metrics.LatestSelectedTargetCount}; ExecutionCountersUnchanged={metrics.TargetExecutionCount == previousMetrics.TargetExecutionCount && metrics.PassCount == previousMetrics.PassCount && metrics.ValidationCount == previousMetrics.ValidationCount}");
                var savedAgent = entryService.GetLatestTransformRunAgentSelection(transform.Id);
                output.AppendLine($"SelectedModel={savedAgent.Model}; SelectedReasoning={savedAgent.ReasoningEffort}");
                var recoveryPage = entryService.GetTransformReviewPage(transform.Name);
                entryService.StartSemanticReviewRefinement(transform, entryRequest with {
                    SourceIterationId = recoveryPage.Review.SourceIterationId.Value,
                    ReviewRevision = recoveryPage.Review.ReviewRevision,
                    ExpectedDecisionRevision = recoveryPage.DecisionState.DecisionRevision
                });
                transform = entryService.GetTransform(transform.Name);
                var recovered = database.ReconcileAbandonedIteration(transform, DateTime.UtcNow.AddMinutes(31));
                entryService.ReconcileAbandonedIteration(transform.Id);
                output.AppendLine($"AbandonedRecovered={recovered.Recovered}; AbandonedState={entryService.GetTransform(transform.Name).QueueState.State}; RecoveryEvidenceUnchanged={evidence == ReviewRefinementEvidenceFingerprint(database, transform)}");
                var cancellationPage = entryService.GetTransformReviewPage(transform.Name);
                var canceled = await entryService.RefineReviewAsync(transform.Name, entryRequest with {
                    SourceIterationId = cancellationPage.Review.SourceIterationId.Value,
                    ReviewRevision = cancellationPage.Review.ReviewRevision,
                    ExpectedDecisionRevision = cancellationPage.DecisionState.DecisionRevision
                }, onIterationStarted: iterationId => {
                    entryService.RequestCancellation(transform.Name, new TransformCancellationRequest {
                        IterationId = iterationId, SkipReview = true
                    });
                    entryService.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Classification, "cancel");
                });
                transform = entryService.GetTransform(transform.Name);
                output.AppendLine($"CanceledIteration={canceled.IterationId}; CanceledState={transform.QueueState.State}; CancellationEvidenceUnchanged={evidence == ReviewRefinementEvidenceFingerprint(database, transform)}; QueueClaims={TransformQueueStateSemantics.CreateClaimHealth(transform.QueueState).ActiveClaimCount}");
                FileUtils.WriteFile(fixture.State.TargetCatalogPath, originalCatalog);
                var next = entryService.InitTransformQueue(transform.Name, "all", parallelDegree: 1);
                transform = entryService.GetTransform(transform.Name);
                output.AppendLine($"NextNormalAccepted={next.Ok}; NextNormalIteration={transform.QueueState.IterationId}; TargetJobs={transform.QueueState.Items.Count(item => item.ItemKind is TransformQueueItemKind.Target)}; NewContractCaptured={transform.QueueState.ContractRevision != capturedContract}; ValidationStateReset={database.LoadTargetExecutionSnapshot(transform, fixture.State.PrimaryTargetId).State.LatestValidationResults.Count == 0}; SourceStillUnchanged={source == File.ReadAllText(Path.Combine(transform.GetTarget(fixture.State.PrimaryTargetId).WorkspaceDirectory, fileName))}");
            }
            if (testCase.RequireBoolean("checkFeedback")) {
                var page = service.GetTransformReviewPage(transform.Name);
                service.SaveTransformReviewDecision(transform.Name, new TransformReviewDecisionRequest {
                    SourceIterationId = page.Review.SourceIterationId.Value, ReviewRevision = page.Review.ReviewRevision,
                    ExpectedDecisionRevision = page.DecisionState.DecisionRevision,
                    ScopeKey = page.Review.RootGroupKeys.First(), Decision = TransformReviewDecisionKinds.Approved
                });
                FileUtils.WriteFile(fixture.State.TargetCatalogPath, testCase.RequireInput("changed catalog").Text);
                var blocked = false;
                try {
                    await service.RefineReviewAsync(transform.Name, new TransformReviewRefinementRequest {
                        SourceIterationId = page.Review.SourceIterationId.Value, ReviewRevision = page.Review.ReviewRevision,
                        ExpectedDecisionRevision = page.DecisionState.DecisionRevision + 1
                    });
                }
                catch (InvalidOperationException error) when (error.Message.Contains("decisions or feedback")) {
                    blocked = true;
                }
                output.AppendLine($"FeedbackBlockedWithChangedCatalog={blocked}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Runs classification and summary against lightweight scripted reports.
        /// </summary>
        private static async Task<(int Sessions, bool ActiveRecovered, bool SummaryInvalidated, bool PromptInputsSeparated)> RunAuthoredRefinementStagesAsync(
            MarkdownScenarioCase testCase, TransformService service, Transform transform, bool failSummary,
            TransformRunAgentOptions agentOptions = null)
        {
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var startSequence = database.LoadRecentEvents(transform, 1).FirstOrDefault()?.Sequence ?? 0;
            var client = new ScriptedCopilotHost();
            var report = testCase.DeserializeInput<SemanticGroupClassifier.SemanticGroupClassificationReport>("classification report");
            var inputs = TransformSemanticGroupPlanner.Build(transform, database.LoadReviewEditGroups(transform),
                database.LoadReviewCorrelationReport(transform), database.LoadReviewCurrentFileDiffs(transform, true), [], null);
            client.OnNextSend(async tools => {
                var reports = inputs.EditGroups.Select(input => report with { EditGroupId = input.EditGroupId }).ToArray();
                await tools.Single(tool => tool.Name == SemanticGroupClassifier.ReportToolName)
                    .InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> { ["classifications"] = reports }));
            });
            var placements = testCase.DeserializeInput<List<SemanticHierarchyClassifier.SemanticGroupPlacementReport>>("hierarchy report");
            client.OnNextSend(async tools => await tools.Single(tool => tool.Name == SemanticHierarchyClassifier.ReportToolName)
                .InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> { ["placements"] = placements })));
            var claim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Classification, "analysis").Claim;
            var recovery = database.ReconcileAbandonedIteration(transform, DateTime.UtcNow.AddSeconds(31));
            var sink = new TransformEventSink(transform);
            await TransformService.RunSemanticClassificationGenerationAsync(transform, claim, client,
                agentOptions?.Model, agentOptions?.ReasoningEffort, sink, null, default);
            var invalidated = database.LoadReviewSummary(transform) is null;
            if (failSummary) {
                client.OnNextSend(() => throw new IOException(testCase.RequireInput("failure text").Text.Trim()));
            }
            else {
                var summary = testCase.DeserializeInput<Dictionary<string, JsonElement>>("summary report")
                    .ToDictionary(pair => pair.Key, pair => (object)pair.Value, StringComparer.Ordinal);
                client.OnNextSend(async tools => await tools.Single(tool => tool.Name == TransformReviewSummaryAgent.ReportToolName)
                    .InvokeAsync(new AIFunctionArguments(summary)));
            }
            var review = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Review, "analysis").Claim;
            try {
                await service.RunReviewGenerationAsync(transform, review, client,
                    agentOptions?.Model, agentOptions?.ReasoningEffort, sink, null, CancellationToken.None);
            }
            catch (IOException error) when (failSummary) {
                database.FailReviewQueueInfrastructure(transform, review.ItemId, error.Message);
            }
            return (client.SessionRequests.Count, recovery.Recovered, invalidated,
                ReviewPromptsKeepInputsSeparate(database, transform, startSequence));
        }

        /// <summary>
        /// Checks original context and optional refinement instructions in all three sent prompts.
        /// </summary>
        private static bool ReviewPromptsKeepInputsSeparate(
            TransformDatabase database, Transform transform, long startSequence)
        {
            var analysisContext = transform.LoadAnalysisContext();
            var instructions = transform.LoadSemanticReviewContext()?.Instructions;
            var phases = new HashSet<string>(StringComparer.Ordinal);
            foreach (var evt in database.LoadRecentEvents(transform, 1000)) {
                if (evt.Sequence <= startSequence || evt.Kind != TransformEventKinds.AgentPrompt.Sent) continue;
                using var attributes = JsonDocument.Parse(evt.AttributesJson);
                var kind = attributes.RootElement.GetProperty("promptKind").GetString();
                if (kind is not (TransformAgentPromptKinds.SemanticGroupClassifier
                    or TransformAgentPromptKinds.SemanticHierarchyClassifier or TransformAgentPromptKinds.Review)) continue;
                var path = attributes.RootElement.GetProperty("promptContentPath").GetString();
                var prompt = File.ReadAllText(Path.Combine(transform.StateDirectory, path));
                using var payload = JsonDocument.Parse(prompt[prompt.IndexOf('{')..]);
                var hasContext = payload.RootElement.TryGetProperty("additionalContext", out var contextField);
                var hasInstructions = payload.RootElement.TryGetProperty("refinementInstructions", out var instructionsField);
                if (analysisContext is null ? hasContext : !hasContext || contextField.GetString() != analysisContext) return false;
                if (instructions is null ? hasInstructions : !hasInstructions || instructionsField.GetString() != instructions) return false;
                phases.Add(kind);
            }
            return phases.Count == 3;
        }

        /// <summary>
        /// Compares captured facts and target state without transient review data.
        /// </summary>
        private static string ReviewRefinementEvidenceFingerprint(TransformDatabase database, Transform transform)
        {
            var targetIds = transform.Targets.Select(target => target.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return JsonSerializer.Serialize(new {
                Edits = database.LoadTransformEditGroups(transform, targetIds),
                Diffs = database.LoadCurrentFileDiffs(transform, targetIds, true),
                Targets = database.LoadTargetExecutionSnapshots(transform, transform.Targets.Select(target => target.Id))
                    .OrderBy(target => target.TargetId)
            }, Settings.DefaultSerializerOptions);
        }

        /// <summary>
        /// Exercises capacity-triggered hierarchy reduction with fresh validated batch sessions.
        /// </summary>
        private async Task<string> TestSemanticHierarchyReductionAsync(
            MarkdownScenarioCase testCase)
        {
            var summaries = testCase.DeserializeInput<List<SemanticGroupSummary>>(
                "semantic groups");
            var reports = testCase.DeserializeInput<List<List<Dictionary<string, JsonElement>>>>(
                "hierarchy reports");
            var fixture = CreateEngineFixture();
            var client = new ScriptedCopilotHost();
            client.SetModels([
                new ModelDescriptor {
                    Id = "tiny",
                    MaxPromptTokens = testCase.RequireInt32("promptTokenLimit")
                }
            ]);
            foreach (var report in reports) {
                client.OnNextSend(async tools => {
                    var tool = tools.Single(candidate =>
                        string.Equals(
                            candidate.Name,
                            SemanticHierarchyClassifier.ReportToolName,
                            StringComparison.Ordinal));
                    await tool.InvokeAsync(new AIFunctionArguments(
                        new Dictionary<string, object> {
                            ["placements"] = report.Select(row => row.ToDictionary(
                                pair => pair.Key,
                                pair => pair.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                                    ? (object)pair.Value.GetBoolean()
                                    : pair.Value.GetString(),
                                StringComparer.Ordinal)).ToArray()
                        }));
                });
            }
            var result = await TransformSemanticHierarchyClassifierAgent.RunAsync(
                client,
                fixture.Transform,
                summaries,
                existingGroups: [],
                refinementContext: null,
                model: "tiny",
                reasoningEffort: null,
                eventSink: null,
                logger: null,
                cancellationToken: default);
            return $"""
                Sessions={client.SessionRequests.Count}
                Groups={string.Join(",", result.NewGroups.Select(group => $"{group.Id}:{group.Label}"))}
                Placements={string.Join(",", result.Placements.Select(placement => $"{placement.SemanticGroupId}:{placement.ParentId ?? "root"}"))}
                RemainingActions={reports.Count - client.SessionRequests.Count}
                """;
        }

        /// <summary>
        /// Exercises context-aware recursive splitting for oversized semantic group batches.
        /// </summary>
        private async Task<string> TestSemanticGroupOverflowAsync(
            MarkdownScenarioCase testCase)
        {
            var editGroups = testCase.DeserializeInput<List<SemanticGroupContext>>(
                "semantic edit groups");
            var reports = testCase.DeserializeInput<List<List<Dictionary<string, JsonElement>>>>(
                "group reports");
            if (editGroups.Count < 2 || reports.Count != editGroups.Count) {
                throw new InvalidDataException("Semantic overflow fixture requires one report batch per edit group and at least two groups.");
            }
            var fixture = CreateEngineFixture();
            var analysisContext = fixture.Transform.LoadAnalysisContext();
            var existingGroups = new List<SemanticGroup>();
            int singlePromptBytes = 0;
            for (int i = 0; i < editGroups.Count; i++) {
                var prompt = SemanticGroupClassifier.BuildPrompt(
                    [editGroups[i]], existingGroups, additionalContext: analysisContext);
                singlePromptBytes = Math.Max(singlePromptBytes, Encoding.UTF8.GetByteCount(prompt));
                foreach (var report in reports[i]) {
                    existingGroups.Add(new SemanticGroup {
                        Id = $"semantic-group:{StringUtils.ToKebabCase(report["proposedGroupKey"].GetString())}",
                        Label = report["proposedGroupLabel"].GetString(),
                        Description = report["proposedGroupDescription"].GetString()
                    });
                }
            }
            var combinedPrompt = SemanticGroupClassifier.BuildPrompt(
                editGroups, [], additionalContext: analysisContext);
            int combinedPromptBytes = Encoding.UTF8.GetByteCount(combinedPrompt);
            if (singlePromptBytes >= combinedPromptBytes) {
                throw new InvalidDataException("Semantic overflow fixture must fit each split batch below the combined batch size.");
            }
            int promptTokenLimit = singlePromptBytes + (combinedPromptBytes - singlePromptBytes) / 2;
            var client = new ScriptedCopilotHost();
            client.SetModels([
                new ModelDescriptor {
                    Id = "tiny",
                    MaxPromptTokens = promptTokenLimit
                }
            ]);
            foreach (var report in reports) {
                client.OnNextSend(async tools => {
                    var tool = tools.Single(candidate =>
                        string.Equals(
                            candidate.Name,
                            SemanticGroupClassifier.ReportToolName,
                            StringComparison.Ordinal));
                    await tool.InvokeAsync(new AIFunctionArguments(
                        new Dictionary<string, object> {
                            ["classifications"] = report.Select(row => row.ToDictionary(
                                pair => pair.Key,
                                pair => (object)pair.Value.GetString(),
                                StringComparer.Ordinal)).ToArray()
                        }));
                });
            }
            var result = await TransformSemanticGroupClassifierAgent.RunAsync(
                client,
                fixture.Transform,
                editGroups,
                existingGroups: [],
                refinementContext: null,
                model: "tiny",
                reasoningEffort: null,
                eventSink: null,
                logger: null,
                cancellationToken: default);
            return $"""
                Sessions={client.SessionRequests.Count}
                Groups={string.Join(",", result.NewGroups.Select(group => group.Id))}
                Classifications={string.Join(",", result.Classifications.Select(classification => $"{classification.EditGroupId}:{classification.SemanticGroupId}"))}
                """;
        }

        /// <summary>
        /// Exercises target/file-diverse inline representatives and complete omitted context.
        /// </summary>
        private async Task<string> TestSemanticRepresentativeDiversityAsync(
            MarkdownScenarioCase testCase)
        {
            var representatives = testCase.DeserializeInput<List<RepresentativeEdit>>(
                "representative edits");
            var selected = TransformSemanticGroupPlanner.SelectDiverseRepresentatives(
                representatives,
                testCase.RequireInt32("representativeLimit"));
            var context = new SemanticGroupContext {
                EditGroupId = "edit-group",
                InputHash = "input-hash",
                Representatives = selected,
                OmittedRepresentativeCount = representatives.Count - selected.Count,
                CompleteRepresentatives = representatives
            };
            var complete = SemanticGroupClassifier.BuildCompleteContext([context]);
            var fixture = CreateEngineFixture();
            var client = new ScriptedCopilotHost();
            client.OnNextSend(async tools => {
                var tool = tools.Single(candidate =>
                    string.Equals(candidate.Name, SemanticGroupClassifier.ReportToolName, StringComparison.Ordinal));
                await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                    ["classifications"] = new[] {
                        new Dictionary<string, object> {
                            ["editGroupId"] = context.EditGroupId,
                            ["proposedGroupKey"] = "representative-change",
                            ["proposedGroupLabel"] = "Apply the representative change",
                            ["proposedGroupDescription"] = "Apply one mechanically consistent source change.",
                            ["changeLabel"] = "Updated the representative source",
                            ["rationale"] = "The selected contexts show one mechanically consistent change."
                        }
                    }
                }));
            });
            await TransformSemanticGroupClassifierAgent.RunAsync(
                client,
                fixture.Transform,
                [context],
                existingGroups: [],
                refinementContext: null,
                model: "mock",
                reasoningEffort: null,
                eventSink: null,
                logger: null,
                cancellationToken: default);
            return $"""
                Selected={string.Join(",", selected.Select(item => $"{item.ScopeId}:{item.FilePath}"))}
                Omitted={context.OmittedRepresentativeCount}
                CompleteHasLast={complete.Contains(representatives[^1].After, StringComparison.Ordinal)}
                Tools={string.Join(",", client.SessionRequests.Single().AvailableTools)}
                Attachments={client.AttachmentRequests.Single().Count}
                """;
        }

        /// <summary>
        /// Tests review scope revisions ignore display positions and reject order-dependent edit identities.
        /// </summary>
        private static string TestTransformReviewScopeRevisionUsesStableIdentities(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<ScopeRevisionInput>("contract revisions");
            var locationKey = metadata.LocationKey;
            var index = testCase.DeserializeInput<TransformReviewIndex>("contract review index");
            var shifted = index with {
                Locations = new Dictionary<string, TransformReviewLocation>(StringComparer.Ordinal) {
                    [locationKey] = index.Locations[locationKey] with { NewStart = metadata.ShiftedNewStart }
                },
                Regions = new Dictionary<string, TransformReviewRegionFact>(StringComparer.Ordinal) {
                    [metadata.RegionKey] = index.Regions[metadata.RegionKey] with { HunkIndex = metadata.ShiftedHunkIndex }
                }
            };
            var originalRevision = TransformService.CreateReviewScopeRevision(
                index,
                TransformReviewKeys.LocationKind,
                locationKey,
                [locationKey]);
            var shiftedRevision = TransformService.CreateReviewScopeRevision(
                shifted,
                TransformReviewKeys.LocationKind,
                locationKey,
                [locationKey]);
            var ambiguous = shifted with {
                Locations = new Dictionary<string, TransformReviewLocation>(StringComparer.Ordinal) {
                    [locationKey] = shifted.Locations[locationKey] with {
                        EditKey = metadata.AmbiguousEditKey
                    }
                }
            };
            var ambiguousRevision = TransformService.CreateReviewScopeRevision(
                ambiguous,
                TransformReviewKeys.LocationKind,
                locationKey,
                [locationKey]);
            return string.Join("\n", [
                $"PositionIndependent={originalRevision == shiftedRevision}",
                $"AmbiguousPersistable={!string.IsNullOrWhiteSpace(ambiguousRevision)}",
                $"AmbiguousCarryForwardDisabled={!TransformService.IsPortableReviewScopeRevision(ambiguousRevision)}"
            ]);
        }

        /// <summary>
        /// Tests deterministic edit-group ordering, context-budget splitting, and complete location coverage.
        /// </summary>
        private static string TestTransformReviewPlanBatchesEveryLocation(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<ReviewPlanInput>("contract plan");
            var editGroups = testCase.DeserializeInput<TransformReviewEditGroupInput[]>("contract edit groups");
            var plan = TransformReviewPlanBuilder.Build(
                metadata.TargetId,
                editGroups,
                new TransformReviewPlanBudget(metadata.MaxCharacters, metadata.MaxLocations));
            var duplicateError = TestUtils.CaptureExceptionInAction(() =>
                TransformReviewPlanBuilder.Build(
                    metadata.TargetId,
                    testCase.DeserializeInput<TransformReviewEditGroupInput[]>("contract duplicate edit group"),
                    new TransformReviewPlanBudget(metadata.MaxCharacters, metadata.MaxLocations)));
            var results = new StringBuilder();
            results.AppendLine(FormatPlan(plan));
            results.AppendLine($"DuplicateLocation={duplicateError}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests shared issue/pattern evidence is emitted once while pending locations remain explicit.
        /// </summary>
        private static string TestTransformReviewPlanCarriesEvidenceAndPendingAssignments(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<ReviewPlanInput>("contract plan");
            var plan = TransformReviewPlanBuilder.Build(
                metadata.TargetId,
                testCase.DeserializeInput<TransformReviewEditGroupInput[]>("contract edit groups"),
                new TransformReviewPlanBudget(metadata.MaxCharacters, metadata.MaxLocations));
            return FormatPlan(plan);
        }

        /// <summary>
        /// Tests issue rows are assigned once to edit-group batches, including the synthetic unmatched bucket.
        /// </summary>
        private string TestTransformIssueReviewPlanAdapterCoversMatchedAndUnmatchedRows(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<ReviewPlanInput>("contract plan");
            var capture = testCase.DeserializeInput<TransformIssueEvidenceCapture>("evidence capture") with {
                TargetId = target.Id,
                Rows = [.. testCase.DeserializeInput<TransformIssueEvidenceCapture>("evidence capture")
                    .Rows.Select(row => row with { TargetId = target.Id })]
            };
            var editGroups = testCase.DeserializeInput<EditGroup[]>("contract edit groups")
                .Select(group => group with {
                    Edits = [.. group.Edits.Select(edit => edit with { ScopeId = target.Id })]
                }).ToList();
            var authoredCorrelation = testCase.DeserializeInput<TransformCorrelationReport>("evidence correlation");
            var correlation = authoredCorrelation with {
                Edges = [.. authoredCorrelation.Edges.Select(edge => edge with { TargetId = target.Id })]
            };
            var plan = TransformIssueReviewPlanAdapter.Build(
                capture,
                editGroups,
                correlation,
                new TransformReviewPlanBudget(metadata.MaxCharacters, metadata.MaxLocations));
            var results = new StringBuilder();
            results.AppendLine(FormatAdapterPlan(plan, capture));
            var firstBatch = plan.EditGroups.SelectMany(editGroup => editGroup.Batches).First();
            var request = TransformIssueReviewPlanAdapter.CreateRequest(capture, [], firstBatch);
            var prompt = TransformIssueReviewAgent.BuildIssueReviewPrompt(
                target,
                capture,
                request,
                [],
                transform.ContextDirectory,
                reviewBatch: firstBatch);
            results.AppendLine($"PromptHasEditGroupBatch={prompt.Contains("Edit-group-oriented batch context:")}");
            results.AppendLine($"PromptHasDefaultExceptions={prompt.Contains("rowGrounding verdict may override it for an explicit location exception")}");
            results.AppendLine($"PromptEditGroupOccurrences={prompt.Split("Edit group:").Length - 1}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests one claim default can persist explicit fail and unknown row exceptions.
        /// </summary>
        private static string TestTransformIssueReviewClaimDefaultAndLocationExceptions(
            MarkdownScenarioCase testCase)
        {
            var capture = testCase.DeserializeInput<TransformIssueEvidenceCapture>("evidence capture");
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                RawPatch = testCase.RequireInput("diff current").Text
            };
            IReadOnlyList<TransformCurrentFileDiff> diffs = [diff];
            var request = TransformIssueEvidence.CreateReviewRequest(capture, diffs);
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(diffs[0]);
            var claim = testCase.DeserializeInput<TransformIssueReviewClaim>("claims default") with {
                RequestId = request.RequestId,
                CaptureId = request.CaptureId,
                InputHash = request.InputHash,
                GroundingLocations = [.. testCase.DeserializeInput<TransformIssueReviewClaim>("claims default")
                    .GroundingLocations.Select(location => location with { DiffId = diffId })]
            };
            var validated = TransformIssueEvidence.ValidateReviewClaims(capture, request, [claim], diffs);
            var reviewed = TransformIssueEvidence.ApplyReviewClaims(capture, request, validated, diffs);
            var unknownCount = TransformIssueEvidence.CountAcceptedUnknownReviewClaims(capture, request, validated, diffs);
            var results = new StringBuilder();
            results.AppendLine($"Validation={validated.Single().ValidationStatus}, Reason={validated.Single().RejectionReason ?? "none"}, UnknownRows={unknownCount}");
            foreach (var row in reviewed.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"Row={row.Ordinal}, Status={row.Status}, Review={row.ReviewMode}, Reason={row.Reason}, Explanation={row.ReviewExplanation}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests issue edit-group batches resize after rejected claims, context fetches, and low-pressure reviews.
        /// </summary>
        private static string TestTransformIssueReviewEditGroupBudgetAdaptsWithinRun(
            MarkdownScenarioCase testCase)
        {
            var observations = testCase.DeserializeInput<IssueBudgetObservation[]>("contract budget");
            var budget = new TransformIssueReviewBudgetState();
            var results = new StringBuilder();
            foreach (var observation in observations) {
                if (observation.ApplyBeforeSnapshot) {
                    budget.Observe(
                        null,
                        null,
                        observation.UnknownClaimCount,
                        observation.RejectedClaimCount,
                        observation.ContextFetchCount);
                }
                AppendIssueBudget(
                    results,
                    observation.Label,
                    budget,
                    observation.PromptTokenLimit is int promptTokenLimit
                        ? new ContextMetricsSnapshot { PromptTokenLimit = promptTokenLimit }
                        : null);
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests mocked sequential edit-group batches present each row once and close partial output as explicit unknown.
        /// </summary>
        private async Task<string> TestTransformIssueReviewRunsSequentialEditGroupBatchesOnce(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<SequentialReviewInput>("contract review");
            var authoredCapture = testCase.DeserializeInput<TransformIssueEvidenceCapture>("evidence capture");
            var capture = authoredCapture with {
                TargetId = target.Id,
                Rows = [.. authoredCapture.Rows.Select(row => row with { TargetId = target.Id })]
            };
            var plan = TransformReviewPlanBuilder.Build(
                target.Id,
                testCase.DeserializeInput<TransformReviewEditGroupInput[]>("contract edit groups"),
                new TransformReviewPlanBudget(metadata.MaxCharacters, metadata.MaxLocations));
            var client = new ScriptedCopilotHost();
            var results = new StringBuilder();
            var presentedRows = new List<int>();
            foreach (var batch in plan.EditGroups.SelectMany(editGroup => editGroup.Batches)) {
                var request = TransformIssueReviewPlanAdapter.CreateRequest(capture, [], batch);
                var submittedRows = request.RowOrdinals.Take(1).ToArray();
                string toolResponse = null;
                client.OnNextSend(async tools => {
                    var reportTool = tools.Single(tool => tool.Name == TransformReviewTools.ReportIssueReviewEvidenceToolName);
                    toolResponse = await ReportUnknownRowsAsync(
                        reportTool,
                        request,
                        submittedRows,
                        metadata.UnknownExplanation);
                });
                var claims = await TransformIssueReviewAgent.RunIssueReviewAsync(
                    client,
                    target,
                    capture,
                    request,
                    [],
                    reviewBatch: batch);
                presentedRows.AddRange(request.RowOrdinals);
                var coveredRows = claims.SelectMany(claim => claim.RowOrdinals ?? []).OrderBy(row => row).ToList();
                results.AppendLine($"Batch={batch.EditGroupId}:{batch.Index}, Presented={string.Join(",", request.RowOrdinals)}, Submitted={string.Join(",", submittedRows)}, Covered={string.Join(",", coveredRows)}");
                results.AppendLine($"  Tool={toolResponse}");
                results.AppendLine($"  FallbackClaims={claims.Count(claim => claim.ClaimId.EndsWith("_claim_incomplete", StringComparison.Ordinal))}");
                capture = TransformIssueEvidence.ApplyReviewClaims(capture, request, claims, []);
            }
            results.AppendLine($"Sessions={client.SessionRequests.Count}, Presented={string.Join(",", presentedRows)}, Distinct={presentedRows.Distinct().Count()}");
            foreach (var row in capture.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"Row={row.Ordinal}, Status={row.Status}, Review={row.ReviewMode}, Reason={row.Reason}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Creates one single-line edit-group member.
        /// </summary>
        private static EditOccurrence EditMember(
            string filePath,
            string scopeId,
            string editKey,
            int line) =>
            new(editKey, filePath, 1, line, 1, line, 1) {
                ScopeId = scopeId
            };

        /// <summary>
        /// Reports explicit unknown verdicts for selected rows through the real issue-review tool.
        /// </summary>
        private static async Task<string> ReportUnknownRowsAsync(
            AIFunction tool,
            TransformIssueReviewRequest request,
            IReadOnlyList<int> rowOrdinals,
            string explanation)
        {
            var result = await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                ["requestId"] = request.RequestId,
                ["captureId"] = request.CaptureId,
                ["inputHash"] = request.InputHash,
                ["claims"] = new[] {
                    new Dictionary<string, object> {
                        ["verdict"] = TransformReviewVerdicts.Unknown,
                        ["explanation"] = explanation,
                        ["groundingLocations"] = Array.Empty<object>(),
                        ["rowGroundings"] = rowOrdinals.Select(rowOrdinal => new Dictionary<string, object> {
                            ["rowOrdinal"] = rowOrdinal,
                            ["verdict"] = TransformReviewVerdicts.Unknown,
                            ["groundingRefs"] = Array.Empty<string>(),
                            ["primaryGroundingRef"] = null,
                            ["explanation"] = explanation
                        }).ToArray()
                    }
                }
            }));
            return result?.ToString();
        }

        /// <summary>
        /// Formats adapter coverage, batch membership, shared metadata, and request row projections.
        /// </summary>
        private static string FormatAdapterPlan(
            TransformReviewPlan plan,
            TransformIssueEvidenceCapture capture)
        {
            var results = new StringBuilder();
            var locations = plan.EditGroups.SelectMany(editGroup => editGroup.Batches).SelectMany(batch => batch.Locations).ToList();
            results.AppendLine($"PendingRows={capture.Rows.Count(row => row.Status is TransformIssueEvidenceStatuses.Unverified && row.ReviewMode is not TransformReviewModes.Semantic)}");
            results.AppendLine($"PlannedLocations={locations.Count}");
            results.AppendLine($"DistinctSourceRows={locations.Select(location => location.SourceOrdinal).Distinct().Count()}");
            foreach (var editGroup in plan.EditGroups) {
                results.AppendLine($"EditGroup={editGroup.EditGroupId}, Locations={editGroup.LocationCount}, Batches={editGroup.Batches.Count}");
                foreach (var batch in editGroup.Batches) {
                    var request = TransformIssueReviewPlanAdapter.CreateRequest(capture, [], batch);
                    results.AppendLine($"  Batch={batch.Index}, Rows={string.Join(",", request.RowOrdinals)}, SharedPatternOccurrences={batch.Prompt.Split("pattern:remove-paste").Length - 1}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends one deterministic issue edit-group budget snapshot.
        /// </summary>
        private static void AppendIssueBudget(
            StringBuilder results,
            string label,
            TransformIssueReviewBudgetState budget,
            ContextMetricsSnapshot context)
        {
            var planBudget = budget.CreatePlanBudget(context);
            results.AppendLine($"{label}: Characters={planBudget.MaxCharacters}, Locations={planBudget.MaxLocations}");
        }

        /// <summary>
        /// Formats a stable digest summary of a review plan and every serialized batch.
        /// </summary>
        private static string FormatPlan(TransformReviewPlan plan)
        {
            var results = new StringBuilder();
            results.AppendLine($"Target={plan.TargetId}, Locations={plan.LocationCount}, EditGroups={plan.EditGroups.Count}");
            foreach (var editGroup in plan.EditGroups) {
                results.AppendLine($"# {editGroup.EditGroupId}: locations={editGroup.LocationCount}, batches={editGroup.Batches.Count}");
                foreach (var batch in editGroup.Batches) {
                    var sharedOccurrences = batch.Prompt.Split("Edit group:").Length - 1;
                    results.AppendLine(
                        $"  Batch={batch.Index}, chars={batch.EstimatedCharacters}, oversized={batch.Oversized}, " +
                        $"locations={string.Join(",", batch.Locations.Select(location => location.LocationId))}, " +
                        $"sharedOccurrences={sharedOccurrences}");
                    results.AppendLine("  Prompt:");
                    results.AppendLine(string.Join("\n", batch.Prompt.Split('\n').Select(line => $"    {line}")));
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests evidence requirement compilation across expected, forbidden, and semantic patterns.
        /// </summary>
        private static string TestTransformEvidenceRequirementCompilationMatrix(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<AssessmentCompilationInput>("contract compilation");
            var patterns = testCase.DeserializeInput<List<ChangePattern>>("contract patterns");
            var instances = testCase.DeserializeInput<List<ChangePatternInstance>>("pattern instances");
            var requirements = TransformEvidenceAssessmentEngine.CompileRequirements(metadata.AssessmentId, patterns, instances);
            var results = new StringBuilder();
            AppendRequirementSummary(results, requirements);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests deterministic regex evidence states and persisted decision package consumption.
        /// </summary>
        private string TestTransformEvidenceAssessmentDeterministicStatusMatrix(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<AssessmentStatusInput>("contract assessment run");
            var requirements = TransformEvidenceAssessmentEngine.CompileRequirements(
                metadata.EvidenceAssessmentId,
                testCase.DeserializeInput<List<ChangePattern>>("contract patterns"),
                testCase.DeserializeInput<List<ChangePatternInstance>>("pattern instances"));
            var assessment = new TransformEvidenceAssessment {
                EvidenceAssessmentId = metadata.EvidenceAssessmentId,
                RequirementSetId = metadata.RequirementSetId,
                InputHash = metadata.InputHash,
                TransformId = metadata.TransformId,
                TargetId = metadata.TargetId,
                Requirements = requirements
            };
            var request = TransformEvidenceAssessmentEngine.CreateNextPatternReviewRequest(assessment, metadata.ReviewBatchSize);
            var loaded = request is null ? assessment : assessment with { ReviewRequests = [request] };
            var results = new StringBuilder();
            AppendEvidenceAssessmentSummary(results, "EvidenceAssessment", loaded);
            results.AppendLine($"ScheduledReviewRequirements={request?.RequirementIds.Count ?? 0}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that source revision changes invalidate previously materialized pattern instances.
        /// </summary>
        private string TestTransformSourceRevisionInvalidatesPatternInstances(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "assessment-source-revision-invalidation";
            transform.SaveTransformPatterns(testCase.DeserializeInput<List<ChangePattern>>("contract patterns"));
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<SourceRevisionInput>("contract source revision");
            var file = fixture.File(metadata.FilePath);
            FileUtils.WriteFile(file, $"{testCase.RequireInput("source after").Text}\n");
            var materialized = MaterializeCurrentPatternInstances(
                target,
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                testCase.RequireInput("diff current").Text,
                metadata.MaterializedAt.UtcDateTime,
                metadata.MaterializedPassSummary);
            var beforeRevision = LoadTargetExecutionSnapshot(target);
            RecordTargetPass(
                target,
                metadata.InvalidatedAt.UtcDateTime,
                hadChanges: true,
                passSummary: metadata.InvalidatedPassSummary,
                changedFiles: [new FileTransform(file, FileChangeKind.Modified)]);
            var afterRevision = LoadTargetExecutionSnapshot(target);
            var results = new StringBuilder();
            results.AppendLine($"MaterializedInstances={materialized.Count}");
            results.AppendLine($"MaterializedSourceRevision={beforeRevision.State.SourceRevision}");
            foreach (var instance in materialized.OrderBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                results.AppendLine($"{instance.PatternId}: Status={instance.Status}, Reason={instance.Reason}, Occurrences={instance.Occurrences.Count}");
            }
            results.AppendLine($"InvalidatedSourceRevision={afterRevision.State.SourceRevision}");
            results.AppendLine($"CurrentInstances={afterRevision.PatternInstances.Count}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests pattern-review scheduling and mechanical claim validation against canonical current diffs.
        /// </summary>
        private string TestTransformEvidenceAssessmentReviewSchedulingAndClaimValidation(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                TargetId = target.Id,
                RawPatch = testCase.RequireInput("diff current").Text
            };
            var authoredAssessment = testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment");
            var evidenceAssessment = authoredAssessment with {
                TargetId = target.Id,
                ReviewRequests = [.. authoredAssessment.ReviewRequests.Select(request => request with { TargetId = target.Id })]
            };
            var application = testCase.DeserializeInput<ReviewApplicationInput>("contract application");
            var request = evidenceAssessment.ReviewRequests.Single();
            var diffId = TransformEvidenceAssessmentEngine.CreatePatternReviewDiffId(diff);
            var rawClaims = testCase.DeserializeInput<TransformPatternReviewClaim[]>("claims review")
                .Select(claim => claim with {
                    RequestId = request.RequestId,
                    EvidenceSpans = [.. claim.EvidenceSpans.Select(span =>
                        span with { DiffId = ResolveAuthoredDiffId(span.DiffId, diffId) })],
                    Observations = [.. claim.Observations.Select(observation => observation with {
                        EvidenceSpan = observation.EvidenceSpan with {
                            DiffId = ResolveAuthoredDiffId(observation.EvidenceSpan.DiffId, diffId)
                        }
                    })]
                }).ToArray();
            var claims = TransformEvidenceAssessmentEngine.ValidateReviewClaims(
                evidenceAssessment,
                request,
                rawClaims.Select(claim => claim with {
                    EvidenceAssessmentId = evidenceAssessment.EvidenceAssessmentId,
                    InputHash = evidenceAssessment.InputHash
                }),
                [diff]);
            var repairExhaustedClaims = TransformEvidenceAssessmentEngine.LeaveRetryableReviewFailuresUnverified(claims);
            var reviewed = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                evidenceAssessment,
                request,
                claims,
                [diff],
                target,
                new TransformEventSink(transform),
                queueItemId: application.QueueItemId,
                queueAttempt: application.QueueAttempt,
                pass: application.Pass);
            var persisted = reviewed;
            TransformDatabase.Open(transform.DatabaseFilePath).RecordEvidenceAssessment(transform, persisted);
            var loaded = TransformDatabase.Open(transform.DatabaseFilePath).LoadLatestEvidenceAssessment(transform, target.Id);
            var results = new StringBuilder();
            AppendEvidenceAssessmentSummary(results, "ReviewEvidenceAssessment", loaded);
            results.AppendLine("Claims:");
            foreach (var claim in loaded.ReviewClaims.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                var anchors = string.Join(",", (claim.EvidenceSpans ?? [])
                    .SelectMany(span => span.Anchors ?? [])
                    .OrderBy(anchor => anchor, StringComparer.OrdinalIgnoreCase));
                var scope = string.Join(",", (claim.RequirementIds ?? [])
                    .Select(NormalizeAssessmentId)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
                var observations = string.Join(";", (claim.Observations ?? [])
                    .OrderBy(observation => observation.ObservationId, StringComparer.OrdinalIgnoreCase)
                    .Select(observation => $"{NormalizeAssessmentId(observation.RequirementId)}:{observation.Basis}:{NormalizeReviewClaimFileForDigest(observation.FilePath)}:{observation.StartLineNumber?.ToString(CultureInfo.InvariantCulture) ?? "none"}:{NormalizeReviewQuoteForDigest(observation.Quote)}"));
                var firstSpan = claim.EvidenceSpans is { Count: > 0 } ? claim.EvidenceSpans[0] : null;
                results.AppendLine($"  {claim.ClaimId}: Status={claim.Status}, Validation={claim.ValidationStatus}, Reason={claim.RejectionReason ?? "none"}, Scope={scope}, DiffId={NormalizeDiffIdForDigest(firstSpan?.DiffId)}, Anchors={anchors}, File={NormalizeReviewClaimFileForDigest(claim.FilePath)}, Side={claim.DiffSide}, Quote={NormalizeReviewQuoteForDigest(claim.Quote)}, Spans={(claim.EvidenceSpans?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}, Observations={observations}");
            }
            AppendEvidenceAssessmentEventSummary(results, transform);
            results.AppendLine("AfterRepairBudget:");
            foreach (var claim in repairExhaustedClaims
                         .Where(claim => claim.ClaimId.StartsWith("bad-", StringComparison.Ordinal))
                         .OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {claim.ClaimId}: Status={claim.Status}, Validation={claim.ValidationStatus ?? "none"}, Reason={claim.RejectionReason ?? "none"}, Spans={(claim.EvidenceSpans?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests normalized pattern-review observation and reviewed-scope persistence.
        /// </summary>
        private string TestTransformPatternReviewNormalizedPersistence(
            MarkdownScenarioCase testCase)
        {
            var evidenceReviewFixture = CreateEvidenceReviewFixture();
            var transform = evidenceReviewFixture.Transform;
            var settings = evidenceReviewFixture.Settings;
            var file1 = evidenceReviewFixture.File("file1.cs");
            transform.Name = "pattern-review-normalized-persistence";
            var patterns = testCase.DeserializeInput<List<ChangePattern>>("contract patterns");
            transform.SaveTransformPatterns(patterns);
            var target = transform.GetFirstTarget();
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                TargetId = target.Id,
                RawPatch = testCase.RequireInput("diff current").Text
            };
            var metadata = testCase.DeserializeInput<NormalizedPersistenceInput>("contract persistence");
            RecordTargetPass(
                target,
                metadata.RecordedAt.UtcDateTime,
                hadChanges: true,
                passSummary: metadata.PassSummary,
                changedFiles: [new FileTransform(file1, FileChangeKind.Modified)]);
            var authoredAssessment = testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment");
            var assessment = authoredAssessment with {
                TransformId = transform.Id,
                TargetId = target.Id,
                Requirements = TransformEvidenceAssessmentEngine.CompileRequirements(
                    authoredAssessment.EvidenceAssessmentId,
                    patterns,
                    testCase.DeserializeInput<List<ChangePatternInstance>>("pattern instances"))
            };
            var request = TransformEvidenceAssessmentEngine.CreateNextPatternReviewRequest(assessment, 80);
            assessment = assessment with { ReviewRequests = [request] };
            var targetRequirement = assessment.Requirements.Single(requirement => requirement.PatternId == "deterministic-new-method" && requirement.FormRole == ChangePattern.FormRoleTarget);
            var forbiddenRequirement = assessment.Requirements.Single(requirement => requirement.PatternId == "deterministic-forbidden" && requirement.FormRole == ChangePattern.FormRoleForbidden);
            var diffId = TransformEvidenceAssessmentEngine.CreatePatternReviewDiffId(diff);
            var claims = testCase.DeserializeInput<TransformPatternReviewClaim[]>("claims review")
                .Select(claim => claim with {
                    RequestId = request.RequestId,
                    EvidenceAssessmentId = assessment.EvidenceAssessmentId,
                    InputHash = assessment.InputHash,
                    RequirementIds = [.. claim.RequirementIds.Select(id => id switch {
                        "$target" => targetRequirement.RequirementId,
                        "$forbidden" => forbiddenRequirement.RequirementId,
                        _ => id
                    })],
                    Observations = [.. claim.Observations.Select(observation => observation with {
                        RequirementId = observation.RequirementId == "$target"
                            ? targetRequirement.RequirementId
                            : observation.RequirementId,
                        EvidenceSpan = observation.EvidenceSpan with { DiffId = diffId }
                    })]
                }).ToList();
            var reviewed = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                assessment,
                request,
                claims,
                [diff],
                target,
                pass: 1);
            TransformDatabase.Open(transform.DatabaseFilePath).RecordEvidenceAssessment(transform, reviewed);
            var loaded = TransformDatabase.Open(transform.DatabaseFilePath).LoadLatestEvidenceAssessment(transform, target.Id);
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            var results = new StringBuilder();
            results.AppendLine("# Normalized pattern review persistence");
            results.AppendLine($"ObservationRows={QueryCount(connection, "pattern_review_observations")}");
            results.AppendLine($"ObservationAnchorRows={QueryCount(connection, "pattern_review_observation_anchors")}");
            results.AppendLine($"ScopeRows={QueryCount(connection, "pattern_review_scopes")}");
            results.AppendLine($"ScopeItemRows={QueryCount(connection, "pattern_review_scope_items")}");
            foreach (var claim in loaded.ReviewClaims.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                var observations = string.Join(";", (claim.Observations ?? [])
                    .Select(observation => $"{NormalizeAssessmentId(observation.RequirementId)}:{observation.Basis}:{NormalizeReviewClaimFileForDigest(observation.FilePath)}:{observation.StartLineNumber}:{NormalizeReviewQuoteForDigest(observation.Quote)}"));
                var scope = claim.ReviewedScope is null
                    ? "none"
                    : $"{claim.ReviewedScope.Complete}:{string.Join("+", claim.ReviewedScope.Files)}:{string.Join("+", claim.ReviewedScope.Searches)}";
                results.AppendLine($"Claim={claim.ClaimId}, Status={claim.Status}, Observations={observations}, Scope={scope}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests reviewed-scope validation for absence claims without concrete locations.
        /// </summary>
        private static string TestTransformPatternReviewReviewedScopeValidation(
            MarkdownScenarioCase testCase)
        {
            var assessment = testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment");
            var request = assessment.ReviewRequests.Single();
            var authoredClaims = testCase.DeserializeInput<TransformPatternReviewClaim[]>("claims scope");
            var claims = TransformEvidenceAssessmentEngine.ValidateReviewClaims(
                assessment,
                request,
                authoredClaims.Select(claim => claim with {
                    RequestId = request.RequestId,
                    EvidenceAssessmentId = request.EvidenceAssessmentId,
                    InputHash = request.InputHash,
                    RequirementIds = request.RequirementIds
                }),
                []);
            var results = new StringBuilder();
            results.AppendLine("# Reviewed scope validation");
            foreach (var claim in claims.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"{claim.ClaimId}: Validation={claim.ValidationStatus}, Reason={claim.RejectionReason ?? "none"}, ScopeComplete={claim.ReviewedScope?.Complete.ToString() ?? "none"}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests adaptive pattern-review request batching reuses the shared review budget state.
        /// </summary>
        private static string TestTransformPatternReviewAdaptiveBatching(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<AdaptiveBatchingInput>("contract batching");
            var assessment = new TransformEvidenceAssessment {
                EvidenceAssessmentId = metadata.EvidenceAssessmentId,
                InputHash = metadata.InputHash,
                TargetId = metadata.TargetId,
                Requirements = [.. Enumerable.Range(metadata.FirstOrdinal, metadata.RequirementCount).Select(index => new TransformEvidenceRequirement {
                    RequirementId = $"{metadata.RequirementIdPrefix}{index:000}",
                    PatternInstanceId = $"{metadata.PatternInstanceIdPrefix}{index:000}",
                    PatternId = $"{metadata.PatternIdPrefix}{index:000}",
                    PatternRole = ChangePattern.RoleExpectedPattern,
                    Form = ChangePatternRules.EnsureFormName,
                    FormRole = ChangePattern.FormRoleTarget,
                    Capability = "semantic",
                    Status = TransformEvidenceStates.Unverified,
                    Reason = ChangePatternInstanceReasons.FactUnavailable,
                    Basis = TransformEvidenceBasis.ReviewUnverified
                })]
            };
            var budget = new TransformReviewBatchBudgetState(
                metadata.InitialBudget,
                metadata.MinimumBudget,
                metadata.MaximumBudget,
                metadata.BudgetStep);
            var observations = testCase.DeserializeInput<PatternBudgetObservation[]>("contract observations");
            var results = new StringBuilder();
            results.AppendLine("# Adaptive pattern review batching");
            foreach (var observation in observations) {
                if (observation.ApplyBeforeRequest) {
                    budget.Observe(
                        afterReview: null,
                        unknownClaimCount: observation.UnknownClaimCount,
                        hasAdditionalContext: observation.HasAdditionalContext);
                }
                assessment = AppendNextPatternReviewRequest(
                    results,
                    assessment,
                    budget,
                    observation.Label);
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests shared review diff-anchor validation and resolution.
        /// </summary>
        private static string TestTransformReviewDiffAnchorResolverShared(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<DiffAnchorInput>("contract anchors");
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                RawPatch = testCase.RequireInput("diff current").Text
            };
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff);
            var diffMap = new Dictionary<string, TransformCurrentFileDiff>(StringComparer.OrdinalIgnoreCase) {
                [diffId] = diff
            };
            var patternLocation = TransformEvidenceAssessmentEngine.ResolveReviewDiffLocation(diffId, metadata.ValidAnchors, diffMap);
            var issueLocation = TransformEvidenceAssessmentEngine.ResolveReviewDiffLocation(diffId, metadata.ValidAnchors, diffMap, stripPatchMarkers: true);
            var results = new StringBuilder();
            results.AppendLine("# Shared review diff anchor resolver");
            results.AppendLine($"Valid={TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(diffId, metadata.ValidAnchors, diffMap) ?? "none"}");
            results.AppendLine($"MissingDiff={TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(null, metadata.SingleAnchor, diffMap)}");
            results.AppendLine($"UnknownDiff={TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(metadata.UnknownDiffId, metadata.SingleAnchor, diffMap)}");
            results.AppendLine($"MissingAnchor={TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(diffId, [], diffMap)}");
            results.AppendLine($"UnknownAnchor={TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(diffId, metadata.UnknownAnchors, diffMap)}");
            results.AppendLine($"PatternQuote={NormalizeReviewQuoteForDigest(patternLocation.Quote)}");
            results.AppendLine($"IssueQuote={NormalizeReviewQuoteForDigest(issueLocation.Quote)}");
            results.AppendLine($"Side={patternLocation.DiffSide}, Start={patternLocation.StartLine}, End={patternLocation.EndLine}, Hash={patternLocation.DiffDigest}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests partial pattern-review claims keep the request scheduled until every requirement is covered.
        /// </summary>
        private string TestTransformPatternReviewRequestStaysScheduledForPartialClaims(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "pattern-review-partial-request";
            var target = transform.GetFirstTarget();
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                TargetId = target.Id,
                RawPatch = testCase.RequireInput("diff current").Text
            };
            var diffId = TransformEvidenceAssessmentEngine.CreatePatternReviewDiffId(diff);
            var assessment = testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment") with {
                TargetId = target.Id,
                ReviewRequests = [.. testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment")
                    .ReviewRequests.Select(request => request with { TargetId = target.Id })]
            };
            var request = assessment.ReviewRequests.Single();
            var authoredClaims = testCase.DeserializeInput<TransformPatternReviewClaim[]>("claims review")
                .Select(claim => claim with {
                    RequestId = request.RequestId,
                    EvidenceAssessmentId = assessment.EvidenceAssessmentId,
                    InputHash = assessment.InputHash,
                    EvidenceSpans = [.. claim.EvidenceSpans.Select(span => span with { DiffId = diffId })]
                }).ToList();
            var afterPartial = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                assessment,
                request,
                [authoredClaims[0]],
                [diff]);
            var afterComplete = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                afterPartial,
                request,
                [authoredClaims[1]],
                [diff]);
            var afterExplicit = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                assessment,
                request,
                [authoredClaims[2]],
                [diff]);
            TransformDatabase.Open(transform.DatabaseFilePath).RecordEvidenceAssessment(transform, afterExplicit);
            var results = new StringBuilder();
            results.AppendLine($"AfterPartialRequestStatus={afterPartial.ReviewRequests.Single().Status}");
            results.AppendLine($"AfterPartialClaims={afterPartial.ReviewClaims.Count}");
            foreach (var requirement in afterPartial.Requirements.OrderBy(requirement => requirement.RequirementId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  partial:{requirement.RequirementId}:{requirement.Status}:{requirement.Basis}");
            }
            results.AppendLine($"AfterCompleteRequestStatus={afterComplete.ReviewRequests.Single().Status}");
            results.AppendLine($"AfterCompleteClaims={afterComplete.ReviewClaims.Count}");
            foreach (var requirement in afterComplete.Requirements.OrderBy(requirement => requirement.RequirementId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  complete:{requirement.RequirementId}:{requirement.Status}:{requirement.Basis}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests semantic issue review grounding and rejected retryable claims.
        /// </summary>
        private string TestTransformIssueReviewGroundingAndRetryableRejections(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var file1 = fixture.File("file1.cs");
            transform.Name = "issue-semantic-validation";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<IssueGroundingInput>("contract review");
            var issueCapture = BindIssueCaptureTarget(
                testCase.DeserializeInput<TransformIssueCapture>("issues input"),
                target.Id);
            var fileEvidence = BindFileEvidenceTarget(
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                target.Id,
                testCase.RequireInput("diff current").Text);
            IReadOnlyList<TransformIssueEvidenceChange> changes = TransformIssueEvidence.CreateChanges(fileEvidence);
            var capture = TransformIssueEvidence.CreateCapture(target, 1, [issueCapture], fileEvidence.CaptureId, 1, changes) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs = [
                testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    RawPatch = fileEvidence.Changes[0].Diff,
                    HunksJson = fileEvidence.Changes[0].HunksJson
                }
            ];
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(currentDiffs[0]);
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var rejected = new List<TransformIssueReviewClaim>();
            var authoredClaims = testCase.DeserializeInput<TransformIssueReviewClaim[]>("claims review");
            IReadOnlyList<TransformIssueReviewClaim> unknownClaims =
                [BindIssueReviewClaim(authoredClaims[0], request, diffId)];
            IReadOnlyList<TransformIssueReviewClaim> rejectedClaims =
                [BindIssueReviewClaim(authoredClaims[1], request, diffId)];
            var afterUnknown = TransformIssueEvidence.ApplyReviewClaims(
                capture,
                request,
                unknownClaims,
                currentDiffs,
                rejected.Add);
            var afterRejected = TransformIssueEvidence.ApplyReviewClaims(
                capture,
                request,
                rejectedClaims,
                currentDiffs,
                rejected.Add);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordIssueEvidenceCapture(transform, capture);
            var noOpAttempt = new TransformIssueReviewAttempt {
                RequestId = request.RequestId,
                TargetId = request.TargetId,
                CaptureId = request.CaptureId,
                InputHash = request.InputHash,
                RowOrdinalsHash = request.RowOrdinalsHash,
                RowOrdinals = request.RowOrdinals,
                Pass = 1,
                AppliedClaimCount = 0,
                RejectedClaimCount = rejected.Count,
                UnknownClaimCount = TransformIssueEvidence.CountAcceptedUnknownReviewClaims(capture, request, unknownClaims, currentDiffs),
                CompletedAt = metadata.NoOpCompletedAt.UtcDateTime
            };
            database.RecordIssueReviewAttempt(transform, noOpAttempt);
            var sameInputSuppressed = database.HasNoOpIssueReviewAttempt(transform, request);
            IReadOnlyList<TransformCurrentFileDiff> changedDiffs = [
                currentDiffs[0] with {
                    DiffDigest = metadata.ChangedDiffDigest
                }
            ];
            var changedDiffRequest = TransformIssueEvidence.CreateReviewRequest(capture, changedDiffs);
            var changedDiffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(changedDiffs[0]);
            var changedDiffSuppressed = database.HasNoOpIssueReviewAttempt(transform, changedDiffRequest);
            var expandedCapture = capture with {
                Rows = [.. capture.Rows, capture.Rows[0] with {
                    Ordinal = 2,
                    IssueId = metadata.ExpandedIssueId,
                    Fingerprint = metadata.ExpandedFingerprint,
                    Message = metadata.ExpandedMessage
                }]
            };
            var expandedRequest = TransformIssueEvidence.CreateReviewRequest(expandedCapture, currentDiffs);
            var expandedRowsSuppressed = database.HasNoOpIssueReviewAttempt(transform, expandedRequest);
            var afterAccepted = TransformIssueEvidence.ApplyReviewClaims(
                afterRejected,
                changedDiffRequest,
                [BindIssueReviewClaim(authoredClaims[2], changedDiffRequest, changedDiffId)],
                changedDiffs,
                rejected.Add);
            var appliedAttempt = new TransformIssueReviewAttempt {
                RequestId = changedDiffRequest.RequestId,
                TargetId = changedDiffRequest.TargetId,
                CaptureId = changedDiffRequest.CaptureId,
                InputHash = changedDiffRequest.InputHash,
                RowOrdinalsHash = changedDiffRequest.RowOrdinalsHash,
                RowOrdinals = changedDiffRequest.RowOrdinals,
                Pass = 2,
                AppliedClaimCount = 1,
                RejectedClaimCount = 0,
                UnknownClaimCount = 0,
                CompletedAt = metadata.AppliedCompletedAt.UtcDateTime
            };
            database.RecordIssueReviewAttempt(transform, appliedAttempt);
            var changedDiffSuppressedAfterApplied = database.HasNoOpIssueReviewAttempt(transform, changedDiffRequest);
            var rowBefore = capture.Rows.Single();
            var rowUnknown = afterUnknown.Rows.Single();
            var rowRejected = afterRejected.Rows.Single();
            var rowAccepted = afterAccepted.Rows.Single();
            var results = new StringBuilder();
            results.AppendLine($"Request: Rows={string.Join(",", request.RowOrdinals)}, RowHashLength={request.RowOrdinalsHash?.Length ?? 0}, InputHashLength={request.InputHash?.Length ?? 0}");
            results.AppendLine("Attempts:");
            results.AppendLine($"  no-op: Applied={noOpAttempt.AppliedClaimCount}, Rejected={noOpAttempt.RejectedClaimCount}, Unknown={noOpAttempt.UnknownClaimCount}, Suppressed={sameInputSuppressed}");
            results.AppendLine($"  changed-diff: Rows={string.Join(",", changedDiffRequest.RowOrdinals)}, SameInputHash={string.Equals(changedDiffRequest.InputHash, request.InputHash, StringComparison.OrdinalIgnoreCase)}, Suppressed={changedDiffSuppressed}");
            results.AppendLine($"  changed-diff-pass: Applied={appliedAttempt.AppliedClaimCount}, SuppressedAfterApplied={changedDiffSuppressedAfterApplied}");
            results.AppendLine($"  expanded-rows: Rows={string.Join(",", expandedRequest.RowOrdinals)}, SameRowHash={string.Equals(expandedRequest.RowOrdinalsHash, request.RowOrdinalsHash, StringComparison.OrdinalIgnoreCase)}, Suppressed={expandedRowsSuppressed}");
            results.AppendLine("Rows:");
            results.AppendLine($"  before: Status={rowBefore.Status}, Review={rowBefore.ReviewMode}, Reason={rowBefore.Reason}, Evidence={rowBefore.EvidenceFilePath ?? "none"}");
            results.AppendLine($"  unknown: Status={rowUnknown.Status}, Review={rowUnknown.ReviewMode}, Reason={rowUnknown.Reason}, Evidence={rowUnknown.EvidenceFilePath ?? "none"}");
            results.AppendLine($"  rejected: Status={rowRejected.Status}, Review={rowRejected.ReviewMode}, Reason={rowRejected.Reason}, Evidence={rowRejected.EvidenceFilePath ?? "none"}");
            results.AppendLine($"  accepted: Status={rowAccepted.Status}, Review={rowAccepted.ReviewMode}, Reason={rowAccepted.Reason}, Evidence={rowAccepted.EvidenceFilePath}:{rowAccepted.EvidenceStartLine}, Quote={NormalizeReviewQuoteForDigest(rowAccepted.EvidenceQuote)}, Explanation={rowAccepted.ReviewExplanation}");
            results.AppendLine("Rejected:");
            foreach (var claim in rejected.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {claim.ClaimId}: Validation={claim.ValidationStatus}, Reason={claim.RejectionReason}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests issue review with grouped rows and non-contiguous evidence locations.
        /// </summary>
        private string TestTransformIssueReviewGroupedMultiLocationClaims(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "issue-review-grouped";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<IssueEvidenceInput>("contract review");
            var issueCapture = BindIssueCaptureTarget(
                testCase.DeserializeInput<TransformIssueCapture>("issues input"),
                target.Id);
            var fileEvidence = BindFileEvidenceTarget(
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                target.Id,
                testCase.RequireInput("diff current").Text);
            IReadOnlyList<TransformIssueEvidenceChange> changes = TransformIssueEvidence.CreateChanges(fileEvidence);
            var capture = TransformIssueEvidence.CreateCapture(target, 1, [issueCapture], fileEvidence.CaptureId, 1, changes) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs = [
                testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    RawPatch = fileEvidence.Changes[0].Diff,
                    HunksJson = fileEvidence.Changes[0].HunksJson
                }
            ];
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(currentDiffs[0]);
            var rejected = new List<TransformIssueReviewClaim>();
            var authoredClaims = testCase.DeserializeInput<TransformIssueReviewClaim[]>("claims review");
            var badClaim = BindIssueReviewClaim(authoredClaims[0], request, diffId);
            var afterRejected = TransformIssueEvidence.ApplyReviewClaims(
                capture,
                request,
                [badClaim],
                currentDiffs,
                rejected.Add);
            var goodClaim = BindIssueReviewClaim(authoredClaims[1], request, diffId);
            var afterAccepted = TransformIssueEvidence.ApplyReviewClaims(
                afterRejected,
                request,
                [goodClaim],
                currentDiffs,
                rejected.Add);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordIssueEvidenceCapture(transform, capture);
            var validatedClaims = TransformIssueEvidence.ValidateReviewClaims(capture, request, [goodClaim, .. rejected], currentDiffs);
            database.RecordIssueReviewAttempt(
                transform,
                new TransformIssueReviewAttempt {
                    RequestId = request.RequestId,
                    TargetId = request.TargetId,
                    CaptureId = request.CaptureId,
                    InputHash = request.InputHash,
                    RowOrdinalsHash = request.RowOrdinalsHash,
                    RowOrdinals = request.RowOrdinals,
                    Pass = 1,
                    AppliedClaimCount = request.RowOrdinals.Count,
                    RejectedClaimCount = rejected.Count,
                    UnknownClaimCount = 0,
                    Groups = request.Groups,
                    Claims = validatedClaims,
                    CompletedAt = metadata.CompletedAt?.UtcDateTime
                        ?? throw new InvalidDataException(
                            "Grouped issue review requires an authored completion time.")
                });
            var results = new StringBuilder();
            results.AppendLine($"Request: Rows={string.Join(",", request.RowOrdinals)}, Groups={request.Groups.Count}, GroupRows={string.Join(",", request.Groups.Single().RowOrdinals)}");
            results.AppendLine("InitialRows:");
            foreach (var row in capture.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"  {row.Ordinal}: Status={row.Status}, Reason={row.Reason}");
            }
            results.AppendLine("Rejected:");
            foreach (var claim in rejected.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {claim.ClaimId}: Validation={claim.ValidationStatus}, Reason={claim.RejectionReason}");
            }
            results.AppendLine("AcceptedRows:");
            foreach (var row in afterAccepted.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"  {row.Ordinal}: Status={row.Status}, Review={row.ReviewMode}, Reason={row.Reason}, Evidence={row.EvidenceFilePath}:{row.EvidenceStartLine}, Quote={NormalizeReviewQuoteForDigest(row.EvidenceQuote)}");
            }
            AppendIssueReviewClaimLedger(results, transform.DatabaseFilePath);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests issue review row groundings map each row to its own primary evidence location.
        /// </summary>
        private string TestTransformIssueReviewRowScopedGroundingBindings(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "issue-review-row-groundings";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<RowGroundingInput>("contract review");
            var issueCapture = BindIssueCaptureTarget(
                testCase.DeserializeInput<TransformIssueCapture>("issues input"),
                target.Id);
            var fileEvidence = BindFileEvidenceTarget(
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                target.Id,
                testCase.RequireInput("diff current").Text.Replace("<BLANK-CONTEXT>", " ", StringComparison.Ordinal));
            var capture = TransformIssueEvidence.CreateCapture(
                target,
                1,
                [issueCapture],
                fileEvidence.CaptureId,
                1,
                TransformIssueEvidence.CreateChanges(fileEvidence)) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs = [
                testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    FilePath = Path.Combine(target.WorkspaceDirectory, fileEvidence.Changes[0].Path),
                    RawPatch = fileEvidence.Changes[0].Diff,
                    HunksJson = fileEvidence.Changes[0].HunksJson
                }
            ];
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(currentDiffs[0]);
            var rejected = new List<TransformIssueReviewClaim>();
            var authoredClaims = testCase.DeserializeInput<TransformIssueReviewClaim[]>("claims review");
            var badClaim = BindIssueReviewClaim(authoredClaims[0], request, diffId);
            var goodClaim = BindIssueReviewClaim(authoredClaims[1], request, diffId);
            var afterRejected = TransformIssueEvidence.ApplyReviewClaims(capture, request, [badClaim], currentDiffs, rejected.Add);
            var afterAccepted = TransformIssueEvidence.ApplyReviewClaims(afterRejected, request, [goodClaim], currentDiffs, rejected.Add);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordIssueEvidenceCapture(transform, capture);
            var validatedClaims = TransformIssueEvidence.ValidateReviewClaims(capture, request, [goodClaim, .. rejected], currentDiffs);
            database.RecordIssueReviewAttempt(
                transform,
                new TransformIssueReviewAttempt {
                    RequestId = request.RequestId,
                    TargetId = request.TargetId,
                    CaptureId = request.CaptureId,
                    InputHash = request.InputHash,
                    RowOrdinalsHash = request.RowOrdinalsHash,
                    RowOrdinals = request.RowOrdinals,
                    Pass = 1,
                    AppliedClaimCount = request.RowOrdinals.Count,
                    RejectedClaimCount = rejected.Count,
                    UnknownClaimCount = 0,
                    Groups = request.Groups,
                    Claims = validatedClaims,
                    CompletedAt = metadata.CompletedAt.UtcDateTime
                });
            var results = new StringBuilder();
            results.AppendLine($"Request: Rows={string.Join(",", request.RowOrdinals)}, DiffId={diffId}");
            results.AppendLine("Rejected:");
            foreach (var claim in rejected.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  {claim.ClaimId}: Validation={claim.ValidationStatus}, Reason={claim.RejectionReason}");
            }
            results.AppendLine("AcceptedRows:");
            foreach (var row in afterAccepted.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"  {row.Ordinal}: Status={row.Status}, Evidence={row.EvidenceFilePath}:{row.EvidenceStartLine}-{row.EvidenceEndLine}, Quote={NormalizeReviewQuoteForDigest(row.EvidenceQuote)}, Explanation={row.ReviewExplanation}");
            }
            AppendIssueReviewClaimLedger(results, transform.DatabaseFilePath);
            var fixtureRoot = PathUtils.NormalizePathToUnixStyle(
                fixture.RootDirectory).TrimEnd('/');
            var normalizedResults = PathUtils.NormalizePathToUnixStyle(
                    results.ToString())
                .Replace($"{fixtureRoot}/", string.Empty, StringComparison.Ordinal)
                .Replace(diffId, "diff:absolute-parser", StringComparison.Ordinal)
                .TrimEnd();
            return normalizedResults;
        }

        /// <summary>
        /// Tests issue-review row groundings can cite host-owned grounding candidates instead of raw diff anchors.
        /// </summary>
        private async Task<string> TestTransformIssueReviewGroundingCandidateReferences(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "issue-review-grounding-candidates";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<IssueEvidenceInput>("contract review");
            var issueCapture = BindIssueCaptureTarget(
                testCase.DeserializeInput<TransformIssueCapture>("issues input"),
                target.Id);
            var fileEvidence = BindFileEvidenceTarget(
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                target.Id,
                testCase.RequireInput("diff current").Text);
            var capture = TransformIssueEvidence.CreateCapture(
                target,
                1,
                [issueCapture],
                fileEvidence.CaptureId,
                1,
                TransformIssueEvidence.CreateChanges(fileEvidence)) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs = [
                testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    FilePath = Path.Combine(target.WorkspaceDirectory, fileEvidence.Changes[0].Path),
                    RawPatch = fileEvidence.Changes[0].Diff,
                    HunksJson = fileEvidence.Changes[0].HunksJson
                }
            ];
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var candidate = request.GroundingCandidates.Single();
            var authoredToolClaims = testCase.DeserializeInput<IssueReviewToolClaimInput[]>("response tool claims")
                .Select(claim => claim with {
                    GroundingRefs = [.. (claim.GroundingRefs ?? []).Select(reference =>
                        reference == "$candidate" ? candidate.GroundingCandidateId : reference)]
                }).ToArray();
            var recorded = new List<TransformIssueReviewClaim>();
            var tool = TransformReviewTools.GetReportIssueReviewEvidenceTool(request, capture, currentDiffs, claims => recorded.AddRange(claims));
            var response = await InvokeIssueReviewToolAsync(
                tool,
                request,
                authoredToolClaims);
            var reviewed = TransformIssueEvidence.ApplyReviewClaims(capture, request, recorded, currentDiffs);
            var results = new StringBuilder();
            results.AppendLine($"ToolResponse={response}");
            results.AppendLine($"CandidateCount={request.GroundingCandidates.Count}");
            foreach (var groundingCandidate in request.GroundingCandidates) {
                results.AppendLine($"Candidate={NormalizeGroundingCandidateId(groundingCandidate.GroundingCandidateId)}, Row={groundingCandidate.RowOrdinal}, Relation={groundingCandidate.Relation}, File={NormalizeReviewClaimFileForDigest(groundingCandidate.Location.FilePath)}, Lines={groundingCandidate.Location.StartLine}-{groundingCandidate.Location.EndLine}, Side={groundingCandidate.Location.DiffSide}");
            }
            foreach (var claim in recorded) {
                results.AppendLine($"Claim={NormalizeIssueReviewClaimId(claim.ClaimId)}, Verdict={claim.Verdict}, Validation={claim.ValidationStatus}, Groundings={string.Join(",", claim.GroundingLocations.Select(location => NormalizeGroundingCandidateId(location.GroundingLocationId)))}, Rows={string.Join(",", claim.RowOrdinals)}");
            }
            foreach (var row in reviewed.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"Row={row.Ordinal}, Status={row.Status}, Certainty={row.Certainty}, Reason={row.Reason}, Evidence={NormalizeReviewClaimFileForDigest(row.EvidenceFilePath)}:{row.EvidenceStartLine}-{row.EvidenceEndLine}, Groundings={string.Join(",", row.GroundingLocations.Select(location => NormalizeGroundingCandidateId(location.GroundingLocationId)))}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests bounded issue-review requests and lazy changed-file/diff tooling.
        /// </summary>
        private async Task<string> TestTransformIssueReviewBatchAndLazyDiffTools(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = "issue-review-lazy-tools";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<LazyReviewInput>("contract review");
            var issues = Enumerable.Range(metadata.FirstIssueOrdinal, metadata.IssueCount)
                .Select(index => new TransformTargetIssue {
                    RowOrdinal = index,
                    TargetId = target.Id,
                    IssueId = $"{metadata.IssueIdPrefix}{index.ToString(CultureInfo.InvariantCulture)}",
                    Fingerprint = $"{metadata.FingerprintPrefix}{index.ToString(CultureInfo.InvariantCulture)}",
                    FilePath = metadata.IssueFilePath,
                    StartLine = metadata.FirstIssueLine + index,
                    EndLine = metadata.FirstIssueLine + index,
                    Code = metadata.IssueCode,
                    Message = metadata.IssueMessage,
                    InScope = true
                })
                .ToList();
            var issueCapture = new TransformIssueCapture {
                CaptureId = metadata.IssueCaptureId,
                IssueImportId = metadata.IssueImportId,
                Source = metadata.Source,
                CapturedAt = metadata.CapturedAt.UtcDateTime,
                Issues = issues
            };
            var authoredFileEvidence = DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files");
            var authoredDiffs = testCase.InputsOfKind("diff").ToList();
            var fileEvidence = authoredFileEvidence with {
                TargetId = target.Id,
                Changes = [.. authoredFileEvidence.Changes.Select((change, index) =>
                    change with { Diff = authoredDiffs[index].Text })]
            };
            var capture = TransformIssueEvidence.CreateCapture(
                target,
                1,
                [issueCapture],
                fileEvidence.CaptureId,
                1,
                TransformIssueEvidence.CreateChanges(fileEvidence)) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            var currentDiffs = testCase.DeserializeInput<TransformCurrentFileDiff[]>("evidence current diffs")
                .Select((diff, index) => diff with {
                    TargetId = target.Id,
                    FilePath = index == 0
                        ? Path.Combine(target.WorkspaceDirectory, diff.FilePath)
                        : diff.FilePath,
                    RawPatch = fileEvidence.Changes[index].Diff,
                    HunksJson = fileEvidence.Changes[index].HunksJson
                }).ToList();
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var metricsTracker = ContextMetricsTracker.Create(
                metadata.ModelId,
                [
                    new ModelDescriptor {
                        Id = metadata.ModelId,
                        DisplayName = metadata.ModelDisplayName,
                        MaxPromptTokens = metadata.MaxPromptTokens,
                        MaxContextWindowTokens = metadata.MaxContextWindowTokens
                    }
                ]);
            var package = TransformIssueReviewPackageBuilder.Build(
                target,
                capture,
                request,
                currentDiffs,
                transform.ContextDirectory,
                metricsTracker.Snapshot());
            var spilledPackage = TransformIssueReviewPackageBuilder.Build(
                target,
                capture,
                request,
                currentDiffs,
                transform.ContextDirectory,
                metricsTracker.Snapshot(),
                budget: new TransformIssueReviewPackageBudget {
                    MaxInlineDiffs = metadata.SpillMaxInlineDiffs
                });
            var prompt = TransformIssueReviewAgent.BuildIssueReviewPrompt(
                target,
                capture,
                request,
                currentDiffs,
                transform.ContextDirectory,
                package);
            var listTool = TransformReviewTools.GetListIssueReviewChangedFilesTool(
                request,
                capture,
                currentDiffs,
                target.WorkspaceDirectory,
                target.ProjectPath);
            var diffTool = TransformReviewTools.GetIssueReviewAnchoredDiffTool(request, currentDiffs);
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(currentDiffs[0]);
            var results = new StringBuilder();
            results.AppendLine($"RequestRows={request.RowOrdinals.Count}");
            results.AppendLine($"FirstRow={request.RowOrdinals[0]}");
            results.AppendLine($"LastRow={request.RowOrdinals[^1]}");
            results.AppendLine($"BatchIdPrefix={request.BatchId?.Split('_')[0]}");
            results.AppendLine($"SnapshotIdPrefix={request.SnapshotId?.Split('_')[0]}");
            results.AppendLine($"PromptHasAnchoredDiff={prompt.Contains("anchoredDiff:", StringComparison.Ordinal)}");
            results.AppendLine($"PromptMentionsLazyTools={prompt.Contains(TransformReviewTools.ListIssueReviewChangedFilesToolName, StringComparison.Ordinal) && prompt.Contains(TransformReviewTools.GetIssueReviewAnchoredDiffToolName, StringComparison.Ordinal)}");
            results.AppendLine($"PackageInlineDiffs={package.InlineDiffCount}");
            results.AppendLine($"PackageAdditionalDiffs={package.AdditionalDiffCount}");
            results.AppendLine(
                $"PackagePromptArtifacts={string.Join(",", spilledPackage.ContextArtifacts.Select(artifact => artifact.Label))}");
            results.AppendLine($"PackageSdkPromptLimit={package.ContextMetrics.PromptTokenLimit}");
            results.AppendLine($"PromptHighBarTools={prompt.Contains("Do not call tools for routine changed-file or diff discovery", StringComparison.Ordinal)}");
            results.AppendLine("ListForRows:");
            results.AppendLine(NormalizeReviewToolResponse(await InvokeListChangedFilesToolAsync(
                listTool,
                [.. request.RowOrdinals.Take(2)]),
                target.WorkspaceDirectory));
            results.AppendLine("AnchoredDiff:");
            results.AppendLine(NormalizeReviewToolResponse(
                await InvokeAnchoredDiffToolAsync(diffTool, diffId),
                target.WorkspaceDirectory));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests issue-review tool repair budget and verdict-aware diff-side grounding.
        /// </summary>
        private async Task<string> TestTransformIssueReviewAnchorToolRepairAndDiffSides(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            transform.Name = "issue-review-anchors";
            var target = transform.GetFirstTarget();
            var metadata = testCase.DeserializeInput<AnchorRepairInput>("contract review");
            var issueCapture = BindIssueCaptureTarget(
                testCase.DeserializeInput<TransformIssueCapture>("issues input"),
                target.Id);
            var fileEvidence = BindFileEvidenceTarget(
                DeserializeAuthoredFileEvidenceCapture(testCase, "evidence files"),
                target.Id,
                testCase.RequireInput("diff current").Text);
            var capture = TransformIssueEvidence.CreateCapture(
                target,
                1,
                [issueCapture],
                fileEvidence.CaptureId,
                1,
                TransformIssueEvidence.CreateChanges(fileEvidence)) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs = [
                testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    RawPatch = fileEvidence.Changes[0].Diff,
                    HunksJson = fileEvidence.Changes[0].HunksJson
                }
            ];
            var request = TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs);
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(currentDiffs[0]);
            var toolClaims = testCase.DeserializeInput<IssueReviewToolClaimInput[]>("response tool claims")
                .Select(claim => claim with {
                    GroundingLocations = [.. claim.GroundingLocations.Select(location => location with {
                        DiffId = ResolveAuthoredDiffId(location.DiffId, diffId)
                    })]
                }).ToList();
            var responses = new List<string>();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? @"C:\copilot-workspace" : "/copilot-workspace",
                Cwd = settings.WorkspaceDirectory,
                Branch = metadata.Branch
            });
            client.OnNextSend(async tools => {
                var listTool = tools.Single(tool => tool.Name == TransformReviewTools.ListIssueReviewChangedFilesToolName);
                var diffTool = tools.Single(tool => tool.Name == TransformReviewTools.GetIssueReviewAnchoredDiffToolName);
                var tool = tools.Single(tool => tool.Name == TransformReviewTools.ReportIssueReviewEvidenceToolName);
                responses.Add("ListChangedFiles: " + NormalizeReviewToolResponse(await InvokeListChangedFilesToolAsync(
                    listTool,
                    [.. request.RowOrdinals.Take(2)])));
                responses.Add("GetAnchoredDiff: " + NormalizeReviewToolResponse(await InvokeAnchoredDiffToolAsync(
                    diffTool,
                    diffId)));
                responses.Add(await InvokeIssueReviewToolAsync(
                    tool,
                    request,
                    [toolClaims[0]]));
                responses.Add(await InvokeIssueReviewToolAsync(
                    tool,
                    request,
                    [toolClaims[1]]));
                responses.Add(await InvokeIssueReviewToolAsync(
                    tool,
                    request,
                    [toolClaims[2]]));
                responses.Add(await InvokeIssueReviewToolAsync(
                    tool,
                    request,
                    [toolClaims[3]]));
                responses.Add(await InvokeIssueReviewToolAsync(
                    tool,
                    request,
                    [toolClaims[4]]));
            });
            var recorded = await TransformIssueReviewAgent.RunIssueReviewAsync(
                client,
                target,
                capture,
                request,
                currentDiffs,
                pass: 1);
            var reviewed = TransformIssueEvidence.ApplyReviewClaims(
                capture,
                request,
                recorded,
                currentDiffs);
            var results = new StringBuilder();
            results.AppendLine($"DiffId={diffId}");
            results.AppendLine("ToolResponses:");
            foreach (var response in responses) {
                results.AppendLine($"  {response}");
            }
            results.AppendLine("RecordedClaims:");
            foreach (var claim in recorded.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                var locations = string.Join("; ", (claim.GroundingLocations ?? []).Select(location =>
                    $"{location.DiffId}:{string.Join(",", location.Anchors ?? [])}:{location.DiffSide ?? "none"}:{NormalizeReviewQuoteForDigest(location.Quote)}"));
                results.AppendLine($"  {claim.ClaimId}: Rows={string.Join(",", claim.RowOrdinals)}, Verdict={claim.Verdict}, Validation={claim.ValidationStatus ?? "none"}, Reason={claim.RejectionReason ?? "none"}, Locations={locations}");
            }
            results.AppendLine("ReviewedRows:");
            foreach (var row in reviewed.Rows.OrderBy(row => row.Ordinal)) {
                results.AppendLine($"  {row.Ordinal}: Status={row.Status}, Reason={row.Reason}, Evidence={row.EvidenceFilePath ?? "none"}:{row.EvidenceStartLine}, Quote={NormalizeReviewQuoteForDigest(row.EvidenceQuote)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that runtime semantic issue review skips unchanged no-op inputs before contacting the reviewer.
        /// </summary>
        private async Task<string> TestTransformIssueReviewRuntimeSkipsPriorNoOpAttempt(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<RuntimeIssueReviewInput>("contract runtime");
            var issueCapture = testCase.DeserializeInput<TransformIssueCapture>("issues current");
            var beforeSource = testCase.RequireInput("source before").Text;
            var afterSource = testCase.RequireInput("source after").Text;
            var fixture = CreateEngineFixture(nestedWorkspace: true);
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? @"C:\copilot-workspace" : "/copilot-workspace",
                Cwd = settings.WorkspaceDirectory,
                Branch = metadata.Branch
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, $"{afterSource}\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            var currentDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = metadata.BaseBranch,
                Changes = [
                    CreateWorkspaceDiffChange(
                        "target/file1.cs",
                        beforeSource.TrimEnd(),
                        afterSource.TrimEnd())
                ]
            };
            client.OnNextWorkspaceDiff(currentDiff);
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: 1),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            issueCapture = issueCapture with {
                Issues = [.. issueCapture.Issues.Select(issue => issue with { TargetId = target.Id })]
            };
            var issueEvidence = TransformIssueEvidence.CreateCapture(
                target,
                snapshot.ExecutionRevision,
                [issueCapture],
                null,
                snapshot.ExecutionRevision,
                [
                    new TransformIssueEvidenceChange {
                        Ordinal = 1,
                        Path = "target/file1.cs",
                        ChangeType = FileChangeKind.Modified,
                        DiffDigest = snapshot.CurrentFileDiffs[0].DiffDigest,
                        HunksJson = snapshot.CurrentFileDiffs[0].HunksJson
                    }
                ]) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            database.RecordIssueEvidenceCapture(transform, issueEvidence);
            var request = TransformIssueEvidence.CreateReviewRequest(issueEvidence, snapshot.CurrentFileDiffs);
            database.RecordIssueReviewAttempt(
                transform,
                new TransformIssueReviewAttempt {
                    RequestId = request.RequestId,
                    TargetId = request.TargetId,
                    CaptureId = request.CaptureId,
                    InputHash = request.InputHash,
                    RowOrdinalsHash = request.RowOrdinalsHash,
                    RowOrdinals = request.RowOrdinals,
                    Pass = 1,
                    AppliedClaimCount = 0,
                    RejectedClaimCount = 0,
                    UnknownClaimCount = 1,
                    CompletedAt = metadata.CompletedAt.UtcDateTime
                });
            var reviewed = await TransformService.RunIssueReviewEvidenceAsync(
                target,
                client: null,
                model: metadata.Model,
                reasoningEffort: null,
                onActivityChanged: null,
                onPolicyEvent: null,
                queueItemId: metadata.QueueItemId,
                queueAttempt: metadata.QueueAttempt,
                decisionPass: metadata.DecisionPass,
                eventSink: new TransformEventSink(transform),
                metrics: null,
                logger: null,
                cancellationToken: CancellationToken.None);
            var skippedEvents = database.LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Review.Prefix, StringComparison.Ordinal))
                .OrderBy(evt => evt.Sequence)
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"ReviewedCaptureSame={string.Equals(reviewed.CaptureId, issueEvidence.CaptureId, StringComparison.OrdinalIgnoreCase)}");
            results.AppendLine($"SkippedEventCount={skippedEvents.Count}");
            foreach (var evt in skippedEvents) {
                results.AppendLine($"  {evt.Kind}: Status={evt.Status}, Severity={evt.Severity}, Summary={evt.Summary}, Target={evt.TargetId}, Queue={evt.QueueItemId}, Attempt={evt.QueueAttempt}, Pass={evt.Pass}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests an pass checkpoint keeps pattern evidence assessment from the complete current diff, including an earlier
        /// untouched change, while persisted file evidence remains scoped to the latest pass delta.
        /// </summary>
        private async Task<string> TestTransformExecutionPatternAssessmentUsesCompleteCurrentDiff(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<ExecutionPatternAssessmentInput>("contract execution");
            var patterns = testCase.DeserializeInput<List<ChangePattern>>("contract patterns");
            var file1Before = testCase.RequireInput("source file1 before").Text;
            var file1After = testCase.RequireInput("source file1 after").Text;
            var file2Before = testCase.RequireInput("source file2 before").Text;
            var file2After = testCase.RequireInput("source file2 after").Text;
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            FileUtils.WriteFile(file1, $"{file1Before}\n");
            FileUtils.WriteFile(file2, $"{file2Before}\n");
            CommitAll(settings.WorkspaceDirectory);
            transform.SaveTransformPatterns(patterns);
            FileUtils.WriteFile(file1, $"{file1After}\n");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? @"C:\copilot-workspace" : "/copilot-workspace",
                Cwd = settings.WorkspaceDirectory,
                Branch = metadata.Branch
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file2, $"{file2After}\n");
                return Task.CompletedTask;
            });
            var roundOneDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = metadata.BaseBranch,
                Changes = [
                    CreateWorkspaceDiffChange(
                        "file1.cs",
                        file1Before.TrimEnd(),
                        file1After.TrimEnd())
                ]
            };
            var completeCurrentDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = metadata.BaseBranch,
                Changes = [
                    .. roundOneDiff.Changes,
                    CreateWorkspaceDiffChange(
                        "file2.cs",
                        file2Before.TrimEnd(),
                        file2After.TrimEnd())
                ]
            };
            client.OnNextWorkspaceDiff(roundOneDiff);
            client.OnNextWorkspaceDiff(completeCurrentDiff);
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: metadata.Pass),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.MaterializeTargetEditGroups(transform, target);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var instances = snapshot.PatternInstances
                .Where(instance => string.Equals(instance.PatternId, metadata.PatternId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"PassDeltaFiles={string.Join(",", outcome.FileEvidenceCapture.Changes.Select(change => Path.GetFileName(change.Path)))}");
            results.AppendLine($"PatternInstances={instances.Count}");
            foreach (var instance in instances.OrderBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                results.AppendLine($"{instance.Status}:{instance.Reason}:File={Path.GetFileName(instance.FilePath)},Edit={instance.EditKey ?? "none"}");
                foreach (var occurrence in instance.Occurrences.OrderBy(occurrence => occurrence.OccurrenceId, StringComparer.Ordinal)) {
                    results.AppendLine(
                        $"  {occurrence.FormName}/{occurrence.FormRole}:{occurrence.Side}:{occurrence.StartLine}:{occurrence.StartColumn}-{occurrence.EndLine}:{occurrence.EndColumn}:Fact={occurrence.SelectedFactId ?? "none"}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that stale issue-review snapshots emit a terminal skipped event after review starts.
        /// </summary>
        private async Task<string> TestTransformIssueReviewRuntimeSkipsStaleSnapshotAfterReview(
            MarkdownScenarioCase testCase)
        {
            var metadata = testCase.DeserializeInput<RuntimeIssueReviewInput>("contract runtime");
            var issueCapture = testCase.DeserializeInput<TransformIssueCapture>("issues current");
            var toolClaims = testCase.DeserializeInput<IssueReviewToolClaimInput[]>("response review");
            var beforeSource = testCase.RequireInput("source before").Text;
            var afterSource = testCase.RequireInput("source after").Text;
            var fixture = CreateEngineFixture(nestedWorkspace: true);
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? @"C:\copilot-workspace" : "/copilot-workspace",
                Cwd = settings.WorkspaceDirectory,
                Branch = metadata.Branch
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file1, $"{afterSource}\n");
                return Task.CompletedTask;
            });
            client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
            var currentDiff = new WorkspaceDiffResult {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = metadata.BaseBranch,
                Changes = [
                    CreateWorkspaceDiffChange(
                        "target/file1.cs",
                        beforeSource.TrimEnd(),
                        afterSource.TrimEnd())
                ]
            };
            client.OnNextWorkspaceDiff(currentDiff);
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: 1),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            issueCapture = issueCapture with {
                Issues = [.. issueCapture.Issues.Select(issue => issue with { TargetId = target.Id })]
            };
            var issueEvidence = TransformIssueEvidence.CreateCapture(
                target,
                snapshot.ExecutionRevision,
                [issueCapture],
                null,
                snapshot.ExecutionRevision,
                [
                    new TransformIssueEvidenceChange {
                        Ordinal = 1,
                        Path = "target/file1.cs",
                        ChangeType = FileChangeKind.Modified,
                        DiffDigest = snapshot.CurrentFileDiffs[0].DiffDigest,
                        HunksJson = snapshot.CurrentFileDiffs[0].HunksJson
                    }
                ]) with {
                CaptureId = metadata.EvidenceCaptureId,
                IssueCaptureId = null,
                FileEvidenceCaptureId = null,
                CapturedAt = issueCapture.CapturedAt
            };
            database.RecordIssueEvidenceCapture(transform, issueEvidence);
            var request = TransformIssueEvidence.CreateReviewRequest(issueEvidence, snapshot.CurrentFileDiffs);
            client.OnNextSend(async tools => {
                var reportTool = tools.Single(tool => tool.Name == TransformReviewTools.ReportIssueReviewEvidenceToolName);
                await InvokeIssueReviewToolAsync(
                    reportTool,
                    request,
                    toolClaims);
                database.RecordIssueEvidenceCapture(
                    transform,
                    issueEvidence with {
                        CaptureId = metadata.ReplacementEvidenceCaptureId
                    });
            });
            var reviewed = await TransformService.RunIssueReviewEvidenceAsync(
                target,
                client,
                model: metadata.Model,
                reasoningEffort: null,
                onActivityChanged: null,
                onPolicyEvent: null,
                queueItemId: metadata.QueueItemId,
                queueAttempt: metadata.QueueAttempt,
                decisionPass: metadata.DecisionPass,
                eventSink: new TransformEventSink(transform),
                metrics: null,
                logger: null,
                cancellationToken: CancellationToken.None);
            var reviewEvents = database.LoadEvents(transform, targetId: target.Id)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Review.Prefix, StringComparison.Ordinal))
                .OrderBy(evt => evt.Sequence)
                .ToList();
            var results = new StringBuilder();
            results.AppendLine($"ReviewedCaptureId={reviewed.CaptureId}");
            results.AppendLine("ReviewEvents:");
            foreach (var evt in reviewEvents) {
                results.AppendLine($"  {evt.Kind}: Status={evt.Status}, Summary={evt.Summary}, Queue={evt.QueueItemId}, Attempt={evt.QueueAttempt}, Pass={evt.Pass}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends durable issue-review claim ledger rows.
        /// </summary>
        private static void AppendIssueReviewClaimLedger(StringBuilder results, string databasePath)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            results.AppendLine("LedgerClaims:");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id,
                        verdict,
                        validation_status,
                        rejection_reason,
                        row_ordinals_json
                    FROM issue_review_claims
                    ORDER BY claim_id;
                    """;
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine($"  {reader.GetString(0)}: Verdict={reader.GetString(1)}, Validation={ReadNullableString(reader, 2) ?? "none"}, Reason={ReadNullableString(reader, 3) ?? "none"}, Rows={reader.GetString(4)}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("LedgerGroupRows:");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT group_id,
                        row_ordinal
                    FROM issue_review_group_rows
                    ORDER BY group_id,
                        row_ordinal;
                    """;
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine($"  {reader.GetString(0)}:{reader.GetInt32(1)}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("LedgerClaimRows:");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id,
                        row_ordinal
                    FROM issue_review_claim_rows
                    ORDER BY claim_id,
                        row_ordinal;
                    """;
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine($"  {reader.GetString(0)}:{reader.GetInt32(1)}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("LedgerLocations:");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id,
                        ordinal,
                        diff_id,
                        anchors_json,
                        diff_side,
                        file_path,
                        start_line,
                        end_line,
                        quote
                    FROM issue_review_claim_locations
                    ORDER BY claim_id,
                        ordinal;
                    """;
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine($"  {reader.GetString(0)}[{reader.GetInt32(1)}]: Diff={ReadNullableString(reader, 2) ?? "none"}, Anchors={reader.GetString(3)}, Side={ReadNullableString(reader, 4) ?? "none"}, File={ReadNullableString(reader, 5) ?? "none"}, Lines={ReadNullableInt(reader, 6)}-{ReadNullableInt(reader, 7)}, Quote={NormalizeReviewQuoteForDigest(ReadNullableString(reader, 8))}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
            results.AppendLine("LedgerRowGroundings:");
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT claim_id,
                        row_ordinal,
                        verdict,
                        grounding_location_ids_json,
                        primary_grounding_location_id,
                        explanation
                    FROM issue_review_claim_row_groundings
                    ORDER BY claim_id,
                        row_ordinal;
                    """;
                using var reader = command.ExecuteReader();
                var any = false;
                while (reader.Read()) {
                    any = true;
                    results.AppendLine($"  {reader.GetString(0)}:{reader.GetInt32(1)}: Verdict={reader.GetString(2)}, Groundings={reader.GetString(3)}, Primary={ReadNullableString(reader, 4) ?? "none"}, Explanation={ReadNullableString(reader, 5) ?? "none"}");
                }
                if (!any) {
                    results.AppendLine("  none");
                }
            }
        }

        /// <summary>
        /// Authored claim values for the issue-review reporting tool.
        /// </summary>
        /// <param name="RowGroundingOrdinals">The issue row ordinals to ground.</param>
        /// <param name="Verdict">The review verdict.</param>
        /// <param name="GroundingLocations">The grounding locations.</param>
        /// <param name="Explanation">The review explanation.</param>
        /// <param name="GroundingRefs">The optional grounding references.</param>
        private sealed record IssueReviewToolClaimInput(
            int[] RowGroundingOrdinals,
            string Verdict,
            IssueReviewToolLocationInput[] GroundingLocations,
            string Explanation,
            string[] GroundingRefs = null);

        /// <summary>
        /// Authored diff location for an issue-review tool claim.
        /// </summary>
        /// <param name="DiffId">The diff identifier.</param>
        /// <param name="Anchors">The diff anchors.</param>
        private sealed record IssueReviewToolLocationInput(
            string DiffId,
            string[] Anchors);

        /// <summary>
        /// Invokes the issue-review report tool with digest-friendly claim inputs.
        /// </summary>
        private static async Task<string> InvokeIssueReviewToolAsync(
            AIFunction tool,
            TransformIssueReviewRequest request,
            IReadOnlyList<IssueReviewToolClaimInput> claims)
        {
            var result = await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                ["requestId"] = request.RequestId,
                ["captureId"] = request.CaptureId,
                ["inputHash"] = request.InputHash,
                ["claims"] = claims.Select(claim => new Dictionary<string, object> {
                    ["verdict"] = claim.Verdict,
                    ["explanation"] = claim.Explanation,
                    ["groundingLocations"] = claim.GroundingLocations.Select((location, index) => new Dictionary<string, object> {
                        ["groundingLocationId"] = $"p{index + 1}",
                        ["diffId"] = location.DiffId,
                        ["anchors"] = location.Anchors
                    }).ToArray(),
                    ["rowGroundings"] = claim.RowGroundingOrdinals.Select(rowOrdinal => new Dictionary<string, object> {
                        ["rowOrdinal"] = rowOrdinal,
                        ["verdict"] = claim.Verdict,
                        ["groundingRefs"] = claim.Verdict == TransformReviewVerdicts.Unknown ? Array.Empty<string>() : claim.GroundingRefs ?? [.. claim.GroundingLocations.Select((_, index) => $"p{index + 1}")],
                        ["primaryGroundingRef"] = claim.Verdict == TransformReviewVerdicts.Unknown ? null : claim.GroundingRefs is { Length: > 0 } ? claim.GroundingRefs[0] : claim.GroundingLocations.Length == 0 ? null : "p1",
                        ["explanation"] = claim.Explanation
                    }).ToArray()
                }).ToArray()
            }));
            return result?.ToString();
        }

        /// <summary>
        /// Invokes the changed-file listing tool for the requested issue rows.
        /// </summary>
        private static async Task<string> InvokeListChangedFilesToolAsync(
            AIFunction tool,
            int[] rowOrdinals)
        {
            var result = await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                ["rowOrdinals"] = rowOrdinals,
                ["pageSize"] = 10
            }));
            return result?.ToString();
        }

        /// <summary>
        /// Invokes the anchored-diff tool for one canonical diff id.
        /// </summary>
        private static async Task<string> InvokeAnchoredDiffToolAsync(
            AIFunction tool,
            string diffId)
        {
            var result = await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                ["diffId"] = diffId,
                ["pageSize"] = 20
            }));
            return result?.ToString();
        }

        /// <summary>
        /// Keeps multiline review-tool output readable in digest summaries.
        /// </summary>
        private static string NormalizeReviewToolResponse(string response, string workspaceRoot = null) =>
            string.IsNullOrWhiteSpace(response)
                ? string.Empty
                : NormalizeReviewToolResponseText(response.Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Replace('\r', '\n')
                        .Replace("\n", " | ", StringComparison.Ordinal),
                    workspaceRoot);

        /// <summary>
        /// Normalizes volatile review-tool output for cross-platform digests.
        /// </summary>
        private static string NormalizeReviewToolResponseText(string response, string workspaceRoot)
        {
            if (!string.IsNullOrWhiteSpace(workspaceRoot)) {
                response = response.Replace('\\', '/');
                var normalizedRoot = PathUtils.NormalizePathToUnixStyle(workspaceRoot).TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(normalizedRoot)) {
                    response = response.Replace(normalizedRoot + "/", "<workspace>/", StringComparison.OrdinalIgnoreCase);
                }
            }
            response = IssueSnapshotIdRegex().Replace(
                response,
                "issue_snapshot_<id>");
            response = IssueReviewIdRegex().Replace(
                response,
                "issue_review_<id>");
            response = ReviewDiffIdRegex().Replace(response, "diff:<id>");
            return response;
        }

        /// <summary>
        /// Normalizes machine-local claim paths for stable digests.
        /// </summary>
        private static string NormalizeReviewClaimFileForDigest(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) {
                return filePath;
            }
            return Path.IsPathRooted(filePath)
                ? $"/workspace/{Path.GetFileName(filePath)}"
                : filePath;
        }

        /// <summary>
        /// Normalizes generated diff ids in stable digest output.
        /// </summary>
        private static string NormalizeDiffIdForDigest(string diffId) =>
            string.IsNullOrWhiteSpace(diffId) ? string.Empty : "diff:<id>";

        /// <summary>
        /// Normalizes generated grounding candidate ids for stable digests.
        /// </summary>
        private static string NormalizeGroundingCandidateId(string groundingCandidateId) =>
            string.IsNullOrWhiteSpace(groundingCandidateId)
                ? "none"
                : IssueRowCandidateIdRegex().Replace(
                    groundingCandidateId,
                    "issue-row-$1:$2:<id>");

        /// <summary>
        /// Normalizes generated issue-review claim ids for stable digests.
        /// </summary>
        private static string NormalizeIssueReviewClaimId(string claimId) =>
            string.IsNullOrWhiteSpace(claimId)
                ? "none"
                : IssueReviewClaimIdRegex().Replace(
                    claimId,
                    "issue_review_<id>_claim_$1");

        /// <summary>
        /// Normalizes server-derived review quotes in stable digest output.
        /// </summary>
        private static string NormalizeReviewQuoteForDigest(string quote) =>
            string.IsNullOrWhiteSpace(quote)
                ? string.Empty
                : quote.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\\n", StringComparison.Ordinal);

        /// <summary>
        /// Resolves an authored current-diff placeholder without exposing generated diff ids in Markdown.
        /// </summary>
        private static string ResolveAuthoredDiffId(string authoredDiffId, string currentDiffId) =>
            string.Equals(authoredDiffId, "$current", StringComparison.Ordinal)
                ? currentDiffId
                : authoredDiffId;

        /// <summary>
        /// Binds authored issue rows to the isolated fixture target.
        /// </summary>
        private static TransformIssueCapture BindIssueCaptureTarget(
            TransformIssueCapture capture,
            string targetId) =>
            capture with {
                Issues = [.. capture.Issues.Select(issue => issue with { TargetId = targetId })]
            };

        /// <summary>
        /// Binds one authored file-evidence capture and diff to the isolated fixture target.
        /// </summary>
        private static TransformFileEvidenceCapture BindFileEvidenceTarget(
            TransformFileEvidenceCapture capture,
            string targetId,
            string diff) =>
            capture with {
                TargetId = targetId,
                Changes = [.. capture.Changes.Select((change, index) =>
                    index == 0 ? change with { Diff = diff } : change)]
            };

        /// <summary>
        /// Binds authored issue-review claims to host-generated request and current-diff identities.
        /// </summary>
        private static TransformIssueReviewClaim BindIssueReviewClaim(
            TransformIssueReviewClaim claim,
            TransformIssueReviewRequest request,
            string currentDiffId) =>
            claim with {
                RequestId = request.RequestId,
                CaptureId = request.CaptureId,
                InputHash = request.InputHash,
                GroundingLocations = [.. claim.GroundingLocations.Select(location => location with {
                    DiffId = ResolveAuthoredDiffId(location.DiffId, currentDiffId)
                })]
            };

        /// <summary>
        /// Appends and records the next adaptive pattern-review request.
        /// </summary>
        private static TransformEvidenceAssessment AppendNextPatternReviewRequest(
            StringBuilder results,
            TransformEvidenceAssessment assessment,
            TransformReviewBatchBudgetState budget,
            string label)
        {
            var request = TransformEvidenceAssessmentEngine.CreateNextPatternReviewRequest(assessment, budget.MaxItemsPerPacket);
            var first = request?.RequirementIds is { Count: > 0 } requirements ? requirements[0] : "none";
            var last = request?.RequirementIds is { Count: > 0 } requested ? requested[^1] : "none";
            results.AppendLine($"{label}: Budget={budget.MaxItemsPerPacket}, Count={request?.RequirementIds.Count ?? 0}, First={first}, Last={last}");
            return request is null
                ? assessment
                : assessment with { ReviewRequests = [.. assessment.ReviewRequests, request] };
        }

        /// <summary>
        /// Counts rows in a SQLite table for digest summaries.
        /// </summary>
        private static int QueryCount(SqliteConnection connection, string tableName)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Appends stable evidence requirement digest text.
        /// </summary>
        private static void AppendRequirementSummary(StringBuilder results, IReadOnlyList<TransformEvidenceRequirement> requirements)
        {
            results.AppendLine($"Requirements={requirements.Count}");
            foreach (var requirement in requirements.OrderBy(requirement => requirement.Ordinal)) {
                results.AppendLine(
                    $"{requirement.Ordinal}: Instance={requirement.PatternInstanceId}, Pattern={requirement.PatternId}, Role={requirement.PatternRole}, Form={requirement.Form}, " +
                    $"FormRole={requirement.FormRole ?? "none"}, Expected={requirement.ExpectedPresence ?? "none"}, " +
                    $"Kind={requirement.Kind ?? "none"}, Capability={requirement.Capability ?? "none"}, Status={requirement.Status}, " +
                    $"Question={requirement.Question}");
            }
        }

        /// <summary>
        /// Appends stable evidence assessment digest text.
        /// </summary>
        private static void AppendEvidenceAssessmentSummary(StringBuilder results, string label, TransformEvidenceAssessment evidenceAssessment)
        {
            results.AppendLine($"{label}:");
            results.AppendLine($"  EvidenceAssessmentId={NormalizeAssessmentId(evidenceAssessment.EvidenceAssessmentId)}");
            results.AppendLine($"  RequirementSetId={NormalizeAssessmentId(evidenceAssessment.RequirementSetId)}");
            results.AppendLine($"  InputHash={NormalizeAssessmentInputHash(evidenceAssessment.InputHash)}");
            results.AppendLine($"  Status={evidenceAssessment.Status}");
            results.AppendLine($"  Counts=Resolved:{evidenceAssessment.ResolvedCount}, Unresolved:{evidenceAssessment.UnresolvedCount}, Unverified:{evidenceAssessment.UnverifiedCount}, Rejected:{evidenceAssessment.RejectedClaimCount}");
            foreach (var requirement in evidenceAssessment.Requirements.OrderBy(requirement => requirement.Ordinal)) {
                results.AppendLine(
                    $"  Requirement {requirement.Ordinal}: {requirement.PatternId}/{requirement.Form} Status={requirement.Status}, " +
                    $"Basis={requirement.Basis ?? "none"}, Reason={requirement.Reason ?? "none"}, Instance={requirement.PatternInstanceId ?? "none"}");
            }
            foreach (var request in evidenceAssessment.ReviewRequests.OrderBy(request => request.RequestId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  ReviewRequest={NormalizeAssessmentId(request.RequestId)}, Count={request.RequirementIds.Count}, Reason={request.Reason}, Status={request.Status}");
            }
        }

        /// <summary>
        /// Appends stable decision evidence assessment package digest text.
        /// </summary>
        private static void AppendDecisionEvidenceAssessmentSummary(StringBuilder results, TransformDecisionAgent.ExecutionDecisionPackage package)
        {
            results.AppendLine("DecisionPackage:");
            results.AppendLine($"  EvidenceAssessmentId={NormalizeAssessmentId(package.EvidenceAssessmentId)}");
            results.AppendLine($"  EvidenceAssessmentInputHash={NormalizeAssessmentInputHash(package.EvidenceAssessmentInputHash)}");
            results.AppendLine($"  Counts=Resolved:{package.EvidenceAssessmentResolvedCount}, Unresolved:{package.EvidenceAssessmentUnresolvedCount}, Unverified:{package.EvidenceAssessmentUnverifiedCount}, Rejected:{package.EvidenceAssessmentRejectedClaimCount}");
            var evidenceAssessmentLines = package.FullEvidenceAssessmentContext?.Split('\n') ?? [];
            results.AppendLine($"  EvidenceAssessmentContextLines={evidenceAssessmentLines.Length}");
            foreach (var line in evidenceAssessmentLines) {
                results.AppendLine($"    {NormalizeEvidenceAssessmentContextLine(line)}");
            }
        }

        /// <summary>
        /// Appends stable evidence assessment and review event digest text.
        /// </summary>
        private static void AppendEvidenceAssessmentEventSummary(StringBuilder results, Transform transform)
        {
            var events = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform)
                .Where(evt => evt.Kind.StartsWith(TransformEventKinds.Review.Prefix, StringComparison.Ordinal))
                .ToList();
            results.AppendLine($"AssessmentAndReviewEvents={events.Count}");
            foreach (var evt in events) {
                results.AppendLine(
                    $"{evt.Kind}: Category={evt.Category}, Severity={evt.Severity}, " +
                    $"Status={evt.Status}, Target={evt.TargetId ?? "none"}, " +
                    $"Summary={evt.Summary}, Reason={evt.Reason ?? "none"}");
            }
        }

        /// <summary>
        /// Normalizes generated assessment ids for stable digests.
        /// </summary>
        private static string NormalizeAssessmentId(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                return "none";
            }
            if (value.StartsWith("test-pattern-", StringComparison.Ordinal)) {
                return "test-pattern-<id>";
            }
            if (value.StartsWith("requirement_set_", StringComparison.Ordinal)) {
                return "requirement_set_<id>";
            }
            var index = value.IndexOf('_');
            return index < 0 ? value : value[..(index + 1)] + "<id>";
        }

        /// <summary>
        /// Normalizes evidence assessment input hashes for stable digests.
        /// </summary>
        private static string NormalizeAssessmentInputHash(string value) =>
            string.IsNullOrWhiteSpace(value) ? "none" : "sha256:<hash>";

        /// <summary>
        /// Normalizes generated evidence assessment ids inside decision context text.
        /// </summary>
        private static string NormalizeEvidenceAssessmentContextLine(string line)
        {
            const string evidenceAssessmentPrefix = "EvidenceAssessmentId: ";
            const string inputHashPrefix = "InputHash: ";
            const string requirementPrefix = "- requirement ";
            const string resultPrefix = "- result ";
            const string reviewClaimPrefix = "- review claim ";

            if (line.StartsWith(evidenceAssessmentPrefix, StringComparison.Ordinal)) {
                return evidenceAssessmentPrefix + NormalizeAssessmentId(line[evidenceAssessmentPrefix.Length..]);
            }
            if (line.StartsWith(inputHashPrefix, StringComparison.Ordinal)) {
                return inputHashPrefix + NormalizeAssessmentInputHash(line[inputHashPrefix.Length..]);
            }
            if (line.StartsWith(requirementPrefix, StringComparison.Ordinal)) {
                return NormalizeLeadingContextId(line, requirementPrefix, ":");
            }
            if (line.StartsWith(resultPrefix, StringComparison.Ordinal)) {
                return NormalizeLeadingContextId(line, resultPrefix, ":");
            }
            if (line.StartsWith(reviewClaimPrefix, StringComparison.Ordinal)) {
                return NormalizeContextValue(NormalizeLeadingContextId(line, reviewClaimPrefix, ":"), "requirement=", ",");
            }
            return line;
        }

        /// <summary>
        /// Normalizes a generated id immediately following a context-line prefix.
        /// </summary>
        private static string NormalizeLeadingContextId(string line, string prefix, string terminator)
        {
            var end = line.IndexOf(terminator, prefix.Length, StringComparison.Ordinal);
            return end < 0 ? line : line[..prefix.Length] + NormalizeAssessmentId(line[prefix.Length..end]) + line[end..];
        }

        /// <summary>
        /// Normalizes a generated id stored in a context-line key-value segment.
        /// </summary>
        private static string NormalizeContextValue(string line, string prefix, string terminator)
        {
            var start = line.IndexOf(prefix, StringComparison.Ordinal);
            if (start < 0) {
                return line;
            }
            start += prefix.Length;
            var end = line.IndexOf(terminator, start, StringComparison.Ordinal);
            return end < 0
                ? line[..start] + NormalizeAssessmentId(line[start..])
                : line[..start] + NormalizeAssessmentId(line[start..end]) + line[end..];
        }

        /// <summary>
        /// Tests that pattern review sessions preserve claims from repeated tool calls.
        /// </summary>
        private async Task<string> TestTransformPatternReviewAgentAccumulatesRepeatedToolCalls(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var diff = testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                TargetId = target.Id,
                RawPatch = testCase.RequireInput("diff current").Text
            };
            var diffId = TransformEvidenceAssessmentEngine.CreatePatternReviewDiffId(diff);
            var assessment = testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment") with {
                TargetId = target.Id
            };
            var request = testCase.DeserializeInput<TransformPatternReviewRequest>("contract request") with {
                TargetId = target.Id,
                EvidenceAssessmentId = assessment.EvidenceAssessmentId,
                InputHash = assessment.InputHash
            };
            var authoredClaims = testCase.DeserializeInput<TransformPatternReviewClaim[]>("response tool claims");
            var client = new ScriptedCopilotHost();
            client.OnNextSend(async tools => {
                var reportTool = tools.Single(tool => tool.Name == TransformReviewTools.ReportPatternReviewEvidenceToolName);
                foreach (var authoredClaim in authoredClaims) {
                    var observations = authoredClaim.Observations.Select(observation =>
                        new Dictionary<string, object> {
                            ["requirementId"] = observation.RequirementId,
                            ["basis"] = observation.Basis,
                            ["evidenceSpan"] = new Dictionary<string, object> {
                                ["diffId"] = diffId,
                                ["anchors"] = observation.EvidenceSpan.Anchors
                            }
                        }).ToArray();
                    var claim = new Dictionary<string, object> {
                        ["requirementId"] = authoredClaim.RequirementId,
                        ["status"] = authoredClaim.Status,
                        ["rationale"] = authoredClaim.Rationale
                    };
                    if (observations.Length > 0) {
                        claim["observations"] = observations;
                    }
                    if (authoredClaim.ReviewedScope is not null) {
                        claim["reviewedScope"] = authoredClaim.ReviewedScope;
                    }
                    await reportTool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object> {
                        ["requestId"] = request.RequestId,
                        ["evidenceAssessmentId"] = request.EvidenceAssessmentId,
                        ["inputHash"] = request.InputHash,
                        ["claims"] = new[] { claim }
                    }));
                }
            });
            var claims = await TransformPatternReviewAgent.RunPatternReviewAsync(
                client,
                target,
                assessment,
                request,
                [diff],
                pass: 1);
            var results = new StringBuilder();
            results.AppendLine($"Claims={claims.Count}");
            foreach (var claim in claims.OrderBy(claim => claim.ClaimId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"{claim.ClaimId}: Requirements={string.Join(",", claim.RequirementIds ?? [])}, Status={claim.Status}, " +
                    $"Validation={claim.ValidationStatus}, Anchors={string.Join(",", claim.EvidenceSpans.SelectMany(span => span.Anchors ?? []))}, Observations={claim.Observations.Count}, ScopeComplete={claim.ReviewedScope?.Complete.ToString() ?? "none"}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that large pattern-review diff projections spill to agent-readable context files.
        /// </summary>
        private string TestTransformPatternReviewContextArtifacts(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var contextDirectory = Path.Combine(CreateTempDirectory(), "review-session");
            var rawPatch = testCase.RequireInput("diff prompt projection").Text;
            var promptContextArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var prompt = TransformPatternReviewAgent.BuildPatternReviewPrompt(
                target,
                testCase.DeserializeInput<TransformEvidenceAssessment>("contract assessment") with {
                    TargetId = target.Id
                },
                testCase.DeserializeInput<TransformPatternReviewRequest>("contract request"),
                [testCase.DeserializeInput<TransformCurrentFileDiff>("evidence current diff") with {
                    TargetId = target.Id,
                    RawPatch = rawPatch,
                }],
                contextDirectory,
                promptContextArtifacts);
            var spill = Directory.GetFiles(Path.Combine(contextDirectory, "review-diffs"), "*.patch").Single();
            var results = new StringBuilder();
            results.AppendLine($"DiffPromptHasReference={prompt.Contains("Read the full projection", StringComparison.Ordinal)}");
            results.AppendLine($"DiffPromptReferenceIsAbsolute={prompt.Contains(spill, StringComparison.Ordinal)}");
            results.AppendLine($"DiffPromptHasTail={prompt.Contains("diff line 399", StringComparison.Ordinal)}");
            results.AppendLine($"DiffSpillFile={Path.GetFileName(spill)}");
            results.AppendLine($"DiffSpillHasTail={File.ReadAllText(spill).Contains("diff line 399", StringComparison.Ordinal)}");
            results.AppendLine(
                $"DiffPromptArtifacts={string.Join(",", promptContextArtifacts.Select(artifact => artifact.Label))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Authored values for shared review helper coverage.
        /// </summary>
        /// <param name="Patch">Patch text to indent.</param>
        /// <param name="Verdicts">Verdicts to normalize.</param>
        /// <param name="Identity">Identity to hash.</param>
        private sealed record ReviewDomainHelperInput(
            string Patch,
            IReadOnlyList<string> Verdicts,
            string Identity);

        /// <summary>
        /// Authored event identities and queue metadata.
        /// </summary>
        /// <param name="Status">Event status.</param>
        /// <param name="Severity">Event severity.</param>
        /// <param name="EvidenceAssessmentId">Evidence assessment identity.</param>
        /// <param name="IssueCaptureId">Issue capture identity.</param>
        /// <param name="PatternBatchCount">Completed pattern batch count.</param>
        /// <param name="IssueBatchCount">Completed issue batch count.</param>
        /// <param name="QueueItemId">Queue item identity.</param>
        /// <param name="QueueAttempt">Queue attempt number.</param>
        /// <param name="Pass">Execution pass number.</param>
        private sealed record ReviewEventMetadata(
            string Status,
            string Severity,
            string EvidenceAssessmentId,
            string IssueCaptureId,
            int PatternBatchCount,
            int IssueBatchCount,
            string QueueItemId,
            int QueueAttempt,
            int Pass);

        /// <summary>
        /// Authored semantic-plan identities and review facts.
        /// </summary>
        /// <param name="EditGroupId">Primary edit-group identity.</param>
        /// <param name="ParallelPath">Parallel changed path.</param>
        /// <param name="ParallelTargetId">Parallel target identity.</param>
        /// <param name="ParallelEditKey">Parallel edit identity.</param>
        /// <param name="ParallelLine">Parallel edit line.</param>
        /// <param name="ReviewKind">Review kind.</param>
        /// <param name="ReviewId">Review identity.</param>
        /// <param name="ReviewStatus">Review status.</param>
        /// <param name="ReviewExplanation">Review explanation.</param>
        /// <param name="ChangeLabel">Assignment change label.</param>
        /// <param name="Rationale">Assignment rationale.</param>
        /// <param name="ChangedReviewExplanation">Updated review explanation.</param>
        /// <param name="AdditionalPath">Additional changed path.</param>
        /// <param name="AdditionalEditKey">Additional edit identity.</param>
        /// <param name="AdditionalLine">Additional edit line.</param>
        private sealed record SemanticPlanInput(
            string EditGroupId,
            string ParallelPath,
            string ParallelTargetId,
            string ParallelEditKey,
            int ParallelLine,
            string ReviewKind,
            string ReviewId,
            string ReviewStatus,
            string ReviewExplanation,
            string ChangeLabel,
            string Rationale,
            string ChangedReviewExplanation,
            string AdditionalPath,
            string AdditionalEditKey,
            int AdditionalLine);

        /// <summary>
        /// Authored stable-identity mutation values.
        /// </summary>
        /// <param name="LocationKey">Location identity.</param>
        /// <param name="RegionKey">Region identity.</param>
        /// <param name="ShiftedNewStart">Shifted new-side start line.</param>
        /// <param name="ShiftedHunkIndex">Shifted hunk index.</param>
        /// <param name="AmbiguousEditKey">Complete ambiguous edit identity.</param>
        private sealed record ScopeRevisionInput(
            string LocationKey,
            string RegionKey,
            int ShiftedNewStart,
            int ShiftedHunkIndex,
            string AmbiguousEditKey);

        /// <summary>
        /// Authored review and safeguard identities for automatic grouping.
        /// </summary>
        /// <param name="ReviewId">Review identity.</param>
        /// <param name="ExcludedGroupId">Edit group omitted by the safeguard projection.</param>
        private sealed record OtherChangesInput(
            string ReviewId,
            string ExcludedGroupId);

        /// <summary>
        /// Authored review planner limits.
        /// </summary>
        /// <param name="TargetId">Target identity.</param>
        /// <param name="MaxCharacters">Maximum planned characters.</param>
        /// <param name="MaxLocations">Maximum planned locations.</param>
        private sealed record ReviewPlanInput(
            string TargetId,
            int MaxCharacters,
            int MaxLocations = int.MaxValue);

        /// <summary>
        /// Authored evidence assessment compilation identity.
        /// </summary>
        /// <param name="AssessmentId">Evidence assessment identity.</param>
        private sealed record AssessmentCompilationInput(string AssessmentId);

        /// <summary>
        /// Authored adaptive review batching limits and catalog size.
        /// </summary>
        /// <param name="EvidenceAssessmentId">Evidence assessment identity.</param>
        /// <param name="InputHash">Assessment input hash.</param>
        /// <param name="TargetId">Target identity.</param>
        /// <param name="FirstOrdinal">First generated requirement ordinal.</param>
        /// <param name="RequirementCount">Generated requirement count.</param>
        /// <param name="RequirementIdPrefix">Generated requirement identity prefix.</param>
        /// <param name="PatternInstanceIdPrefix">Generated pattern-instance identity prefix.</param>
        /// <param name="PatternIdPrefix">Generated pattern identity prefix.</param>
        /// <param name="InitialBudget">Initial batch size.</param>
        /// <param name="MinimumBudget">Minimum batch size.</param>
        /// <param name="MaximumBudget">Maximum batch size.</param>
        /// <param name="BudgetStep">Batch-size adjustment step.</param>
        private sealed record AdaptiveBatchingInput(
            string EvidenceAssessmentId,
            string InputHash,
            string TargetId,
            int FirstOrdinal,
            int RequirementCount,
            string RequirementIdPrefix,
            string PatternInstanceIdPrefix,
            string PatternIdPrefix,
            int InitialBudget,
            int MinimumBudget,
            int MaximumBudget,
            int BudgetStep);

        /// <summary>
        /// Authored pressure update preceding one adaptive pattern-review request.
        /// </summary>
        /// <param name="Label">Snapshot label.</param>
        /// <param name="ApplyBeforeRequest">Whether to apply pressure before requesting work.</param>
        /// <param name="UnknownClaimCount">Unknown claim count to observe.</param>
        /// <param name="HasAdditionalContext">Whether additional context was fetched.</param>
        private sealed record PatternBudgetObservation(
            string Label,
            bool ApplyBeforeRequest,
            int UnknownClaimCount,
            bool HasAdditionalContext);

        /// <summary>
        /// Authored queue metadata for applying validated review claims.
        /// </summary>
        /// <param name="QueueItemId">Queue item identity.</param>
        /// <param name="QueueAttempt">Queue attempt number.</param>
        /// <param name="Pass">Execution pass number.</param>
        private sealed record ReviewApplicationInput(
            string QueueItemId,
            int QueueAttempt,
            int Pass);

        /// <summary>
        /// Authored anchor-validation cases for one current diff.
        /// </summary>
        /// <param name="ValidAnchors">Valid anchor set.</param>
        /// <param name="SingleAnchor">Single valid anchor.</param>
        /// <param name="UnknownAnchors">Unknown anchor set.</param>
        /// <param name="UnknownDiffId">Unknown diff identity.</param>
        private sealed record DiffAnchorInput(
            IReadOnlyList<string> ValidAnchors,
            IReadOnlyList<string> SingleAnchor,
            IReadOnlyList<string> UnknownAnchors,
            string UnknownDiffId);

        /// <summary>
        /// Authored pass metadata for normalized pattern-review persistence.
        /// </summary>
        /// <param name="RecordedAt">Pass completion timestamp.</param>
        /// <param name="PassSummary">Pass summary.</param>
        private sealed record NormalizedPersistenceInput(
            DateTimeOffset RecordedAt,
            string PassSummary);

        /// <summary>
        /// Authored pressure observations and optional model cap for adaptive issue-review budgets.
        /// </summary>
        /// <param name="Label">Snapshot label.</param>
        /// <param name="ApplyBeforeSnapshot">Whether to apply pressure before the snapshot.</param>
        /// <param name="UnknownClaimCount">Unknown claim count to observe.</param>
        /// <param name="RejectedClaimCount">Rejected claim count to observe.</param>
        /// <param name="ContextFetchCount">Context fetch count to observe.</param>
        /// <param name="PromptTokenLimit">Optional model prompt-token limit.</param>
        private sealed record IssueBudgetObservation(
            string Label,
            bool ApplyBeforeSnapshot,
            int UnknownClaimCount,
            int RejectedClaimCount,
            int ContextFetchCount,
            int? PromptTokenLimit);

        /// <summary>
        /// Authored runtime review identities, queue metadata, and completion time.
        /// </summary>
        /// <param name="Branch">Workspace branch.</param>
        /// <param name="BaseBranch">Diff base branch.</param>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="ReplacementEvidenceCaptureId">Replacement evidence capture identity.</param>
        /// <param name="CompletedAt">Review completion timestamp.</param>
        /// <param name="Model">Review model identity.</param>
        /// <param name="QueueItemId">Queue item identity.</param>
        /// <param name="QueueAttempt">Queue attempt number.</param>
        /// <param name="DecisionPass">Decision pass number.</param>
        private sealed record RuntimeIssueReviewInput(
            string Branch,
            string BaseBranch,
            string EvidenceCaptureId,
            string ReplacementEvidenceCaptureId,
            DateTimeOffset CompletedAt,
            string Model,
            string QueueItemId,
            int QueueAttempt,
            int DecisionPass);

        /// <summary>
        /// Authored execution pass and pattern identity for cumulative evidence assessment.
        /// </summary>
        /// <param name="Branch">Workspace branch.</param>
        /// <param name="BaseBranch">Diff base branch.</param>
        /// <param name="Pass">Execution pass number.</param>
        /// <param name="PatternId">Pattern identity.</param>
        private sealed record ExecutionPatternAssessmentInput(
            string Branch,
            string BaseBranch,
            int Pass,
            string PatternId);

        /// <summary>
        /// Authored durable attempt identities and mutation facts for issue grounding.
        /// </summary>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="NoOpCompletedAt">No-op attempt completion timestamp.</param>
        /// <param name="ChangedDiffDigest">Changed diff digest.</param>
        /// <param name="ExpandedIssueId">Expanded issue identity.</param>
        /// <param name="ExpandedFingerprint">Expanded issue fingerprint.</param>
        /// <param name="ExpandedMessage">Expanded issue message.</param>
        /// <param name="AppliedCompletedAt">Applied attempt completion timestamp.</param>
        private sealed record IssueGroundingInput(
            string EvidenceCaptureId,
            DateTimeOffset NoOpCompletedAt,
            string ChangedDiffDigest,
            string ExpandedIssueId,
            string ExpandedFingerprint,
            string ExpandedMessage,
            DateTimeOffset AppliedCompletedAt);

        /// <summary>
        /// Authored identity for one derived issue-evidence capture.
        /// </summary>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="CompletedAt">Optional review completion timestamp.</param>
        private sealed record IssueEvidenceInput(
            string EvidenceCaptureId,
            DateTimeOffset? CompletedAt);

        /// <summary>
        /// Authored identity and completion time for row-scoped issue grounding persistence.
        /// </summary>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="CompletedAt">Review completion timestamp.</param>
        private sealed record RowGroundingInput(
            string EvidenceCaptureId,
            DateTimeOffset CompletedAt);

        /// <summary>
        /// Authored issue catalog, model limits, and package budget for lazy review tools.
        /// </summary>
        /// <param name="FirstIssueOrdinal">First generated issue ordinal.</param>
        /// <param name="IssueCount">Generated issue count.</param>
        /// <param name="IssueIdPrefix">Generated issue identity prefix.</param>
        /// <param name="FingerprintPrefix">Generated fingerprint prefix.</param>
        /// <param name="IssueFilePath">Issue file path.</param>
        /// <param name="FirstIssueLine">First generated issue line.</param>
        /// <param name="IssueCode">Issue code.</param>
        /// <param name="IssueMessage">Issue message.</param>
        /// <param name="IssueCaptureId">Issue capture identity.</param>
        /// <param name="IssueImportId">Issue import identity.</param>
        /// <param name="Source">Issue source.</param>
        /// <param name="CapturedAt">Issue capture timestamp.</param>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="ModelId">Model identity.</param>
        /// <param name="ModelDisplayName">Model display name.</param>
        /// <param name="MaxPromptTokens">Maximum prompt tokens.</param>
        /// <param name="MaxContextWindowTokens">Maximum context-window tokens.</param>
        /// <param name="SpillMaxInlineDiffs">Maximum inline diffs before spill.</param>
        private sealed record LazyReviewInput(
            int FirstIssueOrdinal,
            int IssueCount,
            string IssueIdPrefix,
            string FingerprintPrefix,
            string IssueFilePath,
            int FirstIssueLine,
            string IssueCode,
            string IssueMessage,
            string IssueCaptureId,
            string IssueImportId,
            string Source,
            DateTimeOffset CapturedAt,
            string EvidenceCaptureId,
            string ModelId,
            string ModelDisplayName,
            int MaxPromptTokens,
            int MaxContextWindowTokens,
            int SpillMaxInlineDiffs);

        /// <summary>
        /// Authored capture identity and branch for anchor-repair review.
        /// </summary>
        /// <param name="EvidenceCaptureId">Evidence capture identity.</param>
        /// <param name="Branch">Workspace branch.</param>
        private sealed record AnchorRepairInput(
            string EvidenceCaptureId,
            string Branch);

        /// <summary>
        /// Authored identities and review budget for the deterministic evidence state matrix.
        /// </summary>
        /// <param name="EvidenceAssessmentId">Evidence assessment identity.</param>
        /// <param name="RequirementSetId">Requirement-set identity.</param>
        /// <param name="InputHash">Assessment input hash.</param>
        /// <param name="TransformId">Transform identity.</param>
        /// <param name="TargetId">Target identity.</param>
        /// <param name="ReviewBatchSize">Maximum requirements in the first review batch.</param>
        private sealed record AssessmentStatusInput(
            string EvidenceAssessmentId,
            string RequirementSetId,
            string InputHash,
            string TransformId,
            string TargetId,
            int ReviewBatchSize);

        /// <summary>
        /// Authored source-revision invalidation metadata.
        /// </summary>
        /// <param name="FilePath">Changed file path.</param>
        /// <param name="MaterializedAt">Pattern materialization timestamp.</param>
        /// <param name="MaterializedPassSummary">Materialized pass summary.</param>
        /// <param name="InvalidatedAt">Invalidating pass timestamp.</param>
        /// <param name="InvalidatedPassSummary">Invalidating pass summary.</param>
        private sealed record SourceRevisionInput(
            string FilePath,
            DateTimeOffset MaterializedAt,
            string MaterializedPassSummary,
            DateTimeOffset InvalidatedAt,
            string InvalidatedPassSummary);

        /// <summary>
        /// Authored planner limits and fallback rationale for sequential issue review.
        /// </summary>
        /// <param name="MaxCharacters">Maximum planned characters.</param>
        /// <param name="MaxLocations">Maximum planned locations.</param>
        /// <param name="UnknownExplanation">Fallback unknown-verdict explanation.</param>
        private sealed record SequentialReviewInput(
            int MaxCharacters,
            int MaxLocations,
            string UnknownExplanation);
    }
}
