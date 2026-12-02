////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_parsing.cs
//
//  Abstract:
//      Language-aware syntax parsing for code analysis.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Collections.Concurrent;
using TreeSitter;
using Compose.Utils;

namespace Compose.CodeAnalysis
{
    /// <summary>
    /// Broad syntax-node roles used by language-independent analysis.
    /// </summary>
    internal enum CodeSyntaxCategory
    {
        File,
        Scope,
        Comment,
        Error,
        Interior
    }

    /// <summary>
    /// One-based UTF-8 byte position in a source file.
    /// </summary>
    internal readonly record struct CodeSourcePosition(
        int Row,
        int Column) : IComparable<CodeSourcePosition>
    {
        public int CompareTo(CodeSourcePosition other)
        {
            var row = Row.CompareTo(other.Row);
            return row != 0 ? row : Column.CompareTo(other.Column);
        }

        public override string ToString() => $"({Row},{Column})";

        public static bool operator <(CodeSourcePosition left, CodeSourcePosition right) =>
            left.CompareTo(right) < 0;

        public static bool operator >(CodeSourcePosition left, CodeSourcePosition right) =>
            left.CompareTo(right) > 0;

        public static bool operator <=(CodeSourcePosition left, CodeSourcePosition right) =>
            left.CompareTo(right) <= 0;

        public static bool operator >=(CodeSourcePosition left, CodeSourcePosition right) =>
            left.CompareTo(right) >= 0;
    }

    /// <summary>
    /// Half-open source range represented by one-based rows and UTF-8 byte columns.
    /// </summary>
    internal readonly record struct CodeSourceSpan(
        CodeSourcePosition Start,
        CodeSourcePosition End) : IComparable<CodeSourceSpan>
    {
        internal bool IsEmpty => Start == End;

        internal bool Contains(CodeSourceSpan other) =>
            Start <= other.Start && End >= other.End;

        internal bool Intersects(CodeSourceSpan other)
        {
            if (IsEmpty) return other.Contains(this);
            if (other.IsEmpty) return Contains(other);
            return Start < other.End && other.Start < End;
        }

        public int CompareTo(CodeSourceSpan other)
        {
            var start = Start.CompareTo(other.Start);
            return start != 0 ? start : End.CompareTo(other.End);
        }
    }

    /// <summary>
    /// Small Compose view over a Tree-sitter node or a line in the text fallback.
    /// </summary>
    internal sealed class CodeSyntaxNode
    {
        private readonly TreeSitter.Node treeSitterNode;
        private readonly bool hasTreeSitterNode;
        // Keeps native node storage alive while Compose views use it.
        private readonly TreeSitter.Tree tree;
        private readonly string source;
        private readonly CodeSyntaxSourceMap sourceMap;
        private readonly CodeSyntaxNode parent;
        private readonly List<CodeSyntaxNode> fallbackChildren = [];
        private readonly string fallbackText;
        private readonly string fallbackType;
        private readonly CodeSyntaxCategory fallbackCategory;
        private readonly CodeSourcePosition fallbackStart;
        private readonly CodeSourcePosition fallbackEnd;
        private readonly string fallbackFieldName;
        private readonly bool fallbackIsMissing;

        internal CodeSyntaxNode(
            TreeSitter.Node node,
            TreeSitter.Tree tree,
            string source,
            CodeSyntaxSourceMap sourceMap,
            CodeSyntaxNode parent,
            string fieldName)
        {
            treeSitterNode = node;
            hasTreeSitterNode = true;
            this.tree = tree;
            this.source = source;
            this.sourceMap = sourceMap;
            this.parent = parent;
            fallbackFieldName = fieldName;
        }

        private CodeSyntaxNode(
            string type,
            CodeSyntaxCategory category,
            CodeSourcePosition start,
            CodeSourcePosition end,
            string text,
            CodeSyntaxNode parent = null,
            string fieldName = null,
            bool isMissing = false)
        {
            fallbackType = type;
            fallbackCategory = category;
            fallbackStart = start;
            fallbackEnd = end;
            fallbackText = text;
            this.parent = parent;
            fallbackFieldName = fieldName;
            fallbackIsMissing = isMissing;
        }

        internal string Type => hasTreeSitterNode
            ? treeSitterNode.Type
            : fallbackType;

        internal CodeSyntaxCategory Category => hasTreeSitterNode
            ? GetCategory(
                treeSitterNode.Type,
                treeSitterNode.IsError,
                treeSitterNode.IsMissing,
                parent is null)
            : fallbackCategory;

        internal CodeSourcePosition Start => hasTreeSitterNode
            ? sourceMap.GetPosition(treeSitterNode.StartIndex)
            : fallbackStart;

        internal CodeSourcePosition End => hasTreeSitterNode
            ? sourceMap.GetPosition(treeSitterNode.EndIndex)
            : fallbackEnd;

        internal string Text => hasTreeSitterNode
            ? source[
                sourceMap.GetCharacterOffset(treeSitterNode.StartIndex)
                ..sourceMap.GetCharacterOffset(treeSitterNode.EndIndex)]
            : fallbackText;

        internal string FieldName => fallbackFieldName;
        internal bool IsMissing => hasTreeSitterNode
            ? treeSitterNode.IsMissing
            : fallbackIsMissing;
        internal CodeSyntaxNode Parent => parent;

        internal IReadOnlyList<CodeSyntaxNode> Children
        {
            get
            {
                if (!hasTreeSitterNode) return fallbackChildren;
                var nativeChildren = treeSitterNode.Children;
                var children = new CodeSyntaxNode[nativeChildren.Count];
                for (var index = 0; index < nativeChildren.Count; index++) {
                    children[index] = new CodeSyntaxNode(
                        nativeChildren[index],
                        tree,
                        source,
                        sourceMap,
                        this,
                        treeSitterNode.GetFieldNameForChild(index));
                }
                return children;
            }
        }

        internal bool IsIdentifier =>
            Type.EndsWith("identifier", StringComparison.OrdinalIgnoreCase)
            || Type is "identifier" or "name";

        internal static CodeSyntaxNode FromTreeSitter(
            TreeSitter.Node node,
            TreeSitter.Tree tree,
            string source,
            CodeSyntaxSourceMap sourceMap) =>
            new(node, tree, source, sourceMap, null, null);

        internal static CodeSyntaxNode CreateTextTree(string source)
        {
            var sourceMap = new CodeSyntaxSourceMap(source);
            var root = new CodeSyntaxNode(
                "text_file",
                CodeSyntaxCategory.File,
                new CodeSourcePosition(1, 1),
                sourceMap.GetPosition(source.Length),
                source);
            var start = 0;
            while (start < source.Length) {
                var newline = source.IndexOf('\n', start);
                var end = newline < 0 ? source.Length : newline + 1;
                root.fallbackChildren.Add(new CodeSyntaxNode(
                    "text_line",
                    CodeSyntaxCategory.Interior,
                    sourceMap.GetPosition(start),
                    sourceMap.GetPosition(end),
                    source[start..end],
                    root));
                start = end;
            }
            if (source.Length == 0) {
                root.fallbackChildren.Add(new CodeSyntaxNode(
                    "text_line",
                    CodeSyntaxCategory.Interior,
                    new CodeSourcePosition(1, 1),
                    new CodeSourcePosition(1, 1),
                    string.Empty,
                    root));
            }
            return root;
        }

        private static CodeSyntaxCategory GetCategory(
            string type,
            bool isError,
            bool isMissing,
            bool isRoot)
        {
            if (isRoot) return CodeSyntaxCategory.File;
            if (isError || isMissing || string.Equals(type, "ERROR", StringComparison.Ordinal)) {
                return CodeSyntaxCategory.Error;
            }
            if (type.EndsWith("comment", StringComparison.OrdinalIgnoreCase)
                || type is "comment" or "line_comment" or "block_comment") {
                return CodeSyntaxCategory.Comment;
            }
            return IsScopeType(type)
                ? CodeSyntaxCategory.Scope
                : CodeSyntaxCategory.Interior;
        }

        private static bool IsScopeType(string type) =>
            type.EndsWith("_declaration", StringComparison.Ordinal)
            || type.EndsWith("_definition", StringComparison.Ordinal)
            || type.EndsWith("_item", StringComparison.Ordinal)
            || type is "class"
                or "function"
                or "method"
                or "module"
                or "namespace"
                or "program"
                or "element"
                or "block_node"
                or "object"
                or "array"
                or "block"
                or "impl_block"
                or "trait";

        internal sealed class CodeSyntaxSourceMap
        {
            private readonly CodeSourcePosition[] points;

            internal CodeSyntaxSourceMap(string source)
            {
                points = new CodeSourcePosition[source.Length + 1];
                var characterOffset = 0;
                var row = 1;
                var column = 1;
                points[0] = new CodeSourcePosition(row, column);
                foreach (var rune in source.AsSpan().EnumerateRunes()) {
                    for (var index = 0; index < rune.Utf16SequenceLength; index++) {
                        points[characterOffset + index] =
                            new CodeSourcePosition(row, column);
                    }
                    characterOffset += rune.Utf16SequenceLength;
                    if (rune.Value == '\n') {
                        row++;
                        column = 1;
                    }
                    else {
                        column += rune.Utf8SequenceLength;
                    }
                    points[characterOffset] = new CodeSourcePosition(row, column);
                }
            }

            internal int GetCharacterOffset(int characterOffset) =>
                Math.Clamp(characterOffset, 0, points.Length - 1);

            internal CodeSourcePosition GetPosition(int characterOffset) =>
                points[Math.Clamp(characterOffset, 0, points.Length - 1)];
        }
    }

    internal static class CodeSyntaxTraversal
    {
        internal static IEnumerable<(CodeSyntaxNode Node, int Depth)> DepthFirst(
            CodeSyntaxNode root,
            Func<CodeSyntaxNode, bool> descend = null)
        {
            if (root is null) yield break;
            var pending = new Stack<(CodeSyntaxNode Node, int Depth)>();
            pending.Push((root, 0));
            while (pending.Count > 0) {
                var current = pending.Pop();
                yield return current;
                if (descend is not null && !descend(current.Node)) continue;
                var children = current.Node.Children;
                for (var index = children.Count - 1; index >= 0; index--) {
                    pending.Push((children[index], current.Depth + 1));
                }
            }
        }
    }

