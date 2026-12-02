////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      edit_analysis.cs
//
//  Abstract:
//      Edit-region classification and deterministic grouping for changed source files.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.ChangeAnalysis
{
    /// <summary>
    /// Kind of change applied to a file.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileChangeKind
    {
        /// <summary>
        /// File was created.
        /// </summary>
        Created,
        /// <summary>
        /// Existing file content changed.
        /// </summary>
        Modified,
        /// <summary>
        /// File was deleted.
        /// </summary>
        Deleted,
        /// <summary>
        /// File moved to a new path.
        /// </summary>
        Renamed
    }

    /// <summary>
    /// Input for analyzing changes to a single file.
    /// </summary>
    internal sealed record FileChange
    {
        /// <summary>
        /// Path of the changed file in the workspace; the new path for renames.
        /// </summary>
        public string WorkspacePath { get; init; }

        /// <summary>
        /// Whether the file was created, modified, deleted, or renamed.
        /// </summary>
        public FileChangeKind ChangeKind { get; init; } = FileChangeKind.Modified;

        /// <summary>
        /// Unified diff describing the change from the old version to the new version.
        /// </summary>
        public string RawPatch { get; init; }

        /// <summary>
        /// Full file text for the new version described by <see cref="RawPatch"/>.
        /// Null when unavailable; empty for deleted files.
        /// </summary>
        public string AfterSourceText { get; init; }
    }

    /// <summary>
    /// Changed file with reconstructed source sides and classified edit regions.
    /// </summary>
    /// <param name="WorkspacePath">Current changed-file path in the analyzed workspace.</param>
    /// <param name="PatchPath">Canonical path from the unified patch.</param>
    /// <param name="Regions">Final classified edit regions.</param>
    /// <param name="BeforeSource">Reconstructed parsed source before the change.</param>
    /// <param name="AfterSource">Verified parsed source after the change.</param>
    internal sealed record ClassifiedFileChange(
        string WorkspacePath,
        string PatchPath,
        IReadOnlyList<ClassifiedEditRegion> Regions,
        CodeShapeSource BeforeSource,
        CodeShapeSource AfterSource);

    /// <summary>
    /// Reconstructs and classifies changed files from explicitly supplied source.
    /// </summary>
    internal static class FileChangeAnalyzer
    {
        /// <summary>
        /// Enumerates classified file changes from canonical patches and their after-source.
        /// </summary>
        /// <param name="fileChanges">Canonical file changes and source text to analyze, loaded one file at a time.</param>
        /// <returns>Classified changes in source order.</returns>
        internal static IEnumerable<ClassifiedFileChange> Analyze(
            IEnumerable<FileChange> fileChanges)
        {
            foreach (var fileChange in fileChanges ?? []) {
                if (fileChange is null || string.IsNullOrWhiteSpace(fileChange.RawPatch)) {
                    continue;
                }
                var diffFiles = UnifiedDiff.Parse(
                    fileChange.RawPatch);
                foreach (var diffFile in diffFiles) {
                    string beforeContent = null;
                    string afterContent = null;
                    CodeSyntaxTree beforeSyntax = null;
                    CodeSyntaxTree afterSyntax = null;
                    if (diffFiles.Count == 1
                        && TryReconstructSourcePair(
                            fileChange,
                            diffFile,
                            out beforeContent,
                            out afterContent)) {
                        beforeSyntax = CodeParsing.ParseFile(
                            diffFile.Path,
                            beforeContent);
                        afterSyntax = CodeParsing.ParseFile(
                            diffFile.Path,
                            afterContent,
                            beforeSyntax.Language) with {
                                FallbackReason = beforeSyntax.FallbackReason
                            };
                    }
                    var beforeSource = beforeSyntax is null
                        ? null
                        : new CodeShapeSource(
                            beforeSyntax,
                            beforeContent);
                    var afterSource = afterSyntax is null
                        ? null
                        : new CodeShapeSource(
                            afterSyntax,
                            afterContent);
                    yield return new ClassifiedFileChange(
                        fileChange.WorkspacePath,
                        diffFile.Path,
                        EditClassifier.ClassifyRegions(
                            diffFile.Path,
                            diffFile.Hunks,
                            before: beforeSource,
                            after: afterSource),
                        beforeSource,
                        afterSource);
                }
            }
        }

        /// <summary>
        /// Reconstructs and verifies normalized before and after source text for one patch.
        /// </summary>
        private static bool TryReconstructSourcePair(
            FileChange fileChange,
            UnifiedDiffFile diffFile,
            out string before,
            out string after)
        {
            if (fileChange.AfterSourceText is null) {
                before = null;
                after = null;
                return false;
            }
            return UnifiedDiff.TryReconstructSources(
                fileChange.AfterSourceText,
                fileChange.RawPatch,
                diffFile.Hunks,
                fileChange.ChangeKind is not FileChangeKind.Deleted,
                out before,
                out after);
        }
    }

    /// <summary>
    /// Contiguous derived edit region inside a canonical diff hunk.
    /// </summary>
    internal sealed record EditRegion
    {
        /// <summary>
        /// One-based canonical parent hunk index.
        /// </summary>
        internal int HunkIndex { get; init; }
        /// <summary>
        /// Old-side range start.
        /// </summary>
        internal int OldStart { get; init; }
        /// <summary>
        /// Old-side range length.
        /// </summary>
        internal int OldCount => RemovedLines.Count;
        /// <summary>
        /// New-side range start.
        /// </summary>
        internal int NewStart { get; init; }
        /// <summary>
        /// New-side range length.
        /// </summary>
        internal int NewCount => AddedLines.Count;
        /// <summary>
        /// Removed line text.
        /// </summary>
        internal IReadOnlyList<string> RemovedLines { get; init; } = [];
        /// <summary>
        /// Added line text.
        /// </summary>
        internal IReadOnlyList<string> AddedLines { get; init; } = [];
        /// <summary>
        /// Exact old-side changed lines.
        /// </summary>
        internal IReadOnlyList<int> RemovedLineNumbers { get; init; } = [];
        /// <summary>
        /// Exact new-side changed lines.
        /// </summary>
        internal IReadOnlyList<int> AddedLineNumbers { get; init; } = [];
        /// <summary>
        /// Nearest stable surrounding context.
        /// </summary>
        internal IReadOnlyList<string> IdentityContext { get; init; } = [];
    }

    /// <summary>
    /// Splits canonical diff hunks into deterministic textual edit regions.
    /// </summary>
    internal static class EditRegions
    {
        /// <summary>
        /// Creates final edit regions for one canonical hunk.
        /// </summary>
        /// <param name="hunk">Canonical parsed diff hunk.</param>
        /// <param name="workBudget">Optional maximum alignment work before retaining the original changed block.</param>
        /// <returns>Ordered edit regions that preserve the hunk's changed-line coverage.</returns>
        internal static IReadOnlyList<EditRegion> Create(
            UnifiedDiffHunk hunk,
            int? workBudget = null)
        {
            ArgumentNullException.ThrowIfNull(hunk);
            var blocks = CreateChangedBlocks(hunk);
            var regions = new List<EditRegion>();
            foreach (var block in blocks) {
                regions.AddRange(AlignBlock(block, hunk.Index, workBudget));
            }
            return regions;
        }

        /// <summary>
        /// Refines broad textual regions when both syntax trees expose the same complete source partitions.
        /// </summary>
        /// <param name="regions">Textual parent regions to refine.</param>
        /// <param name="before">Syntax tree before the change.</param>
        /// <param name="after">Syntax tree after the change.</param>
        /// <returns>Ordered refined regions, preserving parents whose syntax boundaries are unsafe.</returns>
        internal static IReadOnlyList<EditRegion> Refine(
            IReadOnlyList<EditRegion> regions,
            CodeSyntaxTree before,
            CodeSyntaxTree after)
        {
            if (before?.Root is null || after?.Root is null) {
                return regions ?? [];
            }
            var refined = new List<EditRegion>();
            foreach (var region in regions ?? []) {
                refined.AddRange(RefineRegion(
                    region,
                    before.Root,
                    after.Root));
            }
            return refined;
        }

        /// <summary>
        /// Projects one persisted edit range from its canonical parent hunk.
        /// </summary>
        /// <param name="hunk">Canonical parent hunk.</param>
        /// <param name="oldStart">Persisted old-side start.</param>
        /// <param name="oldCount">Persisted old-side length.</param>
        /// <param name="newStart">Persisted new-side start.</param>
        /// <param name="newCount">Persisted new-side length.</param>
        /// <returns>Region text and exact changed lines projected from the canonical hunk.</returns>
        internal static EditRegion Project(
            UnifiedDiffHunk hunk,
            int oldStart,
            int oldCount,
            int newStart,
            int newCount)
        {
            ArgumentNullException.ThrowIfNull(hunk);
            var removed = hunk.RemovedLineNumbers
                .Select((line, index) => (
                    Line: line,
                    Text: hunk.RemovedLines[index]))
                .Where(item => item.Line >= oldStart
                    && item.Line < oldStart + oldCount)
                .ToList();
            var added = hunk.AddedLineNumbers
                .Select((line, index) => (
                    Line: line,
                    Text: hunk.AddedLines[index]))
                .Where(item => item.Line >= newStart
                    && item.Line < newStart + newCount)
                .ToList();
            return new EditRegion {
                HunkIndex = hunk.Index,
                OldStart = oldStart,
                NewStart = newStart,
                RemovedLines = [.. removed.Select(item => item.Text)],
                AddedLines = [.. added.Select(item => item.Text)],
                RemovedLineNumbers = [.. removed.Select(item => item.Line)],
                AddedLineNumbers = [.. added.Select(item => item.Line)]
            };
        }

        /// <summary>
        /// Refines one region or preserves it when syntax boundaries are incomplete or ambiguous.
        /// </summary>
        private static IReadOnlyList<EditRegion> RefineRegion(
            EditRegion region,
            CodeSyntaxNode before,
            CodeSyntaxNode after)
        {
            if (region is null || region.OldCount == 0 || region.NewCount == 0) {
                return region is null ? [] : [region];
            }
            if (ShouldRetainChangedParent(
                region,
                before,
                after)) {
                return [region];
            }
            var oldRanges = FindSyntaxPartitions(
                before,
                region.OldStart,
                region.OldCount);
            var newRanges = FindSyntaxPartitions(
                after,
                region.NewStart,
                region.NewCount);
            if (!IsCompletePartition(oldRanges, region.OldStart, region.OldCount)
                || !IsCompletePartition(newRanges, region.NewStart, region.NewCount)) {
                return [region];
            }
            if (oldRanges.Any(range => range.Identity is not null)
                || newRanges.Any(range => range.Identity is not null)) {
                return TryRefineByOwnerIdentity(
                    region,
                    oldRanges,
                    newRanges,
                    out var ownerRegions)
                        ? ownerRegions
                        : [region];
            }
            if (oldRanges.Count <= 1
                || oldRanges.Count != newRanges.Count
                || !oldRanges.Select(range => range.Shape).SequenceEqual(
                    newRanges.Select(range => range.Shape),
                    StringComparer.Ordinal)) {
                return [region];
            }
            return [.. oldRanges.Select((oldRange, index) =>
                CreateRefinedRegion(region, oldRange, newRanges[index]))];
        }

        /// <summary>
        /// Retains a region when the changed block touches the boundary of the same containing construct.
        /// </summary>
        private static bool ShouldRetainChangedParent(
            EditRegion region,
            CodeSyntaxNode before,
            CodeSyntaxNode after)
        {
            var oldNode = CodeSyntaxRanges.FindSmallestContainingNode(
                before,
                region.OldStart,
                region.OldStart + region.OldCount - 1);
            var newNode = CodeSyntaxRanges.FindSmallestContainingNode(
                after,
                region.NewStart,
                region.NewStart + region.NewCount - 1);
            if (oldNode is null
                || newNode is null
                || oldNode.Category != newNode.Category
                || !string.Equals(
                    oldNode.Type,
                    newNode.Type,
                    StringComparison.Ordinal)) {
                return false;
            }
            return (oldNode.Start.Row == region.OldStart
                    && newNode.Start.Row == region.NewStart)
                || (CodeSyntaxRanges.InclusiveEndRow(oldNode) == region.OldStart + region.OldCount - 1
                    && CodeSyntaxRanges.InclusiveEndRow(newNode) == region.NewStart + region.NewCount - 1);
        }

        /// <summary>
        /// Finds maximal child nodes fully contained by one changed source range.
        /// </summary>
        private static IReadOnlyList<SyntaxPartition> FindSyntaxPartitions(
            CodeSyntaxNode root,
            int start,
            int count)
        {
            return [.. CodeSyntaxRanges
                .SelectMaximalContainedNodes(
                    root,
                    start,
                    start + count - 1)
                .Select(node => new SyntaxPartition(
                    node.Start.Row,
                    CodeSyntaxRanges.InclusiveEndRow(node),
                    $"{node.Category}:{node.Type}",
                    CodeSyntaxIdentities.Describe(node)?.Key))
                .GroupBy(partition => (
                    partition.Start,
                    partition.End))
                .Select(group => new SyntaxPartition(
                    group.Key.Start,
                    group.Key.End,
                    string.Join(
                        "|",
                        group.Select(partition => partition.Shape)),
                    SingleIdentity(group)))
                .OrderBy(partition => partition.Start)
                .ThenBy(partition => partition.End)];
        }

        /// <summary>
        /// Returns the one owner identity represented by a coalesced source range.
        /// </summary>
        private static string SingleIdentity(
            IEnumerable<SyntaxPartition> partitions)
        {
            var identities = partitions
                .Select(partition => partition.Identity)
                .Where(identity => identity is not null)
                .Distinct(StringComparer.Ordinal)
                .Take(2)
                .ToList();
            return identities.Count == 1 ? identities[0] : null;
        }

        /// <summary>
        /// Returns whether ordered syntax nodes cover one complete changed range without gaps.
        /// </summary>
        private static bool IsCompletePartition(
            IReadOnlyList<SyntaxPartition> partitions,
            int start,
            int count)
        {
            var expected = start;
            foreach (var partition in partitions) {
                if (partition.Start != expected || partition.End < partition.Start) {
                    return false;
                }
                expected = partition.End + 1;
            }
            return expected == start + count;
        }

        /// <summary>
        /// Refines uniquely matched named owners while preserving unmatched gaps as coarse regions.
        /// </summary>
        private static bool TryRefineByOwnerIdentity(
            EditRegion parent,
            IReadOnlyList<SyntaxPartition> oldRanges,
            IReadOnlyList<SyntaxPartition> newRanges,
            out IReadOnlyList<EditRegion> regions)
        {
            regions = null;
            var alignment = CodeSyntaxIdentities.AlignUnique(
                [.. oldRanges.Select(range => new CodeSyntaxIdentity(
                    range.Identity,
                    range.Shape))],
                [.. newRanges.Select(range => new CodeSyntaxIdentity(
                    range.Identity,
                    range.Shape))]);
            if (alignment.Matches.Count == 0 || alignment.IsReordered) {
                return false;
            }
            var result = new List<EditRegion>();
            var oldIndex = 0;
            var newIndex = 0;
            SyntaxPartition previousOld = null;
            SyntaxPartition previousNew = null;
            foreach (var match in alignment.Matches) {
                AddResidualRegion(
                    result,
                    parent,
                    [.. oldRanges.Skip(oldIndex).Take(match.BeforeIndex - oldIndex)],
                    [.. newRanges.Skip(newIndex).Take(match.AfterIndex - newIndex)],
                    previousOld,
                    previousNew,
                    oldRanges[match.BeforeIndex],
                    newRanges[match.AfterIndex]);
                result.Add(CreateRefinedRegion(
                    parent,
                    oldRanges[match.BeforeIndex],
                    newRanges[match.AfterIndex]));
                previousOld = oldRanges[match.BeforeIndex];
                previousNew = newRanges[match.AfterIndex];
                oldIndex = match.BeforeIndex + 1;
                newIndex = match.AfterIndex + 1;
            }
            AddResidualRegion(
                result,
                parent,
                [.. oldRanges.Skip(oldIndex)],
                [.. newRanges.Skip(newIndex)],
                previousOld,
                previousNew,
                nextOld: null,
                nextNew: null);
            if (result.Count <= 1) return false;
            regions = result;
            return true;
        }

        /// <summary>
        /// Adds one unmatched source-order gap without guessing at its internal alignment.
        /// </summary>
        private static void AddResidualRegion(
            List<EditRegion> regions,
            EditRegion parent,
            IReadOnlyList<SyntaxPartition> oldRanges,
            IReadOnlyList<SyntaxPartition> newRanges,
            SyntaxPartition previousOld,
            SyntaxPartition previousNew,
            SyntaxPartition nextOld,
            SyntaxPartition nextNew)
        {
            if (oldRanges.Count == 0 && newRanges.Count == 0) {
                return;
            }
            var oldStart = oldRanges.Count > 0
                ? oldRanges[0].Start
                : EmptyRangeAnchor(previousOld, nextOld);
            var newStart = newRanges.Count > 0
                ? newRanges[0].Start
                : EmptyRangeAnchor(previousNew, nextNew);
            var oldCount = oldRanges.Count > 0
                ? oldRanges[^1].End - oldStart + 1
                : 0;
            var newCount = newRanges.Count > 0
                ? newRanges[^1].End - newStart + 1
                : 0;
            regions.Add(new EditRegion {
                HunkIndex = parent.HunkIndex,
                OldStart = oldStart,
                NewStart = newStart,
                RemovedLines = oldCount == 0
                    ? []
                    : [.. parent.RemovedLines
                        .Skip(oldStart - parent.OldStart)
                        .Take(oldCount)],
                AddedLines = newCount == 0
                    ? []
                    : [.. parent.AddedLines
                        .Skip(newStart - parent.NewStart)
                        .Take(newCount)],
                RemovedLineNumbers = oldCount == 0
                    ? []
                    : [.. parent.RemovedLineNumbers
                        .Skip(oldStart - parent.OldStart)
                        .Take(oldCount)],
                AddedLineNumbers = newCount == 0
                    ? []
                    : [.. parent.AddedLineNumbers
                        .Skip(newStart - parent.NewStart)
                        .Take(newCount)],
                IdentityContext = parent.IdentityContext
            });
        }

        /// <summary>
        /// Returns the canonical line anchor for one empty side between aligned partitions.
        /// </summary>
        private static int EmptyRangeAnchor(
            SyntaxPartition previous,
            SyntaxPartition next)
        {
            if (previous is not null) return previous.End;
            if (next is not null) return next.Start - 1;
            throw new InvalidOperationException(
                "An unmatched empty partition requires an adjacent aligned owner.");
        }

        /// <summary>
        /// Projects one matched before/after syntax partition into a classified edit region.
        /// </summary>
        private static EditRegion CreateRefinedRegion(
            EditRegion parent,
            SyntaxPartition oldRange,
            SyntaxPartition newRange)
        {
            var oldOffset = oldRange.Start - parent.OldStart;
            var newOffset = newRange.Start - parent.NewStart;
            var oldCount = oldRange.End - oldRange.Start + 1;
            var newCount = newRange.End - newRange.Start + 1;
            return new EditRegion {
                HunkIndex = parent.HunkIndex,
                OldStart = oldRange.Start,
                NewStart = newRange.Start,
                RemovedLines = [.. parent.RemovedLines.Skip(oldOffset).Take(oldCount)],
                AddedLines = [.. parent.AddedLines.Skip(newOffset).Take(newCount)],
                RemovedLineNumbers = [.. parent.RemovedLineNumbers.Skip(oldOffset).Take(oldCount)],
                AddedLineNumbers = [.. parent.AddedLineNumbers.Skip(newOffset).Take(newCount)],
                IdentityContext = parent.IdentityContext
            };
        }

        /// <summary>
        /// Coalesced syntax partition projected to an inclusive source range.
        /// </summary>
        private sealed record SyntaxPartition(
            int Start,
            int End,
            string Shape,
            string Identity);

        /// <summary>
        /// Renders one region as a zero-context unified diff.
        /// </summary>
        internal static string CreateUnifiedDiff(EditRegion region)
        {
            ArgumentNullException.ThrowIfNull(region);
            var output = new StringBuilder();
            output.Append("@@ -")
                .Append(UnifiedDiff.FormatRange(region.OldStart, region.OldCount))
                .Append(" +")
                .Append(UnifiedDiff.FormatRange(region.NewStart, region.NewCount))
                .Append(" @@\n");
            foreach (var line in region.RemovedLines) {
                UnifiedDiff.AppendUnifiedDiffLine(output, '-', line);
            }
            foreach (var line in region.AddedLines) {
                UnifiedDiff.AppendUnifiedDiffLine(output, '+', line);
            }
            return output.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// Renders one region with bounded surrounding rows from its canonical parent hunk.
        /// </summary>
        internal static string CreateUnifiedDiff(
            EditRegion region,
            UnifiedDiffHunk hunk,
            IReadOnlyList<EditRegion> hunkRegions,
            int contextLines)
        {
            ArgumentNullException.ThrowIfNull(region);
            ArgumentNullException.ThrowIfNull(hunk);
            if (contextLines <= 0) {
                return CreateUnifiedDiff(region);
            }
            var changedOldLines = (hunkRegions ?? [])
                .SelectMany(item => item.RemovedLineNumbers)
                .ToHashSet();
            var changedNewLines = (hunkRegions ?? [])
                .SelectMany(item => item.AddedLineNumbers)
                .ToHashSet();
            var before = new List<UnifiedDiffRow>();
            var beforeOldLine = region.OldCount == 0
                ? region.OldStart
                : region.OldStart - 1;
            var beforeNewLine = region.NewCount == 0
                ? region.NewStart
                : region.NewStart - 1;
            for (var count = 0; count < contextLines; count++) {
                if (!TryCreateContextRow(
                    hunk,
                    beforeOldLine,
                    beforeNewLine,
                    changedOldLines,
                    changedNewLines,
                    out var row)) {
                    break;
                }
                before.Insert(0, row);
                beforeOldLine--;
                beforeNewLine--;
            }
            var after = new List<UnifiedDiffRow>();
            var afterOldLine = region.OldCount == 0
                ? region.OldStart + 1
                : region.OldStart + region.OldCount;
            var afterNewLine = region.NewCount == 0
                ? region.NewStart + 1
                : region.NewStart + region.NewCount;
            for (var count = 0; count < contextLines; count++) {
                if (!TryCreateContextRow(
                    hunk,
                    afterOldLine,
                    afterNewLine,
                    changedOldLines,
                    changedNewLines,
                    out var row)) {
                    break;
                }
                after.Add(row);
                afterOldLine++;
                afterNewLine++;
            }
            while (before.Count > 0 && IsBlankContextRow(before[0])) {
                before.RemoveAt(0);
            }
            while (after.Count > 0 && IsBlankContextRow(after[^1])) {
                after.RemoveAt(after.Count - 1);
            }
            if (before.Count == 0 && after.Count == 0) {
                return CreateUnifiedDiff(region);
            }
            var selectedOldStart = before.FirstOrDefault()?.OldLine ?? region.OldStart;
            var selectedNewStart = before.FirstOrDefault()?.NewLine ?? region.NewStart;
            var contextCount = before.Count + after.Count;
            var output = new StringBuilder();
            output.Append("@@ -")
                .Append(UnifiedDiff.FormatRange(selectedOldStart, region.OldCount + contextCount))
                .Append(" +")
                .Append(UnifiedDiff.FormatRange(selectedNewStart, region.NewCount + contextCount))
                .Append(" @@\n");
            foreach (var row in before) {
                UnifiedDiff.AppendUnifiedDiffLine(output, row.RawLine);
            }
            foreach (var line in region.RemovedLines) {
                UnifiedDiff.AppendUnifiedDiffLine(output, '-', line);
            }
            foreach (var line in region.AddedLines) {
                UnifiedDiff.AppendUnifiedDiffLine(output, '+', line);
            }
            foreach (var row in after) {
                UnifiedDiff.AppendUnifiedDiffLine(output, row.RawLine);
            }
            return output.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// Creates one exact-equal source row outside every classified edit region.
        /// </summary>
        private static bool TryCreateContextRow(
            UnifiedDiffHunk hunk,
            int oldLine,
            int newLine,
            IReadOnlySet<int> changedOldLines,
            IReadOnlySet<int> changedNewLines,
            out UnifiedDiffRow row)
        {
            row = null;
            if (changedOldLines.Contains(oldLine) || changedNewLines.Contains(newLine)) {
                return false;
            }
            var oldIndex = oldLine - hunk.OldStart;
            var newIndex = newLine - hunk.NewStart;
            if (oldIndex < 0
                || oldIndex >= hunk.BeforeLines.Count
                || newIndex < 0
                || newIndex >= hunk.AfterLines.Count) {
                return false;
            }
            var oldText = hunk.BeforeLines[oldIndex];
            if (!string.Equals(oldText, hunk.AfterLines[newIndex], StringComparison.Ordinal)) {
                return false;
            }
            row = new UnifiedDiffRow(" " + oldText, oldLine, newLine);
            return true;
        }

        /// <summary>
        /// Returns whether one unchanged context row contains only whitespace.
        /// </summary>
        private static bool IsBlankContextRow(UnifiedDiffRow row) =>
            row.RawLine.StartsWith(' ')
            && string.IsNullOrWhiteSpace(row.RawLine[1..]);

        /// <summary>
        /// Canonical unified-diff row with optional side coordinates.
        /// </summary>
        private sealed record UnifiedDiffRow(
            string RawLine,
            int? OldLine,
            int? NewLine);

        /// <summary>
        /// Separates changed blocks at canonical context lines.
        /// </summary>
        private static IReadOnlyList<ChangedBlock> CreateChangedBlocks(
            UnifiedDiffHunk hunk)
        {
            var blocks = new List<ChangedBlock>();
            ChangedBlockBuilder current = null;
            int removedIndex = 0;
            int addedIndex = 0;
            int oldLine = hunk.OldStart;
            int newLine = hunk.NewStart;
            string priorContext = null;
            foreach (var layout in hunk.IdentityLayout) {
                if (layout.StartsWith(' ')) {
                    FlushBlock(blocks, ref current, layout[1..]);
                    priorContext = layout[1..];
                    oldLine++;
                    newLine++;
                    continue;
                }
                current ??= new ChangedBlockBuilder(oldLine, newLine, priorContext);
                if (layout == "-") {
                    current.RemovedLines.Add(hunk.RemovedLines[removedIndex]);
                    current.RemovedLineNumbers.Add(hunk.RemovedLineNumbers[removedIndex]);
                    removedIndex++;
                    oldLine++;
                }
                else if (layout == "+") {
                    current.AddedLines.Add(hunk.AddedLines[addedIndex]);
                    current.AddedLineNumbers.Add(hunk.AddedLineNumbers[addedIndex]);
                    addedIndex++;
                    newLine++;
                }
            }
            FlushBlock(blocks, ref current, null);
            return blocks;
        }

        /// <summary>
        /// Completes the current changed block.
        /// </summary>
        private static void FlushBlock(
            List<ChangedBlock> blocks,
            ref ChangedBlockBuilder current,
            string followingContext)
        {
            if (current is null) {
                return;
            }
            blocks.Add(current.Build(followingContext));
            current = null;
        }

        /// <summary>
        /// Aligns one broad replacement block and emits mismatch runs.
        /// </summary>
        private static IReadOnlyList<EditRegion> AlignBlock(
            ChangedBlock block,
            int hunkIndex,
            int? workBudget)
        {
            if (block.RemovedLines.Count == 0 || block.AddedLines.Count == 0) {
                return [CreateWholeBlockRegion(block, hunkIndex)];
            }
            if (!UnifiedDiff.TryComputeLineEditScript(
                block.RemovedLines,
                block.AddedLines,
                workBudget,
                out var operations)) {
                return [CreateWholeBlockRegion(block, hunkIndex)];
            }
            if (!HasCompleteAlignment(block, operations)) {
                return [CreateWholeBlockRegion(block, hunkIndex)];
            }
            var regions = CreateRegionsFromOperations(block, operations, hunkIndex);
            return HaveValidCoordinates(regions)
                ? regions
                : [CreateWholeBlockRegion(block, hunkIndex)];
        }

        /// <summary>
        /// Verifies the edit script consumes both block sides exactly once in source order.
        /// </summary>
        private static bool HasCompleteAlignment(
            ChangedBlock block,
            IReadOnlyList<LineEdit> operations)
        {
            int oldIndex = 0;
            int newIndex = 0;
            foreach (var operation in operations) {
                if (operation.OldIndex is int operationOldIndex) {
                    if (operationOldIndex != oldIndex++) {
                        return false;
                    }
                }
                if (operation.NewIndex is int operationNewIndex) {
                    if (operationNewIndex != newIndex++) {
                        return false;
                    }
                }
                if (operation.Kind == LineEditKind.Equal
                    && !string.Equals(
                        block.RemovedLines[operation.OldIndex.Value],
                        block.AddedLines[operation.NewIndex.Value],
                        StringComparison.Ordinal)) {
                    return false;
                }
            }
            return oldIndex == block.RemovedLines.Count
                && newIndex == block.AddedLines.Count;
        }

        /// <summary>
        /// Verifies derived regions are ordered, non-overlapping, and internally contiguous.
        /// </summary>
        private static bool HaveValidCoordinates(IReadOnlyList<EditRegion> regions)
        {
            int priorOldEnd = 0;
            int priorNewEnd = 0;
            foreach (var region in regions) {
                if (region.RemovedLines.Count != region.RemovedLineNumbers.Count
                    || region.AddedLines.Count != region.AddedLineNumbers.Count
                    || !AreContiguous(region.RemovedLineNumbers)
                    || !AreContiguous(region.AddedLineNumbers)
                    || (region.OldCount > 0 && region.OldStart != region.RemovedLineNumbers[0])
                    || (region.NewCount > 0 && region.NewStart != region.AddedLineNumbers[0])
                    || (priorOldEnd > 0 && region.OldStart < priorOldEnd)
                    || (priorNewEnd > 0 && region.NewStart < priorNewEnd)) {
                    return false;
                }
                priorOldEnd = region.OldStart + region.OldCount;
                priorNewEnd = region.NewStart + region.NewCount;
            }
            return regions.Count > 0;
        }

        /// <summary>
        /// Returns whether line numbers form one contiguous range.
        /// </summary>
        private static bool AreContiguous(IReadOnlyList<int> lines)
        {
            for (var index = 1; index < lines.Count; index++) {
                if (lines[index] != lines[index - 1] + 1) {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Converts one edit script into maximal non-equal regions.
        /// </summary>
        private static IReadOnlyList<EditRegion> CreateRegionsFromOperations(
            ChangedBlock block,
            IReadOnlyList<LineEdit> operations,
            int hunkIndex)
        {
            var regions = new List<EditRegion>();
            RegionBuilder current = null;
            string priorContext = block.PriorContext;
            for (var index = 0; index < operations.Count; index++) {
                var operation = operations[index];
                if (operation.Kind == LineEditKind.Equal) {
                    FlushRegion(
                        regions,
                        ref current,
                        priorContext,
                        block.RemovedLines[operation.OldIndex.Value],
                        hunkIndex);
                    priorContext = block.RemovedLines[operation.OldIndex.Value];
                    continue;
                }
                current ??= new RegionBuilder(
                    operation.OldIndex is int oldIndex ? block.RemovedLineNumbers[oldIndex] : InferOldLine(block, operations, index),
                    operation.NewIndex is int newIndex ? block.AddedLineNumbers[newIndex] : InferNewLine(block, operations, index));
                if (operation.Kind == LineEditKind.Delete) {
                    if (current.RemovedLines.Count == 0) {
                        current.OldStart = block.RemovedLineNumbers[operation.OldIndex.Value];
                    }
                    current.RemovedLines.Add(block.RemovedLines[operation.OldIndex.Value]);
                    current.RemovedLineNumbers.Add(block.RemovedLineNumbers[operation.OldIndex.Value]);
                }
                else {
                    if (current.AddedLines.Count == 0) {
                        current.NewStart = block.AddedLineNumbers[operation.NewIndex.Value];
                    }
                    current.AddedLines.Add(block.AddedLines[operation.NewIndex.Value]);
                    current.AddedLineNumbers.Add(block.AddedLineNumbers[operation.NewIndex.Value]);
                }
            }
            FlushRegion(regions, ref current, priorContext, block.FollowingContext, hunkIndex);
            return regions.Count > 0 ? regions : [CreateWholeBlockRegion(block, hunkIndex)];
        }

        /// <summary>
        /// Completes one derived region.
        /// </summary>
        private static void FlushRegion(
            List<EditRegion> regions,
            ref RegionBuilder current,
            string priorContext,
            string followingContext,
            int hunkIndex)
        {
            if (current is null) {
                return;
            }
            current.PriorContext = priorContext;
            current.FollowingContext = followingContext;
            regions.Add(current.Build(hunkIndex));
            current = null;
        }

        /// <summary>
        /// Infers the old-side insertion anchor at one edit-script position.
        /// </summary>
        private static int InferOldLine(
            ChangedBlock block,
            IReadOnlyList<LineEdit> operations,
            int operationIndex)
        {
            for (var index = operationIndex - 1; index >= 0; index--) {
                if (operations[index].OldIndex is int oldIndex) {
                    return block.RemovedLineNumbers[oldIndex];
                }
            }
            return Math.Max(0, block.OldStart - 1);
        }

        /// <summary>
        /// Infers the new-side deletion anchor at one edit-script position.
        /// </summary>
        private static int InferNewLine(
            ChangedBlock block,
            IReadOnlyList<LineEdit> operations,
            int operationIndex)
        {
            for (var index = operationIndex - 1; index >= 0; index--) {
                if (operations[index].NewIndex is int newIndex) {
                    return block.AddedLineNumbers[newIndex];
                }
            }
            return Math.Max(0, block.NewStart - 1);
        }

        /// <summary>
        /// Creates the unsplit region for one changed block.
        /// </summary>
        private static EditRegion CreateWholeBlockRegion(ChangedBlock block, int hunkIndex) =>
            new() {
                HunkIndex = hunkIndex,
                OldStart = block.OldStart,
                NewStart = block.NewStart,
                RemovedLines = block.RemovedLines,
                AddedLines = block.AddedLines,
                RemovedLineNumbers = block.RemovedLineNumbers,
                AddedLineNumbers = block.AddedLineNumbers,
                IdentityContext = CreateIdentityContext(block.PriorContext, block.FollowingContext)
            };

        /// <summary>
        /// Creates position-aware context for stable edit identity.
        /// </summary>
        private static IReadOnlyList<string> CreateIdentityContext(
            string priorContext,
            string followingContext) =>
            [
                $"before:{priorContext ?? string.Empty}",
                $"after:{followingContext ?? string.Empty}"
            ];

        /// <summary>
        /// Context-bounded changed block reconstructed from a canonical hunk.
        /// </summary>
        private sealed record ChangedBlock(
            int OldStart,
            int NewStart,
            IReadOnlyList<string> RemovedLines,
            IReadOnlyList<string> AddedLines,
            IReadOnlyList<int> RemovedLineNumbers,
            IReadOnlyList<int> AddedLineNumbers,
            string PriorContext,
            string FollowingContext);

        /// <summary>
        /// Accumulates one context-bounded changed block.
        /// </summary>
        private sealed class ChangedBlockBuilder(int oldStart, int newStart, string priorContext)
        {
            /// <summary>
            /// Initial old-side cursor.
            /// </summary>
            internal int OldStart { get; } = oldStart;
            /// <summary>
            /// Initial new-side cursor.
            /// </summary>
            internal int NewStart { get; } = newStart;
            /// <summary>
            /// Context immediately before the block.
            /// </summary>
            internal string PriorContext { get; } = priorContext;
            /// <summary>
            /// Removed block lines.
            /// </summary>
            internal List<string> RemovedLines { get; } = [];
            /// <summary>
            /// Added block lines.
            /// </summary>
            internal List<string> AddedLines { get; } = [];
            /// <summary>
            /// Removed block line numbers.
            /// </summary>
            internal List<int> RemovedLineNumbers { get; } = [];
            /// <summary>
            /// Added block line numbers.
            /// </summary>
            internal List<int> AddedLineNumbers { get; } = [];

            /// <summary>
            /// Completes the changed block.
            /// </summary>
            internal ChangedBlock Build(string followingContext) =>
                new(
                    RemovedLines.Count == 0 && PriorContext is not null
                        ? Math.Max(0, OldStart - 1)
                        : OldStart,
                    AddedLines.Count == 0 && PriorContext is not null
                        ? Math.Max(0, NewStart - 1)
                        : NewStart,
                    RemovedLines,
                    AddedLines,
                    RemovedLineNumbers,
                    AddedLineNumbers,
                    PriorContext,
                    followingContext);
        }

        /// <summary>
        /// Accumulates one maximal non-equal region.
        /// </summary>
        private sealed class RegionBuilder(int oldStart, int newStart)
        {
            /// <summary>
            /// Old-side region start.
            /// </summary>
            internal int OldStart { get; set; } = oldStart;
            /// <summary>
            /// New-side region start.
            /// </summary>
            internal int NewStart { get; set; } = newStart;
            /// <summary>
            /// Removed region lines.
            /// </summary>
            internal List<string> RemovedLines { get; } = [];
            /// <summary>
            /// Added region lines.
            /// </summary>
            internal List<string> AddedLines { get; } = [];
            /// <summary>
            /// Removed region line numbers.
            /// </summary>
            internal List<int> RemovedLineNumbers { get; } = [];
            /// <summary>
            /// Added region line numbers.
            /// </summary>
            internal List<int> AddedLineNumbers { get; } = [];
            /// <summary>
            /// Context immediately before the region.
            /// </summary>
            internal string PriorContext { get; set; }
            /// <summary>
            /// Context immediately after the region.
            /// </summary>
            internal string FollowingContext { get; set; }

            /// <summary>
            /// Completes the edit region.
            /// </summary>
            internal EditRegion Build(int hunkIndex) =>
                new() {
                    HunkIndex = hunkIndex,
                    OldStart = OldStart,
                    NewStart = NewStart,
                    RemovedLines = RemovedLines,
                    AddedLines = AddedLines,
                    RemovedLineNumbers = RemovedLineNumbers,
                    AddedLineNumbers = AddedLineNumbers,
                    IdentityContext = CreateIdentityContext(PriorContext, FollowingContext)
                };
        }
    }

    /// <summary>
    /// Deterministic classification for a changed source region.
    /// </summary>
    internal sealed record EditClassification
    {
        /// <summary>
        /// One-based diff index within the file.
        /// </summary>
        public int Index { get; init; }
        /// <summary>
        /// One-based parent hunk index.
        /// </summary>
        internal int HunkIndex { get; init; }
        /// <summary>
        /// Old-side region starting line.
        /// </summary>
        public int OldStart { get; init; }
        /// <summary>
        /// Old-side region line count.
        /// </summary>
        public int OldCount { get; init; }
        /// <summary>
        /// New-side region starting line.
        /// </summary>
        public int NewStart { get; init; }
        /// <summary>
        /// New-side region line count.
        /// </summary>
        internal int NewCount { get; init; }
        /// <summary>
        /// Content-derived identity of this concrete edit occurrence.
        /// </summary>
        internal string EditKey { get; init; }
        /// <summary>
        /// Exact old-side line numbers removed or replaced by this diff.
        /// </summary>
        internal IReadOnlyList<int> RemovedLineNumbers { get; init; } = [];
        /// <summary>
        /// Exact new-side line numbers added or replaced by this diff.
        /// </summary>
        internal IReadOnlyList<int> AddedLineNumbers { get; init; } = [];
        /// <summary>
        /// Syntactic shape of the before side.
        /// </summary>
        public string BeforeShape { get; init; }
        /// <summary>
        /// Syntactic shape of the after side.
        /// </summary>
        public string AfterShape { get; init; }
        /// <summary>
        /// Deterministic edit category.
        /// </summary>
        public EditKind EditKind { get; init; } = EditKind.Source;
        /// <summary>
        /// Stable edit-shape grouping value.
        /// </summary>
        public string EditShapeKey { get; init; }
        /// <summary>
        /// Standalone shapes of the removed (before) side, or null when the diff is a pure addition.
        /// </summary>
        public CodeShapeSet BeforeShapes { get; init; }
        /// <summary>
        /// Standalone shapes of the added (after) side, or null when the diff is a pure deletion.
        /// </summary>
        public CodeShapeSet AfterShapes { get; init; }
        /// <summary>
        /// Position-independent identity shared by exact duplicate edits in the same file.
        /// </summary>
        internal string IdentityBase { get; init; }
        /// <summary>
        /// Available surrounding hunk context used only to distinguish duplicate edits.
        /// </summary>
        internal string IdentityContext { get; init; }
    }

    /// <summary>
    /// Deterministic edit category for downstream analysis and correlation.
    /// </summary>
    internal enum EditKind
    {
        /// <summary>
        /// Source-visible edit that still needs semantic classification.
        /// </summary>
        Source,
        /// <summary>
        /// Edit whose old and new sides differ only by whitespace.
        /// </summary>
        WhitespaceOnly
    }

    /// <summary>
    /// Final edit region paired with its classified identity and shapes.
    /// </summary>
    /// <param name="Region">Derived edit region.</param>
    /// <param name="Entry">Classified region entry.</param>
    internal sealed record ClassifiedEditRegion(
        EditRegion Region,
        EditClassification Entry);

    /// <summary>
    /// Classifies and selects code-edit regions used by change-analysis workflows.
    /// </summary>
    internal static class EditClassifier
    {
        /// <summary>
        /// Prefix for identities that require source order because content and context are indistinguishable.
        /// </summary>
        internal const string AmbiguousEditKeyPrefix = "ambiguous:";

        /// <summary>
        /// Regionizes and syntactically classifies one parsed file in canonical source order.
        /// </summary>
        /// <param name="filePath">Canonical file path used for language-sensitive shapes.</param>
        /// <param name="hunks">Parsed canonical diff hunks.</param>
        /// <param name="language">Optional parser language override.</param>
        /// <param name="before">Retained source before the change, when available.</param>
        /// <param name="after">Retained source after the change, when available.</param>
        /// <returns>Ordered final regions paired with their syntactic classification entries.</returns>
        internal static IReadOnlyList<ClassifiedEditRegion> ClassifyRegions(
            string filePath,
            IReadOnlyList<UnifiedDiffHunk> hunks,
            CodeParserLanguage language = null,
            CodeShapeSource before = null,
            CodeShapeSource after = null)
        {
            var regions = (hunks ?? [])
                .SelectMany(hunk => EditRegions.Create(hunk))
                .ToList();
            if (before is not null && after is not null) {
                regions = [.. EditRegions.Refine(
                    regions,
                    before.Syntax,
                    after.Syntax)];
            }
            var entries = AssignEditKeys(
                [.. regions.Select((region, index) => CreateDiffEntry(
                    region,
                    filePath,
                    language,
                    index + 1,
                    before,
                    after))]);
            return [.. regions.Select((region, index) => new ClassifiedEditRegion(region, entries[index]))];
        }

        /// <summary>
        /// Creates one classification entry from a derived edit region.
        /// </summary>
        internal static EditClassification CreateDiffEntry(
            EditRegion region,
            string filePath,
            CodeParserLanguage language,
            int index,
            CodeShapeSource beforeSource = null,
            CodeShapeSource afterSource = null)
        {
            var beforeShapes = CreateRegionShapes(
                beforeSource,
                region.OldStart,
                region.OldCount,
                region.RemovedLines,
                filePath,
                language,
                $"diff-{index.ToString(CultureInfo.InvariantCulture)}-before");
            var afterShapes = CreateRegionShapes(
                afterSource,
                region.NewStart,
                region.NewCount,
                region.AddedLines,
                filePath,
                language,
                $"diff-{index.ToString(CultureInfo.InvariantCulture)}-after");
            var editShape = CodeShapeExtraction.CreateEditShape(
                beforeShapes,
                afterShapes,
                CodeShapeNames.Syntactic);
            var identityBase = CreateIdentityBase(
                region,
                filePath);
            var identityContext = CreateIdentityContext(region);
            return new EditClassification {
                Index = index,
                HunkIndex = region.HunkIndex,
                OldStart = region.OldStart,
                OldCount = region.OldCount,
                NewStart = region.NewStart,
                NewCount = region.NewCount,
                RemovedLineNumbers = [.. region.RemovedLineNumbers],
                AddedLineNumbers = [.. region.AddedLineNumbers],
                BeforeShape = beforeShapes?.Find(CodeShapeNames.Syntactic)?.Representation,
                AfterShape = afterShapes?.Find(CodeShapeNames.Syntactic)?.Representation,
                EditKind = ClassifyCodeEditKind(region),
                EditShapeKey = editShape.Key,
                BeforeShapes = beforeShapes,
                AfterShapes = afterShapes,
                IdentityBase = identityBase,
                IdentityContext = identityContext
            };
        }

        /// <summary>
        /// Creates the source-content identity shared by shape extraction and diff projection.
        /// </summary>
        private static string CreateIdentityBase(
            EditRegion region,
            string filePath) =>
            HashEditIdentity([
                "file",
                PathUtils.NormalizePathToUnixStyle(filePath ?? string.Empty),
                "removed",
                region.RemovedLines.Count.ToString(CultureInfo.InvariantCulture),
                .. region.RemovedLines,
                "added",
                region.AddedLines.Count.ToString(CultureInfo.InvariantCulture),
                .. region.AddedLines
            ]);

        /// <summary>
        /// Creates the surrounding-context identity used only to disambiguate repeated edits.
        /// </summary>
        private static string CreateIdentityContext(
            EditRegion region) =>
            HashEditIdentity([
                "context",
                region.IdentityContext.Count.ToString(CultureInfo.InvariantCulture),
                .. region.IdentityContext
            ]);

        /// <summary>
        /// Creates one syntax-shape set from a retained source range or isolated diff text.
        /// </summary>
        private static CodeShapeSet CreateRegionShapes(
            CodeShapeSource source,
            int start,
            int count,
            IReadOnlyList<string> lines,
            string filePath,
            CodeParserLanguage language,
            string id)
        {
            if (count <= 0) {
                return null;
            }
            if (source is not null) {
                return CodeShapeExtraction.CreateSet(
                    new CodeShapeSubject(
                        source,
                        start,
                        start + count - 1));
            }
            return CodeShapeExtraction.CreateResult(
                new CodeClassificationInput {
                    Id = id,
                    Text = string.Join("\n", lines ?? []),
                    Language = language,
                    FilePath = filePath
                },
                language)
                .Shapes;
        }

        /// <summary>
        /// Assigns content-derived edit identities, using available hunk context only to distinguish duplicate edits.
        /// </summary>
        internal static List<EditClassification> AssignEditKeys(IReadOnlyList<EditClassification> entries)
        {
            var keys = new Dictionary<int, string>();
            foreach (var baseGroup in (entries ?? []).GroupBy(entry => entry.IdentityBase, StringComparer.Ordinal)) {
                var baseEntries = baseGroup.ToList();
                if (baseEntries.Count == 1) {
                    keys[baseEntries[0].Index] = baseGroup.Key;
                    continue;
                }
                foreach (var contextGroup in baseEntries.GroupBy(entry => entry.IdentityContext, StringComparer.Ordinal)) {
                    var contextEntries = contextGroup
                        .OrderBy(entry => entry.NewStart)
                        .ThenBy(entry => entry.OldStart)
                        .ThenBy(entry => entry.Index)
                        .ToList();
                    if (contextEntries.Count == 1) {
                        keys[contextEntries[0].Index] = AmbiguousEditKeyPrefix
                            + HashEditIdentity([baseGroup.Key, contextGroup.Key]);
                        continue;
                    }
                    for (var index = 0; index < contextEntries.Count; index++) {
                        keys[contextEntries[index].Index] = AmbiguousEditKeyPrefix + HashEditIdentity([
                                baseGroup.Key,
                                contextGroup.Key,
                                index.ToString(CultureInfo.InvariantCulture)
                            ]);
                    }
                }
            }
            return [.. (entries ?? []).Select(entry => entry with { EditKey = keys[entry.Index] })];
        }

        /// <summary>
        /// Hashes length-delimited identity components without depending on source position.
        /// </summary>
        private static string HashEditIdentity(IReadOnlyList<string> components)
            => HashUtils.GetHash(components ?? []);

        /// <summary>
        /// Returns whether an edit identity depends on source order.
        /// </summary>
        internal static bool IsAmbiguousEditKey(string editKey) =>
            editKey?.StartsWith(AmbiguousEditKeyPrefix, StringComparison.Ordinal) == true;

        /// <summary>
        /// Classifies deterministic edit regions by category.
        /// </summary>
        private static EditKind ClassifyCodeEditKind(EditRegion region)
        {
            if (region is null || (region.RemovedLines.Count == 0 && region.AddedLines.Count == 0)) {
                return EditKind.Source;
            }
            var removed = string.Join("\n", region.RemovedLines);
            var added = string.Join("\n", region.AddedLines);
            if (region.RemovedLines.SequenceEqual(region.AddedLines, StringComparer.Ordinal)) {
                return EditKind.Source;
            }
            return string.Equals(
                    StringUtils.RemoveUnicodeWhitespace(removed),
                    StringUtils.RemoveUnicodeWhitespace(added),
                    StringComparison.Ordinal)
                ? EditKind.WhitespaceOnly
                : EditKind.Source;
        }

        /// <summary>
        /// Selects and renders one exact persisted region from its canonical parent hunk.
        /// </summary>
        internal static string SelectUnifiedDiffRegion(
            string diff,
            string editKey,
            int hunkIndex,
            int oldStart,
            int oldCount,
            int newStart,
            int newCount,
            int contextLines = 0)
        {
            if (string.IsNullOrWhiteSpace(diff) || string.IsNullOrWhiteSpace(editKey)) {
                return null;
            }
            var matches = new List<(
                EditRegion Region,
                UnifiedDiffHunk Hunk,
                IReadOnlyList<EditRegion> HunkRegions)>();
            foreach (var diffFile in UnifiedDiff.Parse(diff)) {
                foreach (var hunk in diffFile.Hunks.Where(hunk =>
                    hunk.Index == hunkIndex)) {
                    var hunkRegions = EditRegions.Create(hunk);
                    var parents = hunkRegions.Where(parent =>
                        ContainsPersistedRange(
                            parent.OldStart,
                            parent.OldCount,
                            oldStart,
                            oldCount)
                        && ContainsPersistedRange(
                            parent.NewStart,
                            parent.NewCount,
                            newStart,
                            newCount))
                        .ToList();
                    if (parents.Count != 1) {
                        continue;
                    }
                    var region = EditRegions.Project(
                        hunk,
                        oldStart,
                        oldCount,
                        newStart,
                        newCount) with {
                            IdentityContext = parents[0].IdentityContext
                        };
                    if (region.OldCount != oldCount
                        || region.NewCount != newCount
                        || !MatchesEditKey(
                            region,
                            diffFile.Path,
                            editKey,
                            hunk.RemovedLineNumbers.Count
                                + hunk.AddedLineNumbers.Count)) {
                        continue;
                    }
                    matches.Add((region, hunk, hunkRegions));
                }
            }
            return matches.Count == 1
                ? EditRegions.CreateUnifiedDiff(
                    matches[0].Region,
                    matches[0].Hunk,
                    matches[0].HunkRegions,
                    contextLines)
                : null;
        }

        /// <summary>
        /// Validates one projected region against its persisted stable or ambiguity-qualified edit identity.
        /// </summary>
        private static bool MatchesEditKey(
            EditRegion region,
            string filePath,
            string editKey,
            int maximumAmbiguousOrdinal)
        {
            var identityBase = CreateIdentityBase(
                region,
                filePath);
            var identityContext = CreateIdentityContext(region);
            if (string.Equals(
                editKey,
                identityBase,
                StringComparison.Ordinal)) {
                return true;
            }
            if (!IsAmbiguousEditKey(editKey)) {
                return false;
            }
            if (string.Equals(
                editKey,
                AmbiguousEditKeyPrefix + HashEditIdentity([
                    identityBase,
                    identityContext
                ]),
                StringComparison.Ordinal)) {
                return true;
            }
            for (var ordinal = 0;
                ordinal < maximumAmbiguousOrdinal;
                ordinal++) {
                if (string.Equals(
                    editKey,
                    AmbiguousEditKeyPrefix + HashEditIdentity([
                        identityBase,
                        identityContext,
                        ordinal.ToString(CultureInfo.InvariantCulture)
                    ]),
                    StringComparison.Ordinal)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns whether one persisted side range is contained by its textual parent region.
        /// </summary>
        private static bool ContainsPersistedRange(
            int parentStart,
            int parentCount,
            int start,
            int count) =>
            count == 0
                ? parentCount == 0
                    ? start == parentStart
                    : start >= parentStart - 1
                        && start < parentStart + parentCount
                : parentCount > 0
                    && start >= parentStart
                    && start + count <= parentStart + parentCount;
    }

    /// <summary>
    /// Classified edit observation supplied to deterministic structural grouping.
    /// </summary>
    /// <param name="EditKey">Content-derived edit identity.</param>
    /// <param name="BeforeShape">Before-side syntactic shape.</param>
    /// <param name="AfterShape">After-side syntactic shape.</param>
    /// <param name="FilePath">Changed source file.</param>
    /// <param name="HunkIndex">One-based parent hunk index.</param>
    /// <param name="OldStart">Old-side region start.</param>
    /// <param name="OldCount">Old-side region length.</param>
    /// <param name="NewStart">New-side region start.</param>
    /// <param name="NewCount">New-side region length.</param>
    public sealed record EditObservation(
        string EditKey,
        string BeforeShape,
        string AfterShape,
        string FilePath,
        int HunkIndex,
        int OldStart,
        int OldCount,
        int NewStart,
        int NewCount)
    {
        /// <summary>
        /// Opaque analysis scope containing the edit.
        /// </summary>
        public string ScopeId { get; init; }
        /// <summary>
        /// Exact old-side lines removed or replaced by the edit.
        /// </summary>
        internal IReadOnlyList<int> OldChangedLines { get; init; } = [];
        /// <summary>
        /// Exact new-side lines added or replaced by the edit.
        /// </summary>
        internal IReadOnlyList<int> NewChangedLines { get; init; } = [];
        /// <summary>
        /// Deterministic edit category.
        /// </summary>
        internal EditKind Kind { get; init; } = EditKind.Source;
        /// <summary>
        /// Complete content-derived atomic transformation signature.
        /// </summary>
        public string ChangeSignature { get; init; }
        /// <summary>
        /// Direct deterministic pattern identity associated with the edit.
        /// </summary>
        public string DetectorIdentity { get; init; }
    }

    /// <summary>
    /// Edit occurrence retained in a structural edit group.
    /// </summary>
    /// <param name="EditKey">Content-derived edit identity.</param>
    /// <param name="FilePath">Changed source file.</param>
    /// <param name="HunkIndex">One-based parent hunk index.</param>
    /// <param name="OldStart">Old-side region start.</param>
    /// <param name="OldCount">Old-side region length.</param>
    /// <param name="NewStart">New-side region start.</param>
    /// <param name="NewCount">New-side region length.</param>
    public sealed record EditOccurrence(
        string EditKey,
        string FilePath,
        int HunkIndex,
        int OldStart,
        int OldCount,
        int NewStart,
        int NewCount)
    {
        /// <summary>
        /// Opaque analysis scope containing the edit.
        /// </summary>
        public string ScopeId { get; init; }

        /// <summary>
        /// New-side display line.
        /// </summary>
        public int Line => NewStart;
        /// <summary>
        /// Exact old-side lines removed or replaced by the edit.
        /// </summary>
        internal IReadOnlyList<int> OldChangedLines { get; init; } = [];
        /// <summary>
        /// Exact new-side lines added or replaced by the edit.
        /// </summary>
        internal IReadOnlyList<int> NewChangedLines { get; init; } = [];
        /// <summary>
        /// Deterministic edit category.
        /// </summary>
        internal EditKind Kind { get; init; } = EditKind.Source;
    }

    /// <summary>
    /// Structural edit group whose members share a deterministic grouping identity.
    /// </summary>
    /// <param name="Id">Content-derived group identity.</param>
    /// <param name="ShapeName">Shape name used for grouping.</param>
    /// <param name="BeforeShape">Normalized before-side representation.</param>
    /// <param name="AfterShape">Normalized after-side representation.</param>
    /// <param name="Edits">Canonical group members.</param>
    public sealed record EditGroup(
        string Id,
        string ShapeName,
        string BeforeShape,
        string AfterShape,
        IReadOnlyList<EditOccurrence> Edits);

    /// <summary>
    /// Directly addressed edit together with its containing group identity.
    /// </summary>
    internal sealed record EditLookup(
        string EditGroupId,
        EditOccurrence Edit);

    /// <summary>
    /// Correlation dedups classified edits into deterministic structural groups.
    /// </summary>
    public static class EditGrouping
    {
        /// <summary>
        /// Marker used for an empty shape side in both display and edit-group identity.
        /// </summary>
        internal const string EmptySide = "(none)";

        /// <summary>
        /// Dedups observed edits by before/after syntactic shape. Pure; deterministic.
        /// </summary>
        public static IReadOnlyList<EditGroup> Build(IReadOnlyList<EditObservation> edits)
        {
            var accumulator = CreateAccumulator();
            accumulator.AddRange(edits);
            return accumulator.Build();
        }

        /// <summary>
        /// Creates an incremental edit-group accumulator.
        /// </summary>
        /// <returns>An empty edit-group accumulator.</returns>
        internal static Accumulator CreateAccumulator() => new();

        /// <summary>
        /// Incrementally groups edits while retaining one syntax pair per distinct group.
        /// </summary>
        internal sealed class Accumulator
        {
            /// <summary>
            /// Pending groups keyed by coherent structural, atomic, and detector identity.
            /// </summary>
            private readonly Dictionary<GroupKey, PendingGroup> groups = [];

            /// <summary>
            /// Adds one edit to its normalized syntax group.
            /// </summary>
            /// <param name="edit">Edit to group.</param>
            internal void Add(EditObservation edit)
            {
                if (edit is null) {
                    return;
                }
                var whitespaceOnly = edit.Kind is EditKind.WhitespaceOnly;
                var key = new GroupKey(
                    BeforeShape: whitespaceOnly ? null : Normalize(edit.BeforeShape),
                    AfterShape: whitespaceOnly ? null : Normalize(edit.AfterShape),
                    edit.Kind,
                    whitespaceOnly ? null : edit.ChangeSignature?.Trim(),
                    whitespaceOnly ? null : edit.DetectorIdentity?.Trim());
                if (!groups.TryGetValue(key, out var group)) {
                    group = new PendingGroup(
                        key.BeforeShape,
                        key.AfterShape,
                        EditGroupId(
                            CodeShapeNames.Syntactic,
                            key.BeforeShape,
                            key.AfterShape,
                            key.Kind,
                            key.ChangeSignature,
                            key.DetectorIdentity),
                        []);
                    groups.Add(key, group);
                }
                group.Edits.Add(new EditOccurrence(
                    edit.EditKey,
                    edit.FilePath,
                    edit.HunkIndex,
                    edit.OldStart,
                    edit.OldCount,
                    edit.NewStart,
                    edit.NewCount) {
                    OldChangedLines = edit.OldChangedLines ?? [],
                    NewChangedLines = edit.NewChangedLines ?? [],
                    Kind = edit.Kind,
                    ScopeId = edit.ScopeId
                });
            }

            /// <summary>
            /// Adds edits without retaining their input records.
            /// </summary>
            /// <param name="edits">Edits to group.</param>
            internal void AddRange(IEnumerable<EditObservation> edits)
            {
                foreach (var edit in edits ?? []) {
                    Add(edit);
                }
            }

            /// <summary>
            /// Creates the canonical sorted edit groups.
            /// </summary>
            /// <returns>Canonical edit groups and their sorted occurrences.</returns>
            internal IReadOnlyList<EditGroup> Build() =>
                [.. groups.Values
                    .Select(group => new EditGroup(
                        group.Id,
                        CodeShapeNames.Syntactic,
                        group.BeforeShape,
                        group.AfterShape,
                        [.. group.Edits
                            .OrderBy(edit => edit.FilePath, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(edit => edit.NewStart)
                            .ThenBy(edit => edit.EditKey, StringComparer.Ordinal)]))
                    .OrderByDescending(editGroup => editGroup.Edits.Count)
                    .ThenBy(editGroup => editGroup.Id, StringComparer.Ordinal)];

            /// <summary>
            /// Pending structural group and its lightweight edit occurrences.
            /// </summary>
            /// <param name="BeforeShape">Normalized before-side syntactic representation.</param>
            /// <param name="AfterShape">Normalized after-side syntactic representation.</param>
            /// <param name="Id">Content-derived coherent group identity.</param>
            /// <param name="Edits">Lightweight edit occurrences in the group.</param>
            private sealed record PendingGroup(
                string BeforeShape,
                string AfterShape,
                string Id,
                List<EditOccurrence> Edits);

            /// <summary>
            /// Complete coherent edit-group key.
            /// </summary>
            /// <param name="BeforeShape">Normalized before-side representation.</param>
            /// <param name="AfterShape">Normalized after-side representation.</param>
            /// <param name="Kind">Deterministic edit category.</param>
            /// <param name="ChangeSignature">Complete atomic transformation signature.</param>
            /// <param name="DetectorIdentity">Direct detector identity.</param>
            private readonly record struct GroupKey(
                string BeforeShape,
                string AfterShape,
                EditKind Kind,
                string ChangeSignature,
                string DetectorIdentity);
        }

        /// <summary>
        /// Normalizes a shape side: empty / whitespace / "(none)" all collapse to null.
        /// </summary>
        private static string Normalize(string side)
        {
            var trimmed = side?.Trim();
            return string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, EmptySide, StringComparison.Ordinal)
                ? null
                : trimmed;
        }

        /// <summary>
        /// Deterministic edit-group identity over the selected shape and edit delta.
        /// </summary>
        private static string EditGroupId(
            string shapeName,
            string removed,
            string added,
            EditKind kind,
            string changeSignature,
            string detectorIdentity)
        {
            var payload = string.Join(
                '\u001f',
                shapeName,
                removed ?? EmptySide,
                added ?? EmptySide,
                kind,
                changeSignature ?? EmptySide,
                detectorIdentity ?? EmptySide);
            return HashUtils.GetSha256Hex(payload)[..12];
        }
    }
}
