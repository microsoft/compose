////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      console.cs
//
//  Abstract:
//      Console logging infrastructure with support for formatted output.
//

using System;
using System.Collections.Generic;
using Compose.Utils;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;

namespace Compose.Logging
{
    /// <summary>
    /// Logger that writes text to the <see cref="Console"/>.
    /// </summary>
    public class ConsoleLogger : ILogger
    {
        /// <summary>
        /// The level of verbosity used during logging.
        /// </summary>
        private readonly VerbosityLevel VerbosityLevel;

        /// <summary>
        /// Returns whether debug logging should be treated as enabled even
        /// when the current verbosity would normally suppress it.
        /// </summary>
        protected virtual bool TreatDebugAsEnabled => false;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConsoleLogger"/> class.
        /// </summary>
        public ConsoleLogger(VerbosityLevel verbosity) => this.VerbosityLevel = verbosity;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter)
        {
            if (!IsEnabled(logLevel) || formatter is null) {
                return;
            }
            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message)) {
                return;
            }
            Log(logLevel, message, exception);
        }

        /// <summary>
        /// Logs the specified message and exception, if there is any, to the console.
        /// </summary>
        protected virtual void Log(LogLevel logLevel, string message, Exception exception)
        {
            if (exception is not null) {
                string prefix = ConsoleRenderer.Style("ERROR: ", ConsoleRenderer.Red, ConsoleRenderer.Bold);
                Console.Error.WriteLine($"{prefix}{exception.Message}");
                if (exception.StackTrace is not null) {
                    Console.Error.WriteLine(ConsoleRenderer.Style(exception.StackTrace, ConsoleRenderer.Dim));
                }
                return;
            }
            string levelPrefix = logLevel switch {
                LogLevel.Error => ConsoleRenderer.Style("ERROR: ", ConsoleRenderer.Red, ConsoleRenderer.Bold),
                LogLevel.Warning => ConsoleRenderer.Style("WARN: ", ConsoleRenderer.Yellow, ConsoleRenderer.Bold),
                LogLevel.Critical => ConsoleRenderer.Style("CRITICAL: ", ConsoleRenderer.Cyan, ConsoleRenderer.Bold),
                LogLevel.Information => ConsoleRenderer.Style("INFO: ", ConsoleRenderer.Blue, ConsoleRenderer.Bold),
                LogLevel.Debug => ConsoleRenderer.Style("DEBUG: ", ConsoleRenderer.Grey, ConsoleRenderer.Bold),
                _ => ""
            };
            string highlighted = ConsoleRenderer.Highlight(message);
            var outputStream = logLevel is LogLevel.Error or LogLevel.Critical ? Console.Error : Console.Out;
            outputStream.WriteLine($"\r{levelPrefix}{highlighted}{ConsoleRenderer.ClearLine}");
        }

        /// <inheritdoc/>
        public IDisposable BeginScope<TState>(TState state) where TState : notnull =>
            NullLogger.Instance.BeginScope(state);

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel)
        {
            return VerbosityLevel.IsVerbose(logLevel)
                || (logLevel is LogLevel.Debug && TreatDebugAsEnabled);
        }
    }

    /// <summary>
    /// Shared ANSI console rendering helpers for logging, help text, and corpus output.
    /// </summary>
    internal static class ConsoleRenderer
    {
        internal const string Reset = "\x1b[0m";
        internal const string Bold = "\x1b[1m";
        internal const string Dim = "\x1b[2m";
        internal const string Red = "\x1b[31m";
        internal const string Green = "\x1b[32m";
        internal const string Yellow = "\x1b[33m";
        internal const string Blue = "\x1b[34m";
        internal const string Magenta = "\x1b[35m";
        internal const string Cyan = "\x1b[36m";
        internal const string Grey = "\x1b[90m";
        internal const string ClearLine = "\x1b[K";

        private static readonly Regex HighlightRegex = new("`[^`]+`", RegexOptions.Compiled);

        /// <summary>
        /// Apply one or more ANSI style/color sequences to text, with automatic reset.
        /// </summary>
        internal static string Style(string text, params string[] styles)
        {
            if (styles.Length == 0) return text;
            var prefix = string.Concat(styles);
            return $"{prefix}{text}{Reset}";
        }

        /// <summary>
        /// Produces an OSC 8 terminal hyperlink.
        /// </summary>
        internal static string Link(string text, string url) => $"\x1b]8;;{url}\x1b\\{text}\x1b]8;;\x1b\\";

        /// <summary>
        /// Renders a bordered panel with a title to the console.
        /// </summary>
        internal static void RenderPanel(string title, string titleColor, string content, int? width = null)
        {
            int termWidth;
            try {
                termWidth = width ?? Console.WindowWidth;
            }
            catch {
                termWidth = 80;
            }
            if (termWidth < 10) termWidth = 80;
            var titleStyle = titleColor ?? string.Empty;
            var titleSegment = $" {title} ";
            var lines = content.Split('\n');
            int maxContentVisible = 0;
            foreach (var rawLine in lines) {
                maxContentVisible = Math.Max(maxContentVisible, GetPlainTextLength(rawLine.TrimEnd('\r')));
            }
            int panelWidth = Math.Clamp(
                Math.Max(maxContentVisible + 4, GetPlainTextLength(titleSegment) + 4),
                10,
                Math.Max(termWidth - 1, 10));
            int innerWidth = Math.Max(panelWidth - 4, 4);
            int dashCount = Math.Max(1, panelWidth - 2 - GetPlainTextLength(titleSegment) - 1);
            Console.WriteLine($"{titleStyle}╭─{Reset}{titleStyle}{titleSegment}{Reset}{titleStyle}{new string('─', dashCount)}╮{Reset}");
            foreach (var rawLine in lines) {
                var remaining = rawLine.TrimEnd('\r');
                if (GetPlainTextLength(remaining) == 0) {
                    Console.WriteLine($"{titleStyle}│{Reset} {new string(' ', innerWidth)} {titleStyle}│{Reset}");
                    continue;
                }
                while (GetPlainTextLength(remaining) > 0) {
                    var (segment, rest) = SplitAtVisibleWidth(remaining, innerWidth);
                    int padding = Math.Max(0, innerWidth - GetPlainTextLength(segment));
                    Console.WriteLine($"{titleStyle}│{Reset} {segment}{new string(' ', padding)} {titleStyle}│{Reset}");
                    remaining = rest;
                }
            }
            Console.WriteLine($"{titleStyle}╰{new string('─', panelWidth - 2)}╯{Reset}");
        }

        /// <summary>
        /// Highlights backtick-delimited text in a message with color and bold.
        /// </summary>
        internal static string Highlight(string message, bool bold = true)
        {
            if (string.IsNullOrEmpty(message)) {
                return message ?? string.Empty;
            }
            return HighlightRegex.Replace(message, match => {
                string inner = match.Value[1..^1];
                string color = Cyan;
                if (inner == "Success") color = Green;
                else if (inner == "Error") color = Red;
                else if (inner.Length > 1 && inner[0] == '+' && int.TryParse(inner[1..], out _)) color = Green;
                else if (inner.Length > 1 && inner[0] == '-' && int.TryParse(inner[1..], out _)) color = Red;
                else if (FileUtils.IsSupportedFile(inner)) color = Magenta;
                return $"{color}{(bold ? Bold : string.Empty)}{inner}{Reset}";
            });
        }

        /// <summary>
        /// Formats elapsed milliseconds into a readable string.
        /// </summary>
        internal static string FormatElapsed(long ms)
        {
            if (ms < 1000) return $"{ms}ms";
            if (ms < 60_000) return $"{ms / 1000.0:F1}s";
            var minutes = ms / 60_000;
            var seconds = (ms % 60_000) / 1000;
            return $"{minutes}m {seconds}s";
        }

        /// <summary>
        /// Truncates a string to the given max length, appending "..." if truncated.
        /// </summary>
        internal static string TruncateString(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength) return value ?? string.Empty;
            if (maxLength <= 3) return value[..Math.Max(0, maxLength)];
            return value[..(maxLength - 3)] + "...";
        }

        /// <summary>
        /// Normalizes multi-line text by trimming leading/trailing blank lines and collapsing consecutive blank lines.
        /// </summary>
        internal static string NormalizeMultiLineText(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var lines = value.Split('\n');
            var result = new List<string>();
            bool lastWasEmpty = true;
            foreach (var line in lines) {
                var trimmed = line.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(trimmed)) {
                    if (!lastWasEmpty) {
                        result.Add(string.Empty);
                        lastWasEmpty = true;
                    }
                }
                else {
                    result.Add(trimmed);
                    lastWasEmpty = false;
                }
            }
            while (result.Count > 0 && string.IsNullOrWhiteSpace(result[^1])) {
                result.RemoveAt(result.Count - 1);
            }
            return string.Join(Environment.NewLine, result);
        }

        private static (string Segment, string Remaining) SplitAtVisibleWidth(string text, int maxWidth)
        {
            int visible = 0;
            int index = 0;
            int lastSpaceIndex = -1;
            int visibleAtLastSpace = 0;
            while (index < text.Length) {
                if (text[index] == '\x1b') {
                    int sequenceStart = index;
                    SkipAnsi(text, ref index);
                    if (index == sequenceStart) index++;
                    continue;
                }
                if (char.IsWhiteSpace(text[index])) {
                    lastSpaceIndex = index;
                    visibleAtLastSpace = visible;
                }
                int width = GetCharWidth(text[index]);
                if (visible + width > maxWidth) break;
                visible += width;
                index++;
            }
            if (index >= text.Length) return (text, string.Empty);
            if (lastSpaceIndex > 0 && visibleAtLastSpace > Math.Max(1, maxWidth / 2)) {
                return (text[..lastSpaceIndex], text[(lastSpaceIndex + 1)..]);
            }
            return (text[..Math.Max(index, 1)], text[Math.Max(index, 1)..]);
        }

        private static int GetPlainTextLength(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int length = 0;
            for (int i = 0; i < text.Length; i++) {
                if (text[i] == '\x1b') {
                    SkipAnsi(text, ref i);
                    continue;
                }
                length += GetCharWidth(text[i]);
            }
            return length;
        }

        private static int GetCharWidth(char c)
        {
            if (c == '\u200D' || (c >= '\uFE00' && c <= '\uFE0F')) return 0;
            if (c == '\u00AD' || c == '\u200B' || c == '\uFEFF') return 0;
            if (c >= '\u4E00' && c <= '\u9FFF') return 2;
            if (c >= '\uF900' && c <= '\uFAFF') return 2;
            if ((c >= '\uFF01' && c <= '\uFF60') || (c >= '\uFFE0' && c <= '\uFFE6')) return 2;
            if (c >= '\u3400' && c <= '\u4DBF') return 2;
            if (c >= '\u2E80' && c <= '\u303E') return 2;
            if ((c >= '\u1100' && c <= '\u115F') || (c >= '\uAC00' && c <= '\uD7AF')) return 2;
            return 1;
        }

        private static void SkipAnsi(string text, ref int index)
        {
            if (index + 1 >= text.Length || text[index] != '\x1b') return;
            if (text[index + 1] == '[') {
                index += 2;
                while (index < text.Length && text[index] < 0x40) index++;
                return;
            }
            if (text[index + 1] == ']') {
                index += 2;
                while (index < text.Length) {
                    if (text[index] == '\x1b' && index + 1 < text.Length && text[index + 1] == '\\') {
                        index++;
                        return;
                    }
                    index++;
                }
            }
        }
    }
}
