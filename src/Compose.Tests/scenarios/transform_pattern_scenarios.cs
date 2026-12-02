////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_pattern_scenarios.cs
//
//  Abstract:
//      Authored scenarios for deterministic changed-edit pattern analysis.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Targets;
using Compose.Transforms;

namespace Compose.Tests
{
    /// <summary>
    /// Executes authored changed-edit pattern scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored changed-edit pattern scenario.
        /// </summary>
        /// <param name="testCase">The authored scenario case.</param>
        /// <returns>The stable scenario result.</returns>
        private Task<string> ExecuteTransformPatternScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase);
            var operation = testCase.RequireString("operation");
            var result = operation?.Trim().ToLowerInvariant() switch {
                "analyze-change" => ExecutePatternChangeAnalysis(testCase),
                "revision-semantics" => ExecutePatternRevisionSemantics(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform pattern operation `{operation}`.")
            };
            return Task.FromResult(result);
        }

        /// <summary>
        /// Runs the production changed-edit analyzer over one authored source transition.
        /// </summary>
        /// <param name="testCase">The authored scenario case.</param>
        /// <returns>The stable instance, occurrence, fact, and shape summary.</returns>
        private string ExecutePatternChangeAnalysis(MarkdownScenarioCase testCase)
        {
            var fixture = CreatePatternChangeFixture(testCase);
            return FormatPatternAnalysis(
                fixture.FileChange,
                fixture.Prepared,
                fixture.IncludeShapes,
                fixture.IncludeSyntaxIdentity);
        }

        /// <summary>
        /// Verifies source-revision reuse, invalidation, and absence of carry-forward.
        /// </summary>
        /// <param name="testCase">The authored scenario case.</param>
        /// <returns>The stable revision summary.</returns>
        private string ExecutePatternRevisionSemantics(MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<PatternChangeInput>("analysis");
            var workspace = MaterializeScenarioFiles(testCase);
            var transform = CreatePatternTransform(input, workspace);
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<List<ChangePattern>>("patterns"));
            var target = transform.GetFirstTarget();
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var patch = testCase.RequireInput("diff change").Text;
            var firstCapture = CreateCurrentDiffCapture(
                testCase,
                target,
                input,
                patch,
                input.FirstCaptureId);
            var firstSnapshot = database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = input.ObservedAt,
                    HadChanges = true,
                    PassSummary = input.FirstPassSummary,
                    CurrentFileEvidenceCapture = firstCapture
                });
            database.MaterializeTargetEditGroups(transform, target);
            var first = CurrentPatternInstances(database, transform, target);
            var unchangedSnapshot = database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = input.ObservedAt.AddSeconds(1),
                    HadChanges = false,
                    PassSummary = input.UnchangedPassSummary
                });
            var reused = CurrentPatternInstances(database, transform, target);
            var emptyCapture = new TransformFileEvidenceCapture {
                CaptureId = input.SecondCaptureId,
                TargetId = target.Id,
                Source = TransformFileEvidence.SourceWorkspaceDiff,
                Status = TransformFileEvidence.StatusCaptured,
                ChangedFileCount = 0,
                CapturedAt = input.ObservedAt.AddSeconds(2),
                Changes = []
            };
            var changedSnapshot = database.RecordTargetPass(
                transform,
                target,
                new TargetPassUpdate {
                    ObservedAt = input.ObservedAt.AddSeconds(2),
                    HadChanges = true,
                    PassSummary = input.SecondPassSummary,
                    CurrentFileEvidenceCapture = emptyCapture
                });
            var invalidated = CurrentPatternInstances(database, transform, target);
            database.MaterializeTargetEditGroups(transform, target);
            var rematerialized = CurrentPatternInstances(database, transform, target);
            var results = new StringBuilder();
            results.AppendLine(
                $"First=SourceRevision:{firstSnapshot.State.SourceRevision},Instances:{first.Count}");
            results.AppendLine(
                $"Unchanged=SourceRevision:{unchangedSnapshot.State.SourceRevision},Instances:{reused.Count},Reused:{SameInstanceIds(first, reused)}");
            results.AppendLine(
                $"Changed=SourceRevision:{changedSnapshot.State.SourceRevision},InstancesBeforeMaterialize:{invalidated.Count}");
            results.Append(
                $"Rematerialized=Instances:{rematerialized.Count},CarryForward:{rematerialized.Count > 0}");
            return results.ToString();
        }

        /// <summary>
        /// Creates one direct analyzer fixture from authored files, patch, and patterns.
        /// </summary>
        /// <param name="testCase">The authored scenario case.</param>
        /// <returns>The prepared analysis fixture.</returns>
        private PatternChangeFixture CreatePatternChangeFixture(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<PatternChangeInput>("analysis");
            var workspace = MaterializeScenarioFiles(testCase);
            var transform = CreatePatternTransform(input, workspace);
            var target = transform.GetFirstTarget();
            var patterns = testCase.DeserializeInput<List<ChangePattern>>("patterns");
            var currentPath = GetScenarioFilePath(testCase, input.Path);
            if (input.RemoveCurrentFile && File.Exists(currentPath)) {
                File.Delete(currentPath);
            }
            var changeType = ParseChangeType(input.ChangeType);
            var currentDiff = new FileChange {
                WorkspacePath = input.Path,
                ChangeKind = changeType,
                RawPatch = testCase.RequireInput("diff change").Text,
                AfterSourceText = changeType is FileChangeKind.Deleted
                    ? string.Empty
                    : File.Exists(currentPath) ? File.ReadAllText(currentPath) : null
            };
            var file = FileChangeAnalyzer
                .Analyze([currentDiff])
                .Single();
            if (input.DuplicateRegions && file.Regions.Count > 0) {
                var duplicate = file.Regions[0] with {
                    Entry = file.Regions[0].Entry with {
                        EditKey = input.DuplicateEditKey
                    }
                };
                file = file with {
                    Regions = [.. file.Regions, duplicate]
                };
            }
            var facts = PrepareEditFacts(file, input.FactTopology);
            var prepared = ChangePatternAnalyzer.Analyze(
                target,
                file,
                patterns,
                facts);
            return new PatternChangeFixture(
                file,
                prepared,
                input.IncludeShapes,
                input.IncludeSyntaxIdentity);
        }

        /// <summary>
        /// Creates an accepted transform rooted at one authored workspace.
        /// </summary>
        /// <param name="input">The authored analysis settings.</param>
        /// <param name="workspace">The materialized workspace.</param>
        /// <returns>The accepted transform.</returns>
        private Transform CreatePatternTransform(
            PatternChangeInput input,
            string workspace)
        {
            var catalog = new TargetCatalog {
                Targets = [
                    new TargetEntry {
                        Id = input.TargetId,
                        LocalPath = workspace
                    }
                ]
            };
            return CreateContractTransform(
                input.Goal,
                CreateTempDirectory(),
                catalog,
                workspaceRoot: workspace);
        }

        /// <summary>
        /// Extracts production atomic facts for every classified edit.
        /// </summary>
        /// <param name="fileChange">The parsed and classified file transition.</param>
        /// <param name="factTopology">Optional authored fact-topology adjustment.</param>
        /// <returns>Prepared facts keyed by stable edit identity.</returns>
        private static IReadOnlyDictionary<string, ExtractedEditFacts>
            PrepareEditFacts(
                ClassifiedFileChange fileChange,
                string factTopology)
        {
            if (fileChange.BeforeSource is null && fileChange.AfterSource is null) {
                return new Dictionary<string, ExtractedEditFacts>(
                    StringComparer.Ordinal);
            }
            var beforeLeaves = fileChange.BeforeSource is null
                ? []
                : CodeSyntaxLeaves.Create(fileChange.BeforeSource);
            var afterLeaves = fileChange.AfterSource is null
                ? []
                : CodeSyntaxLeaves.Create(fileChange.AfterSource);
            var facts = fileChange.Regions.ToDictionary(
                item => item.Entry.EditKey,
                item => ChangeFactExtractor.Extract(
                    item.Entry.EditKey,
                    item.Region,
                    fileChange.BeforeSource,
                    fileChange.AfterSource,
                    beforeLeaves,
                    afterLeaves),
                StringComparer.Ordinal);
            return factTopology?.Trim().ToLowerInvariant() switch {
                "coalesce-replacement-facts" => facts.ToDictionary(
                    item => item.Key,
                    item => CoalesceReplacementFacts(item.Value),
                    StringComparer.Ordinal),
                "split-last-replacement" => facts.ToDictionary(
                    item => item.Key,
                    item => SplitLastReplacementFact(item.Value),
                    StringComparer.Ordinal),
                _ => facts
            };
        }

        /// <summary>
        /// Coalesces replacement facts into one coarse fact spanning both source owners.
        /// </summary>
        private static ExtractedEditFacts CoalesceReplacementFacts(
            ExtractedEditFacts prepared)
        {
            var replacements = prepared.Extracted.Facts
                .Select((fact, index) => (
                    Fact: fact,
                    Durable: prepared.Persisted[index]))
                .Where(item => item.Fact.Before is not null
                    && item.Fact.After is not null)
                .ToList();
            if (replacements.Count < 2) {
                throw new InvalidDataException(
                    "The authored coalesce-replacement-facts topology requires multiple replacement facts.");
            }
            var (Fact, Durable) = replacements[0];
            var before = new CodeChangeSourceSpan(
                replacements.Min(item => item.Fact.Before.StartOffset),
                replacements.Max(item => item.Fact.Before.EndOffset),
                Leaf: null);
            var after = new CodeChangeSourceSpan(
                replacements.Min(item => item.Fact.After.StartOffset),
                replacements.Max(item => item.Fact.After.EndOffset),
                Leaf: null);
            var durable = Durable with {
                FactId = $"{Durable.FactId}-coalesced",
                Ordinal = 0,
                Kind = "replace",
                BeforeRange = MergeFactRanges(
                    replacements.Select(item => item.Durable.BeforeRange)),
                AfterRange = MergeFactRanges(
                    replacements.Select(item => item.Durable.AfterRange)),
                BeforeOwner = null,
                AfterOwner = null
            };
            return new ExtractedEditFacts(
                new CodeEditChangeFacts([
                    Fact with {
                        Kind = CodeChangeFactKind.Replace,
                        Before = before,
                        After = after
                    }
                ]),
                [durable],
                prepared.GroupingSignature);
        }

        /// <summary>
        /// Merges exact fact ranges into one enclosing range.
        /// </summary>
        private static ChangeFactRange MergeFactRanges(
            IEnumerable<ChangeFactRange> ranges)
        {
            var materialized = (ranges ?? [])
                .Where(range => range is not null)
                .ToList();
            if (materialized.Count == 0) return null;
            var start = materialized.MinBy(range => (
                range.StartLine,
                range.StartColumn));
            var end = materialized.MaxBy(range => (
                range.EndLine,
                range.EndColumn));
            return new ChangeFactRange(
                start.StartLine,
                start.StartColumn,
                end.EndLine,
                end.EndColumn);
        }

        /// <summary>
        /// Splits the last replacement fact into disjoint source and target facts.
        /// </summary>
        /// <param name="prepared">The extracted production facts.</param>
        /// <returns>The facts with one authored disjoint residual pair.</returns>
        private static ExtractedEditFacts SplitLastReplacementFact(
            ExtractedEditFacts prepared)
        {
            var extracted = prepared.Extracted.Facts.ToList();
            var persisted = prepared.Persisted.ToList();
            var index = extracted.FindLastIndex(fact =>
                fact.Before is not null && fact.After is not null);
            if (index < 0 || index >= persisted.Count) {
                throw new InvalidDataException(
                    "The authored split-last-replacement topology requires a replacement fact.");
            }
            var atomic = extracted[index];
            var durable = persisted[index];
            extracted[index] = atomic with {
                Kind = CodeChangeFactKind.Delete,
                After = null
            };
            persisted[index] = durable with {
                FactId = $"{durable.FactId}-source",
                Kind = "delete",
                AfterRange = null,
                AfterOwner = null
            };
            extracted.Insert(
                index + 1,
                atomic with {
                    Kind = CodeChangeFactKind.Insert,
                    Before = null
                });
            persisted.Insert(
                index + 1,
                durable with {
                    FactId = $"{durable.FactId}-target",
                    Ordinal = durable.Ordinal + 1,
                    Kind = "insert",
                    BeforeRange = null,
                    BeforeOwner = null
                });
            return new ExtractedEditFacts(
                new CodeEditChangeFacts(extracted),
                persisted,
                prepared.GroupingSignature);
        }

        /// <summary>
        /// Formats exact pattern verdicts and occurrences without normalizing their identities.
        /// </summary>
        /// <param name="fileChange">The parsed and classified file transition.</param>
        /// <param name="prepared">The prepared pattern result.</param>
        /// <param name="includeShapes">Whether to include parser-derived occurrence shapes.</param>
        /// <param name="includeSyntaxIdentity">Whether to include semantic-owner and syntax-path alignment.</param>
        /// <returns>The stable summary.</returns>
        private static string FormatPatternAnalysis(
            ClassifiedFileChange fileChange,
            FilePatternAnalysis prepared,
            bool includeShapes,
            bool includeSyntaxIdentity)
        {
            var results = new StringBuilder();
            results.AppendLine($"File={prepared.FilePath}");
            results.AppendLine($"Regions={fileChange.Regions.Count}");
            results.AppendLine($"Instances={prepared.Instances.Count}");
            results.AppendLine(
                $"OccurrenceReferences={prepared.Instances.Sum(instance => instance.Occurrences.Count)}");
            results.AppendLine($"PhysicalOccurrences={prepared.Occurrences.Count}");
            var pairedTargetDoubleBookings = prepared.Instances
                .SelectMany(instance => instance.Occurrences)
                .Where(occurrence => string.Equals(
                    occurrence.FormRole,
                    ChangePattern.FormRoleTarget,
                    StringComparison.Ordinal))
                .GroupBy(occurrence => occurrence.OccurrenceId, StringComparer.Ordinal)
                .Count(group => group.Count() > 1);
            results.AppendLine($"PairedTargetDoubleBookings={pairedTargetDoubleBookings}");
            results.AppendLine(
                $"Statuses=resolved:{CountStatus(prepared, ChangePatternInstanceStatuses.Resolved)},"
                + $"unresolved:{CountStatus(prepared, ChangePatternInstanceStatuses.Unresolved)},"
                + $"unverified:{CountStatus(prepared, ChangePatternInstanceStatuses.Unverified)}");
            if (includeSyntaxIdentity) {
                foreach (var item in prepared.Occurrences) {
                    var occurrence = item.Occurrence;
                    results.AppendLine(
                        $"PhysicalIdentity={occurrence.FormName}/{occurrence.Side}/"
                        + $"{occurrence.StartLine}:{occurrence.StartColumn};"
                        + $"SemanticOwner={FormatSyntaxIdentity(item.SemanticOwnerKey)};"
                        + $"SyntaxPath={FormatSyntaxIdentity(item.SyntaxPathKey)}");
                }
            }
            foreach (var instance in prepared.Instances) {
                results.AppendLine(
                    $"Instance={instance.PatternId};Status={instance.Status};Reason={instance.Reason};"
                    + $"EditKey={instance.EditKey ?? "none"};Occurrences={instance.Occurrences.Count}");
                foreach (var occurrence in instance.Occurrences) {
                    results.AppendLine(
                        $"  Occurrence={occurrence.FormName}/{occurrence.FormRole}/{occurrence.Side};"
                        + $"Range={occurrence.StartLine}:{occurrence.StartColumn}-"
                        + $"{occurrence.EndLine}:{occurrence.EndColumn};"
                        + $"EditKey={occurrence.EditKey ?? "none"};"
                        + $"FactId={occurrence.SelectedFactId ?? "none"}");
                    if (includeShapes) {
                        AppendOccurrenceShapes(results, prepared, occurrence);
                    }
                    if (includeSyntaxIdentity) {
                        AppendOccurrenceIdentity(results, prepared, occurrence);
                    }
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends real parser-language shapes for one exact occurrence.
        /// </summary>
        /// <param name="results">The output builder.</param>
        /// <param name="prepared">The prepared pattern result.</param>
        /// <param name="occurrence">The exact occurrence.</param>
        private static void AppendOccurrenceShapes(
            StringBuilder results,
            FilePatternAnalysis prepared,
            ChangePatternOccurrence occurrence)
        {
            var subject = prepared.Occurrences
                .Single(item => string.Equals(
                    item.Occurrence.OccurrenceId,
                    occurrence.OccurrenceId,
                    StringComparison.Ordinal))
                .Subject;
            var shapes = CodeShapeExtraction.CreateSet(subject);
            results.AppendLine(
                $"    Shapes={FormatShapeSet(shapes)}");
        }

        /// <summary>
        /// Appends semantic-owner and syntax-path identities for one exact occurrence.
        /// </summary>
        private static void AppendOccurrenceIdentity(
            StringBuilder results,
            FilePatternAnalysis prepared,
            ChangePatternOccurrence occurrence)
        {
            var subject = prepared.Occurrences
                .Single(item => string.Equals(
                    item.Occurrence.OccurrenceId,
                    occurrence.OccurrenceId,
                    StringComparison.Ordinal));
            results.AppendLine(
                $"    SemanticOwner={FormatSyntaxIdentity(subject.SemanticOwnerKey)};"
                + $"SyntaxPath={FormatSyntaxIdentity(subject.SyntaxPathKey)}");
        }

        /// <summary>
        /// Formats one internal syntax key without control-character delimiters.
        /// </summary>
        private static string FormatSyntaxIdentity(string key) =>
            key is null
                ? "none"
                : key
                    .Replace(CodeSyntaxIdentities.PathSeparator, '>')
                    .Replace(CodeSyntaxIdentities.RoleIdentitySeparator, '~')
                    .Replace(CodeSyntaxIdentities.DiscriminatorSeparator, '#');

        /// <summary>
        /// Formats parser language and stable provider-specific shape keys.
        /// </summary>
        private static string FormatShapeSet(CodeShapeSet shapes) =>
            shapes is null
                ? "unavailable"
                : $"Language:{shapes.Language};Items:"
                    + string.Join(
                        ",",
                        shapes.Shapes.Select(shape =>
                            $"{shape.Name}:{shape.Key[..Math.Min(12, shape.Key.Length)]}"));

        /// <summary>
        /// Counts instances with one canonical status.
        /// </summary>
        /// <param name="prepared">The prepared pattern result.</param>
        /// <param name="status">The canonical status.</param>
        /// <returns>The matching instance count.</returns>
        private static int CountStatus(
            FilePatternAnalysis prepared,
            string status) =>
            prepared.Instances.Count(instance =>
                string.Equals(instance.Status, status, StringComparison.Ordinal));

        /// <summary>
        /// Parses an authored file change type.
        /// </summary>
        /// <param name="value">The authored change type.</param>
        /// <returns>The production change type.</returns>
        private static FileChangeKind ParseChangeType(string value) =>
            Enum.Parse<FileChangeKind>(
                value ?? throw new InvalidDataException(
                    "Pattern analysis requires an authored change type."),
                ignoreCase: true);

        /// <summary>
        /// Creates a current-diff capture for revision semantics.
        /// </summary>
        /// <param name="testCase">The authored scenario case.</param>
        /// <param name="target">The target receiving the capture.</param>
        /// <param name="input">The authored analysis settings.</param>
        /// <param name="patch">The authored unified patch.</param>
        /// <param name="captureId">The capture identifier.</param>
        /// <returns>The production current-diff capture.</returns>
        private TransformFileEvidenceCapture CreateCurrentDiffCapture(
            MarkdownScenarioCase testCase,
            TransformTarget target,
            PatternChangeInput input,
            string patch,
            string captureId) =>
            new() {
                CaptureId = captureId,
                TargetId = target.Id,
                Source = TransformFileEvidence.SourceWorkspaceDiff,
                Status = TransformFileEvidence.StatusCaptured,
                ChangedFileCount = 1,
                CapturedAt = input.ObservedAt,
                Changes = [
                    new TransformFileEvidenceChange {
                        Ordinal = 0,
                        Path = GetScenarioFilePath(testCase, input.Path),
                        ChangeType = ParseChangeType(input.ChangeType),
                        Diff = patch
                    }
                ]
            };

        /// <summary>
        /// Loads current source-revision pattern instances for one target.
        /// </summary>
        /// <param name="database">The transform database.</param>
        /// <param name="transform">The transform.</param>
        /// <param name="target">The target.</param>
        /// <returns>The current pattern instances.</returns>
        private static IReadOnlyList<ChangePatternInstance> CurrentPatternInstances(
            TransformDatabase database,
            Transform transform,
            TransformTarget target) =>
            database.LoadCurrentPatternChangeInstances(transform, [target.Id])
                .GetValueOrDefault(target.Id) ?? [];

        /// <summary>
        /// Compares stable instance identities.
        /// </summary>
        /// <param name="left">The first instance set.</param>
        /// <param name="right">The second instance set.</param>
        /// <returns>Whether both ordered identity sets match.</returns>
        private static bool SameInstanceIds(
            IReadOnlyList<ChangePatternInstance> left,
            IReadOnlyList<ChangePatternInstance> right) =>
            (left ?? []).Select(instance => instance.InstanceId)
                .SequenceEqual((right ?? []).Select(instance => instance.InstanceId));

        /// <summary>
        /// Authored changed-edit analysis settings.
        /// </summary>
        private sealed record PatternChangeInput
        {
            /// <summary>
            /// Gets the transform goal.
            /// </summary>
            public string Goal { get; init; }
            /// <summary>
            /// Gets the target identifier.
            /// </summary>
            public string TargetId { get; init; }
            /// <summary>
            /// Gets the changed file path.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets the file change type.
            /// </summary>
            public string ChangeType { get; init; }
            /// <summary>
            /// Gets an optional authored fact topology used to isolate pairing semantics.
            /// </summary>
            public string FactTopology { get; init; }
            /// <summary>
            /// Gets whether to remove the materialized current file.
            /// </summary>
            public bool RemoveCurrentFile { get; init; }
            /// <summary>
            /// Gets whether parser-derived occurrence shapes are reported.
            /// </summary>
            public bool IncludeShapes { get; init; }
            /// <summary>
            /// Gets whether semantic-owner and syntax-path alignment is reported.
            /// </summary>
            public bool IncludeSyntaxIdentity { get; init; }
            /// <summary>
            /// Gets whether the first classified edit is duplicated to test attribution.
            /// </summary>
            public bool DuplicateRegions { get; init; }
            /// <summary>
            /// Gets the authored identity assigned to the duplicate edit.
            /// </summary>
            public string DuplicateEditKey { get; init; }
            /// <summary>
            /// Gets the first capture identifier.
            /// </summary>
            public string FirstCaptureId { get; init; }
            /// <summary>
            /// Gets the second capture identifier.
            /// </summary>
            public string SecondCaptureId { get; init; }
            /// <summary>
            /// Gets the deterministic observation time.
            /// </summary>
            public DateTime ObservedAt { get; init; }
            /// <summary>
            /// Gets the first changed-pass summary.
            /// </summary>
            public string FirstPassSummary { get; init; }
            /// <summary>
            /// Gets the unchanged-pass summary.
            /// </summary>
            public string UnchangedPassSummary { get; init; }
            /// <summary>
            /// Gets the second changed-pass summary.
            /// </summary>
            public string SecondPassSummary { get; init; }
        }

        /// <summary>
        /// Prepared inputs and result for one direct analyzer scenario.
        /// </summary>
        /// <param name="FileChange">The parsed and classified file transition.</param>
        /// <param name="Prepared">The prepared pattern result.</param>
        /// <param name="IncludeShapes">Whether parser-derived shapes are reported.</param>
        /// <param name="IncludeSyntaxIdentity">Whether semantic-owner and syntax-path alignment is reported.</param>
        private sealed record PatternChangeFixture(
            ClassifiedFileChange FileChange,
            FilePatternAnalysis Prepared,
            bool IncludeShapes,
            bool IncludeSyntaxIdentity);
    }
}
