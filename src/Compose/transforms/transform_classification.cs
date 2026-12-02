////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_classification.cs
//
//  Abstract:
//      Transform semantic classification planning, lifecycle, and event instrumentation.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Transforms
{
    /// <summary>
    /// Durable state of the latest transform-wide semantic classification pass.
    /// </summary>
    internal sealed record TransformSemanticClassificationState
    {
        /// <summary>
        /// Classification covered every current edit group.
        /// </summary>
        internal const string Completed = "completed";
        /// <summary>
        /// Classification retained only valid partial results.
        /// </summary>
        internal const string Partial = "partial";

        /// <summary>
        /// Current classification lifecycle status.
        /// </summary>
        public string Status { get; init; }
        /// <summary>
        /// Transform iteration that produced this state.
        /// </summary>
        public long? IterationId { get; init; }
        /// <summary>
        /// Hash of the complete current input set.
        /// </summary>
        public string InputHash { get; init; }
        /// <summary>
        /// Hash of the complete current semantic group summary set.
        /// </summary>
        public string HierarchyInputHash { get; init; }
        /// <summary>
        /// Current edit-group count.
        /// </summary>
        public int EditGroupCount { get; init; }
        /// <summary>
        /// Current edit-group classification count.
        /// </summary>
        public int ClassifiedEditGroupCount { get; init; }
        /// <summary>
        /// Current active semantic group count.
        /// </summary>
        public int SemanticGroupCount { get; init; }
        /// <summary>
        /// Terminal partial-state reason.
        /// </summary>
        public string Reason { get; init; }
        /// <summary>
        /// Time the pass started.
        /// </summary>
        public DateTimeOffset? StartedAt { get; init; }
        /// <summary>
        /// Time the pass completed.
        /// </summary>
        public DateTimeOffset? CompletedAt { get; init; }
    }

    /// <summary>
    /// Canonical persisted semantic classification projection.
    /// </summary>
    /// <param name="State">Latest pass state.</param>
    /// <param name="Groups">Persisted semantic groups.</param>
    /// <param name="Classifications">Persisted edit-group classifications.</param>
    internal sealed record TransformSemanticClassificationSnapshot(
        TransformSemanticClassificationState State,
        IReadOnlyList<SemanticGroup> Groups,
        IReadOnlyList<SemanticClassification> Classifications);

    /// <summary>
    /// Dirty and carried semantic classification inputs for one transform pass.
    /// </summary>
    /// <param name="InputHash">Complete pass input hash.</param>
    /// <param name="ExistingGroups">Current reusable semantic groups.</param>
    /// <param name="EditGroups">All current edit-group inputs.</param>
    /// <param name="DirtyEditGroups">Edit groups requiring model classification.</param>
    /// <param name="CarriedClassifications">Unchanged classifications reused without a model call.</param>
    internal sealed record TransformSemanticGroupPlan(
        string InputHash,
        IReadOnlyList<SemanticGroup> ExistingGroups,
        IReadOnlyList<SemanticGroupContext> EditGroups,
        IReadOnlyList<SemanticGroupContext> DirtyEditGroups,
        IReadOnlyList<SemanticClassification> CarriedClassifications);

    /// <summary>
    /// Current compact semantic group hierarchy inputs for one transform pass.
    /// </summary>
    /// <param name="InputHash">Complete semantic group summary-set hash.</param>
    /// <param name="ExistingGroups">Current reusable semantic groups.</param>
    /// <param name="SemanticGroups">All active semantic group summaries.</param>
    /// <param name="RequiresClassification">Whether the complete group set requires a fresh hierarchy classification pass.</param>
    internal sealed record TransformSemanticHierarchyPlan(
        string InputHash,
        IReadOnlyList<SemanticGroup> ExistingGroups,
        IReadOnlyList<SemanticGroupSummary> SemanticGroups,
        bool RequiresClassification);

    /// <summary>
    /// Builds stable transform-wide semantic classifier inputs from current mechanical and review facts.
    /// </summary>
    internal static class TransformSemanticGroupPlanner
    {
        /// <summary>
        /// Maximum representative edits included in one edit-group prompt.
        /// </summary>
        private const int RepresentativeLimit = 5;

        /// <summary>
        /// Builds current groups, per-group hashes, dirty inputs, and carried classifications.
        /// </summary>
        internal static TransformSemanticGroupPlan Build(
            Transform transform,
            IReadOnlyList<EditGroup> editGroups,
            TransformCorrelationReport correlation,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            IReadOnlyList<SemanticEvidenceSummary> evidenceSummaries,
            TransformSemanticClassificationSnapshot previous,
            TransformReviewRefinementContext refinementContext = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            editGroups ??= [];
            correlation ??= new TransformCorrelationReport([], []);
            currentDiffs ??= [];
            evidenceSummaries ??= [];
            var patterns = transform.LoadTransformPatterns()
                .Where(pattern => pattern is not null && !string.IsNullOrWhiteSpace(pattern.Id))
                .ToDictionary(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase);
            var previousClassifications = (previous?.Classifications ?? [])
                .Where(classification => !string.IsNullOrWhiteSpace(classification?.EditGroupId))
                .ToDictionary(classification => classification.EditGroupId, StringComparer.Ordinal);
            var existingGroups = SelectReachableGroups(
                NormalizeGroups(previous?.Groups),
                previousClassifications.Values);
            var parentIds = existingGroups
                .Select(group => group.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var leafIds = existingGroups
                .Where(group => !parentIds.Contains(group.Id))
                .Select(group => group.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var representativeIndex = BuildRepresentativeIndex(
                currentDiffs,
                editGroups);
            var additionalContext = transform.LoadAnalysisContext(refinementContext);
            var refinementInstructions = refinementContext?.Instructions;
            var inputs = editGroups
                .Where(editGroup => editGroup is not null && !string.IsNullOrWhiteSpace(editGroup.Id))
                .Where(editGroup => !IsFullyMechanicalEditGroup(editGroup, correlation))
                .OrderByDescending(editGroup => editGroup.Edits?.Count ?? 0)
                .ThenBy(editGroup => editGroup.Id, StringComparer.Ordinal)
                .Select(editGroup => BuildEditGroupInput(
                    editGroup, correlation, evidenceSummaries, patterns, representativeIndex, additionalContext, refinementInstructions))
                .ToList();
            var carried = inputs
                .Where(input => previousClassifications.TryGetValue(input.EditGroupId, out var classification)
                    && string.Equals(classification.InputHash, input.InputHash, StringComparison.Ordinal)
                    && leafIds.Contains(classification.SemanticGroupId))
                .Select(input => previousClassifications[input.EditGroupId])
                .ToList();
            var carriedIds = carried.Select(classification => classification.EditGroupId).ToHashSet(StringComparer.Ordinal);
            var dirty = inputs.Where(input => !carriedIds.Contains(input.EditGroupId)).ToList();
            return new TransformSemanticGroupPlan(
                HashUtils.GetHash(string.Join("\n", inputs.Select(input => $"{input.EditGroupId}:{input.InputHash}"))),
                existingGroups,
                inputs,
                dirty,
                carried);
        }

        /// <summary>
        /// Selects one source example for every current mechanical edit group.
        /// </summary>
        internal static IReadOnlyDictionary<string, RepresentativeEdit> BuildRepresentativeExamples(
            IReadOnlyList<EditGroup> editGroups,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            var representativeIndex = BuildRepresentativeIndex(currentDiffs, editGroups);
            return (editGroups ?? [])
                .Where(editGroup => editGroup is not null && !string.IsNullOrWhiteSpace(editGroup.Id))
                .Select(editGroup => {
                    var representatives = BuildRepresentatives(editGroup, representativeIndex);
                    return (
                        editGroup.Id,
                        Example: representatives.Count == 0 ? null : representatives[0]);
                })
                .Where(entry => entry.Example is not null)
                .ToDictionary(entry => entry.Id, entry => entry.Example, StringComparer.Ordinal);
        }

        /// <summary>
        /// Returns whether every edit occurrence in the group is covered by neutral Compose-owned built-in evidence.
        /// </summary>
        private static bool IsFullyMechanicalEditGroup(EditGroup editGroup, TransformCorrelationReport correlation)
        {
            var edits = editGroup?.Edits ?? [];
            if (edits.Count == 0) {
                return false;
            }
            var mechanicalEdits = (correlation?.Edges ?? [])
                .Where(TransformEvidenceKinds.IsBuiltInPatternEdge)
                .Where(edge => string.Equals(edge.EditGroupId, editGroup.Id, StringComparison.Ordinal))
                .Select(edge => string.Join('\u001f', edge.TargetId, edge.EditKey))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return edits.All(edit => mechanicalEdits.Contains(string.Join('\u001f', edit.ScopeId, edit.EditKey)));
        }

        /// <summary>
        /// Projects current accepted issue and pattern review explanations onto correlated edit groups.
        /// </summary>
        internal static IReadOnlyList<SemanticEvidenceSummary> BuildEvidenceSummaries(
            TransformCorrelationReport correlation,
            IReadOnlyList<TargetExecutionSnapshot> targetSnapshots,
            IReadOnlyList<TransformEvidenceAssessment> assessments)
        {
            var snapshotsByTarget = (targetSnapshots ?? [])
                .Where(snapshot => snapshot is not null && !string.IsNullOrWhiteSpace(snapshot.TargetId))
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var assessmentsByTarget = (assessments ?? [])
                .Where(assessment => assessment is not null && !string.IsNullOrWhiteSpace(assessment.TargetId))
                .ToDictionary(assessment => assessment.TargetId, StringComparer.OrdinalIgnoreCase);
            var summaries = new List<SemanticEvidenceSummary>();
            foreach (var edge in correlation?.Edges ?? []) {
                if (string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.OrdinalIgnoreCase)
                    && snapshotsByTarget.TryGetValue(edge.TargetId, out var snapshot)) {
                    var row = (snapshot.IssueEvidenceCapture?.Rows ?? []).FirstOrDefault(candidate =>
                        string.Equals(candidate.IssueId, edge.EvidenceId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(candidate.Fingerprint, edge.EvidenceId, StringComparison.OrdinalIgnoreCase));
                    if (row is not null) {
                        summaries.Add(new SemanticEvidenceSummary(
                            edge.EditGroupId,
                            TransformEvidenceKinds.Issue,
                            edge.EvidenceId,
                            row.Status,
                            row.ReviewExplanation.TrimToNull() ?? row.Reason.TrimToNull()));
                    }
                    continue;
                }
                if (!string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Pattern, StringComparison.OrdinalIgnoreCase)
                    || !assessmentsByTarget.TryGetValue(edge.TargetId, out var assessment)) {
                    continue;
                }
                var requirementIds = (assessment.Requirements ?? [])
                    .Where(requirement => string.Equals(requirement.PatternId, edge.EvidenceId, StringComparison.OrdinalIgnoreCase))
                    .Select(requirement => requirement.RequirementId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var claim in (assessment.ReviewClaims ?? []).Where(claim =>
                    string.Equals(claim.ValidationStatus, TransformReviewClaimValidationStatuses.Accepted, StringComparison.OrdinalIgnoreCase)
                    && (claim.RequirementIds ?? [claim.RequirementId]).Any(requirementIds.Contains))) {
                    summaries.Add(new SemanticEvidenceSummary(
                        edge.EditGroupId,
                        TransformEvidenceKinds.Pattern,
                        edge.EvidenceId,
                        claim.Status,
                        claim.Rationale.TrimToNull()));
                }
            }
            return [.. summaries
                .Where(summary => !string.IsNullOrWhiteSpace(summary.Status)
                    || !string.IsNullOrWhiteSpace(summary.Explanation))
                .DistinctBy(summary => (summary.EditGroupId, summary.Kind, summary.Id, summary.Status, summary.Explanation))
                .OrderBy(summary => summary.EditGroupId, StringComparer.Ordinal)
                .ThenBy(summary => summary.Kind, StringComparer.Ordinal)
                .ThenBy(summary => summary.Id, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Builds one compact edit-group input and hashes its evidence and additional context.
        /// </summary>
        private static SemanticGroupContext BuildEditGroupInput(
            EditGroup editGroup,
            TransformCorrelationReport correlation,
            IReadOnlyList<SemanticEvidenceSummary> evidenceSummaries,
            IReadOnlyDictionary<string, ChangePattern> patterns,
            IReadOnlyDictionary<string, EditRegion> representativeIndex,
            string additionalContext,
            string refinementInstructions)
        {
            var edges = (correlation.Edges ?? [])
                .Where(edge => string.Equals(edge.EditGroupId, editGroup.Id, StringComparison.Ordinal))
                .ToList();
            var candidates = edges
                .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Pattern, StringComparison.OrdinalIgnoreCase)
                    && patterns.ContainsKey(edge.EvidenceId))
                .GroupBy(edge => edge.EvidenceId, StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var pattern = patterns[group.Key];
                    return new PatternEvidenceCandidate(
                        pattern.Id,
                        pattern.Title,
                        pattern.Description,
                        pattern.PatternRole,
                        [.. group
                            .Select(edge => edge.EvidenceRole)
                            .Where(role => !string.IsNullOrWhiteSpace(role))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(role => role, StringComparer.OrdinalIgnoreCase)]);
                })
                .OrderBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var summaries = evidenceSummaries
                .Where(summary => string.Equals(summary.EditGroupId, editGroup.Id, StringComparison.Ordinal))
                .DistinctBy(summary => (summary.Kind, summary.Id, summary.Status, summary.Explanation))
                .OrderBy(summary => summary.Kind, StringComparer.Ordinal)
                .ThenBy(summary => summary.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var allRepresentatives = BuildRepresentatives(editGroup, representativeIndex);
            var representatives = SelectDiverseRepresentatives(allRepresentatives, RepresentativeLimit);
            var editCount = editGroup.Edits?.Count ?? 0;
            var fileCount = (editGroup.Edits ?? [])
                .Select(edit => edit.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var scopeCount = (editGroup.Edits ?? [])
                .Select(edit => edit.ScopeId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var findingCount = edges
                .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.OrdinalIgnoreCase))
                .Select(edge => edge.EvidenceId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var inputHash = HashUtils.GetHash(JsonSerializer.Serialize(new {
                additionalContext,
                refinementInstructions,
                editGroupId = editGroup.Id,
                editGroup.ShapeName,
                beforeShape = editGroup.BeforeShape,
                afterShape = editGroup.AfterShape,
                editCount,
                fileCount,
                scopeCount,
                findingCount,
                candidatePatterns = candidates,
                evidenceSummaries = summaries,
                representatives
            }, Settings.DefaultSerializerOptions));
            return new SemanticGroupContext {
                EditGroupId = editGroup.Id,
                ShapeName = editGroup.ShapeName,
                BeforeShape = editGroup.BeforeShape,
                AfterShape = editGroup.AfterShape,
                EditCount = editCount,
                FileCount = fileCount,
                ScopeCount = scopeCount,
                FindingCount = findingCount,
                InputHash = inputHash,
                CandidatePatterns = candidates,
                EvidenceSummaries = summaries,
                Representatives = representatives,
                OmittedRepresentativeCount = Math.Max(0, allRepresentatives.Count - representatives.Count),
                CompleteRepresentatives = allRepresentatives
            };
        }

        /// <summary>
        /// Selects deterministic representatives across distinct scopes and files before filling remaining capacity.
        /// </summary>
        internal static IReadOnlyList<RepresentativeEdit> SelectDiverseRepresentatives(
            IReadOnlyList<RepresentativeEdit> representatives,
            int limit)
        {
            representatives ??= [];
            limit = Math.Max(0, limit);
            var selected = new List<RepresentativeEdit>();
            var selectedItems = new HashSet<RepresentativeEdit>();
            foreach (var representative in representatives
                .DistinctBy(item => item.ScopeId, StringComparer.OrdinalIgnoreCase)) {
                Add(representative);
            }
            var selectedFiles = selected
                .Select(item => item.FilePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var representative in representatives.Where(item =>
                !selectedFiles.Contains(item.FilePath))) {
                if (Add(representative)) {
                    selectedFiles.Add(representative.FilePath);
                }
            }
            foreach (var representative in representatives) {
                Add(representative);
            }
            return selected;
            bool Add(RepresentativeEdit representative)
            {
                if (selected.Count >= limit || !selectedItems.Add(representative)) {
                    return false;
                }
                selected.Add(representative);
                return true;
            }
        }

        /// <summary>
        /// Selects deterministic representative regions for one edit group.
        /// </summary>
        private static IReadOnlyList<RepresentativeEdit> BuildRepresentatives(
            EditGroup editGroup,
            IReadOnlyDictionary<string, EditRegion> representativeIndex)
        {
            var result = new List<RepresentativeEdit>();
            foreach (var edit in (editGroup.Edits ?? [])
                .OrderBy(edit => edit.ScopeId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edit => edit.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edit => edit.Line)) {
                var key = CreateRepresentativeKey(edit.ScopeId, edit.FilePath, edit.EditKey);
                if (!representativeIndex.TryGetValue(key, out var region)) {
                    continue;
                }
                result.Add(new RepresentativeEdit(
                    edit.ScopeId,
                    edit.FilePath,
                    edit.Line,
                    string.Join("\n", region.RemovedLines),
                    string.Join("\n", region.AddedLines)));
            }
            return [.. result
                .DistinctBy(item => (item.ScopeId, item.FilePath, item.Line, item.Before, item.After))];
        }

        /// <summary>
        /// Parses current diffs once and indexes final regions by exact edit identity.
        /// </summary>
        private static IReadOnlyDictionary<string, EditRegion> BuildRepresentativeIndex(
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs,
            IReadOnlyList<EditGroup> editGroups)
        {
            var files = (currentDiffs ?? [])
                .Where(diff => diff is not null && !string.IsNullOrWhiteSpace(diff.RawPatch))
                .SelectMany(diff => UnifiedDiff.Parse(diff.RawPatch)
                    .Where(file => !string.IsNullOrWhiteSpace(file.Path))
                    .Select(file => (
                        diff.TargetId,
                        File: file)))
                .ToDictionary(
                    item => string.Join('\u001f', item.TargetId, item.File.Path),
                    item => item.File,
                    StringComparer.OrdinalIgnoreCase);
            return (editGroups ?? [])
                .SelectMany(group => group.Edits ?? [])
                .Select(edit => {
                    var fileKey = string.Join(
                        '\u001f',
                        edit.ScopeId,
                        edit.FilePath);
                    if (!files.TryGetValue(fileKey, out var file)) {
                        return default;
                    }
                    var hunk = file.Hunks.SingleOrDefault(item =>
                        item.Index == edit.HunkIndex);
                    return hunk is null
                        ? default
                        : (
                            Key: CreateRepresentativeKey(
                                edit.ScopeId,
                                edit.FilePath,
                                edit.EditKey),
                            Region: EditRegions.Project(
                                hunk,
                                edit.OldStart,
                                edit.OldCount,
                                edit.NewStart,
                                edit.NewCount));
                })
                .Where(item => item.Key is not null)
                .GroupBy(item => item.Key, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(item => item.Region).Single(),
                    StringComparer.Ordinal);
        }

        /// <summary>
        /// Creates the exact target/file/edit lookup key used for semantic representatives.
        /// </summary>
        private static string CreateRepresentativeKey(string targetId, string file, string editKey) =>
            string.Join('\u001f',
                targetId ?? string.Empty,
                PathUtils.NormalizePathToUnixStyle(file ?? string.Empty),
                editKey ?? string.Empty);

        /// <summary>
        /// Validates and orders persisted semantic groups.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> NormalizeGroups(
            IReadOnlyList<SemanticGroup> persisted)
        {
            var groups = new Dictionary<string, SemanticGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in persisted ?? []) {
                if (group is null || string.IsNullOrWhiteSpace(group.Id)) {
                    continue;
                }
                if (!group.Id.StartsWith("semantic-group:", StringComparison.OrdinalIgnoreCase)) {
                    throw new InvalidDataException(
                        $"Semantic group `{group.Id}` must use the `semantic-group:` identifier prefix.");
                }
                groups[group.Id] = group;
            }
            return [.. groups.Values
                .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Id, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Retains groups reachable from current classifications and their current parents.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> SelectReachableGroups(
            IReadOnlyList<SemanticGroup> groups,
            IEnumerable<SemanticClassification> classifications)
        {
            var byId = (groups ?? []).ToDictionary(group => group.Id, StringComparer.OrdinalIgnoreCase);
            var reachable = (classifications ?? [])
                .Select(classification => classification.SemanticGroupId)
                .Where(groupId => !string.IsNullOrWhiteSpace(groupId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var groupId in reachable.ToList()) {
                if (byId.TryGetValue(groupId, out var group)
                    && !string.IsNullOrWhiteSpace(group.ParentId)) {
                    reachable.Add(group.ParentId);
                }
            }
            return [.. byId.Values
                .Where(group => reachable.Contains(group.Id))
                .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Id, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>
    /// Builds compact transform-wide hierarchy inputs from current semantic groups.
    /// </summary>
    internal static class TransformSemanticHierarchyPlanner
    {
        /// <summary>
        /// Builds current semantic group summaries and decides whether the hierarchy can be reused.
        /// </summary>
        internal static TransformSemanticHierarchyPlan Build(
            TransformSemanticClassificationState previousState,
            IReadOnlyList<SemanticGroup> groups,
            IReadOnlyList<SemanticClassification> classifications,
            IReadOnlyList<SemanticGroupContext> editGroups,
            string additionalContext = null,
            string refinementInstructions = null)
        {
            groups ??= [];
            classifications ??= [];
            editGroups ??= [];
            var groupsById = groups
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .ToDictionary(group => group.Id, StringComparer.Ordinal);
            var editGroupsById = editGroups
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.EditGroupId))
                .ToDictionary(group => group.EditGroupId, StringComparer.Ordinal);
            var summaries = classifications
                .Where(classification => classification is not null
                    && !string.IsNullOrWhiteSpace(classification.SemanticGroupId)
                    && groupsById.ContainsKey(classification.SemanticGroupId)
                    && editGroupsById.ContainsKey(classification.EditGroupId))
                .GroupBy(classification => classification.SemanticGroupId, StringComparer.Ordinal)
                .Select(group => BuildSummary(
                    groupsById[group.Key],
                    [.. group],
                    editGroupsById))
                .OrderByDescending(summary => summary.EditCount)
                .ThenBy(summary => summary.SemanticGroupId, StringComparer.Ordinal)
                .ToList();
            var inputHash = HashUtils.GetHash(JsonSerializer.Serialize(
                new { additionalContext, refinementInstructions, summaries },
                Settings.DefaultSerializerOptions));
            var canReuse = string.Equals(
                    previousState?.Status,
                    TransformSemanticClassificationState.Completed,
                    StringComparison.Ordinal)
                && string.Equals(previousState?.HierarchyInputHash, inputHash, StringComparison.Ordinal)
                && IsCanonicalHierarchy(summaries, groupsById);
            return new TransformSemanticHierarchyPlan(
                inputHash,
                [.. groupsById.Values
                    .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(group => group.Id, StringComparer.OrdinalIgnoreCase)],
                summaries,
                summaries.Count > 0 && !canReuse);
        }

        /// <summary>
        /// Builds one compact semantic group summary and carry-forward hash.
        /// </summary>
        private static SemanticGroupSummary BuildSummary(
            SemanticGroup group,
            IReadOnlyList<SemanticClassification> classifications,
            IReadOnlyDictionary<string, SemanticGroupContext> editGroups)
        {
            var orderedClassifications = classifications
                .OrderByDescending(classification => editGroups[classification.EditGroupId].EditCount)
                .ThenBy(classification => classification.EditGroupId, StringComparer.Ordinal)
                .ToList();
            var editGroupCount = orderedClassifications.Count;
            var editCount = orderedClassifications.Sum(classification =>
                editGroups[classification.EditGroupId].EditCount);
            var representatives = orderedClassifications
                .Select(classification => new SemanticChangeSummary(
                    classification.ChangeLabel,
                    classification.Rationale))
                .ToList();
            return new SemanticGroupSummary {
                SemanticGroupId = group.Id,
                Label = group.Label,
                Description = group.Description,
                EditGroupCount = editGroupCount,
                EditCount = editCount,
                RepresentativeChanges = representatives
            };
        }

        /// <summary>
        /// Returns whether the active hierarchy is complete, collapsed, and one level deep.
        /// </summary>
        private static bool IsCanonicalHierarchy(
            IReadOnlyList<SemanticGroupSummary> summaries,
            IReadOnlyDictionary<string, SemanticGroup> groups)
        {
            var leafIds = summaries
                .Select(summary => summary.SemanticGroupId)
                .ToHashSet(StringComparer.Ordinal);
            var childrenByParent = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var leafId in leafIds) {
                if (!groups.TryGetValue(leafId, out var leaf)) {
                    return false;
                }
                var parentId = leaf.ParentId.TrimToNull();
                if (parentId is null) {
                    continue;
                }
                if (leafIds.Contains(parentId)
                    || !groups.TryGetValue(parentId, out var parent)
                    || !string.IsNullOrWhiteSpace(parent.ParentId)) {
                    return false;
                }
                childrenByParent[parentId] = childrenByParent.GetValueOrDefault(parentId) + 1;
            }
            return childrenByParent.Values.All(childCount => childCount >= 2);
        }
    }

    /// <summary>
    /// Runs the semantic group classifier with Transform event instrumentation.
    /// </summary>
    internal static class TransformSemanticGroupClassifierAgent
    {
        /// <summary>
        /// Runs one fresh no-browse classifier session for a bounded dirty edit-group batch.
        /// </summary>
        internal static async Task<SemanticGroupBatchResult> RunAsync(
            ICopilotSessionHost client,
            Transform transform,
            IReadOnlyList<SemanticGroupContext> editGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (editGroups is null || editGroups.Count == 0) {
                return new SemanticGroupBatchResult([], [], 0);
            }
            var models = await client.ListModelsAsync(cancellationToken);
            var budget = ContextBudget.Create(
                ContextMetricsTracker.Create(model, models).Snapshot());
            return await RunAdaptiveAsync(
                client,
                transform,
                editGroups,
                existingGroups,
                refinementContext,
                budget,
                model,
                reasoningEffort,
                eventSink,
                logger,
                cancellationToken);
        }

        /// <summary>
        /// Runs one batch directly or recursively splits it when model context cannot fit.
        /// </summary>
        private static async Task<SemanticGroupBatchResult> RunAdaptiveAsync(
            ICopilotSessionHost client,
            Transform transform,
            IReadOnlyList<SemanticGroupContext> editGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext,
            ContextBudget budget,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var prompt = SemanticGroupClassifier.BuildPrompt(
                editGroups, existingGroups, additionalContext: transform.LoadAnalysisContext(refinementContext),
                refinementInstructions: refinementContext?.Instructions,
                previousClassifications: refinementContext?.Grouping?.Classifications,
                previousObservations: refinementContext?.Observations);
            if (!budget.FitsConservatively(prompt)) {
                return await RunSplitAsync();
            }
            try {
                return await RunDirectAsync();
            }
            catch (ContextLimitExceededException) {
                return await RunSplitAsync();
            }
            async Task<SemanticGroupBatchResult> RunSplitAsync()
            {
                if (editGroups.Count <= 1) {
                    throw new SemanticGroupClassifierException(
                        $"Semantic group classifier context cannot fit edit group `{editGroups[0].EditGroupId}`.");
                }
                var split = editGroups.Count / 2;
                var first = await RunAdaptiveAsync(
                    client,
                    transform,
                    [.. editGroups.Take(split)],
                    existingGroups,
                    refinementContext,
                    budget,
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    cancellationToken);
                var expandedGroups = (existingGroups ?? [])
                    .Concat(first.NewGroups ?? [])
                    .DistinctBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var second = await RunAdaptiveAsync(
                    client,
                    transform,
                    [.. editGroups.Skip(split)],
                    expandedGroups,
                    refinementContext,
                    budget,
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    cancellationToken);
                return new SemanticGroupBatchResult(
                    [.. (first.NewGroups ?? [])
                        .Concat(second.NewGroups ?? [])
                        .DistinctBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(group => group.Id, StringComparer.OrdinalIgnoreCase)],
                    [.. (first.Classifications ?? [])
                        .Concat(second.Classifications ?? [])
                        .OrderBy(classification => classification.EditGroupId, StringComparer.Ordinal)],
                    first.RepairCount + second.RepairCount);
            }
            Task<SemanticGroupBatchResult> RunDirectAsync()
            {
                var completeContext = SemanticGroupClassifier.BuildCompleteContext(editGroups);
                var context = completeContext is null
                    ? ContextPackage.Inline(prompt)
                    : ContextPackage.WithCompleteContext(
                        prompt: prompt,
                        completeContext: completeContext,
                        contextLabel: "edit-group occurrence context",
                        contextDirectory: transform.ContextDirectory,
                        category: "semantic-classification",
                        filePrefix: "edit-group-occurrences",
                        mustRead: false,
                        attachmentInstruction: "Inspect this attachment when the inline representatives leave an edit group's semantic purpose ambiguous.");
                SemanticGroupBatchResult reported = null;
                return TransformReportSession.RunAsync(
                    client,
                    transform,
                    SemanticGroupClassifier.SystemPrompt,
                    context,
                    SemanticGroupClassifier.GetReportTool(editGroups, existingGroups, result => reported = result),
                    () => reported,
                    message => new SemanticGroupClassifierException(message),
                    TransformAgentPromptKinds.SemanticGroupClassifier,
                    "semantic_group_classifier",
                    "Semantic-group classifier",
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// Runs the semantic hierarchy classifier with Transform event instrumentation.
    /// </summary>
    internal static class TransformSemanticHierarchyClassifierAgent
    {
        /// <summary>
        /// Runs complete direct hierarchy classification or a recursive complete reduction when context cannot fit.
        /// </summary>
        internal static async Task<SemanticHierarchyClassificationResult> RunAsync(
            ICopilotSessionHost client,
            Transform transform,
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (semanticGroups is null || semanticGroups.Count == 0) {
                return new SemanticHierarchyClassificationResult([], [], 0);
            }
            var prompt = BuildPrompt(transform, semanticGroups, existingGroups, refinementContext);
            var models = await client.ListModelsAsync(cancellationToken);
            var budget = ContextBudget.Create(
                ContextMetricsTracker.Create(model, models).Snapshot());
            if (!budget.FitsConservatively(prompt)) {
                return await RunReducedAsync(
                    client,
                    transform,
                    semanticGroups,
                    existingGroups,
                    refinementContext,
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    Math.Max(1, Math.Min(60000, budget.AvailableTokens ?? 60000)),
                    cancellationToken);
            }
            try {
                return await RunDirectAsync(
                    client,
                    transform,
                    semanticGroups,
                    existingGroups,
                    refinementContext,
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    cancellationToken);
            }
            catch (ContextLimitExceededException) {
                return await RunReducedAsync(
                    client,
                    transform,
                    semanticGroups,
                    existingGroups,
                    refinementContext,
                    model,
                    reasoningEffort,
                    eventSink,
                    logger,
                    Math.Max(1, Math.Min(60000, budget.AvailableTokens ?? 60000)),
                    cancellationToken);
            }
        }

        /// <summary>
        /// Runs one fresh direct hierarchy-classifier session.
        /// </summary>
        private static Task<SemanticHierarchyClassificationResult> RunDirectAsync(
            ICopilotSessionHost client,
            Transform transform,
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            SemanticHierarchyClassificationResult reported = null;
            return TransformReportSession.RunAsync(
                client,
                transform,
                SemanticHierarchyClassifier.SystemPrompt,
                ContextPackage.Inline(
                    BuildPrompt(transform, semanticGroups, existingGroups, refinementContext)),
                SemanticHierarchyClassifier.GetReportTool(semanticGroups, existingGroups, result => reported = result),
                () => reported,
                message => new SemanticHierarchyClassifierException(message),
                TransformAgentPromptKinds.SemanticHierarchyClassifier,
                "semantic_hierarchy_classifier",
                "Semantic hierarchy classifier",
                model,
                reasoningEffort,
                eventSink,
                logger,
                cancellationToken);
        }

        /// <summary>
        /// Supplies the same guidance to direct and reduced hierarchy calls.
        /// </summary>
        private static string BuildPrompt(
            Transform transform,
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext) =>
            SemanticHierarchyClassifier.BuildPrompt(
                semanticGroups, existingGroups,
                additionalContext: transform.LoadAnalysisContext(refinementContext),
                refinementInstructions: refinementContext?.Instructions,
                previousObservations: refinementContext?.Observations);

        /// <summary>
        /// Recursively reduces complete hierarchy batches without dropping original leaf membership.
        /// </summary>
        private static async Task<SemanticHierarchyClassificationResult> RunReducedAsync(
            ICopilotSessionHost client,
            Transform transform,
            IReadOnlyList<SemanticGroupSummary> semanticGroups,
            IReadOnlyList<SemanticGroup> existingGroups,
            TransformReviewRefinementContext refinementContext,
            string model,
            ReasoningEffort? reasoningEffort,
            TransformEventSink eventSink,
            ILogger logger,
            int maxCharacters,
            CancellationToken cancellationToken)
        {
            var existingIds = (existingGroups ?? [])
                .Select(group => group.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<HierarchyCandidate> candidates = [.. semanticGroups.Select(group =>
                new HierarchyCandidate(
                    new SemanticGroup {
                        Id = group.SemanticGroupId,
                        Label = group.Label,
                        Description = group.Description
                    },
                    group,
                    [group.SemanticGroupId]))];
            var repairCount = 0;
            while (true) {
                cancellationToken.ThrowIfCancellationRequested();
                var batches = SemanticHierarchyClassifier.CreateBatches(
                    [.. candidates.Select(candidate => candidate.Summary)],
                    maxCharacters);
                if (batches.Count <= 1) {
                    SemanticHierarchyClassificationResult result;
                    try {
                        result = await RunDirectAsync(
                            client,
                            transform,
                            batches.Single(),
                            existingGroups,
                            refinementContext,
                            model,
                            reasoningEffort,
                            eventSink,
                            logger,
                            cancellationToken);
                    }
                    catch (ContextLimitExceededException) {
                        if (candidates.Count <= 1) {
                            throw new SemanticHierarchyClassifierException(
                                $"Semantic hierarchy context cannot fit group `{candidates[0].Summary.SemanticGroupId}`.");
                        }
                        maxCharacters = Math.Max(1, maxCharacters / 2);
                        continue;
                    }
                    repairCount += result.RepairCount;
                    return FinalizeCandidates(
                        CollapseCandidates(candidates, result, existingGroups),
                        existingIds,
                        repairCount);
                }
                var next = new List<HierarchyCandidate>();
                var retryWithSmallerBatches = false;
                foreach (var batch in batches) {
                    var batchIds = batch
                        .Select(group => group.SemanticGroupId)
                        .ToHashSet(StringComparer.Ordinal);
                    var batchCandidates = candidates
                        .Where(candidate => batchIds.Contains(candidate.Summary.SemanticGroupId))
                        .ToList();
                    SemanticHierarchyClassificationResult result;
                    try {
                        result = await RunDirectAsync(
                            client,
                            transform,
                            batch,
                            existingGroups,
                            refinementContext,
                            model,
                            reasoningEffort,
                            eventSink,
                            logger,
                            cancellationToken);
                    }
                    catch (ContextLimitExceededException) {
                        if (batch.Count <= 1) {
                            throw new SemanticHierarchyClassifierException(
                                $"Semantic hierarchy context cannot fit group `{batch[0].SemanticGroupId}`.");
                        }
                        maxCharacters = Math.Max(1, maxCharacters / 2);
                        retryWithSmallerBatches = true;
                        break;
                    }
                    repairCount += result.RepairCount;
                    next.AddRange(CollapseCandidates(batchCandidates, result, existingGroups));
                }
                if (retryWithSmallerBatches) {
                    continue;
                }
                next = MergeCandidates(next);
                if (next.Count >= candidates.Count) {
                    return FinalizeCandidates(next, existingIds, repairCount);
                }
                candidates = next;
            }
        }

        /// <summary>
        /// Merges same-id candidates proposed independently by sibling batches.
        /// </summary>
        private static List<HierarchyCandidate> MergeCandidates(
            IReadOnlyList<HierarchyCandidate> candidates)
        {
            var merged = new List<HierarchyCandidate>();
            foreach (var group in (candidates ?? [])
                .GroupBy(candidate => candidate.Group.Id, StringComparer.OrdinalIgnoreCase)) {
                var first = group.First();
                if (group.Any(candidate =>
                    !string.Equals(candidate.Group.Label, first.Group.Label, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(candidate.Group.Description, first.Group.Description, StringComparison.OrdinalIgnoreCase))) {
                    throw new SemanticHierarchyClassifierException(
                        $"Semantic hierarchy batches proposed conflicting content for group `{first.Group.Id}`.");
                }
                var members = group.ToList();
                merged.Add(new HierarchyCandidate(
                    first.Group,
                    new SemanticGroupSummary {
                        SemanticGroupId = first.Group.Id,
                        Label = first.Group.Label,
                        Description = first.Group.Description,
                        EditGroupCount = members.Sum(candidate => candidate.Summary.EditGroupCount),
                        EditCount = members.Sum(candidate => candidate.Summary.EditCount)
                    },
                    [.. members.SelectMany(candidate => candidate.LeafGroupIds)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(groupId => groupId, StringComparer.Ordinal)]));
            }
            return [.. merged
                .OrderByDescending(candidate => candidate.Summary.EditCount)
                .ThenBy(candidate => candidate.Summary.SemanticGroupId, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Collapses one accepted placement result into compact candidates with deterministic leaf membership.
        /// </summary>
        private static IReadOnlyList<HierarchyCandidate> CollapseCandidates(
            IReadOnlyList<HierarchyCandidate> candidates,
            SemanticHierarchyClassificationResult result,
            IReadOnlyList<SemanticGroup> existingGroups)
        {
            var candidatesById = candidates.ToDictionary(
                candidate => candidate.Summary.SemanticGroupId,
                StringComparer.Ordinal);
            var groupsById = (existingGroups ?? [])
                .Concat(result.NewGroups ?? [])
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .GroupBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var collapsed = new List<HierarchyCandidate>();
            foreach (var root in (result.Placements ?? [])
                .Where(placement => string.IsNullOrWhiteSpace(placement.ParentId))) {
                collapsed.Add(candidatesById[root.SemanticGroupId]);
            }
            foreach (var parentPlacements in (result.Placements ?? [])
                .Where(placement => !string.IsNullOrWhiteSpace(placement.ParentId))
                .GroupBy(placement => placement.ParentId, StringComparer.OrdinalIgnoreCase)) {
                if (!groupsById.TryGetValue(parentPlacements.Key, out var parent)) {
                    throw new InvalidDataException(
                        $"Hierarchy classifier returned unknown parent `{parentPlacements.Key}`.");
                }
                var members = parentPlacements
                    .Select(placement => candidatesById[placement.SemanticGroupId])
                    .ToList();
                collapsed.Add(new HierarchyCandidate(
                    parent,
                    new SemanticGroupSummary {
                        SemanticGroupId = parent.Id,
                        Label = parent.Label,
                        Description = parent.Description,
                        EditGroupCount = members.Sum(member => member.Summary.EditGroupCount),
                        EditCount = members.Sum(member => member.Summary.EditCount)
                    },
                    [.. members.SelectMany(member => member.LeafGroupIds)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(groupId => groupId, StringComparer.Ordinal)]));
            }
            return [.. collapsed
                .OrderByDescending(candidate => candidate.Summary.EditCount)
                .ThenBy(candidate => candidate.Summary.SemanticGroupId, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Expands final candidates into one placement for every original leaf group.
        /// </summary>
        private static SemanticHierarchyClassificationResult FinalizeCandidates(
            IReadOnlyList<HierarchyCandidate> candidates,
            IReadOnlySet<string> existingGroupIds,
            int repairCount)
        {
            var parentGroups = new List<SemanticGroup>();
            var placements = new List<SemanticGroupPlacement>();
            foreach (var candidate in candidates ?? []) {
                var parentId = candidate.LeafGroupIds.Count >= 2
                    ? candidate.Group.Id
                    : null;
                if (parentId is not null && !existingGroupIds.Contains(parentId)) {
                    parentGroups.Add(candidate.Group with { ParentId = null });
                }
                placements.AddRange(candidate.LeafGroupIds.Select(leafGroupId =>
                    new SemanticGroupPlacement(leafGroupId, parentId)));
            }
            return new SemanticHierarchyClassificationResult(
                [.. parentGroups
                    .DistinctBy(group => group.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group.Id, StringComparer.OrdinalIgnoreCase)],
                [.. placements.OrderBy(placement => placement.SemanticGroupId, StringComparer.Ordinal)],
                repairCount);
        }

        /// <summary>
        /// Compact transient hierarchy candidate with exact original leaf membership.
        /// </summary>
        private sealed record HierarchyCandidate(
            SemanticGroup Group,
            SemanticGroupSummary Summary,
            IReadOnlyList<string> LeafGroupIds);
    }

    /// <summary>
    /// Emits transform-wide semantic classification milestones.
    /// </summary>
    internal static class TransformSemanticClassificationEvents
    {
        /// <summary>
        /// Emits the successful transform-wide semantic classification milestone.
        /// </summary>
        internal static void EmitCompleted(
            TransformEventSink eventSink,
            Transform transform,
            TransformSemanticGroupPlan groupPlan,
            TransformSemanticHierarchyPlan hierarchyPlan,
            IReadOnlyList<SemanticClassification> classifications,
            IReadOnlyList<SemanticGroup> groups,
            int newGroupCount,
            int groupBatchCount,
            bool hierarchyClassified,
            int repairCount,
            string status = "completed",
            string reason = null)
        {
            var activeLeafIds = hierarchyPlan.SemanticGroups
                .Select(group => group.SemanticGroupId)
                .ToHashSet(StringComparer.Ordinal);
            var activeParentIds = (groups ?? [])
                .Where(group => activeLeafIds.Contains(group.Id))
                .Select(group => group.ParentId)
                .Where(parentId => !string.IsNullOrWhiteSpace(parentId))
                .ToHashSet(StringComparer.Ordinal);
            var synchronized = string.Equals(
                    status,
                    TransformSemanticClassificationState.Completed,
                    StringComparison.Ordinal)
                && groupPlan.DirtyEditGroups.Count == 0
                && groupBatchCount == 0
                && !hierarchyClassified;
            var eventStatus = synchronized ? "synchronized" : status;
            eventSink?.Emit(
                TransformEventKinds.Classification.Semantic.Completed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    Status = eventStatus,
                    Severity = string.Equals(
                            eventStatus,
                            TransformSemanticClassificationState.Completed,
                            StringComparison.Ordinal)
                        || string.Equals(eventStatus, "synchronized", StringComparison.Ordinal)
                        ? "info"
                        : "debug",
                    Summary = synchronized
                        ? "Semantic classification synchronized"
                        : string.Equals(
                            status,
                            TransformSemanticClassificationState.Completed,
                            StringComparison.Ordinal)
                            ? "Semantic classification completed"
                            : $"Semantic classification generation completed with status `{status}`.",
                    Reason = reason,
                    Attributes = new {
                        editGroupCount = groupPlan.EditGroups.Count,
                        dirtyEditGroupCount = groupPlan.DirtyEditGroups.Count,
                        carriedEditGroupCount = groupPlan.CarriedClassifications.Count,
                        classifiedEditGroupCount = classifications?.Count ?? 0,
                        semanticGroupCount = activeLeafIds.Count + activeParentIds.Count,
                        leafSemanticGroupCount = activeLeafIds.Count,
                        parentSemanticGroupCount = activeParentIds.Count,
                        newGroupCount,
                        groupBatchCount,
                        hierarchyClassified,
                        repairCount
                    }
                });
        }

        /// <summary>
        /// Emits the failed transform-wide semantic classification milestone.
        /// </summary>
        internal static void EmitFailed(
            TransformEventSink eventSink,
            Transform transform,
            TransformSemanticGroupPlan groupPlan,
            TransformSemanticHierarchyPlan hierarchyPlan,
            string phase,
            Exception exception)
        {
            eventSink?.Emit(
                TransformEventKinds.Classification.Semantic.Failed,
                new TransformEventEmitOptions {
                    IterationId = transform.QueueState?.IterationId,
                    Status = "failed",
                    Severity = "warning",
                    Summary = "Semantic classification could not classify every current change.",
                    Reason = exception?.Message,
                    Attributes = new {
                        phase,
                        editGroupCount = groupPlan?.EditGroups?.Count ?? 0,
                        dirtyEditGroupCount = groupPlan?.DirtyEditGroups?.Count ?? 0,
                        carriedEditGroupCount = groupPlan?.CarriedClassifications?.Count ?? 0,
                        semanticGroupCount = hierarchyPlan?.SemanticGroups?.Count ?? 0,
                        hierarchyRequiresOrganization = hierarchyPlan?.RequiresClassification ?? false,
                        exceptionType = exception?.GetType().Name
                    }
                });
        }
    }
}
