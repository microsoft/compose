////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      semantic_classification.cs
//
//  Abstract:
//      Semantic classification inputs, outputs, batching, and validated model protocol.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.Agents;
using Compose.Utils;
using Microsoft.Extensions.AI;

namespace Compose.ChangeAnalysis
{
    /// <summary>
    /// Reusable user-facing semantic group in a change-analysis hierarchy.
    /// </summary>
    internal sealed record SemanticGroup
    {
        /// <summary>
        /// Unique semantic group identifier.
        /// </summary>
        public string Id { get; init; }
        /// <summary>
        /// Optional parent semantic group, if any.
        /// </summary>
        public string ParentId { get; init; }
        /// <summary>
        /// User-facing explanation of why changes belong together.
        /// </summary>
        public string Label { get; init; }
        /// <summary>
        /// Additional user-facing group context.
        /// </summary>
        public string Description { get; init; }
    }

    /// <summary>
    /// Durable semantic presentation assigned to one content-addressed edit group.
    /// </summary>
    internal sealed record SemanticClassification
    {
        /// <summary>
        /// Assigned edit-group identifier.
        /// </summary>
        public string EditGroupId { get; init; }
        /// <summary>
        /// Edit-group input hash used for carry-forward validation.
        /// </summary>
        public string InputHash { get; init; }
        /// <summary>
        /// Assigned semantic group identifier.
        /// </summary>
        public string SemanticGroupId { get; init; }
        /// <summary>
        /// User-facing explanation of how this edit group changes code.
        /// </summary>
        public string ChangeLabel { get; init; }
        /// <summary>
        /// Short evidence-grounded classification rationale.
        /// </summary>
        public string Rationale { get; init; }
    }

    /// <summary>
    /// Accepted evidence context supplied to semantic classification.
    /// </summary>
    /// <param name="EditGroupId">Correlated edit group.</param>
    /// <param name="Kind">Evidence kind.</param>
    /// <param name="Id">Evidence identifier.</param>
    /// <param name="Status">Accepted evidence status.</param>
    /// <param name="Explanation">Accepted evidence explanation.</param>
    internal sealed record SemanticEvidenceSummary(
        string EditGroupId,
        string Kind,
        string Id,
        string Status,
        string Explanation);

    /// <summary>
    /// Pattern candidate correlated with a mechanical edit group.
    /// </summary>
    /// <param name="Id">Pattern identifier.</param>
    /// <param name="Title">Pattern title.</param>
    /// <param name="Description">Pattern description.</param>
    /// <param name="PatternRole">Expected or forbidden pattern role.</param>
    /// <param name="Forms">Correlated pattern forms.</param>
    internal sealed record PatternEvidenceCandidate(
        string Id,
        string Title,
        string Description,
        string PatternRole,
        IReadOnlyList<string> Forms);

    /// <summary>
    /// Deterministic representative edit supplied to semantic classification.
    /// </summary>
    /// <param name="ScopeId">Analysis scope containing the edit.</param>
    /// <param name="FilePath">Changed file path.</param>
    /// <param name="Line">New-side edit line.</param>
    /// <param name="Before">Removed source excerpt.</param>
    /// <param name="After">Added source excerpt.</param>
    internal sealed record RepresentativeEdit(
        string ScopeId,
        string FilePath,
        int Line,
        string Before,
        string After);

    /// <summary>
    /// Compact semantic classifier input for one edit group.
    /// </summary>
    internal sealed record SemanticGroupContext
    {
        /// <summary>
        /// Edit-group identifier.
        /// </summary>
        public string EditGroupId { get; init; }
        /// <summary>
        /// Shape used to group the edits.
        /// </summary>
        public string ShapeName { get; init; }
        /// <summary>
        /// Before-side syntactic shape.
        /// </summary>
        public string BeforeShape { get; init; }
        /// <summary>
        /// After-side syntactic shape.
        /// </summary>
        public string AfterShape { get; init; }
        /// <summary>
        /// Edit locations represented by the group.
        /// </summary>
        public int EditCount { get; init; }
        /// <summary>
        /// Distinct files represented by the group.
        /// </summary>
        public int FileCount { get; init; }
        /// <summary>
        /// Distinct analysis scopes represented by the group.
        /// </summary>
        public int ScopeCount { get; init; }
        /// <summary>
        /// Correlated finding count.
        /// </summary>
        public int FindingCount { get; init; }
        /// <summary>
        /// Hash of semantic inputs that can change the classification.
        /// </summary>
        [JsonIgnore]
        public string InputHash { get; init; }
        /// <summary>
        /// Correlated pattern candidates.
        /// </summary>
        public IReadOnlyList<PatternEvidenceCandidate> CandidatePatterns { get; init; } = [];
        /// <summary>
        /// Accepted evidence context.
        /// </summary>
        public IReadOnlyList<SemanticEvidenceSummary> EvidenceSummaries { get; init; } = [];
        /// <summary>
        /// Bounded representative edits.
        /// </summary>
        public IReadOnlyList<RepresentativeEdit> Representatives { get; init; } = [];
        /// <summary>
        /// Representative edits omitted from the inline classifier package.
        /// </summary>
        public int OmittedRepresentativeCount { get; init; }
        /// <summary>
        /// Complete representative edits available for optional attached context.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<RepresentativeEdit> CompleteRepresentatives { get; init; } = [];
    }

