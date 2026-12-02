////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      change_analysis_scenarios.cs
//
//  Abstract:
//      Authored deterministic grouping and semantic classification scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Microsoft.Extensions.AI;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored change-analysis scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored change-analysis scenario.
        /// </summary>
        private async Task<string> ExecuteChangeAnalysisScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<ChangeAnalysisScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "change-facts" =>
                    ExecuteChangeFacts(
                        testCase.Deserialize<ChangeFactScenarioDefinition>()),
                "change-fact-authority" =>
                    ExecuteChangeFactAuthority(
                        testCase.Deserialize<ChangeFactScenarioDefinition>()),
                "change-fact-identity-stability" =>
                    ExecuteChangeFactIdentityStability(
                        testCase.Deserialize<ChangeFactScenarioDefinition>()),
                "coherent-edit-groups" =>
                    CreateEditGroupSummary(EditGrouping.Build(
                        testCase.DeserializeInput<EditObservation[]>("group edits"))),
                "semantic-group-classification-repairs" =>
                    await ExecuteSemanticGroupClassificationRepairsAsync(definition),
                "semantic-hierarchy-classification-repairs" =>
                    await ExecuteSemanticHierarchyClassificationRepairsAsync(definition),
                _ => throw new InvalidDataException(
                    $"Unsupported change-analysis operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Extracts normalized atomic facts from an authored source pair.
        /// </summary>
        private static string ExecuteChangeFacts(
            ChangeFactScenarioDefinition definition)
        {
            var beforeInput = definition.Inputs.Single(input =>
                string.Equals(input.SourceId, definition.BeforeId, StringComparison.Ordinal));
            var afterInput = definition.Inputs.Single(input =>
                string.Equals(input.SourceId, definition.AfterId, StringComparison.Ordinal));
            var filePath = afterInput.FilePath ?? beforeInput.FilePath ?? "source.txt";
            var before = new CodeShapeSource(
                CodeParsing.ParseFile(filePath, beforeInput.Text),
                beforeInput.Text);
            var after = new CodeShapeSource(
                CodeParsing.ParseFile(filePath, afterInput.Text),
                afterInput.Text);
            var oldStart = definition.OldStart ?? 1;
            var newStart = definition.NewStart ?? 1;
            var region = new EditRegion {
                OldStart = oldStart,
                NewStart = newStart,
                RemovedLines = SelectSourceLines(
                    beforeInput.Text,
                    oldStart,
                    definition.OldCount),
                AddedLines = SelectSourceLines(
                    afterInput.Text,
                    newStart,
                    definition.NewCount)
            };
            var facts = CodeChangeFactExtractor.Create(
                region,
                before,
                after,
                CodeSyntaxLeaves.Create(before),
                CodeSyntaxLeaves.Create(after));
            var output = new StringBuilder();
            output.AppendLine($"Count={facts.Facts.Count}");
            for (var index = 0; index < facts.Facts.Count; index++) {
                var fact = facts.Facts[index];
                output.AppendLine(
                    $"{index}:{fact.Kind.ToString().ToLowerInvariant()}:"
                    + $"{fact.AtomKind.ToString().ToLowerInvariant()}:"
                    + $"{fact.ExtractionMethod.ToString().ToLowerInvariant()}"
                    + $" old={FactText(before, fact.Before)}"
                    + $" new={FactText(after, fact.After)}"
                    + $" anchor={(fact.BeforeAnchorOffset?.ToString() ?? "none")}"
                    + $" owner={fact.Before?.Leaf?.Node.Type ?? "none"}>"
                    + $"{fact.After?.Leaf?.Node.Type ?? "none"}"
                    + (definition.IncludeOffsets
                        ? $" offsets={FactOffsets(fact.Before)}>{FactOffsets(fact.After)}"
                        : string.Empty));
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Reports semantic authority and grouping participation for one authored fact set.
        /// </summary>
        private static string ExecuteChangeFactAuthority(
            ChangeFactScenarioDefinition definition)
        {
            var extracted = ExtractAuthoredFacts(
                definition,
                definition.BeforeId,
                definition.AfterId);
            return $"""
                Methods={string.Join(",", extracted.Persisted.Select(fact => fact.ExtractionMethod))}
                DecisionEligible={extracted.Persisted.All(ChangeFactAuthority.IsDecisionEligible)}
                GroupingSignature={(extracted.GroupingSignature is null ? "none" : "present")}
                """;
        }

        /// <summary>
        /// Verifies presentation-only facts cannot renumber semantic fact identities or grouping.
        /// </summary>
        private static string ExecuteChangeFactIdentityStability(
            ChangeFactScenarioDefinition definition)
        {
            var baseline = ExtractAuthoredFacts(
                definition,
                definition.BeforeId,
                definition.AfterId);
            var variant = ExtractAuthoredFacts(
                definition,
                definition.VariantBeforeId,
                definition.VariantAfterId);
            var baselineDecisionFacts = baseline.Persisted
                .Where(ChangeFactAuthority.IsDecisionEligible)
                .Select(fact => fact.FactId)
                .ToList();
            var variantDecisionFacts = variant.Persisted
                .Where(ChangeFactAuthority.IsDecisionEligible)
                .Select(fact => fact.FactId)
                .ToList();
            return $"""
                BaseDecisionFacts={baselineDecisionFacts.Count}
                VariantDecisionFacts={variantDecisionFacts.Count}
                PresentationFacts={variant.Persisted.Count(fact => !ChangeFactAuthority.IsDecisionEligible(fact))}
                DecisionFactIdsStable={baselineDecisionFacts.SequenceEqual(variantDecisionFacts, StringComparer.Ordinal)}
                GroupingSignatureStable={string.Equals(baseline.GroupingSignature, variant.GroupingSignature, StringComparison.Ordinal)}
                """;
        }

        /// <summary>
        /// Extracts one complete authored source pair with a stable edit identity.
        /// </summary>
        private static ExtractedEditFacts ExtractAuthoredFacts(
            ChangeFactScenarioDefinition definition,
            string beforeId,
            string afterId)
        {
            var beforeInput = definition.Inputs.Single(input =>
                string.Equals(input.SourceId, beforeId, StringComparison.Ordinal));
            var afterInput = definition.Inputs.Single(input =>
                string.Equals(input.SourceId, afterId, StringComparison.Ordinal));
            var filePath = afterInput.FilePath ?? beforeInput.FilePath ?? "source.txt";
            var before = new CodeShapeSource(
                CodeParsing.ParseFile(filePath, beforeInput.Text),
                beforeInput.Text);
            var after = new CodeShapeSource(
                CodeParsing.ParseFile(filePath, afterInput.Text),
                afterInput.Text);
            var region = new EditRegion {
                OldStart = 1,
                NewStart = 1,
                RemovedLines = SplitSourceLines(beforeInput.Text),
                AddedLines = SplitSourceLines(afterInput.Text)
            };
            return ChangeFactExtractor.Extract(
                "edit",
                region,
                before,
                after,
                CodeSyntaxLeaves.Create(before),
                CodeSyntaxLeaves.Create(after));
        }

        /// <summary>
        /// Splits complete source while retaining at least one line.
        /// </summary>
        private static IReadOnlyList<string> SplitSourceLines(string text) =>
            (text ?? string.Empty)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n');

        /// <summary>
        /// Selects an authored changed-line window, or the complete source when no count is provided.
        /// </summary>
        private static IReadOnlyList<string> SelectSourceLines(
            string text,
            int startLine,
            int? lineCount)
        {
            var lines = SplitSourceLines(text);
            if (lineCount is null && startLine <= 1) return lines;
            return [.. lines
                .Skip(Math.Max(0, startLine - 1))
                .Take(lineCount is null
                    ? int.MaxValue
                    : Math.Max(0, lineCount.Value))];
        }

        /// <summary>
        /// Reads exact fact text without persisting source copies.
        /// </summary>
        private static string FactText(
            CodeShapeSource source,
            CodeChangeSourceSpan span) =>
            span is null
                ? "none"
                : $"`{source.Content[span.StartOffset..span.EndOffset]}`";

        /// <summary>
        /// Formats an optional exact source offset range.
        /// </summary>
        private static string FactOffsets(CodeChangeSourceSpan span) =>
            span is null
                ? "none"
                : $"{span.StartOffset}-{span.EndOffset}";

        /// <summary>
        /// Exercises semantic group classification validation, reuse, repair accounting, and batching.
        /// </summary>
        private static async Task<string> ExecuteSemanticGroupClassificationRepairsAsync(
            ChangeAnalysisScenarioDefinition definition)
        {
            if (definition.EditGroups.Count == 0) {
                throw new InvalidDataException(
                    "Semantic tool repair scenarios require edit groups.");
            }
            SemanticGroupBatchResult accepted = null;
            var tool = SemanticGroupClassifier.GetReportTool(
                definition.EditGroups,
                definition.SemanticGroups,
                result => accepted = result);
            var rejected = await InvokeSemanticToolAsync(
                tool,
                "classifications",
                MaterializeToolRows(definition.RejectedClassifications));
            var recorded = await InvokeSemanticToolAsync(
                tool,
                "classifications",
                MaterializeToolRows(definition.AcceptedClassifications));
            var batches = SemanticGroupClassifier.CreateBatches(
                definition.EditGroups,
                definition.MaxCharacters,
                definition.MaxEditGroups);
            var output = new StringBuilder();
            output.AppendLine($"Rejected={rejected}");
            output.AppendLine($"Recorded={recorded}");
            output.AppendLine($"Repairs={accepted?.RepairCount}");
            output.AppendLine(
                $"Batches={string.Join(",", batches.Select(batch => batch.Count))}");
            output.AppendLine(
                $"PatternedGroups={definition.EditGroups.Count(editGroup => editGroup.CandidatePatterns is { Count: > 0 })}/{definition.EditGroups.Count}");
            output.AppendLine(
                $"Groups={string.Join(
                    ",",
                    accepted?.NewGroups.Select(group =>
                        $"{group.Id}:{group.Label}") ?? [])}");
            output.AppendLine(
                $"Classifications={string.Join(
                    ",",
                    accepted?.Classifications.Select(classification =>
                        $"{classification.EditGroupId}:{classification.SemanticGroupId}:{classification.ChangeLabel}") ?? [])}");
            var prompt = SemanticGroupClassifier.BuildPrompt(
                definition.EditGroups,
                definition.SemanticGroups);
            output.AppendLine(
                $"PromptHasInputHash={prompt.Contains(
                    "\"inputHash\"",
                    StringComparison.OrdinalIgnoreCase)}");
            output.AppendLine(
                $"PromptHasCandidatePatterns={prompt.Contains(
                    "\"candidatePatterns\"",
                    StringComparison.OrdinalIgnoreCase)}");
            output.AppendLine(
                $"PromptHasPatternGroups={prompt.Contains(
                    "\"id\": \"pattern:",
                    StringComparison.OrdinalIgnoreCase)}");
            output.AppendLine(
                $"PromptHasGenericContext={prompt.Contains(
                    "\"scopeCount\"",
                    StringComparison.Ordinal)
                    && prompt.Contains("\"findingCount\"", StringComparison.Ordinal)
                    && prompt.Contains("\"evidenceSummaries\"", StringComparison.Ordinal)}");
            output.AppendLine(
                $"PromptHasLegacyContext={prompt.Contains(
                    "\"targetCount\"",
                    StringComparison.Ordinal)
                    || prompt.Contains("\"issueCount\"", StringComparison.Ordinal)
                    || prompt.Contains("\"reviewSummaries\"", StringComparison.Ordinal)}");
            output.AppendLine(
                $"SystemPromptHasLegacyContext={SemanticGroupClassifier.SystemPrompt.Contains(
                    "transform-local",
                    StringComparison.OrdinalIgnoreCase)
                    || SemanticGroupClassifier.SystemPrompt.Contains(
                        "review summaries",
                        StringComparison.OrdinalIgnoreCase)}");
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Exercises semantic hierarchy classification, singleton collapse, and repair accounting.
        /// </summary>
        private static async Task<string> ExecuteSemanticHierarchyClassificationRepairsAsync(
            ChangeAnalysisScenarioDefinition definition)
        {
            if (definition.GroupSummaries.Count == 0) {
                throw new InvalidDataException(
                    "Semantic group organization scenarios require group summaries.");
            }
            SemanticHierarchyClassificationResult accepted = null;
            var tool = SemanticHierarchyClassifier.GetReportTool(
                definition.GroupSummaries,
                definition.SemanticGroups,
                result => accepted = result);
            var rejected = await InvokeSemanticToolAsync(
                tool,
                "placements",
                MaterializeToolRows(definition.RejectedPlacements));
            var recorded = await InvokeSemanticToolAsync(
                tool,
                "placements",
                MaterializeToolRows(definition.AcceptedPlacements));
            var output = new StringBuilder();
            output.AppendLine($"Rejected={rejected}");
            output.AppendLine($"Recorded={recorded}");
            output.AppendLine($"Repairs={accepted?.RepairCount}");
            output.AppendLine(
                $"Groups={string.Join(
                    ",",
                    accepted?.NewGroups.Select(group => $"{group.Id}:{group.Label}") ?? [])}");
            output.AppendLine(
                $"Placements={string.Join(
                    ",",
                    accepted?.Placements.Select(placement =>
                        $"{placement.SemanticGroupId}:{placement.ParentId ?? "root"}") ?? [])}");
            var prompt = SemanticHierarchyClassifier.BuildPrompt(
                definition.GroupSummaries,
                definition.SemanticGroups);
            output.AppendLine(
                $"PromptHasLocations={prompt.Contains("\"filePath\"", StringComparison.Ordinal)
                    || prompt.Contains("\"scopeId\"", StringComparison.Ordinal)
                    || prompt.Contains("\"before\"", StringComparison.Ordinal)
                    || prompt.Contains("\"after\"", StringComparison.Ordinal)}");
            output.AppendLine(
                $"PromptHasCounts={prompt.Contains("\"editGroupCount\"", StringComparison.Ordinal)
                    && prompt.Contains("\"editCount\"", StringComparison.Ordinal)}");
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Materializes authored string values for a semantic report tool contract.
        /// </summary>
        private static IReadOnlyList<Dictionary<string, object>> MaterializeToolRows(
            IReadOnlyList<Dictionary<string, string>> rows) =>
            [
                .. (rows ?? []).Select(row =>
                    row.ToDictionary(
                        pair => pair.Key,
                        pair => string.Equals(pair.Key, "isRoot", StringComparison.OrdinalIgnoreCase)
                            && bool.TryParse(pair.Value, out var value)
                                ? (object)value
                                : pair.Value,
                        StringComparer.Ordinal))
            ];

        /// <summary>
        /// Invokes one semantic report tool.
        /// </summary>
        private static async Task<string> InvokeSemanticToolAsync(
            AIFunction tool,
            string argumentName,
            IReadOnlyList<Dictionary<string, object>> rows)
        {
            var result = await tool.InvokeAsync(
                new AIFunctionArguments(new Dictionary<string, object> {
                    [argumentName] = rows.ToArray()
                }));
            return result?.ToString();
        }

        /// <summary>
        /// Authored change-analysis scenario definition.
        /// </summary>
        private sealed record ChangeAnalysisScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets semantic edit-group inputs.
            /// </summary>
            public List<SemanticGroupContext> EditGroups { get; init; } = [];
            /// <summary>
            /// Gets existing semantic groups.
            /// </summary>
            public List<SemanticGroup> SemanticGroups { get; init; } = [];
            /// <summary>
            /// Gets compact leaf semantic group summaries.
            /// </summary>
            public List<SemanticGroupSummary> GroupSummaries { get; init; } = [];
            /// <summary>
            /// Gets the first intentionally rejected classification submission.
            /// </summary>
            public List<Dictionary<string, string>> RejectedClassifications { get; init; } = [];
            /// <summary>
            /// Gets the accepted classification submission.
            /// </summary>
            public List<Dictionary<string, string>> AcceptedClassifications { get; init; } = [];
            /// <summary>
            /// Gets the first intentionally rejected organization submission.
            /// </summary>
            public List<Dictionary<string, string>> RejectedPlacements { get; init; } = [];
            /// <summary>
            /// Gets the accepted organization submission.
            /// </summary>
            public List<Dictionary<string, string>> AcceptedPlacements { get; init; } = [];
            /// <summary>
            /// Gets the semantic batch character budget.
            /// </summary>
            public int MaxCharacters { get; init; }
            /// <summary>
            /// Gets the semantic batch edit-group budget.
            /// </summary>
            public int MaxEditGroups { get; init; }
        }

        /// <summary>
        /// Authored atomic change-fact scenario.
        /// </summary>
        private sealed record ChangeFactScenarioDefinition
        {
            /// <summary>
            /// Gets the change-fact operation.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets the authored source inputs.
            /// </summary>
            public List<ChangeFactScenarioInput> Inputs { get; init; } = [];
            /// <summary>
            /// Gets the before-side source identifier.
            /// </summary>
            public string BeforeId { get; init; }
            /// <summary>
            /// Gets the after-side source identifier.
            /// </summary>
            public string AfterId { get; init; }
            /// <summary>
            /// Gets the variant before-side source identifier.
            /// </summary>
            public string VariantBeforeId { get; init; }
            /// <summary>
            /// Gets the variant after-side source identifier.
            /// </summary>
            public string VariantAfterId { get; init; }
            /// <summary>
            /// Gets whether fact offsets are included in output.
            /// </summary>
            public bool IncludeOffsets { get; init; }
            /// <summary>
            /// Gets the optional old-side region start.
            /// </summary>
            public int? OldStart { get; init; }
            /// <summary>
            /// Gets the optional old-side region length.
            /// </summary>
            public int? OldCount { get; init; }
            /// <summary>
            /// Gets the optional new-side region start.
            /// </summary>
            public int? NewStart { get; init; }
            /// <summary>
            /// Gets the optional new-side region length.
            /// </summary>
            public int? NewCount { get; init; }
        }

        /// <summary>
        /// Authored source input for atomic change-fact extraction.
        /// </summary>
        private sealed record ChangeFactScenarioInput
        {
            /// <summary>
            /// Gets the source text.
            /// </summary>
            public string Text { get; init; }
            /// <summary>
            /// Gets the source file path.
            /// </summary>
            public string FilePath { get; init; }
            /// <summary>
            /// Gets the stable source identifier.
            /// </summary>
            public string SourceId { get; init; }
        }
    }
}
