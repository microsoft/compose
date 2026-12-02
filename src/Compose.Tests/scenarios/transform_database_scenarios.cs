////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_database_scenarios.cs
//
//  Abstract:
//      Tests for transform database schema and projection behavior.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Logging;
using Compose.Storage;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Tests
{
    /// <summary>
    /// Executes authored transform database scenarios with isolated test resources.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Runs one authored transform database scenario.
        /// </summary>
        private async Task<string> ExecuteTransformDatabaseScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            if (testCase.Scenario.TryGetProperty("workflow", out _)
                && string.Equals(
                    testCase.RequireString("workflow"),
                    "queue",
                    StringComparison.OrdinalIgnoreCase)) {
                return await ExecuteQueueDefinitionAsync(
                    testCase.Deserialize<QueueScenarioDefinition>());
            }
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "dashboard-snapshot" => TestDashboardReadSnapshotAndNotifications(testCase),
                "issue-correlation-dense" => TestIssueCorrelationScale(testCase),
                "semantic-classification" => TestTransformDatabaseSemanticClassificationPersistence(testCase),
                "whitespace-evidence" => TestBuiltInWhitespaceEvidencePersistsAndSkipsSemanticReview(testCase),
                "issue-correlation-precision" => TestPreciseIssueCorrelation(testCase),
                "issue-correlation-scale" => TestIssueCorrelationScale(testCase),
                "schema-projection" => TestTransformDatabaseSchemaProjectionContract(testCase),
                "queue-classification" => TestTransformQueueClassificationGenerationLifecycle(testCase),
                "user-data-root" => TestTransformUserDataRootPersistsWorkspaceMetadata(testCase),
                "catalog-storage" => TestComposeCatalogStorageProjection(testCase),
                "catalog-delete" => await TestComposeCatalogDeleteRemovesDashboardTransform(testCase),
                "catalog-incompatible" => await TestComposeCatalogListsIncompatibleTransformForCleanup(testCase),
                "compatibility-projection" => TestComposeCatalogCompatibilityProbeProjection(testCase),
                "compatibility-caching" => TestComposeCatalogCompatibilityProbeCaching(testCase),
                "catalog-refresh" => await TestComposeCatalogRefreshesAfterTransformRun(testCase),
                "pending-delete" => await TestComposeCatalogPendingDeleteRetriesStateCleanup(testCase),
                "catalog-reconcile" => TestComposeCatalogReconcilesWithTransformState(testCase),
                "pattern-anchors" => TestTransformPatternChangeAnchors(testCase),
                "pattern-precision" => await TestTransformPatternPrecision(testCase),
                "pattern-target-isolation" => await TestTransformPatternTargetIsolation(testCase),
                "correlation-source-truth" => TestTransformCorrelationSourceOfTruth(testCase),
                "schema-gate" => TestTransformDatabaseSchemaGateAndForeignKeys(testCase),
                "queue-claim" => TestTransformDatabaseQueueClaimOwnership(testCase),
                "hybrid-claim" => TestTransformDatabaseHybridClaimHealth(testCase),
                "target-metadata" => TestTransformDatabaseTargetMetadataAndStatusPrecedence(testCase),
                "decision-tags" => TestTransformDatabaseDecisionTagsAndBatchedSnapshots(testCase),
                "root-metadata-churn" => TestTransformDatabaseRootMetadataChurnDuringQueueExecution(testCase),
                "normalized-read-models" => TestTransformDatabaseNormalizedRowsDriveReadModels(testCase),
                "queue-contention" => TestTransformDatabaseQueueContentionAndCommandRejections(testCase),
                "terminal-ownership" => TestTransformDatabaseTerminalCompletionAndOwnership(testCase),
                "write-boundary" => TestTransformDatabaseWriteBoundaryOverlapMatrix(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform database operation `{operation}`.")
            };
        }

        /// <summary>
        /// Tests dashboard watermarks, event facets, and append notifications as one behavioral contract.
        /// </summary>
        private string TestDashboardReadSnapshotAndNotifications(
            MarkdownScenarioCase testCase)
        {
            var events = testCase.DeserializeInput<List<TransformEvent>>("events");
            var dimensions = testCase.DeserializeInput<Dictionary<string, int>>(
                "dashboard limits");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var writer = TransformDatabase.Open(transform.DatabaseFilePath);
            var baseline = writer.AppendEvent(transform, events[0]);
            var reader = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath);
            long projectionSequence = 0;
            long lastEventSequence = 0;
            reader.ExecuteReadSnapshot(() => {
                projectionSequence = reader.LoadLastEventSequence(transform.Id);
                writer.AppendEvent(transform, events[1]);
                lastEventSequence = reader.LoadLastEventSequence(transform.Id);
                return true;
            });
            using var subscription = TransformEventNotifications.Subscribe(transform.Id);
            var catchUp = reader.LoadEventsAfter(
                transform,
                baseline.Sequence ?? 0,
                limit: dimensions["catchUp"]);
            var notified = writer.AppendEvent(transform, events[2]);
            var receivedNotification = subscription.Reader.TryRead(out var received)
                && received.Sequence == notified.Sequence;
            var eventFacetValueCount = dimensions["eventFacetValues"];
            var facetTemplate = testCase.DeserializeInput<TransformEvent>("facet template");
            for (var index = 0; index < eventFacetValueCount; index++) {
                writer.AppendEvent(transform, new TransformEvent {
                    Kind = $"{facetTemplate.Kind}.{index:D2}",
                    TargetId = $"{facetTemplate.TargetId}-{index:D2}",
                    Category = $"{facetTemplate.Category}-{index:D2}",
                    Severity = $"{facetTemplate.Severity}-{index:D2}",
                    Summary = $"{facetTemplate.Summary} {index}."
                });
            }
            var facets = reader.LoadDashboardEventFacets(transform.Id);
            var invalidationEvents =
                testCase.DeserializeInput<List<TransformEvent>>("invalidation events");
            var contractInvalidation =
                TransformService.CreateTransformDashboardInvalidation(invalidationEvents[0]);
            var results = new StringBuilder();
            results.AppendLine($"Baseline={baseline.Sequence}");
            results.AppendLine($"BaselineAgent={reader.LoadEvents(transform).Single(evt => evt.Sequence == baseline.Sequence).AgentId}");
            results.AppendLine($"Projection={projectionSequence}");
            results.AppendLine($"SnapshotThrough={lastEventSequence}");
            results.AppendLine($"CommittedThrough={reader.LoadLastEventSequence(transform.Id)}");
            results.AppendLine($"Atomic={projectionSequence == lastEventSequence}");
            results.AppendLine($"CatchUpCount={catchUp.Count} CatchUpSequence={catchUp.Single().Sequence}");
            results.AppendLine($"Notification={receivedNotification}");
            results.AppendLine($"KindFacetCount={facets.Kinds.Count}");
            results.AppendLine($"KindOtherCount={facets.KindOtherCount}");
            results.AppendLine($"KindsTruncated={facets.KindsTruncated}");
            results.AppendLine($"TargetFacetCount={facets.Targets.Count} Other={facets.TargetOtherCount} Truncated={facets.TargetsTruncated}");
            results.AppendLine($"CategoryFacetCount={facets.Categories.Count} Other={facets.CategoryOtherCount} Truncated={facets.CategoriesTruncated}");
            results.AppendLine($"SeverityFacetCount={facets.Severities.Count} Other={facets.SeverityOtherCount} Truncated={facets.SeveritiesTruncated}");
            results.AppendLine($"ContractResources={string.Join(",", contractInvalidation.Resources.Order())}");
            var insightEvent = writer.AppendEvent(transform, events[3]);
            var atomicInsights = reader.LoadEventInsights(transform.Id);
            var pageEventCount = dimensions["pageEvents"];
            var pageTemplate = testCase.DeserializeInput<TransformEvent>("page template");
            for (var index = 0; index < pageEventCount; index++) {
                writer.AppendEvent(transform, pageTemplate with {
                    Summary = $"{pageTemplate.Summary} {index}."
                });
            }
            var eventWindowQuery =
                testCase.DeserializeInput<TransformEventQuery>("event window query") with {
                    EventSequence = insightEvent.Sequence
                };
            var containingWindow = reader.LoadEventWindow(transform, eventWindowQuery);
            results.AppendLine($"InsightAtomic={atomicInsights?.LastEventSequence == insightEvent.Sequence}");
            results.AppendLine($"ContainingPage={containingWindow.PageIndex} Contains={containingWindow.Events.Any(item => item.Sequence == insightEvent.Sequence)}");
            foreach (var evt in invalidationEvents.Skip(1)) {
                var invalidation = TransformService.CreateTransformDashboardInvalidation(evt);
                results.AppendLine(
                    $"{evt.Kind}Catalog={invalidation.Resources.Contains("catalog")} " +
                    $"Review={invalidation.Resources.Contains("review")}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests semantic groups and edit-group classifications persist independently from pass-state updates.
        /// </summary>
        private string TestTransformDatabaseSemanticClassificationPersistence(
            MarkdownScenarioCase testCase)
        {
            var states = testCase.DeserializeInput<List<TransformSemanticClassificationState>>(
                "classification states");
            var groups = testCase.DeserializeInput<List<SemanticGroup>>(
                "semantic groups");
            var classifications =
                testCase.DeserializeInput<List<SemanticClassification>>(
                    "semantic classifications");
            var removedGroupId = testCase.DeserializeInput<string>(
                "removed semantic group");
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordSemanticClassification(
                transform,
                states[0],
                groups,
                classifications);
            var completed = TransformDatabase.Open(transform.DatabaseFilePath).LoadSemanticClassification(transform);
            database.RecordSemanticClassification(
                transform,
                states[1],
                [.. completed.Groups.Where(group =>
                    !string.Equals(group.Id, removedGroupId, StringComparison.OrdinalIgnoreCase))],
                completed.Classifications);
            var partial = TransformDatabase.Open(transform.DatabaseFilePath).LoadSemanticClassification(transform);
            var output = new StringBuilder();
            AppendSemanticClassification(output, "completed", completed);
            AppendSemanticClassification(output, "partial", partial);
            using (var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}")) {
                connection.Open();
                using (var foreignKeys = connection.CreateCommand()) {
                    foreignKeys.CommandText = "PRAGMA foreign_keys=ON;";
                    foreignKeys.ExecuteNonQuery();
                }
                using (var delete = connection.CreateCommand()) {
                    delete.CommandText = "DELETE FROM transforms WHERE id = $transform_id;";
                    delete.Parameters.AddWithValue("$transform_id", transform.Id);
                    delete.ExecuteNonQuery();
                }
                output.AppendLine(
                    $"after delete: state={CountRows(connection, "semantic_classification_state")} " +
                    $"groups={CountRows(connection, "semantic_groups")} " +
                    $"classifications={CountRows(connection, "semantic_classifications")}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends persisted semantic classification state in digest-friendly form.
        /// </summary>
        private static void AppendSemanticClassification(
            StringBuilder output,
            string label,
            TransformSemanticClassificationSnapshot snapshot)
        {
            output.AppendLine($"{label}: state={snapshot.State.Status} iteration={snapshot.State.IterationId} hierarchyHash={snapshot.State.HierarchyInputHash ?? "none"} editGroups={snapshot.State.ClassifiedEditGroupCount}/{snapshot.State.EditGroupCount} semanticGroups={snapshot.State.SemanticGroupCount} reason={snapshot.State.Reason ?? "none"}");
            output.AppendLine($"  groups={string.Join(";", snapshot.Groups.Select(group => $"{group.Id}:{group.ParentId ?? "root"}:{group.Label}"))}");
            output.AppendLine($"  classifications={string.Join(";", snapshot.Classifications.Select(classification => $"{classification.EditGroupId}:{classification.InputHash}:{classification.SemanticGroupId}:{classification.ChangeLabel}"))}");
        }

        /// <summary>
        /// Seeds authored normalized pattern rows so independent read models can be compared.
        /// </summary>
        private static void PersistNormalizedPatternInstances(
            Transform transform,
            TransformTarget target,
            IReadOnlyList<ChangePatternInstance> instances)
        {
            var sourceRevision = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, target.Id)
                .State
                .SourceRevision;
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            using var transaction = connection.BeginTransaction();
            foreach (var instance in instances ?? []) {
                using (var command = connection.CreateCommand()) {
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO pattern_change_instance (
                            transform_id,
                            target_id,
                            instance_id,
                            pattern_id,
                            edit_key,
                            source_revision,
                            status,
                            reason_code,
                            file)
                        VALUES (
                            $transform_id,
                            $target_id,
                            $instance_id,
                            $pattern_id,
                            $edit_key,
                            $source_revision,
                            $status,
                            $reason_code,
                            $file);
                        """;
                    command.Parameters.AddWithValue("$transform_id", transform.Id);
                    command.Parameters.AddWithValue("$target_id", target.Id);
                    command.Parameters.AddWithValue("$instance_id", instance.InstanceId);
                    command.Parameters.AddWithValue("$pattern_id", instance.PatternId);
                    command.Parameters.AddWithValue(
                        "$edit_key",
                        (object)instance.EditKey ?? DBNull.Value);
                    command.Parameters.AddWithValue("$source_revision", sourceRevision);
                    command.Parameters.AddWithValue("$status", instance.Status);
                    command.Parameters.AddWithValue("$reason_code", instance.Reason);
                    command.Parameters.AddWithValue("$file", instance.FilePath);
                    command.ExecuteNonQuery();
                }
                foreach (var occurrence in instance.Occurrences ?? []) {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO pattern_change_occurrence (
                            transform_id,
                            target_id,
                            instance_id,
                            occurrence_id,
                            pattern_id,
                            form_name,
                            form_role,
                            diff_side,
                            file,
                            start_line,
                            start_column,
                            end_line,
                            end_column,
                            edit_key,
                            fact_id)
                        VALUES (
                            $transform_id,
                            $target_id,
                            $instance_id,
                            $occurrence_id,
                            $pattern_id,
                            $form_name,
                            $form_role,
                            $diff_side,
                            $file,
                            $start_line,
                            $start_column,
                            $end_line,
                            $end_column,
                            $edit_key,
                            $fact_id);
                        """;
                    command.Parameters.AddWithValue("$transform_id", transform.Id);
                    command.Parameters.AddWithValue("$target_id", target.Id);
                    command.Parameters.AddWithValue("$instance_id", instance.InstanceId);
                    command.Parameters.AddWithValue("$occurrence_id", occurrence.OccurrenceId);
                    command.Parameters.AddWithValue("$pattern_id", occurrence.PatternId);
                    command.Parameters.AddWithValue("$form_name", occurrence.FormName);
                    command.Parameters.AddWithValue("$form_role", occurrence.FormRole);
                    command.Parameters.AddWithValue("$diff_side", occurrence.Side);
                    command.Parameters.AddWithValue("$file", occurrence.FilePath);
                    command.Parameters.AddWithValue("$start_line", occurrence.StartLine);
                    command.Parameters.AddWithValue("$start_column", occurrence.StartColumn);
                    command.Parameters.AddWithValue("$end_line", occurrence.EndLine);
                    command.Parameters.AddWithValue("$end_column", occurrence.EndColumn);
                    command.Parameters.AddWithValue(
                        "$edit_key",
                        (object)occurrence.EditKey ?? DBNull.Value);
                    command.Parameters.AddWithValue(
                        "$fact_id",
                        (object)occurrence.SelectedFactId ?? DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            transaction.Commit();
        }

        /// <summary>
        /// Persists authored real-source shapes for normalized pattern occurrences.
        /// </summary>
        private static void PersistNormalizedPatternOccurrenceShapes(
            Transform transform,
            TransformTarget target,
            IReadOnlyDictionary<string, CodeShapeSet> occurrenceShapes)
        {
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var executionRevision = database
                .LoadTargetExecutionSnapshot(transform, target.Id)
                .ExecutionRevision;
            var subjects = occurrenceShapes
                .Select(pair => new TransformCodeShapeSubjectRow(
                    pair.Key,
                    pair.Value.Language))
                .ToList();
            var shapes = occurrenceShapes
                .SelectMany(pair => pair.Value.Shapes.Select(shape =>
                    new TransformCodeShapeRow(
                        pair.Key,
                        shape.Name,
                        shape.Key,
                        shape.Representation)))
                .ToList();
            var bindings = occurrenceShapes
                .Select(pair => new TransformCodeShapeBinding(
                    "pattern-occurrence",
                    pair.Key,
                    0,
                    new TransformCodeShapeBindingScope(
                        target.Id,
                        executionRevision),
                    pair.Key))
                .ToList();
            database.PersistCodeShapes(transform, subjects, shapes, bindings);
        }

        /// <summary>
        /// Projects complete pattern instances, ordered occurrences, and real-source shapes.
        /// </summary>
        private static IReadOnlyList<string> ProjectPatternInstances(
            IReadOnlyList<ChangePatternInstance> instances,
            IReadOnlyDictionary<string, CodeShapeSet> occurrenceShapes)
        {
            var projection = new List<string>();
            foreach (var instance in (instances ?? [])
                .OrderBy(value => value.InstanceId, StringComparer.Ordinal)) {
                projection.Add(JsonSerializer.Serialize(new[] {
                    "instance",
                    instance.InstanceId,
                    instance.PatternId,
                    instance.Status,
                    instance.Reason,
                    instance.FilePath,
                    instance.EditKey
                }));
                foreach (var occurrence in (instance.Occurrences ?? [])
                    .OrderBy(value => value.OccurrenceId, StringComparer.Ordinal)) {
                    var values = new List<string> {
                        "occurrence",
                        occurrence.OccurrenceId,
                        occurrence.PatternId,
                        occurrence.FormName,
                        occurrence.FormRole,
                        occurrence.Side,
                        occurrence.FilePath,
                        occurrence.StartLine.ToString(CultureInfo.InvariantCulture),
                        occurrence.StartColumn.ToString(CultureInfo.InvariantCulture),
                        occurrence.EndLine.ToString(CultureInfo.InvariantCulture),
                        occurrence.EndColumn.ToString(CultureInfo.InvariantCulture),
                        occurrence.EditKey,
                        occurrence.SelectedFactId
                    };
                    if (occurrenceShapes?.GetValueOrDefault(occurrence.OccurrenceId) is { } shapes) {
                        values.Add(shapes.Language);
                        foreach (var shape in shapes.Shapes
                            .OrderBy(value => value.Name, StringComparer.Ordinal)
                            .ThenBy(value => value.Key, StringComparer.Ordinal)
                            .ThenBy(value => value.Representation, StringComparer.Ordinal)) {
                            values.Add(shape.Name);
                            values.Add(shape.Key);
                            values.Add(shape.Representation);
                        }
                    }
                    projection.Add(JsonSerializer.Serialize(values));
                }
            }
            return projection;
        }

        /// <summary>
        /// Tests whitespace-only diffs persist as neutral built-in pattern evidence and skip semantic review input.
        /// </summary>
        private string TestBuiltInWhitespaceEvidencePersistsAndSkipsSemanticReview(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file1 = fixture.File("file1.cs");
            var file2 = fixture.File("file2.cs");
            var target = fixture.Target;
            FileUtils.WriteFile(
                file1,
                testCase.RequireInput("file file1.cs").Text);
            FileUtils.WriteFile(
                file2,
                testCase.RequireInput("file file2.cs").Text);
            var authoredFileEvidence =
                DeserializeAuthoredFileEvidenceCapture(testCase, "file evidence");
            var hunkAnchors = testCase.DeserializeInput<
                Dictionary<string, List<TransformDiffHunk>>>("hunk anchors");
            var fileEvidence = authoredFileEvidence with {
                TargetId = target.Id,
                Changes = [.. authoredFileEvidence.Changes.Select(change => change with {
                    Path = fixture.File(change.Path),
                    Diff = testCase.RequireInput($"diff {change.Path}").Text,
                    HunksJson = JsonSerializer.Serialize(
                        hunkAnchors[change.Path],
                        Settings.DefaultSerializerOptions)
                })]
            };
            var passUpdate = testCase.DeserializeInput<TargetPassUpdate>(
                "pass update");
            var database = fixture.Database;
            database.RecordTargetPass(
                transform,
                target,
                passUpdate with {
                    ChangedFiles = TransformFileEvidence.ToChangedFiles(fileEvidence),
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            database.MaterializeTargetEditGroups(transform, target);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var editGroups = database.LoadTransformEditGroups(transform);
            var correlation = database.LoadTransformCorrelationReport(transform);
            var plan = TransformSemanticGroupPlanner.Build(
                transform,
                editGroups,
                correlation,
                snapshot.CurrentFileDiffs,
                [],
                previous: null);
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var evidence = service.GetTransformEvidenceCatalog(transform.Id).Evidence;
            var review = service.GetTransformReviewIndex(transform.Id);
            var file1Row = snapshot.CurrentFileDiffs.Single(file =>
                string.Equals(file.FilePath, file1, StringComparison.OrdinalIgnoreCase));
            var file1Structure = database.LoadDiffStructure(
                transform,
                target.Id,
                file1Row.FilePath,
                "file1.cs");
            var file1RegionsWithoutShapes = database.LoadDiffStructure(
                transform,
                target.Id,
                $"{file1Row.FilePath}.missing",
                "file1.cs");
            var results = new StringBuilder();
            results.AppendLine($"EditGroups={editGroups.Count} Edges={correlation.Edges.Count} SemanticInputs={plan.EditGroups.Count}");
            results.AppendLine(
                $"File1DiffStructure={string.Join(",", (file1Structure?.EditRegions ?? []).Select(shape =>
                    $"{shape.Index}:{shape.OldStart}>{shape.NewStart}:{shape.BeforeShapeSetId ?? "none"}>{shape.AfterShapeSetId ?? "none"}"))}");
            results.AppendLine(
                $"File1ShapeSets={file1Structure?.ShapeSets.Count ?? 0} ShapePairs={string.Join(",", (file1Structure?.ShapePairs ?? []).Select(pair =>
                    $"{pair.BeforeShapeSetId ?? "none"}>{pair.AfterShapeSetId ?? "none"}:{pair.OccurrenceCount}"))}");
            results.AppendLine(
                $"File1RegionsWithoutShapes={string.Join(",", (file1RegionsWithoutShapes?.EditRegions ?? []).Select(region =>
                    $"{region.Index}:{region.OldStart}>{region.NewStart}:{region.BeforeShapeSetId ?? "none"}>{region.AfterShapeSetId ?? "none"}"))} " +
                $"ShapeSets={file1RegionsWithoutShapes?.ShapeSets.Count ?? 0}");
            results.AppendLine("# Edit groups");
            foreach (var group in editGroups.OrderBy(
                group => group.Edits.Count > 0 ? group.Edits[0].FilePath : null,
                StringComparer.OrdinalIgnoreCase)) {
                var builtInEdges = correlation.Edges.Count(edge =>
                    string.Equals(edge.EditGroupId, group.Id, StringComparison.Ordinal)
                    && string.Equals(edge.EvidenceRole, BuiltInChangeEvidence.BuiltInRole, StringComparison.OrdinalIgnoreCase));
                results.AppendLine(
                    $"  file={Path.GetFileName(group.Edits.Count > 0 ? group.Edits[0].FilePath : null)} removed={group.BeforeShape ?? "(none)"} " +
                    $"added={group.AfterShape ?? "(none)"} edits={group.Edits.Count} builtInEdges={builtInEdges} " +
                    $"regions={string.Join(",", group.Edits.Select(edit => $"{edit.HunkIndex}:{edit.OldStart},{edit.OldCount}>{edit.NewStart},{edit.NewCount}"))}");
            }
            results.AppendLine("# Evidence edges");
            foreach (var edge in correlation.Edges.OrderBy(edge => edge.EditKey, StringComparer.Ordinal)) {
                results.AppendLine(
                    $"  edit={edge.EditKey} file={Path.GetFileName(edge.File)} evidence={edge.EvidenceKind}:{edge.EvidenceId}:{edge.EvidenceRole ?? "none"} " +
                    $"side={edge.DiffSide} method={edge.Method} status={edge.Status ?? "none"} instance={edge.EvidenceInstanceId ?? "none"}");
            }
            results.AppendLine("# Evidence patterns");
            foreach (var row in evidence.Patterns.OrderBy(row => row.PatternId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  {row.PatternId} title={row.Title} role={row.PatternRole} instances={row.InstanceCount} " +
                    $"statuses={string.Join(",", row.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))} files={row.FileCount} locations={row.LocationCount} provenance={string.Join(",", row.Provenance)} " +
                    $"description={row.Description} preview={row.Find?.Snippet}->{row.Ensure?.Snippet}");
            }
            var targetSummary = service.ListTransformTargets(transform.Id).Single(item =>
                string.Equals(item.TargetId, target.Id, StringComparison.OrdinalIgnoreCase));
            results.AppendLine(
                $"BuiltInProjection=patterns:{targetSummary.PatternCount} edges:{correlation.Edges.Count(TransformEvidenceKinds.IsBuiltInPatternEdge)} " +
                $"instanceLinks:{correlation.Edges.Count(edge => TransformEvidenceKinds.IsBuiltInPatternEdge(edge) && edge.EvidenceInstanceId is not null)}");
            results.AppendLine("# Review descriptors");
            foreach (var descriptor in review.Patterns.Values
                .OrderBy(descriptor => descriptor.PatternId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  {descriptor.PatternId}:{descriptor.Title}:{descriptor.Status}");
            }
            results.AppendLine("# Semantic inputs");
            foreach (var input in plan.EditGroups.OrderBy(input => input.BeforeShape, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  beforeShape={input.BeforeShape ?? "(none)"} afterShape={input.AfterShape ?? "(none)"} " +
                    $"edits={input.EditCount} representatives={input.Representatives.Count}");
            }
            var zeroFixture = CreateEngineFixture();
            var zeroTransform = zeroFixture.Transform;
            var zeroSettings = zeroFixture.Settings;
            var zeroTarget = zeroFixture.Target;
            var zeroDatabase = zeroFixture.Database;
            var zeroService = new TransformService(zeroSettings, zeroTarget.WorkspaceDirectory);
            var staticEvidence = zeroService.GetTransformEvidenceCatalog(zeroTransform.Id).Evidence;
            var staticPattern = staticEvidence.Patterns.Single(row =>
                string.Equals(row.PatternId, BuiltInChangeEvidence.WhitespaceOnlyPatternId, StringComparison.OrdinalIgnoreCase));
            var staticReview = zeroService.GetTransformReviewIndex(zeroTransform.Id);
            results.AppendLine("# Static built-in descriptor");
            results.AppendLine(
                $"  {staticPattern.PatternId} role={staticPattern.PatternRole} instances={staticPattern.InstanceCount} " +
                $"statuses={string.Join(",", staticPattern.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))} verdict={(staticPattern.InstanceStatuses.Count == 0 ? "none" : "present")} provenance={string.Join(",", staticPattern.Provenance)} " +
                $"description={staticPattern.Description} preview={staticPattern.Find?.Snippet}->{staticPattern.Ensure?.Snippet}");
            results.AppendLine(
                $"  selected={staticPattern.PatternId} preview={staticPattern.Find?.Snippet}->{staticPattern.Ensure?.Snippet} " +
                $"reviewGroups={staticReview.Groups.Count} reviewChanges={staticReview.Changes.Count}");
            zeroDatabase.AppendEvent(
                zeroTransform,
                testCase.DeserializeInput<TransformEvent>("zero match event") with {
                    TargetId = zeroTarget.Id
                });
            var zeroEvidence = zeroService.GetTransformEvidenceCatalog(zeroTransform.Id).Evidence;
            var zeroPattern = zeroEvidence.Patterns.Single(row =>
                string.Equals(row.PatternId, BuiltInChangeEvidence.WhitespaceOnlyPatternId, StringComparison.OrdinalIgnoreCase));
            var zeroDetail = zeroService.GetTransformEvidenceEntryBatch(
                zeroTransform.Id,
                TransformEvidenceKinds.Pattern,
                BuiltInChangeEvidence.WhitespaceOnlyPatternId,
                targetId: zeroTarget.Id);
            results.AppendLine("# Completed zero-match built-in scan");
            results.AppendLine(
                $"  {zeroPattern.PatternId} role={zeroPattern.PatternRole} instances={zeroPattern.InstanceCount} " +
                $"statuses={string.Join(",", zeroPattern.InstanceStatuses.Select(count => $"{count.Name}:{count.Count}"))} verdict={(zeroPattern.InstanceStatuses.Count == 0 ? "none" : "present")} targets={zeroPattern.TargetCount} files={zeroPattern.FileCount} " +
                $"locations={zeroPattern.LocationCount} provenance={string.Join(",", zeroPattern.Provenance)}");
            results.AppendLine(
                $"  selected={zeroPattern.PatternId} instances={zeroPattern.InstanceCount} locations={zeroDetail.Rows.Sum(row => row.Locations.Count)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Covers exact atomic, insertion, whitespace, same-line, and parser-fallback issue correlation.
        /// </summary>
        private string TestPreciseIssueCorrelation(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = fixture.Target;
            var authoredIssueEvidence =
                testCase.DeserializeInput<TransformIssueEvidenceCapture>("issue evidence");
            var passUpdates =
                testCase.DeserializeInput<List<TargetPassUpdate>>("pass updates");
            var pivIssueId = testCase.RequireString("pivIssueId");
            var pivToken = testCase.RequireString("pivToken");
            var pivWorkspaceContextLine =
                testCase.RequireInt32("pivWorkspaceContextLine");
            var pivWorkspaceContextSuffix =
                testCase.DeserializeInput<string>("piv current context suffix");
            var changes = new List<TransformFileEvidenceChange>();
            var changedFiles = new List<FileTransform>();
            var issueRows = new List<TransformIssueEvidenceRow>();
            for (var index = 0; index < authoredIssueEvidence.Rows.Count; index++) {
                var row = authoredIssueEvidence.Rows[index];
                var before = testCase.RequireInput($"before {row.FilePath}").Text;
                var after = testCase.RequireInput($"file {row.FilePath}").Text;
                if (string.Equals(row.IssueId, pivIssueId, StringComparison.Ordinal)) {
                    var currentLines = after.ReplaceLineEndings("\n").Split('\n');
                    currentLines[pivWorkspaceContextLine - 1] += pivWorkspaceContextSuffix;
                    after = string.Join('\n', currentLines);
                }
                var patch = testCase.RequireInput($"diff {row.FilePath}").Text;
                var absolutePath = fixture.File(row.FilePath);
                FileUtils.WriteFile(absolutePath, after);
                var parsed = UnifiedDiff.Parse(patch).Single();
                changes.Add(new TransformFileEvidenceChange {
                    Ordinal = index,
                    Path = absolutePath,
                    ChangeType = FileChangeKind.Modified,
                    Diff = patch,
                    HunksJson = JsonSerializer.Serialize(
                        parsed.Hunks.Select(hunk => new TransformDiffHunk {
                            OldStart = hunk.OldStart,
                            OldCount = hunk.OldCount,
                            NewStart = hunk.NewStart,
                            NewCount = hunk.NewCount,
                            AddedLineCount = hunk.AddedLines.Count,
                            DeletedLineCount = hunk.RemovedLines.Count,
                            AddedLines = hunk.AddedLineNumbers,
                            DeletedLines = hunk.RemovedLineNumbers
                        }),
                        Settings.DefaultSerializerOptions)
                });
                changedFiles.Add(new FileTransform(
                    absolutePath,
                    FileChangeKind.Modified));
                issueRows.Add(row with {
                    TargetId = target.Id,
                    FilePath = absolutePath
                });
            }
            var pivIssueRow = issueRows.Single(row =>
                string.Equals(row.IssueId, pivIssueId, StringComparison.Ordinal));
            var pivBeforeSource =
                testCase.RequireInput($"before {Path.GetFileName(pivIssueRow.FilePath)}").Text;
            var authoredFileEvidence =
                DeserializeAuthoredFileEvidenceCapture(testCase, "file evidence");
            var fileEvidence = authoredFileEvidence with {
                TargetId = target.Id,
                Changes = changes
            };
            var database = fixture.Database;
            database.RecordTargetPass(
                transform,
                target,
                passUpdates[0] with {
                    ChangedFiles = changedFiles,
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            database.RecordIssueEvidenceCapture(
                transform,
                authoredIssueEvidence with {
                    FileEvidenceCaptureId = fileEvidence.CaptureId,
                    TargetId = target.Id,
                    ExecutionRevision = snapshot.ExecutionRevision,
                    CapturedAt = fileEvidence.CapturedAt.AddSeconds(2),
                    Rows = issueRows
                });
            database.MaterializeTargetEditGroups(transform, target);
            var output = new StringBuilder();
            string pivReconstructionReport;
            using (var connection = new SqliteConnection(
                $"Data Source={transform.DatabaseFilePath};Mode=ReadOnly")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT e.file,
                        edge.evidence_id,
                        edge.method,
                        edge.fact_id,
                        f.kind,
                        f.atom_kind,
                        f.extraction_method
                    FROM edit_evidence edge
                    JOIN edit e
                        ON e.transform_id = edge.transform_id
                        AND e.target_id = edge.target_id
                        AND e.edit_key = edge.edit_key
                    LEFT JOIN edit_code_fact f
                        ON f.transform_id = edge.transform_id
                        AND f.target_id = edge.target_id
                        AND f.edit_key = edge.edit_key
                        AND f.fact_id = edge.fact_id
                    WHERE edge.transform_id = $transform_id
                        AND edge.evidence_kind = 'issue'
                        AND edge.method = 'change-fact-correlation'
                        AND edge.evidence_id <> $piv_issue_id
                    ORDER BY e.file COLLATE NOCASE, e.old_start, e.new_start;
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.Parameters.AddWithValue("$piv_issue_id", pivIssueId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    output.AppendLine(
                        $"{Path.GetFileName(reader.GetString(0))}:"
                        + $" issue={reader.GetString(1)}"
                        + " state=overlap"
                        + $" method={reader.GetString(2)}"
                        + $" selected={(reader.IsDBNull(3) ? "no" : "yes")}"
                        + $" fact={(reader.IsDBNull(4) ? "none" : $"{reader.GetString(4)}:{reader.GetString(5)}:{reader.GetString(6)}")}");
                }
                output.AppendLine("# Change facts");
                using (var factsCommand = connection.CreateCommand()) {
                    factsCommand.CommandText = """
                        SELECT e.file,
                            f.ordinal,
                            f.kind,
                            f.atom_kind,
                            f.extraction_method,
                            f.before_start_line,
                            f.before_start_column,
                            f.before_end_line,
                            f.before_end_column,
                            f.after_start_line,
                            f.after_start_column,
                            f.after_end_line,
                            f.after_end_column,
                            f.before_anchor_line,
                            f.before_anchor_column,
                            f.before_owner_kind,
                            f.after_owner_kind
                        FROM edit_code_fact f
                        JOIN edit e
                            ON e.transform_id = f.transform_id
                            AND e.target_id = f.target_id
                            AND e.edit_key = f.edit_key
                        WHERE f.transform_id = $transform_id
                            AND e.file NOT LIKE $piv_file_suffix
                        ORDER BY e.file COLLATE NOCASE, e.old_start, e.new_start, f.ordinal;
                        """;
                    factsCommand.Parameters.AddWithValue("$transform_id", transform.Id);
                    factsCommand.Parameters.AddWithValue(
                        "$piv_file_suffix",
                        $"%{Path.GetFileName(pivIssueRow.FilePath)}");
                    using var factsReader = factsCommand.ExecuteReader();
                    while (factsReader.Read()) {
                        output.AppendLine(
                            $"  {Path.GetFileName(factsReader.GetString(0))}:{factsReader.GetInt32(1)}"
                            + $" {factsReader.GetString(2)}:{factsReader.GetString(3)}:{factsReader.GetString(4)}"
                            + $" old={DescribeDatabaseRange(factsReader, 5)}"
                            + $" new={DescribeDatabaseRange(factsReader, 9)}"
                            + $" anchor={(factsReader.IsDBNull(13) ? "none" : $"{factsReader.GetInt32(13)}:{factsReader.GetInt32(14)}")}"
                            + $" owner={(factsReader.IsDBNull(15) ? "none" : factsReader.GetString(15))}>{(factsReader.IsDBNull(16) ? "none" : factsReader.GetString(16))}");
                    }
                }
                output.AppendLine("# Shape roles");
                foreach (var item in issueRows.Where(item =>
                    !string.Equals(item.IssueId, pivIssueId, StringComparison.Ordinal))) {
                    using var shapeCommand = connection.CreateCommand();
                    shapeCommand.CommandText = """
                        SELECT DISTINCT role
                        FROM code_shape_bindings
                        WHERE transform_id = $transform_id
                            AND source_id = $source_id
                            AND role IN ('diff-before', 'diff-after')
                        ORDER BY role;
                        """;
                    shapeCommand.Parameters.AddWithValue("$transform_id", transform.Id);
                    shapeCommand.Parameters.AddWithValue(
                        "$source_id",
                        TransformCodeShapeStore.CreateDiffSourceId(
                            target.Id,
                            item.FilePath,
                            snapshot.ExecutionRevision));
                    var roles = new List<string>();
                    using var shapeReader = shapeCommand.ExecuteReader();
                    while (shapeReader.Read()) {
                        roles.Add(shapeReader.GetString(0));
                    }
                    output.AppendLine(
                        $"  {Path.GetFileName(item.FilePath)}: {string.Join(",", roles.DefaultIfEmpty("none"))}");
                }
                using var nonFactCommand = connection.CreateCommand();
                nonFactCommand.CommandText = """
                    SELECT COUNT(*)
                    FROM edit_evidence
                    WHERE evidence_kind = 'issue'
                        AND COALESCE(method, '') <> 'change-fact-correlation';
                    """;
                output.AppendLine(
                    $"NonAuthoritativeMethodIssueEdges={nonFactCommand.ExecuteScalar()}");
                var pivShapeRoles = new List<string>();
                using (var pivShapeCommand = connection.CreateCommand()) {
                    pivShapeCommand.CommandText = """
                        SELECT DISTINCT role
                        FROM code_shape_bindings
                        WHERE transform_id = $transform_id
                            AND source_id = $source_id
                            AND role IN ('diff-before', 'diff-after')
                        ORDER BY role;
                        """;
                    pivShapeCommand.Parameters.AddWithValue("$transform_id", transform.Id);
                    pivShapeCommand.Parameters.AddWithValue(
                        "$source_id",
                        TransformCodeShapeStore.CreateDiffSourceId(
                            target.Id,
                            pivIssueRow.FilePath,
                            snapshot.ExecutionRevision));
                    using var pivShapeReader = pivShapeCommand.ExecuteReader();
                    while (pivShapeReader.Read()) {
                        pivShapeRoles.Add(pivShapeReader.GetString(0));
                    }
                }
                var pivFacts = new List<(string FactId, int StartLine, int StartColumn, int EndColumn)>();
                using (var pivFactCommand = connection.CreateCommand()) {
                    pivFactCommand.CommandText = """
                        SELECT f.fact_id,
                            f.before_start_line,
                            f.before_start_column,
                            f.before_end_column
                        FROM edit_code_fact f
                        JOIN edit e
                            ON e.transform_id = f.transform_id
                            AND e.target_id = f.target_id
                            AND e.edit_key = f.edit_key
                        WHERE f.transform_id = $transform_id
                            AND e.file LIKE $piv_file_suffix
                            AND f.kind = 'delete'
                            AND f.atom_kind = 'operator'
                            AND f.extraction_method = 'lexical'
                        ORDER BY f.ordinal;
                        """;
                    pivFactCommand.Parameters.AddWithValue("$transform_id", transform.Id);
                    pivFactCommand.Parameters.AddWithValue(
                        "$piv_file_suffix",
                        $"%{Path.GetFileName(pivIssueRow.FilePath)}");
                    using var pivFactReader = pivFactCommand.ExecuteReader();
                    while (pivFactReader.Read()) {
                        pivFacts.Add((
                            pivFactReader.GetString(0),
                            pivFactReader.GetInt32(1),
                            pivFactReader.GetInt32(2),
                            pivFactReader.GetInt32(3)));
                    }
                }
                var pivFactToken = "none";
                if (pivFacts.Count == 1) {
                    var (FactId, StartLine, StartColumn, EndColumn) = pivFacts[0];
                    var sourceLine = pivBeforeSource
                        .ReplaceLineEndings("\n")
                        .Split('\n')[StartLine - 1];
                    pivFactToken = sourceLine.Substring(
                        StartColumn - 1,
                        EndColumn - StartColumn);
                }
                long pivOldIssueEdgeCount = 0;
                if (pivFacts.Count == 1) {
                    using var pivEdgeCommand = connection.CreateCommand();
                    pivEdgeCommand.CommandText = """
                        SELECT COUNT(*)
                        FROM edit_evidence edge
                        JOIN edit_code_fact f
                            ON f.transform_id = edge.transform_id
                            AND f.target_id = edge.target_id
                            AND f.edit_key = edge.edit_key
                            AND f.fact_id = edge.fact_id
                        WHERE edge.transform_id = $transform_id
                            AND edge.evidence_kind = 'issue'
                            AND edge.evidence_id = $piv_issue_id
                            AND edge.diff_side = 'old'
                            AND f.fact_id = $fact_id;
                        """;
                    pivEdgeCommand.Parameters.AddWithValue("$transform_id", transform.Id);
                    pivEdgeCommand.Parameters.AddWithValue("$piv_issue_id", pivIssueId);
                    pivEdgeCommand.Parameters.AddWithValue("$fact_id", pivFacts[0].FactId);
                    pivOldIssueEdgeCount = (long)pivEdgeCommand.ExecuteScalar();
                }
                var pivShapesComplete = pivShapeRoles.SequenceEqual([
                    TransformCodeShapeRoles.DiffAfter,
                    TransformCodeShapeRoles.DiffBefore
                ]);
                var pivPassed = pivShapesComplete
                    && pivFacts.Count == 1
                    && string.Equals(pivFactToken, pivToken, StringComparison.Ordinal)
                    && pivOldIssueEdgeCount == 1;
                pivReconstructionReport =
                    $"  materialized={pivShapesComplete} shapes={string.Join(",", pivShapeRoles)}"
                    + $" deleteOperatorFacts={pivFacts.Count} token={pivFactToken}"
                    + $" oldIssueEdges={pivOldIssueEdgeCount} passed={pivPassed}";
            }
            var service = new TransformService(
                fixture.Settings,
                fixture.StateRootDirectory);
            var dashboard = service.GetTransformDashboardChanges(transform.Id);
            var dashboardFile = dashboard.Files
                .OrderByDescending(file => file.FactCount)
                .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .First();
            var dashboardDetail = service.GetTransformDashboardChangedFile(
                transform.Id,
                dashboardFile.TargetId,
                dashboardFile.FilePath);
            var issueEntry = service.GetTransformEvidenceEntryBatch(
                transform.Id,
                TransformEvidenceKinds.Issue,
                "TEST",
                targetId: target.Id);
            output.AppendLine("# Change fact API");
            output.AppendLine(
                $"  index={dashboard.Files.Where(file => !string.Equals(Path.GetFileName(file.FilePath), Path.GetFileName(pivIssueRow.FilePath), StringComparison.OrdinalIgnoreCase)).Sum(file => file.FactCount)}"
                + $" detail={dashboardDetail.File.ChangeFacts?.Count ?? 0}"
                + $" correlations={dashboard.Files.Where(file => !string.Equals(Path.GetFileName(file.FilePath), Path.GetFileName(pivIssueRow.FilePath), StringComparison.OrdinalIgnoreCase)).Sum(file => file.Correlations.Count(correlation => correlation.FactId is not null))}"
                + $" evidence={issueEntry.Rows.Sum(row => row.CurrentFileDiffs.Where(file => !string.Equals(Path.GetFileName(file.FilePath), Path.GetFileName(pivIssueRow.FilePath), StringComparison.OrdinalIgnoreCase)).Sum(file => file.CorrelatedChangeFacts?.Count ?? 0))}");
            output.AppendLine("# Positive issue edges");
            foreach (var edge in database.LoadTransformCorrelationReport(transform).Edges
                .Where(edge => string.Equals(
                    edge.EvidenceKind,
                    TransformEvidenceKinds.Issue,
                    StringComparison.Ordinal)
                    && !string.Equals(
                        edge.EvidenceId,
                        pivIssueId,
                        StringComparison.Ordinal))
                .OrderBy(edge => edge.File, StringComparer.OrdinalIgnoreCase)) {
                output.AppendLine(
                    $"  {Path.GetFileName(edge.File)}:"
                    + $" issue={edge.EvidenceId}"
                    + $" side={edge.DiffSide}"
                    + $" method={edge.Method}"
                    + $" fact={edge.Fact?.Kind}:{edge.Fact?.AtomKind}:{edge.Fact?.ExtractionMethod}");
            }
            output.AppendLine("# PIV reconstruction regression");
            output.AppendLine(pivReconstructionReport);
            var nextCaptureInput =
                testCase.DeserializeInput<Dictionary<string, string>>("next capture");
            var nextCapture = fileEvidence with {
                CaptureId = nextCaptureInput["captureId"],
                CapturedAt = DateTime.Parse(
                    nextCaptureInput["capturedAt"],
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind)
            };
            database.RecordTargetPass(
                transform,
                target,
                passUpdates[1] with {
                    ChangedFiles = changedFiles,
                    FileEvidenceCapture = nextCapture,
                    CurrentFileEvidenceCapture = nextCapture
                });
            var staleService = new TransformService(
                fixture.Settings,
                fixture.StateRootDirectory);
            var staleDashboard = staleService.GetTransformDashboardChanges(transform.Id);
            var staleFile = staleDashboard.Files
                .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .First();
            var staleDetail = staleService.GetTransformDashboardChangedFile(
                transform.Id,
                staleFile.TargetId,
                staleFile.FilePath);
            var staleEvidence = staleService.GetTransformEvidenceEntryBatch(
                transform.Id,
                TransformEvidenceKinds.Issue,
                "TEST",
                targetId: target.Id);
            output.AppendLine("# Stale fact projection");
            output.AppendLine(
                $"  index={staleDashboard.Files.Sum(file => file.FactCount)}"
                + $" detail={staleDetail.File.ChangeFacts?.Count ?? 0}"
                + $" evidence={staleEvidence.Rows.Sum(row => row.CurrentFileDiffs.Sum(file => file.CorrelatedChangeFacts?.Count ?? 0))}"
                + $" edges={database.LoadCurrentEvidenceEdges(transform).Count}");
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Measures range-index candidate and persistence cardinality for a synthetic file.
        /// </summary>
        private string TestIssueCorrelationScale(MarkdownScenarioCase testCase)
        {
            var itemCount = testCase.RequireInt32("itemCount");
            var broadIssueScope = testCase.RequireBoolean("broadIssueScope");
            var capturedAt = DateTime.Parse(
                testCase.RequireString("capturedAt"),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind);
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = fixture.Target;
            var mode = broadIssueScope ? "dense" : "sparse";
            var filePath = fixture.File($"{mode}-scale.cs");
            var before = new StringBuilder("class Scale {\n");
            var after = new StringBuilder("class Scale {\n");
            if (broadIssueScope) {
                before.AppendLine("    void Target() {");
                after.AppendLine("    void Target() {");
            }
            var patch = new StringBuilder()
                .AppendLine($"diff --git a/{mode}-scale.cs b/{mode}-scale.cs")
                .AppendLine($"--- a/{mode}-scale.cs")
                .AppendLine($"+++ b/{mode}-scale.cs");
            var issues = new List<TransformIssueEvidenceRow>();
            for (var index = 0; index < itemCount; index++) {
                var indentation = broadIssueScope ? "        " : "    ";
                var oldLine = broadIssueScope
                    ? $"{indentation}Old{index:D3}();"
                    : $"{indentation}void M{index:D3}() {{ Old{index:D3}(); }}";
                var newLine = broadIssueScope
                    ? $"{indentation}New{index:D3}();"
                    : $"{indentation}void M{index:D3}() {{ New{index:D3}(); }}";
                var lineNumber = index + (broadIssueScope ? 3 : 2);
                before.AppendLine(oldLine);
                after.AppendLine(newLine);
                patch.AppendLine($"@@ -{lineNumber},1 +{lineNumber},1 @@")
                    .AppendLine($"-{oldLine}")
                    .AppendLine($"+{newLine}");
                var issueLine = broadIssueScope
                    ? "    void Target() {"
                    : oldLine;
                var issueToken = broadIssueScope
                    ? "Target"
                    : $"Old{index:D3}";
                var issueLineNumber = broadIssueScope ? 2 : lineNumber;
                var tokenOffset = issueLine.IndexOf(issueToken, StringComparison.Ordinal);
                issues.Add(new TransformIssueEvidenceRow {
                    Ordinal = index,
                    TargetId = target.Id,
                    IssueCaptureId = $"{mode}-scale-issues",
                    IssueRowOrdinal = index,
                    IssueId = $"scale-{index:D3}",
                    Fingerprint = $"scale-{index:D3}",
                    FilePath = filePath,
                    StartLine = issueLineNumber,
                    StartColumn = tokenOffset + 1,
                    EndLine = issueLineNumber,
                    EndColumn = tokenOffset + issueToken.Length + 1,
                    Code = "SCALE",
                    Status = TransformIssueEvidenceStatuses.Resolved,
                    EvidenceKind = TransformIssueEvidenceKinds.Diff,
                    Certainty = TransformIssueEvidenceCertainties.Verified
                });
            }
            if (broadIssueScope) {
                before.AppendLine("    }");
                after.AppendLine("    }");
            }
            before.AppendLine("}");
            after.AppendLine("}");
            FileUtils.WriteFile(filePath, after.ToString());
            var rawPatch = patch.ToString();
            var parsed = UnifiedDiff.Parse(rawPatch).Single();
            var fileEvidence = new TransformFileEvidenceCapture {
                CaptureId = $"{mode}-scale-file-capture",
                TargetId = target.Id,
                Source = TransformFileEvidence.SourceWorkspaceDiff,
                Status = TransformFileEvidence.StatusCaptured,
                CapturedAt = capturedAt,
                Changes = [
                    new TransformFileEvidenceChange {
                        Ordinal = 0,
                        Path = filePath,
                        ChangeType = FileChangeKind.Modified,
                        Diff = rawPatch,
                        HunksJson = JsonSerializer.Serialize(
                            parsed.Hunks.Select(hunk => new TransformDiffHunk {
                                OldStart = hunk.OldStart,
                                OldCount = hunk.OldCount,
                                NewStart = hunk.NewStart,
                                NewCount = hunk.NewCount,
                                AddedLineCount = hunk.AddedLines.Count,
                                DeletedLineCount = hunk.RemovedLines.Count,
                                AddedLines = hunk.AddedLineNumbers,
                                DeletedLines = hunk.RemovedLineNumbers
                            }),
                            Settings.DefaultSerializerOptions)
                    }
                ]
            };
            var database = fixture.Database;
            database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = capturedAt.AddSeconds(1),
                    ChangedFiles = [
                        new FileTransform(
                            filePath,
                            FileChangeKind.Modified)
                    ],
                    HadChanges = true,
                    PassSummary = $"Captured synthetic {mode} correlation scale input.",
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            database.RecordIssueEvidenceCapture(
                transform,
                new TransformIssueEvidenceCapture {
                    CaptureId = $"{mode}-scale-issue-capture",
                    IssueCaptureId = $"{mode}-scale-issues",
                    FileEvidenceCaptureId = fileEvidence.CaptureId,
                    TargetId = target.Id,
                    ExecutionRevision = snapshot.ExecutionRevision,
                    Source = "test",
                    Status = TransformIssueEvidenceCaptureStatuses.Captured,
                    CapturedAt = capturedAt.AddSeconds(2),
                    Rows = issues
                });
            var summary = database.MaterializeTargetEditGroups(transform, target);
            var attributions = database.LoadCurrentIssueChangeAttributions(
                transform,
                [target.Id]);
            long? persistedCandidateCount;
            using (var connection = new SqliteConnection(
                $"Data Source={transform.DatabaseFilePath};Mode=ReadOnly")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT MAX(candidate_count)
                    FROM issue_change_attribution
                    WHERE transform_id = $transform_id
                        AND target_id = $target_id COLLATE NOCASE;
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.Parameters.AddWithValue("$target_id", target.Id);
                persistedCandidateCount = command.ExecuteScalar() is long value
                    ? value
                    : null;
            }
            var service = new TransformService(
                fixture.Settings,
                fixture.StateRootDirectory);
            var issueEntry = service.GetTransformEvidenceEntryBatch(
                transform.Id,
                TransformEvidenceKinds.Issue,
                "SCALE",
                targetId: target.Id);
            var projectedIssues = issueEntry.Rows
                .SelectMany(row => row.Issues)
                .ToList();
            bool? statusOnlySavePreservedAmbiguities = null;
            if (broadIssueScope) {
                database.SaveTargetExecutionState(transform, target, snapshot.State);
                statusOnlySavePreservedAmbiguities =
                    database.LoadCurrentIssueChangeAttributions(
                        transform,
                        [target.Id]).Count == attributions.Count;
            }
            var nextFileEvidence = fileEvidence with {
                CaptureId = $"{mode}-scale-file-capture-next",
                CapturedAt = capturedAt.AddMinutes(1)
            };
            database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = capturedAt.AddMinutes(1).AddSeconds(1),
                    ChangedFiles = [
                        new FileTransform(
                            filePath,
                            FileChangeKind.Modified)
                    ],
                    HadChanges = true,
                    PassSummary = $"Advanced synthetic {mode} correlation input.",
                    FileEvidenceCapture = nextFileEvidence,
                    CurrentFileEvidenceCapture = nextFileEvidence
                });
            var staleAttributions = database.LoadCurrentIssueChangeAttributions(
                transform,
                [target.Id]);
            var results = new List<string> {
                $"Mode={mode}",
                $"Issues={itemCount} Edits={summary.EditCount}",
                $"PossiblePairs={summary.PossibleIssueEditPairCount}",
                $"IndexedCandidates={summary.CandidateIssueEditPairCount}",
                $"PersistedMatches={summary.PersistedIssueMatchCount}",
                $"AmbiguousIssues={summary.AmbiguousIssueCount}",
                $"PersistedAmbiguities={attributions.Count}",
                $"PersistedCandidateCount={persistedCandidateCount?.ToString() ?? "none"}",
                $"ProjectedRows={projectedIssues.Count}",
                $"ProjectedStatus={string.Join(",", projectedIssues.Select(issue => issue.Status).Distinct(StringComparer.OrdinalIgnoreCase))}"
            };
            if (statusOnlySavePreservedAmbiguities is not null) {
                results.Add(
                    $"StatusOnlySavePreservedAmbiguities={statusOnlySavePreservedAmbiguities}");
            }
            results.AddRange([
                $"StaleAmbiguities={staleAttributions.Count}",
                $"CandidateReduction={summary.PossibleIssueEditPairCount / Math.Max(1, summary.CandidateIssueEditPairCount)}x",
                $"AllIssuesAccountedFor={summary.MatchedIssueCount + summary.AmbiguousIssueCount == itemCount}"
            ]);
            return string.Join(Environment.NewLine, results);
        }

        /// <summary>
        /// Formats one nullable four-column range from a database reader.
        /// </summary>
        private static string DescribeDatabaseRange(
            SqliteDataReader reader,
            int startIndex) =>
            reader.IsDBNull(startIndex)
                ? "none"
                : $"{reader.GetInt32(startIndex)}:{reader.GetInt32(startIndex + 1)}..{reader.GetInt32(startIndex + 2)}:{reader.GetInt32(startIndex + 3)}";

        /// <summary>
        /// Matches transform database paths in exception messages for digest normalization.
        /// </summary>
        [GeneratedRegex(@"Transform database `[^`]+/transform\.db`", RegexOptions.None, "en-US")]
        private static partial Regex TransformDatabasePathRegex();

        /// <summary>
        /// Matches root database paths for digest normalization.
        /// </summary>
        [GeneratedRegex(@"Compose root database `[^`]+/compose\.db`", RegexOptions.None, "en-US")]
        private static partial Regex RootDatabasePathRegex();

        /// <summary>
        /// Operational queue row projection used by database regression assertions.
        /// </summary>
        /// <param name="ItemId">The queue item identifier.</param>
        /// <param name="Status">The persisted queue status.</param>
        /// <param name="Attempt">The claim attempt count.</param>
        /// <param name="RowVersion">The optimistic-concurrency row version.</param>
        /// <param name="ClaimedBy">The current worker identifier.</param>
        /// <param name="HasToken">Whether a claim token is present.</param>
        /// <param name="HasLease">Whether a claim lease is present.</param>
        /// <param name="HasHeartbeat">Whether a claim heartbeat is present.</param>
        /// <param name="IterationId">The owning iteration identifier.</param>
        /// <param name="TargetId">The target identifier.</param>
        private sealed record QueueRow(
            string ItemId = null,
            string Status = null,
            int Attempt = 0,
            int RowVersion = 0,
            string ClaimedBy = null,
            bool HasToken = false,
            bool HasLease = false,
            bool HasHeartbeat = false,
            long IterationId = 0,
            string TargetId = null);

        /// <summary>
        /// Compact execution-history row projection used by database regression assertions.
        /// </summary>
        /// <param name="RowCount">The persisted history row count.</param>
        /// <param name="LatestRevision">The latest execution revision.</param>
        private sealed record ExecutionHistorySummary(int RowCount, int LatestRevision);

        /// <summary>
        /// Authored schema selections used by the projection contract.
        /// </summary>
        /// <param name="ColumnTables">Tables whose columns are projected.</param>
        /// <param name="ForeignKeyTables">Tables whose foreign keys are projected.</param>
        /// <param name="NormalizedTables">Required normalized source-of-truth tables.</param>
        /// <param name="OccurrenceTable">Pattern occurrence table under audit.</param>
        /// <param name="EditTable">Referenced edit table under audit.</param>
        /// <param name="EditKeyColumn">Nullable edit-key column under audit.</param>
        /// <param name="IntegrityForeignKeyColumns">Required composite foreign-key columns.</param>
        /// <param name="SnapshotTargetId">Target selected for snapshot projection.</param>
        private sealed record SchemaProjectionSelection(
            IReadOnlyList<string> ColumnTables,
            IReadOnlyList<string> ForeignKeyTables,
            IReadOnlyList<string> NormalizedTables,
            string OccurrenceTable,
            string EditTable,
            string EditKeyColumn,
            IReadOnlyList<string> IntegrityForeignKeyColumns,
            string SnapshotTargetId);

        /// <summary>
        /// Hang guard used by concurrency regressions.
        /// </summary>
        private static readonly TimeSpan StressTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Tests that the transform database exposes the normalized operational schema and read models.
        /// </summary>
        private string TestTransformDatabaseSchemaProjectionContract(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "queue configuration");
            var selection = testCase.DeserializeInput<SchemaProjectionSelection>(
                "schema selections");
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            service.InitTransformQueue(
                transform.Name,
                configuration["selector"],
                parallelDegree: int.Parse(
                    configuration["parallelDegree"],
                    CultureInfo.InvariantCulture));
            var claim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                configuration["worker"]);
            service.CompleteTransformQueueItem(
                transform.Name,
                claim.Claim.ItemId,
                claim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>(
                    "completion submission"));
            var authoredPatternInstances =
                testCase.DeserializeInput<List<ChangePatternInstance>>(
                    "schema pattern instances");
            PersistNormalizedPatternInstances(
                transform,
                transform.GetTarget(selection.SnapshotTargetId),
                authoredPatternInstances);
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            var results = new StringBuilder();
            results.AppendLine("# Schema");
            AppendStorageMetadata(results, connection);
            results.AppendLine($"Tables={string.Join(",", QueryNames(connection, "table"))}");
            results.AppendLine($"Views={string.Join(",", QueryNames(connection, "view"))}");
            foreach (var table in selection.ColumnTables) {
                AppendColumns(results, connection, table);
            }
            foreach (var table in selection.ForeignKeyTables) {
                AppendForeignKeys(results, connection, table);
            }
            var schemaObjectNames = QueryNames(connection, "table");
            using var occurrenceEditForeignKeyCommand = connection.CreateCommand();
            occurrenceEditForeignKeyCommand.CommandText = $"""
                SELECT id, "from", "to"
                FROM pragma_foreign_key_list('{selection.OccurrenceTable.Replace("'", "''", StringComparison.Ordinal)}')
                WHERE "table" = '{selection.EditTable.Replace("'", "''", StringComparison.Ordinal)}'
                ORDER BY id, seq;
                """;
            var occurrenceEditForeignKeys = new Dictionary<long, List<string>>();
            using (var reader = occurrenceEditForeignKeyCommand.ExecuteReader()) {
                while (reader.Read()) {
                    var id = reader.GetInt64(0);
                    if (!occurrenceEditForeignKeys.TryGetValue(id, out var columns)) {
                        columns = [];
                        occurrenceEditForeignKeys[id] = columns;
                    }
                    columns.Add($"{reader.GetString(1)}->{reader.GetString(2)}");
                }
            }
            var requiredIntegrityColumns = selection.IntegrityForeignKeyColumns
                .Select(column => $"{column}->{column}")
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            var occurrenceEditForeignKey = occurrenceEditForeignKeys.Values.Any(columns =>
                columns.OrderBy(value => value, StringComparer.Ordinal)
                    .SequenceEqual(requiredIntegrityColumns));
            using var occurrenceEditKeyCommand = connection.CreateCommand();
            occurrenceEditKeyCommand.CommandText = $"""
                SELECT "notnull" = 0
                FROM pragma_table_info('{selection.OccurrenceTable.Replace("'", "''", StringComparison.Ordinal)}')
                WHERE name = '{selection.EditKeyColumn.Replace("'", "''", StringComparison.Ordinal)}';
                """;
            var occurrenceEditKeyNullable =
                Convert.ToInt64(occurrenceEditKeyCommand.ExecuteScalar()) == 1;
            results.AppendLine("# Pattern source of truth");
            results.AppendLine(
                $"NormalizedTables={selection.NormalizedTables.All(table => schemaObjectNames.Contains(table, StringComparer.Ordinal))}");
            results.AppendLine($"OccurrenceEditIntegrityForeignKey={occurrenceEditForeignKey}");
            results.AppendLine($"OccurrenceEditKeyNullable={occurrenceEditKeyNullable}");
            var persistedInstanceStatuses = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadCurrentPatternChangeInstances(
                    transform,
                    [selection.SnapshotTargetId])
                .GetValueOrDefault(selection.SnapshotTargetId, [])
                .Select(instance => instance.Status)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            var authoredInstanceStatuses = authoredPatternInstances
                .Select(instance => instance.Status)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            results.AppendLine(
                $"InstanceStatuses={string.Join(",", persistedInstanceStatuses)}");
            results.AppendLine(
                $"InstanceStatusesMatchAuthored={persistedInstanceStatuses.SequenceEqual(authoredInstanceStatuses)}");
            results.AppendLine("# Read models");
            AppendViewRow(results, connection, "v_queue_summary");
            AppendTargetStatusRows(results, connection);
            results.AppendLine("# Target execution snapshot");
            var snapshot = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, selection.SnapshotTargetId);
            results.AppendLine($"SnapshotTarget={snapshot.TargetId}");
            results.AppendLine($"SnapshotStatus={snapshot.TargetStatus.Status}");
            results.AppendLine($"SnapshotChangedFiles={snapshot.ChangedFiles.Count}");
            results.AppendLine($"SnapshotValidations={snapshot.ValidationResults.Count}");
            var targetIds = service.ListTransformTargets(transform.Name)
                .Select(target => target.TargetId)
                .ToList();
            var targetSnapshots = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshots(transform, targetIds);
            results.AppendLine("# Database projections");
            results.AppendLine($"DatabaseTargetCount={targetSnapshots.Count}");
            results.AppendLine(
                $"DatabaseValidationRows={targetSnapshots.Sum(target => target.ValidationResults.Count)}");
            results.AppendLine(
                $"DatabaseChangedFiles={targetSnapshots.Sum(target => target.ChangedFiles.Count)}");
            results.AppendLine("# Empty refinement inputs");
            var refinementContext = testCase.RequireInput("refinement context").Text.Trim();
            var refinementInstructions = testCase.RequireInput("refinement instructions").Text.Trim();
            var emptyInputs = testCase.DeserializeInput<List<TransformReviewRefinementRequest>>("empty refinement inputs");
            var refinementIterationId = service.GetTransform(transform.Name).QueueState.IterationId.Value;
            var refinementDatabase = TransformDatabase.Open(transform.DatabaseFilePath);
            foreach (var input in emptyInputs) {
                var targetsMissingBefore = refinementDatabase.LoadReviewRefinementTargetIds(transform, refinementIterationId) is null;
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO review_refinement_inputs
                        (transform_id, iteration_id, analysis_context, instructions, include_grouping, include_observations)
                    VALUES ($transform_id, $iteration_id, $analysis_context, $instructions, $grouping, $observations);
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.Parameters.AddWithValue("$iteration_id", refinementIterationId);
                command.Parameters.AddWithValue("$analysis_context", refinementContext);
                command.Parameters.AddWithValue("$instructions", refinementInstructions);
                command.Parameters.AddWithValue("$grouping", input.IncludeCurrentGrouping);
                command.Parameters.AddWithValue("$observations", input.IncludeCurrentObservations);
                command.ExecuteNonQuery();
                var context = refinementDatabase.LoadReviewRefinementInputs(transform, refinementIterationId);
                var targetsEmpty = refinementDatabase.LoadReviewRefinementTargetIds(transform, refinementIterationId) is { Count: 0 };
                results.AppendLine($"GroupingIncluded={context.Grouping is not null}; EmptyGroups={context.Grouping is { Groups.Count: 0, Classifications.Count: 0 }}; ObservationsIncluded={context.Observations is not null}; EmptyObservations={context.Observations is { Count: 0 }}; ScalarsPreserved={context.AnalysisContext == refinementContext && context.Instructions == refinementInstructions}");
                command.CommandText = """
                    DELETE FROM review_refinement_inputs
                    WHERE transform_id = $transform_id AND iteration_id = $iteration_id;
                    """;
                command.ExecuteNonQuery();
                var targetsMissingAfter = refinementDatabase.LoadReviewRefinementTargetIds(transform, refinementIterationId) is null;
                results.AppendLine($"TargetSelectionMissingBefore={targetsMissingBefore}; TargetSelectionEmpty={targetsEmpty}; TargetSelectionMissingAfter={targetsMissingAfter}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests classification capacity, generation coalescing, optimistic publication, and root queue completion.
        /// </summary>
        private string TestTransformQueueClassificationGenerationLifecycle(
            MarkdownScenarioCase testCase)
        {
            var classificationStates =
                testCase.DeserializeInput<List<TransformSemanticClassificationState>>(
                    "classification states");
            var completionSubmissions =
                testCase.DeserializeInput<List<TransformQueueCompletionSubmission>>(
                    "completion submissions");
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "classification configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var targetSelector = configuration["targetSelector"];
            var targetWorker = configuration["targetWorker"];
            var classificationWorker = configuration["classificationWorker"];
            var serviceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            service.InitTransformQueue(
                transform.Name,
                targetSelector,
                parallelDegree: parallelDegree);
            var targetClaim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                targetWorker);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var generationOne = database.RequestSemanticClassification(transform);
            var classificationClaimOne = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Classification,
                classificationWorker);
            database.RequestSemanticClassification(transform);
            var generationThree = database.RequestSemanticClassification(transform);
            var completedOne = database.CompleteSemanticClassification(
                transform,
                classificationClaimOne.Claim.ItemId,
                HashQueueClaimToken(classificationClaimOne.Claim.ClaimToken),
                classificationClaimOne.Claim.Generation.Value,
                generationThree.RequestedGeneration,
                classificationStates[0],
                [],
                []);
            var classificationClaimThree = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Classification,
                classificationWorker);
            var generationFour = database.RequestSemanticClassification(transform);
            var completedThree = database.CompleteSemanticClassification(
                transform,
                classificationClaimThree.Claim.ItemId,
                HashQueueClaimToken(classificationClaimThree.Claim.ClaimToken),
                classificationClaimThree.Claim.Generation.Value,
                int.Parse(
                    configuration["racedGeneration"],
                    CultureInfo.InvariantCulture),
                classificationStates[1],
                [],
                []);
            var publicationAfterRace = database.LoadSemanticClassification(transform);
            var classificationClaimFour = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Classification,
                classificationWorker);
            var completedFour = database.CompleteSemanticClassification(
                transform,
                classificationClaimFour.Claim.ItemId,
                HashQueueClaimToken(classificationClaimFour.Claim.ClaimToken),
                classificationClaimFour.Claim.Generation.Value,
                generationFour.RequestedGeneration,
                classificationStates[2],
                [],
                []);
            service.CompleteTransformQueueItem(
                transform.Name,
                targetClaim.Claim.ItemId,
                targetClaim.Claim.ClaimToken,
                completionSubmissions[0]);
            var finalQueue = service.GetTransform(transform.Id).QueueState.Normalize();
            var results = new StringBuilder();
            results.AppendLine("# Classification queue generations");
            results.AppendLine($"InitialRequest={generationOne.RequestedGeneration}");
            results.AppendLine(
                $"IndependentClaims=Target:{targetClaim.Claim.ItemKind}/{targetClaim.Capacity.Active},"
                + $"Classification:{classificationClaimOne.Claim.ItemKind}/{classificationClaimOne.Capacity.Active}");
            results.AppendLine(
                $"FirstClaim=Generation:{classificationClaimOne.Claim.Generation},Requested:{generationThree.RequestedGeneration}");
            results.AppendLine(
                $"FirstComplete=Status:{completedOne.Status},Completed:{completedOne.CompletedGeneration},Requested:{completedOne.RequestedGeneration}");
            results.AppendLine($"CoalescedClaimGeneration={classificationClaimThree.Claim.Generation}");
            results.AppendLine(
                $"RacedComplete=Status:{completedThree.Status},Completed:{completedThree.CompletedGeneration},Requested:{completedThree.RequestedGeneration}");
            results.AppendLine($"PublicationAfterRace={publicationAfterRace.State?.InputHash}");
            results.AppendLine($"LatestClaimGeneration={classificationClaimFour.Claim.Generation}");
            results.AppendLine(
                $"FinalClassification=Status:{completedFour.Status},Completed:{completedFour.CompletedGeneration},Requested:{completedFour.RequestedGeneration}");
            results.AppendLine(
                $"Root=State:{TransformQueueStateSemantics.ResolveRootState(finalQueue)},"
                + $"Pending:{finalQueue.Items.Count(item => item.Status is TransformQueueItemStatus.Pending)},"
                + $"Done:{finalQueue.Items.Count(item => item.Status is TransformQueueItemStatus.Done)}");
            results.AppendLine(
                $"FinalPublication={database.LoadSemanticClassification(transform).State?.InputHash}");
            var failureServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var failureService = failureServiceFixture.Service;
            var failureTransform = failureServiceFixture.Transform;
            failureService.InitTransformQueue(
                failureTransform.Name,
                targetSelector,
                parallelDegree: parallelDegree);
            var failureTargetClaim = failureService.ClaimTransformQueue(
                failureTransform.Name,
                TransformQueueItemKind.Target,
                targetWorker);
            TransformDatabase.Open(failureTransform.DatabaseFilePath)
                .RequestSemanticClassification(failureTransform);
            var failureClaim = failureService.ClaimTransformQueue(
                failureTransform.Name,
                TransformQueueItemKind.Classification,
                classificationWorker);
            failureService.FailTransformQueueItem(
                failureTransform.Name,
                failureClaim.Claim.ItemId,
                failureClaim.Claim.ClaimToken,
                configuration["classificationFailureReason"]);
            var requestAfterFailure = TransformDatabase.Open(failureTransform.DatabaseFilePath)
                .RequestSemanticClassification(failureTransform);
            failureService.CompleteTransformQueueItem(
                failureTransform.Name,
                failureTargetClaim.Claim.ItemId,
                failureTargetClaim.Claim.ClaimToken,
                completionSubmissions[1]);
            var failedTransform = failureService.GetTransform(failureTransform.Id);
            var failedClassification = failedTransform.QueueState.Items.Single(item =>
                item.ItemKind is TransformQueueItemKind.Classification);
            results.AppendLine(
                $"Catastrophic=Root:{TransformQueueStateSemantics.ResolveRootState(failedTransform.QueueState)},"
                + $"Item:{failedClassification.Status},Requested:{requestAfterFailure.RequestedGeneration},"
                + $"Reason:{requestAfterFailure.FailureReason},Target:{failedTransform.TargetStatus.GetTarget("alpha-api").Status}");
            var leaseServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var leaseService = leaseServiceFixture.Service;
            var leaseTransform = leaseServiceFixture.Transform;
            leaseService.InitTransformQueue(
                leaseTransform.Name,
                targetSelector,
                parallelDegree: parallelDegree);
            var leaseDatabase = TransformDatabase.Open(leaseTransform.DatabaseFilePath);
            leaseDatabase.RequestSemanticClassification(leaseTransform);
            var leaseClaim = leaseService.ClaimTransformQueue(
                leaseTransform.Name,
                TransformQueueItemKind.Classification,
                classificationWorker);
            ExpireQueueLease(leaseTransform.DatabaseFilePath, leaseClaim.Claim.ItemId);
            var expiredClassification = leaseDatabase.ReconcileAbandonedIteration(
                    leaseTransform,
                    DateTime.UtcNow)
                .Items.Single(item =>
                    item.Failed.ItemId == leaseClaim.Claim.ItemId)
                .Failed;
            results.AppendLine(
                $"ExpiredClassification=Status:{expiredClassification.Status},"
                + $"Generation:{expiredClassification.CompletedGeneration}/{expiredClassification.RequestedGeneration},"
                + $"Reason:{expiredClassification.FailureReason}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Hashes an opaque queue claim token using the persisted queue wire format.
        /// </summary>
        private static string HashQueueClaimToken(string token) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        /// <summary>
        /// Tests transform state defaults to the configured user-data root and persists workspace metadata.
        /// </summary>
        private string TestTransformUserDataRootPersistsWorkspaceMetadata(
            MarkdownScenarioCase testCase)
        {
            var workspaceDir = MaterializeScenarioFiles(testCase);
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                workspaceDir);
            FileUtils.WriteFile(
                Path.Combine(workspaceDir, TargetCatalog.DefaultFileName),
                JsonSerializer.Serialize(catalog, Settings.DefaultSerializerOptions));
            var settings = testCase.DeserializeInput<Settings>("settings") with {
                WorkspaceDirectory = workspaceDir,
                DataRoot = dataRoot
            };
            var service = new TransformService(settings);
            var created = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("contract"));
            var transform = service.GetTransform(created.TransformId);
            var metadata = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath).LoadWorkspaceMetadata();
            var expectedWorkspaceKey = TransformDataPaths.CreateWorkspaceKey(workspaceDir);
            var homeRoot = TransformDataPaths.CanonicalizeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var defaultDataRoot = TransformDataPaths.ResolveDataRoot();
            var settingsDataRoot = TransformDataPaths.ResolveDataRoot(new Settings { DataRoot = "~/compose-data-check" });
            var fileSystemRoot = Path.GetPathRoot(workspaceDir);
            var results = new StringBuilder();
            results.AppendLine("# State");
            results.AppendLine($"ServiceStateUnderDataRoot={PathUtils.IsUnderDirectory(service.StateDirectory, dataRoot)}");
            results.AppendLine($"ServiceStateUnderWorkspace={PathUtils.IsUnderDirectory(service.StateDirectory, workspaceDir)}");
            results.AppendLine($"TransformStateUnderServiceState={PathUtils.IsUnderDirectory(transform.StateDirectory, service.StateDirectory)}");
            results.AppendLine($"WorkspaceJsonExists={File.Exists(Path.Combine(service.StateDirectory, "workspace.json"))}");
            results.AppendLine($"DefaultDataRootIsHiddenCompose={Path.GetFileName(defaultDataRoot) == ".compose"}");
            results.AppendLine($"DefaultDataRootUnderHome={TransformDataPaths.IsPathUnderDirectory(defaultDataRoot, homeRoot)}");
            results.AppendLine($"SettingsDataRootUnderHome={TransformDataPaths.IsPathUnderDirectory(settingsDataRoot, homeRoot)}");
            results.AppendLine($"RootContainmentWorks={TransformDataPaths.IsPathUnderDirectory(Path.Combine(fileSystemRoot, "compose-root-child"), fileSystemRoot)}");
            results.AppendLine("# Metadata");
            results.AppendLine($"WorkspaceKeyMatches={metadata.WorkspaceKey == expectedWorkspaceKey}");
            results.AppendLine($"WorkspaceRootMatches={PathUtils.Normalize(metadata.WorkspaceRoot) == PathUtils.Normalize(workspaceDir)}");
            results.AppendLine($"TransformWorkspaceRootMatches={PathUtils.Normalize(transform.WorkspaceMetadata.WorkspaceRoot) == PathUtils.Normalize(workspaceDir)}");
            results.AppendLine($"TransformIdVersion={transform.Id[14]}");
            results.AppendLine($"TargetsBeforeFirstIteration={transform.Targets.Count}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests root Compose catalog storage indexes workspaces and UUIDv7 transform databases.
        /// </summary>
        private string TestComposeCatalogStorageProjection(
            MarkdownScenarioCase testCase)
        {
            var contract = testCase.DeserializeInput<TransformContract>("contract");
            var workspaceNames =
                testCase.DeserializeInput<List<string>>("workspace names");
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceA = CreateCatalogWorkspace(testCase, workspaceNames[0]);
            var workspaceB = CreateCatalogWorkspace(testCase, workspaceNames[1]);
            var serviceA = new TransformService(
                CreateCatalogSettings(testCase, workspaceA, dataRoot));
            var serviceB = new TransformService(
                CreateCatalogSettings(testCase, workspaceB, dataRoot));
            var createdA = serviceA.CreateTransformFromContract(contract);
            var createdB = serviceB.CreateTransformFromContract(contract);
            var transformA = serviceA.GetTransform(createdA.TransformId);
            var transformB = serviceB.GetTransform(createdB.TransformId);
            var rootDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            var preferenceKey = testCase.RequireString("preferenceKey");
            rootDatabase.UpsertUserPreference(
                preferenceKey,
                testCase.RequireString("preferenceValue"));
            var storedPreference = rootDatabase.LoadUserPreference(preferenceKey);
            var catalog = rootDatabase.LoadSnapshot();
            using var rootConnection = new SqliteConnection($"Data Source={StorageUtils.GetRootDatabasePathForDataRoot(dataRoot)}");
            rootConnection.Open();
            using var transformConnection = new SqliteConnection($"Data Source={transformA.DatabaseFilePath}");
            transformConnection.Open();
            var results = new StringBuilder();
            results.AppendLine("# Root database schema");
            AppendStorageMetadata(results, rootConnection);
            results.AppendLine($"Tables={string.Join(",", QueryNames(rootConnection, "table"))}");
            AppendColumns(results, rootConnection, "storage_metadata");
            AppendColumns(results, rootConnection, "workspaces");
            AppendColumns(results, rootConnection, "transforms");
            AppendColumns(results, rootConnection, "transform_sessions");
            AppendColumns(results, rootConnection, "user_preferences");
            results.AppendLine($"UserPreference={storedPreference}");
            results.AppendLine("# Transform metadata");
            AppendStorageMetadata(results, transformConnection);
            results.AppendLine($"TransformAIdVersion={transformA.Id[14]}");
            results.AppendLine($"TransformBIdVersion={transformB.Id[14]}");
            results.AppendLine($"IdsDistinct={transformA.Id != transformB.Id}");
            results.AppendLine($"NamesMatch={transformA.Name == transformB.Name}");
            results.AppendLine($"TransformAFlatPath={NormalizeDatabaseCatalogPath(dataRoot, transformA.DatabaseFilePath)}");
            results.AppendLine($"TransformBFlatPath={NormalizeDatabaseCatalogPath(dataRoot, transformB.DatabaseFilePath)}");
            results.AppendLine("# Catalog rows");
            results.AppendLine($"WorkspaceCount={catalog.Workspaces.Count}");
            results.AppendLine($"TransformCount={catalog.Transforms.Count}");
            foreach (var workspace in catalog.Workspaces.OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"Workspace={workspace.DisplayName}|{NormalizeDatabaseCatalogPath(dataRoot, workspace.WorkspaceRoot)}|{workspace.Id.Length}");
            }
            foreach (var transform in catalog.Transforms.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"Transform={transform.Name}|v{transform.Id[14]}|workspace={transform.WorkspaceId?.Length}|db={NormalizeDatabaseCatalogPath(dataRoot, transform.DatabasePath)}|status={transform.CurrentStatus}");
            }
            using (var legacyCommand = rootConnection.CreateCommand()) {
                legacyCommand.CommandText = testCase.RequireInput("legacy catalog sql").Text;
                legacyCommand.ExecuteNonQuery();
            }
            var legacyDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            var legacyCatalog = legacyDatabase.LoadSnapshot();
            results.AppendLine($"LegacyCatalogCompatible={legacyCatalog.Transforms.Select(row => row.Id).Order().SequenceEqual(catalog.Transforms.Select(row => row.Id).Order()) && legacyDatabase.LoadUserPreference(preferenceKey) == storedPreference}");
            using (var legacyCommand = rootConnection.CreateCommand()) {
                legacyCommand.CommandText = testCase.RequireInput("legacy catalog assertion").Text;
                results.AppendLine($"LegacyRowsPreserved={legacyCommand.ExecuteScalar() is long rows && rows == 1}");
            }
            rootConnection.Close();
            transformConnection.Close();
            DropColumn(
                StorageUtils.GetRootDatabasePathForDataRoot(dataRoot),
                "transforms",
                "delete_pending_at");
            AppendExceptionSummary(
                results,
                "RemovedCatalogColumn",
                () => RootDatabase.OpenForDataRoot(dataRoot).LoadSnapshot());
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests deleting a catalog-backed transform removes dashboard catalog and state entries.
        /// </summary>
        private async Task<string> TestComposeCatalogDeleteRemovesDashboardTransform(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var created = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("contract"));
            var transform = service.GetTransform(created.TransformId);
            var stateDirectory = transform.StateDirectory;
            var databasePath = transform.DatabaseFilePath;
            var catalogBefore = RootDatabase.OpenForDataRoot(dataRoot).LoadSnapshot();
            var catalogContainsBefore = catalogBefore.Transforms.Any(row => row.Id == transform.Id);
            var stateDirectoryExistsBefore = Directory.Exists(stateDirectory);
            var databaseFileExistsBefore = File.Exists(databasePath);
            Directory.Delete(workspaceDir, recursive: true);
            var catalogService = TransformCatalogService.OpenForDataRoot(dataRoot);
            var deleteResult = catalogService.DeleteTransformState(
                transform.WorkspaceMetadata.WorkspaceKey,
                transform.Id,
                confirmed: true);
            await TransformCleanup.DrainAsync(
                dataRoot,
                static (_, _) => Task.CompletedTask);
            var catalogAfter = RootDatabase.OpenForDataRoot(dataRoot).LoadSnapshot();
            var summariesAfter = catalogService.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey).Transforms;
            var results = new StringBuilder();
            results.AppendLine("# Before delete");
            results.AppendLine($"CatalogContainsTransform={catalogContainsBefore}");
            results.AppendLine($"StateDirectoryExists={stateDirectoryExistsBefore}");
            results.AppendLine($"DatabaseFileExists={databaseFileExistsBefore}");
            AppendServiceDeleteSummary(results, "Delete confirmed", deleteResult);
            results.AppendLine("# After delete");
            results.AppendLine($"CatalogContainsTransform={catalogAfter.Transforms.Any(row => row.Id == transform.Id)}");
            results.AppendLine($"StateDirectoryExists={Directory.Exists(stateDirectory)}");
            results.AppendLine($"DatabaseFileExists={File.Exists(databasePath)}");
            results.AppendLine($"WorkspaceCount={catalogAfter.Workspaces.Count}");
            results.AppendLine($"TransformCount={catalogAfter.Transforms.Count}");
            results.AppendLine($"ServiceListContainsTransform={summariesAfter.Any(summary => summary.Id == transform.Id)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests incompatible transform databases remain listable for delete cleanup without loading stale state.
        /// </summary>
        private async Task<string> TestComposeCatalogListsIncompatibleTransformForCleanup(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var contract = testCase.DeserializeInput<TransformContract>("contract");
            var created = service.CreateTransformFromContract(contract);
            var sibling = service.CreateTransformFromContract(contract with {
                Name = $"{contract.Name} sibling"
            });
            var foreignWorkspace = CreateCatalogWorkspace(
                testCase,
                "foreign-workspace");
            var foreignService = new TransformService(
                CreateCatalogSettings(testCase, foreignWorkspace, dataRoot));
            var foreign = foreignService.CreateTransformFromContract(contract with {
                Name = "Foreign unavailable transform"
            });
            var foreignTransform = foreignService.GetTransform(foreign.TransformId);
            DropTable(
                foreignTransform.DatabaseFilePath,
                "issue_evidence_row_groundings");
            var transform = service.GetTransform(created.TransformId);
            DropTable(transform.DatabaseFilePath, "issue_evidence_row_groundings");
            var unique = service.CreateTransformFromContract(contract with {
                Name = "Current unique transform"
            });
            var summaries = service.ListTransforms();
            var summary = summaries.Single(item => item.Id == transform.Id);
            var directIdError = CaptureExceptionSummary(() => service.GetTransform(transform.Id));
            var directNameError = CaptureExceptionSummary(() => service.GetTransform(transform.Name));
            var sharedPrefixLength = 0;
            while (sharedPrefixLength < transform.Id.Length
                && sharedPrefixLength < sibling.TransformId.Length
                && transform.Id[sharedPrefixLength] == sibling.TransformId[sharedPrefixLength]) {
                sharedPrefixLength++;
            }
            if (sharedPrefixLength == 0) {
                throw new InvalidDataException("Test transforms require a shared id prefix.");
            }
            var ambiguousPrefix = transform.Id[..sharedPrefixLength];
            var prefixError = CaptureExceptionSummary(() =>
                service.GetTransform(ambiguousPrefix));
            var duplicateNameError = CaptureExceptionSummary(() =>
                service.CreateTransformFromContract(contract));
            var strictLoadError = CaptureExceptionSummary(() =>
                Transform.LoadAll(dataRoot));
            var deleteResult = service.DeleteTransform(transform.Id, confirmed: true);
            await TransformCleanup.DrainAsync(
                dataRoot,
                static (_, _) => Task.CompletedTask);
            var catalogAfter = RootDatabase.OpenForDataRoot(dataRoot).LoadSnapshot();
            var results = new StringBuilder();
            results.AppendLine("# Incompatible list");
            results.AppendLine($"SummaryCount={summaries.Count}");
            results.AppendLine($"IsIncompatible={summary.IsIncompatible}");
            results.AppendLine($"Presentation={summary.StatusPresentation.State}|{summary.StatusPresentation.Label}|{summary.StatusPresentation.Tone}");
            results.AppendLine($"ReadyToRun={summary.Readiness.ReadyToRun}");
            results.AppendLine($"Blocker={summary.Readiness.Blockers.Single().Code}");
            results.AppendLine($"ForeignUnavailableIgnored={unique.TransformId is not null}");
            results.AppendLine($"DirectIdError={NormalizeTransformDatabasePath(directIdError)}");
            results.AppendLine($"DirectNameError={NormalizeTransformDatabasePath(directNameError)}");
            results.AppendLine(
                $"PrefixError={prefixError.Replace(ambiguousPrefix, "<PREFIX>", StringComparison.Ordinal)}");
            results.AppendLine($"DuplicateNameError={duplicateNameError}");
            results.AppendLine(
                $"StrictLoadError={NormalizeTransformDatabasePath(strictLoadError)
                    .Replace(transform.Id, "!TRANSFORM!", StringComparison.Ordinal)}");
            AppendServiceDeleteSummary(results, "Delete incompatible", deleteResult);
            results.AppendLine("# After delete");
            results.AppendLine($"CatalogContainsTransform={catalogAfter.Transforms.Any(row => row.Id == transform.Id)}");
            results.AppendLine($"StateDirectoryExists={Directory.Exists(transform.StateDirectory)}");
            results.AppendLine($"DatabaseFileExists={File.Exists(transform.DatabaseFilePath)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests the fast catalog projection marks compatible, incompatible, and missing transform storage.
        /// </summary>
        private string TestComposeCatalogCompatibilityProbeProjection(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var contracts =
                testCase.DeserializeInput<List<TransformContract>>("contracts");
            var compatible = service.GetTransform(service.CreateTransformFromContract(
                contracts[0]).TransformId);
            var incompatible = service.GetTransform(service.CreateTransformFromContract(
                contracts[1]).TransformId);
            var missing = service.GetTransform(service.CreateTransformFromContract(
                contracts[2]).TransformId);
            var catalog = TransformCatalogService.OpenForDataRoot(dataRoot);
            var before = catalog.GetWorkspace(compatible.WorkspaceMetadata.WorkspaceKey);
            DropTable(incompatible.DatabaseFilePath, "issue_evidence_row_groundings");
            TestRunDiagnostics.ClearDatabasePools();
            File.Delete(missing.DatabaseFilePath);
            var after = catalog.GetWorkspace(compatible.WorkspaceMetadata.WorkspaceKey);
            var compatibleSummary = after.Transforms.Single(summary => summary.Id == compatible.Id);
            var incompatibleSummary = after.Transforms.Single(summary => summary.Id == incompatible.Id);
            var missingSummary = after.Transforms.Single(summary => summary.Id == missing.Id);
            var movedWorkspaceDir = workspaceDir + "-unavailable";
            Directory.Move(workspaceDir, movedWorkspaceDir);
            TransformCatalogWorkspace unavailableWorkspace;
            try {
                unavailableWorkspace = catalog.GetWorkspace(compatible.WorkspaceMetadata.WorkspaceKey);
            }
            finally {
                Directory.Move(movedWorkspaceDir, workspaceDir);
            }
            var restoredWorkspace = catalog.GetWorkspace(compatible.WorkspaceMetadata.WorkspaceKey);
            var workspaceUnavailable = unavailableWorkspace.Transforms.All(summary =>
                summary.IsUnavailable
                && !summary.IsIncompatible
                && summary.StatusPresentation.State == "unavailable"
                && summary.StatusPresentation.Tone == "warning"
                && summary.UnavailabilityReason.Contains(workspaceDir));
            var workspaceStatusPreserved = unavailableWorkspace.Transforms.All(summary =>
                summary.CurrentStatus == after.Transforms.Single(original => original.Id == summary.Id).CurrentStatus);
            var staleDeleted = catalog.TryDeleteStaleTransform(
                compatible.WorkspaceMetadata.WorkspaceKey,
                missing.Id,
                out var staleDeleteResult);
            var results = new StringBuilder();
            results.AppendLine($"BeforeCompatible={before.Transforms.All(summary => !summary.IsIncompatible && !summary.IsUnavailable)}");
            results.AppendLine(
                $"Compatible={compatibleSummary.IsIncompatible}|{compatibleSummary.StatusPresentation.State}|" +
                $"{compatibleSummary.IncompatibilityReason ?? "none"}");
            results.AppendLine(
                $"Incompatible={incompatibleSummary.IsIncompatible}|{incompatibleSummary.StatusPresentation.State}|" +
                $"{incompatibleSummary.StatusPresentation.Label}|hasReason={!string.IsNullOrWhiteSpace(incompatibleSummary.IncompatibilityReason)}");
            results.AppendLine(
                $"Missing={missingSummary.IsUnavailable}|incompatible={missingSummary.IsIncompatible}|{missingSummary.StatusPresentation.State}|" +
                $"{missingSummary.StatusPresentation.Label}|hasReason={!string.IsNullOrWhiteSpace(missingSummary.UnavailabilityReason)}");
            results.AppendLine($"MissingWorkspace={workspaceUnavailable}");
            results.AppendLine($"MissingWorkspaceStatusPreserved={workspaceStatusPreserved}");
            results.AppendLine($"RestoredWorkspace={restoredWorkspace.Transforms.SequenceEqual(after.Transforms)}");
            results.AppendLine($"MissingVisible={after.Transforms.Any(summary => summary.Id == missing.Id)}");
            results.AppendLine($"MissingDeleted={staleDeleted}|result={staleDeleteResult?.TransformId == missing.Id}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests transient compatibility failures retry while confirmed incompatibility remains cached.
        /// </summary>
        private string TestComposeCatalogCompatibilityProbeCaching(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var transform = service.GetTransform(service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("contract")).TransformId);
            var transientResponses =
                testCase.DeserializeInput<List<string>>("compatibility responses");
            var catalog = TransformCatalogService.OpenForDataRoot(dataRoot);
            var workspaceId = transform.WorkspaceMetadata.WorkspaceKey;
            var transientCalls = 0;
            TransformCatalogService.SetCompatibilityProbe(path => {
                transientCalls++;
                if (transientCalls == 1) throw new UnauthorizedAccessException(transientResponses[0]);
                if (transientCalls == 2) throw new IOException(transientResponses[1]);
                if (transientCalls == 3) throw new SqliteException(transientResponses[2], 5);
                TransformDatabase.ProbeStorageCompatibility(path);
            });
            try {
                var transientAccess = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var transientIo = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var transientSqlite = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var recovered = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var cachedCompatible = catalog.GetWorkspace(workspaceId).Transforms.Single();
                DropTable(transform.DatabaseFilePath, "issue_evidence_row_groundings");
                TestRunDiagnostics.ClearDatabasePools();
                var incompatibleCalls = 0;
                TransformCatalogService.SetCompatibilityProbe(path => {
                    incompatibleCalls++;
                    TransformDatabase.ProbeStorageCompatibility(path);
                });
                var incompatible = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var callsAfterIncompatible = incompatibleCalls;
                var cachedIncompatible = catalog.GetWorkspace(workspaceId).Transforms.Single();
                var transientUnavailable = new[] { transientAccess, transientIo, transientSqlite }.All(summary =>
                    summary.IsUnavailable
                    && !summary.IsIncompatible
                    && summary.StatusPresentation.State == "unavailable"
                    && summary.StatusPresentation.Label == "Unavailable transform"
                    && !string.IsNullOrWhiteSpace(summary.UnavailabilityReason));
                var results = new StringBuilder();
                results.AppendLine($"TransientUnavailable={transientUnavailable}");
                results.AppendLine($"TransientRetried={transientCalls == 4}|recovered={!recovered.IsIncompatible && !recovered.IsUnavailable}|compatibleCached={!cachedCompatible.IsIncompatible && !cachedCompatible.IsUnavailable}");
                results.AppendLine($"IncompatibleCached={incompatibleCalls == callsAfterIncompatible}|first={incompatible.IsIncompatible}|second={cachedIncompatible.IsIncompatible}");
                return results.ToString().TrimEnd();
            }
            finally {
                TransformCatalogService.ResetCompatibilityProbeCache();
            }
        }

        /// <summary>
        /// Tests a side-effecting run refreshes the root catalog from durable transform state.
        /// </summary>
        private async Task<string> TestComposeCatalogRefreshesAfterTransformRun(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var responses =
                testCase.DeserializeInput<Dictionary<string, string>>("run responses");
            var faultExecution = false;
            Task executor(TransformTarget target, bool resume, string guidance, string patternScope, string model, TransformQueueClaim queueClaim, Microsoft.Extensions.Logging.ILogger log, CancellationToken cancellationToken)
            {
                if (faultExecution) {
                    return Task.FromException(new InvalidOperationException(responses["fault"]));
                }
                var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
                database.RecordTargetPass(
                    target.Root,
                    target,
                    new TargetPassUpdate {
                        Claim = queueClaim,
                        ObservedAt = DateTime.UtcNow,
                        HadChanges = false,
                        PassSummary = responses["passSummary"]
                    });
                database.SetDecisionKind(
                    target.Root,
                    target,
                    new TargetExecutionDecisionUpdate {
                        Claim = queueClaim,
                        Decision = ExecutionDecisionKind.Done,
                        Reason = responses["decisionReason"]
                    });
                return Task.CompletedTask;
            }
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot),
                transformTargetExecutor: executor);
            var transform = service.GetTransform(service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("contract")).TransformId);
            var selector = testCase.DeserializeInput<string>("selector");
            var catalog = TransformCatalogService.OpenForDataRoot(dataRoot);
            var before = catalog.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey)
                .Transforms.Single(summary => summary.Id == transform.Id);
            await service.RunTransformAsync(transform.Id, selector, dryRun: true, logger: logger);
            var afterDryRun = catalog.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey)
                .Transforms.Single(summary => summary.Id == transform.Id);
            await service.RunTransformAsync(transform.Id, selector, acceptCriteria: true, logger: logger);
            var afterIteration = catalog.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey)
                .Transforms.Single(summary => summary.Id == transform.Id);
            var beforePreStartFailure = afterIteration;
            var preStartFailed = false;
            try {
                await service.RunTransformAsync(transform.Id, selector, logger: logger);
            }
            catch (InvalidOperationException) {
                preStartFailed = true;
            }
            var afterPreStartFailure = catalog.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey)
                .Transforms.Single(summary => summary.Id == transform.Id);
            faultExecution = true;
            var faultResult = await service.RunTransformAsync(
                transform.Id,
                selector,
                acceptCriteria: true,
                logger: logger);
            var afterFault = catalog.GetWorkspace(transform.WorkspaceMetadata.WorkspaceKey)
                .Transforms.Single(summary => summary.Id == transform.Id);
            var dryRunUnchanged = afterDryRun.CurrentStatus == before.CurrentStatus
                && afterDryRun.CompletedTargetCount == before.CompletedTargetCount
                && afterDryRun.UpdatedAt == before.UpdatedAt
                && afterDryRun.LastOpenedAt == before.LastOpenedAt;
            var preStartUnchanged = preStartFailed
                && afterPreStartFailure.CurrentStatus == beforePreStartFailure.CurrentStatus
                && afterPreStartFailure.CompletedTargetCount == beforePreStartFailure.CompletedTargetCount
                && afterPreStartFailure.UpdatedAt == beforePreStartFailure.UpdatedAt
                && afterPreStartFailure.LastOpenedAt == beforePreStartFailure.LastOpenedAt;
            var results = new StringBuilder();
            results.AppendLine(
                $"Before={before.CurrentStatus}|completed={before.CompletedTargetCount}/{before.TargetCount}|changed={before.ChangedFileCount}");
            results.AppendLine($"DryRunUnchanged={dryRunUnchanged}");
            results.AppendLine(
                $"After={afterIteration.CurrentStatus}|completed={afterIteration.CompletedTargetCount}/{afterIteration.TargetCount}|changed={afterIteration.ChangedFileCount}");
            results.AppendLine($"TimestampsAdvanced={afterIteration.UpdatedAt >= before.UpdatedAt && afterIteration.LastOpenedAt > before.LastOpenedAt}");
            results.AppendLine($"PreStartFailureUnchanged={preStartUnchanged}");
            results.AppendLine(
                $"Fault={afterFault.CurrentStatus}|ok={faultResult.Ok}|completed={afterFault.CompletedTargetCount}/{afterFault.TargetCount}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests pending catalog deletes hide transform state from rehydration and retry cleanup.
        /// </summary>
        private async Task<string> TestComposeCatalogPendingDeleteRetriesStateCleanup(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var created = service.CreateTransformFromContract(
                testCase.DeserializeInput<TransformContract>("contract"));
            var transform = service.GetTransform(created.TransformId);
            var stateDirectory = transform.StateDirectory;
            var databasePath = transform.DatabaseFilePath;
            var rootDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            var configDirectory = Path.Combine(dataRoot, "copilot-config");
            rootDatabase.RegisterTransformSession(transform.Id, "session-deleted", configDirectory);
            rootDatabase.RegisterTransformSession(transform.Id, "session-retry", configDirectory);
            rootDatabase.RegisterTransformSession(transform.Id, "session-missing", configDirectory);
            rootDatabase.MarkTransformDeletePending(new TransformRecord {
                Id = transform.Id,
                WorkspaceId = transform.WorkspaceMetadata.WorkspaceKey,
                Name = transform.Name,
                StateDirectory = transform.StateDirectory,
                DatabasePath = transform.DatabaseFilePath,
                CurrentStatus = transform.Status.ToString(),
                TargetCount = transform.Targets.Count,
                CreatedAt = transform.CreatedAt,
                UpdatedAt = transform.UpdatedAt,
                LastOpenedAt = DateTime.UtcNow
            });
            var before = rootDatabase.LoadSnapshot();
            var pendingBefore = rootDatabase.LoadPendingTransformDeletes(transform.WorkspaceMetadata.WorkspaceKey);
            var sessionsBefore = rootDatabase.LoadPendingTransformSessions(transform.Id);
            var stateDirectoryExistsBefore = Directory.Exists(stateDirectory);
            var databaseFileExistsBefore = File.Exists(databasePath);
            var firstPassCalls = new List<string>();
            await TransformCleanup.DrainAsync(
                dataRoot,
                (session, _) => {
                    firstPassCalls.Add(session.SessionId);
                    if (session.SessionId == "session-retry") {
                        throw new IOException("The session store is temporarily locked.");
                    }
                    return Task.CompletedTask;
                });
            var afterFirstPass = rootDatabase.LoadSnapshot();
            var pendingAfterFirstPass = rootDatabase.LoadPendingTransformDeletes(
                transform.WorkspaceMetadata.WorkspaceKey);
            var sessionsAfterFirstPass = rootDatabase.LoadPendingTransformSessions(transform.Id);
            var retainedSession = sessionsAfterFirstPass.Single();
            var stateDirectoryExistsAfterFirstPass = Directory.Exists(stateDirectory);
            var secondPassCalls = new List<string>();
            await TransformCleanup.DrainAsync(
                dataRoot,
                (session, _) => {
                    secondPassCalls.Add(session.SessionId);
                    return Task.CompletedTask;
                });
            var summaries = service.ListTransforms();
            var after = rootDatabase.LoadSnapshot();
            var pendingAfter = rootDatabase.LoadPendingTransformDeletes(transform.WorkspaceMetadata.WorkspaceKey);
            var results = new StringBuilder();
            results.AppendLine("# Before cleanup");
            results.AppendLine($"CatalogContainsTransform={before.Transforms.Any(row => row.Id == transform.Id)}");
            results.AppendLine($"PendingDeleteCount={pendingBefore.Count}");
            results.AppendLine($"PendingSessionCount={sessionsBefore.Count}");
            results.AppendLine($"SessionConfigPreserved={sessionsBefore.All(session => session.ConfigDirectory == configDirectory)}");
            results.AppendLine($"StateDirectoryExists={stateDirectoryExistsBefore}");
            results.AppendLine($"DatabaseFileExists={databaseFileExistsBefore}");
            results.AppendLine("# After failed cleanup");
            results.AppendLine($"CatalogContainsTransform={afterFirstPass.Transforms.Any(row => row.Id == transform.Id)}");
            results.AppendLine($"PendingDeleteCount={pendingAfterFirstPass.Count}");
            results.AppendLine($"PendingSessionCount={sessionsAfterFirstPass.Count}");
            results.AppendLine($"RetainedSession={retainedSession.SessionId}|attempts={retainedSession.DeleteAttemptCount}|error={retainedSession.LastDeleteError}");
            results.AppendLine($"DeleteCalls={string.Join(",", firstPassCalls.Order(StringComparer.Ordinal))}");
            results.AppendLine($"StateDirectoryExists={stateDirectoryExistsAfterFirstPass}");
            results.AppendLine("# After retry");
            results.AppendLine($"CatalogContainsTransform={after.Transforms.Any(row => row.Id == transform.Id)}");
            results.AppendLine($"PendingDeleteCount={pendingAfter.Count}");
            results.AppendLine($"DeleteCalls={string.Join(",", secondPassCalls.Order(StringComparer.Ordinal))}");
            results.AppendLine($"StateDirectoryExists={Directory.Exists(stateDirectory)}");
            results.AppendLine($"DatabaseFileExists={File.Exists(databasePath)}");
            results.AppendLine($"ServiceListContainsTransform={summaries.Any(summary => summary.Id == transform.Id)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests catalog reconciliation follows valid transform state and prunes missing state.
        /// </summary>
        private string TestComposeCatalogReconcilesWithTransformState(
            MarkdownScenarioCase testCase)
        {
            var dataRoot = Path.Combine(CreateTempDirectory(), "compose-data");
            var workspaceDir = CreateCatalogWorkspace(
                testCase,
                testCase.DeserializeInput<string>("workspace name"));
            var service = new TransformService(
                CreateCatalogSettings(testCase, workspaceDir, dataRoot));
            var contracts =
                testCase.DeserializeInput<List<TransformContract>>("contracts");
            var rehydrateContract = contracts[0];
            var pruneContract = contracts[1];
            var rehydrateCreated = service.CreateTransformFromContract(rehydrateContract);
            var pruneCreated = service.CreateTransformFromContract(pruneContract);
            var rehydrateTransform = service.GetTransform(rehydrateCreated.TransformId);
            var pruneTransform = service.GetTransform(pruneCreated.TransformId);
            var rootDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            rootDatabase.DeleteTransform(rehydrateTransform.Id);
            TestRunDiagnostics.ClearDatabasePools();
            Directory.Delete(pruneTransform.StateDirectory, recursive: true);
            var before = rootDatabase.LoadSnapshot();
            var summaries = service.ListTransforms();
            var after = rootDatabase.LoadSnapshot();
            var results = new StringBuilder();
            results.AppendLine("# Before reconcile");
            results.AppendLine($"RehydrateCatalogRow={before.Transforms.Any(row => row.Id == rehydrateTransform.Id)}");
            results.AppendLine($"PruneCatalogRow={before.Transforms.Any(row => row.Id == pruneTransform.Id)}");
            results.AppendLine($"RehydrateStateExists={File.Exists(rehydrateTransform.DatabaseFilePath)}");
            results.AppendLine($"PruneStateExists={File.Exists(pruneTransform.DatabaseFilePath)}");
            results.AppendLine("# After reconcile");
            results.AppendLine($"RehydrateCatalogRow={after.Transforms.Any(row => row.Id == rehydrateTransform.Id)}");
            results.AppendLine($"PruneCatalogRow={after.Transforms.Any(row => row.Id == pruneTransform.Id)}");
            results.AppendLine($"SummaryContainsRehydrated={summaries.Any(summary => summary.Id == rehydrateTransform.Id)}");
            results.AppendLine($"SummaryContainsPruned={summaries.Any(summary => summary.Id == pruneTransform.Id)}");
            results.AppendLine($"TransformCount={after.Transforms.Count}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests exact pattern instances, occurrences, facts, shapes, and edges use the normalized changed-region source of truth.
        /// </summary>
        private string TestTransformPatternChangeAnchors(
            MarkdownScenarioCase testCase)
        {
            var workspaceDir = MaterializeScenarioFiles(testCase);
            var targetDir = Path.Combine(workspaceDir, "target");
            var filePath = Path.Combine(targetDir, "src", "App.config");
            var secondaryFilePath = Path.Combine(targetDir, "src", "Secondary.config");
            var stateDir = Path.Combine(workspaceDir, Settings.ArtifactDirectoryPath);
            var targets = new TargetCatalog {
                Targets = [
                    new TargetEntry { Id = "target", LocalPath = targetDir }
                ]
            };
            var targetsPath = Path.Combine(workspaceDir, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(targetsPath, JsonSerializer.Serialize(targets, Settings.DefaultSerializerOptions));
            var transform = CreateContractTransform(
                testCase.RequireInput("goal").Text,
                stateDir,
                targets);
            var target = transform.GetFirstTarget();
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Validations = [
                    testCase.DeserializeInput<TransformContractValidation>(
                        "validation contract")
                ]
            });
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var hunkAnchors = testCase.DeserializeInput<
                Dictionary<string, List<TransformDiffHunk>>>("hunk anchors");
            var authoredFileEvidence =
                DeserializeAuthoredFileEvidenceCapture(testCase, "file evidence");
            var fileEvidence = authoredFileEvidence with {
                TargetId = target.Id,
                Changes = [.. authoredFileEvidence.Changes.Select(change => change with {
                    Path = Path.Combine(targetDir, change.Path),
                    Diff = testCase.RequireInput($"diff {change.Path}").Text,
                    HunksJson = JsonSerializer.Serialize(
                        hunkAnchors[change.Path],
                        Settings.DefaultSerializerOptions)
                })]
            };
            var passUpdate = testCase.DeserializeInput<TargetPassUpdate>("pass update");
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                transform,
                target,
                passUpdate with {
                    ChangedFiles = [.. passUpdate.ChangedFiles.Select(file =>
                        new FileTransform(
                            Path.Combine(targetDir, file.FilePath),
                            file.ChangeType))],
                    FileEvidenceCapture = fileEvidence,
                    CurrentFileEvidenceCapture = fileEvidence
                });
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            TransformIssueEvidenceCapture NormalizeIssueCapture(
                TransformIssueEvidenceCapture capture)
            {
                return capture with {
                    FileEvidenceCaptureId = fileEvidence.CaptureId,
                    TargetId = target.Id,
                    ExecutionRevision = snapshot.ExecutionRevision,
                    Rows = [.. capture.Rows.Select(row => row with {
                        TargetId = target.Id,
                        IssueCaptureId = capture.IssueCaptureId,
                        FilePath = Path.Combine(targetDir, row.FilePath)
                    })]
                };
            }
            var issueCaptures = testCase
                .DeserializeInput<List<TransformIssueEvidenceCapture>>(
                    "issue evidence captures")
                .Select(NormalizeIssueCapture)
                .ToList();
            database.RecordIssueEvidenceCapture(transform, issueCaptures[0]);
            database.MaterializeTargetEditGroups(transform, target);
            foreach (var capture in issueCaptures.Skip(1)) {
                database.RecordIssueEvidenceCapture(transform, capture);
            }
            var editGroups = database.LoadTransformEditGroups(transform);
            var correlation = database.LoadTransformCorrelationReport(transform);
            var service = new TransformService(new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            }, stateDir);
            var results = new StringBuilder();
            Func<TransformEvidenceEdge, string> edgeKey = edge => string.Join(
                "\u001f",
                edge.EditKey,
                edge.EditGroupId,
                edge.File,
                edge.PostFixLine,
                edge.EvidenceKind,
                edge.EvidenceId,
                edge.EvidenceRole,
                edge.DiffSide,
                edge.Method,
                edge.Code,
                edge.Status,
                edge.TargetId);
            var expectedEdgeKeys = correlation.Edges
                .Select(edgeKey)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
            var scopedEdgeKeys = editGroups
                .SelectMany(group => database.LoadTransformEvidenceEdges(transform, group.Id))
                .Select(edgeKey)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
            results.AppendLine(
                $"# Correlation captures:unrelatedExcluded={correlation.Edges.All(edge => edge.Code != "UNRELATED")} " +
                $"scopedMatches={expectedEdgeKeys.SequenceEqual(scopedEdgeKeys)}");
            var evidence = service.GetTransformEvidenceCatalog(transform.Id);
            var issueIndexRow = evidence.Evidence.Issues.Count > 0 ? evidence.Evidence.Issues[0] : null;
            if (issueIndexRow is not null) {
                var issueTargetId = issueIndexRow.TargetIds[0];
                var issueKey = !string.IsNullOrWhiteSpace(issueIndexRow.Code)
                    ? issueIndexRow.Code
                    : !string.IsNullOrWhiteSpace(issueIndexRow.IssueId)
                        ? $"issue:{issueIndexRow.IssueId}"
                        : $"fingerprint:{issueIndexRow.Fingerprint}";
                var issueDetail = service.GetTransformEvidenceEntryBatch(
                    transform.Id,
                    TransformEvidenceKinds.Issue,
                    issueKey,
                    targetId: issueTargetId);
                var issueRows = issueDetail.Rows.SelectMany(row => row.Issues).ToList();
                results.AppendLine(
                    $"# Issue detail:key={issueDetail.Key} rows={issueRows.Count} " +
                    $"indexSourceText={(issueIndexRow.SourceText is null ? "omitted" : "present")} " +
                    $"detailSourceText={(issueRows.Any(row => row.SourceText is not null) ? "present" : "none")} " +
                    $"shapeStatus={(issueRows[0].Shapes is null ? "unavailable" : "available")}");
            }
            var validationIndexRow = evidence.Evidence.Validations.Count > 0
                ? evidence.Evidence.Validations[0]
                : null;
            if (validationIndexRow is not null) {
                var validationTargetId = validationIndexRow.AppliesToAllTargets
                    ? target.Id
                    : validationIndexRow.TargetIds[0];
                var validationDetail = service.GetTransformEvidenceEntryBatch(
                    transform.Id,
                    TransformEvidenceKinds.Validation,
                    validationIndexRow.ValidationId,
                    targetId: validationTargetId);
                var validation = validationDetail.Rows.Single().Validation;
                results.AppendLine(
                    $"# Validation detail:key={validationDetail.Key} status={validation.Status} " +
                    $"target={validationTargetId}");
            }
            var locationFiles = evidence.Evidence.Patterns
                .Where(pattern => pattern.AppliesToAllTargets
                    || pattern.TargetIds.Contains(target.Id, StringComparer.OrdinalIgnoreCase))
                .SelectMany(pattern => service.GetTransformEvidenceEntryBatch(
                    transform.Id,
                    TransformEvidenceKinds.Pattern,
                    pattern.PatternId,
                    targetId: target.Id).Rows.SelectMany(row => row.Locations))
                .OrderBy(file => file.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase);
            foreach (var file in locationFiles) {
                results.AppendLine($"# {file.PatternId}:{file.FilePath}:hasDiff={file.HasDiff}");
                foreach (var location in file.Locations
                    .OrderBy(location => location.StartLineNumber ?? int.MaxValue)
                    .ThenBy(location => location.StartColumnNumber ?? int.MaxValue)
                    .ThenBy(location => location.Key, StringComparer.Ordinal)) {
                    var range = location.StartLineNumber is null
                        ? "none"
                        : $"{location.StartLineNumber}:{location.StartColumnNumber}-{location.EndLineNumber}:{location.EndColumnNumber}";
                    var shapes = location.Shapes is null
                        ? "none"
                        : string.Join(",", location.Shapes.Shapes.Select(shape => $"{shape.Name}:{shape.Key}"));
                    results.AppendLine(
                        $"  instance={location.InstanceId} status={location.Status} reason={location.Reason} side={location.Side ?? "none"} " +
                        $"range={range} edit={location.EditKey ?? "none"} fact={location.FactId ?? "none"} shapes={shapes}");
                }
            }
            results.AppendLine("# Pattern fact edges");
            foreach (var edge in correlation.Edges
                .Where(edge => string.Equals(
                    edge.EvidenceKind,
                    TransformEvidenceKinds.Pattern,
                    StringComparison.Ordinal))
                .OrderBy(edge => edge.EvidenceId, StringComparer.Ordinal)
                .ThenBy(edge => edge.EvidenceInstanceId, StringComparer.Ordinal)
                .ThenBy(edge => edge.FactId, StringComparer.Ordinal)) {
                results.AppendLine(
                    $"  pattern={edge.EvidenceId} instance={edge.EvidenceInstanceId ?? "none"} fact={edge.FactId ?? "none"} " +
                    $"side={edge.DiffSide ?? "none"} line={edge.PostFixLine} edit={edge.EditKey}");
            }
            database.MarkCurrentFileDiffOverlaysReady(transform, target, claim: null);
            var weightedCacheScenario =
                testCase.DeserializeInput<WeightedCacheScenario>("weighted cache");
            var weightedCache = new BoundedWeightedCache<string, string>(
                () => weightedCacheScenario.Budget,
                StringComparer.Ordinal,
                StringComparer.Ordinal);
            var weightedSlotA = weightedCache.GetOrCreateSlot(weightedCacheScenario.First.Key);
            var weightedSlotB = weightedCache.GetOrCreateSlot(weightedCacheScenario.Second.Key);
            var weightedSlotC = weightedCache.GetOrCreateSlot(weightedCacheScenario.Third.Key);
            weightedCache.Set(
                weightedCacheScenario.First.Key,
                weightedSlotA,
                weightedCacheScenario.First.Value,
                weightedCacheScenario.First.Weight);
            weightedCache.Set(
                weightedCacheScenario.Second.Key,
                weightedSlotB,
                weightedCacheScenario.Second.Value,
                weightedCacheScenario.Second.Weight);
            weightedCache.Touch(weightedCacheScenario.First.Key, weightedSlotA);
            weightedCache.Set(
                weightedCacheScenario.Third.Key,
                weightedSlotC,
                weightedCacheScenario.Third.Value,
                weightedCacheScenario.Third.Weight);
            var weightedOversizedSlot =
                weightedCache.GetOrCreateSlot(weightedCacheScenario.Oversized.Key);
            weightedCache.Set(
                weightedCacheScenario.Oversized.Key,
                weightedOversizedSlot,
                weightedCacheScenario.Oversized.Value,
                weightedCacheScenario.Oversized.Weight);
            var weightedCacheStatistics = weightedCache.GetStatistics();
            var weightedCacheEvictionOk = weightedSlotA.Value is not null
                && !weightedCache.TryGetSlot(weightedCacheScenario.Second.Key, out _)
                && weightedSlotC.Value is not null
                && weightedOversizedSlot.Value is null
                && !weightedCache.TryGetSlot(weightedCacheScenario.Oversized.Key, out _)
                && weightedCacheStatistics.EntryCount == 2
                && weightedCacheStatistics.TotalWeight
                    == weightedCacheScenario.First.Weight + weightedCacheScenario.Third.Weight
                && weightedCacheStatistics.Budget == weightedCacheScenario.Budget;
            weightedCache.Clear();
            var weightedCacheClearOk = weightedCache.GetStatistics().EntryCount == 0;
            TransformService.ResetTransformReviewIndexCache();
            var emptyReviewCache = TransformService.GetTransformReviewIndexCacheStatistics();
            var exactReviewService = new TransformService(settings: new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            }, databasePath: transform.DatabaseFilePath);
            var reviewPage = exactReviewService.GetTransformReviewPage(transform.Id);
            var seededReviewCache = TransformService.GetTransformReviewIndexCacheStatistics();
            var pageSeedStatisticsOk = emptyReviewCache.EntryCount == 0
                && emptyReviewCache.SerializedBytes == 0
                && seededReviewCache.EntryCount == 1
                && seededReviewCache.SerializedBytes > 0
                && seededReviewCache.SerializedBytes <= seededReviewCache.BudgetBytes;
            results.AppendLine(
                $"ReviewPage=Operation:{reviewPage.Operation}," +
                $"RevisionMatch:{reviewPage.Review.ReviewRevision == reviewPage.DecisionState.ReviewRevision && reviewPage.FindingsRevision == reviewPage.Findings.FindingsRevision && reviewPage.FindingsRevision == reviewPage.DecisionState.FindingsRevision}," +
                $"SequenceMatch:{reviewPage.LastEventSequence == reviewPage.Review.LastEventSequence && reviewPage.LastEventSequence == reviewPage.DecisionState.LastEventSequence && reviewPage.LastEventSequence == reviewPage.Findings.LastEventSequence}," +
                $"SourceMatch:{reviewPage.Review.SourceIterationId == reviewPage.DecisionState.SourceIterationId && reviewPage.Review.SourceIterationId == reviewPage.Findings.SourceIterationId}");
            var transformLoadCount = 0;
            exactReviewService.TransformReviewTransformLoadObserver = _ => transformLoadCount++;
            TransformReviewPage cachedReviewPage;
            TransformReviewIndex review;
            TransformReviewIndex cachedReview;
            TransformReviewChildPage selectedGroupChildren;
            TransformReviewChildPage selectedChangeChildren;
            TransformReviewIndex expandedReview;
            var reviewSummaryFactsMatch = true;
            var reviewAggregateFactsMatch = true;
            var reviewTargetFactsMatch = true;
            var mixedTargetLineCounts = string.Empty;
            bool pageEquivalentOk;
            bool nextActionCommandsPresentOk;
            bool reviewPageSeedNoReloadOk;
            bool diffHydrationLoadedOnceOk;
            try {
                cachedReviewPage = exactReviewService.GetTransformReviewPage(transform.Id);
                pageEquivalentOk = transformLoadCount == 0
                    && cachedReviewPage.Review.ReviewRevision == reviewPage.Review.ReviewRevision
                    && cachedReviewPage.Review.RootGroupKeys.Count == reviewPage.Review.RootGroupKeys.Count
                    && cachedReviewPage.Review.Groups.Count == reviewPage.Review.Groups.Count
                    && cachedReviewPage.Review.Changes.Count == reviewPage.Review.Changes.Count
                    && cachedReviewPage.Review.DiffSummary == reviewPage.Review.DiffSummary
                    && cachedReviewPage.DecisionState.ReviewRevision == reviewPage.DecisionState.ReviewRevision
                    && cachedReviewPage.FindingsRevision == reviewPage.FindingsRevision;
                review = exactReviewService.GetTransformReviewIndex(transform.Id);
                cachedReview = exactReviewService.GetTransformReviewIndex(transform.Id);
                foreach (var item in reviewPage.Review.Changes) {
                    var canonical = review.Changes[item.Key];
                    reviewSummaryFactsMatch &= item.Value.Stats.LocationCount == canonical.LocationKeys.Count
                        && item.Value.TargetIds.Count == item.Value.TargetLocationCounts.Count
                        && item.Value.TargetIds.Count == item.Value.TargetFileCounts.Count
                        && item.Value.TargetIds.Count == item.Value.TargetAddedLineCounts.Count
                        && item.Value.TargetIds.Count == item.Value.TargetDeletedLineCounts.Count
                        && item.Value.TargetIds.Count > 0
                        && !string.IsNullOrWhiteSpace(item.Value.SearchText);
                    if (item.Value.Stats.LocationCount != canonical.LocationKeys.Count
                        || item.Value.TargetIds.Count == 0
                        || string.IsNullOrWhiteSpace(item.Value.SearchText)) {
                        continue;
                    }
                    var canonicalAdded = canonical.RegionKeys
                        .Select(key => review.Regions[key])
                        .DistinctBy(region => region.LocationKey)
                        .Sum(region => region.AddedLineCount);
                    var canonicalDeleted = canonical.RegionKeys
                        .Select(key => review.Regions[key])
                        .DistinctBy(region => region.LocationKey)
                        .Sum(region => region.DeletedLineCount);
                    reviewAggregateFactsMatch &= canonicalAdded == item.Value.Stats.AddedLineCount
                        && canonicalDeleted == item.Value.Stats.DeletedLineCount;
                    var canonicalLocations = canonical.LocationKeys
                        .Select(key => review.Locations[key])
                        .ToList();
                    var hasAddedCoordinates = canonicalLocations.Sum(location =>
                        Math.Max(0, location.NewCount)) > 0;
                    var hasDeletedCoordinates = canonicalLocations.Sum(location =>
                        Math.Max(0, location.OldCount)) > 0;
                    var targetFactCount = new[] {
                        item.Value.TargetIds.Count,
                        item.Value.TargetAddedLineCounts.Count,
                        item.Value.TargetDeletedLineCounts.Count
                    }.Min();
                    for (var targetIndex = 0; targetIndex < targetFactCount; targetIndex++) {
                        var targetId = item.Value.TargetIds[targetIndex];
                        var targetLocations = canonicalLocations
                            .Where(location => string.Equals(
                                location.TargetId,
                                targetId,
                                StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        reviewTargetFactsMatch &= !((hasAddedCoordinates
                                && item.Value.TargetAddedLineCounts[targetIndex]
                                    != targetLocations.Sum(location => Math.Max(0, location.NewCount)))
                            || (hasDeletedCoordinates
                                && item.Value.TargetDeletedLineCounts[targetIndex]
                                    != targetLocations.Sum(location => Math.Max(0, location.OldCount))));
                    }
                }
                mixedTargetLineCounts = DescribeMixedTargetReviewLineCounts(testCase);
                nextActionCommandsPresentOk = review.Groups.Values.All(group => !string.IsNullOrWhiteSpace(group.NextAction))
                    && review.Changes.Values.All(change => !string.IsNullOrWhiteSpace(change.NextAction))
                    && review.Locations.Values.All(location => !string.IsNullOrWhiteSpace(location.NextAction));
                var selectedChildGroupKey = review.RootGroupKeys.First();
                selectedGroupChildren = exactReviewService.GetTransformReviewChildren(
                    transform.Id,
                    selectedChildGroupKey,
                    targetId: null,
                    cursor: null,
                    limit: 1);
                var selectedChangeKey = review.Groups.Values
                    .SelectMany(group => group.ChangeKeys)
                    .First();
                selectedChangeChildren = exactReviewService.GetTransformReviewChildren(
                    transform.Id,
                    selectedChangeKey,
                    targetId: null,
                    cursor: null,
                    limit: 1);
                reviewPageSeedNoReloadOk = transformLoadCount == 0
                    && review.DecisionState is null
                    && selectedGroupChildren.TotalCount > 0
                    && selectedChangeChildren.TotalCount > 0
                    && selectedGroupChildren.Items.All(item => item.Location?.Diff is null)
                    && selectedChangeChildren.Items.All(item => item.Location?.Diff is null);
                expandedReview = exactReviewService.GetTransformReviewIndex(transform.Id, includeEntries: true);
                diffHydrationLoadedOnceOk = transformLoadCount == 1;
            }
            finally {
                exactReviewService.TransformReviewTransformLoadObserver = null;
            }
            var compactReviewReusedOk = ReferenceEquals(review, cachedReview);
            var reviewAfterExpansion = exactReviewService.GetTransformReviewIndex(transform.Id);
            var hydratedReadsIsolatedOk = ReferenceEquals(cachedReview, reviewAfterExpansion)
                && !ReferenceEquals(cachedReview, expandedReview)
                && !cachedReview.Locations.Values.Any(location => location.Diff is not null)
                && selectedChangeChildren.Items.All(item => item.Location?.Diff is null);
            var selectedCompactFiles = database.LoadCurrentFileDiffs(
                transform,
                [(target.Id, filePath)],
                includePatchContent: false);
            var selectedPatchFiles = database.LoadCurrentFileDiffs(
                transform,
                [(target.Id, filePath)],
                includePatchContent: true);
            var pairBatchedFilesOk = selectedCompactFiles.Count == 1
                && selectedCompactFiles[0].RawPatch is null
                && selectedPatchFiles.Count == 1
                && !string.IsNullOrWhiteSpace(selectedPatchFiles[0].RawPatch)
                && string.Equals(
                    PathUtils.Normalize(selectedPatchFiles[0].FilePath),
                    PathUtils.Normalize(filePath),
                    PathUtils.PathStringComparison);
            var compactExpandedDiffsProjectedOk = !review.Locations.Values.Any(location => location.Diff is not null)
                && expandedReview.DiffsHydrated
                && expandedReview.Locations.Values.Any(location => !string.IsNullOrWhiteSpace(location.Diff));
            var reviewJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            bool reviewJsonTopLevelFieldsOk;
            bool reviewChangesNormalizedOnlyOk;
            bool compactJsonOmitsDiffsOk;
            using (var compactJson = JsonDocument.Parse(JsonSerializer.Serialize(review, reviewJsonOptions))) {
                var locationsJson = compactJson.RootElement.GetProperty("locations");
                reviewJsonTopLevelFieldsOk = !compactJson.RootElement.TryGetProperty("landscape", out _)
                    && compactJson.RootElement.TryGetProperty("groupings", out _)
                    && compactJson.RootElement.TryGetProperty("clusters", out _)
                    && compactJson.RootElement.TryGetProperty("changes", out _)
                    && compactJson.RootElement.TryGetProperty("locations", out _)
                    && compactJson.RootElement.TryGetProperty("issues", out _)
                    && compactJson.RootElement.TryGetProperty("patterns", out _)
                    && compactJson.RootElement.TryGetProperty("regions", out _);
                reviewChangesNormalizedOnlyOk = !compactJson.RootElement.GetProperty("changes").EnumerateObject().Any(change =>
                    change.Value.TryGetProperty("issues", out _)
                    || change.Value.TryGetProperty("patterns", out _)
                    || change.Value.TryGetProperty("regions", out _));
                compactJsonOmitsDiffsOk = !locationsJson.EnumerateObject().Any(location => location.Value.TryGetProperty("diff", out _));
            }
            bool expandedJsonIncludesDiffsOk;
            using (var expandedJson = JsonDocument.Parse(JsonSerializer.Serialize(expandedReview, reviewJsonOptions))) {
                var locationsJson = expandedJson.RootElement.GetProperty("locations");
                expandedJsonIncludesDiffsOk = locationsJson.EnumerateObject().Any(location =>
                    location.Value.TryGetProperty("diff", out var regionDiff)
                    && !string.IsNullOrWhiteSpace(regionDiff.GetString()));
            }
            var groupNextActionsUseKeysOk = review.Groups.Values.All(group =>
                group.NextAction.Contains("--scope", StringComparison.Ordinal)
                && group.NextAction.Contains(group.Key, StringComparison.Ordinal));
            bool groupJsonOmitsDictionariesOk;
            using (var subsetJson = JsonDocument.Parse(JsonSerializer.Serialize(reviewPage.Review, reviewJsonOptions))) {
                var reviewJson = subsetJson.RootElement;
                groupJsonOmitsDictionariesOk = !reviewJson.TryGetProperty("landscape", out _)
                    && reviewJson.GetProperty("rootGroupKeys").GetArrayLength() > 0
                    && reviewJson.TryGetProperty("changes", out _)
                    && !reviewJson.TryGetProperty("locations", out _)
                    && !reviewJson.TryGetProperty("issues", out _)
                    && !reviewJson.TryGetProperty("patterns", out _)
                    && !reviewJson.TryGetProperty("regions", out _);
            }
            var compactReviewRejectsDiffExpansionOk = selectedGroupChildren.Items.All(item =>
                item.Location?.Diff is null);
            var diffJsonUsesGroupTreeOk = expandedReview.Groups.Count > 0
                && expandedReview.Locations.Values.Any(location => !string.IsNullOrWhiteSpace(location.Diff));
            var reviewLocationReferences = review.Changes.Values
                .SelectMany(change => change.LocationKeys)
                .ToList();
            var reviewIssueReferences = review.Changes.Values.SelectMany(change => change.IssueKeys).ToList();
            var reviewPatternReferences = review.Changes.Values.SelectMany(change => change.PatternKeys).ToList();
            var reviewRegionReferences = review.Changes.Values.SelectMany(change => change.RegionKeys).ToList();
            var reviewFactReferences = reviewIssueReferences
                .Concat(reviewPatternReferences)
                .Concat(reviewRegionReferences)
                .ToList();
            var reviewGroupFactsResolveOk = reviewIssueReferences.All(review.Issues.ContainsKey)
                && reviewPatternReferences.All(review.Patterns.ContainsKey)
                && reviewRegionReferences.All(review.Regions.ContainsKey)
                && review.Issues.Count == reviewIssueReferences.Distinct(StringComparer.Ordinal).Count()
                && review.Patterns.Count == reviewPatternReferences.Distinct(StringComparer.Ordinal).Count()
                && review.Regions.Count == reviewRegionReferences.Distinct(StringComparer.Ordinal).Count()
                && reviewFactReferences.GroupBy(key => key, StringComparer.Ordinal).Any(keys => keys.Count() > 1);
            var uniqueLocationKeysOk = review.Locations.Count == review.Locations.Keys.Distinct(StringComparer.Ordinal).Count();
            var locationKeyRoundTripOk = review.Locations.Values.All(location => {
                var decoded = TransformReviewKeys.Decode(location.Key, TransformReviewKeys.LocationKind);
                return decoded.Components.Count == 2
                    && string.Equals(decoded.Components[0], location.TargetId, StringComparison.Ordinal)
                    && string.Equals(decoded.Components[1], location.EditKey, StringComparison.Ordinal)
                    && string.Equals(
                        TransformReviewKeys.EncodeLocation(
                            location.TargetId,
                            location.EditKey),
                        location.Key,
                        StringComparison.Ordinal)
                    && string.Equals(
                        location.NextAction,
                        $"compose transform review {ProcessUtils.QuoteCommandArgument(transform.Name)} " +
                            $"--scope {ProcessUtils.QuoteCommandArgument(location.Key)} --json",
                        StringComparison.Ordinal);
            });
            var autoChanges = review.Changes.Values.ToList();
            var expectedAutoRegionCount = editGroups.Sum(group => group.Edits.Count);
            var actualAutoRegionCount = autoChanges.Sum(change => change.RegionKeys.Count);
            var autoRegionFactsExactOk = actualAutoRegionCount == expectedAutoRegionCount
                && autoChanges.All(change => change.RegionKeys.Count == change.RegionKeys
                    .Select(key => review.Regions[key])
                    .Select(region => $"{region.LocationKey}\u001f{region.HunkIndex}\u001f{region.AddedLineCount}\u001f{region.DeletedLineCount}")
                    .Distinct(StringComparer.Ordinal)
                    .Count());
            results.AppendLine(
                $"# Review index:roots={review.RootGroupKeys.Count} " +
                $"groups={review.Groups.Count} changes={review.Changes.Count} " +
                $"locations={review.Locations.Count} locationRefs={reviewLocationReferences.Count} " +
                $"distinctLocationRefs={reviewLocationReferences.Distinct(StringComparer.Ordinal).Count()}");
            var expandedChangeDetailDiffsOk = true;
            var pagedChangeDetailOk = true;
            var locationDetailDiffMatchOk = true;
            var staleLocationKeysRejectedOk = true;
            results.AppendLine(
                $"  status={review.Status} reason={review.Reason ?? "none"} " +
                $"changes={review.ChangeCount} edits={review.EditCount} files={review.FileCount}");
            void AppendGroup(string groupKey, string indent)
            {
                var decodedGroup = TransformReviewKeys.Decode(
                    groupKey,
                    TransformReviewKeys.GroupKind);
                var group = review.Groups[groupKey];
                var changesResolve = group.ChangeKeys.All(review.Changes.ContainsKey);
                var childrenResolve = group.ChildGroupKeys.All(review.Groups.ContainsKey);
                results.AppendLine(
                    $"{indent}group={group.GroupId}:{group.Label}:{group.Kind ?? "none"} " +
                    $"edits={group.EditCount} children={group.ChildGroupKeys.Count} " +
                    $"changes={group.ChangeKeys.Count} refs={changesResolve && childrenResolve} " +
                    $"key={decodedGroup.Components[0]} " +
                    $"safe={groupKey.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.')}");
                foreach (var childKey in group.ChildGroupKeys) AppendGroup(childKey, indent + "  ");
                foreach (var changeKey in group.ChangeKeys) {
                    var decodedChange = TransformReviewKeys.Decode(
                        changeKey,
                        TransformReviewKeys.ChangeKind);
                    var change = review.Changes[changeKey];
                    var locationsResolve = change.LocationKeys.All(review.Locations.ContainsKey);
                    var regions = change.RegionKeys.Select(key => review.Regions[key]).ToList();
                    var issues = change.IssueKeys.Select(key => review.Issues[key]).ToList();
                    var patterns = change.PatternKeys.Select(key => review.Patterns[key]).ToList();
                    var regionLocationsResolve = regions.All(region => review.Locations.ContainsKey(region.LocationKey));
                    var evidenceLocationsResolve = issues.All(issue => review.Locations.ContainsKey(issue.LocationKey))
                        && patterns.All(pattern => review.Locations.ContainsKey(pattern.LocationKey));
                    results.AppendLine(
                        $"{indent}  change={change.EditGroupId} edits={change.LocationKeys.Count} issues={issues.Count} " +
                        $"patterns={patterns.Count} regions={regions.Count} " +
                        $"refs={locationsResolve && regionLocationsResolve && evidenceLocationsResolve} " +
                        $"key={decodedChange.Components[0]}:{decodedChange.Components[1]} " +
                        $"safe={changeKey.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.')}");
                    results.AppendLine($"{indent}    next={change.NextAction}");
                }
            }
            foreach (var rootKey in review.RootGroupKeys) AppendGroup(rootKey, "    ");
            var firstChangeKey = review.Groups.Values
                .SelectMany(group => group.ChangeKeys)
                .FirstOrDefault();
            if (firstChangeKey is not null) {
                    var changeDetail = service.GetTransformReviewNode(transform.Id, firstChangeKey);
                    var firstChangePage = service.GetTransformReviewChildren(
                        transform.Id,
                        firstChangeKey,
                        targetId: null,
                        cursor: null,
                        limit: 1);
                    var pagedChangeDetail = firstChangePage.NextCursor is null
                        ? firstChangePage
                        : service.GetTransformReviewChildren(
                            transform.Id,
                            firstChangeKey,
                            targetId: null,
                            cursor: firstChangePage.NextCursor,
                            limit: 1);
                    var firstLocation = firstChangePage.Items.Single().Location;
                    var locationDetail = service.GetTransformReviewNode(transform.Id, firstLocation.Key);
                    expandedChangeDetailDiffsOk &= !string.IsNullOrWhiteSpace(locationDetail.Diff);
                    pagedChangeDetailOk &= pagedChangeDetail.PageSize == 1
                        && pagedChangeDetail.TotalCount == firstChangePage.TotalCount
                        && pagedChangeDetail.Items.Count == 1
                        && pagedChangeDetail.Items.All(item => item.Location?.Diff is null);
                    var detailRefsResolve = changeDetail.Change.IssueKeys.All(changeDetail.Issues.ContainsKey)
                        && changeDetail.Change.PatternKeys.All(changeDetail.Patterns.ContainsKey)
                        && changeDetail.Change.RegionKeys.All(changeDetail.Regions.ContainsKey)
                        && changeDetail.Issues.Count == changeDetail.Change.IssueKeys.Distinct(StringComparer.Ordinal).Count()
                        && changeDetail.Patterns.Count == changeDetail.Change.PatternKeys.Distinct(StringComparer.Ordinal).Count()
                        && changeDetail.Regions.Count == changeDetail.Change.RegionKeys.Distinct(StringComparer.Ordinal).Count();
                    results.AppendLine(
                        $"    detail={changeDetail.Change.EditGroupId} locations={firstChangePage.TotalCount} " +
                        $"refs={detailRefsResolve} through={changeDetail.LastEventSequence}");
                    var firstLocationKey = firstLocation.Key;
                    var location = firstLocation;
                    var decodedLocation = TransformReviewKeys.Decode(firstLocationKey, TransformReviewKeys.LocationKind);
                    locationDetailDiffMatchOk &= string.Equals(locationDetail.Location.Diff, locationDetail.Diff, StringComparison.Ordinal);
                    foreach (var staleKey in new[] {
                        TransformReviewKeys.EncodeLocation(
                            location.TargetId + "-stale",
                            location.EditKey),
                        TransformReviewKeys.EncodeLocation(
                            location.TargetId,
                            location.EditKey + "-stale")
                    }) {
                        try {
                        service.GetTransformReviewNode(transform.Id, staleKey);
                            staleLocationKeysRejectedOk = false;
                        }
                        catch (FileNotFoundException) {
                    }
                    results.AppendLine(
                        $"      location={location.TargetId}:{location.EditKey}:{location.File} " +
                        $"key={decodedLocation.Components[0]}:{decodedLocation.Components[1]} " +
                        $"regionDiff={(!string.IsNullOrWhiteSpace(locationDetail.Diff)).ToString().ToLowerInvariant()} " +
                        $"safe={firstLocationKey.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.')} " +
                        $"next={location.NextAction}");
                }
            }
            var selectedGroupKey = review.RootGroupKeys.Count > 0
                ? review.RootGroupKeys[0]
                : null;
            var selectedDiffExpansionOk = true;
            if (selectedGroupKey is not null) {
                var selectedLocations = service.GetTransformReviewChildren(
                    transform.Id,
                    selectedGroupKey,
                    targetId: null,
                    cursor: null,
                    limit: 1);
                var selectedLocation = selectedLocations.Items.FirstOrDefault()?.Location;
                var selectedDetail = selectedLocation is null
                    ? null
                    : service.GetTransformReviewNode(transform.Id, selectedLocation.Key);
                selectedDiffExpansionOk = selectedLocations.TotalCount > 0
                    && selectedLocations.Items.All(item => item.Location?.Diff is null)
                    && !string.IsNullOrWhiteSpace(selectedDetail?.Diff);
            }
            var invalidChangeRejected = false;
            var firstChange = review.Changes.Values.FirstOrDefault();
            if (firstChange is not null) {
                try {
                    service.GetTransformReviewNode(
                        transform.Id,
                        TransformReviewKeys.EncodeChange(
                            "missing",
                            firstChange.EditGroupId));
                }
                catch (FileNotFoundException) {
                    invalidChangeRejected = true;
                }
            }
            results.AppendLine($"# Invalid review change rejected:{invalidChangeRejected}");
            var persistedFiles = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadTransformCurrentFileDiffs(transform);
            results.AppendLine(
                $"# Persisted hunk count:{persistedFiles.Sum(file => TransformIssueEvidence.ParseHunks(file.HunksJson).Count)}");
            var changes = service.GetTransformDashboardChanges(transform.Id);
            results.AppendLine($"# Changes index:files={changes.Files.Count}");
            foreach (var file in changes.Files.OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  {file.FilePath}:patterns={file.PatternInstances.Count} issues={file.IssueEvidence.Count} " +
                    $"correlations={file.Correlations.Count} facts={file.FactCount} search={file.SearchFields.Count}");
            }
            var selectedChangedFile = changes.Files
                .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
                .First();
            var changedFileDetail = service.GetTransformDashboardChangedFile(
                transform.Id,
                selectedChangedFile.TargetId,
                selectedChangedFile.FilePath);
            results.AppendLine(
                $"# Change fact detail:all={changedFileDetail.File.ChangeFacts?.Count ?? 0} " +
                $"selected={changedFileDetail.File.CorrelatedChangeFacts?.Count ?? 0}");
            results.AppendLine("# Edit group members");
            foreach (var editGroup in editGroups) {
                foreach (var edit in editGroup.Edits
                    .OrderBy(edit => edit.ScopeId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(edit => edit.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(edit => edit.Line)
                    .ThenBy(edit => edit.EditKey, StringComparer.Ordinal)) {
                    results.AppendLine($"  {editGroup.Id}:{edit.ScopeId}:{edit.EditKey}:{edit.FilePath}:{edit.Line}");
                }
            }
            results.AppendLine("# Correlation edges");
            foreach (var edge in correlation.Edges) {
                results.AppendLine(
                    $"  edit={edge.EditKey} editGroup={edge.EditGroupId} evidence={edge.EvidenceKind}:{edge.EvidenceId}:{edge.EvidenceRole ?? "none"} " +
                    $"side={edge.DiffSide} method={edge.Method} fact={(edge.Fact is null ? "none" : $"{edge.Fact.Kind}:{edge.Fact.AtomKind}:{edge.Fact.ExtractionMethod}")} " +
                    $"line={edge.PostFixLine?.ToString() ?? "none"} status={edge.Status ?? "none"}");
            }
            results.AppendLine("# Derived relations");
            foreach (var relation in correlation.DerivedRelations) {
                results.AppendLine(
                    $"  {relation.Relation}:{relation.LeftKind}:{relation.LeftId}->{relation.RightKind}:{relation.RightId} " +
                    $"edit={relation.EditKey} editGroup={relation.EditGroupId}");
            }
            var stampReloadCount = 0;
            exactReviewService.TransformReviewTransformLoadObserver = _ => stampReloadCount++;
            TransformReviewIndex reviewBeforeAppend;
            TransformReviewIndex reviewAfterAppend;
            TransformEvent appended;
            var reviewEvents =
                testCase.DeserializeInput<List<TransformEvent>>("review events");
            try {
                reviewBeforeAppend = exactReviewService.GetTransformReviewIndex(transform.Id);
                appended = database.AppendEvent(transform, reviewEvents[0]);
                reviewAfterAppend = exactReviewService.GetTransformReviewIndex(transform.Id);
            }
            finally {
                exactReviewService.TransformReviewTransformLoadObserver = null;
            }
            var eventAppendInvalidatesCacheOk = !ReferenceEquals(reviewBeforeAppend, reviewAfterAppend)
                && reviewAfterAppend.LastEventSequence == appended.Sequence;
            var eventAppendStampReloadOk = stampReloadCount == 1;
            var classificationEventRevisionStableOk = reviewBeforeAppend.ReviewRevision == reviewAfterAppend.ReviewRevision;
            var sequenceBeforeMaterialization = reviewAfterAppend.LastEventSequence;
            database.MaterializeTargetEditGroups(transform, target);
            var reviewAfterMaterialization = service.GetTransformReviewIndex(transform.Id);
            var materializationInvalidatesCacheOk = !ReferenceEquals(reviewAfterAppend, reviewAfterMaterialization)
                && reviewAfterMaterialization.LastEventSequence == sequenceBeforeMaterialization;
            var revisionLocation = reviewAfterMaterialization.Locations.Values.First(location =>
                location.Line == 12
                && string.Equals(
                    location.File,
                    "src/App.config",
                    StringComparison.OrdinalIgnoreCase));
            var revisionChange = reviewAfterMaterialization.Changes.Values.First(change =>
                change.LocationKeys.Contains(revisionLocation.Key, StringComparer.Ordinal));
            var classificationDetailAttempts = 0;
            exactReviewService.TransformReviewTargetedReadObserver = (_, attempt) => {
                classificationDetailAttempts++;
                if (attempt == 0) {
                    database.AppendEvent(transform, reviewEvents[1]);
                }
            };
            TransformReviewNodeDetail classificationLocationDetail;
            try {
                classificationLocationDetail = exactReviewService.GetTransformReviewNode(
                    transform.Id,
                    revisionLocation.Key);
            }
            finally {
                exactReviewService.TransformReviewTargetedReadObserver = null;
            }
            var classificationIndex = exactReviewService.GetTransformReviewIndex(transform.Id);
            var classificationDetailStableOk = classificationDetailAttempts == 1
                && classificationIndex.ReviewRevision == reviewAfterMaterialization.ReviewRevision
                && classificationLocationDetail.ReviewRevision == classificationIndex.ReviewRevision;
            var targetedLoadCount = 0;
            exactReviewService.TransformReviewTransformLoadObserver = _ => targetedLoadCount++;
            TransformReviewNodeDetail revisionChangeDetail;
            TransformReviewNodeDetail revisionLocationDetail;
            try {
                revisionChangeDetail = exactReviewService.GetTransformReviewNode(
                    transform.Id,
                    revisionChange.Key);
                revisionLocationDetail = exactReviewService.GetTransformReviewNode(
                    transform.Id,
                    revisionLocation.Key);
                exactReviewService.GetTransformReviewNode(transform.Id, revisionChange.Key);
                exactReviewService.GetTransformReviewNode(transform.Id, revisionLocation.Key);
            }
            finally {
                exactReviewService.TransformReviewTransformLoadObserver = null;
            }
            var stableTargetedIndex = exactReviewService.GetTransformReviewIndex(transform.Id);
            var targetedReadsStableOk = targetedLoadCount == 0 && ReferenceEquals(classificationIndex, stableTargetedIndex);
            var reviewDetailsRevisionMatchOk = revisionChangeDetail.ReviewRevision == reviewAfterMaterialization.ReviewRevision
                && revisionLocationDetail.ReviewRevision == reviewAfterMaterialization.ReviewRevision;
            void ReplaceReviewDiff(string oldValue, string newValue, string digest)
            {
                using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE changed_files
                    SET diff = replace(diff, $old_value, $new_value),
                        diff_digest = $diff_digest
                    WHERE transform_id = $transform_id;
                    """;
                command.Parameters.AddWithValue("$old_value", oldValue);
                command.Parameters.AddWithValue("$new_value", newValue);
                command.Parameters.AddWithValue("$diff_digest", digest);
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.ExecuteNonQuery();
            }
            var reviewMutations =
                testCase.DeserializeInput<List<ReviewDiffMutation>>("review mutations");
            ReplaceReviewDiff(
                reviewMutations[0].OldValue,
                reviewMutations[0].NewValue,
                reviewMutations[0].Digest);
            var reviewAfterDiffChange = service.GetTransformReviewIndex(transform.Id);
            var changedLocationDetail = exactReviewService.GetTransformReviewNode(transform.Id, revisionLocation.Key);
            var diffChangeInvalidatesStaleOk = reviewAfterDiffChange.ReviewRevision != reviewAfterMaterialization.ReviewRevision
                && changedLocationDetail.ReviewRevision == reviewAfterDiffChange.ReviewRevision
                && revisionLocationDetail.Diff is not null
                && changedLocationDetail.Diff is null;
            var retryAttempts = 0;
            exactReviewService.TransformReviewTargetedReadObserver = (_, attempt) => {
                retryAttempts++;
                if (attempt == 0) {
                    ReplaceReviewDiff(
                        reviewMutations[1].OldValue,
                        reviewMutations[1].NewValue,
                        reviewMutations[1].Digest);
                }
            };
            TransformReviewNodeDetail retriedLocationDetail;
            try {
                retriedLocationDetail = exactReviewService.GetTransformReviewNode(
                    transform.Id,
                    revisionLocation.Key);
            }
            finally {
                exactReviewService.TransformReviewTargetedReadObserver = null;
            }
            var reviewAfterRetry = exactReviewService.GetTransformReviewIndex(transform.Id);
            var targetedRetryReturnsNewRevisionOk = retryAttempts == 2
                && retriedLocationDetail.ReviewRevision == reviewAfterRetry.ReviewRevision
                && retriedLocationDetail.ReviewRevision != changedLocationDetail.ReviewRevision;
            var consistencyRejected = false;
            exactReviewService.TransformReviewTargetedReadObserver = (_, attempt) => {
                var mutation = reviewMutations[attempt + 2];
                ReplaceReviewDiff(mutation.OldValue, mutation.NewValue, mutation.Digest);
            };
            try {
                exactReviewService.GetTransformReviewNode(transform.Id, revisionLocation.Key);
            }
            catch (InvalidOperationException exception) when (
                exception.Message.Contains("read consistency", StringComparison.OrdinalIgnoreCase)
                && exception.Message.Contains("retryable", StringComparison.OrdinalIgnoreCase)) {
                consistencyRejected = true;
            }
            finally {
                exactReviewService.TransformReviewTargetedReadObserver = null;
            }
            var publishedReview = exactReviewService.GetTransformReviewIndex(transform.Id);
            service.InitTransformQueue(
                transform.Name,
                "all",
                parallelDegree: 1);
            var retainedReview = exactReviewService.GetTransformReviewIndex(transform.Id);
            var retainedExpandedReview = exactReviewService.GetTransformReviewIndex(
                transform.Id,
                includeEntries: true);
            var retainedReviewPage = exactReviewService.GetTransformReviewPage(
                transform.Id);
            var runningReviewRetained = retainedReview.ReviewRevision == publishedReview.ReviewRevision
                && retainedReview.Changes.Count == publishedReview.Changes.Count
                && retainedReview.LastEventSequence >= publishedReview.LastEventSequence
                && !retainedReview.DecisionsEnabled
                && retainedExpandedReview.ReviewRevision == publishedReview.ReviewRevision
                && retainedExpandedReview.Changes.Count == publishedReview.Changes.Count
                && retainedReviewPage.Review.ReviewRevision == publishedReview.ReviewRevision
                && retainedReviewPage.Review.Changes.Count == publishedReview.Changes.Count;
            TransformService.ResetTransformReviewIndexCache();
            var firstRunReview = exactReviewService.GetTransformReviewIndex(transform.Id);
            var firstRunReviewPage = exactReviewService.GetTransformReviewPage(transform.Id);
            var runningFirstReviewEmpty = firstRunReview.Changes.Count == 0
                && firstRunReview.Groups.Count == 0
                && firstRunReviewPage.Review.Changes.Count == 0
                && firstRunReviewPage.Review.Groups.Count == 0
                && firstRunReviewPage.Findings.Validations.Count == 0
                && string.Equals(firstRunReview.Status, "empty", StringComparison.Ordinal);
            var emptyContractFreeTransform = Transform.Create(
                Path.Combine(workspaceDir, "empty-contract-free-review"),
                new TargetCatalog(),
                new TransformWorkspaceMetadata {
                    WorkspaceRoot = workspaceDir,
                    WorkspaceKey = TransformDataPaths.CreateWorkspaceKey(workspaceDir),
                    ObservedAt = DateTime.UtcNow
                });
            var emptyContractFreeReviewService = new TransformService(settings: new Settings {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath
            }, databasePath: emptyContractFreeTransform.DatabaseFilePath);
            var emptyContractFreeReviewPage = emptyContractFreeReviewService.GetTransformReviewPage(
                emptyContractFreeTransform.Id);
            var emptyContractFreeReviewOk =
                TransformDatabase.OpenReadOnly(emptyContractFreeTransform.DatabaseFilePath).LoadContractMetadataOrDefault() is null
                && emptyContractFreeReviewPage.Review.Changes.Count == 0
                && emptyContractFreeReviewPage.Review.Groups.Count == 0
                && emptyContractFreeReviewPage.Findings.Validations.Count == 0
                && string.Equals(
                    emptyContractFreeReviewPage.Review.Status,
                    "empty",
                    StringComparison.Ordinal);
            results.AppendLine(
                $"# Review compact projection:summary={reviewSummaryFactsMatch} aggregate={reviewAggregateFactsMatch} targets={reviewTargetFactsMatch}");
            results.AppendLine($"# Review mixed target lines:{mixedTargetLineCounts}");
            results.AppendLine(
                "# Review structural facts:" +
                $"nextActionCommands={nextActionCommandsPresentOk} compactReused={compactReviewReusedOk} " +
                $"pairBatchedFiles={pairBatchedFilesOk} compactExpandedDiffs={compactExpandedDiffsProjectedOk} " +
                $"jsonTopLevelFields={reviewJsonTopLevelFieldsOk} jsonChangesNormalized={reviewChangesNormalizedOnlyOk} " +
                $"compactJsonOmitsDiffs={compactJsonOmitsDiffsOk} expandedJsonIncludesDiffs={expandedJsonIncludesDiffsOk} " +
                $"groupNextActionsUseKeys={groupNextActionsUseKeysOk} groupJsonOmitsDictionaries={groupJsonOmitsDictionariesOk} " +
                $"compactRejectsDiffExpansion={compactReviewRejectsDiffExpansionOk} diffJsonUsesGroupTree={diffJsonUsesGroupTreeOk} " +
                $"groupFactsResolve={reviewGroupFactsResolveOk} uniqueLocationKeys={uniqueLocationKeysOk} " +
                $"locationKeyRoundTrip={locationKeyRoundTripOk} autoRegionFactsExact={autoRegionFactsExactOk} " +
                $"regions={actualAutoRegionCount}/{expectedAutoRegionCount}");
            results.AppendLine(
                "# Review detail facts:" +
                $"expandedChangeDetailDiffs={expandedChangeDetailDiffsOk} pagedChangeDetail={pagedChangeDetailOk} " +
                $"locationDetailDiffMatch={locationDetailDiffMatchOk} staleLocationKeysRejected={staleLocationKeysRejectedOk} " +
                $"selectedDiffExpansion={selectedDiffExpansionOk}");
            results.AppendLine(
                $"# Review cache:weighted={weightedCacheEvictionOk && weightedCacheClearOk} " +
                $"pageSeeds={pageSeedStatisticsOk} pageEquivalent={pageEquivalentOk} " +
                $"warmReuse={pageEquivalentOk} exactDatabaseHit={reviewPageSeedNoReloadOk && diffHydrationLoadedOnceOk} " +
                $"stampReload={eventAppendStampReloadOk} appendInvalidates={eventAppendInvalidatesCacheOk} " +
                $"materializationInvalidates={materializationInvalidatesCacheOk} hydrationIsolated={hydratedReadsIsolatedOk} " +
                $"targetedStable={targetedReadsStableOk} runningRetained={runningReviewRetained} " +
                $"runningFirstEmpty={runningFirstReviewEmpty} emptyContractFree={emptyContractFreeReviewOk}");
            results.AppendLine(
                $"# Review revision:classificationStable={classificationEventRevisionStableOk && classificationDetailStableOk} " +
                $"detailsMatch={reviewDetailsRevisionMatchOk} diffAndHunkAdvance={diffChangeInvalidatesStaleOk} " +
                $"retry={targetedRetryReturnsNewRevisionOk} retryReject={consistencyRejected}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests physical occurrence and fact identities are deduplicated across sibling source instances.
        /// </summary>
        private async Task<string> TestTransformPatternPrecision(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var settings = fixture.Settings;
            var file = fixture.File(testCase.RequireString("filePath"));
            transform.Name = testCase.RequireString("transformName");
            FileUtils.WriteFile(file, testCase.RequireInput("source initial").Text);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var target = transform.GetFirstTarget();
            var client = new ScriptedCopilotHost();
            client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                Path = settings.WorkspaceDirectory,
                GitRoot = settings.WorkspaceDirectory,
                Branch = testCase.RequireString("branch")
            });
            client.OnNextSend(() => {
                FileUtils.WriteFile(file, testCase.RequireInput("source final").Text);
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
                        Path = testCase.RequireString("filePath"),
                        ChangeType = "modified",
                        Diff = testCase.RequireInput("diff precision source").Text
                    }
                ]
            });
            var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                client,
                target,
                passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: 1),
                eventSink: new TransformEventSink(transform));
            TransformExecutionAgent.CompleteTargetPass(target, outcome);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.MaterializeTargetEditGroups(transform, target);
            var patternId = testCase.RequireString("precisionPatternId");
            var allInstances = database.LoadCurrentPatternChangeInstances(transform, [target.Id])
                .GetValueOrDefault(target.Id, []);
            var instances = allInstances
                .Where(instance => string.Equals(
                    instance.PatternId,
                    patternId,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            var physicalOccurrences = instances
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
            var service = new TransformService(settings, target.WorkspaceDirectory);
            var outerRow = service.GetTransformEvidenceCatalog(transform.Name).Evidence.Patterns
                .Single(pattern => string.Equals(
                    pattern.PatternId,
                    patternId,
                    StringComparison.OrdinalIgnoreCase));
            var factEdges = database.LoadTransformCorrelationReport(transform).Edges
                .Count(edge =>
                    string.Equals(
                        edge.EvidenceKind,
                        TransformEvidenceKinds.Pattern,
                        StringComparison.Ordinal)
                    && string.Equals(
                        edge.EvidenceId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase)
                    && edge.FactId is not null);
            var persistedOccurrences = new List<(long Links, long Instances)>();
            using (var connection = new SqliteConnection(
                $"Data Source={transform.DatabaseFilePath};Mode=ReadOnly")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT COUNT(*), COUNT(DISTINCT instance_id)
                    FROM pattern_change_occurrence
                    WHERE transform_id = $transform_id
                        AND target_id = $target_id
                        AND pattern_id = $pattern_id
                    GROUP BY occurrence_id
                    ORDER BY occurrence_id;
                    """;
                command.Parameters.AddWithValue("$transform_id", transform.Id);
                command.Parameters.AddWithValue("$target_id", target.Id);
                command.Parameters.AddWithValue("$pattern_id", patternId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    persistedOccurrences.Add((reader.GetInt64(0), reader.GetInt64(1)));
                }
            }
            var sharedOccurrences = persistedOccurrences
                .Where(occurrence => occurrence.Instances > 1)
                .ToList();
            var statuses = string.Join(
                ",",
                instances
                    .GroupBy(instance => instance.Status, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"));
            var reasons = string.Join(
                ",",
                instances
                    .GroupBy(instance => instance.Reason, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"));
            var precedencePatternId = testCase.RequireString("precedencePatternId");
            var precedenceInstances = allInstances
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
            return string.Join(
                Environment.NewLine,
                "# Pattern precision",
                $"Instances={instances.Count}",
                $"Statuses={statuses}",
                $"Reasons={reasons}",
                $"PersistedOccurrences={instances.Sum(instance => instance.Occurrences.Count)}",
                $"PhysicalOccurrences={physicalOccurrences}",
                $"CanonicalOccurrenceIds={persistedOccurrences.Count}",
                $"SharedOccurrenceIds={sharedOccurrences.Count}",
                $"SharedInstanceLinks={sharedOccurrences.Sum(occurrence => occurrence.Instances)}",
                $"DuplicateInstanceLinks={persistedOccurrences.Count(occurrence => occurrence.Links != occurrence.Instances)}",
                $"OuterMatches={outerRow.LocationCount}",
                $"FactEdges={factEdges}",
                $"Precedence={precedencePatternId} statuses={precedenceStatuses} reasons={precedenceReasons}");
        }

        /// <summary>
        /// Tests target-qualified occurrence, shape, snapshot, and outcome projections.
        /// </summary>
        private async Task<string> TestTransformPatternTargetIsolation(
            MarkdownScenarioCase testCase)
        {
            var fixture = await PreparePatternTargetIsolation(testCase);
            var targetIds = fixture.Targets.Select(target => target.Id).ToList();
            var allInstances = fixture.Database.LoadCurrentPatternChangeInstances(
                fixture.Transform,
                targetIds);
            var instances = allInstances.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<ChangePatternInstance>)[.. pair.Value.Where(instance =>
                    string.Equals(
                        instance.PatternId,
                        fixture.PatternId,
                        StringComparison.OrdinalIgnoreCase))],
                StringComparer.OrdinalIgnoreCase);
            var shapes = fixture.Database.LoadCurrentPatternOccurrenceCodeShapes(
                fixture.Transform,
                targetIds,
                fixture.PatternId);
            var allShapes = fixture.Database.LoadCurrentPatternOccurrenceCodeShapes(
                fixture.Transform,
                targetIds,
                patternId: null);
            var snapshots = fixture.Database.LoadTargetExecutionSnapshots(
                    fixture.Transform,
                    targetIds)
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var outcomes = fixture.Database.LoadTargetOutcomeFacts(
                    fixture.Transform,
                    targetIds)
                .ToDictionary(outcome => outcome.TargetId, StringComparer.OrdinalIgnoreCase);
            var firstOccurrences = instances[targetIds[0]]
                .SelectMany(instance => instance.Occurrences)
                .OrderBy(occurrence => occurrence.FormName, StringComparer.Ordinal)
                .ToList();
            var secondOccurrences = instances[targetIds[1]]
                .SelectMany(instance => instance.Occurrences)
                .OrderBy(occurrence => occurrence.FormName, StringComparer.Ordinal)
                .ToList();
            static object PhysicalFact(ChangePatternOccurrence occurrence) => new {
                occurrence.FormName,
                occurrence.FormRole,
                occurrence.Side,
                occurrence.FilePath,
                occurrence.StartLine,
                occurrence.StartColumn,
                occurrence.EndLine,
                occurrence.EndColumn,
                occurrence.EditKey,
                occurrence.SelectedFactId
            };
            var physicalFactsIdentical = firstOccurrences
                .Select(PhysicalFact)
                .SequenceEqual(secondOccurrences.Select(PhysicalFact));
            var occurrenceIdsDisjoint = !firstOccurrences
                .Select(occurrence => occurrence.OccurrenceId)
                .Intersect(
                    secondOccurrences.Select(occurrence => occurrence.OccurrenceId),
                    StringComparer.Ordinal)
                .Any();
            var shapeBindingsIsolated = targetIds.All(targetId =>
                shapes.TryGetValue(targetId, out var targetShapes)
                && targetShapes.Keys.OrderBy(value => value, StringComparer.Ordinal)
                    .SequenceEqual(instances[targetId]
                        .SelectMany(instance => instance.Occurrences)
                        .Select(occurrence => occurrence.OccurrenceId)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(value => value, StringComparer.Ordinal)));
            var snapshotsConsistent = targetIds.All(targetId =>
                ProjectPatternInstances(
                    snapshots[targetId].PatternInstances,
                    allShapes.GetValueOrDefault(
                        targetId,
                        new Dictionary<string, CodeShapeSet>(StringComparer.Ordinal)))
                .SequenceEqual(ProjectPatternInstances(
                    allInstances[targetId],
                    allShapes.GetValueOrDefault(
                        targetId,
                        new Dictionary<string, CodeShapeSet>(StringComparer.Ordinal)))));
            var outcomesConsistent = targetIds.All(targetId =>
                ProjectPatternInstances(
                    outcomes[targetId].PatternInstances,
                    allShapes.GetValueOrDefault(
                        targetId,
                        new Dictionary<string, CodeShapeSet>(StringComparer.Ordinal)))
                .SequenceEqual(ProjectPatternInstances(
                    allInstances[targetId],
                    allShapes.GetValueOrDefault(
                        targetId,
                        new Dictionary<string, CodeShapeSet>(StringComparer.Ordinal)))));
            var projection = new TransformService(
                fixture.Settings,
                fixture.StateDirectory)
                .GetTransformEvidenceCatalog(fixture.Transform.Id);
            var correlation = fixture.Database.LoadTransformCorrelationReport(
                fixture.Transform);
            var cardinalityTargetId = targetIds[0];
            string DescribeCardinality(string patternId)
            {
                var patternInstances = allInstances[cardinalityTargetId]
                    .Where(instance => string.Equals(
                        instance.PatternId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var physicalOccurrences = patternInstances
                    .SelectMany(instance => instance.Occurrences)
                    .Select(PhysicalFact)
                    .Distinct()
                    .Count();
                var edges = correlation.Edges.Count(edge =>
                    string.Equals(
                        edge.TargetId,
                        cardinalityTargetId,
                        StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        edge.EvidenceId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase)
                    && edge.FactId is not null);
                var outer = projection.Evidence.Patterns.Single(pattern =>
                    string.Equals(
                        pattern.PatternId,
                        patternId,
                        StringComparison.OrdinalIgnoreCase));
                var statuses = string.Join(
                    ",",
                    patternInstances
                        .GroupBy(instance => instance.Status, StringComparer.Ordinal)
                        .OrderBy(group => group.Key, StringComparer.Ordinal)
                        .Select(group => $"{group.Key}:{group.Count()}"));
                var reasons = string.Join(
                    ",",
                    patternInstances
                        .GroupBy(instance => instance.Reason, StringComparer.Ordinal)
                        .OrderBy(group => group.Key, StringComparer.Ordinal)
                        .Select(group => $"{group.Key}:{group.Count()}"));
                var occurrenceReferences = patternInstances
                    .SelectMany(instance => instance.Occurrences
                        .Select(occurrence => (instance.InstanceId, Occurrence: occurrence)))
                    .ToList();
                var factBackedOccurrences = occurrenceReferences
                    .Where(item => !string.IsNullOrWhiteSpace(
                        item.Occurrence.SelectedFactId))
                    .Select(item => PhysicalFact(item.Occurrence))
                    .Distinct()
                    .Count();
                var sharedOccurrenceIds = occurrenceReferences
                    .GroupBy(
                        item => item.Occurrence.OccurrenceId,
                        StringComparer.Ordinal)
                    .Count(group => group.Count() > 1);
                var duplicateInstanceLinks = occurrenceReferences
                    .GroupBy(item => (item.InstanceId, item.Occurrence.OccurrenceId))
                    .Count(group => group.Count() > 1);
                var canonicalTargetIdsUnique = occurrenceReferences
                    .Where(item => string.Equals(
                        item.Occurrence.Side,
                        ChangePatternOccurrenceSides.New,
                        StringComparison.Ordinal))
                    .GroupBy(item => PhysicalFact(item.Occurrence))
                    .All(group => group
                        .Select(item => item.Occurrence.OccurrenceId)
                        .Distinct(StringComparer.Ordinal)
                        .Count() == 1);
                var factEdgesDeduplicated = edges == factBackedOccurrences;
                var occurrenceIdsCanonical = occurrenceReferences
                    .GroupBy(
                        item => item.Occurrence.OccurrenceId,
                        StringComparer.Ordinal)
                    .Select(group => group.First().Occurrence)
                    .Select(PhysicalFact)
                    .Distinct()
                    .Count() == physicalOccurrences;
                return $"instances={patternInstances.Count} statuses={statuses} reasons={reasons} " +
                    $"occurrences={patternInstances.Sum(instance => instance.Occurrences.Count)} " +
                    $"physical={physicalOccurrences} edges={edges} outerAllTargets={outer.LocationCount} " +
                    $"sharedOccurrenceIds={sharedOccurrenceIds} duplicateInstanceLinks={duplicateInstanceLinks} " +
                    $"occurrenceIdsCanonical={occurrenceIdsCanonical} canonicalTargetIdsUnique={canonicalTargetIdsUnique} " +
                    $"factEdgesDeduplicated={factEdgesDeduplicated}";
            }
            var ambiguousPatternId = testCase.RequireString("ambiguousPatternId");
            var ordinalPatternId = testCase.RequireString("ordinalPatternId");
            var remainderPatternId = testCase.RequireString("remainderPatternId");
            return string.Join(
                Environment.NewLine,
                "# Pattern target isolation",
                $"Targets={string.Join(",", targetIds)}",
                $"Instances={string.Join(",", targetIds.Select(targetId => $"{targetId}:{instances[targetId].Count}"))}",
                $"PhysicalFactsIdentical={physicalFactsIdentical}",
                $"OccurrenceIdsDisjoint={occurrenceIdsDisjoint}",
                $"ShapeTargets={string.Join(",", shapes.Keys.OrderBy(value => value, StringComparer.Ordinal))}",
                $"ShapeBindings={string.Join(",", targetIds.Select(targetId => $"{targetId}:{shapes[targetId].Count}"))}",
                $"ShapeBindingsIsolated={shapeBindingsIsolated}",
                $"SnapshotInstances={string.Join(",", targetIds.Select(targetId => $"{targetId}:{snapshots[targetId].PatternInstances.Count}"))}",
                $"OutcomeInstances={string.Join(",", targetIds.Select(targetId => $"{targetId}:{outcomes[targetId].PatternInstances.Count}"))}",
                $"SnapshotsConsistent={snapshotsConsistent}",
                $"OutcomesConsistent={outcomesConsistent}",
                $"Ambiguous={DescribeCardinality(ambiguousPatternId)}",
                $"Ordinal={DescribeCardinality(ordinalPatternId)}",
                $"Remainder={DescribeCardinality(remainderPatternId)}");
        }

        /// <summary>
        /// Builds identical changed-region pattern evidence for two authored targets.
        /// </summary>
        /// <param name="testCase">Authored multi-target scenario.</param>
        /// <returns>The prepared transform, database, targets, settings, and pattern id.</returns>
        private async Task<PatternTargetIsolationFixture> PreparePatternTargetIsolation(
            MarkdownScenarioCase testCase)
        {
            var workspaceDirectory = MaterializeScenarioFiles(testCase);
            var targetCatalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("targets"),
                workspaceDirectory);
            var targetCatalogPath = Path.Combine(
                workspaceDirectory,
                TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(
                targetCatalogPath,
                JsonSerializer.Serialize(targetCatalog, Settings.DefaultSerializerOptions));
            var stateDirectory = Path.Combine(workspaceDirectory, "state");
            var transform = CreateContractTransform(
                testCase.RequireInput("goal").Text,
                stateDirectory,
                targetCatalog,
                workspaceRoot: workspaceDirectory);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var filePath = testCase.RequireString("filePath");
            var finalSource = testCase.RequireInput("source final").Text;
            var diff = testCase.RequireInput("diff precision source").Text;
            var workspaceDiff =
                testCase.DeserializeInput<WorkspaceDiffResult>("workspace diff");
            var targets = transform.Targets
                .OrderBy(target => target.Id, StringComparer.Ordinal)
                .ToList();
            foreach (var target in targets) {
                var client = new ScriptedCopilotHost();
                client.SetWorkspaceInfo(new CopilotWorkspaceInfo {
                    Path = target.WorkspaceDirectory,
                    GitRoot = target.WorkspaceDirectory,
                    Branch = testCase.RequireString("branch")
                });
                client.OnNextSend(() => {
                    FileUtils.WriteFile(
                        Path.Combine(target.WorkspaceDirectory, filePath),
                        finalSource);
                    return Task.CompletedTask;
                });
                client.OnNextWorkspaceDiff(CreateEmptyWorkspaceDiff());
                client.OnNextWorkspaceDiff(new WorkspaceDiffResult {
                    RequestedMode = workspaceDiff.RequestedMode,
                    Mode = workspaceDiff.Mode,
                    BaseBranch = workspaceDiff.BaseBranch,
                    Changes = [
                        new WorkspaceDiffFileChange {
                            Path = filePath,
                            ChangeType = "modified",
                            Diff = diff
                        }
                    ]
                });
                var outcome = await TransformExecutionAgent.ExecuteTargetPassAsync(
                    client,
                    target,
                    passContext: new TransformExecutionAgent.TargetPassExecutionContext(Pass: 1),
                    eventSink: new TransformEventSink(transform));
                TransformExecutionAgent.CompleteTargetPass(target, outcome);
            }
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            foreach (var target in targets) {
                database.MaterializeTargetEditGroups(transform, target);
            }
            var settings = new Settings {
                WorkspaceDirectory = workspaceDirectory,
                TargetCatalogPath = targetCatalogPath
            };
            return new PatternTargetIsolationFixture(
                transform,
                database,
                targets,
                settings,
                stateDirectory,
                testCase.RequireString("patternId"));
        }

        /// <summary>
        /// Prepared state for target-qualified pattern projection scenarios.
        /// </summary>
        /// <param name="Transform">Prepared transform.</param>
        /// <param name="Database">Transform database.</param>
        /// <param name="Targets">Ordered transform targets.</param>
        /// <param name="Settings">Workspace settings.</param>
        /// <param name="StateDirectory">Transform state directory.</param>
        /// <param name="PatternId">Authored pattern identifier.</param>
        private sealed record PatternTargetIsolationFixture(
            Transform Transform,
            TransformDatabase Database,
            IReadOnlyList<TransformTarget> Targets,
            Settings Settings,
            string StateDirectory,
            string PatternId);

        /// <summary>
        /// Describes target line counts when one target has legitimate zero coordinates.
        /// </summary>
        private static string DescribeMixedTargetReviewLineCounts(
            MarkdownScenarioCase testCase)
        {
            var review =
                testCase.DeserializeInput<TransformReviewIndex>("mixed target review");
            var changeKey = review.Changes.Single().Key;
            var change = TransformService.CreateTransformReviewPageIndex(review).Changes[changeKey];
            return $" targets={string.Join(",", change.TargetIds)}" +
                $" added={string.Join(",", change.TargetAddedLineCounts)}" +
                $" deleted={string.Join(",", change.TargetDeletedLineCounts)}";
        }

        /// <summary>
        /// Authored weighted-cache values used to exercise budget eviction.
        /// </summary>
        /// <param name="Budget">Maximum aggregate cache weight.</param>
        /// <param name="First">First entry inserted into the cache.</param>
        /// <param name="Second">Second entry inserted into the cache.</param>
        /// <param name="Third">Third entry inserted after refreshing the first entry.</param>
        /// <param name="Oversized">Entry whose weight exceeds the cache budget.</param>
        private sealed record WeightedCacheScenario(
            long Budget,
            WeightedCacheEntry First,
            WeightedCacheEntry Second,
            WeightedCacheEntry Third,
            WeightedCacheEntry Oversized);

        /// <summary>
        /// One authored weighted-cache entry.
        /// </summary>
        /// <param name="Key">Cache lookup key.</param>
        /// <param name="Value">Cached value.</param>
        /// <param name="Weight">Entry weight charged against the budget.</param>
        private sealed record WeightedCacheEntry(
            string Key,
            string Value,
            long Weight);

        /// <summary>
        /// One authored review diff mutation used to advance the review revision.
        /// </summary>
        /// <param name="OldValue">Text replaced in the persisted diff.</param>
        /// <param name="NewValue">Replacement text written to the persisted diff.</param>
        /// <param name="Digest">Digest stored for the mutated diff.</param>
        private sealed record ReviewDiffMutation(
            string OldValue,
            string NewValue,
            string Digest);

        /// <summary>
        /// Tests manually persisted pattern bindings do not become correlation source-of-truth rows.
        /// </summary>
        private string TestTransformCorrelationSourceOfTruth(
            MarkdownScenarioCase testCase)
        {
            var workspaceDir = CreateTempDirectory();
            var targets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                workspaceDir);
            var targetDir = targets.Targets.Single().LocalPath;
            Directory.CreateDirectory(targetDir);
            var stateDir = Path.Combine(workspaceDir, Settings.ArtifactDirectoryPath);
            var transform = CreateContractTransform(
                testCase.DeserializeInput<string>("goal"),
                stateDir,
                targets);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var target = transform.GetFirstTarget();
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordScopeIssueCaptures(
                transform,
                transform.ContractMetadata,
                testCase.DeserializeInput<List<TransformIssueCapture>>(
                    "issue captures"));
            database.RecordTargetPass(
                transform,
                target,
                testCase.DeserializeInput<TargetPassUpdate>("target pass"));
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            var diffSource = TransformCodeShapeStore.CreateDiffSourceId(
                target.Id,
                Path.Combine(targetDir, "Program.cs"),
                snapshot.ExecutionRevision);
            database.PersistCodeShapes(
                transform,
                testCase.DeserializeInput<List<TransformCodeShapeSubjectRow>>(
                    "code shape subjects"),
                testCase.DeserializeInput<List<TransformCodeShapeRow>>(
                    "code shape rows"),
                [.. testCase.DeserializeInput<List<TransformCodeShapeBinding>>(
                    "code shape bindings")
                    .Select(binding => binding.Role.StartsWith("diff-", StringComparison.Ordinal)
                        ? binding with {
                            SourceId = diffSource,
                            Scope = new TransformCodeShapeBindingScope(
                                target.Id,
                                snapshot.ExecutionRevision)
                        }
                        : binding)]);
            var results = new StringBuilder();
            var report = database.LoadTransformCorrelationReport(transform);
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            results.AppendLine($"PersistedSubjects={CountRows(connection, "code_shape_subjects")}");
            results.AppendLine($"PersistedBindings={CountRows(connection, "code_shape_bindings")}");
            results.AppendLine($"CorrelationEdges={report.Edges.Count}");
            results.AppendLine($"DerivedRelations={report.DerivedRelations.Count}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests schema gates fail clearly and target-scoped foreign keys reject orphans.
        /// </summary>
        private string TestTransformDatabaseSchemaGateAndForeignKeys(
            MarkdownScenarioCase testCase)
        {
            var values =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "schema gate values");
            var transform = CreateQueueFixture().Transform;
            var results = new StringBuilder();
            results.AppendLine(values["schemaHeader"]);
            SetStorageMetadata(
                transform.DatabaseFilePath,
                values["productKey"],
                values["wrongProduct"]);
            AppendExceptionSummary(results, values["wrongProductLabel"], () => Transform.Load(transform.StateDirectory));
            SetStorageMetadata(transform.DatabaseFilePath, values["productKey"], StorageUtils.Product);
            SetStorageMetadata(transform.DatabaseFilePath, values["versionKey"], values["newerVersion"]);
            AppendExceptionSummary(results, values["newerStorageLabel"], () => Transform.Load(transform.StateDirectory));
            var removedColumnTransform = CreateQueueFixture().Transform;
            AddColumn(
                removedColumnTransform.DatabaseFilePath,
                values["contractTable"],
                values["obsoleteContractColumn"],
                values["obsoleteContractDefinition"]);
            AppendExceptionSummary(
                results,
                values["removedContractLabel"],
                () => Transform.Load(removedColumnTransform.StateDirectory));
            var removedPhaseTransform = CreateQueueFixture().Transform;
            AddColumn(
                removedPhaseTransform.DatabaseFilePath,
                values["eventInsightsTable"],
                values["executionColumn"],
                values["phaseColumnDefinition"]);
            AddColumn(
                removedPhaseTransform.DatabaseFilePath,
                values["eventInsightsTable"],
                values["governanceColumn"],
                values["phaseColumnDefinition"]);
            AppendExceptionSummary(
                results,
                values["removedPhaseLabel"],
                () => Transform.Load(removedPhaseTransform.StateDirectory));
            var missingIndexTransform = CreateQueueFixture().Transform;
            DropIndex(missingIndexTransform.DatabaseFilePath, values["indexName"]);
            AppendExceptionSummary(
                results,
                values["missingIndexLabel"],
                () => Transform.Load(missingIndexTransform.StateDirectory));
            var oldReviewSchemaTransform = CreateQueueFixture().Transform;
            RemoveTableDefinitionToken(
                oldReviewSchemaTransform.DatabaseFilePath,
                values["reviewDecisionTable"],
                values["reviewConstraintToken"]);
            AppendExceptionSummary(
                results,
                values["oldReviewSchemaLabel"],
                () => Transform.Load(oldReviewSchemaTransform.StateDirectory));
            var fkTransform = CreateQueueFixture().Transform;
            results.AppendLine(values["foreignKeyHeader"]);
            AppendExceptionSummary(results, values["orphanTargetLabel"], () => InsertOrphanTargetStatus(fkTransform.DatabaseFilePath, fkTransform.Id));
            AppendExceptionSummary(results, values["orphanQueueLabel"], () => InsertOrphanQueueItem(fkTransform.DatabaseFilePath, fkTransform.Id));
            results.AppendLine($"ForeignKeyCheck={QueryForeignKeyCheckCount(fkTransform.DatabaseFilePath)}");
            var integrityTransform = CreateQueueFixture().Transform;
            InsertUncheckedOrphanTargetStatus(integrityTransform.DatabaseFilePath, integrityTransform.Id);
            AppendExceptionSummary(
                results,
                values["orphanIntegrityLabel"],
                () => TransformDatabase.ValidateStorageIntegrity(integrityTransform.DatabaseFilePath));
            var singletonTransform = CreateQueueFixture().Transform;
            InsertSecondTransformRow(singletonTransform.DatabaseFilePath);
            TransformDatabase.ClearConnectionPools();
            results.AppendLine(values["singletonHeader"]);
            AppendExceptionSummary(results, values["multipleRootsLabel"], () => Transform.Load(singletonTransform.StateDirectory));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests queue rows remain the owner of claim state across non-queue saves.
        /// </summary>
        private string TestTransformDatabaseQueueClaimOwnership(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "queue configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var seedServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var seedService = seedServiceFixture.Service;
            var transform = seedServiceFixture.Transform;
            var queueService = seedServiceFixture.CreateService(parallelDegree: parallelDegree);
            var staleService = seedServiceFixture.CreateService(parallelDegree: parallelDegree);
            seedService.InitTransformQueue(
                transform.Name,
                configuration["selector"],
                parallelDegree: parallelDegree);
            var staleTransform = staleService.GetTransform(transform.Name);
            var claim = queueService.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                configuration["worker"]);
            var before = QueryQueueRow(transform.DatabaseFilePath, claim.Claim.ItemId);
            staleTransform.Save();
            var afterRootSave = QueryQueueRow(transform.DatabaseFilePath, claim.Claim.ItemId);
            transform.Name = configuration["renamedTransform"];
            transform.SaveRootMetadata();
            TransformDatabase.Open(transform.DatabaseFilePath).RecordTargetPass(
                staleTransform,
                staleTransform.GetTarget(configuration["target"]),
                testCase.DeserializeInput<TargetPassUpdate>("stale target pass"));
            var afterStaleWritesName = Transform.Load(transform.StateDirectory).Name;
            queueService.CompleteTransformQueueItem(
                transform.Id,
                claim.Claim.ItemId,
                claim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>(
                    "completion submission"));
            var afterComplete = QueryQueueRow(transform.DatabaseFilePath, claim.Claim.ItemId);
            var results = new StringBuilder();
            results.AppendLine("# Queue ownership");
            AppendQueueRow(results, "Before", before);
            results.AppendLine($"RootNameAfterStaleWrites={afterStaleWritesName}");
            AppendQueueRow(results, "AfterRootSave", afterRootSave);
            AppendQueueRow(results, "AfterComplete", afterComplete);
            var summary = queueService.GetTransformSummary(transform.Id);
            results.AppendLine($"Summary=Done:{summary.QueueState.Counts.Done},Claimed:{summary.QueueState.Counts.Claimed},Pending:{summary.QueueState.Counts.Pending}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests claim health projection for active and stale claims.
        /// </summary>
        private string TestTransformDatabaseHybridClaimHealth(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "claim configuration");
            var workers = testCase.DeserializeInput<List<string>>("workers");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var serviceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            service.InitTransformQueue(transform.Name, configuration["selector"], parallelDegree: parallelDegree);
            var firstClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[0]);
            var secondClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[1]);
            var firstRow = QueryQueueRow(transform.DatabaseFilePath, firstClaim.Claim.ItemId);
            var secondRow = QueryQueueRow(transform.DatabaseFilePath, secondClaim.Claim.ItemId);
            var beforeStale = service.GetTransformSummary(transform.Name).QueueState;
            ExpireQueueLease(transform.DatabaseFilePath, secondClaim.Claim.ItemId);
            var afterStale = service.GetTransformSummary(transform.Name).QueueState;
            var claimAfterStale = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[2]);
            var terminalServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree,
                targetCount: int.Parse(
                    configuration["terminalTargetCount"],
                    CultureInfo.InvariantCulture));
            var terminalService = terminalServiceFixture.Service;
            var terminalTransform = terminalServiceFixture.Transform;
            terminalService.InitTransformQueue(terminalTransform.Name, configuration["selector"], parallelDegree: parallelDegree);
            var terminalFirst = terminalService.ClaimTransformQueue(terminalTransform.Name, TransformQueueItemKind.Target, workers[3]);
            var terminalSecond = terminalService.ClaimTransformQueue(terminalTransform.Name, TransformQueueItemKind.Target, workers[4]);
            terminalService.FailTransformQueueItem(
                terminalTransform.Name,
                terminalFirst.Claim.ItemId,
                terminalFirst.Claim.ClaimToken,
                configuration["terminalFailureReason"]);
            ExpireQueueLease(terminalTransform.DatabaseFilePath, terminalSecond.Claim.ItemId);
            var terminalQueue = LoadQueueResponse(
                terminalService,
                terminalTransform.Name,
                configuration["statusWorker"]);
            var terminalStatus = terminalService.GetTransformSummary(terminalTransform.Name).QueueState;
            var results = new StringBuilder();
            results.AppendLine("# Claim health");
            AppendQueueRow(results, "First", firstRow);
            AppendQueueRow(results, "Second", secondRow);
            results.AppendLine(
                $"BeforeStale=Active:{beforeStale.ClaimHealth.ActiveClaimCount},Stale:{beforeStale.ClaimHealth.StaleClaimCount},Persisted:{beforeStale.ClaimHealth.PersistedClaimCount}");
            results.AppendLine(
                $"AfterStale=Active:{afterStale.ClaimHealth.ActiveClaimCount},Stale:{afterStale.ClaimHealth.StaleClaimCount},Persisted:{afterStale.ClaimHealth.PersistedClaimCount}");
            AppendQueueResponseSummary(results, "ClaimAfterStale", claimAfterStale);
            AppendQueueResponseSummary(results, "TerminalStaleQueue", terminalQueue);
            results.AppendLine(
                $"TerminalTransformStatus=State:{terminalStatus.State},Failed:{terminalStatus.Counts.Failed},Claimed:{terminalStatus.Counts.Claimed},Stale:{terminalStatus.ClaimHealth.StaleClaimCount},Active:{terminalStatus.ClaimHealth.ActiveClaimCount}");
            AppendQueueException(results, "CompleteExpiredClaim", () => service.CompleteTransformQueueItem(
                transform.Name,
                secondClaim.Claim.ItemId,
                secondClaim.Claim.ClaimToken,
                testCase.DeserializeInput<TransformQueueCompletionSubmission>(
                    "expired completion submission")));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests DB-authoritative target metadata and target status precedence across queue and decision transitions.
        /// </summary>
        private string TestTransformDatabaseTargetMetadataAndStatusPrecedence(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "status configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var results = new StringBuilder();
            results.AppendLine("# Target metadata reload");
            var metadataTempDir = CreateTempDirectory();
            var metadataWorkspace = Path.Combine(metadataTempDir, "workspace");
            var metadataCatalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                metadataWorkspace);
            var metadataAlpha = metadataCatalog.Targets.Single().LocalPath;
            Directory.CreateDirectory(metadataAlpha);
            var metadataTransform = CreateContractTransform(
                testCase.DeserializeInput<string>("goal"),
                Path.Combine(metadataTempDir, ".compose", "compose"),
                metadataCatalog);
            var loadedTransform = Transform.Load(metadataTransform.StateDirectory);
            var loadedTarget = loadedTransform.GetTarget(configuration["metadataTarget"]);
            results.AppendLine($"KindPreserved={loadedTarget.Kind}");
            results.AppendLine($"WorkspacePreserved={loadedTarget.WorkspaceDirectory == metadataAlpha}");
            results.AppendLine($"LabelsPreserved={string.Join(",", loadedTarget.Labels)}");
            results.AppendLine($"WriteBoundaryPreserved={loadedTarget.WriteBoundary}");
            results.AppendLine("# Target status precedence");
            var serviceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            service.InitTransformQueue(transform.Name, configuration["selector"], parallelDegree: parallelDegree);
            var claim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, configuration["worker"]);
            var target = transform.GetTarget(configuration["executionTarget"]);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            AppendTargetStatusSnapshot(results, "AfterClaim", transform, target);
            var staleTransform = serviceFixture.CreateService(
                parallelDegree: parallelDegree).GetTransform(transform.Name);
            staleTransform.SaveRootState();
            AppendTargetStatusSnapshot(results, "AfterStaleRootSave", transform, target);
            database.SetDecisionKind(
                transform,
                target,
                testCase.DeserializeInput<TargetExecutionDecisionUpdate>(
                    "decision update"));
            AppendTargetStatusSnapshot(results, "AfterDoneDecisionWithoutCompletion", transform, target);
            database.SetExecutionTaskTimeline(
                transform,
                target,
                completedAt: testCase.DeserializeInput<DateTime>(
                    "completion timestamp"));
            AppendTargetStatusSnapshot(results, "AfterCompletionTimeline", transform, target);
            var inMemoryTargetStatus = transform.TargetStatus.GetTarget(target.Id);
            results.AppendLine($"AfterCompletionTimelineInMemory={inMemoryTargetStatus?.ToBackgroundTaskStatus()}:{inMemoryTargetStatus?.DecisionKind}");
            var rebuilt = RebuildTargetStatusFromExecutionSnapshots(transform);
            var persisted = Transform.Load(transform.StateDirectory).TargetStatus;
            results.AppendLine($"RebuildMatchesPersisted={FormatTargetStatusIndex(rebuilt) == FormatTargetStatusIndex(persisted)}");
            results.AppendLine($"Rebuilt={FormatTargetStatusIndex(rebuilt)}");
            results.AppendLine($"Persisted={FormatTargetStatusIndex(persisted)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests decision tag atomicity and batched target snapshot consistency.
        /// </summary>
        private string TestTransformDatabaseDecisionTagsAndBatchedSnapshots(
            MarkdownScenarioCase testCase)
        {
            var decisions =
                testCase.DeserializeInput<List<TargetExecutionDecisionUpdate>>(
                    "decision updates");
            var validationObservations =
                testCase.DeserializeInput<List<TransformValidationObservation>>(
                    "validation observations");
            var serviceFixture = CreateTransformServiceContractFixture(includeBlockedProject: true);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var alpha = transform.GetTarget("alpha-api");
            var beta = transform.GetTarget("beta-worker");
            var gamma = transform.GetTarget("gamma-api");
            var results = new StringBuilder();
            results.AppendLine("# Decision tags");
            AppendTargetStatusSnapshot(results, "InitialBlocked", transform, alpha);
            database.SetDecisionKind(
                transform,
                alpha,
                decisions[0]);
            AppendTargetStatusSnapshot(results, "AfterDone", transform, alpha);
            database.SetDecisionKind(
                transform,
                alpha,
                decisions[1]);
            AppendTargetStatusSnapshot(results, "AfterBlockedAgain", transform, alpha);
            results.AppendLine("# Batched snapshots");
            var targetIds = new[] { gamma.Id, alpha.Id, beta.Id };
            var batch = database.LoadTargetExecutionSnapshots(transform, targetIds)
                .OrderBy(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var snapshot in batch) {
                var single = database.LoadTargetExecutionSnapshot(transform, snapshot.TargetId);
                results.AppendLine(
                    $"{snapshot.TargetId}=Batch:{FormatSnapshotFingerprint(snapshot)} Single:{FormatSnapshotFingerprint(single)} Match:{FormatSnapshotFingerprint(snapshot) == FormatSnapshotFingerprint(single)}");
            }
            var alphaBeforeChange = database.LoadTargetExecutionSnapshot(transform, alpha.Id);
            database.RecordValidationObservation(
                transform,
                alpha,
                validationObservations[0] with {
                    TargetId = alpha.Id,
                    Pass = alphaBeforeChange.State.CompletedPassCount,
                    SourceRevision = alphaBeforeChange.State.SourceRevision,
                    WorkingDirectory = alpha.WorkspaceDirectory,
                });
            var targetPass = testCase.DeserializeInput<TargetPassUpdate>(
                "target pass");
            database.RecordTargetPass(
                transform,
                alpha,
                targetPass);
            var alphaCurrent = database.LoadTargetExecutionSnapshot(transform, alpha.Id);
            database.RecordValidationObservation(
                transform,
                alpha,
                validationObservations[1] with {
                    TargetId = alpha.Id,
                    Pass = alphaCurrent.State.CompletedPassCount,
                    SourceRevision = alphaCurrent.State.SourceRevision,
                    WorkingDirectory = alpha.WorkspaceDirectory,
                });
            var expectedValidationSnapshots = database.LoadTargetExecutionSnapshots(transform, targetIds)
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var validationSnapshots = database.LoadEvidenceValidationSnapshots(transform, targetIds)
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            foreach (var targetId in targetIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase)) {
                var expected = expectedValidationSnapshots[targetId];
                var actual = validationSnapshots[targetId];
                results.AppendLine(
                    $"ValidationProjection[{targetId}]=Execution:{actual.ExecutionRevision == expected.ExecutionRevision}," +
                    $"Source:{actual.State.SourceRevision == expected.State.SourceRevision}," +
                    $"Results:{actual.ValidationResults.SequenceEqual(expected.ValidationResults)}");
            }
            var projectedAlpha = validationSnapshots[alpha.Id];
            results.AppendLine(
                $"ValidationHistory=Historical:{projectedAlpha.ValidationResults.Any(result => result.SourceRevision < projectedAlpha.State.SourceRevision)}," +
                $"Observed:{projectedAlpha.ValidationResults.Any(result =>
                    result.SourceRevision == projectedAlpha.State.SourceRevision
                    && string.Equals(result.ValidationId, "observed-check", StringComparison.OrdinalIgnoreCase))}");
            var singleObserved = database.LoadEvidenceValidationSnapshot(
                transform,
                alpha.Id,
                "observed-check");
            var expectedObserved = projectedAlpha.ValidationResults.Where(result =>
                string.Equals(result.ValidationId, "observed-check", StringComparison.OrdinalIgnoreCase)
                || string.Equals(result.ContractCommand, "observed-check", StringComparison.OrdinalIgnoreCase)
                || string.Equals(result.Command, "observed-check", StringComparison.OrdinalIgnoreCase));
            results.AppendLine(
                $"FocusedValidation=Count:{singleObserved.ValidationResults.Count}," +
                $"MatchesBatch:{singleObserved.ValidationResults.SequenceEqual(expectedObserved)}");
            results.AppendLine(FormatCurrentValidationResultIndexParity(testCase));
            var observedReviewOutput = validationObservations[2].Output;
            var reviewState = database.LoadTargetExecutionSnapshot(transform, alpha.Id);
            database.RecordValidationObservation(
                transform,
                alpha,
                validationObservations[2] with {
                    TargetId = alpha.Id,
                    Pass = reviewState.State.CompletedPassCount,
                    SourceRevision = reviewState.State.SourceRevision,
                    WorkingDirectory = alpha.WorkspaceDirectory,
                });
            SetContractValidations(alpha);
            var observedReview = service.GetTransformReviewFindings(transform.Name);
            var observedFinding = observedReview.Validations.Single(validation =>
                string.Equals(validation.ValidationId, "observed-review", StringComparison.OrdinalIgnoreCase));
            var observedTarget = observedFinding.Targets.Single(target =>
                string.Equals(target.TargetId, alpha.Id, StringComparison.OrdinalIgnoreCase));
            var outputPreserved = observedTarget.OutputPath is not null
                && File.Exists(observedTarget.OutputPath)
                && string.Equals(File.ReadAllText(observedTarget.OutputPath), observedReviewOutput, StringComparison.Ordinal);
            results.AppendLine(
                $"ReviewFindingMetadata=Contract:{observedTarget.ContractCommand},Executed:{observedTarget.ExecutedCommand}," +
                $"Exit:{observedTarget.ExitCode},OutputPreserved:{outputPreserved}");
            var validationChildren = service.GetTransformReviewChildren(
                transform.Name,
                observedFinding.ScopeKey,
                targetId: null,
                cursor: null,
                limit: 10);
            var validationDetail = service.GetTransformReviewNode(
                transform.Name,
                observedTarget.ScopeKey);
            results.AppendLine(
                $"ReviewValidationDetail=Operation:{validationDetail.Operation}," +
                $"Targets:{validationChildren.TotalCount}," +
                $"Results:{(validationDetail.OutputPreview is null ? 0 : 1)}," +
                $"Preview:{validationDetail.OutputPreview?.Output}");
            var outputArtifactPath = observedTarget.OutputPath;
            if (outputArtifactPath is not null) {
                File.Delete(outputArtifactPath);
            }
            var unavailableReview = service.GetTransformReviewFindings(transform.Name);
            var unavailableTarget = unavailableReview.Validations
                .Single(validation =>
                    string.Equals(validation.ValidationId, "observed-review", StringComparison.OrdinalIgnoreCase))
                .Targets.Single(target =>
                    string.Equals(target.TargetId, alpha.Id, StringComparison.OrdinalIgnoreCase));
            results.AppendLine(
                $"ReviewFindingMissingOutput=Unavailable:{unavailableTarget.OutputUnavailable}," +
                $"Path:{unavailableTarget.OutputPath ?? "none"}," +
                $"RevisionChanged:{unavailableReview.FindingsRevision != observedReview.FindingsRevision}," +
                $"Recreated:{File.Exists(outputArtifactPath)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests stale root metadata saves do not disturb active queue rows or target projections.
        /// </summary>
        private string TestTransformDatabaseRootMetadataChurnDuringQueueExecution(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "root churn configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var serviceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var service = serviceFixture.Service;
            var transform = serviceFixture.Transform;
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var alpha = transform.GetTarget(configuration["target"]);
            database.SetDecisionKind(
                transform,
                alpha,
                testCase.DeserializeInput<TargetExecutionDecisionUpdate>(
                    "decision update"));
            var staleRootState = Transform.Load(transform.StateDirectory);
            var staleMetadata = Transform.Load(transform.StateDirectory);
            service.InitTransformQueue(
                transform.Name,
                configuration["selector"],
                parallelDegree: parallelDegree);
            var claim = service.ClaimTransformQueue(
                transform.Name,
                TransformQueueItemKind.Target,
                configuration["worker"]);
            staleMetadata.Name = configuration["renamedTransform"];
            staleMetadata.SaveRootMetadata();
            staleRootState.SaveRootState();
            var loaded = Transform.Load(transform.StateDirectory);
            var rows = QueryQueueRows(transform.DatabaseFilePath);
            var results = new StringBuilder();
            results.AppendLine("# Root metadata churn during queue execution");
            results.AppendLine($"LoadedName={loaded.Name}");
            results.AppendLine($"QueueRows={rows.Count}");
            results.AppendLine($"QueueDone={rows.Count(row => row.Status is TransformQueueItemStatus.Done)}");
            results.AppendLine($"QueueClaimed={rows.Count(row => row.Status is TransformQueueItemStatus.Claimed)}");
            results.AppendLine($"QueuePending={rows.Count(row => row.Status is TransformQueueItemStatus.Pending)}");
            results.AppendLine($"ClaimedRowTarget={QueryQueueRow(transform.DatabaseFilePath, claim.Claim.ItemId).TargetId}");
            results.AppendLine($"TargetMetadataCount={loaded.Targets.Count}");
            var loadedAlpha = loaded.GetTarget(configuration["target"]);
            results.AppendLine($"AlphaWorkspacePreserved={loadedAlpha?.WorkspaceDirectory == alpha.WorkspaceDirectory}");
            results.AppendLine($"AlphaKindFromCatalog={loadedAlpha?.Kind}");
            results.AppendLine($"AlphaLabelsFromCatalog={string.Join(",", loadedAlpha?.Labels ?? [])}");
            results.AppendLine($"AlphaWriteBoundaryFromCatalog={loadedAlpha?.WriteBoundary}");
            AppendTargetStatusSnapshot(results, "AlphaSnapshot", loaded, loaded.GetTarget(configuration["target"]));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests normalized rows drive queue, target-status, and execution-evidence read models.
        /// </summary>
        private string TestTransformDatabaseNormalizedRowsDriveReadModels(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "normalized configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            var queueServiceFixture = CreateTransformServiceQueueFixture(
                parallelDegree: parallelDegree);
            var queueService = queueServiceFixture.Service;
            var queueTransform = queueServiceFixture.Transform;
            queueService.InitTransformQueue(
                queueTransform.Name,
                configuration["selector"],
                parallelDegree: parallelDegree);
            var claim = queueService.ClaimTransformQueue(
                queueTransform.Name,
                TransformQueueItemKind.Target,
                configuration["worker"]);
            var loadedQueueState = TransformDatabase.LoadState(queueTransform.StateDirectory);
            var queueStatus = LoadQueueResponse(
                queueService,
                queueTransform.Name,
                configuration["statusWorker"]);
            var stateFixture = CreateQueueFixture();
            var stateTransform = stateFixture.Transform;
            var stateDatabase = stateFixture.Database;
            var beta = stateFixture.GetTarget(configuration["stateTarget"]);
            var targetStatusRow =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "target status row");
            UpdateTargetStatusRow(
                stateTransform.DatabaseFilePath,
                stateTransform.Id,
                beta.Id,
                Enum.Parse<BackgroundTaskStatus>(targetStatusRow["status"]),
                Enum.Parse<ExecutionDecisionKind>(targetStatusRow["decision"]),
                testCase.DeserializeInput<List<string>>("target status tags"));
            var targetStateRow = QueryTargetStatusRow(stateTransform.DatabaseFilePath, beta.Id);
            var snapshot = stateDatabase.LoadTargetExecutionSnapshot(stateTransform, beta.Id);
            var evidenceFixture = CreateQueueFixture();
            var evidenceTransform = evidenceFixture.Transform;
            var evidenceDatabase = evidenceFixture.Database;
            var gamma = evidenceFixture.GetTarget(configuration["evidenceTarget"]);
            var targetPass =
                testCase.DeserializeInput<TargetPassUpdate>("target pass") with {
                    ChangedFiles = [
                        new FileTransform(
                            evidenceFixture.File(
                                configuration["evidenceTarget"],
                                configuration["changedFile"]),
                            FileChangeKind.Modified)
                    ]
                };
            evidenceDatabase.RecordTargetPass(
                evidenceTransform,
                gamma,
                targetPass);
            var validation =
                testCase.DeserializeInput<TransformValidationObservation>(
                    "validation observation") with {
                    TargetId = gamma.Id,
                    WorkingDirectory = gamma.WorkspaceDirectory
                };
            evidenceDatabase.RecordValidationObservation(
                evidenceTransform,
                gamma,
                validation);
            var issueExecutionRevision = evidenceDatabase
                .LoadTargetExecutionSnapshot(evidenceTransform, gamma.Id)
                .ExecutionRevision;
            evidenceDatabase.RecordIssueEvidenceCapture(
                evidenceTransform,
                RelocateIssueEvidenceCapture(
                    testCase.DeserializeInput<TransformIssueEvidenceCapture>(
                        "issue evidence capture"),
                    gamma.Id,
                    issueExecutionRevision));
            var authoredPatternInstances =
                testCase.DeserializeInput<List<ChangePatternInstance>>(
                    "pattern instances");
            PersistNormalizedPatternInstances(
                evidenceTransform,
                gamma,
                authoredPatternInstances);
            var authoredPatternShapes =
                testCase.DeserializeInput<Dictionary<string, CodeShapeSet>>(
                    "pattern occurrence shapes");
            PersistNormalizedPatternOccurrenceShapes(
                evidenceTransform,
                gamma,
                authoredPatternShapes);
            var directPatternInstances = evidenceDatabase
                .LoadCurrentPatternChangeInstances(
                    evidenceTransform,
                    [gamma.Id])
                .GetValueOrDefault(gamma.Id, []);
            var directPatternShapes = evidenceDatabase
                .LoadCurrentPatternOccurrenceCodeShapes(
                    evidenceTransform,
                    [gamma.Id],
                    patternId: null)
                .GetValueOrDefault(
                    gamma.Id,
                    new Dictionary<string, CodeShapeSet>(StringComparer.Ordinal));
            var evidenceSnapshot = evidenceDatabase.LoadTargetExecutionSnapshot(evidenceTransform, gamma.Id);
            var evidenceOutcome = evidenceDatabase.LoadTargetOutcomeFacts(evidenceTransform, [gamma.Id]).Single();
            var evidenceHistory = QueryTargetExecutionHistory(evidenceTransform.DatabaseFilePath, gamma.Id);
            var authoredPatternState = ProjectPatternInstances(
                authoredPatternInstances,
                authoredPatternShapes);
            var directPatternState = ProjectPatternInstances(
                directPatternInstances,
                directPatternShapes);
            var snapshotPatternState = ProjectPatternInstances(
                evidenceSnapshot.PatternInstances,
                directPatternShapes);
            var outcomePatternState = ProjectPatternInstances(
                evidenceOutcome.PatternInstances,
                directPatternShapes);
            var patternReadModelsEquivalent =
                authoredPatternState.SequenceEqual(directPatternState)
                && authoredPatternState.SequenceEqual(snapshotPatternState)
                && authoredPatternState.SequenceEqual(outcomePatternState);
            var outcomeEquivalent =
                evidenceOutcome.ExecutionRevision == evidenceSnapshot.ExecutionRevision
                && evidenceOutcome.State.LastPassSummary == evidenceSnapshot.State.LastPassSummary
                && evidenceOutcome.TargetStatus.ToBackgroundTaskStatus()
                    == evidenceSnapshot.TargetStatus.ToBackgroundTaskStatus()
                && evidenceOutcome.TargetStatus.DecisionKind == evidenceSnapshot.TargetStatus.DecisionKind
                && evidenceOutcome.TargetStatus.Tags.SequenceEqual(evidenceSnapshot.TargetStatus.Tags)
                && evidenceOutcome.ChangedFileCount == evidenceSnapshot.ChangedFiles.Count
                && evidenceOutcome.ValidationResults.Select(result => (result.ValidationId, result.Passed))
                    .SequenceEqual(evidenceSnapshot.ValidationResults.Select(result => (result.ValidationId, result.Passed)))
                && patternReadModelsEquivalent
                && evidenceOutcome.ResolvedIssueCount == 1
                && evidenceOutcome.UnresolvedIssueCount == 1
                && evidenceOutcome.UnverifiedIssueCount == 0;
            var results = new StringBuilder();
            results.AppendLine("# Normalized rows drive read models");
            results.AppendLine($"LoadedQueuePending={loadedQueueState.QueueState.Items.Count(item => item.Status is TransformQueueItemStatus.Pending)}");
            results.AppendLine($"LoadedQueueClaimed={loadedQueueState.QueueState.Items.Count(item => item.Status is TransformQueueItemStatus.Claimed)}");
            results.AppendLine($"LoadedClaimAttempt={loadedQueueState.QueueState.Items.First(item => item.ItemId == claim.Claim.ItemId).Attempt}");
            results.AppendLine($"QueueStatusClaimed={queueStatus.Counts.Claimed}");
            results.AppendLine($"TargetRow={targetStateRow}");
            results.AppendLine($"TargetStatus={snapshot.TargetStatus.ToBackgroundTaskStatus()}");
            results.AppendLine($"TargetDecision={snapshot.TargetStatus.DecisionKind}");
            results.AppendLine($"TargetTags={string.Join(",", snapshot.TargetStatus.Tags)}");
            results.AppendLine($"EvidencePassSummary={evidenceSnapshot.State.LastPassSummary}");
            results.AppendLine($"EvidenceChangedFiles={evidenceSnapshot.ChangedFiles.Count}");
            results.AppendLine($"EvidenceValidations={evidenceSnapshot.ValidationResults.Count}");
            results.AppendLine($"EvidencePatternInstances={evidenceSnapshot.PatternInstances.Count}");
            results.AppendLine(
                $"EvidencePatternStatuses={string.Join(",", evidenceSnapshot.PatternInstances
                    .GroupBy(instance => instance.Status, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}:{group.Count()}"))}");
            results.AppendLine($"PatternReadModelsEquivalent={patternReadModelsEquivalent}");
            results.AppendLine($"OutcomeEquivalent={outcomeEquivalent}");
            results.AppendLine($"OutcomeValidationOutputLoaded={evidenceOutcome.ValidationResults.Any(result => result.Output is not null)}");
            results.AppendLine(
                $"OutcomeIssues={evidenceOutcome.ResolvedIssueCount}/{evidenceOutcome.UnresolvedIssueCount}/{evidenceOutcome.UnverifiedIssueCount}");
            results.AppendLine($"EvidenceLatestRevision={evidenceHistory.LatestRevision}");
            results.AppendLine($"EvidenceHistoryRows={evidenceHistory.RowCount}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests DB-backed queue command rejection and overlapping write-boundary claim prevention.
        /// </summary>
        private string TestTransformDatabaseQueueContentionAndCommandRejections(
            MarkdownScenarioCase testCase)
        {
            var workspaceDir = MaterializeScenarioFiles(testCase);
            var stateDir = Path.Combine(workspaceDir, Settings.ArtifactDirectoryPath);
            var targets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                workspaceDir);
            var targetsPath = Path.Combine(workspaceDir, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(targetsPath, JsonSerializer.Serialize(targets, Settings.DefaultSerializerOptions));
            var transform = CreateContractTransform(
                testCase.DeserializeInput<string>("goal"),
                stateDir,
                targets);
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "queue configuration");
            var workers = testCase.DeserializeInput<List<string>>("workers");
            var submissions =
                testCase.DeserializeInput<List<TransformQueueCompletionSubmission>>(
                    "completion submissions");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            transform.Name = configuration["transformName"];
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            transform.SaveTransformContract(
                testCase.DeserializeInput<TransformContract>("contract"));
            var service = new TransformService(testCase.DeserializeInput<Settings>("settings") with {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath,
                ParallelDegree = parallelDegree
            }, stateDir);
            var results = new StringBuilder();
            results.AppendLine("# Overlapping queue boundaries");
            var init = service.InitTransformQueue(transform.Name, configuration["selector"], parallelDegree: parallelDegree);
            AppendQueueResponseSummary(results, "Init", init);
            var alphaClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[0]);
            AppendQueueResponseSummary(results, "ClaimAlpha", alphaClaim);
            var blockedByBoundary = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[1]);
            AppendQueueResponseSummary(results, "BlockedByBoundary", blockedByBoundary);
            AppendQueueException(results, "CompleteOutsideBoundary", () => service.CompleteTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                submissions[0]));
            service.CompleteTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                submissions[1]);
            var betaClaim = service.ClaimTransformQueue(transform.Name, TransformQueueItemKind.Target, workers[1]);
            AppendQueueResponseSummary(results, "ClaimBetaAfterAlpha", betaClaim);
            var initWithActiveClaim = service.InitTransformQueue(transform.Name, configuration["selector"], parallelDegree: parallelDegree);
            AppendQueueResponseSummary(results, "InitWithActiveClaim", initWithActiveClaim);
            AppendQueueException(results, "ReviseWithActiveClaim", () =>
                TransformDatabase.Open(transform.DatabaseFilePath).SaveContract(transform, transform.LoadTransformContract()));
            var duplicateAlpha = service.CompleteTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                configuration["wrongToken"],
                submissions[2]);
            AppendQueueResponseSummary(results, "DuplicateAlphaCompletion", duplicateAlpha);
            var alphaSnapshotAfterDuplicate = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, configuration["alphaTarget"]);
            results.AppendLine(
                $"DuplicateAlphaEvidence=Passes:{alphaSnapshotAfterDuplicate.State.CompletedPassCount},Changes:{alphaSnapshotAfterDuplicate.ChangedFiles.Count},Decision:{alphaSnapshotAfterDuplicate.State.DecisionKind}");
            results.AppendLine("# Stale command rejection");
            AppendQueueException(results, "CompleteAlphaAgainWrongToken", () => service.CompleteTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                configuration["wrongToken"],
                submissions[3]));
            AppendQueueException(results, "FailAlphaAfterDone", () => service.FailTransformQueueItem(
                transform.Name,
                alphaClaim.Claim.ItemId,
                alphaClaim.Claim.ClaimToken,
                configuration["doneFailureReason"]));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests validation-failed completion idempotency and explicit fail/block terminal ownership cleanup.
        /// </summary>
        private string TestTransformDatabaseTerminalCompletionAndOwnership(
            MarkdownScenarioCase testCase)
        {
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "terminal configuration");
            var submissions =
                testCase.DeserializeInput<List<TransformQueueCompletionSubmission>>(
                    "completion submissions");
            var workers = testCase.DeserializeInput<List<string>>("workers");
            var results = new StringBuilder();
            var validationServiceFixture = CreateTransformServiceQueueFixture(parallelDegree: 1);
            var validationService = validationServiceFixture.Service;
            var validationTransform = validationServiceFixture.Transform;
            validationService.InitTransformQueue(validationTransform.Name, configuration["selector"], parallelDegree: 1);
            var validationClaim = validationService.ClaimTransformQueue(validationTransform.Name, TransformQueueItemKind.Target, workers[0]);
            var validationFail = validationService.CompleteTransformQueueItem(
                validationTransform.Name,
                validationClaim.Claim.ItemId,
                validationClaim.Claim.ClaimToken,
                submissions[0]);
            var validationFailAgain = validationService.CompleteTransformQueueItem(
                validationTransform.Name,
                validationClaim.Claim.ItemId,
                validationClaim.Claim.ClaimToken,
                submissions[1]);
            var explicitFailServiceFixture = CreateTransformServiceQueueFixture(parallelDegree: 1);
            var explicitFailService = explicitFailServiceFixture.Service;
            var explicitFailTransform = explicitFailServiceFixture.Transform;
            explicitFailService.InitTransformQueue(explicitFailTransform.Name, configuration["selector"], parallelDegree: 1);
            var explicitFailClaim = explicitFailService.ClaimTransformQueue(explicitFailTransform.Name, TransformQueueItemKind.Target, workers[1]);
            explicitFailService.FailTransformQueueItem(
                explicitFailTransform.Name,
                explicitFailClaim.Claim.ItemId,
                explicitFailClaim.Claim.ClaimToken,
                configuration["failureReason"]);
            var explicitBlockServiceFixture = CreateTransformServiceQueueFixture(parallelDegree: 1);
            var explicitBlockService = explicitBlockServiceFixture.Service;
            var explicitBlockTransform = explicitBlockServiceFixture.Transform;
            explicitBlockService.InitTransformQueue(explicitBlockTransform.Name, configuration["selector"], parallelDegree: 1);
            var explicitBlockClaim = explicitBlockService.ClaimTransformQueue(explicitBlockTransform.Name, TransformQueueItemKind.Target, workers[2]);
            explicitBlockService.FailTransformQueueItem(
                explicitBlockTransform.Name,
                explicitBlockClaim.Claim.ItemId,
                explicitBlockClaim.Claim.ClaimToken,
                configuration["blockReason"],
                blocked: true);
            results.AppendLine("# Validation failed terminal state");
            AppendQueueResponseSummary(results, "ValidationFailed", validationFail);
            AppendQueueResponseSummary(results, "ValidationFailedAgain", validationFailAgain);
            AppendQueueRow(results, "AfterValidationFailed", QueryQueueRow(validationTransform.DatabaseFilePath, validationClaim.Claim.ItemId));
            results.AppendLine("# Explicit fail/block terminal ownership");
            AppendQueueRow(results, "AfterExplicitFail", QueryQueueRow(explicitFailTransform.DatabaseFilePath, explicitFailClaim.Claim.ItemId));
            AppendQueueRow(results, "AfterExplicitBlock", QueryQueueRow(explicitBlockTransform.DatabaseFilePath, explicitBlockClaim.Claim.ItemId));
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Tests queue write-boundary overlap decisions across same, nested, sibling, and empty boundaries.
        /// </summary>
        private string TestTransformDatabaseWriteBoundaryOverlapMatrix(
            MarkdownScenarioCase testCase)
        {
            var tempDir = CreateTempDirectory();
            var workspaceDir = Path.Combine(tempDir, "workspace");
            var targets = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                workspaceDir);
            foreach (var target in targets.Targets) {
                Directory.CreateDirectory(target.LocalPath);
            }
            var targetsPath = Path.Combine(tempDir, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(targetsPath, JsonSerializer.Serialize(targets, Settings.DefaultSerializerOptions));
            var transform = CreateContractTransform(
                testCase.DeserializeInput<string>("goal"),
                Path.Combine(tempDir, ".compose", "compose"),
                targets);
            var configuration =
                testCase.DeserializeInput<Dictionary<string, string>>(
                    "boundary configuration");
            var parallelDegree = int.Parse(
                configuration["parallelDegree"],
                CultureInfo.InvariantCulture);
            transform.Name = configuration["transformName"];
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            transform.SaveTransformContract(
                testCase.DeserializeInput<TransformContract>("contract"));
            transform.SaveRootState();
            var service = new TransformService(testCase.DeserializeInput<Settings>("settings") with {
                WorkspaceDirectory = workspaceDir,
                TargetCatalogPath = targetsPath,
                ParallelDegree = parallelDegree
            }, Path.Combine(tempDir, ".compose", "compose"));
            service.InitTransformQueue(transform.Name, configuration["selector"], parallelDegree: parallelDegree);
            var claims = new List<TransformQueueResponse>();
            for (var i = 0; i < int.Parse(configuration["claimCount"], CultureInfo.InvariantCulture); i++) {
                claims.Add(service.ClaimTransformQueue(
                    transform.Name,
                    TransformQueueItemKind.Target,
                    $"{configuration["workerPrefix"]}{i:00}"));
            }
            var claimedTargets = claims
                .Where(response => response.Claim is not null)
                .Select(response => response.Claim.TargetId)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var rows = QueryQueueRows(transform.DatabaseFilePath);
            var results = new StringBuilder();
            results.AppendLine("# Write-boundary overlap matrix");
            results.AppendLine($"ClaimedTargets={string.Join(",", claimedTargets)}");
            results.AppendLine($"ClaimedCount={claimedTargets.Count}");
            results.AppendLine($"CustomSameDirectoryDisjointConcurrent={claimedTargets.Contains(configuration["sameA"]) && claimedTargets.Contains(configuration["sameB"])}");
            results.AppendLine($"CustomParentChildConcurrent={claimedTargets.Contains(configuration["sameA"]) && claimedTargets.Contains(configuration["child"])}");
            results.AppendLine($"SiblingsConcurrent={claimedTargets.Contains(configuration["siblingA"]) && claimedTargets.Contains(configuration["siblingB"])}");
            results.AppendLine($"EmptyBoundaryClaimed={claimedTargets.Contains(configuration["emptyBoundary"])}");
            results.AppendLine($"Rows=Pending:{rows.Count(row => row.Status is TransformQueueItemStatus.Pending)},Claimed:{rows.Count(row => row.Status is TransformQueueItemStatus.Claimed)}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Reads the operational queue row fields used by the ownership regression.
        /// </summary>
        private static QueueRow QueryQueueRow(string databasePath, string itemId)
        {
            return QueryQueueRows(databasePath)
                .FirstOrDefault(row => string.Equals(row.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                ?? new QueueRow();
        }

        /// <summary>
        /// Reads operational queue rows.
        /// </summary>
        private static IReadOnlyList<QueueRow> QueryQueueRows(string databasePath)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT item_id, status, attempt, row_version, claimed_by, claim_token_hash IS NOT NULL,
                    lease_expires_at IS NOT NULL, last_heartbeat_at IS NOT NULL, target_id, iteration_id
                FROM queue_items
                ORDER BY iteration_id, item_id COLLATE NOCASE;
                """;
            var rows = new List<QueueRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new QueueRow(
                    reader.IsDBNull(0) ? null : reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    !reader.IsDBNull(5) && reader.GetBoolean(5),
                    !reader.IsDBNull(6) && reader.GetBoolean(6),
                    !reader.IsDBNull(7) && reader.GetBoolean(7),
                    reader.IsDBNull(9) ? 0 : reader.GetInt64(9),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
            return rows;
        }

        /// <summary>
        /// Sets one shared storage metadata value for schema gate regressions.
        /// </summary>
        private static void SetStorageMetadata(string databasePath, string key, string value)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE storage_metadata
                SET value = $value
                WHERE key = $key;
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds one obsolete column for strict schema-gate coverage.
        /// </summary>
        private static void AddColumn(
            string databasePath,
            string table,
            string column,
            string definition)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Drops one required column for strict catalog-gate coverage.
        /// </summary>
        private static void DropColumn(string databasePath, string table, string column)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {table} DROP COLUMN {column};";
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Appends a stable exception summary.
        /// </summary>
        private static void AppendExceptionSummary(StringBuilder results, string label, Action operation)
        {
            try {
                operation();
                results.AppendLine($"{label}=none");
            }
            catch (Exception ex) {
                results.AppendLine($"{label}={ex.GetType().Name}:{NormalizeExceptionMessage(ex.Message)}");
            }
        }

        /// <summary>
        /// Captures a stable exception summary.
        /// </summary>
        private static string CaptureExceptionSummary(Action operation)
        {
            try {
                operation();
                return "none";
            }
            catch (Exception ex) {
                return $"{ex.GetType().Name}:{NormalizeExceptionMessage(ex.Message)}";
            }
        }

        /// <summary>
        /// Normalizes volatile exception details before digesting.
        /// </summary>
        private static string NormalizeExceptionMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) {
                return string.Empty;
            }
            message = PathUtils.NormalizePathToUnixStyle(message);
            message = TransformDatabasePathRegex().Replace(message, "Transform database `%DB%`");
            message = RootDatabasePathRegex().Replace(message, "Compose root database `%ROOT-DB%`");
            return message
                .Replace(Path.GetTempPath().Replace('\\', '/'), "%TEMP%/");
        }

        /// <summary>
        /// Normalizes transform database paths in a summary.
        /// </summary>
        private static string NormalizeTransformDatabasePath(string message) =>
            TransformDatabasePathRegex().Replace(message ?? string.Empty, "Transform database `%DB%`");

        /// <summary>
        /// Drops one table from a test database to simulate an incompatible old schema.
        /// </summary>
        private static void DropTable(string databasePath, string tableName)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP TABLE {tableName};";
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Drops one index from a test database to exercise derived-manifest validation.
        /// </summary>
        private static void DropIndex(string databasePath, string indexName)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP INDEX {indexName};";
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Removes one constraint token from a table definition to simulate an older schema.
        /// </summary>
        private static void RemoveTableDefinitionToken(
            string databasePath,
            string tableName,
            string token)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            long schemaVersion;
            using (var version = connection.CreateCommand()) {
                version.CommandText = "PRAGMA schema_version;";
                schemaVersion = Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                PRAGMA writable_schema = ON;
                UPDATE sqlite_master
                SET sql = replace(sql, $token, '')
                WHERE type = 'table'
                  AND name = $table_name;
                PRAGMA schema_version = {schemaVersion + 1};
                PRAGMA writable_schema = OFF;
                """;
            command.Parameters.AddWithValue("$token", token);
            command.Parameters.AddWithValue("$table_name", tableName);
            command.ExecuteNonQuery();
            TransformDatabase.ClearConnectionPools();
        }

        /// <summary>
        /// Inserts an orphan target_status row that should fail target foreign keys.
        /// </summary>
        private static void InsertOrphanTargetStatus(string databasePath, string transformId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO target_status (transform_id, target_id, status)
                VALUES ($transform_id, 'missing-target', 'planned');
                """;
            command.Parameters.AddWithValue("$transform_id", transformId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts an orphan target-status row without SQLite foreign-key enforcement.
        /// </summary>
        private static void InsertUncheckedOrphanTargetStatus(string databasePath, string transformId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using (var pragma = connection.CreateCommand()) {
                pragma.CommandText = "PRAGMA foreign_keys=OFF;";
                pragma.ExecuteNonQuery();
            }
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO target_status (transform_id, target_id, status)
                VALUES ($transform_id, 'missing-target', 'planned');
                """;
            command.Parameters.AddWithValue("$transform_id", transformId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts an orphan queue item row that should fail target foreign keys.
        /// </summary>
        private static void InsertOrphanQueueItem(string databasePath, string transformId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO queue_items (transform_id, item_id, target_id, status)
                VALUES ($transform_id, 'item_missing', 'missing-target', 'pending');
                """;
            command.Parameters.AddWithValue("$transform_id", transformId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts a second root transform row to exercise singleton DB validation.
        /// </summary>
        private static void InsertSecondTransformRow(string databasePath)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO transforms (
                    id,
                    name,
                    status,
                    created_at,
                    updated_at,
                    contract_revision,
                    root_revision,
                    queue_revision,
                    target_index_revision)
                VALUES (
                    'second-transform',
                    'second-transform',
                    'Ready',
                    $created_at,
                    $updated_at,
                    0,
                    0,
                    0,
                    0);
                """;
            var now = DateTime.UtcNow.ToString("O");
            command.Parameters.AddWithValue("$created_at", now);
            command.Parameters.AddWithValue("$updated_at", now);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Counts SQLite foreign-key integrity failures.
        /// </summary>
        private static int QueryForeignKeyCheckCount(string databasePath)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check;";
            return Convert.ToInt32(command.ExecuteScalar());
        }

        /// <summary>
        /// Updates normalized target-status columns directly.
        /// </summary>
        private static void UpdateTargetStatusRow(
            string databasePath,
            string transformId,
            string targetId,
            BackgroundTaskStatus status,
            ExecutionDecisionKind? decisionKind,
            IReadOnlyList<string> tags)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO target_status (transform_id, target_id, status, decision_kind, tags_json, updated_at)
                VALUES ($transform_id, $target_id, $status, $decision_kind, $tags_json, $updated_at)
                ON CONFLICT(transform_id, target_id) DO UPDATE SET
                    status = excluded.status,
                    decision_kind = excluded.decision_kind,
                    tags_json = excluded.tags_json,
                    updated_at = excluded.updated_at;
                """;
            command.Parameters.AddWithValue("$status", TransformTargetStatusEntry.ToStatusToken(status));
            command.Parameters.AddWithValue("$decision_kind", decisionKind?.ToString() is { } decision
                ? decision
                : DBNull.Value);
            command.Parameters.AddWithValue("$tags_json", JsonSerializer.Serialize(tags ?? [], Settings.DefaultSerializerOptions));
            command.Parameters.AddWithValue("$updated_at", DateTime.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$transform_id", transformId);
            command.Parameters.AddWithValue("$target_id", targetId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Reads the normalized target-status row fields used by read-model regressions.
        /// </summary>
        private static string QueryTargetStatusRow(string databasePath, string targetId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT status, decision_kind, tags_json
                FROM target_status
                WHERE target_id = $target_id;
                """;
            command.Parameters.AddWithValue("$target_id", targetId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? $"{reader.GetString(0)}:{(reader.IsDBNull(1) ? "none" : reader.GetString(1))}:{(reader.IsDBNull(2) ? "none" : reader.GetString(2))}"
                : "missing";
        }

        /// <summary>
        /// Reads compact execution-history facts for one target.
        /// </summary>
        private static ExecutionHistorySummary QueryTargetExecutionHistory(string databasePath, string targetId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*),
                    COALESCE(MAX(execution_revision), 0)
                FROM target_execution_history
                WHERE target_id = $target_id COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("$target_id", targetId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) {
                return new ExecutionHistorySummary(0, 0);
            }
            return new ExecutionHistorySummary(
                reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                reader.IsDBNull(1) ? 0 : reader.GetInt32(1));
        }

        /// <summary>
        /// Creates a deterministic successful queue completion payload.
        /// </summary>
        private static TransformQueueCompletionSubmission CreateCompletionSubmission(string prefix, string targetId) =>
            new() {
                SubmissionId = $"{prefix}-{StringUtils.ToKebabCase(targetId)}",
                Summary = $"{targetId} completed by stress regression.",
                Validation = new TransformQueueValidationSubmission {
                    Passed = true,
                    Summary = $"{targetId} validation passed."
                }
            };

        /// <summary>
        /// Waits for a bounded concurrent regression task and requests cooperative cancellation on timeout.
        /// </summary>
        private static void CompleteWithin(Task task, string operation, CancellationTokenSource cancellation)
        {
            if (task.Wait(StressTimeout)) {
                task.GetAwaiter().GetResult();
                return;
            }
            cancellation.Cancel();
            var stopped = task.Wait(TimeSpan.FromSeconds(2));
            throw new TimeoutException(
                $"{operation} did not complete within {StressTimeout.TotalSeconds:0.#} seconds; " +
                $"workers {(stopped ? "stopped" : "did not stop")} after cancellation.");
        }

        /// <summary>
        /// Adds an error when read models disagree after a deterministic write interleaving step.
        /// </summary>
        private static void AppendReadModelCoherenceError(
            ConcurrentBag<string> errors,
            TransformService service,
            Transform transform,
            string phase,
            int pass)
        {
            try {
                var queueStatus = LoadQueueResponse(service, transform.Name, "status");
                var targetQueueItemCount = service.GetTransform(transform.Name).QueueState.Items.Count(item =>
                    item.ItemKind is TransformQueueItemKind.Target);
                var snapshots = TransformDatabase.Open(transform.DatabaseFilePath)
                    .LoadTargetExecutionSnapshots(transform, transform.Targets.Select(target => target.Id));
                if (targetQueueItemCount != snapshots.Count) {
                    errors.Add($"{phase}-{pass}:coherence:{targetQueueItemCount}/{snapshots.Count}");
                }
            }
            catch (Exception ex) {
                errors.Add($"{ex.GetType().Name}:{ex.Message}");
            }
        }

        /// <summary>
        /// Forces one engine-owned claim to appear stale in the DB projection.
        /// </summary>
        private static void ExpireQueueLease(string databasePath, string itemId)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var update = connection.CreateCommand();
            update.CommandText = """
                UPDATE queue_items
                SET lease_expires_at = $lease_expires_at,
                    last_heartbeat_at = $last_heartbeat_at
                WHERE item_id = $item_id;
                """;
            update.Parameters.AddWithValue("$lease_expires_at", DateTime.UtcNow.AddMinutes(-5).ToString("O"));
            update.Parameters.AddWithValue("$last_heartbeat_at", DateTime.UtcNow.AddMinutes(-10).ToString("O"));
            update.Parameters.AddWithValue("$item_id", itemId);
            update.ExecuteNonQuery();
        }

        /// <summary>
        /// Appends a stable queue row summary.
        /// </summary>
        private static void AppendQueueRow(StringBuilder results, string label, QueueRow row) =>
            results.AppendLine(
                $"{label}=Run:{(row.IterationId > 0 ? row.IterationId.ToString() : "none")},Status:{row.Status},Attempt:{row.Attempt},Version:{row.RowVersion},ClaimedBy:{row.ClaimedBy ?? "none"}," +
                $"HasToken:{row.HasToken},HasLease:{row.HasLease},HasHeartbeat:{row.HasHeartbeat}");

        /// <summary>
        /// Appends a stable queue response summary.
        /// </summary>
        private static void AppendQueueResponseSummary(
            StringBuilder results,
            string label,
            TransformQueueResponse response)
        {
            var diagnosticCodes = response.Diagnostics is null
                ? string.Empty
                : string.Join(",", response.Diagnostics.Select(diagnostic => diagnostic.Code));
            results.AppendLine(
                $"{label}=Ok:{response.Ok},State:{response.State},Version:{response.StateVersion},Available:{response.Capacity?.Available ?? 0}," +
                $"Pending:{response.Counts?.Pending ?? 0},Claimed:{response.Counts?.Claimed ?? 0},Done:{response.Counts?.Done ?? 0},Blocked:{response.Counts?.Blocked ?? 0}," +
                $"Failed:{response.Counts?.Failed ?? 0},Active:{response.ClaimHealth?.ActiveClaimCount ?? 0},Stale:{response.ClaimHealth?.StaleClaimCount ?? 0}," +
                $"Target:{response.Claim?.TargetId ?? response.TargetId ?? "none"},Claim:{response.Claim?.ItemId ?? "none"},Diagnostics:{diagnosticCodes}");
        }

        /// <summary>
        /// Appends a stable exception summary for queue command rejection cases.
        /// </summary>
        private static void AppendQueueException(StringBuilder results, string label, Action operation)
        {
            try {
                operation();
                results.AppendLine($"{label}=none");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException) {
                results.AppendLine($"{label}={ex.GetType().Name}:{ex.Message}");
            }
        }

        /// <summary>
        /// Appends a stable target snapshot status summary.
        /// </summary>
        private static void AppendTargetStatusSnapshot(
            StringBuilder results,
            string label,
            Transform transform,
            TransformTarget target)
        {
            var snapshot = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(transform, target.Id);
            results.AppendLine(
                $"{label}=Status:{snapshot.TargetStatus.ToBackgroundTaskStatus()},Decision:{snapshot.State.DecisionKind?.ToString() ?? "none"}," +
                $"CompletedAt:{(snapshot.State.CompletedAt is null ? "no" : "yes")}");
        }

        /// <summary>
        /// Creates a stable snapshot fingerprint for batch/single comparison.
        /// </summary>
        private static string FormatSnapshotFingerprint(TargetExecutionSnapshot snapshot) =>
            $"Status:{snapshot.TargetStatus.ToBackgroundTaskStatus()},Decision:{snapshot.State.DecisionKind?.ToString() ?? "none"}," +
            $"Changes:{snapshot.ChangedFiles.Count},Validations:{snapshot.ValidationResults.Count}";

        /// <summary>
        /// Formats indexed current-result parity with the previous LastOrDefault predicate.
        /// </summary>
        private static string FormatCurrentValidationResultIndexParity(
            MarkdownScenarioCase testCase)
        {
            var authored = testCase.DeserializeInput<ValidationIndexScenario>(
                "validation index");
            var index = new TransformCurrentValidationResultIndex(
                authored.SourceRevision,
                results: authored.Results);
            var matches = new List<string>();
            foreach (var query in authored.Queries) {
                var expected = authored.Results.LastOrDefault(result =>
                    result.SourceRevision == authored.SourceRevision
                    && (string.Equals(result.ValidationId, query.ValidationId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(result.ContractCommand, query.Command, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(result.Command, query.Command, StringComparison.OrdinalIgnoreCase)));
                var actual = index.Find(query.ValidationId, query.Command);
                matches.Add(
                    $"{query.ValidationId ?? "<null>"}/{query.Command ?? "<null>"}:{ReferenceEquals(actual, expected)}");
            }
            var serialized = JsonSerializer.Serialize(
                new TransformValidationEvidenceSummary {
                    ValidationId = authored.SummaryValidationId,
                    CurrentResult = authored.Results.Single(result =>
                        result.SourceRevision == authored.SourceRevision
                        && string.Equals(
                            result.ValidationId,
                            authored.SummaryValidationId,
                            StringComparison.OrdinalIgnoreCase))
                },
                Settings.DefaultSerializerOptions);
            var hidesCurrentResult = !serialized.Contains(
                nameof(TransformValidationEvidenceSummary.CurrentResult),
                StringComparison.OrdinalIgnoreCase);
            return $"CurrentValidationIndex={string.Join(",", matches)};SerializedCurrentResultHidden:{hidesCurrentResult}";
        }

        /// <summary>
        /// Authored current-validation index inputs and lookup probes.
        /// </summary>
        private sealed record ValidationIndexScenario
        {
            /// <summary>
            /// Gets the current source revision.
            /// </summary>
            public int SourceRevision { get; init; }
            /// <summary>
            /// Gets the validation selected for serialization coverage.
            /// </summary>
            public string SummaryValidationId { get; init; }
            /// <summary>
            /// Gets authored validation results.
            /// </summary>
            public List<TransformValidationResult> Results { get; init; } = [];
            /// <summary>
            /// Gets authored lookup probes.
            /// </summary>
            public List<ValidationIndexQuery> Queries { get; init; } = [];
        }

        /// <summary>
        /// One authored current-validation lookup probe.
        /// </summary>
        /// <param name="ValidationId">The validation identifier to query.</param>
        /// <param name="Command">The validation command to query.</param>
        private sealed record ValidationIndexQuery(
            string ValidationId,
            string Command);

        /// <summary>
        /// Rebuilds the target-status index from persisted execution snapshots and current queue state.
        /// </summary>
        private static TransformTargetStatusIndex RebuildTargetStatusFromExecutionSnapshots(Transform transform)
        {
            var snapshots = TransformDatabase.Open(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshots(transform, [.. transform.Targets.Select(target => target.Id)]);
            var executionIndex = new TransformTargetStatusIndex {
                Targets = [.. snapshots.Select(snapshot =>
                    TransformTargetStatusEntry.FromExecutionState(snapshot.TargetId, snapshot.State))]
            };
            return TransformTargetStatusIndex.Reconcile(executionIndex, transform.Targets, transform.QueueState);
        }

        /// <summary>
        /// Formats a target-status index without timestamps.
        /// </summary>
        private static string FormatTargetStatusIndex(TransformTargetStatusIndex index) =>
            string.Join(",", (index?.Normalize().Targets ?? [])
                .Select(target =>
                    $"{target.TargetId}:{target.Status}:{target.DecisionKind?.ToString() ?? "none"}:{string.Join("+", target.Tags ?? [])}"));

        /// <summary>
        /// Creates a small workspace fixture with one target.
        /// </summary>
        private string CreateCatalogWorkspace(
            MarkdownScenarioCase testCase,
            string name)
        {
            var workspaceDir = Path.Combine(CreateTempDirectory(), name);
            var catalog = RelocateTargetCatalog(
                testCase.DeserializeInput<TargetCatalog>("target catalog"),
                workspaceDir);
            var targetDir = catalog.Targets.Single().LocalPath;
            Directory.CreateDirectory(targetDir);
            FileUtils.WriteFile(
                Path.Combine(targetDir, testCase.DeserializeInput<string>("source file name")),
                testCase.RequireInput("catalog source").Text + "\n");
            FileUtils.WriteFile(
                Path.Combine(workspaceDir, TargetCatalog.DefaultFileName),
                JsonSerializer.Serialize(catalog, Settings.DefaultSerializerOptions));
            return workspaceDir;
        }

        /// <summary>
        /// Creates settings for a catalog-backed workspace fixture.
        /// </summary>
        private static Settings CreateCatalogSettings(
            MarkdownScenarioCase testCase,
            string workspaceDir,
            string dataRoot) =>
            testCase.DeserializeInput<Settings>("catalog settings") with {
                WorkspaceDirectory = workspaceDir,
                DataRoot = dataRoot,
                TargetCatalogPath = Path.Combine(workspaceDir, TargetCatalog.DefaultFileName)
            };

        /// <summary>
        /// Applies the runtime target revision to authored issue evidence.
        /// </summary>
        private static TransformIssueEvidenceCapture RelocateIssueEvidenceCapture(
            TransformIssueEvidenceCapture capture,
            string targetId,
            int executionRevision) =>
            capture with {
                TargetId = targetId,
                ExecutionRevision = executionRevision,
                Rows = [
                    .. capture.Rows.Select(row => row with { TargetId = targetId })
                ]
            };

        /// <summary>
        /// Normalizes paths in catalog digests.
        /// </summary>
        private static string NormalizeDatabaseCatalogPath(
            string dataRoot,
            string path)
        {
            if (PathUtils.IsUnderDirectory(path, dataRoot)) {
                var relative = PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(dataRoot, path));
                relative = RegexUtils.GuidRegexPattern().Replace(
                    relative,
                    "<transform-id>");
                return "<data-root>/" + relative;
            }
            return PathUtils.NormalizePathToUnixStyle(Path.GetFileName(path));
        }

        /// <summary>
        /// Appends shared Compose storage metadata rows.
        /// </summary>
        private static void AppendStorageMetadata(StringBuilder results, SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT key, value
                FROM storage_metadata
                ORDER BY key COLLATE NOCASE;
                """;
            var rows = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add($"{reader.GetString(0)}={reader.GetString(1)}");
            }
            results.AppendLine($"StorageMetadata={string.Join(",", rows)}");
        }

        /// <summary>
        /// Returns SQLite object names for the requested object type.
        /// </summary>
        private static IReadOnlyList<string> QueryNames(SqliteConnection connection, string type)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT name
                FROM sqlite_master
                WHERE type = $type
                    AND name NOT LIKE 'sqlite_%'
                ORDER BY name COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("$type", type);
            var names = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                names.Add(reader.GetString(0));
            }
            return names;
        }

        /// <summary>
        /// Appends the stable column list for a table.
        /// </summary>
        private static void AppendColumns(StringBuilder results, SqliteConnection connection, string tableName)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({tableName})";
            var columns = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                columns.Add($"{reader.GetString(1)}:{reader.GetString(2)}");
            }
            results.AppendLine($"{tableName}={string.Join(",", columns)}");
        }

        /// <summary>
        /// Appends a stable foreign-key summary for one table.
        /// </summary>
        private static void AppendForeignKeys(StringBuilder results, SqliteConnection connection, string tableName)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA foreign_key_list({tableName})";
            var keys = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                keys.Add($"{reader.GetString(2)}:{reader.GetString(3)}->{reader.GetString(4)}");
            }
            results.AppendLine($"{tableName}.fk={string.Join(",", keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase))}");
        }

        /// <summary>
        /// Appends up to three normalized rows from a read model view.
        /// </summary>
        private static void AppendViewRow(StringBuilder results, SqliteConnection connection, string viewName)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {viewName} ORDER BY 1 LIMIT 3";
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read()) {
                var values = new List<string>();
                for (var index = 0; index < reader.FieldCount; index++) {
                    values.Add($"{reader.GetName(index)}={NormalizeValue(reader.IsDBNull(index) ? null : reader.GetValue(index))}");
                }
                rows.Add(string.Join(";", values));
            }
            results.AppendLine($"{viewName}={string.Join(" | ", rows)}");
        }

        /// <summary>
        /// Appends normalized target-status table rows.
        /// </summary>
        private static void AppendTargetStatusRows(StringBuilder results, SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT target_id, status, decision_kind
                FROM target_status
                ORDER BY target_id COLLATE NOCASE
                LIMIT 3;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read()) {
                rows.Add(
                    $"target_id={reader.GetString(0)};status={reader.GetString(1)};decision_kind={(reader.IsDBNull(2) ? "null" : reader.GetString(2))}");
            }
            results.AppendLine($"target_status={string.Join(" | ", rows)}");
        }

        /// <summary>
        /// Normalizes volatile SQL values before adding them to the digest.
        /// </summary>
        private static string NormalizeValue(object value) =>
            value switch {
                null => "null",
                DateTime => "datetime",
                string text when DateTime.TryParse(text, out _) => "datetime",
                string text when Guid.TryParse(text, out _) => "guid",
                _ => Convert.ToString(value)
            };
    }
}
