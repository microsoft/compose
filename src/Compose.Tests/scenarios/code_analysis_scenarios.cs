////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_analysis_scenarios.cs
//
//  Abstract:
//      Tests scenarios for syntax and shape analysis.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.CodeAnalysis;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored code analysis action test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored code analysis scenario.
        /// </summary>
        private static string ExecuteCodeAnalysisScenario(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<CodeAnalysisScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "parse-file-asts" => ExecuteParseFileAsts(testCase, definition),
                "syntax-ranges" => ExecuteSyntaxRangeQueries(
                    testCase,
                    definition),
                "shape-sets" => ExecuteCodeShapeSets(
                    testCase,
                    definition),
                "exact-shape-set" => ExecuteExactCodeShapeSet(
                    testCase,
                    definition),
                _ => throw new InvalidDataException(
                    $"Unsupported code analysis operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Parses authored source into syntax trees for Compose structural analysis.
        /// </summary>
        private static string ExecuteParseFileAsts(
            MarkdownScenarioCase testCase,
            CodeAnalysisScenarioDefinition definition)
        {
            var results = testCase.InputsOfKind("source")
                .Select(input => {
                    var path = input.Name["source ".Length..];
                    var parsed = CodeParsing.ParseFile(
                        path,
                        input.Text);
                    return $"{path}: language={parsed.Language.Identifier}"
                        + $" root={parsed.Root.Type}"
                        + $" category={parsed.Root.Category}"
                        + $" range={parsed.Root.Start}..{parsed.Root.End}"
                        + (parsed.FallbackReason is CodeParsingFallbackReason.None
                            ? string.Empty
                            : $" fallback={parsed.FallbackReason}");
                })
                .ToList();
            var unavailableLanguage = new CodeParserLanguage(
                definition.UnavailableLanguage.Name,
                definition.UnavailableLanguage.Identifier,
                definition.UnavailableLanguage.Extensions,
                LibraryPath: Path.Combine(
                    Path.GetTempPath(),
                    definition.UnavailableLanguage.Assembly),
                Aliases: definition.UnavailableLanguage.Aliases,
                FunctionName: "tree_sitter_unavailable",
                IsCustomGrammar: true);
            var unavailable = CodeParsing.ParseFile(
                definition.UnavailableLanguage.File,
                definition.UnavailableLanguage.Content,
                unavailableLanguage);
            results.Add($"{definition.UnavailableLanguage.File}: language={unavailable.Language.Identifier}"
                + $" fallback={unavailable.FallbackReason}");
            return string.Join('\n', results);
        }

        /// <summary>
        /// Exercises generic AST range selection, containment, leaf overlap, and node-set intersection.
        /// </summary>
        private static string ExecuteSyntaxRangeQueries(
            MarkdownScenarioCase testCase,
            CodeAnalysisScenarioDefinition definition)
        {
            var query = definition.RangeQuery
                ?? throw new InvalidDataException(
                    $"Scenario `{testCase.Title}` requires `rangeQuery` metadata.");
            var input = testCase.RequireInput($"source {query.Source}");
            var syntax = CodeParsing.ParseFile(
                query.Path ?? query.Source,
                input.Text);
            var source = new CodeShapeSource(syntax, input.Text);
            var selectedRange = CreateSyntaxRange(
                source,
                query.SelectedLine,
                query.SelectedText);
            var disjointRange = CreateSyntaxRange(
                source,
                query.DisjointLine,
                query.DisjointText);
            if (!source.TryGetLineOffsets(
                    query.SelectedLine,
                    out var selectedLineStart,
                    out var selectedLineEnd)) {
                throw new InvalidDataException(
                    $"Selected line `{query.SelectedLine}` is outside `{query.Source}`.");
            }
            var whitespaceOffset = selectedLineStart
                + query.WhitespaceColumn - 1;
            if (whitespaceOffset < selectedLineStart
                || whitespaceOffset >= selectedLineEnd
                || !char.IsWhiteSpace(source.Content[whitespaceOffset])) {
                throw new InvalidDataException(
                    $"Column `{query.WhitespaceColumn}` must select whitespace on line `{query.SelectedLine}`.");
            }
            var whitespaceRange = new CodeSourceSpan(
                source.GetSourcePosition(
                    query.SelectedLine,
                    whitespaceOffset),
                source.GetSourcePosition(
                    query.SelectedLine,
                    whitespaceOffset + 1));
            var lineNodes = CodeSyntaxRanges.SelectMaximalContainedNodes(
                syntax.Root,
                query.SelectedLine,
                query.SelectedLine);
            var selectedNodes = CodeSyntaxRanges.SelectMaximalContainedNodes(
                syntax.Root,
                selectedRange);
            var disjointNodes = CodeSyntaxRanges.SelectMaximalContainedNodes(
                syntax.Root,
                disjointRange);
            var containingRows = CodeSyntaxRanges.FindSmallestContainingNode(
                syntax.Root,
                query.SelectedLine,
                query.DisjointLine);
            var containingRange = CodeSyntaxRanges.FindSmallestContainingNode(
                syntax.Root,
                selectedRange);
            var cloneSyntax = CodeParsing.ParseFile(
                query.Path ?? query.Source,
                input.Text);
            var cloneSource = new CodeShapeSource(
                cloneSyntax,
                input.Text);
            var cloneNodes = CodeSyntaxRanges.SelectMaximalContainedNodes(
                cloneSyntax.Root,
                CreateSyntaxRange(
                    cloneSource,
                    query.SelectedLine,
                    query.SelectedText));
            return string.Join('\n', [
                $"Language={syntax.Language.Identifier}",
                $"LineNodes={DescribeSyntaxNodes(lineNodes)}",
                $"SelectedNodes={DescribeSyntaxNodes(selectedNodes)}",
                $"ContainingRows={DescribeSyntaxNode(containingRows)}",
                $"ContainingRange={DescribeSyntaxNode(containingRange)}",
                $"SelectedLeafOverlap={CodeSyntaxRanges.HasNonEmptyLeafOverlap(syntax.Root, selectedRange)}",
                $"WhitespaceLeafOverlap={CodeSyntaxRanges.HasNonEmptyLeafOverlap(syntax.Root, whitespaceRange)}",
                $"LineSelectionOverlapsSelected={CodeSyntaxRanges.HaveOverlappingNodes(lineNodes, selectedNodes)}",
                $"SelectedOverlapsDisjoint={CodeSyntaxRanges.HaveOverlappingNodes(selectedNodes, disjointNodes)}",
                $"SelectedOverlapsClone={CodeSyntaxRanges.HaveOverlappingNodes(selectedNodes, cloneNodes)}"
            ]);
        }

        /// <summary>
        /// Creates AST shape sets for authored code subjects.
        /// </summary>
        private static string ExecuteCodeShapeSets(
            MarkdownScenarioCase testCase,
            CodeAnalysisScenarioDefinition definition)
        {
            var sets = new List<(string Id, CodeShapeSet Set)>();
            foreach (var subject in definition.Subjects ?? []) {
                var input = testCase.RequireInput(
                    $"source {subject.Source}");
                var syntax = CodeParsing.ParseFile(
                    subject.Path ?? subject.Source,
                    input.Text);
                sets.Add((
                    subject.Id,
                    CodeShapeExtraction.CreateSet(
                        new CodeShapeSubject(
                            new CodeShapeSource(
                                syntax,
                                input.Text),
                            subject.StartLine,
                            subject.EndLine))));
            }
            var output = new List<string>();
            foreach (var (id, set) in sets) {
                output.Add($"# {id} ({set.Language})");
                output.AddRange(set.Shapes.Select(shape =>
                    $"{shape.Name}: {shape.Key} {shape.Representation}"));
            }
            output.Add("# Matches");
            foreach (var name in sets
                .SelectMany(item => item.Set.Shapes)
                .Select(shape => shape.Name)
                .Distinct(StringComparer.Ordinal)) {
                var shapes = sets
                    .Select(item => item.Set.Find(name)?.Key)
                    .ToList();
                output.Add(
                    $"{name}: available={shapes.Count(key => key is not null)}/{sets.Count}"
                    + $" equal={shapes.All(key => key is not null)
                        && shapes.Distinct(StringComparer.Ordinal).Count() == 1}");
            }
            return string.Join('\n', output);
        }

        /// <summary>
        /// Creates one exact AST shape set and reports its UTF-16-to-UTF-8 coordinate projection.
        /// </summary>
        private static string ExecuteExactCodeShapeSet(
            MarkdownScenarioCase testCase,
            CodeAnalysisScenarioDefinition definition)
        {
            var authored = definition.Subjects.SingleOrDefault()
                ?? throw new InvalidDataException(
                    $"Scenario `{testCase.Title}` requires one subject.");
            var input = testCase.RequireInput(
                $"source {authored.Source}");
            var syntax = CodeParsing.ParseFile(
                authored.Path ?? authored.Source,
                input.Text);
            var source = new CodeShapeSource(
                syntax,
                input.Text);
            if (!CodeShapeSubject.TryCreateExact(
                    source,
                    authored.StartLine,
                    authored.StartColumn,
                    authored.EndLine,
                    authored.EndColumn,
                    out var subject)) {
                throw new InvalidDataException(
                    $"Subject `{authored.Id}` does not define a valid exact source range.");
            }
            var syntaxRange = subject.SyntaxRange
                ?? throw new InvalidDataException(
                    $"Subject `{authored.Id}` did not retain an AST source range.");
            var roundTripStart = source.GetCharacterOffset(
                syntaxRange.Start);
            var roundTripEnd = source.GetCharacterOffset(
                syntaxRange.End);
            var nodes = CodeSyntaxShapeProvider.SelectNodes(subject);
            var shapes = CodeShapeExtraction.CreateSet(subject);
            var invalidColumnAccepted = CodeShapeSubject.TryCreateExact(
                source,
                authored.StartLine,
                0,
                authored.EndLine,
                authored.EndColumn,
                out _);
            if (!source.TryGetLineOffsets(
                    authored.StartLine,
                    out var lineStart,
                    out var lineEnd)) {
                throw new InvalidDataException(
                    $"Subject line `{authored.StartLine}` is outside `{authored.Source}`.");
            }
            var lineLeaves = CodeSyntaxLeaves.Create(source)
                .Where(leaf =>
                    leaf.StartOffset >= lineStart
                    && leaf.EndOffset <= lineEnd
                    && leaf.Kind is not CodeSyntaxLeafKind.Other)
                .ToList();
            return string.Join('\n', [
                $"Text={subject.Text}",
                $"Offsets={subject.StartOffset}..{subject.EndOffset}",
                $"SyntaxRange={syntaxRange.Start.Row}:{syntaxRange.Start.Column}..{syntaxRange.End.Row}:{syntaxRange.End.Column}",
                $"RoundTripOffsets={roundTripStart}..{roundTripEnd}",
                $"InvalidColumnAccepted={invalidColumnAccepted}",
                $"LineLeaves={string.Join(";", lineLeaves.Select(DescribeSyntaxLeaf))}",
                $"Nodes={DescribeSyntaxNodes(nodes)}",
                .. shapes.Shapes.Select(shape =>
                    $"{shape.Name}: {shape.Key} {shape.Representation}")
            ]);
        }

        /// <summary>
        /// Creates an exact AST source slice for one authored line fragment.
        /// </summary>
        private static CodeSourceSpan CreateSyntaxRange(
            CodeShapeSource source,
            int line,
            string text)
        {
            if (!source.TryGetLineOffsets(
                    line,
                    out var lineStart,
                    out var lineEnd)) {
                throw new InvalidDataException(
                    $"Line `{line}` is outside the parsed source.");
            }
            var relativeOffset = source.Content.AsSpan(
                    lineStart,
                    lineEnd - lineStart)
                .IndexOf(
                    text.AsSpan(),
                    StringComparison.Ordinal);
            if (relativeOffset < 0) {
                throw new InvalidDataException(
                    $"Text `{text}` was not found on line `{line}`.");
            }
            var startOffset = lineStart + relativeOffset;
            return new CodeSourceSpan(
                source.GetSourcePosition(line, startOffset),
                source.GetSourcePosition(
                    line,
                    startOffset + text.Length));
        }

        /// <summary>
        /// Formats an ordered syntax-node selection.
        /// </summary>
        private static string DescribeSyntaxNodes(
            IReadOnlyList<CodeSyntaxNode> nodes) =>
            string.Join(",", (nodes ?? [])
                .Select(DescribeSyntaxNode));

        /// <summary>
        /// Formats one syntax node and its inclusive row range.
        /// </summary>
        private static string DescribeSyntaxNode(
            CodeSyntaxNode node) =>
            node is null
                ? "none"
                : $"{node.Type}@{node.Start.Row}:{node.Start.Column}"
                    + $"..{CodeSyntaxRanges.InclusiveEndRow(node)}:{node.End.Column}";

        /// <summary>
        /// Formats one projected AST leaf.
        /// </summary>
        private static string DescribeSyntaxLeaf(
            CodeSyntaxLeaf leaf) =>
            $"{leaf.Kind}:{leaf.Text}@{leaf.StartOffset}..{leaf.EndOffset}";

        /// <summary>
        /// Authored code analysis scenario definition.
        /// </summary>
        private sealed record CodeAnalysisScenarioDefinition
        {
            /// <summary>
            /// Gets the analysis operation.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets metadata for the unavailable-language fallback case.
            /// </summary>
            public UnavailableLanguageInput UnavailableLanguage { get; init; }
            /// <summary>
            /// Gets parsed source subjects used by code-shape comparison scenarios.
            /// </summary>
            public List<CodeShapeScenarioSubject> Subjects { get; init; } = [];
            /// <summary>
            /// Gets an optional generic AST range-query definition.
            /// </summary>
            public CodeSyntaxRangeScenario RangeQuery { get; init; }
        }

        /// <summary>
        /// Authored generic AST range-query inputs.
        /// </summary>
        private sealed record CodeSyntaxRangeScenario
        {
            /// <summary>
            /// Gets the authored source input name.
            /// </summary>
            public string Source { get; init; }
            /// <summary>
            /// Gets the path used for parser selection.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets the line containing the selected syntax fragment.
            /// </summary>
            public int SelectedLine { get; init; }
            /// <summary>
            /// Gets the selected syntax fragment.
            /// </summary>
            public string SelectedText { get; init; }
            /// <summary>
            /// Gets the line containing a disjoint syntax fragment.
            /// </summary>
            public int DisjointLine { get; init; }
            /// <summary>
            /// Gets the disjoint syntax fragment.
            /// </summary>
            public string DisjointText { get; init; }
            /// <summary>
            /// Gets a one-based whitespace column on the selected line.
            /// </summary>
            public int WhitespaceColumn { get; init; }
        }

        /// <summary>
        /// One authored source range supplied to all code-shape providers.
        /// </summary>
        private sealed record CodeShapeScenarioSubject
        {
            /// <summary>
            /// Gets the subject label.
            /// </summary>
            public string Id { get; init; }
            /// <summary>
            /// Gets the authored source input name.
            /// </summary>
            public string Source { get; init; }
            /// <summary>
            /// Gets the file path used for language selection.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets the inclusive one-based start line.
            /// </summary>
            public int StartLine { get; init; }
            /// <summary>
            /// Gets the inclusive one-based end line.
            /// </summary>
            public int EndLine { get; init; }
            /// <summary>
            /// Gets the optional one-based start column.
            /// </summary>
            public int? StartColumn { get; init; }
            /// <summary>
            /// Gets the optional one-based exclusive end column.
            /// </summary>
            public int? EndColumn { get; init; }
        }

        /// <summary>
        /// Authored metadata for a language whose parser is unavailable.
        /// </summary>
        /// <param name="Name">The language name.</param>
        /// <param name="Identifier">The language identifier.</param>
        /// <param name="Extensions">The recognized file extensions.</param>
        /// <param name="Aliases">The recognized language aliases.</param>
        /// <param name="Assembly">The unavailable parser assembly name.</param>
        /// <param name="File">The source file name.</param>
        /// <param name="Content">The source content.</param>
        private sealed record UnavailableLanguageInput(
            string Name,
            string Identifier,
            List<string> Extensions,
            List<string> Aliases,
            string Assembly,
            string File,
            string Content);

    }
}
