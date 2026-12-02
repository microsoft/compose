////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_classification.cs
//
//  Abstract:
//      Code-shape extraction and source-location resolution.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Compose.Utils;

namespace Compose.CodeAnalysis
{
    /// <summary>
    /// Stable names used by code-shape providers.
    /// </summary>
    internal static class CodeShapeNames
    {
        /// <summary>
        /// Parser-specific syntax shape without concrete leaf text.
        /// </summary>
        internal const string Syntactic = "syntactic";

        /// <summary>
        /// Parser-specific syntax shape with concrete leaf text.
        /// </summary>
        internal const string Concrete = "concrete";

    }

    /// <summary>
    /// One named comparable code shape.
    /// </summary>
    /// <param name="Name">Stable shape name used to select comparable keys.</param>
    /// <param name="Key">Stable comparable key.</param>
    /// <param name="Representation">Human-readable canonical code shape.</param>
    internal sealed record CodeShape(
        string Name,
        string Key,
        string Representation);

    /// <summary>
    /// Named shapes contributed for one code subject.
    /// </summary>
    /// <param name="Language">Language selected for the subject.</param>
    /// <param name="Shapes">Available comparable shapes.</param>
    internal sealed record CodeShapeSet(
        string Language,
        IReadOnlyList<CodeShape> Shapes)
    {
        /// <summary>
        /// Returns one named shape when available.
        /// </summary>
        /// <param name="name">Shape name.</param>
        /// <returns>Matching shape or null.</returns>
        internal CodeShape Find(string name) =>
            Shapes.FirstOrDefault(shape =>
                string.Equals(
                    shape.Name,
                    name,
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// Inclusive line range over one shared code-shape source.
    /// </summary>
    internal sealed class CodeShapeSubject
    {
        /// <summary>
        /// Lazily extracted subject text shared by shape providers and persistence.
        /// </summary>
        private readonly Lazy<string> text;

        /// <summary>
        /// Optional exact source offsets for a location-scoped subject.
        /// </summary>
        private readonly (int Start, int End)? exactOffsets;

        /// <summary>
        /// Optional explicit syntax-node selection for a non-contiguous changed-token subject.
        /// </summary>
        private readonly IReadOnlyList<CodeSyntaxNode> selectedNodes;

        /// <summary>
        /// Initializes one code-shape subject.
        /// </summary>
        internal CodeShapeSubject(
            CodeShapeSource source,
            int startLine,
            int endLine)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (startLine <= 0 || endLine < startLine) {
                throw new ArgumentOutOfRangeException(
                    nameof(startLine),
                    "Code-shape subject lines must define a positive inclusive range.");
            }
            Source = source;
            StartLine = startLine;
            EndLine = endLine;
            text = new Lazy<string>(() =>
                Source.GetText(StartLine, EndLine));
        }

        /// <summary>
        /// Initializes one subject from explicit syntax nodes touched by a change.
        /// </summary>
        internal CodeShapeSubject(
            CodeShapeSource source,
            IReadOnlyList<CodeSyntaxNode> nodes)
        {
            ArgumentNullException.ThrowIfNull(source);
            var ordered = (nodes ?? [])
                .Where(node => node is not null)
                .DistinctBy(node => (
                    node.Start.Row,
                    node.Start.Column,
                    node.End.Row,
                    node.End.Column,
                    node.Type))
                .OrderBy(node => node.Start)
                .ThenBy(node => node.End)
                .ToList();
            if (ordered.Count == 0) {
                throw new ArgumentException(
                    "A selected-node code-shape subject requires at least one syntax node.",
                    nameof(nodes));
            }
            Source = source;
            selectedNodes = ordered;
            StartLine = ordered[0].Start.Row;
            EndLine = ordered.Max(CodeSyntaxRanges.InclusiveEndRow);
            var startOffset = source.GetCharacterOffset(ordered[0].Start);
            var endOffset = ordered.Max(node => source.GetCharacterOffset(node.End));
            exactOffsets = (startOffset, Math.Max(startOffset, endOffset));
            SyntaxRange = new CodeSourceSpan(
                ordered[0].Start,
                ordered.MaxBy(node => node.End).End);
            text = new Lazy<string>(() =>
                string.Join(
                    "\n",
                    selectedNodes.Select(node => node.Text ?? string.Empty)));
        }

        /// <summary>
        /// Initializes one exact location-scoped code-shape subject.
        /// </summary>
        private CodeShapeSubject(
            CodeShapeSource source,
            int startLine,
            int endLine,
            int startOffset,
            int endOffset,
            CodeSourceSpan syntaxRange)
        {
            Source = source;
            StartLine = startLine;
            EndLine = endLine;
            exactOffsets = (startOffset, endOffset);
            SyntaxRange = syntaxRange;
            text = new Lazy<string>(() =>
                Source.Content[startOffset..endOffset]);
        }

        /// <summary>
        /// Shared parsed source.
        /// </summary>
        internal CodeShapeSource Source { get; }

        /// <summary>
        /// Inclusive one-based start line.
        /// </summary>
        internal int StartLine { get; }

        /// <summary>
        /// Inclusive one-based end line.
        /// </summary>
        internal int EndLine { get; }

        /// <summary>
        /// Exact source span represented by this subject, when column coordinates are available.
        /// </summary>
        internal CodeSourceSpan? SyntaxRange { get; }

        /// <summary>
        /// Explicit syntax nodes selected for a changed-token subject.
        /// </summary>
        internal IReadOnlyList<CodeSyntaxNode> SelectedNodes => selectedNodes;

        /// <summary>
        /// Whether this subject addresses exact source offsets rather than complete lines.
        /// </summary>
        internal bool HasExactOffsets => exactOffsets is not null;

        /// <summary>
        /// Zero-based inclusive subject start offset.
        /// </summary>
        internal int StartOffset => exactOffsets?.Start
            ?? Source.GetCharacterOffset(StartLine, 1);

        /// <summary>
        /// Zero-based exclusive subject end offset.
        /// </summary>
        internal int EndOffset
        {
            get {
                if (exactOffsets is { } offsets) {
                    return offsets.End;
                }
                return Source.TryGetLineOffsets(
                    Math.Min(EndLine, Source.LineCount),
                    out _,
                    out var end)
                        ? end
                        : Source.Content.Length;
            }
        }

        /// <summary>
        /// Subject text cached across shape providers and persistence.
        /// </summary>
        internal string Text => text.Value;

        /// <summary>
        /// Whether the subject contains non-whitespace text.
        /// </summary>
        internal bool HasNonWhitespaceText =>
            selectedNodes is { Count: > 0 }
                ? selectedNodes.Any(node =>
                    (node.Text ?? string.Empty)
                        .AsSpan()
                        .ContainsAnyExcept(" \t\r\n"))
                : exactOffsets is { } offsets
                ? Source.Content.AsSpan(
                        offsets.Start,
                        offsets.End - offsets.Start)
                    .ContainsAnyExcept(" \t\r\n")
                : Source.HasNonWhitespaceText(
                    StartLine,
                    EndLine);

        /// <summary>
        /// Resolves a one-based UTF-16 diagnostic range against this complete parsed source.
        /// </summary>
        internal static bool TryCreateExact(
            CodeShapeSource source,
            int? startLine,
            int? startColumn,
            int? endLine,
            int? endColumn,
            out CodeShapeSubject subject)
        {
            subject = null;
            if (source is null
                || startLine is not int firstLine
                || !source.TryGetLineOffsets(firstLine, out var firstStart, out var firstEnd)) {
                return false;
            }
            var lastLine = endLine ?? firstLine;
            if (lastLine < firstLine
                || !source.TryGetLineOffsets(lastLine, out var lastStart, out var lastEnd)) {
                return false;
            }
            if (!TryResolveColumn(
                    firstStart,
                    firstEnd,
                    startColumn,
                    defaultToEnd: false,
                    out var startOffset)
                || !TryResolveColumn(
                    lastStart,
                    lastEnd,
                    endColumn,
                    defaultToEnd: true,
                    out var endOffset)) {
                return false;
            }
            if (startColumn is not null
                && endColumn is null
                && firstLine == lastLine) {
                endOffset = Math.Min(firstEnd, startOffset + 1);
            }
            if (endOffset == startOffset
                && firstLine == lastLine
                && startOffset < firstEnd) {
                endOffset++;
            }
            if (endOffset <= startOffset) {
                return false;
            }
            subject = new CodeShapeSubject(
                source,
                firstLine,
                lastLine,
                startOffset,
                endOffset,
                new CodeSourceSpan(
                    source.GetSourcePosition(firstLine, startOffset),
                    source.GetSourcePosition(lastLine, endOffset)));
            return true;
        }

        /// <summary>
        /// Resolves an optional one-based UTF-16 column inside one source line.
        /// </summary>
        private static bool TryResolveColumn(
            int lineStart,
            int lineEnd,
            int? column,
            bool defaultToEnd,
            out int offset)
        {
            if (column is null) {
                offset = defaultToEnd ? lineEnd : lineStart;
                return true;
            }
            var lineLength = lineEnd - lineStart;
            if (column <= 0 || column > lineLength + 1) {
                offset = 0;
                return false;
            }
            offset = lineStart + column.Value - 1;
            return true;
        }
    }

    /// <summary>
    /// Syntax-leaf category used by source-range consumers.
    /// </summary>
    internal enum CodeSyntaxLeafKind
    {
        /// <summary>
        /// Identifier leaf.
        /// </summary>
        Identifier,

        /// <summary>
        /// Literal leaf, including strings and characters.
        /// </summary>
        Literal,

        /// <summary>
        /// Comment leaf.
        /// </summary>
        Comment,

        /// <summary>
        /// Other parser leaf.
        /// </summary>
        Other
    }

    /// <summary>
    /// One syntax leaf projected to source offsets.
    /// </summary>
    /// <param name="Text">Raw leaf text.</param>
    /// <param name="StartOffset">Zero-based start offset.</param>
    /// <param name="EndOffset">Zero-based exclusive end offset.</param>
    /// <param name="Kind">Normalized leaf category.</param>
    /// <param name="Node">Source syntax leaf.</param>
    /// <param name="LanguageId">Parser language identifier.</param>
    internal sealed record CodeSyntaxLeaf(
        string Text,
        int StartOffset,
        int EndOffset,
        CodeSyntaxLeafKind Kind,
        CodeSyntaxNode Node,
        string LanguageId);

    /// <summary>
    /// Projects parsed syntax leaves to stable source ranges.
    /// </summary>
    internal static class CodeSyntaxLeaves
    {
        /// <summary>
        /// Creates ordered leaves for one parsed source.
        /// </summary>
        /// <param name="source">Parsed source to project.</param>
        /// <returns>Ordered non-empty syntax leaves.</returns>
        internal static IReadOnlyList<CodeSyntaxLeaf> Create(
            CodeShapeSource source)
        {
            ArgumentNullException.ThrowIfNull(source);
            var leaves = new List<CodeSyntaxLeaf>();
            Collect(source.Syntax.Root, source, leaves);
            return [.. leaves
                .OrderBy(leaf => leaf.StartOffset)
                .ThenBy(leaf => leaf.EndOffset)];
        }

        /// <summary>
        /// Collects leaf nodes recursively.
        /// </summary>
        private static void Collect(
            CodeSyntaxNode node,
            CodeShapeSource source,
            List<CodeSyntaxLeaf> leaves)
        {
            if (node.Parent is { } parent
                && parent.Type
                    .Contains("string_literal", StringComparison.OrdinalIgnoreCase)
                && node.Text is "\"" or "'" or "`") {
                return;
            }
            if (node.Children.Count > 0 && !IsAtomicLiteralNode(node)) {
                foreach (var child in node.Children) {
                    Collect(child, source, leaves);
                }
                return;
            }
            var text = node.Text;
            if (string.IsNullOrEmpty(text)) {
                return;
            }
            var start = source.GetCharacterOffset(node.Start);
            var end = source.GetCharacterOffset(node.End);
            if (end <= start) {
                end = Math.Min(
                    source.Content.Length,
                    start + text.Length);
            }
            leaves.Add(new CodeSyntaxLeaf(
                text,
                start,
                end,
                GetKind(node),
                node,
                source.Syntax.Language.Identifier));
        }

        /// <summary>
        /// Returns whether a parser node represents one complete literal value.
        /// </summary>
        internal static bool IsAtomicLiteralNode(CodeSyntaxNode node)
        {
            var token = node.Type?.ToLowerInvariant() ?? string.Empty;
            return token.Contains("attvalue", StringComparison.Ordinal)
                || token.Contains("template_string", StringComparison.Ordinal)
                || (token.Contains("quote", StringComparison.Ordinal)
                    && token.Contains("scalar", StringComparison.Ordinal));
        }

        /// <summary>
        /// Maps one syntax leaf to a source-range category.
        /// </summary>
        private static CodeSyntaxLeafKind GetKind(CodeSyntaxNode node)
        {
            var token = node.Type?.ToLowerInvariant() ?? string.Empty;
            if (token.Contains("attvalue", StringComparison.Ordinal)
                || (token.Contains("quote", StringComparison.Ordinal)
                    && token.Contains("scalar", StringComparison.Ordinal))) {
                return CodeSyntaxLeafKind.Literal;
            }
            if (node.IsIdentifier) {
                return CodeSyntaxLeafKind.Identifier;
            }
            if (node.Category is CodeSyntaxCategory.Comment) {
                return CodeSyntaxLeafKind.Comment;
            }
            return token.Contains("string", StringComparison.Ordinal)
                || token.Contains("quote", StringComparison.Ordinal)
                || token is "char" or "character"
                    ? CodeSyntaxLeafKind.Literal
                    : CodeSyntaxLeafKind.Other;
        }
    }

    /// <summary>
    /// Contributes named shapes for one normalized code subject.
    /// </summary>
    internal interface ICodeShapeProvider
    {
        /// <summary>
        /// Creates available shapes for one subject.
        /// </summary>
        /// <param name="subject">Parsed code subject.</param>
        /// <returns>Named shapes contributed by this provider.</returns>
        IReadOnlyList<CodeShape> Create(
            CodeShapeSubject subject);
    }

    /// <summary>
    /// Collects generic shapes without selecting correlation or grouping policy.
    /// </summary>
    internal static class CodeShapeExtraction
    {
        /// <summary>
        /// Hash marker indicating that exact source offsets follow.
        /// </summary>
        private const string ExactOffsetsHashMarker = "exact";
        /// <summary>
        /// Hash marker indicating that selected syntax nodes follow.
        /// </summary>
        private const string SelectedNodesHashMarker = "selected";
        /// <summary>
        /// Domain marker that distinguishes code-shape subject hashes.
        /// </summary>
        private const string SubjectHashDomain = "code-shape-subject";

        /// <summary>
        /// Creates the current syntax-shape set.
        /// </summary>
        /// <param name="subject">Parsed code subject.</param>
        /// <returns>Available syntax shapes.</returns>
        internal static CodeShapeSet CreateSet(
            CodeShapeSubject subject) =>
            Create(
                subject,
                [CodeSyntaxShapeProvider.Instance]);

        /// <summary>
        /// Creates syntax shapes for one isolated snippet.
        /// </summary>
        /// <param name="input">Snippet to classify.</param>
        /// <param name="defaultLanguage">Optional default language.</param>
        /// <returns>Classification result containing every available shape.</returns>
        internal static CodeClassificationResult CreateResult(
            CodeClassificationInput input,
            CodeParserLanguage defaultLanguage = null)
        {
            var id = input?.Id.TrimToNull() ?? "input";
            if (input?.Text.TrimToNull() is null) {
                return new CodeClassificationResult {
                    Id = id,
                    Diagnostics = [new CodeClassificationDiagnostic(
                        id,
                        "empty-snippet",
                        "Snippet text is empty.")]
                };
            }
            var syntax = CodeParsing.ParseSnippet(
                input.FilePath,
                input.Text,
                input.Language ?? defaultLanguage);
            var source = new CodeShapeSource(
                syntax,
                input.Text);
            var shapes = CreateSet(
                new CodeShapeSubject(
                    source,
                    1,
                    source.LineCount));
            return new CodeClassificationResult {
                Id = id,
                Shapes = shapes
            };
        }

        /// <summary>
        /// Creates one named shape with a language-scoped key.
        /// </summary>
        /// <param name="name">Shape name.</param>
        /// <param name="language">Parser language.</param>
        /// <param name="representation">Canonical representation.</param>
        /// <returns>Named shape with a deterministic key.</returns>
        internal static CodeShape CreateShape(
            string name,
            string language,
            string representation) =>
            new(
                name,
                HashUtils.GetSha256Hex(string.Join(
                    '\u001f',
                    language.TrimToNull() ?? "Text",
                    name,
                    representation.TrimToNull() ?? "UNKNOWN"))[..12],
                representation);

        /// <summary>
        /// Creates a context-safe subject identity scoped by source, range, and parser language.
        /// </summary>
        /// <param name="subject">Subject whose parse context is addressed.</param>
        /// <returns>Context-safe subject hash.</returns>
        internal static string SubjectHash(
            CodeShapeSubject subject)
        {
            ArgumentNullException.ThrowIfNull(subject);
            var parts = new List<string> {
                SubjectHashDomain,
                subject.Source.Syntax.Language.Identifier,
                Path.GetExtension(
                        subject.Source.Syntax.Path ?? string.Empty)
                    .ToLowerInvariant(),
                subject.Source.SourceDigest,
                subject.StartLine.ToString(CultureInfo.InvariantCulture),
                subject.EndLine.ToString(CultureInfo.InvariantCulture)
            };
            if (subject.HasExactOffsets) {
                parts.Add(ExactOffsetsHashMarker);
                parts.Add(subject.StartOffset.ToString(CultureInfo.InvariantCulture));
                parts.Add(subject.EndOffset.ToString(CultureInfo.InvariantCulture));
            }
            if (subject.SelectedNodes is { Count: > 0 }) {
                parts.Add(SelectedNodesHashMarker);
                parts.AddRange(subject.SelectedNodes.Select(node =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{node.Type}:{node.Start.Row}:{node.Start.Column}:{node.End.Row}:{node.End.Column}")));
            }
            return HashUtils.GetSha256Digest(string.Join(
                '\u001f',
                parts));
        }

        /// <summary>
        /// Creates one before/after edit shape at the requested detail level.
        /// </summary>
        /// <param name="before">Before-side shapes.</param>
        /// <param name="after">After-side shapes.</param>
        /// <param name="shapeName">Shape detail used for both sides.</param>
        /// <returns>Comparable before/after edit shape.</returns>
        internal static CodeShape CreateEditShape(
            CodeShapeSet before,
            CodeShapeSet after,
            string shapeName)
        {
            var language = before?.Language
                ?? after?.Language
                ?? "Text";
            var representation =
                $"EDIT(before={before?.Find(shapeName)?.Representation ?? "UNKNOWN"},"
                + $"after={after?.Find(shapeName)?.Representation ?? "UNKNOWN"})";
            return CreateShape(
                shapeName,
                language,
                representation);
        }

        /// <summary>
        /// Collects shapes from the supplied providers.
        /// </summary>
        /// <param name="subject">Parsed code subject.</param>
        /// <param name="providers">Shape providers to invoke.</param>
        /// <returns>Deterministically ordered shape set.</returns>
        internal static CodeShapeSet Create(
            CodeShapeSubject subject,
            IReadOnlyList<ICodeShapeProvider> providers)
        {
            ArgumentNullException.ThrowIfNull(subject);
            var shapes = (providers ?? [])
                .Where(provider => provider is not null)
                .SelectMany(provider => provider.Create(subject) ?? [])
                .ToList();
            var duplicate = shapes
                .GroupBy(shape => shape.Name, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null) {
                throw new InvalidOperationException(
                    $"Multiple code-shape providers produced `{duplicate.Key}`.");
            }
            return new CodeShapeSet(
                subject.Source.Syntax.Language.Identifier,
                shapes);
        }
    }

    /// <summary>
    /// Produces syntax and concrete shapes from Tree-sitter nodes.
    /// </summary>
    internal sealed class CodeSyntaxShapeProvider : ICodeShapeProvider
    {
        /// <summary>
        /// Shared stateless syntax-shape provider.
        /// </summary>
        internal static readonly CodeSyntaxShapeProvider Instance = new();

        /// <summary>
        /// Prevents external construction of the stateless provider.
        /// </summary>
        private CodeSyntaxShapeProvider()
        {
        }

        /// <inheritdoc/>
        public IReadOnlyList<CodeShape> Create(
            CodeShapeSubject subject)
        {
            var nodes = SelectNodes(subject);
            if (nodes.Count == 0) {
                return [];
            }
            return [
                CreateShape(subject, CodeShapeNames.Syntactic, nodes, ShapeDetail.Syntactic),
                CreateShape(subject, CodeShapeNames.Concrete, nodes, ShapeDetail.Concrete)
            ];
        }

        /// <summary>
        /// Creates one named syntax shape.
        /// </summary>
        private static CodeShape CreateShape(
            CodeShapeSubject subject,
            string name,
            IReadOnlyList<CodeSyntaxNode> nodes,
            ShapeDetail detail)
        {
            var shapes = nodes
                .Select(node => RenderNode(
                    node,
                    detail,
                    includeField: false))
                .ToList();
            var shape = shapes.Count == 1
                ? shapes[0]
                : $"SEQ({string.Join(",", shapes)})";
            return CodeShapeExtraction.CreateShape(
                name,
                subject.Source.Syntax.Language.Identifier,
                shape);
        }

        /// <summary>
        /// Selects maximal syntax nodes fully contained by the subject range.
        /// </summary>
        internal static IReadOnlyList<CodeSyntaxNode> SelectNodes(
            CodeShapeSubject subject)
        {
            if (subject.SelectedNodes is { Count: > 0 }) {
                return subject.SelectedNodes;
            }
            var nodes = subject.SyntaxRange is CodeSourceSpan exactRange
                ? CodeSyntaxRanges.SelectMaximalContainedNodes(
                    subject.Source.Syntax.Root,
                    exactRange,
                    node => !IsTransparentWrapper(node))
                : CodeSyntaxRanges.SelectMaximalContainedNodes(
                    subject.Source.Syntax.Root,
                    subject.StartLine,
                    subject.EndLine,
                    node => !IsTransparentWrapper(node));
            if (nodes.Count > 0) {
                return nodes;
            }
            if (subject.SyntaxRange is CodeSourceSpan syntaxRange
                && !CodeSyntaxRanges.HasNonEmptyLeafOverlap(
                    subject.Source.Syntax.Root,
                    syntaxRange)) {
                if (subject.HasNonWhitespaceText) {
                    var literal = CodeSyntaxRanges.FindSmallestContainingNode(
                        subject.Source.Syntax.Root,
                        syntaxRange,
                        CodeSyntaxLeaves.IsAtomicLiteralNode);
                    if (literal is not null) {
                        return [literal];
                    }
                }
                return [];
            }
            var containing = subject.SyntaxRange is CodeSourceSpan range
                ? CodeSyntaxRanges.FindSmallestContainingNode(
                    subject.Source.Syntax.Root,
                    range)
                : CodeSyntaxRanges.FindSmallestContainingNode(
                    subject.Source.Syntax.Root,
                    subject.StartLine,
                    subject.EndLine);
            return containing is null ? [] : [containing];
        }

        /// <summary>
        /// Returns whether one parser root is transparent to local shape identity.
        /// </summary>
        private static bool IsTransparentWrapper(CodeSyntaxNode node)
        {
            var token = node.Type;
            return token is "document"
                or "stream"
                or "program"
                or "compilation_unit"
                or "translation_unit"
                or "module"
                or "source_file"
                or "FILE";
        }

        /// <summary>
        /// Renders one node at the requested abstraction level.
        /// </summary>
        private static string RenderNode(
            CodeSyntaxNode node,
            ShapeDetail detail,
            bool includeField)
        {
            var field = includeField
                ? NormalizeName(node.FieldName)
                : null;
            var label = NormalizeName(node.Type);
            string shape;
            if (node.Children.Count > 0) {
                var children = new string[node.Children.Count];
                for (var index = 0; index < node.Children.Count; index++) {
                    children[index] = RenderNode(
                        node.Children[index],
                        detail,
                        includeField: true);
                }
                shape = $"{label}({string.Join(",", children)})";
            }
            else if (detail is ShapeDetail.Concrete) {
                shape = $"{label}[\"{EscapeText(
                    node.Text?.Trim() ?? string.Empty)}\"]";
            }
            else {
                shape = label;
            }
            return field is null
                ? shape
                : $"{field}={shape}";
        }

        /// <summary>
        /// Normalizes one node type or field name for canonical rendering.
        /// </summary>
        private static string NormalizeName(string value)
        {
            value = value?.Trim();
            if (string.IsNullOrWhiteSpace(value)) {
                return null;
            }
            return value switch {
                "\"" => "quote",
                "'" => "apostrophe",
                _ => value.Replace(' ', '_')
            };
        }

        /// <summary>
        /// Escapes one concrete leaf value without changing its semantic text.
        /// </summary>
        private static string EscapeText(string value) =>
            (value ?? string.Empty)
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal)
                .Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal)
                .Replace("\t", "\\t", StringComparison.Ordinal);

        /// <summary>
        /// Supported syntax-shape detail levels.
        /// </summary>
        private enum ShapeDetail
        {
            /// <summary>
            /// Parser-specific structure without concrete leaf text.
            /// </summary>
            Syntactic,

            /// <summary>
            /// Parser-specific structure with concrete leaf text.
            /// </summary>
            Concrete
        }
    }

