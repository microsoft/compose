////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      change_patterns.cs
//
//  Abstract:
//      Generic change patterns, matcher forms, occurrences, instances, and deterministic analysis.
//


using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Compose.CodeAnalysis;
using Compose.Targets;
using Compose.Utils;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Compose.ChangeAnalysis
{
    /// <summary>
    /// Collection of structured change patterns.
    /// </summary>
    public sealed record ChangePatternSet
    {
        /// <summary>
        /// Structured change patterns.
        /// </summary>
        public List<ChangePattern> Patterns { get; init; } = [];

        /// <summary>
        /// JSON serialization options for patterns artifacts.
        /// </summary>
        internal static JsonSerializerOptions SerializerOptions { get; } = new(Settings.DefaultSerializerOptions) {
            WriteIndented = true
        };
    }

    /// <summary>
    /// Structured pattern describing an expected or forbidden code change.
    /// </summary>
    public sealed record ChangePattern
    {
        /// <summary>
        /// Replace operation: transform one form into another.
        /// </summary>
        public const string ReplaceOperation = "replace";

        /// <summary>
        /// Delete operation: remove the from form.
        /// </summary>
        public const string DeleteOperation = "delete";

        /// <summary>
        /// Insert operation: add the to form.
        /// </summary>
        public const string InsertOperation = "insert";

        /// <summary>
        /// Expected pattern role for desired transformations.
        /// </summary>
        public const string RoleExpectedPattern = "expected-pattern";

        /// <summary>
        /// Forbidden pattern role for forbidden code patterns.
        /// </summary>
        public const string RoleForbiddenPattern = "forbidden-pattern";

        /// <summary>
        /// Built-in pattern role for Compose-owned deterministic evidence.
        /// </summary>
        public const string RoleBuiltInPattern = "builtin";

        /// <summary>
        /// Source form role that should disappear.
        /// </summary>
        public const string FormRoleSource = "source";

        /// <summary>
        /// Target form role that should appear.
        /// </summary>
        public const string FormRoleTarget = "target";

        /// <summary>
        /// Original-code condition that restricts a forbidden pattern to matching changes.
        /// </summary>
        public const string FormRoleContext = "context";

        /// <summary>
        /// Forbidden form role that must not be introduced.
        /// </summary>
        public const string FormRoleForbidden = "forbidden";

        /// <summary>
        /// This form is expected to be absent after execution.
        /// </summary>
        public const string ExpectedPresenceAbsent = "absent";

        /// <summary>
        /// This form is expected to be present after execution.
        /// </summary>
        public const string ExpectedPresencePresent = "present";

        /// <summary>
        /// This form is guidance only and not a deterministic gate.
        /// </summary>
        public const string ExpectedPresenceGuidance = "guidance";

        /// <summary>
        /// The kebab-case identifier for the pattern.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Semantic role of the pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternRole { get; init; }

        /// <summary>
        /// The operation this pattern performs.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Operation { get; init; }

        /// <summary>
        /// The title for the pattern.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// The description of what needs to change and why.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Optional workspace-relative file globs for the entire pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Globs { get; init; }

        /// <summary>
        /// Source form, or a required original-code match when present on a forbidden pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternForm Find { get; init; }

        /// <summary>
        /// Desired resulting form or final-state condition.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternForm Ensure { get; init; }

        /// <summary>
        /// Forbidden code pattern for a forbidden pattern.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternForm Forbid { get; init; }
    }

    /// <summary>
    /// Directional matcher form within a change pattern.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ChangePatternForm
    {
        /// <summary>
        /// Literal exact matching.
        /// </summary>
        public const string Exact = "exact";

        /// <summary>
        /// .NET regex matching.
        /// </summary>
        public const string Regex = "regex";

        /// <summary>
        /// The matcher kind: exact or regex.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Literal text or .NET regex depending on <see cref="Kind"/>.
        /// </summary>
        public string Pattern { get; init; }

        /// <summary>
        /// Representative code for regex forms. Exact forms use <see cref="Pattern"/> directly.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Example { get; init; }

        /// <summary>
        /// Optional snippet tokens that vary in the authored snippet.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Placeholders { get; init; }

        /// <summary>
        /// Determines whether the provided kind resolves to <see cref="Exact"/>.
        /// </summary>
        internal static bool IsExact(string kind) =>
            string.Equals(kind, Exact, StringComparison.Ordinal);

        /// <summary>
        /// Determines whether the provided kind resolves to <see cref="Regex"/>.
        /// </summary>
        internal static bool IsRegex(string kind) =>
            string.Equals(kind, Regex, StringComparison.Ordinal);

        /// <summary>
        /// Determines whether the provided kind has deterministic matcher support.
        /// </summary>
        internal static bool IsDeterministic(string kind) =>
            IsExact(kind) || IsRegex(kind);

        /// <summary>
        /// Returns whether the provided kind is one of the well-known constants.
        /// </summary>
        internal static bool IsValid(string kind) =>
            kind is Exact or Regex;

        /// <summary>
        /// Returns the contract snippet represented by this runtime matcher.
        /// </summary>
        internal string AuthoringSnippet() =>
            IsExact(Kind) ? Pattern : IsRegex(Kind) ? Example : null;
    }

    /// <summary>
    /// One authored placeholder occurrence and its inferred matcher atom.
    /// </summary>
    /// <param name="Text">Authored placeholder text.</param>
    /// <param name="Start">Zero-based inclusive source offset.</param>
    /// <param name="End">Zero-based exclusive source offset.</param>
    /// <param name="AtomKind">Matcher atom inferred for the placeholder.</param>
    internal sealed record ChangePatternPlaceholderSpan(
        string Text,
        int Start,
        int End,
        string AtomKind);

    /// <summary>
    /// Shared placeholder parsing and matcher inference.
    /// </summary>
    internal static class ChangePatternPlaceholders
    {
        /// <summary>
        /// Returns the wildcard regex inferred for one placeholder value.
        /// </summary>
        internal static string MatcherRegex(string placeholder)
        {
            var value = placeholder ?? string.Empty;
            if (RegexUtils.IdentifierRegexPattern().IsMatch(value)) {
                return RegexUtils.IdentifierPattern;
            }
            if (RegexUtils.DecimalNumberRegexPattern().IsMatch(value)) {
                return RegexUtils.DecimalNumberPattern;
            }
            if (RegexUtils.QuotedStringRegexPattern().IsMatch(value)) {
                return RegexUtils.QuotedStringPattern;
            }
            return @".+?";
        }

        /// <summary>
        /// Finds non-overlapping placeholder spans in one snippet.
        /// </summary>
        internal static IReadOnlyList<ChangePatternPlaceholderSpan> FindSpans(
            string snippet,
            IReadOnlyList<string> placeholders,
            string filePath)
        {
            var source = new CodeShapeSource(
                CodeParsing.ParseSnippet(
                    filePath,
                    snippet),
                snippet);
            return FindSpans(
                snippet,
                placeholders,
                CodeSyntaxLeaves.Create(source));
        }

        /// <summary>
        /// Finds non-overlapping placeholder spans in one already parsed snippet.
        /// </summary>
        internal static IReadOnlyList<ChangePatternPlaceholderSpan> FindSpans(
            string snippet,
            IReadOnlyList<string> placeholders,
            IReadOnlyList<CodeSyntaxLeaf> leaves)
        {
            var identifiers = (leaves ?? [])
                .Where(leaf => leaf.Kind is CodeSyntaxLeafKind.Identifier)
                .ToList();
            var excluded = (leaves ?? [])
                .Where(leaf => leaf.Kind is CodeSyntaxLeafKind.Comment or CodeSyntaxLeafKind.Literal)
                .ToList();
            var candidates = new List<ChangePatternPlaceholderSpan>();
            foreach (var placeholder in placeholders ?? []) {
                if (RegexUtils.IdentifierRegexPattern().IsMatch(placeholder ?? string.Empty)) {
                    var identifierSpans = identifiers
                        .Where(leaf => string.Equals(
                            leaf.Text,
                            placeholder,
                            StringComparison.Ordinal))
                        .Select(leaf => new ChangePatternPlaceholderSpan(
                            placeholder,
                            leaf.StartOffset,
                            leaf.EndOffset,
                            "identifier"))
                        .ToList();
                    if (identifierSpans.Count == 0) {
                        identifierSpans.AddRange(RegexUtils.IdentifierTokenRegexPattern()
                            .Matches(snippet)
                            .Where(match => string.Equals(
                                match.Value,
                                placeholder,
                                StringComparison.Ordinal))
                            .Select(match => new ChangePatternPlaceholderSpan(
                                placeholder,
                                match.Index,
                                match.Index + match.Length,
                                "identifier"))
                            .Where(span => !excluded.Any(leaf =>
                                span.Start >= leaf.StartOffset
                                && span.End <= leaf.EndOffset)));
                    }
                    candidates.AddRange(identifierSpans);
                    continue;
                }
                for (var start = snippet.IndexOf(
                    placeholder,
                    StringComparison.Ordinal);
                    start >= 0;
                    start = snippet.IndexOf(
                        placeholder,
                        start + placeholder.Length,
                        StringComparison.Ordinal)) {
                    candidates.Add(new ChangePatternPlaceholderSpan(
                        placeholder,
                        start,
                        start + placeholder.Length,
                        AtomKind(placeholder)));
                }
            }
            var selected = new List<ChangePatternPlaceholderSpan>();
            foreach (var candidate in candidates
                .OrderBy(span => span.Start)
                .ThenByDescending(span => span.End - span.Start)) {
                if (candidate.Start >= (selected.LastOrDefault()?.End ?? 0)) {
                    selected.Add(candidate);
                }
            }
            return selected;
        }

        /// <summary>
        /// Returns the matcher atom inferred for one non-identifier placeholder.
        /// </summary>
        private static string AtomKind(string placeholder)
        {
            if (RegexUtils.DecimalNumberRegexPattern().IsMatch(placeholder ?? string.Empty)) {
                return "number";
            }
            if (RegexUtils.QuotedStringRegexPattern().IsMatch(placeholder ?? string.Empty)) {
                return "string literal";
            }
            return "text";
        }
    }

    /// <summary>
    /// Pattern artifact helpers shared across runtime surfaces.
    /// </summary>
    internal static class ChangePatternRules
    {
        /// <summary>
        /// The persisted runtime form name for find matchers.
        /// </summary>
        internal const string FindFormName = "find";

        /// <summary>
        /// The persisted runtime form name for ensure criteria.
        /// </summary>
        internal const string EnsureFormName = "ensure";

        /// <summary>
        /// Forbidden pattern forbidden result form name.
        /// </summary>
        internal const string ForbidFormName = "forbid";

        /// <summary>
        /// Enumerates the declared forms on a pattern in stable order.
        /// </summary>
        internal static IEnumerable<(string Name, ChangePatternForm Form)> EnumerateForms(this ChangePattern pattern)
        {
            if (pattern?.Find is not null) {
                yield return (FindFormName, pattern.Find);
            }
            if (pattern?.Ensure is not null) {
                yield return (EnsureFormName, pattern.Ensure);
            }
            if (pattern?.Forbid is not null) {
                yield return (ForbidFormName, pattern.Forbid);
            }
        }

        /// <summary>
        /// Returns whether a runtime pattern is a forbidden pattern.
        /// </summary>
        internal static bool IsForbiddenPattern(this ChangePattern pattern) =>
            string.Equals(pattern?.PatternRole, ChangePattern.RoleForbiddenPattern, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns the normalized pattern role.
        /// </summary>
        internal static string GetPatternRole(ChangePattern pattern) =>
            string.Equals(pattern?.PatternRole, ChangePattern.RoleBuiltInPattern, StringComparison.OrdinalIgnoreCase)
                ? ChangePattern.RoleBuiltInPattern
                : pattern.IsForbiddenPattern()
                    ? ChangePattern.RoleForbiddenPattern
                    : ChangePattern.RoleExpectedPattern;

        /// <summary>
        /// Returns the normalized semantic form role for evidence and UI projections.
        /// </summary>
        internal static string GetFormRole(ChangePattern pattern, string formName)
        {
            if (pattern.IsForbiddenPattern()) {
                if (string.Equals(formName, FindFormName, StringComparison.OrdinalIgnoreCase)) {
                    return ChangePattern.FormRoleContext;
                }
                if (string.Equals(formName, ForbidFormName, StringComparison.OrdinalIgnoreCase)) {
                    return ChangePattern.FormRoleForbidden;
                }
            }
            if (string.Equals(formName, FindFormName, StringComparison.OrdinalIgnoreCase)) {
                return ChangePattern.FormRoleSource;
            }
            if (string.Equals(formName, EnsureFormName, StringComparison.OrdinalIgnoreCase)) {
                return ChangePattern.FormRoleTarget;
            }
            return ChangePattern.FormRoleContext;
        }

        /// <summary>
        /// Returns whether the form should be present, absent, or semantic guidance.
        /// </summary>
        internal static string GetExpectedPresence(ChangePattern pattern, string formName)
        {
            var formRole = GetFormRole(pattern, formName);
            return formRole switch {
                ChangePattern.FormRoleSource => ChangePattern.ExpectedPresenceAbsent,
                ChangePattern.FormRoleForbidden => ChangePattern.ExpectedPresenceAbsent,
                ChangePattern.FormRoleTarget => ChangePattern.ExpectedPresencePresent,
                ChangePattern.FormRoleContext when pattern.IsForbiddenPattern() => ChangePattern.ExpectedPresencePresent,
                _ => ChangePattern.ExpectedPresenceGuidance
            };
        }

        /// <summary>
        /// Validates a persisted change pattern and applies minimal canonical formatting.
        /// </summary>
        internal static ChangePattern NormalizePatternArtifact(ChangePattern pattern)
        {
            if (pattern is null) {
                throw new InvalidDataException("Change patterns contain a null pattern.");
            }
            pattern = pattern with { Globs = NormalizePatternGlobs(pattern.Id, pattern.Globs) };
            if (pattern.IsForbiddenPattern()) {
                var find = ValidatePatternForm(pattern, FindFormName, pattern.Find);
                var forbidden = ValidatePatternForm(pattern, ForbidFormName, pattern.Forbid)
                    ?? throw new InvalidDataException(
                        $"Forbidden pattern `{pattern.Id ?? "(missing-id)"}` must specify `forbid`.");
                return pattern with {
                    Id = string.IsNullOrWhiteSpace(pattern.Id)
                        ? pattern.Id
                        : StringUtils.ToKebabCase(pattern.Id),
                    PatternRole = ChangePattern.RoleForbiddenPattern,
                    Operation = null,
                    Title = pattern.Title?.Trim(),
                    Description = pattern.Description?.Trim() ?? string.Empty,
                    Find = find,
                    Ensure = null,
                    Forbid = forbidden
                };
            }
            var operation = NormalizePatternOperation(pattern);
            var from = ValidatePatternForm(pattern, FindFormName, pattern.Find);
            var to = ValidatePatternForm(pattern, EnsureFormName, pattern.Ensure);
            if (operation is ChangePattern.DeleteOperation && from is null) {
                throw new InvalidDataException(
                    $"Delete pattern `{pattern.Id ?? "(missing-id)"}` must specify `from`.");
            }
            if (operation is ChangePattern.InsertOperation && to is null) {
                throw new InvalidDataException(
                    $"Insert pattern `{pattern.Id ?? "(missing-id)"}` must specify `to`.");
            }
            if (operation is ChangePattern.ReplaceOperation && (from is null || to is null)) {
                throw new InvalidDataException(
                    $"Replace pattern `{pattern.Id ?? "(missing-id)"}` must specify both `from` and `to`.");
            }
            return pattern with {
                Id = string.IsNullOrWhiteSpace(pattern.Id)
                    ? pattern.Id
                    : StringUtils.ToKebabCase(pattern.Id),
                Operation = operation,
                PatternRole = ChangePattern.RoleExpectedPattern,
                Title = pattern.Title?.Trim(),
                Description = pattern.Description?.Trim() ?? string.Empty,
                Find = operation is ChangePattern.InsertOperation ? null : from,
                Ensure = operation is ChangePattern.DeleteOperation ? null : to,
                Forbid = null
            };
        }

        /// <summary>
        /// Normalizes the pattern operation, inferring delete/insert/replace from shape.
        /// </summary>
        internal static string NormalizePatternOperation(ChangePattern pattern)
        {
            if (pattern.Find is not null && pattern.Ensure is not null) {
                return ChangePattern.ReplaceOperation;
            }
            if (pattern.Find is not null) {
                return ChangePattern.DeleteOperation;
            }
            if (pattern.Ensure is not null) {
                return ChangePattern.InsertOperation;
            }
            throw new InvalidDataException(
                $"Pattern `{pattern.Id ?? "(missing-id)"}` must specify `from`, `to`, or both.");
        }

        /// <summary>
        /// Validates a persisted matcher form for a change pattern.
        /// </summary>
        private static ChangePatternForm ValidatePatternForm(
            ChangePattern pattern,
            string formName,
            ChangePatternForm form)
        {
            if (form is null) {
                return null;
            }
            var kind = form.Kind?.Trim().ToLowerInvariant();
            if (!ChangePatternForm.IsValid(kind)) {
                throw new InvalidDataException(
                    $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` must specify kind as " +
                    $"'{ChangePatternForm.Exact}' or '{ChangePatternForm.Regex}'.");
            }
            var normalizedPattern = NormalizeFormValue(form.Pattern);
            if (string.IsNullOrWhiteSpace(normalizedPattern)) {
                throw new InvalidDataException(
                    $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` must specify `pattern`.");
            }
            var normalizedExample = NormalizeFormValue(form.Example);
            if (ChangePatternForm.IsExact(kind)) {
                if (!string.IsNullOrWhiteSpace(normalizedExample)) {
                    throw new InvalidDataException(
                        $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` exact matcher must not specify `example`.");
                }
            }
            else {
                if (ChangePatternForm.IsRegex(kind) && string.IsNullOrWhiteSpace(normalizedExample)) {
                    throw new InvalidDataException(
                        $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` {kind} matcher must specify `example`.");
                }
                if (ChangePatternForm.IsRegex(kind)) {
                    ValidateRegexMatchesExample(pattern, formName, normalizedPattern, normalizedExample);
                }
            }
            return form with {
                Kind = kind,
                Pattern = normalizedPattern,
                Example = string.IsNullOrWhiteSpace(normalizedExample) ? null : normalizedExample
            };
        }

        /// <summary>
        /// Normalizes workspace-relative pattern globs and rejects unsafe path forms.
        /// </summary>
        internal static List<string> NormalizePatternGlobs(
            string patternId,
            IReadOnlyList<string> globs)
        {
            if (globs is not { Count: > 0 }) {
                return null;
            }
            var normalizedGlobs = new List<string>();
            foreach (var fileGlob in globs) {
                var normalized = PathUtils.NormalizePathToUnixStyle(fileGlob?.Trim());
                if (string.IsNullOrWhiteSpace(normalized)) {
                    continue;
                }
                var fieldName = $"Pattern `{patternId ?? "(missing-id)"}` globs";
                InputValidation.ValidateRelativePathLikeToken(normalized, fieldName);
                try {
                    new Matcher().AddInclude(normalized);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                    throw new InvalidDataException($"{fieldName} contains invalid glob `{normalized}`: {ex.Message}", ex);
                }
                if (!normalizedGlobs.Contains(normalized, StringComparer.OrdinalIgnoreCase)) normalizedGlobs.Add(normalized);
            }
            return normalizedGlobs.Count > 0 ? normalizedGlobs : null;
        }

        /// <summary>
        /// Trims and normalizes one authored form value.
        /// </summary>
        private static string NormalizeFormValue(string value) =>
            string.IsNullOrEmpty(value)
                ? value
                : StringUtils.NormalizeLineEndings(value).Trim();

        /// <summary>
        /// Validates that a regex matcher recognizes its required example.
        /// </summary>
        private static void ValidateRegexMatchesExample(
            ChangePattern pattern,
            string formName,
            string regexPattern,
            string example)
        {
            Regex regex;
            try {
                regex = new Regex(regexPattern, RegexOptions.Multiline);
            }
            catch (ArgumentException ex) {
                throw new InvalidDataException(
                    $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` has an invalid regex pattern: {ex.Message}",
                    ex);
            }
            if (!regex.IsMatch(example)) {
                throw new InvalidDataException(
                    $"Pattern `{pattern.Id ?? "(missing-id)"}` form `{formName}` regex pattern must match its example. " +
                    "Adjust either `pattern` or `example` so the example demonstrates the regex.");
            }
        }
    }

    /// <summary>
    /// Canonical durable statuses for one pattern instance.
    /// </summary>
    internal static class ChangePatternInstanceStatuses
    {
        /// <summary>
        /// The changed edit satisfies the pattern.
        /// </summary>
        internal const string Resolved = "resolved";
        /// <summary>
        /// The changed edit does not satisfy the pattern.
        /// </summary>
        internal const string Unresolved = "unresolved";
        /// <summary>
        /// Available evidence cannot establish one verdict.
        /// </summary>
        internal const string Unverified = "unverified";
    }

    /// <summary>
    /// Canonical source sides for one exact pattern occurrence.
    /// </summary>
    internal static class ChangePatternOccurrenceSides
    {
        /// <summary>
        /// Occurrence belongs to reconstructed source before the edit.
        /// </summary>
        internal const string Old = "old";
        /// <summary>
        /// Occurrence belongs to verified source after the edit.
        /// </summary>
        internal const string New = "new";
    }

    /// <summary>
    /// Canonical reasons explaining a pattern instance verdict.
    /// </summary>
    internal static class ChangePatternInstanceReasons
    {
        /// <summary>
        /// More than one equally strong attribution exists.
        /// </summary>
        internal const string AmbiguousAttribution = "ambiguous-attribution";
        /// <summary>
        /// The expected target form was not produced.
        /// </summary>
        internal const string ExpectedMissing = "expected-missing";
        /// <summary>
        /// The expected target form was produced.
        /// </summary>
        internal const string ExpectedProduced = "expected-produced";
        /// <summary>
        /// No atomic fact could own the occurrence.
        /// </summary>
        internal const string FactUnavailable = "fact-unavailable";
        /// <summary>
        /// The edit introduced a forbidden form.
        /// </summary>
        internal const string ForbiddenIntroduced = "forbidden-introduced";
        /// <summary>
        /// The authored matcher could not be evaluated.
        /// </summary>
        internal const string MatcherFailed = "matcher-failed";
        /// <summary>
        /// The source form remains after the edit.
        /// </summary>
        internal const string SourceRemains = "source-remains";
        /// <summary>
        /// The source form was removed.
        /// </summary>
        internal const string SourceRemoved = "source-removed";
        /// <summary>
        /// Reconstructed source was unavailable.
        /// </summary>
        internal const string SourceUnavailable = "source-unavailable";
    }

    /// <summary>
    /// Shared control-plane vocabulary for pattern evidence and decision reasons.
    /// </summary>
    internal static class ChangePatternEvidenceVocabulary
    {
        /// <summary>
        /// Canonical evidence kind, source, and category.
        /// </summary>
        internal const string Kind = "pattern-evidence";
        /// <summary>
        /// Decision reason code for unresolved changed-edit instances.
        /// </summary>
        internal const string UnresolvedReasonCode = "pattern-instance-unresolved";
        /// <summary>
        /// Decision reason code for pattern instances without authoritative attribution.
        /// </summary>
        internal const string UnverifiedReasonCode = "pattern-instance-unverified";
    }

    /// <summary>
    /// Exact durable occurrence of one pattern form in real parsed source.
    /// </summary>
    internal sealed record ChangePatternOccurrence(
        string OccurrenceId,
        string PatternId,
        string FormName,
        string FormRole,
        string Side,
        string FilePath,
        int StartLine,
        int StartColumn,
        int EndLine,
        int EndColumn,
        string EditKey,
        string SelectedFactId);

    /// <summary>
    /// Exact occurrence paired with its parsed source subject for shape staging.
    /// </summary>
    /// <param name="Occurrence">Durable exact pattern occurrence.</param>
    /// <param name="Subject">Parsed source subject covering the occurrence.</param>
    /// <param name="SemanticOwnerKey">Nearest uniquely aligned semantic-owner path.</param>
    /// <param name="SyntaxPathKey">Nearest uniquely aligned composite syntax path.</param>
    internal sealed record PatternOccurrenceAnalysis(
        ChangePatternOccurrence Occurrence,
        CodeShapeSubject Subject,
        string SemanticOwnerKey,
        string SyntaxPathKey);

    /// <summary>
    /// Pattern verdict anchored to a concrete edit or changed candidate region.
    /// </summary>
    internal sealed record ChangePatternInstance(
        string InstanceId,
        string PatternId,
        string Status,
        string Reason,
        string FilePath,
        string EditKey,
        IReadOnlyList<ChangePatternOccurrence> Occurrences);

    /// <summary>
    /// Ordered pattern instances and exact occurrences prepared for one changed file.
    /// </summary>
    internal sealed record FilePatternAnalysis(
        string FilePath,
        IReadOnlyList<ChangePatternInstance> Instances,
        IReadOnlyList<PatternOccurrenceAnalysis> Occurrences);

    /// <summary>
    /// One exact authored placeholder range and its inferred matcher atom.
    /// </summary>
    internal sealed record ChangePatternSlotRange
    {
        /// <summary>
        /// Authored placeholder text.
        /// </summary>
        public string Name { get; init; }
        /// <summary>
        /// Matcher atom inferred for this placeholder.
        /// </summary>
        public string AtomKind { get; init; }
        /// <summary>
        /// One-based inclusive start line.
        /// </summary>
        public int StartLine { get; init; }
        /// <summary>
        /// One-based inclusive start column.
        /// </summary>
        public int StartColumn { get; init; }
        /// <summary>
        /// One-based exclusive end line.
        /// </summary>
        public int EndLine { get; init; }
        /// <summary>
        /// One-based exclusive end column.
        /// </summary>
        public int EndColumn { get; init; }
    }

    /// <summary>
    /// Persistable definition analysis for one pattern form.
    /// </summary>
    internal sealed record ChangePatternFormDefinitionAnalysis
    {
        /// <summary>
        /// Exact authored placeholder ranges.
        /// </summary>
        public IReadOnlyList<ChangePatternSlotRange> Slots { get; init; } = [];
        /// <summary>
        /// Parsed source retained while the analysis is built.
        /// </summary>
        internal CodeShapeSource Source { get; init; }
        /// <summary>
        /// Parsed syntax leaves retained while the analysis is built.
        /// </summary>
        internal IReadOnlyList<CodeSyntaxLeaf> Leaves { get; init; } = [];
    }

    /// <summary>
    /// Persistable analysis of one canonical pattern definition.
    /// </summary>
    internal sealed record ChangePatternDefinitionAnalysis
    {
        /// <summary>
        /// Content identity for the normalized pattern definition.
        /// </summary>
        public string DefinitionDigest { get; init; }
        /// <summary>
        /// Stable pattern id.
        /// </summary>
        public string PatternId { get; init; }
        /// <summary>
        /// Expected or forbidden pattern role.
        /// </summary>
        public string PatternRole { get; init; }

        /// <summary>
        /// Source-form analysis when present.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternFormDefinitionAnalysis Find { get; init; }

        /// <summary>
        /// Desired-form analysis when present.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternFormDefinitionAnalysis Ensure { get; init; }

        /// <summary>
        /// Forbidden-form analysis when present.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChangePatternFormDefinitionAnalysis Forbid { get; init; }

        /// <summary>
        /// Normalized facts describing only fixed source changes.
        /// </summary>
        public IReadOnlyList<ChangeFactRecord> ChangeFacts { get; init; } = [];
    }

    /// <summary>
    /// Identifies registered and selected placeholder ranges in one editor snippet.
    /// </summary>
    internal sealed record ChangePatternFormPreview(
        IReadOnlyList<ChangePatternSlotRange> Slots, IReadOnlyList<ChangePatternSlotRange> SelectionSlots);

    /// <summary>
    /// Combines a snippet diff, change facts, and placeholder highlights for authoring.
    /// </summary>
    internal sealed record ChangePatternDiffPreview(
        string Diff, IReadOnlyList<ChangeFactRecord> ChangeFacts,
        ChangePatternFormPreview Before = null, ChangePatternFormPreview After = null);

    /// <summary>
    /// Analyzes canonical pattern definitions through the regular diff pipeline.
    /// </summary>
    internal static class ChangePatternDefinitionAnalyzer
    {
        /// <summary>
        /// Stable domain separating definition digests from other hashes.
        /// </summary>
        private const string DefinitionDigestDomain = "change-pattern-definition-v1";

        /// <summary>
        /// Previews unnormalized editor text without creating or persisting a pattern.
        /// </summary>
        internal static ChangePatternDiffPreview PreviewChanges(
            string before, string after,
            List<string> beforePlaceholders = null, List<string> afterPlaceholders = null,
            string beforeSelection = null, string afterSelection = null, string filePath = null)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            if (beforePlaceholders?.Any(string.IsNullOrWhiteSpace) == true
                || afterPlaceholders?.Any(string.IsNullOrWhiteSpace) == true) {
                throw new ArgumentException("Placeholder names must not be empty.");
            }
            const int maximumCharacters = 32768;
            if (before.Length > maximumCharacters || after.Length > maximumCharacters) {
                throw new ArgumentException("Live highlighting supports up to 32,768 characters per snippet. You can still edit and confirm patterns without placeholders.");
            }
            var beforeAnalysis = before.Length == 0 ? null : AnalyzeForm(
                new ChangePatternForm { Kind = ChangePatternForm.Exact, Pattern = before, Placeholders = beforePlaceholders }, filePath, null);
            var afterAnalysis = after.Length == 0 ? null : AnalyzeForm(
                new ChangePatternForm { Kind = ChangePatternForm.Exact, Pattern = after, Placeholders = afterPlaceholders }, filePath, null);
            if (beforeAnalysis?.Source.LineCount > 1000 || afterAnalysis?.Source.LineCount > 1000) {
                throw new ArgumentException("Live highlighting supports up to 1,000 lines per snippet. You can still edit and confirm patterns without placeholders.");
            }
            return AnalyzeChanges("preview", PatternDiffPath(filePath), beforeAnalysis, afterAnalysis) with {
                Before = PreviewForm(beforeAnalysis, beforeSelection),
                After = PreviewForm(afterAnalysis, afterSelection)
            };
        }

        /// <summary>
        /// Locates registered placeholders and valid selection matches in one snippet.
        /// </summary>
        private static ChangePatternFormPreview PreviewForm(ChangePatternFormDefinitionAnalysis form, string selection)
        {
            var slots = form?.Slots ?? [];
            if (form is null || string.IsNullOrWhiteSpace(selection)
                || selection != selection.Trim() || selection.Any(char.IsControl)
                || selection.Length > form.Source.Content.Length) {
                return new ChangePatternFormPreview(slots, []);
            }
            return new ChangePatternFormPreview(slots, CreateSlotRanges(form.Source,
                ChangePatternPlaceholders.FindSpans(form.Source.Content, [selection], form.Leaves)));
        }

        /// <summary>
        /// Returns the content identity used to reuse persisted definition analysis.
        /// </summary>
        internal static string DefinitionDigest(ChangePattern input)
        {
            var pattern = ChangePatternRules.NormalizePatternArtifact(input);
            return HashUtils.GetSha256Hex(JsonSerializer.Serialize(new {
                domain = DefinitionDigestDomain,
                pattern.Id,
                role = ChangePatternRules.GetPatternRole(pattern),
                pattern.Globs,
                forms = pattern.EnumerateForms().Select(item => new {
                    item.Name,
                    snippet = item.Form.AuthoringSnippet(),
                    item.Form.Placeholders
                })
            }, Settings.DefaultSerializerOptions));
        }

        /// <summary>
        /// Analyzes one normalized pattern definition.
        /// </summary>
        internal static ChangePatternDefinitionAnalysis Analyze(ChangePattern input)
        {
            var pattern = ChangePatternRules.NormalizePatternArtifact(input);
            var definitionDigest = DefinitionDigest(pattern);
            var filePath = pattern.Globs is { Count: > 0 } ? pattern.Globs[0] : null;
            var primaryForm = pattern.Find ?? pattern.Ensure ?? pattern.Forbid;
            var primaryAnalysis = AnalyzeForm(
                primaryForm,
                filePath,
                defaultLanguage: null);
            var language = primaryAnalysis?.Source.Syntax.Language;
            var findAnalysis = ReferenceEquals(primaryForm, pattern.Find)
                ? primaryAnalysis
                : AnalyzeForm(pattern.Find, filePath, language);
            var ensureAnalysis = ReferenceEquals(primaryForm, pattern.Ensure)
                ? primaryAnalysis
                : AnalyzeForm(pattern.Ensure, filePath, language);
            var forbidAnalysis = ReferenceEquals(primaryForm, pattern.Forbid)
                ? primaryAnalysis
                : AnalyzeForm(pattern.Forbid, filePath, language);
            var afterAnalysis = forbidAnalysis ?? ensureAnalysis;
            var changeFacts = pattern.IsForbiddenPattern() && findAnalysis is null
                ? []
                : AnalyzeChanges(
                    definitionDigest,
                    PatternDiffPath(filePath),
                    findAnalysis,
                    afterAnalysis).ChangeFacts;
            return new ChangePatternDefinitionAnalysis {
                DefinitionDigest = definitionDigest,
                PatternId = pattern.Id,
                PatternRole = ChangePatternRules.GetPatternRole(pattern),
                Find = findAnalysis,
                Ensure = ensureAnalysis,
                Forbid = forbidAnalysis,
                ChangeFacts = changeFacts
            };
        }

        /// <summary>
        /// Parses one authored form for both slot and change-fact analysis.
        /// </summary>
        private static ChangePatternFormDefinitionAnalysis AnalyzeForm(
            ChangePatternForm form,
            string filePath,
            CodeParserLanguage defaultLanguage)
        {
            if (form is null) return null;
            var snippet = form.AuthoringSnippet();
            var source = new CodeShapeSource(
                CodeParsing.ParseSnippet(
                    filePath,
                    snippet,
                    defaultLanguage),
                snippet);
            var leaves = CodeSyntaxLeaves.Create(source);
            return new ChangePatternFormDefinitionAnalysis {
                Slots = CreateSlotRanges(source, ChangePatternPlaceholders.FindSpans(
                        snippet,
                        form.Placeholders,
                        leaves)),
                Source = source,
                Leaves = leaves
            };
        }

        /// <summary>
        /// Converts placeholder spans into editor line and column ranges.
        /// </summary>
        private static IReadOnlyList<ChangePatternSlotRange> CreateSlotRanges(
            CodeShapeSource source, IReadOnlyList<ChangePatternPlaceholderSpan> spans) =>
            [.. spans.Select(span => {
                var start = SourcePosition(source, span.Start);
                var end = SourcePosition(source, span.End);
                return new ChangePatternSlotRange {
                    Name = span.Text,
                    AtomKind = span.AtomKind,
                    StartLine = start.Line,
                    StartColumn = start.Column,
                    EndLine = end.Line,
                    EndColumn = end.Column
                };
            })];

        /// <summary>
        /// Extracts normalized atomic facts from regular classified diff regions.
        /// </summary>
        private static ChangePatternDiffPreview AnalyzeChanges(
            string definitionDigest,
            string filePath,
            ChangePatternFormDefinitionAnalysis before,
            ChangePatternFormDefinitionAnalysis after)
        {
            if (before is null && after is null) return new ChangePatternDiffPreview(string.Empty, []);
            var beforeSource = before?.Source;
            var afterSource = after?.Source;
            if (!UnifiedDiff.TryCreateUnifiedDiff(
                filePath,
                SourceLines(beforeSource),
                SourceLines(afterSource),
                beforeSource is not null,
                afterSource is not null,
                contextLines: 0,
                out var diff)) {
                throw new InvalidDataException(
                    $"Pattern definition `{definitionDigest}` could not be aligned.");
            }
            return new ChangePatternDiffPreview(diff, [.. UnifiedDiff.Parse(diff)
                .SelectMany(file => EditClassifier.ClassifyRegions(
                    filePath,
                    file.Hunks,
                    beforeSource?.Syntax.Language ?? afterSource?.Syntax.Language,
                    beforeSource,
                    afterSource))
                .SelectMany(region => ChangeFactExtractor.Extract(
                    region.Entry.EditKey,
                    region.Region,
                    beforeSource,
                    afterSource,
                    before?.Leaves ?? [],
                    after?.Leaves ?? []).Persisted)
                .Where(fact =>
                    !Overlaps(fact.BeforeRange, before?.Slots)
                    && !Overlaps(fact.AfterRange, after?.Slots))]);
        }

        /// <summary>
        /// Creates a synthetic path while preserving any language extension hint.
        /// </summary>
        private static string PatternDiffPath(string filePath) =>
            $"pattern{Path.GetExtension(filePath ?? string.Empty)}";

        /// <summary>
        /// Projects source lines required by the shared edit-region pipeline.
        /// </summary>
        private static IReadOnlyList<string> SourceLines(CodeShapeSource source) =>
            source is null
                ? []
                : Enumerable.Range(1, source.LineCount)
                    .Select(line => source.GetText(line, line))
                    .ToList();

        /// <summary>
        /// Converts one source offset to one-based UTF-16 coordinates.
        /// </summary>
        private static (int Line, int Column) SourcePosition(
            CodeShapeSource source,
            int offset)
        {
            var bounded = Math.Clamp(offset, 0, source?.Content.Length ?? 0);
            var point = source.GetSourcePosition(bounded);
            var lineStart = source.GetCharacterOffset(point.Row, 1);
            return (point.Row, Math.Max(1, bounded - lineStart + 1));
        }

        /// <summary>
        /// Returns whether one fact range intersects an intentionally variable slot.
        /// </summary>
        private static bool Overlaps(
            ChangeFactRange range,
            IReadOnlyList<ChangePatternSlotRange> slots)
        {
            if (range is null || slots is null) return false;
            return slots.Any(slot =>
                Compare(
                    range.StartLine,
                    range.StartColumn,
                    slot.EndLine,
                    slot.EndColumn) < 0
                && Compare(
                    slot.StartLine,
                    slot.StartColumn,
                    range.EndLine,
                    range.EndColumn) < 0);
        }

        /// <summary>
        /// Compares one-based source positions.
        /// </summary>
        private static int Compare(
            int leftLine,
            int leftColumn,
            int rightLine,
            int rightColumn)
        {
            var line = leftLine.CompareTo(rightLine);
            return line != 0 ? line : leftColumn.CompareTo(rightColumn);
        }
    }

    /// <summary>
    /// Prepares deterministic pattern instances from reconstructed source and authoritative change facts.
    /// </summary>
    internal static class ChangePatternAnalyzer
    {
        /// <summary>
        /// The maximum number of preserved candidate assignments to consider before giving up on correlation.
        /// </summary>
        private const int PreservedAlignmentStateBudget = 1_000_000;

        /// <summary>
        /// Separates private identity components before assignment or hashing.
        /// </summary>
        private const char IdentityComponentSeparator = '\u001f';
        /// <summary>
        /// The maximum time to allow for a regex match before giving up on correlation.
        /// </summary>
        private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Analyzes only the supplied reconstructed file and classified edit regions.
        /// </summary>
        internal static FilePatternAnalysis Analyze(
            ResolvedTarget target,
            ClassifiedFileChange fileChange,
            IReadOnlyList<ChangePattern> patterns,
            IReadOnlyDictionary<string, ExtractedEditFacts> editFacts)
        {
            var filePath = CanonicalFilePath(fileChange);
            var scopePath = ResolveScopePath(target, fileChange);
            var scopes = CreateEditScopes(fileChange, editFacts);
            var instanceAnalyses = new List<PatternInstanceAnalysis>();
            foreach (var pattern in (patterns ?? [])
                .Where(pattern => !string.IsNullOrWhiteSpace(pattern?.Id))
                .OrderBy(pattern => pattern.Id, StringComparer.Ordinal)
                .ThenBy(pattern => pattern.Title, StringComparer.Ordinal)) {
                instanceAnalyses.AddRange(AnalyzePattern(
                    target,
                    fileChange,
                    filePath,
                    scopePath,
                    pattern,
                    scopes));
            }
            var orderedInstances = instanceAnalyses
                .DistinctBy(item => item.Instance.InstanceId, StringComparer.Ordinal)
                .OrderBy(item => item.Instance.PatternId, StringComparer.Ordinal)
                .ThenBy(item => item.Instance.EditKey, StringComparer.Ordinal)
                .ThenBy(item => FirstOccurrenceSide(item.Instance))
                .ThenBy(item => FirstOccurrenceLine(item.Instance))
                .ThenBy(item => FirstOccurrenceColumn(item.Instance))
                .ThenBy(item => item.Instance.InstanceId, StringComparer.Ordinal)
                .ToList();
            var orderedOccurrences = orderedInstances
                .SelectMany(item => item.Occurrences)
                .DistinctBy(item => item.Occurrence.OccurrenceId, StringComparer.Ordinal)
                .OrderBy(item => SideOrder(item.Occurrence.Side))
                .ThenBy(item => item.Occurrence.StartLine)
                .ThenBy(item => item.Occurrence.StartColumn)
                .ThenBy(item => item.Occurrence.EndLine)
                .ThenBy(item => item.Occurrence.EndColumn)
                .ThenBy(item => item.Occurrence.PatternId, StringComparer.Ordinal)
                .ThenBy(item => item.Occurrence.FormName, StringComparer.Ordinal)
                .ThenBy(item => item.Occurrence.OccurrenceId, StringComparer.Ordinal)
                .ToList();
            return new FilePatternAnalysis(
                filePath,
                [.. orderedInstances.Select(item => item.Instance)],
                orderedOccurrences);
        }

        /// <summary>
        /// Applies the operation-specific correlation rules for one pattern.
        /// </summary>
        private static IReadOnlyList<PatternInstanceAnalysis> AnalyzePattern(
            ResolvedTarget target,
            ClassifiedFileChange fileChange,
            string filePath,
            string scopePath,
            ChangePattern pattern,
            IReadOnlyList<EditScope> scopes)
        {
            var searches = new List<FormSearch>();
            if (pattern.IsForbiddenPattern()) {
                searches.Add(SearchForm(
                    target,
                    scopePath,
                    filePath,
                    pattern,
                    ChangePatternRules.ForbidFormName,
                    ChangePattern.FormRoleForbidden,
                    ChangePatternOccurrenceSides.New,
                    pattern.Forbid,
                    fileChange?.AfterSource,
                    scopes));
                if (pattern.Find is not null) {
                    searches.Add(SearchForm(
                        target,
                        scopePath,
                        filePath,
                        pattern,
                        ChangePatternRules.FindFormName,
                        ChangePattern.FormRoleContext,
                        ChangePatternOccurrenceSides.Old,
                        pattern.Find,
                        fileChange?.BeforeSource,
                        scopes));
                }
            }
            else {
                if (pattern.Find is not null) {
                    searches.Add(SearchForm(
                        target,
                        scopePath,
                        filePath,
                        pattern,
                        ChangePatternRules.FindFormName,
                        ChangePattern.FormRoleSource,
                        ChangePatternOccurrenceSides.Old,
                        pattern.Find,
                        fileChange?.BeforeSource,
                        scopes));
                    searches.Add(SearchForm(
                        target,
                        scopePath,
                        filePath,
                        pattern,
                        ChangePatternRules.FindFormName,
                        ChangePattern.FormRoleSource,
                        ChangePatternOccurrenceSides.New,
                        pattern.Find,
                        fileChange?.AfterSource,
                        scopes));
                }
                if (pattern.Ensure is not null) {
                    searches.Add(SearchForm(
                        target,
                        scopePath,
                        filePath,
                        pattern,
                        ChangePatternRules.EnsureFormName,
                        ChangePattern.FormRoleTarget,
                        ChangePatternOccurrenceSides.New,
                        pattern.Ensure,
                        fileChange?.AfterSource,
                        scopes));
                }
            }
            var failures = searches
                .SelectMany(search => search.Failures)
                .ToList();
            if (failures.Count > 0) {
                return CreateFailureInstances(pattern, filePath, failures);
            }
            if (pattern.IsForbiddenPattern()) {
                return AnalyzeForbidden(
                    pattern,
                    filePath,
                    SelectCandidates(searches, ChangePatternRules.ForbidFormName, ChangePatternOccurrenceSides.New),
                    SelectCandidates(searches, ChangePatternRules.FindFormName, ChangePatternOccurrenceSides.Old));
            }
            var oldFind = SelectCandidates(
                searches,
                ChangePatternRules.FindFormName,
                ChangePatternOccurrenceSides.Old);
            var newFind = SelectCandidates(
                searches,
                ChangePatternRules.FindFormName,
                ChangePatternOccurrenceSides.New);
            var newEnsure = SelectCandidates(
                searches,
                ChangePatternRules.EnsureFormName,
                ChangePatternOccurrenceSides.New);
            if (pattern.Find is not null) {
                var residuals = SearchSemanticOwnerResiduals(
                    target?.Id,
                    filePath,
                    pattern,
                    searches.Single(search =>
                        string.Equals(
                            search.FormName,
                            ChangePatternRules.FindFormName,
                            StringComparison.Ordinal)
                        && string.Equals(
                            search.Side,
                            ChangePatternOccurrenceSides.Old,
                            StringComparison.Ordinal)),
                    fileChange?.BeforeSource,
                    searches.Single(search =>
                        string.Equals(
                            search.FormName,
                            ChangePatternRules.FindFormName,
                            StringComparison.Ordinal)
                        && string.Equals(
                            search.Side,
                            ChangePatternOccurrenceSides.New,
                            StringComparison.Ordinal)),
                    fileChange?.AfterSource,
                    [.. oldFind, .. newFind, .. newEnsure],
                    scopes);
                oldFind = MergeCandidates(oldFind, residuals.Old);
                newFind = MergeCandidates(newFind, residuals.New);
            }
            return pattern.Find is not null
                ? AnalyzeSourceAnchored(pattern, filePath, oldFind, newFind, newEnsure, scopes)
                : AnalyzeEnsureOnly(pattern, filePath, newEnsure);
        }

        /// <summary>
        /// Creates one conservative instance per concrete failed edit scope.
        /// </summary>
        private static IReadOnlyList<PatternInstanceAnalysis> CreateFailureInstances(
            ChangePattern pattern,
            string filePath,
            IReadOnlyList<SearchFailure> failures)
        {
            return [.. failures
                .SelectMany(failure => failure.EditKeys.Select(editKey => new {
                    EditKey = editKey,
                    failure.Reason
                }))
                .GroupBy(item => item.EditKey, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => CreateInstance(
                    pattern.Id,
                    filePath,
                    group.Key,
                    $"scope:{group.Key}",
                    ChangePatternInstanceStatuses.Unverified,
                    group.Any(item => string.Equals(
                        item.Reason,
                        ChangePatternInstanceReasons.MatcherFailed,
                        StringComparison.Ordinal))
                            ? ChangePatternInstanceReasons.MatcherFailed
                            : ChangePatternInstanceReasons.SourceUnavailable,
                    []))];
        }

        /// <summary>
        /// Creates replacement and deletion instances anchored by old find occurrences.
        /// </summary>
        private static IReadOnlyList<PatternInstanceAnalysis> AnalyzeSourceAnchored(
            ChangePattern pattern,
            string filePath,
            IReadOnlyList<MatchCandidate> oldFind,
            IReadOnlyList<MatchCandidate> newFind,
            IReadOnlyList<MatchCandidate> newEnsure,
            IReadOnlyList<EditScope> scopes)
        {
            var instances = new List<PatternInstanceAnalysis>();
            var remainingAssignments = BuildCandidateAssignments(
                oldFind,
                newFind,
                CandidateAssignmentPhase.SourceRemains);
            var remainingTargetIds = remainingAssignments.Matches.Values
                .Select(candidate => candidate.Analysis.Occurrence.OccurrenceId)
                .ToHashSet(StringComparer.Ordinal);
            var uncertainFindCandidates = newFind
                .Where(candidate => !remainingTargetIds.Contains(
                    candidate.Analysis.Occurrence.OccurrenceId))
                .ToList();
            var sourcesWithoutRemaining = oldFind
                .Where(source => !remainingAssignments.Matches.ContainsKey(
                    source.Analysis.Occurrence.OccurrenceId))
                .ToList();
            var ensureAssignments = BuildCandidateAssignments(
                sourcesWithoutRemaining,
                newEnsure,
                CandidateAssignmentPhase.ExpectedResult);
            var directlyAssignedSourceIds = ensureAssignments.Matches.Keys
                .ToHashSet(StringComparer.Ordinal);
            var directlyAssignedTargetIds = ensureAssignments.Matches.Values
                .Select(candidate => candidate.Analysis.Occurrence.OccurrenceId)
                .ToHashSet(StringComparer.Ordinal);
            var preservedAssignments = BuildPreservedCandidateAssignments(
                [.. sourcesWithoutRemaining
                    .Where(source => !directlyAssignedSourceIds.Contains(
                        source.Analysis.Occurrence.OccurrenceId)
                        && !ensureAssignments.AmbiguousSourceIds.Contains(
                            source.Analysis.Occurrence.OccurrenceId))],
                [.. newEnsure
                    .Where(target => !directlyAssignedTargetIds.Contains(
                        target.Analysis.Occurrence.OccurrenceId))],
                scopes);
            ensureAssignments = new CandidateAssignments(
                ensureAssignments.Matches
                    .Concat(preservedAssignments.Matches)
                    .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal),
                ensureAssignments.AmbiguousSourceIds
                    .Concat(preservedAssignments.AmbiguousSourceIds)
                    .ToHashSet(StringComparer.Ordinal));
            foreach (var source in oldFind) {
                if (remainingAssignments.AmbiguousSourceIds.Contains(
                    source.Analysis.Occurrence.OccurrenceId)) {
                    instances.Add(CreateUnverifiedAmbiguousSourceInstance(
                        pattern.Id,
                        filePath,
                        source,
                        CandidatesForEdit(
                            newFind,
                            source.EditKey,
                            requireFacts: false)));
                    continue;
                }
                if (remainingAssignments.Matches.TryGetValue(
                    source.Analysis.Occurrence.OccurrenceId,
                    out var remaining)) {
                    instances.Add(CreateInstance(
                        pattern.Id,
                        filePath,
                        source.EditKey,
                        source.Analysis.Occurrence.OccurrenceId,
                        ChangePatternInstanceStatuses.Unresolved,
                        ChangePatternInstanceReasons.SourceRemains,
                        [source.Analysis, remaining.Analysis]));
                    continue;
                }
                if (!source.HasEditScope) {
                    instances.Add(CreateUnverifiedCandidateInstance(pattern.Id, filePath, source));
                    continue;
                }
                var uncertainFind = UncertainForSource(
                    uncertainFindCandidates,
                    source);
                if (uncertainFind is not null) {
                    instances.Add(CreateUnverifiedPairInstance(pattern.Id, filePath, source, uncertainFind));
                    continue;
                }
                if (!source.IsFactBacked) {
                    instances.Add(CreateUnverifiedCandidateInstance(pattern.Id, filePath, source));
                    continue;
                }
                if (ensureAssignments.AmbiguousSourceIds.Contains(
                    source.Analysis.Occurrence.OccurrenceId)) {
                    var ambiguousTargets = CandidatesForEdit(
                        newEnsure,
                        source.EditKey,
                        requireFacts: false)
                        .Where(target => target.IsFactBacked
                            || IsPreservedCandidateInScopes(
                                source,
                                target,
                                scopes))
                        .ToList();
                    instances.Add(CreateUnverifiedAmbiguousSourceInstance(
                        pattern.Id,
                        filePath,
                        source,
                        ambiguousTargets));
                    continue;
                }
                if (ensureAssignments.Matches.TryGetValue(
                    source.Analysis.Occurrence.OccurrenceId,
                    out var ensured)) {
                    instances.Add(CreateInstance(
                        pattern.Id,
                        filePath,
                        source.EditKey,
                        source.Analysis.Occurrence.OccurrenceId,
                        ChangePatternInstanceStatuses.Resolved,
                        ChangePatternInstanceReasons.ExpectedProduced,
                        [source.Analysis, ensured.Analysis]));
                    continue;
                }
                var uncertainEnsure = UncertainForSource(newEnsure, source);
                if (uncertainEnsure is not null) {
                    instances.Add(CreateUnverifiedPairInstance(pattern.Id, filePath, source, uncertainEnsure));
                    continue;
                }
                var hasEnsure = pattern.Ensure is not null;
                instances.Add(CreateInstance(
                    pattern.Id,
                    filePath,
                    source.EditKey,
                    source.Analysis.Occurrence.OccurrenceId,
                    hasEnsure
                        ? ChangePatternInstanceStatuses.Unresolved
                        : ChangePatternInstanceStatuses.Resolved,
                    hasEnsure
                        ? ChangePatternInstanceReasons.ExpectedMissing
                        : ChangePatternInstanceReasons.SourceRemoved,
                    [source.Analysis]));
            }
            return instances;
        }

        /// <summary>
        /// Creates resolved instances for fact-backed ensure-only occurrences.
        /// </summary>
        private static IReadOnlyList<PatternInstanceAnalysis> AnalyzeEnsureOnly(
            ChangePattern pattern,
            string filePath,
            IReadOnlyList<MatchCandidate> ensure)
        {
            return [.. ensure.Select(candidate =>
                candidate.IsFactBacked
                    ? CreateInstance(
                        pattern.Id,
                        filePath,
                        candidate.EditKey,
                        candidate.Analysis.Occurrence.OccurrenceId,
                        ChangePatternInstanceStatuses.Resolved,
                        ChangePatternInstanceReasons.ExpectedProduced,
                        [candidate.Analysis])
                    : CreateUnverifiedCandidateInstance(pattern.Id, filePath, candidate))];
        }

        /// <summary>
        /// Creates forbidden instances only where any authored original-code condition also matches.
        /// </summary>
        private static IReadOnlyList<PatternInstanceAnalysis> AnalyzeForbidden(
            ChangePattern pattern,
            string filePath,
            IReadOnlyList<MatchCandidate> forbidden,
            IReadOnlyList<MatchCandidate> original)
        {
            var instances = new List<PatternInstanceAnalysis>();
            foreach (var candidate in forbidden) {
                var originalMatches = CandidatesForEdit(
                    original,
                    candidate.EditKey,
                    requireFacts: true);
                if (pattern.Find is not null && originalMatches.Count == 0) {
                    var uncertain = original.FirstOrDefault(item =>
                        (!item.IsFactBacked || !candidate.IsFactBacked)
                        && item.ScopeKeys.Any(key => candidate.ScopeKeys.Contains(key, StringComparer.Ordinal)));
                    if (uncertain is not null) {
                        instances.Add(CreateUnverifiedPairInstance(
                            pattern.Id, filePath, candidate, uncertain,
                            candidate.UnverifiedReason ?? uncertain.UnverifiedReason));
                    }
                    continue;
                }
                if (!candidate.IsFactBacked) {
                    instances.Add(CreateUnverifiedCandidateInstance(pattern.Id, filePath, candidate));
                    continue;
                }
                instances.Add(CreateInstance(
                    pattern.Id,
                    filePath,
                    candidate.EditKey,
                    candidate.Analysis.Occurrence.OccurrenceId,
                    ChangePatternInstanceStatuses.Unresolved,
                    ChangePatternInstanceReasons.ForbiddenIntroduced,
                    [candidate.Analysis, .. originalMatches.Select(item => item.Analysis)]));
            }
            return instances;
        }

        /// <summary>
        /// Creates one unverified instance for an occurrence without unique fact attribution.
        /// </summary>
        private static PatternInstanceAnalysis CreateUnverifiedCandidateInstance(
            string patternId,
            string filePath,
            MatchCandidate candidate) =>
            CreateInstance(
                patternId,
                filePath,
                candidate.EditKey,
                candidate.Analysis.Occurrence.OccurrenceId,
                ChangePatternInstanceStatuses.Unverified,
                candidate.UnverifiedReason,
                [candidate.Analysis]);

        /// <summary>
        /// Creates one source-only ambiguity while retaining every candidate for shape preparation.
        /// </summary>
        private static PatternInstanceAnalysis CreateUnverifiedAmbiguousSourceInstance(
            string patternId,
            string filePath,
            MatchCandidate source,
            IReadOnlyList<MatchCandidate> candidates)
        {
            var prepared = CreateInstance(
                patternId,
                filePath,
                source.EditKey,
                source.Analysis.Occurrence.OccurrenceId,
                ChangePatternInstanceStatuses.Unverified,
                ChangePatternInstanceReasons.AmbiguousAttribution,
                [source.Analysis]);
            return prepared with {
                Occurrences = [
                    .. prepared.Occurrences,
                    .. (candidates ?? []).Select(candidate => candidate.Analysis)
                ]
            };
        }

        /// <summary>
        /// Creates one unverified instance when a related candidate is uncertain.
        /// </summary>
        private static PatternInstanceAnalysis CreateUnverifiedPairInstance(
            string patternId,
            string filePath,
            MatchCandidate source,
            MatchCandidate related,
            string reason = null) =>
            CreateInstance(
                patternId,
                filePath,
                source.EditKey,
                source.Analysis.Occurrence.OccurrenceId,
                ChangePatternInstanceStatuses.Unverified,
                reason
                    ?? related.UnverifiedReason
                    ?? ChangePatternInstanceReasons.AmbiguousAttribution,
                [source.Analysis, related.Analysis]);

        /// <summary>
        /// Creates one stable instance and orders its distinct exact occurrences.
        /// </summary>
        private static PatternInstanceAnalysis CreateInstance(
            string patternId,
            string filePath,
            string editKey,
            string anchorIdentity,
            string status,
            string reason,
            IReadOnlyList<PatternOccurrenceAnalysis> occurrences)
        {
            var ordered = (occurrences ?? [])
                .Where(item => item?.Occurrence is not null)
                .DistinctBy(item => item.Occurrence.OccurrenceId, StringComparer.Ordinal)
                .OrderBy(item => SideOrder(item.Occurrence.Side))
                .ThenBy(item => item.Occurrence.StartLine)
                .ThenBy(item => item.Occurrence.StartColumn)
                .ThenBy(item => item.Occurrence.FormName, StringComparer.Ordinal)
                .ThenBy(item => item.Occurrence.OccurrenceId, StringComparer.Ordinal)
                .ToList();
            var instanceId = StableId(
                "pattern-instance-v1",
                patternId,
                filePath,
                editKey,
                anchorIdentity);
            return new PatternInstanceAnalysis(
                new ChangePatternInstance(
                    instanceId,
                    patternId,
                    status,
                    reason,
                    filePath,
                    editKey,
                    [.. ordered.Select(item => item.Occurrence)]),
                ordered);
        }

        /// <summary>
        /// Returns assigned candidates for one exact edit.
        /// </summary>
        private static IReadOnlyList<MatchCandidate> CandidatesForEdit(
            IReadOnlyList<MatchCandidate> candidates,
            string editKey,
            bool requireFacts) =>
            [.. (candidates ?? [])
                .Where(candidate => candidate.HasEditScope
                    && (!requireFacts || candidate.IsFactBacked)
                    && string.Equals(candidate.EditKey, editKey, StringComparison.Ordinal))
                .OrderBy(candidate => candidate.Analysis.Occurrence.StartLine)
                .ThenBy(candidate => candidate.Analysis.Occurrence.StartColumn)
                .ThenBy(candidate => candidate.Analysis.Occurrence.OccurrenceId, StringComparer.Ordinal)];

        /// <summary>
        /// Builds one global source-to-target assignment per edit.
        /// </summary>
        private static CandidateAssignments BuildCandidateAssignments(
            IReadOnlyList<MatchCandidate> sources,
            IReadOnlyList<MatchCandidate> targets,
            CandidateAssignmentPhase phase)
        {
            var matches = new Dictionary<string, MatchCandidate>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var assignedTargetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assignmentKey in (sources ?? [])
                .Where(source => HasAssignmentScope(source, phase)
                    && (!RequiresFacts(phase) || source.IsFactBacked))
                .Select(source => AssignmentKey(source, phase))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)) {
                var sourcePool = CandidatesForAssignment(
                    sources,
                    assignmentKey,
                    phase,
                    RequiresFacts(phase)).ToList();
                var targetPool = CandidatesForAssignment(
                    targets,
                    assignmentKey,
                    phase,
                    RequiresFacts(phase)).ToList();
                if (targetPool.Count == 0) continue;
                PairUniqueFactCandidates(
                    sourcePool,
                    targetPool,
                    matches,
                    assignedTargetIds);
                PairCandidatesByAlignmentKey(
                    sourcePool,
                    targetPool,
                    candidate => candidate.SyntaxPathKey,
                    phase,
                    matches,
                    ambiguous,
                    assignedTargetIds);
                PairCandidatesByAlignmentKey(
                    sourcePool,
                    targetPool,
                    candidate => candidate.SemanticOwnerKey,
                    phase,
                    matches,
                    ambiguous,
                    assignedTargetIds);
                foreach (var source in sourcePool.Where(source =>
                    targetPool.Any(target =>
                        CandidateAlignment(source, target)
                            is CandidateAlignmentRelation.Unknown))) {
                    ambiguous.Add(source.Analysis.Occurrence.OccurrenceId);
                }
            }
            return new CandidateAssignments(matches, ambiguous);
        }

        /// <summary>
        /// Pairs one-to-one candidates selected by the same authoritative fact.
        /// </summary>
        private static void PairUniqueFactCandidates(
            IList<MatchCandidate> sources,
            IList<MatchCandidate> targets,
            IDictionary<string, MatchCandidate> matches,
            ISet<string> assignedTargetIds)
        {
            var sourcesByFact = IndexCandidatesByFact(sources);
            var targetsByFact = IndexCandidatesByFact(targets);
            foreach (var factId in sourcesByFact.Keys
                .Intersect(targetsByFact.Keys, StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)) {
                var factSources = sourcesByFact[factId];
                if (factSources.Count != 1) continue;
                var factTargets = targetsByFact[factId]
                    .Where(target => !assignedTargetIds.Contains(
                        target.Analysis.Occurrence.OccurrenceId)
                        && CandidateAlignment(factSources[0], target)
                            is not CandidateAlignmentRelation.Different)
                    .Take(2)
                    .ToList();
                if (factTargets.Count != 1) continue;
                AssignCandidate(
                    factSources[0],
                    factTargets[0],
                    matches,
                    assignedTargetIds);
                sources.Remove(factSources[0]);
                targets.Remove(factTargets[0]);
            }
        }

        /// <summary>
        /// Indexes fact-backed candidates once for linear shared-fact lookup.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<MatchCandidate>>
            IndexCandidatesByFact(IEnumerable<MatchCandidate> candidates) =>
            (candidates ?? [])
                .Where(candidate => candidate.IsFactBacked)
                .GroupBy(
                    candidate => candidate.Analysis.Occurrence.SelectedFactId,
                    StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<MatchCandidate>)[.. group],
                    StringComparer.Ordinal);

        /// <summary>
        /// Pairs candidates only inside one shared aligned syntax identity.
        /// </summary>
        private static void PairCandidatesByAlignmentKey(
            IList<MatchCandidate> sources,
            IList<MatchCandidate> targets,
            Func<MatchCandidate, string> keySelector,
            CandidateAssignmentPhase phase,
            IDictionary<string, MatchCandidate> matches,
            ISet<string> ambiguous,
            ISet<string> assignedTargetIds)
        {
            var sourceGroups = IndexCandidatesByAlignmentKey(sources, keySelector);
            var targetGroups = IndexCandidatesByAlignmentKey(targets, keySelector);
            foreach (var key in sourceGroups.Keys
                .Intersect(targetGroups.Keys, StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)) {
                var sourcePool = sourceGroups[key];
                var targetPool = targetGroups[key];
                if (!sourcePool.Any(source => targetPool.Any(target =>
                    CandidateAlignment(source, target)
                        is CandidateAlignmentRelation.Same))) {
                    continue;
                }
                if (phase is CandidateAssignmentPhase.SourceRemains) {
                    PairResidualCandidatePool(
                        sourcePool,
                        targetPool,
                        matches,
                        ambiguous,
                        assignedTargetIds);
                }
                else if (sourcePool.Count == 1
                    && targetPool.Count == 1
                    && CandidateAlignment(sourcePool[0], targetPool[0])
                        is CandidateAlignmentRelation.Same) {
                    AssignCandidate(
                        sourcePool[0],
                        targetPool[0],
                        matches,
                        assignedTargetIds);
                }
                else {
                    ambiguous.UnionWith(sourcePool.Select(source =>
                        source.Analysis.Occurrence.OccurrenceId));
                }
                foreach (var source in sourcePool) sources.Remove(source);
                foreach (var target in targetPool) targets.Remove(target);
            }
        }

        /// <summary>
        /// Indexes candidates by one non-empty aligned syntax identity.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<MatchCandidate>>
            IndexCandidatesByAlignmentKey(
                IEnumerable<MatchCandidate> candidates,
                Func<MatchCandidate, string> keySelector) =>
            (candidates ?? [])
                .Select(candidate => (
                    Candidate: candidate,
                    Key: keySelector(candidate)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Key))
                .GroupBy(item => item.Key, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<MatchCandidate>)[..
                        group.Select(item => item.Candidate)],
                    StringComparer.Ordinal);

        /// <summary>
        /// Returns candidates participating in one phase-specific assignment scope.
        /// </summary>
        private static IReadOnlyList<MatchCandidate> CandidatesForAssignment(
            IReadOnlyList<MatchCandidate> candidates,
            string assignmentKey,
            CandidateAssignmentPhase phase,
            bool requireFacts) =>
            [.. (candidates ?? [])
                .Where(candidate => HasAssignmentScope(candidate, phase)
                    && (!requireFacts || candidate.IsFactBacked)
                    && string.Equals(
                        AssignmentKey(candidate, phase),
                        assignmentKey,
                        StringComparison.Ordinal))
                .OrderBy(candidate => candidate.Analysis.Occurrence.StartLine)
                .ThenBy(candidate => candidate.Analysis.Occurrence.StartColumn)
                .ThenBy(candidate => candidate.Analysis.Occurrence.OccurrenceId, StringComparer.Ordinal)];

        /// <summary>
        /// Returns the correlation scope used by one assignment phase.
        /// </summary>
        private static string AssignmentKey(
            MatchCandidate candidate,
            CandidateAssignmentPhase phase) =>
            phase is CandidateAssignmentPhase.SourceRemains
                ? candidate?.CorrelationKey
                : candidate?.EditKey;

        /// <summary>
        /// Returns whether one candidate has the scope required by an assignment phase.
        /// </summary>
        private static bool HasAssignmentScope(
            MatchCandidate candidate,
            CandidateAssignmentPhase phase) =>
            !string.IsNullOrWhiteSpace(AssignmentKey(candidate, phase));

        /// <summary>
        /// Pairs residuals only through exact physical continuity.
        /// </summary>
        private static void PairResidualCandidatePool(
            IReadOnlyList<MatchCandidate> sources,
            IReadOnlyList<MatchCandidate> targets,
            IDictionary<string, MatchCandidate> matches,
            ISet<string> ambiguous,
            ISet<string> assignedTargetIds)
        {
            var remainingSources = sources.ToList();
            var remainingTargets = targets.ToList();
            var targetsByRange = remainingTargets
                .GroupBy(candidate => OccurrenceRangeKey(
                    candidate.Analysis.Occurrence))
                .Where(group => group.Count() == 1)
                .ToDictionary(
                    group => group.Key,
                    group => group.Single());
            foreach (var source in remainingSources.ToList()) {
                var rangeKey = OccurrenceRangeKey(
                    source.Analysis.Occurrence);
                if (!targetsByRange.TryGetValue(rangeKey, out var target)
                    || CandidateAlignment(source, target)
                        is CandidateAlignmentRelation.Different) {
                    continue;
                }
                AssignCandidate(
                    source,
                    target,
                    matches,
                    assignedTargetIds);
                remainingSources.Remove(source);
                remainingTargets.Remove(target);
                targetsByRange.Remove(rangeKey);
            }
            foreach (var source in remainingSources.Where(source =>
                remainingTargets.Any(target =>
                    CandidateAlignment(source, target)
                        is not CandidateAlignmentRelation.Different))) {
                ambiguous.Add(source.Analysis.Occurrence.OccurrenceId);
            }
        }

        /// <summary>
        /// Records one source-to-target assignment.
        /// </summary>
        private static void AssignCandidate(
            MatchCandidate source,
            MatchCandidate target,
            IDictionary<string, MatchCandidate> matches,
            ISet<string> assignedTargetIds)
        {
            matches[source.Analysis.Occurrence.OccurrenceId] = target;
            assignedTargetIds.Add(
                target.Analysis.Occurrence.OccurrenceId);
        }

        /// <summary>
        /// Returns one side-independent exact occurrence range key.
        /// </summary>
        private static string OccurrenceRangeKey(
            ChangePatternOccurrence occurrence) =>
            $"{occurrence.StartLine}:{occurrence.StartColumn}:"
            + $"{occurrence.EndLine}:{occurrence.EndColumn}";

        /// <summary>
        /// Pairs target forms that are uniquely derived from one source form by proven deletions.
        /// </summary>
        private static CandidateAssignments BuildPreservedCandidateAssignments(
            IReadOnlyList<MatchCandidate> sources,
            IReadOnlyList<MatchCandidate> targets,
            IReadOnlyList<EditScope> scopes)
        {
            var matches = new Dictionary<string, MatchCandidate>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (var scope in (scopes ?? [])
                .OrderBy(scope => scope.EditKey, StringComparer.Ordinal)) {
                var sourcePool = CandidatesForEdit(
                    sources,
                    scope.EditKey,
                    requireFacts: true);
                var allTargets = CandidatesForEdit(
                    targets,
                    scope.EditKey,
                    requireFacts: false);
                var targetPool = allTargets
                    .Where(target => !target.IsFactBacked)
                    .ToList();
                var compatible = sourcePool.ToDictionary(
                    source => source.Analysis.Occurrence.OccurrenceId,
                    source => targetPool
                        .Where(target => IsPreservedCandidateInScope(
                            source,
                            target,
                            scope))
                        .ToList(),
                    StringComparer.Ordinal);
                var sourceCountByTarget = compatible.Values
                    .SelectMany(items => items)
                    .GroupBy(
                        target => target.Analysis.Occurrence.OccurrenceId,
                        StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
                foreach (var source in sourcePool) {
                    var sourceId = source.Analysis.Occurrence.OccurrenceId;
                    var candidates = compatible[sourceId];
                    if (candidates.Count == 1
                        && sourceCountByTarget[candidates[0].Analysis.Occurrence.OccurrenceId] == 1) {
                        matches[sourceId] = candidates[0];
                    }
                    else if (candidates.Count > 0
                        || HasUnknownAlignment(source, allTargets)) {
                        ambiguous.Add(sourceId);
                    }
                }
            }
            return new CandidateAssignments(matches, ambiguous);
        }

        /// <summary>
        /// Returns whether the target text is the source text after only fact-backed deletions and whitespace changes.
        /// </summary>
        private static bool IsPreservedResult(
            MatchCandidate source,
            MatchCandidate target,
            EditScope scope)
        {
            if (source?.IsFactBacked != true
                || target?.HasEditScope != true
                || target.IsFactBacked
                || scope?.Facts?.Extracted is null
                || !string.Equals(source.EditKey, target.EditKey, StringComparison.Ordinal)
                || !string.Equals(source.EditKey, scope.EditKey, StringComparison.Ordinal)) {
                return false;
            }
            var sourceText = source.Analysis.Subject.Text;
            var targetText = target.Analysis.Subject.Text;
            if (string.IsNullOrEmpty(sourceText)
                || string.IsNullOrEmpty(targetText)) {
                return false;
            }
            var sourceStart = source.Analysis.Subject.StartOffset;
            var sourceEnd = source.Analysis.Subject.EndOffset;
            var deletionRanges = scope.Facts.Extracted.Facts
                .Where(fact =>
                    ChangeFactAuthority.IsDecisionEligible(fact)
                    && fact.Before is not null
                    && fact.After is null)
                .Select(fact => fact.Before)
                .Where(span =>
                    span.StartOffset >= sourceStart
                    && span.EndOffset <= sourceEnd
                    && span.EndOffset > span.StartOffset)
                .Select(span => (
                    Start: span.StartOffset - sourceStart,
                    End: span.EndOffset - sourceStart))
                .Distinct()
                .OrderBy(span => span.Start)
                .ThenBy(span => span.End)
                .ToList();
            if (deletionRanges.Count == 0
                || deletionRanges.Zip(
                    deletionRanges.Skip(1),
                    (left, right) => left.End > right.Start)
                    .Any(overlaps => overlaps)) {
                return false;
            }
            return CanAlignPreservedResult(sourceText, targetText, deletionRanges);
        }

        /// <summary>
        /// Returns whether one target is a structurally compatible preserved result in the supplied edit.
        /// </summary>
        private static bool IsPreservedCandidateInScope(
            MatchCandidate source,
            MatchCandidate target,
            EditScope scope) =>
            CandidateAlignment(source, target)
                    is not CandidateAlignmentRelation.Different
                && IsPreservedResult(source, target, scope);

        /// <summary>
        /// Returns whether one target is a preserved result in any authoritative source edit.
        /// </summary>
        private static bool IsPreservedCandidateInScopes(
            MatchCandidate source,
            MatchCandidate target,
            IReadOnlyList<EditScope> scopes) =>
            (scopes ?? []).Any(scope =>
                IsPreservedCandidateInScope(source, target, scope));

        /// <summary>
        /// Finds an alignment that treats each deletion fact as one atomic optional removal.
        /// </summary>
        private static bool CanAlignPreservedResult(
            string source,
            string target,
            IReadOnlyList<(int Start, int End)> deletionRanges)
        {
            var rangesByStart = deletionRanges.ToDictionary(
                range => range.Start,
                range => range.End);
            var pending = new Stack<(int Source, int Target, bool DeletedFact)>();
            var visited = new HashSet<(int Source, int Target, bool DeletedFact)>();
            pending.Push((0, 0, false));
            while (pending.Count > 0) {
                var state = pending.Pop();
                if (!visited.Add(state)) continue;
                if (visited.Count > PreservedAlignmentStateBudget) return false;
                if (state.Source == source.Length
                    && state.Target == target.Length) {
                    if (state.DeletedFact) return true;
                    continue;
                }
                if (state.Target < target.Length
                    && char.IsWhiteSpace(target[state.Target])) {
                    pending.Push((
                        state.Source,
                        state.Target + 1,
                        state.DeletedFact));
                }
                if (state.Source >= source.Length) continue;
                if (rangesByStart.TryGetValue(state.Source, out var factEnd)) {
                    pending.Push((factEnd, state.Target, true));
                    var length = factEnd - state.Source;
                    if (state.Target + length <= target.Length
                        && source.AsSpan(state.Source, length).SequenceEqual(
                            target.AsSpan(state.Target, length))) {
                        pending.Push((
                            factEnd,
                            state.Target + length,
                            state.DeletedFact));
                    }
                    continue;
                }
                if (char.IsWhiteSpace(source[state.Source])) {
                    pending.Push((
                        state.Source + 1,
                        state.Target,
                        state.DeletedFact));
                }
                if (state.Target < target.Length
                    && source[state.Source] == target[state.Target]) {
                    pending.Push((
                        state.Source + 1,
                        state.Target + 1,
                        state.DeletedFact));
                }
            }
            return false;
        }

        /// <summary>
        /// Returns the first non-conflicting uncertain candidate in the source edit.
        /// </summary>
        private static MatchCandidate UncertainForSource(
            IReadOnlyList<MatchCandidate> candidates,
            MatchCandidate source) =>
            (candidates ?? [])
                .Where(candidate => !candidate.IsFactBacked
                    && candidate.ScopeKeys.Contains(source.EditKey, StringComparer.Ordinal)
                    && CandidateAlignment(source, candidate)
                        is not CandidateAlignmentRelation.Different)
                .OrderBy(candidate => candidate.Analysis.Occurrence.StartLine)
                .ThenBy(candidate => candidate.Analysis.Occurrence.StartColumn)
                .ThenBy(candidate => candidate.Analysis.Occurrence.OccurrenceId, StringComparer.Ordinal)
                .FirstOrDefault();

        /// <summary>
        /// Compares all available semantic and structural alignment signals.
        /// </summary>
        private static CandidateAlignmentRelation CandidateAlignment(
            MatchCandidate source,
            MatchCandidate target)
        {
            if (source is null || target is null) {
                return CandidateAlignmentRelation.Unknown;
            }
            var semanticOwner = KeyAlignment(
                source.SemanticOwnerKey,
                target.SemanticOwnerKey);
            var syntaxPath = KeyAlignment(
                source.SyntaxPathKey,
                target.SyntaxPathKey);
            if (semanticOwner is CandidateAlignmentRelation.Different
                || syntaxPath is CandidateAlignmentRelation.Different) {
                return CandidateAlignmentRelation.Different;
            }
            return semanticOwner is CandidateAlignmentRelation.Same
                || syntaxPath is CandidateAlignmentRelation.Same
                    ? CandidateAlignmentRelation.Same
                    : CandidateAlignmentRelation.Unknown;
        }

        /// <summary>
        /// Compares one optional aligned identity without conflating absence and conflict.
        /// </summary>
        private static CandidateAlignmentRelation KeyAlignment(
            string source,
            string target)
        {
            if (string.IsNullOrWhiteSpace(source)
                || string.IsNullOrWhiteSpace(target)) {
                return CandidateAlignmentRelation.Unknown;
            }
            return string.Equals(source, target, StringComparison.Ordinal)
                ? CandidateAlignmentRelation.Same
                : CandidateAlignmentRelation.Different;
        }

        /// <summary>
        /// Returns whether one candidate has plausible targets without a unique aligned identity.
        /// </summary>
        private static bool HasUnknownAlignment(
            MatchCandidate source,
            IReadOnlyList<MatchCandidate> targets) =>
            (targets ?? []).Any(target =>
                CandidateAlignment(source, target)
                    is CandidateAlignmentRelation.Unknown);

        /// <summary>
        /// Returns whether one phase requires authoritative fact attribution.
        /// </summary>
        private static bool RequiresFacts(CandidateAssignmentPhase phase) =>
            phase is not CandidateAssignmentPhase.SourceRemains;

        /// <summary>
        /// Selects candidates from one named form and side.
        /// </summary>
        private static IReadOnlyList<MatchCandidate> SelectCandidates(
            IReadOnlyList<FormSearch> searches,
            string formName,
            string side) =>
            [.. (searches ?? [])
                .Where(search => string.Equals(search.FormName, formName, StringComparison.Ordinal)
                    && string.Equals(search.Side, side, StringComparison.Ordinal))
                .SelectMany(search => search.Candidates)
                .OrderBy(candidate => candidate.Analysis.Occurrence.StartLine)
                .ThenBy(candidate => candidate.Analysis.Occurrence.StartColumn)
                .ThenBy(candidate => candidate.Analysis.Occurrence.OccurrenceId, StringComparer.Ordinal)];

        /// <summary>
        /// Merges physical candidates without duplicating changed-line matches.
        /// </summary>
        private static IReadOnlyList<MatchCandidate> MergeCandidates(
            IReadOnlyList<MatchCandidate> first,
            IReadOnlyList<MatchCandidate> second) =>
            [.. (first ?? [])
                .Concat(second ?? [])
                .DistinctBy(
                    candidate => candidate.Analysis.Occurrence.OccurrenceId,
                    StringComparer.Ordinal)
                .OrderBy(candidate => candidate.Analysis.Occurrence.StartLine)
                .ThenBy(candidate => candidate.Analysis.Occurrence.StartColumn)
                .ThenBy(candidate => candidate.Analysis.Occurrence.OccurrenceId, StringComparer.Ordinal)];

        /// <summary>
        /// Finds untouched source forms inside semantic owners anchored by pattern-relevant edits.
        /// </summary>
        private static SemanticOwnerResidualSearch SearchSemanticOwnerResiduals(
            string targetId,
            string filePath,
            ChangePattern pattern,
            FormSearch oldSearch,
            CodeShapeSource oldSource,
            FormSearch newSearch,
            CodeShapeSource newSource,
            IReadOnlyList<MatchCandidate> anchors,
            IReadOnlyList<EditScope> scopes)
        {
            var semanticOwnerAnchors = (anchors ?? [])
                .Where(candidate => candidate.HasEditScope
                    && !string.IsNullOrWhiteSpace(candidate.SemanticOwnerKey))
                .Select(candidate => new SemanticOwnerAnchor(
                    candidate.EditKey,
                    candidate.SemanticOwnerKey))
                .Distinct()
                .OrderBy(anchor => anchor.SemanticOwnerKey, StringComparer.Ordinal)
                .ThenBy(anchor => anchor.EditKey, StringComparer.Ordinal)
                .ToList();
            if (semanticOwnerAnchors.Count == 0
                || oldSource is null
                || newSource is null) {
                return new SemanticOwnerResidualSearch([], []);
            }
            var oldCandidates = CreateSemanticOwnerResidualCandidates(
                targetId,
                pattern?.Id,
                filePath,
                ChangePatternOccurrenceSides.Old,
                oldSource,
                oldSearch?.Matches,
                semanticOwnerAnchors,
                scopes,
                CreateChangedLineSet(
                    scopes,
                    ChangePatternOccurrenceSides.Old));
            var newCandidates = CreateSemanticOwnerResidualCandidates(
                targetId,
                pattern?.Id,
                filePath,
                ChangePatternOccurrenceSides.New,
                newSource,
                newSearch?.Matches,
                semanticOwnerAnchors,
                scopes,
                CreateChangedLineSet(
                    scopes,
                    ChangePatternOccurrenceSides.New));
            return new SemanticOwnerResidualSearch(
                oldCandidates,
                newCandidates);
        }

        /// <summary>
        /// Creates fact-independent residual candidates inside uniquely aligned semantic owners.
        /// </summary>
        private static IReadOnlyList<MatchCandidate> CreateSemanticOwnerResidualCandidates(
            string targetId,
            string patternId,
            string filePath,
            string side,
            CodeShapeSource source,
            IReadOnlyList<SourceMatch> matches,
            IReadOnlyList<SemanticOwnerAnchor> semanticOwnerAnchors,
            IReadOnlyList<EditScope> scopes,
            SortedSet<int> changedLines)
        {
            var scopeByKey = (scopes ?? [])
                .Where(scope => !string.IsNullOrWhiteSpace(scope.EditKey))
                .ToDictionary(scope => scope.EditKey, StringComparer.Ordinal);
            var candidates = new List<MatchCandidate>();
            foreach (var match in (matches ?? [])
                .Where(match => match.EndOffset > match.StartOffset)
                .DistinctBy(match => (match.StartOffset, match.EndOffset))
                .OrderBy(match => match.StartOffset)
                .ThenBy(match => match.EndOffset)) {
                var occupiedStartLine = source.GetSourcePosition(match.StartOffset).Row;
                var occupiedEndLine = source.GetSourcePosition(match.EndOffset - 1).Row;
                if (changedLines.GetViewBetween(
                    occupiedStartLine,
                    occupiedEndLine).Count > 0) {
                    continue;
                }
                if (!TryCreateExactMatch(
                    source,
                    match,
                    out var subject,
                    out var start,
                    out var end)) {
                    continue;
                }
                var matchedAnchors = semanticOwnerAnchors
                    .Where(anchor =>
                        scopeByKey.TryGetValue(anchor.EditKey, out var scope)
                        && string.Equals(
                            scope.FindSemanticOwnerKey(side, subject.SyntaxRange),
                            anchor.SemanticOwnerKey,
                            StringComparison.Ordinal))
                    .ToList();
                var semanticOwnerKeys = matchedAnchors
                    .Select(anchor => anchor.SemanticOwnerKey)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (semanticOwnerKeys.Count != 1) continue;
                var scopeKeys = matchedAnchors
                    .Select(anchor => anchor.EditKey)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToList();
                var editKey = scopeKeys.Count == 1 ? scopeKeys[0] : null;
                var syntaxPathKeys = matchedAnchors
                    .Select(anchor => scopeByKey[anchor.EditKey]
                        .FindSyntaxPathKey(side, subject.SyntaxRange))
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Distinct(StringComparer.Ordinal)
                    .Take(2)
                    .ToList();
                var occurrence = CreateOccurrence(
                    targetId,
                    patternId,
                    ChangePatternRules.FindFormName,
                    ChangePattern.FormRoleSource,
                    side,
                    filePath,
                    subject,
                    start,
                    end,
                    editKey,
                    factId: null);
                var semanticOwnerKey = semanticOwnerKeys[0];
                candidates.Add(new MatchCandidate(
                    new PatternOccurrenceAnalysis(
                        occurrence,
                        subject,
                        semanticOwnerKey,
                        SyntaxPathKey: syntaxPathKeys.Count == 1
                            ? syntaxPathKeys[0]
                            : null),
                    editKey,
                    UnverifiedReason: null,
                    scopeKeys,
                    SemanticOwnerCorrelationKey(semanticOwnerKey)));
            }
            return candidates;
        }

        /// <summary>
        /// Creates one sorted changed-line index for residual exclusion.
        /// </summary>
        private static SortedSet<int> CreateChangedLineSet(
            IReadOnlyList<EditScope> scopes,
            string side) =>
            [.. (scopes ?? [])
                .SelectMany(scope => scope.ChangedLines(side))
                .Where(line => line > 0)];

        /// <summary>
        /// Creates the private assignment identity for one aligned residual owner.
        /// </summary>
        private static string SemanticOwnerCorrelationKey(string semanticOwnerKey) =>
            $"owner{IdentityComponentSeparator}{semanticOwnerKey}";

        /// <summary>
        /// Searches one form in one reconstructed source side and correlates exact matches.
        /// </summary>
        private static FormSearch SearchForm(
            ResolvedTarget target,
            string scopePath,
            string filePath,
            ChangePattern pattern,
            string formName,
            string formRole,
            string side,
            ChangePatternForm form,
            CodeShapeSource source,
            IReadOnlyList<EditScope> scopes)
        {
            var relevantScopes = (scopes ?? [])
                .Where(scope => scope.ChangedLines(side).Count > 0)
                .ToList();
            if (form is null
                || !PatternAppliesToPath(target, scopePath, pattern)) {
                return new FormSearch(formName, side, [], [], []);
            }
            var editKeys = relevantScopes
                .Select(scope => scope.EditKey)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            if (source is null) {
                if (editKeys.Count == 0) {
                    return new FormSearch(formName, side, [], [], []);
                }
                return new FormSearch(
                    formName,
                    side,
                    [],
                    [],
                    [new SearchFailure(ChangePatternInstanceReasons.SourceUnavailable, editKeys)]);
            }
            if (!TryFindMatches(source.Content, form, out var matches)) {
                return new FormSearch(
                    formName,
                    side,
                    [],
                    [],
                    [new SearchFailure(ChangePatternInstanceReasons.MatcherFailed, editKeys)]);
            }
            var candidates = new List<MatchCandidate>();
            foreach (var match in matches
                .Where(match => match.EndOffset > match.StartOffset)
                .DistinctBy(match => (match.StartOffset, match.EndOffset))
                .OrderBy(match => match.StartOffset)
                .ThenBy(match => match.EndOffset)) {
                var occupiedStartLine = source.GetSourcePosition(match.StartOffset).Row;
                var occupiedEndLine = source.GetSourcePosition(match.EndOffset - 1).Row;
                var lineScopes = relevantScopes
                    .Where(scope => scope.ChangedLines(side).Any(line =>
                        line >= occupiedStartLine && line <= occupiedEndLine))
                    .ToList();
                if (lineScopes.Count == 0) continue;
                if (!TryCreatePreparedOccurrence(
                    target?.Id,
                    pattern.Id,
                    formName,
                    formRole,
                    side,
                    filePath,
                    source,
                    match,
                    lineScopes,
                    out var candidate)) {
                    return new FormSearch(
                        formName,
                        side,
                        [],
                        [],
                        [new SearchFailure(ChangePatternInstanceReasons.MatcherFailed, editKeys)]);
                }
                candidates.Add(candidate);
            }
            return new FormSearch(formName, side, candidates, matches, []);
        }

        /// <summary>
        /// Finds literal or regex matches without modifying authored pattern text.
        /// </summary>
        private static bool TryFindMatches(
            string content,
            ChangePatternForm form,
            out IReadOnlyList<SourceMatch> matches)
        {
            matches = [];
            var pattern = form?.Pattern;
            if (ChangePatternForm.IsExact(form?.Kind)) {
                if (string.IsNullOrEmpty(pattern)) return false;
                var exact = new List<SourceMatch>();
                var start = 0;
                while (start <= content.Length - pattern.Length) {
                    var index = content.IndexOf(pattern, start, StringComparison.Ordinal);
                    if (index < 0) break;
                    exact.Add(new SourceMatch(index, index + pattern.Length));
                    start = index + pattern.Length;
                }
                matches = exact;
                return true;
            }
            if (!ChangePatternForm.IsRegex(form?.Kind)) return false;
            if (string.IsNullOrEmpty(pattern)) return false;
            Regex regex;
            try {
                regex = new Regex(
                    pattern,
                    RegexOptions.Compiled | RegexOptions.Multiline,
                    RegexMatchTimeout);
            }
            catch (ArgumentException) {
                return false;
            }
            try {
                matches = [.. regex.Matches(content)
                    .Cast<Match>()
                    .Where(match => match.Success)
                    .Select(match => new SourceMatch(match.Index, match.Index + match.Length))];
                return true;
            }
            catch (RegexMatchTimeoutException) {
                matches = [];
                return false;
            }
        }

        /// <summary>
        /// Builds an exact subject and assigns it only through intersecting atomic facts.
        /// </summary>
        private static bool TryCreatePreparedOccurrence(
            string targetId,
            string patternId,
            string formName,
            string formRole,
            string side,
            string filePath,
            CodeShapeSource source,
            SourceMatch match,
            IReadOnlyList<EditScope> lineScopes,
            out MatchCandidate candidate)
        {
            candidate = null;
            if (!TryCreateExactMatch(
                source,
                match,
                out var subject,
                out var start,
                out var end)) {
                return false;
            }
            var factMatches = lineScopes
                .Select(scope => SelectFact(scope, side, match.StartOffset, match.EndOffset, source))
                .Where(selection => selection is not null)
                .GroupBy(selection => selection.EditKey, StringComparer.Ordinal)
                .Select(group => group
                    .OrderByDescending(selection => selection.Strength)
                    .ThenBy(selection => selection.Width)
                    .ThenBy(selection => selection.Ordinal)
                    .ThenBy(selection => selection.FactId, StringComparer.Ordinal)
                    .First())
                .OrderByDescending(selection => selection.Strength)
                .ThenBy(selection => selection.Width)
                .ThenBy(selection => selection.EditKey, StringComparer.Ordinal)
                .ToList();
            var bestStrength = factMatches.FirstOrDefault()?.Strength;
            var bestWidth = bestStrength is null
                ? null
                : factMatches
                    .Where(selection => selection.Strength == bestStrength)
                    .Min(selection => (int?)selection.Width);
            var best = factMatches
                .Where(selection => selection.Strength == bestStrength
                    && selection.Width == bestWidth)
                .ToList();
            var assigned = best.Count == 1 ? best[0] : null;
            var reason = best.Count > 1
                ? ChangePatternInstanceReasons.AmbiguousAttribution
                : assigned is null
                    ? ChangePatternInstanceReasons.FactUnavailable
                    : null;
            var scopeKeys = lineScopes
                .Select(scope => scope.EditKey)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            var editKey = assigned?.EditKey
                ?? (scopeKeys.Count == 1 ? scopeKeys[0] : null);
            var selectedScope = lineScopes
                .SingleOrDefault(scope => string.Equals(
                    scope.EditKey,
                    editKey,
                    StringComparison.Ordinal));
            var occurrence = CreateOccurrence(
                targetId,
                patternId,
                formName,
                formRole,
                side,
                filePath,
                subject,
                start,
                end,
                editKey,
                assigned?.FactId);
            candidate = new MatchCandidate(
                new PatternOccurrenceAnalysis(
                    occurrence,
                    subject,
                    selectedScope?.FindSemanticOwnerKey(side, subject.SyntaxRange),
                    selectedScope?.FindSyntaxPathKey(side, subject.SyntaxRange)),
                editKey,
                reason,
                scopeKeys,
                editKey);
            return true;
        }

        /// <summary>
        /// Creates one exact syntax subject and its one-based coordinates.
        /// </summary>
        private static bool TryCreateExactMatch(
            CodeShapeSource source,
            SourceMatch match,
            out CodeShapeSubject subject,
            out SourceCoordinates start,
            out SourceCoordinates end)
        {
            subject = null;
            start = null;
            end = null;
            if (source is null || match is null) return false;
            start = GetCoordinates(source, match.StartOffset);
            end = GetCoordinates(source, match.EndOffset);
            return CodeShapeSubject.TryCreateExact(
                source,
                start.Line,
                start.Column,
                end.Line,
                end.Column,
                out subject);
        }

        /// <summary>
        /// Creates one stable physical pattern occurrence.
        /// </summary>
        private static ChangePatternOccurrence CreateOccurrence(
            string targetId,
            string patternId,
            string formName,
            string formRole,
            string side,
            string filePath,
            CodeShapeSubject subject,
            SourceCoordinates start,
            SourceCoordinates end,
            string editKey,
            string factId)
        {
            var occurrenceId = StableId(
                "pattern-occurrence-v1",
                targetId,
                patternId,
                formName,
                formRole,
                side,
                filePath,
                start.Line.ToString(CultureInfo.InvariantCulture),
                start.Column.ToString(CultureInfo.InvariantCulture),
                end.Line.ToString(CultureInfo.InvariantCulture),
                end.Column.ToString(CultureInfo.InvariantCulture),
                subject.Text);
            return new ChangePatternOccurrence(
                occurrenceId,
                patternId,
                formName,
                formRole,
                side,
                filePath,
                start.Line,
                start.Column,
                end.Line,
                end.Column,
                editKey,
                factId);
        }

        /// <summary>
        /// Selects the strongest narrowest intersecting fact within one edit.
        /// </summary>
        private static FactSelection SelectFact(
            EditScope scope,
            string side,
            int matchStart,
            int matchEnd,
            CodeShapeSource source)
        {
            var extracted = scope.Facts?.Extracted?.Facts ?? [];
            var persisted = scope.Facts?.Persisted ?? [];
            var candidates = new List<FactSelection>();
            for (var index = 0; index < persisted.Count; index++) {
                var durable = persisted[index];
                if (string.IsNullOrWhiteSpace(durable?.FactId)
                    || !ChangeFactAuthority.IsDecisionEligible(durable)) {
                    continue;
                }
                var atomic = index < extracted.Count ? extracted[index] : null;
                var span = string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal)
                    ? atomic?.Before
                    : atomic?.After;
                int startOffset;
                int endOffset;
                if (span is not null) {
                    startOffset = span.StartOffset;
                    endOffset = span.EndOffset;
                }
                else {
                    var range = string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal)
                        ? durable.BeforeRange
                        : durable.AfterRange;
                    if (!TryGetOffsets(source, range, out startOffset, out endOffset)) continue;
                }
                if (!RangesIntersect(matchStart, matchEnd, startOffset, endOffset)) continue;
                candidates.Add(new FactSelection(
                    scope.EditKey,
                    durable.FactId,
                    ExtractionStrength(atomic?.ExtractionMethod, durable.ExtractionMethod),
                    Math.Max(0, endOffset - startOffset),
                    durable.Ordinal));
            }
            return candidates
                .OrderByDescending(candidate => candidate.Strength)
                .ThenBy(candidate => candidate.Width)
                .ThenBy(candidate => candidate.Ordinal)
                .ThenBy(candidate => candidate.FactId, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        /// <summary>
        /// Resolves a persisted exact fact range to source offsets.
        /// </summary>
        private static bool TryGetOffsets(
            CodeShapeSource source,
            ChangeFactRange range,
            out int startOffset,
            out int endOffset)
        {
            startOffset = 0;
            endOffset = 0;
            if (source is null || range is null
                || !source.TryGetLineOffsets(range.StartLine, out var startLineOffset, out var startLineEnd)
                || !source.TryGetLineOffsets(range.EndLine, out var endLineOffset, out var endLineEnd)) {
                return false;
            }
            var startColumn = range.StartColumn - 1;
            var endColumn = range.EndColumn - 1;
            if (startColumn < 0
                || endColumn < 0
                || startColumn > startLineEnd - startLineOffset
                || endColumn > endLineEnd - endLineOffset) {
                return false;
            }
            startOffset = startLineOffset + startColumn;
            endOffset = endLineOffset + endColumn;
            return endOffset > startOffset;
        }

        /// <summary>
        /// Assigns deterministic authority strength to one fact extraction method.
        /// </summary>
        private static int ExtractionStrength(
            CodeChangeExtractionMethod? extracted,
            string persisted) =>
            extracted switch {
                CodeChangeExtractionMethod.Syntactic => 3,
                CodeChangeExtractionMethod.Lexical => 2,
                _ when string.Equals(persisted, "syntactic", StringComparison.Ordinal) => 3,
                _ when string.Equals(persisted, "lexical", StringComparison.Ordinal) => 2,
                _ => 0
            };

        /// <summary>
        /// Returns whether two half-open source ranges overlap.
        /// </summary>
        private static bool RangesIntersect(
            int firstStart,
            int firstEnd,
            int secondStart,
            int secondEnd) =>
            firstStart < secondEnd && secondStart < firstEnd;

        /// <summary>
        /// Converts one UTF-16 source offset to one-based UTF-16 coordinates.
        /// </summary>
        private static SourceCoordinates GetCoordinates(
            CodeShapeSource source,
            int offset)
        {
            var point = source.GetSourcePosition(offset);
            var lineStart = source.GetCharacterOffset(point.Row, 1);
            return new SourceCoordinates(
                point.Row,
                Math.Max(1, offset - lineStart + 1));
        }

        /// <summary>
        /// Creates edit scopes from classified regions and supplied atomic facts.
        /// </summary>
        private static IReadOnlyList<EditScope> CreateEditScopes(
            ClassifiedFileChange fileChange,
            IReadOnlyDictionary<string, ExtractedEditFacts> editFacts)
        {
            var scopes = new List<EditScope>();
            var beforeSyntax = CodeSyntaxIdentities.CreateIndex(
                fileChange?.BeforeSource?.Syntax);
            var afterSyntax = CodeSyntaxIdentities.CreateIndex(
                fileChange?.AfterSource?.Syntax);
            var syntaxAlignment = CodeSyntaxIdentities.Align(
                beforeSyntax,
                afterSyntax);
            foreach (var item in fileChange?.Regions ?? []) {
                var editKey = item?.Entry?.EditKey;
                if (item?.Region is null || string.IsNullOrWhiteSpace(editKey)) continue;
                ExtractedEditFacts facts = null;
                editFacts?.TryGetValue(editKey, out facts);
                var oldLines = item.Region.RemovedLineNumbers is { Count: > 0 }
                    ? item.Region.RemovedLineNumbers
                    : item.Entry.RemovedLineNumbers;
                var newLines = item.Region.AddedLineNumbers is { Count: > 0 }
                    ? item.Region.AddedLineNumbers
                    : item.Entry.AddedLineNumbers;
                scopes.Add(new EditScope(
                    editKey,
                    [.. (oldLines ?? []).Where(line => line > 0).Distinct().Order()],
                    [.. (newLines ?? []).Where(line => line > 0).Distinct().Order()],
                    facts,
                    syntaxAlignment));
            }
            return [.. scopes.OrderBy(scope => scope.EditKey, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Returns whether the pattern's globs include the supplied file under target and workspace anchors.
        /// </summary>
        private static bool PatternAppliesToPath(
            ResolvedTarget target,
            string filePath,
            ChangePattern pattern)
        {
            var globs = pattern?.Globs?
                .Where(glob => !string.IsNullOrWhiteSpace(glob))
                .ToArray();
            if (globs is not { Length: > 0 }) return true;
            if (target is null || string.IsNullOrWhiteSpace(filePath)) return false;
            var normalizedPath = PathUtils.Normalize(filePath);
            return GetPatternGlobRelativePaths(target, normalizedPath)
                .Any(relativePath => globs.Any(glob =>
                    PathUtils.MatchesGlobPattern(relativePath, glob)));
        }

        /// <summary>
        /// Enumerates the existing target-root and workspace-root glob anchors.
        /// </summary>
        private static IEnumerable<string> GetPatternGlobRelativePaths(
            ResolvedTarget target,
            string normalizedPath)
        {
            if (string.IsNullOrWhiteSpace(normalizedPath)
                || string.IsNullOrWhiteSpace(target?.WorkspaceDirectory)
                || !PathUtils.TryGetRelativePathUnderDirectory(
                    normalizedPath,
                    target.WorkspaceDirectory,
                    out var targetRelativePath)) {
                yield break;
            }
            yield return targetRelativePath;
            var workspaceRoot = target.WorkspaceRoot;
            if (PathUtils.TryGetRelativePathUnderDirectory(
                normalizedPath,
                workspaceRoot,
                out var workspaceRelativePath)) {
                yield return workspaceRelativePath;
            }
        }

        /// <summary>
        /// Resolves the in-memory file path used only for glob scoping.
        /// </summary>
        private static string ResolveScopePath(
            ResolvedTarget target,
            ClassifiedFileChange fileChange)
        {
            var path = fileChange?.WorkspacePath?.TrimToNull() ?? fileChange?.PatchPath?.TrimToNull();
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Path.IsPathRooted(path)) return PathUtils.Normalize(path);
            return string.IsNullOrWhiteSpace(target?.WorkspaceDirectory)
                ? PathUtils.Normalize(path)
                : PathUtils.Normalize(Path.Combine(target.WorkspaceDirectory, path));
        }

        /// <summary>
        /// Returns the canonical Unix-style patch path stored on durable records.
        /// </summary>
        private static string CanonicalFilePath(ClassifiedFileChange fileChange)
        {
            var path = fileChange?.PatchPath?.TrimToNull() ?? fileChange?.WorkspacePath?.TrimToNull() ?? string.Empty;
            return PathUtils.NormalizePathToUnixStyle(path);
        }

        /// <summary>
        /// Creates a compact stable content-derived identifier.
        /// </summary>
        private static string StableId(params string[] parts) =>
            HashUtils.GetSha256Hex(string.Join(
                IdentityComponentSeparator,
                (parts ?? []).Select(part => part ?? string.Empty)))[..24];

        /// <summary>
        /// Orders canonical source sides.
        /// </summary>
        private static int SideOrder(string side) =>
            string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal) ? 0 : 1;

        /// <summary>
        /// Returns the first occurrence side for stable instance ordering.
        /// </summary>
        private static int FirstOccurrenceSide(ChangePatternInstance instance) =>
            instance.Occurrences.Count == 0 ? 2 : SideOrder(instance.Occurrences[0].Side);

        /// <summary>
        /// Returns the first occurrence line for stable instance ordering.
        /// </summary>
        private static int FirstOccurrenceLine(ChangePatternInstance instance) =>
            instance.Occurrences.Count == 0 ? int.MaxValue : instance.Occurrences[0].StartLine;

        /// <summary>
        /// Returns the first occurrence column for stable instance ordering.
        /// </summary>
        private static int FirstOccurrenceColumn(ChangePatternInstance instance) =>
            instance.Occurrences.Count == 0 ? int.MaxValue : instance.Occurrences[0].StartColumn;

        /// <summary>
        /// Internal instance retaining prepared subjects.
        /// </summary>
        private sealed record PatternInstanceAnalysis(
            ChangePatternInstance Instance,
            IReadOnlyList<PatternOccurrenceAnalysis> Occurrences);

        /// <summary>
        /// Global one-to-one candidate assignments and unresolved ambiguities.
        /// </summary>
        private sealed record CandidateAssignments(
            IReadOnlyDictionary<string, MatchCandidate> Matches,
            IReadOnlySet<string> AmbiguousSourceIds);

        /// <summary>
        /// Relationship established by optional semantic and structural identities.
        /// </summary>
        private enum CandidateAlignmentRelation
        {
            /// <summary>
            /// At least one aligned identity agrees and none conflict.
            /// </summary>
            Same,
            /// <summary>
            /// At least one available aligned identity explicitly conflicts.
            /// </summary>
            Different,
            /// <summary>
            /// No aligned identity is available on both candidates.
            /// </summary>
            Unknown
        }

        /// <summary>
        /// Assignment stages with distinct evidence and alignment rules.
        /// </summary>
        private enum CandidateAssignmentPhase
        {
            /// <summary>
            /// Correlates old forms that still exist in the resulting source.
            /// </summary>
            SourceRemains,
            /// <summary>
            /// Correlates source forms with directly produced target forms.
            /// </summary>
            ExpectedResult,
        }

        /// <summary>
        /// Classified edit with its authoritative changed lines and facts.
        /// </summary>
        /// <param name="EditKey">Stable edit-region identity.</param>
        /// <param name="OldLines">Changed lines in the source version.</param>
        /// <param name="NewLines">Changed lines in the resulting version.</param>
        /// <param name="Facts">Atomic changed-text facts for the edit.</param>
        /// <param name="Syntax">Cross-version semantic and structural alignment.</param>
        private sealed record EditScope(
            string EditKey,
            IReadOnlyList<int> OldLines,
            IReadOnlyList<int> NewLines,
            ExtractedEditFacts Facts,
            CodeSyntaxAlignment Syntax)
        {
            /// <summary>
            /// Returns changed lines for one source side.
            /// </summary>
            internal IReadOnlyList<int> ChangedLines(string side) =>
                string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal)
                    ? OldLines
                    : NewLines;

            /// <summary>
            /// Returns the aligned owner containing one source range.
            /// </summary>
            internal string FindSemanticOwnerKey(
                string side,
                CodeSourceSpan? range) =>
                string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal)
                    ? Syntax?.SemanticOwners?.FindBeforeKey(range)
                    : Syntax?.SemanticOwners?.FindAfterKey(range);

            /// <summary>
            /// Returns the aligned structural path containing one source range.
            /// </summary>
            internal string FindSyntaxPathKey(
                string side,
                CodeSourceSpan? range) =>
                string.Equals(side, ChangePatternOccurrenceSides.Old, StringComparison.Ordinal)
                    ? Syntax?.SyntaxPaths?.FindBeforeKey(range)
                    : Syntax?.SyntaxPaths?.FindAfterKey(range);
        }

        /// <summary>
        /// Exact source match offsets.
        /// </summary>
        /// <param name="StartOffset">Inclusive UTF-16 source offset.</param>
        /// <param name="EndOffset">Exclusive UTF-16 source offset.</param>
        private sealed record SourceMatch(int StartOffset, int EndOffset);

        /// <summary>
        /// One-based UTF-16 source coordinates.
        /// </summary>
        /// <param name="Line">One-based source line.</param>
        /// <param name="Column">One-based UTF-16 source column.</param>
        private sealed record SourceCoordinates(int Line, int Column);

        /// <summary>
        /// Selected atomic fact with its deterministic authority rank.
        /// </summary>
        private sealed record FactSelection(
            string EditKey,
            string FactId,
            int Strength,
            int Width,
            int Ordinal);

        /// <summary>
        /// Exact prepared match with optional unique edit attribution.
        /// </summary>
        /// <param name="Analysis">Analyzed occurrence and syntax subject.</param>
        /// <param name="EditKey">Unique edit attribution when available.</param>
        /// <param name="UnverifiedReason">Reason authoritative attribution failed.</param>
        /// <param name="ScopeKeys">All intersecting edit-region identities.</param>
        /// <param name="CorrelationKey">Private phase-specific assignment scope.</param>
        private sealed record MatchCandidate(
            PatternOccurrenceAnalysis Analysis,
            string EditKey,
            string UnverifiedReason,
            IReadOnlyList<string> ScopeKeys,
            string CorrelationKey)
        {
            /// <summary>
            /// Whether the candidate has unique edit attribution.
            /// </summary>
            internal bool HasEditScope => !string.IsNullOrWhiteSpace(EditKey);

            /// <summary>
            /// Aligned semantic-owner identity.
            /// </summary>
            internal string SemanticOwnerKey => Analysis.SemanticOwnerKey;

            /// <summary>
            /// Nearest uniquely aligned structural syntax path.
            /// </summary>
            internal string SyntaxPathKey => Analysis.SyntaxPathKey;

            /// <summary>
            /// Whether an authoritative changed-text fact supports the candidate.
            /// </summary>
            internal bool IsFactBacked =>
                HasEditScope
                && !string.IsNullOrWhiteSpace(Analysis.Occurrence.SelectedFactId)
                && string.IsNullOrWhiteSpace(UnverifiedReason);
        }

        /// <summary>
        /// Search output for one pattern form and source side.
        /// </summary>
        /// <param name="FormName">Authored form name.</param>
        /// <param name="Side">Source version searched.</param>
        /// <param name="Candidates">Changed-line candidates eligible for ordinary evidence.</param>
        /// <param name="Matches">All exact physical matcher results.</param>
        /// <param name="Failures">Search failures anchored to affected edits.</param>
        private sealed record FormSearch(
            string FormName,
            string Side,
            IReadOnlyList<MatchCandidate> Candidates,
            IReadOnlyList<SourceMatch> Matches,
            IReadOnlyList<SearchFailure> Failures);

        /// <summary>
        /// Pattern-relevant edit owner used to bound residual discovery.
        /// </summary>
        /// <param name="EditKey">Anchoring edit-region identity.</param>
        /// <param name="SemanticOwnerKey">Aligned semantic-owner identity.</param>
        private sealed record SemanticOwnerAnchor(
            string EditKey,
            string SemanticOwnerKey);

        /// <summary>
        /// Fact-independent residual candidates from both source versions.
        /// </summary>
        /// <param name="Old">Residual candidates in the source version.</param>
        /// <param name="New">Residual candidates in the resulting version.</param>
        private sealed record SemanticOwnerResidualSearch(
            IReadOnlyList<MatchCandidate> Old,
            IReadOnlyList<MatchCandidate> New);

        /// <summary>
        /// Conservative search failure anchored to concrete edit scopes.
        /// </summary>
        private sealed record SearchFailure(
            string Reason,
            IReadOnlyList<string> EditKeys);
    }

    /// <summary>
    /// Compose-owned built-in evidence descriptors.
    /// </summary>
    internal static class BuiltInChangeEvidence
    {
        /// <summary>
        /// Reserved prefix for Compose-owned pattern evidence ids.
        /// </summary>
        internal const string ReservedPatternIdPrefix = "compose:";
        /// <summary>
        /// Built-in pattern id for whitespace-only changes.
        /// </summary>
        internal const string WhitespaceOnlyPatternId = ReservedPatternIdPrefix + "whitespace-only-change";

        /// <summary>
        /// All Compose-owned built-in detector descriptors.
        /// </summary>
        internal static IReadOnlyList<ChangePattern> Patterns { get; } = [
            new ChangePattern {
                Id = WhitespaceOnlyPatternId,
                PatternRole = BuiltInRole,
                Title = "whitespace-only changes",
                Description = "Source code edits that change only whitespace without affecting semantics.",
                Find = new ChangePatternForm {
                    Kind = ChangePatternForm.Exact,
                    Pattern = "value  =  Compute( );"
                },
                Ensure = new ChangePatternForm {
                    Kind = ChangePatternForm.Exact,
                    Pattern = "value = Compute();"
                }
            }
        ];

        /// <summary>
        /// Neutral evidence role for Compose-owned built-in pattern evidence.
        /// </summary>
        internal const string BuiltInRole = ChangePattern.RoleBuiltInPattern;
        /// <summary>
        /// Deterministic resolution status for built-in pattern evidence.
        /// </summary>
        internal const string ResolvedStatus = ChangePatternInstanceStatuses.Resolved;
        /// <summary>
        /// Evidence correlation method for built-in classifiers.
        /// </summary>
        internal const string Method = "builtin-classifier";
        /// <summary>
        /// Returns whether a pattern id is a Compose-owned built-in pattern.
        /// </summary>
        internal static bool IsBuiltInPattern(string patternId) =>
            string.Equals(patternId, WhitespaceOnlyPatternId, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns whether a pattern id is reserved for Compose-owned built-in evidence.
        /// </summary>
        internal static bool IsReservedPatternId(string patternId) =>
            !string.IsNullOrWhiteSpace(patternId)
            && patternId.Trim().StartsWith(ReservedPatternIdPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves the built-in pattern id for one edit kind.
        /// </summary>
        internal static string PatternIdForKind(EditKind kind) => kind switch {
            EditKind.WhitespaceOnly => WhitespaceOnlyPatternId,
            _ => null
        };
    }
}
