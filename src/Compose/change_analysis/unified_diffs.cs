////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      unified_diffs.cs
//
//  Abstract:
//      Unified-diff models, line alignment, parsing, rendering, and source reconstruction.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Compose.Utils;

namespace Compose.ChangeAnalysis
{
    /// <summary>
    /// Parsed unified-diff file section.
    /// </summary>
    /// <param name="Path">Normalized file path.</param>
    /// <param name="Hunks">Parsed changed hunks.</param>
    internal sealed record UnifiedDiffFile(
        string Path,
        List<UnifiedDiffHunk> Hunks);

    /// <summary>
    /// Parsed unified-diff hunk with before, after, removed, and added line views.
    /// </summary>
    /// <param name="Index">One-based hunk index within the file.</param>
    /// <param name="OldStart">Old-side starting line.</param>
    /// <param name="OldCount">Old-side hunk line count.</param>
    /// <param name="NewStart">New-side starting line.</param>
    /// <param name="NewCount">New-side hunk line count.</param>
    /// <param name="RemovedLines">Removed lines without diff prefixes.</param>
    /// <param name="AddedLines">Added lines without diff prefixes.</param>
    /// <param name="BeforeLines">Context plus removed lines without diff prefixes.</param>
    /// <param name="AfterLines">Context plus added lines without diff prefixes.</param>
    /// <param name="IdentityLayout">Changed-side markers and unchanged context in hunk order.</param>
    /// <param name="RemovedLineNumbers">Old-side line numbers for removed lines.</param>
    /// <param name="AddedLineNumbers">New-side line numbers for added lines.</param>
    /// <param name="RawLines">Original normalized lines for the complete hunk when requested.</param>
    internal sealed record UnifiedDiffHunk(
        int Index,
        int OldStart,
        int OldCount,
        int NewStart,
        int NewCount,
        List<string> RemovedLines,
        List<string> AddedLines,
        List<string> BeforeLines,
        List<string> AfterLines,
        List<string> IdentityLayout,
        List<int> RemovedLineNumbers,
        List<int> AddedLineNumbers,
        List<string> RawLines);

    /// <summary>
    /// Supported line edit operations.
    /// </summary>
    internal enum LineEditKind
    {
        /// <summary>
        /// Equal line on both sides.
        /// </summary>
        Equal,
        /// <summary>
        /// Old-side deletion.
        /// </summary>
        Delete,
        /// <summary>
        /// New-side insertion.
        /// </summary>
        Insert
    }

    /// <summary>
    /// Operation in an aligned line edit script.
    /// </summary>
    internal readonly record struct LineEdit(LineEditKind Kind, int? OldIndex, int? NewIndex);

    /// <summary>
    /// Canonical in-process line-diff engine used to align and render exact line edit scripts.
    /// </summary>
    internal static class UnifiedDiff
    {
        /// <summary>
        /// Minimum alignment work allowed for one diff.
        /// </summary>
        private const int MinimumWorkBudget = 4096;
        /// <summary>
        /// Alignment work allowed per changed line.
        /// </summary>
        private const int WorkBudgetMultiplier = 128;
        /// <summary>
        /// Unicode character produced when a decoded UTF-8 byte-order mark is retained.
        /// </summary>
        private const char ByteOrderMark = '\uFEFF';
        /// <summary>
        /// Git marker identifying an unterminated source line.
        /// </summary>
        private const string MissingNewLineMarker = @"\ No newline at end of file";

        /// <summary>
        /// Reconstructs and verifies normalized before/after source text from the current source and parsed hunks.
        /// </summary>
        /// <param name="currentContent">Current source text, or empty text when the file was deleted.</param>
        /// <param name="patch">Canonical patch containing terminal-newline markers.</param>
        /// <param name="hunks">Parsed file hunks.</param>
        /// <param name="currentExists">Whether the current side exists.</param>
        /// <param name="before">Reconstructed source before the patch.</param>
        /// <param name="after">Verified normalized current source.</param>
        /// <returns>True when both directions reproduce the supplied source exactly.</returns>
        internal static bool TryReconstructSources(
            string currentContent,
            string patch,
            IReadOnlyList<UnifiedDiffHunk> hunks,
            bool currentExists,
            out string before,
            out string after)
        {
            before = null;
            after = null;
            var afterLines = SourceLines.Parse(currentContent);
            if (!TryApplyHunks(
                afterLines.Lines,
                hunks,
                reverse: true,
                out var beforeLines)) {
                return false;
            }
            if (!TryApplyHunks(
                beforeLines,
                hunks,
                reverse: false,
                out var verifiedAfter)
                || !verifiedAfter.SequenceEqual(
                    afterLines.Lines,
                    StringComparer.Ordinal)) {
                return false;
            }
            before = SourceLines.Join(
                beforeLines,
                BeforeEndsWithNewLine(
                    patch,
                    beforeLines.Count,
                    afterLines.Lines.Count,
                    afterLines.EndsWithNewLine,
                    currentExists));
            after = SourceLines.Join(
                afterLines.Lines,
                afterLines.EndsWithNewLine);
            return true;
        }