    /// <summary>
    /// One flat snippet submitted for classification.
    /// </summary>
    internal sealed record CodeClassificationInput
    {
        /// <summary>
        /// Caller-owned id used to map shape results back to provenance.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Source text to classify.
        /// </summary>
        public string Text { get; init; }

        /// <summary>
        /// Optional parser language hint for this snippet.
        /// </summary>
        public CodeParserLanguage Language { get; init; }

        /// <summary>
        /// Optional source path used for parser selection.
        /// </summary>
        public string FilePath { get; init; }
    }

    /// <summary>
    /// Result of classifying one input.
    /// </summary>
    internal sealed record CodeClassificationResult
    {
        /// <summary>
        /// Caller-owned snippet id.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Shapes produced for this snippet.
        /// </summary>
        public CodeShapeSet Shapes { get; init; }

        /// <summary>
        /// Diagnostics produced for this input.
        /// </summary>
        public IReadOnlyList<CodeClassificationDiagnostic> Diagnostics { get; init; } = [];
    }

    /// <summary>
    /// Diagnostic emitted by code classification.
    /// </summary>
    /// <param name="Id">Input id associated with the diagnostic.</param>
    /// <param name="Code">Stable diagnostic code.</param>
    /// <param name="Message">Human-readable diagnostic message.</param>
    internal sealed record CodeClassificationDiagnostic(string Id, string Code, string Message);