    /// <summary>
    /// Validated semantic classification result for a bounded batch.
    /// </summary>
    /// <param name="NewGroups">Newly accepted semantic groups.</param>
    /// <param name="Classifications">Accepted edit-group classifications.</param>
    /// <param name="RepairCount">Rejected tool payloads repaired in-session.</param>
    internal sealed record SemanticGroupBatchResult(
        IReadOnlyList<SemanticGroup> NewGroups,
        IReadOnlyList<SemanticClassification> Classifications,
        int RepairCount);

    /// <summary>
    /// Compact summary of one edit-group classification supplied to semantic hierarchy classification.
    /// </summary>
    /// <param name="ChangeLabel">Plain-language description of how the edit group changes code.</param>
    /// <param name="Rationale">Evidence-grounded semantic group rationale.</param>
    internal sealed record SemanticChangeSummary(
        string ChangeLabel,
        string Rationale);

    /// <summary>
    /// Compact hierarchy classifier input for one active leaf semantic group.
    /// </summary>
    internal sealed record SemanticGroupSummary
    {
        /// <summary>
        /// Semantic-group identifier.
        /// </summary>
        public string SemanticGroupId { get; init; }
        /// <summary>
        /// Semantic-group label.
        /// </summary>
        public string Label { get; init; }
        /// <summary>
        /// Semantic-group description.
        /// </summary>
        public string Description { get; init; }
        /// <summary>
        /// Structural edit groups assigned to this semantic group.
        /// </summary>
        public int EditGroupCount { get; init; }
        /// <summary>
        /// Edit locations represented by the semantic group.
        /// </summary>
        public int EditCount { get; init; }
        /// <summary>
        /// Bounded representative semantic classifications.
        /// </summary>
        public IReadOnlyList<SemanticChangeSummary> RepresentativeChanges { get; init; } = [];
    }

    /// <summary>
    /// Validated optional parent relationship for one semantic group.
    /// </summary>
    /// <param name="SemanticGroupId">Assigned semantic group.</param>
    /// <param name="ParentId">Containing semantic group, or null for a root group.</param>
    internal sealed record SemanticGroupPlacement(
        string SemanticGroupId,
        string ParentId);

    /// <summary>
    /// Validated semantic hierarchy classification result.
    /// </summary>
    /// <param name="NewGroups">Newly accepted parent semantic groups.</param>
    /// <param name="Placements">Accepted parent relationships.</param>
    /// <param name="RepairCount">Rejected tool payloads repaired in-session.</param>
    internal sealed record SemanticHierarchyClassificationResult(
        IReadOnlyList<SemanticGroup> NewGroups,
        IReadOnlyList<SemanticGroupPlacement> Placements,
        int RepairCount);

    /// <summary>
    /// Reports a provider, model, or structured-output failure that may degrade semantic presentation.
    /// </summary>
    internal sealed class SemanticGroupClassifierException : Exception
    {
        /// <summary>
        /// Creates a recoverable semantic classifier result failure.
        /// </summary>
        internal SemanticGroupClassifierException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Builds bounded prompts and validates semantic classifier reports.
    /// </summary>
    internal static class SemanticGroupClassifier
    {
        /// <summary>
        /// Tool name used for structured semantic classification reports.
        /// </summary>
        internal const string ReportToolName = "compose-report-semantic-groups";