        /// <summary>
        /// Applies parsed hunks forward or in reverse to normalized source lines.
        /// </summary>
        private static bool TryApplyHunks(
            IReadOnlyList<string> source,
            IReadOnlyList<UnifiedDiffHunk> hunks,
            bool reverse,
            out List<string> result)
        {
            result = [.. source ?? []];
            foreach (var hunk in (hunks ?? [])
                .OrderByDescending(item =>
                    reverse ? item.NewStart : item.OldStart)) {
                var startLine = reverse
                    ? hunk.NewStart
                    : hunk.OldStart;
                var index = Math.Max(0, startLine - 1);
                var expectedCount = reverse
                    ? hunk.AfterLines.Count
                    : hunk.BeforeLines.Count;
                if (index > result.Count
                    || index + expectedCount > result.Count
                    || !TryCreateHunkReplacement(
                        hunk,
                        result.GetRange(index, expectedCount),
                        reverse,
                        out var replacement)) {
                    result = null;
                    return false;
                }
                result.RemoveRange(index, expectedCount);
                result.InsertRange(index, replacement);
            }
            return true;
        }

        /// <summary>
        /// Validates one source-side hunk and preserves authoritative context whitespace.
        /// </summary>
        private static bool TryCreateHunkReplacement(
            UnifiedDiffHunk hunk,
            IReadOnlyList<string> actual,
            bool reverse,
            out List<string> replacement)
        {
            replacement = [];
            var beforeIndex = 0;
            var afterIndex = 0;
            var actualIndex = 0;
            foreach (var item in hunk.IdentityLayout) {
                if (item.StartsWith(' ')) {
                    if (actualIndex >= actual.Count
                        || beforeIndex >= hunk.BeforeLines.Count
                        || afterIndex >= hunk.AfterLines.Count
                        || !ContextLineMatches(
                            actual[actualIndex],
                            reverse
                                ? hunk.AfterLines[afterIndex]
                                : hunk.BeforeLines[beforeIndex])) {
                        replacement = null;
                        return false;
                    }
                    replacement.Add(actual[actualIndex]);
                    actualIndex++;
                    beforeIndex++;
                    afterIndex++;
                }
                else if (item == "-") {
                    if (beforeIndex >= hunk.BeforeLines.Count) {
                        replacement = null;
                        return false;
                    }
                    var line = hunk.BeforeLines[beforeIndex++];
                    if (reverse) {
                        replacement.Add(line);
                    }
                    else if (actualIndex >= actual.Count
                        || !string.Equals(actual[actualIndex++], line, StringComparison.Ordinal)) {
                        replacement = null;
                        return false;
                    }
                }
                else if (item == "+") {
                    if (afterIndex >= hunk.AfterLines.Count) {
                        replacement = null;
                        return false;
                    }
                    var line = hunk.AfterLines[afterIndex++];
                    if (reverse) {
                        if (actualIndex >= actual.Count
                            || !string.Equals(actual[actualIndex++], line, StringComparison.Ordinal)) {
                            replacement = null;
                            return false;
                        }
                    }
                    else {
                        replacement.Add(line);
                    }
                }
                else {
                    replacement = null;
                    return false;
                }
            }
            return actualIndex == actual.Count
                && beforeIndex == hunk.BeforeLines.Count
                && afterIndex == hunk.AfterLines.Count;
        }

        /// <summary>
        /// Matches unchanged context while tolerating transport loss of trailing whitespace.
        /// </summary>
        private static bool ContextLineMatches(string actual, string expected) =>
            string.Equals(actual, expected, StringComparison.Ordinal)
            || string.Equals(
                actual.TrimEnd(),
                expected.TrimEnd(),
                StringComparison.Ordinal);

        /// <summary>
        /// Determines the baseline terminal-newline state from diff markers and the verified current source.
        /// </summary>
        private static bool BeforeEndsWithNewLine(
            string patch,
            int beforeLineCount,
            int afterLineCount,
            bool afterEndsWithNewLine,
            bool currentExists)
        {
            if (beforeLineCount == 0) {
                return false;
            }
            var marker = '\0';
            var oldSideMissingNewLine = false;
            var newSideMissingNewLine = false;
            foreach (var line in ReadLines(patch, patch: true)) {
                if (line.StartsWith(MissingNewLineMarker, StringComparison.Ordinal)) {
                    oldSideMissingNewLine |= marker is '-' or ' ';
                    newSideMissingNewLine |= marker is '+' or ' ';
                    continue;
                }
                marker = line.StartsWith('+')
                    ? '+'
                    : line.StartsWith('-')
                        ? '-'
                        : line.StartsWith(' ')
                            ? ' '
                            : '\0';
            }
            if (oldSideMissingNewLine) {
                return false;
            }
            return newSideMissingNewLine
                || !currentExists
                || afterLineCount == 0
                || afterEndsWithNewLine;
        }