    /// <summary>
    /// Generic finding input for resolving source locations.
    /// </summary>
    internal sealed record CodeClassifierLocationInput
    {
        /// <summary>
        /// Stable source label for the location input.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Workspace root used to resolve relative paths.
        /// </summary>
        public string Workspace { get; init; }

        /// <summary>
        /// Findings whose source windows should be resolved.
        /// </summary>
        public IReadOnlyList<CodeFindingRecord> Findings { get; init; } = [];

        /// <summary>
        /// Context lines to include around the requested range.
        /// </summary>
        public int ContextLines { get; init; } = 5;
    }

    /// <summary>
    /// Resolves source-location inputs used by transform issue capture.
    /// </summary>
    internal static class CodeClassifierLocationReport
    {
        /// <summary>
        /// Resolves source-location text and creates one draft per finding.
        /// </summary>
        internal static IReadOnlyList<LocationClassificationDraft> CreateDrafts(
            IEnumerable<CodeClassifierLocationInput> inputs,
            CodeParserLanguage language,
            List<CodeClassifierDiagnostic> diagnostics)
        {
            var drafts = new List<LocationClassificationDraft>();
            foreach (var input in (inputs ?? []).Where(input => input is not null)) {
                foreach (var record in input.Findings ?? []) {
                    drafts.Add(CreateLocationDraft(input, record, diagnostics, language));
                }
            }
            return drafts;
        }

