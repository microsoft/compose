////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_status_scenarios.cs
//
//  Abstract:
//      Authored transform status scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform status test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform status scenario.
        /// </summary>
        private string ExecuteStatusScenario(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<StatusScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "presentation-mapping" => ExecutePresentationMapping(definition),
                "target-entry-tokens" => ExecuteTargetEntryTokens(definition),
                "presentation-read-model" => ExecutePresentationReadModel(testCase),
                "changed-files-ignore-live-git" => ExecuteChangedFilesIgnoreLiveGit(testCase),
                "current-status-terminal-event" => ExecuteCurrentStatusTerminalEvent(testCase),
                "queue-failure-overrides-targets" => ExecuteQueueFailureOverridesTargets(),
                "navigation-content" => ExecuteNavigationContent(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform status operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Exercises dashboard presence through contract-free capture, clearing, and contract authoring.
        /// </summary>
        private string ExecuteNavigationContent(MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = Transform.Create(
                CreateTempDirectory(),
                new TargetCatalog {
                    Targets = [
                        new TargetEntry { Id = fixture.Target.Id, LocalPath = fixture.TargetDirectory }
                    ]
                },
                fixture.Transform.WorkspaceMetadata,
                filterSettings: null);
            transform.SaveRootState();
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var service = new TransformService(fixture.Settings, databasePath: transform.DatabaseFilePath);
            var target = transform.GetFirstTarget();
            var result = new StringBuilder();
            Append("empty");
            var capture = DeserializeAuthoredFileEvidenceCapture(testCase, "capture binary") with {
                TargetId = target.Id
            };
            capture = capture with {
                Changes = [.. capture.Changes.Select(change => change with {
                    Path = Path.GetFullPath(Path.Combine(target.WorkspaceDirectory, change.Path))
                })]
            };
            var paths = capture.Changes.Select(change => change.Path).ToList();
            database.RefreshWorkingCurrentFileDiffs(transform, target, paths, capture, claim: null);
            Append("binary-capture");
            database.RefreshWorkingCurrentFileDiffs(transform, target, paths,
                DeserializeAuthoredFileEvidenceCapture(testCase, "capture cleared") with {
                    TargetId = target.Id
                }, claim: null);
            Append("cleared");
            database.SaveContract(transform,
                TransformContract.Parse(testCase.RequireInput("contract saved").Text));
            Append("saved");
            database.SaveContract(transform,
                TransformContract.Parse(testCase.RequireInput("contract validation").Text),
                expectedDigest: database.LoadContractMetadataOrDefault().Digest);
            Append("findings-without-changes");
            return result.ToString().TrimEnd();
            // Capture page availability after each evidence or contract change.
            void Append(string label)
            {
                var status = service.GetTransformStatus(transform.Id);
                var content = status.Content;
                var review = service.GetTransformReviewPage(transform.Id);
                result.AppendLine(
                    $"{label}: Transform={content.Transform}; Review={content.Review}; " +
                    $"Changes={content.Diff}; Evidence={content.Evidence}; " +
                    $"Findings={review.Findings.Validations.Count}");
            }
        }

        /// <summary>
        /// Verifies that transform-wide queue failure overrides completed target aggregation.
        /// </summary>
        private string ExecuteQueueFailureOverridesTargets()
        {
            var fixture = CreateTransformServiceQueueFixture();
            var service = fixture.Service;
            var transform = fixture.Transform;
            service.InitTransformQueue(transform.Name, "all", parallelDegree: 3);
            while (true) {
                var response = service.ClaimTransformQueue(
                    transform.Name,
                    TransformQueueItemKind.Target,
                    "status-worker");
                if (response.Claim is null) break;
                service.CompleteTransformQueueItem(
                    transform.Name,
                    response.Claim.ItemId,
                    response.Claim.ClaimToken,
                    new TransformQueueCompletionSubmission {
                        SubmissionId = $"status-{response.Claim.TargetId}",
                        Summary = $"Completed {response.Claim.TargetId}."
                    });
            }
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var classification = database.RequestSemanticClassification(transform);
            database.FailReviewQueueInfrastructure(
                transform,
                classification.ItemId,
                "Hierarchy infrastructure failed.");
            var summary = service.GetTransformSummary(transform.Name);
            var targets = service.ListTransformTargets(transform.Name)
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return $"""
                Queue={summary.QueueState.State}
                TransformCurrent={summary.CurrentStatus}; Presentation={summary.StatusPresentation.State}
                TransformSummary={summary.StatusPresentation.Summary}
                Targets={string.Join(",", targets.Select(target =>
                    $"{target.TargetId}:{target.CurrentStatus}:{target.StatusPresentation.State}"))}
                """;
        }

        /// <summary>
        /// Executes the transform and target presentation read model workflow.
        /// </summary>
        private string ExecutePresentationReadModel(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<StatusReadModelInput>("status read input");
            var fixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var summary = fixture.Service.GetTransformSummary(fixture.Transform.Name);
            var results = new StringBuilder();
            results.AppendLine($"TransformRaw={summary.CurrentStatus}");
            AppendStatusPresentation(results, "transform", summary.StatusPresentation);
            foreach (var target in fixture.Service
                .ListTransformTargets(fixture.Transform.Name)
                .OrderBy(target => target.TargetId)) {
                results.AppendLine(
                    $"Target={target.TargetId}; Raw={target.CurrentStatus}; " +
                    $"Decision={target.DecisionKind?.ToString() ?? "none"}; " +
                    $"FailedValidations={target.FailedValidationCount}");
                AppendStatusPresentation(
                    results,
                    $"target:{target.TargetId}",
                    target.StatusPresentation);
            }
            AppendSurfaceParity(results, fixture, summary, input);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes status read model parity across service surfaces.
        /// </summary>
        private static void AppendSurfaceParity(
            StringBuilder results,
            TransformServiceTestFixture fixture,
            TransformSummary summary,
            StatusReadModelInput input)
        {
            var service = fixture.Service;
            var transform = fixture.Transform;
            var targetList = service.ListTransformTargets(transform.Name)
                .OrderBy(target => target.TargetId)
                .ToList();
            var targetProgress = service.GetTransformDashboardTargetProgress(transform.Name);
            var targetPage = service.GetTransformDashboardTargetPage(
                transform.Name,
                new TransformDashboardTargetQuery { Limit = input.TargetLimit });
            var targetDetail = service.GetTransformDashboardTargetDetail(
                transform.Name,
                input.TargetId);
            var summaryJson = JsonSerializer.Serialize(
                summary,
                Settings.DefaultSerializerOptions);
            var targetJson = JsonSerializer.Serialize(
                targetList[0],
                Settings.DefaultSerializerOptions);
            results.AppendLine(
                $"SummaryCurrent={summary.CurrentStatus}; " +
                $"SummaryPresentation={summary.StatusPresentation.State}");
            results.AppendLine($"TargetCount={summary.TargetCount}/{targetProgress.TargetCount}");
            results.AppendLine(
                $"TargetCounts={summary.TargetStatusCounts.Blocked}/" +
                $"{summary.TargetStatusCounts.Completed}/" +
                $"{targetProgress.TargetStatusCounts.Blocked}/" +
                $"{targetProgress.TargetStatusCounts.Completed}");
            results.AppendLine(
                $"SummaryHasCurrentStatus={summaryJson.Contains(
                    "CurrentStatus",
                    StringComparison.Ordinal)}");
            results.AppendLine(
                $"SummaryHasStatusPresentation={summaryJson.Contains(
                    "StatusPresentation",
                    StringComparison.Ordinal)}");
            results.AppendLine(
                $"SummaryHasExecutionStatus={summaryJson.Contains(
                    "ExecutionStatus",
                    StringComparison.Ordinal)}");
            results.AppendLine(
                $"TargetHasCurrentStatus={targetJson.Contains(
                    "CurrentStatus",
                    StringComparison.Ordinal)}");
            results.AppendLine(
                $"TargetHasStatusPresentation={targetJson.Contains(
                    "StatusPresentation",
                    StringComparison.Ordinal)}");
            results.AppendLine(
                $"TargetHasRawPresentation={targetJson.Contains(
                    "\"Presentation\"",
                    StringComparison.Ordinal)}");
            foreach (var target in targetList) {
                var pageTarget = targetPage.Targets.Single(item =>
                    item.TargetId == target.TargetId);
                results.AppendLine(
                    $"Target={target.TargetId}; " +
                    $"Current={target.CurrentStatus}/{pageTarget.CurrentStatus}; " +
                    $"State={target.StatusPresentation.State}/" +
                    $"{pageTarget.StatusPresentation.State}");
            }
            results.AppendLine(
                $"TargetPage={targetPage.PageIndex}/{targetPage.PageCount}; " +
                $"Size={targetPage.PageSize}; Total={targetPage.TotalCount}");
            results.AppendLine(
                $"TargetPageOrder={string.Join(
                    ",",
                    targetPage.Targets.Select(target => target.TargetId))}");
            results.AppendLine(
                $"TargetPatterns={targetPage.Targets.Single(target =>
                target.TargetId == input.TargetId).PatternCount}/" +
                $"{targetDetail.Target.PatternCount}");
        }

        /// <summary>
        /// Executes persisted changed-file status projection with a dirty worktree.
        /// </summary>
        private string ExecuteChangedFilesIgnoreLiveGit(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<StatusChangedFilesInput>("changed files input");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            transform.Name = input.TransformName;
            transform.SaveRootState();
            var service = new TransformService(
                fixture.Settings,
                fixture.Settings.WorkspaceDirectory);
            FileUtils.WriteFile(
                fixture.File("file1.cs"),
                testCase.RequireInput("source dirty-only").Text);
            var summary = service.GetTransformSummary(transform.Id);
            var targets = service.ListTransformTargets(transform.Id)
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var targetPage = service.GetTransformDashboardTargetPage(
                transform.Id,
                new TransformDashboardTargetQuery { Limit = input.TargetLimit });
            var deletePreview = service.DeleteTransform(transform.Id, dryRun: true);
            var results = new StringBuilder();
            results.AppendLine($"Summary.TargetCount={summary.TargetCount}");
            results.AppendLine($"Summary.Progress={summary.ProgressPercentage:0.##}");
            results.AppendLine($"Targets.Count={targets.Count}");
            foreach (var target in targets) {
                var pageTarget = targetPage.Targets.Single(item =>
                    item.TargetId == target.TargetId);
                results.AppendLine(
                    $"Target.{target.TargetId}.ChangedFileCount={target.ChangedFileCount}; " +
                    $"PageChangedFileCount={pageTarget.ChangedFileCount}; " +
                    $"Progress={target.ProgressPercentage:0.##}/" +
                    $"{pageTarget.ProgressPercentage:0.##}");
            }
            results.AppendLine(
                $"DeletePreview.ChangedFileCount={deletePreview.ChangedFileCount}");
            results.AppendLine($"DeletePreview.WouldDelete={deletePreview.WouldDelete}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes active status projection with a historical terminal event.
        /// </summary>
        private string ExecuteCurrentStatusTerminalEvent(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<StatusTerminalEventInput>("terminal event input");
            var fixture = CreateTransformServiceQueueFixture();
            var service = fixture.Service;
            var transform = fixture.Transform;
            service.InitTransformQueue(
                transform.Name,
                input.QueueSelector,
                parallelDegree: input.ParallelDegree);
            var alphaClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                input.Worker);
            var authoredEvent = testCase.DeserializeInput<TransformEventEmitOptions>("terminal event");
            new TransformEventSink(transform).Emit(
                input.EventKind,
                authoredEvent with {
                    IterationId = transform.QueueState.IterationId,
                    QueueItemId = alphaClaim.Claim.ItemId,
                    QueueAttempt = alphaClaim.Claim.Attempt
                });
            var summary = service.GetTransformSummary(transform.Name);
            var targetPage = service.GetTransformDashboardTargetPage(
                transform.Name,
                testCase.DeserializeInput<TransformDashboardTargetQuery>("target query"));
            var events = service.GetTransformDashboardEventPage(
                transform.Name,
                testCase.DeserializeInput<TransformEventQuery>("event query"));
            var insights = service.GetTransformDashboardEventInsights(transform.Name).Insights;
            var alpha = targetPage.Targets.FirstOrDefault(target =>
                target.TargetId == input.TargetId);
            var alphaEvents = events.Events
                .Where(transformEvent => transformEvent.TargetId == input.TargetId)
                .OrderBy(transformEvent => transformEvent.Sequence)
                .ToList();
            var results = new StringBuilder();
            results.AppendLine(
                $"TransformCurrent={summary.CurrentStatus}; " +
                $"Presentation={summary.StatusPresentation.State}");
            results.AppendLine(
                $"LatestSelection={insights?.LatestSelectedTargetCount ?? 0}/" +
                $"{insights?.LatestCatalogTargetCount ?? 0}");
            results.AppendLine(
                $"Targets={string.Join(
                    ",",
                    targetPage.Targets
                        .Select(target => target.TargetId)
                        .OrderBy(targetId => targetId, StringComparer.OrdinalIgnoreCase))}");
            results.AppendLine(
                $"AlphaCurrent={alpha?.CurrentStatus.ToString() ?? "missing"}; " +
                $"AlphaPresentation={alpha?.StatusPresentation.State ?? "missing"}");
            results.AppendLine(
                $"AlphaEvents={string.Join(
                    ",",
                    alphaEvents.Select(transformEvent =>
                        $"{transformEvent.Kind}:{transformEvent.Status}:" +
                        $"{transformEvent.Summary}"))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes authored transform and target presentation mappings.
        /// </summary>
        private string ExecutePresentationMapping(StatusScenarioDefinition definition)
        {
            var results = new StringBuilder();
            foreach (var item in definition.Cases) {
                switch (item.Kind?.Trim().ToLowerInvariant()) {
                    case "transform":
                        AppendStatusPresentation(
                            results,
                            item.Label,
                            TransformStatusPresentations.ForTransform(
                                ParseEnum<BackgroundTaskStatus>(item.CurrentStatus),
                                item.Counts,
                                item.FailedValidationCount,
                                item.IssueEvidenceAttentionCount,
                                item.DegradedFileEvidenceCount));
                        break;
                    case "unavailable":
                        AppendStatusPresentation(
                            results,
                            item.Label,
                            TransformStatusPresentations.StatusUnavailable(item.Diagnostic));
                        break;
                    case "target":
                        AppendStatusPresentation(
                            results,
                            item.Label,
                            TransformStatusPresentations.ForTarget(
                                ParseEnum<BackgroundTaskStatus>(item.CurrentStatus),
                                ParseEnum<ExecutionDecisionKind>(item.Decision),
                                item.FailedValidationCount,
                                item.IssueEvidenceAttentionCount,
                                item.FileEvidenceDegraded));
                        break;
                    default:
                        throw new InvalidDataException(
                            $"Unsupported transform status case kind `{item.Kind}`.");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes authored target status entry projections.
        /// </summary>
        private static string ExecuteTargetEntryTokens(StatusScenarioDefinition definition)
        {
            var timestamp = DateTime.Parse(
                definition.Timestamp,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal);
            var results = new StringBuilder();
            foreach (var item in definition.Cases) {
                var entry = item.Kind?.Trim().ToLowerInvariant() switch {
                    "execution-state" => TransformTargetStatusEntry.FromExecutionState(
                        "target",
                        new TargetExecutionState {
                            CompletedAt = item.CompletedAt ? timestamp : null,
                            CompletedPassCount = item.CompletedPassCount,
                            DecisionKind = ParseNullableEnum<ExecutionDecisionKind>(item.Decision),
                            DecisionTags = item.Tags
                        }),
                    "queue-item" => TransformTargetStatusEntry.FromQueueItem(
                        CreateQueueItem("target", item.QueueStatus, timestamp)),
                    _ => throw new InvalidDataException(
                        $"Unsupported target status entry kind `{item.Kind}`.")
                };
                results.AppendLine(
                    $"{item.Label}: Status={entry.Status}; Raw={entry.ToBackgroundTaskStatus()}; " +
                    $"Decision={entry.DecisionKind?.ToString() ?? "none"}; " +
                    $"Tags={string.Join(",", entry.Tags)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends stable status presentation fields.
        /// </summary>
        private static void AppendStatusPresentation(
            StringBuilder results,
            string label,
            TransformStatusPresentation presentation)
        {
            results.AppendLine(
                $"{label}: State={presentation.State}; Label={presentation.Label}; " +
                $"Tone={presentation.Tone}; Icon={presentation.Icon}; " +
                $"Raw={presentation.RawStatus}; Summary={presentation.Summary}");
        }

        /// <summary>
        /// Creates one queue item state for status projection.
        /// </summary>
        private static TransformQueueItemState CreateQueueItem(
            string targetId,
            string status,
            DateTime timestamp) =>
            new() {
                ItemId = $"{targetId}-{status}",
                TargetId = targetId,
                Status = status,
                ClaimedAt = status is TransformQueueItemStatus.Claimed ? timestamp : null,
                CompletedAt = status is TransformQueueItemStatus.Done ? timestamp : null,
                FailedAt = status is TransformQueueItemStatus.Blocked or TransformQueueItemStatus.Failed
                    ? timestamp
                    : null
            };

        /// <summary>
        /// Parses one required authored enum value.
        /// </summary>
        private static T ParseEnum<T>(string value)
            where T : struct, Enum =>
            Enum.TryParse<T>(value, ignoreCase: true, out var result)
                ? result
                : throw new InvalidDataException(
                    $"Unknown {typeof(T).Name} value `{value}`.");

        /// <summary>
        /// Parses one optional authored enum value.
        /// </summary>
        private static T? ParseNullableEnum<T>(string value)
            where T : struct, Enum =>
            string.IsNullOrWhiteSpace(value) ? null : ParseEnum<T>(value);

        /// <summary>
        /// Authored transform status scenario definition.
        /// </summary>
        private sealed record StatusScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets ordered status cases.
            /// </summary>
            public List<StatusScenarioCase> Cases { get; init; } = [];
            /// <summary>
            /// Gets the authored queue timestamp.
            /// </summary>
            public string Timestamp { get; init; }
        }

        /// <summary>
        /// Authored status read model selectors and limits.
        /// </summary>
        /// <param name="TargetId">The selected target identifier.</param>
        /// <param name="TargetLimit">The target result limit.</param>
        private sealed record StatusReadModelInput(string TargetId, int TargetLimit);

        /// <summary>
        /// Authored changed-files status fixture inputs.
        /// </summary>
        /// <param name="TransformName">The transform name.</param>
        /// <param name="TargetLimit">The target result limit.</param>
        private sealed record StatusChangedFilesInput(string TransformName, int TargetLimit);

        /// <summary>
        /// Authored terminal-event status inputs.
        /// </summary>
        /// <param name="QueueSelector">The queue selector.</param>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="Worker">The worker identifier.</param>
        /// <param name="EventKind">The terminal event kind.</param>
        /// <param name="TargetId">The target identifier.</param>
        private sealed record StatusTerminalEventInput(
            string QueueSelector,
            int ParallelDegree,
            string Worker,
            string EventKind,
            string TargetId);

        /// <summary>
        /// One authored transform status case.
        /// </summary>
        private sealed record StatusScenarioCase
        {
            /// <summary>
            /// Gets the stable output label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets the status case kind.
            /// </summary>
            public string Kind { get; init; }
            /// <summary>
            /// Gets the current execution status.
            /// </summary>
            public string CurrentStatus { get; init; }
            /// <summary>
            /// Gets the execution decision.
            /// </summary>
            public string Decision { get; init; }
            /// <summary>
            /// Gets target status counts.
            /// </summary>
            public TransformTargetStatusCounts Counts { get; init; }
            /// <summary>
            /// Gets failed validation count.
            /// </summary>
            public int FailedValidationCount { get; init; }
            /// <summary>
            /// Gets issue evidence attention count.
            /// </summary>
            public int IssueEvidenceAttentionCount { get; init; }
            /// <summary>
            /// Gets degraded file evidence count.
            /// </summary>
            public int DegradedFileEvidenceCount { get; init; }
            /// <summary>
            /// Gets whether target file evidence is degraded.
            /// </summary>
            public bool FileEvidenceDegraded { get; init; }
            /// <summary>
            /// Gets an unavailable-state diagnostic.
            /// </summary>
            public string Diagnostic { get; init; }
            /// <summary>
            /// Gets whether execution completed-at is populated.
            /// </summary>
            public bool CompletedAt { get; init; }
            /// <summary>
            /// Gets completed pass count.
            /// </summary>
            public int CompletedPassCount { get; init; }
            /// <summary>
            /// Gets execution decision tags.
            /// </summary>
            public List<string> Tags { get; init; } = [];
            /// <summary>
            /// Gets queue status.
            /// </summary>
            public string QueueStatus { get; init; }
        }
    }
}