        /// <summary>
        /// Normalized source lines plus terminal-newline state.
        /// </summary>
        private sealed record SourceLines(
            IReadOnlyList<string> Lines,
            bool EndsWithNewLine)
        {
            /// <summary>
            /// Splits source text after normalizing line endings.
            /// </summary>
            internal static SourceLines Parse(string content)
            {
                content = CanonicalizeSourceLine(content ?? string.Empty, firstLine: true);
                return new SourceLines(
                    ReadLines(content, patch: false).ToList(),
                    content.EndsWith('\n'));
            }

            /// <summary>
            /// Joins normalized source lines with the requested terminal newline.
            /// </summary>
            internal static string Join(
                IReadOnlyList<string> lines,
                bool endsWithNewLine) =>
                string.Join('\n', lines ?? [])
                + (endsWithNewLine ? "\n" : string.Empty);
        }

        /// <summary>
        /// Reads LF-delimited Git lines, normalizing CRLF while preserving embedded and unterminated CR content.
        /// </summary>
        private static IEnumerable<string> ReadLines(string content, bool patch)
        {
            content ??= string.Empty;
            var firstEnd = patch ? content.IndexOf('\n') : -1;
            var crLfFraming = firstEnd > 0 && content[firstEnd - 1] == '\r';
            for (var start = 0; start < content.Length;) {
                var end = content.IndexOf('\n', start);
                if (end < 0) {
                    end = content.Length;
                }
                var length = end - start;
                // Patch headers identify CRLF presentation independently of source line endings.
                if (crLfFraming && length > 0 && content[start + length - 1] == '\r') {
                    length--;
                }
                if (end < content.Length && length > 0 && content[start + length - 1] == '\r'
                    && (!patch || !content.AsSpan(end + 1).StartsWith(MissingNewLineMarker, StringComparison.Ordinal))) {
                    length--;
                }
                yield return content.Substring(start, length);
                start = end + 1;
            }
        }

        /// <summary>
        /// Parses a unified diff into file and hunk records.
        /// </summary>
        internal static IReadOnlyList<UnifiedDiffFile> Parse(
            string diff,
            bool includeRawLines = false)
        {
            var state = new DiffParseState();
            foreach (var rawLine in ReadLines(diff, patch: true)) {
                var inHunk = state.CurrentHunk is { } hunk
                    && (hunk.BeforeLines.Count < hunk.OldCount || hunk.AfterLines.Count < hunk.NewCount);
                if (rawLine.StartsWith("diff --git ", StringComparison.Ordinal)) {
                    FlushParsedFile(state);
                    state.NewPath = ParseDiffGitNewPath(rawLine);
                    state.OldPath = null;
                    state.CurrentFile = new UnifiedDiffFile(SelectFilePath(state.OldPath, state.NewPath), []);
                    continue;
                }
                if (!inHunk && rawLine.StartsWith("--- ", StringComparison.Ordinal)) {
                    if (state.CurrentHunk is not null) FlushParsedFile(state);
                    state.OldPath = CleanDiffPath(rawLine[4..]);
                    state.CurrentFile ??= new UnifiedDiffFile(SelectFilePath(state.OldPath, state.NewPath), []);
                    continue;
                }
                if (!inHunk && rawLine.StartsWith("+++ ", StringComparison.Ordinal)) {
                    state.NewPath = CleanDiffPath(rawLine[4..]);
                    state.CurrentFile ??= new UnifiedDiffFile(SelectFilePath(state.OldPath, state.NewPath), []);
                    continue;
                }
                if (rawLine.StartsWith("@@ ", StringComparison.Ordinal)) {
                    EnsureParsedFile(state);
                    FlushParsedHunk(state);
                    ParseHunkHeader(rawLine, out var oldStart, out var oldCount, out var parsedNewStart, out var parsedNewCount);
                    state.OldLine = oldStart;
                    state.NewLine = parsedNewStart;
                    state.CurrentHunk = new UnifiedDiffHunk(
                        ++state.HunkIndex,
                        oldStart,
                        oldCount,
                        parsedNewStart,
                        parsedNewCount,
                        [],
                        [],
                        [],
                        [],
                        [],
                        [],
                        [],
                        includeRawLines ? [rawLine] : null);
                    continue;
                }
                if (state.CurrentHunk is null) {
                    continue;
                }
                state.CurrentHunk.RawLines?.Add(rawLine);
                if (rawLine.StartsWith('+')) {
                    AddParsedLine(state, rawLine[1..], added: true);
                }
                else if (rawLine.StartsWith('-')) {
                    AddParsedLine(state, rawLine[1..], added: false);
                }
                else if (rawLine.StartsWith(' ')) {
                    AddParsedContextLine(state, rawLine[1..]);
                }
            }
            FlushParsedFile(state);
            return state.Files;
        }