        /// <summary>
        /// Creates one source-location draft before shape classification.
        /// </summary>
        private static LocationClassificationDraft CreateLocationDraft(
            CodeClassifierLocationInput input,
            CodeFindingRecord record,
            List<CodeClassifierDiagnostic> diagnostics,
            CodeParserLanguage language)
        {
            var window = CodeSourceWindowResolver.Resolve(record.Range, input.Workspace, input.ContextLines);
            if (!window.IsResolved) {
                var diagnostic = new CodeClassifierDiagnostic(input.Source, record.RowOrdinal, window.DiagnosticCode, window.DiagnosticMessage);
                diagnostics.Add(diagnostic);
                return new LocationClassificationDraft(null, new CodeClassifierLocationEntry {
                    RowIndex = record.RowOrdinal
                });
            }
            var sourceText = ExtractRequestedText(window, record.Range);
            // Resolve the diagnostic range into the salient span to classify: when a column
            // is present, narrow to the flagged token and its immediate operands; otherwise
            // classify the whole requested line(s). The classifier itself is span-agnostic.
            var spanText = ResolveSpanText(
                sourceText,
                record.Range,
                record.Range.FilePath);
            var classificationInput = new CodeClassificationInput {
                Id = LocationInputId(input.Source, record.RowOrdinal),
                Text = spanText,
                Language = language,
                FilePath = record.Range.FilePath
            };
            return new LocationClassificationDraft(classificationInput, new CodeClassifierLocationEntry {
                RowIndex = record.RowOrdinal
            });
        }

