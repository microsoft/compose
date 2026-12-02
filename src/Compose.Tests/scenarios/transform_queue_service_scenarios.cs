////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_queue_service_scenarios.cs
//
//  Abstract:
//      Tests for transform Queue API state and protocol behavior.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform queue service test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one registered transform queue service operation.
        /// </summary>
        private async Task<string> ExecuteQueueServiceScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "database-api" => ExecuteTransformServiceDatabaseBackedQueueApi(testCase),
                "queued-cancellation" => ExecuteQueuedTargetCancellation(testCase),
                "stale-save-claims" =>
                    ExecuteTransformServiceQueueDbSnapshotPreservesClaimsAcrossStaleSaves(testCase),
                "event-stream" => await ExecuteTransformServiceEventStreamContract(testCase),
                "watcher-missing-directory" =>
                    ExecuteTransformDashboardEventWatcherToleratesMissingDirectory(testCase),
                "watcher-review-invalidation" =>
                    await ExecuteTransformDashboardEventWatcherInvalidatesReviewDecisions(testCase),
                "event-timeline-filters" =>
                    ExecuteTransformDatabaseEventTimelineFilters(testCase),
                "dashboard-agent-groups" =>
                    ExecuteTransformDatabaseDashboardAgentKindGroups(testCase),
                "compact-event-filter" => ExecuteTransformEventSinkCompactEventsFilter(testCase),
                "event-insights" => ExecuteTransformDatabaseEventInsightsProjection(testCase),
                "durable-event-export" =>
                    await ExecuteTransformServiceDurableEventExportContract(testCase),
                "run-continues-after-failure" =>
                    await ExecuteTransformServiceRunContinuesAfterFailedTarget(testCase),
                "run-recovers-lease" =>
                    await ExecuteTransformServiceRunRecoversExpiredQueueLease(testCase),
                "run-rejects-active" =>
                    await ExecuteTransformServiceRunRejectsActiveQueue(testCase),
                "auto-parallelism" =>
                    await ExecuteTransformServiceAutoParallelismCap(testCase),
                "event-live-stream" => ExecuteTransformEventSinkLiveStream(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported queue service operation `{operation}`.")
            };
        }

        /// <summary>
        /// Cancels queued work immediately while target worker capacity is occupied.
        /// </summary>
        private string ExecuteQueuedTargetCancellation(MarkdownScenarioCase testCase)
        {
            var fixture = CreateTransformServiceQueueFixture(parallelDegree: 1, targetCount: 3);
            var service = fixture.Service;
            var transform = fixture.Transform;
            var database = fixture.State.Database;
            service.InitTransformQueue(transform.Id, "all", parallelDegree: 1);
            var claim = service.ClaimTransformQueue(transform.Id, TransformQueueItemKind.Target, "busy-worker").Claim ?? throw new InvalidOperationException("Expected an occupied target worker.");
            var request = testCase.DeserializeInput<TransformCancellationRequest>("queued request") with {
                IterationId = claim.IterationId
            };
            service.RequestCancellation(transform.Id, request);
            var queuedId = request.TargetIds[0];
            var snapshot = LoadTargetExecutionSnapshot(transform.GetTarget(queuedId));
            var results = new StringBuilder();
            results.AppendLine($"QueuedDecision={snapshot.State.DecisionKind}");
            results.AppendLine($"QueuedTags={string.Join(",", snapshot.State.DecisionTags)}");
            results.AppendLine($"QueuedPasses={snapshot.State.CompletedPassCount}");
            var state = database.ExecuteReadSnapshot(() => database.LoadQueueState(transform.Id));
            results.AppendLine($"QueuedStatus={state.Items.Find(item => item.TargetId == queuedId).Status}");
            results.AppendLine($"BusyStatus={state.Items.Find(item => item.ItemId == claim.ItemId).Status}");
            results.AppendLine($"AnotherClaim={service.ClaimTransformQueue(transform.Id, TransformQueueItemKind.Target, "other-worker").Claim is not null}");
            results.AppendLine($"RemainingContainsCanceled={service.GetCancellationContext(transform.Id).TargetIds.Contains(queuedId)}");
            results.AppendLine($"CanceledEvents={fixture.State.Database.LoadEvents(transform, targetId: queuedId).Count(item => item.Kind == TransformEventKinds.Target.Canceled)}");
            service.RequestCancellation(transform.Id, new TransformCancellationRequest {
                IterationId = request.IterationId,
                TargetIds = [claim.TargetId]
            });
            state = database.ExecuteReadSnapshot(() => database.LoadQueueState(transform.Id));
            results.AppendLine($"ClaimedStatusAfterRequest={state.Items.Find(item => item.ItemId == claim.ItemId).Status}");
            results.AppendLine($"ClaimedRequest={fixture.State.Database.LoadCancellation(transform, claim)}");
            service.RequestCancellation(transform.Id, new TransformCancellationRequest {
                IterationId = request.IterationId,
                SkipReview = true
            });
            state = database.ExecuteReadSnapshot(() => database.LoadQueueState(transform.Id));
            var pending = state.Items.Count(item => item.ItemKind == TransformQueueItemKind.Target
                && item.Status == TransformQueueItemStatus.Pending);
            results.AppendLine($"WholeIterationPending={pending}");
            results.AppendLine($"WholeIterationRequest={state.Cancellation}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that DB-backed transforms persist queue transitions in SQLite.
        /// </summary>
        private string ExecuteTransformServiceDatabaseBackedQueueApi(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueDatabaseApiInput>("queue api");
            var tempDir = MaterializeScenarioFiles(testCase);
            var workspaceDir = ResolveAuthoredScenarioPath(
                tempDir,
                input.WorkspacePath,
                "Queue workspace path");
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                tempDir);
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(
                targetsPath,
                JsonSerializer.Serialize(catalog, Settings.DefaultSerializerOptions));
            var settings = new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            };
            var stateRoot = Path.Combine(tempDir, ".compose", "compose");
            TransformService CreateService() => new(settings, stateRoot);
            var seedService = CreateService();
            var createResult = seedService.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("queue contract"));
            var workerA = CreateService();
            var workerB = CreateService();
            var results = new StringBuilder();
            results.AppendLine("# DB-backed Queue");
            AppendDatabaseQueueSummary(results, "Init", workerA.InitTransformQueue(
                createResult.TransformName,
                input.Selector,
                parallelDegree: input.ParallelDegree));
            var alphaClaim = workerB.ClaimTransformQueue(
                createResult.TransformName,
                TransformQueueItemKind.Target,
                input.WorkerA);
            AppendDatabaseQueueSummary(results, "Claim alpha", alphaClaim);
            AppendDatabaseQueueSummary(results, "Capacity exhausted", workerA.ClaimTransformQueue(
                createResult.TransformName,
                TransformQueueItemKind.Target,
                input.WorkerB));
            var alphaComplete = workerB.CompleteTransformQueueItem(
                createResult.TransformName,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>("alpha submission"));
            AppendDatabaseQueueSummary(results, "Complete alpha", alphaComplete);
            AppendDatabaseQueueException(results, "Stale alpha token", () => workerA.FailTransformQueueItem(
                createResult.TransformName,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                input.StaleFailure));
            var betaClaim = workerB.ClaimTransformQueue(
                createResult.TransformName,
                TransformQueueItemKind.Target,
                input.WorkerB);
            AppendDatabaseQueueSummary(results, "Claim beta", betaClaim);
            AppendDatabaseQueueSummary(results, "Block beta", workerA.FailTransformQueueItem(
                createResult.TransformName,
                betaClaim.Claim.ItemId,
                betaClaim.Claim.ClaimToken,
                input.BlockedFailure,
                blocked: input.Blocked));
            AppendDatabaseQueueSummary(results, "Status", LoadQueueResponse(workerB, createResult.TransformName, "status"));
            var reloadService = CreateService();
            var reloaded = reloadService.GetTransform(createResult.TransformName);
            var summary = reloadService.GetTransformSummary(createResult.TransformName);
            results.AppendLine($"QueueState={reloaded.QueueState.State}, Version={reloaded.QueueState.StateVersion}, Items={reloaded.QueueState.Items.Count}");
            results.AppendLine($"QueueCounts=Done:{summary.QueueState.Counts.Done},Blocked:{summary.QueueState.Counts.Blocked},Pending:{summary.QueueState.Counts.Pending}");
            results.AppendLine($"TargetCounts=Completed:{summary.TargetStatusCounts.Completed},Blocked:{summary.TargetStatusCounts.Blocked},Queued:{summary.TargetStatusCounts.Queued}");
            results.AppendLine("# Rows");
            foreach (var row in QueryQueueRows(reloaded.DatabaseFilePath)
                .Where(row => !string.IsNullOrWhiteSpace(row.TargetId))) {
                results.AppendLine(
                    $"{row.TargetId}: status={row.Status}, attempt={row.Attempt}, version={row.RowVersion}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that stale transform snapshots cannot overwrite newer queue claims when saving state back to SQLite.
        /// </summary>
        private string ExecuteTransformServiceQueueDbSnapshotPreservesClaimsAcrossStaleSaves(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueStaleSaveInput>("stale saves");
            var seedServiceFixture = CreateTransformServiceQueueFixture(parallelDegree: input.ParallelDegree);
            var seedService = seedServiceFixture.Service;
            var transform = seedServiceFixture.Transform;
            var workspaceDir = Path.GetDirectoryName(transform.GetTarget("alpha-api").WorkspaceDirectory);
            var tempDir = Path.GetDirectoryName(workspaceDir);
            var stateRoot = Path.GetDirectoryName(Path.GetDirectoryName(transform.StateDirectory));
            TransformService CreateService() => new(new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName),
                ParallelDegree = input.ParallelDegree
            }, stateRoot);
            var staleService = CreateService();
            var queueService = CreateService();
            var results = new StringBuilder();
            results.AppendLine("# DB snapshot claim preservation");
            AppendDatabaseQueueSummary(results, "Init", seedService.InitTransformQueue(
                transform.Name,
                input.Selector,
                parallelDegree: input.ParallelDegree));
            var staleTargetTransform = staleService.GetTransform(transform.Name);
            var staleTarget = staleTargetTransform.GetTarget(input.AlphaTargetId);
            var alphaClaim = queueService.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                input.WorkerA);
            AppendDatabaseQueueSummary(results, "Claim alpha", alphaClaim);
            MarkTargetDone(staleTarget, input.StaleTargetSummary);
            AppendDatabaseQueueSummary(results, "Status after stale target save", LoadQueueResponse(queueService, transform.Name, "status"));
            AppendDatabaseQueueSummary(results, "Complete alpha after stale target save", queueService.CompleteTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>("alpha stale submission")));
            var staleRootTransform = staleService.GetTransform(transform.Name);
            var betaClaim = queueService.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                input.WorkerB);
            AppendDatabaseQueueSummary(results, "Claim beta", betaClaim);
            staleRootTransform.Save();
            AppendDatabaseQueueSummary(results, "Status after stale root save", LoadQueueResponse(queueService, transform.Name, "status"));
            AppendDatabaseQueueSummary(results, "Complete beta after stale root save", queueService.CompleteTransformQueueItem(
                transform.Name,
                betaClaim.Claim.ItemId,
                betaClaim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>("beta stale submission")));
            var state = TransformDatabase.LoadState(transform.StateDirectory);
            var summary = queueService.GetTransformSummary(transform.Name);
            results.AppendLine(
                $"FinalQueue=State:{state.QueueState.State}, Version:{state.QueueState.StateVersion}, Done:{summary.QueueState.Counts.Done}, " +
                $"Claimed:{summary.QueueState.Counts.Claimed}, Pending:{summary.QueueState.Counts.Pending}");
            results.AppendLine(
                $"FinalTargets=Completed:{summary.TargetStatusCounts.Completed}, Queued:{summary.TargetStatusCounts.Queued}, Total:{summary.TargetCount}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests transform-root durable events and the live event stream contract used by agent supervisors.
        /// </summary>
        private async Task<string> ExecuteTransformServiceEventStreamContract(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueEventStreamInput>("event stream");
            var queueLiveStream = new StringWriter();
            var queueServiceFixture = CreateTransformServiceQueueFixture(
                transformEventSinkFactory: (transform, options) => new TransformEventSink(transform, queueLiveStream, options));
            var queueService = queueServiceFixture.Service;
            var queueTransform = queueServiceFixture.Transform;
            var queueInit = queueService.InitTransformQueue(
                queueTransform.Name,
                input.QueueSelector,
                parallelDegree: input.ParallelDegree);
            var queueClaim = queueService.ClaimTransformQueue(
                queueTransform.Name,
                TransformQueueItemKind.Target,
                input.WorkerId);
            queueService.CompleteTransformQueueItem(
                queueTransform.Name,
                queueClaim.Claim.ItemId,
                queueClaim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>("event submission"));
            var runLiveStream = new StringWriter();
            Task executor(
                TransformTarget target,
                bool resume,
                string guidance,
                string patternScope,
                string model,
                TransformQueueClaim queueClaim,
                ILogger logger,
                CancellationToken cancellationToken)
            {
                TransformDatabase.Open(target.Root.DatabaseFilePath).SetAgentSessionId(
                    target.Root,
                    target,
                    input.ExecutorSessionId,
                    queueClaim);
                TransformDatabase.Open(target.Root.DatabaseFilePath).RecordTargetPass(
                    target.Root,
                    target,
                    new TargetPassUpdate {
                        Claim = queueClaim,
                        ObservedAt = DateTime.UtcNow,
                        HadChanges = false,
                        PassSummary = input.PassSummary
                    });
                TransformDatabase.Open(target.Root.DatabaseFilePath).SetDecisionKind(
                    target.Root,
                    target,
                    new TargetExecutionDecisionUpdate {
                        Claim = queueClaim,
                        Decision = ExecutionDecisionKind.Done,
                        Reason = input.DecisionReason
                    });
                return Task.CompletedTask;
            }
            var runServiceFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                transformEventSinkFactory: (transform, options) => new TransformEventSink(transform, runLiveStream, options));
            var runService = runServiceFixture.Service;
            var runTransform = runServiceFixture.Transform;
            await runService.RunTransformAsync(
                runTransform.Name,
                input.RunSelector,
                acceptCriteria: true,
                logger: logger);
            var durableOnlyServiceFixture = CreateTransformServiceQueueFixture();
            var durableOnlyService = durableOnlyServiceFixture.Service;
            var durableOnlyTransform = durableOnlyServiceFixture.Transform;
            durableOnlyService.InitTransformQueue(
                durableOnlyTransform.Name,
                input.DurableSelector,
                parallelDegree: input.ParallelDegree);
            var results = new StringBuilder();
            results.AppendLine($"QueueInitSuccess={queueInit.Ok}");
            AppendTransformEventSummary(results, "queue durable", LoadTransformEvents(queueTransform));
            AppendTransformEventSummary(results, "queue stream", queueLiveStream.ToString());
            AppendTransformEventSummary(results, "run durable", LoadTransformEvents(runTransform));
            AppendTransformEventSummary(results, "run stream", runLiveStream.ToString());
            AppendTransformEventSummary(results, "durable only", LoadTransformEvents(durableOnlyTransform));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that a deleted transform directory cannot crash dashboard watcher creation.
        /// </summary>
        private string ExecuteTransformDashboardEventWatcherToleratesMissingDirectory(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueWatcherInput>("watcher");
            var tempDir = CreateTempDirectory();
            var databasePath = ResolveAuthoredScenarioPath(
                tempDir,
                input.DatabasePath,
                "Queue watcher database path");
            using var dashboard = new TransformDashboardEventWatchHub(
                debounce: TimeSpan.Zero,
                useInProcessNotifications: false);
            using var subscription = dashboard.SubscribeEvents(
                input.Transform,
                databasePath,
                afterSequence: input.AfterSequence,
                read: (_, _) => []);
            var diagnostics = dashboard.GetDiagnostics(input.Transform);
            var results = new StringBuilder();
            results.AppendLine($"StateCount={dashboard.StateCount}");
            results.AppendLine($"Subscribers={diagnostics.SubscriberCount}");
            results.AppendLine($"WatcherGeneration={diagnostics.WatcherGeneration}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that cross-process review decision revisions wake the existing dashboard stream.
        /// </summary>
        private async Task<string> ExecuteTransformDashboardEventWatcherInvalidatesReviewDecisions(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueWatcherInput>("watcher");
            var tempDir = CreateTempDirectory();
            var databasePath = ResolveAuthoredScenarioPath(
                tempDir,
                input.DatabasePath,
                "Queue watcher database path");
            File.WriteAllText(databasePath, input.InitialContent);
            long reviewDecisionRevision = input.InitialReviewDecisionRevision;
            using var dashboard = new TransformDashboardEventWatchHub(
                debounce: TimeSpan.Zero,
                useInProcessNotifications: false);
            using var subscription = dashboard.Subscribe(
                input.Transform,
                databasePath,
                afterSequence: input.AfterSequence,
                read: (_, _) => new TransformDashboardInvalidationRead(
                    [],
                    ProjectionSequence: input.ProjectionSequence,
                    ProjectionRevision: input.ProjectionRevision,
                    ReviewSourceIterationId: input.ReviewSourceIterationId,
                    ReviewDecisionRevision: Interlocked.Read(ref reviewDecisionRevision)));
            var initialReadCompleted = SpinWait.SpinUntil(
                () => dashboard.GetDiagnostics(input.Transform).ReadCount > 0,
                TimeSpan.FromSeconds(input.TimeoutSeconds));
            Interlocked.Exchange(ref reviewDecisionRevision, input.FinalReviewDecisionRevision);
            File.AppendAllText(databasePath, input.AppendedContent);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(input.TimeoutSeconds));
            TransformDashboardInvalidation invalidation = null;
            string readFailure = null;
            try {
                invalidation = await subscription.Reader.ReadAsync(timeout.Token);
            }
            catch (Exception ex) {
                readFailure = ex.GetType().Name;
            }
            var results = new StringBuilder();
            results.AppendLine($"InitialReadCompleted={initialReadCompleted}");
            results.AppendLine($"ReadFailure={readFailure ?? "none"}");
            results.AppendLine($"Kind={invalidation?.Kind ?? "none"}");
            results.AppendLine($"Sequence={invalidation?.Sequence.ToString() ?? "none"}");
            results.AppendLine($"ReviewSourceIteration={invalidation?.ReviewSourceIterationId?.ToString() ?? "none"}");
            results.AppendLine($"ReviewDecisionRevision={invalidation?.ReviewDecisionRevision?.ToString() ?? "none"}");
            results.AppendLine($"Resources={string.Join(",", invalidation?.Resources ?? [])}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests DB-backed transform event sequencing and scope filters.
        /// </summary>
        private string ExecuteTransformDatabaseEventTimelineFilters(
            MarkdownScenarioCase testCase)
        {
            var authoredQueries = testCase.DeserializeInput<QueueTimelineQueries>("timeline queries");
            var transform = CreateEventSinkFixture().Transform;
            var sink = new TransformEventSink(transform);
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("timeline events")) {
                EmitAuthoredEvent(sink, evt);
            }
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var allEvents = database.LoadEvents(transform);
            var iterationAEvents = database.LoadEvents(transform, iterationId: authoredQueries.IterationId);
            var alphaEvents = database.LoadEvents(transform, targetId: authoredQueries.AlphaTarget);
            var firstSequence = allEvents[0].Sequence ?? 0;
            var lastSequence = allEvents[^1].Sequence ?? 0;
            var afterFirstEvents = database.LoadEventsAfter(transform, firstSequence, limit: authoredQueries.AfterLimit);
            var afterFirstBetaEvents = database.LoadEventsAfter(transform, firstSequence, limit: authoredQueries.BetaAfterLimit, targetId: authoredQueries.BetaTarget);
            var recentTwoEvents = database.LoadRecentEvents(transform, limit: authoredQueries.RecentLimit);
            var beforeLastWindow = database.LoadEventWindow(
                transform,
                authoredQueries.Windows["before-last"] with { BeforeSequence = lastSequence });
            var debugWindow = Window("debug");
            var debugPlusWindow = Window("debug-plus");
            var infoWindow = Window("info");
            var infoPlusWindow = Window("info-plus");
            var warningWindow = Window("warning");
            var warningPlusWindow = Window("warning-plus");
            var executionWindow = Window("execution");
            var targetKindWindow = Window("target-kind");
            var evidenceWindow = Window("evidence");
            var governanceWindow = Window("governance");
            var unknownWindow = Window("unknown");
            var promptKindWindow = Window("prompt-kind");
            var validationKindWindow = Window("validation-kind");
            var validationEvidenceWindow = Window("validation-evidence");
            var searchWindow = Window("search");
            var contentSearchWindow = Window("content-search");
            var summaryOnlyContentSearchWindow = Window("summary-search");
            var clampedSmallWindow = Window("clamped-small");
            var clampedLargeWindow = Window("clamped-large");
            EmitAuthoredEvent(
                sink,
                testCase.DeserializeInput<QueueAuthoredEvent>("timeline pass event"));
            var executionKindWindow = Window("execution-kind");
            var passKindWindow = Window("pass-kind");
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("timeline kind events")) {
                EmitAuthoredEvent(sink, evt);
            }
            var toolKindWindow = Window("tool-kind");
            var skillKindWindow = Window("skill-kind");
            var mcpKindWindow = Window("mcp-kind");
            var subagentKindWindow = Window("subagent-kind");
            var results = new StringBuilder();
            AppendTransformEventSummary(results, "all events", FormatTransformEvents(allEvents));
            AppendTransformEventSummary(results, "run 1 events", FormatTransformEvents(iterationAEvents));
            AppendTransformEventSummary(results, "alpha events", FormatTransformEvents(alphaEvents));
            AppendTransformEventSummary(results, "after first limit 2 events", FormatTransformEvents(afterFirstEvents));
            AppendTransformEventSummary(results, "after first beta events", FormatTransformEvents(afterFirstBetaEvents));
            AppendTransformEventSummary(results, "recent two events", FormatTransformEvents(recentTwoEvents));
            AppendTransformEventWindowSummary(results, "before last limit 2 window", beforeLastWindow);
            AppendTransformEventWindowSummary(results, "debug window", debugWindow);
            AppendTransformEventWindowSummary(results, "debug plus window", debugPlusWindow);
            AppendTransformEventWindowSummary(results, "info window", infoWindow);
            AppendTransformEventWindowSummary(results, "info plus window", infoPlusWindow);
            AppendTransformEventWindowSummary(results, "warning window", warningWindow);
            AppendTransformEventWindowSummary(results, "warning plus window", warningPlusWindow);
            AppendTransformEventWindowSummary(results, "execution window", executionWindow);
            AppendTransformEventWindowSummary(results, "target kind window", targetKindWindow);
            AppendTransformEventWindowSummary(results, "evidence window", evidenceWindow);
            AppendTransformEventWindowSummary(results, "governance window", governanceWindow);
            AppendTransformEventWindowSummary(results, "unknown window", unknownWindow);
            AppendTransformEventWindowSummary(results, "prompt kind window", promptKindWindow);
            AppendTransformEventWindowSummary(results, "validation kind window", validationKindWindow);
            AppendTransformEventWindowSummary(results, "validation evidence kind window", validationEvidenceWindow);
            AppendTransformEventWindowSummary(results, "search window", searchWindow);
            AppendTransformEventWindowSummary(results, "content search window", contentSearchWindow);
            AppendTransformEventWindowSummary(results, "summary-only content search window", summaryOnlyContentSearchWindow);
            AppendTransformEventWindowSummary(results, "clamped small window", clampedSmallWindow);
            AppendTransformEventWindowSummary(results, "clamped large window", clampedLargeWindow);
            AppendTransformEventWindowSummary(results, "execution kind window", executionKindWindow);
            AppendTransformEventWindowSummary(results, "pass kind window", passKindWindow);
            AppendTransformEventWindowSummary(results, "tool kind window", toolKindWindow);
            AppendTransformEventWindowSummary(results, "skill kind window", skillKindWindow);
            AppendTransformEventWindowSummary(results, "mcp kind window", mcpKindWindow);
            AppendTransformEventWindowSummary(results, "subagent kind window", subagentKindWindow);
            return results.ToString().TrimEnd();
            TransformEventWindow Window(string name) =>
                database.LoadEventWindow(transform, authoredQueries.Windows[name]);
        }

        /// <summary>
        /// Tests dashboard-facing grouped event-kind filters for agent SDK event families.
        /// </summary>
        private string ExecuteTransformDatabaseDashboardAgentKindGroups(
            MarkdownScenarioCase testCase)
        {
            var transform = CreateEventSinkFixture().Transform;
            var results = new StringBuilder();
            var sink = new TransformEventSink(transform);
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("group events")) {
                EmitAuthoredEvent(sink, evt);
            }
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            foreach (var kind in testCase.DeserializeInput<IReadOnlyList<string>>("group queries")) {
                AppendSummaries(results, database, transform, kind);
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that compact events filter verbose agent telemetry centrally.
        /// </summary>
        private string ExecuteTransformEventSinkCompactEventsFilter(
            MarkdownScenarioCase testCase)
        {
            var defaultTransform = CreateEventSinkFixture().Transform;
            var compactTransform = CreateEventSinkFixture().Transform;
            var defaultSink = new TransformEventSink(defaultTransform);
            var compactSink = new TransformEventSink(
                compactTransform,
                options: new TransformEventSinkOptions {
                    CompactEvents = true
                });
            var cases = testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("compact events");
            foreach (var candidate in cases) {
                EmitAuthoredEvent(defaultSink, candidate);
                EmitAuthoredEvent(compactSink, candidate);
            }
            var defaultEvents = TransformDatabase.Open(defaultTransform.DatabaseFilePath).LoadEvents(defaultTransform);
            var compactEvents = TransformDatabase.Open(compactTransform.DatabaseFilePath).LoadEvents(compactTransform);
            var results = new StringBuilder();
            results.AppendLine("Default:");
            foreach (var evt in defaultEvents) {
                results.AppendLine($"{evt.Kind}|{evt.Status}|{evt.Severity}|{evt.Summary}");
            }
            results.AppendLine("Compact:");
            foreach (var evt in compactEvents) {
                results.AppendLine($"{evt.Kind}|{evt.Status}|{evt.Severity}|{evt.Summary}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests per-run insight persistence, transform aggregation, and filter-independent event windows.
        /// </summary>
        private string ExecuteTransformDatabaseEventInsightsProjection(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueEventInsightsInput>("event insights");
            var transform = CreateEventSinkFixture().Transform;
            var sink = new TransformEventSink(transform);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            void RecordInterval(
                long iterationId,
                string phase,
                DateTimeOffset iterationStartedAt,
                int startMs,
                int completedMs) =>
                database.UpdateEventInsights(
                    transform,
                    iterationId,
                    new TransformEventInsightInterval(
                        phase,
                        iterationStartedAt.AddMilliseconds(startMs),
                        iterationStartedAt.AddMilliseconds(completedMs)));
            var iterationOneStart = testCase.DeserializeInput<TransformEvent>("iteration one start");
            var iterationOneStartedAt = iterationOneStart.Timestamp;
            database.AppendEvent(transform, iterationOneStart);
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("first insight events")) {
                EmitAuthoredEvent(sink, evt);
            }
            foreach (var interval in testCase.DeserializeInput<IReadOnlyList<QueueInsightIntervalInput>>("first insight intervals")) {
                RecordInterval(interval.IterationId, interval.Phase, iterationOneStartedAt, interval.StartMs, interval.CompletedMs);
            }
            var first = database.LoadEventInsights(transform.Id);
            foreach (var interval in testCase.DeserializeInput<IReadOnlyList<QueueInsightIntervalInput>>("completed insight intervals")) {
                RecordInterval(interval.IterationId, interval.Phase, iterationOneStartedAt, interval.StartMs, interval.CompletedMs);
            }
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("completed insight events")) {
                EmitAuthoredEvent(sink, evt);
            }
            database.UpdateEventInsights(transform, iterationId: input.FirstIterationId);
            var second = database.LoadEventInsights(transform.Id);
            database.LoadEventWindow(
                transform,
                testCase.DeserializeInput<TransformEventQuery>("review insight query"));
            var reviewFilterInsights = database.LoadEventInsights(transform.Id);
            database.LoadEventWindow(
                transform,
                testCase.DeserializeInput<TransformEventQuery>("missing insight query"));
            var missingFilterInsights = database.LoadEventInsights(transform.Id);
            var iterationTwoStart = testCase.DeserializeInput<TransformEvent>("iteration two start");
            var iterationTwoStartedAt = iterationTwoStart.Timestamp;
            database.AppendEvent(transform, iterationTwoStart);
            var priorModelContextsPruned =
                CountEventModelContexts(transform.DatabaseFilePath, input.FirstIterationId) == 0;
            foreach (var evt in testCase.DeserializeInput<IReadOnlyList<QueueAuthoredEvent>>("second insight events")) {
                EmitAuthoredEvent(sink, evt);
            }
            foreach (var interval in testCase.DeserializeInput<IReadOnlyList<QueueInsightIntervalInput>>("second insight intervals")) {
                RecordInterval(interval.IterationId, interval.Phase, iterationTwoStartedAt, interval.StartMs, interval.CompletedMs);
            }
            var reset = database.LoadEventInsights(transform.Id);
            var reloaded = database.LoadEventInsights(transform.Id);
            database.UpdateEventInsights(
                transform,
                iterationId: input.FirstIterationId,
                new TransformEventInsightInterval(
                    TransformEventInsightInterval.ExecutionPhase,
                    iterationOneStartedAt,
                    iterationOneStartedAt.AddMilliseconds(input.StaleIntervalCompletedMs)));
            var afterStaleIteration = database.LoadEventInsights(transform.Id);
            EmitAuthoredEvent(
                sink,
                testCase.DeserializeInput<QueueAuthoredEvent>("second classification event"));
            database.UpdateEventInsights(transform, iterationId: input.SecondIterationId);
            var beforeStaleProjection = database.LoadEventInsights(transform.Id);
            database.UpdateEventInsightsCurrentProjection(transform, iterationId: input.FirstIterationId);
            var afterStaleProjection = database.LoadEventInsights(transform.Id);
            database.UpdateEventInsightsCurrentProjection(transform, iterationId: input.SecondIterationId);
            var afterCurrentProjection = database.LoadEventInsights(transform.Id);
            var results = new StringBuilder();
            AppendEventInsightsSummary(results, "first checkpoint", first);
            AppendEventInsightsSummary(results, "second checkpoint", second);
            AppendEventInsightsSummary(results, "review-filter window", reviewFilterInsights);
            AppendEventInsightsSummary(results, "empty-search window", missingFilterInsights);
            AppendEventInsightsSummary(results, "new run aggregate", reset);
            AppendEventInsightsSummary(results, "reloaded aggregate", reloaded);
            AppendEventInsightsSummary(results, "stale run aggregate", afterStaleIteration);
            results.AppendLine(
                $"stale projection ignored: {beforeStaleProjection.ClassifiedFileCount == afterStaleProjection.ClassifiedFileCount}");
            results.AppendLine(
                $"current projection revision advanced: {afterCurrentProjection.UpdatedAt > afterStaleProjection.UpdatedAt}");
            results.AppendLine($"prior model contexts pruned: {priorModelContextsPruned}");
            var timelineStart = input.TimelineStart;
            var union = TransformEventInsightTimeline.Apply(
                new TransformEventInsights {
                    TransformId = input.TimelineTransformId,
                    IterationId = input.FirstIterationId,
                    IterationStartedAt = timelineStart,
                    IterationCompletedAt = timelineStart.AddMilliseconds(input.TimelineCompletedMs),
                    UpdatedAt = timelineStart.AddMilliseconds(input.TimelineCompletedMs),
                    WallClockMs = input.TimelineWallClockMs
                },
                [.. testCase.DeserializeInput<IReadOnlyList<QueueInsightIntervalInput>>("timeline insight intervals")
                    .Select(interval => new TransformEventInsightInterval(
                        interval.Phase,
                        timelineStart.AddMilliseconds(interval.StartMs),
                        timelineStart.AddMilliseconds(interval.CompletedMs)))]);
            results.AppendLine(
                $"overlap union: phases={union.ExecutionMs}/{union.ReviewMs}/{union.OtherMs}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends stable scalar fields from one event insights projection.
        /// </summary>
        private static void AppendEventInsightsSummary(
            StringBuilder results,
            string label,
            TransformEventInsights insights)
        {
            results.AppendLine(
                $"{label}: iteration={insights?.IterationId}, iterations={insights?.IterationCount}, executions={insights?.TargetExecutionCount}, passes={insights?.PassCount}, latestMsNonNegative={insights?.LatestIterationWallClockMs >= 0}, through={insights?.LastEventSequence}, " +
                $"events={insights?.EventCount}, classificationEvents={insights?.ClassificationEventCount}, warnings={insights?.WarningCount}, errors={insights?.ErrorCount}, " +
                $"turns={insights?.AssistantTurnCount}, prompts={insights?.PromptCount}, models={insights?.ModelCallCount}, modelMs={insights?.ModelDurationMs}, " +
                $"tokens={insights?.InputTokens + insights?.OutputTokens}, tools={insights?.ToolCallCount}, " +
                $"subagents={insights?.SubagentCount}, skills={insights?.SkillInvocationCount}, mcpTools={insights?.McpToolCallCount}, edits={insights?.EditCount}, " +
                $"validations={insights?.ValidationCount}, phases={insights?.ExecutionMs}/{insights?.ReviewMs}, otherNonNegative={insights?.OtherMs >= 0}, " +
                $"requested={insights?.RequestedModel}/{insights?.RequestedReasoningEffort ?? "none"}, " +
                $"models=[{string.Join(";", insights?.ModelUsage.Select(model => $"{model.Model}:{model.ReasoningEffort ?? "unknown"}:{model.CallCount}:{model.DurationMs}:{model.InputTokens + model.OutputTokens}:{model.AiCredits:0.####}") ?? [])}], " +
                $"classification={insights?.ClassifiedFileCount}/{insights?.DiffCount}/+{insights?.AddedLineCount}/-{insights?.DeletedLineCount}/" +
                $"{insights?.EditGroupCount}/{insights?.CorrelationEdgeCount}/{insights?.MatchedIssueCount}/{insights?.UnmatchedIssueCount}, " +
                $"issues={insights?.ResolvedIssueCount}/{insights?.UnresolvedIssueCount}/{insights?.UnverifiedIssueCount}");
        }

        /// <summary>
        /// Counts temporary model contexts retained for one transform iteration.
        /// </summary>
        private static long CountEventModelContexts(string databasePath, long iterationId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM event_model_contexts
                WHERE iteration_id = $iteration_id;
                """;
            command.Parameters.AddWithValue("$iteration_id", iterationId);
            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>
        /// Emits one candidate event for event filtering tests.
        /// </summary>
        private static void EmitAuthoredEvent(
            TransformEventSink sink,
            QueueAuthoredEvent evt)
        {
            var options = evt.Options;
            if (evt.RepeatCount > 0) {
                var repeated = new string(evt.RepeatCharacter, evt.RepeatCount);
                options = options with {
                    Summary = options.Summary?.Replace("{repeat}", repeated, StringComparison.Ordinal),
                    Reason = options.Reason?.Replace("{repeat}", repeated, StringComparison.Ordinal),
                    Content = options.Content?.Replace("{repeat}", repeated, StringComparison.Ordinal)
                };
            }
            sink.Emit(evt.Kind, options);
        }

        /// <summary>
        /// Tests immutable iteration identity and DB-backed durable event export windows.
        /// </summary>
        private async Task<string> ExecuteTransformServiceDurableEventExportContract(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueDurableExportInput>("durable export");
            var targetIterations = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var currentDiffsBeforePass = new List<string>();
            Task executor(TransformTarget target, bool resume, string guidance, string patternScope, string model, TransformQueueClaim queueClaim, ILogger logger, CancellationToken cancellationToken)
            {
                var targetIteration = targetIterations.GetValueOrDefault(target.Id) + 1;
                targetIterations[target.Id] = targetIteration;
                var currentDiffCount = TransformDatabase.Open(target.Root.DatabaseFilePath)
                    .LoadTransformCurrentFileDiffs(target.Root, includePatchContent: false)
                    .Count(file => string.Equals(file.TargetId, target.Id, StringComparison.OrdinalIgnoreCase));
                currentDiffsBeforePass.Add($"{target.Id}-v{targetIteration}:{currentDiffCount}");
                MarkTargetDone(
                    target,
                    $"Durable event target {target.Id} completed.",
                    $"{target.Id}-v{targetIteration}",
                    queueClaim);
                return Task.CompletedTask;
            }
            var serviceFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: 1);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var dryRun = await service.RunTransformAsync(
                transform.Name,
                input.FirstSelector,
                dryRun: true,
                logger: logger);
            var firstIteration = await service.RunTransformAsync(
                transform.Name,
                input.FirstSelector,
                acceptCriteria: true,
                logger: logger);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var afterFirst = database.LoadTargetExecutionSnapshots(
                    service.GetTransform(transform.Id),
                    [input.FirstTargetId, input.SecondTargetId])
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var secondIteration = await service.RunTransformAsync(
                transform.Name,
                input.SecondSelector,
                acceptCriteria: true,
                logger: logger);
            var afterSecond = database.LoadTargetExecutionSnapshots(
                    service.GetTransform(transform.Id),
                    [input.FirstTargetId, input.SecondTargetId])
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var thirdIteration = await service.RunTransformAsync(
                transform.Name,
                input.FirstSelector,
                acceptCriteria: true,
                logger: logger);
            var afterThird = database.LoadTargetExecutionSnapshots(
                    service.GetTransform(transform.Id),
                    [input.FirstTargetId, input.SecondTargetId])
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var currentDiffs = database.LoadTransformCurrentFileDiffs(
                service.GetTransform(transform.Id),
                includePatchContent: true);
            var transformInsights = database.LoadEventInsights(transform.Id);
            var allWindow = database.LoadEventWindow(transform, new TransformEventQuery { Limit = input.EventLimit });
            var firstIterationWindow = database.LoadEventWindow(transform, new TransformEventQuery {
                IterationId = firstIteration.IterationId,
                Limit = input.EventLimit
            });
            var secondIterationWindow = database.LoadEventWindow(transform, new TransformEventQuery {
                IterationId = secondIteration.IterationId,
                Limit = input.EventLimit
            });
            var afterFirstIterationWindow = database.LoadEventWindow(transform, new TransformEventQuery {
                AfterSequence = firstIterationWindow.LastSequence,
                Limit = input.EventLimit
            });
            var betaTargetWindow = database.LoadEventWindow(transform, new TransformEventQuery {
                IterationId = secondIteration.IterationId,
                TargetId = input.SecondTargetId,
                Limit = input.EventLimit
            });
            var searchWindow = database.LoadEventWindow(transform, new TransformEventQuery {
                Search = input.Search,
                Limit = input.EventLimit
            });
            var results = new StringBuilder();
            AppendServiceIterationSummary(results, "Dry run", dryRun);
            AppendServiceIterationSummary(results, "First iteration", firstIteration);
            AppendServiceIterationSummary(results, "Second iteration", secondIteration);
            AppendServiceIterationSummary(results, "Third iteration", thirdIteration);
            results.AppendLine(
                $"After first: alpha=iteration{afterFirst[input.FirstTargetId].State.IterationId}/passes{afterFirst[input.FirstTargetId].State.CompletedPassCount}, " +
                $"beta=iteration{afterFirst[input.SecondTargetId].State.IterationId?.ToString() ?? "none"}/passes{afterFirst[input.SecondTargetId].State.CompletedPassCount}");
            results.AppendLine(
                $"After second: alpha=iteration{afterSecond[input.FirstTargetId].State.IterationId}/passes{afterSecond[input.FirstTargetId].State.CompletedPassCount}, " +
                $"beta=iteration{afterSecond[input.SecondTargetId].State.IterationId}/passes{afterSecond[input.SecondTargetId].State.CompletedPassCount}");
            results.AppendLine(
                $"After third: alpha=iteration{afterThird[input.FirstTargetId].State.IterationId}/passes{afterThird[input.FirstTargetId].State.CompletedPassCount}, " +
                $"beta=iteration{afterThird[input.SecondTargetId].State.IterationId}/passes{afterThird[input.SecondTargetId].State.CompletedPassCount}");
            results.AppendLine($"Current diffs before pass: {string.Join(", ", currentDiffsBeforePass)}");
            results.AppendLine(
                $"Current diffs: {string.Join(", ", currentDiffs.OrderBy(file => file.TargetId).Select(file => $"{file.TargetId}=iteration{file.IterationId}:{file.DiffDigest}"))}");
            results.AppendLine(
                $"Transform insights: iterations={transformInsights.IterationCount}, passes={transformInsights.PassCount}, " +
                $"events={transformInsights.EventCount}, files={transformInsights.ClassifiedFileCount}, " +
                $"diffs={transformInsights.DiffCount}, lines=+{transformInsights.AddedLineCount}/-{transformInsights.DeletedLineCount}");
            AppendTransformEventWindowSummary(results, "all durable events", allWindow);
            AppendTransformEventWindowSummary(results, "first iteration events", firstIterationWindow);
            AppendTransformEventWindowSummary(results, "second iteration events", secondIterationWindow);
            AppendTransformEventWindowSummary(results, "after first iteration events", afterFirstIterationWindow);
            AppendTransformEventWindowSummary(results, "second iteration beta target events", betaTargetWindow);
            AppendTransformEventWindowSummary(results, "search iteration events", searchWindow);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that the direct run scheduler refills capacity after one target fails instead of waiting
        /// for the whole initial batch to finish before claiming more work.
        /// </summary>
        private async Task<string> ExecuteTransformServiceRunContinuesAfterFailedTarget(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueRunFailureInput>("run failure");
            var gammaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var alphaObservedGamma = false;
            async Task executor(
                TransformTarget target,
                bool resume,
                string guidance,
                string patternScope,
                string model,
                TransformQueueClaim queueClaim,
                ILogger logger,
                CancellationToken cancellationToken)
            {
                if (string.Equals(target.Id, input.WaitingTarget, StringComparison.OrdinalIgnoreCase)) {
                    var completed = await Task.WhenAny(
                        gammaStarted.Task,
                        Task.Delay(TimeSpan.FromSeconds(input.TimeoutSeconds), cancellationToken));
                    alphaObservedGamma = completed == gammaStarted.Task;
                    MarkTargetDone(target, input.WaitingSummary, queueClaim: queueClaim);
                    return;
                }
                if (string.Equals(target.Id, input.FailingTarget, StringComparison.OrdinalIgnoreCase)) {
                    throw new InvalidOperationException(input.Failure);
                }
                if (string.Equals(target.Id, input.RefillTarget, StringComparison.OrdinalIgnoreCase)) {
                    gammaStarted.TrySetResult();
                    MarkTargetDone(target, input.RefillSummary, queueClaim: queueClaim);
                    return;
                }
                throw new InvalidOperationException($"Unexpected target `{target.Id}`.");
            }
            var serviceFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: input.ParallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var iterationResult = await service.RunTransformAsync(
                transform.Name,
                input.Selector,
                acceptCriteria: true,
                logger: logger);
            var queueSummary = LoadQueueResponse(service, transform.Name, "summary");
            var results = new StringBuilder();
            results.AppendLine($"AlphaObservedGamma={alphaObservedGamma}");
            AppendServiceIterationSummary(results, "Run", iterationResult);
            AppendServiceQueueSummary(results, "Queue", queueSummary);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that run startup recovers expired queue leases from prior runs before proceeding.
        /// </summary>
        private async Task<string> ExecuteTransformServiceRunRecoversExpiredQueueLease(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueLeaseRecoveryInput>("lease recovery");
            Task executor(
                TransformTarget target,
                bool resume,
                string guidance,
                string patternScope,
                string model,
                TransformQueueClaim queueClaim,
                ILogger logger,
                CancellationToken cancellationToken)
            {
                MarkTargetDone(target, $"Target {target.Id} completed after lease recovery.", queueClaim: queueClaim);
                return Task.CompletedTask;
            }
            var serviceFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: input.ParallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var init = service.InitTransformQueue(transform.Name, input.Selector, parallelDegree: input.ParallelDegree);
            var alphaClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, input.WorkerId);
            var freshStatus = LoadQueueResponse(service, transform.Name, "fresh status");
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var leaseCheckStartedAt = DateTime.UtcNow;
            var initialLeaseExpiry = leaseCheckStartedAt.AddMinutes(5);
            database.UpdateQueueState(
                service.GetTransform(transform.Name),
                queue => queue with {
                    Items = [.. queue.Items.Select(item =>
                        item.ItemId == alphaClaim.Claim.ItemId
                            ? item with {
                                LeaseExpiresAt = initialLeaseExpiry,
                                LastHeartbeatAt = leaseCheckStartedAt
                            }
                            : item)]
});
            var beforeExpiry = service.ReconcileAbandonedIteration(
                transform.Name,
                leaseCheckStartedAt.AddMinutes(1));
            var extendedLeaseExpiry = leaseCheckStartedAt.AddMinutes(10);
            database.UpdateQueueState(
                service.GetTransform(transform.Name),
                queue => queue with {
                    Items = [.. queue.Items.Select(item =>
                        item.ItemId == alphaClaim.Claim.ItemId
                            ? item with {
                                LeaseExpiresAt = extendedLeaseExpiry,
                                LastHeartbeatAt = leaseCheckStartedAt.AddMinutes(4)
                            }
                            : item)]
});
            var oldExpiry = service.ReconcileAbandonedIteration(
                transform.Name,
                initialLeaseExpiry);
            var beforeExpiryWaits = !beforeExpiry.Recovered
                && beforeExpiry.NextCheckAt == initialLeaseExpiry;
            var extendedLeaseRescheduled = !oldExpiry.Recovered
                && oldExpiry.NextCheckAt == extendedLeaseExpiry;
            database.UpdateQueueState(
                service.GetTransform(transform.Name),
                queue => queue with {
                    Items = [.. queue.Items.Select(item =>
                        item.ItemId == alphaClaim.Claim.ItemId
                            ? item with {
                                IterationId = input.StaleIterationId,
                                LeaseExpiresAt = input.LeaseExpiresAt,
                                LastHeartbeatAt = input.LastHeartbeatAt
                            }
                            : item)]
});
            var expiredStatus = LoadQueueResponse(service, transform.Name, "expired status");
                var sequenceBeforeRecovery = database.LoadLastEventSequence(transform.Id);
                var durableRecovery = database.ReconcileAbandonedIteration(
                    service.GetTransform(transform.Name),
                    input.StaleWriteObservedAt);
                var sequenceBeforePublication = database.LoadLastEventSequence(transform.Id);
                var unpublishedStart = service.InitTransformQueue(
                    transform.Name,
                    input.Selector,
                    parallelDegree: input.ParallelDegree);
                var publishedRecovery = service.ReconcileAbandonedIteration(
                    transform.Name,
                    input.StaleWriteObservedAt);
                var sequenceAfterPublication = database.LoadLastEventSequence(transform.Id);
                var publishedEvents = database.LoadEventWindow(
                    service.GetTransform(transform.Name),
                    new TransformEventQuery { Limit = input.EventLimit });
                var leaseExpiredEvent = publishedEvents.Events.Single(evt =>
                    evt.Kind is TransformEventKinds.Queue.Item.LeaseExpired);
                using var leaseAttributes = JsonDocument.Parse(leaseExpiredEvent.AttributesJson);
                var repeatedRecovery = service.ReconcileAbandonedIteration(
                    transform.Name,
                    input.StaleWriteObservedAt);
                var sequenceAfterRetry = database.LoadLastEventSequence(transform.Id);
                var durableRecoveryAwaitedPublication = durableRecovery.Recovered
                    && durableRecovery.RequiresFinalization
                    && !durableRecovery.TerminalEventExists
                    && sequenceBeforePublication == sequenceBeforeRecovery;
                var unpublishedRecoveryBlocksNextIteration = !unpublishedStart.Ok
                    && unpublishedStart.Diagnostics.Any(diagnostic =>
                        diagnostic.Code is "queue-recovery-pending");
                var recoveryLeaseProvenanceRetained =
                    leaseAttributes.RootElement.GetProperty("claimedBy").GetString()
                        == input.WorkerId
                    && leaseAttributes.RootElement.GetProperty("leaseExpiresAt").GetDateTime()
                        == input.LeaseExpiresAt
                    && leaseAttributes.RootElement.GetProperty("lastHeartbeatAt").GetDateTime()
                        == input.LastHeartbeatAt;
                var recoveryPublicationIdempotent = !publishedRecovery.Recovered
                    && publishedRecovery.RequiresFinalization
                    && !publishedRecovery.TerminalEventExists
                    && !repeatedRecovery.Recovered
                    && !repeatedRecovery.RequiresFinalization
                    && repeatedRecovery.TerminalEventExists
                    && sequenceAfterPublication > sequenceBeforePublication
                    && sequenceAfterRetry == sequenceAfterPublication;
                var run = await service.RunTransformAsync(
                    transform.Name,
                    input.Selector,
                acceptCriteria: true,
                logger: logger);
            var staleWriteRejected = false;
            try {
                database.RecordTargetPass(
                    transform,
                    transform.GetTarget(input.TargetId),
                    new TargetPassUpdate {
                        Claim = alphaClaim.Claim,
                        ObservedAt = input.StaleWriteObservedAt,
                        PassSummary = input.StaleWriteSummary
                    });
            }
            catch (InvalidOperationException) {
                staleWriteRejected = true;
            }
            var staleClassificationRejected = false;
            try {
                database.MaterializeTargetEditGroups(
                    transform,
                    transform.GetTarget(input.TargetId),
                    claim: alphaClaim.Claim);
            }
            catch (InvalidOperationException) {
                staleClassificationRejected = true;
            }
            var staleSemanticRequestRejected = false;
            try {
                database.RequestSemanticClassification(transform, alphaClaim.Claim);
            }
            catch (InvalidOperationException) {
                staleSemanticRequestRejected = true;
            }
            var finalStatus = LoadQueueResponse(service, transform.Name, "final status");
            var events = TransformDatabase.Open(service.GetTransform(transform.Name).DatabaseFilePath)
                .LoadEventWindow(
                    service.GetTransform(transform.Name),
                    new TransformEventQuery { Limit = input.EventLimit });
            var pendingFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: input.ParallelDegree);
            pendingFixture.Service.InitTransformQueue(
                pendingFixture.Transform.Name,
                input.Selector,
                parallelDegree: input.ParallelDegree);
            var pendingState = pendingFixture.Service.GetTransform(
                pendingFixture.Transform.Name).QueueState;
            var pendingDeadline = pendingState.UpdatedAt.Value.Add(
                TransformQueueStateSemantics.ClaimLeaseDuration);
            var pendingBeforeDeadline = pendingFixture.Service.ReconcileAbandonedIteration(
                pendingFixture.Transform.Name,
                pendingDeadline.AddMilliseconds(-1));
            var pendingAtDeadline = pendingFixture.Service.ReconcileAbandonedIteration(
                pendingFixture.Transform.Name,
                pendingDeadline);
            var pendingQueueWaits = !pendingBeforeDeadline.Recovered
                && pendingBeforeDeadline.NextCheckAt == pendingDeadline;
            var pendingQueueFaultsAfterInactivity = pendingAtDeadline.Recovered
                && pendingAtDeadline.Items.Count == 3
                && pendingFixture.Service.GetTransform(pendingFixture.Transform.Name)
                    .QueueState.Items.All(item =>
                        item.Status is not TransformQueueItemStatus.Pending
                            and not TransformQueueItemStatus.Claimed);
            var malformedFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: input.ParallelDegree);
            malformedFixture.Service.InitTransformQueue(
                malformedFixture.Transform.Name,
                input.Selector,
                parallelDegree: input.ParallelDegree);
            var malformedClaim = malformedFixture.Service.ClaimTransformQueue(
                malformedFixture.Transform.Name,
                TransformQueueItemKind.Target,
                input.WorkerId);
            var malformedDatabase = TransformDatabase.Open(
                malformedFixture.Transform.DatabaseFilePath);
            malformedDatabase.UpdateQueueState(
                malformedFixture.Service.GetTransform(malformedFixture.Transform.Name),
                queue => queue with {
                    Items = [.. queue.Items.Select(item =>
                        item.ItemId == malformedClaim.Claim.ItemId
                            ? item with { LeaseExpiresAt = null }
                            : item)]
});
            var malformedState = malformedFixture.Service.GetTransform(
                malformedFixture.Transform.Name).QueueState;
            var malformedDeadline = malformedState.UpdatedAt.Value.Add(
                TransformQueueStateSemantics.ClaimLeaseDuration);
            var malformedRecovery = malformedFixture.Service.ReconcileAbandonedIteration(
                malformedFixture.Transform.Name,
                malformedDeadline);
            var missingLeaseFaultsAfterInactivity = malformedRecovery.Recovered
                && malformedRecovery.Items.Count == 3;
            var results = new StringBuilder();
            AppendDatabaseQueueSummary(results, "Init", init);
            AppendDatabaseQueueSummary(results, "Claim alpha", alphaClaim);
            AppendDatabaseQueueSummary(results, "Fresh status", freshStatus);
            results.AppendLine($"BeforeExpiryWaits={beforeExpiryWaits}");
            results.AppendLine($"ExtendedLeaseRescheduled={extendedLeaseRescheduled}");
            AppendDatabaseQueueSummary(results, "Expired read-only status", expiredStatus);
            results.AppendLine($"DurableRecoveryAwaitedPublication={durableRecoveryAwaitedPublication}");
            results.AppendLine($"UnpublishedRecoveryBlocksNextIteration={unpublishedRecoveryBlocksNextIteration}");
            results.AppendLine($"RecoveryLeaseProvenanceRetained={recoveryLeaseProvenanceRetained}");
            results.AppendLine($"RecoveryPublicationIdempotent={recoveryPublicationIdempotent}");
            AppendServiceIterationSummary(results, "Run after recovery", run);
            results.AppendLine($"ExpiredWorkerWriteRejected={staleWriteRejected}");
            results.AppendLine($"ExpiredWorkerClassificationRejected={staleClassificationRejected}");
            results.AppendLine($"ExpiredWorkerSemanticRequestRejected={staleSemanticRequestRejected}");
            results.AppendLine($"PendingQueueWaits={pendingQueueWaits}");
            results.AppendLine($"PendingQueueFaultsAfterInactivity={pendingQueueFaultsAfterInactivity}");
            results.AppendLine($"MissingLeaseFaultsAfterInactivity={missingLeaseFaultsAfterInactivity}");
            AppendDatabaseQueueSummary(results, "Final status", finalStatus);
            AppendTransformEventWindowSummary(results, "lease recovery events", events);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that direct run orchestration does not join or replace an already active queue run.
        /// </summary>
        private async Task<string> ExecuteTransformServiceRunRejectsActiveQueue(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueActiveRunInput>("active run");
            var executorCalls = 0;
            Task executor(
                TransformTarget target,
                bool resume,
                string guidance,
                string patternScope,
                string model,
                TransformQueueClaim queueClaim,
                ILogger logger,
                CancellationToken cancellationToken)
            {
                executorCalls++;
                return Task.CompletedTask;
            }
            var serviceFixture = CreateTransformServiceQueueFixture(
                transformTargetExecutor: executor,
                parallelDegree: input.ParallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var initialized = service.InitTransformQueue(
                transform.Name,
                input.InitialSelector,
                parallelDegree: input.ParallelDegree);
            var initialIterationId = service.GetTransform(transform.Id).QueueState.IterationId;
            var rejectedIteration = await service.RunTransformAsync(
                transform.Name,
                input.RunSelector,
                acceptCriteria: true,
                logger: logger);
            var finalQueue = LoadQueueResponse(service, transform.Name, "final status");
            var results = new StringBuilder();
            results.AppendLine($"Initialized={initialized.Ok}");
            results.AppendLine($"InitialIterationId={initialIterationId}");
            AppendServiceIterationSummary(results, "Rejected run", rejectedIteration);
            results.AppendLine($"ExecutorCalls={executorCalls}");
            results.AppendLine($"IterationIdPreserved={service.GetTransform(transform.Id).QueueState.IterationId == initialIterationId}");
            AppendDatabaseQueueSummary(results, "Final queue", finalQueue);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests that auto transform parallelism is capped while explicit parallelism can exceed the auto cap.
        /// </summary>
        private async Task<string> ExecuteTransformServiceAutoParallelismCap(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueParallelismInput>("parallelism");
            var targetCount = input.TargetCount;
            var expectedAuto = Math.Max(1, Math.Min(Environment.ProcessorCount, input.AutoCap));
            var autoServiceFixture = CreateTransformServiceQueueFixture(targetCount: targetCount);
            var autoService = autoServiceFixture.Service;
            var autoTransform = autoServiceFixture.Transform;
            var autoIteration = await autoService.RunTransformAsync(
                autoTransform.Name,
                input.Selector,
                dryRun: true,
                logger: logger);
            var autoQueue = autoService.InitTransformQueue(autoTransform.Name, input.Selector);
            var explicitParallelism = input.ExplicitParallelism;
            var explicitServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: explicitParallelism,
                targetCount: targetCount);
            var explicitService = explicitServiceFixture.Service;
            var explicitTransform = explicitServiceFixture.Transform;
            var explicitIteration = await explicitService.RunTransformAsync(
                explicitTransform.Name,
                input.Selector,
                dryRun: true,
                logger: logger);
            var explicitQueue = explicitService.InitTransformQueue(explicitTransform.Name, input.Selector);
            var results = new StringBuilder();
            results.AppendLine($"DefaultIterationMatchesAutoCap={autoIteration.MaxParallelism == expectedAuto}");
            results.AppendLine($"DefaultQueueMatchesAutoCap={autoQueue.Capacity.Parallelism == expectedAuto}");
            results.AppendLine($"ExplicitIterationCanExceedAutoCap={explicitIteration.MaxParallelism == explicitParallelism}");
            results.AppendLine($"ExplicitQueueCanExceedAutoCap={explicitQueue.Capacity.Parallelism == explicitParallelism}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends a stable summary of transform events for digest comparison.
        /// </summary>
        private static void AppendTransformEventSummary(StringBuilder results, string label, string jsonLines)
        {
            results.AppendLine($"[{label}]");
            var count = 0;
            foreach (var line in jsonLines.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
                var evt = JsonSerializer.Deserialize<TransformEvent>(line, Settings.DefaultSerializerOptions);
                if (evt is null) {
                    continue;
                }
                count++;
                results.Append($"{count}. {evt.Kind}");
                results.Append($" category={evt.Category ?? "unknown"}");
                if (!string.IsNullOrWhiteSpace(evt.Severity) && !string.Equals(evt.Severity, "info", StringComparison.OrdinalIgnoreCase)) {
                    results.Append($" severity={evt.Severity}");
                }
                if (evt.Sequence is not null) {
                    results.Append($" seq={evt.Sequence}");
                }
                if (evt.IterationId is not null) {
                    results.Append($" iteration={evt.IterationId}");
                }
                if (!string.IsNullOrWhiteSpace(evt.TargetId)) {
                    results.Append($" target={evt.TargetId}");
                }
                if (!string.IsNullOrWhiteSpace(evt.QueueItemId)) {
                    results.Append($" item={evt.QueueItemId}");
                }
                if (evt.QueueAttempt is not null) {
                    results.Append($" queueAttempt={evt.QueueAttempt}");
                }
                if (evt.Pass is not null) {
                    results.Append($" pass={evt.Pass}");
                }
                if (!string.IsNullOrWhiteSpace(evt.Decision)) {
                    results.Append($" decision={evt.Decision}");
                }
                if (!string.IsNullOrWhiteSpace(evt.Status)) {
                    results.Append($" status={evt.Status}");
                }
                if (evt.Kind == TransformEventKinds.Agent.ActivityChanged
                    && !string.IsNullOrWhiteSpace(evt.Summary)) {
                    results.Append($" summary={evt.Summary}");
                }
                if (!string.IsNullOrWhiteSpace(evt.Content)) {
                    if (!string.IsNullOrWhiteSpace(evt.Reason)) {
                        results.Append($" reasonLength={evt.Reason.Length}");
                    }
                    results.Append($" contentLength={evt.Content.Length}");
                    results.Append($" contentTruncated={evt.ContentTruncated}");
                    results.Append($" contentHasNewline={evt.Content.Contains('\n')}");
                }
                AppendEventCounts(results, evt);
                results.AppendLine();
            }
            results.AppendLine($"count={count}");
        }

        /// <summary>
        /// Appends a stable summary of a bounded transform event window for digest comparison.
        /// </summary>
        private static void AppendTransformEventWindowSummary(StringBuilder results, string label, TransformEventWindow window)
        {
            AppendTransformEventSummary(results, label, FormatTransformEvents(window.Events));
            results.AppendLine($"hasOlder={window.HasOlder}");
            results.AppendLine($"hasNewer={window.HasNewer}");
            results.AppendLine($"firstSequence={window.FirstSequence}");
            results.AppendLine($"lastSequence={window.LastSequence}");
        }

        /// <summary>
        /// Appends a stable queue response summary for digest comparison.
        /// </summary>
        private static void AppendDatabaseQueueSummary(StringBuilder results, string label, TransformQueueResponse response)
        {
            results.AppendLine($"# {label}");
            results.AppendLine(
                $"Ok={response.Ok}, Operation={response.Operation}, State={response.State}, Version={response.StateVersion}, " +
                $"Parallelism={response.Capacity?.Parallelism ?? 0}, Active={response.Capacity?.Active ?? 0}, Available={response.Capacity?.Available ?? 0}, " +
                $"Pending={response.Counts?.Pending ?? 0}, Claimed={response.Counts?.Claimed ?? 0}, Done={response.Counts?.Done ?? 0}, " +
                $"Failed={response.Counts?.Failed ?? 0}, Blocked={response.Counts?.Blocked ?? 0}, " +
                $"ClaimHealth=Active:{response.ClaimHealth?.ActiveClaimCount ?? 0},Stale:{response.ClaimHealth?.StaleClaimCount ?? 0},Persisted:{response.ClaimHealth?.PersistedClaimCount ?? 0}");
            if (response.Claim is not null) {
                results.AppendLine(
                    $"  Claim: Target={response.Claim.TargetId}, ItemId={response.Claim.ItemId}, " +
                    $"HasToken={!string.IsNullOrWhiteSpace(response.Claim.ClaimToken)}, Attempt={response.Claim.Attempt}");
            }
            if (!string.IsNullOrWhiteSpace(response.ItemId) || !string.IsNullOrWhiteSpace(response.TargetId)) {
                results.AppendLine(
                    $"  Target={response.TargetId ?? "none"}, ItemId={response.ItemId ?? "none"}, Submission={response.SubmissionId ?? "none"}");
            }
            if (!string.IsNullOrWhiteSpace(response.Reason)) {
                results.AppendLine($"  Reason: {response.Reason}");
            }
            if (response.ChangedFiles is { Count: > 0 }) {
                results.AppendLine($"  Changed: {string.Join(",", response.ChangedFiles.Select(Path.GetFileName))}");
            }
            foreach (var diagnostic in response.Diagnostics ?? []) {
                results.AppendLine($"  Diagnostic: {diagnostic.Severity}:{diagnostic.Code}");
            }
        }

        /// <summary>
        /// Appends a stable exception summary for a queue operation.
        /// </summary>
        private static void AppendDatabaseQueueException(StringBuilder results, string label, Action operation)
        {
            results.AppendLine($"# {label}");
            try {
                operation();
                results.AppendLine("  Exception=none");
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or FileNotFoundException) {
                results.AppendLine($"  Exception={ex.GetType().Name}");
                results.AppendLine($"  Message={ex.Message}");
            }
        }

        /// <summary>
        /// Appends stable event count fields when present.
        /// </summary>
        private static void AppendEventCounts(StringBuilder results, TransformEvent evt)
        {
            var attributes = DeserializeEventAttributes(evt.AttributesJson);
            if (attributes.Count == 0) {
                return;
            }
            string[] keys = ["pending", "claimed", "completed", "blocked", "failed"];
            foreach (var key in keys) {
                if (attributes.TryGetValue(key, out var value)) {
                    results.Append($" {key}={value}");
                }
            }
        }

        /// <summary>
        /// Loads durable transform events from SQLite and formats them as JSONL for existing digest helpers.
        /// </summary>
        private static string LoadTransformEvents(Transform transform)
        {
            var events = TransformDatabase.Open(transform.DatabaseFilePath).LoadEvents(transform);
            return FormatTransformEvents(events);
        }

        /// <summary>
        /// Loads event summaries for a dashboard-facing kind group.
        /// </summary>
        private static string[] LoadSummaries(TransformDatabase database, Transform transform, string kind)
        {
            return [.. database.LoadEventWindow(transform, new TransformEventQuery { Kind = kind, Limit = 20 })
                .Events
                .Select(evt => evt.Summary)];
        }

        /// <summary>
        /// Appends grouped event kind summaries for digest output.
        /// </summary>
        private static void AppendSummaries(StringBuilder results, TransformDatabase database, Transform transform, string kind)
        {
            var actual = LoadSummaries(database, transform, kind);
            results.AppendLine($"{kind}: {string.Join(", ", actual)}");
        }

        /// <summary>
        /// Formats transform events as JSONL for existing digest helpers.
        /// </summary>
        private static string FormatTransformEvents(IReadOnlyList<TransformEvent> events)
        {
            return string.Join(
                Environment.NewLine,
                events.Select(evt => JsonSerializer.Serialize(evt, Settings.DefaultSerializerOptions)));
        }

        /// <summary>
        /// Parses compact integer event attributes for stable digest summaries.
        /// </summary>
        private static IReadOnlyDictionary<string, int> DeserializeEventAttributes(string json) =>
            DeserializeIntegerEventAttributes(json);

        /// <summary>
        /// Parses integer event attributes while ignoring string/timestamp breadcrumb fields.
        /// </summary>
        private static IReadOnlyDictionary<string, int> DeserializeIntegerEventAttributes(string json)
        {
            var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) {
                return values;
            }
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) {
                return values;
            }
            foreach (var property in document.RootElement.EnumerateObject()) {
                if (property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetInt32(out var value)) {
                    values[property.Name] = value;
                }
            }
            return values;
        }

        /// <summary>
        /// Marks a test target as completed through DB-backed execution APIs.
        /// </summary>
        private static void MarkTargetDone(
            TransformTarget target,
            string summary,
            string currentVersion = null,
            TransformQueueClaim queueClaim = null)
        {
            TransformFileEvidenceCapture deltaCapture = null;
            TransformFileEvidenceCapture currentCapture = null;
            if (!string.IsNullOrWhiteSpace(currentVersion)) {
                var iterationId = target.Root.QueueState?.IterationId;
                var path = $"{target.Id}.cs";
                var change = new TransformFileEvidenceChange {
                    Ordinal = 0,
                    Path = path,
                    ChangeType = FileChangeKind.Modified,
                    Diff = $"@@ -1 +1 @@\n-old\n+{currentVersion}\n",
                    DiffDigest = currentVersion,
                    AddedLineCount = 1,
                    DeletedLineCount = 1,
                    EvidenceStatus = TransformFileEvidence.StatusCaptured
                };
                deltaCapture = new TransformFileEvidenceCapture {
                    IterationId = iterationId,
                    TargetId = target.Id,
                    Pass = 1,
                    CaptureId = $"pass-{target.Id}-{iterationId}",
                    Source = TransformFileEvidence.SourceWorkspaceDiff,
                    Status = TransformFileEvidence.StatusCaptured,
                    ChangedFileCount = 1,
                    Changes = [change]
                };
                currentCapture = deltaCapture with {
                    CaptureId = $"current-{target.Id}-{iterationId}"
                };
            }
            TransformDatabase.Open(target.Root.DatabaseFilePath).RecordTargetPass(
                target.Root,
                target,
                new TargetPassUpdate {
                    Claim = queueClaim,
                    ObservedAt = DateTime.UtcNow,
                    HadChanges = currentCapture is not null,
                    PassSummary = summary,
                    FileEvidenceCapture = deltaCapture,
                    CurrentFileEvidenceCapture = currentCapture
                });
            new TransformEventSink(target.Root).Emit(
                TransformEventKinds.Target.Pass.Completed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    Pass = 1,
                    Status = "completed",
                    Summary = summary
                });
            TransformDatabase.Open(target.Root.DatabaseFilePath).SetDecisionKind(
                target.Root,
                target,
                new TargetExecutionDecisionUpdate {
                    Claim = queueClaim,
                    Decision = ExecutionDecisionKind.Done,
                    Reason = "Execution drained cleanly."
                });
        }

        /// <summary>
        /// Tests live event mirroring.
        /// </summary>
        private string ExecuteTransformEventSinkLiveStream(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<QueueLiveStreamInput>("live events");
            var transform = CreateEventSinkFixture().Transform;
            var recordingWriter = new OrderedRecordingTextWriter();
            var sink = new TransformEventSink(transform, recordingWriter);
            var emitted = new List<string>();
            foreach (var evt in input.Events) {
                emitted.Add(evt.Summary);
                sink.Emit(input.Kind, evt);
            }
            var liveSummaries = new List<string>();
            var invalidLines = 0;
            foreach (var line in recordingWriter.Written.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
                var evt = JsonSerializer.Deserialize<TransformEvent>(line, Settings.DefaultSerializerOptions);
                if (evt is null || string.IsNullOrWhiteSpace(evt.Kind)) {
                    invalidLines++;
                    continue;
                }
                liveSummaries.Add(evt.Summary);
            }
            var durableSummaries = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadEvents(transform)
                .Select(evt => evt.Summary)
                .ToList();
            var failingTransform = CreateEventSinkFixture().Transform;
            var failingSink = new TransformEventSink(failingTransform, new FailingTextWriter());
            var writerFailureIgnored = true;
            try {
                failingSink.Emit(input.Kind, input.FailureEvent);
            }
            catch (IOException) {
                writerFailureIgnored = false;
            }
            var results = new StringBuilder();
            results.AppendLine($"emitted={emitted.Count}");
            results.AppendLine($"liveLineCount={liveSummaries.Count}");
            results.AppendLine($"invalidJsonlLines={invalidLines}");
            results.AppendLine($"flushCount={recordingWriter.FlushCount}");
            results.AppendLine($"flushPerRecord={recordingWriter.FlushCount == liveSummaries.Count}");
            results.AppendLine($"liveOrderMatchesEmission={liveSummaries.SequenceEqual(emitted)}");
            results.AppendLine($"durableCount={durableSummaries.Count}");
            results.AppendLine($"durableOrderMatchesEmission={durableSummaries.SequenceEqual(emitted)}");
            results.AppendLine($"writerFailureIgnored={writerFailureIgnored}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// An ordered recording live event writer.
        /// </summary>
        private sealed class OrderedRecordingTextWriter : TextWriter
        {
            /// <summary>
            /// Captured event text.
            /// </summary>
            public StringBuilder Written { get; } = new();

            /// <summary>
            /// Flush count.
            /// </summary>
            public int FlushCount { get; private set; }

            /// <inheritdoc/>
            public override Encoding Encoding => Encoding.UTF8;

            /// <inheritdoc/>
            public override void Write(char value) => Written.Append(value);

            /// <inheritdoc/>
            public override void Flush()
            {
                FlushCount++;
            }
        }

        /// <summary>
        /// A failing live event writer.
        /// </summary>
        private sealed class FailingTextWriter : TextWriter
        {
            /// <inheritdoc/>
            public override Encoding Encoding => Encoding.UTF8;

            /// <inheritdoc/>
            public override void Write(char value) =>
                throw new IOException("Live event stream is unavailable.");
        }

        /// <summary>
        /// Authored automatic and explicit queue parallelism inputs.
        /// </summary>
        /// <param name="AutoCap">The automatic parallelism cap.</param>
        /// <param name="TargetCount">The number of targets.</param>
        /// <param name="ExplicitParallelism">The explicit parallelism request.</param>
        /// <param name="Selector">The queue selector.</param>
        private sealed record QueueParallelismInput(
            int AutoCap,
            int TargetCount,
            int ExplicitParallelism,
            string Selector);

        /// <summary>
        /// Authored DB-backed queue setup and transition inputs.
        /// </summary>
        /// <param name="WorkspacePath">The authored workspace path.</param>
        /// <param name="Selector">The queue selector.</param>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="WorkerA">The first worker identifier.</param>
        /// <param name="WorkerB">The second worker identifier.</param>
        /// <param name="StaleFailure">The stale-claim failure reason.</param>
        /// <param name="BlockedFailure">The blocked-target failure reason.</param>
        /// <param name="Blocked">Whether the target failure is blocked.</param>
        private sealed record QueueDatabaseApiInput(
            string WorkspacePath,
            string Selector,
            int ParallelDegree,
            string WorkerA,
            string WorkerB,
            string StaleFailure,
            string BlockedFailure,
            bool Blocked);

        /// <summary>
        /// Authored stale-save queue selectors and worker identities.
        /// </summary>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="Selector">The queue selector.</param>
        /// <param name="WorkerA">The first worker identifier.</param>
        /// <param name="WorkerB">The second worker identifier.</param>
        /// <param name="AlphaTargetId">The alpha target identifier.</param>
        /// <param name="StaleTargetSummary">The stale target summary.</param>
        private sealed record QueueStaleSaveInput(
            int ParallelDegree,
            string Selector,
            string WorkerA,
            string WorkerB,
            string AlphaTargetId,
            string StaleTargetSummary);

        /// <summary>
        /// Authored selectors and identities for durable/live event stream coverage.
        /// </summary>
        /// <param name="QueueSelector">The queue selector.</param>
        /// <param name="RunSelector">The run selector.</param>
        /// <param name="DurableSelector">The durable event selector.</param>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="WorkerId">The worker identifier.</param>
        /// <param name="ExecutorSessionId">The executor session identifier.</param>
        /// <param name="PassSummary">The pass summary.</param>
        /// <param name="DecisionReason">The execution decision reason.</param>
        private sealed record QueueEventStreamInput(
            string QueueSelector,
            string RunSelector,
            string DurableSelector,
            int ParallelDegree,
            string WorkerId,
            string ExecutorSessionId,
            string PassSummary,
            string DecisionReason);

        /// <summary>
        /// Authored selectors, target identities, and event query bounds for durable export.
        /// </summary>
        /// <param name="FirstSelector">The first queue selector.</param>
        /// <param name="SecondSelector">The second queue selector.</param>
        /// <param name="FirstTargetId">The first target identifier.</param>
        /// <param name="SecondTargetId">The second target identifier.</param>
        /// <param name="EventLimit">The event query limit.</param>
        /// <param name="Search">The event search text.</param>
        private sealed record QueueDurableExportInput(
            string FirstSelector,
            string SecondSelector,
            string FirstTargetId,
            string SecondTargetId,
            int EventLimit,
            string Search);

        /// <summary>
        /// One authored event kind and production event payload.
        /// </summary>
        /// <param name="Kind">The event kind.</param>
        /// <param name="Options">The production event payload.</param>
        /// <param name="RepeatCount">The repeated summary length.</param>
        /// <param name="RepeatCharacter">The repeated summary character.</param>
        private sealed record QueueAuthoredEvent(
            string Kind,
            TransformEventEmitOptions Options,
            int RepeatCount,
            char RepeatCharacter);

        /// <summary>
        /// Authored insight iteration identities, timestamps, and timeline bounds.
        /// </summary>
        /// <param name="FirstIterationId">The first iteration identifier.</param>
        /// <param name="SecondIterationId">The second iteration identifier.</param>
        /// <param name="StaleIntervalCompletedMs">The stale interval completion offset.</param>
        /// <param name="TimelineStart">The timeline start timestamp.</param>
        /// <param name="TimelineTransformId">The timeline transform identifier.</param>
        /// <param name="TimelineCompletedMs">The timeline completion offset.</param>
        /// <param name="TimelineWallClockMs">The timeline wall-clock duration.</param>
        private sealed record QueueEventInsightsInput(
            long FirstIterationId,
            long SecondIterationId,
            int StaleIntervalCompletedMs,
            DateTimeOffset TimelineStart,
            string TimelineTransformId,
            int TimelineCompletedMs,
            int TimelineWallClockMs);

        /// <summary>
        /// Authored relative interval for one event-insight phase.
        /// </summary>
        /// <param name="IterationId">The iteration identifier.</param>
        /// <param name="Phase">The event-insight phase.</param>
        /// <param name="StartMs">The interval start offset.</param>
        /// <param name="CompletedMs">The interval completion offset.</param>
        private sealed record QueueInsightIntervalInput(
            long IterationId,
            string Phase,
            int StartMs,
            int CompletedMs);

        /// <summary>
        /// Authored scheduler refill and failure inputs.
        /// </summary>
        /// <param name="WaitingTarget">The waiting target identifier.</param>
        /// <param name="FailingTarget">The failing target identifier.</param>
        /// <param name="RefillTarget">The refill target identifier.</param>
        /// <param name="TimeoutSeconds">The scheduler timeout in seconds.</param>
        /// <param name="WaitingSummary">The waiting target summary.</param>
        /// <param name="Failure">The target failure reason.</param>
        /// <param name="RefillSummary">The refill target summary.</param>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="Selector">The queue selector.</param>
        private sealed record QueueRunFailureInput(
            string WaitingTarget,
            string FailingTarget,
            string RefillTarget,
            int TimeoutSeconds,
            string WaitingSummary,
            string Failure,
            string RefillSummary,
            int ParallelDegree,
            string Selector);

        /// <summary>
        /// Authored expired lease and stale-write inputs.
        /// </summary>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="Selector">The queue selector.</param>
        /// <param name="WorkerId">The worker identifier.</param>
        /// <param name="StaleIterationId">The stale iteration identifier.</param>
        /// <param name="LeaseExpiresAt">The expired lease timestamp.</param>
        /// <param name="LastHeartbeatAt">The last heartbeat timestamp.</param>
        /// <param name="TargetId">The target identifier.</param>
        /// <param name="StaleWriteObservedAt">The stale-write observation timestamp.</param>
        /// <param name="StaleWriteSummary">The stale-write summary.</param>
        /// <param name="EventLimit">The event query limit.</param>
        private sealed record QueueLeaseRecoveryInput(
            int ParallelDegree,
            string Selector,
            string WorkerId,
            long StaleIterationId,
            DateTime LeaseExpiresAt,
            DateTime LastHeartbeatAt,
            string TargetId,
            DateTime StaleWriteObservedAt,
            string StaleWriteSummary,
            int EventLimit);

        /// <summary>
        /// Authored active queue rejection inputs.
        /// </summary>
        /// <param name="ParallelDegree">The requested parallel degree.</param>
        /// <param name="InitialSelector">The initialization selector.</param>
        /// <param name="RunSelector">The run selector.</param>
        private sealed record QueueActiveRunInput(
            int ParallelDegree,
            string InitialSelector,
            string RunSelector);

        /// <summary>
        /// Authored event payloads for live stream mirroring.
        /// </summary>
        /// <param name="Kind">The live stream event kind.</param>
        /// <param name="Events">The mirrored event payloads.</param>
        /// <param name="FailureEvent">The event payload used for writer failure.</param>
        private sealed record QueueLiveStreamInput(
            string Kind,
            IReadOnlyList<TransformEventEmitOptions> Events,
            TransformEventEmitOptions FailureEvent);

        /// <summary>
        /// Authored dashboard watcher paths, revisions, and timeouts.
        /// </summary>
        /// <param name="Transform">The transform name.</param>
        /// <param name="DatabasePath">The transform database path.</param>
        /// <param name="AfterSequence">The initial event sequence.</param>
        /// <param name="InitialContent">The initial database content.</param>
        /// <param name="InitialReviewDecisionRevision">The initial review decision revision.</param>
        /// <param name="ProjectionSequence">The projected event sequence.</param>
        /// <param name="ProjectionRevision">The projected review decision revision.</param>
        /// <param name="ReviewSourceIterationId">The review source iteration identifier.</param>
        /// <param name="FinalReviewDecisionRevision">The final review decision revision.</param>
        /// <param name="AppendedContent">The appended database content.</param>
        /// <param name="TimeoutSeconds">The watcher timeout in seconds.</param>
        private sealed record QueueWatcherInput(
            string Transform,
            string DatabasePath,
            long AfterSequence,
            string InitialContent,
            long InitialReviewDecisionRevision,
            long ProjectionSequence,
            long ProjectionRevision,
            long ReviewSourceIterationId,
            long FinalReviewDecisionRevision,
            string AppendedContent,
            int TimeoutSeconds);

        /// <summary>
        /// Authored event timeline paging, search, and filter queries.
        /// </summary>
        /// <param name="IterationId">The filtered iteration identifier.</param>
        /// <param name="AlphaTarget">The alpha target identifier.</param>
        /// <param name="AfterLimit">The page limit after a sequence.</param>
        /// <param name="BetaAfterLimit">The beta page limit after a sequence.</param>
        /// <param name="BetaTarget">The beta target identifier.</param>
        /// <param name="RecentLimit">The recent event limit.</param>
        /// <param name="Windows">The named event query windows.</param>
        private sealed record QueueTimelineQueries(
            long IterationId,
            string AlphaTarget,
            int AfterLimit,
            int BetaAfterLimit,
            string BetaTarget,
            int RecentLimit,
            IReadOnlyDictionary<string, TransformEventQuery> Windows);
    }
}