        /// <summary>
        /// Ensures the parser has a current file section.
        /// </summary>
        private static void EnsureParsedFile(DiffParseState state)
        {
            if (state.CurrentFile is not null) {
                return;
            }
            state.CurrentFile = new UnifiedDiffFile(SelectFilePath(state.OldPath, state.NewPath), []);
            state.HunkIndex = 0;
        }

        /// <summary>
        /// Adds the current hunk to the current file when it has edits.
        /// </summary>
        private static void FlushParsedHunk(DiffParseState state)
        {
            if (state.CurrentFile is null || state.CurrentHunk is null) {
                return;
            }
            if (state.CurrentHunk.RemovedLines.Count > 0 || state.CurrentHunk.AddedLines.Count > 0) {
                state.CurrentFile.Hunks.Add(state.CurrentHunk);
            }
            state.CurrentHunk = null;
        }

        /// <summary>
        /// Adds the current file section to the parsed file list when it has hunks.
        /// </summary>
        private static void FlushParsedFile(DiffParseState state)
        {
            FlushParsedHunk(state);
            if (state.CurrentFile is not null && state.CurrentFile.Hunks.Count > 0) {
                state.Files.Add(state.CurrentFile with {
                    Path = SelectFilePath(state.OldPath, state.NewPath, state.CurrentFile.Path)
                });
            }
            state.CurrentFile = null;
            state.OldPath = null;
            state.NewPath = null;
            state.HunkIndex = 0;
        }

        /// <summary>
        /// Adds an added or removed line to the current hunk.
        /// </summary>
        private static void AddParsedLine(DiffParseState state, string line, bool added)
        {
            state.CurrentHunk.IdentityLayout.Add(added ? "+" : "-");
            if (added) {
                line = CanonicalizeSourceLine(line, state.NewLine == 1);
                state.CurrentHunk.AddedLines.Add(line);
                state.CurrentHunk.AfterLines.Add(line);
                state.CurrentHunk.AddedLineNumbers.Add(state.NewLine);
                state.NewLine++;
            }
            else {
                line = CanonicalizeSourceLine(line, state.OldLine == 1);
                state.CurrentHunk.RemovedLines.Add(line);
                state.CurrentHunk.BeforeLines.Add(line);
                state.CurrentHunk.RemovedLineNumbers.Add(state.OldLine);
                state.OldLine++;
            }
        }

        /// <summary>
        /// Adds one unchanged context line to both hunk sides.
        /// </summary>
        private static void AddParsedContextLine(DiffParseState state, string line)
        {
            line = CanonicalizeSourceLine(
                line,
                state.OldLine == 1 || state.NewLine == 1);
            state.CurrentHunk.IdentityLayout.Add($" {line}");
            state.CurrentHunk.BeforeLines.Add(line);
            state.CurrentHunk.AfterLines.Add(line);
            state.OldLine++;
            state.NewLine++;
        }

        /// <summary>
        /// Removes one decoded encoding preamble from the first absolute source line.
        /// </summary>
        private static string CanonicalizeSourceLine(
            string line,
            bool firstLine) =>
            firstLine
                && !string.IsNullOrEmpty(line)
                && line[0] == ByteOrderMark
                    ? line[1..]
                    : line;

        /// <summary>
        /// Parses a unified diff hunk header.
        /// </summary>
        private static void ParseHunkHeader(
            string line,
            out int oldStart,
            out int oldCount,
            out int newStart,
            out int newCount)
        {
            oldStart = oldCount = newStart = newCount = 0;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) {
                return;
            }
            ParseRange(parts[1], '-', out oldStart, out oldCount);
            ParseRange(parts[2], '+', out newStart, out newCount);
        }

        /// <summary>
        /// Parses one unified diff range.
        /// </summary>
        private static void ParseRange(string token, char prefix, out int start, out int count)
        {
            start = 0;
            count = 1;
            if (string.IsNullOrWhiteSpace(token) || token[0] != prefix) {
                return;
            }
            var range = token[1..].Split(',', 2);
            if (!int.TryParse(range[0], out start)) {
                start = 0;
            }
            if (range.Length > 1 && !int.TryParse(range[1], out count)) {
                count = 1;
            }
        }

        /// <summary>
        /// Selects the normalized report file path.
        /// </summary>
        private static string SelectFilePath(string oldPath, string newPath, string fallback = null) =>
            CleanDiffPath(newPath).TrimToNull()
                ?? CleanDiffPath(oldPath).TrimToNull()
                ?? fallback.TrimToNull()
                ?? "(unknown)";