        /// <summary>
        /// Creates a stable classification input id for a location row.
        /// </summary>
        private static string LocationInputId(string source, int rowOrdinal) =>
            $"{source}\u001flocation\u001f{rowOrdinal.ToString(CultureInfo.InvariantCulture)}";

        /// <summary>
        /// Source-location row and its flat classification input.
        /// </summary>
        internal sealed record LocationClassificationDraft(CodeClassificationInput Input, CodeClassifierLocationEntry Entry);

        /// <summary>
        /// Extracts the requested row/range from a resolved context window for candidate classification.
        /// </summary>
        private static string ExtractRequestedText(CodeSourceWindow window, CodeLocationRange range)
        {
            if (window?.Lines is null || window.WindowStartLine is null || range?.StartLine is null) {
                return window?.Text;
            }
            var start = Math.Max(0, range.StartLine.Value - window.WindowStartLine.Value);
            var endLine = range.EndLine is >= 1 ? range.EndLine.Value : range.StartLine.Value;
            var count = Math.Max(1, endLine - range.StartLine.Value + 1);
            // Return the requested range untrimmed so a 1-based diagnostic column maps
            // to a stable offset; the classifier trims and re-aligns the focus internally.
            var requested = string.Join("\n", window.Lines.Skip(start).Take(count));
            return string.IsNullOrWhiteSpace(requested) ? window.Text : requested;
        }

