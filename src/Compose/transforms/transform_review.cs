////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_review.cs
//
//  Abstract:
//      Transform semantic review planning, evidence assessment, workflows, tools, and agents.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Writes one transform-wide review summary from the complete compact review hierarchy.
    /// </summary>
    internal static class TransformReviewSummaryAgent
    {
        /// <summary>
        /// Structured report tool exposed to the summary agent.
        /// </summary>
        internal const string ReportToolName = "compose-report-review-summary";

        /// <summary>
        /// Exact validation result statuses that require deterministic attention in the summary.
        /// </summary>
        private static readonly string[] ValidationAttentionStatuses = ["failed", "missing"];

        /// <summary>
        /// Stable serializer settings for the anonymous review package.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Read-only review summary system instruction.
        /// </summary>
        internal const string SystemPrompt = """
            Write a review summary for the entire set of changes represented by the supplied evidence.

            Write like a teammate briefly explaining the review. Produce a short summary of up to a few sentences, then
            useful observations that add information not already stated in the summary.

            Use optional `additionalContext` to understand the intended changes. Use optional `refinementInstructions`
            to guide what to reconsider or emphasize. Neither proves correctness or success.

            Treat optional `previousObservations` as suggestions. Check them against the supplied evidence;
            do not copy them automatically.

            Evidence limits:
            - Use only the supplied hierarchy, counts, statuses, and examples.
            - Shapes are structural. Different shapes may represent the same broader change.
            - Use hierarchy and examples conservatively; hierarchy relationships do not prove intent or causality.
            - Preserve supplied counts and statuses exactly.
            - Do not infer or mention targets when target counts are absent.
            - Do not infer correctness, risk, completeness, or unsupported intent.
            - Describe the observed changes without forcing them to fit the context; do not infer who edited the code
              or which validations ran.

            Writing:
            - Use short, natural sentences and common words. Use technical terms only when needed to describe the code.
            - Avoid analytical jargon such as "semantic group", "shape", "hierarchy", "cluster", or "correlation".
            - Avoid robotic phrasing, semicolon-heavy inventories, and long lists of implementation details.
            - Never expose internal ids in user-facing text.

            Observations:
            - Create observations only when they help the reviewer decide where to look or what to compare.
            - Combine related groups when they form one clear, natural observation. Keep them separate when combining
              them would be vague, awkward, or misleading. Never combine groups merely to reduce the observation count.
            - Focus on changes that dominate the volume, meaningful variants of a broader change, small subsets that
              differ from the common pattern, supported relationships between changes, or important differences between
              widespread repetitive edits and isolated changes.
            - Use supplied counts when they make an observation more useful, such as showing that one change dominates
              the volume or affects only a small subset. Do not include counts merely to repeat the overall review totals.
            - If a correlated issue or pattern materially helps the reviewer, mention only its supplied id and status.
              Do not list routine resolved correlations.
            - Do not repeat the summary or mirror the hierarchy as an inventory.
            - Associate each observation with one or more of the most specific supplied semantic group ids it describes.
            - Do not create observations merely to cover supplied groups.
            - Return an empty observation array when nothing useful stands out.

            Report the result through compose-report-review-summary. If the tool rejects the report, repair it and call
            the tool again. Do not edit files, browse the repository, call shell commands, delegate, or ask the user.
            """;

        /// <summary>
        /// Runs one fresh read-only summary session.
        /// </summary>
        internal static async Task<TransformReviewSummary> RunAsync(
            ICopilotSessionHost client,
            Transform transform,
            TransformReviewIndex review,
            TransformReviewFindingTree findings,
            IReadOnlyDictionary<string, RepresentativeEdit> examples,
            TransformReviewRefinementContext refinementContext,
            bool includeTargetCounts,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(review, nameof(review));
            ArgumentNullException.ThrowIfNull(findings, nameof(findings));
            ArgumentNullException.ThrowIfNull(examples, nameof(examples));
            var input = BuildInput(review, examples, includeTargetCounts) with {
                AdditionalContext = transform.LoadAnalysisContext(refinementContext),
                RefinementInstructions = refinementContext?.Instructions,
                PreviousObservations = refinementContext?.Observations
            };
            var payload = JsonSerializer.Serialize(input, JsonOptions);
            const string instruction =
                "Create a review summary from this complete evidence package and call the report tool.";
            var inlinePrompt = $"{instruction}\n\n{payload}";
            var models = await client.ListModelsAsync(cancellationToken);
            var budget = ContextBudget.Create(
                ContextMetricsTracker.Create(model, models).Snapshot());
            var context = budget.FitsConservatively(inlinePrompt)
                ? ContextPackage.Inline(inlinePrompt)
                : ContextPackage.WithCompleteContext(
                    prompt: instruction,
                    completeContext: payload,
                    contextLabel: "Review summary evidence",
                    contextDirectory: transform.ContextDirectory,
                    category: "review-summary",
                    filePrefix: "review-summary-input",
                    mustRead: true,
                    attachmentInstruction: "Use this complete anonymous hierarchy as the only source for the report.");
            TransformReviewSummary reported = null;
            var semanticSummary = await TransformReportSession.RunAsync(
                client,
                transform,
                SystemPrompt,
                context,
                CreateReportTool(input, result => reported = result),
                () => reported,
                message => new TransformReviewSummaryException(message),
                TransformAgentPromptKinds.Review,
                "review",
                "Review",
                model,
                reasoningEffort,
                eventSink,
                logger,
                cancellationToken);
            return FinalizeSummary(
                semanticSummary,
                BuildAttentionGroupScopes(input),
                BuildBuiltInObservations(review),
                findings,
                includeTargetCounts);
        }

        /// <summary>
        /// Creates the validating structured report tool.
        /// </summary>
        private static AIFunction CreateReportTool(
            ReviewSummaryInput input,
            Action<TransformReviewSummary> onAccepted)
        {
            var semanticGroups = input.Hierarchy
                .SelectMany(Flatten)
                .Where(group => group.Children.Count == 0
                    && !string.IsNullOrWhiteSpace(group.SemanticGroupId))
                .ToList();
            var knownGroupScopes = semanticGroups
                .ToDictionary(
                    group => group.SemanticGroupId,
                    group => new TransformReviewSummaryScope {
                        Kind = TransformReviewKeys.GroupKind,
                        Key = group.ScopeKey
                    },
                    StringComparer.OrdinalIgnoreCase);
            var accepted = false;
            return CopilotTools.CreateNonDeferred((
                [Description("A short, simple summary of the entire review using up to a few sentences.")] string summary,
                [Description("A few useful whole-review observations, or an empty array.")] ReviewSummaryReportObservation[] observations) => {
                    if (accepted) {
                        return "Error: the review summary was already accepted.";
                    }
                    var error = ValidateReport(
                        summary,
                        observations,
                        knownGroupScopes,
                        out var result);
                    if (error is not null) {
                        return $"Error: {error}";
                    }
                    accepted = true;
                    onAccepted(result);
                    return $"Recorded the review summary with {result.Observations.Count} observation(s).";
                },
                ReportToolName,
                "Reports the complete review summary and useful navigable observations.");
        }

        /// <summary>
        /// Validates and normalizes one complete summary report.
        /// </summary>
        private static string ValidateReport(
            string summary,
            IReadOnlyList<ReviewSummaryReportObservation> observations,
            IReadOnlyDictionary<string, TransformReviewSummaryScope> knownGroupScopes,
            out TransformReviewSummary result)
        {
            result = null;
            summary = summary.TrimToNull();
            if (summary is null) {
                return "summary is required.";
            }
            if (ContainsInternalId(summary)) {
                return "summary must not expose internal ids.";
            }
            observations ??= [];
            var normalized = new List<TransformReviewSummaryObservation>();
            var seenText = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var observation in observations) {
                var text = observation?.Text.TrimToNull();
                if (text is null) {
                    return "observation text is required.";
                }
                if (!seenText.Add(text)) {
                    return "duplicate observations are not allowed.";
                }
                if (ContainsInternalId(text)) {
                    return "observation text must not expose internal ids.";
                }
                var scopes = new List<TransformReviewSummaryScope>();
                foreach (var groupId in observation.SemanticGroupIds ?? []) {
                    if (string.IsNullOrWhiteSpace(groupId)
                        || !knownGroupScopes.TryGetValue(groupId.Trim(), out var scope)) {
                        return "an observation references an unknown, empty, or non-specific semanticGroupId.";
                    }
                    if (!scopes.Any(candidate =>
                        candidate.Kind == scope.Kind
                        && candidate.Key == scope.Key)) {
                        scopes.Add(scope);
                    }
                }
                if (scopes.Count == 0) {
                    return "an observation must reference at least one specific semanticGroupId.";
                }
                normalized.Add(new TransformReviewSummaryObservation {
                    Text = text,
                    Scopes = scopes
                });
            }
            result = new TransformReviewSummary {
                Summary = summary,
                Observations = normalized
            };
            return null;
        }

        /// <summary>
        /// Returns whether user-facing text exposes a semantic group id.
        /// </summary>
        private static bool ContainsInternalId(string text) =>
            text?.Contains("semantic-group:", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Returns semantic group scopes containing source examples with no visible text difference.
        /// </summary>
        private static IReadOnlySet<string> BuildAttentionGroupScopes(ReviewSummaryInput input) =>
            input.Hierarchy
                .SelectMany(Flatten)
                .Where(group => group.Changes.Any(change =>
                    change.Example is not null
                    && string.Equals(
                        change.Example.Before,
                        change.Example.After,
                        StringComparison.Ordinal)))
                .Select(group => group.ScopeKey)
                .ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Applies attention only from deterministic validation or source-difference facts.
        /// </summary>
        private static bool ObservationRequiresAttention(
            TransformReviewSummaryObservation observation,
            IReadOnlySet<string> attentionGroupScopes) =>
            (observation.Scopes ?? []).Any(scope =>
                scope.Kind == TransformReviewKeys.ValidationKind
                || scope.Kind == TransformReviewKeys.GroupKind
                    && attentionGroupScopes.Contains(scope.Key));

        /// <summary>
        /// Appends deterministic validation summary text and orders every observation.
        /// </summary>
        internal static TransformReviewSummary FinalizeSummary(
            TransformReviewSummary semanticSummary,
            IReadOnlySet<string> attentionGroupScopes,
            IReadOnlyList<TransformReviewSummaryObservation> builtInObservations,
            TransformReviewFindingTree findings,
            bool includeTargetCounts)
        {
            ArgumentNullException.ThrowIfNull(semanticSummary, nameof(semanticSummary));
            return semanticSummary with {
                Summary = AppendValidationSummary(
                    semanticSummary.Summary,
                    findings,
                    includeTargetCounts),
                Observations = [
                    .. semanticSummary.Observations.Select(observation => observation with {
                        Attention = ObservationRequiresAttention(
                            observation,
                            attentionGroupScopes)
                    }),
                    .. builtInObservations ?? [],
                    .. BuildValidationObservations(findings, includeTargetCounts)
                ]
            };
        }

        /// <summary>
        /// Appends exact failed and missing validation-result counts to one generated summary.
        /// </summary>
        internal static string AppendValidationSummary(
            string summary,
            TransformReviewFindingTree findings,
            bool includeTargetCounts)
        {
            summary = summary.TrimToNull();
            if (summary is null) {
                return null;
            }
            var failed = CountValidationResults(findings, "failed");
            var missing = CountValidationResults(findings, "missing");
            if (failed.ResultCount == 0 && missing.ResultCount == 0) {
                return summary;
            }
            var clauses = new List<string>();
            if (failed.ResultCount > 0) {
                clauses.Add(FormatValidationSummaryClause(
                    failed,
                    includeTargetCounts,
                    "is reported as failed",
                    "are reported as failed"));
            }
            if (missing.ResultCount > 0) {
                clauses.Add(FormatValidationSummaryClause(
                    missing,
                    includeTargetCounts,
                    "has no current result",
                    "have no current result"));
            }
            var punctuation = summary.EndsWith('.')
                || summary.EndsWith('!')
                || summary.EndsWith('?')
                ? string.Empty
                : ".";
            return $"{summary}{punctuation} {string.Join(", and ", clauses)}.";
        }

        /// <summary>
        /// Counts individual validation results and their distinct affected targets.
        /// </summary>
        private static (int ResultCount, int TargetCount) CountValidationResults(
            TransformReviewFindingTree findings,
            string status)
        {
            var targets = (findings?.Validations ?? [])
                .SelectMany(finding => finding.Targets ?? [])
                .Where(target => string.Equals(
                    target.Status,
                    status,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            return (
                targets.Count,
                targets
                    .Select(target => target.TargetId)
                    .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());
        }

        /// <summary>
        /// Formats one failed or missing validation-result summary clause.
        /// </summary>
        private static string FormatValidationSummaryClause(
            (int ResultCount, int TargetCount) counts,
            bool includeTargetCounts,
            string singularOutcome,
            string pluralOutcome)
        {
            var subject = counts.ResultCount == 1
                ? "1 validation"
                : $"{counts.ResultCount.ToString(CultureInfo.InvariantCulture)} validations";
            var targets = includeTargetCounts && counts.TargetCount > 0
                ? $" across {counts.TargetCount.ToString(CultureInfo.InvariantCulture)} "
                    + (counts.TargetCount == 1 ? "target" : "targets")
                : string.Empty;
            return $"{subject}{targets} {(counts.ResultCount == 1 ? singularOutcome : pluralOutcome)}";
        }

        /// <summary>
        /// Creates exact failed and missing validation observations from deterministic findings.
        /// </summary>
        internal static IReadOnlyList<TransformReviewSummaryObservation> BuildValidationObservations(
            TransformReviewFindingTree findings,
            bool includeTargetCounts)
        {
            return [.. (findings?.Validations ?? [])
                .SelectMany(finding => ValidationAttentionStatuses.Select(status => {
                    var affectedTargetCount = (finding.Targets ?? []).Count(target =>
                        string.Equals(target.Status, status, StringComparison.OrdinalIgnoreCase));
                    return affectedTargetCount == 0
                        ? null
                        : new TransformReviewSummaryObservation {
                            Text = BuildValidationObservationText(
                                finding.ValidationId,
                                status,
                                includeTargetCounts ? affectedTargetCount : null),
                            Attention = true,
                            Scopes = [
                                new TransformReviewSummaryScope {
                                    Kind = TransformReviewKeys.ValidationKind,
                                    Key = finding.ScopeKey
                                }
                            ]
                        };
                }))
                .Where(observation => observation is not null)];
        }

        /// <summary>
        /// Formats one exact failed or missing validation observation.
        /// </summary>
        private static string BuildValidationObservationText(
            string validationId,
            string status,
            int? affectedTargetCount)
        {
            var suffix = affectedTargetCount is int count
                ? $" for {count.ToString(CultureInfo.InvariantCulture)} affected "
                    + (count == 1 ? "target." : "targets.")
                : ".";
            return status is "failed"
                ? $"Validation {validationId} failed{suffix}"
                : $"Validation {validationId} has no current result{suffix}";
        }

        /// <summary>
        /// Creates exact observations for built-in review groups omitted from the model prompt.
        /// </summary>
        private static IReadOnlyList<TransformReviewSummaryObservation> BuildBuiltInObservations(
            TransformReviewIndex review) =>
            [.. review.Groups.Values
                .Where(group => group.Kind == "builtin")
                .OrderBy(group => IsWhitespaceOnlyGroup(group) ? 1 : 0)
                .ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TransformReviewSummaryObservation {
                    Text = BuildBuiltInObservationText(group),
                    Attention = IsWhitespaceOnlyGroup(group),
                    Scopes = [
                        new TransformReviewSummaryScope {
                            Kind = TransformReviewKeys.GroupKind,
                            Key = group.Key
                        }
                    ]
                })];

        /// <summary>
        /// Formats one reviewer-facing built-in group observation.
        /// </summary>
        internal static string BuildBuiltInObservationText(TransformReviewGroup group)
        {
            var label = StringUtils.RemoveEndingPunctuation(group.Label).TrimToNull()
                ?? "built-in changes";
            label = label.Length > 1 && char.IsUpper(label[0]) && char.IsLower(label[1])
                ? char.ToLowerInvariant(label[0]) + label[1..]
                : label;
            var text = group.FileCount > 0
                ? $"{StringUtils.CountedClause(group.FileCount, "file", "contains", "contain")} {label}."
                : $"{StringUtils.CountedClause(group.LocationCount, "location", "contains", "contain")} {label}.";
            return IsWhitespaceOnlyGroup(group)
                ? $"{text} Consider checking if these are intended."
                : text;
        }

        /// <summary>
        /// Returns whether one built-in group contains whitespace-only changes.
        /// </summary>
        private static bool IsWhitespaceOnlyGroup(TransformReviewGroup group) =>
            string.Equals(
                group?.GroupId,
                $"builtin:{BuiltInChangeEvidence.WhitespaceOnlyPatternId}",
                StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Builds the complete anonymous review hierarchy.
        /// </summary>
        private static ReviewSummaryInput BuildInput(
            TransformReviewIndex review,
            IReadOnlyDictionary<string, RepresentativeEdit> examples,
            bool includeTargetCounts)
        {
            var groupTargets = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            // Collects the exact targets represented by one review subtree.
            IReadOnlySet<string> TargetsForGroup(string groupKey)
            {
                if (groupTargets.TryGetValue(groupKey, out var cached)) {
                    return cached;
                }
                if (!review.Groups.TryGetValue(groupKey, out var group)) {
                    return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                var targets = group.ChangeKeys
                    .Where(review.Changes.ContainsKey)
                    .SelectMany(changeKey => review.Changes[changeKey].LocationKeys)
                    .Where(review.Locations.ContainsKey)
                    .Select(locationKey => review.Locations[locationKey].TargetId)
                    .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var childKey in group.ChildGroupKeys) {
                    targets.UnionWith(TargetsForGroup(childKey));
                }
                groupTargets[groupKey] = targets;
                return targets;
            }
            // Projects one recursive review group without source identities.
            ReviewSummaryGroupInput BuildGroup(string groupKey)
            {
                var group = review.Groups[groupKey];
                var childGroupKeys = group.ChildGroupKeys
                    .Where(review.Groups.ContainsKey)
                    .Where(childKey => review.Groups[childKey].Kind == "semantic")
                    .ToList();
                return new ReviewSummaryGroupInput(
                    childGroupKeys.Count == 0
                        && group.GroupId?.StartsWith("semantic-group:", StringComparison.OrdinalIgnoreCase) == true
                        ? group.GroupId
                        : null,
                    group.Label,
                    group.Description,
                    group.FileCount,
                    includeTargetCounts ? TargetsForGroup(groupKey).Count : null,
                    group.LocationCount,
                    [.. childGroupKeys
                        .Select(BuildGroup)],
                    [.. group.ChangeKeys
                        .Where(review.Changes.ContainsKey)
                        .Select(changeKey => BuildChange(
                            review.Changes[changeKey],
                            review,
                            examples,
                            includeTargetCounts))],
                    group.Key);
            }
            var semanticGroupKeys = review.Groups.Values
                .Where(group => group.Kind == "semantic")
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);
            var semanticLocationKeys = semanticGroupKeys
                .SelectMany(groupKey => review.Groups[groupKey].ChangeKeys)
                .Where(review.Changes.ContainsKey)
                .SelectMany(changeKey => review.Changes[changeKey].LocationKeys)
                .Where(review.Locations.ContainsKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var semanticLocations = semanticLocationKeys
                .Select(locationKey => review.Locations[locationKey])
                .ToList();
            return new ReviewSummaryInput(
                new ReviewSummaryTotals(
                    semanticLocations
                        .Select(location => string.Join('\u001f', location.TargetId, location.File))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count(),
                    includeTargetCounts
                        ? semanticLocations
                            .Select(location => location.TargetId)
                            .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Count()
                        : null,
                    semanticLocations.Count),
                [.. review.RootGroupKeys
                    .Where(semanticGroupKeys.Contains)
                    .Select(BuildGroup)]);
        }

        /// <summary>
        /// Projects one mechanical change with one anonymous source example.
        /// </summary>
        private static ReviewSummaryChangeInput BuildChange(
            TransformReviewChange change,
            TransformReviewIndex review,
            IReadOnlyDictionary<string, RepresentativeEdit> examples,
            bool includeTargetCounts)
        {
            var locations = change.LocationKeys
                .Where(review.Locations.ContainsKey)
                .Select(key => review.Locations[key])
                .ToList();
            examples.TryGetValue(change.EditGroupId, out var example);
            var language = Path.GetExtension(example?.FilePath ?? string.Empty)
                .TrimStart('.')
                .ToLowerInvariant()
                .TrimToNull();
            return new ReviewSummaryChangeInput(
                change.Label,
                locations
                    .Select(location => string.Join('\u001f', location.TargetId, location.File))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count(),
                includeTargetCounts
                    ? locations
                        .Select(location => location.TargetId)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count()
                    : null,
                locations.Count,
                language,
                example is null
                    ? null
                    : new ReviewSummaryExampleInput(example.Before, example.After),
                [.. change.IssueKeys
                    .Where(review.Issues.ContainsKey)
                    .Select(key => review.Issues[key])
                    .Where(issue => !string.IsNullOrWhiteSpace(issue.IssueId))
                    .DistinctBy(issue => (issue.IssueId, issue.Status))
                    .Select(issue => new ReviewSummaryEvidenceInput(issue.IssueId, issue.Status))],
                [.. change.PatternKeys
                    .Where(review.Patterns.ContainsKey)
                    .Select(key => review.Patterns[key])
                    .Where(pattern => !string.IsNullOrWhiteSpace(pattern.PatternId))
                    .DistinctBy(pattern => (pattern.PatternId, pattern.Status))
                    .Select(pattern => new ReviewSummaryEvidenceInput(pattern.PatternId, pattern.Status))]);
        }

        /// <summary>
        /// Flattens one recursive prompt hierarchy.
        /// </summary>
        private static IEnumerable<ReviewSummaryGroupInput> Flatten(ReviewSummaryGroupInput group) =>
            new[] { group }.Concat(group.Children.SelectMany(Flatten));

        /// <summary>
        /// Complete review summary evidence package.
        /// </summary>
        private sealed record ReviewSummaryInput(
            ReviewSummaryTotals Review,
            IReadOnlyList<ReviewSummaryGroupInput> Hierarchy)
        {
            /// <summary>
            /// Optional context for interpreting observed changes, not evidence of success.
            /// </summary>
            public string AdditionalContext { get; init; }
            /// <summary>
            /// Optional instructions for refinement, separate from the original context.
            /// </summary>
            public string RefinementInstructions { get; init; }
            /// <summary>
            /// Prior observations supplied only as optional hints.
            /// </summary>
            public IReadOnlyList<string> PreviousObservations { get; init; }
        }

        /// <summary>
        /// Transform-wide review counts.
        /// </summary>
        private sealed record ReviewSummaryTotals(int Files, int? Targets, int Locations);

        /// <summary>
        /// One anonymous recursive review hierarchy node.
        /// </summary>
        private sealed record ReviewSummaryGroupInput(
            string SemanticGroupId,
            string Label,
            string Description,
            int Files,
            int? Targets,
            int Locations,
            IReadOnlyList<ReviewSummaryGroupInput> Children,
            IReadOnlyList<ReviewSummaryChangeInput> Changes,
            [property: JsonIgnore] string ScopeKey);

        /// <summary>
        /// One structural change and its compact supporting evidence.
        /// </summary>
        private sealed record ReviewSummaryChangeInput(
            string Label,
            int Files,
            int? Targets,
            int Locations,
            string Language,
            ReviewSummaryExampleInput Example,
            IReadOnlyList<ReviewSummaryEvidenceInput> Issues,
            IReadOnlyList<ReviewSummaryEvidenceInput> Patterns);

        /// <summary>
        /// One bounded before-and-after source example.
        /// </summary>
        private sealed record ReviewSummaryExampleInput(string Before, string After);

        /// <summary>
        /// One directly correlated issue or pattern outcome.
        /// </summary>
        private sealed record ReviewSummaryEvidenceInput(string Id, string Status);

        /// <summary>
        /// Tool payload for one generated observation.
        /// </summary>
        private sealed record ReviewSummaryReportObservation
        {
            /// <summary>
            /// User-facing observation text.
            /// </summary>
            [Description("One short reviewer-friendly observation about meaningful whole-review repetition or variation.")]
            public string Text { get; init; }

            /// <summary>
            /// Semantic groups supporting the observation.
            /// </summary>
            [Description("Supplied semantic group ids for the most specific review groups supporting this observation. Never include ids in the text.")]
            public string[] SemanticGroupIds { get; init; }
        }
    }

    /// <summary>
    /// Emits transform-wide generated review summary milestones.
    /// </summary>
    internal static class TransformReviewSummaryEvents
    {
        /// <summary>
        /// Emits the start of review summary generation.
        /// </summary>
        internal static void EmitStarted(
            TransformEventSink eventSink,
            Transform transform,
            TransformQueueClaim claim) =>
            eventSink?.Emit(
                TransformEventKinds.Review.Summary.Started,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    QueueItemId = claim.ItemId,
                    QueueAttempt = claim.Attempt,
                    Status = "started",
                    Severity = "debug",
                    Summary = "Review summary generation started.",
                    Attributes = new { generation = claim.Generation }
                });

        /// <summary>
        /// Emits successful review summary generation.
        /// </summary>
        internal static void EmitCompleted(
            TransformEventSink eventSink,
            Transform transform,
            TransformQueueClaim claim,
            TransformReviewSummary summary) =>
            eventSink?.Emit(
                TransformEventKinds.Review.Summary.Completed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    QueueItemId = claim.ItemId,
                    QueueAttempt = claim.Attempt,
                    Status = "completed",
                    Severity = "info",
                    Summary = "Review summary generated.",
                    Attributes = new {
                        generation = claim.Generation,
                        observationCount = summary?.Observations?.Count ?? 0
                    }
                });

        /// <summary>
        /// Emits failed review summary generation.
        /// </summary>
        internal static void EmitFailed(
            TransformEventSink eventSink,
            Transform transform,
            TransformQueueClaim claim,
            Exception exception) =>
            eventSink?.Emit(
                TransformEventKinds.Review.Summary.Failed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    QueueItemId = claim.ItemId,
                    QueueAttempt = claim.Attempt,
                    Status = "failed",
                    Severity = "warning",
                    Summary = "Review summary generation failed.",
                    Reason = exception?.Message,
                    Attributes = new {
                        generation = claim.Generation,
                        exceptionType = exception?.GetType().Name
                    }
                });
    }

    /// <summary>
    /// Reports an invalid or incomplete generated review summary.
    /// </summary>
    internal sealed class TransformReviewSummaryException : Exception
    {
        /// <summary>
        /// Creates one review summary protocol failure.
        /// </summary>
        internal TransformReviewSummaryException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Character budget used by the pure review planner.
    /// </summary>
    internal sealed record TransformReviewPlanBudget(
        int MaxCharacters,
        int MaxLocations = int.MaxValue);

    /// <summary>
    /// Evidence attached to one review location.
    /// </summary>
    internal sealed record TransformReviewEvidenceInput(
        string Kind,
        string Id,
        string Role,
        string Status);

    /// <summary>
    /// One edit location supplied to edit-group review.
    /// </summary>
    internal sealed record TransformReviewLocationInput(
        string LocationId,
        string EditKey,
        string File,
        int Line,
        string Context,
        IReadOnlyList<TransformReviewEvidenceInput> Evidence,
        int? SourceOrdinal = null);

    /// <summary>
    /// One edit group and all locations that must be semantically reviewed.
    /// </summary>
    internal sealed record TransformReviewEditGroupInput(
        string EditGroupId,
        string ShapeName,
        string Removed,
        string Added,
        IReadOnlyList<TransformReviewLocationInput> Locations,
        IReadOnlyList<TransformReviewEvidenceInput> SharedEvidence = null);

    /// <summary>
    /// One bounded sequential review batch for a single edit group.
    /// </summary>
    internal sealed record TransformReviewBatch(
        string BatchId,
        string EditGroupId,
        int Index,
        string SharedContext,
        IReadOnlyList<TransformReviewLocationInput> Locations,
        string Prompt,
        int EstimatedCharacters,
        bool Oversized);

    /// <summary>
    /// Planned batches for one edit group.
    /// </summary>
    internal sealed record TransformReviewEditGroupPlan(
        string EditGroupId,
        int LocationCount,
        IReadOnlyList<TransformReviewBatch> Batches);

    /// <summary>
    /// Complete deterministic review plan for one target.
    /// </summary>
    internal sealed record TransformReviewPlan(
        string TargetId,
        int LocationCount,
        IReadOnlyList<TransformReviewEditGroupPlan> EditGroups);

    /// <summary>
    /// Aggregates one target evaluation's semantic-review diagnostics for final event emission.
    /// </summary>
    internal sealed class TransformReviewPassMetrics
    {
        internal int PatternBatchCount { get; set; }
        internal int IssueBatchCount { get; set; }
        internal int RejectedClaimCount { get; set; }
        internal int RepairCount { get; set; }
        internal int UnknownCount { get; set; }
        internal int ExceptionCount { get; set; }
        internal int DefaultPassCount { get; set; }
        internal int DefaultFailCount { get; set; }
        internal int DefaultUnknownCount { get; set; }
        internal int ContextFetchCount { get; set; }
        internal int ContextFetchCharacters { get; set; }
        internal int StaleBatchCount { get; set; }
        internal int FailedBatchCount { get; set; }
        internal TransformReviewPlan InitialIssuePlan { get; set; }
    }

    /// <summary>
    /// Builds deterministic edit-group-specific review batches without persistence or model calls.
    /// </summary>
    internal static class TransformReviewPlanBuilder
    {
        /// <summary>
        /// Builds a stable target review plan and includes every location exactly once.
        /// </summary>
        internal static TransformReviewPlan Build(
            string targetId,
            IReadOnlyList<TransformReviewEditGroupInput> editGroups,
            TransformReviewPlanBudget budget)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
            ArgumentNullException.ThrowIfNull(budget);
            var maxCharacters = Math.Max(1, budget.MaxCharacters);
            var maxLocations = Math.Max(1, budget.MaxLocations);
            var orderedEditGroups = (editGroups ?? [])
                .Where(editGroup => editGroup is not null)
                .OrderByDescending(editGroup => editGroup.Locations?.Count ?? 0)
                .ThenBy(editGroup => editGroup.EditGroupId, StringComparer.Ordinal)
                .ToList();
            ValidateInputs(orderedEditGroups);
            var editGroupPlans = new List<TransformReviewEditGroupPlan>();
            foreach (var editGroup in orderedEditGroups) {
                var shared = FormatSharedContext(editGroup);
                var batches = BuildEditGroupBatches(editGroup, shared, maxCharacters, maxLocations);
                editGroupPlans.Add(new TransformReviewEditGroupPlan(editGroup.EditGroupId, editGroup.Locations?.Count ?? 0, batches));
            }
            return new TransformReviewPlan(
                targetId,
                editGroupPlans.Sum(editGroup => editGroup.LocationCount),
                editGroupPlans);
        }

        /// <summary>
        /// Splits one edit group's ordered locations into complete context-bounded batches.
        /// </summary>
        private static IReadOnlyList<TransformReviewBatch> BuildEditGroupBatches(
            TransformReviewEditGroupInput editGroup,
            string sharedContext,
            int maxCharacters,
            int maxLocations)
        {
            var batches = new List<TransformReviewBatch>();
            var locations = (editGroup.Locations ?? [])
                .OrderBy(location => location.File, StringComparer.OrdinalIgnoreCase)
                .ThenBy(location => location.Line)
                .ThenBy(location => location.EditKey, StringComparer.Ordinal)
                .ThenBy(location => location.LocationId, StringComparer.Ordinal)
                .ToList();
            var pending = new List<TransformReviewLocationInput>();
            var pendingCharacters = sharedContext.Length;
            foreach (var location in locations) {
                var locationCharacters = "\n\n".Length + FormatLocationContext(location).Length;
                if (pending.Count > 0
                    && (pending.Count >= maxLocations || pendingCharacters + locationCharacters > maxCharacters)) {
                    batches.Add(CreateBatch(editGroup.EditGroupId, batches.Count, sharedContext, pending, pendingCharacters, maxCharacters));
                    pending = [];
                    pendingCharacters = sharedContext.Length;
                }
                pending.Add(location);
                pendingCharacters += locationCharacters;
                if (pending.Count == 1 && pendingCharacters > maxCharacters) {
                    batches.Add(CreateBatch(editGroup.EditGroupId, batches.Count, sharedContext, pending, pendingCharacters, maxCharacters));
                    pending = [];
                    pendingCharacters = sharedContext.Length;
                }
            }
            if (pending.Count > 0) {
                batches.Add(CreateBatch(editGroup.EditGroupId, batches.Count, sharedContext, pending, pendingCharacters, maxCharacters));
            }
            return batches;
        }

        /// <summary>
        /// Rejects ambiguous edit-group and location identities before batching.
        /// </summary>
        private static void ValidateInputs(IReadOnlyList<TransformReviewEditGroupInput> editGroups)
        {
            var editGroupIds = new HashSet<string>(StringComparer.Ordinal);
            var locationIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var editGroup in editGroups ?? []) {
                if (string.IsNullOrWhiteSpace(editGroup.EditGroupId) || !editGroupIds.Add(editGroup.EditGroupId)) {
                    throw new InvalidOperationException($"Review edit-group id `{editGroup.EditGroupId ?? "null"}` is missing or duplicated.");
                }
                if (string.IsNullOrWhiteSpace(editGroup.ShapeName)) {
                    throw new InvalidOperationException($"Review edit group `{editGroup.EditGroupId}` has no grouping shape.");
                }
                foreach (var location in editGroup.Locations ?? []) {
                    if (location is null || string.IsNullOrWhiteSpace(location.LocationId) || !locationIds.Add(location.LocationId)) {
                        throw new InvalidOperationException($"Review location id `{location?.LocationId ?? "null"}` is missing or duplicated.");
                    }
                }
            }
        }

        /// <summary>
        /// Creates one immutable batch and its exact serialized prompt projection.
        /// </summary>
        private static TransformReviewBatch CreateBatch(
            string editGroupId,
            int index,
            string sharedContext,
            IReadOnlyList<TransformReviewLocationInput> locations,
            int estimatedCharacters,
            int maxCharacters)
        {
            var prompt = string.Join("\n\n", new[] { sharedContext }
                .Concat(locations.Select(FormatLocationContext)));
            return new TransformReviewBatch(
                $"{editGroupId}:{index.ToString(CultureInfo.InvariantCulture)}",
                editGroupId,
                index,
                sharedContext,
                [.. locations],
                prompt,
                estimatedCharacters,
                estimatedCharacters > maxCharacters);
        }

        /// <summary>
        /// Formats metadata shared by every location in one edit-group batch.
        /// </summary>
        private static string FormatSharedContext(TransformReviewEditGroupInput editGroup)
        {
            var evidence = (editGroup.SharedEvidence ?? [.. (editGroup.Locations ?? []).SelectMany(location => location.Evidence ?? [])])
                .DistinctBy(item => (item.Kind, item.Id, item.Role, item.Status))
                .OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
                .Select(item => $"{item.Kind}:{item.Id}:{item.Role ?? "none"}:{item.Status ?? "none"}");
            return string.Join("\n", [
                $"Edit group: {editGroup.EditGroupId}",
                $"Shape: {editGroup.ShapeName}",
                $"Removed: {editGroup.Removed ?? "(none)"}",
                $"Added: {editGroup.Added ?? "(none)"}",
                $"Evidence: {(evidence.Any() ? string.Join(",", evidence) : "none")}"
            ]);
        }

        /// <summary>
        /// Formats the complete per-location context counted against packet budget.
        /// </summary>
        private static string FormatLocationContext(TransformReviewLocationInput location) =>
            string.Join("\n", [
                $"Location: {location.LocationId}",
                $"File: {location.File}:{location.Line.ToString(CultureInfo.InvariantCulture)}",
                $"Evidence: {FormatLocationEvidence(location.Evidence)}",
                location.Context ?? string.Empty
            ]);

        /// <summary>
        /// Formats evidence attached specifically to one review location.
        /// </summary>
        private static string FormatLocationEvidence(IReadOnlyList<TransformReviewEvidenceInput> evidence) =>
            evidence is { Count: > 0 }
                ? string.Join(",", evidence
                    .OrderBy(item => item.Kind, StringComparer.Ordinal)
                    .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
                    .Select(item => $"{item.Kind}:{item.Id}:{item.Role ?? "none"}:{item.Status ?? "none"}"))
                : "none";
    }

    /// <summary>
    /// Adapts persisted issue rows and edit-group correlations into pure sequential review plans.
    /// Pattern review intentionally remains on its existing requirement lifecycle because its claim envelope cannot
    /// safely share row-scoped batching without schema and lifecycle changes.
    /// </summary>
    internal static class TransformIssueReviewPlanAdapter
    {
        /// <summary>
        /// Synthetic family used for issue rows without deterministic edit correlation.
        /// </summary>
        internal const string UnmatchedEditGroupId = "issue-review-unmatched";

        /// <summary>
        /// Builds an edit-group-oriented plan that assigns every pending issue row to exactly one batch location.
        /// </summary>
        internal static TransformReviewPlan Build(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<EditGroup> editGroups,
            TransformCorrelationReport correlation,
            TransformReviewPlanBudget budget)
        {
            ArgumentNullException.ThrowIfNull(capture, nameof(capture));
            ArgumentNullException.ThrowIfNull(budget, nameof(budget));
            var targetEditGroups = (editGroups ?? [])
                .Select(editGroup => editGroup with {
                    Edits = [.. (editGroup.Edits ?? []).Where(edit => string.Equals(edit.ScopeId, capture.TargetId, StringComparison.OrdinalIgnoreCase))]
                })
                .Where(editGroup => editGroup.Edits.Count > 0)
                .ToDictionary(editGroup => editGroup.Id, StringComparer.Ordinal);
            var targetEdges = (correlation?.Edges ?? [])
                .Where(edge => string.Equals(edge.TargetId, capture.TargetId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var assignments = (capture.Rows ?? [])
                .Where(row => row.Status is TransformIssueEvidenceStatuses.Unverified
                    && row.ReviewMode is not TransformReviewModes.Semantic)
                .Select(row => {
                    // A row can correlate with several edits, but the durable claim schema can close it only once.
                    // Bind it to the first stable edit group and retain every correlated edit in its location context.
                    var edges = targetEdges
                        .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal)
                            && IssueIdentityMatches(row, edge.EvidenceId)
                            && targetEditGroups.ContainsKey(edge.EditGroupId))
                        .OrderBy(edge => edge.File, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(edge => edge.PostFixLine)
                        .ThenBy(edge => edge.EditKey, StringComparer.Ordinal)
                        .ThenBy(edge => edge.EditGroupId, StringComparer.Ordinal)
                        .ToList();
                    return (Row: row, Edges: edges, Primary: edges.FirstOrDefault());
                })
                .ToList();
            var inputs = new List<TransformReviewEditGroupInput>();
            foreach (var group in assignments
                .GroupBy(assignment => assignment.Primary?.EditGroupId ?? UnmatchedEditGroupId, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)) {
                targetEditGroups.TryGetValue(group.Key, out var editGroup);
                var sharedEvidence = targetEdges
                    .Where(edge => string.Equals(edge.EditGroupId, group.Key, StringComparison.Ordinal))
                    .Select(ToEvidenceInput)
                    .Distinct()
                    .ToList();
                inputs.Add(new TransformReviewEditGroupInput(
                    group.Key,
                    editGroup?.ShapeName ?? CodeShapeNames.Syntactic,
                    editGroup?.BeforeShape,
                    editGroup?.AfterShape,
                    [.. group.Select(assignment => ToLocationInput(assignment.Row, assignment.Primary, assignment.Edges))],
                    sharedEvidence));
            }
            return TransformReviewPlanBuilder.Build(capture.TargetId, inputs, budget);
        }

        /// <summary>
        /// Creates the existing row-scoped request envelope for one planned edit-group batch.
        /// </summary>
        internal static TransformIssueReviewRequest CreateRequest(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            TransformReviewBatch batch)
        {
            ArgumentNullException.ThrowIfNull(batch, nameof(batch));
            var rowOrdinals = batch.Locations
                .Select(location => location.SourceOrdinal)
                .Where(ordinal => ordinal.HasValue)
                .Select(ordinal => ordinal.Value)
                .Distinct()
                .OrderBy(ordinal => ordinal)
                .ToList();
            return TransformIssueEvidence.CreateReviewRequest(capture, currentDiffs, rowOrdinals);
        }

        /// <summary>
        /// Returns whether an issue row has the persisted identity referenced by a correlation edge.
        /// </summary>
        private static bool IssueIdentityMatches(TransformIssueEvidenceRow row, string evidenceId) =>
            !string.IsNullOrWhiteSpace(evidenceId)
                && (string.Equals(row?.IssueId, evidenceId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row?.Fingerprint, evidenceId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Converts one persisted evidence edge into shared planner metadata.
        /// </summary>
        private static TransformReviewEvidenceInput ToEvidenceInput(TransformEvidenceEdge edge) =>
            new(edge.EvidenceKind, edge.EvidenceId, edge.EvidenceRole, edge.Status);

        /// <summary>
        /// Converts one issue row into a single planner location bound to its primary edit group.
        /// </summary>
        private static TransformReviewLocationInput ToLocationInput(
            TransformIssueEvidenceRow row,
            TransformEvidenceEdge primary,
            IReadOnlyList<TransformEvidenceEdge> edges)
        {
            var correlations = edges is { Count: > 0 }
                ? string.Join(",", edges.Select(edge => $"{edge.TargetId}:{edge.EditGroupId}:{edge.EditKey}").Distinct())
                : "none";
            var context = string.Join("\n", [
                $"Issue row: {row.Ordinal.ToString(CultureInfo.InvariantCulture)}",
                $"Diagnostic: {row.Code ?? row.IssueId ?? row.Fingerprint ?? "issue"}",
                $"Message: {row.Message ?? "none"}",
                $"Correlated edits: {correlations}"
            ]);
            return new TransformReviewLocationInput(
                $"issue-row:{row.Ordinal.ToString(CultureInfo.InvariantCulture)}",
                primary?.EditKey ?? $"issue-row:{row.Ordinal.ToString(CultureInfo.InvariantCulture)}",
                row.FilePath ?? primary?.File ?? "unknown-file",
                row.StartLine ?? primary?.PostFixLine ?? 0,
                context,
                [],
                row.Ordinal);
        }
    }

    /// <summary>
    /// Runs read-only pattern review for evidence requirements that deterministic evidence cannot settle.
    /// </summary>
    internal static class TransformPatternReviewAgent
    {
        /// <summary>
        /// System prompt that constrains the reviewer to read-only evidence reporting.
        /// </summary>
        private const string PatternReviewSystemPrompt = """
            You are reviewing source-code transform evidence.

            Your job is to inspect requested semantic pattern evidence requirements and submit structured
            review claims by calling `compose-report-pattern-review-evidence`.

            The host provides a default review package with rows, groups, changed-file manifest, and
            anchored diffs. Decide from that package first. Use optional tools only for explicitly spilled
            diffs or a specific row/group ambiguity that the package cannot answer. Prefer `unknown` over
            broad investigation.

            Use read-only tools only when the review package is genuinely insufficient: search with glob/rg
            only inside packet files or explicit additional-context paths, and inspect files with view only near named
            rows/anchors. Do not edit
            files, do not run shell commands, do not delegate, and do not ask the user directly. Your prose
            is advisory only; only claims reported through the tool can affect transform decisions.

            Claim rules:
            - Submit one or more claims. A claim may cover multiple requirementIds only when the cited evidence applies to every requirement in that claim.
            - Use `satisfied` when cited evidence shows the semantic pattern criteria are met.
            - Use `violated` when cited evidence shows the semantic ensure criteria are missing or the semantic forbid criteria remain.
            - Use `unverified` when you cannot justify a satisfied/violated claim from the available evidence.
            - Every claim must explicitly enumerate the `requirementIds` it covers. Do not imply coverage for requirements or locations you did not name.
            - For `satisfied` and `violated`, report concrete semantic locations in `observations` when the claim says a find, ensure, or forbid pattern is present.
            - Each observation must cite a canonical diff span in `evidenceSpan`; use `basis` = `before` for removed/source evidence, `after` for added/current replacement evidence, and `diff` for mixed evidence.
            - Use claim-level `evidenceSpans` only for supporting citations that are not themselves semantic matches.
            - Absence and non-applicability claims may omit observations, but they must include `reviewedScope` with `complete=true`, reviewed files/globs/symbols/searches, and a scope-aware rationale.
            - Use multiple evidence spans for sparsely located evidence. Do not stitch separated diff lines into one quote.
            """;

        /// <summary>
        /// Runs one fresh read-only review session for a pattern-review request.
        /// </summary>
        internal static async Task<IReadOnlyList<TransformPatternReviewClaim>> RunPatternReviewAsync(
            ICopilotSessionHost client,
            TransformTarget target,
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            int pass = 0,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            string queueItemId = null,
            int? queueAttempt = null,
            Action<string> onActivityChanged = null,
            Action<AgentPolicyEvent> onPolicyEvent = null,
            ContextMetricsTracker contextMetricsTracker = null,
            TransformEventSink eventSink = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(assessment, nameof(assessment));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var reportedClaims = new List<TransformPatternReviewClaim>();
            var sessionId = $"transform_reviewer_{Guid.NewGuid():N}";
            var policyHooks = PolicyEnforcer.CreateHooks(
                TransformExecutionPolicy.WithTransformContextAccess(
                    TransformExecutionPolicy.FromTransform(
                        target.Root,
                        target,
                        readOnly: true),
                    target.Root,
                    sessionId,
                    client.ProtectedDirectories),
                logger,
                onPolicyEvent);
            var activityHook = TransformHooks.CreateActivityHook(onActivityChanged);
            var toolAuditHook = TransformHooks.CreateEditToolHooks(
                target,
                eventSink,
                pass);
            await using var session = await client.CreateOrResumeSessionAsync(
                sessionId: sessionId,
                resumeSession: false,
                systemMessage: PatternReviewSystemPrompt,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: new CopilotSessionCapabilities {
                    AvailableTools = CopilotTools.Profiles.ReadOnly
                },
                tools: [
                    TransformReviewTools.GetReportPatternReviewEvidenceTool(
                        request,
                        assessment,
                        currentDiffs,
                        claims => reportedClaims.AddRange(claims ?? []))
                ],
                hooks: PolicyEnforcer.MergeHooks(policyHooks, toolAuditHook, activityHook),
                enableStreaming: true,
                logger: logger,
                cancellationToken: cancellationToken);
            var promptContextArtifacts =
                new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var prompt = BuildPatternReviewPrompt(
                target,
                assessment,
                request,
                currentDiffs,
                target.Root.ContextDirectory,
                promptContextArtifacts);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: TransformAgentPromptKinds.Reviewer,
                sessionId: sessionId,
                systemPrompt: PatternReviewSystemPrompt,
                prompt: prompt,
                model: model,
                reasoningEffort: reasoningEffort,
                queueItemId: queueItemId,
                queueAttempt: queueAttempt,
                pass: pass,
                promptContextArtifacts: promptContextArtifacts);
            var response = await session.SendAsync(
                prompt: prompt,
                onSessionEvent: evt => {
                    contextMetricsTracker?.Observe(evt);
                    TransformPromptSupport.EmitSessionEvent(
                        eventSink,
                        target,
                        evt,
                        queueItemId,
                        queueAttempt,
                        pass);
                },
                cancellationToken: cancellationToken);
            if (!response.Success) {
                throw new InvalidOperationException(
                    $"Pattern reviewer did not complete successfully: {response.ErrorMessage}");
            }
            if (reportedClaims.Count == 0) {
                throw new InvalidOperationException("Pattern reviewer did not report evidence claims.");
            }
            return reportedClaims;
        }

        /// <summary>
        /// Builds the reviewer-facing request prompt.
        /// </summary>
        internal static string BuildPatternReviewPrompt(
            TransformTarget target,
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string promptContextDirectory,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts = null)
        {
            TransformPromptSupport.EnsurePromptContextDirectory(promptContextDirectory);
            var requirementIds = new HashSet<string>(request.RequirementIds ?? [], StringComparer.OrdinalIgnoreCase);
            var lines = new List<string> {
                $"Review request `{request.RequestId}` for target `{target.Id}`.",
                string.Empty,
                "Report tool arguments:",
                $"- requestId: {request.RequestId}",
                $"- evidenceAssessmentId: {request.EvidenceAssessmentId}",
                $"- inputHash: {request.InputHash}",
                string.Empty,
                "Requirements:"
            };
            lines.AddRange((assessment.Requirements ?? [])
                .Where(requirement => requirementIds.Contains(requirement.RequirementId))
                .OrderBy(requirement => requirement.Ordinal)
                .Select(requirement => string.Join("\n", [
                    $"- requirementId: {requirement.RequirementId}",
                    $"  pattern: {requirement.PatternId}/{requirement.Form}",
                    $"  role: {requirement.PatternRole}/{requirement.FormRole}",
                    $"  status: {requirement.Status}",
                    $"  basis: {requirement.Basis ?? "none"}",
                    $"  question: {requirement.Question ?? requirement.Summary ?? "none"}",
                    $"  reason: {requirement.Reason ?? "none"}"
                ])));
            lines.Add(string.Empty);
            lines.Add("Canonical current diffs:");
            lines.Add(BuildPatternReviewDiffSummary(
                currentDiffs,
                promptContextDirectory,
                contextArtifacts));
            lines.Add(string.Empty);
            lines.Add("Call `compose-report-pattern-review-evidence` after any read-only investigation needed. If the tool returns a citation error, correct only the rejected evidence spans and call the tool again in this same review session.");
            lines.Add("Use `requirementIds` on each claim. You may group requirements only when one piece of evidence genuinely covers the whole group; otherwise submit separate claims or leave some requirements for later.");
            lines.Add("Use `observations` for concrete semantic pattern locations and `evidenceSpans` for supporting citations. Use `reviewedScope` with complete=true for absence or non-applicability evidence without locations. Cite only the shown `diffId` and copy the exact anchor labels printed at the start of changed lines in the anchored diff projection. Anchors not printed in that projection are invalid. Do not cite file paths, context artifact paths, hashes, sides, or copied quote text.");
            return string.Join("\n", lines).TrimEnd();
        }

        /// <summary>
        /// Builds canonical diff file references for reviewer grounding.
        /// </summary>
        private static string BuildPatternReviewDiffSummary(
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string promptContextDirectory,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts)
        {
            if (currentDiffs is null || currentDiffs.Count == 0) {
                return "- none";
            }
            var builder = new StringBuilder();
            foreach (var diff in currentDiffs.OrderBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)) {
                var diffId = TransformEvidenceAssessmentEngine.CreatePatternReviewDiffId(diff);
                builder.AppendLine($"- diffId: {diffId ?? "none"}");
                builder.AppendLine($"  file: {diff.FilePath} (display only; do not cite file paths)");
                builder.AppendLine($"  changeType: {diff.ChangeType}");
                builder.AppendLine($"  lines: +{diff.AddedLineCount}/-{diff.DeletedLineCount}");
                if (!string.IsNullOrWhiteSpace(diff.RawPatch)) {
                    var projection = TransformEvidenceAssessmentEngine.FormatPatternReviewDiffProjection(diff);
                    builder.AppendLine("  anchoredDiff:");
                    builder.AppendLine(TransformReviewFormatting.IndentPatch(TransformPromptSupport.FormatPromptContextFileReference(
                        projection,
                        promptContextDirectory,
                        TransformPromptSupport.BuildContentAddressedPromptContextFileName(
                            "review-diffs",
                            "pattern-review-diff-projection",
                            projection,
                            "patch"),
                        "canonical anchored diff projection",
                        "Read the full projection before making satisfied/violated claims. Cite its diffId and changed-line anchors only.",
                        "Pattern review diff",
                        contextArtifacts)));
                }
            }
            return builder.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Runs read-only semantic review for unresolved issue evidence rows.
    /// </summary>
    internal static class TransformIssueReviewAgent
    {
        /// <summary>
        /// System prompt that constrains the issue reviewer to read-only evidence reporting.
        /// </summary>
        private const string IssueReviewSystemPrompt = """
            You are reviewing whether imported diagnostic issues were fixed by a source-code transform.

            Your job is to inspect grouped issue rows and report structured review claims through
            `compose-report-issue-review-evidence`. You may call the tool more than once; the host tracks
            remaining rows and owns completion.

            Use read-only tools when needed: search with glob/rg and inspect files with view. Do not edit
            files, do not run shell commands, do not delegate, and do not ask the user directly. Your prose
            is advisory only; only claims reported through the tool can affect transform decisions.

            Verdict rules:
            - Use the fewest claims that preserve correctness. A claim verdict is the default for its rowGroundings; set a rowGrounding verdict only for an explicit location exception. Every row must still have its own rowGrounding binding, because the current claim ledger has no implicit batch coverage.
            - Treat the supplied edit-group id as the host-owned family assignment for every row in the batch. Do not regroup rows or invent another family id.
            - Use `pass` only when concrete cited evidence directly explains why the diagnostic is fixed.
            - Use `fail` only when concrete cited evidence directly shows the diagnostic remains unfixed.
            - Use `unknown` when the evidence is incomplete, indirect, speculative, or unavailable.
            - Prefer provided `groundingCandidateId` values in rowGrounding `groundingRefs`; they are already grounded to exact diff anchors.
            - Define raw grounding locations only when no grounding candidate fits. Each raw grounding location must cite only a shown `diffId` and anchor labels copied exactly from the start of changed lines in the anchored diff projection.
            - Each rowGrounding must include rowOrdinal, verdict, groundingRefs, primaryGroundingRef, and explanation. Use empty groundingRefs only for `unknown`.
            - Anchors not printed in that projection are invalid; do not invent, renumber, or infer anchors from source line numbers.
            - Do not cite file paths, context artifact paths, hashes, sides, roles, or copied quote text.
            - Deleted-line anchors can substantiate `pass` when they show bad code was removed; they cannot substantiate `fail`.
            - If evidence is non-contiguous, cite it as multiple grounding locations instead of one combined span.
            - Do not use numeric confidence scores.
            """;

        /// <summary>
        /// Runs one fresh read-only semantic issue-review session.
        /// </summary>
        internal static async Task<IReadOnlyList<TransformIssueReviewClaim>> RunIssueReviewAsync(
            ICopilotSessionHost client,
            TransformTarget target,
            TransformIssueEvidenceCapture issueEvidence,
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            TransformReviewBatch reviewBatch = null,
            int pass = 0,
            string model = null,
            ReasoningEffort? reasoningEffort = null,
            string queueItemId = null,
            int? queueAttempt = null,
            Action<string> onActivityChanged = null,
            Action<AgentPolicyEvent> onPolicyEvent = null,
            Action<TransformIssueReviewPackage> onPackageCreated = null,
            Action<TransformIssueReviewAnchoredDiffFetch> onAnchoredDiffFetch = null,
            Action<IReadOnlyList<TransformIssueReviewClaim>> onClaimsRejected = null,
            ContextMetricsTracker contextMetricsTracker = null,
            TransformEventSink eventSink = null,
            ILogger logger = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(client, nameof(client));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(issueEvidence, nameof(issueEvidence));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var reportedClaims = new List<TransformIssueReviewClaim>();
            var rejectedClaims = new List<TransformIssueReviewClaim>();
            var sessionId = $"transform_issue_reviewer_{Guid.NewGuid():N}";
            var policyHooks = PolicyEnforcer.CreateHooks(
                TransformExecutionPolicy.WithTransformContextAccess(
                    TransformExecutionPolicy.FromTransform(
                        target.Root,
                        target,
                        readOnly: true),
                    target.Root,
                    sessionId,
                    client.ProtectedDirectories),
                logger,
                onPolicyEvent);
            var activityHook = TransformHooks.CreateActivityHook(onActivityChanged);
            var toolAuditHook = TransformHooks.CreateEditToolHooks(
                target,
                eventSink,
                pass);
            await using var session = await client.CreateOrResumeSessionAsync(
                sessionId: sessionId,
                resumeSession: false,
                systemMessage: IssueReviewSystemPrompt,
                model: model,
                reasoningEffort: reasoningEffort,
                capabilities: new CopilotSessionCapabilities {
                    AvailableTools = CopilotTools.Profiles.ReadOnly
                },
                tools: [
                    TransformReviewTools.GetListIssueReviewChangedFilesTool(
                        request,
                        issueEvidence,
                        currentDiffs,
                        target.WorkspaceDirectory,
                        target.ProjectPath),
                    TransformReviewTools.GetIssueReviewAnchoredDiffTool(
                        request,
                        currentDiffs,
                        onAnchoredDiffFetch),
                    TransformReviewTools.GetReportIssueReviewEvidenceTool(
                        request,
                        issueEvidence,
                        currentDiffs,
                        claims => reportedClaims.AddRange(claims ?? []),
                        claims => {
                            rejectedClaims.AddRange(claims ?? []);
                            onClaimsRejected?.Invoke(claims ?? []);
                        })
                ],
                hooks: PolicyEnforcer.MergeHooks(policyHooks, toolAuditHook, activityHook),
                enableStreaming: true,
                logger: logger,
                cancellationToken: cancellationToken);
            var reviewPackage = TransformIssueReviewPackageBuilder.Build(
                target,
                issueEvidence,
                request,
                currentDiffs,
                target.Root.ContextDirectory,
                contextMetricsTracker?.Snapshot());
            onPackageCreated?.Invoke(reviewPackage);
            var prompt = BuildIssueReviewPrompt(
                target,
                issueEvidence,
                request,
                currentDiffs,
                target.Root.ContextDirectory,
                reviewPackage,
                reviewBatch);
            TransformPromptSupport.EmitPromptSentEvent(
                eventSink,
                target,
                promptKind: TransformAgentPromptKinds.Reviewer,
                sessionId: sessionId,
                systemPrompt: IssueReviewSystemPrompt,
                prompt: prompt,
                model: model,
                reasoningEffort: reasoningEffort,
                queueItemId: queueItemId,
                queueAttempt: queueAttempt,
                pass: pass,
                promptContextArtifacts: reviewPackage.ContextArtifacts);
            var response = await session.SendAsync(
                prompt: prompt,
                onSessionEvent: evt => {
                    contextMetricsTracker?.Observe(evt);
                    TransformPromptSupport.EmitSessionEvent(
                        eventSink,
                        target,
                        evt,
                        queueItemId,
                        queueAttempt,
                        pass);
                },
                cancellationToken: cancellationToken);
            if (!response.Success) {
                throw new InvalidOperationException(
                    $"Issue reviewer did not complete successfully: {response.ErrorMessage}");
            }
            if (reportedClaims.Count == 0 && rejectedClaims.Count == 0) {
                throw new InvalidOperationException("Issue reviewer did not report evidence claims.");
            }
            AddMissingIssueReviewClaims(request, reportedClaims);
            return reportedClaims;
        }

        /// <summary>
        /// Converts rows omitted after a partial report into explicit unknown claims so each location is presented once.
        /// </summary>
        private static void AddMissingIssueReviewClaims(
            TransformIssueReviewRequest request,
            ICollection<TransformIssueReviewClaim> claims)
        {
            var reportedRows = (claims ?? [])
                .SelectMany(claim => claim.RowOrdinals ?? [])
                .ToHashSet();
            var missingRows = (request.RowOrdinals ?? [])
                .Where(rowOrdinal => !reportedRows.Contains(rowOrdinal))
                .OrderBy(rowOrdinal => rowOrdinal)
                .ToList();
            if (missingRows.Count == 0) {
                return;
            }
            const string explanation = "The reviewer did not submit an accepted claim for this row in its assigned edit-group batch.";
            claims.Add(new TransformIssueReviewClaim {
                ClaimId = $"{request.RequestId}_claim_incomplete",
                RequestId = request.RequestId,
                CaptureId = request.CaptureId,
                InputHash = request.InputHash,
                RowOrdinals = missingRows,
                Verdict = TransformReviewVerdicts.Unknown,
                RowGroundings = [.. missingRows.Select(rowOrdinal => new TransformIssueReviewRowGrounding {
                    RowOrdinal = rowOrdinal,
                    Verdict = TransformReviewVerdicts.Unknown,
                    GroundingLocationIds = [],
                    Explanation = explanation
                })],
                Explanation = explanation
            });
        }

        /// <summary>
        /// Builds the reviewer-facing issue request prompt.
        /// </summary>
        internal static string BuildIssueReviewPrompt(
            TransformTarget target,
            TransformIssueEvidenceCapture issueEvidence,
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string promptContextDirectory,
            TransformIssueReviewPackage reviewPackage = null,
            TransformReviewBatch reviewBatch = null)
        {
            TransformPromptSupport.EnsurePromptContextDirectory(promptContextDirectory);
            reviewPackage ??= TransformIssueReviewPackageBuilder.Build(
                target,
                issueEvidence,
                request,
                currentDiffs,
                promptContextDirectory,
                contextMetrics: null);
            var rowOrdinals = new HashSet<int>(request.RowOrdinals ?? []);
            var lines = new List<string> {
                $"Issue review request `{request.RequestId}` for target `{target.Id}`.",
                $"Batch `{request.BatchId}` is bound to snapshot `{request.SnapshotId}`.",
                $"This bounded request includes {(request.RowOrdinals?.Count ?? 0).ToString(CultureInfo.InvariantCulture)} row(s); do not review rows outside this batch.",
                string.Empty,
                "Report tool arguments:",
                $"- requestId: {request.RequestId}",
                $"- captureId: {request.CaptureId}",
                $"- inputHash: {request.InputHash}",
                string.Empty
            };
            if (reviewBatch is not null) {
                lines.Add("Edit-group-oriented batch context:");
                lines.Add(reviewBatch.Prompt);
                lines.Add("The edit-group id above is the host-owned review family for every row in this request.");
                lines.Add(string.Empty);
            }
            lines.Add("Issue groups:");
            lines.AddRange((request.Groups ?? [])
                .OrderBy(group => group.GroupId, StringComparer.OrdinalIgnoreCase)
                .Select(group => string.Join("\n", [
                    $"- groupId: {group.GroupId}",
                    $"  rowOrdinals: {string.Join(", ", group.RowOrdinals ?? [])}",
                    $"  sampleRowOrdinals: {string.Join(", ", group.SampleRowOrdinals ?? [])}",
                    $"  summary: {group.Summary ?? "none"}"
                ])));
            lines.Add(string.Empty);
            lines.AddRange([
                "Issue rows:"
            ]);
            lines.AddRange((issueEvidence.Rows ?? [])
                .Where(row => rowOrdinals.Contains(row.Ordinal))
                .OrderBy(row => row.Ordinal)
                .Select(row => string.Join("\n", [
                    $"- rowOrdinal: {row.Ordinal}",
                    $"  issue: {row.Code ?? row.IssueId ?? row.Fingerprint ?? "issue"}",
                    $"  diagnosticLocation: {row.FilePath}:{TransformIssueEvidencePresentation.FormatSpan(row)}",
                    $"  message: {row.Message ?? "none"}",
                    $"  ledgerStatus: {row.Status}",
                    $"  ledgerReason: {row.Reason ?? "none"}"
                ])));
            lines.Add(string.Empty);
            lines.Add("Host-owned grounding candidates:");
            lines.Add(BuildIssueReviewGroundingCandidateSummary(request));
            lines.Add(string.Empty);
            lines.Add(reviewPackage?.PromptSection ?? "Review package: unavailable; use bounded tools only for specific grounding gaps.");
            lines.Add(string.Empty);
            lines.Add("Use the review package as the default and authoritative context. Do not call tools for routine changed-file or diff discovery. Use `compose-get-issue-review-anchored-diff` only when the package omits the needed diff or leaves a specific row/group ambiguous. Use `compose-list-issue-review-changed-files` only if the package manifest is insufficient to identify an already relevant diff. If context is still insufficient, submit `unknown` for those rows instead of broad investigation.");
            lines.Add("The claim-level verdict may be the batch default and a rowGrounding verdict may override it for an explicit location exception. The adapter must still enumerate every rowGrounding because implicit default coverage cannot be persisted by the current claim schema.");
            lines.Add("Call `compose-report-issue-review-evidence` after any targeted read-only investigation needed. Continue until the tool reports no remaining rows, or submit `unknown` for rows that cannot be substantiated.");
            return string.Join("\n", lines).TrimEnd();
        }

        /// <summary>
        /// Builds reviewer-facing grounding candidate ids that are already resolved by the host.
        /// </summary>
        private static string BuildIssueReviewGroundingCandidateSummary(TransformIssueReviewRequest request)
        {
            if (request?.GroundingCandidates is not { Count: > 0 }) {
                return "- none";
            }
            var lines = new List<string>();
            foreach (var candidate in request.GroundingCandidates
                .OrderBy(candidate => candidate.RowOrdinal)
                .ThenBy(candidate => candidate.GroundingCandidateId, StringComparer.OrdinalIgnoreCase)) {
                var location = candidate.Location;
                lines.Add($"- groundingCandidateId: {candidate.GroundingCandidateId}");
                lines.Add($"  rowOrdinal: {candidate.RowOrdinal}");
                lines.Add($"  relation: {candidate.Relation ?? "unknown"}");
                lines.Add($"  file: {location?.FilePath ?? "unknown"}");
                lines.Add($"  lines: {FormatCandidateLines(location)}");
                lines.Add($"  diffSide: {location?.DiffSide ?? "unknown"}");
                lines.Add($"  summary: {candidate.Summary ?? "none"}");
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Formats candidate line range for prompts.
        /// </summary>
        private static string FormatCandidateLines(TransformIssueGroundingLocation location)
        {
            if (location?.StartLine is not > 0) {
                return "unknown";
            }
            return location.EndLine is > 0 && location.EndLine != location.StartLine
                ? $"{location.StartLine}-{location.EndLine}"
                : location.StartLine.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Shared text formatting used by semantic-review prompts.
    /// </summary>
    internal static class TransformReviewFormatting
    {
        /// <summary>
        /// Indents patch text while normalizing carriage-return line endings.
        /// </summary>
        internal static string IndentPatch(string text) =>
            string.Join("\n", (text ?? string.Empty).Split('\n').Select(line => $"    {line.TrimEnd('\r')}"));
    }

    /// <summary>
    /// Stable identity helpers for semantic-review artifacts.
    /// </summary>
    internal static class TransformReviewIds
    {
        /// <summary>
        /// Creates the canonical 16-character lowercase SHA-256 prefix used by review ids.
        /// </summary>
        internal static string ShortHash(string value) =>
            HashUtils.GetSha256Hex(value)[..16];
    }

    /// <summary>
    /// Reviewer-reported pattern-review claim statuses.
    /// </summary>
    internal static class TransformReviewClaimStatuses
    {
        /// <summary>
        /// Reviewed requirement is satisfied.
        /// </summary>
        internal const string Satisfied = "satisfied";

        /// <summary>
        /// Reviewed requirement is violated.
        /// </summary>
        internal const string Violated = "violated";

        /// <summary>
        /// Review could not determine the requirement state.
        /// </summary>
        internal const string Unverified = "unverified";
    }

    /// <summary>
    /// Mechanical validation statuses for reviewer pattern-review claims.
    /// </summary>
    internal static class TransformReviewClaimValidationStatuses
    {
        /// <summary>
        /// Claim failed mechanical grounding validation.
        /// </summary>
        internal const string Rejected = "rejected";

        /// <summary>
        /// Claim passed mechanical grounding validation.
        /// </summary>
        internal const string Accepted = "accepted";
    }

    /// <summary>
    /// In-pass adaptive item budget shared by semantic review packet builders.
    /// </summary>
    internal sealed class TransformReviewBatchBudgetState
    {
        /// <summary>
        /// Current maximum items allowed in the next review packet.
        /// </summary>
        private int maxItems;

        /// <summary>
        /// Initializes a new instance of the <see cref="TransformReviewBatchBudgetState"/> class.
        /// </summary>
        internal TransformReviewBatchBudgetState(int initialItems, int minItems, int maxItems, int growthStep)
        {
            MinItems = Math.Max(1, minItems);
            MaxItems = Math.Max(MinItems, maxItems);
            GrowthStep = Math.Max(1, growthStep);
            this.maxItems = Math.Clamp(initialItems, MinItems, MaxItems);
        }

        /// <summary>
        /// Minimum item count allowed after context pressure.
        /// </summary>
        internal int MinItems { get; }

        /// <summary>
        /// Maximum item count allowed after successful low-pressure reviews.
        /// </summary>
        internal int MaxItems { get; }

        /// <summary>
        /// Item count growth step after low-pressure reviews.
        /// </summary>
        internal int GrowthStep { get; }

        /// <summary>
        /// Current item cap for the next review packet.
        /// </summary>
        internal int MaxItemsPerPacket => maxItems;

        /// <summary>
        /// Updates the next packet budget from shared context-pressure signals.
        /// </summary>
        internal void Observe(ContextMetricsSnapshot afterReview, int unknownClaimCount, bool hasAdditionalContext)
        {
            var usageHigh = afterReview?.UsageRatio is >= 0.70
                || afterReview?.LastInputTokens is > 0 && afterReview.PromptTokenLimit is > 0
                    && afterReview.LastInputTokens.Value / (double)afterReview.PromptTokenLimit.Value >= 0.70;
            var contextPressure = usageHigh || hasAdditionalContext || unknownClaimCount > 0;
            if (contextPressure) {
                maxItems = Math.Max(MinItems, maxItems / 2);
                return;
            }
            if ((afterReview?.UsageRatio ?? 0) < 0.50) {
                maxItems = Math.Min(MaxItems, maxItems + GrowthStep);
            }
        }
    }

    /// <summary>
    /// Minimal review modes shown by evidence surfaces.
    /// </summary>
    internal static class TransformReviewModes
    {
        /// <summary>
        /// Review uses host-derived deterministic evidence.
        /// </summary>
        internal const string Deterministic = "deterministic";

        /// <summary>
        /// Review uses semantic agent assessment.
        /// </summary>
        internal const string Semantic = "semantic";
    }

    /// <summary>
    /// Minimal review verdict vocabulary.
    /// </summary>
    internal static class TransformReviewVerdicts
    {
        /// <summary>
        /// Reviewed issue row is resolved.
        /// </summary>
        internal const string Pass = "pass";

        /// <summary>
        /// Reviewed issue row remains unresolved.
        /// </summary>
        internal const string Fail = "fail";

        /// <summary>
        /// Review could not determine the issue row outcome.
        /// </summary>
        internal const string Unknown = "unknown";

        /// <summary>
        /// Normalizes review verdict vocabulary without assigning a fallback.
        /// </summary>
        internal static string Normalize(string verdict)
        {
            if (string.Equals(verdict, Pass, StringComparison.OrdinalIgnoreCase)) {
                return Pass;
            }
            if (string.Equals(verdict, Fail, StringComparison.OrdinalIgnoreCase)) {
                return Fail;
            }
            if (string.Equals(verdict, Unknown, StringComparison.OrdinalIgnoreCase)) {
                return Unknown;
            }
            return null;
        }
    }

    /// <summary>
    /// One semantic issue-review request for unresolved issue evidence rows.
    /// </summary>
    internal sealed record TransformIssueReviewRequest
    {
        /// <summary>
        /// Stable identifier for the bounded row batch under review.
        /// </summary>
        public string BatchId { get; init; }

        /// <summary>
        /// Stable identifier for the current diff citation surface used by this request.
        /// </summary>
        public string SnapshotId { get; init; }

        /// <summary>
        /// Stable semantic review request identifier.
        /// </summary>
        public string RequestId { get; init; }

        /// <summary>
        /// Issue evidence capture reviewed by this request.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Target whose issue rows are under review.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Hash of the issue rows and diff citation surface supplied to the reviewer.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Hash of the bounded row ordinal set in this request.
        /// </summary>
        public string RowOrdinalsHash { get; init; }

        /// <summary>
        /// Issue evidence row ordinals included in this bounded request.
        /// </summary>
        public IReadOnlyList<int> RowOrdinals { get; init; } = [];

        /// <summary>
        /// Grouped issue rows that may share review context.
        /// </summary>
        public IReadOnlyList<TransformIssueReviewGroup> Groups { get; init; } = [];

        /// <summary>
        /// Host-owned grounding candidates that reviewers can cite by id instead of raw diff anchors.
        /// </summary>
        public IReadOnlyList<TransformIssueGroundingCandidate> GroundingCandidates { get; init; } = [];
    }

    /// <summary>
    /// One host-owned candidate diff location that may substantiate an issue row.
    /// </summary>
    internal sealed record TransformIssueGroundingCandidate
    {
        /// <summary>
        /// Stable identifier reviewers use to cite this candidate.
        /// </summary>
        public string GroundingCandidateId { get; init; }

        /// <summary>
        /// Issue evidence row this candidate may substantiate.
        /// </summary>
        public int RowOrdinal { get; init; }

        /// <summary>
        /// Structural relationship between the issue row and candidate.
        /// </summary>
        public string Relation { get; init; }

        /// <summary>
        /// Human-readable candidate summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Canonical diff location represented by the candidate.
        /// </summary>
        public TransformIssueGroundingLocation Location { get; init; }
    }

    /// <summary>
    /// One completed semantic issue-review attempt.
    /// </summary>
    internal sealed record TransformIssueReviewAttempt
    {
        /// <summary>
        /// Review request completed by this attempt.
        /// </summary>
        public string RequestId { get; init; }

        /// <summary>
        /// Target reviewed by this attempt.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Issue evidence capture reviewed by this attempt.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Hash of the review input.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Hash of the bounded issue-row set.
        /// </summary>
        public string RowOrdinalsHash { get; init; }

        /// <summary>
        /// Issue evidence rows included in the attempt.
        /// </summary>
        public IReadOnlyList<int> RowOrdinals { get; init; } = [];

        /// <summary>
        /// Execution pass that produced the attempt.
        /// </summary>
        public int Pass { get; init; }

        /// <summary>
        /// Claims accepted and applied to issue evidence.
        /// </summary>
        public int AppliedClaimCount { get; init; }

        /// <summary>
        /// Claims rejected by grounding validation.
        /// </summary>
        public int RejectedClaimCount { get; init; }

        /// <summary>
        /// Claims whose verdict remained unknown.
        /// </summary>
        public int UnknownClaimCount { get; init; }

        /// <summary>
        /// Issue-row groups supplied to review.
        /// </summary>
        public IReadOnlyList<TransformIssueReviewGroup> Groups { get; init; } = [];

        /// <summary>
        /// Validated claims produced by review.
        /// </summary>
        public IReadOnlyList<TransformIssueReviewClaim> Claims { get; init; } = [];

        /// <summary>
        /// UTC completion time for the attempt.
        /// </summary>
        public DateTime CompletedAt { get; init; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One semantic issue-review claim and its grounding validation result.
    /// </summary>
    internal sealed record TransformIssueReviewClaim
    {
        /// <summary>
        /// Stable claim identifier.
        /// </summary>
        public string ClaimId { get; init; }

        /// <summary>
        /// Review request answered by the claim.
        /// </summary>
        public string RequestId { get; init; }

        /// <summary>
        /// Issue evidence capture assessed by the claim.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Hash of the review input assessed by the claim.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Issue evidence rows covered by the claim.
        /// </summary>
        public IReadOnlyList<int> RowOrdinals { get; init; } = [];

        /// <summary>
        /// Default verdict for rows in the claim.
        /// </summary>
        public string Verdict { get; init; }

        /// <summary>
        /// Canonical locations grounding the claim.
        /// </summary>
        public IReadOnlyList<TransformIssueGroundingLocation> GroundingLocations { get; init; } = [];

        /// <summary>
        /// Row-specific verdict and grounding bindings.
        /// </summary>
        public IReadOnlyList<TransformIssueReviewRowGrounding> RowGroundings { get; init; } = [];

        /// <summary>
        /// Human-readable explanation for the claim.
        /// </summary>
        public string Explanation { get; init; }

        /// <summary>
        /// Mechanical grounding validation status.
        /// </summary>
        public string ValidationStatus { get; init; }

        /// <summary>
        /// Reason mechanical validation rejected the claim.
        /// </summary>
        public string RejectionReason { get; init; }
    }

    /// <summary>
    /// One host-owned group of issue rows that can be reviewed together.
    /// </summary>
    internal sealed record TransformIssueReviewGroup
    {
        /// <summary>
        /// Stable group identifier.
        /// </summary>
        public string GroupId { get; init; }

        /// <summary>
        /// Canonical grouping key.
        /// </summary>
        public string GroupKey { get; init; }

        /// <summary>
        /// Issue evidence rows in the group.
        /// </summary>
        public IReadOnlyList<int> RowOrdinals { get; init; } = [];

        /// <summary>
        /// Bounded representative rows shown to review.
        /// </summary>
        public IReadOnlyList<int> SampleRowOrdinals { get; init; } = [];

        /// <summary>
        /// Human-readable group summary.
        /// </summary>
        public string Summary { get; init; }
    }

    /// <summary>
    /// One validated grounding location cited by an issue-review claim.
    /// </summary>
    internal sealed record TransformIssueGroundingLocation
    {
        /// <summary>
        /// Stable identifier for this grounding location.
        /// </summary>
        public string GroundingLocationId { get; init; }

        /// <summary>
        /// Canonical diff containing the cited location.
        /// </summary>
        public string DiffId { get; init; }

        /// <summary>
        /// Canonical diff anchors cited by the location.
        /// </summary>
        public IReadOnlyList<string> Anchors { get; init; } = [];

        /// <summary>
        /// Repository-relative file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// First 1-based line of the grounded range.
        /// </summary>
        public int? StartLine { get; init; }

        /// <summary>
        /// Last 1-based line of the grounded range.
        /// </summary>
        public int? EndLine { get; init; }

        /// <summary>
        /// Diff side containing the grounded range.
        /// </summary>
        public string DiffSide { get; init; }

        /// <summary>
        /// Exact source quote cited by review.
        /// </summary>
        public string Quote { get; init; }

        /// <summary>
        /// Digest binding the location to the reviewed diff.
        /// </summary>
        public string DiffDigest { get; init; }
    }

    /// <summary>
    /// Row-scoped issue-review verdict and grounding binding.
    /// </summary>
    internal sealed record TransformIssueReviewRowGrounding
    {
        /// <summary>
        /// Issue evidence row receiving the verdict.
        /// </summary>
        public int RowOrdinal { get; init; }

        /// <summary>
        /// Review verdict for the issue row.
        /// </summary>
        public string Verdict { get; init; }

        /// <summary>
        /// Grounding locations supporting the verdict.
        /// </summary>
        public IReadOnlyList<string> GroundingLocationIds { get; init; } = [];

        /// <summary>
        /// Preferred grounding location for presentation.
        /// </summary>
        public string PrimaryGroundingLocationId { get; init; }

        /// <summary>
        /// Human-readable explanation for the row verdict.
        /// </summary>
        public string Explanation { get; init; }
    }

    /// <summary>
    /// One pattern-review evidence batch.
    /// </summary>
    internal sealed record TransformPatternReviewRequest
    {
        /// <summary>
        /// Stable pattern-review request id.
        /// </summary>
        public string RequestId { get; init; }

        /// <summary>
        /// Owning evidence assessment id.
        /// </summary>
        public string EvidenceAssessmentId { get; init; }

        /// <summary>
        /// Target id to review.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Assessment input hash the request is bound to.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Reason pattern review was requested.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Requirements included in this review batch.
        /// </summary>
        public IReadOnlyList<string> RequirementIds { get; init; } = [];

        /// <summary>
        /// Pattern-review request status.
        /// </summary>
        public string Status { get; init; } = "scheduled";
    }

    /// <summary>
    /// One pattern-review claim and its mechanical validation result.
    /// </summary>
    internal sealed record TransformPatternReviewClaim
    {
        /// <summary>
        /// Stable pattern-review claim id.
        /// </summary>
        public string ClaimId { get; init; }

        /// <summary>
        /// Pattern-review request id that produced the claim.
        /// </summary>
        public string RequestId { get; init; }

        /// <summary>
        /// Owning evidence assessment id.
        /// </summary>
        public string EvidenceAssessmentId { get; init; }

        /// <summary>
        /// Assessment input hash this claim is bound to.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Compact primary requirement id this claim resolves.
        /// </summary>
        public string RequirementId { get; init; }

        /// <summary>
        /// Requirement ids this claim resolves. A claim may cover many requirements when the cited evidence genuinely applies to all of them.
        /// </summary>
        public IReadOnlyList<string> RequirementIds { get; init; } = [];

        /// <summary>
        /// Status asserted by the pattern reviewer.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Diff-projection evidence spans cited by the pattern reviewer.
        /// </summary>
        public IReadOnlyList<TransformPatternReviewEvidenceSpan> EvidenceSpans { get; init; } = [];

        /// <summary>
        /// Grounded semantic observations reported by the pattern-review claim.
        /// </summary>
        public IReadOnlyList<TransformPatternReviewObservation> Observations { get; init; } = [];

        /// <summary>
        /// Reviewed scope supporting absence or non-applicability claims without concrete locations.
        /// </summary>
        public TransformPatternReviewScope ReviewedScope { get; init; }

        /// <summary>
        /// Server-derived file path for the primary pattern-review evidence span.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Server-derived line number for the primary pattern-review evidence span.
        /// </summary>
        public int? LineNumber { get; init; }

        /// <summary>
        /// Server-derived diff side for the primary pattern-review evidence span.
        /// </summary>
        public string DiffSide { get; init; }

        /// <summary>
        /// Server-derived exact quote for the primary pattern-review evidence span.
        /// </summary>
        public string Quote { get; init; }

        /// <summary>
        /// Server-derived diff hash for the primary pattern-review evidence span.
        /// </summary>
        public string DiffDigest { get; init; }

        /// <summary>
        /// Pattern reviewer rationale.
        /// </summary>
        public string Rationale { get; init; }

        /// <summary>
        /// Pattern reviewer confidence label.
        /// </summary>
        public string Confidence { get; init; }

        /// <summary>
        /// Mechanical validation status for the claim.
        /// </summary>
        public string ValidationStatus { get; init; }

        /// <summary>
        /// Reason the claim failed mechanical validation.
        /// </summary>
        public string RejectionReason { get; init; }
    }

    /// <summary>
    /// Scope reviewed by a semantic pattern claim when its evidence is based on absence or non-applicability.
    /// </summary>
    internal sealed record TransformPatternReviewScope
    {
        /// <summary>
        /// Whether the reviewer considers the declared scope complete for the claim.
        /// </summary>
        public bool Complete { get; init; }

        /// <summary>
        /// Workspace-relative file paths reviewed for the claim.
        /// </summary>
        public IReadOnlyList<string> Files { get; init; } = [];

        /// <summary>
        /// File globs included in the reviewed scope.
        /// </summary>
        public IReadOnlyList<string> Globs { get; init; } = [];

        /// <summary>
        /// Symbol names or symbol hints included in the reviewed scope.
        /// </summary>
        public IReadOnlyList<string> Symbols { get; init; } = [];

        /// <summary>
        /// Search queries or deterministic scans used to establish the scope.
        /// </summary>
        public IReadOnlyList<string> Searches { get; init; } = [];

        /// <summary>
        /// Human-readable scope rationale.
        /// </summary>
        public string Rationale { get; init; }
    }

    /// <summary>
    /// One semantic pattern observation grounded to validated review evidence.
    /// </summary>
    internal sealed record TransformPatternReviewObservation
    {
        /// <summary>
        /// Stable observation id inside the owning claim.
        /// </summary>
        public string ObservationId { get; init; }

        /// <summary>
        /// Requirement id this observation supports.
        /// </summary>
        public string RequirementId { get; init; }

        /// <summary>
        /// Pattern id associated with the observed requirement.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Pattern role associated with the observed requirement.
        /// </summary>
        public string PatternRole { get; init; }

        /// <summary>
        /// Pattern form associated with the observed requirement.
        /// </summary>
        public string Form { get; init; }

        /// <summary>
        /// Semantic form role for the observation.
        /// </summary>
        public string FormRole { get; init; }

        /// <summary>
        /// Source basis for the observation: before, after, or diff.
        /// </summary>
        public string Basis { get; init; }

        /// <summary>
        /// Status from the review claim represented by this observation.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Diff-projection span used to ground this semantic observation.
        /// </summary>
        public TransformPatternReviewEvidenceSpan EvidenceSpan { get; init; }

        /// <summary>
        /// Server-derived file path for the observation.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Server-derived first line for the observation.
        /// </summary>
        public int? StartLineNumber { get; init; }

        /// <summary>
        /// Server-derived last line for the observation when it spans a range.
        /// </summary>
        public int? EndLineNumber { get; init; }

        /// <summary>
        /// Server-derived diff side for the observation.
        /// </summary>
        public string DiffSide { get; init; }

        /// <summary>
        /// Server-derived exact quote for the observation.
        /// </summary>
        public string Quote { get; init; }

        /// <summary>
        /// Server-derived diff hash for stale evidence detection.
        /// </summary>
        public string DiffDigest { get; init; }

        /// <summary>
        /// Optional reviewer rationale specific to this observation.
        /// </summary>
        public string Rationale { get; init; }
    }

    /// <summary>
    /// One diff-projection span used as pattern-review evidence.
    /// </summary>
    internal sealed record TransformPatternReviewEvidenceSpan
    {
        /// <summary>
        /// Stable id for the canonical current diff projection cited by this span.
        /// </summary>
        public string DiffId { get; init; }

        /// <summary>
        /// Changed-line anchors cited inside the canonical diff projection.
        /// </summary>
        public IReadOnlyList<string> Anchors { get; init; } = [];

        /// <summary>
        /// Server-derived file path for this span.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Server-derived first line number for this span, if available.
        /// </summary>
        public int? LineNumber { get; init; }

        /// <summary>
        /// Server-derived diff side for this span.
        /// </summary>
        public string DiffSide { get; init; }

        /// <summary>
        /// Server-derived exact cited text from the canonical current diff.
        /// </summary>
        public string Quote { get; init; }

        /// <summary>
        /// Server-derived diff hash for this span.
        /// </summary>
        public string DiffDigest { get; init; }
    }

    internal static partial class TransformIssueEvidence
    {
        /// <summary>
        /// Maximum issue rows included in one semantic review request.
        /// </summary>
        internal const int MaxReviewRowsPerRequest = 200;

        /// <summary>
        /// Creates a semantic review request for unresolved issue evidence rows.
        /// </summary>
        internal static TransformIssueReviewRequest CreateReviewRequest(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs) =>
            CreateReviewRequest(capture, currentDiffs, MaxReviewRowsPerRequest);

        /// <summary>
        /// Creates a semantic review request for unresolved issue evidence rows with a caller-provided row cap.
        /// </summary>
        internal static TransformIssueReviewRequest CreateReviewRequest(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            int maxRows)
        {
            if (capture is null) {
                return null;
            }
            var rowOrdinals = capture.Rows
                .Where(row => row.Status is TransformIssueEvidenceStatuses.Unverified
                    && row.ReviewMode is not TransformReviewModes.Semantic)
                .OrderBy(row => row.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Code, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.StartLine ?? 0)
                .ThenBy(row => row.Ordinal)
                .Select(row => row.Ordinal)
                .Take(Math.Clamp(maxRows, 1, MaxReviewRowsPerRequest))
                .ToList();
            return CreateReviewRequest(capture, currentDiffs, rowOrdinals);
        }

        /// <summary>
        /// Creates a semantic review request for a deterministic row packet.
        /// </summary>
        internal static TransformIssueReviewRequest CreateReviewRequest(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            IReadOnlyList<int> rowOrdinals)
        {
            if (rowOrdinals.Count == 0) {
                return null;
            }
            var snapshotId = CreateIssueReviewSnapshotId(currentDiffs);
            var inputHash = CreateIssueReviewInputHash(capture, currentDiffs);
            var rowOrdinalsHash = CreateRowOrdinalsHash(rowOrdinals);
            var batchId = $"issue_review_batch_{TransformReviewIds.ShortHash($"{capture.CaptureId}:{snapshotId}:{rowOrdinalsHash}")}";
            return new TransformIssueReviewRequest {
                BatchId = batchId,
                SnapshotId = snapshotId,
                RequestId = $"issue_review_{TransformReviewIds.ShortHash($"{capture.CaptureId}:{inputHash}:{rowOrdinalsHash}")}",
                CaptureId = capture.CaptureId,
                TargetId = capture.TargetId,
                InputHash = inputHash,
                RowOrdinalsHash = rowOrdinalsHash,
                RowOrdinals = rowOrdinals,
                Groups = CreateReviewGroups(capture.Rows.Where(row => rowOrdinals.Contains(row.Ordinal))),
                GroundingCandidates = CreateIssueGroundingCandidates(capture.Rows.Where(row => rowOrdinals.Contains(row.Ordinal)), currentDiffs)
            };
        }

        /// <summary>
        /// Creates host-owned grounding candidates by correlating issue rows with changed diff locations.
        /// </summary>
        internal static IReadOnlyList<TransformIssueGroundingCandidate> CreateIssueGroundingCandidates(
            IEnumerable<TransformIssueEvidenceRow> rows,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var candidates = new List<TransformIssueGroundingCandidate>();
            var diffMap = TransformEvidenceAssessmentEngine.CreateReviewDiffMap(currentDiffs);
            foreach (var row in rows ?? []) {
                if (row is null || string.IsNullOrWhiteSpace(row.FilePath)) {
                    continue;
                }
                foreach (var diff in (currentDiffs ?? []).Where(diff => IssueReviewCandidatePathMatches(row.FilePath, diff))) {
                    var anchors = TransformEvidenceAssessmentEngine.CreateReviewDiffAnchors(diff);
                    if (anchors.Count == 0) {
                        continue;
                    }
                    var nearby = SelectIssueCandidateAnchors(row, anchors, tolerance: 5);
                    if (nearby.Count > 0) {
                        candidates.Add(CreateIssueGroundingCandidate(row, diff, nearby, "same-file-nearby", diffMap));
                        continue;
                    }
                    candidates.Add(CreateIssueGroundingCandidate(row, diff, [.. anchors.Take(12)], "same-file-changed", diffMap));
                }
            }
            return [.. candidates
                .GroupBy(candidate => candidate.GroundingCandidateId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(candidate => candidate.RowOrdinal)
                .ThenBy(candidate => candidate.GroundingCandidateId, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns whether a changed file can be a grounding candidate for an issue row.
        /// </summary>
        private static bool IssueReviewCandidatePathMatches(string issuePath, TransformCurrentFileDiff diff)
        {
            var normalizedIssue = PathUtils.NormalizePathToUnixStyle(issuePath).TrimStart('/');
            return IssueReviewCandidatePathMatches(normalizedIssue, diff?.FilePath)
                || IssueReviewCandidatePathMatches(normalizedIssue, diff?.OldPath);
        }

        /// <summary>
        /// Returns whether one changed-file path matches a target-relative issue path.
        /// </summary>
        private static bool IssueReviewCandidatePathMatches(string normalizedIssuePath, string changedPath)
        {
            var normalizedChanged = PathUtils.NormalizePathToUnixStyle(changedPath).TrimToNull()?.TrimStart('/');
            return !string.IsNullOrWhiteSpace(normalizedIssuePath)
                && !string.IsNullOrWhiteSpace(normalizedChanged)
                && (string.Equals(normalizedIssuePath, normalizedChanged, StringComparison.OrdinalIgnoreCase)
                    || normalizedChanged.EndsWith("/" + normalizedIssuePath, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Selects changed-line anchors close enough to an issue source range to be candidate grounding.
        /// </summary>
        private static IReadOnlyList<TransformEvidenceAssessmentEngine.TransformReviewDiffAnchor> SelectIssueCandidateAnchors(
            TransformIssueEvidenceRow row,
            IReadOnlyList<TransformEvidenceAssessmentEngine.TransformReviewDiffAnchor> anchors,
            int tolerance)
        {
            if (row.StartLine is not > 0) {
                return [];
            }
            var start = row.StartLine.Value - tolerance;
            var end = (row.EndLine ?? row.StartLine.Value) + tolerance;
            return [.. (anchors ?? [])
                .Where(anchor => anchor.LineNumber >= start && anchor.LineNumber <= end)
                .OrderBy(anchor => Math.Abs(anchor.LineNumber - row.StartLine.Value))
                .ThenBy(anchor => anchor.Anchor, StringComparer.OrdinalIgnoreCase)
                .Take(12)];
        }

        /// <summary>
        /// Creates one grounding candidate from canonical diff anchors.
        /// </summary>
        private static TransformIssueGroundingCandidate CreateIssueGroundingCandidate(
            TransformIssueEvidenceRow row,
            TransformCurrentFileDiff diff,
            IReadOnlyList<TransformEvidenceAssessmentEngine.TransformReviewDiffAnchor> anchors,
            string relation,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff);
            var anchorLabels = (anchors ?? []).Select(anchor => anchor.Anchor).ToList();
            var resolved = TransformEvidenceAssessmentEngine.ResolveReviewDiffLocation(diffId, anchorLabels, diffMap);
            var groundingCandidateId = $"issue-row-{row.Ordinal.ToString(CultureInfo.InvariantCulture)}:{relation}:{TransformReviewIds.ShortHash($"{diffId}:{string.Join(",", anchorLabels)}")}";
            return new TransformIssueGroundingCandidate {
                GroundingCandidateId = groundingCandidateId,
                RowOrdinal = row.Ordinal,
                Relation = relation,
                Summary = $"{relation} candidate in {diff.FilePath ?? "unknown"} using {anchorLabels.Count.ToString(CultureInfo.InvariantCulture)} changed anchor(s).",
                Location = new TransformIssueGroundingLocation {
                    GroundingLocationId = groundingCandidateId,
                    DiffId = diffId,
                    Anchors = anchorLabels,
                    FilePath = resolved.FilePath,
                    StartLine = resolved.StartLine,
                    EndLine = resolved.EndLine,
                    DiffSide = resolved.DiffSide,
                    Quote = resolved.Quote,
                    DiffDigest = resolved.DiffDigest
                }
            };
        }

        /// <summary>
        /// Applies grounded semantic issue-review claims to an issue evidence capture.
        /// </summary>
        internal static TransformIssueEvidenceCapture ApplyReviewClaims(
            TransformIssueEvidenceCapture capture,
            TransformIssueReviewRequest request,
            IEnumerable<TransformIssueReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            Action<TransformIssueReviewClaim> onRejected = null)
        {
            ArgumentNullException.ThrowIfNull(capture, nameof(capture));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var accepted = new Dictionary<int, TransformIssueReviewClaim>();
            foreach (var validated in ValidateReviewClaims(capture, request, claims, currentDiffs)) {
                if (string.Equals(validated.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal)) {
                    onRejected?.Invoke(validated);
                    continue;
                }
                foreach (var rowOrdinal in validated.RowOrdinals ?? []) {
                    accepted[rowOrdinal] = validated;
                }
            }
            if (accepted.Count == 0) {
                return capture;
            }
            return capture with {
                CaptureId = $"sec_{Guid.NewGuid():N}",
                Source = "semantic-review",
                CapturedAt = DateTime.UtcNow,
                Rows = [.. capture.Rows.Select(row => accepted.TryGetValue(row.Ordinal, out var claim)
                    ? ApplyAcceptedIssueReviewClaim(row, claim)
                    : row)]
            };
        }

        /// <summary>
        /// Validates issue-review claim envelopes and grounding locations against the current request.
        /// </summary>
        internal static IReadOnlyList<TransformIssueReviewClaim> ValidateReviewClaims(
            TransformIssueEvidenceCapture capture,
            TransformIssueReviewRequest request,
            IEnumerable<TransformIssueReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            ArgumentNullException.ThrowIfNull(capture, nameof(capture));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var rowMap = capture.Rows.ToDictionary(row => row.Ordinal);
            var requestRows = new HashSet<int>(request.RowOrdinals ?? []);
            var diffMap = TransformEvidenceAssessmentEngine.CreateReviewDiffMap(currentDiffs);
            return [.. (claims ?? [])
                .Where(claim => claim is not null)
                .Select(inputClaim => {
                    var claim = NormalizeIssueReviewClaim(inputClaim);
                    var reason = ValidateIssueReviewClaimEnvelope(claim, capture, request, requestRows, rowMap);
                    reason ??= ValidateIssueReviewClaimGrounding(claim, diffMap);
                    reason ??= ValidateIssueReviewClaimRows(claim, rowMap, diffMap);
                    var grounded = reason is null
                        ? ResolveIssueReviewClaimEvidence(claim, diffMap)
                        : claim;
                    return grounded with {
                        ValidationStatus = reason is null ? TransformReviewClaimValidationStatuses.Accepted : TransformReviewClaimValidationStatuses.Rejected,
                        RejectionReason = reason
                    };
                })];
        }

        /// <summary>
        /// Counts accepted unknown claims that intentionally close review requirements for this input.
        /// </summary>
        internal static int CountAcceptedUnknownReviewClaims(
            TransformIssueEvidenceCapture capture,
            TransformIssueReviewRequest request,
            IEnumerable<TransformIssueReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            ArgumentNullException.ThrowIfNull(capture, nameof(capture));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var count = 0;
            foreach (var claim in ValidateReviewClaims(capture, request, claims, currentDiffs)) {
                if (!string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Accepted, StringComparison.Ordinal)) {
                    continue;
                }
                foreach (var rowOrdinal in claim.RowOrdinals ?? []) {
                    var rowGrounding = SelectIssueReviewRowGrounding(claim, rowOrdinal);
                    if ((rowGrounding?.Verdict ?? claim.Verdict) is TransformReviewVerdicts.Unknown) {
                        count++;
                    }
                }
            }
            return count;
        }

        /// <summary>
        /// Converts retryable citation-formatting failures into unverified issue claims after repair exhaustion.
        /// </summary>
        internal static IReadOnlyList<TransformIssueReviewClaim> LeaveRetryableReviewFailuresUnverified(
            IEnumerable<TransformIssueReviewClaim> claims)
        {
            return [.. (claims ?? []).Select(claim => {
                if (claim is null
                    || !string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal)
                    || !IsRetryableIssueReviewRejection(claim.RejectionReason)) {
                    return claim;
                }
                return claim with {
                    Verdict = TransformReviewVerdicts.Unknown,
                    GroundingLocations = [],
                    RowGroundings = [.. (claim.RowGroundings ?? []).Select(rowGrounding => rowGrounding with {
                        Verdict = TransformReviewVerdicts.Unknown,
                        GroundingLocationIds = [],
                        PrimaryGroundingLocationId = null,
                        Explanation = $"Issue grounding was left unverified after citation repair failed: {claim.RejectionReason}."
                    })],
                    Explanation = $"Issue grounding was left unverified after citation repair failed: {claim.RejectionReason}.",
                    ValidationStatus = TransformReviewClaimValidationStatuses.Accepted,
                    RejectionReason = null
                };
            }).Where(claim => claim is not null)];
        }

        /// <summary>
        /// Returns whether an issue-review rejection can be repaired by citing canonical diff anchors.
        /// </summary>
        internal static bool IsRetryableIssueReviewRejection(string reason)
        {
            reason = reason?.Trim();
            return reason is "missing-diff-id"
                or "unknown-diff-id"
                or "missing-anchor"
                or "unknown-anchor"
                or "diff-has-no-anchors"
                or "unknown-grounding-location"
                or "fail-claim-cites-only-removed-lines";
        }

        /// <summary>
        /// Normalizes issue-review claims into row-scoped grounding bindings.
        /// </summary>
        private static TransformIssueReviewClaim NormalizeIssueReviewClaim(TransformIssueReviewClaim claim)
        {
            if (claim is null) {
                return null;
            }
            var locations = NormalizeIssueReviewGroundingLocations(claim.GroundingLocations);
            var rowGroundings = NormalizeIssueReviewRowGroundings(claim);
            var rowOrdinals = rowGroundings.Select(rowGrounding => rowGrounding.RowOrdinal);
            return claim with {
                RowOrdinals = [.. rowOrdinals.Distinct().OrderBy(rowOrdinal => rowOrdinal)],
                Verdict = NormalizeIssueReviewClaimVerdict(claim.Verdict, rowGroundings),
                GroundingLocations = locations,
                RowGroundings = rowGroundings
            };
        }

        /// <summary>
        /// Normalizes grounding locations and assigns stable claim-local grounding location ids.
        /// </summary>
        private static IReadOnlyList<TransformIssueGroundingLocation> NormalizeIssueReviewGroundingLocations(
            IReadOnlyList<TransformIssueGroundingLocation> locations)
        {
            return [.. (locations ?? [])
                .Where(location => location is not null)
                .Select(location => location with {
                    GroundingLocationId = location.GroundingLocationId.TrimToNull(),
                    DiffId = location.DiffId?.Trim(),
                    Anchors = [.. (location.Anchors ?? [])
                        .Select(anchor => anchor?.Trim())
                        .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                        .Distinct(StringComparer.OrdinalIgnoreCase)]
                })];
        }

        /// <summary>
        /// Normalizes explicit row grounding bindings.
        /// </summary>
        private static IReadOnlyList<TransformIssueReviewRowGrounding> NormalizeIssueReviewRowGroundings(TransformIssueReviewClaim claim)
        {
            return [.. (claim.RowGroundings ?? [])
                .Where(rowGrounding => rowGrounding is not null)
                .Select(rowGrounding => NormalizeIssueReviewRowGrounding(rowGrounding, claim.Verdict, claim.Explanation))
                .OrderBy(rowGrounding => rowGrounding.RowOrdinal)];
        }

        /// <summary>
        /// Normalizes one row grounding binding.
        /// </summary>
        private static TransformIssueReviewRowGrounding NormalizeIssueReviewRowGrounding(
            TransformIssueReviewRowGrounding rowGrounding,
            string claimVerdict,
            string claimExplanation) =>
            rowGrounding with {
                Verdict = TransformReviewVerdicts.Normalize(rowGrounding.Verdict) ?? TransformReviewVerdicts.Normalize(claimVerdict) ?? TransformReviewVerdicts.Unknown,
                GroundingLocationIds = [.. (rowGrounding.GroundingLocationIds ?? [])
                    .Select(groundingLocationId => groundingLocationId?.Trim())
                    .Where(groundingLocationId => !string.IsNullOrWhiteSpace(groundingLocationId))
                    .Distinct(StringComparer.OrdinalIgnoreCase)],
                PrimaryGroundingLocationId = rowGrounding.PrimaryGroundingLocationId.TrimToNull(),
                Explanation = rowGrounding.Explanation.TrimToNull() ?? claimExplanation.TrimToNull()
            };

        /// <summary>
        /// Resolves the claim-level verdict from row grounding bindings.
        /// </summary>
        private static string NormalizeIssueReviewClaimVerdict(
            string verdict,
            IReadOnlyList<TransformIssueReviewRowGrounding> rowGroundings)
        {
            var normalized = TransformReviewVerdicts.Normalize(verdict);
            if (normalized is not null) {
                return normalized;
            }
            var rowVerdicts = (rowGroundings ?? [])
                .Select(rowGrounding => TransformReviewVerdicts.Normalize(rowGrounding.Verdict))
                .Where(value => value is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return rowVerdicts.Count == 1 ? rowVerdicts[0] : TransformReviewVerdicts.Unknown;
        }

        /// <summary>
        /// Creates one pending issue review row.
        /// </summary>
        private static TransformIssueEvidenceRow CreatePendingRow(
            int ordinal,
            string targetId,
            string issueCaptureId,
            TransformTargetIssue issue) =>
            CreateRow(
                ordinal,
                targetId,
                issueCaptureId,
                issue,
                TransformIssueEvidenceStatuses.Unverified,
                TransformIssueEvidenceKinds.Review,
                TransformIssueEvidenceCertainties.Unverified,
                "pending-review");

        /// <summary>
        /// Creates stable reviewer work groups for the pending issue rows.
        /// </summary>
        private static IReadOnlyList<TransformIssueReviewGroup> CreateReviewGroups(
            IEnumerable<TransformIssueEvidenceRow> rows)
        {
            return [.. (rows ?? [])
                .Where(row => row is not null)
                .GroupBy(CreateReviewGroupKey, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var ordered = group.OrderBy(row => row.Ordinal).ToList();
                    var rowOrdinals = ordered.Select(row => row.Ordinal).ToList();
                    return new TransformIssueReviewGroup {
                        GroupId = $"issue_group_{TransformReviewIds.ShortHash(group.Key)}",
                        GroupKey = group.Key,
                        RowOrdinals = rowOrdinals,
                        SampleRowOrdinals = [.. rowOrdinals.Take(5)],
                        Summary = CreateReviewGroupSummary(ordered)
                    };
                })];
        }

        /// <summary>
        /// Creates a stable grouping key from issue identity, not from local hunk proximity.
        /// </summary>
        private static string CreateReviewGroupKey(TransformIssueEvidenceRow row)
        {
            var issueKey = row.Fingerprint.TrimToNull()
                ?? row.Code.TrimToNull()
                ?? row.IssueId.TrimToNull()
                ?? row.Category.TrimToNull()
                ?? row.Message.TrimToNull()
                ?? "issue";
            var fileKey = NormalizePath(row.FilePath) ?? "unknown-file";
            return string.Join(
                "\u001f",
                row.TargetId.TrimToNull() ?? "target",
                issueKey,
                fileKey);
        }

        /// <summary>
        /// Creates a compact reviewer-facing group summary.
        /// </summary>
        private static string CreateReviewGroupSummary(IReadOnlyList<TransformIssueEvidenceRow> rows)
        {
            var first = rows.FirstOrDefault();
            if (first is null) {
                return "empty issue group";
            }
            var label = first.Code.TrimToNull()
                ?? first.IssueId.TrimToNull()
                ?? first.Fingerprint.TrimToNull()
                ?? "issue";
            return $"{label} in {first.FilePath ?? "unknown-file"} ({rows.Count.ToString(CultureInfo.InvariantCulture)} row(s))";
        }

        /// <summary>
        /// Creates one normalized issue evidence row.
        /// </summary>
        private static TransformIssueEvidenceRow CreateRow(
            int ordinal,
            string targetId,
            string issueCaptureId,
            TransformTargetIssue issue,
            string status,
            string evidenceKind,
            string certainty,
            string reason) =>
            new() {
                Ordinal = ordinal,
                TargetId = targetId,
                IssueCaptureId = issueCaptureId,
                IssueRowOrdinal = issue.RowOrdinal,
                IssueId = issue.IssueId,
                Fingerprint = issue.Fingerprint,
                FilePath = issue.FilePath,
                StartLine = issue.StartLine,
                StartColumn = issue.StartColumn,
                EndLine = issue.EndLine,
                EndColumn = issue.EndColumn,
                Code = issue.Code,
                Severity = issue.Severity,
                Category = issue.Category,
                Message = issue.Message,
                Status = status,
                EvidenceKind = evidenceKind,
                Certainty = certainty,
                Reason = reason
            };

        /// <summary>
        /// Applies one grounded semantic issue-review claim to a row.
        /// </summary>
        private static TransformIssueEvidenceRow ApplyAcceptedIssueReviewClaim(
            TransformIssueEvidenceRow row,
            TransformIssueReviewClaim claim)
        {
            var rowGrounding = SelectIssueReviewRowGrounding(claim, row.Ordinal);
            var verdict = rowGrounding?.Verdict ?? claim.Verdict;
            var status = verdict switch {
                TransformReviewVerdicts.Pass => TransformIssueEvidenceStatuses.Resolved,
                TransformReviewVerdicts.Fail => TransformIssueEvidenceStatuses.Unresolved,
                _ => TransformIssueEvidenceStatuses.Unverified
            };
            var primary = SelectIssueReviewPrimaryLocation(claim, rowGrounding);
            return row with {
                Status = status,
                EvidenceKind = TransformIssueEvidenceKinds.Review,
                Certainty = verdict is TransformReviewVerdicts.Unknown
                    ? TransformIssueEvidenceCertainties.Unverified
                    : TransformIssueEvidenceCertainties.Verified,
                Reason = verdict switch {
                    TransformReviewVerdicts.Pass => "semantic-review-resolved",
                    TransformReviewVerdicts.Fail => "semantic-review-unresolved",
                    _ => "semantic-review-unknown"
                },
                ReviewMode = TransformReviewModes.Semantic,
                EvidenceFilePath = primary?.FilePath,
                EvidenceStartLine = primary?.StartLine,
                EvidenceEndLine = primary?.EndLine,
                EvidenceQuote = primary?.Quote,
                ReviewExplanation = rowGrounding?.Explanation ?? claim.Explanation,
                GroundingLocations = SelectIssueReviewRowGroundingLocations(claim, rowGrounding)
            };
        }

        /// <summary>
        /// Selects the most useful resolved location for the row-level evidence summary.
        /// </summary>
        private static TransformIssueGroundingLocation SelectIssueReviewPrimaryLocation(
            TransformIssueReviewClaim claim,
            TransformIssueReviewRowGrounding rowGrounding)
        {
            var locations = SelectIssueReviewRowGroundingLocations(claim, rowGrounding)
                .Where(location => location is not null)
                .ToList();
            if (locations.Count == 0) {
                return null;
            }
            var primary = locations.FirstOrDefault(location => string.Equals(location.GroundingLocationId, rowGrounding?.PrimaryGroundingLocationId, StringComparison.OrdinalIgnoreCase));
            if (primary is not null) {
                return primary;
            }
            if ((rowGrounding?.Verdict ?? claim?.Verdict) is TransformReviewVerdicts.Pass or TransformReviewVerdicts.Fail) {
                return locations.FirstOrDefault(location => string.Equals(location.DiffSide, "added", StringComparison.Ordinal))
                    ?? locations.FirstOrDefault(location => string.Equals(location.DiffSide, "mixed", StringComparison.Ordinal))
                    ?? locations[0];
            }
            return locations[0];
        }

        /// <summary>
        /// Returns the row grounding for one issue row.
        /// </summary>
        private static TransformIssueReviewRowGrounding SelectIssueReviewRowGrounding(TransformIssueReviewClaim claim, int rowOrdinal) =>
            (claim?.RowGroundings ?? []).FirstOrDefault(rowGrounding => rowGrounding.RowOrdinal == rowOrdinal);

        /// <summary>
        /// Selects grounding locations referenced by one row grounding.
        /// </summary>
        private static IReadOnlyList<TransformIssueGroundingLocation> SelectIssueReviewRowGroundingLocations(
            TransformIssueReviewClaim claim,
            TransformIssueReviewRowGrounding rowGrounding)
        {
            var locations = claim?.GroundingLocations ?? [];
            if (rowGrounding?.GroundingLocationIds is null || rowGrounding.GroundingLocationIds.Count == 0) {
                return locations;
            }
            var wanted = rowGrounding.GroundingLocationIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. locations.Where(location => wanted.Contains(location.GroundingLocationId ?? string.Empty))];
        }

        /// <summary>
        /// Validates that non-unknown issue-review rows cite real resolved grounding locations.
        /// </summary>
        private static string ValidateIssueReviewClaimRows(
            TransformIssueReviewClaim claim,
            IReadOnlyDictionary<int, TransformIssueEvidenceRow> rowMap,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            var resolved = (claim?.GroundingLocations ?? [])
                .Select(location => ResolveIssueGroundingLocation(location, diffMap))
                .Where(location => location is not null)
                .ToList();
            if (claim?.RowGroundings is null || claim.RowGroundings.Count == 0) {
                return "missing-row-grounding-bindings";
            }
            var groundingMap = resolved
                .Where(location => !string.IsNullOrWhiteSpace(location.GroundingLocationId))
                .ToDictionary(location => location.GroundingLocationId, StringComparer.OrdinalIgnoreCase);
            if (claim.RowGroundings.Any(rowGrounding => rowGrounding.Verdict is not TransformReviewVerdicts.Unknown) && resolved.Count == 0) {
                return "missing-row-grounding";
            }
            foreach (var rowGrounding in claim.RowGroundings ?? []) {
                if (!rowMap.ContainsKey(rowGrounding.RowOrdinal)) {
                    return "unknown-row";
                }
                if (rowGrounding.Verdict is TransformReviewVerdicts.Unknown) {
                    continue;
                }
                var rowLocations = SelectIssueReviewRowGroundingLocations(claim with { GroundingLocations = resolved }, rowGrounding);
                if (rowGrounding.GroundingLocationIds.Any(groundingLocationId => !groundingMap.ContainsKey(groundingLocationId))) {
                    return "unknown-grounding-location";
                }
                if (rowLocations.Count == 0) {
                    return "missing-row-grounding";
                }
                if ((rowGrounding.Verdict ?? claim.Verdict) is TransformReviewVerdicts.Fail
                    && rowLocations.All(location => string.Equals(location.DiffSide, "removed", StringComparison.Ordinal))) {
                    return "fail-claim-cites-only-removed-lines";
                }
            }
            return null;
        }

        /// <summary>
        /// Validates a semantic issue-review claim envelope against the active request.
        /// </summary>
        private static string ValidateIssueReviewClaimEnvelope(
            TransformIssueReviewClaim claim,
            TransformIssueEvidenceCapture capture,
            TransformIssueReviewRequest request,
            ISet<int> requestRows,
            IReadOnlyDictionary<int, TransformIssueEvidenceRow> rowMap)
        {
            if (claim is null) {
                return "claim-empty";
            }
            if (!string.Equals(claim.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)) {
                return "request-mismatch";
            }
            if (!string.Equals(claim.CaptureId, capture.CaptureId, StringComparison.OrdinalIgnoreCase)) {
                return "capture-mismatch";
            }
            if (!string.Equals(claim.InputHash, request.InputHash, StringComparison.OrdinalIgnoreCase)) {
                return "input-hash-mismatch";
            }
            if (claim.RowOrdinals is null || claim.RowOrdinals.Count == 0 || claim.RowGroundings is null || claim.RowGroundings.Count == 0) {
                return "claim-rows-missing";
            }
            foreach (var rowOrdinal in claim.RowOrdinals) {
                if (!requestRows.Contains(rowOrdinal) || !rowMap.ContainsKey(rowOrdinal)) {
                    return "row-not-in-request";
                }
            }
            if (claim.Verdict is not (TransformReviewVerdicts.Pass or TransformReviewVerdicts.Fail or TransformReviewVerdicts.Unknown)) {
                return "invalid-verdict";
            }
            if (claim.Verdict is TransformReviewVerdicts.Unknown) {
                return null;
            }
            if (claim.GroundingLocations is null || claim.GroundingLocations.Count == 0 || string.IsNullOrWhiteSpace(claim.Explanation)) {
                return "missing-grounding";
            }
            foreach (var rowGrounding in claim.RowGroundings) {
                if (!requestRows.Contains(rowGrounding.RowOrdinal) || !rowMap.ContainsKey(rowGrounding.RowOrdinal)) {
                    return "row-not-in-request";
                }
                if (rowGrounding.Verdict is not (TransformReviewVerdicts.Pass or TransformReviewVerdicts.Fail or TransformReviewVerdicts.Unknown)) {
                    return "invalid-verdict";
                }
                if (rowGrounding.Verdict is not TransformReviewVerdicts.Unknown
                    && ((rowGrounding.GroundingLocationIds?.Count ?? 0) == 0
                        || string.IsNullOrWhiteSpace(rowGrounding.Explanation))) {
                    return "missing-row-grounding";
                }
            }
            return null;
        }

        /// <summary>
        /// Validates a semantic issue-review claim against canonical current diff evidence.
        /// </summary>
        private static string ValidateIssueReviewClaimGrounding(
            TransformIssueReviewClaim claim,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (claim.Verdict is TransformReviewVerdicts.Unknown) {
                return null;
            }
            var hasCurrentEvidence = false;
            var hasRemovedEvidence = false;
            foreach (var location in claim.GroundingLocations ?? []) {
                var reason = ValidateIssueGroundingLocation(location, diffMap);
                if (reason is not null) {
                    return reason;
                }
                var resolved = ResolveIssueGroundingLocation(location, diffMap);
                if (resolved?.DiffSide is "removed") {
                    hasRemovedEvidence = true;
                } else if (resolved?.DiffSide is "added" or "mixed") {
                    hasCurrentEvidence = true;
                }
            }
            if (claim.Verdict is TransformReviewVerdicts.Fail
                && hasRemovedEvidence
                && !hasCurrentEvidence) {
                return "fail-claim-cites-only-removed-lines";
            }
            return null;
        }

        /// <summary>
        /// Validates one issue grounding location against canonical current evidence.
        /// </summary>
        private static string ValidateIssueGroundingLocation(
            TransformIssueGroundingLocation location,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (location is null) {
                return "evidence-location-empty";
            }
            return TransformEvidenceAssessmentEngine.ValidateReviewDiffAnchors(location.DiffId, location.Anchors, diffMap);
        }

        /// <summary>
        /// Resolves issue-review anchors into server-derived grounding locations.
        /// </summary>
        private static TransformIssueReviewClaim ResolveIssueReviewClaimEvidence(
            TransformIssueReviewClaim claim,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (claim?.GroundingLocations is null || claim.GroundingLocations.Count == 0) {
                return claim;
            }
            return claim with {
                GroundingLocations = [.. claim.GroundingLocations
                    .Select(location => ResolveIssueGroundingLocation(location, diffMap))
                    .Where(location => location is not null)]
            };
        }

        /// <summary>
        /// Resolves one issue-review anchor location into canonical diff metadata.
        /// </summary>
        private static TransformIssueGroundingLocation ResolveIssueGroundingLocation(
            TransformIssueGroundingLocation location,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (location is null) {
                return location;
            }
            var resolved = TransformEvidenceAssessmentEngine.ResolveReviewDiffLocation(location.DiffId, location.Anchors, diffMap, stripPatchMarkers: true);
            if (resolved.FilePath is null) {
                return location with {
                    GroundingLocationId = location.GroundingLocationId,
                    DiffId = resolved.DiffId,
                    Anchors = resolved.Anchors
                };
            }
            return location with {
                GroundingLocationId = location.GroundingLocationId,
                DiffId = resolved.DiffId,
                Anchors = resolved.Anchors,
                FilePath = resolved.FilePath,
                StartLine = resolved.StartLine,
                EndLine = resolved.EndLine,
                DiffSide = resolved.DiffSide,
                Quote = resolved.Quote,
                DiffDigest = resolved.DiffDigest
            };
        }

        /// <summary>
        /// Creates a stable input hash for issue semantic-review grounding.
        /// </summary>
        private static string CreateIssueReviewInputHash(
            TransformIssueEvidenceCapture capture,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var builder = new StringBuilder();
            builder.AppendLine(capture?.CaptureId ?? "none");
            foreach (var row in capture?.Rows ?? []) {
                builder.AppendLine($"{row.Ordinal}:{row.IssueId}:{row.Fingerprint}:{row.FilePath}:{row.StartLine}:{row.Code}:{row.Message}");
            }
            foreach (var diff in currentDiffs ?? []) {
                builder.AppendLine($"{TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff)}:{NormalizePath(diff.FilePath)}:{NormalizePath(diff.OldPath)}:{diff.ChangeType}:{diff.DiffDigest}:{diff.AddedLineCount}:{diff.DeletedLineCount}:{HashUtils.GetHash(diff.RawPatch ?? string.Empty)}");
            }
            return HashUtils.GetHash(builder.ToString());
        }

        /// <summary>
        /// Creates a stable id for the current canonical diff citation surface.
        /// </summary>
        internal static string CreateIssueReviewSnapshotId(IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var builder = new StringBuilder();
            foreach (var diff in (currentDiffs ?? []).OrderBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)) {
                builder.AppendLine($"{TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff)}:{HashUtils.GetHash(diff?.RawPatch ?? string.Empty)}");
            }
            return "issue_snapshot_" + TransformReviewIds.ShortHash(builder.ToString());
        }

        /// <summary>
        /// Creates a deterministic hash for a review request row set.
        /// </summary>
        internal static string CreateRowOrdinalsHash(IEnumerable<int> rowOrdinals)
        {
            var value = string.Join(",", (rowOrdinals ?? []).OrderBy(ordinal => ordinal));
            return HashUtils.GetHash(value);
        }

        /// <summary>
        /// Checks whether an imported issue belongs to a target.
        /// </summary>
        private static bool AppliesToTarget(TransformTargetIssue issue, string targetId) =>
            !string.IsNullOrWhiteSpace(issue.TargetId)
            && string.Equals(issue.TargetId, targetId, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Normalizes paths for issue evidence matching.
        /// </summary>
        private static string NormalizePath(string value) =>
            PathUtils.NormalizeRelativePathForComparison(value);
    }

    /// <summary>
    /// Budget knobs for one host-built issue-review package.
    /// </summary>
    internal sealed record TransformIssueReviewPackageBudget
    {
        /// <summary>
        /// Maximum total inline anchored-diff characters for one package.
        /// </summary>
        public int MaxInlineDiffCharacters { get; init; } = 48_000;

        /// <summary>
        /// Maximum inline anchored-diff characters allowed for one changed file.
        /// </summary>
        public int MaxInlineDiffCharactersPerFile { get; init; } = 16_000;

        /// <summary>
        /// Maximum changed files shown in the package manifest.
        /// </summary>
        public int MaxManifestFiles { get; init; } = 120;

        /// <summary>
        /// Maximum anchored-diff projections inlined in one package.
        /// </summary>
        public int MaxInlineDiffs { get; init; } = 24;
    }

    /// <summary>
    /// Host-built review package rendered into the issue reviewer prompt.
    /// </summary>
    internal sealed record TransformIssueReviewPackage
    {
        /// <summary>
        /// Prompt section rendered for the reviewer.
        /// </summary>
        public string PromptSection { get; init; }

        /// <summary>
        /// Number of issue rows in the package.
        /// </summary>
        public int RowCount { get; init; }

        /// <summary>
        /// Number of issue groups in the package.
        /// </summary>
        public int GroupCount { get; init; }

        /// <summary>
        /// Number of changed files shown in the manifest.
        /// </summary>
        public int ManifestFileCount { get; init; }

        /// <summary>
        /// Number of changed files omitted from the manifest by budget.
        /// </summary>
        public int ManifestOmittedFileCount { get; init; }

        /// <summary>
        /// Number of anchored diffs embedded in the package.
        /// </summary>
        public int InlineDiffCount { get; init; }

        /// <summary>
        /// Number of relevant diffs available as additional context.
        /// </summary>
        public int AdditionalDiffCount { get; init; }

        /// <summary>
        /// Total inline anchored-diff characters.
        /// </summary>
        public int InlineCharacterCount { get; init; }

        /// <summary>
        /// Estimated prompt tokens for the package section.
        /// </summary>
        public int EstimatedPromptTokens { get; init; }

        /// <summary>
        /// Budget used to construct the package.
        /// </summary>
        public TransformIssueReviewPackageBudget Budget { get; init; }

        /// <summary>
        /// Context-window measurements used while sizing the package.
        /// </summary>
        public ContextMetricsSnapshot ContextMetrics { get; init; }

        /// <summary>
        /// Named context bodies spilled out of the reviewer prompt.
        /// </summary>
        public IReadOnlyList<TransformPromptSupport.TransformPromptContextArtifact> ContextArtifacts { get; init; } = [];
    }

    /// <summary>
    /// One optional issue-review anchored-diff fetch requested outside the default package.
    /// </summary>
    internal sealed record TransformIssueReviewAnchoredDiffFetch(
        string DiffId,
        string FilePath,
        string Reason,
        int CharacterCount);

    /// <summary>
    /// In-pass adaptive budget state for issue-review packets.
    /// </summary>
    internal sealed class TransformIssueReviewBudgetState
    {
        private readonly TransformReviewBatchBudgetState rowBudget = new(80, 40, TransformIssueEvidence.MaxReviewRowsPerRequest, 20);
        private readonly TransformReviewBatchBudgetState characterBudget = new(32000, 8000, 128000, 8000);

        /// <summary>
        /// Current row cap for the next review packet.
        /// </summary>
        internal int MaxRowsPerPacket => rowBudget.MaxItemsPerPacket;

        /// <summary>
        /// Creates the deterministic row and character budget for the next edit-group plan.
        /// </summary>
        internal TransformReviewPlanBudget CreatePlanBudget(ContextMetricsSnapshot contextMetrics)
        {
            var tokenLimit = contextMetrics?.PromptTokenLimit ?? contextMetrics?.ContextTokenLimit;
            var modelCharacterLimit = tokenLimit is > 0
                ? Math.Max(characterBudget.MinItems, tokenLimit.Value * 2)
                : characterBudget.MaxItemsPerPacket;
            return new TransformReviewPlanBudget(
                Math.Min(characterBudget.MaxItemsPerPacket, modelCharacterLimit),
                rowBudget.MaxItemsPerPacket);
        }

        /// <summary>
        /// Updates the next edit-group packet budget from package, SDK, verdict, validation, and context-fetch pressure.
        /// </summary>
        internal void Observe(
            TransformIssueReviewPackage package,
            ContextMetricsSnapshot afterReview,
            int unknownClaimCount,
            int rejectedClaimCount,
            int contextFetchCount)
        {
            var hasAdditionalContext = contextFetchCount > 0
                || (package?.AdditionalDiffCount ?? 0) > (package?.InlineDiffCount ?? 0);
            var uncertainCount = unknownClaimCount + rejectedClaimCount;
            rowBudget.Observe(afterReview, uncertainCount, hasAdditionalContext);
            characterBudget.Observe(afterReview, uncertainCount, hasAdditionalContext);
        }
    }

    /// <summary>
    /// Resolves equivalent path aliases for issue-review rows and diffs.
    /// </summary>
    internal sealed record TransformIssueReviewPathContext(string WorkspaceDirectory, string ProjectPath)
    {
        /// <summary>
        /// Empty context used when workspace metadata is unavailable.
        /// </summary>
        internal static TransformIssueReviewPathContext Empty { get; } = new(null, null);

        /// <summary>
        /// Normalized workspace root used for relative aliases.
        /// </summary>
        private string WorkspaceRoot => NormalizePath(WorkspaceDirectory);

        /// <summary>
        /// Normalized project directory used for relative aliases.
        /// </summary>
        private string ProjectDirectory => NormalizePath(
            !string.IsNullOrWhiteSpace(ProjectPath)
                ? Path.GetDirectoryName(ProjectPath)
                : null);

        /// <summary>
        /// Returns normalized absolute and workspace-relative aliases for a path.
        /// </summary>
        internal IEnumerable<string> GetAliases(string path)
        {
            return PathUtils.GetEquivalentPathAliases(path, [WorkspaceRoot, ProjectDirectory]);
        }

        /// <summary>
        /// Normalizes a path for alias comparison.
        /// </summary>
        private static string NormalizePath(string path) =>
            PathUtils.NormalizePathForComparison(path);
    }

    /// <summary>
    /// Builds the default package the issue reviewer should use before optional tools.
    /// </summary>
    internal static class TransformIssueReviewPackageBuilder
    {
        /// <summary>
        /// Builds a deterministic package for the current issue-review request.
        /// </summary>
        internal static TransformIssueReviewPackage Build(
            TransformTarget target,
            TransformIssueEvidenceCapture issueEvidence,
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string promptContextDirectory,
            ContextMetricsSnapshot contextMetrics,
            TransformIssueReviewPackageBudget budget = null) =>
            Build(
                issueEvidence,
                request,
                currentDiffs,
                promptContextDirectory,
                contextMetrics,
                budget,
                target?.WorkspaceDirectory,
                target?.ProjectPath);

        /// <summary>
        /// Builds a deterministic package for the current issue-review request.
        /// </summary>
        internal static TransformIssueReviewPackage Build(
            TransformIssueEvidenceCapture issueEvidence,
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string promptContextDirectory,
            ContextMetricsSnapshot contextMetrics,
            TransformIssueReviewPackageBudget budget = null,
            string workspaceDirectory = null,
            string projectPath = null)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            budget ??= CreateBudget(contextMetrics);
            var rowOrdinals = new HashSet<int>(request.RowOrdinals ?? []);
            var rows = (issueEvidence?.Rows ?? [])
                .Where(row => rowOrdinals.Contains(row.Ordinal))
                .OrderBy(row => row.Ordinal)
                .ToList();
            var pathContext = new TransformIssueReviewPathContext(workspaceDirectory, projectPath);
            var rowPaths = rows
                .SelectMany(row => pathContext.GetAliases(row.FilePath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var diffs = (currentDiffs ?? [])
                .Where(diff => diff is not null)
                .OrderByDescending(diff => IsPacketRowDiff(diff, rowPaths, pathContext))
                .ThenBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var manifest = diffs.Take(budget.MaxManifestFiles).ToList();
            var inlineDiffs = new List<(TransformCurrentFileDiff Diff, string Projection)>();
            var additionalDiffs = new List<(TransformCurrentFileDiff Diff, string Reason, string Reference)>();
            var contextArtifacts = new List<TransformPromptSupport.TransformPromptContextArtifact>();
            var inlineChars = 0;
            foreach (var diff in diffs.Where(diff => IsPacketRowDiff(diff, rowPaths, pathContext))) {
                var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff);
                if (string.IsNullOrWhiteSpace(diffId) || string.IsNullOrWhiteSpace(diff.RawPatch)) {
                    additionalDiffs.Add((diff, "no-anchored-diff", null));
                    continue;
                }
                var projection = TransformEvidenceAssessmentEngine.FormatPatternReviewDiffProjection(diff);
                if (string.IsNullOrWhiteSpace(projection)) {
                    additionalDiffs.Add((diff, "no-anchored-diff", null));
                    continue;
                }
                var projectionLength = projection.Length;
                if (inlineDiffs.Count >= budget.MaxInlineDiffs
                    || projectionLength > budget.MaxInlineDiffCharactersPerFile
                    || inlineChars + projectionLength > budget.MaxInlineDiffCharacters) {
                    additionalDiffs.Add((
                        diff,
                        "inline-budget",
                        CreateAdditionalDiffReference(
                            diff,
                            projection,
                            promptContextDirectory,
                            contextArtifacts)));
                    continue;
                }
                inlineDiffs.Add((diff, projection));
                inlineChars += projectionLength;
            }
            var prompt = BuildPromptSection(
                request,
                manifest,
                diffs.Count - manifest.Count,
                inlineDiffs,
                additionalDiffs,
                inlineChars,
                budget,
                contextMetrics,
                rowPaths,
                pathContext);
            return new TransformIssueReviewPackage {
                PromptSection = prompt,
                RowCount = rows.Count,
                GroupCount = request.Groups?.Count ?? 0,
                ManifestFileCount = manifest.Count,
                ManifestOmittedFileCount = Math.Max(0, diffs.Count - manifest.Count),
                InlineDiffCount = inlineDiffs.Count,
                AdditionalDiffCount = additionalDiffs.Count,
                InlineCharacterCount = inlineChars,
                EstimatedPromptTokens = EstimateTokens(prompt.Length),
                Budget = budget,
                ContextMetrics = contextMetrics,
                ContextArtifacts = contextArtifacts
            };
        }

        /// <summary>
        /// Creates the inline-context budget for one review package.
        /// </summary>
        private static TransformIssueReviewPackageBudget CreateBudget(ContextMetricsSnapshot contextMetrics)
        {
            var promptLimit = contextMetrics?.PromptTokenLimit ?? contextMetrics?.ContextTokenLimit;
            if (promptLimit is null or <= 0) {
                return new TransformIssueReviewPackageBudget();
            }
            var targetCharacters = Math.Clamp((int)(promptLimit.Value * 0.20 * 4), 24_000, 72_000);
            return new TransformIssueReviewPackageBudget {
                MaxInlineDiffCharacters = targetCharacters,
                MaxInlineDiffCharactersPerFile = Math.Min(18_000, Math.Max(8_000, targetCharacters / 3))
            };
        }

        /// <summary>
        /// Renders the host-built package section embedded in the issue-review prompt.
        /// </summary>
        private static string BuildPromptSection(
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> manifest,
            int omittedManifestCount,
            IReadOnlyList<(TransformCurrentFileDiff Diff, string Projection)> inlineDiffs,
            IReadOnlyList<(TransformCurrentFileDiff Diff, string Reason, string Reference)> additionalDiffs,
            int inlineChars,
            TransformIssueReviewPackageBudget budget,
            ContextMetricsSnapshot contextMetrics,
            ISet<string> rowPaths,
            TransformIssueReviewPathContext pathContext)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Review package:");
            builder.AppendLine($"- packageMode: default-first");
            builder.AppendLine($"- rowCount: {(request.RowOrdinals?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- groupCount: {(request.Groups?.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- inlineDiffCount: {inlineDiffs.Count.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- additionalDiffCount: {additionalDiffs.Count.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- inlineCharacters: {inlineChars.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- estimatedPackageTokens: {EstimateTokens(inlineChars).ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- budget.inlineCharacters: {budget.MaxInlineDiffCharacters.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- budget.inlineCharactersPerFile: {budget.MaxInlineDiffCharactersPerFile.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"- sdk.promptTokenLimit: {FormatNullable(contextMetrics?.PromptTokenLimit)}");
            builder.AppendLine($"- sdk.contextTokenLimit: {FormatNullable(contextMetrics?.ContextTokenLimit)}");
            builder.AppendLine($"- sdk.currentTokens: {FormatNullable(contextMetrics?.CurrentTokens)}");
            builder.AppendLine();
            builder.AppendLine("Changed-file manifest:");
            if (manifest.Count == 0) {
                builder.AppendLine("- none");
            }
            foreach (var diff in manifest) {
                var diffId = TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff) ?? "none";
                builder.AppendLine($"- diffId: {diffId}");
                builder.AppendLine($"  filePath: {diff.FilePath ?? "none"}");
                builder.AppendLine($"  oldPath: {diff.OldPath ?? "none"}");
                builder.AppendLine($"  rowRelevant: {IsPacketRowDiff(diff, rowPaths, pathContext).ToString().ToLowerInvariant()}");
                builder.AppendLine($"  changeType: {diff.ChangeType}");
                builder.AppendLine($"  lines: +{diff.AddedLineCount.ToString(CultureInfo.InvariantCulture)}/-{diff.DeletedLineCount.ToString(CultureInfo.InvariantCulture)}");
                builder.AppendLine($"  hasInlineAnchoredDiff: {inlineDiffs.Any(item => ReferenceEquals(item.Diff, diff)).ToString().ToLowerInvariant()}");
            }
            if (omittedManifestCount > 0) {
                builder.AppendLine($"- omittedChangedFileCount: {omittedManifestCount.ToString(CultureInfo.InvariantCulture)}");
            }
            builder.AppendLine();
            builder.AppendLine("Inline anchored diffs:");
            if (inlineDiffs.Count == 0) {
                builder.AppendLine("- none");
            }
            foreach (var (Diff, Projection) in inlineDiffs) {
                builder.AppendLine($"### {TransformEvidenceAssessmentEngine.CreateReviewDiffId(Diff)}");
                builder.AppendLine($"filePath: {Diff.FilePath}");
                builder.AppendLine($"changeType: {Diff.ChangeType}");
                builder.AppendLine("anchoredDiff:");
                builder.AppendLine("```diff");
                builder.AppendLine(Projection);
                builder.AppendLine("```");
            }
            builder.AppendLine();
            builder.AppendLine("Additional diffs available on request:");
            if (additionalDiffs.Count == 0) {
                builder.AppendLine("- none");
            }
            foreach (var (Diff, Reason, Reference) in additionalDiffs) {
                builder.AppendLine($"- diffId: {TransformEvidenceAssessmentEngine.CreateReviewDiffId(Diff) ?? "none"}");
                builder.AppendLine($"  filePath: {Diff.FilePath ?? "none"}");
                builder.AppendLine($"  reason: {Reason}");
                if (!string.IsNullOrWhiteSpace(Reference)) {
                    builder.AppendLine("  reference:");
                    builder.AppendLine(Indent(Reference, 4));
                }
            }
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Writes an additional diff projection to prompt context and returns its reference text.
        /// </summary>
        private static string CreateAdditionalDiffReference(
            TransformCurrentFileDiff diff,
            string projection,
            string promptContextDirectory,
            ICollection<TransformPromptSupport.TransformPromptContextArtifact> contextArtifacts)
        {
            if (string.IsNullOrWhiteSpace(promptContextDirectory)) {
                return null;
            }
            return TransformPromptSupport.FormatPromptContextFileReference(
                projection,
                promptContextDirectory,
                TransformPromptSupport.BuildContentAddressedPromptContextFileName(
                    "review-diffs",
                    "issue-review-additional-diff-projection",
                    projection,
                    "patch"),
                "additional issue-review anchored diff projection",
                $"Use this only if the review package cannot substantiate rows for diffId `{TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff)}`.",
                "Additional review diff",
                contextArtifacts);
        }

        /// <summary>
        /// Returns whether a changed file matches any issue row path alias in the packet.
        /// </summary>
        internal static bool IsPacketRowDiff(TransformCurrentFileDiff diff, ISet<string> rowPaths, TransformIssueReviewPathContext pathContext)
        {
            if (diff is null || rowPaths is null || rowPaths.Count == 0) {
                return false;
            }
            pathContext ??= TransformIssueReviewPathContext.Empty;
            return pathContext.GetAliases(diff.FilePath).Any(rowPaths.Contains)
                || pathContext.GetAliases(diff.OldPath).Any(rowPaths.Contains);
        }

        /// <summary>
        /// Normalizes a path for issue-review package matching.
        /// </summary>
        internal static string NormalizePath(string path) =>
            PathUtils.NormalizePathToUnixStyle(path?.Trim()).TrimToNull();

        /// <summary>
        /// Formats an optional integer for prompt output.
        /// </summary>
        private static string FormatNullable(int? value) =>
            value?.ToString(CultureInfo.InvariantCulture) ?? "unknown";

        /// <summary>
        /// Conservatively estimates tokens from text before SDK usage is available.
        /// </summary>
        private static int EstimateTokens(int characterCount) =>
            characterCount <= 0 ? 0 : (int)Math.Ceiling(characterCount / 4.0);

        /// <summary>
        /// Indents multiline text for nested prompt sections.
        /// </summary>
        private static string Indent(string text, int spaces)
        {
            var prefix = new string(' ', spaces);
            return string.Join("\n", (text ?? string.Empty).Split('\n').Select(line => prefix + line.TrimEnd('\r')));
        }
    }

    /// <summary>
    /// Well-known evidence-state values aligned with deterministic pattern instances.
    /// </summary>
    internal static class TransformEvidenceStates
    {
        /// <summary>
        /// Evidence requirement was resolved.
        /// </summary>
        internal const string Resolved = ChangePatternInstanceStatuses.Resolved;

        /// <summary>
        /// Evidence requirement remains unresolved.
        /// </summary>
        internal const string Unresolved = ChangePatternInstanceStatuses.Unresolved;

        /// <summary>
        /// Available evidence cannot determine the requirement state.
        /// </summary>
        internal const string Unverified = ChangePatternInstanceStatuses.Unverified;

        /// <summary>
        /// Evidence collection or assessment failed.
        /// </summary>
        internal const string Error = "error";
    }

    /// <summary>
    /// Well-known evidence-basis values.
    /// </summary>
    internal static class TransformEvidenceBasis
    {
        /// <summary>
        /// Basis for deterministically resolved evidence.
        /// </summary>
        internal const string Deterministic = "deterministic";
        /// <summary>
        /// Basis for mechanically validated pattern-review evidence.
        /// </summary>
        internal const string ReviewValidated = "review-validated";
        /// <summary>
        /// Basis for evidence requirements awaiting grounded pattern-review evidence.
        /// </summary>
        internal const string ReviewUnverified = "review-unverified";
        /// <summary>
        /// No evidence basis is assigned.
        /// </summary>
        internal const string None = "none";
    }

    /// <summary>
    /// One durable evidence assessment for a target decision.
    /// </summary>
    internal sealed record TransformEvidenceAssessment
    {
        /// <summary>
        /// Stable id for this evidence assessment.
        /// </summary>
        public string EvidenceAssessmentId { get; init; }

        /// <summary>
        /// Stable id for the compiled requirement set.
        /// </summary>
        public string RequirementSetId { get; init; }

        /// <summary>
        /// Hash of the assessment inputs.
        /// </summary>
        public string InputHash { get; init; }

        /// <summary>
        /// Owning transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Target id evaluated by this evidence assessment.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Queue transform iteration id associated with this evidence assessment.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Target execution pass associated with this evidence assessment.
        /// </summary>
        public int? Pass { get; init; }

        /// <summary>
        /// Execution revision evaluated by this evidence assessment.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// File evidence capture id used as input.
        /// </summary>
        public string FileCaptureId { get; init; }

        /// <summary>
        /// Overall evidence assessment status.
        /// </summary>
        public string Status { get; init; } = "completed";

        /// <summary>
        /// Timestamp when the evidence assessment was created.
        /// </summary>
        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// Compiled evidence requirements.
        /// </summary>
        public List<TransformEvidenceRequirement> Requirements { get; init; } = [];

        /// <summary>
        /// Assessment results produced for evidence requirements.
        /// </summary>
        public List<TransformAssessmentResult> Results { get; init; } = [];

        /// <summary>
        /// Pattern-review requests created by this assessment.
        /// </summary>
        public List<TransformPatternReviewRequest> ReviewRequests { get; init; } = [];

        /// <summary>
        /// Pattern-review claims and validation results.
        /// </summary>
        public List<TransformPatternReviewClaim> ReviewClaims { get; init; } = [];

        /// <summary>
        /// Total number of evidence requirements.
        /// </summary>
        public int RequirementCount => Requirements?.Count ?? 0;
        /// <summary>
        /// Number of resolved requirements.
        /// </summary>
        public int ResolvedCount => CountStatus(TransformEvidenceStates.Resolved);
        /// <summary>
        /// Number of unresolved requirements.
        /// </summary>
        public int UnresolvedCount => CountStatus(TransformEvidenceStates.Unresolved);
        /// <summary>
        /// Number of requirements that remain unverified.
        /// </summary>
        public int UnverifiedCount => CountStatus(TransformEvidenceStates.Unverified);
        /// <summary>
        /// Number of rejected pattern-review claims.
        /// </summary>
        public int RejectedClaimCount => ReviewClaims?.Count(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal)) ?? 0;
        /// <summary>
        /// Counts requirements with the requested status.
        /// </summary>
        private int CountStatus(string status) =>
            Requirements?.Count(requirement => string.Equals(requirement.Status, status, StringComparison.Ordinal)) ?? 0;
    }

    /// <summary>
    /// Latest-only evidence locations for one transform target, pattern, and file.
    /// </summary>
    internal sealed record TransformEvidenceLocationFile
    {
        /// <summary>
        /// Target id that owns the evidence.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Pattern id associated with the locations.
        /// </summary>
        public string PatternId { get; init; }

        /// <summary>
        /// Dashboard-normalized file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Whether the file is also present in the current changed-file diff.
        /// </summary>
        public bool HasDiff { get; init; }

        /// <summary>
        /// Changed-file type when diff evidence exists.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FileChangeKind? ChangeType { get; init; }

        /// <summary>
        /// Canonical logical locations in this file.
        /// </summary>
        public IReadOnlyList<TransformEvidenceLocation> Locations { get; init; } = [];
    }

    /// <summary>
    /// One merged logical transform evidence location.
    /// </summary>
    internal sealed record TransformEvidenceLocation
    {
        /// <summary>
        /// Owning pattern instance identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string InstanceId { get; init; }
        /// <summary>
        /// Pattern instance verdict.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; init; }
        /// <summary>
        /// Stable explanation for the verdict.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Reason { get; init; }
        /// <summary>
        /// Exact source side for this occurrence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Side { get; init; }
        /// <summary>
        /// Stable key inside the file and evidence location group.
        /// </summary>
        public string Key { get; init; }
        /// <summary>
        /// First 1-based line for this location, when known.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? StartLineNumber { get; init; }
        /// <summary>
        /// First 1-based UTF-16 column for this location.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? StartColumnNumber { get; init; }
        /// <summary>
        /// Last 1-based line for this location, when a range is known.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EndLineNumber { get; init; }
        /// <summary>
        /// Exclusive 1-based UTF-16 end column for this location.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EndColumnNumber { get; init; }
        /// <summary>
        /// Owning edit identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EditKey { get; init; }
        /// <summary>
        /// Selected atomic fact identity.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FactId { get; init; }
        /// <summary>
        /// Bounded source snippet for this location.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Snippet { get; init; }
        /// <summary>
        /// Persisted real-source code shapes for this occurrence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CodeShapeSet Shapes { get; init; }
        /// <summary>
        /// Exact side-aware source ranges anchoring this location.
        /// </summary>
        public IReadOnlyList<TransformEvidenceLocationAnchor> Anchors { get; init; } = [];
    }

    /// <summary>
    /// One exact side-aware source range anchoring an evidence location.
    /// </summary>
    /// <param name="Side">Diff side containing the range.</param>
    /// <param name="RowKind">Rendered diff row kind containing the range.</param>
    /// <param name="StartLineNumber">Inclusive one-based start line.</param>
    /// <param name="EndLineNumber">Inclusive one-based end line.</param>
    internal sealed record TransformEvidenceLocationAnchor(
        string Side,
        string RowKind,
        int StartLineNumber,
        int EndLineNumber);

    /// <summary>
    /// One evidence requirement compiled from a transform pattern form.
    /// </summary>
    internal sealed record TransformEvidenceRequirement
    {
        /// <summary>
        /// Stable requirement id.
        /// </summary>
        public string RequirementId { get; init; }
        /// <summary>
        /// Owning evidence assessment id.
        /// </summary>
        public string EvidenceAssessmentId { get; init; }
        /// <summary>
        /// Display and persistence order.
        /// </summary>
        public int Ordinal { get; init; }
        /// <summary>
        /// Current pattern instance represented by this requirement.
        /// </summary>
        public string PatternInstanceId { get; init; }
        /// <summary>
        /// Source transform pattern id.
        /// </summary>
        public string PatternId { get; init; }
        /// <summary>
        /// Source transform pattern role.
        /// </summary>
        public string PatternRole { get; init; }
        /// <summary>
        /// Source transform pattern operation.
        /// </summary>
        public string Operation { get; init; }
        /// <summary>
        /// Pattern form name.
        /// </summary>
        public string Form { get; init; }
        /// <summary>
        /// Semantic role of the pattern form.
        /// </summary>
        public string FormRole { get; init; }
        /// <summary>
        /// Matcher kind used by the pattern form.
        /// </summary>
        public string Kind { get; init; }
        /// <summary>
        /// Expected post-transform presence.
        /// </summary>
        public string ExpectedPresence { get; init; }
        /// <summary>
        /// Evidence capability inferred from the matcher.
        /// </summary>
        public string Capability { get; init; }
        /// <summary>
        /// Observation question this requirement asks.
        /// </summary>
        public string Question { get; init; }
        /// <summary>
        /// Current evidence state.
        /// </summary>
        public string Status { get; init; } = TransformEvidenceStates.Unverified;
        /// <summary>
        /// Basis that produced the current evidence state.
        /// </summary>
        public string Basis { get; init; } = TransformEvidenceBasis.None;
        /// <summary>
        /// Human-readable evidence summary.
        /// </summary>
        public string Summary { get; init; }
        /// <summary>
        /// Machine-readable evidence reason.
        /// </summary>
        public string Reason { get; init; }
    }

    /// <summary>
    /// One deterministic or reviewed assessment result for an evidence requirement.
    /// </summary>
    internal sealed record TransformAssessmentResult
    {
        /// <summary>
        /// Stable assessment result id.
        /// </summary>
        public string ResultId { get; init; }
        /// <summary>
        /// Owning evidence assessment id.
        /// </summary>
        public string EvidenceAssessmentId { get; init; }
        /// <summary>
        /// Requirement id resolved by this row.
        /// </summary>
        public string RequirementId { get; init; }
        /// <summary>
        /// Kind of assessment result produced.
        /// </summary>
        public string ResultKind { get; init; }
        /// <summary>
        /// Evidence state produced by this result.
        /// </summary>
        public string Status { get; init; }
        /// <summary>
        /// Basis that produced this result.
        /// </summary>
        public string Basis { get; init; }
        /// <summary>
        /// Number of matched evidence locations.
        /// </summary>
        public int MatchCount { get; init; }
        /// <summary>
        /// Number of files with matched evidence.
        /// </summary>
        public int FileCount { get; init; }
        /// <summary>
        /// Human-readable result summary.
        /// </summary>
        public string Summary { get; init; }
        /// <summary>
        /// Serialized result evidence details.
        /// </summary>
        public string EvidenceJson { get; init; }
    }

    /// <summary>
    /// Compiles and resolves target decision evidence requirements.
    /// </summary>
    internal static class TransformEvidenceAssessmentEngine
    {
        /// <summary>
        /// Capability for deterministically matched regular-expression forms.
        /// </summary>
        private const string CapabilityRegex = "regex";

        /// <summary>
        /// Capability for forms without deterministic assessment support.
        /// </summary>
        private const string CapabilityNone = "none";

        /// <summary>
        /// Runs deterministic evidence assessment for one target decision and persists it.
        /// </summary>
        internal static TransformEvidenceAssessment RunDecisionEvidenceAssessment(
            TransformTarget target,
            TransformEventSink eventSink = null,
            string queueItemId = null,
            int? queueAttempt = null,
            int? pass = null,
            string patternScope = null,
            int maxPatternReviewRequirementsPerRequest = 80)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            ArgumentNullException.ThrowIfNull(target.Root, nameof(target.Root));
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
            var patterns = TransformDecisionAgent.SelectExecutionPatterns(target.Root.LoadTransformPatterns(), patternScope);
            var inputHash = CreateEvidenceAssessmentInputHash(target, snapshot, patterns);
            var evidenceAssessmentId = $"assessment_{TransformReviewIds.ShortHash($"{target.Root.Id}:{target.Id}:{snapshot.ExecutionRevision}:{inputHash}")}";
            var requirementSetId = $"requirement_set_{TransformReviewIds.ShortHash(string.Join("\n", patterns.Select(pattern => pattern.Id)) + inputHash)}";
            var requirements = CompileRequirements(evidenceAssessmentId, patterns, snapshot.PatternInstances);
            var (Requirements, Results) = ResolveDeterministicEvidence(evidenceAssessmentId, requirements, snapshot);
            var firstReviewRequest = CreatePatternReviewRequest(
                evidenceAssessmentId,
                target.Id,
                inputHash,
                Requirements,
                [],
                maxPatternReviewRequirementsPerRequest);
            var reviewRequests = firstReviewRequest is null ? new List<TransformPatternReviewRequest>() : [firstReviewRequest];
            var assessment = new TransformEvidenceAssessment {
                EvidenceAssessmentId = evidenceAssessmentId,
                RequirementSetId = requirementSetId,
                InputHash = inputHash,
                TransformId = target.Root.Id,
                TargetId = target.Id,
                IterationId = target.Root.QueueState?.IterationId,
                Pass = pass ?? snapshot.State.CompletedPassCount,
                ExecutionRevision = snapshot.ExecutionRevision,
                FileCaptureId = snapshot.FileEvidenceCapture?.CaptureId,
                Status = "completed",
                Requirements = Requirements,
                Results = Results,
                ReviewRequests = reviewRequests
            };
            database.RecordEvidenceAssessment(target.Root, assessment);
            return assessment;
        }

        /// <summary>
        /// Compiles current pattern instances into evidence requirements.
        /// </summary>
        internal static List<TransformEvidenceRequirement> CompileRequirements(
            string evidenceAssessmentId,
            IReadOnlyList<ChangePattern> patterns,
            IReadOnlyList<ChangePatternInstance> patternInstances)
        {
            var requirements = new List<TransformEvidenceRequirement>();
            int ordinal = 0;
            var patternMap = (patterns ?? [])
                .Where(pattern => !string.IsNullOrWhiteSpace(pattern?.Id))
                .ToDictionary(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var instance in (patternInstances ?? [])
                .Where(instance => instance is not null && patternMap.ContainsKey(instance.PatternId))
                .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                var pattern = patternMap[instance.PatternId];
                var occurrence = (pattern.IsForbiddenPattern()
                    ? instance.Occurrences?.FirstOrDefault(item => item.FormName == ChangePatternRules.ForbidFormName)
                    : null) ?? (instance.Occurrences is { Count: > 0 } ? instance.Occurrences[0] : null);
                var formName = occurrence?.FormName;
                var formRole = occurrence?.FormRole;
                var form = pattern.EnumerateForms()
                    .FirstOrDefault(candidate => string.Equals(candidate.Name, formName, StringComparison.OrdinalIgnoreCase))
                    .Form;
                var expectedPresence = string.IsNullOrWhiteSpace(formName)
                    ? null
                    : ChangePatternRules.GetExpectedPresence(pattern, formName);
                ordinal++;
                requirements.Add(new TransformEvidenceRequirement {
                    EvidenceAssessmentId = evidenceAssessmentId,
                    RequirementId = $"req_{TransformReviewIds.ShortHash($"{evidenceAssessmentId}:{instance.InstanceId}")}",
                    Ordinal = ordinal,
                    PatternInstanceId = instance.InstanceId,
                    PatternId = pattern.Id,
                    PatternRole = ChangePatternRules.GetPatternRole(pattern),
                    Operation = pattern.IsForbiddenPattern()
                        ? null
                        : ChangePatternRules.NormalizePatternOperation(pattern),
                    Form = formName,
                    FormRole = formRole,
                    Kind = form?.Kind,
                    ExpectedPresence = expectedPresence,
                    Capability = ChangePatternForm.IsDeterministic(form?.Kind) ? CapabilityRegex : CapabilityNone,
                    Question = $"Explain pattern instance `{instance.InstanceId}` for `{pattern.Id}`.",
                    Status = instance.Status,
                    Basis = TransformEvidenceBasis.Deterministic,
                    Summary = $"{pattern.Id} is {instance.Status} at {instance.FilePath}: {instance.Reason}.",
                    Reason = instance.Reason
                });
            }
            return requirements;
        }

        /// <summary>
        /// Validates pattern-review claims against canonical current diff rows.
        /// </summary>
        internal static IReadOnlyList<TransformPatternReviewClaim> ValidateReviewClaims(
            IEnumerable<TransformPatternReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var diffMap = CreateReviewDiffMap(currentDiffs);
            var validated = new List<TransformPatternReviewClaim>();
            foreach (var claim in claims ?? []) {
                var normalized = ResolvePatternReviewClaimEvidence(
                    NormalizePatternReviewClaimEvidence(claim),
                    diffMap);
                var reason = ValidatePatternReviewClaim(normalized, diffMap);
                validated.Add(normalized with {
                    ValidationStatus = reason is null ? TransformReviewClaimValidationStatuses.Accepted : TransformReviewClaimValidationStatuses.Rejected,
                    RejectionReason = reason
                });
            }
            return validated;
        }

        /// <summary>
        /// Validates pattern-review claims against a specific request and canonical current diff rows.
        /// </summary>
        internal static IReadOnlyList<TransformPatternReviewClaim> ValidateReviewClaims(
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IEnumerable<TransformPatternReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            ArgumentNullException.ThrowIfNull(assessment, nameof(assessment));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var requestRequirements = new HashSet<string>(request.RequirementIds ?? [], StringComparer.OrdinalIgnoreCase);
            var requirementMap = (assessment.Requirements ?? [])
                .ToDictionary(requirement => requirement.RequirementId, StringComparer.OrdinalIgnoreCase);
            var diffMap = CreateReviewDiffMap(currentDiffs);
            var validatedClaims = new List<TransformPatternReviewClaim>();
            foreach (var claim in claims ?? []) {
                var normalized = NormalizePatternReviewClaimEvidence(claim);
                var reason = ValidatePatternReviewClaimEnvelope(normalized, assessment, request, requestRequirements, requirementMap);
                if (reason is null) {
                    normalized = ResolvePatternReviewClaimEvidence(normalized, diffMap, requirementMap);
                    reason = ValidatePatternReviewClaim(normalized, diffMap);
                }
                validatedClaims.Add(normalized with {
                    ValidationStatus = reason is null ? TransformReviewClaimValidationStatuses.Accepted : TransformReviewClaimValidationStatuses.Rejected,
                    RejectionReason = reason
                });
            }
            return validatedClaims;
        }

        /// <summary>
        /// Returns whether a rejected pattern-review claim failed for retryable citation formatting.
        /// </summary>
        internal static bool IsRetryablePatternReviewRejection(string reason)
        {
            reason = StripPatternReviewSpanPrefix(reason);
            return reason is "missing-evidence-span"
                or "missing-diff-id"
                or "unknown-diff-id"
                or "missing-anchor"
                or "unknown-anchor"
                or "diff-has-no-anchors";
        }

        /// <summary>
        /// Converts retryable citation-formatting failures into unverified claims after repair budget exhaustion.
        /// </summary>
        internal static IReadOnlyList<TransformPatternReviewClaim> LeaveRetryableReviewFailuresUnverified(
            IEnumerable<TransformPatternReviewClaim> claims)
        {
            return [.. (claims ?? []).Select(claim => {
                if (claim is null
                    || !string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal)
                    || !IsRetryablePatternReviewRejection(claim.RejectionReason)) {
                    return claim;
                }
                return NormalizePatternReviewClaimEvidence(claim with {
                    Status = TransformReviewClaimStatuses.Unverified,
                    EvidenceSpans = [],
                    Observations = [],
                    Rationale = $"Review evidence was left unverified after citation repair failed: {claim.RejectionReason}.",
                    ValidationStatus = null,
                    RejectionReason = null
                });
            })];
        }

        /// <summary>
        /// Applies validated pattern-review claims to an evidence assessment.
        /// </summary>
        internal static TransformEvidenceAssessment ApplyPatternReviewClaims(
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IEnumerable<TransformPatternReviewClaim> claims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            TransformTarget target = null,
            TransformEventSink eventSink = null,
            string queueItemId = null,
            int? queueAttempt = null,
            int? pass = null)
        {
            ArgumentNullException.ThrowIfNull(assessment, nameof(assessment));
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            var requestRequirements = new HashSet<string>(request.RequirementIds ?? [], StringComparer.OrdinalIgnoreCase);
            var requirementMap = (assessment.Requirements ?? [])
                .ToDictionary(requirement => requirement.RequirementId, StringComparer.OrdinalIgnoreCase);
            var diffMap = CreateReviewDiffMap(currentDiffs);
            var validatedClaims = new List<TransformPatternReviewClaim>();
            foreach (var claim in claims ?? []) {
                var normalized = NormalizePatternReviewClaimEvidence(claim);
                var reason = ValidatePatternReviewClaimEnvelope(normalized, assessment, request, requestRequirements, requirementMap);
                if (reason is null) {
                    normalized = ResolvePatternReviewClaimEvidence(normalized, diffMap, requirementMap);
                    reason = ValidatePatternReviewClaim(normalized, diffMap);
                }
                var validated = normalized with {
                    ValidationStatus = reason is null ? TransformReviewClaimValidationStatuses.Accepted : TransformReviewClaimValidationStatuses.Rejected,
                    RejectionReason = reason
                };
                validatedClaims.Add(validated);
                if (reason is not null) {
                    EmitPatternReviewClaimRejected(eventSink, target, assessment, request, validated, queueItemId, queueAttempt, pass);
                }
            }
            var requirements = (assessment.Requirements ?? []).ToList();
            var results = (assessment.Results ?? []).ToList();
            foreach (var claim in validatedClaims.Where(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Accepted, StringComparison.Ordinal))) {
                foreach (var requirementId in claim.RequirementIds ?? []) {
                    var index = requirements.FindIndex(requirement => string.Equals(requirement.RequirementId, requirementId, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) {
                        continue;
                    }
                    var existing = requirements[index];
                    if (!string.Equals(existing.Status, TransformEvidenceStates.Unverified, StringComparison.Ordinal)) {
                        EmitPatternReviewContradiction(eventSink, target, assessment, request, existing, claim, queueItemId, queueAttempt, pass);
                        continue;
                    }
                    requirements[index] = existing with {
                        Basis = TransformEvidenceBasis.ReviewValidated,
                        Summary = claim.Rationale.TrimToNull() ?? $"Pattern review cited `{claim.FilePath}`.",
                        Reason = existing.Reason
                    };
                    results.Add(new TransformAssessmentResult {
                        ResultId = $"{claim.ClaimId}_{TransformReviewIds.ShortHash(requirementId)}_result",
                        EvidenceAssessmentId = assessment.EvidenceAssessmentId,
                        RequirementId = requirementId,
                        ResultKind = "pattern-review",
                        Status = existing.Status,
                        Basis = TransformEvidenceBasis.ReviewValidated,
                        MatchCount = CountClaimObservationLocations(claim, requirementId),
                        FileCount = SelectClaimObservationLocations(claim, requirementId)
                            .Select(observation => NormalizeReviewPath(observation.FilePath))
                            .Where(path => !string.IsNullOrWhiteSpace(path))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Count(),
                        Summary = claim.Rationale.TrimToNull() ?? $"Pattern review cited `{claim.FilePath}`.",
                        EvidenceJson = JsonSerializer.Serialize(new {
                            claim.ClaimId,
                            claim.RequestId,
                            claim.RequirementIds,
                            claim.EvidenceSpans,
                            Observations = SelectClaimObservationLocations(claim, requirementId),
                            claim.ReviewedScope,
                            claim.Confidence
                        }, Settings.DefaultSerializerOptions)
                    });
                }
            }
            var requests = (assessment.ReviewRequests ?? [])
                .Select(existing => string.Equals(existing.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)
                    ? existing with { Status = ResolvePatternReviewRequestStatus(assessment, request, validatedClaims) }
                    : existing)
                .ToList();
            return assessment with {
                Status = "completed",
                Requirements = requirements,
                Results = results,
                ReviewRequests = requests,
                ReviewClaims = [.. (assessment.ReviewClaims ?? []), .. validatedClaims]
            };
        }

        /// <summary>
        /// Resolves whether a pattern-review request still has requirements without accepted claims.
        /// </summary>
        private static string ResolvePatternReviewRequestStatus(
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IReadOnlyList<TransformPatternReviewClaim> validatedClaims)
        {
            var required = new HashSet<string>(request?.RequirementIds ?? [], StringComparer.OrdinalIgnoreCase);
            if (required.Count == 0) {
                return "completed";
            }
            var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var claim in (assessment?.ReviewClaims ?? [])
                .Concat(validatedClaims ?? [])
                .Where(claim => string.Equals(claim.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Accepted, StringComparison.Ordinal))) {
                foreach (var requirementId in claim.RequirementIds ?? []) {
                    if (required.Contains(requirementId)) {
                        accepted.Add(requirementId);
                    }
                }
            }
            return required.All(accepted.Contains) ? "completed" : "scheduled";
        }

        /// <summary>
        /// Projects current deterministic pattern instances into assessment results.
        /// </summary>
        private static (List<TransformEvidenceRequirement> Requirements, List<TransformAssessmentResult> Results) ResolveDeterministicEvidence(
            string evidenceAssessmentId,
            IReadOnlyList<TransformEvidenceRequirement> requirements,
            TargetExecutionSnapshot snapshot)
        {
            var instanceMap = (snapshot.PatternInstances ?? [])
                .Where(instance => !string.IsNullOrWhiteSpace(instance?.InstanceId))
                .ToDictionary(instance => instance.InstanceId, StringComparer.Ordinal);
            var resolvedRequirements = new List<TransformEvidenceRequirement>();
            var results = new List<TransformAssessmentResult>();
            foreach (var requirement in requirements ?? []) {
                instanceMap.TryGetValue(requirement.PatternInstanceId ?? string.Empty, out var instance);
                var resolved = instance is null
                    ? requirement with {
                        Status = TransformEvidenceStates.Unverified,
                        Basis = TransformEvidenceBasis.None,
                        Summary = $"Pattern instance `{requirement.PatternInstanceId ?? "unknown"}` is unavailable.",
                        Reason = ChangePatternInstanceReasons.FactUnavailable
                    }
                    : requirement;
                resolvedRequirements.Add(resolved);
                results.Add(new TransformAssessmentResult {
                    EvidenceAssessmentId = evidenceAssessmentId,
                    RequirementId = resolved.RequirementId,
                    ResultId = $"result_{TransformReviewIds.ShortHash($"{resolved.RequirementId}:pattern-instance:{resolved.Status}:{resolved.Reason}")}",
                    ResultKind = "pattern-instance",
                    Status = resolved.Status,
                    Basis = resolved.Basis,
                    MatchCount = instance?.Occurrences?.Count ?? 0,
                    FileCount = instance?.Occurrences?
                        .Select(occurrence => occurrence.FilePath)
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count() ?? 0,
                    Summary = resolved.Summary,
                    EvidenceJson = instance is null
                        ? null
                        : JsonSerializer.Serialize(instance, Settings.DefaultSerializerOptions)
                });
            }
            return (resolvedRequirements, results);
        }

        /// <summary>
        /// Creates the next adaptive pattern-review request for uncovered requirements.
        /// </summary>
        internal static TransformPatternReviewRequest CreateNextPatternReviewRequest(
            TransformEvidenceAssessment assessment,
            int maxRequirementsPerRequest)
        {
            if (assessment is null) {
                return null;
            }
            return CreatePatternReviewRequest(
                assessment.EvidenceAssessmentId,
                assessment.TargetId,
                assessment.InputHash,
                assessment.Requirements,
                assessment.ReviewRequests,
                maxRequirementsPerRequest);
        }

        /// <summary>
        /// Creates one pattern-review batch for requirements deterministic evidence cannot settle.
        /// </summary>
        private static TransformPatternReviewRequest CreatePatternReviewRequest(
            string evidenceAssessmentId,
            string targetId,
            string inputHash,
            IReadOnlyList<TransformEvidenceRequirement> requirements,
            IReadOnlyList<TransformPatternReviewRequest> existingRequests,
            int maxRequirementsPerRequest = 80)
        {
            maxRequirementsPerRequest = Math.Max(1, maxRequirementsPerRequest);
            var alreadyRequested = (existingRequests ?? [])
                .SelectMany(request => request.RequirementIds ?? [])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var candidates = requirements
                .Where(requirement => requirement.Status is TransformEvidenceStates.Unverified)
                .Where(requirement => !alreadyRequested.Contains(requirement.RequirementId))
                .Select(requirement => requirement.RequirementId)
                .Take(maxRequirementsPerRequest)
                .ToList();
            if (candidates.Count == 0) {
                return null;
            }
            return new TransformPatternReviewRequest {
                RequestId = $"review_{TransformReviewIds.ShortHash($"{evidenceAssessmentId}:{string.Join(",", candidates)}")}",
                EvidenceAssessmentId = evidenceAssessmentId,
                TargetId = targetId,
                InputHash = inputHash,
                Reason = "explain-unverified-pattern-evidence",
                RequirementIds = candidates
            };
        }

        /// <summary>
        /// Creates a stable hash over evidence assessment inputs for claim validation.
        /// </summary>
        private static string CreateEvidenceAssessmentInputHash(
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            IReadOnlyList<ChangePattern> patterns)
        {
            var payload = JsonSerializer.Serialize(new {
                transformId = target.Root.Id,
                targetId = target.Id,
                snapshot.ExecutionRevision,
                fileCaptureId = snapshot.FileEvidenceCapture?.CaptureId,
                patterns = patterns.Select(pattern => pattern.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList(),
                patternInstances = (snapshot.PatternInstances ?? [])
                    .Where(instance => patterns.Any(pattern =>
                        string.Equals(pattern.Id, instance.PatternId, StringComparison.OrdinalIgnoreCase)))
                    .Select(instance => new {
                        instance.InstanceId,
                        instance.PatternId,
                        instance.Status,
                        instance.Reason,
                        instance.FilePath,
                        instance.EditKey,
                        occurrenceIds = (instance.Occurrences ?? [])
                            .Select(occurrence => occurrence.OccurrenceId)
                            .OrderBy(id => id, StringComparer.Ordinal)
                            .ToList()
                    })
                    .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)
                    .ToList(),
                diffs = snapshot.CurrentFileDiffs
                    .Select(diff => new { diff.FilePath, diff.DiffDigest, diff.ChangeType })
                    .OrderBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            }, Settings.DefaultSerializerOptions);
            return HashUtils.GetSha256Digest(payload);
        }

        /// <summary>
        /// Validates one pattern-review claim against current canonical diff content.
        /// </summary>
        private static string ValidatePatternReviewClaim(
            TransformPatternReviewClaim claim,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (claim is null) {
                return "missing-claim";
            }
            var spans = claim.EvidenceSpans ?? [];
            if (claim.Status is TransformReviewClaimStatuses.Unverified && spans.Count == 0) {
                return null;
            }
            for (var index = 0; index < spans.Count; index++) {
                var reason = ValidatePatternReviewEvidenceSpan(spans[index], diffMap);
                if (reason is not null) {
                    return spans.Count == 1 ? reason : $"span-{(index + 1).ToString(CultureInfo.InvariantCulture)}-{reason}";
                }
            }
            var observations = claim.Observations ?? [];
            for (var index = 0; index < observations.Count; index++) {
                var reason = ValidatePatternReviewObservation(observations[index], claim, diffMap);
                if (reason is not null) {
                    return observations.Count == 1 ? reason : $"observation-{(index + 1).ToString(CultureInfo.InvariantCulture)}-{reason}";
                }
            }
            if (spans.Count == 0 && observations.Count == 0 && !HasCompletePatternReviewScope(claim.ReviewedScope)) {
                return "missing-evidence-span";
            }
            return null;
        }

        /// <summary>
        /// Returns whether a claim has complete reviewed scope for absence-based evidence.
        /// </summary>
        private static bool HasCompletePatternReviewScope(TransformPatternReviewScope scope)
        {
            if (scope is null || !scope.Complete) {
                return false;
            }
            return (scope.Files?.Count ?? 0) > 0
                || (scope.Globs?.Count ?? 0) > 0
                || (scope.Symbols?.Count ?? 0) > 0
                || (scope.Searches?.Count ?? 0) > 0;
        }

        /// <summary>
        /// Validates one semantic pattern observation against the current claim and canonical diff projection.
        /// </summary>
        private static string ValidatePatternReviewObservation(
            TransformPatternReviewObservation observation,
            TransformPatternReviewClaim claim,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (observation is null) {
                return "missing-observation";
            }
            if (string.IsNullOrWhiteSpace(observation.RequirementId)) {
                return "missing-requirement-id";
            }
            if (!(claim.RequirementIds ?? []).Contains(observation.RequirementId, StringComparer.OrdinalIgnoreCase)) {
                return "unknown-requirement-id";
            }
            return ValidatePatternReviewEvidenceSpan(observation.EvidenceSpan, diffMap);
        }

        /// <summary>
        /// Validates one pattern-review evidence span against current canonical diff projection anchors.
        /// </summary>
        private static string ValidatePatternReviewEvidenceSpan(
            TransformPatternReviewEvidenceSpan span,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (span is null) {
                return "missing-evidence-span";
            }
            return ValidateReviewDiffAnchors(span.DiffId, span.Anchors, diffMap);
        }

        /// <summary>
        /// Normalizes review claim evidence spans and mirrors the first server-derived span into the compact claim citation fields.
        /// </summary>
        private static TransformPatternReviewClaim NormalizePatternReviewClaimEvidence(TransformPatternReviewClaim claim)
        {
            if (claim is null) {
                return null;
            }
            var spans = (claim.EvidenceSpans ?? [])
                .Where(span => span is not null)
                .Select(span => span with {
                    DiffId = span.DiffId?.Trim(),
                    Anchors = [.. (span.Anchors ?? [])
                        .Select(anchor => anchor?.Trim())
                        .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                        .Distinct(StringComparer.OrdinalIgnoreCase)]
                })
                .ToList();
            var primary = spans.FirstOrDefault();
            var requirementIds = (claim.RequirementIds ?? [])
                .Concat(string.IsNullOrWhiteSpace(claim.RequirementId) ? Array.Empty<string>() : [claim.RequirementId])
                .Select(requirementId => requirementId?.Trim())
                .Where(requirementId => !string.IsNullOrWhiteSpace(requirementId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var observations = NormalizePatternReviewObservations(claim.Observations, requirementIds, claim.Status, claim.Rationale);
            spans = MergePatternReviewEvidenceSpans(spans, observations);
            primary = spans.FirstOrDefault();
            return claim with {
                RequirementId = requirementIds.FirstOrDefault(),
                RequirementIds = requirementIds,
                EvidenceSpans = spans,
                Observations = observations,
                ReviewedScope = NormalizePatternReviewScope(claim.ReviewedScope),
                FilePath = primary?.FilePath,
                LineNumber = primary?.LineNumber,
                DiffSide = primary?.DiffSide,
                Quote = primary?.Quote,
                DiffDigest = primary?.DiffDigest
            };
        }

        /// <summary>
        /// Merges claim-level spans and observation-level spans into one validation list.
        /// </summary>
        private static List<TransformPatternReviewEvidenceSpan> MergePatternReviewEvidenceSpans(
            IReadOnlyList<TransformPatternReviewEvidenceSpan> spans,
            IReadOnlyList<TransformPatternReviewObservation> observations)
        {
            var merged = new List<TransformPatternReviewEvidenceSpan>();
            foreach (var span in spans ?? []) {
                AddPatternReviewEvidenceSpan(merged, span);
            }
            foreach (var observation in observations ?? []) {
                AddPatternReviewEvidenceSpan(merged, observation.EvidenceSpan);
            }
            return merged;
        }

        /// <summary>
        /// Adds one evidence span when an equivalent citation is not already present.
        /// </summary>
        private static void AddPatternReviewEvidenceSpan(
            List<TransformPatternReviewEvidenceSpan> spans,
            TransformPatternReviewEvidenceSpan span)
        {
            if (span is null) {
                return;
            }
            var key = CreatePatternReviewSpanKey(span);
            if (!spans.Any(existing => string.Equals(CreatePatternReviewSpanKey(existing), key, StringComparison.OrdinalIgnoreCase))) {
                spans.Add(span);
            }
        }

        /// <summary>
        /// Normalizes reviewed scope metadata for absence-oriented semantic review claims.
        /// </summary>
        private static TransformPatternReviewScope NormalizePatternReviewScope(TransformPatternReviewScope scope)
        {
            if (scope is null) {
                return null;
            }
            return scope with {
                Files = NormalizeReviewScopeValues(scope.Files),
                Globs = NormalizeReviewScopeValues(scope.Globs),
                Symbols = NormalizeReviewScopeValues(scope.Symbols),
                Searches = NormalizeReviewScopeValues(scope.Searches),
                Rationale = scope.Rationale.TrimToNull()
            };
        }

        /// <summary>
        /// Normalizes reviewed-scope string collections.
        /// </summary>
        private static IReadOnlyList<string> NormalizeReviewScopeValues(IReadOnlyList<string> values) =>
            StringUtils.NormalizeDistinctValues(values);

        /// <summary>
        /// Normalizes semantic observations.
        /// </summary>
        private static IReadOnlyList<TransformPatternReviewObservation> NormalizePatternReviewObservations(
            IReadOnlyList<TransformPatternReviewObservation> observations,
            IReadOnlyList<string> requirementIds,
            string status,
            string rationale)
        {
            return [.. (observations ?? [])
                .Where(observation => observation is not null)
                .Select((observation, index) => NormalizePatternReviewObservation(observation, index + 1, requirementIds, status, rationale))
                .Where(observation => observation is not null)];
        }

        /// <summary>
        /// Normalizes one semantic observation with claim defaults.
        /// </summary>
        private static TransformPatternReviewObservation NormalizePatternReviewObservation(
            TransformPatternReviewObservation observation,
            int ordinal,
            IReadOnlyList<string> requirementIds,
            string status,
            string rationale)
        {
            if (observation is null) {
                return null;
            }
            var requirementId = observation.RequirementId.TrimToNull();
            if (requirementId is null && requirementIds?.Count == 1) {
                requirementId = requirementIds[0];
            }
            return observation with {
                ObservationId = observation.ObservationId.TrimToNull() ?? $"obs_{ordinal.ToString(CultureInfo.InvariantCulture)}",
                RequirementId = requirementId,
                Basis = observation.Basis.TrimToNull(),
                Status = observation.Status.TrimToNull() ?? status,
                EvidenceSpan = NormalizePatternReviewEvidenceSpan(observation.EvidenceSpan),
                Rationale = observation.Rationale.TrimToNull() ?? rationale.TrimToNull()
            };
        }

        /// <summary>
        /// Normalizes one review evidence span.
        /// </summary>
        private static TransformPatternReviewEvidenceSpan NormalizePatternReviewEvidenceSpan(TransformPatternReviewEvidenceSpan span)
        {
            if (span is null) {
                return null;
            }
            return span with {
                DiffId = span.DiffId?.Trim(),
                Anchors = [.. (span.Anchors ?? [])
                    .Select(anchor => anchor?.Trim())
                    .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                    .Distinct(StringComparer.OrdinalIgnoreCase)]
            };
        }

        /// <summary>
        /// Resolves review evidence anchors into server-derived canonical diff metadata.
        /// </summary>
        private static TransformPatternReviewClaim ResolvePatternReviewClaimEvidence(
            TransformPatternReviewClaim claim,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap,
            IReadOnlyDictionary<string, TransformEvidenceRequirement> requirementMap = null)
        {
            if (claim is null || ((claim.EvidenceSpans?.Count ?? 0) == 0 && (claim.Observations?.Count ?? 0) == 0)) {
                return claim;
            }
            var resolvedSpans = new List<TransformPatternReviewEvidenceSpan>();
            foreach (var span in claim.EvidenceSpans ?? []) {
                resolvedSpans.Add(ResolvePatternReviewEvidenceSpan(span, diffMap));
            }
            var spanMap = resolvedSpans
                .Where(span => span is not null)
                .GroupBy(CreatePatternReviewSpanKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var resolvedObservations = (claim.Observations ?? [])
                .Select(observation => ResolvePatternReviewObservation(observation, diffMap, spanMap, requirementMap))
                .ToList();
            return NormalizePatternReviewClaimEvidence(claim with { EvidenceSpans = resolvedSpans, Observations = resolvedObservations });
        }

        /// <summary>
        /// Resolves one semantic pattern observation using canonical diff metadata and requirement metadata.
        /// </summary>
        private static TransformPatternReviewObservation ResolvePatternReviewObservation(
            TransformPatternReviewObservation observation,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap,
            IReadOnlyDictionary<string, TransformPatternReviewEvidenceSpan> spanMap,
            IReadOnlyDictionary<string, TransformEvidenceRequirement> requirementMap)
        {
            if (observation is null) {
                return null;
            }
            var span = ResolvePatternReviewEvidenceSpan(observation.EvidenceSpan, diffMap);
            if (span is not null && spanMap.TryGetValue(CreatePatternReviewSpanKey(span), out var resolvedSpan)) {
                span = resolvedSpan;
            }
            TransformEvidenceRequirement requirement = null;
            requirementMap?.TryGetValue(observation.RequirementId ?? string.Empty, out requirement);
            return observation with {
                PatternId = requirement?.PatternId ?? observation.PatternId,
                PatternRole = requirement?.PatternRole ?? observation.PatternRole,
                Form = requirement?.Form ?? observation.Form,
                FormRole = requirement?.FormRole ?? observation.FormRole,
                Basis = ResolvePatternReviewObservationBasis(observation.Basis, span?.DiffSide),
                EvidenceSpan = span,
                FilePath = span?.FilePath,
                StartLineNumber = span?.LineNumber,
                EndLineNumber = ResolvePatternReviewObservationEndLine(span),
                DiffSide = span?.DiffSide,
                Quote = span?.Quote,
                DiffDigest = span?.DiffDigest
            };
        }

        /// <summary>
        /// Creates a stable comparison key for a review citation span.
        /// </summary>
        private static string CreatePatternReviewSpanKey(TransformPatternReviewEvidenceSpan span) =>
            string.Join('\u001f', span?.DiffId ?? string.Empty, string.Join(",", span?.Anchors ?? []));

        /// <summary>
        /// Resolves a semantic observation basis from reviewer input or diff side.
        /// </summary>
        private static string ResolvePatternReviewObservationBasis(string basis, string diffSide)
        {
            var normalized = basis.TrimToNull();
            if (normalized is not null) {
                return normalized;
            }
            return diffSide switch {
                "added" => "after",
                "removed" => "before",
                "mixed" => "diff",
                _ => null
            };
        }

        /// <summary>
        /// Infers an observation end line from the resolved quote when possible.
        /// </summary>
        private static int? ResolvePatternReviewObservationEndLine(TransformPatternReviewEvidenceSpan span)
        {
            if (span?.LineNumber is not > 0 || string.IsNullOrWhiteSpace(span.Quote)) {
                return span?.LineNumber;
            }
            var lineCount = span.Quote.Split('\n').Length;
            return lineCount > 1 ? span.LineNumber + lineCount - 1 : span.LineNumber;
        }

        /// <summary>
        /// Counts grounded semantic observations for one requirement result.
        /// </summary>
        private static int CountClaimObservationLocations(TransformPatternReviewClaim claim, string requirementId) =>
            SelectClaimObservationLocations(claim, requirementId).Count();

        /// <summary>
        /// Selects grounded semantic observations that resolve one requirement.
        /// </summary>
        private static IEnumerable<TransformPatternReviewObservation> SelectClaimObservationLocations(
            TransformPatternReviewClaim claim,
            string requirementId) =>
            (claim?.Observations ?? [])
                .Where(observation => string.Equals(observation.RequirementId, requirementId, StringComparison.OrdinalIgnoreCase))
                .Where(observation => !string.IsNullOrWhiteSpace(observation.FilePath) || !string.IsNullOrWhiteSpace(observation.Quote));

        /// <summary>
        /// Resolves one reviewer-cited diff projection span into canonical source metadata.
        /// </summary>
        private static TransformPatternReviewEvidenceSpan ResolvePatternReviewEvidenceSpan(
            TransformPatternReviewEvidenceSpan span,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (span is null) {
                return span;
            }
            var location = ResolveReviewDiffLocation(span.DiffId, span.Anchors, diffMap);
            if (location.FilePath is null) {
                return span with {
                    DiffId = location.DiffId,
                    Anchors = location.Anchors
                };
            }
            return span with {
                DiffId = location.DiffId,
                Anchors = location.Anchors,
                FilePath = location.FilePath,
                LineNumber = location.StartLine,
                DiffSide = location.DiffSide,
                Quote = location.Quote,
                DiffDigest = location.DiffDigest
            };
        }

        /// <summary>
        /// Formats a canonical current diff projection with reviewer-citable changed-line anchors.
        /// </summary>
        internal static string FormatPatternReviewDiffProjection(TransformCurrentFileDiff diff)
        {
            if (diff is null || string.IsNullOrWhiteSpace(diff.RawPatch)) {
                return string.Empty;
            }
            var anchorMap = CreateReviewDiffAnchors(diff)
                .ToDictionary(anchor => anchor.PatchIndex, anchor => anchor.Anchor, EqualityComparer<int>.Default);
            var lines = NormalizeDiffText(diff.RawPatch).Split('\n');
            var width = anchorMap.Values.DefaultIfEmpty(string.Empty).Max(anchor => anchor.Length);
            var builder = new StringBuilder();
            for (var index = 0; index < lines.Length; index++) {
                if (anchorMap.TryGetValue(index, out var anchor)) {
                    builder.Append(anchor.PadRight(width));
                    builder.Append(' ');
                    builder.AppendLine(lines[index]);
                } else {
                    builder.Append(new string(' ', width));
                    builder.Append(' ');
                    builder.AppendLine(lines[index]);
                }
            }
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// One citable changed line in a canonical current diff projection.
        /// </summary>
        internal sealed record TransformReviewDiffAnchor(
            string Anchor,
            string Side,
            int LineNumber,
            int PatchIndex,
            string PatchLine);

        /// <summary>
        /// One server-resolved review diff location cited by issue or pattern semantic review.
        /// </summary>
        internal sealed record TransformReviewDiffLocation(
            string DiffId,
            IReadOnlyList<string> Anchors,
            string FilePath,
            int? StartLine,
            int? EndLine,
            string DiffSide,
            string Quote,
            string DiffDigest);

        /// <summary>
        /// Creates side-aware changed-line anchors for one canonical current diff projection.
        /// </summary>
        internal static IReadOnlyList<TransformReviewDiffAnchor> CreateReviewDiffAnchors(TransformCurrentFileDiff diff)
        {
            var rawPatch = NormalizeDiffText(diff?.RawPatch);
            if (string.IsNullOrWhiteSpace(rawPatch)) {
                return [];
            }
            var anchors = new List<TransformReviewDiffAnchor>();
            int? oldLine = null;
            int? newLine = null;
            var lines = rawPatch.Split('\n');
            for (var index = 0; index < lines.Length; index++) {
                var line = lines[index];
                if (TryParseReviewHunkHeader(line, out var oldStart, out var newStart)) {
                    oldLine = oldStart;
                    newLine = newStart;
                    continue;
                }
                if (oldLine is null || newLine is null) {
                    continue;
                }
                if (IsDiffSideLine(line, "added")) {
                    anchors.Add(new TransformReviewDiffAnchor(
                        $"R{newLine.Value.ToString(CultureInfo.InvariantCulture)}",
                        "added",
                        newLine.Value,
                        index,
                        line));
                    newLine++;
                    continue;
                }
                if (IsDiffSideLine(line, "removed")) {
                    anchors.Add(new TransformReviewDiffAnchor(
                        $"L{oldLine.Value.ToString(CultureInfo.InvariantCulture)}",
                        "removed",
                        oldLine.Value,
                        index,
                        line));
                    oldLine++;
                    continue;
                }
                if (line.StartsWith(' ') || line.Length == 0) {
                    oldLine++;
                    newLine++;
                }
            }
            return anchors;
        }

        /// <summary>
        /// Validates reviewer-provided diff anchors against canonical current diff projections.
        /// </summary>
        internal static string ValidateReviewDiffAnchors(
            string diffId,
            IReadOnlyList<string> anchors,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap)
        {
            if (string.IsNullOrWhiteSpace(diffId)) {
                return "missing-diff-id";
            }
            if (!TryGetReviewDiff(diffMap, diffId, out var diff)) {
                return "unknown-diff-id";
            }
            var normalizedAnchors = NormalizeReviewDiffAnchorLabels(anchors);
            if (normalizedAnchors.Count == 0) {
                return "missing-anchor";
            }
            var diffAnchors = CreateReviewDiffAnchors(diff)
                .ToDictionary(anchor => anchor.Anchor, StringComparer.OrdinalIgnoreCase);
            if (diffAnchors.Count == 0) {
                return "diff-has-no-anchors";
            }
            foreach (var anchor in normalizedAnchors) {
                if (!diffAnchors.ContainsKey(anchor)) {
                    return "unknown-anchor";
                }
            }
            return null;
        }

        /// <summary>
        /// Resolves reviewer-provided diff anchors into canonical source metadata.
        /// </summary>
        internal static TransformReviewDiffLocation ResolveReviewDiffLocation(
            string diffId,
            IReadOnlyList<string> anchors,
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap,
            bool stripPatchMarkers = false)
        {
            if (!TryGetReviewDiff(diffMap, diffId, out var diff)) {
                return new TransformReviewDiffLocation(diffId?.Trim(), NormalizeReviewDiffAnchorLabels(anchors), null, null, null, null, null, null);
            }
            var anchorMap = CreateReviewDiffAnchors(diff)
                .ToDictionary(anchor => anchor.Anchor, StringComparer.OrdinalIgnoreCase);
            var normalizedAnchors = NormalizeReviewDiffAnchorLabels(anchors);
            var resolved = normalizedAnchors
                .Where(anchorMap.ContainsKey)
                .Select(anchor => anchorMap[anchor])
                .ToList();
            if (resolved.Count == 0) {
                return new TransformReviewDiffLocation(diffId?.Trim(), normalizedAnchors, null, null, null, null, null, null);
            }
            var sides = resolved
                .Select(anchor => anchor.Side)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var quoteLines = stripPatchMarkers
                ? resolved.Select(anchor => StripReviewDiffMarker(anchor.PatchLine))
                : resolved.Select(anchor => anchor.PatchLine);
            return new TransformReviewDiffLocation(
                CreateReviewDiffId(diff),
                normalizedAnchors,
                diff.FilePath,
                resolved.Min(anchor => anchor.LineNumber),
                resolved.Max(anchor => anchor.LineNumber),
                sides.Count == 1 ? sides[0] : "mixed",
                string.Join("\n", quoteLines),
                diff.DiffDigest);
        }

        /// <summary>
        /// Normalizes reviewer-provided changed-line anchor labels.
        /// </summary>
        private static List<string> NormalizeReviewDiffAnchorLabels(IReadOnlyList<string> anchors) =>
            [.. (anchors ?? [])
                .Select(anchor => anchor?.Trim())
                .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Converts unified-diff changed lines into source text for evidence quotes.
        /// </summary>
        private static string StripReviewDiffMarker(string patchLine)
        {
            if (string.IsNullOrEmpty(patchLine)) {
                return patchLine;
            }
            return patchLine[0] is '+' or '-' ? patchLine[1..] : patchLine;
        }

        /// <summary>
        /// Parses the source line starts from a unified diff hunk header.
        /// </summary>
        private static bool TryParseReviewHunkHeader(string line, out int oldStart, out int newStart)
        {
            oldStart = 0;
            newStart = 0;
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("@@", StringComparison.Ordinal)) {
                return false;
            }
            var match = Regex.Match(line, @"@@\s+-(?<old>\d+)(?:,\d+)?\s+\+(?<new>\d+)(?:,\d+)?\s+@@");
            if (!match.Success) {
                return false;
            }
            oldStart = int.Parse(match.Groups["old"].Value, CultureInfo.InvariantCulture);
            newStart = int.Parse(match.Groups["new"].Value, CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>
        /// Builds a normalized map for canonical current-diff projection validation.
        /// </summary>
        internal static IReadOnlyDictionary<string, TransformCurrentFileDiff> CreateReviewDiffMap(
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var map = new Dictionary<string, TransformCurrentFileDiff>(StringComparer.OrdinalIgnoreCase);
            foreach (var diff in currentDiffs ?? []) {
                var diffId = CreateReviewDiffId(diff);
                if (!string.IsNullOrWhiteSpace(diffId) && !map.ContainsKey(diffId)) {
                    map[diffId] = diff;
                }
            }
            return map;
        }

        /// <summary>
        /// Resolves a reviewer-provided diff id against canonical current diff projections.
        /// </summary>
        internal static bool TryGetReviewDiff(
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap,
            string diffId,
            out TransformCurrentFileDiff diff)
        {
            diff = null;
            diffId = diffId?.Trim();
            if (string.IsNullOrWhiteSpace(diffId) || diffMap is null) {
                return false;
            }
            return diffMap.TryGetValue(diffId, out diff);
        }

        /// <summary>
        /// Creates a stable id for a canonical current diff projection.
        /// </summary>
        internal static string CreatePatternReviewDiffId(TransformCurrentFileDiff diff) =>
            CreateReviewDiffId(diff);

        /// <summary>
        /// Creates a stable id for a canonical current diff projection.
        /// </summary>
        internal static string CreateReviewDiffId(TransformCurrentFileDiff diff) =>
            diff is null || string.IsNullOrWhiteSpace(diff.FilePath) || string.IsNullOrWhiteSpace(diff.RawPatch)
                ? null
                : "diff:" + TransformReviewIds.ShortHash(string.Join("\0", [
                    NormalizeReviewPath(diff.TargetId),
                    NormalizeReviewPath(diff.FilePath),
                    NormalizeReviewPath(diff.OldPath),
                    diff.ChangeType.ToString(),
                    NormalizeDiffText(diff.RawPatch)
                ]));

        /// <summary>
        /// Normalizes review paths for claim grounding.
        /// </summary>
        private static string NormalizeReviewPath(string value)
            => PathUtils.NormalizeRelativePathForComparison(value);

        /// <summary>
        /// Normalizes line endings in reviewer diff text without changing line content.
        /// </summary>
        private static string NormalizeDiffText(string value) =>
            (value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');

        /// <summary>
        /// Removes the multi-span validation prefix from a rejection reason.
        /// </summary>
        private static string StripPatternReviewSpanPrefix(string reason)
        {
            reason = reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason) || !reason.StartsWith("span-", StringComparison.Ordinal)) {
                return reason;
            }
            var secondDash = reason.IndexOf('-', "span-".Length);
            return secondDash > 0 && secondDash + 1 < reason.Length ? reason[(secondDash + 1)..] : reason;
        }

        /// <summary>
        /// Returns true when the line is real added or removed content, excluding diff file headers.
        /// </summary>
        private static bool IsDiffSideLine(string line, string side) =>
            side switch {
                "added" => line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal),
                "removed" => line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal),
                _ => false
            };

        /// <summary>
        /// Validates claim identity and assessment binding before diff validation.
        /// </summary>
        private static string ValidatePatternReviewClaimEnvelope(
            TransformPatternReviewClaim claim,
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            IReadOnlySet<string> requestRequirements,
            IReadOnlyDictionary<string, TransformEvidenceRequirement> requirementMap)
        {
            if (claim is null) {
                return "missing-claim";
            }
            if (!string.Equals(claim.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)) {
                return "request-mismatch";
            }
            if (!string.Equals(claim.EvidenceAssessmentId, assessment.EvidenceAssessmentId, StringComparison.OrdinalIgnoreCase)) {
                return "assessment-mismatch";
            }
            if (!string.Equals(claim.InputHash, assessment.InputHash, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(claim.InputHash, request.InputHash, StringComparison.OrdinalIgnoreCase)) {
                return "input-hash-mismatch";
            }
            if (claim.Status is not (TransformReviewClaimStatuses.Satisfied or TransformReviewClaimStatuses.Violated or TransformReviewClaimStatuses.Unverified)) {
                return "invalid-status";
            }
            var requirementIds = (claim.RequirementIds ?? []);
            if (requirementIds.Count == 0) {
                return "missing-requirement";
            }
            foreach (var requirementId in requirementIds) {
                if (string.IsNullOrWhiteSpace(requirementId) || !requestRequirements.Contains(requirementId)) {
                    return "requirement-not-in-request";
                }
                if (!requirementMap.ContainsKey(requirementId)) {
                    return "unknown-requirement";
                }
            }
            return null;
        }

        /// <summary>
        /// Emits a durable event for a mechanically rejected review claim.
        /// </summary>
        private static void EmitPatternReviewClaimRejected(
            TransformEventSink eventSink,
            TransformTarget target,
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            TransformPatternReviewClaim claim,
            string queueItemId,
            int? queueAttempt,
            int? pass)
        {
            eventSink?.Emit(
                TransformEventKinds.Review.Claim.Rejected,
                new TransformEventEmitOptions {
                    IterationId = target?.Root?.QueueState?.IterationId,
                    TargetId = target?.Id ?? assessment.TargetId,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass ?? assessment.Pass,
                    Severity = "warning",
                    Status = TransformReviewClaimValidationStatuses.Rejected,
                    Summary = "Rejected invalid pattern review claim.",
                    Reason = claim.RejectionReason,
                    Attributes = new {
                        reviewType = "pattern",
                        assessment.EvidenceAssessmentId,
                        request.RequestId,
                        claim.ClaimId,
                        claim.RequirementId,
                        claim.RejectionReason
                    }
                });
        }

        /// <summary>
        /// Emits a durable event for conflicting accepted review evidence.
        /// </summary>
        private static void EmitPatternReviewContradiction(
            TransformEventSink eventSink,
            TransformTarget target,
            TransformEvidenceAssessment assessment,
            TransformPatternReviewRequest request,
            TransformEvidenceRequirement requirement,
            TransformPatternReviewClaim claim,
            string queueItemId,
            int? queueAttempt,
            int? pass)
        {
            eventSink?.Emit(
                TransformEventKinds.Review.Claim.Contradicted,
                new TransformEventEmitOptions {
                    IterationId = target?.Root?.QueueState?.IterationId,
                    TargetId = target?.Id ?? assessment.TargetId,
                    QueueItemId = queueItemId,
                    QueueAttempt = queueAttempt,
                    Pass = pass ?? assessment.Pass,
                    Severity = "warning",
                    Status = "contradicted",
                    Summary = $"Pattern-review claim `{claim.ClaimId}` contradicted existing evidence.",
                    Attributes = new {
                        reviewType = "pattern",
                        assessment.EvidenceAssessmentId,
                        request.RequestId,
                        claim.ClaimId,
                        claim.RequirementId,
                        existingStatus = requirement.Status,
                        claimStatus = claim.Status
                    }
                });
        }
    }

    /// <summary>
    /// Provides read-only agent tools for transform review.
    /// </summary>
    internal static class TransformReviewTools
    {
        /// <summary>
        /// The name of the tool for reporting pattern-review evidence.
        /// </summary>
        internal const string ReportPatternReviewEvidenceToolName = "compose-report-pattern-review-evidence";
        /// <summary>
        /// The name of the tool for reporting issue-review evidence.
        /// </summary>
        internal const string ReportIssueReviewEvidenceToolName = "compose-report-issue-review-evidence";
        /// <summary>
        /// The name of the tool for listing changed files available to issue review.
        /// </summary>
        internal const string ListIssueReviewChangedFilesToolName = "compose-list-issue-review-changed-files";
        /// <summary>
        /// The name of the tool for fetching one canonical anchored diff during issue review.
        /// </summary>
        internal const string GetIssueReviewAnchoredDiffToolName = "compose-get-issue-review-anchored-diff";

        /// <summary>
        /// Description for the pattern-review evidence report tool.
        /// </summary>
        private const string ReportPatternReviewEvidenceDescription =
            "Report one or more semantic pattern-review claims. A claim may cover multiple requirements " +
            "when the cited evidence applies to each requirement, and should include semantic observations for concrete locations.";
        /// <summary>
        /// Description for the issue-review evidence report tool.
        /// </summary>
        private const string ReportIssueReviewEvidenceDescription =
            "Report structured semantic issue-review evidence for issue rows in the current review request. " +
            "Prefer provided groundingCandidate ids in row groundingRefs; provide raw groundingLocations only when no candidate fits. " +
            "May be called more than once; the host tracks remaining rows and per-row citation repair.";
        /// <summary>
        /// Description for the issue-review changed-file listing tool.
        /// </summary>
        private const string ListIssueReviewChangedFilesDescription =
            "List a bounded page of changed files for the active issue-review request. Use only when the embedded review package is insufficient.";
        /// <summary>
        /// Description for the issue-review anchored diff fetch tool.
        /// </summary>
        private const string GetIssueReviewAnchoredDiffDescription =
            "Fetch a bounded page of the host-generated anchored diff projection for one changed file. Use only when the review package omits the needed diff or leaves a specific row/group ambiguous.";

        /// <summary>
        /// Returns a tool for reporting structured pattern-review evidence.
        /// </summary>
        internal static AIFunction GetReportPatternReviewEvidenceTool(
            TransformPatternReviewRequest request,
            TransformEvidenceAssessment assessment,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            Action<IReadOnlyList<TransformPatternReviewClaim>> onClaims)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            ArgumentNullException.ThrowIfNull(assessment, nameof(assessment));
            ArgumentNullException.ThrowIfNull(onClaims, nameof(onClaims));
            const int maxRepairFailures = 2;
            var requirementIds = new HashSet<string>(request.RequirementIds ?? [], StringComparer.OrdinalIgnoreCase);
            var repairFailures = 0;
            var claimSequence = 0;
            var existingClaimIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var claim in assessment.ReviewClaims ?? []) {
                if (!string.IsNullOrWhiteSpace(claim?.ClaimId)) existingClaimIds.Add(claim.ClaimId);
            }
            var reportedRequirements = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return CopilotTools.CreateNonDeferred((
                [Description("The pattern-review request id being answered.")] string requestId,
                [Description("The evidence assessment id this report is bound to.")] string evidenceAssessmentId,
                [Description("The assessment input hash this report is bound to.")] string inputHash,
                [Description("One or more review claims. A claim may cover multiple requirementIds and may cite multiple evidenceSpans.")] PatternReviewEvidenceToolClaim[] claims) => {
                    if (!string.Equals(requestId, request.RequestId, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: requestId does not match the active pattern-review request.";
                    }
                    if (!string.Equals(evidenceAssessmentId, request.EvidenceAssessmentId, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: evidenceAssessmentId does not match the active pattern-review request.";
                    }
                    if (!string.Equals(inputHash, request.InputHash, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: inputHash does not match the active pattern-review request.";
                    }
                    if (claims is null || claims.Length == 0) {
                        return "Error: at least one claim is required.";
                    }
                    var seenThisCall = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var normalizedClaims = new List<TransformPatternReviewClaim>();
                    for (var index = 0; index < claims.Length; index++) {
                        var claim = claims[index];
                        if (claim is null) {
                            return $"Error: claim {index + 1} is empty.";
                        }
                        var claimRequirements = (claim.RequirementIds ?? [])
                            .Concat(string.IsNullOrWhiteSpace(claim.RequirementId) ? Array.Empty<string>() : [claim.RequirementId])
                            .Select(requirementId => requirementId?.Trim())
                            .Where(requirementId => !string.IsNullOrWhiteSpace(requirementId))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(requirementId => requirementId, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (claimRequirements.Count == 0) {
                            return $"Error: claim {index + 1} must include at least one requirementId.";
                        }
                        foreach (var requirementId in claimRequirements) {
                            if (!requirementIds.Contains(requirementId)) {
                                return $"Error: claim {index + 1} has an unknown requirementId.";
                            }
                            if (!seenThisCall.Add(requirementId)) {
                                return $"Error: requirement `{requirementId}` was reported more than once in this tool call.";
                            }
                        }
                        var status = NormalizePatternReviewStatus(claim.Status);
                        if (status is null) {
                            return $"Error: claim {index + 1} has an invalid status.";
                        }
                        var hasGrounding = (claim.EvidenceSpans?.Length ?? 0) > 0
                            || (claim.Observations?.Length ?? 0) > 0
                            || claim.ReviewedScope?.Complete == true;
                        if (status is not TransformReviewClaimStatuses.Unverified
                            && (!hasGrounding || string.IsNullOrWhiteSpace(claim.Rationale))) {
                            return $"Error: claim {index + 1} must include evidenceSpans, observations, or complete reviewedScope and rationale for satisfied/violated.";
                        }
                        var evidenceSpans = NormalizePatternReviewEvidenceSpans(claim.EvidenceSpans);
                        var observations = NormalizePatternReviewObservations(claim.Observations, claimRequirements, status, claim.Rationale);
                        evidenceSpans = MergePatternReviewEvidenceSpans(evidenceSpans, observations);
                        var primarySpan = evidenceSpans.Count > 0 ? evidenceSpans[0] : null;
                        string claimId;
                        do {
                            claimId = $"{request.RequestId}_claim_{Interlocked.Increment(ref claimSequence)}";
                        } while (existingClaimIds.Contains(claimId));
                        normalizedClaims.Add(new TransformPatternReviewClaim {
                            ClaimId = claimId,
                            RequestId = request.RequestId,
                            EvidenceAssessmentId = request.EvidenceAssessmentId,
                            InputHash = request.InputHash,
                            RequirementId = claimRequirements[0],
                            RequirementIds = claimRequirements,
                            Status = status,
                            EvidenceSpans = evidenceSpans,
                            Observations = observations,
                            ReviewedScope = NormalizePatternReviewScope(claim.ReviewedScope),
                            FilePath = primarySpan?.FilePath,
                            LineNumber = primarySpan?.LineNumber,
                            DiffSide = primarySpan?.DiffSide,
                            Quote = primarySpan?.Quote,
                            DiffDigest = primarySpan?.DiffDigest,
                            Rationale = claim.Rationale?.Trim(),
                            Confidence = claim.Confidence?.Trim()
                        });
                    }
                    var validatedClaims = TransformEvidenceAssessmentEngine.ValidateReviewClaims(
                        assessment,
                        request,
                        normalizedClaims,
                        currentDiffs);
                    var rejectedClaims = validatedClaims
                        .Where(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal))
                        .ToList();
                    if (rejectedClaims.Count > 0) {
                        var retryable = rejectedClaims
                            .Where(claim => TransformEvidenceAssessmentEngine.IsRetryablePatternReviewRejection(claim.RejectionReason))
                            .ToList();
                        if (retryable.Count == rejectedClaims.Count && repairFailures < maxRepairFailures) {
                            repairFailures++;
                            return BuildPatternReviewRepairError(retryable, repairFailures, maxRepairFailures);
                        }
                        validatedClaims = TransformEvidenceAssessmentEngine.LeaveRetryableReviewFailuresUnverified(validatedClaims);
                    }
                    foreach (var accepted in validatedClaims.Where(claim => !string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal))) {
                        foreach (var requirementId in accepted.RequirementIds ?? []) {
                            reportedRequirements.Add(requirementId);
                        }
                    }
                    var missing = requirementIds
                        .Where(requirementId => !reportedRequirements.Contains(requirementId))
                        .OrderBy(requirementId => requirementId, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    onClaims(validatedClaims);
                    var unverifiedCount = validatedClaims.Count(claim => string.Equals(claim.Status, TransformReviewClaimStatuses.Unverified, StringComparison.Ordinal));
                    var suffix = missing.Count == 0
                        ? $"all {requirementIds.Count} requirement(s) have submitted claims"
                        : $"remaining requirement(s): {string.Join(", ", missing)}";
                    return unverifiedCount == 0
                        ? $"Recorded {validatedClaims.Count} pattern-review claim(s); {suffix}."
                        : $"Recorded {validatedClaims.Count} pattern-review claim(s); {unverifiedCount} claim(s) remain unverified after citation repair; {suffix}.";
                },
                ReportPatternReviewEvidenceToolName,
                ReportPatternReviewEvidenceDescription);
        }

        /// <summary>
        /// Builds corrective feedback for retryable pattern-review citation failures.
        /// </summary>
        private static string BuildPatternReviewRepairError(
            IReadOnlyList<TransformPatternReviewClaim> rejectedClaims,
            int repairFailures,
            int maxRepairFailures)
        {
            var details = rejectedClaims
                .Select(claim => $"`{string.Join(",", claim.RequirementIds ?? [])}`: {claim.RejectionReason}")
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
            return "Error: evidenceSpan or observation citation repair is required "
                + $"(attempt {repairFailures.ToString(CultureInfo.InvariantCulture)}/{maxRepairFailures.ToString(CultureInfo.InvariantCulture)}). "
                + "Each evidenceSpan and observation evidenceSpan must cite a canonical diffId and one or more changed-line anchors shown in that diff projection. "
                + "Use several anchors for sparse or mixed-side evidence; do not cite file paths, context artifact paths, hashes, sides, or copied quotes. "
                + $"Rejected claim(s): {string.Join("; ", details)}.";
        }

        /// <summary>
        /// Normalizes diff-projection pattern-review evidence spans.
        /// </summary>
        private static IReadOnlyList<TransformPatternReviewEvidenceSpan> NormalizePatternReviewEvidenceSpans(
            PatternReviewEvidenceToolSpan[] spans) =>
            [.. (spans ?? [])
                .Where(span => span is not null)
                .Select(NormalizePatternReviewEvidenceSpan)];

        /// <summary>
        /// Normalizes semantic pattern-review observations.
        /// </summary>
        private static IReadOnlyList<TransformPatternReviewObservation> NormalizePatternReviewObservations(
            PatternReviewEvidenceToolObservation[] observations,
            IReadOnlyList<string> claimRequirements,
            string status,
            string rationale) =>
            [.. (observations ?? [])
                .Where(observation => observation is not null)
                .Select((observation, index) => new TransformPatternReviewObservation {
                    ObservationId = $"obs_{(index + 1).ToString(CultureInfo.InvariantCulture)}",
                    RequirementId = NormalizePatternReviewObservationRequirement(observation.RequirementId, claimRequirements),
                    Basis = observation.Basis?.Trim(),
                    Status = status,
                    EvidenceSpan = NormalizePatternReviewEvidenceSpan(observation.EvidenceSpan),
                    Rationale = observation.Rationale.TrimToNull() ?? rationale.TrimToNull()
                })];

        /// <summary>
        /// Normalizes reviewed scope from the tool payload.
        /// </summary>
        private static TransformPatternReviewScope NormalizePatternReviewScope(PatternReviewEvidenceToolScope scope)
        {
            if (scope is null) {
                return null;
            }
            return new TransformPatternReviewScope {
                Complete = scope.Complete,
                Files = NormalizePatternReviewScopeValues(scope.Files),
                Globs = NormalizePatternReviewScopeValues(scope.Globs),
                Symbols = NormalizePatternReviewScopeValues(scope.Symbols),
                Searches = NormalizePatternReviewScopeValues(scope.Searches),
                Rationale = scope.Rationale.TrimToNull()
            };
        }

        /// <summary>
        /// Normalizes reviewed-scope values from the tool payload.
        /// </summary>
        private static IReadOnlyList<string> NormalizePatternReviewScopeValues(string[] values) =>
            StringUtils.NormalizeDistinctValues(values);

        /// <summary>
        /// Resolves an observation requirement id, defaulting only for single-requirement claims.
        /// </summary>
        private static string NormalizePatternReviewObservationRequirement(
            string requirementId,
            IReadOnlyList<string> claimRequirements)
        {
            var normalized = requirementId.TrimToNull();
            if (normalized is not null) {
                return normalized;
            }
            return claimRequirements?.Count == 1 ? claimRequirements[0] : null;
        }

        /// <summary>
        /// Normalizes one diff-projection span.
        /// </summary>
        private static TransformPatternReviewEvidenceSpan NormalizePatternReviewEvidenceSpan(PatternReviewEvidenceToolSpan span)
        {
            if (span is null) {
                return null;
            }
            return new TransformPatternReviewEvidenceSpan {
                DiffId = span.DiffId?.Trim(),
                Anchors = [.. (span.Anchors ?? [])
                    .Select(anchor => anchor?.Trim())
                    .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                    .Distinct(StringComparer.OrdinalIgnoreCase)]
            };
        }

        /// <summary>
        /// Merges claim citations with observation citations for shared validation.
        /// </summary>
        private static IReadOnlyList<TransformPatternReviewEvidenceSpan> MergePatternReviewEvidenceSpans(
            IReadOnlyList<TransformPatternReviewEvidenceSpan> evidenceSpans,
            IReadOnlyList<TransformPatternReviewObservation> observations)
        {
            var merged = new List<TransformPatternReviewEvidenceSpan>();
            foreach (var span in evidenceSpans ?? []) {
                AddDistinctPatternReviewEvidenceSpan(merged, span);
            }
            foreach (var observation in observations ?? []) {
                AddDistinctPatternReviewEvidenceSpan(merged, observation.EvidenceSpan);
            }
            return merged;
        }

        /// <summary>
        /// Adds one citation span if it is not already present.
        /// </summary>
        private static void AddDistinctPatternReviewEvidenceSpan(
            List<TransformPatternReviewEvidenceSpan> spans,
            TransformPatternReviewEvidenceSpan span)
        {
            if (span is null) {
                return;
            }
            var key = CreatePatternReviewEvidenceSpanKey(span);
            if (!spans.Any(existing => string.Equals(CreatePatternReviewEvidenceSpanKey(existing), key, StringComparison.OrdinalIgnoreCase))) {
                spans.Add(span);
            }
        }

        /// <summary>
        /// Creates a stable comparison key for a citation span.
        /// </summary>
        private static string CreatePatternReviewEvidenceSpanKey(TransformPatternReviewEvidenceSpan span) =>
            string.Join('\u001f', span?.DiffId ?? string.Empty, string.Join(",", span?.Anchors ?? []));

        /// <summary>
        /// Returns a bounded changed-file manifest tool for issue review.
        /// </summary>
        internal static AIFunction GetListIssueReviewChangedFilesTool(
            TransformIssueReviewRequest request,
            TransformIssueEvidenceCapture issueEvidence,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string workspaceDirectory = null,
            string projectPath = null)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            const int defaultPageSize = 50;
            const int maxPageSize = 100;
            var pathContext = new TransformIssueReviewPathContext(workspaceDirectory, projectPath);
            var rowMap = (issueEvidence?.Rows ?? [])
                .ToDictionary(row => row.Ordinal);
            return CopilotTools.CreateNonDeferred((
                [Description("Optional issue row ordinals to prioritize/filter changed files by diagnostic path.")] int[] rowOrdinals = null,
                [Description("Optional changed-file path prefix filter.")] string pathPrefix = null,
                [Description("Optional case-insensitive substring search over changed file paths.")] string search = null,
                [Description("Maximum number of changed files to return.")] int pageSize = defaultPageSize,
                [Description("Opaque page token returned by a previous call.")] string pageToken = null) => {
                    var start = ParsePageToken(pageToken);
                    var take = Math.Clamp(pageSize <= 0 ? defaultPageSize : pageSize, 1, maxPageSize);
                    var requestedRows = (rowOrdinals ?? [])
                        .Where(rowOrdinal => (request.RowOrdinals ?? []).Contains(rowOrdinal))
                        .Distinct()
                        .ToList();
                    var rowPaths = requestedRows
                        .SelectMany(rowOrdinal => rowMap.TryGetValue(rowOrdinal, out var row)
                            ? pathContext.GetAliases(row.FilePath)
                            : [])
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var diffs = (currentDiffs ?? [])
                        .Where(diff => diff is not null)
                        .Where(diff => rowPaths.Count == 0 || TransformIssueReviewPackageBuilder.IsPacketRowDiff(diff, rowPaths, pathContext))
                        .Where(diff => string.IsNullOrWhiteSpace(pathPrefix)
                            || (diff.FilePath ?? string.Empty).StartsWith(pathPrefix.Trim(), StringComparison.OrdinalIgnoreCase))
                        .Where(diff => string.IsNullOrWhiteSpace(search)
                            || (diff.FilePath ?? string.Empty).Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
                            || (diff.OldPath ?? string.Empty).Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
                        .OrderBy(diff => diff.FilePath, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var page = diffs.Skip(start).Take(take).ToList();
                    var next = start + page.Count < diffs.Count
                        ? (start + page.Count).ToString(CultureInfo.InvariantCulture)
                        : null;
                    var builder = new StringBuilder();
                    builder.AppendLine($"Issue-review changed files for request `{request.RequestId}`.");
                    builder.AppendLine($"TotalMatches: {diffs.Count.ToString(CultureInfo.InvariantCulture)}");
                    builder.AppendLine($"Returned: {page.Count.ToString(CultureInfo.InvariantCulture)}");
                    builder.AppendLine($"NextPageToken: {next ?? "none"}");
                    foreach (var diff in page) {
                        builder.AppendLine($"- diffId: {TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff) ?? "none"}");
                        builder.AppendLine($"  filePath: {diff.FilePath ?? "none"}");
                        builder.AppendLine($"  oldPath: {diff.OldPath ?? "none"}");
                        builder.AppendLine($"  changeType: {diff.ChangeType}");
                        builder.AppendLine($"  lines: +{diff.AddedLineCount.ToString(CultureInfo.InvariantCulture)}/-{diff.DeletedLineCount.ToString(CultureInfo.InvariantCulture)}");
                        builder.AppendLine($"  diffDigest: {diff.DiffDigest ?? "none"}");
                        builder.AppendLine($"  hasAnchoredDiff: {!string.IsNullOrWhiteSpace(diff.RawPatch)}");
                    }
                    return builder.ToString().TrimEnd();
                },
                ListIssueReviewChangedFilesToolName,
                ListIssueReviewChangedFilesDescription);
        }

        /// <summary>
        /// Returns a bounded canonical anchored-diff fetch tool for issue review.
        /// </summary>
        internal static AIFunction GetIssueReviewAnchoredDiffTool(
            TransformIssueReviewRequest request,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            Action<TransformIssueReviewAnchoredDiffFetch> onFetch = null)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            const int defaultPageSize = 160;
            const int maxPageSize = 240;
            var diffMap = TransformEvidenceAssessmentEngine.CreateReviewDiffMap(currentDiffs);
            return CopilotTools.CreateNonDeferred((
                [Description("Canonical diff id from compose-list-issue-review-changed-files.")] string diffId = null,
                [Description("Optional changed-file path if diffId is not known. Must uniquely identify one changed file.")] string filePath = null,
                [Description("Maximum number of projection lines to return.")] int pageSize = defaultPageSize,
                [Description("Opaque page token returned by a previous call.")] string pageToken = null) => {
                    var diff = ResolveIssueReviewDiff(diffMap, currentDiffs, diffId, filePath, out var error);
                    if (diff is null) {
                        return error;
                    }
                    var projection = TransformEvidenceAssessmentEngine.FormatPatternReviewDiffProjection(diff);
                    if (string.IsNullOrWhiteSpace(projection)) {
                        return $"Error: changed file `{diff.FilePath}` has no anchored diff projection.";
                    }
                    var lines = projection.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                    var start = ParsePageToken(pageToken);
                    var take = Math.Clamp(pageSize <= 0 ? defaultPageSize : pageSize, 1, maxPageSize);
                    var page = lines.Skip(start).Take(take).ToList();
                    var next = start + page.Count < lines.Length
                        ? (start + page.Count).ToString(CultureInfo.InvariantCulture)
                        : null;
                    var builder = new StringBuilder();
                    builder.AppendLine($"diffId: {TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff)}");
                    builder.AppendLine($"snapshotId: {request.SnapshotId ?? "none"}");
                    builder.AppendLine($"projectionHash: {HashUtils.GetHash(projection)}");
                    builder.AppendLine($"filePath: {diff.FilePath}");
                    builder.AppendLine($"changeType: {diff.ChangeType}");
                    builder.AppendLine($"diffDigest: {diff.DiffDigest ?? "none"}");
                    builder.AppendLine($"lineStart: {start.ToString(CultureInfo.InvariantCulture)}");
                    builder.AppendLine($"lineCount: {page.Count.ToString(CultureInfo.InvariantCulture)}");
                    builder.AppendLine($"nextPageToken: {next ?? "none"}");
                    builder.AppendLine("anchoredDiff:");
                    foreach (var line in page) {
                        builder.AppendLine(line);
                    }
                    var result = builder.ToString().TrimEnd();
                    onFetch?.Invoke(new TransformIssueReviewAnchoredDiffFetch(
                        TransformEvidenceAssessmentEngine.CreateReviewDiffId(diff),
                        diff.FilePath,
                        "additional-context",
                        result.Length));
                    return result;
                },
                GetIssueReviewAnchoredDiffToolName,
                GetIssueReviewAnchoredDiffDescription);
        }

        /// <summary>
        /// Returns a tool for reporting structured issue-review evidence.
        /// </summary>
        internal static AIFunction GetReportIssueReviewEvidenceTool(
            TransformIssueReviewRequest request,
            TransformIssueEvidenceCapture issueEvidence,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            Action<IReadOnlyList<TransformIssueReviewClaim>> onClaims,
            Action<IReadOnlyList<TransformIssueReviewClaim>> onRejectedClaims = null)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            ArgumentNullException.ThrowIfNull(issueEvidence, nameof(issueEvidence));
            ArgumentNullException.ThrowIfNull(onClaims, nameof(onClaims));
            const int maxRepairFailuresPerRow = 2;
            var rowOrdinals = new HashSet<int>(request.RowOrdinals ?? []);
            var groundingCandidates = (request.GroundingCandidates ?? [])
                .Where(candidate => !string.IsNullOrWhiteSpace(candidate?.GroundingCandidateId) && candidate.Location is not null)
                .ToDictionary(candidate => candidate.GroundingCandidateId, StringComparer.OrdinalIgnoreCase);
            var reportedRows = new HashSet<int>();
            var repairFailuresByRow = new Dictionary<int, int>();
            var claimSequence = 0;
            return CopilotTools.CreateNonDeferred((
                [Description("The issue-review request id being answered.")] string requestId,
                [Description("The issue evidence capture id this report is bound to.")] string captureId,
                [Description("The issue-review input hash this report is bound to.")] string inputHash,
                [Description("One or more review claims. Each claim must define groundingLocations and rowGroundings so each row binds to exact grounding location ids.")] IssueReviewEvidenceToolClaim[] claims) => {
                    if (!string.Equals(requestId, request.RequestId, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: requestId does not match the active issue-review request.";
                    }
                    if (!string.Equals(captureId, request.CaptureId, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: captureId does not match the active issue-review request.";
                    }
                    if (!string.Equals(inputHash, request.InputHash, StringComparison.OrdinalIgnoreCase)) {
                        return "Error: inputHash does not match the active issue-review request.";
                    }
                    if (claims is null || claims.Length == 0) {
                        return "Error: at least one claim is required.";
                    }
                    var seenThisCall = new HashSet<int>();
                    var normalizedClaims = new List<TransformIssueReviewClaim>();
                    for (var index = 0; index < claims.Length; index++) {
                        var claim = claims[index];
                        if (claim is null) {
                            return $"Error: claim {index + 1} is empty.";
                        }
                        var claimRows = GetIssueReviewToolClaimRows(claim)
                            .Distinct()
                            .OrderBy(rowOrdinal => rowOrdinal)
                            .ToList();
                        if (claimRows.Count == 0) {
                            return $"Error: claim {index + 1} must include at least one rowGrounding.";
                        }
                        foreach (var rowOrdinal in claimRows) {
                            if (!rowOrdinals.Contains(rowOrdinal)) {
                                return $"Error: claim {index + 1} has a rowGrounding for an unknown row ordinal.";
                            }
                            if (!seenThisCall.Add(rowOrdinal)) {
                                return $"Error: issue row `{rowOrdinal}` was reported more than once in this tool call.";
                            }
                            if (reportedRows.Contains(rowOrdinal)) {
                                return $"Error: issue row `{rowOrdinal}` was already reported earlier in this review session.";
                            }
                        }
                        var verdict = TransformReviewVerdicts.Normalize(claim.Verdict)
                            ?? TransformReviewVerdicts.Normalize(claim.RowGroundings?.FirstOrDefault()?.Verdict);
                        if (verdict is null) {
                            return $"Error: claim {index + 1} has an invalid verdict.";
                        }
                        var rowGroundings = NormalizeIssueReviewToolRowGroundings(claim, verdict);
                        var groundingLocations = NormalizeIssueReviewGroundingLocations(claim.GroundingLocations, rowGroundings, groundingCandidates);
                        if (verdict is not TransformReviewVerdicts.Unknown
                            && (groundingLocations.Count == 0
                                || (string.IsNullOrWhiteSpace(claim.Explanation) && rowGroundings.All(rowGrounding => string.IsNullOrWhiteSpace(rowGrounding.Explanation))))) {
                            return $"Error: claim {index + 1} must include groundingLocations, rowGroundings, and explanation for pass/fail.";
                        }
                        claimSequence++;
                        normalizedClaims.Add(new TransformIssueReviewClaim {
                            ClaimId = $"{request.RequestId}_claim_{claimSequence}",
                            RequestId = request.RequestId,
                            CaptureId = request.CaptureId,
                            InputHash = request.InputHash,
                            RowOrdinals = claimRows,
                            Verdict = verdict,
                            GroundingLocations = groundingLocations,
                            RowGroundings = rowGroundings,
                            Explanation = claim.Explanation?.Trim()
                        });
                    }
                    var validatedClaims = TransformIssueEvidence.ValidateReviewClaims(
                        issueEvidence,
                        request,
                        normalizedClaims,
                        currentDiffs);
                    var acceptedClaims = validatedClaims
                        .Where(claim => !string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal))
                        .ToList();
                    var rejectedClaims = validatedClaims
                        .Where(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal))
                        .ToList();
                    if (rejectedClaims.Count > 0) {
                        onRejectedClaims?.Invoke(rejectedClaims);
                    }
                    var recordedClaimCount = acceptedClaims.Count;
                    if (acceptedClaims.Count > 0) {
                        onClaims(acceptedClaims);
                        foreach (var rowOrdinal in acceptedClaims.SelectMany(claim => claim.RowOrdinals ?? [])) {
                            reportedRows.Add(rowOrdinal);
                        }
                    }
                    if (rejectedClaims.Count > 0) {
                        var retryable = rejectedClaims
                            .Where(claim => TransformIssueEvidence.IsRetryableIssueReviewRejection(claim.RejectionReason))
                            .ToList();
                        if (retryable.Count != rejectedClaims.Count) {
                            return BuildIssueReviewRepairError(rejectedClaims, currentDiffs, repairFailuresByRow, maxRepairFailuresPerRow);
                        }
                        var exhaustedRows = new HashSet<int>();
                        foreach (var claim in retryable) {
                            foreach (var rowOrdinal in claim.RowOrdinals ?? []) {
                                repairFailuresByRow.TryGetValue(rowOrdinal, out var failures);
                                repairFailuresByRow[rowOrdinal] = failures + 1;
                                if (repairFailuresByRow[rowOrdinal] >= maxRepairFailuresPerRow) {
                                    exhaustedRows.Add(rowOrdinal);
                                }
                            }
                        }
                        var exhaustedClaims = new List<TransformIssueReviewClaim>();
                        var repairClaims = new List<TransformIssueReviewClaim>();
                        foreach (var claim in retryable) {
                            var exhaustedClaimRows = (claim.RowOrdinals ?? [])
                                .Where(exhaustedRows.Contains)
                                .ToList();
                            var repairClaimRows = (claim.RowOrdinals ?? [])
                                .Where(rowOrdinal => !exhaustedRows.Contains(rowOrdinal))
                                .ToList();
                            if (exhaustedClaimRows.Count > 0) {
                                exhaustedClaims.Add(claim with {
                                    RowOrdinals = exhaustedClaimRows
                                });
                            }
                            if (repairClaimRows.Count > 0) {
                                repairClaims.Add(claim with {
                                    RowOrdinals = repairClaimRows
                                });
                            }
                        }
                        if (exhaustedClaims.Count > 0) {
                            var unverifiedClaims = TransformIssueEvidence.LeaveRetryableReviewFailuresUnverified(exhaustedClaims);
                            onClaims(unverifiedClaims);
                            recordedClaimCount += unverifiedClaims.Count;
                            foreach (var rowOrdinal in unverifiedClaims.SelectMany(claim => claim.RowOrdinals ?? [])) {
                                reportedRows.Add(rowOrdinal);
                            }
                        }
                        if (repairClaims.Count > 0) {
                            return BuildIssueReviewRepairError(repairClaims, currentDiffs, repairFailuresByRow, maxRepairFailuresPerRow);
                        }
                    }
                    var remaining = rowOrdinals
                        .Where(rowOrdinal => !reportedRows.Contains(rowOrdinal))
                        .OrderBy(rowOrdinal => rowOrdinal)
                        .ToList();
                    return remaining.Count == 0
                        ? $"Recorded {recordedClaimCount} issue-review claim(s); all {rowOrdinals.Count} row(s) have submitted claims."
                        : $"Recorded {recordedClaimCount} issue-review claim(s); remaining row(s): {string.Join(", ", remaining)}.";
                },
                ReportIssueReviewEvidenceToolName,
                ReportIssueReviewEvidenceDescription);
        }

        /// <summary>
        /// Builds corrective feedback for issue-review citation failures.
        /// </summary>
        private static string BuildIssueReviewRepairError(
            IReadOnlyList<TransformIssueReviewClaim> rejectedClaims,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            IReadOnlyDictionary<int, int> repairFailuresByRow,
            int maxRepairFailuresPerRow)
        {
            var details = rejectedClaims
                .Select(claim => $"row(s) `{string.Join(",", claim.RowOrdinals ?? [])}`: {claim.RejectionReason}")
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
            var diffIds = (currentDiffs ?? [])
                .Select(TransformEvidenceAssessmentEngine.CreateReviewDiffId)
                .Where(diffId => !string.IsNullOrWhiteSpace(diffId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(diffId => diffId, StringComparer.OrdinalIgnoreCase);
            var attempts = rejectedClaims
                .SelectMany(claim => claim.RowOrdinals ?? [])
                .Distinct()
                .OrderBy(row => row)
                .Select(row => {
                    repairFailuresByRow.TryGetValue(row, out var failures);
                    return $"{row}:{failures.ToString(CultureInfo.InvariantCulture)}/{maxRepairFailuresPerRow.ToString(CultureInfo.InvariantCulture)}";
                });
            return "Error: issue-review citation repair is required. "
                + "Each evidenceLocation must cite a canonical diffId and one or more changed-line anchors shown in that diff projection. "
                + "Do not cite file paths, context artifact paths, hashes, sides, roles, or copied quote text. "
                + "Use embedded review-package anchors first; use compose-get-issue-review-anchored-diff only when the package omits the needed diff or leaves a specific row/group ambiguous. "
                + $"Valid diffId(s) in this request: {string.Join(", ", diffIds.Take(20))}{(diffIds.Count() > 20 ? ", ..." : string.Empty)}. "
                + $"Repair attempts by row: {string.Join(", ", attempts)}. "
                + $"Rejected claim(s): {string.Join("; ", details)}.";
        }

        /// <summary>
        /// Parses a tool paging token into a zero-based offset.
        /// </summary>
        private static int ParsePageToken(string pageToken) =>
            int.TryParse(pageToken, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset > 0
                ? offset
                : 0;

        /// <summary>
        /// Resolves a requested issue-review diff by id or unique file path.
        /// </summary>
        private static TransformCurrentFileDiff ResolveIssueReviewDiff(
            IReadOnlyDictionary<string, TransformCurrentFileDiff> diffMap,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            string diffId,
            string filePath,
            out string error)
        {
            error = null;
            if (TransformEvidenceAssessmentEngine.TryGetReviewDiff(diffMap, diffId, out var diff)) {
                return diff;
            }
            filePath = filePath?.Trim();
            if (string.IsNullOrWhiteSpace(filePath)) {
                error = "Error: provide diffId or filePath.";
                return null;
            }
            var matches = (currentDiffs ?? [])
                .Where(candidate => string.Equals(candidate.FilePath, filePath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.OldPath, filePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 1) {
                return matches[0];
            }
            error = matches.Count == 0
                ? $"Error: no changed file matched `{filePath}`."
                : $"Error: changed file path `{filePath}` matched multiple diffs; use diffId.";
            return null;
        }

        /// <summary>
        /// Normalizes issue-review grounding locations from tool payloads.
        /// </summary>
        private static IReadOnlyList<TransformIssueGroundingLocation> NormalizeIssueReviewGroundingLocations(
            IssueReviewEvidenceToolLocation[] locations,
            IReadOnlyList<TransformIssueReviewRowGrounding> rowGroundings,
            IReadOnlyDictionary<string, TransformIssueGroundingCandidate> groundingCandidates)
        {
            var normalized = (locations ?? [])
                .Where(location => location is not null)
                .Select(location => new TransformIssueGroundingLocation {
                    GroundingLocationId = location.GroundingLocationId?.TrimToNull(),
                    DiffId = location.DiffId?.Trim(),
                    Anchors = [.. (location.Anchors ?? [])
                        .Select(anchor => anchor?.Trim())
                        .Where(anchor => !string.IsNullOrWhiteSpace(anchor))
                        .Distinct(StringComparer.OrdinalIgnoreCase)]
                })
                .Where(location => !string.IsNullOrWhiteSpace(location.GroundingLocationId))
                .ToDictionary(location => location.GroundingLocationId, StringComparer.OrdinalIgnoreCase);
            foreach (var groundingRef in (rowGroundings ?? [])
                .SelectMany(rowGrounding => rowGrounding.GroundingLocationIds ?? [])
                .Select(groundingRef => groundingRef.TrimToNull())
                .Where(groundingRef => groundingRef is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)) {
                if (normalized.ContainsKey(groundingRef) || groundingCandidates is null || !groundingCandidates.TryGetValue(groundingRef, out var candidate)) {
                    continue;
                }
                normalized[groundingRef] = candidate.Location with {
                    GroundingLocationId = groundingRef
                };
            }
            return [.. normalized.Values.OrderBy(location => location.GroundingLocationId, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Gets the row ordinals covered by one issue-review tool claim.
        /// </summary>
        private static IReadOnlyList<int> GetIssueReviewToolClaimRows(IssueReviewEvidenceToolClaim claim)
        {
            var rowGroundingRows = (claim.RowGroundings ?? [])
                .Where(rowGrounding => rowGrounding is not null)
                .Select(rowGrounding => rowGrounding.RowOrdinal)
                .Where(rowOrdinal => rowOrdinal >= 0);
            return [.. rowGroundingRows.Distinct().OrderBy(rowOrdinal => rowOrdinal)];
        }

        /// <summary>
        /// Normalizes row-scoped grounding bindings from the issue-review tool payload.
        /// </summary>
        private static IReadOnlyList<TransformIssueReviewRowGrounding> NormalizeIssueReviewToolRowGroundings(
            IssueReviewEvidenceToolClaim claim,
            string verdict)
        {
            return [.. (claim.RowGroundings ?? [])
                .Where(rowGrounding => rowGrounding is not null)
                .Select(rowGrounding => new TransformIssueReviewRowGrounding {
                    RowOrdinal = rowGrounding.RowOrdinal,
                    Verdict = TransformReviewVerdicts.Normalize(rowGrounding.Verdict) ?? verdict,
                    GroundingLocationIds = [.. (rowGrounding.GroundingRefs ?? [])
                        .Select(groundingLocationId => groundingLocationId?.Trim())
                        .Where(groundingLocationId => !string.IsNullOrWhiteSpace(groundingLocationId))
                        .Distinct(StringComparer.OrdinalIgnoreCase)],
                    PrimaryGroundingLocationId = rowGrounding.PrimaryGroundingRef.TrimToNull(),
                    Explanation = rowGrounding.Explanation?.Trim()
                })
                .OrderBy(rowGrounding => rowGrounding.RowOrdinal)];
        }

        /// <summary>
        /// Normalizes the reviewer-reported claim status into supported review vocabulary.
        /// </summary>
        private static string NormalizePatternReviewStatus(string status)
        {
            if (string.Equals(status, TransformReviewClaimStatuses.Satisfied, StringComparison.OrdinalIgnoreCase)) {
                return TransformReviewClaimStatuses.Satisfied;
            }
            if (string.Equals(status, TransformReviewClaimStatuses.Violated, StringComparison.OrdinalIgnoreCase)) {
                return TransformReviewClaimStatuses.Violated;
            }
            if (string.Equals(status, TransformReviewClaimStatuses.Unverified, StringComparison.OrdinalIgnoreCase)) {
                return TransformReviewClaimStatuses.Unverified;
            }
            return null;
        }

        /// <summary>
        /// Tool payload for one pattern-review evidence claim.
        /// </summary>
        internal sealed record PatternReviewEvidenceToolClaim
        {
            /// <summary>
            /// Optional compact requirement id this claim resolves. Prefer requirementIds for new callers.
            /// </summary>
            public string RequirementId { get; init; }

            /// <summary>
            /// Requirement ids this claim resolves. Use multiple ids only when the cited evidence applies to each requirement.
            /// </summary>
            public string[] RequirementIds { get; init; }

            /// <summary>
            /// Claimed requirement status: satisfied, violated, or unverified.
            /// </summary>
            public string Status { get; init; }

            /// <summary>
            /// Canonical diff-projection evidence spans cited by the claim. Each span must cite one diffId and one or more anchors shown in that diff projection.
            /// </summary>
            public PatternReviewEvidenceToolSpan[] EvidenceSpans { get; init; }

            /// <summary>
            /// Semantic locations where the pattern was observed. Use for concrete from, to, and forbidden presence claims.
            /// </summary>
            public PatternReviewEvidenceToolObservation[] Observations { get; init; }

            /// <summary>
            /// Reviewed scope for absence or non-applicability claims that do not have concrete locations.
            /// </summary>
            public PatternReviewEvidenceToolScope ReviewedScope { get; init; }

            /// <summary>
            /// Brief rationale for the claim.
            /// </summary>
            public string Rationale { get; init; }

            /// <summary>
            /// Advisory confidence label.
            /// </summary>
            public string Confidence { get; init; }
        }

        /// <summary>
        /// Tool payload for one diff-projection span in a pattern-review claim.
        /// </summary>
        internal sealed record PatternReviewEvidenceToolSpan
        {
            /// <summary>
            /// Canonical diff projection id shown above the diff.
            /// </summary>
            public string DiffId { get; init; }

            /// <summary>
            /// Exact changed-line anchors shown in the diff projection.
            /// </summary>
            public string[] Anchors { get; init; }
        }

        /// <summary>
        /// Tool payload for one semantic pattern observation.
        /// </summary>
        internal sealed record PatternReviewEvidenceToolObservation
        {
            /// <summary>
            /// Requirement id this observation supports. Required when the parent claim covers multiple requirements.
            /// </summary>
            public string RequirementId { get; init; }

            /// <summary>
            /// Observation basis: before, after, or diff.
            /// </summary>
            public string Basis { get; init; }

            /// <summary>
            /// Canonical diff-projection span grounding this semantic observation.
            /// </summary>
            public PatternReviewEvidenceToolSpan EvidenceSpan { get; init; }

            /// <summary>
            /// Optional observation-specific rationale.
            /// </summary>
            public string Rationale { get; init; }
        }

        /// <summary>
        /// Tool payload for reviewed scope supporting absence or non-applicability claims.
        /// </summary>
        internal sealed record PatternReviewEvidenceToolScope
        {
            /// <summary>
            /// Whether the reviewed scope is complete for the claim.
            /// </summary>
            public bool Complete { get; init; }

            /// <summary>
            /// Workspace-relative files reviewed for this claim.
            /// </summary>
            public string[] Files { get; init; }

            /// <summary>
            /// File globs reviewed for this claim.
            /// </summary>
            public string[] Globs { get; init; }

            /// <summary>
            /// Symbol names or symbol hints reviewed for this claim.
            /// </summary>
            public string[] Symbols { get; init; }

            /// <summary>
            /// Searches or deterministic scans used to establish this claim.
            /// </summary>
            public string[] Searches { get; init; }

            /// <summary>
            /// Scope rationale.
            /// </summary>
            public string Rationale { get; init; }
        }

        /// <summary>
        /// Tool payload for one issue-review evidence claim.
        /// </summary>
        internal sealed record IssueReviewEvidenceToolClaim
        {
            /// <summary>
            /// Semantic review verdict: pass, fail, or unknown.
            /// </summary>
            public string Verdict { get; init; }

            /// <summary>
            /// Reusable grounding locations cited by rowGroundings.
            /// </summary>
            public IssueReviewEvidenceToolLocation[] GroundingLocations { get; init; }

            /// <summary>
            /// Row-scoped grounding bindings. Each pass/fail row should reference exact grounding location ids.
            /// </summary>
            public IssueReviewEvidenceToolRowGrounding[] RowGroundings { get; init; }

            /// <summary>
            /// Explanation of why the cited evidence supports the verdict.
            /// </summary>
            public string Explanation { get; init; }
        }

        /// <summary>
        /// Tool payload for one grounding location in an issue-review claim.
        /// </summary>
        internal sealed record IssueReviewEvidenceToolLocation
        {
            /// <summary>
            /// Claim-local grounding location id referenced by rowGroundings.
            /// </summary>
            public string GroundingLocationId { get; init; }

            /// <summary>
            /// Canonical diff projection id shown in the issue-review prompt.
            /// </summary>
            public string DiffId { get; init; }

            /// <summary>
            /// Exact changed-line anchors shown in the cited diff projection.
            /// </summary>
            public string[] Anchors { get; init; }
        }

        /// <summary>
        /// Tool payload for one row-scoped issue-review grounding binding.
        /// </summary>
        internal sealed record IssueReviewEvidenceToolRowGrounding
        {
            /// <summary>
            /// Issue evidence row ordinal this grounding covers.
            /// </summary>
            public int RowOrdinal { get; init; }

            /// <summary>
            /// Optional row verdict. Defaults to the claim verdict.
            /// </summary>
            public string Verdict { get; init; }

            /// <summary>
            /// Preferred grounding location ids that support this row.
            /// </summary>
            public string[] GroundingRefs { get; init; }

            /// <summary>
            /// Preferred primary grounding location id for row display.
            /// </summary>
            public string PrimaryGroundingRef { get; init; }

            /// <summary>
            /// Explanation for this row grounding.
            /// </summary>
            public string Explanation { get; init; }
        }
    }

    /// <summary>
    /// Collects and persists target evidence for transform review.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Runs automatic pattern-review evidence collection for unresolved review requests.
        /// </summary>
        private static async Task<TransformEvidenceAssessment> RunPatternReviewEvidenceAsync(
            TransformTarget target,
            ICopilotSessionHost client,
            TransformEvidenceAssessment evidenceAssessment,
            TransformReviewBatchBudgetState budgetState,
            string model,
            ReasoningEffort? reasoningEffort,
            Action<string> onActivityChanged,
            Action<AgentPolicyEvent> onPolicyEvent,
            string queueItemId,
            int? queueAttempt,
            int decisionPass,
            TransformEventSink eventSink,
            TransformReviewPassMetrics metrics,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (evidenceAssessment?.ReviewRequests is null || evidenceAssessment.ReviewRequests.Count == 0) {
                return evidenceAssessment;
            }
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
            var currentAssessment = evidenceAssessment;
            var models = await TryListModelsAsync(client, cancellationToken);
            while (true) {
                cancellationToken.ThrowIfCancellationRequested();
                var request = currentAssessment.ReviewRequests.FirstOrDefault(request => string.Equals(request.Status, "scheduled", StringComparison.OrdinalIgnoreCase));
                if (request is null) {
                    request = TransformEvidenceAssessmentEngine.CreateNextPatternReviewRequest(currentAssessment, budgetState?.MaxItemsPerPacket ?? 80);
                    if (request is null) {
                        return currentAssessment;
                    }
                    currentAssessment = currentAssessment with {
                        ReviewRequests = [.. currentAssessment.ReviewRequests, request]
                    };
                    database.RecordEvidenceAssessment(target.Root, currentAssessment);
                }
                try {
                    var metricsTracker = ContextMetricsTracker.Create(model, models);
                    var claims = await TransformPatternReviewAgent.RunPatternReviewAsync(
                        client,
                        target,
                        currentAssessment,
                        request,
                        snapshot.CurrentFileDiffs,
                        pass: decisionPass,
                        model: model,
                        reasoningEffort: reasoningEffort,
                        queueItemId: queueItemId,
                        queueAttempt: queueAttempt,
                        onActivityChanged: onActivityChanged,
                        onPolicyEvent: onPolicyEvent,
                        contextMetricsTracker: metricsTracker,
                        eventSink: eventSink,
                        logger: logger,
                        cancellationToken: cancellationToken);
                    var unknownClaimCount = claims.Count(claim => string.Equals(claim.Status, TransformReviewClaimStatuses.Unverified, StringComparison.Ordinal));
                    var rejectedClaimCount = claims.Count(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal));
                    budgetState?.Observe(metricsTracker.Snapshot(), unknownClaimCount, hasAdditionalContext: false);
                    currentAssessment = TransformEvidenceAssessmentEngine.ApplyPatternReviewClaims(
                        currentAssessment,
                        request,
                        claims,
                        snapshot.CurrentFileDiffs,
                        target,
                        eventSink,
                        queueItemId,
                        queueAttempt,
                        decisionPass);
                    database.RecordEvidenceAssessment(target.Root, currentAssessment);
                    metrics.PatternBatchCount++;
                    metrics.RejectedClaimCount += rejectedClaimCount;
                    metrics.UnknownCount += unknownClaimCount;
                    EmitReviewBatchCompleted(
                        eventSink,
                        target,
                        "pattern",
                        request.RequestId,
                        status: currentAssessment.ReviewRequests.Any(item => string.Equals(item.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(item.Status, "scheduled", StringComparison.OrdinalIgnoreCase)) ? "partial" : "completed",
                        locationCount: request.RequirementIds.Count,
                        acceptedCount: claims.Count - rejectedClaimCount,
                        rejectedCount: rejectedClaimCount,
                        unknownCount: unknownClaimCount,
                        queueItemId,
                        queueAttempt,
                        decisionPass);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    if (eventSink is null) {
                        logger?.LogWarning(ex, "Pattern review failed for request `{RequestId}`", request.RequestId);
                    }
                    currentAssessment = MarkPatternReviewRequestStatus(currentAssessment, request, "failed");
                    database.RecordEvidenceAssessment(target.Root, currentAssessment);
                    metrics.PatternBatchCount++;
                    metrics.FailedBatchCount++;
                    EmitReviewBatchCompleted(
                        eventSink,
                        target,
                        "pattern",
                        request.RequestId,
                        status: "failed",
                        locationCount: request.RequirementIds.Count,
                        acceptedCount: 0,
                        rejectedCount: 0,
                        unknownCount: request.RequirementIds.Count,
                        queueItemId,
                        queueAttempt,
                        decisionPass,
                        reason: ex.Message);
                }
            }
        }

        /// <summary>
        /// Runs automatic semantic issue-review evidence collection for unresolved issue evidence rows.
        /// </summary>
        internal static async Task<TransformIssueEvidenceCapture> RunIssueReviewEvidenceAsync(
            TransformTarget target,
            ICopilotSessionHost client,
            string model,
            ReasoningEffort? reasoningEffort,
            Action<string> onActivityChanged,
            Action<AgentPolicyEvent> onPolicyEvent,
            string queueItemId,
            int? queueAttempt,
            int decisionPass,
            TransformEventSink eventSink,
            TransformReviewPassMetrics metrics,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            metrics ??= new TransformReviewPassMetrics();
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
            var issueEvidence = snapshot.IssueEvidenceCapture;
            var models = await TryListModelsAsync(client, cancellationToken);
            var budgetState = new TransformIssueReviewBudgetState();
            while (true) {
                if (issueEvidence is null) {
                    return null;
                }
                var planningMetrics = ContextMetricsTracker.Create(model, models);
                var planBudget = budgetState.CreatePlanBudget(planningMetrics.Snapshot());
                var reviewPlan = TransformIssueReviewPlanAdapter.Build(
                    issueEvidence,
                    database.LoadTransformEditGroups(target.Root),
                    database.LoadTransformCorrelationReport(target.Root),
                    planBudget);
                var reviewBatch = reviewPlan.EditGroups
                    .SelectMany(editGroup => editGroup.Batches)
                    .FirstOrDefault();
                var request = reviewBatch is null
                    ? null
                    : TransformIssueReviewPlanAdapter.CreateRequest(issueEvidence, snapshot.CurrentFileDiffs, reviewBatch);
                if (request is null) {
                    return issueEvidence;
                }
                if (database.HasNoOpIssueReviewAttempt(target.Root, request)) {
                    return issueEvidence;
                }
                if (metrics.InitialIssuePlan is null) {
                    metrics.InitialIssuePlan = reviewPlan;
                    EmitReviewPlanCompleted(eventSink, target, reviewPlan, planBudget, queueItemId, queueAttempt, decisionPass);
                }
                var metricsTracker = ContextMetricsTracker.Create(model, models);
                TransformIssueReviewPackage reviewPackage = null;
                var contextFetchCount = 0;
                var contextFetchCharacters = 0;
                var rejectedDuringReview = new List<TransformIssueReviewClaim>();
                try {
                    var claims = await TransformIssueReviewAgent.RunIssueReviewAsync(
                        client,
                        target,
                        issueEvidence,
                        request,
                        snapshot.CurrentFileDiffs,
                        reviewBatch: reviewBatch,
                        pass: decisionPass,
                        model: model,
                        reasoningEffort: reasoningEffort,
                        queueItemId: queueItemId,
                        queueAttempt: queueAttempt,
                        onActivityChanged: onActivityChanged,
                        onPolicyEvent: onPolicyEvent,
                        onPackageCreated: package => {
                            reviewPackage = package;
                        },
                        onAnchoredDiffFetch: fetch => {
                            contextFetchCount++;
                            contextFetchCharacters += fetch?.CharacterCount ?? 0;
                            metrics.ContextFetchCharacters += fetch?.CharacterCount ?? 0;
                        },
                        onClaimsRejected: claims => rejectedDuringReview.AddRange(claims ?? []),
                        contextMetricsTracker: metricsTracker,
                        eventSink: eventSink,
                        logger: logger,
                        cancellationToken: cancellationToken);
                    var latestSnapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
                    if (!string.Equals(latestSnapshot.IssueEvidenceCapture?.CaptureId, request.CaptureId, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(TransformIssueEvidence.CreateIssueReviewSnapshotId(latestSnapshot.CurrentFileDiffs), request.SnapshotId, StringComparison.OrdinalIgnoreCase)) {
                        metrics.IssueBatchCount++;
                        metrics.StaleBatchCount++;
                        EmitReviewBatchCompleted(
                            eventSink,
                            target,
                            "issue",
                            request.RequestId,
                            "stale",
                            request.RowOrdinals.Count,
                            0,
                            0,
                            request.RowOrdinals.Count,
                            queueItemId,
                            queueAttempt,
                            decisionPass,
                            editGroupId: reviewBatch.EditGroupId,
                            reason: "Issue evidence snapshot changed before claims could be applied.");
                        return latestSnapshot.IssueEvidenceCapture ?? issueEvidence;
                    }
                    var validatedClaims = TransformIssueEvidence.ValidateReviewClaims(
                        issueEvidence,
                        request,
                        claims,
                        snapshot.CurrentFileDiffs);
                    var repairCount = rejectedDuringReview.Count;
                    var terminalRejectedClaims = validatedClaims
                        .Where(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Rejected, StringComparison.Ordinal))
                        .ToList();
                    foreach (var claim in terminalRejectedClaims) {
                        EmitReviewClaimRejected(eventSink, target, "issue", request.RequestId, claim.ClaimId, claim.RejectionReason, queueItemId, queueAttempt, decisionPass);
                    }
                    var terminalRejectedCount = terminalRejectedClaims.Count;
                    var acceptedClaims = validatedClaims
                        .Where(claim => string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Accepted, StringComparison.Ordinal))
                        .ToList();
                    var exceptionCount = acceptedClaims.Sum(claim => (claim.RowGroundings ?? []).Count(rowGrounding =>
                        !string.Equals(rowGrounding.Verdict, claim.Verdict, StringComparison.OrdinalIgnoreCase)));
                    var defaultPassCount = acceptedClaims.Count(claim => string.Equals(claim.Verdict, TransformReviewVerdicts.Pass, StringComparison.Ordinal));
                    var defaultFailCount = acceptedClaims.Count(claim => string.Equals(claim.Verdict, TransformReviewVerdicts.Fail, StringComparison.Ordinal));
                    var defaultUnknownCount = acceptedClaims.Count(claim => string.Equals(claim.Verdict, TransformReviewVerdicts.Unknown, StringComparison.Ordinal));
                    var reviewed = TransformIssueEvidence.ApplyReviewClaims(
                        issueEvidence,
                        request,
                        validatedClaims,
                        snapshot.CurrentFileDiffs);
                    if (!string.Equals(reviewed?.CaptureId, issueEvidence?.CaptureId, StringComparison.OrdinalIgnoreCase)) {
                        database.RecordIssueEvidenceCapture(target.Root, reviewed);
                    }
                    var appliedClaimCount = CountAppliedIssueReviewClaims(issueEvidence, reviewed, request);
                    var unknownClaimCount = TransformIssueEvidence.CountAcceptedUnknownReviewClaims(issueEvidence, request, validatedClaims, snapshot.CurrentFileDiffs);
                    database.RecordIssueReviewAttempt(
                        target.Root,
                        new TransformIssueReviewAttempt {
                            RequestId = request.RequestId,
                            TargetId = request.TargetId,
                            CaptureId = request.CaptureId,
                            InputHash = request.InputHash,
                            RowOrdinalsHash = request.RowOrdinalsHash,
                            RowOrdinals = request.RowOrdinals,
                            Pass = decisionPass,
                            AppliedClaimCount = appliedClaimCount,
                            RejectedClaimCount = repairCount + terminalRejectedCount,
                            UnknownClaimCount = unknownClaimCount,
                            Groups = request.Groups,
                            Claims = validatedClaims,
                            CompletedAt = DateTime.UtcNow
                        });
                    budgetState.Observe(
                        reviewPackage,
                        metricsTracker.Snapshot(),
                        unknownClaimCount,
                        repairCount + terminalRejectedCount,
                        contextFetchCount);
                    var nextBudget = budgetState.CreatePlanBudget(metricsTracker.Snapshot());
                    metrics.IssueBatchCount++;
                    metrics.RejectedClaimCount += terminalRejectedCount;
                    metrics.RepairCount += repairCount;
                    metrics.UnknownCount += unknownClaimCount;
                    metrics.ExceptionCount += exceptionCount;
                    metrics.DefaultPassCount += defaultPassCount;
                    metrics.DefaultFailCount += defaultFailCount;
                    metrics.DefaultUnknownCount += defaultUnknownCount;
                    metrics.ContextFetchCount += contextFetchCount;
                    var requestedRows = request.RowOrdinals.ToHashSet();
                    var passCount = reviewed.Rows.Count(row => requestedRows.Contains(row.Ordinal)
                        && row.Status is TransformIssueEvidenceStatuses.Resolved);
                    var failCount = reviewed.Rows.Count(row => requestedRows.Contains(row.Ordinal)
                        && row.Status is TransformIssueEvidenceStatuses.Unresolved);
                    EmitReviewBatchCompleted(
                        eventSink,
                        target,
                        "issue",
                        request.RequestId,
                        unknownClaimCount > 0 || terminalRejectedCount > 0 || appliedClaimCount < request.RowOrdinals.Count ? "partial" : "completed",
                        request.RowOrdinals.Count,
                        appliedClaimCount,
                        terminalRejectedCount,
                        unknownClaimCount,
                        queueItemId,
                        queueAttempt,
                        decisionPass,
                        editGroupId: reviewBatch.EditGroupId,
                        contextFetchCount: contextFetchCount,
                        contextFetchCharacters: contextFetchCharacters,
                        previousMaxLocations: planBudget.MaxLocations,
                        nextMaxLocations: nextBudget.MaxLocations,
                        previousMaxCharacters: planBudget.MaxCharacters,
                        nextMaxCharacters: nextBudget.MaxCharacters,
                        inlineDiffCount: reviewPackage?.InlineDiffCount ?? 0,
                        additionalDiffCount: reviewPackage?.AdditionalDiffCount ?? 0,
                        repairCount: repairCount,
                        passCount: passCount,
                        failCount: failCount,
                        exceptionCount: exceptionCount,
                        defaultPassCount: defaultPassCount,
                        defaultFailCount: defaultFailCount,
                        defaultUnknownCount: defaultUnknownCount);
                    if (string.Equals(reviewed?.CaptureId, issueEvidence?.CaptureId, StringComparison.OrdinalIgnoreCase)) {
                        return reviewed;
                    }
                    issueEvidence = reviewed;
                    snapshot = database.LoadTargetExecutionSnapshot(target.Root, target.Id);
                    continue;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    if (eventSink is null) {
                        logger?.LogWarning(ex, "Issue review failed for request `{RequestId}`", request.RequestId);
                    }
                    metrics.IssueBatchCount++;
                    metrics.FailedBatchCount++;
                    EmitReviewBatchCompleted(
                        eventSink,
                        target,
                        "issue",
                        request.RequestId,
                        "failed",
                        request.RowOrdinals.Count,
                        0,
                        0,
                        request.RowOrdinals.Count,
                        queueItemId,
                        queueAttempt,
                        decisionPass,
                        editGroupId: reviewBatch.EditGroupId,
                        reason: ex.Message);
                    return issueEvidence;
                }
            }
        }

        /// <summary>
        /// Best-effort model listing used to seed context-budget estimates.
        /// </summary>
        private static async Task<IReadOnlyList<ModelDescriptor>> TryListModelsAsync(
            ICopilotSessionHost client,
            CancellationToken cancellationToken)
        {
            try {
                return await client.ListModelsAsync(cancellationToken);
            }
            catch {
                return [];
            }
        }

        /// <summary>
        /// Counts issue review claims that changed requested rows.
        /// </summary>
        private static int CountAppliedIssueReviewClaims(
            TransformIssueEvidenceCapture before,
            TransformIssueEvidenceCapture after,
            TransformIssueReviewRequest request)
        {
            if (before is null || after is null || string.Equals(before.CaptureId, after.CaptureId, StringComparison.OrdinalIgnoreCase)) {
                return 0;
            }
            var beforeRows = before.Rows.ToDictionary(row => row.Ordinal);
            var requestedRows = new HashSet<int>(request?.RowOrdinals ?? []);
            return after.Rows.Count(row =>
                requestedRows.Contains(row.Ordinal)
                && string.Equals(row.ReviewMode, TransformReviewModes.Semantic, StringComparison.OrdinalIgnoreCase)
                && (!beforeRows.TryGetValue(row.Ordinal, out var previous)
                    || !string.Equals(previous.ReviewMode, row.ReviewMode, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(previous.Status, row.Status, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(previous.Reason, row.Reason, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Updates one review request status while keeping the assessment partial.
        /// </summary>
        private static TransformEvidenceAssessment MarkPatternReviewRequestStatus(
            TransformEvidenceAssessment evidenceAssessment,
            TransformPatternReviewRequest request,
            string status)
        {
            return evidenceAssessment with {
                Status = "partial",
                ReviewRequests = [.. (evidenceAssessment.ReviewRequests ?? [])
                    .Select(existing => string.Equals(existing.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase)
                        ? existing with { Status = status }
                        : existing)]
            };
        }

        /// <summary>
        /// Emits the combined current-change classification and correlation result.
        /// </summary>
        internal static void EmitMechanicalClassificationCompleted(
            TransformEventSink eventSink,
            TransformTarget target,
            TransformClassificationCorrelationSummary summary,
            string status,
            string queueItemId,
            int? attempt,
            int? pass,
            Exception exception = null)
        {
            eventSink?.Emit(
                status is "completed"
                    ? TransformEventKinds.Classification.Mechanical.Completed
                    : TransformEventKinds.Classification.Mechanical.Failed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = status,
                    Severity = status is "completed" ? "info" : "error",
                    Summary = status is "completed"
                        ? $"Mechanical classification completed with {summary.EditGroupCount} edit group(s) and {summary.EdgeCount} correlation edge(s)."
                        : "Mechanical classification failed.",
                    Reason = exception?.Message,
                    Attributes = new {
                        executionRevision = summary?.ExecutionRevision,
                        fileCount = summary?.FileCount ?? 0,
                        diffCount = summary?.DiffCount ?? 0,
                        addedLineCount = summary?.AddedLineCount ?? 0,
                        deletedLineCount = summary?.DeletedLineCount ?? 0,
                        editCount = summary?.EditCount ?? 0,
                        editGroupCount = summary?.EditGroupCount ?? 0,
                        shapeCount = summary?.ShapeCount ?? 0,
                        shapeBindingCount = summary?.ShapeBindingCount ?? 0,
                        diagnosticCount = summary?.DiagnosticCount ?? 0,
                        edgeCount = summary?.EdgeCount ?? 0,
                        issueEdgeCount = summary?.IssueEdgeCount ?? 0,
                        patternEdgeCount = summary?.PatternEdgeCount ?? 0,
                        matchedIssueCount = summary?.MatchedIssueCount ?? 0,
                        unmatchedIssueCount = summary?.UnmatchedIssueCount ?? 0,
                        derivedRelationCount = summary?.DerivedRelationCount ?? 0,
                        possibleIssueEditPairCount = summary?.PossibleIssueEditPairCount ?? 0,
                        candidateIssueEditPairCount = summary?.CandidateIssueEditPairCount ?? 0,
                        persistedIssueMatchCount = summary?.PersistedIssueMatchCount ?? 0,
                        ambiguousIssueCount = summary?.AmbiguousIssueCount ?? 0,
                        failedStage = exception is null ? null : "mechanical-classification",
                        exceptionType = exception?.GetType().Name
                    }
                });
        }

        /// <summary>
        /// Emits the initial edit-group-oriented issue-review plan.
        /// </summary>
        private static void EmitReviewPlanCompleted(
            TransformEventSink eventSink,
            TransformTarget target,
            TransformReviewPlan plan,
            TransformReviewPlanBudget budget,
            string queueItemId,
            int? attempt,
            int pass)
        {
            if (plan is null) {
                return;
            }
            eventSink?.Emit(
                TransformEventKinds.Review.PlanCompleted,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "completed",
                    Severity = "info",
                    Summary = $"Review plan completed with {plan.EditGroups.Count} edit group(s), {plan.LocationCount} location(s), and {plan.EditGroups.Sum(editGroup => editGroup.Batches.Count)} batch(es).",
                    Attributes = new {
                        reviewType = "issue",
                        editGroupCount = plan.EditGroups.Count,
                        locationCount = plan.LocationCount,
                        batchCount = plan.EditGroups.Sum(editGroup => editGroup.Batches.Count),
                        unmatchedLocationCount = plan.EditGroups
                            .Where(editGroup => string.Equals(editGroup.EditGroupId, TransformIssueReviewPlanAdapter.UnmatchedEditGroupId, StringComparison.Ordinal))
                            .Sum(editGroup => editGroup.LocationCount),
                        maxLocations = budget.MaxLocations,
                        maxCharacters = budget.MaxCharacters
                    }
                });
        }

        /// <summary>
        /// Emits one terminal pattern- or issue-review batch result.
        /// </summary>
        private static void EmitReviewBatchCompleted(
            TransformEventSink eventSink,
            TransformTarget target,
            string reviewType,
            string batchId,
            string status,
            int locationCount,
            int acceptedCount,
            int rejectedCount,
            int unknownCount,
            string queueItemId,
            int? attempt,
            int pass,
            string editGroupId = null,
            string reason = null,
            int contextFetchCount = 0,
            int contextFetchCharacters = 0,
            int? previousMaxLocations = null,
            int? nextMaxLocations = null,
            int? previousMaxCharacters = null,
            int? nextMaxCharacters = null,
            int inlineDiffCount = 0,
            int additionalDiffCount = 0,
            int repairCount = 0,
            int passCount = 0,
            int failCount = 0,
            int exceptionCount = 0,
            int defaultPassCount = 0,
            int defaultFailCount = 0,
            int defaultUnknownCount = 0)
        {
            var successful = string.Equals(status, "completed", StringComparison.Ordinal);
            eventSink?.Emit(
                TransformEventKinds.Review.BatchCompleted,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = status,
                    Severity = successful ? "debug" : "warning",
                    Summary = $"{reviewType} review batch completed with status `{status}`.",
                    Reason = reason,
                    Attributes = new {
                        reviewType,
                        batchId,
                        editGroupId,
                        locationCount,
                        acceptedCount,
                        rejectedCount,
                        repairCount,
                        unknownCount,
                        passCount,
                        failCount,
                        exceptionCount,
                        defaultPassCount,
                        defaultFailCount,
                        defaultUnknownCount,
                        contextFetchCount,
                        contextFetchCharacters,
                        previousMaxLocations,
                        nextMaxLocations,
                        previousMaxCharacters,
                        nextMaxCharacters,
                        inlineDiffCount,
                        additionalDiffCount
                    }
                });
        }

        /// <summary>
        /// Emits one terminal rejected review claim.
        /// </summary>
        private static void EmitReviewClaimRejected(
            TransformEventSink eventSink,
            TransformTarget target,
            string reviewType,
            string requestId,
            string claimId,
            string rejectionReason,
            string queueItemId,
            int? attempt,
            int pass)
        {
            eventSink?.Emit(
                TransformEventKinds.Review.Claim.Rejected,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = "rejected",
                    Severity = "warning",
                    Summary = $"Rejected invalid {reviewType} review claim.",
                    Reason = rejectionReason,
                    Attributes = new {
                        reviewType,
                        requestId,
                        claimId,
                        rejectionReason
                    }
                });
        }

        /// <summary>
        /// Emits the single final target review result for one evaluation.
        /// </summary>
        internal static void EmitReviewCompleted(
            TransformEventSink eventSink,
            TransformTarget target,
            TransformClassificationCorrelationSummary classification,
            TransformEvidenceAssessment assessment,
            TransformIssueEvidenceCapture issueEvidence,
            TransformReviewPassMetrics metrics,
            bool final,
            string queueItemId,
            int? attempt,
            int pass)
        {
            metrics ??= new TransformReviewPassMetrics();
            var status = metrics.FailedBatchCount > 0
                ? "failed"
                : metrics.StaleBatchCount > 0
                    || (assessment?.UnverifiedCount ?? 0) > 0
                    || (issueEvidence?.Rows?.Count(row => row.Status is TransformIssueEvidenceStatuses.Unverified) ?? 0) > 0
                        ? "partial"
                        : "completed";
            eventSink?.Emit(
                TransformEventKinds.Review.Completed,
                new TransformEventEmitOptions {
                    IterationId = target.Root.QueueState?.IterationId,
                    TargetId = target.Id,
                    QueueItemId = queueItemId,
                    QueueAttempt = attempt,
                    Pass = pass,
                    Status = status,
                    Severity = status is "completed" ? final ? "info" : "debug" : "warning",
                    Summary = $"Review completed with status `{status}`.",
                    Attributes = new {
                        classificationRevision = classification?.ExecutionRevision,
                        classifiedFileCount = classification?.FileCount ?? 0,
                        diffCount = classification?.DiffCount ?? 0,
                        editCount = classification?.EditCount ?? 0,
                        editGroupCount = classification?.EditGroupCount ?? 0,
                        shapeCount = classification?.ShapeCount ?? 0,
                        shapeBindingCount = classification?.ShapeBindingCount ?? 0,
                        correlationEdgeCount = classification?.EdgeCount ?? 0,
                        issueEdgeCount = classification?.IssueEdgeCount ?? 0,
                        patternEdgeCount = classification?.PatternEdgeCount ?? 0,
                        matchedIssueCount = classification?.MatchedIssueCount ?? 0,
                        unmatchedIssueCount = classification?.UnmatchedIssueCount ?? 0,
                        derivedRelationCount = classification?.DerivedRelationCount ?? 0,
                        evidenceStateResolvedCount = assessment?.ResolvedCount ?? 0,
                        evidenceStateUnresolvedCount = assessment?.UnresolvedCount ?? 0,
                        evidenceStateUnverifiedCount = assessment?.UnverifiedCount ?? 0,
                        resolvedIssueCount = issueEvidence?.ResolvedCount ?? 0,
                        unresolvedIssueCount = issueEvidence?.UnresolvedCount ?? 0,
                        unverifiedIssueCount = issueEvidence?.Rows?.Count(row => row.Status is TransformIssueEvidenceStatuses.Unverified) ?? 0,
                        patternBatchCount = metrics.PatternBatchCount,
                        issueBatchCount = metrics.IssueBatchCount,
                        rejectedClaimCount = metrics.RejectedClaimCount,
                        repairCount = metrics.RepairCount,
                        unknownCount = metrics.UnknownCount,
                        exceptionCount = metrics.ExceptionCount,
                        defaultPassCount = metrics.DefaultPassCount,
                        defaultFailCount = metrics.DefaultFailCount,
                        defaultUnknownCount = metrics.DefaultUnknownCount,
                        contextFetchCount = metrics.ContextFetchCount,
                        contextFetchCharacters = metrics.ContextFetchCharacters,
                        staleBatchCount = metrics.StaleBatchCount,
                        failedBatchCount = metrics.FailedBatchCount,
                        final,
                        completeCoverage = status is "completed"
                    }
                });
        }
    }
}