        /// <summary>
        /// Parses the new-side path from a common diff --git header.
        /// </summary>
        private static string ParseDiffGitNewPath(string line)
        {
            var tokens = ReadDiffGitPathTokens(line["diff --git ".Length..]);
            return tokens.Count >= 2 ? CleanDiffPath(tokens[1]) : null;
        }

        /// <summary>
        /// Reads path tokens from a diff --git header, preserving quoted paths with spaces.
        /// </summary>
        private static List<string> ReadDiffGitPathTokens(string value)
        {
            var tokens = new List<string>();
            var index = 0;
            while (index < value.Length) {
                while (index < value.Length && char.IsWhiteSpace(value[index])) {
                    index++;
                }
                if (index >= value.Length) {
                    break;
                }
                if (value[index] == '"') {
                    var start = index;
                    index++;
                    while (index < value.Length) {
                        if (value[index] == '\\' && index + 1 < value.Length) {
                            index += 2;
                            continue;
                        }
                        if (value[index] == '"') {
                            index++;
                            break;
                        }
                        index++;
                    }
                    tokens.Add(value[start..Math.Min(index, value.Length)]);
                    continue;
                }
                var tokenStart = index;
                while (index < value.Length && !char.IsWhiteSpace(value[index])) {
                    index++;
                }
                tokens.Add(value[tokenStart..index]);
            }
            return tokens;
        }