        /// <summary>
        /// Resolves a diagnostic range into the salient span of source text to classify.
        /// With a column, narrows to the flagged token(s) plus one operand token on each side;
        /// without a column, returns the whole requested text unchanged.
        /// </summary>
        private static string ResolveSpanText(
            string sourceText,
            CodeLocationRange range,
            string filePath)
        {
            if (sourceText is null || range?.StartColumn is null) {
                return sourceText;
            }
            var start = ResolveOffset(sourceText, 0, range.StartColumn);
            if (start is not int spanStart) {
                return sourceText;
            }
            var endLineOffset = range.StartLine is int startLine && range.EndLine is int endLine
                ? endLine - startLine
                : 0;
            var spanEnd = ResolveOffset(sourceText, endLineOffset, range.EndColumn) ?? spanStart + 1;
            if (spanEnd <= spanStart) {
                spanEnd = spanStart + 1;
            }
            var source = new CodeShapeSource(
                CodeParsing.ParseSnippet(
                    filePath,
                    sourceText),
                sourceText);
            var leaves = CodeSyntaxLeaves.Create(source);
            if (leaves.Count == 0) {
                return sourceText;
            }
            var first = -1;
            var last = -1;
            for (var i = 0; i < leaves.Count; i++) {
                if (leaves[i].StartOffset < spanEnd && leaves[i].EndOffset > spanStart) {
                    if (first < 0) {
                        first = i;
                    }
                    last = i;
                }
            }
            if (first < 0) {
                var best = int.MaxValue;
                for (var i = 0; i < leaves.Count; i++) {
                    var distance = Math.Abs(leaves[i].StartOffset - spanStart);
                    if (distance < best) {
                        best = distance;
                        first = i;
                        last = i;
                    }
                }
            }
            if (first < 0) {
                return sourceText;
            }
            // Widen by one syntax leaf on each side so the flagged node carries local context.
            first = Math.Max(0, first - 1);
            last = Math.Min(leaves.Count - 1, last + 1);
            var from = leaves[first].StartOffset;
            var to = leaves[last].EndOffset;
            return sourceText[from..to];
        }

        /// <summary>
        /// Resolves a 0-based line index (relative to the start of <paramref name="text"/>) and a
        /// 1-based column into a 0-based character offset within <paramref name="text"/>. Returns
        /// null when the column is absent or the line is beyond the text.
        /// </summary>
        private static int? ResolveOffset(string text, int lineIndex, int? column)
        {
            if (text is null || column is not int col || lineIndex < 0 || col < 1) {
                return null;
            }
            var offset = 0;
            var line = 0;
            while (line < lineIndex && offset < text.Length) {
                if (text[offset] == '\n') {
                    line++;
                }
                offset++;
            }
            if (line < lineIndex) {
                return null;
            }
            return offset + (col - 1);
        }
    }

    /// <summary>
    /// Diagnostic emitted while resolving a source location.
    /// </summary>
    internal sealed record CodeClassifierDiagnostic(string Source, int Index, string Code, string Message);

    /// <summary>
    /// Source row associated with a resolved location draft.
    /// </summary>
    internal sealed record CodeClassifierLocationEntry
    {
        /// <summary>
        /// One-based finding row index.
        /// </summary>
        public int RowIndex { get; init; }
    }

}
