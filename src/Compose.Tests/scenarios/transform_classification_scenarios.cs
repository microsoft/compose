////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_classification_scenarios.cs
//
//  Abstract:
//      Authored transform change-analysis scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform change-analysis scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Stable serialization options for in-process API results.
        /// </summary>
        private static readonly JsonSerializerOptions classificationJsonOptions =
            new(JsonSerializerDefaults.Web) {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Converters = {
                    new JsonStringEnumConverter()
                }
            };

        /// <summary>
        /// Executes one authored change-analysis scenario.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic scenario result.</returns>
        private string ExecuteClassificationScenario(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<ClassificationScenarioDefinition>();
            return ExecuteClassificationDefinition(definition, testCase);
        }

        /// <summary>
        /// Executes one direct in-process change-analysis operation.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic scenario result.</returns>
        private string ExecuteClassificationDefinition(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase) =>
            definition.Operation?.Trim().ToLowerInvariant() switch {
                "analyze-file-regions" =>
                    CreateAnalyzedFileRegionSummary(definition, testCase),
                "classify-diff-regions" =>
                    CreateDirectClassifiedRegionSummary(testCase),
                "classify-diff-vectors" =>
                    CreateDirectClassifiedVectorSummary(definition, testCase),
                "location-drafts" =>
                    CreateLocationDraftSummary(definition, testCase),
                "source-windows" =>
                    CreateSourceWindowSummary(definition, testCase),
                "edit-groups" =>
                    CreateEditGroupSummary(CreateFixtureEditGroups(
                        testCase.InputsOfKind("diff").Select(input => {
                            var patch = ReadPatch(input);
                            return (patch.Path, patch.Text);
                        }))),
                "coherent-source-edit-groups" =>
                    CreateCoherentSourceEditGroupSummary(testCase),
                "dedup-patches" =>
                    SerializeClassificationResult(CreateFixtureEditGroups(
                        testCase.InputsOfKind("diff").Select(input => {
                            var patch = ReadPatch(input);
                            return (patch.Path, patch.Text);
                        }))),
                "stable-edit-keys" =>
                    SerializeClassificationResult(CreateStableEditKeyObservations(testCase)),
                "structured-edit-keys" =>
                    SerializeClassificationResult(CreateStructuredEditKeyObservations(testCase)),
                "normalize-regions" =>
                    CreateNormalizedRegionSummary(testCase),
                "core-region-shapes" =>
                    CreateCoreRegionSummary(definition, testCase),
                "region-budget-fallback" =>
                    CreateRegionBudgetFallbackSummary(definition, testCase),
                "select-exact-regions" =>
                    CreateExactRegionSelectionSummary(definition, testCase),
                "parse-diff-files" =>
                    CreateParsedDiffSummary(testCase),
                "reconstruct-diff-sources" =>
                    CreateReconstructedDiffSummary(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported change-analysis operation `{definition.Operation}`.")
            };

        /// <summary>
        /// Builds coherent edit groups from real parsed source and atomic facts.
        /// </summary>
        private string CreateCoherentSourceEditGroupSummary(
            MarkdownScenarioCase testCase)
        {
            MaterializeScenarioFiles(testCase);
            var edits = new List<EditObservation>();
            foreach (var input in testCase.InputsOfKind("diff")) {
                var patch = ReadPatch(input);
                foreach (var file in FileChangeAnalyzer.Analyze(
                    [
                        new FileChange {
                            WorkspacePath = patch.Path,
                            RawPatch = patch.Text,
                            ChangeKind = FileChangeKind.Modified,
                            AfterSourceText = File.ReadAllText(GetScenarioFilePath(testCase, patch.Path))
                        }
                    ])) {
                    var beforeLeaves = file.BeforeSource is null
                        ? []
                        : CodeSyntaxLeaves.Create(file.BeforeSource);
                    var afterLeaves = file.AfterSource is null
                        ? []
                        : CodeSyntaxLeaves.Create(file.AfterSource);
                    foreach (var region in file.Regions) {
                        var facts = ChangeFactExtractor.Extract(
                            region.Entry.EditKey,
                            region.Region,
                            file.BeforeSource,
                            file.AfterSource,
                            beforeLeaves,
                            afterLeaves);
                        edits.Add(new EditObservation(
                            region.Entry.EditKey,
                            region.Entry.BeforeShape,
                            region.Entry.AfterShape,
                            file.PatchPath,
                            region.Entry.HunkIndex,
                            region.Entry.OldStart,
                            region.Entry.OldCount,
                            region.Entry.NewStart,
                            region.Entry.NewCount) {
                            OldChangedLines = region.Entry.RemovedLineNumbers,
                            NewChangedLines = region.Entry.AddedLineNumbers,
                            Kind = region.Entry.EditKind,
                            ChangeSignature = facts.GroupingSignature
                        });
                    }
                }
            }
            return CreateEditGroupSummary(EditGrouping.Build(edits));
        }

        /// <summary>
        /// Creates retained syntax and final edit-region observations.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic file summary.</returns>
        private string CreateAnalyzedFileRegionSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            MaterializeScenarioFiles(testCase);
            var patch = RequiredPatch(testCase, "change");
            var currentPath = GetScenarioFilePath(testCase, patch.Path);
            if (definition.Utf8Bom) {
                const string marker = "<UTF8-BOM>";
                if (!patch.Text.Contains(marker, StringComparison.Ordinal)) {
                    throw new InvalidDataException(
                        "UTF-8 BOM scenarios require a visible <UTF8-BOM> diff marker.");
                }
                patch = patch with {
                    Text = patch.Text.Replace(
                        marker,
                        "\uFEFF",
                        StringComparison.Ordinal)
                };
                File.WriteAllText(
                    currentPath,
                    File.ReadAllText(currentPath),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
            var changeType = definition.ChangeType
                ?? FileChangeKind.Modified;
            if (changeType is FileChangeKind.Deleted) {
                File.Delete(currentPath);
            }
            var file = FileChangeAnalyzer.Analyze(
                [
                    new FileChange {
                        WorkspacePath = patch.Path,
                        RawPatch = patch.Text,
                        ChangeKind = changeType,
                        AfterSourceText = changeType is FileChangeKind.Deleted ? string.Empty : File.ReadAllText(currentPath)
                    }
                ])
                .Single();
            var output = new StringBuilder();
            output.AppendLine($"File={file.PatchPath}");
            output.AppendLine($"Language={file.AfterSource?.Syntax.Language.Identifier}");
            output.AppendLine($"Fallback={file.BeforeSource?.Syntax.FallbackReason}");
            output.AppendLine($"BeforeRoot={file.BeforeSource?.Syntax.Root.Type}");
            output.AppendLine($"AfterRoot={file.AfterSource?.Syntax.Root.Type}");
            if (definition.ChangeType is not null) {
                output.AppendLine(
                    $"BeforeEnd={file.BeforeSource?.Syntax.Root.End.Row},"
                    + $"{file.BeforeSource?.Syntax.Root.End.Column}");
                output.AppendLine(
                    $"AfterEnd={file.AfterSource?.Syntax.Root.End.Row},"
                    + $"{file.AfterSource?.Syntax.Root.End.Column}");
            }
            output.AppendLine($"Regions={file.Regions.Count}");
            foreach (var region in file.Regions) {
                output.AppendLine((
                    $"{region.Entry.Index}:"
                    + $" -{region.Region.OldStart},{region.Region.OldCount}"
                    + $" +{region.Region.NewStart},{region.Region.NewCount}"
                    + $" {region.Region.RemovedLines.FirstOrDefault()?.Trim()}"
                    + $" => {region.Region.AddedLines.FirstOrDefault()?.Trim()}").TrimEnd());
            }
            if (definition.SelectionIndex > 0) {
                var selected = file.Regions[definition.SelectionIndex - 1];
                output.AppendLine(
                    $"Selected={EditClassifier.SelectUnifiedDiffRegion(
                        patch.Text,
                        selected.Entry.EditKey,
                        selected.Region.HunkIndex,
                        selected.Region.OldStart,
                        selected.Region.OldCount,
                        selected.Region.NewStart,
                        selected.Region.NewCount)?.Replace("\n", "|")}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Classifies reconstructed before and after source directly through the retained diff API.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic classified-region summary.</returns>
        private string CreateDirectClassifiedRegionSummary(
            MarkdownScenarioCase testCase)
        {
            _ = MaterializeScenarioFiles(testCase);
            var patch = RequiredPatch(testCase, "change");
            var parsed = UnifiedDiff.Parse(patch.Text).Single();
            var currentContent = File.ReadAllText(
                GetScenarioFilePath(testCase, patch.Path));
            if (!UnifiedDiff.TryReconstructSources(
                currentContent,
                patch.Text,
                parsed.Hunks,
                currentExists: true,
                out var beforeContent,
                out var afterContent)) {
                throw new InvalidDataException(
                    $"Unable to reconstruct sources for `{patch.Path}`.");
            }
            var beforeSyntax = CodeParsing.ParseFile(
                patch.Path,
                beforeContent);
            var afterSyntax = CodeParsing.ParseFile(
                patch.Path,
                afterContent,
                beforeSyntax.Language) with {
                FallbackReason = beforeSyntax.FallbackReason
            };
            var regions = EditClassifier.ClassifyRegions(
                patch.Path,
                parsed.Hunks,
                before: new CodeShapeSource(beforeSyntax, beforeContent),
                after: new CodeShapeSource(afterSyntax, afterContent));
            var output = new StringBuilder();
            output.AppendLine($"File={patch.Path}");
            output.AppendLine($"Language={afterSyntax.Language.Identifier}");
            output.AppendLine($"Regions={regions.Count}");
            foreach (var region in regions) {
                output.AppendLine(
                    $"{region.Entry.Index}:"
                    + $" -{region.Entry.OldStart},{region.Entry.OldCount}"
                    + $" +{region.Entry.NewStart},{region.Entry.NewCount}"
                    + $" Kind={region.Entry.EditKind}");
                output.AppendLine($"BeforeShape={region.Entry.BeforeShape}");
                output.AppendLine($"AfterShape={region.Entry.AfterShape}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Classifies authored edge-case diff vectors directly without a command report projection.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic classified-vector summary.</returns>
        private static string CreateDirectClassifiedVectorSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var output = new StringBuilder();
            foreach (var input in testCase.InputsOfKind("diff")) {
                if (!string.Equals(input.Language, "diff", StringComparison.OrdinalIgnoreCase)) {
                    throw new InvalidDataException(
                        $"Scenario input `## {input.Name}` must use a `diff` fence.");
                }
                var files = UnifiedDiff.Parse(input.Text);
                var classified = files
                    .Select(file => (
                        File: file,
                        Regions: EditClassifier.ClassifyRegions(
                            file.Path,
                            file.Hunks)))
                    .ToList();
                output.AppendLine(
                    $"Input={input.Name["diff".Length..].Trim()};"
                    + $"Files={classified.Count};"
                    + $"Regions={classified.Sum(file => file.Regions.Count)}");
                foreach (var file in classified) {
                    output.AppendLine(
                        $"File={file.File.Path};Regions={file.Regions.Count}");
                    if (definition.SummaryOnly) {
                        continue;
                    }
                    foreach (var region in file.Regions) {
                        output.AppendLine(
                            $"Entry={region.Entry.Index};"
                            + $"Old={region.Entry.OldStart},{region.Entry.OldCount};"
                            + $"New={region.Entry.NewStart};"
                            + $"Kind={region.Entry.EditKind};"
                            + $"EditShape={region.Entry.EditShapeKey}");
                        output.AppendLine(
                            $"BeforeShapes={FormatClassificationShapes(region.Entry.BeforeShapes)}");
                        output.AppendLine(
                            $"AfterShapes={FormatClassificationShapes(region.Entry.AfterShapes)}");
                    }
                }
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats one complete direct classification shape set.
        /// </summary>
        /// <param name="shapes">The before or after shape set.</param>
        /// <returns>The stable language and ordered shape keys.</returns>
        private static string FormatClassificationShapes(CodeShapeSet shapes) =>
            shapes is null
                ? "none"
                : $"{shapes.Language}[{string.Join(
                    ",",
                    shapes.Shapes.Select(shape => $"{shape.Name}:{shape.Key}"))}]";

        /// <summary>
        /// Resolves authored findings directly into column-focused classification drafts.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic focused-draft summary.</returns>
        private string CreateLocationDraftSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var source = definition.Source
                ?? throw new InvalidDataException(
                    "A location-draft scenario requires source.");
            var workspace = MaterializeScenarioFiles(testCase);
            var findings = CodeFindingImportService.ReadCsv(
                new CodeFindingCsvImport { Id = "location-drafts" },
                GetScenarioFilePath(testCase, source),
                workspace);
            var diagnostics = new List<CodeClassifierDiagnostic>();
            var drafts = CodeClassifierLocationReport.CreateDrafts(
                [
                    new CodeClassifierLocationInput {
                        Source = source,
                        Workspace = workspace,
                        Findings = findings,
                        ContextLines = definition.ContextLines
                    }
                ],
                null,
                diagnostics);
            var output = new StringBuilder();
            output.AppendLine($"Rows={drafts.Count}");
            output.AppendLine($"Diagnostics={diagnostics.Count}");
            foreach (var draft in drafts) {
                var result = draft.Input is null
                    ? null
                    : CodeShapeExtraction.CreateResult(draft.Input);
                output.AppendLine(
                    $"Row={draft.Entry.RowIndex};"
                    + $"Focus={JsonSerializer.Serialize(draft.Input?.Text)};"
                    + $"Language={result?.Shapes?.Language ?? string.Empty};"
                    + $"Shape={result?.Shapes?.Find(CodeShapeNames.Syntactic)?.Key ?? string.Empty}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Resolves authored finding rows into source windows and classifies resolved text directly.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The deterministic window summary.</returns>
        private string CreateSourceWindowSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var source = definition.Source
                ?? throw new InvalidDataException(
                    "A source-window scenario requires source.");
            var workspace = MaterializeScenarioFiles(testCase);
            var findings = CodeFindingImportService.ReadCsv(
                new CodeFindingCsvImport { Id = "source-windows" },
                GetScenarioFilePath(testCase, source),
                workspace);
            var output = new StringBuilder();
            output.AppendLine($"Rows={findings.Count}");
            foreach (var finding in findings) {
                var window = CodeSourceWindowResolver.Resolve(
                    finding.Range,
                    workspace,
                    definition.ContextLines);
                var language = string.Empty;
                var shape = string.Empty;
                if (window.IsResolved) {
                    var result = CodeShapeExtraction.CreateResult(
                        new CodeClassificationInput {
                            Id = $"row-{finding.RowOrdinal}",
                            Text = window.Text,
                            FilePath = finding.Range.FilePath
                        });
                    language = result.Shapes?.Language ?? string.Empty;
                    shape = result.Shapes?.Find(CodeShapeNames.Syntactic)?.Key
                        ?? string.Empty;
                }
                output.AppendLine(
                    $"Row={finding.RowOrdinal};"
                    + $"File={finding.Range.FilePath};"
                    + $"Requested={FormatRange(finding.Range)};"
                    + $"Window={window.WindowStartLine ?? 0}-{window.WindowEndLine ?? 0};"
                    + $"Status={window.Status};"
                    + $"Diagnostic={window.DiagnosticCode ?? "none"};"
                    + $"Language={language};"
                    + $"Shape={shape}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats one authored location range.
        /// </summary>
        /// <param name="range">The imported source range.</param>
        /// <returns>The stable line and column range.</returns>
        private static string FormatRange(CodeLocationRange range) =>
            $"{range.StartLine ?? 0}:{range.StartColumn ?? 0}"
            + $"-{range.EndLine ?? range.StartLine ?? 0}:{range.EndColumn ?? 0}";

        /// <summary>
        /// Formats direct edit-group correlation results.
        /// </summary>
        /// <param name="groups">The production edit groups.</param>
        /// <returns>The compact deterministic summary.</returns>
        private static string CreateEditGroupSummary(
            IReadOnlyList<EditGroup> groups)
        {
            var output = new StringBuilder();
            output.AppendLine($"Groups={groups.Count}");
            foreach (var group in groups) {
                output.AppendLine(
                    $"Group={group.Id};Shape={group.ShapeName};"
                    + $"Edits={group.Edits.Count};"
                    + $"Files={string.Join(
                        ",",
                        group.Edits.Select(edit => $"{edit.FilePath}@{edit.Line}"))}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Creates edit identity stability observations.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The stable-key observations.</returns>
        private static object CreateStableEditKeyObservations(
            MarkdownScenarioCase testCase)
        {
            var singleton = RequiredPatch(testCase, "singleton");
            var shifted = RequiredPatch(testCase, "shifted");
            var duplicate = RequiredPatch(testCase, "duplicate");
            var singletonKey = ClassificationEditKeys(
                singleton.Path,
                singleton.Text)[0];
            var duplicateKeys = ClassificationEditKeys(
                duplicate.Path,
                duplicate.Text);
            return new {
                ShiftedIdentityStable =
                    ClassificationEditKeys(
                        shifted.Path,
                        shifted.Text)[0] == singletonKey,
                DuplicateInvalidatesSingleton = !duplicateKeys.Contains(singletonKey),
                DuplicateIdentityCount = duplicateKeys.Distinct().Count(),
                DuplicateIdentitiesAmbiguous = duplicateKeys.All(key =>
                    key.StartsWith(
                        EditClassifier.AmbiguousEditKeyPrefix,
                        StringComparison.Ordinal))
            };
        }

        /// <summary>
        /// Creates structured edit identity observations.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The structured-key observations.</returns>
        private static object CreateStructuredEditKeyObservations(
            MarkdownScenarioCase testCase)
        {
            var duplicate = RequiredPatch(testCase, "duplicate");
            var blankInsertionDefinition = RequiredPatch(testCase, "blank-insertion");
            var blankReplacementDefinition = RequiredPatch(testCase, "blank-replacement");
            var context = RequiredPatch(testCase, "context");
            var duplicateKeys = ClassificationEditKeys(
                duplicate.Path,
                duplicate.Text);
            var repeatedKeys = ClassificationEditKeys(
                duplicate.Path,
                duplicate.Text);
            var blankInsertion = ClassificationEditKeys(
                blankInsertionDefinition.Path,
                blankInsertionDefinition.Text)[0];
            var blankReplacement = ClassificationEditKeys(
                blankReplacementDefinition.Path,
                blankReplacementDefinition.Text)[0];
            var contextKeys = ClassificationEditKeys(
                context.Path,
                context.Text);
            return new {
                IdenticalDuplicateIdentities = duplicateKeys.Distinct().Count(),
                IdenticalDuplicateIdentitiesStable =
                    duplicateKeys.SequenceEqual(repeatedKeys),
                BlankLineSequenceIdentities =
                    new[] { blankInsertion, blankReplacement }.Distinct().Count(),
                ContextPlacementIdentities = contextKeys.Distinct().Count()
            };
        }

        /// <summary>
        /// Creates equivalent regionization presentation observations.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The normalized region summary.</returns>
        private static string CreateNormalizedRegionSummary(
            MarkdownScenarioCase testCase)
        {
            var contextPatch = RequiredPatch(testCase, "context").Text;
            var zeroContextPatch = RequiredPatch(testCase, "zero-context").Text;
            var synthesizedPatch = RequiredPatch(testCase, "synthesized").Text;
            var expected = ClassificationRegionShapes(contextPatch);
            return string.Join("\n", [
                $"Context={string.Join("|", expected)}",
                $"ZeroContextMatches={expected.SequenceEqual(
                    ClassificationRegionShapes(zeroContextPatch))}",
                $"SynthesizedMatches={expected.SequenceEqual(
                    ClassificationRegionShapes(synthesizedPatch))}"
            ]);
        }

        /// <summary>
        /// Creates core insertion, deletion, and whitespace region observations.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The core region summary.</returns>
        private static string CreateCoreRegionSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var insertion = RequiredPatch(testCase, "insertion").Text;
            var deletion = RequiredPatch(testCase, "deletion").Text;
            var contextualInsertion = RequiredPatch(testCase, "contextual-insertion").Text;
            var contextualDeletion = RequiredPatch(testCase, "contextual-deletion").Text;
            var synthesizedInsertion = RequiredPatch(testCase, "synthesized-insertion").Text;
            var repeated = RequiredPatch(testCase, "repeated").Text;
            var blank = RequiredPatch(testCase, "blank").Text;
            var trailingWhitespace =
                RequiredPatch(testCase, "trailing-whitespace").Text
                + new string(' ', definition.TrailingWhitespaceSpaces);
            var repeatedShapes = ClassificationRegionShapes(repeated);
            var insertionRegion = ClassificationRegions(contextualInsertion).Single();
            var deletionRegion = ClassificationRegions(contextualDeletion).Single();
            var trailingWhitespaceLine = trailingWhitespace.Split('\n')[^1];
            return string.Join("\n", [
                $"Insertion={string.Join("|", ClassificationRegionShapes(insertion))}",
                $"Deletion={string.Join("|", ClassificationRegionShapes(deletion))}",
                $"ContextualInsertion={string.Join("|", ClassificationRegionShapes(contextualInsertion))}",
                $"ContextualDeletion={string.Join("|", ClassificationRegionShapes(contextualDeletion))}",
                $"RegionInsertion={EditRegions.CreateUnifiedDiff(insertionRegion).Split('\n')[0]}",
                $"RegionDeletion={EditRegions.CreateUnifiedDiff(deletionRegion).Split('\n')[0]}",
                $"SynthesizedInsertion={string.Join("|", ClassificationRegionShapes(synthesizedInsertion))}",
                $"Repeated={string.Join("|", repeatedShapes)}",
                $"RepeatedDeterministic={repeatedShapes.SequenceEqual(ClassificationRegionShapes(repeated))}",
                $"Blank={string.Join("|", ClassificationRegionShapes(blank))}",
                $"TrailingWhitespacePreserved={EditRegions.CreateUnifiedDiff(ClassificationRegions(trailingWhitespace).Single()).EndsWith(trailingWhitespaceLine, StringComparison.Ordinal)}",
                $"CrLfNormalized={ClassificationRegionShapes(blank).SequenceEqual(ClassificationRegionShapes(blank.Replace("\n", "\r\n", StringComparison.Ordinal)))}"
            ]);
        }

        /// <summary>
        /// Creates region budget fallback observations.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The budget fallback summary.</returns>
        private static string CreateRegionBudgetFallbackSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var patch = RequiredPatch(testCase, "input").Text;
            var hunk = UnifiedDiff.Parse(patch).Single().Hunks.Single();
            var refined = EditRegions.Create(hunk);
            var retained = EditRegions.Create(
                hunk,
                workBudget: definition.WorkBudget);
            return string.Join("\n", [
                $"Refined={string.Join("|", refined.Select(ClassificationRegionShape))}",
                $"Retained={string.Join("|", retained.Select(ClassificationRegionShape))}",
                $"RemovedCoverage={retained.SelectMany(region => region.RemovedLineNumbers).SequenceEqual(hunk.RemovedLineNumbers)}",
                $"AddedCoverage={retained.SelectMany(region => region.AddedLineNumbers).SequenceEqual(hunk.AddedLineNumbers)}"
            ]);
        }

        /// <summary>
        /// Creates direct exact-region rendering observations.
        /// </summary>
        /// <param name="definition">The authored operation metadata.</param>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The exact region summary.</returns>
        private static string CreateExactRegionSelectionSummary(
            ClassificationScenarioDefinition definition,
            MarkdownScenarioCase testCase)
        {
            var patch = RequiredPatch(testCase, "input").Text;
            var blankPatch = patch.Replace(
                definition.BlankContextLine
                    ?? throw new InvalidDataException(
                        "Exact-region scenarios require blankContextLine."),
                " ",
                StringComparison.Ordinal);
            var synthesizedPatch = RequiredPatch(testCase, "synthesized").Text;
            var regions = ClassificationRegions(patch);
            var blankRegions = ClassificationRegions(blankPatch);
            var synthesizedRegions = ClassificationRegions(synthesizedPatch);
            static string Header(string diff) => diff?.Split('\n', 2)[0] ?? "none";
            return string.Join("\n", [
                $"Shifted={Header(RenderRegion(patch, regions[1]))}",
                $"Context={RenderRegion(patch, regions[1], definition.ContextLines)?.Replace("\n", "|")}",
                $"BlankBoundary={RenderRegion(blankPatch, blankRegions[1], definition.ContextLines)?.Replace("\n", "|")}",
                $"SynthesizedContext={RenderRegion(synthesizedPatch, synthesizedRegions[0], definition.ContextLines)?.Replace("\n", "|")}",
                $"Deletion={Header(RenderRegion(patch, regions[3]))}"
            ]);
        }

        /// <summary>
        /// Creates direct parsed-file and final-region observations.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <returns>The parsed diff summary.</returns>
        private static string CreateParsedDiffSummary(
            MarkdownScenarioCase testCase)
        {
            var patch = RequiredPatch(testCase, "input");
            var output = new StringBuilder();
            foreach (var file in UnifiedDiff.Parse(patch.Text)) {
                output.AppendLine(
                    $"File={file.Path};Hunks={file.Hunks.Count};"
                    + $"Regions={file.Hunks.Sum(hunk => EditRegions.Create(hunk).Count)}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Reconstructs exact source text from authored diffs without filesystem or syntax-parser work.
        /// </summary>
        private static string CreateReconstructedDiffSummary(MarkdownScenarioCase testCase)
        {
            var output = new StringBuilder();
            foreach (var input in testCase.InputsOfKind("diff")) {
                var id = input.Name["diff".Length..].Trim();
                var patch = ReadPatch(input with { Text = DecodeScenarioLineEndings(input.Text) });
                var current = DecodeScenarioLineEndings(testCase.RequireInput($"source {id}").Text);
                var file = UnifiedDiff.Parse(patch.Text).Single();
                var reconstructed = UnifiedDiff.TryReconstructSources(
                    current,
                    patch.Text,
                    file.Hunks,
                    currentExists: true,
                    out var before,
                    out var after);
                output.AppendLine($"Input={id};Reconstructed={reconstructed}");
                output.AppendLine($"Before={JsonSerializer.Serialize(before)}");
                output.AppendLine($"After={JsonSerializer.Serialize(after)}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Renders one exact region from its parent hunk.
        /// </summary>
        /// <param name="patch">The canonical unified diff.</param>
        /// <param name="region">The final region.</param>
        /// <param name="contextLines">The surrounding context budget.</param>
        /// <returns>The projected unified diff.</returns>
        private static string RenderRegion(
            string patch,
            EditRegion region,
            int contextLines = 0)
        {
            var file = UnifiedDiff.Parse(patch).Single();
            var hunk = file.Hunks.Single(item => item.Index == region.HunkIndex);
            return EditRegions.CreateUnifiedDiff(
                region,
                hunk,
                EditRegions.Create(hunk),
                contextLines);
        }

        /// <summary>
        /// Gets one required authored patch.
        /// </summary>
        /// <param name="testCase">The authored scenario.</param>
        /// <param name="id">The named diff input identifier.</param>
        /// <returns>The parsed patch input.</returns>
        private static ClassificationPatchInput RequiredPatch(
            MarkdownScenarioCase testCase,
            string id) =>
            ReadPatch(testCase.RequireInput($"diff {id}"));

        /// <summary>
        /// Parses one naturally fenced unified diff.
        /// </summary>
        /// <param name="input">The authored diff input.</param>
        /// <returns>The parsed patch input.</returns>
        private static ClassificationPatchInput ReadPatch(
            MarkdownScenarioInput input)
        {
            if (!string.Equals(input.Language, "diff", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException(
                    $"Scenario input `## {input.Name}` must use a `diff` fence.");
            }
            var files = UnifiedDiff.Parse(input.Text);
            if (files.Count == 0 || files.Any(file => string.IsNullOrWhiteSpace(file.Path))) {
                throw new InvalidDataException(
                    $"Scenario input `## {input.Name}` must contain file diffs.");
            }
            return new ClassificationPatchInput(
                files[0].Path,
                input.Text);
        }

        /// <summary>
        /// Returns stable edit keys in source order.
        /// </summary>
        /// <param name="file">The canonical file path.</param>
        /// <param name="patch">The canonical patch.</param>
        /// <returns>The stable keys.</returns>
        private static IReadOnlyList<string> ClassificationEditKeys(
            string file,
            string patch) =>
            [.. AnalyzePatch(file, patch)
                .SelectMany(analysis => analysis.Regions)
                .OrderBy(region => region.Entry.NewStart)
                .ThenBy(region => region.Entry.EditKey, StringComparer.Ordinal)
                .Select(region => region.Entry.EditKey)];

        /// <summary>
        /// Builds edit groups from authored patches through runtime analysis and correlation.
        /// </summary>
        /// <param name="patches">The authored patches.</param>
        /// <returns>The canonical edit groups.</returns>
        private static IReadOnlyList<EditGroup> CreateFixtureEditGroups(
            IEnumerable<(string Path, string Patch)> patches)
        {
            var edits = new List<EditObservation>();
            foreach (var patch in patches ?? []) {
                foreach (var file in AnalyzePatch(patch.Path, patch.Patch)) {
                    edits.AddRange(file.Regions.Select(region => new EditObservation(
                        region.Entry.EditKey,
                        region.Entry.BeforeShape,
                        region.Entry.AfterShape,
                        file.PatchPath,
                        region.Entry.HunkIndex,
                        region.Entry.OldStart,
                        region.Entry.OldCount,
                        region.Entry.NewStart,
                        region.Entry.NewCount) {
                        OldChangedLines = region.Entry.RemovedLineNumbers,
                        NewChangedLines = region.Entry.AddedLineNumbers,
                        Kind = region.Entry.EditKind
                    }));
                }
            }
            return EditGrouping.Build(edits);
        }

        /// <summary>
        /// Analyzes one authored patch without a retained workspace source.
        /// </summary>
        /// <param name="filePath">The canonical current file path.</param>
        /// <param name="patch">The canonical patch.</param>
        /// <returns>The runtime file analyses.</returns>
        private static IReadOnlyList<ClassifiedFileChange> AnalyzePatch(
            string filePath,
            string patch) =>
            [.. FileChangeAnalyzer.Analyze(
                [
                    new FileChange {
                        WorkspacePath = filePath,
                        RawPatch = patch,
                        ChangeKind = FileChangeKind.Modified
                    }
                ])];

        /// <summary>
        /// Returns compact region shapes.
        /// </summary>
        /// <param name="patch">The canonical patch.</param>
        /// <returns>The ordered region shapes.</returns>
        private static IReadOnlyList<string> ClassificationRegionShapes(
            string patch) =>
            [.. ClassificationRegions(patch).Select(ClassificationRegionShape)];

        /// <summary>
        /// Returns final edit regions.
        /// </summary>
        /// <param name="patch">The canonical patch.</param>
        /// <returns>The ordered final regions.</returns>
        private static IReadOnlyList<EditRegion> ClassificationRegions(
            string patch) =>
            [.. UnifiedDiff.Parse(patch)
                .SelectMany(file => file.Hunks)
                .SelectMany(hunk => EditRegions.Create(hunk))];

        /// <summary>
        /// Formats one compact region shape.
        /// </summary>
        /// <param name="region">The final region.</param>
        /// <returns>The stable region shape.</returns>
        private static string ClassificationRegionShape(
            EditRegion region) =>
            $"{region.OldStart},{region.OldCount}>{region.NewStart},{region.NewCount}:"
            + $"{string.Join("/", region.RemovedLines)}>{string.Join("/", region.AddedLines)}";

        /// <summary>
        /// Serializes one stable in-process API result.
        /// </summary>
        /// <param name="result">The result to serialize.</param>
        /// <returns>The deterministic JSON.</returns>
        private static string SerializeClassificationResult(object result) =>
            JsonSerializer.Serialize(
                result,
                classificationJsonOptions).TrimEnd();

        /// <summary>
        /// Authored change-analysis scenario definition.
        /// </summary>
        private sealed record ClassificationScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets an optional authored source name.
            /// </summary>
            public string Source { get; init; }
            /// <summary>
            /// Gets an optional regionization work budget.
            /// </summary>
            public int? WorkBudget { get; init; }
            /// <summary>
            /// Gets trailing spaces appended to the final authored diff line.
            /// </summary>
            public int TrailingWhitespaceSpaces { get; init; }
            /// <summary>
            /// Gets source context lines.
            /// </summary>
            public int ContextLines { get; init; }
            /// <summary>
            /// Gets the one-based final region to render.
            /// </summary>
            public int SelectionIndex { get; init; }
            /// <summary>
            /// Gets whether a multi-input vector observes only input and file cardinality.
            /// </summary>
            public bool SummaryOnly { get; init; }
            /// <summary>
            /// Gets whether the current file and authored diff carry a UTF-8 byte-order mark.
            /// </summary>
            public bool Utf8Bom { get; init; }
            /// <summary>
            /// Gets the changed-file type used by retained syntax analysis.
            /// </summary>
            [JsonConverter(typeof(JsonStringEnumConverter))]
            public FileChangeKind? ChangeType { get; init; }
            /// <summary>
            /// Gets the context line replaced by a blank diff context line.
            /// </summary>
            public string BlankContextLine { get; init; }
        }

        /// <summary>
        /// One parsed authored patch.
        /// </summary>
        /// <param name="Path">The first canonical file path.</param>
        /// <param name="Text">The authored unified diff.</param>
        private sealed record ClassificationPatchInput(
            string Path,
            string Text);
    }
}