        /// <summary>
        /// Cleans a diff path token.
        /// </summary>
        private static string CleanDiffPath(string path)
        {
            path = path.TrimToNull();
            if (path is null || string.Equals(path, "/dev/null", StringComparison.Ordinal)) {
                return null;
            }
            if (path.StartsWith('"') && path.EndsWith('"') && path.Length >= 2) {
                path = path[1..^1];
            }
            var tabIndex = path.IndexOf('\t');
            if (tabIndex >= 0) {
                path = path[..tabIndex];
            }
            if (path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal)) {
                path = path[2..];
            }
            return path;
        }

        /// <summary>
        /// Mutable state for parsing one unified diff.
        /// </summary>
        private sealed record DiffParseState
        {
            /// <summary>
            /// Parsed file sections.
            /// </summary>
            public List<UnifiedDiffFile> Files { get; } = [];

            /// <summary>
            /// Current parsed file section.
            /// </summary>
            public UnifiedDiffFile CurrentFile { get; set; }

            /// <summary>
            /// Current parsed hunk.
            /// </summary>
            public UnifiedDiffHunk CurrentHunk { get; set; }

            /// <summary>
            /// Latest old-side diff path.
            /// </summary>
            public string OldPath { get; set; }

            /// <summary>
            /// Latest new-side diff path.
            /// </summary>
            public string NewPath { get; set; }

            /// <summary>
            /// Current old-side line number.
            /// </summary>
            public int OldLine { get; set; }

            /// <summary>
            /// Current new-side line number.
            /// </summary>
            public int NewLine { get; set; }

            /// <summary>
            /// Current one-based hunk index.
            /// </summary>
            public int HunkIndex { get; set; }
        }

        /// <summary>
        /// Bounds alignment work for one diff.
        /// </summary>
        private sealed class AlignmentBudget(int remaining)
        {
            /// <summary>
            /// Remaining alignment work.
            /// </summary>
            private int remaining = remaining;

            /// <summary>
            /// Consumes work when capacity remains.
            /// </summary>
            internal bool TryConsume(int amount)
            {
                remaining -= amount;
                return remaining >= 0;
            }
        }

        /// <summary>
        /// Exact monotonic line anchor.
        /// </summary>
        private readonly record struct LineAnchor(int OldIndex, int NewIndex);

        /// <summary>
        /// Half-open edit-operation range included in one unified diff hunk.
        /// </summary>
        private sealed record OperationRange(int Start, int End);

        /// <summary>
        /// Computes the exact equal/delete/insert edit script aligning two line sequences.
        /// Returns false when the work budget is exhausted before an exact alignment completes.
        /// </summary>
        internal static bool TryComputeLineEditScript(
            IReadOnlyList<string> removed,
            IReadOnlyList<string> added,
            int? workBudget,
            out IReadOnlyList<LineEdit> operations)
        {
            ArgumentNullException.ThrowIfNull(removed);
            ArgumentNullException.ThrowIfNull(added);
            var result = new List<LineEdit>();
            var anchors = FindPatienceAnchors(removed, added);
            int oldStart = 0;
            int newStart = 0;
            var budget = new AlignmentBudget(workBudget ?? Math.Max(
                MinimumWorkBudget,
                (removed.Count + added.Count) * WorkBudgetMultiplier));
            foreach (var anchor in anchors) {
                if (!AppendMyers(
                    removed,
                    oldStart,
                    anchor.OldIndex,
                    added,
                    newStart,
                    anchor.NewIndex,
                    result,
                    budget)) {
                    operations = null;
                    return false;
                }
                result.Add(new LineEdit(LineEditKind.Equal, anchor.OldIndex, anchor.NewIndex));
                oldStart = anchor.OldIndex + 1;
                newStart = anchor.NewIndex + 1;
            }
            if (!AppendMyers(
                removed,
                oldStart,
                removed.Count,
                added,
                newStart,
                added.Count,
                result,
                budget)) {
                operations = null;
                return false;
            }
            operations = result;
            return true;
        }

        /// <summary>
        /// Creates one canonical unified patch from an exact line edit script.
        /// </summary>
        internal static bool TryCreateUnifiedDiff(
            string path,
            IReadOnlyList<string> oldLines,
            IReadOnlyList<string> newLines,
            bool oldExists,
            bool newExists,
            int contextLines,
            out string diff,
            int? workBudget = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            ArgumentNullException.ThrowIfNull(oldLines);
            ArgumentNullException.ThrowIfNull(newLines);
            if (!TryComputeLineEditScript(
                oldLines,
                newLines,
                workBudget,
                out var operations)) {
                diff = null;
                return false;
            }
            var output = new StringBuilder();
            AppendUnifiedDiffLine(output, $"diff --git a/{path} b/{path}");
            AppendUnifiedDiffLine(output, oldExists ? $"--- a/{path}" : "--- /dev/null");
            AppendUnifiedDiffLine(output, newExists ? $"+++ b/{path}" : "+++ /dev/null");
            foreach (var range in CreateHunkRanges(operations, Math.Max(0, contextLines))) {
                AppendUnifiedDiffHunk(output, oldLines, newLines, operations, range);
            }
            diff = output.ToString().TrimEnd('\n');
            return true;
        }

        /// <summary>
        /// Appends one canonical LF-terminated unified-diff row.
        /// </summary>
        internal static void AppendUnifiedDiffLine(
            StringBuilder output,
            string line)
        {
            output.Append(line).Append('\n');
        }

        /// <summary>
        /// Appends one prefixed canonical LF-terminated unified-diff row.
        /// </summary>
        internal static void AppendUnifiedDiffLine(
            StringBuilder output,
            char prefix,
            string line)
        {
            output.Append(prefix).Append(line).Append('\n');
        }

        /// <summary>
        /// Formats one canonical unified-diff range.
        /// </summary>
        internal static string FormatRange(int start, int count) =>
            count == 1
                ? start.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{start},{count}");

        /// <summary>
        /// Creates context-expanded operation ranges around every changed run.
        /// </summary>
        private static IReadOnlyList<OperationRange> CreateHunkRanges(
            IReadOnlyList<LineEdit> operations,
            int contextLines)
        {
            var changed = operations
                .Select((operation, index) => (operation, index))
                .Where(item => item.operation.Kind != LineEditKind.Equal)
                .Select(item => item.index)
                .ToList();
            if (changed.Count == 0) {
                return [];
            }
            var ranges = new List<OperationRange>();
            foreach (var index in changed) {
                int start = Math.Max(0, index - contextLines);
                int end = Math.Min(operations.Count, index + contextLines + 1);
                if (ranges.Count == 0 || start > ranges[^1].End) {
                    ranges.Add(new OperationRange(start, end));
                    continue;
                }
                ranges[^1] = ranges[^1] with {
                    End = Math.Max(ranges[^1].End, end)
                };
            }
            return ranges;
        }

        /// <summary>
        /// Appends one context-bounded hunk from an aligned operation range.
        /// </summary>
        private static void AppendUnifiedDiffHunk(
            StringBuilder output,
            IReadOnlyList<string> oldLines,
            IReadOnlyList<string> newLines,
            IReadOnlyList<LineEdit> operations,
            OperationRange range)
        {
            int oldStart = 1;
            int newStart = 1;
            for (var index = 0; index < range.Start; index++) {
                ConsumeOperation(operations[index], ref oldStart, ref newStart);
            }
            int oldCount = 0;
            int newCount = 0;
            for (var index = range.Start; index < range.End; index++) {
                var operation = operations[index];
                if (operation.Kind != LineEditKind.Insert) oldCount++;
                if (operation.Kind != LineEditKind.Delete) newCount++;
            }
            var oldRangeStart = oldCount == 0 ? Math.Max(0, oldStart - 1) : oldStart;
            var newRangeStart = newCount == 0 ? Math.Max(0, newStart - 1) : newStart;
            AppendUnifiedDiffLine(
                output,
                $"@@ -{FormatRange(oldRangeStart, oldCount)} +{FormatRange(newRangeStart, newCount)} @@");
            for (var index = range.Start; index < range.End; index++) {
                var operation = operations[index];
                if (operation.Kind == LineEditKind.Equal) {
                    AppendUnifiedDiffLine(output, ' ', oldLines[operation.OldIndex.Value]);
                }
                else if (operation.Kind == LineEditKind.Delete) {
                    AppendUnifiedDiffLine(output, '-', oldLines[operation.OldIndex.Value]);
                }
                else {
                    AppendUnifiedDiffLine(output, '+', newLines[operation.NewIndex.Value]);
                }
            }
        }

        /// <summary>
        /// Advances one-based old and new cursors through one edit operation.
        /// </summary>
        private static void ConsumeOperation(
            LineEdit operation,
            ref int oldLine,
            ref int newLine)
        {
            if (operation.Kind != LineEditKind.Insert) oldLine++;
            if (operation.Kind != LineEditKind.Delete) newLine++;
        }

        /// <summary>
        /// Finds monotonic exact-line anchors that occur once on each side.
        /// </summary>
        private static IReadOnlyList<LineAnchor> FindPatienceAnchors(
            IReadOnlyList<string> removed,
            IReadOnlyList<string> added)
        {
            var oldOccurrences = CountLines(removed);
            var newOccurrences = CountLines(added);
            var newIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var index = 0; index < added.Count; index++) {
                if (newOccurrences[added[index]] == 1) {
                    newIndexes[added[index]] = index;
                }
            }
            var candidates = new List<LineAnchor>();
            for (var index = 0; index < removed.Count; index++) {
                var line = removed[index];
                if (oldOccurrences[line] == 1 && newIndexes.TryGetValue(line, out var newIndex)) {
                    candidates.Add(new LineAnchor(index, newIndex));
                }
            }
            return LongestIncreasingAnchors(candidates);
        }

        /// <summary>
        /// Counts exact line occurrences.
        /// </summary>
        private static Dictionary<string, int> CountLines(IReadOnlyList<string> lines)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var index = 0; index < lines.Count; index++) {
                counts.TryGetValue(lines[index], out var count);
                counts[lines[index]] = count + 1;
            }
            return counts;
        }

        /// <summary>
        /// Selects the longest increasing sequence of candidate new-side indexes.
        /// </summary>
        private static IReadOnlyList<LineAnchor> LongestIncreasingAnchors(
            IReadOnlyList<LineAnchor> candidates)
        {
            if (candidates.Count < 2) {
                return candidates;
            }
            var tails = new int[candidates.Count];
            var previous = new int[candidates.Count];
            Array.Fill(previous, -1);
            int length = 0;
            for (var index = 0; index < candidates.Count; index++) {
                int low = 0;
                int high = length;
                while (low < high) {
                    var middle = (low + high) / 2;
                    if (candidates[tails[middle]].NewIndex < candidates[index].NewIndex) {
                        low = middle + 1;
                    }
                    else {
                        high = middle;
                    }
                }
                if (low > 0) {
                    previous[index] = tails[low - 1];
                }
                tails[low] = index;
                if (low == length) {
                    length++;
                }
            }
            var result = new LineAnchor[length];
            int candidateIndex = tails[length - 1];
            for (var output = length - 1; output >= 0; output--) {
                result[output] = candidates[candidateIndex];
                candidateIndex = previous[candidateIndex];
            }
            return result;
        }

        /// <summary>
        /// Appends an exact Myers edit script for one unmatched window.
        /// </summary>
        private static bool AppendMyers(
            IReadOnlyList<string> removed,
            int oldStart,
            int oldEnd,
            IReadOnlyList<string> added,
            int newStart,
            int newEnd,
            List<LineEdit> output,
            AlignmentBudget budget)
        {
            while (oldStart < oldEnd && newStart < newEnd) {
                if (!budget.TryConsume(1)) {
                    return false;
                }
                if (!string.Equals(removed[oldStart], added[newStart], StringComparison.Ordinal)) {
                    break;
                }
                output.Add(new LineEdit(LineEditKind.Equal, oldStart++, newStart++));
            }
            int suffix = 0;
            while (oldStart + suffix < oldEnd && newStart + suffix < newEnd) {
                if (!budget.TryConsume(1)) {
                    return false;
                }
                if (!string.Equals(
                    removed[oldEnd - suffix - 1],
                    added[newEnd - suffix - 1],
                    StringComparison.Ordinal)) {
                    break;
                }
                suffix++;
            }
            int oldMiddleEnd = oldEnd - suffix;
            int newMiddleEnd = newEnd - suffix;
            if (oldStart == oldMiddleEnd) {
                for (var index = newStart; index < newMiddleEnd; index++) {
                    output.Add(new LineEdit(LineEditKind.Insert, null, index));
                }
            }
            else if (newStart == newMiddleEnd) {
                for (var index = oldStart; index < oldMiddleEnd; index++) {
                    output.Add(new LineEdit(LineEditKind.Delete, index, null));
                }
            }
            else if (!TryFindMiddleSplit(
                removed,
                oldStart,
                oldMiddleEnd,
                added,
                newStart,
                newMiddleEnd,
                budget,
                out var oldSplit,
                out var newSplit)
                || (oldSplit == oldStart && newSplit == newStart)
                || (oldSplit == oldMiddleEnd && newSplit == newMiddleEnd)) {
                return false;
            }
            else {
                if (!AppendMyers(removed, oldStart, oldSplit, added, newStart, newSplit, output, budget)
                    || !AppendMyers(removed, oldSplit, oldMiddleEnd, added, newSplit, newMiddleEnd, output, budget)) {
                    return false;
                }
            }
            for (var index = suffix; index > 0; index--) {
                output.Add(new LineEdit(
                    LineEditKind.Equal,
                    oldEnd - index,
                    newEnd - index));
            }
            return true;
        }

        /// <summary>
        /// Finds the bisect point for a linear-memory Myers edit script.
        /// </summary>
        private static bool TryFindMiddleSplit(
            IReadOnlyList<string> removed,
            int oldStart,
            int oldEnd,
            IReadOnlyList<string> added,
            int newStart,
            int newEnd,
            AlignmentBudget budget,
            out int oldSplit,
            out int newSplit)
        {
            int oldLength = oldEnd - oldStart;
            int newLength = newEnd - newStart;
            int maxDistance = (oldLength + newLength + 1) / 2;
            int offset = maxDistance + 1;
            int vectorLength = 2 * maxDistance + 3;
            var forward = new int[vectorLength];
            var reverse = new int[vectorLength];
            Array.Fill(forward, -1);
            Array.Fill(reverse, -1);
            forward[offset + 1] = 0;
            reverse[offset + 1] = 0;
            int delta = oldLength - newLength;
            bool oddDelta = (delta & 1) != 0;
            for (var distance = 0; distance <= maxDistance; distance++) {
                if (!budget.TryConsume(2 * distance + 2)) {
                    break;
                }
                for (var diagonal = -distance; diagonal <= distance; diagonal += 2) {
                    int vectorIndex = offset + diagonal;
                    int old = diagonal == -distance
                        || (diagonal != distance && forward[vectorIndex - 1] < forward[vectorIndex + 1])
                            ? forward[vectorIndex + 1]
                            : forward[vectorIndex - 1] + 1;
                    int next = old - diagonal;
                    while (old < oldLength && next < newLength) {
                        if (!budget.TryConsume(1)) {
                            oldSplit = oldStart;
                            newSplit = newStart;
                            return false;
                        }
                        if (!string.Equals(removed[oldStart + old], added[newStart + next], StringComparison.Ordinal)) {
                            break;
                        }
                        old++;
                        next++;
                    }
                    forward[vectorIndex] = old;
                    if (oddDelta) {
                        int reverseDiagonal = delta - diagonal;
                        int reverseIndex = offset + reverseDiagonal;
                        if (reverseIndex >= 0
                            && reverseIndex < vectorLength
                            && reverse[reverseIndex] >= 0
                            && old + reverse[reverseIndex] >= oldLength) {
                            oldSplit = oldStart + old;
                            newSplit = newStart + next;
                            return true;
                        }
                    }
                }
                for (var diagonal = -distance; diagonal <= distance; diagonal += 2) {
                    int vectorIndex = offset + diagonal;
                    int old = diagonal == -distance
                        || (diagonal != distance && reverse[vectorIndex - 1] < reverse[vectorIndex + 1])
                            ? reverse[vectorIndex + 1]
                            : reverse[vectorIndex - 1] + 1;
                    int next = old - diagonal;
                    while (old < oldLength && next < newLength) {
                        if (!budget.TryConsume(1)) {
                            oldSplit = oldStart;
                            newSplit = newStart;
                            return false;
                        }
                        if (!string.Equals(removed[oldEnd - old - 1], added[newEnd - next - 1], StringComparison.Ordinal)) {
                            break;
                        }
                        old++;
                        next++;
                    }
                    reverse[vectorIndex] = old;
                    if (!oddDelta) {
                        int forwardDiagonal = delta - diagonal;
                        int forwardIndex = offset + forwardDiagonal;
                        if (forwardIndex >= 0
                            && forwardIndex < vectorLength
                            && forward[forwardIndex] >= 0
                            && forward[forwardIndex] + old >= oldLength) {
                            int forwardOld = forward[forwardIndex];
                            int forwardNew = forwardOld - forwardDiagonal;
                            oldSplit = oldStart + forwardOld;
                            newSplit = newStart + forwardNew;
                            return true;
                        }
                    }
                }
            }
            oldSplit = oldStart;
            newSplit = newStart;
            return false;
        }
    }
}
