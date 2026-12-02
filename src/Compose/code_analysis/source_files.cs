////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      source_files.cs
//
//  Abstract:
//      Source ranges and bounded source windows for Compose code analysis.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.Utils;

namespace Compose.CodeAnalysis
{
    /// <summary>
    /// One source location range in workspace-relative file coordinates.
    /// </summary>
    internal sealed record CodeLocationRange
    {
        /// <summary>
        /// Workspace-relative file path.
        /// </summary>
        public string FilePath { get; init; }

        /// <summary>
        /// Optional 1-based start line.
        /// </summary>
        public int? StartLine { get; init; }

        /// <summary>
        /// Optional 1-based start column.
        /// </summary>
        public int? StartColumn { get; init; }

        /// <summary>
        /// Optional 1-based end line.
        /// </summary>
        public int? EndLine { get; init; }

        /// <summary>
        /// Optional 1-based end column.
        /// </summary>
        public int? EndColumn { get; init; }
    }

    /// <summary>
    /// Result of resolving a source range into a bounded source window.
    /// </summary>
    internal sealed record CodeSourceWindow
    {
        /// <summary>
        /// Source window resolved successfully.
        /// </summary>
        internal const string StatusResolved = "resolved";

        /// <summary>
        /// Requested location was malformed.
        /// </summary>
        internal const string StatusInvalid = "invalid";

        /// <summary>
        /// Requested source file or line was unavailable.
        /// </summary>
        internal const string StatusMissing = "missing";

        /// <summary>
        /// Requested workspace-relative range.
        /// </summary>
        public CodeLocationRange Range { get; init; }

        /// <summary>
        /// Resolved absolute file path, when available.
        /// </summary>
        public string ResolvedPath { get; init; }

        /// <summary>
        /// Window start line.
        /// </summary>
        public int? WindowStartLine { get; init; }

        /// <summary>
        /// Window end line.
        /// </summary>
        public int? WindowEndLine { get; init; }

        /// <summary>
        /// Window source lines.
        /// </summary>
        public IReadOnlyList<string> Lines { get; init; }

        /// <summary>
        /// Window text.
        /// </summary>
        public string Text { get; init; }

        /// <summary>
        /// Resolution status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Machine-readable diagnostic code, when resolution did not succeed.
        /// </summary>
        public string DiagnosticCode { get; init; }

        /// <summary>
        /// Human-readable diagnostic message, when resolution did not succeed.
        /// </summary>
        public string DiagnosticMessage { get; init; }

        /// <summary>
        /// Returns whether the source window resolved successfully.
        /// </summary>
        internal bool IsResolved =>
            string.Equals(Status, StatusResolved, StringComparison.Ordinal);
    }

    /// <summary>
    /// Resolves generic source ranges into bounded source windows.
    /// </summary>
    internal static class CodeSourceWindowResolver
    {
        /// <summary>
        /// Resolves one source range into a context-inclusive source window.
        /// </summary>
        internal static CodeSourceWindow Resolve(CodeLocationRange range, string workspaceDirectory, int contextLines)
        {
            range ??= new CodeLocationRange();
            var filePath = range.FilePath.TrimToNull();
            var startLine = range.StartLine;
            var endLine = range.EndLine is >= 1 ? range.EndLine.Value : startLine ?? 0;
            if (filePath is null || startLine is not > 0) {
                return Missing(range, CodeSourceWindow.StatusInvalid, "invalid-location", "Location row is missing a valid file or line.");
            }
            var resolvedPath = Path.IsPathRooted(filePath)
                ? PathUtils.Normalize(filePath)
                : PathUtils.Normalize(Path.Combine(workspaceDirectory.TrimToNull() ?? Directory.GetCurrentDirectory(), filePath));
            if (!File.Exists(resolvedPath)) {
                return Missing(range, CodeSourceWindow.StatusMissing, "missing-file", $"Location file `{filePath}` was not found.", resolvedPath);
            }
            var lines = StringUtils.SplitLines(FileUtils.ReadFile(resolvedPath));
            if (startLine.Value > lines.Length) {
                return Missing(range, CodeSourceWindow.StatusMissing, "line-out-of-range", $"Location line `{startLine}` is outside `{filePath}`.", resolvedPath);
            }
            var boundedContext = Math.Max(0, contextLines);
            var windowStart = Math.Max(1, startLine.Value - boundedContext);
            var windowEnd = Math.Min(lines.Length, endLine + boundedContext);
            var windowLines = lines.Skip(windowStart - 1).Take(windowEnd - windowStart + 1).ToList();
            return new CodeSourceWindow {
                Range = range,
                ResolvedPath = resolvedPath,
                WindowStartLine = windowStart,
                WindowEndLine = windowEnd,
                Lines = windowLines,
                Text = string.Join("\n", windowLines),
                Status = CodeSourceWindow.StatusResolved
            };
        }

        /// <summary>
        /// Creates a non-resolved source window.
        /// </summary>
        private static CodeSourceWindow Missing(
            CodeLocationRange range,
            string status,
            string diagnosticCode,
            string diagnosticMessage,
            string resolvedPath = null) =>
            new() {
                Range = range,
                ResolvedPath = resolvedPath,
                Status = status,
                DiagnosticCode = diagnosticCode,
                DiagnosticMessage = diagnosticMessage
            };
    }

}