    /// <summary>
    /// Identifies a parser language and the file extensions that use it.
    /// </summary>
    /// <param name="Name">Display name of the language.</param>
    /// <param name="Identifier">Stable language identifier.</param>
    /// <param name="Extensions">File extensions associated with the language.</param>
    /// <param name="TreeSitterId">Built-in Tree-sitter language name.</param>
    /// <param name="LibraryPath">Optional native grammar library path.</param>
    /// <param name="FunctionName">Optional grammar factory function.</param>
    /// <param name="Aliases">Optional language names accepted during lookup.</param>
    /// <param name="IsCustomGrammar">Whether the grammar is loaded from a user library.</param>
    public sealed record CodeParserLanguage(
        string Name,
        string Identifier,
        IReadOnlyList<string> Extensions,
        string TreeSitterId = null,
        string LibraryPath = null,
        string FunctionName = null,
        IReadOnlyList<string> Aliases = null,
        bool IsCustomGrammar = false)
    {
        internal static CodeParserLanguage Text { get; } =
            new("Text", "text", [], null);

        internal static IReadOnlyList<CodeParserLanguage> BuiltIns { get; } = [
            new("C#", "csharp", [".cs"], null, "tree-sitter-c-sharp", "tree_sitter_c_sharp"),
            new("C", "c", [".c", ".h"], "C"),
            new("C++", "cpp", [".cc", ".cpp", ".cxx", ".hh", ".hpp", ".hxx"], "Cpp",
                Aliases: ["c++"]),
            new("Java", "java", [".java"], "Java"),
            new("JavaScript", "javascript", [".js", ".jsx", ".mjs", ".cjs"], "JavaScript"),
            new("TypeScript", "typescript", [".ts", ".mts", ".cts"], "TypeScript"),
            new("TSX", "tsx", [".tsx"], null, "tree-sitter-tsx", "tree_sitter_tsx"),
            new("Python", "python", [".py", ".pyi"], "Python"),
            new("Go", "go", [".go"], "Go"),
            new("Rust", "rust", [".rs"], "Rust"),
            new("JSON", "json", [".json"], "JSON"),
            new("XML", "xml",
                [".xml", ".csproj", ".props", ".targets", ".xsd", ".xsl", ".xslt", ".svg", ".config", ".resx", ".nuspec"],
                null,
                GetBuiltInGrammarPath("tree-sitter-xml"),
                "tree_sitter_xml"),
            new("YAML", "yaml", [".yaml", ".yml"], null,
                GetBuiltInGrammarPath("tree-sitter-yaml"),
                "tree_sitter_yaml")
        ];

        private static string GetBuiltInGrammarPath(string libraryName)
        {
            var prefix = OperatingSystem.IsWindows() ? string.Empty : "lib";
            var extension = OperatingSystem.IsWindows()
                ? ".dll"
                : OperatingSystem.IsMacOS()
                    ? ".dylib"
                    : ".so";
            return System.IO.Path.Combine(
                AppContext.BaseDirectory,
                "runtimes",
                RuntimeInformation.RuntimeIdentifier,
                "native",
                $"{prefix}{libraryName}{extension}");
        }

        internal static CodeParserLanguage ByName(string name) =>
            string.IsNullOrWhiteSpace(name)
                ? null
                : BuiltIns.FirstOrDefault(language =>
                    string.Equals(language.Name, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(language.Identifier, name, StringComparison.OrdinalIgnoreCase)
                    || language.Aliases?.Contains(name, StringComparer.OrdinalIgnoreCase) == true);

        internal static CodeParserLanguage ByExtension(string extension) =>
            string.IsNullOrWhiteSpace(extension)
                ? null
                : BuiltIns.FirstOrDefault(language =>
                    language.Extensions.Contains(
                        extension.StartsWith(".", StringComparison.Ordinal)
                            ? extension
                            : $".{extension}",
                        StringComparer.OrdinalIgnoreCase));

        internal static CodeParserLanguage ByFileName(string path) =>
            ByExtension(System.IO.Path.GetExtension(path));

        internal List<string> GetFileExtensions() =>
            [.. Extensions.Select(extension => extension.TrimStart('.'))];
    }

    internal static class CodeParserRegistry
    {
        private const string ConfigurationFileName = ".compose.parsers.json";

        private static readonly ConcurrentDictionary<string, CacheEntry> configurations =
            new(StringComparer.OrdinalIgnoreCase);

        internal static IReadOnlyList<CodeParserLanguage> FindForPath(string sourcePath)
        {
            var configurationPath = FindConfigurationPath(sourcePath);
            if (configurationPath is null) return [];
            var file = new FileInfo(configurationPath);
            if (!file.Exists) return [];
            if (configurations.TryGetValue(configurationPath, out var cached)
                && cached.Length == file.Length
                && cached.LastWriteTicks == file.LastWriteTimeUtc.Ticks) {
                return cached.Languages;
            }
            var languages = Load(configurationPath);
            configurations[configurationPath] = new CacheEntry(
                file.Length,
                file.LastWriteTimeUtc.Ticks,
                languages);
            return languages;
        }

        private static string FindConfigurationPath(string sourcePath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
            while (!string.IsNullOrEmpty(directory)) {
                var candidate = Path.Combine(directory, ConfigurationFileName);
                if (File.Exists(candidate)) return candidate;
                directory = Directory.GetParent(directory)?.FullName;
            }
            return null;
        }

        private static IReadOnlyList<CodeParserLanguage> Load(string path)
        {
            ParserConfiguration configuration;
            try {
                configuration = JsonSerializer.Deserialize<ParserConfiguration>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions {
                        PropertyNameCaseInsensitive = true
                    });
            }
            catch (JsonException exception) {
                throw new InvalidDataException(
                    $"Tree-sitter configuration `{path}` is not valid JSON.",
                    exception);
            }
            if (configuration?.Languages is null) {
                throw new InvalidDataException(
                    $"Tree-sitter configuration `{path}` must contain a `languages` array.");
            }

            var extensions = CodeParserLanguage.BuiltIns
                .SelectMany(language => language.Extensions)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var identifiers = CodeParserLanguage.BuiltIns
                .Select(language => language.Identifier)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var directory = Path.GetDirectoryName(path)
                ?? throw new InvalidDataException(
                    $"Tree-sitter configuration `{path}` has no parent directory.");
            var languages = new List<CodeParserLanguage>();
            foreach (var language in configuration.Languages) {
                if (language is null
                    || string.IsNullOrWhiteSpace(language.Name)
                    || string.IsNullOrWhiteSpace(language.Identifier)
                    || string.IsNullOrWhiteSpace(language.LibraryPath)
                    || string.IsNullOrWhiteSpace(language.FunctionName)
                    || language.Extensions is not { Count: > 0 }) {
                    throw new InvalidDataException(
                        $"Every language in `{path}` must define name, identifier, extensions, libraryPath, and functionName.");
                }
                if (!identifiers.Add(language.Identifier)) {
                    throw new InvalidDataException(
                        $"Tree-sitter identifier `{language.Identifier}` is duplicated or conflicts with a built-in language.");
                }
                var normalizedExtensions = language.Extensions
                    .Select(NormalizeExtension)
                    .ToList();
                foreach (var extension in normalizedExtensions) {
                    if (!extensions.Add(extension)) {
                        throw new InvalidDataException(
                            $"Tree-sitter extension `{extension}` is duplicated or conflicts with a built-in language.");
                    }
                }
                var libraryPath = Path.GetFullPath(language.LibraryPath, directory);
                if (!File.Exists(libraryPath)) {
                    throw new InvalidDataException(
                        $"Tree-sitter grammar library `{libraryPath}` for `{language.Identifier}` does not exist.");
                }
                languages.Add(new CodeParserLanguage(
                    language.Name,
                    language.Identifier,
                    normalizedExtensions,
                    LibraryPath: libraryPath,
                    FunctionName: language.FunctionName,
                    IsCustomGrammar: true));
            }
            return languages;
        }

        private static string NormalizeExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension)
                || !extension.StartsWith(".", StringComparison.Ordinal)
                || extension.Length < 2
                || extension.Any(char.IsWhiteSpace)
                || extension.Contains(Path.DirectorySeparatorChar)
                || extension.Contains(Path.AltDirectorySeparatorChar)) {
                throw new InvalidDataException(
                    $"Tree-sitter file extension `{extension}` must start with a dot and contain no spaces or path separators.");
            }
            return extension;
        }

        private sealed record CacheEntry(
            long Length,
            long LastWriteTicks,
            IReadOnlyList<CodeParserLanguage> Languages);

        private sealed class ParserConfiguration
        {
            public List<LanguageConfiguration> Languages { get; set; }
        }

        private sealed class LanguageConfiguration
        {
            public string Name { get; set; }
            public string Identifier { get; set; }
            public List<string> Extensions { get; set; }
            public string LibraryPath { get; set; }
            public string FunctionName { get; set; }
        }
    }

    /// <summary>
    /// Reason the text parser was selected instead of a language-specific parser.
    /// </summary>
    internal enum CodeParsingFallbackReason
    {
        /// <summary>
        /// No fallback was required.
        /// </summary>
        None,
        /// <summary>
        /// No registered language matched the source path.
        /// </summary>
        UnrecognizedLanguage,
        /// <summary>
        /// The registered Tree-sitter grammar could not be loaded.
        /// </summary>
        ParserUnavailable
    }

    /// <summary>
    /// Parsed syntax retained for one Compose source file.
    /// </summary>
    /// <param name="Path">Normalized absolute source identity.</param>
    /// <param name="Root">Root of the parsed syntax tree.</param>
    /// <param name="Language">Language parser selected for the source.</param>
    /// <param name="FallbackReason">Reason line-oriented text parsing was selected.</param>
    internal sealed record CodeSyntaxTree(
        string Path,
        CodeSyntaxNode Root,
        CodeParserLanguage Language,
        CodeParsingFallbackReason FallbackReason);

    /// <summary>
    /// Parsed source shared by code analysis operations.
    /// </summary>
    internal sealed class CodeShapeSource
    {
        /// <summary>
        /// Lazily built source-line index shared by all subjects.
        /// </summary>
        private readonly Lazy<IReadOnlyList<int>> lineStarts;

        /// <summary>
        /// Lazily computed digest shared by all subjects over this source.
        /// </summary>
        private readonly Lazy<string> sourceDigest;

        /// <summary>
        /// Parsed source syntax.
        /// </summary>
        internal CodeSyntaxTree Syntax { get; }

        /// <summary>
        /// Complete source text.
        /// </summary>
        internal string Content { get; }

        /// <summary>
        /// Number of source lines addressable by shape subjects.
        /// </summary>
        internal int LineCount => lineStarts.Value.Count;

        /// <summary>
        /// Digest of the complete source content.
        /// </summary>
        internal string SourceDigest => sourceDigest.Value;

        /// <summary>
        /// Initializes one parsed source.
        /// </summary>
        /// <param name="syntax">Parsed source syntax.</param>
        /// <param name="content">Complete in-memory source text.</param>
        internal CodeShapeSource(
            CodeSyntaxTree syntax,
            string content)
        {
            ArgumentNullException.ThrowIfNull(syntax);
            ArgumentNullException.ThrowIfNull(content);
            Syntax = syntax;
            Content = content;
            lineStarts = new Lazy<IReadOnlyList<int>>(
                CreateLineStarts);
            sourceDigest = new Lazy<string>(() =>
                HashUtils.GetSha256Digest(Content));
        }

        /// <summary>
        /// Returns source text for one inclusive line range.
        /// </summary>
        /// <param name="startLine">Inclusive one-based start line.</param>
        /// <param name="endLine">Inclusive one-based end line.</param>
        /// <returns>Selected text without a trailing line ending.</returns>
        internal string GetText(
            int startLine,
            int endLine)
        {
            if (startLine <= 0 || endLine < startLine) {
                throw new ArgumentOutOfRangeException(
                    nameof(startLine),
                    "Code-shape subject lines must define a positive inclusive range.");
            }
            var starts = lineStarts.Value;
            if (startLine > starts.Count) {
                return string.Empty;
            }
            var start = starts[startLine - 1];
            var end = endLine < starts.Count
                ? starts[endLine]
                : Content.Length;
            while (end > start
                && Content[end - 1] is '\r' or '\n') {
                end--;
            }
            return Content[start..end];
        }

        /// <summary>
        /// Returns whether one inclusive line range contains non-whitespace text without allocating a substring.
        /// </summary>
        /// <param name="startLine">Inclusive one-based start line.</param>
        /// <param name="endLine">Inclusive one-based end line.</param>
        /// <returns><see langword="true"/> when the range contains non-whitespace text.</returns>
        internal bool HasNonWhitespaceText(
            int startLine,
            int endLine)
        {
            if (startLine <= 0 || endLine < startLine) {
                throw new ArgumentOutOfRangeException(
                    nameof(startLine),
                    "Code-shape subject lines must define a positive inclusive range.");
            }
            var starts = lineStarts.Value;
            if (startLine > starts.Count) {
                return false;
            }
            var start = starts[startLine - 1];
            var end = endLine < starts.Count
                ? starts[endLine]
                : Content.Length;
            for (var index = start; index < end; index++) {
                if (!char.IsWhiteSpace(Content[index])) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Converts one-based UTF-16 text coordinates into a bounded source-string offset.
        /// </summary>
        /// <param name="line">One-based source line.</param>
        /// <param name="column">One-based source column.</param>
        /// <returns>Zero-based character offset.</returns>
        internal int GetCharacterOffset(int line, int column)
        {
            var starts = lineStarts.Value;
            if (line <= 0 || line > starts.Count) {
                return Content.Length;
            }
            return Math.Clamp(
                starts[line - 1] + Math.Max(0, column - 1),
                0,
                Content.Length);
        }

        /// <summary>
        /// Converts one UTF-8 source position into a UTF-16 string offset.
        /// </summary>
        /// <param name="point">One-based row and UTF-8 byte column.</param>
        /// <returns>Zero-based character offset.</returns>
        internal int GetCharacterOffset(CodeSourcePosition point)
        {
            if (!TryGetLineOffsets(point.Row, out var start, out var end)) {
                return Content.Length;
            }
            var targetBytes = Math.Max(0, point.Column - 1);
            var consumedBytes = 0;
            var consumedCharacters = 0;
            foreach (var rune in Content.AsSpan(start, end - start).EnumerateRunes()) {
                if (consumedBytes + rune.Utf8SequenceLength > targetBytes) {
                    break;
                }
                consumedBytes += rune.Utf8SequenceLength;
                consumedCharacters += rune.Utf16SequenceLength;
            }
            return start + consumedCharacters;
        }

        /// <summary>
        /// Converts one UTF-16 string offset into a UTF-8 source position.
        /// </summary>
        /// <param name="line">One-based source line containing the offset.</param>
        /// <param name="characterOffset">Absolute zero-based character offset.</param>
        /// <returns>Equivalent source position.</returns>
        internal CodeSourcePosition GetSourcePosition(
            int line,
            int characterOffset)
        {
            if (!TryGetLineOffsets(line, out var start, out var end)) {
                throw new ArgumentOutOfRangeException(
                    nameof(line),
                    "Syntax point line must address the parsed source.");
            }
            var bounded = Math.Clamp(characterOffset, start, end);
            return new CodeSourcePosition(
                line,
                Encoding.UTF8.GetByteCount(
                    Content.AsSpan(start, bounded - start)) + 1);
        }

        /// <summary>
        /// Converts one absolute UTF-16 source offset into a UTF-8 source position.
        /// </summary>
        /// <param name="characterOffset">Absolute zero-based source offset.</param>
        /// <returns>Equivalent source position.</returns>
        internal CodeSourcePosition GetSourcePosition(int characterOffset)
        {
            var bounded = Math.Clamp(characterOffset, 0, Content.Length);
            var starts = lineStarts.Value;
            var low = 0;
            var high = starts.Count - 1;
            while (low <= high) {
                var middle = low + ((high - low) / 2);
                if (starts[middle] <= bounded) {
                    low = middle + 1;
                }
                else {
                    high = middle - 1;
                }
            }
            var line = Math.Max(0, high) + 1;
            return GetSourcePosition(line, bounded);
        }

        /// <summary>
        /// Resolves one source line to its content offsets, excluding its line ending.
        /// </summary>
        internal bool TryGetLineOffsets(
            int line,
            out int start,
            out int end)
        {
            var starts = lineStarts.Value;
            if (line <= 0 || line > starts.Count) {
                start = 0;
                end = 0;
                return false;
            }
            start = starts[line - 1];
            end = line < starts.Count
                ? starts[line]
                : Content.Length;
            while (end > start
                && Content[end - 1] is '\r' or '\n') {
                end--;
            }
            return true;
        }

        /// <summary>
        /// Creates one line-start index without allocating source-line strings.
        /// </summary>
        private IReadOnlyList<int> CreateLineStarts()
        {
            var starts = new List<int> { 0 };
            for (var index = 0; index < Content.Length; index++) {
                if (Content[index] is '\r') {
                    if (index + 1 < Content.Length
                        && Content[index + 1] is '\n') {
                        index++;
                    }
                    starts.Add(index + 1);
                }
                else if (Content[index] is '\n') {
                    starts.Add(index + 1);
                }
            }
            return starts;
        }
    }

    /// <summary>
    /// Stable semantic identity and parser shape for one syntax node.
    /// </summary>
    /// <param name="Key">Named semantic identity, or <see langword="null"/> for anonymous syntax.</param>
    /// <param name="Shape">Parser category and token kind.</param>
    internal sealed record CodeSyntaxIdentity(
        string Key,
        string Shape);

    /// <summary>
    /// One source-order match between unique semantic identities.
    /// </summary>
    /// <param name="BeforeIndex">Index in the before-side identity list.</param>
    /// <param name="AfterIndex">Index in the after-side identity list.</param>
    internal sealed record CodeSyntaxIdentityMatch(
        int BeforeIndex,
        int AfterIndex);

    /// <summary>
    /// Ordered unique semantic-owner alignment.
    /// </summary>
    /// <param name="Matches">Unique shape-compatible identity matches.</param>
    /// <param name="IsReordered">Whether matching identities changed relative source order.</param>
    internal sealed record CodeSyntaxIdentityAlignment(
        IReadOnlyList<CodeSyntaxIdentityMatch> Matches,
        bool IsReordered);

    /// <summary>
    /// One stable path through parsed composite syntax.
    /// </summary>
    /// <param name="Identity">Stable semantic identity and parser shape.</param>
    /// <param name="Range">Exact source range occupied by the syntax path.</param>
    /// <param name="Depth">Tree depth used to prefer the nearest aligned path.</param>
    /// <param name="PathKey">Parent-qualified path identity.</param>
    /// <param name="ParentPathKey">Nearest indexed parent's qualified identity.</param>
    /// <param name="DiscriminatorKeys">Fixed-size labelled-scalar atoms from this duplicate structural subtree.</param>
    internal sealed record CodeSyntaxPath(
        CodeSyntaxIdentity Identity,
        CodeSourceSpan Range,
        int Depth,
        string PathKey,
        string ParentPathKey,
        IReadOnlyList<string> DiscriminatorKeys);

    /// <summary>
    /// One shared alignment key and the proof family that established it.
    /// </summary>
    /// <param name="Key">Response-local cross-version alignment key.</param>
    /// <param name="IsDiscriminated">Whether unique labelled scalar evidence established the match.</param>
    internal sealed record CodeSyntaxPathMatch(
        string Key,
        bool IsDiscriminated);

    /// <summary>
    /// Immutable interval index for one parsed source version.
    /// </summary>
    internal sealed class CodeSyntaxPathIndex
    {
        /// <summary>
        /// Balanced interval hierarchy used for containing-range lookups.
        /// </summary>
        private readonly IntervalNode intervals;
        /// <summary>
        /// All indexed paths in source order.
        /// </summary>
        internal IReadOnlyList<CodeSyntaxPath> Paths { get; }
        /// <summary>
        /// Parent-qualified path keys occurring more than once in this source version.
        /// </summary>
        internal IReadOnlySet<string> DuplicatePathKeys { get; }

        /// <summary>
        /// Initializes one immutable path index.
        /// </summary>
        /// <param name="paths">Paths indexed in source order.</param>
        internal CodeSyntaxPathIndex(IReadOnlyList<CodeSyntaxPath> paths)
        {
            Paths = paths ?? [];
            DuplicatePathKeys = Paths
                .GroupBy(path => path.PathKey, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);
            intervals = IntervalNode.Create(Paths);
        }

        /// <summary>
        /// Returns indexed paths containing one complete source range.
        /// </summary>
        /// <param name="range">Complete source range that returned paths must contain.</param>
        /// <returns>All containing paths discovered by the interval hierarchy.</returns>
        internal IReadOnlyList<CodeSyntaxPath> FindContaining(CodeSourceSpan range)
        {
            var matches = new List<CodeSyntaxPath>();
            intervals?.AddContaining(range, matches);
            return matches;
        }

        /// <summary>
        /// Balanced interval node for logarithmic containing-path lookup.
        /// </summary>
        private sealed class IntervalNode
        {
            /// <summary>
            /// Median source point dividing left, crossing, and right intervals.
            /// </summary>
            private readonly CodeSourcePosition center;
            /// <summary>
            /// Paths whose ranges include <see cref="center"/>.
            /// </summary>
            private readonly IReadOnlyList<CodeSyntaxPath> crossing;
            /// <summary>
            /// Child containing paths that end before <see cref="center"/>.
            /// </summary>
            private readonly IntervalNode left;
            /// <summary>
            /// Child containing paths that begin after <see cref="center"/>.
            /// </summary>
            private readonly IntervalNode right;

            /// <summary>
            /// Initializes one immutable interval node.
            /// </summary>
            /// <param name="center">Median source point for this partition.</param>
            /// <param name="crossing">Paths whose ranges include the median point.</param>
            /// <param name="left">Intervals ending before the median point.</param>
            /// <param name="right">Intervals beginning after the median point.</param>
            private IntervalNode(
                CodeSourcePosition center,
                IReadOnlyList<CodeSyntaxPath> crossing,
                IntervalNode left,
                IntervalNode right)
            {
                this.center = center;
                this.crossing = crossing;
                this.left = left;
                this.right = right;
            }

            /// <summary>
            /// Builds one balanced interval hierarchy.
            /// </summary>
            /// <param name="paths">Paths to partition by their source ranges.</param>
            /// <returns>The hierarchy root, or <see langword="null"/> when no paths exist.</returns>
            internal static IntervalNode Create(
                IReadOnlyList<CodeSyntaxPath> paths)
            {
                if (paths is not { Count: > 0 }) return null;
                var orderedStarts = paths
                    .Select(path => path.Range.Start)
                    .Order()
                    .ToList();
                var center = orderedStarts[orderedStarts.Count / 2];
                var left = new List<CodeSyntaxPath>();
                var crossing = new List<CodeSyntaxPath>();
                var right = new List<CodeSyntaxPath>();
                foreach (var path in paths) {
                    if (path.Range.End < center) left.Add(path);
                    else if (path.Range.Start > center) right.Add(path);
                    else crossing.Add(path);
                }
                return new IntervalNode(
                    center,
                    crossing,
                    Create(left),
                    Create(right));
            }

            /// <summary>
            /// Adds every indexed interval containing the complete query range.
            /// </summary>
            /// <param name="range">Complete source range that results must contain.</param>
            /// <param name="matches">Destination receiving matching paths.</param>
            internal void AddContaining(
                CodeSourceSpan range,
                ICollection<CodeSyntaxPath> matches)
            {
                foreach (var path in crossing) {
                    if (path.Range.Contains(range)) matches.Add(path);
                }
                if (range.End < center) left?.AddContaining(range, matches);
                else if (range.Start > center) right?.AddContaining(range, matches);
            }
        }
    }

    /// <summary>
    /// Semantic-owner and syntax-path indexes built by one Tree-sitter traversal.
    /// </summary>
    /// <param name="SemanticOwners">Semantic scope owners.</param>
    /// <param name="SyntaxPaths">All safe composite syntax paths.</param>
    internal sealed record CodeSyntaxIndex(
        CodeSyntaxPathIndex SemanticOwners,
        CodeSyntaxPathIndex SyntaxPaths);

    /// <summary>
    /// Cross-version map of uniquely aligned syntax paths.
    /// </summary>
    internal sealed class CodeSyntaxPathAlignment
    {
        /// <summary>
        /// Before-side path index.
        /// </summary>
        private readonly CodeSyntaxPathIndex before;
        /// <summary>
        /// After-side path index.
        /// </summary>
        private readonly CodeSyntaxPathIndex after;
        /// <summary>
        /// Shared alignment key by before-side path occurrence.
        /// </summary>
        private readonly IReadOnlyDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> beforeKeys;
        /// <summary>
        /// Shared alignment key by after-side path occurrence.
        /// </summary>
        private readonly IReadOnlyDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> afterKeys;
        /// <summary>
        /// Path keys invalidated by sibling reordering.
        /// </summary>
        private readonly IReadOnlySet<string> reorderedKeys;

        /// <summary>
        /// Initializes one immutable path alignment.
        /// </summary>
        /// <param name="beforeKeys">Aligned keys by before-side path occurrence.</param>
        /// <param name="afterKeys">Aligned keys by after-side path occurrence.</param>
        /// <param name="before">Indexed before-side paths.</param>
        /// <param name="after">Indexed after-side paths.</param>
        /// <param name="reorderedKeys">Paths made unsafe by reordered siblings.</param>
        internal CodeSyntaxPathAlignment(
            IReadOnlyDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> beforeKeys,
            IReadOnlyDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> afterKeys,
            CodeSyntaxPathIndex before,
            CodeSyntaxPathIndex after,
            IReadOnlySet<string> reorderedKeys)
        {
            this.before = before ?? new CodeSyntaxPathIndex([]);
            this.after = after ?? new CodeSyntaxPathIndex([]);
            this.beforeKeys = beforeKeys
                ?? new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                    ReferenceEqualityComparer.Instance);
            this.afterKeys = afterKeys
                ?? new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                    ReferenceEqualityComparer.Instance);
            this.reorderedKeys = reorderedKeys ?? new HashSet<string>(StringComparer.Ordinal);
        }

        /// <summary>
        /// Returns the deepest aligned path containing one before-side range.
        /// </summary>
        /// <param name="range">Exact occurrence range.</param>
        /// <returns>Shared path key, or <see langword="null"/>.</returns>
        internal string FindBeforeKey(CodeSourceSpan? range) =>
            FindKey(range, useBefore: true);

        /// <summary>
        /// Returns the deepest aligned path containing one after-side range.
        /// </summary>
        /// <param name="range">Exact occurrence range.</param>
        /// <returns>Shared path key, or <see langword="null"/>.</returns>
        internal string FindAfterKey(CodeSourceSpan? range) =>
            FindKey(range, useBefore: false);

        /// <summary>
        /// Resolves one occurrence to its nearest uniquely aligned path.
        /// </summary>
        /// <param name="range">Exact occurrence range.</param>
        /// <param name="useBefore">Whether to query the before-side index.</param>
        /// <returns>Shared path key, or <see langword="null"/> when alignment is unavailable or unsafe.</returns>
        private string FindKey(CodeSourceSpan? range, bool useBefore)
        {
            if (range is null) return null;
            var localIndex = useBefore ? before : after;
            var localKeys = useBefore ? beforeKeys : afterKeys;
            var requiresDiscriminator = false;
            foreach (var path in localIndex
                .FindContaining(range.Value)
                .OrderByDescending(candidate => candidate.Depth)
                .ThenBy(candidate => candidate.PathKey, StringComparer.Ordinal)) {
                if (localKeys.TryGetValue(path, out var aligned)
                    && (!requiresDiscriminator
                        || aligned.IsDiscriminated)) {
                    return aligned.Key;
                }
                if (reorderedKeys.Contains(path.PathKey)) return null;
                if (before.DuplicatePathKeys.Contains(path.PathKey)
                    || after.DuplicatePathKeys.Contains(path.PathKey)) {
                    requiresDiscriminator = true;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Semantic-owner and syntax-path alignment for one source transition.
    /// </summary>
    /// <param name="SemanticOwners">Uniquely aligned semantic scope owners.</param>
    /// <param name="SyntaxPaths">Uniquely aligned composite syntax paths.</param>
    internal sealed record CodeSyntaxAlignment(
        CodeSyntaxPathAlignment SemanticOwners,
        CodeSyntaxPathAlignment SyntaxPaths);

    /// <summary>
    /// Shared parser-recovery safety checks for syntax-derived evidence.
    /// </summary>
    internal static class CodeSyntaxSafety
    {
        /// <summary>
        /// Returns whether one syntax node represents parser recovery rather than authored syntax.
        /// </summary>
        /// <param name="node">Syntax node to inspect.</param>
        /// <returns><see langword="true"/> for parser error or missing-token nodes.</returns>
        internal static bool IsParserRecoveryNode(CodeSyntaxNode node)
        {
            if (node?.Category is CodeSyntaxCategory.Error) return true;
            var token = node?.Type;
            return string.Equals(token, "ERROR", StringComparison.OrdinalIgnoreCase)
                || token?.StartsWith("MISSING", StringComparison.OrdinalIgnoreCase) == true;
        }
    }

    /// <summary>
    /// Generic semantic-owner and syntax-path discovery over parsed syntax.
    /// </summary>
    internal static class CodeSyntaxIdentities
    {
        /// <summary>
        /// Separates one parent-qualified path from its response-local discriminator proof.
        /// </summary>
        internal const char DiscriminatorSeparator = '\u001c';
        /// <summary>
        /// Separates a parser field role from one optional semantic identity.
        /// </summary>
        internal const char RoleIdentitySeparator = '\u001d';
        /// <summary>
        /// Separates parent and child segments in one syntax path.
        /// </summary>
        internal const char PathSeparator = '\u001e';
        /// <summary>
        /// Separates bounded discriminator components before hashing.
        /// </summary>
        private const char DiscriminatorComponentSeparator = '\u001f';

        /// <summary>
        /// Describes one syntax node using its parser shape and direct semantic name.
        /// </summary>
        /// <param name="node">Syntax node to describe.</param>
        /// <returns>Stable identity and shape, or <see langword="null"/> for a missing node.</returns>
        internal static CodeSyntaxIdentity Describe(CodeSyntaxNode node)
        {
            if (node is null) return null;
            var name = SemanticName(node);
            var shape = $"{node.Category}:{node.Type}";
            return new CodeSyntaxIdentity(
                string.IsNullOrWhiteSpace(name)
                    ? null
                    : $"{shape}:{name.Trim()}",
                shape);
        }

        /// <summary>
        /// Aligns identities that are unique, shape-compatible, and source-order preserving.
        /// </summary>
        /// <param name="before">Ordered before-side identities.</param>
        /// <param name="after">Ordered after-side identities.</param>
        /// <returns>Unique matches and an explicit reorder signal.</returns>
        internal static CodeSyntaxIdentityAlignment AlignUnique(
            IReadOnlyList<CodeSyntaxIdentity> before,
            IReadOnlyList<CodeSyntaxIdentity> after)
        {
            var matches = MatchUnique(
                before,
                after,
                identity => identity?.Key,
                identity => identity?.Shape);
            var reordered = matches
                .Select(match => match.AfterIndex)
                .Zip(matches.Skip(1), (current, next) => current >= next.AfterIndex)
                .Any(value => value);
            return new CodeSyntaxIdentityAlignment(matches, reordered);
        }

        /// <summary>
        /// Builds semantic-owner and syntax-path indexes with one Tree-sitter traversal.
        /// </summary>
        /// <param name="syntax">Parsed source syntax.</param>
        /// <returns>All safe semantic and structural paths in source order.</returns>
        internal static CodeSyntaxIndex CreateIndex(CodeSyntaxTree syntax)
        {
            if (syntax?.Root is null
                || syntax.FallbackReason is not CodeParsingFallbackReason.None) {
                return new CodeSyntaxIndex(EmptyPathIndex(), EmptyPathIndex());
            }
            var nodes = new List<(CodeSyntaxNode Node, int Depth)>();
            var hasParserRecovery = false;
            foreach (var (node, depth) in CodeSyntaxTraversal.DepthFirst(syntax.Root)) {
                var isRecoveryNode = CodeSyntaxSafety.IsParserRecoveryNode(node);
                hasParserRecovery |= isRecoveryNode;
                if (!ReferenceEquals(node, syntax.Root)
                    && node.Children.Count > 0
                    && node.Category is not CodeSyntaxCategory.File
                    && node.Category is not CodeSyntaxCategory.Comment) {
                    nodes.Add((node, depth));
                }
            }
            if (hasParserRecovery) {
                // Recovery anywhere invalidates secondary cross-version identity; exact facts remain authoritative.
                return new CodeSyntaxIndex(EmptyPathIndex(), EmptyPathIndex());
            }
            var scopes = nodes
                .Where(item => item.Node.Category is CodeSyntaxCategory.Scope)
                .ToList();
            var hasIdentifiedOwners = scopes.Any(item =>
                Describe(item.Node)?.Key is not null
                || !string.IsNullOrWhiteSpace(
                    AssociatedSemanticName(item.Node)));
            return new CodeSyntaxIndex(
                CreatePathIndex(
                    scopes,
                    node => DescribeOwner(
                        node,
                        allowUnidentified: !hasIdentifiedOwners)),
                CreatePathIndex(
                    nodes,
                    DescribeStructure));
        }

        /// <summary>
        /// Builds semantic-owner and syntax-path maps for one source transition.
        /// </summary>
        /// <param name="before">Before-side syntax indexes.</param>
        /// <param name="after">After-side syntax indexes.</param>
        /// <returns>Ordered unique alignments, empty when identities are absent or reordered.</returns>
        internal static CodeSyntaxAlignment Align(
            CodeSyntaxIndex before,
            CodeSyntaxIndex after)
        {
            return new CodeSyntaxAlignment(
                AlignPaths(
                    before?.SemanticOwners,
                    after?.SemanticOwners),
                AlignPaths(
                    before?.SyntaxPaths,
                    after?.SyntaxPaths));
        }

        /// <summary>
        /// Builds one cross-version map for a single path family.
        /// </summary>
        private static CodeSyntaxPathAlignment AlignPaths(
            CodeSyntaxPathIndex before,
            CodeSyntaxPathIndex after)
        {
            if (before is null || after is null) return EmptyAlignment();
            var beforePaths = before.Paths;
            var afterPaths = after.Paths;
            var matches = MatchUnique(
                beforePaths,
                afterPaths,
                path => path?.PathKey,
                path => path?.Identity.Shape);
            var directlyReordered = ReorderedPathKeys(
                beforePaths,
                matches);
            var parentPaths = beforePaths
                .Concat(afterPaths)
                .GroupBy(path => path.PathKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().ParentPathKey,
                    StringComparer.Ordinal);
            var reordered = beforePaths
                .Select(path => path.PathKey)
                .Concat(afterPaths.Select(path => path.PathKey))
                .Where(path => HasReorderedAncestor(
                    path,
                    directlyReordered,
                    parentPaths))
                .ToHashSet(StringComparer.Ordinal);
            var beforeKeys = new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                ReferenceEqualityComparer.Instance);
            var afterKeys = new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                ReferenceEqualityComparer.Instance);
            foreach (var match in matches.Where(match => !reordered.Contains(
                beforePaths[match.BeforeIndex].PathKey))) {
                var beforePath = beforePaths[match.BeforeIndex];
                var afterPath = afterPaths[match.AfterIndex];
                var aligned = new CodeSyntaxPathMatch(
                    beforePath.PathKey,
                    IsDiscriminated: false);
                beforeKeys[beforePath] = aligned;
                afterKeys[afterPath] = aligned;
            }
            AddDiscriminatorAlignments(
                beforePaths,
                afterPaths,
                beforeKeys,
                afterKeys);
            return new CodeSyntaxPathAlignment(
                beforeKeys,
                afterKeys,
                before,
                after,
                reordered);
        }

        /// <summary>
        /// Adds one-to-one duplicate-path alignment through unique shared scalar atoms or composites.
        /// </summary>
        /// <param name="before">Before-side paths.</param>
        /// <param name="after">After-side paths.</param>
        /// <param name="beforeKeys">Destination alignment keys for before-side occurrences.</param>
        /// <param name="afterKeys">Destination alignment keys for after-side occurrences.</param>
        private static void AddDiscriminatorAlignments(
            IReadOnlyList<CodeSyntaxPath> before,
            IReadOnlyList<CodeSyntaxPath> after,
            IDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> beforeKeys,
            IDictionary<CodeSyntaxPath, CodeSyntaxPathMatch> afterKeys)
        {
            var beforeGroups = before
                .Where(path => !beforeKeys.ContainsKey(path))
                .GroupBy(path => path.PathKey, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var afterGroups = after
                .Where(path => !afterKeys.ContainsKey(path))
                .GroupBy(path => path.PathKey, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            foreach (var pathKey in beforeGroups.Keys
                .Intersect(afterGroups.Keys, StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)) {
                var beforeByDiscriminator = UniquePathsByDiscriminator(beforeGroups[pathKey]);
                var afterByDiscriminator = UniquePathsByDiscriminator(afterGroups[pathKey]);
                var proposals = beforeByDiscriminator.Keys
                    .Intersect(afterByDiscriminator.Keys, StringComparer.Ordinal)
                    .Select(discriminator => (
                        Discriminator: discriminator,
                        Before: beforeByDiscriminator[discriminator],
                        After: afterByDiscriminator[discriminator]))
                    .Where(item => string.Equals(
                        item.Before.Identity.Shape,
                        item.After.Identity.Shape,
                        StringComparison.Ordinal))
                    .ToList();
                proposals.AddRange(CompositeDiscriminatorProposals(
                    beforeGroups[pathKey],
                    afterGroups[pathKey]));
                var uniqueAfterByBefore = proposals
                    .GroupBy(item => item.Before)
                    .Where(group => group.Select(item => item.After).Distinct().Count() == 1)
                    .ToDictionary(group => group.Key, group => group.First().After);
                var uniqueBeforeByAfter = proposals
                    .GroupBy(item => item.After)
                    .Where(group => group.Select(item => item.Before).Distinct().Count() == 1)
                    .ToDictionary(group => group.Key, group => group.First().Before);
                foreach (var pair in proposals
                    .GroupBy(item => (item.Before, item.After))
                    .Select(group => new {
                        group.Key.Before,
                        group.Key.After,
                        Discriminator = group
                            .Select(item => item.Discriminator)
                            .OrderBy(value => value, StringComparer.Ordinal)
                            .First()
                    })
                    .Where(item =>
                        uniqueAfterByBefore.GetValueOrDefault(item.Before) == item.After
                        && uniqueBeforeByAfter.GetValueOrDefault(item.After) == item.Before)) {
                    var aligned = new CodeSyntaxPathMatch(
                        $"{pathKey}{DiscriminatorSeparator}{pair.Discriminator}",
                        IsDiscriminated: true);
                    beforeKeys[pair.Before] = aligned;
                    afterKeys[pair.After] = aligned;
                }
            }
        }

        /// <summary>
        /// Proposes one-to-one matches through combinations of shared nested scalar atoms.
        /// </summary>
        /// <param name="before">Before-side duplicate path group.</param>
        /// <param name="after">After-side duplicate path group.</param>
        /// <returns>Shape-compatible composite discriminator proposals.</returns>
        private static IReadOnlyList<(
            string Discriminator,
            CodeSyntaxPath Before,
            CodeSyntaxPath After)> CompositeDiscriminatorProposals(
            IReadOnlyList<CodeSyntaxPath> before,
            IReadOnlyList<CodeSyntaxPath> after)
        {
            // Only complete shared fingerprints participate; never widen this to partial or many-to-many similarity.
            var sharedAtoms = (before ?? [])
                .SelectMany(path => path.DiscriminatorKeys)
                .Intersect(
                    (after ?? []).SelectMany(path => path.DiscriminatorKeys),
                    StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal);
            var beforeByComposite = UniquePathsByComposite(
                before,
                sharedAtoms);
            var afterByComposite = UniquePathsByComposite(
                after,
                sharedAtoms);
            return [.. beforeByComposite.Keys
                .Intersect(afterByComposite.Keys, StringComparer.Ordinal)
                .Select(discriminator => (
                    Discriminator: discriminator,
                    Before: beforeByComposite[discriminator],
                    After: afterByComposite[discriminator]))
                .Where(item => string.Equals(
                    item.Before.Identity.Shape,
                    item.After.Identity.Shape,
                    StringComparison.Ordinal))];
        }

        /// <summary>
        /// Indexes discriminator values that occur on exactly one path in one sibling group.
        /// </summary>
        /// <param name="paths">Paths sharing one parent-qualified identity.</param>
        /// <returns>Unique path by discriminator identity.</returns>
        private static IReadOnlyDictionary<string, CodeSyntaxPath> UniquePathsByDiscriminator(
            IReadOnlyList<CodeSyntaxPath> paths) =>
            (paths ?? [])
                .SelectMany(path => path.DiscriminatorKeys.Select(discriminator => (
                    Discriminator: discriminator,
                    Path: path)))
                .GroupBy(item => item.Discriminator, StringComparer.Ordinal)
                .Where(group => group.Select(item => item.Path).Distinct().Count() == 1)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Path,
                    StringComparer.Ordinal);

        /// <summary>
        /// Indexes unique combinations of at least two atoms shared by both source versions.
        /// </summary>
        /// <param name="paths">Paths sharing one parent-qualified identity.</param>
        /// <param name="sharedAtoms">Atoms observed in both source versions.</param>
        /// <returns>Unique path by composite fingerprint.</returns>
        private static IReadOnlyDictionary<string, CodeSyntaxPath> UniquePathsByComposite(
            IReadOnlyList<CodeSyntaxPath> paths,
            IReadOnlySet<string> sharedAtoms) =>
            (paths ?? [])
                .Select(path => (
                    Path: path,
                    Atoms: path.DiscriminatorKeys
                        .Where(sharedAtoms.Contains)
                        .OrderBy(value => value, StringComparer.Ordinal)
                        .ToList()))
                .Where(item => item.Atoms.Count >= 2)
                .Select(item => (
                    item.Path,
                    Signature: $"c:{DiscriminatorDigest([.. item.Atoms])}"))
                .GroupBy(item => item.Signature, StringComparer.Ordinal)
                .Where(group => group.Select(item => item.Path).Distinct().Count() == 1)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Path,
                    StringComparer.Ordinal);

        /// <summary>
        /// Creates one path index from ordered composite syntax.
        /// </summary>
        private static CodeSyntaxPathIndex CreatePathIndex(
            IReadOnlyList<(CodeSyntaxNode Node, int Depth)> nodes,
            Func<CodeSyntaxNode, CodeSyntaxIdentity> describe)
        {
            var entries = new List<(CodeSyntaxNode Node, CodeSyntaxPath Path)>();
            var parents = new List<(int Depth, string PathKey)>();
            foreach (var (Node, Depth) in nodes ?? []) {
                while (parents.Count > 0
                    && parents[^1].Depth >= Depth) {
                    parents.RemoveAt(parents.Count - 1);
                }
                var identity = describe(Node);
                if (identity?.Key is null) continue;
                var parentPath = parents.LastOrDefault().PathKey;
                var pathKey = parentPath is null
                    ? identity.Key
                    : $"{parentPath}{PathSeparator}{identity.Key}";
                entries.Add((
                    Node,
                    new CodeSyntaxPath(
                        identity,
                        CodeSyntaxRanges.FromNode(Node),
                        Depth,
                        pathKey,
                        parentPath,
                        [])));
                parents.Add((Depth, pathKey));
            }
            var duplicateKeys = entries
                .GroupBy(entry => entry.Path.PathKey, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);
            var paths = entries
                .Select(entry => duplicateKeys.Contains(entry.Path.PathKey)
                    && !duplicateKeys.Contains(entry.Path.ParentPathKey)
                        ? entry.Path with {
                            DiscriminatorKeys = StableDiscriminatorKeys(entry.Node)
                        }
                        : entry.Path)
                .ToList();
            return new CodeSyntaxPathIndex(paths);
        }

        /// <summary>
        /// Returns hashed labelled-scalar atoms from one duplicate structural subtree.
        /// </summary>
        /// <param name="node">Composite syntax node whose local fields are inspected.</param>
        /// <returns>Sorted fixed-size atoms preserving nested structure and multiplicity.</returns>
        private static IReadOnlyList<string> StableDiscriminatorKeys(CodeSyntaxNode node)
        {
            var atoms = new List<string>();
            CollectDiscriminatorKeys(
                node,
                DiscriminatorDigest(node.Type),
                atoms);
            return [.. atoms
                .GroupBy(atom => atom, StringComparer.Ordinal)
                .Select(group => $"{group.Key}:{group.Count()}")
                .OrderBy(value => value, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Collects labelled scalar atoms from one nested structural subtree.
        /// </summary>
        /// <param name="node">Current structural node.</param>
        /// <param name="pathDigest">Digest of the relative structural path.</param>
        /// <param name="atoms">Destination atomic discriminator list.</param>
        private static void CollectDiscriminatorKeys(
            CodeSyntaxNode node,
            string pathDigest,
            ICollection<string> atoms)
        {
            if (node?.Children.Count <= 0) return;
            if (TryCreateDiscriminatorAtom(node, pathDigest, out var atom)) {
                atoms.Add(atom);
                return;
            }
            foreach (var child in node.Children) {
                if (child.Children.Count <= 0) continue;
                CollectDiscriminatorKeys(
                    child,
                    DiscriminatorDigest(
                        pathDigest,
                        child.FieldName,
                        child.Type,
                        SemanticName(child)),
                    atoms);
            }
        }

        /// <summary>
        /// Creates one hashed labelled-scalar atom without interpreting arbitrary expressions.
        /// </summary>
        /// <param name="node">Candidate field, property, or attribute relation.</param>
        /// <param name="pathDigest">Digest of the relation's relative structural path.</param>
        /// <param name="atom">Fixed-size atomic discriminator identity.</param>
        /// <returns><see langword="true"/> when the node exposes one safe scalar relation.</returns>
        private static bool TryCreateDiscriminatorAtom(
            CodeSyntaxNode node,
            string pathDigest,
            out string atom)
        {
            atom = null;
            var valueFields = node.Children
                .Where(child => string.Equals(
                    child.FieldName?.Trim(),
                    "value",
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            var isAttribute = string.Equals(
                node.Type,
                "Attribute",
                StringComparison.OrdinalIgnoreCase);
            if (valueFields.Count == 0 && !isAttribute) return false;
            var label = NormalizeDiscriminatorText(SemanticName(node));
            if (label is null && isAttribute) {
                var labels = node.Children
                    .Where(child => string.Equals(
                        child.Type,
                        "Name",
                        StringComparison.OrdinalIgnoreCase))
                    .Select(child => SingleScalarText(
                        child,
                        includeShape: false))
                    .Where(value => value is not null)
                    .Distinct(StringComparer.Ordinal)
                    .Take(2)
                    .ToList();
                label = labels.Count == 1 ? labels[0] : null;
            }
            if (label is null) return false;
            var values = new HashSet<string>(StringComparer.Ordinal);
            var valueNodes = valueFields.Count > 0
                ? valueFields
                : [.. node.Children
                    .Where(child => string.Equals(
                        child.Type,
                        "AttValue",
                        StringComparison.OrdinalIgnoreCase))];
            foreach (var child in valueNodes) {
                var value = SingleScalarText(child);
                if (value is not null) values.Add(value);
            }
            if (values.Count != 1) return false;
            atom = $"a:{DiscriminatorDigest(
                pathDigest,
                node.Type,
                label,
                values.Single())}";
            return true;
        }

        /// <summary>
        /// Returns one scalar value when a node contains exactly one meaningful scalar leaf.
        /// </summary>
        /// <param name="node">Leaf or transparent scalar wrapper.</param>
        /// <param name="includeShape">Whether to preserve the parser scalar type in the identity.</param>
        /// <returns>Normalized scalar identity, or <see langword="null"/>.</returns>
        private static string SingleScalarText(
            CodeSyntaxNode node,
            bool includeShape = true)
        {
            if (node is null) return null;
            if (string.Equals(
                    node.Type,
                    "string",
                    StringComparison.OrdinalIgnoreCase)) {
                foreach (var (candidateNode, _) in CodeSyntaxTraversal.DepthFirst(node)) {
                    if (CodeSyntaxSafety.IsParserRecoveryNode(candidateNode)) {
                        return null;
                    }
                }
                var value = NormalizeDiscriminatorText(node.Text);
                return value is null
                    ? null
                    : includeShape
                        ? $"{node.Type}:{value}"
                        : value;
            }
            if (string.Equals(
                    node.Type,
                    "AttValue",
                    StringComparison.OrdinalIgnoreCase)) {
                var value = NormalizeDiscriminatorText(node.Text);
                return value is null
                    ? null
                    : includeShape
                        ? $"{node.Type}:{value}"
                        : value;
            }
            var candidate = node;
            while (candidate.Children.Count == 1) {
                candidate = candidate.Children[0];
            }
            return candidate.Children.Count == 0
                ? ScalarIdentity(candidate, includeShape)
                : null;
        }

        /// <summary>
        /// Creates one normalized scalar identity with optional parser-type preservation.
        /// </summary>
        /// <param name="node">Scalar leaf node.</param>
        /// <param name="includeShape">Whether to include the parser token name.</param>
        /// <returns>Normalized scalar identity, or <see langword="null"/>.</returns>
        private static string ScalarIdentity(
            CodeSyntaxNode node,
            bool includeShape)
        {
            if (!IsDiscriminatorScalar(node)) return null;
            var value = NormalizeDiscriminatorText(node.Text);
            if (value is null) return null;
            return includeShape
                ? $"{node.Type}:{value}"
                : value;
        }

        /// <summary>
        /// Returns whether one leaf is a stable scalar rather than syntax punctuation or free-form text.
        /// </summary>
        /// <param name="node">Leaf syntax node.</param>
        /// <returns><see langword="true"/> for identifiers and parser-labelled scalar tokens.</returns>
        private static bool IsDiscriminatorScalar(CodeSyntaxNode node)
        {
            if (node?.Children.Count != 0
                || node.Category is CodeSyntaxCategory.Comment or CodeSyntaxCategory.Error) {
                return false;
            }
            if (node.IsIdentifier) return true;
            var token = node.Type?.ToLowerInvariant() ?? string.Empty;
            return token is "name"
                || token.Contains("scalar", StringComparison.Ordinal)
                || token.Contains("string", StringComparison.Ordinal)
                || token.Contains("number", StringComparison.Ordinal)
                || token.Contains("integer", StringComparison.Ordinal)
                || token.Contains("float", StringComparison.Ordinal)
                || token.Contains("boolean", StringComparison.Ordinal)
                || token.Contains("attvalue", StringComparison.Ordinal)
                || token is "true" or "false" or "null";
        }

        /// <summary>
        /// Normalizes one scalar label or value without interpreting its language or truncating content.
        /// </summary>
        /// <param name="value">Raw parser-backed scalar text.</param>
        /// <returns>Normalized text, or <see langword="null"/>.</returns>
        private static string NormalizeDiscriminatorText(string value)
        {
            value = value?.Trim();
            if (string.IsNullOrWhiteSpace(value)
                || value.Any(char.IsControl)) {
                return null;
            }
            if (value.Length >= 2
                && value[0] == value[^1]
                && value[0] is '"' or '\'') {
                value = value[1..^1].Trim();
            }
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>
        /// Creates one fixed-size discriminator digest from normalized components.
        /// </summary>
        /// <param name="parts">Structural, label, type, or scalar identity components.</param>
        /// <returns>SHA-256 hexadecimal digest.</returns>
        private static string DiscriminatorDigest(params string[] parts) =>
            HashUtils.GetSha256Hex(string.Join(
                DiscriminatorComponentSeparator,
                (parts ?? []).Select(part => part ?? string.Empty)));

        /// <summary>
        /// Describes one composite node through parser role, shape, and optional semantic name.
        /// </summary>
        private static CodeSyntaxIdentity DescribeStructure(CodeSyntaxNode node)
        {
            var identity = Describe(node);
            if (identity is null) return null;
            var field = node.FieldName;
            var role = string.IsNullOrWhiteSpace(field)
                ? identity.Shape
                : $"{field.Trim()}:{identity.Shape}";
            return identity with {
                Key = identity.Key is null
                    ? role
                    : $"{role}{RoleIdentitySeparator}{identity.Key}"
            };
        }

        /// <summary>
        /// Creates an empty immutable path index.
        /// </summary>
        private static CodeSyntaxPathIndex EmptyPathIndex() =>
            new([]);

        /// <summary>
        /// Creates an empty immutable cross-version path alignment.
        /// </summary>
        private static CodeSyntaxPathAlignment EmptyAlignment() =>
            new(
                new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                    ReferenceEqualityComparer.Instance),
                new Dictionary<CodeSyntaxPath, CodeSyntaxPathMatch>(
                    ReferenceEqualityComparer.Instance),
                EmptyPathIndex(),
                EmptyPathIndex(),
                new HashSet<string>(StringComparer.Ordinal));

        /// <summary>
        /// Describes a scope owner, including stable structural containers without direct names.
        /// </summary>
        private static CodeSyntaxIdentity DescribeOwner(
            CodeSyntaxNode node,
            bool allowUnidentified)
        {
            var identity = Describe(node);
            if (identity?.Key is not null) return identity;
            var associatedName = AssociatedSemanticName(node);
            if (string.IsNullOrWhiteSpace(associatedName)
                && !allowUnidentified) {
                return null;
            }
            return identity with {
                Key = string.IsNullOrWhiteSpace(associatedName)
                    ? $"{identity.Shape}:$anonymous"
                    : $"{identity.Shape}:{associatedName.Trim()}"
            };
        }

        /// <summary>
        /// Finds a semantic key on the syntax that owns one anonymous scope.
        /// </summary>
        private static string AssociatedSemanticName(CodeSyntaxNode node)
        {
            for (var parent = node?.Parent;
                parent is not null
                    && parent.Category is not CodeSyntaxCategory.Scope
                    && parent.Category is not CodeSyntaxCategory.File;
                parent = parent.Parent) {
                var name = SemanticName(parent);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            return null;
        }

        /// <summary>
        /// Finds matched sibling paths participating in a source-order inversion.
        /// </summary>
        private static IReadOnlySet<string> ReorderedPathKeys(
            IReadOnlyList<CodeSyntaxPath> before,
            IReadOnlyList<CodeSyntaxIdentityMatch> matches)
        {
            var reordered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var siblings in matches.GroupBy(match =>
                before[match.BeforeIndex].ParentPathKey,
                StringComparer.Ordinal)) {
                var ordered = siblings
                    .OrderBy(match => match.BeforeIndex)
                    .ToList();
                var maximumBefore = -1;
                for (var index = 0; index < ordered.Count; index++) {
                    if (ordered[index].AfterIndex < maximumBefore) {
                        reordered.Add(before[ordered[index].BeforeIndex].PathKey);
                    }
                    maximumBefore = Math.Max(
                        maximumBefore,
                        ordered[index].AfterIndex);
                }
                var minimumAfter = int.MaxValue;
                for (var index = ordered.Count - 1; index >= 0; index--) {
                    if (ordered[index].AfterIndex > minimumAfter) {
                        reordered.Add(before[ordered[index].BeforeIndex].PathKey);
                    }
                    minimumAfter = Math.Min(
                        minimumAfter,
                        ordered[index].AfterIndex);
                }
            }
            return reordered;
        }

        /// <summary>
        /// Returns whether an owner path or one of its semantic ancestors was reordered.
        /// </summary>
        private static bool HasReorderedAncestor(
            string path,
            IReadOnlySet<string> reordered,
            IReadOnlyDictionary<string, string> parentPaths)
        {
            var candidate = path;
            while (candidate is not null) {
                if (reordered.Contains(candidate)) return true;
                candidate = parentPaths.GetValueOrDefault(candidate);
            }
            return false;
        }

        /// <summary>
        /// Aligns unique semantic keys with compatible syntax shapes.
        /// </summary>
        private static IReadOnlyList<CodeSyntaxIdentityMatch> MatchUnique<T>(
            IReadOnlyList<T> before,
            IReadOnlyList<T> after,
            Func<T, string> keySelector,
            Func<T, string> shapeSelector)
        {
            var beforeUnique = UniqueIndices(before, keySelector);
            var afterUnique = UniqueIndices(after, keySelector);
            return [.. beforeUnique
                .Where(pair => afterUnique.TryGetValue(pair.Key, out var afterIndex)
                    && string.Equals(
                        shapeSelector(before[pair.Value]),
                        shapeSelector(after[afterIndex]),
                        StringComparison.Ordinal))
                .Select(pair => new CodeSyntaxIdentityMatch(
                    pair.Value,
                    afterUnique[pair.Key]))
                .OrderBy(match => match.BeforeIndex)];
        }

        /// <summary>
        /// Maps semantic keys occurring exactly once to their source-order indices.
        /// </summary>
        private static IReadOnlyDictionary<string, int> UniqueIndices<T>(
            IReadOnlyList<T> items,
            Func<T, string> keySelector) =>
            (items ?? [])
                .Select((item, index) => (
                    Key: keySelector(item),
                    Index: index))
                .Where(item => item.Key is not null)
                .GroupBy(item => item.Key, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(
                    group => group.Key,
                    group => group.Single().Index,
                    StringComparer.Ordinal);

        /// <summary>
        /// Returns one node's direct parser-backed semantic name.
        /// </summary>
        private static string SemanticName(CodeSyntaxNode node)
        {
            var name = DirectFieldText(node, "name");
            if (string.IsNullOrWhiteSpace(name)) {
                name = DirectFieldText(node, "key");
            }
            if (string.IsNullOrWhiteSpace(name)) {
                name = NormalizeDeclaratorName(
                    DirectFieldText(node, "declarator"));
            }
            if (string.IsNullOrWhiteSpace(name)
                && string.Equals(
                    node.Type,
                    "element",
                    StringComparison.OrdinalIgnoreCase)) {
                name = XmlElementName(node);
            }
            return name;
        }

        /// <summary>
        /// Reads an XML element name from its opening tag.
        /// </summary>
        private static string XmlElementName(CodeSyntaxNode element)
        {
            var openingTag = element.Children
                .FirstOrDefault(child =>
                    string.Equals(
                        child.Type,
                        "STag",
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        child.Type,
                        "EmptyElemTag",
                        StringComparison.OrdinalIgnoreCase));
            if (openingTag is null) return null;
            foreach (var (node, _) in CodeSyntaxTraversal.DepthFirst(openingTag)) {
                if (!ReferenceEquals(node, openingTag)
                    && node.Children.Count == 0
                    && string.Equals(
                        node.Type,
                        "Name",
                        StringComparison.OrdinalIgnoreCase)) {
                    return node.Text;
                }
            }
            return null;
        }

        /// <summary>
        /// Returns the source text of one direct semantic field.
        /// </summary>
        private static string DirectFieldText(
            CodeSyntaxNode node,
            string field)
        {
            foreach (var child in node.Children) {
                if (string.Equals(
                    child.FieldName,
                    field,
                    StringComparison.OrdinalIgnoreCase)) {
                    return child.Text;
                }
            }
            return null;
        }

        /// <summary>
        /// Removes signature and formatting details from a declaration's declarator text.
        /// </summary>
        private static string NormalizeDeclaratorName(string declarator)
        {
            if (string.IsNullOrWhiteSpace(declarator)) return null;
            var cut = new[] {
                declarator.IndexOf('('),
                declarator.IndexOf('['),
                declarator.IndexOf('=')
            }
                .Where(index => index >= 0)
                .DefaultIfEmpty(declarator.Length)
                .Min();
            var name = new string(
                [.. declarator[..cut].Where(character => !char.IsWhiteSpace(character))])
                .Trim();
            return name.Length == 0 ? null : name;
        }
    }

    /// <summary>
    /// Source-range queries over Compose's syntax-node view.
    /// </summary>
    internal static class CodeSyntaxRanges
    {
        /// <summary>
        /// Creates the source span occupied by one syntax node.
        /// </summary>
        /// <param name="node">Node whose source range is projected.</param>
        /// <returns>Node source slice.</returns>
        internal static CodeSourceSpan FromNode(CodeSyntaxNode node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new CodeSourceSpan(node.Start, node.End);
        }

        /// <summary>
        /// Converts a node's exclusive next-line end position into an inclusive source row.
        /// </summary>
        /// <param name="node">Node whose final occupied row is requested.</param>
        /// <returns>Inclusive one-based ending row.</returns>
        internal static int InclusiveEndRow(CodeSyntaxNode node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return node.End.Column == 1 && node.End.Row > node.Start.Row
                ? node.End.Row - 1
                : node.End.Row;
        }

        /// <summary>
        /// Selects maximal non-root nodes fully contained by a source slice.
        /// </summary>
        /// <param name="root">Root of the syntax tree to search.</param>
        /// <param name="range">Source slice that must contain selected nodes.</param>
        /// <param name="isSelectable">Optional filter; rejected nodes are traversed for selectable descendants.</param>
        /// <returns>Ordered maximal contained nodes.</returns>
        internal static IReadOnlyList<CodeSyntaxNode> SelectMaximalContainedNodes(
            CodeSyntaxNode root,
            CodeSourceSpan range,
            Func<CodeSyntaxNode, bool> isSelectable = null)
        {
            ArgumentNullException.ThrowIfNull(root);
            var nodes = new List<CodeSyntaxNode>();
            bool ShouldDescend(CodeSyntaxNode candidate)
            {
                var candidateRange = FromNode(candidate);
                return !candidateRange.IsEmpty
                    && range.Intersects(candidateRange)
                    && (ReferenceEquals(candidate, root)
                        || !range.Contains(candidateRange)
                        || !(isSelectable?.Invoke(candidate) ?? true));
            }
            foreach (var (node, _) in CodeSyntaxTraversal.DepthFirst(root, ShouldDescend)) {
                var nodeRange = FromNode(node);
                if (nodeRange.IsEmpty || !range.Intersects(nodeRange)) {
                    continue;
                }
                if (!ReferenceEquals(node, root)
                    && range.Contains(nodeRange)
                    && (isSelectable?.Invoke(node) ?? true)) {
                    nodes.Add(node);
                }
            }
            return nodes;
        }

        /// <summary>
        /// Selects maximal non-root nodes fully contained by inclusive source rows.
        /// </summary>
        /// <param name="root">Root of the syntax tree to search.</param>
        /// <param name="startLine">Inclusive one-based start line.</param>
        /// <param name="endLine">Inclusive one-based end line.</param>
        /// <param name="isSelectable">Optional filter; rejected nodes are traversed for selectable descendants.</param>
        /// <returns>Ordered maximal contained nodes.</returns>
        internal static IReadOnlyList<CodeSyntaxNode> SelectMaximalContainedNodes(
            CodeSyntaxNode root,
            int startLine,
            int endLine,
            Func<CodeSyntaxNode, bool> isSelectable = null)
        {
            ValidateLines(startLine, endLine);
            ArgumentNullException.ThrowIfNull(root);
            var nodes = new List<CodeSyntaxNode>();
            bool ShouldDescend(CodeSyntaxNode candidate)
            {
                var candidateStart = candidate.Start.Row;
                var candidateEnd = InclusiveEndRow(candidate);
                return candidateEnd >= startLine
                    && candidateStart <= endLine
                    && (ReferenceEquals(candidate, root)
                        || candidateStart < startLine
                        || candidateEnd > endLine
                        || !(isSelectable?.Invoke(candidate) ?? true));
            }
            foreach (var (node, _) in CodeSyntaxTraversal.DepthFirst(root, ShouldDescend)) {
                var nodeStart = node.Start.Row;
                var nodeEnd = InclusiveEndRow(node);
                if (nodeEnd < startLine || nodeStart > endLine) {
                    continue;
                }
                if (!ReferenceEquals(node, root)
                    && nodeStart >= startLine
                    && nodeEnd <= endLine
                    && (isSelectable?.Invoke(node) ?? true)) {
                    nodes.Add(node);
                }
            }
            return nodes;
        }

        /// <summary>
        /// Finds the deepest non-root node containing a complete source slice.
        /// </summary>
        /// <param name="root">Root of the syntax tree to search.</param>
        /// <param name="range">Source slice the result must contain.</param>
        /// <param name="isSelectable">Optional filter applied to containing nodes.</param>
        /// <returns>The first deepest containing node, or <see langword="null"/>.</returns>
        internal static CodeSyntaxNode FindSmallestContainingNode(
            CodeSyntaxNode root,
            CodeSourceSpan range,
            Func<CodeSyntaxNode, bool> isSelectable = null)
        {
            ArgumentNullException.ThrowIfNull(root);
            CodeSyntaxNode best = null;
            var bestDepth = -1;
            foreach (var (node, depth) in CodeSyntaxTraversal.DepthFirst(
                root,
                candidate => FromNode(candidate).Contains(range))) {
                var nodeRange = FromNode(node);
                if (!nodeRange.Contains(range)) {
                    continue;
                }
                if (!ReferenceEquals(node, root)
                    && depth > bestDepth
                    && (isSelectable?.Invoke(node) ?? true)) {
                    best = node;
                    bestDepth = depth;
                }
            }
            return best;
        }

        /// <summary>
        /// Selects the smallest local construct that begins with an exact issue location.
        /// </summary>
        /// <param name="root">Root of the issue source syntax tree.</param>
        /// <param name="range">Exact imported issue range.</param>
        /// <param name="exactNodes">Syntax nodes selected directly from the issue range.</param>
        /// <returns>
        /// One enclosing composite construct when it begins on the issue line; otherwise the exact issue nodes.
        /// </returns>
        internal static IReadOnlyList<CodeSyntaxNode> SelectIssueCorrelationNodes(
            CodeSyntaxNode root,
            CodeSourceSpan range,
            IReadOnlyList<CodeSyntaxNode> exactNodes)
        {
            ArgumentNullException.ThrowIfNull(root);
            var containingLeaf = (exactNodes ?? [])
                .FirstOrDefault(node => {
                    var nodeRange = FromNode(node);
                    return node.Children.Count == 0
                        && nodeRange.Contains(range)
                        && nodeRange.CompareTo(range) != 0;
                });
            var construct = FindSmallestContainingNode(
                root,
                range,
                node => node.Children.Count > 0
                    && node.Category is not CodeSyntaxCategory.File
                    && node.Start.Row == range.Start.Row);
            if (construct is not null
                && (containingLeaf is null
                    || containingLeaf.Start == range.Start)) {
                return [construct];
            }
            return containingLeaf is null
                ? exactNodes ?? []
                : [containingLeaf];
        }

        /// <summary>
        /// Returns whether an exact source point lies inside any selected syntax node.
        /// </summary>
        /// <param name="nodes">Candidate containing nodes.</param>
        /// <param name="point">Zero-width source point.</param>
        internal static bool ContainsPoint(
            IReadOnlyList<CodeSyntaxNode> nodes,
            CodeSourcePosition point)
        {
            var pointRange = new CodeSourceSpan(point, point);
            return (nodes ?? []).Any(node =>
                FromNode(node).Contains(pointRange));
        }

        /// <summary>
        /// Finds the deepest non-root node containing complete inclusive source rows.
        /// </summary>
        /// <param name="root">Root of the syntax tree to search.</param>
        /// <param name="startLine">Inclusive one-based start line.</param>
        /// <param name="endLine">Inclusive one-based end line.</param>
        /// <returns>The first deepest containing node, or <see langword="null"/>.</returns>
        internal static CodeSyntaxNode FindSmallestContainingNode(
            CodeSyntaxNode root,
            int startLine,
            int endLine)
        {
            ValidateLines(startLine, endLine);
            ArgumentNullException.ThrowIfNull(root);
            CodeSyntaxNode best = null;
            var bestDepth = -1;
            foreach (var (node, depth) in CodeSyntaxTraversal.DepthFirst(
                root,
                candidate => candidate.Start.Row <= startLine
                    && InclusiveEndRow(candidate) >= endLine)) {
                if (node.Start.Row > startLine
                    || InclusiveEndRow(node) < endLine) {
                    continue;
                }
                if (!ReferenceEquals(node, root)
                    && depth > bestDepth) {
                    best = node;
                    bestDepth = depth;
                }
            }
            return best;
        }

        /// <summary>
        /// Returns whether a source slice overlaps a non-empty syntax leaf.
        /// </summary>
        /// <param name="root">Root of the syntax tree to search.</param>
        /// <param name="range">Source slice tested against syntax leaves.</param>
        /// <returns><see langword="true"/> when a non-empty leaf overlaps the slice.</returns>
        internal static bool HasNonEmptyLeafOverlap(
            CodeSyntaxNode root,
            CodeSourceSpan range)
        {
            ArgumentNullException.ThrowIfNull(root);
            foreach (var (node, _) in CodeSyntaxTraversal.DepthFirst(
                root,
                candidate => {
                    var candidateRange = FromNode(candidate);
                    return !candidateRange.IsEmpty && range.Intersects(candidateRange);
                })) {
                var nodeRange = FromNode(node);
                if (nodeRange.IsEmpty || !range.Intersects(nodeRange)) {
                    continue;
                }
                if (node.Children.Count == 0
                    && !string.IsNullOrEmpty(node.Text)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns whether either set contains nodes from the same parsed file with intersecting source spans.
        /// </summary>
        /// <param name="left">First syntax-node selection.</param>
        /// <param name="right">Second syntax-node selection.</param>
        /// <returns><see langword="true"/> when any selected node ranges intersect.</returns>
        internal static bool HaveOverlappingNodes(
            IReadOnlyList<CodeSyntaxNode> left,
            IReadOnlyList<CodeSyntaxNode> right)
        {
            foreach (var leftNode in left ?? []) {
                var leftRange = FromNode(leftNode);
                foreach (var rightNode in right ?? []) {
                    if (ReferenceEquals(
                            RootOf(leftNode),
                            RootOf(rightNode))
                        && leftRange.Intersects(FromNode(rightNode))) {
                        return true;
                    }
                }
            }
            return false;
        }

        private static CodeSyntaxNode RootOf(CodeSyntaxNode node)
        {
            while (node?.Parent is not null) {
                node = node.Parent;
            }
            return node;
        }

        /// <summary>
        /// Validates one inclusive source-line range.
        /// </summary>
        /// <param name="startLine">Inclusive one-based start line.</param>
        /// <param name="endLine">Inclusive one-based end line.</param>
        private static void ValidateLines(
            int startLine,
            int endLine)
        {
            if (startLine <= 0 || endLine < startLine) {
                throw new ArgumentOutOfRangeException(
                    nameof(startLine),
                    "Syntax lines must define a positive inclusive range.");
            }
        }
    }

    /// <summary>
    /// Provides language-aware source syntax trees for structural analysis.
    /// </summary>
    internal static class CodeParsing
    {
        private static readonly ConcurrentDictionary<string, Lazy<Language>> loadedLanguages =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Parses an isolated snippet using optional path and language hints.
        /// </summary>
        /// <param name="path">Optional path used for language selection.</param>
        /// <param name="content">Snippet text to parse.</param>
        /// <param name="language">Language parser selected for the source.</param>
        /// <returns>The retained syntax tree.</returns>
        /// <remarks>
        /// This method does not write a temporary file. It creates a synthetic path for parser selection and delegates
        /// to <see cref="ParseFile"/>. Parse a complete source once with <see cref="ParseFile"/> when many ranges will
        /// share the resulting tree.
        /// </remarks>
        internal static CodeSyntaxTree ParseSnippet(
            string path,
            string content,
            CodeParserLanguage language = null)
        {
            var extension = Path.GetExtension(path ?? string.Empty);
            if (string.IsNullOrWhiteSpace(extension)) {
                extension = language?.GetFileExtensions()?.FirstOrDefault();
                extension = string.IsNullOrWhiteSpace(extension)
                    ? ".txt"
                    : $".{extension.TrimStart('.')}";
            }
            var snippetPath = Path.Combine(
                Directory.GetCurrentDirectory(),
                $"snippet{extension}");
            return ParseFile(
                snippetPath,
                content,
                language);
        }

        /// <summary>
        /// Parses source text into the best available syntax tree for structural analysis,
        /// falling back to line-oriented text nodes.
        /// </summary>
        /// <param name="path">File name or path used for language selection and source identity.</param>
        /// <param name="content">In-memory source text to parse.</param>
        /// <param name="language">Optional language override.</param>
        /// <returns>The retained language-specific or text syntax tree.</returns>
        /// <remarks>
        /// The returned tree preserves the source ranges needed to project changes and edit regions.
        /// Included files are not recursively materialized.
        /// </remarks>
        internal static CodeSyntaxTree ParseFile(
            string path,
            string content,
            CodeParserLanguage language = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(content);
            var fullPath = Path.GetFullPath(path);
            language = ResolveLanguage(
                fullPath,
                language,
                out var fallbackReason);
            if (fallbackReason is CodeParsingFallbackReason.None) {
                try {
                    return new CodeSyntaxTree(
                        fullPath,
                        ParseTreeSafely(content, language),
                        language,
                        fallbackReason);
                }
                catch (Exception exception) when (IsParserUnavailable(exception)) {
                    fallbackReason = CodeParsingFallbackReason.ParserUnavailable;
                }
            }
            return new CodeSyntaxTree(
                fullPath,
                CodeSyntaxNode.CreateTextTree(content),
                CodeParserLanguage.Text,
                fallbackReason);
        }

        /// <summary>
        /// Parses one source with the selected Tree-sitter grammar.
        /// </summary>
        private static CodeSyntaxNode ParseTreeSafely(
            string content,
            CodeParserLanguage language)
        {
            var key = language.LibraryPath is null
                ? language.TreeSitterId
                : $"{Path.GetFullPath(language.LibraryPath)}|{language.FunctionName}";
            var parserLanguage = loadedLanguages.GetOrAdd(
                key,
                _ => new Lazy<Language>(() =>
                    language.LibraryPath is null
                        ? new Language(language.TreeSitterId)
                        : new Language(
                            language.LibraryPath,
                            language.FunctionName),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            using var parser = new Parser(parserLanguage);
            var tree = parser.Parse(content)
                ?? throw new InvalidDataException(
                    $"Tree-sitter returned no syntax tree for `{language.Name}`.");
            return CodeSyntaxNode.FromTreeSitter(
                tree.RootNode,
                tree,
                content,
                new CodeSyntaxNode.CodeSyntaxSourceMap(content));
        }

        /// <summary>
        /// Identifies native grammar load failures that can use the text fallback.
        /// </summary>
        private static bool IsParserUnavailable(Exception exception) =>
            exception is DllNotFoundException
                or EntryPointNotFoundException
                or BadImageFormatException
                or FileNotFoundException;

        /// <summary>
        /// Resolves an available grammar or selects line-oriented text parsing.
        /// </summary>
        private static CodeParserLanguage ResolveLanguage(
            string path,
            CodeParserLanguage language,
            out CodeParsingFallbackReason fallbackReason)
        {
            if (language is null) {
                language = CodeParserLanguage.ByFileName(path)
                    ?? CodeParserRegistry.FindForPath(path)
                        .FirstOrDefault(candidate =>
                            candidate.Extensions.Contains(
                                Path.GetExtension(path),
                                StringComparer.OrdinalIgnoreCase));
            }
            var hasParser = !string.IsNullOrWhiteSpace(language?.TreeSitterId)
                || !string.IsNullOrWhiteSpace(language?.LibraryPath)
                    && !string.IsNullOrWhiteSpace(language.FunctionName);
            fallbackReason = language is null
                ? CodeParsingFallbackReason.UnrecognizedLanguage
                : (!hasParser || language.LibraryPath is not null
                    && Path.IsPathRooted(language.LibraryPath)
                    && !File.Exists(language.LibraryPath))
                        ? CodeParsingFallbackReason.ParserUnavailable
                        : CodeParsingFallbackReason.None;
            return fallbackReason is CodeParsingFallbackReason.None
                ? language
                : CodeParserLanguage.Text;
        }
    }
}