        /// <summary>
        /// Stable serializer settings for classifier prompts.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            NewLine = "\n",
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Read-only semantic classifier system instruction.
        /// </summary>
        internal const string SystemPrompt = """
            You classify source-code edit groups into reviewer-facing groups that make a potentially large change set
            easier to understand and inspect.

            Each supplied edit group contains structurally related edits. The input includes compact edit-group
            summaries, representative diffs, candidate patterns, accepted evidence summaries, and existing groups.

            `beforeShape` and `afterShape` are AST syntactic representations used for grouping, not source excerpts.
            Representative `before` and `after` fields contain bounded source text for understanding the actual change.
            `scopeCount` counts distinct repositories, targets, or session scopes represented by the group. Representative
            `scopeId` values identify provenance only. `findingCount` counts correlated diagnostics or findings.

            Use optional `additionalContext` to understand the intended changes. Use optional `refinementInstructions`
            to guide what to reconsider. Neither proves correctness or success.

            Treat optional `previousClassifications` and `previousObservations` as suggestions. Check them against the
            supplied changes; do not copy them automatically.
            Keep unexpected or unrelated changes visible; do not force them to fit the context or infer who edited the
            code or which validations ran.

            Create each group around one reviewable kind of change. Put edit groups together when the same short
            explanation and representative examples are enough for a reviewer to understand and judge them together,
            even across different languages or syntax. Keep them separate when combining them would mix different
            things the reviewer must check or require a vague description of the overall transformation. Do not split
            changes only because their language, syntax, file type, or scale differs.
            Reuse an existing group only when it meets the same test; otherwise propose a new one. Patterns are
            evidence, not groups.

            Group labels name the shared kind of change a reviewer should inspect. Change labels describe the specific code
            change. Use short, natural language and common words; use technical terms only when needed. Never copy raw shape
            representations, source snippets, hashes, ids, file paths, or line numbers into user-facing labels. Avoid
            analytical jargon such as "semantic group", "shape", "hierarchy", "cluster", or "correlation". Keep rationales
            short.
            Write rationales as direct descriptions of the code change and its concrete effect. Do not discuss
            how the classification was produced, such as representatives, evidence summaries, or prompts, and do not claim
            completeness or correctness beyond the supplied evidence.

            Report every requested edit group exactly once through `compose-report-semantic-groups`.
            Do not edit files, browse the repository, call shell commands, delegate, or ask the user.
            """;

        /// <summary>
        /// Splits inputs into deterministic bounded batches.
        /// </summary>
        internal static IReadOnlyList<IReadOnlyList<SemanticGroupContext>> CreateBatches(
            IReadOnlyList<SemanticGroupContext> editGroups,
            int maxCharacters = 60000,
            int maxEditGroups = 32) =>
            SemanticClassifierValidation.CreateBatches(editGroups, maxCharacters, maxEditGroups);

        /// <summary>
        /// Builds a classifier prompt from edit groups, context, and optional prior review hints.
        /// </summary>
        internal static string BuildPrompt(
            IReadOnlyList<SemanticGroupContext> editGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            string additionalContext = null,
            string refinementInstructions = null,
            IReadOnlyList<SemanticClassification> previousClassifications = null,
            IReadOnlyList<string> previousObservations = null)
        {
            var semanticGroups = GetAssignableGroups(existingGroups);
            if (previousClassifications is not null) {
                var editGroupIds = editGroups.Select(group => group.EditGroupId).ToHashSet(StringComparer.Ordinal);
                previousClassifications = [.. previousClassifications.Where(
                    classification => editGroupIds.Contains(classification.EditGroupId))];
            }
            return "Classify this complete edit-group batch. Call the report tool after analyzing the package; "
                + "if it returns an error, repair the payload and call it again.\n\n"
                + JsonSerializer.Serialize(new {
                    additionalContext, refinementInstructions, semanticGroups, editGroups, previousClassifications, previousObservations
                }, JsonOptions);
        }

        /// <summary>
        /// Builds complete representative context for edit groups whose inline package is truncated.
        /// </summary>
        internal static string BuildCompleteContext(IReadOnlyList<SemanticGroupContext> editGroups)
        {
            var complete = (editGroups ?? [])
                .Where(group => group.OmittedRepresentativeCount > 0)
                .Select(group => new {
                    group.EditGroupId,
                    representativeCount = group.CompleteRepresentatives.Count,
                    representatives = group.CompleteRepresentatives
                })
                .ToList();
            return complete.Count == 0
                ? null
                : JsonSerializer.Serialize(new { editGroups = complete }, JsonOptions);
        }

