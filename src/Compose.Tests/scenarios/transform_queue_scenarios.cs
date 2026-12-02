////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_queue_scenarios.cs
//
//  Abstract:
//      Authored queue workflow scenarios.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform queue test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored queue scenario.
        /// </summary>
        private async Task<string> ExecuteQueueScenarioAsync(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<QueueScenarioDefinition>();
            if (!string.IsNullOrWhiteSpace(definition.Operation)) {
                return await ExecuteQueueServiceScenarioAsync(testCase);
            }
            return await ExecuteQueueDefinitionAsync(definition);
        }

        /// <summary>
        /// Executes one queue scenario definition.
        /// </summary>
        private async Task<string> ExecuteQueueDefinitionAsync(QueueScenarioDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition, nameof(definition));
            if (!string.Equals(definition.Fixture, "queue-service", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException($"Unsupported queue fixture `{definition.Fixture}`.");
            }
            var fixture = CreateTransformServiceQueueFixture(
                parallelDegree: definition.ParallelDegree,
                targetCount: definition.TargetCount);
            var services = new Dictionary<string, TransformService>(StringComparer.OrdinalIgnoreCase) {
                ["default"] = fixture.Service
            };
            var claims = new Dictionary<string, TransformQueueClaim>(StringComparer.OrdinalIgnoreCase);
            var steps = new List<string>();
            var runtime = new QueueScenarioRuntime();
            foreach (var step in definition.Steps ?? []) {
                await ExecuteStepAsync(
                    definition,
                    fixture,
                    services,
                    claims,
                    steps,
                    runtime,
                    step);
            }
            var output = new StringBuilder();
            foreach (var observation in definition.Observe ?? ["steps", "queue", "rows"]) {
                AppendObservation(output, fixture, steps, runtime, observation);
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes one authored queue step.
        /// </summary>
        private static async Task ExecuteStepAsync(
            QueueScenarioDefinition definition,
            TransformServiceTestFixture fixture,
            Dictionary<string, TransformService> services,
            Dictionary<string, TransformQueueClaim> claims,
            List<string> results,
            QueueScenarioRuntime runtime,
            QueueScenarioStep step)
        {
            ArgumentNullException.ThrowIfNull(step, nameof(step));
            var service = GetService(fixture, services, step.Service);
            var transformName = fixture.Transform.Name;
            switch (step.Action?.Trim().ToLowerInvariant()) {
                case "mark-all-done":
                    MarkAllDone(fixture);
                    results.Add($"{step.Id}: targets={fixture.Transform.Targets.Count}, decision=done");
                    break;
                case "initialize":
                    var initialized = service.InitTransformQueue(
                        transformName,
                        step.Selector ?? "all",
                        parallelDegree: step.ParallelDegree ?? definition.ParallelDegree);
                    results.Add(FormatResponse(step.Id, initialized));
                    break;
                case "claim":
                    var claimed = service.ClaimTransformQueue(
                        transformName,
                        TransformQueueItemKind.Target,
                        step.Worker ?? step.Id);
                    if (claimed.Claim is not null && !string.IsNullOrWhiteSpace(step.SaveAs)) {
                        claims[step.SaveAs] = claimed.Claim;
                    }
                    results.Add(FormatResponse(step.Id, claimed));
                    break;
                case "complete":
                    var claim = GetClaim(claims, step.Claim);
                    var changedFiles = string.IsNullOrWhiteSpace(step.ChangedFile)
                        ? []
                        : new List<TransformQueueChangedFile> {
                            new() {
                                Path = step.ChangedFile,
                                ChangeType = FileChangeKind.Modified
                            }
                        };
                    var completed = service.CompleteTransformQueueItem(
                        transformName,
                        claim.ItemId,
                        claim.ClaimToken,
                        new TransformQueueCompletionSubmission {
                            SubmissionId = step.SubmissionId ?? $"scenario-{step.Id}",
                            Summary = step.Summary ?? $"Completed {claim.TargetId}.",
                            ChangedFiles = changedFiles,
                            Validation = step.ValidationPassed.HasValue
                                ? new TransformQueueValidationSubmission {
                                    Passed = step.ValidationPassed.Value,
                                    Summary = step.ValidationPassed.Value
                                        ? "Validation passed."
                                        : "Validation failed."
                                }
                                : null
                        },
                        requestFinalClassification: step.RequestFinalClassification);
                    results.Add(FormatResponse(step.Id, completed));
                    break;
                case "fail":
                    var failedClaim = GetClaim(claims, step.Claim);
                    var failed = service.FailTransformQueueItem(
                        transformName,
                        failedClaim.ItemId,
                        failedClaim.ClaimToken,
                        step.Summary ?? $"Failed {failedClaim.TargetId}.",
                        blocked: step.Blocked,
                        requestFinalClassification: step.RequestFinalClassification);
                    results.Add(FormatResponse(step.Id, failed));
                    break;
                case "classification-state":
                    var classification = TransformDatabase.Open(fixture.Transform.DatabaseFilePath)
                        .LoadSemanticClassificationQueueItem(fixture.Transform);
                    results.Add(
                        $"{step.Id}: status={classification.Status}, requested={classification.RequestedGeneration}, "
                        + $"completed={classification.CompletedGeneration}");
                    break;
                case "classification-staleness":
                    var retryable = TransformService.IsRetryableSemanticClassificationStaleness(
                        step.ClaimedGeneration,
                        step.RequestedGeneration,
                        step.MissingClassificationCount,
                        step.InputsChanged);
                    results.Add($"{step.Id}: retryable={retryable}");
                    break;
                case "classification-staleness-integration":
                    results.Add(await RunClassificationStalenessIntegrationAsync(
                        fixture,
                        step.Id));
                    break;
                case "targets-terminal":
                    var allTargetsTerminal = TransformDatabase.Open(fixture.Transform.DatabaseFilePath)
                        .AreAllTargetQueueItemsTerminal(fixture.Transform);
                    results.Add($"{step.Id}: terminal={allTargetsTerminal}");
                    break;
                case "fail-classification":
                    var classificationDatabase = TransformDatabase.Open(fixture.Transform.DatabaseFilePath);
                    var classificationItem = classificationDatabase
                        .LoadSemanticClassificationQueueItem(fixture.Transform);
                    var failedClassification = classificationDatabase
                        .FailReviewQueueInfrastructure(
                            fixture.Transform,
                            classificationItem.ItemId,
                            step.Summary ?? "Classification failed.");
                    results.Add(
                        $"{step.Id}: status={failedClassification.Status}, "
                        + $"requested={failedClassification.RequestedGeneration}, "
                        + $"completed={failedClassification.CompletedGeneration}");
                    break;
                case "claim-storm":
                    results.Add(await RunClaimStormAsync(
                        fixture,
                        step.Id,
                        step.Workers ?? 1));
                    break;
                case "drain":
                    results.Add(await DrainQueueAsync(
                        fixture,
                        step.Id,
                        step.Workers ?? 1));
                    break;
                case "read-write-stress":
                    runtime.ReadWriteStress = RunReadWriteStress(
                        fixture,
                        step);
                    break;
                default:
                    throw new InvalidDataException($"Unsupported queue scenario action `{step.Action}`.");
            }
        }

        /// <summary>
        /// Gets or creates one named service instance.
        /// </summary>
        private static TransformService GetService(
            TransformServiceTestFixture fixture,
            Dictionary<string, TransformService> services,
            string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? "default" : name.Trim();
            if (!services.TryGetValue(name, out var service)) {
                service = fixture.CreateService();
                services[name] = service;
            }
            return service;
        }

        /// <summary>
        /// Reads one required named claim.
        /// </summary>
        private static TransformQueueClaim GetClaim(
            IReadOnlyDictionary<string, TransformQueueClaim> claims,
            string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(name));
            return claims.TryGetValue(name, out var claim)
                ? claim
                : throw new InvalidDataException($"Queue scenario claim `{name}` was not found.");
        }

        /// <summary>
        /// Marks every target terminal before queue initialization.
        /// </summary>
        private static void MarkAllDone(TransformServiceTestFixture fixture)
        {
            var database = fixture.State.Database;
            foreach (var target in fixture.Transform.Targets) {
                database.SetDecisionKind(
                    fixture.Transform,
                    target,
                    new TargetExecutionDecisionUpdate {
                        Decision = ExecutionDecisionKind.Done,
                        Reason = "Already complete."
                    });
                database.SetExecutionTaskTimeline(
                    fixture.Transform,
                    target,
                    completedAt: DateTime.UtcNow);
            }
        }

        /// <summary>
        /// Runs concurrent claim pressure.
        /// </summary>
        private static async Task<string> RunClaimStormAsync(
            TransformServiceTestFixture fixture,
            string id,
            int workerCount)
        {
            var results = new ConcurrentBag<(TransformQueueResponse Response, string Error)>();
            var workers = Enumerable.Range(0, workerCount).Select(index => Task.Run(() => {
                try {
                    results.Add((
                        fixture.CreateService().ClaimTransformQueue(
                            fixture.Transform.Name,
                            TransformQueueItemKind.Target,
                            $"storm-worker-{index:00}"),
                        null));
                }
                catch (Exception exception) {
                    results.Add((null, exception.GetType().Name));
                }
            }));
            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10));
            var claims = results
                .Where(result => result.Response?.Claim is not null)
                .Select(result => result.Response.Claim.ItemId)
                .OrderBy(itemId => itemId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return $"{id}: workers={workerCount}, errors={results.Count(result => result.Error is not null)}, "
                + $"claimed={claims.Count}, unique={claims.Distinct(StringComparer.OrdinalIgnoreCase).Count()}, "
                + $"items={string.Join(",", claims)}";
        }

        /// <summary>
        /// Drains one queue through concurrent workers.
        /// </summary>
        private static async Task<string> DrainQueueAsync(
            TransformServiceTestFixture fixture,
            string id,
            int workerCount)
        {
            var initialRows = ReadRows(fixture.Transform.DatabaseFilePath)
                .ToDictionary(row => row.ItemId, row => row.RowVersion, StringComparer.OrdinalIgnoreCase);
            var services = Enumerable.Range(0, workerCount)
                .Select(_ => fixture.CreateService())
                .ToList();
            foreach (var service in services) {
                _ = service.GetTransform(fixture.Transform.Name);
            }
            var workers = services.Select((service, index) => Task.Run(() => {
                while (true) {
                    var claim = service.ClaimTransformQueue(
                        fixture.Transform.Name,
                        TransformQueueItemKind.Target,
                        $"drain-worker-{index:00}");
                    if (claim.Claim is null) return;
                    service.CompleteTransformQueueItem(
                        fixture.Transform.Name,
                        claim.Claim.ItemId,
                        claim.Claim.ClaimToken,
                        new TransformQueueCompletionSubmission {
                            SubmissionId = $"drain-{claim.Claim.TargetId}",
                            Summary = $"Completed {claim.Claim.TargetId}."
                        });
                }
            }));
            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(15));
            var rows = ReadRows(fixture.Transform.DatabaseFilePath);
            var monotonic = rows.All(row =>
                !initialRows.TryGetValue(row.ItemId, out var previous)
                || row.RowVersion >= previous);
            return $"{id}: workers={workerCount}, rows={rows.Count}, versionsMonotonic={monotonic}";
        }

        /// <summary>
        /// Runs one real semantic generation while a second target requests newer durable work.
        /// </summary>
        private static async Task<string> RunClassificationStalenessIntegrationAsync(
            TransformServiceTestFixture fixture,
            string stepId)
        {
            var service = fixture.Service;
            service.InitTransformQueue(
                fixture.Transform.Name,
                "all",
                parallelDegree: 2);
            var transform = service.GetTransform(fixture.Transform.Name);
            var alphaClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                "alpha-worker").Claim;
            var betaClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                "beta-worker").Claim;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            RecordChangedTarget(
                transform.GetTarget("alpha-api"),
                alphaClaim,
                "alpha.cs",
                "Alpha",
                "public class Alpha { void M() { NewCall(); } }");
            database.MaterializeTargetEditGroups(
                transform,
                transform.GetTarget("alpha-api"),
                claim: alphaClaim);
            database.RequestSemanticClassification(transform, alphaClaim);
            var classificationClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Classification,
                "classification-worker").Claim;
            var alphaEditGroupIds = database.LoadTransformEditGroups(transform)
                .Select(group => group.Id)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            var client = new ScriptedCopilotHost();
            client.OnNextSend(async tools => {
                RecordChangedTarget(
                    transform.GetTarget("beta-worker"),
                    betaClaim,
                    "beta.cs",
                    "Beta",
                    "public class Beta { int Value; void M() { OldCall(); } }");
                database.MaterializeTargetEditGroups(
                    transform,
                    transform.GetTarget("beta-worker"),
                    claim: betaClaim);
                database.RequestSemanticClassification(transform, betaClaim);
                var report = tools.Single(tool => string.Equals(
                    tool.Name,
                    SemanticGroupClassifier.ReportToolName,
                    StringComparison.Ordinal));
                await report.InvokeAsync(new AIFunctionArguments(
                    new Dictionary<string, object> {
                        ["classifications"] = alphaEditGroupIds.Select((id, index) =>
                            (object)new Dictionary<string, object> {
                                ["editGroupId"] = id,
                                ["proposedGroupKey"] = $"alpha-change-{index + 1}",
                                ["proposedGroupLabel"] = $"Alpha change {index + 1}",
                                ["proposedGroupDescription"] = "Classifies the stable alpha edit.",
                                ["changeLabel"] = "Updated alpha",
                                ["rationale"] = "The alpha edit remains current."
                            }).ToArray()
                    }));
            });
            var sink = new TransformEventSink(transform);
            var completed = await TransformService.RunSemanticClassificationGenerationAsync(
                transform,
                classificationClaim,
                client,
                model: null,
                reasoningEffort: null,
                sink,
                logger: null,
                cancellationToken: default);
            var snapshot = database.LoadSemanticClassification(transform);
            var events = database.LoadEventWindow(
                transform,
                new TransformEventQuery { Limit = 100 });
            var nextClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Classification,
                "next-classification-worker").Claim;
            return string.Join(
                Environment.NewLine,
                $"{stepId}: queue={completed.Status} completed={completed.CompletedGeneration} requested={completed.RequestedGeneration}",
                $"persisted={snapshot.State?.Status} classifications={snapshot.Classifications.Count} hierarchyHash={snapshot.State?.HierarchyInputHash ?? "none"}",
                $"events=completedPartial:{events.Events.Count(evt => evt.Kind == TransformEventKinds.Classification.Semantic.Completed && evt.Status == TransformSemanticClassificationState.Partial)},failed:{events.Events.Count(evt => evt.Kind == TransformEventKinds.Classification.Semantic.Failed)}",
                $"nextGeneration={nextClaim?.Generation?.ToString() ?? "none"}");

            void RecordChangedTarget(
                TransformTarget target,
                TransformQueueClaim claim,
                string fileName,
                string className,
                string updatedSource)
            {
                var filePath = Path.Combine(target.WorkspaceDirectory, fileName);
                var originalSource =
                    $"public class {className} {{ void M() {{ OldCall(); }} }}";
                FileUtils.WriteFile(filePath, updatedSource + Environment.NewLine);
                var capture = new TransformFileEvidenceCapture {
                    CaptureId = $"capture-{target.Id}",
                    TargetId = target.Id,
                    Source = "workspace-diff",
                    Status = "captured",
                    CapturedAt = DateTime.UtcNow,
                    Changes = [
                        new TransformFileEvidenceChange {
                            Ordinal = 0,
                            Path = filePath,
                            ChangeType = FileChangeKind.Modified,
                            Diff = $"""
                                diff --git a/{fileName} b/{fileName}
                                --- a/{fileName}
                                +++ b/{fileName}
                                @@ -1 +1 @@
                                -{originalSource}
                                +{updatedSource}
                                """
                        }
                    ]
                };
                database.RecordTargetPass(
                    transform,
                    target,
                    new TargetPassUpdate {
                        Claim = claim,
                        ObservedAt = DateTime.UtcNow,
                        HadChanges = true,
                        PassSummary = $"Updated {target.Id}.",
                        ChangedFiles = [
                            new FileTransform(filePath, FileChangeKind.Modified)
                        ],
                        FileEvidenceCapture = capture,
                        CurrentFileEvidenceCapture = capture
                    });
            }
        }

        /// <summary>
        /// Runs authored concurrent queue readers and writers against lightweight read models.
        /// </summary>
        private static QueueReadWriteStressResult RunReadWriteStress(
            TransformServiceTestFixture fixture,
            QueueScenarioStep step)
        {
            var transform = fixture.Transform;
            var readerCount = Math.Max(1, step.ReaderCount ?? 1);
            var writerCount = Math.Max(1, step.WriterCount ?? 1);
            var readPassCount = Math.Max(1, step.ReadPassCount ?? 1);
            var serviceParallelDegree = Math.Max(1, step.ServiceParallelDegree ?? 1);
            var readerServices = Enumerable.Range(0, readerCount)
                .Select(_ => fixture.CreateService(parallelDegree: serviceParallelDegree))
                .ToList();
            var writerServices = Enumerable.Range(0, writerCount)
                .Select(_ => fixture.CreateService(parallelDegree: serviceParallelDegree))
                .ToList();
            using var cancellation = new CancellationTokenSource();
            using var start = new ManualResetEventSlim(false);
            var readerErrors = new ConcurrentBag<string>();
            var writerErrors = new ConcurrentBag<string>();
            var readIterations = 0;
            var readers = readerServices.Select((service, readerIndex) => Task.Run(() => {
                start.Wait(cancellation.Token);
                for (var pass = 0;
                    pass < readPassCount && !cancellation.IsCancellationRequested;
                    pass++) {
                    AppendReadModelCoherenceError(
                        readerErrors,
                        service,
                        transform,
                        $"reader-{readerIndex:00}",
                        pass);
                    Interlocked.Increment(ref readIterations);
                }
            }, cancellation.Token)).ToList();
            var writers = writerServices.Select((service, writerIndex) => Task.Run(() => {
                try {
                    start.Wait(cancellation.Token);
                    while (!cancellation.IsCancellationRequested) {
                        var claim = service.ClaimTransformQueue(
                            transform.Name,
                            TransformQueueItemKind.Target,
                            $"stress-writer-{writerIndex:00}");
                        if (claim.Claim is null) return;
                        service.CompleteTransformQueueItem(
                            transform.Name,
                            claim.Claim.ItemId,
                            claim.Claim.ClaimToken,
                            CreateCompletionSubmission(
                                "read-write",
                                claim.Claim.TargetId));
                    }
                }
                catch (Exception ex) {
                    writerErrors.Add($"{ex.GetType().Name}:{ex.Message}");
                }
            }, cancellation.Token)).ToList();
            start.Set();
            CompleteWithin(
                Task.WhenAll(readers.Concat(writers)),
                "read/write queue stress",
                cancellation);
            return new QueueReadWriteStressResult(
                readIterations,
                [.. readerErrors],
                [.. writerErrors]);
        }

        /// <summary>
        /// Appends one requested observation.
        /// </summary>
        private static void AppendObservation(
            StringBuilder output,
            TransformServiceTestFixture fixture,
            IReadOnlyList<string> steps,
            QueueScenarioRuntime runtime,
            string observation)
        {
            switch (observation?.Trim().ToLowerInvariant()) {
                case "steps":
                    output.AppendLine("# Steps");
                    foreach (var step in steps) output.AppendLine(step);
                    break;
                case "queue":
                    var summary = fixture.Service.GetTransformSummary(fixture.Transform.Name);
                    output.AppendLine("# Queue");
                    output.AppendLine(
                        $"State={summary.QueueState.State}, Total={summary.QueueState.Counts.Total}, "
                        + $"Pending={summary.QueueState.Counts.Pending}, Claimed={summary.QueueState.Counts.Claimed}, "
                        + $"Done={summary.QueueState.Counts.Done}, Failed={summary.QueueState.Counts.Failed}, "
                        + $"Blocked={summary.QueueState.Counts.Blocked}");
                    break;
                case "rows":
                    output.AppendLine("# Rows");
                    foreach (var row in ReadRows(fixture.Transform.DatabaseFilePath)) {
                        output.AppendLine(
                            $"{row.TargetId}: status={row.Status}, attempt={row.Attempt}, version={row.RowVersion}");
                    }
                    break;
                case "target-groups":
                    output.AppendLine("# Target groups");
                    foreach (var targetGroup in fixture.Service.ListTargetGroups(fixture.Transform.Name)) {
                        output.AppendLine(targetGroup.TargetSelector);
                    }
                    break;
                case "state":
                    var state = TransformDatabase.LoadState(fixture.Transform.StateDirectory);
                    output.AppendLine("# State");
                    output.AppendLine($"HasQueueState={state.QueueState is not null}");
                    output.AppendLine($"HasTargetStatus={state.TargetStatus is not null}");
                    break;
                case "classification":
                    var classification = TransformDatabase.Open(fixture.Transform.DatabaseFilePath)
                        .LoadSemanticClassificationQueueItem(fixture.Transform);
                    output.AppendLine("# Classification");
                    output.AppendLine(
                        $"Status={classification.Status}, Requested={classification.RequestedGeneration}, "
                        + $"Claimed={classification.ClaimedGeneration?.ToString() ?? "none"}, "
                        + $"Completed={classification.CompletedGeneration}");
                    break;
                case "summary":
                    var transformSummary = fixture.Service.GetTransformSummary(fixture.Transform.Name);
                    output.AppendLine("# Summary");
                    output.AppendLine(
                        $"Targets={transformSummary.TargetCount}, Completed={transformSummary.TargetStatusCounts.Completed}, "
                        + $"Failed={transformSummary.TargetStatusCounts.Failed}, Queued={transformSummary.TargetStatusCounts.Queued}");
                    output.AppendLine(
                        $"QueueTotal={transformSummary.QueueState.Counts.Total}, Done={transformSummary.QueueState.Counts.Done}, "
                        + $"Failed={transformSummary.QueueState.Counts.Failed}, Pending={transformSummary.QueueState.Counts.Pending}");
                    break;
                case "read-write-stress":
                    var stress = runtime.ReadWriteStress
                        ?? throw new InvalidDataException(
                            "Queue scenario requested read/write stress output before running the stress step.");
                    var stressRows = QueryQueueRows(fixture.Transform.DatabaseFilePath);
                    output.AppendLine("# Read-write stress");
                    output.AppendLine($"ReadIterations={stress.ReadIterations}");
                    output.AppendLine($"ReaderErrors={stress.ReaderErrors.Count}");
                    output.AppendLine($"WriterErrors={stress.WriterErrors.Count}");
                    output.AppendLine(
                        $"FinalRows=Pending:{stressRows.Count(row => row.Status is TransformQueueItemStatus.Pending)}," +
                        $"Claimed:{stressRows.Count(row => row.Status is TransformQueueItemStatus.Claimed)}," +
                        $"Done:{stressRows.Count(row => row.Status is TransformQueueItemStatus.Done)}");
                    output.AppendLine(
                        $"ReaderErrorTypes={string.Join(",", stress.ReaderErrors
                            .Select(error => error.Split(':')[0])
                            .Distinct()
                            .OrderBy(error => error, StringComparer.OrdinalIgnoreCase))}");
                    output.AppendLine(
                        $"WriterErrorTypes={string.Join(",", stress.WriterErrors
                            .Select(error => error.Split(':')[0])
                            .Distinct()
                            .OrderBy(error => error, StringComparer.OrdinalIgnoreCase))}");
                    break;
                default:
                    throw new InvalidDataException($"Unsupported queue observation `{observation}`.");
            }
        }

        /// <summary>
        /// Formats one queue response without unstable claim tokens.
        /// </summary>
        private static string FormatResponse(
            string id,
            TransformQueueResponse response) =>
            $"{id}: ok={response.Ok}, state={response.State}, parallel={response.Capacity?.Parallelism ?? 0}, "
            + $"active={response.Capacity?.Active ?? 0}, available={response.Capacity?.Available ?? 0}, "
            + $"pending={response.Counts?.Pending ?? 0}, claimed={response.Counts?.Claimed ?? 0}, "
            + $"done={response.Counts?.Done ?? 0}, failed={response.Counts?.Failed ?? 0}, "
            + $"blocked={response.Counts?.Blocked ?? 0}, target={response.Claim?.TargetId ?? response.TargetId ?? "none"}";

        /// <summary>
        /// Reads stable queue rows.
        /// </summary>
        private static List<QueueScenarioRow> ReadRows(string databasePath)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT item_id, target_id, status, attempt, row_version
                FROM queue_items
                WHERE target_id IS NOT NULL
                ORDER BY target_id, item_id;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<QueueScenarioRow>();
            while (reader.Read()) {
                rows.Add(new QueueScenarioRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4)));
            }
            return rows;
        }

        /// <summary>
        /// Authored queue scenario definition.
        /// </summary>
        private sealed record QueueScenarioDefinition
        {
            /// <summary>
            /// Gets an optional cross-domain workflow kind.
            /// </summary>
            public string Workflow { get; init; }
            /// <summary>
            /// Gets the fixture kind.
            /// </summary>
            public string Fixture { get; init; }
            /// <summary>
            /// Gets an optional registered queue service operation.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets the target count.
            /// </summary>
            public int TargetCount { get; init; } = 3;
            /// <summary>
            /// Gets queue parallelism.
            /// </summary>
            public int ParallelDegree { get; init; } = 1;
            /// <summary>
            /// Gets scenario steps.
            /// </summary>
            public List<QueueScenarioStep> Steps { get; init; } = [];
            /// <summary>
            /// Gets requested observations.
            /// </summary>
            public List<string> Observe { get; init; } = [];
        }

        /// <summary>
        /// One authored queue operation.
        /// </summary>
        private sealed record QueueScenarioStep
        {
            /// <summary>
            /// Gets the stable step identifier.
            /// </summary>
            public string Id { get; init; }
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Action { get; init; }
            /// <summary>
            /// Gets the service instance name.
            /// </summary>
            public string Service { get; init; }
            /// <summary>
            /// Gets the target selector.
            /// </summary>
            public string Selector { get; init; }
            /// <summary>
            /// Gets the worker name.
            /// </summary>
            public string Worker { get; init; }
            /// <summary>
            /// Gets the claim name to save.
            /// </summary>
            public string SaveAs { get; init; }
            /// <summary>
            /// Gets the claim name to consume.
            /// </summary>
            public string Claim { get; init; }
            /// <summary>
            /// Gets an optional submission identifier.
            /// </summary>
            public string SubmissionId { get; init; }
            /// <summary>
            /// Gets an optional completion summary.
            /// </summary>
            public string Summary { get; init; }
            /// <summary>
            /// Gets an optional changed file path.
            /// </summary>
            public string ChangedFile { get; init; }
            /// <summary>
            /// Gets an optional validation outcome.
            /// </summary>
            public bool? ValidationPassed { get; init; }
            /// <summary>
            /// Gets whether failure should block the target.
            /// </summary>
            public bool Blocked { get; init; }
            /// <summary>
            /// Gets whether a terminal target transition requests final semantic classification.
            /// </summary>
            public bool RequestFinalClassification { get; init; }
            /// <summary>
            /// Gets the classification generation owned by a worker.
            /// </summary>
            public int ClaimedGeneration { get; init; }
            /// <summary>
            /// Gets the latest durable requested classification generation.
            /// </summary>
            public int RequestedGeneration { get; init; }
            /// <summary>
            /// Gets the number of current edit groups missing classifications.
            /// </summary>
            public int MissingClassificationCount { get; init; }
            /// <summary>
            /// Gets whether semantic inputs changed while classification was running.
            /// </summary>
            public bool InputsChanged { get; init; }
            /// <summary>
            /// Gets an optional parallelism override.
            /// </summary>
            public int? ParallelDegree { get; init; }
            /// <summary>
            /// Gets the worker count for concurrent operations.
            /// </summary>
            public int? Workers { get; init; }
            /// <summary>
            /// Gets the number of concurrent read services.
            /// </summary>
            public int? ReaderCount { get; init; }
            /// <summary>
            /// Gets the number of concurrent write services.
            /// </summary>
            public int? WriterCount { get; init; }
            /// <summary>
            /// Gets the read passes performed by each reader.
            /// </summary>
            public int? ReadPassCount { get; init; }
            /// <summary>
            /// Gets per-service queue parallelism during stress.
            /// </summary>
            public int? ServiceParallelDegree { get; init; }
        }

        /// <summary>
        /// Mutable results retained while one authored queue workflow executes.
        /// </summary>
        private sealed class QueueScenarioRuntime
        {
            /// <summary>
            /// Gets or sets the latest read/write stress result.
            /// </summary>
            public QueueReadWriteStressResult ReadWriteStress { get; set; }
        }

        /// <summary>
        /// Stable result from one authored queue read/write stress step.
        /// </summary>
        /// <param name="ReadIterations">Completed read iterations.</param>
        /// <param name="ReaderErrors">Errors observed by concurrent readers.</param>
        /// <param name="WriterErrors">Errors observed by concurrent writers.</param>
        private sealed record QueueReadWriteStressResult(
            int ReadIterations,
            IReadOnlyList<string> ReaderErrors,
            IReadOnlyList<string> WriterErrors);

        /// <summary>
        /// Stable queue row projection.
        /// </summary>
        /// <param name="ItemId">Queue item identifier.</param>
        /// <param name="TargetId">Optional target identifier.</param>
        /// <param name="Status">Persisted queue status.</param>
        /// <param name="Attempt">Claim attempt count.</param>
        /// <param name="RowVersion">Optimistic row version.</param>
        private sealed record QueueScenarioRow(
            string ItemId,
            string TargetId,
            string Status,
            int Attempt,
            int RowVersion);
    }
}
