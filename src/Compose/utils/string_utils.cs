////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      string_utils.cs
//
//  Abstract:
//      String utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing string operations for Compose.
    /// </summary>
    public static class StringUtils
    {
        /// <summary>
        /// Represents the carriage-return character used for line endings.
        /// </summary>
        /// <remarks>
        /// This is the standard line ending for older macOS systems.
        /// </remarks>
        public const string CR = "\r";

        /// <summary>
        /// Represents the line-feed character used for line endings.
        /// </summary>
        /// <remarks>
        /// This is the standard line ending for Unix-based systems.
        /// </remarks>
        public const string LF = "\n";

        /// <summary>
        /// Represents the combination of the carriage-return and line-feed characters used for line endings.
        /// </summary>
        /// <remarks>
        /// This is the standard line ending for Windows systems.
        /// </remarks>
        public const string CRLF = "\r\n";

        /// <summary>
        /// The new line separators used for splitting text into lines.
        /// </summary>
        public static readonly string[] NewLineSeparators = new[] { CRLF, LF, CR };

        /// <summary>
        /// Returns the first line ending in content.
        /// </summary>
        /// <param name="content">The content to analyze for line endings.</param>
        /// <returns>The first line ending found, or the system default if none exists.</returns>
        public static string GetLineEnding(string content)
        {
            if (!string.IsNullOrEmpty(content)) {
                int crlfIndex = content.IndexOf(CRLF);
                if (crlfIndex >= 0) {
                    return CRLF;
                }

                int lfIndex = content.IndexOf(LF);
                if (lfIndex >= 0) {
                    return LF;
                }

                int crIndex = content.IndexOf(CR);
                if (crIndex >= 0) {
                    return CR;
                }
            }
            return Environment.NewLine;
        }

        /// <summary>
        /// Normalize line endings in the specified text.
        /// </summary>
        /// <param name="text">The text to normalize.</param>
        /// <param name="lineEnding">The line ending to normalize to (default is LF).</param>
        /// <returns>The text with normalized line endings.</returns>
        public static string NormalizeLineEndings(string text, string lineEnding = LF) =>
            text.ReplaceLineEndings(lineEnding);

        /// <summary>
        /// Converts the specified string to lowercase kebab-case.
        /// </summary>
        public static string ToKebabCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return text;
            var sb = new StringBuilder(text.Length);
            bool prevWasLower = false;
            foreach (var ch in text.Trim()) {
                if (ch == ' ' || ch == '_') {
                    if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
                    prevWasLower = false;
                }
                else if (char.IsUpper(ch)) {
                    if (prevWasLower && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
                    sb.Append(char.ToLowerInvariant(ch));
                    prevWasLower = false;
                }
                else {
                    sb.Append(char.ToLowerInvariant(ch));
                    prevWasLower = char.IsLower(ch);
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Converts strings to lowercase kebab-case, then filters empty values and deduplicates them.
        /// </summary>
        public static List<string> ToKebabCase(IEnumerable<string> texts) =>
            texts?.Select(ToKebabCase)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

        /// <summary>
        /// Converts the specified string to PascalCase.
        /// </summary>
        public static string ToPascalCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) {
                return text;
            }
            if (text.Contains('_')) {
                return string.Join("", text
                    .Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
            }
            return char.ToUpperInvariant(text[0]) + text[1..];
        }

        /// <summary>
        /// Converts strings to PascalCase, then filters empty values and deduplicates them.
        /// </summary>
        public static List<string> ToPascalCase(IEnumerable<string> texts) =>
            texts?.Select(ToPascalCase)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

        /// <summary>
        /// Converts the specified string to snake_case.
        /// </summary>
        public static string ToSnakeCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) {
                return text;
            }
            if (text.Contains('-')) {
                return string.Join("_", text
                    .Split('-', StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => word.ToLowerInvariant()));
            }
            return Regex.Replace(text, "(?<!^)([A-Z])", "_$1").ToLowerInvariant();
        }

        /// <summary>
        /// Converts strings to snake_case, then filters empty values and deduplicates them.
        /// </summary>
        public static List<string> ToSnakeCase(IEnumerable<string> texts) =>
            texts?.Select(ToSnakeCase)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

        /// <summary>
        /// Selects singular or plural text for a count.
        /// </summary>
        public static string Pluralize(int count, string singular, string plural = null) =>
            count == 1 ? singular : plural ?? $"{singular}s";

        /// <summary>
        /// Selects singular or plural text for a count.
        /// </summary>
        public static string Pluralize(long count, string singular, string plural = null) =>
            count == 1 ? singular : plural ?? $"{singular}s";

        /// <summary>
        /// Formats a count with a singular or plural noun.
        /// </summary>
        public static string CountLabel(int count, string singular, string plural = null) =>
            $"{count} {Pluralize(count, singular, plural)}";

        /// <summary>
        /// Formats a count with a singular or plural noun.
        /// </summary>
        public static string CountLabel(long count, string singular, string plural = null) =>
            $"{count} {Pluralize(count, singular, plural)}";

        /// <summary>
        /// Formats a count, noun, and matching singular or plural verb.
        /// </summary>
        public static string CountedClause(
            int count,
            string singularNoun,
            string singularVerb,
            string pluralVerb,
            string pluralNoun = null) =>
            $"{CountLabel(count, singularNoun, pluralNoun)} {(count == 1 ? singularVerb : pluralVerb)}";

        /// <summary>
        /// Formats a count, noun, and matching singular or plural verb.
        /// </summary>
        public static string CountedClause(
            long count,
            string singularNoun,
            string singularVerb,
            string pluralVerb,
            string pluralNoun = null) =>
            $"{CountLabel(count, singularNoun, pluralNoun)} {(count == 1 ? singularVerb : pluralVerb)}";

        /// <summary>
        /// Removes ending punctuation from the specified text.
        /// </summary>
        /// <param name="text">The text to remove ending punctuation from.</param>
        /// <param name="punctuation">The specific punctuation character to remove.</param>
        /// <returns>The text with ending punctuation removed.</returns>
        public static string RemoveEndingPunctuation(string text, char punctuation = '.') =>
            string.IsNullOrWhiteSpace(text) ? text : text.TrimEnd(punctuation);

        /// <summary>
        /// Removes all Unicode whitespace characters from the specified text.
        /// </summary>
        public static string RemoveUnicodeWhitespace(string text) =>
            new([.. (text ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch))]);

        /// <summary>
        /// Trims the specified string and returns null when the result is empty or whitespace.
        /// </summary>
        public static string TrimToNull(this string text) =>
            string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        /// <summary>
        /// Trims string values, removes empty entries, deduplicates case-insensitively, and sorts them.
        /// </summary>
        public static IReadOnlyList<string> NormalizeDistinctValues(IEnumerable<string> values) =>
            [.. (values ?? [])
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Trims string values, removes empty entries, and deduplicates them in input order.
        /// </summary>
        public static IReadOnlyList<string> NormalizeDistinctValuesInOrder(
            IEnumerable<string> values,
            StringComparer comparer = null) =>
            [.. (values ?? [])
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(comparer ?? StringComparer.Ordinal)];

        /// <summary>
        /// Generates common case variants of the specified string.
        /// </summary>
        /// <param name="text">The string to generate case variants for.</param>
        /// <returns>An array containing the original, camelCase, and snake_case versions.</returns>
        public static string[] GetCaseVariants(string text)
        {
            return string.IsNullOrWhiteSpace(text)
                ? []
                : [
                    // The original parameter name.
                    text,
                    // The parameter name with the first letter capitalized.
                    char.ToLowerInvariant(text[0]) + text[1..],
                    // The parameter name converted to snake_case.
                    Regex.Replace(text, "(?<!^)([A-Z])", "_$1").ToLowerInvariant()
                ];
        }

        /// <summary>
        /// Splits the specified text into its individual lines.
        /// </summary>
        /// <param name="text">The text to split into lines.</param>
        /// <param name="options">Options for splitting the text.</param>
        /// <returns>The individual lines.</returns>
        public static string[] SplitLines(string text, StringSplitOptions options = StringSplitOptions.None)
        {
            // Split the text into lines, handling different line endings.
            return string.IsNullOrWhiteSpace(text) ? [] : text.Split(NewLineSeparators, options);
        }

        /// <summary>
        /// Removes any trailing new line characters from the specified text.
        /// </summary>
        /// <param name="text">The text to remove trailing new lines from.</param>
        /// <returns>The text with trailing new lines removed.</returns>
        public static string RemoveTrailingNewLines(string text) =>
            string.IsNullOrEmpty(text) ? text : text.Trim('\r', '\n');

        /// <summary>
        /// Parses the specified markdown text and extracts all code blocks.
        /// </summary>
        /// <param name="text">The markdown text to parse.</param>
        /// <returns>A list of extracted code block strings.</returns>
        public static List<string> ParseCodeBlocksFromMarkdownText(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var codeBlocks = new List<string>();
            var currentBlock = new List<string>();
            int startLine = -1;
            bool insideCodeBlock = false;
            var lines = SplitLines(text);
            for (int i = 0; i < lines.Length; i++) {
                var line = lines[i];
                if (line.TrimStart().StartsWith("```")) {
                    if (!insideCodeBlock) {
                        // Start of a code block.
                        insideCodeBlock = true;
                        startLine = i + 1;
                        currentBlock.Clear();
                    }
                    else {
                        // End of the code block.
                        insideCodeBlock = false;
                        codeBlocks.Add(string.Join(Environment.NewLine, currentBlock));
                        currentBlock.Clear();
                    }
                }
                else if (insideCodeBlock) {
                    currentBlock.Add(line);
                }
            }
            // Detect if a code block was never closed, which may indicate a formatting error.
            if (insideCodeBlock) {
                throw new FormatException($"Found unclosed markdown code block starting at line `{startLine}`.");
            }
            return codeBlocks;
        }

        /// <summary>
        /// Trims UTF8 string to the specified byte length.
        /// </summary>
        /// <param name="input">Input string.</param>
        /// <param name="byteLength">Byte length.</param>
        /// <returns>UTF8 string trimmed to the specified byte length.</returns>
        public static string TrimToByteLength(this string input, int byteLength)
        {
            if (string.IsNullOrEmpty(input)) {
                return input;
            }

            var currentBytes = Encoding.UTF8.GetByteCount(input);
            if (currentBytes <= byteLength) {
                return input;
            }

            // Are we dealing with all 1-byte chars? If yes, use substring() => this cuts the time in half.
            if (currentBytes == input.Length) {
                return input.Substring(0, byteLength);
            }

            var bytesArray = Encoding.UTF8.GetBytes(input);
            Array.Resize(ref bytesArray, byteLength);
            var wordTrimmed = Encoding.UTF8.GetString(bytesArray, 0, byteLength);

            // If a multi-byte sequence was cut apart at the end, the decoder will put the Unicode replacement character (0xFFFD) at the end
            // of the string. This will not be part of the original string, so we can trim it off.
            char replacementChar = '\uFFFD';
            return wordTrimmed.TrimEnd(replacementChar);
        }
    }
}