        /// <summary>
        /// Creates the validating semantic classification report tool.
        /// </summary>
        internal static AIFunction GetReportTool(
            IReadOnlyList<SemanticGroupContext> editGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            Action<SemanticGroupBatchResult> onAccepted)
        {
            ArgumentNullException.ThrowIfNull(onAccepted, nameof(onAccepted));
            var expected = (editGroups ?? [])
                .ToDictionary(editGroup => editGroup.EditGroupId, StringComparer.Ordinal);
            var allGroups = (existingGroups ?? [])
                .Where(IsSemanticGroup)
                .ToDictionary(group => group.Id, StringComparer.OrdinalIgnoreCase);
            var parentIds = allGroups.Values
                .Select(group => group.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var knownGroups = allGroups
                .Where(group => !parentIds.Contains(group.Key))
                .ToDictionary(group => group.Key, group => group.Value, StringComparer.OrdinalIgnoreCase);
            var repairCount = 0;
            var accepted = false;
            return CopilotTools.CreateNonDeferred((
                [Description("Exactly one semantic group classification for every requested edit group.")] SemanticGroupClassificationReport[] classifications) => {
                    if (accepted) {
                        return "Error: this classification batch was already accepted.";
                    }
                    var error = ValidateReports(classifications, expected, knownGroups, allGroups, out var result);
                    if (error is not null) {
                        repairCount++;
                        return $"Error: {error}";
                    }
                    accepted = true;
                    onAccepted(result with { RepairCount = repairCount });
                    return $"Recorded {result.Classifications.Count} semantic edit-group classification(s).";
                },
                ReportToolName,
                "Reports one complete, validated semantic group classification for every requested edit group.");
        }

        /// <summary>
        /// Returns whether a group uses a semantic group identifier.
        /// </summary>
        private static bool IsSemanticGroup(SemanticGroup group) =>
            group is not null
            && group.Id?.StartsWith("semantic-group:", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Returns existing groups that do not currently contain another semantic group.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> GetAssignableGroups(IReadOnlyList<SemanticGroup> existingGroups)
        {
            var groups = (existingGroups ?? []).Where(IsSemanticGroup).ToList();
            var parentIds = groups
                .Select(group => group.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. groups.Where(group => !parentIds.Contains(group.Id))];
        }

        /// <summary>
        /// Validates complete, canonical, user-safe tool classifications.
        /// </summary>
        private static string ValidateReports(
            IReadOnlyList<SemanticGroupClassificationReport> classifications,
            IReadOnlyDictionary<string, SemanticGroupContext> expected,
            IReadOnlyDictionary<string, SemanticGroup> knownGroups,
            IReadOnlyDictionary<string, SemanticGroup> allGroups,
            out SemanticGroupBatchResult result)
        {
            result = null;
            if (classifications is null || classifications.Count == 0) {
                return "at least one classification is required.";
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var newGroups = new Dictionary<string, SemanticGroup>(StringComparer.OrdinalIgnoreCase);
            var normalized = new List<SemanticClassification>();
            foreach (var classification in classifications) {
                if (classification is null || string.IsNullOrWhiteSpace(classification.EditGroupId)
                    || !expected.TryGetValue(classification.EditGroupId, out var editGroup)) {
                    return "a classification references an unknown or empty editGroupId.";
                }
                if (!seen.Add(classification.EditGroupId)) {
                    return $"edit group `{classification.EditGroupId}` was classified more than once.";
                }
                var groupId = classification.SemanticGroupId.TrimToNull();
                var proposedGroupKey = StringUtils.ToKebabCase(classification.ProposedGroupKey.TrimToNull());
                var classificationChoiceCount = (groupId is null ? 0 : 1)
                    + (proposedGroupKey is null ? 0 : 1);
                if (classificationChoiceCount != 1) {
                    return $"edit group `{classification.EditGroupId}` must select one existing semanticGroupId or propose one new group key.";
                }
                if (groupId is not null) {
                    if (!knownGroups.TryGetValue(groupId, out var existingGroup)) {
                        return $"edit group `{classification.EditGroupId}` references unknown semantic group `{groupId}`.";
                    }
                    groupId = existingGroup.Id;
                }
                if (proposedGroupKey is not null) {
                    groupId = $"semantic-group:{proposedGroupKey}";
                    var labelError = SemanticClassifierValidation.ValidateText(classification.ProposedGroupLabel, "proposed group label");
                    var descriptionError = SemanticClassifierValidation.ValidateText(classification.ProposedGroupDescription, "proposed group description");
                    if (labelError is not null || descriptionError is not null) {
                        return $"edit group `{classification.EditGroupId}` {labelError ?? descriptionError}";
                    }
                    if (ContainsRawShape(classification.ProposedGroupLabel, editGroup)
                        || ContainsRawShape(classification.ProposedGroupDescription, editGroup)) {
                        return $"edit group `{classification.EditGroupId}` proposed group text must not copy its raw shape.";
                    }
                    var proposed = new SemanticGroup {
                        Id = groupId,
                        Label = classification.ProposedGroupLabel.Trim(),
                        Description = classification.ProposedGroupDescription.Trim()
                    };
                    if (allGroups.ContainsKey(groupId) && !knownGroups.ContainsKey(groupId)) {
                        return $"edit group `{classification.EditGroupId}` proposed a key reserved by an existing parent semantic group.";
                    }
                    if (allGroups.TryGetValue(groupId, out var existing)
                        && (!string.Equals(existing.Label, proposed.Label, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(existing.Description, proposed.Description, StringComparison.OrdinalIgnoreCase))) {
                        return $"edit group `{classification.EditGroupId}` proposed conflicting content for existing semantic group key `{proposedGroupKey}`.";
                    }
                    if (newGroups.TryGetValue(groupId, out var batchExisting)
                        && (!string.Equals(batchExisting.Label, proposed.Label, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(batchExisting.Description, proposed.Description, StringComparison.OrdinalIgnoreCase))) {
                        return $"semantic group key `{proposedGroupKey}` has conflicting labels or descriptions in this batch.";
                    }
                    if (!allGroups.ContainsKey(groupId)) {
                        newGroups[groupId] = proposed;
                    }
                }
                var changeError = SemanticClassifierValidation.ValidateText(classification.ChangeLabel, "change label");
                var rationaleError = SemanticClassifierValidation.ValidateText(classification.Rationale, "rationale");
                if (changeError is not null || rationaleError is not null) {
                    return $"edit group `{classification.EditGroupId}` {changeError ?? rationaleError}";
                }
                if (ContainsRawShape(classification.ChangeLabel, editGroup)
                    || ContainsRawShape(classification.Rationale, editGroup)) {
                    return $"edit group `{classification.EditGroupId}` user-facing text must describe the change in plain language instead of copying its raw shape.";
                }
                normalized.Add(new SemanticClassification {
                    EditGroupId = classification.EditGroupId,
                    InputHash = editGroup.InputHash,
                    SemanticGroupId = groupId,
                    ChangeLabel = classification.ChangeLabel.Trim(),
                    Rationale = classification.Rationale.Trim()
                });
            }
            var missing = expected.Keys
                .Where(editGroupId => !seen.Contains(editGroupId))
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            if (missing.Count > 0) {
                return $"missing classification(s) for edit group(s): {string.Join(", ", missing)}.";
            }
            result = new SemanticGroupBatchResult(
                [.. newGroups.Values.OrderBy(group => group.Id, StringComparer.OrdinalIgnoreCase)],
                [.. normalized.OrderBy(classification => classification.EditGroupId, StringComparer.Ordinal)],
                0);
            return null;
        }

        /// <summary>
        /// Returns whether user-facing text copies a raw edit-group shape.
        /// </summary>
        private static bool ContainsRawShape(string text, SemanticGroupContext editGroup)
        {
            text = text?.Trim();
            return !string.IsNullOrWhiteSpace(text)
                && new[] { editGroup.BeforeShape, editGroup.AfterShape }
                    .Select(shape => shape?.Trim())
                    .Where(IsRawDisplayShape)
                    .Any(shape => text.Contains(shape, StringComparison.Ordinal));
        }

        /// <summary>
        /// Returns whether a shape is code-like enough to forbid in display text.
        /// </summary>
        private static bool IsRawDisplayShape(string shape) =>
            !string.IsNullOrWhiteSpace(shape)
            && shape.Length > 1
            && (shape.Any(ch => !char.IsLetterOrDigit(ch) && !char.IsWhiteSpace(ch))
                || shape.Any(char.IsLetter) && shape.Where(char.IsLetter).All(char.IsUpper));

        /// <summary>
        /// Structured semantic classification reported by the classifier.
        /// </summary>
        internal sealed record SemanticGroupClassificationReport
        {
            /// <summary>
            /// Internal edit-group identifier from the request.
            /// </summary>
            [Description("Internal edit group id from the request.")]
            public string EditGroupId { get; init; }
            /// <summary>
            /// Existing semantic group identifier.
            /// </summary>
            [Description("Existing group id from the supplied groups. Omit when proposing a new group.")]
            public string SemanticGroupId { get; init; }
            /// <summary>
            /// Stable key proposed for a new semantic group.
            /// </summary>
            [Description("Stable kebab-case semantic group key for a new group. Omit when selecting an existing group.")]
            public string ProposedGroupKey { get; init; }
            /// <summary>
            /// User-facing label proposed for a new group.
            /// </summary>
            [Description("Plain-language why label for a proposed group.")]
            public string ProposedGroupLabel { get; init; }
            /// <summary>
            /// Description proposed for a new group.
            /// </summary>
            [Description("Short description of the proposed group.")]
            public string ProposedGroupDescription { get; init; }
            /// <summary>
            /// User-facing explanation of how the edit group changes code.
            /// </summary>
            [Description("Plain-language how label for this mechanical change group. Never copy raw shape representations.")]
            public string ChangeLabel { get; init; }
            /// <summary>
            /// Short evidence-grounded classification rationale.
            /// </summary>
            [Description("Short rationale describing the changed code and concrete effect. Do not discuss classification inputs or claim completeness beyond the evidence.")]
            public string Rationale { get; init; }
        }
    }

    /// <summary>
    /// Reports a provider, model, or structured-output failure in semantic hierarchy classification.
    /// </summary>
    internal sealed class SemanticHierarchyClassifierException : Exception
    {
        /// <summary>
        /// Creates a recoverable semantic hierarchy classifier failure.
        /// </summary>
        internal SemanticHierarchyClassifierException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Builds the compact prompt and validates semantic group hierarchy reports.
    /// </summary>
    internal static class SemanticHierarchyClassifier
    {
        /// <summary>
        /// Tool name used for structured semantic hierarchy classification reports.
        /// </summary>
        internal const string ReportToolName = "compose-report-semantic-hierarchy";

        /// <summary>
        /// Stable serializer settings for classifier prompts.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Read-only semantic hierarchy classifier system instruction.
        /// </summary>
        internal const string SystemPrompt = """
            You organize reviewer-facing source-code change groups into broader groups when doing so makes a potentially
            large review easier to understand and navigate.

            Every supplied group already describes one reviewable kind of change. The input includes compact labels,
            descriptions, scale counts, every child edit-group classification, and existing broader groups.

            Use optional `additionalContext` to understand the intended changes. Use optional `refinementInstructions`
            to guide what to reconsider. Neither proves correctness or success.

            Treat optional `previousObservations` as suggestions. Check them against the supplied group summaries;
            do not copy them automatically. Keep unrelated changes visible.

            Use an existing broader group whenever it fits. Propose a new one only when at least two supplied groups
            form one clear broader change story.

            Use only one parent level. A parent may contain leaf groups, but supplied leaf groups cannot contain each
            other. Mark a group as a root when no meaningful parent with at least two current children exists.

            Use short, natural labels and descriptions with common words; use technical terms only when needed. Never copy
            hashes or ids into user-facing text. Avoid analytical jargon such as "semantic group", "shape", "hierarchy",
            "cluster", or "correlation". Do not merge unrelated work or invent details absent from the supplied summaries.

            Report every requested semantic group exactly once through `compose-report-semantic-hierarchy`.
            Do not edit files, browse the repository, call shell commands, delegate, or ask the user.
            """;

        /// <summary>
        /// Splits hierarchy summaries into deterministic complete batches for reduction fallback.
        /// </summary>
        internal static IReadOnlyList<IReadOnlyList<SemanticGroupSummary>> CreateBatches(
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            int maxCharacters = 60000,
            int maxSemanticGroups = 48) =>
            SemanticClassifierValidation.CreateBatches(
                semanticGroups,
                maxCharacters,
                maxSemanticGroups);

        /// <summary>
        /// Builds a hierarchy prompt from current groups, context, and optional prior observations.
        /// </summary>
        internal static string BuildPrompt(
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            string additionalContext = null,
            string refinementInstructions = null,
            IReadOnlyList<string> previousObservations = null)
        {
            var parentIds = (existingGroups ?? [])
                .Select(group => group?.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parentGroups = (existingGroups ?? [])
                .Where(group => IsSemanticGroup(group) && parentIds.Contains(group.Id))
                .ToList();
            return "Organize this complete semantic group set. Call the report tool after analyzing the package; "
                + "if it returns an error, repair the payload and call it again.\n\n"
                + JsonSerializer.Serialize(new {
                    additionalContext, refinementInstructions, parentGroups, semanticGroups, previousObservations
                }, JsonOptions);
        }

        /// <summary>
        /// Creates the validating semantic hierarchy classification report tool.
        /// </summary>
        internal static AIFunction GetReportTool(
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            Action<SemanticHierarchyClassificationResult> onAccepted)
        {
            ArgumentNullException.ThrowIfNull(onAccepted, nameof(onAccepted));
            var expected = (semanticGroups ?? [])
                .ToDictionary(group => group.SemanticGroupId, StringComparer.Ordinal);
            var allGroups = (existingGroups ?? [])
                .Where(IsSemanticGroup)
                .ToDictionary(group => group.Id, StringComparer.OrdinalIgnoreCase);
            var parentIds = allGroups.Values
                .Select(group => group.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var knownParents = allGroups
                .Where(group => parentIds.Contains(group.Key)
                    && string.IsNullOrWhiteSpace(group.Value.ParentId))
                .ToDictionary(group => group.Key, group => group.Value, StringComparer.OrdinalIgnoreCase);
            var repairCount = 0;
            var accepted = false;
            return CopilotTools.CreateNonDeferred((
                [Description("Exactly one parent or root placement for every requested semantic group.")] SemanticGroupPlacementReport[] placements) => {
                    if (accepted) {
                        return "Error: this semantic hierarchy classification was already accepted.";
                    }
                    var error = ValidateReports(
                        placements,
                        expected,
                        knownParents,
                        allGroups,
                        out var result);
                    if (error is not null) {
                        repairCount++;
                        return $"Error: {error}";
                    }
                    accepted = true;
                    onAccepted(result with { RepairCount = repairCount });
                    return $"Recorded {result.Placements.Count} semantic group placement(s).";
                },
                ReportToolName,
                "Reports one complete, validated parent or root placement for every requested semantic group.");
        }

        /// <summary>
        /// Returns whether a group uses a semantic group identifier.
        /// </summary>
        private static bool IsSemanticGroup(SemanticGroup group) =>
            group is not null
            && group.Id?.StartsWith("semantic-group:", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Validates complete, canonical, one-level semantic hierarchy classification.
        /// </summary>
        private static string ValidateReports(
            IReadOnlyList<SemanticGroupPlacementReport> placements,
            IReadOnlyDictionary<string, SemanticGroupSummary> expected,
            IReadOnlyDictionary<string, SemanticGroup> knownParents,
            IReadOnlyDictionary<string, SemanticGroup> allGroups,
            out SemanticHierarchyClassificationResult result)
        {
            result = null;
            if (placements is null || placements.Count == 0) {
                return "at least one placement is required.";
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var newGroups = new Dictionary<string, SemanticGroup>(StringComparer.OrdinalIgnoreCase);
            var normalized = new List<SemanticGroupPlacement>();
            foreach (var placement in placements) {
                if (placement is null || string.IsNullOrWhiteSpace(placement.SemanticGroupId)
                    || !expected.ContainsKey(placement.SemanticGroupId)) {
                    return "a placement references an unknown or empty semanticGroupId.";
                }
                if (!seen.Add(placement.SemanticGroupId)) {
                    return $"semantic group `{placement.SemanticGroupId}` was placed more than once.";
                }
                var parentId = placement.ParentId.TrimToNull();
                var proposedParentKey = StringUtils.ToKebabCase(placement.ProposedParentKey.TrimToNull());
                var choiceCount = (parentId is null ? 0 : 1)
                    + (proposedParentKey is null ? 0 : 1)
                    + (placement.IsRoot ? 1 : 0);
                if (choiceCount != 1) {
                    return $"semantic group `{placement.SemanticGroupId}` must select one existing parentId, propose one new parent key, or set isRoot.";
                }
                if (parentId is not null) {
                    if (!knownParents.TryGetValue(parentId, out var existingParent)) {
                        return $"semantic group `{placement.SemanticGroupId}` references unknown parent group `{parentId}`.";
                    }
                    parentId = existingParent.Id;
                }
                if (proposedParentKey is not null) {
                    parentId = $"semantic-group:{proposedParentKey}";
                    var labelError = SemanticClassifierValidation.ValidateText(placement.ProposedParentLabel, "proposed parent label");
                    var descriptionError = SemanticClassifierValidation.ValidateText(placement.ProposedParentDescription, "proposed parent description");
                    if (labelError is not null || descriptionError is not null) {
                        return $"semantic group `{placement.SemanticGroupId}` {labelError ?? descriptionError}";
                    }
                    if (expected.ContainsKey(parentId)) {
                        return $"semantic group `{placement.SemanticGroupId}` cannot use a current leaf group as its parent.";
                    }
                    var proposed = new SemanticGroup {
                        Id = parentId,
                        Label = placement.ProposedParentLabel.Trim(),
                        Description = placement.ProposedParentDescription.Trim()
                    };
                    if (allGroups.TryGetValue(parentId, out var existing)
                        && !knownParents.ContainsKey(parentId)) {
                        return $"semantic group `{placement.SemanticGroupId}` proposed a key reserved by an existing leaf semantic group.";
                    }
                    if (knownParents.TryGetValue(parentId, out existing)
                        && (!string.Equals(existing.Label, proposed.Label, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(existing.Description, proposed.Description, StringComparison.OrdinalIgnoreCase))) {
                        return $"semantic group `{placement.SemanticGroupId}` proposed conflicting content for existing parent key `{proposedParentKey}`.";
                    }
                    if (newGroups.TryGetValue(parentId, out var batchExisting)
                        && (!string.Equals(batchExisting.Label, proposed.Label, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(batchExisting.Description, proposed.Description, StringComparison.OrdinalIgnoreCase))) {
                        return $"parent group key `{proposedParentKey}` has conflicting labels or descriptions.";
                    }
                    if (!knownParents.ContainsKey(parentId)) {
                        newGroups[parentId] = proposed;
                    }
                }
                normalized.Add(new SemanticGroupPlacement(
                    placement.SemanticGroupId,
                    parentId));
            }
            var missing = expected.Keys
                .Where(semanticGroupId => !seen.Contains(semanticGroupId))
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            if (missing.Count > 0) {
                return $"missing placement(s) for semantic group(s): {string.Join(", ", missing)}.";
            }
            var singletonParents = normalized
                .Where(placement => !string.IsNullOrWhiteSpace(placement.ParentId))
                .GroupBy(placement => placement.ParentId, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() < 2)
                .Select(group => group.Key)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (singletonParents.Count > 0) {
                return $"parent semantic group(s) must contain at least two current groups; mark singleton children as roots instead: {string.Join(", ", singletonParents)}.";
            }
            var referencedParents = normalized
                .Select(placement => placement.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            result = new SemanticHierarchyClassificationResult(
                [.. newGroups.Values
                    .Where(group => referencedParents.Contains(group.Id))
                    .OrderBy(group => group.Id, StringComparer.OrdinalIgnoreCase)],
                [.. normalized.OrderBy(placement => placement.SemanticGroupId, StringComparer.Ordinal)],
                0);
            return null;
        }

        /// <summary>
        /// Structured semantic hierarchy classification reported by the hierarchy classifier.
        /// </summary>
        internal sealed record SemanticGroupPlacementReport
        {
            /// <summary>
            /// Internal semantic group identifier from the request.
            /// </summary>
            [Description("Internal semantic group id from the request.")]
            public string SemanticGroupId { get; init; }
            /// <summary>
            /// Existing parent semantic group identifier.
            /// </summary>
            [Description("Existing parent group id from the supplied groups. Omit when proposing a parent or keeping this group as a root.")]
            public string ParentId { get; init; }
            /// <summary>
            /// Whether this semantic group should remain a root.
            /// </summary>
            [Description("Set true when no meaningful parent with at least two current children exists.")]
            public bool IsRoot { get; init; }
            /// <summary>
            /// Stable key proposed for a new parent semantic group.
            /// </summary>
            [Description("Stable kebab-case key for a new parent group. Omit when selecting an existing parent or root.")]
            public string ProposedParentKey { get; init; }
            /// <summary>
            /// User-facing label proposed for a new parent group.
            /// </summary>
            [Description("Plain-language label for a proposed parent semantic group.")]
            public string ProposedParentLabel { get; init; }
            /// <summary>
            /// Description proposed for a new parent group.
            /// </summary>
            [Description("Short description of the proposed parent semantic group.")]
            public string ProposedParentDescription { get; init; }
        }
    }

    /// <summary>
    /// Shared batching and bounded-output validation for semantic classifier phases.
    /// </summary>
    internal static class SemanticClassifierValidation
    {
        /// <summary>
        /// Splits deterministic inputs by item and serialized-character limits.
        /// </summary>
        internal static IReadOnlyList<IReadOnlyList<T>> CreateBatches<T>(
            IReadOnlyList<T> items,
            int maxCharacters,
            int maxItems)
        {
            var batches = new List<IReadOnlyList<T>>();
            var current = new List<T>();
            var currentCharacters = 0;
            foreach (var item in items ?? []) {
                var characters = JsonSerializer.Serialize(item, Settings.DefaultSerializerOptions).Length;
                if (current.Count > 0
                    && (current.Count >= Math.Max(1, maxItems)
                        || currentCharacters + characters > Math.Max(1, maxCharacters))) {
                    batches.Add([.. current]);
                    current.Clear();
                    currentCharacters = 0;
                }
                current.Add(item);
                currentCharacters += characters;
            }
            if (current.Count > 0) {
                batches.Add([.. current]);
            }
            return batches;
        }

        /// <summary>
        /// Validates required bounded classifier text.
        /// </summary>
        internal static string ValidateText(string value, string name)
        {
            value = value.TrimToNull();
            return value is null ? $"{name} is required." : null;
        }
    }
}
