////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      change_facts.cs
//
//  Abstract:
//      Atomic before/after change facts and structured text atomization.
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.ChangeAnalysis
{
    /// <summary>
    /// Source operation represented by one atomic change fact.
    /// </summary>
    internal enum CodeChangeFactKind
    {
        /// <summary>
        /// Source text was inserted.
        /// </summary>
        Insert,
        /// <summary>
        /// Source text was deleted.
        /// </summary>
        Delete,
        /// <summary>
        /// Source text was replaced.
        /// </summary>
        Replace
    }

    /// <summary>
    /// Generic lexical category of one changed atom.
    /// </summary>
    internal enum CodeChangeAtomKind
    {
        /// <summary>
        /// Identifier token.
        /// </summary>
        Identifier,
        /// <summary>
        /// Numeric token.
        /// </summary>
        Number,
        /// <summary>
        /// String or character literal token.
        /// </summary>
        Literal,
        /// <summary>
        /// Operator token.
        /// </summary>
        Operator,
        /// <summary>
        /// Delimiter token.
        /// </summary>
        Delimiter,
        /// <summary>
        /// Comment token.
        /// </summary>
        Comment,
        /// <summary>
        /// Whitespace-only source text.
        /// </summary>
        Whitespace,
        /// <summary>
        /// Token without a more specific category.
        /// </summary>
        Other
    }

    /// <summary>
    /// Authority used to locate one change fact.
    /// </summary>
    internal enum CodeChangeExtractionMethod
    {
        /// <summary>
        /// Fact was extracted from parsed syntax.
        /// </summary>
        Syntactic,
        /// <summary>
        /// Fact was extracted from lexical token alignment.
        /// </summary>
        Lexical,
        /// <summary>
        /// Fact was extracted directly from diff text.
        /// </summary>
        Diff
    }

    /// <summary>
    /// Shared authority rules for facts that may influence semantic analysis.
    /// </summary>
    internal static class ChangeFactAuthority
    {
        /// <summary>
        /// Returns whether one extracted fact may influence grouping, correlation, or decisions.
        /// </summary>
        internal static bool IsDecisionEligible(CodeChangeFact fact) =>
            fact is not null
            && fact.AtomKind is not CodeChangeAtomKind.Whitespace
            && fact.ExtractionMethod is not CodeChangeExtractionMethod.Diff;

        /// <summary>
        /// Returns whether one persisted fact may influence grouping, correlation, or decisions.
        /// </summary>
        internal static bool IsDecisionEligible(ChangeFactRecord fact) =>
            fact is not null
            && !string.Equals(
                fact.AtomKind,
                CodeChangeAtomKind.Whitespace.ToString(),
                StringComparison.OrdinalIgnoreCase)
            && !string.Equals(
                fact.ExtractionMethod,
                CodeChangeExtractionMethod.Diff.ToString(),
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Exact source range owned by an optional syntax leaf.
    /// </summary>
    /// <param name="StartOffset">Zero-based inclusive source offset.</param>
    /// <param name="EndOffset">Zero-based exclusive source offset.</param>
    /// <param name="Leaf">Smallest parser leaf containing the range.</param>
    internal sealed record CodeChangeSourceSpan(
        int StartOffset,
        int EndOffset,
        CodeSyntaxLeaf Leaf);

    /// <summary>
    /// Independently addressable atomic source change.
    /// </summary>
    /// <param name="Kind">Insert, delete, or replace operation.</param>
    /// <param name="AtomKind">Generic changed-atom category.</param>
    /// <param name="ExtractionMethod">Authority used to locate the change.</param>
    /// <param name="Before">Exact old-side range when text was removed or replaced.</param>
    /// <param name="After">Exact new-side range when text was inserted or replaced.</param>
    /// <param name="BeforeAnchorOffset">Exact old-side point for inserted text.</param>
    internal sealed record CodeChangeFact(
        CodeChangeFactKind Kind,
        CodeChangeAtomKind AtomKind,
        CodeChangeExtractionMethod ExtractionMethod,
        CodeChangeSourceSpan Before,
        CodeChangeSourceSpan After,
        int? BeforeAnchorOffset);

    /// <summary>
    /// Ordered atomic facts extracted from one edit region.
    /// </summary>
    /// <param name="Facts">Independent source changes.</param>
    internal sealed record CodeEditChangeFacts(
        IReadOnlyList<CodeChangeFact> Facts)
    {
        /// <summary>
        /// Distinct old-side leaves directly represented by facts.
        /// </summary>
        internal IReadOnlyList<CodeSyntaxLeaf> BeforeLeaves =>
            SelectLeaves(Facts.Select(fact => fact.Before));

        /// <summary>
        /// Distinct new-side leaves directly represented by facts.
        /// </summary>
        internal IReadOnlyList<CodeSyntaxLeaf> AfterLeaves =>
            SelectLeaves(Facts.Select(fact => fact.After));

        /// <summary>
        /// Whether the edit contains decision-eligible source changes.
        /// </summary>
        internal bool HasMeaningfulChange =>
            Facts.Any(ChangeFactAuthority.IsDecisionEligible);

        /// <summary>
        /// Returns ordered distinct syntax leaves from fact ranges.
        /// </summary>
        private static IReadOnlyList<CodeSyntaxLeaf> SelectLeaves(
            IEnumerable<CodeChangeSourceSpan> spans) =>
            [.. (spans ?? [])
                .Where(span => span?.Leaf is not null)
                .Select(span => span.Leaf)
                .DistinctBy(leaf => (
                    leaf.StartOffset,
                    leaf.EndOffset,
                    leaf.Node.Type))];
    }

    /// <summary>
    /// Extracts precise, independent change facts from one diff edit.
    /// </summary>
    internal static class CodeChangeFactExtractor
    {
        /// <summary>
        /// Aligns old and new source atoms and retains every independent change.
        /// </summary>
        internal static CodeEditChangeFacts Create(
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after,
            IReadOnlyList<CodeSyntaxLeaf> beforeFileLeaves,
            IReadOnlyList<CodeSyntaxLeaf> afterFileLeaves)
        {
            ArgumentNullException.ThrowIfNull(region);
            if (before is null && after is null) {
                throw new ArgumentException(
                    "Change-fact extraction requires at least one source side.",
                    nameof(before));
            }
            var beforeLeaves = LeavesInRange(
                before,
                beforeFileLeaves,
                region.OldStart,
                region.OldCount);
            var afterLeaves = LeavesInRange(
                after,
                afterFileLeaves,
                region.NewStart,
                region.NewCount);
            var facts = new List<CodeChangeFact>();
            if (beforeLeaves.Count == 0 && afterLeaves.Count == 0) {
                facts.AddRange(CreateDiffFacts(region, before, after));
                return new CodeEditChangeFacts(OrderFacts(facts));
            }
            if (beforeLeaves.Count == 0) {
                int? anchor = before is null
                    ? null
                    : FallbackInsertionOffset(before, region);
                foreach (var leaf in afterLeaves) {
                    AddInsertedLeafFacts(
                        leaf,
                        anchor,
                        IsFallback(after),
                        facts);
                }
                return CompleteExtraction(facts, region, before, after);
            }
            if (afterLeaves.Count == 0) {
                foreach (var leaf in beforeLeaves) {
                    AddDeletedLeafFacts(
                        leaf,
                        IsFallback(before),
                        facts);
                }
                return CompleteExtraction(facts, region, before, after);
            }
            if (!UnifiedDiff.TryComputeLineEditScript(
                    [.. beforeLeaves.Select(Signature)],
                    [.. afterLeaves.Select(Signature)],
                    workBudget: null,
                    out var operations)) {
                return new CodeEditChangeFacts(
                    OrderFacts(CreateDiffFacts(region, before, after)));
            }
            AddLeafChangeRuns(
                region,
                before,
                after,
                beforeLeaves,
                afterLeaves,
                operations,
                facts);
            return CompleteExtraction(facts, region, before, after);
        }

        /// <summary>
        /// Adds raw-diff fallback only for empty extraction and uncovered whitespace changes.
        /// </summary>
        private static CodeEditChangeFacts CompleteExtraction(
            IReadOnlyList<CodeChangeFact> facts,
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after)
        {
            var complete = ClipAndOrderFacts(facts, region, before, after).ToList();
            var fallback = CreateDiffFacts(region, before, after);
            if (complete.Count == 0) {
                complete.AddRange(fallback);
            }
            else {
                complete.AddRange(fallback.Where(candidate =>
                    candidate.AtomKind is CodeChangeAtomKind.Whitespace
                    && !complete.Any(existing =>
                        existing.AtomKind is CodeChangeAtomKind.Whitespace
                        && existing.Before?.StartOffset == candidate.Before?.StartOffset
                        && existing.Before?.EndOffset == candidate.Before?.EndOffset
                        && existing.After?.StartOffset == candidate.After?.StartOffset
                        && existing.After?.EndOffset == candidate.After?.EndOffset)));
            }
            return new CodeEditChangeFacts(OrderFacts(complete));
        }

        /// <summary>
        /// Splits one leaf edit script into independent changed runs.
        /// </summary>
        private static void AddLeafChangeRuns(
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after,
            IReadOnlyList<CodeSyntaxLeaf> beforeLeaves,
            IReadOnlyList<CodeSyntaxLeaf> afterLeaves,
            IReadOnlyList<LineEdit> operations,
            ICollection<CodeChangeFact> facts)
        {
            var oldRun = new List<CodeSyntaxLeaf>();
            var newRun = new List<CodeSyntaxLeaf>();
            var changedOperationStart = -1;
            void Flush(int nextOperationIndex)
            {
                if (oldRun.Count == 0 && newRun.Count == 0) return;
                var anchor = oldRun.Count > 0
                    ? oldRun[0].StartOffset
                    : FindInsertionOffset(
                        before,
                        beforeLeaves,
                        operations,
                        region,
                        changedOperationStart,
                        nextOperationIndex);
                AddLeafRunFacts(
                    oldRun,
                    newRun,
                    anchor,
                    IsFallback(before),
                    IsFallback(after),
                    facts);
                oldRun.Clear();
                newRun.Clear();
                changedOperationStart = -1;
            }
            for (var operationIndex = 0; operationIndex < operations.Count; operationIndex++) {
                var operation = operations[operationIndex];
                if (operation.Kind is LineEditKind.Equal) {
                    Flush(operationIndex);
                    continue;
                }
                changedOperationStart = changedOperationStart < 0
                    ? operationIndex
                    : changedOperationStart;
                if (operation.OldIndex is int oldIndex) {
                    oldRun.Add(beforeLeaves[oldIndex]);
                }
                if (operation.NewIndex is int newIndex) {
                    newRun.Add(afterLeaves[newIndex]);
                }
            }
            Flush(operations.Count);
        }

        /// <summary>
        /// Converts one changed leaf run to paired facts when the parser kinds align.
        /// </summary>
        private static void AddLeafRunFacts(
            IReadOnlyList<CodeSyntaxLeaf> beforeLeaves,
            IReadOnlyList<CodeSyntaxLeaf> afterLeaves,
            int? insertionAnchor,
            bool beforeFallback,
            bool afterFallback,
            ICollection<CodeChangeFact> facts)
        {
            if (beforeLeaves.Count == afterLeaves.Count
                && beforeLeaves.Select(LeafKind).SequenceEqual(
                    afterLeaves.Select(LeafKind),
                    StringComparer.Ordinal)) {
                for (var index = 0; index < beforeLeaves.Count; index++) {
                    AddAlignedLeafFacts(
                        beforeLeaves[index],
                        afterLeaves[index],
                        beforeFallback,
                        afterFallback,
                        facts);
                }
                return;
            }
            foreach (var leaf in beforeLeaves) {
                AddDeletedLeafFacts(leaf, beforeFallback, facts);
            }
            foreach (var leaf in afterLeaves) {
                AddInsertedLeafFacts(
                    leaf,
                    insertionAnchor,
                    afterFallback,
                    facts);
            }
        }

        /// <summary>
        /// Aligns generic atoms inside one parser-leaf pair.
        /// </summary>
        private static void AddAlignedLeafFacts(
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after,
            bool beforeFallback,
            bool afterFallback,
            ICollection<CodeChangeFact> facts)
        {
            if (beforeFallback && afterFallback
                && TryAddStructuredFallbackLeafFacts(before, after, facts)) {
                return;
            }
            IReadOnlyList<CodeEditTextPart> beforeParts;
            IReadOnlyList<CodeEditTextPart> afterParts;
            if (TryCreateStructuredTextParts(before, out var structuredBefore)
                && TryCreateStructuredTextParts(after, out var structuredAfter)) {
                beforeParts = structuredBefore;
                afterParts = structuredAfter;
            }
            else {
                beforeParts = CreateTextParts(before);
                afterParts = CreateTextParts(after);
            }
            if (!UnifiedDiff.TryComputeLineEditScript(
                    [.. beforeParts.Select(PartSignature)],
                    [.. afterParts.Select(PartSignature)],
                    workBudget: null,
                    out var operations)) {
                AddDeletedLeafFacts(before, beforeFallback, facts);
                AddInsertedLeafFacts(
                    after,
                    before.StartOffset,
                    afterFallback,
                    facts);
                return;
            }
            var extractionMethod = ResolveExtractionMethod(
                beforeFallback,
                afterFallback,
                before,
                after,
                beforeParts,
                afterParts);
            AddTextChangeRuns(
                before,
                after,
                beforeParts,
                afterParts,
                operations,
                extractionMethod,
                facts);
        }

        /// <summary>
        /// Refines one paired fallback-parser leaf through uniquely anchored text components.
        /// </summary>
        private static bool TryAddStructuredFallbackLeafFacts(
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after,
            ICollection<CodeChangeFact> facts)
        {
            if (!TryCreateStructuredTextChanges(
                before.Text,
                after.Text,
                out var changes)) {
                return false;
            }
            var refined = new List<CodeChangeFact>();
            foreach (var change in changes) {
                var oldPart = change.Before;
                var newPart = change.After;
                var beforeStart = oldPart is null
                    ? 0
                    : before.StartOffset + oldPart.Value.StartOffset;
                AddFact(
                    ResolveLeafAtomKind(before, after),
                    CodeChangeExtractionMethod.Diff,
                    oldPart is null
                        ? null
                        : CreateSpan(
                            before,
                            beforeStart,
                            before.StartOffset + oldPart.Value.EndOffset),
                    newPart is null
                        ? null
                        : CreateSpan(
                            after,
                            after.StartOffset + newPart.Value.StartOffset,
                            after.StartOffset + newPart.Value.EndOffset),
                    beforeStart,
                    refined);
            }
            foreach (var fact in refined) facts.Add(fact);
            return refined.Count > 0;
        }

        /// <summary>
        /// Maps one fallback-parser leaf pair to its retained atom category.
        /// </summary>
        private static CodeChangeAtomKind ResolveLeafAtomKind(
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after) =>
            (before?.Kind ?? after?.Kind) switch {
                CodeSyntaxLeafKind.Identifier => CodeChangeAtomKind.Identifier,
                CodeSyntaxLeafKind.Literal => CodeChangeAtomKind.Literal,
                CodeSyntaxLeafKind.Comment => CodeChangeAtomKind.Comment,
                _ => CodeChangeAtomKind.Other
            };

        /// <summary>
        /// Converts one atom edit script to independent insert, delete, and replace facts.
        /// </summary>
        private static void AddTextChangeRuns(
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after,
            IReadOnlyList<CodeEditTextPart> beforeParts,
            IReadOnlyList<CodeEditTextPart> afterParts,
            IReadOnlyList<LineEdit> operations,
            CodeChangeExtractionMethod extractionMethod,
            ICollection<CodeChangeFact> facts)
        {
            var oldRun = new List<CodeEditTextPart>();
            var newRun = new List<CodeEditTextPart>();
            var changedOperationStart = -1;
            void Flush(int nextOperationIndex)
            {
                if (oldRun.Count == 0 && newRun.Count == 0) return;
                var insertionAnchor = oldRun.Count > 0
                    ? before.StartOffset + oldRun[0].StartOffset
                    : FindTextInsertionOffset(
                        before,
                        beforeParts,
                        operations,
                        changedOperationStart,
                        nextOperationIndex);
                AddTextRunFacts(
                    before,
                    after,
                    oldRun,
                    newRun,
                    insertionAnchor,
                    extractionMethod,
                    facts);
                oldRun.Clear();
                newRun.Clear();
                changedOperationStart = -1;
            }
            for (var operationIndex = 0; operationIndex < operations.Count; operationIndex++) {
                var operation = operations[operationIndex];
                if (operation.Kind is LineEditKind.Equal) {
                    Flush(operationIndex);
                    continue;
                }
                changedOperationStart = changedOperationStart < 0
                    ? operationIndex
                    : changedOperationStart;
                if (operation.OldIndex is int oldIndex) {
                    oldRun.Add(beforeParts[oldIndex]);
                }
                if (operation.NewIndex is int newIndex) {
                    newRun.Add(afterParts[newIndex]);
                }
            }
            Flush(operations.Count);
        }

        /// <summary>
        /// Pairs compatible changed atoms and keeps unpaired atoms independent.
        /// </summary>
        private static void AddTextRunFacts(
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after,
            IReadOnlyList<CodeEditTextPart> beforeParts,
            IReadOnlyList<CodeEditTextPart> afterParts,
            int insertionAnchor,
            CodeChangeExtractionMethod extractionMethod,
            ICollection<CodeChangeFact> facts)
        {
            if (beforeParts.Count == afterParts.Count
                && beforeParts.Select(part => part.Kind).SequenceEqual(
                    afterParts.Select(part => part.Kind))) {
                for (var index = 0; index < beforeParts.Count; index++) {
                    AddNarrowedPartFact(
                        before,
                        beforeParts[index],
                        after,
                        afterParts[index],
                        extractionMethod,
                        facts);
                }
                return;
            }
            foreach (var part in beforeParts) {
                AddDeletedPartFact(
                    before,
                    part,
                    extractionMethod,
                    facts);
            }
            foreach (var part in afterParts) {
                AddInsertedPartFact(
                    after,
                    part,
                    insertionAnchor,
                    extractionMethod,
                    facts);
            }
        }

        /// <summary>
        /// Narrows one compatible atom replacement by common text edges.
        /// </summary>
        private static void AddNarrowedPartFact(
            CodeSyntaxLeaf before,
            CodeEditTextPart beforePart,
            CodeSyntaxLeaf after,
            CodeEditTextPart afterPart,
            CodeChangeExtractionMethod extractionMethod,
            ICollection<CodeChangeFact> facts)
        {
            if (beforePart.Kind is CodeEditTextPartKind.Whitespace) return;
            var prefix = 0;
            var sharedLength = Math.Min(beforePart.Text.Length, afterPart.Text.Length);
            var suffix = 0;
            if (beforePart.NarrowReplacement
                && afterPart.NarrowReplacement) {
                while (prefix < sharedLength
                    && beforePart.Text[prefix] == afterPart.Text[prefix]) {
                    prefix++;
                }
                while (suffix < beforePart.Text.Length - prefix
                    && suffix < afterPart.Text.Length - prefix
                    && beforePart.Text[beforePart.Text.Length - suffix - 1]
                        == afterPart.Text[afterPart.Text.Length - suffix - 1]) {
                    suffix++;
                }
            }
            var beforeStart = before.StartOffset + beforePart.StartOffset + prefix;
            var beforeEnd = before.StartOffset + beforePart.EndOffset - suffix;
            var afterStart = after.StartOffset + afterPart.StartOffset + prefix;
            var afterEnd = after.StartOffset + afterPart.EndOffset - suffix;
            AddFact(
                ToAtomKind(beforePart.Kind),
                extractionMethod,
                CreateSpan(before, beforeStart, beforeEnd),
                CreateSpan(after, afterStart, afterEnd),
                beforeStart,
                facts);
        }

        /// <summary>
        /// Adds every meaningful atom from one deleted leaf.
        /// </summary>
        private static void AddDeletedLeafFacts(
            CodeSyntaxLeaf leaf,
            bool fallback,
            ICollection<CodeChangeFact> facts)
        {
            var parts = leaf.Kind is CodeSyntaxLeafKind.Literal
                    && TryCreateStructuredTextParts(leaf, out var structuredParts)
                ? structuredParts
                : CreateTextParts(leaf);
            var extractionMethod = ResolveExtractionMethod(
                fallback,
                fallback,
                leaf,
                null,
                parts,
                []);
            foreach (var part in parts) {
                AddDeletedPartFact(
                    leaf,
                    part,
                    extractionMethod,
                    facts);
            }
        }

        /// <summary>
        /// Adds every meaningful atom from one inserted leaf.
        /// </summary>
        private static void AddInsertedLeafFacts(
            CodeSyntaxLeaf leaf,
            int? beforeAnchorOffset,
            bool fallback,
            ICollection<CodeChangeFact> facts)
        {
            var parts = leaf.Kind is CodeSyntaxLeafKind.Literal
                    && TryCreateStructuredTextParts(leaf, out var structuredParts)
                ? structuredParts
                : CreateTextParts(leaf);
            var extractionMethod = ResolveExtractionMethod(
                fallback,
                fallback,
                null,
                leaf,
                [],
                parts);
            foreach (var part in parts) {
                AddInsertedPartFact(
                    leaf,
                    part,
                    beforeAnchorOffset,
                    extractionMethod,
                    facts);
            }
        }

        /// <summary>
        /// Adds one deleted atom.
        /// </summary>
        private static void AddDeletedPartFact(
            CodeSyntaxLeaf leaf,
            CodeEditTextPart part,
            CodeChangeExtractionMethod extractionMethod,
            ICollection<CodeChangeFact> facts)
        {
            if (part.Kind is CodeEditTextPartKind.Whitespace) return;
            AddFact(
                ToAtomKind(part.Kind),
                extractionMethod,
                CreateSpan(
                    leaf,
                    leaf.StartOffset + part.StartOffset,
                    leaf.StartOffset + part.EndOffset),
                after: null,
                beforeAnchorOffset: null,
                facts);
        }

        /// <summary>
        /// Adds one inserted atom.
        /// </summary>
        private static void AddInsertedPartFact(
            CodeSyntaxLeaf leaf,
            CodeEditTextPart part,
            int? beforeAnchorOffset,
            CodeChangeExtractionMethod extractionMethod,
            ICollection<CodeChangeFact> facts)
        {
            if (part.Kind is CodeEditTextPartKind.Whitespace) return;
            AddFact(
                ToAtomKind(part.Kind),
                extractionMethod,
                before: null,
                CreateSpan(
                    leaf,
                    leaf.StartOffset + part.StartOffset,
                    leaf.StartOffset + part.EndOffset),
                beforeAnchorOffset,
                facts);
        }

        /// <summary>
        /// Adds one fact after deriving its operation from populated source sides.
        /// </summary>
        private static void AddFact(
            CodeChangeAtomKind atomKind,
            CodeChangeExtractionMethod extractionMethod,
            CodeChangeSourceSpan before,
            CodeChangeSourceSpan after,
            int? beforeAnchorOffset,
            ICollection<CodeChangeFact> facts)
        {
            if (before is null && after is null) return;
            var kind = before is null
                ? CodeChangeFactKind.Insert
                : after is null
                    ? CodeChangeFactKind.Delete
                    : CodeChangeFactKind.Replace;
            facts.Add(new CodeChangeFact(
                kind,
                atomKind,
                extractionMethod,
                before,
                after,
                kind is CodeChangeFactKind.Insert
                    ? beforeAnchorOffset
                    : null));
        }

        /// <summary>
        /// Creates one bounded non-whitespace span.
        /// </summary>
        private static CodeChangeSourceSpan CreateSpan(
            CodeSyntaxLeaf leaf,
            int startOffset,
            int endOffset)
        {
            if (leaf is null) return null;
            var start = Math.Clamp(startOffset, leaf.StartOffset, leaf.EndOffset);
            var end = Math.Clamp(endOffset, start, leaf.EndOffset);
            var relativeStart = start - leaf.StartOffset;
            var length = Math.Min(
                end - start,
                Math.Max(0, leaf.Text.Length - relativeStart));
            return length > 0
                && leaf.Text.AsSpan(relativeStart, length)
                    .ContainsAnyExcept(" \t\r\n")
                    ? new CodeChangeSourceSpan(start, end, leaf)
                    : null;
        }

        /// <summary>
        /// Splits one leaf into identifiers, numbers, literals, delimiters, and maximal operator runs.
        /// </summary>
        private static IReadOnlyList<CodeEditTextPart> CreateTextParts(
            CodeSyntaxLeaf leaf)
        {
            if (leaf.Kind is CodeSyntaxLeafKind.Identifier) {
                return [new CodeEditTextPart(
                    0,
                    leaf.Text.Length,
                    CodeEditTextPartKind.Identifier,
                    leaf.Text,
                    NarrowReplacement: false)];
            }
            if (leaf.Kind is CodeSyntaxLeafKind.Literal) {
                return [new CodeEditTextPart(
                    0,
                    leaf.Text.Length,
                    CodeEditTextPartKind.Literal,
                    leaf.Text)];
            }
            if (leaf.Kind is CodeSyntaxLeafKind.Comment) {
                return [new CodeEditTextPart(
                    0,
                    leaf.Text.Length,
                    CodeEditTextPartKind.Comment,
                    leaf.Text)];
            }
            var parts = new List<CodeEditTextPart>();
            for (var start = 0; start < leaf.Text.Length;) {
                var kind = GetTextPartKind(leaf.Text[start]);
                var end = FindTextPartEnd(leaf.Text, start, kind);
                parts.Add(new CodeEditTextPart(
                    start,
                    end,
                    kind,
                    leaf.Text[start..end],
                    NarrowReplacement: kind is not CodeEditTextPartKind.Identifier));
                start = end;
            }
            return parts;
        }

        /// <summary>
        /// Splits one safe literal, comment, or parser-owned text fragment into offset-preserving structural components.
        /// </summary>
        /// <param name="leaf">Syntax leaf containing structured text.</param>
        /// <param name="parts">Structured literal parts when safe subdivision is available.</param>
        /// <returns><see langword="true"/> when the text is safe to align structurally.</returns>
        private static bool TryCreateStructuredTextParts(
            CodeSyntaxLeaf leaf,
            out IReadOnlyList<CodeEditTextPart> parts)
        {
            parts = null;
            var text = leaf?.Text;
            var comment = leaf?.Kind is CodeSyntaxLeafKind.Comment;
            var parserText = IsSimpleTextContentLeaf(leaf);
            var literal = leaf?.Kind is CodeSyntaxLeafKind.Literal;
            if ((!literal && !comment && !parserText)
                || string.IsNullOrEmpty(text)
                || literal && HasNonSimpleLiteralAncestor(leaf.Node)
                || HasParserRecoveryAncestor(leaf.Node)) {
                return false;
            }
            var quoted = literal
                && text.Length >= 2
                && text[0] is '"' or '\''
                && text[^1] == text[0];
            if (literal && !quoted && !parserText) return false;
            var startContent = quoted ? 1 : 0;
            var endContent = quoted ? text.Length - 1 : text.Length;
            var content = text.AsSpan(
                startContent,
                endContent - startContent);
            var backslashPolicy = comment || parserText
                ? LiteralBackslashPolicy.Separator
                : ResolveLiteralBackslashPolicy(leaf);
            if ((backslashPolicy is LiteralBackslashPolicy.Reject
                    && content.Contains('\\'))
                || content.ContainsAny('\r', '\n')) {
                return false;
            }
            var structured = new List<CodeEditTextPart>();
            var partKind = comment
                ? CodeEditTextPartKind.Comment
                : CodeEditTextPartKind.Literal;
            if (quoted) {
                structured.Add(new CodeEditTextPart(
                    0,
                    1,
                    partKind,
                    text[..1],
                    NarrowReplacement: false));
            }
            for (var start = startContent; start < endContent;) {
                var end = FindStructuredTextPartEnd(
                    text,
                    start,
                    endContent,
                    backslashPolicy);
                structured.Add(new CodeEditTextPart(
                    start,
                    end,
                    partKind,
                    text[start..end],
                    NarrowReplacement: false));
                start = end;
            }
            if (quoted) {
                structured.Add(new CodeEditTextPart(
                    endContent,
                    text.Length,
                    partKind,
                    text[endContent..],
                    NarrowReplacement: false));
            }
            parts = structured;
            return true;
        }

        /// <summary>
        /// Returns whether one parser leaf is safe parser-owned textual content.
        /// </summary>
        /// <param name="leaf">Parser leaf to classify.</param>
        /// <returns><see langword="true"/> for parser-owned text content.</returns>
        private static bool IsSimpleTextContentLeaf(CodeSyntaxLeaf leaf)
        {
            var node = leaf?.Node;
            var token = node?.Type?.ToLowerInvariant() ?? string.Empty;
            if (string.Equals(
                    leaf?.LanguageId,
                    "json",
                    StringComparison.Ordinal)
                && token == "string_content") {
                return node.Parent is null
                    || !node.Parent.Text.Contains('\\');
            }
            return token is "text" or "chardata"
                || token.Contains("content", StringComparison.Ordinal)
                || token.Contains("fragment", StringComparison.Ordinal)
                || token.Contains("attvalue", StringComparison.Ordinal)
                || (token.Contains("quote", StringComparison.Ordinal)
                    && token.Contains("scalar", StringComparison.Ordinal));
        }

        /// <summary>
        /// Resolves whether one exact parser literal form treats backslash as data.
        /// </summary>
        /// <param name="leaf">Literal leaf with language and parser-token identity.</param>
        /// <returns>Backslash handling proven for the literal form.</returns>
        private static LiteralBackslashPolicy ResolveLiteralBackslashPolicy(
            CodeSyntaxLeaf leaf)
        {
            var token = leaf?.Node?.Type;
            if (string.Equals(
                    leaf?.LanguageId,
                    "xml",
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(token, "AttValue", StringComparison.Ordinal)) {
                return LiteralBackslashPolicy.Separator;
            }
            if (string.Equals(
                    leaf?.LanguageId,
                    "yaml",
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    token,
                    "single_quote_scalar",
                    StringComparison.Ordinal)) {
                return LiteralBackslashPolicy.Separator;
            }
            return LiteralBackslashPolicy.Reject;
        }

        /// <summary>
        /// Returns whether one literal leaf is nested in parser-declared non-simple string syntax.
        /// </summary>
        /// <param name="node">Literal leaf to inspect.</param>
        /// <returns><see langword="true"/> for raw, verbatim, interpolated, template, or heredoc syntax.</returns>
        private static bool HasNonSimpleLiteralAncestor(CodeSyntaxNode node)
        {
            for (var candidate = node;
                candidate is not null;
                candidate = candidate.Parent) {
                var token = candidate.Type?.ToLowerInvariant() ?? string.Empty;
                if (ContainsSyntaxWord(token, "raw")
                    || token.Contains("verbatim", StringComparison.Ordinal)
                    || token.Contains("heredoc", StringComparison.Ordinal)
                    || token.Contains("format_string", StringComparison.Ordinal)
                    || token.Contains("interpolated_string", StringComparison.Ordinal)
                    || token.Contains("string_interpolation", StringComparison.Ordinal)
                    || token.Contains("template_string", StringComparison.Ordinal)
                    || token.Contains("template_literal", StringComparison.Ordinal)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns whether one underscore-delimited parser token contains an exact word.
        /// </summary>
        private static bool ContainsSyntaxWord(
            string token,
            string word) =>
            string.Equals(token, word, StringComparison.Ordinal)
            || token.StartsWith($"{word}_", StringComparison.Ordinal)
            || token.EndsWith($"_{word}", StringComparison.Ordinal)
            || token.Contains($"_{word}_", StringComparison.Ordinal);

        /// <summary>
        /// Returns whether parser recovery participates in one literal leaf's ancestry.
        /// </summary>
        /// <param name="node">Literal leaf to inspect.</param>
        /// <returns><see langword="true"/> when parser recovery is present.</returns>
        private static bool HasParserRecoveryAncestor(CodeSyntaxNode node)
        {
            for (var candidate = node;
                candidate is not null;
                candidate = candidate.Parent) {
                if (CodeSyntaxSafety.IsParserRecoveryNode(candidate)) return true;
            }
            return false;
        }

        /// <summary>
        /// Finds one maximal dotted-word or structural-separator run inside a literal.
        /// </summary>
        /// <param name="text">Complete literal text.</param>
        /// <param name="start">Inclusive component start.</param>
        /// <param name="endContent">Exclusive content boundary before the closing quote.</param>
        /// <param name="backslashPolicy">Literal-form backslash semantics.</param>
        /// <returns>Exclusive component end.</returns>
        private static int FindStructuredTextPartEnd(
            string text,
            int start,
            int endContent,
            LiteralBackslashPolicy backslashPolicy)
        {
            var separator = IsLiteralStructuralSeparator(
                text[start],
                backslashPolicy);
            var end = start + 1;
            while (end < endContent
                && IsLiteralStructuralSeparator(
                    text[end],
                    backslashPolicy) == separator
                && (!separator
                    || char.IsWhiteSpace(text[start]) == char.IsWhiteSpace(text[end])
                    && (char.IsWhiteSpace(text[start])
                        || text[start] == text[end]))) {
                end++;
            }
            return end;
        }

        /// <summary>
        /// Returns whether one literal character is a strong structure-preserving separator.
        /// </summary>
        /// <param name="value">Literal character.</param>
        /// <param name="backslashPolicy">Literal-form backslash semantics.</param>
        /// <returns><see langword="true"/> for an alignment separator.</returns>
        private static bool IsLiteralStructuralSeparator(
            char value,
            LiteralBackslashPolicy backslashPolicy) =>
            char.IsWhiteSpace(value)
            || value is '/' or ':' or ';' or ',' or '?' or '&' or '=' or '#' or '@'
            || value is '\\' && backslashPolicy is LiteralBackslashPolicy.Separator;

        /// <summary>
        /// Finds the exclusive end of one generic lexical atom.
        /// </summary>
        private static int FindTextPartEnd(
            string text,
            int start,
            CodeEditTextPartKind kind)
        {
            var end = start + 1;
            if (kind is CodeEditTextPartKind.Literal) {
                var quote = text[start];
                var escaped = false;
                while (end < text.Length) {
                    var value = text[end++];
                    if (escaped) {
                        escaped = false;
                    }
                    else if (value is '\\') {
                        escaped = true;
                    }
                    else if (value == quote) {
                        break;
                    }
                }
                return end;
            }
            if (kind is CodeEditTextPartKind.Delimiter
                or CodeEditTextPartKind.Other) {
                return end;
            }
            while (end < text.Length
                && GetTextPartKind(text[end]) == kind) {
                end++;
            }
            return end;
        }

        /// <summary>
        /// Classifies one source character for generic lexical alignment.
        /// </summary>
        private static CodeEditTextPartKind GetTextPartKind(char value)
        {
            if (char.IsWhiteSpace(value)) return CodeEditTextPartKind.Whitespace;
            if (char.IsLetter(value) || value is '_') return CodeEditTextPartKind.Identifier;
            if (char.IsDigit(value)) return CodeEditTextPartKind.Number;
            if (value is '"' or '\'') return CodeEditTextPartKind.Literal;
            if (value is '(' or ')' or '[' or ']' or '{' or '}' or ';' or ',') {
                return CodeEditTextPartKind.Delimiter;
            }
            return char.IsPunctuation(value) || char.IsSymbol(value)
                ? CodeEditTextPartKind.Operator
                : CodeEditTextPartKind.Other;
        }

        /// <summary>
        /// Maps private lexical categories to the persisted fact vocabulary.
        /// </summary>
        private static CodeChangeAtomKind ToAtomKind(
            CodeEditTextPartKind kind) =>
            kind switch {
                CodeEditTextPartKind.Identifier => CodeChangeAtomKind.Identifier,
                CodeEditTextPartKind.Number => CodeChangeAtomKind.Number,
                CodeEditTextPartKind.Literal => CodeChangeAtomKind.Literal,
                CodeEditTextPartKind.Operator => CodeChangeAtomKind.Operator,
                CodeEditTextPartKind.Delimiter => CodeChangeAtomKind.Delimiter,
                CodeEditTextPartKind.Comment => CodeChangeAtomKind.Comment,
                CodeEditTextPartKind.Whitespace => CodeChangeAtomKind.Whitespace,
                _ => CodeChangeAtomKind.Other
            };

        /// <summary>
        /// Resolves syntactic, lexical, or raw-diff provenance for one atom group.
        /// </summary>
        private static CodeChangeExtractionMethod ResolveExtractionMethod(
            bool beforeFallback,
            bool afterFallback,
            CodeSyntaxLeaf before,
            CodeSyntaxLeaf after,
            IReadOnlyList<CodeEditTextPart> beforeParts,
            IReadOnlyList<CodeEditTextPart> afterParts)
        {
            if (beforeFallback || afterFallback) {
                return CodeChangeExtractionMethod.Diff;
            }
            var composite = IsCompositeLeaf(before, beforeParts)
                || IsCompositeLeaf(after, afterParts);
            return composite
                ? CodeChangeExtractionMethod.Lexical
                : CodeChangeExtractionMethod.Syntactic;
        }

        /// <summary>
        /// Reports whether one parser leaf contains several meaningful lexical atoms.
        /// </summary>
        private static bool IsCompositeLeaf(
            CodeSyntaxLeaf leaf,
            IReadOnlyList<CodeEditTextPart> parts) =>
            leaf is not null
                && leaf.Kind is CodeSyntaxLeafKind.Other
                && (parts ?? []).Count(part =>
                    part.Kind is not CodeEditTextPartKind.Whitespace) > 1;

        /// <summary>
        /// Locates a pure insertion inside one paired composite leaf.
        /// </summary>
        private static int FindTextInsertionOffset(
            CodeSyntaxLeaf before,
            IReadOnlyList<CodeEditTextPart> beforeParts,
            IReadOnlyList<LineEdit> operations,
            int insertionStart,
            int insertionEnd)
        {
            for (var index = insertionStart - 1; index >= 0; index--) {
                if (operations[index].OldIndex is int oldIndex) {
                    return before.StartOffset + beforeParts[oldIndex].EndOffset;
                }
            }
            for (var index = insertionEnd; index < operations.Count; index++) {
                if (operations[index].OldIndex is int oldIndex) {
                    return before.StartOffset + beforeParts[oldIndex].StartOffset;
                }
            }
            return before.StartOffset;
        }

        /// <summary>
        /// Clips facts to authoritative changed lines and removes duplicates.
        /// </summary>
        private static IReadOnlyList<CodeChangeFact> ClipAndOrderFacts(
            IReadOnlyList<CodeChangeFact> facts,
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after)
        {
            var clipped = new List<CodeChangeFact>();
            foreach (var fact in facts ?? []) {
                var oldSpan = ClipSpanToLines(
                    before,
                    fact.Before,
                    region.OldStart,
                    region.OldCount);
                var newSpan = ClipSpanToLines(
                    after,
                    fact.After,
                    region.NewStart,
                    region.NewCount);
                var anchor = ClipAnchorToLines(
                    before,
                    fact.BeforeAnchorOffset,
                    region.OldStart,
                    region.OldCount);
                if (oldSpan is null && newSpan is null) continue;
                var kind = oldSpan is null
                    ? CodeChangeFactKind.Insert
                    : newSpan is null
                        ? CodeChangeFactKind.Delete
                        : CodeChangeFactKind.Replace;
                clipped.Add(fact with {
                    Kind = kind,
                    Before = oldSpan,
                    After = newSpan,
                    BeforeAnchorOffset = kind is CodeChangeFactKind.Insert
                        ? anchor
                        : null
                });
            }
            return OrderFacts(clipped);
        }

        /// <summary>
        /// Clips one source range to an inclusive changed-line window.
        /// </summary>
        private static CodeChangeSourceSpan ClipSpanToLines(
            CodeShapeSource source,
            CodeChangeSourceSpan span,
            int startLine,
            int lineCount)
        {
            if (source is null
                || span is null
                || lineCount <= 0
                || !source.TryGetLineOffsets(startLine, out var startOffset, out _)
                || !source.TryGetLineOffsets(
                    startLine + lineCount - 1,
                    out _,
                    out var endOffset)) {
                return null;
            }
            var start = Math.Max(span.StartOffset, startOffset);
            var end = Math.Min(span.EndOffset, endOffset);
            return end > start
                && source.Content.AsSpan(start, end - start)
                    .ContainsAnyExcept(" \t\r\n")
                    ? span with {
                        StartOffset = start,
                        EndOffset = end
                    }
                    : null;
        }

        /// <summary>
        /// Retains one insertion point when it belongs to the old changed window or boundary.
        /// </summary>
        private static int? ClipAnchorToLines(
            CodeShapeSource source,
            int? offset,
            int startLine,
            int lineCount)
        {
            if (source is null || offset is null) return null;
            if (lineCount == 0) return Math.Clamp(offset.Value, 0, source.Content.Length);
            if (lineCount < 0
                || !source.TryGetLineOffsets(startLine, out var startOffset, out _)
                || !source.TryGetLineOffsets(
                    startLine + lineCount - 1,
                    out _,
                    out var endOffset)) {
                return null;
            }
            return offset >= startOffset && offset <= endOffset
                ? offset
                : null;
        }

        /// <summary>
        /// Creates exact raw-diff facts when syntax alignment provides no atoms.
        /// </summary>
        private static IReadOnlyList<CodeChangeFact> CreateDiffFacts(
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after)
        {
            var oldSpans = CreateLineSpans(
                before,
                region.OldStart,
                region.OldCount);
            var newSpans = CreateLineSpans(
                after,
                region.NewStart,
                region.NewCount);
            var facts = new List<CodeChangeFact>();
            var pairCount = Math.Min(oldSpans.Count, newSpans.Count);
            for (var index = 0; index < pairCount; index++) {
                AddWhitespaceDiffLineFacts(
                    before,
                    oldSpans[index],
                    after,
                    newSpans[index],
                    facts);
                if (!TryAddStructuredDiffLineFacts(
                    before,
                    oldSpans[index],
                    after,
                    newSpans[index],
                    facts)) {
                    var oldSpan = TrimOuterWhitespace(before, oldSpans[index]);
                    var newSpan = TrimOuterWhitespace(after, newSpans[index]);
                    if (oldSpan is not null || newSpan is not null) {
                        AddFact(
                            CodeChangeAtomKind.Other,
                            CodeChangeExtractionMethod.Diff,
                            oldSpan,
                            newSpan,
                            oldSpan?.StartOffset,
                            facts);
                    }
                }
            }
            for (var index = pairCount; index < oldSpans.Count; index++) {
                AddFact(
                    CodeChangeAtomKind.Other,
                    CodeChangeExtractionMethod.Diff,
                    oldSpans[index],
                    after: null,
                    beforeAnchorOffset: null,
                    facts);
            }
            int? anchor = before is null
                ? null
                : FallbackInsertionOffset(before, region);
            for (var index = pairCount; index < newSpans.Count; index++) {
                AddFact(
                    CodeChangeAtomKind.Other,
                    CodeChangeExtractionMethod.Diff,
                    before: null,
                    newSpans[index],
                    anchor,
                    facts);
            }
            return facts;
        }

        /// <summary>
        /// Excludes unchanged outer whitespace from one coarse fallback span.
        /// Changed whitespace is represented independently by lexical whitespace facts.
        /// </summary>
        private static CodeChangeSourceSpan TrimOuterWhitespace(
            CodeShapeSource source,
            CodeChangeSourceSpan span)
        {
            if (source is null || span is null) return null;
            var start = span.StartOffset;
            var end = span.EndOffset;
            while (start < end && char.IsWhiteSpace(source.Content[start])) start++;
            while (end > start && char.IsWhiteSpace(source.Content[end - 1])) end--;
            return start < end
                ? new CodeChangeSourceSpan(start, end, Leaf: null)
                : null;
        }

        /// <summary>
        /// Retains changed whitespace parts independently from semantic text alignment.
        /// </summary>
        private static void AddWhitespaceDiffLineFacts(
            CodeShapeSource before,
            CodeChangeSourceSpan oldSpan,
            CodeShapeSource after,
            CodeChangeSourceSpan newSpan,
            ICollection<CodeChangeFact> facts)
        {
            if (before is null || after is null || oldSpan is null || newSpan is null) {
                return;
            }
            var oldParts = CreateStructuredDiffLineParts(
                before.Content[oldSpan.StartOffset..oldSpan.EndOffset]);
            var newParts = CreateStructuredDiffLineParts(
                after.Content[newSpan.StartOffset..newSpan.EndOffset]);
            if (!UnifiedDiff.TryComputeLineEditScript(
                [.. oldParts.Select(PartSignature)],
                [.. newParts.Select(PartSignature)],
                workBudget: null,
                out var operations)) {
                return;
            }
            foreach (var operation in operations.Where(operation =>
                operation.Kind is not LineEditKind.Equal)) {
                if (operation.OldIndex is int oldIndex
                    && oldParts[oldIndex].Kind is CodeEditTextPartKind.Whitespace) {
                    AddFact(
                        CodeChangeAtomKind.Whitespace,
                        CodeChangeExtractionMethod.Lexical,
                        CreateDiffPartSpan(oldSpan, oldParts[oldIndex]),
                        after: null,
                        beforeAnchorOffset: null,
                        facts);
                }
                if (operation.NewIndex is int newIndex
                    && newParts[newIndex].Kind is CodeEditTextPartKind.Whitespace) {
                    AddFact(
                        CodeChangeAtomKind.Whitespace,
                        CodeChangeExtractionMethod.Lexical,
                        before: null,
                        CreateDiffPartSpan(newSpan, newParts[newIndex]),
                        oldSpan.StartOffset,
                        facts);
                }
            }
        }

        /// <summary>
        /// Subdivides one paired raw-diff line only when exact lexical anchors make every replacement unambiguous.
        /// </summary>
        /// <param name="before">Old parsed source.</param>
        /// <param name="oldSpan">Trimmed old line span.</param>
        /// <param name="after">New parsed source.</param>
        /// <param name="newSpan">Trimmed new line span.</param>
        /// <param name="facts">Destination fact collection.</param>
        /// <returns><see langword="true"/> when narrower facts safely replaced the coarse line pair.</returns>
        private static bool TryAddStructuredDiffLineFacts(
            CodeShapeSource before,
            CodeChangeSourceSpan oldSpan,
            CodeShapeSource after,
            CodeChangeSourceSpan newSpan,
            ICollection<CodeChangeFact> facts)
        {
            if (before is null || after is null
                || oldSpan is null || newSpan is null) {
                return false;
            }
            var oldText = before.Content[
                oldSpan.StartOffset..oldSpan.EndOffset];
            var newText = after.Content[
                newSpan.StartOffset..newSpan.EndOffset];
            if (!TryCreateStructuredTextChanges(
                oldText,
                newText,
                out var changes)) {
                return false;
            }
            var refined = new List<CodeChangeFact>();
            foreach (var change in changes) {
                var oldPart = change.Before;
                var newPart = change.After;
                var atomKind = ToAtomKind(
                    oldPart?.Kind
                    ?? newPart?.Kind
                    ?? CodeEditTextPartKind.Other);
                AddFact(
                    atomKind,
                    atomKind is CodeChangeAtomKind.Whitespace
                        ? CodeChangeExtractionMethod.Lexical
                        : CodeChangeExtractionMethod.Diff,
                    oldPart is null
                        ? null
                        : CreateDiffPartSpan(oldSpan, oldPart.Value),
                    newPart is null
                        ? null
                        : CreateDiffPartSpan(newSpan, newPart.Value),
                    oldPart is null
                        ? oldSpan.StartOffset
                        : oldSpan.StartOffset + oldPart.Value.StartOffset,
                    refined);
            }
            foreach (var fact in refined) facts.Add(fact);
            return refined.Count > 0;
        }

        /// <summary>
        /// Aligns dotted text components only when unique anchors make every replacement unambiguous.
        /// </summary>
        private static bool TryCreateStructuredTextChanges(
            string oldText,
            string newText,
            out IReadOnlyList<StructuredTextChange> changes)
        {
            changes = null;
            var oldParts = CreateStructuredDiffLineParts(oldText);
            var newParts = CreateStructuredDiffLineParts(newText);
            if (!HasUniqueStableDiffAnchor(oldParts, newParts)
                || !UnifiedDiff.TryComputeLineEditScript(
                    [.. oldParts.Select(PartSignature)],
                    [.. newParts.Select(PartSignature)],
                    workBudget: null,
                    out var operations)) {
                return false;
            }
            var refined = new List<StructuredTextChange>();
            var oldRun = new List<CodeEditTextPart>();
            var newRun = new List<CodeEditTextPart>();
            var valid = true;
            void Flush()
            {
                if (!valid || oldRun.Count == 0 && newRun.Count == 0) return;
                var meaningfulOld = oldRun
                    .Where(part => part.Kind is not CodeEditTextPartKind.Whitespace)
                    .ToList();
                var meaningfulNew = newRun
                    .Where(part => part.Kind is not CodeEditTextPartKind.Whitespace)
                    .ToList();
                var produced = false;
                if (meaningfulOld.Count > 0 && meaningfulNew.Count > 0) {
                    if (meaningfulOld.Count != 1 || meaningfulNew.Count != 1) {
                        valid = false;
                        return;
                    }
                    refined.Add(new StructuredTextChange(
                        meaningfulOld[0],
                        meaningfulNew[0]));
                    produced = true;
                }
                else if (meaningfulOld.Count > 0) {
                    refined.AddRange(meaningfulOld.Select(part =>
                        new StructuredTextChange(part, After: null)));
                    produced = true;
                }
                else if (meaningfulNew.Count > 0) {
                    refined.AddRange(meaningfulNew.Select(part =>
                        new StructuredTextChange(Before: null, part)));
                    produced = true;
                }
                var whitespaceOld = oldRun
                    .Where(part => part.Kind is CodeEditTextPartKind.Whitespace)
                    .ToList();
                var whitespaceNew = newRun
                    .Where(part => part.Kind is CodeEditTextPartKind.Whitespace)
                    .ToList();
                if (whitespaceOld.Count > 0 || whitespaceNew.Count > 0) {
                    refined.Add(new StructuredTextChange(
                        MergeTextParts(
                            whitespaceOld,
                            CodeEditTextPartKind.Whitespace),
                        MergeTextParts(
                            whitespaceNew,
                            CodeEditTextPartKind.Whitespace)));
                    produced = true;
                }
                if (!produced) {
                    valid = false;
                }
                oldRun.Clear();
                newRun.Clear();
            }
            foreach (var operation in operations) {
                if (operation.Kind is LineEditKind.Equal) {
                    Flush();
                    continue;
                }
                if (operation.OldIndex is int oldIndex) {
                    oldRun.Add(oldParts[oldIndex]);
                }
                if (operation.NewIndex is int newIndex) {
                    newRun.Add(newParts[newIndex]);
                }
            }
            Flush();
            if (!valid || refined.Count == 0
                || !refined.Any(change =>
                    IsNarrowerThan(change.Before, oldText.Length)
                    || IsNarrowerThan(change.After, newText.Length))) {
                return false;
            }
            changes = refined;
            return true;
        }

        /// <summary>
        /// Merges one contiguous text-part run while retaining exact relative offsets.
        /// </summary>
        private static CodeEditTextPart? MergeTextParts(
            IReadOnlyList<CodeEditTextPart> parts,
            CodeEditTextPartKind kind)
        {
            if (parts is not { Count: > 0 }) return null;
            return new CodeEditTextPart(
                parts[0].StartOffset,
                parts[^1].EndOffset,
                kind,
                string.Concat(parts.Select(part => part.Text)),
                NarrowReplacement: false);
        }

        /// <summary>
        /// Returns whether one optional component is narrower than its containing text.
        /// </summary>
        private static bool IsNarrowerThan(
            CodeEditTextPart? part,
            int textLength) =>
            part is not null
            && (part.Value.StartOffset > 0
                || part.Value.EndOffset < textLength);

        /// <summary>
        /// Splits one raw-diff line into offset-preserving dotted components and strong separators.
        /// </summary>
        /// <param name="text">Trimmed line text.</param>
        /// <returns>Bounded-alignment components.</returns>
        private static IReadOnlyList<CodeEditTextPart> CreateStructuredDiffLineParts(
            string text)
        {
            var parts = new List<CodeEditTextPart>();
            for (var start = 0; start < text.Length;) {
                var end = FindStructuredTextPartEnd(
                    text,
                    start,
                    text.Length,
                    LiteralBackslashPolicy.Separator);
                var kind = char.IsWhiteSpace(text[start])
                    ? CodeEditTextPartKind.Whitespace
                    : IsLiteralStructuralSeparator(
                        text[start],
                        LiteralBackslashPolicy.Separator)
                            ? CodeEditTextPartKind.Delimiter
                            : CodeEditTextPartKind.Other;
                parts.Add(new CodeEditTextPart(
                    start,
                    end,
                    kind,
                    text[start..end],
                    NarrowReplacement: false));
                start = end;
            }
            return parts;
        }

        /// <summary>
        /// Returns whether paired raw lines share an exact non-whitespace anchor unique on both sides.
        /// </summary>
        /// <param name="oldParts">Old line components.</param>
        /// <param name="newParts">New line components.</param>
        /// <returns><see langword="true"/> when one stable anchor prevents positional pairing.</returns>
        private static bool HasUniqueStableDiffAnchor(
            IReadOnlyList<CodeEditTextPart> oldParts,
            IReadOnlyList<CodeEditTextPart> newParts)
        {
            var oldCounts = oldParts
                .Where(part => part.Kind is not CodeEditTextPartKind.Whitespace)
                .GroupBy(PartSignature)
                .ToDictionary(group => group.Key, group => group.Count());
            var newCounts = newParts
                .Where(part => part.Kind is not CodeEditTextPartKind.Whitespace)
                .GroupBy(PartSignature)
                .ToDictionary(group => group.Key, group => group.Count());
            return oldCounts.Any(pair =>
                pair.Value == 1
                && newCounts.TryGetValue(pair.Key, out var count)
                && count == 1);
        }

        /// <summary>
        /// Projects one raw-line component back to its exact source range.
        /// </summary>
        /// <param name="lineSpan">Containing trimmed line span.</param>
        /// <param name="part">Relative line component.</param>
        /// <returns>Exact raw-diff component span.</returns>
        private static CodeChangeSourceSpan CreateDiffPartSpan(
            CodeChangeSourceSpan lineSpan,
            CodeEditTextPart part) =>
            new(
                lineSpan.StartOffset + part.StartOffset,
                lineSpan.StartOffset + part.EndOffset,
                Leaf: null);

        /// <summary>
        /// Creates one complete raw source range per changed line.
        /// </summary>
        private static IReadOnlyList<CodeChangeSourceSpan> CreateLineSpans(
            CodeShapeSource source,
            int startLine,
            int lineCount)
        {
            if (source is null || lineCount <= 0) return [];
            var spans = new List<CodeChangeSourceSpan>();
            for (var line = startLine; line < startLine + lineCount; line++) {
                if (!source.TryGetLineOffsets(line, out var start, out var end)) {
                    continue;
                }
                if (end > start) {
                    spans.Add(new CodeChangeSourceSpan(start, end, null));
                }
            }
            return spans;
        }

        /// <summary>
        /// Returns facts in deterministic source order without duplicates.
        /// </summary>
        private static IReadOnlyList<CodeChangeFact> OrderFacts(
            IEnumerable<CodeChangeFact> facts) =>
            [.. (facts ?? [])
                .DistinctBy(fact => (
                    fact.Kind,
                    fact.AtomKind,
                    fact.ExtractionMethod,
                    fact.Before?.StartOffset,
                    fact.Before?.EndOffset,
                    fact.After?.StartOffset,
                    fact.After?.EndOffset,
                    fact.BeforeAnchorOffset))
                .OrderBy(fact =>
                    fact.Before?.StartOffset
                    ?? fact.BeforeAnchorOffset
                    ?? int.MaxValue)
                .ThenBy(fact => fact.After?.StartOffset ?? int.MaxValue)
                .ThenBy(fact => fact.Kind)
                .ThenBy(fact => fact.AtomKind)];

        /// <summary>
        /// Returns syntax leaves intersecting one inclusive changed-line range.
        /// </summary>
        private static IReadOnlyList<CodeSyntaxLeaf> LeavesInRange(
            CodeShapeSource source,
            IReadOnlyList<CodeSyntaxLeaf> leaves,
            int startLine,
            int lineCount)
        {
            if (source is null
                || lineCount <= 0
                || !source.TryGetLineOffsets(
                    startLine,
                    out var startOffset,
                    out _)
                || !source.TryGetLineOffsets(
                    startLine + lineCount - 1,
                    out _,
                    out var endOffset)) {
                return [];
            }
            return [.. (leaves ?? [])
                .Where(leaf =>
                    leaf.EndOffset > startOffset
                    && leaf.StartOffset < endOffset)];
        }

        /// <summary>
        /// Creates the comparison identity for one syntax leaf.
        /// </summary>
        private static string Signature(CodeSyntaxLeaf leaf) =>
            string.Join(
                '\u001f',
                leaf.Kind,
                leaf.Node.Type,
                leaf.Text);

        /// <summary>
        /// Creates the comparison identity for one lexical atom.
        /// </summary>
        private static string PartSignature(CodeEditTextPart part) =>
            string.Join(
                '\u001f',
                part.Kind,
                part.Text);

        /// <summary>
        /// Stable parser identity used to pair changed leaves.
        /// </summary>
        private static string LeafKind(CodeSyntaxLeaf leaf) =>
            string.Join(
                '\u001f',
                leaf.Kind,
                leaf.Node.Type);

        /// <summary>
        /// Finds an old-side insertion point from adjacent aligned syntax leaves.
        /// </summary>
        private static int? FindInsertionOffset(
            CodeShapeSource before,
            IReadOnlyList<CodeSyntaxLeaf> beforeLeaves,
            IReadOnlyList<LineEdit> operations,
            EditRegion region,
            int insertionStart,
            int insertionEnd)
        {
            if (before is null) return null;
            for (var index = insertionStart - 1; index >= 0; index--) {
                if (operations[index].OldIndex is int oldIndex) {
                    return beforeLeaves[oldIndex].EndOffset;
                }
            }
            for (var index = insertionEnd; index < operations.Count; index++) {
                if (operations[index].OldIndex is int oldIndex) {
                    return beforeLeaves[oldIndex].StartOffset;
                }
            }
            return FallbackInsertionOffset(before, region);
        }

        /// <summary>
        /// Resolves a line-level insertion boundary when no adjacent old atom exists.
        /// </summary>
        private static int FallbackInsertionOffset(
            CodeShapeSource before,
            EditRegion region)
        {
            var boundaryLine = region.OldCount == 0
                ? region.OldStart + 1
                : region.OldStart;
            return before.TryGetLineOffsets(
                boundaryLine,
                out var start,
                out _)
                    ? start
                    : before.Content.Length;
        }

        /// <summary>
        /// Reports whether one source side uses line-oriented fallback parsing.
        /// </summary>
        private static bool IsFallback(CodeShapeSource source) =>
            source?.Syntax.FallbackReason is not CodeParsingFallbackReason.None;

        /// <summary>
        /// Unambiguously aligned structured-text deletion or replacement.
        /// </summary>
        private readonly record struct StructuredTextChange(
            CodeEditTextPart? Before,
            CodeEditTextPart? After);

        /// <summary>
        /// Offset-preserving atom used for bounded intra-leaf alignment.
        /// </summary>
        private readonly record struct CodeEditTextPart(
            int StartOffset,
            int EndOffset,
            CodeEditTextPartKind Kind,
            string Text,
            bool NarrowReplacement = true);

        /// <summary>
        /// Backslash semantics proven by one exact parser literal form.
        /// </summary>
        private enum LiteralBackslashPolicy
        {
            /// <summary>
            /// Backslash may introduce escapes, so subdivision is unsafe.
            /// </summary>
            Reject,
            /// <summary>
            /// Backslash is literal data and forms a structural separator.
            /// </summary>
            Separator
        }

        /// <summary>
        /// Internal lexical classes including suppressible whitespace.
        /// </summary>
        private enum CodeEditTextPartKind
        {
            Whitespace,
            Identifier,
            Number,
            Literal,
            Operator,
            Delimiter,
            Comment,
            Other
        }
    }

    /// <summary>
    /// Exact one-based UTF-16 source range for a persisted change fact.
    /// </summary>
    /// <param name="StartLine">Inclusive start line.</param>
    /// <param name="StartColumn">Inclusive start column.</param>
    /// <param name="EndLine">Exclusive-end line.</param>
    /// <param name="EndColumn">Exclusive end column.</param>
    internal sealed record ChangeFactRange(
        int StartLine,
        int StartColumn,
        int EndLine,
        int EndColumn);

    /// <summary>
    /// Exact one-based UTF-16 source point for an insertion fact.
    /// </summary>
    /// <param name="Line">Source line.</param>
    /// <param name="Column">Source column.</param>
    internal sealed record ChangeFactPoint(
        int Line,
        int Column);

    /// <summary>
    /// Structural owner that enriches one exact change range.
    /// </summary>
    /// <param name="Kind">Parser node kind.</param>
    /// <param name="Range">Exact owner range.</param>
    internal sealed record ChangeFactOwner(
        string Kind,
        ChangeFactRange Range);

    /// <summary>
    /// Normalized, reusable atomic source change.
    /// </summary>
    /// <param name="FactId">Stable content-derived fact identity.</param>
    /// <param name="EditKey">Owning concrete edit identity.</param>
    /// <param name="Ordinal">Stable order inside the edit.</param>
    /// <param name="Kind">Insert, delete, or replace operation.</param>
    /// <param name="AtomKind">Generic changed-atom category.</param>
    /// <param name="ExtractionMethod">Syntactic, lexical, or diff extraction authority.</param>
    /// <param name="BeforeRange">Exact old-side range.</param>
    /// <param name="AfterRange">Exact new-side range.</param>
    /// <param name="BeforeAnchor">Exact old-side insertion point.</param>
    /// <param name="BeforeOwner">Old-side structural owner.</param>
    /// <param name="AfterOwner">New-side structural owner.</param>
    internal sealed record ChangeFactRecord(
        string FactId,
        string EditKey,
        int Ordinal,
        string Kind,
        string AtomKind,
        string ExtractionMethod,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactRange BeforeRange,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactRange AfterRange,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactPoint BeforeAnchor,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactOwner BeforeOwner,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChangeFactOwner AfterOwner);

    /// <summary>
    /// Parsed and durable change facts for one edit.
    /// </summary>
    internal sealed record ExtractedEditFacts(
        CodeEditChangeFacts Extracted,
        IReadOnlyList<ChangeFactRecord> Persisted,
        string GroupingSignature);

    /// <summary>
    /// Extracts normalized atomic facts and their durable source coordinates.
    /// </summary>
    internal static class ChangeFactExtractor
    {
        /// <summary>
        /// Extracts one edit's parsed facts and durable projection.
        /// </summary>
        internal static ExtractedEditFacts Extract(
            string editKey,
            EditRegion region,
            CodeShapeSource before,
            CodeShapeSource after,
            IReadOnlyList<CodeSyntaxLeaf> beforeLeaves,
            IReadOnlyList<CodeSyntaxLeaf> afterLeaves)
        {
            var extracted = CodeChangeFactExtractor.Create(
                region,
                before,
                after,
                beforeLeaves,
                afterLeaves);
            return new ExtractedEditFacts(
                extracted,
                CreateDurableFacts(
                    editKey,
                    extracted,
                    before,
                    after),
                CreateGroupingSignature(
                    extracted,
                    before,
                    after));
        }

        /// <summary>
        /// Hashes the complete ordered atomic transformation without retaining source text.
        /// </summary>
        private static string CreateGroupingSignature(
            CodeEditChangeFacts extracted,
            CodeShapeSource before,
            CodeShapeSource after)
        {
            var facts = (extracted?.Facts ?? [])
                .Where(ChangeFactAuthority.IsDecisionEligible)
                .Select(fact => new {
                    kind = ChangeFactKindName(fact.Kind),
                    atomKind = fact.AtomKind.ToString().ToLowerInvariant(),
                    extractionMethod = fact.ExtractionMethod.ToString().ToLowerInvariant(),
                    before = FactText(before, fact.Before),
                    after = FactText(after, fact.After)
                })
                .ToList();
            return facts.Count == 0
                ? null
                : HashUtils.GetSha256Hex(JsonSerializer.Serialize(new {
                    facts
                }, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Reads one exact fact span for transient grouping identity.
        /// </summary>
        private static string FactText(
            CodeShapeSource source,
            CodeChangeSourceSpan span) =>
            source is null
                || span is null
                || span.StartOffset < 0
                || span.EndOffset < span.StartOffset
                || span.EndOffset > source.Content.Length
                ? null
                : source.Content[span.StartOffset..span.EndOffset];

        /// <summary>
        /// Projects ordered extraction facts to durable source coordinates.
        /// </summary>
        private static IReadOnlyList<ChangeFactRecord> CreateDurableFacts(
            string editKey,
            CodeEditChangeFacts extracted,
            CodeShapeSource before,
            CodeShapeSource after)
        {
            var facts = new List<ChangeFactRecord>();
            var decisionOrdinal = 0;
            var presentationOrdinal = 0;
            for (var ordinal = 0; ordinal < (extracted?.Facts.Count ?? 0); ordinal++) {
                var source = extracted.Facts[ordinal];
                var beforeRange = CreateFactRange(before, source.Before);
                var afterRange = CreateFactRange(after, source.After);
                var beforeAnchor = CreateFactPoint(before, source.BeforeAnchorOffset);
                var beforeOwner = CreateFactOwner(
                    before,
                    source.Before,
                    source.ExtractionMethod);
                var afterOwner = CreateFactOwner(
                    after,
                    source.After,
                    source.ExtractionMethod);
                var kind = ChangeFactKindName(source.Kind);
                var atomKind = source.AtomKind.ToString().ToLowerInvariant();
                var extractionMethod = source.ExtractionMethod
                    .ToString()
                    .ToLowerInvariant();
                var identityOrdinal = ChangeFactAuthority.IsDecisionEligible(source)
                    ? decisionOrdinal++
                    : presentationOrdinal++;
                var identity = string.Join(
                    '\u001f',
                    "change-fact",
                    editKey,
                    identityOrdinal.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    kind,
                    atomKind,
                    extractionMethod,
                    FactRangeIdentity(beforeRange),
                    FactRangeIdentity(afterRange),
                    FactPointIdentity(beforeAnchor),
                    FactOwnerIdentity(beforeOwner),
                    FactOwnerIdentity(afterOwner));
                facts.Add(new ChangeFactRecord(
                    HashUtils.GetSha256Hex(identity)[..20],
                    editKey,
                    ordinal,
                    kind,
                    atomKind,
                    extractionMethod,
                    beforeRange,
                    afterRange,
                    beforeAnchor,
                    beforeOwner,
                    afterOwner));
            }
            return facts;
        }

        /// <summary>
        /// Projects one exact source span to one-based UTF-16 coordinates.
        /// </summary>
        private static ChangeFactRange CreateFactRange(
            CodeShapeSource source,
            CodeChangeSourceSpan span)
        {
            if (source is null || span is null) return null;
            var start = CreateFactPoint(source, span.StartOffset);
            var end = CreateFactPoint(source, span.EndOffset);
            return new ChangeFactRange(
                start.Line,
                start.Column,
                end.Line,
                end.Column);
        }

        /// <summary>
        /// Projects one source offset to one-based UTF-16 coordinates.
        /// </summary>
        private static ChangeFactPoint CreateFactPoint(
            CodeShapeSource source,
            int? offset)
        {
            if (source is null || offset is null) return null;
            var point = source.GetSourcePosition(offset.Value);
            var lineStart = source.GetCharacterOffset(point.Row, 1);
            return new ChangeFactPoint(
                point.Row,
                Math.Max(1, offset.Value - lineStart + 1));
        }

        /// <summary>
        /// Projects the smallest useful structural owner for one fact side.
        /// </summary>
        private static ChangeFactOwner CreateFactOwner(
            CodeShapeSource source,
            CodeChangeSourceSpan span,
            CodeChangeExtractionMethod extractionMethod)
        {
            if (source is null
                || span?.Leaf?.Node is null
                || extractionMethod is CodeChangeExtractionMethod.Diff) {
                return null;
            }
            var node = SelectFactOwnerNode(
                span.Leaf.Node,
                extractionMethod);
            var ownerRange = CreateFactRange(
                source,
                new CodeChangeSourceSpan(
                    source.GetCharacterOffset(node.Start),
                    source.GetCharacterOffset(node.End),
                    span.Leaf));
            return ownerRange is null
                ? null
                : new ChangeFactOwner(
                    node.Type,
                    ownerRange);
        }

        /// <summary>
        /// Selects an opaque leaf or the nearest composite syntax ancestor.
        /// </summary>
        private static CodeSyntaxNode SelectFactOwnerNode(
            CodeSyntaxNode leaf,
            CodeChangeExtractionMethod extractionMethod)
        {
            if (extractionMethod is CodeChangeExtractionMethod.Lexical) return leaf;
            for (var ancestor = leaf.Parent; ancestor is not null; ancestor = ancestor.Parent) {
                if (ancestor.Children.Count > 0) return ancestor;
            }
            return leaf;
        }

        /// <summary>
        /// Returns the stable operation name for one fact.
        /// </summary>
        private static string ChangeFactKindName(
            CodeChangeFactKind kind) =>
            kind switch {
                CodeChangeFactKind.Insert => "insert",
                CodeChangeFactKind.Delete => "delete",
                CodeChangeFactKind.Replace => "replace",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };

        /// <summary>
        /// Serializes one range into deterministic fact identity input.
        /// </summary>
        private static string FactRangeIdentity(
            ChangeFactRange range) =>
            range is null
                ? string.Empty
                : $"{range.StartLine}:{range.StartColumn}:{range.EndLine}:{range.EndColumn}";

        /// <summary>
        /// Serializes one point into deterministic fact identity input.
        /// </summary>
        private static string FactPointIdentity(
            ChangeFactPoint point) =>
            point is null
                ? string.Empty
                : $"{point.Line}:{point.Column}";

        /// <summary>
        /// Serializes one structural owner into deterministic fact identity input.
        /// </summary>
        private static string FactOwnerIdentity(
            ChangeFactOwner owner) =>
            owner is null
                ? string.Empty
                : $"{owner.Kind}:{FactRangeIdentity(owner.Range)}";
    }
}
