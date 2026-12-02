////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      file_utils.cs
//
//  Abstract:
//      File utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using Compose.CodeAnalysis;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing file operations for Compose.
    /// </summary>
    public static class FileUtils
    {
        /// <summary>
        /// UTF-8 encoding without byte-order-mark (BOM).
        /// </summary>
        public static readonly Encoding UTF8WithoutBOM = new UTF8Encoding(false);

        /// <summary>
        /// File sharing mode used by Compose artifact reads so Windows writers can replace files.
        /// </summary>
        private const FileShare ArtifactReadShare = FileShare.ReadWrite | FileShare.Delete;

        /// <summary>
        /// Number of attempts used for transient atomic-write sharing failures.
        /// </summary>
        private const int AtomicWriteMaxAttempts = 5;

        /// <summary>
        /// Number of attempts used for transient recursive directory delete failures.
        /// </summary>
        private const int DirectoryDeleteMaxAttempts = 5;

        /// <summary>
        /// Base delay in milliseconds between atomic-write retry attempts.
        /// </summary>
        private const int AtomicWriteRetryDelayMilliseconds = 25;

        /// <summary>
        /// Base delay in milliseconds between recursive directory delete retry attempts.
        /// </summary>
        private const int DirectoryDeleteRetryDelayMilliseconds = 100;

        /// <summary>
        /// Represents the result of a file matching operation.
        /// </summary>
        public record FileSearchResult(IReadOnlyList<string> MatchedFiles,
            IReadOnlyList<string> NonExistentAbsolutePaths);

        /// <summary>
        /// Map for languages without a built-in parser, but which still
        /// need the correct markdown syntax.
        /// </summary>
        private static readonly Dictionary<string, string> ExtraLangNames =
            new(StringComparer.OrdinalIgnoreCase)
            {
                [".css"] = "css",
                [".htm"] = "html",
                [".html"] = "html",
                [".jsonl"] = "json",
                [".kt"] = "kotlin",
                [".md"] = "markdown",
                [".php"] = "php",
                [".rb"] = "ruby",
                [".sh"] = "bash",
                [".swift"] = "swift",
                [".txt"] = "plaintext",
            };

        /// <summary>
        /// Returns the file name from a given file path.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <param name="includeExtension">True, by default to include the file extension; otherwise, false.</param>
        /// <returns>The file name including the extension.</returns>
        public static string GetFileName(string filePath, bool includeExtension = true)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            // Normalize path separators to handle cross-platform differences.
            var normalizedPath = PathUtils.NormalizePathSeparators(filePath);
            return includeExtension
                ? Path.GetFileName(normalizedPath)
                : Path.GetFileNameWithoutExtension(normalizedPath);
        }

        /// <summary>
        /// Returns the file extension from a given file path.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <returns>The file extension.</returns>
        public static string GetFileExtension(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            return Path.GetExtension(filePath) ??
                throw new ArgumentException("Invalid file path.", nameof(filePath));
        }

        /// <summary>
        /// Returns the document file extensions for the specified language.
        /// </summary>
        /// <param name="language">The language to get extensions for.</param>
        /// <returns>A list of file extensions, or null if the language is not supported.</returns>
        public static List<string> GetFileExtensionsFromLanguage(CodeParserLanguage language)
        {
            return language.GetFileExtensions();
        }

        /// <summary>
        /// Returns the document file extensions from the specified string formatted
        /// as a comma-separated list of extensions.
        /// </summary>
        /// <param name="extensionsStr">Comma-separated list of extensions.</param>
        /// <returns>A set of file extensions, or null if the input is empty.</returns>
        public static HashSet<string> GetFileExtensionsFromString(string extensionsStr)
        {
            if (string.IsNullOrWhiteSpace(extensionsStr)) {
                return [];
            }
            var extensions = extensionsStr.Split(',')
                .Select(ext => ext.Trim().Replace("*", string.Empty))
                .Where(ext => !string.IsNullOrWhiteSpace(ext))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return extensions.Count > 0 ? extensions : null;
        }

        /// <summary>
        /// Reads the content of a file and returns it as a string.
        /// </summary>
        /// <param name="filePath">The path to the file to read.</param>
        /// <param name="encoding">The encoding to use.</param>
        /// <param name="utf8Strict">If true, enforces strict UTF-8 encoding.</param>
        /// <returns>The content of the file as a string.</returns>
        public static string ReadFile(string filePath, Encoding encoding = null, bool utf8Strict = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            if (!File.Exists(filePath)) {
                throw new FileNotFoundException($"File `{filePath}` was not found.");
            }
            try {
                Encoding useEncoding = encoding ?? Encoding.UTF8;
                if (utf8Strict) {
                    // Enforce strict UTF-8 decoding, throwing on invalid bytes.
                    useEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                }
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, ArtifactReadShare);
                using var reader = new StreamReader(stream, useEncoding, detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
            catch (DecoderFallbackException ex) {
                throw new IOException($"File `{filePath}` contains invalid UTF-8 bytes.", ex);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to read file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Reads at most the requested number of bytes from the end of a file.
        /// </summary>
        /// <param name="filePath">The path of the file to read.</param>
        /// <param name="maxBytes">Maximum number of trailing bytes to read.</param>
        /// <param name="truncated">Whether bytes before the returned tail were omitted.</param>
        /// <param name="encoding">The encoding used to decode the bounded tail.</param>
        /// <returns>The decoded trailing file content.</returns>
        public static string ReadFileTail(
            string filePath,
            int maxBytes,
            out bool truncated,
            Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes, nameof(maxBytes));
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                ArtifactReadShare);
            var start = Math.Max(0, stream.Length - maxBytes);
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[Math.Min(maxBytes, checked((int)(stream.Length - start)))];
            var read = stream.Read(buffer, 0, buffer.Length);
            truncated = start > 0;
            return (encoding ?? Encoding.UTF8).GetString(buffer, 0, read);
        }

        /// <summary>
        /// Reads the content of a file asynchronously and returns it as a string.
        /// </summary>
        /// <param name="filePath">The path to the file to read.</param>
        /// <param name="encoding">The encoding to use.</param>
        /// <param name="utf8Strict">If true, enforces strict UTF-8 encoding.</param>
        /// <returns>A task representing the asynchronous operation with the file content as a string.</returns>
        public static async Task<string> ReadFileAsync(string filePath, Encoding encoding = null, bool utf8Strict = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            if (!File.Exists(filePath)) {
                throw new FileNotFoundException($"File `{filePath}` was not found.");
            }
            try {
                Encoding useEncoding = encoding ?? Encoding.UTF8;
                if (utf8Strict) {
                    // Enforce strict UTF-8 decoding, throwing on invalid bytes.
                    useEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                }
                await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, ArtifactReadShare, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var reader = new StreamReader(stream, useEncoding, detectEncodingFromByteOrderMarks: true);
                return await reader.ReadToEndAsync();
            }
            catch (DecoderFallbackException ex) {
                throw new IOException($"File `{filePath}` contains invalid UTF-8 bytes.", ex);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to read file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Writes content to a file using the specified encoding.
        /// </summary>
        /// <param name="filePath">The path to the file to write.</param>
        /// <param name="content">The content to write to the file.</param>
        /// <param name="encoding">The encoding to use.</param>
        /// <remarks>If no encoding is specified, UTF-8 will be used.</remarks>
        public static void WriteFile(string filePath, string content, Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(content, nameof(content));
            try {
                string directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory)) {
                    Directory.CreateDirectory(directory);
                }
                File.WriteAllText(filePath, content, encoding ?? UTF8WithoutBOM);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to write file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Writes content to a file atomically.
        /// </summary>
        /// <remarks>
        /// Uses a sibling temp file and atomic rename to ensure that the
        /// file is either fully written or not modified at all.
        /// </remarks>
        internal static void WriteFileAtomic(string filePath, string content, Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(content, nameof(content));
            for (int attempt = 1; attempt <= AtomicWriteMaxAttempts; attempt++) {
                try {
                    string tempPath = GetAtomicTempFilePath(filePath);
                    CleanupAtomicTempFile(filePath);
                    WriteFile(tempPath, content, encoding);
                    File.Move(tempPath, filePath, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < AtomicWriteMaxAttempts && IsRetryableAtomicWriteException(ex)) {
                    CleanupAtomicTempFile(filePath);
                    Thread.Sleep(AtomicWriteRetryDelayMilliseconds * attempt);
                }
                catch (Exception ex) {
                    CleanupAtomicTempFile(filePath);
                    throw new IOException($"Failed to write file `{filePath}`.", ex);
                }
            }
        }

        /// <summary>
        /// Writes content to a file asynchronously using the specified encoding.
        /// </summary>
        /// <param name="filePath">The path to the file to write.</param>
        /// <param name="content">The content to write to the file.</param>
        /// <param name="encoding">The encoding to use.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        /// <remarks>If no encoding is specified, UTF-8 will be used.</remarks>
        public static async Task WriteFileAsync(string filePath, string content, Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(content, nameof(content));
            try {
                string directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory)) {
                    Directory.CreateDirectory(directory);
                }
                await File.WriteAllTextAsync(filePath, content, encoding ?? UTF8WithoutBOM);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to write file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Appends content to a file using the specified encoding.
        /// </summary>
        public static void AppendFile(string filePath, string content, Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(content, nameof(content));
            try {
                File.AppendAllText(filePath, content, encoding ?? UTF8WithoutBOM);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to append to file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Appends content to a file asynchronously using the specified encoding.
        /// </summary>
        public static async Task AppendFileAsync(string filePath, string content, Encoding encoding = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(content, nameof(content));
            try {
                await File.AppendAllTextAsync(filePath, content, encoding ?? UTF8WithoutBOM);
            }
            catch (Exception ex) {
                throw new IOException($"Failed to append to file `{filePath}`.", ex);
            }
        }

        /// <summary>
        /// Returns all files in the specified directory and its subdirectories.
        /// </summary>
        /// <param name="directory">The path to the directory to enumerate.</param>
        /// <param name="searchPattern">The search pattern to match files against.</param>
        /// <param name="recurseSubdirectories">Whether to recurse into subdirectories.</param>
        /// <param name="ignoreInaccessible">Whether to ignore inaccessible files and directories.</param>
        /// <param name="includeHidden">Whether to include hidden files.</param>
        /// <returns>An enumerable collection of file paths.</returns>
        public static IEnumerable<string> GetFiles(
            string directory,
            string searchPattern = "*.*",
            bool recurseSubdirectories = true,
            bool ignoreInaccessible = true,
            bool includeHidden = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory, nameof(directory));
            ArgumentNullException.ThrowIfNull(searchPattern, nameof(searchPattern));
            if (!Directory.Exists(directory)) {
                return [];
            }
            var opts = new EnumerationOptions {
                RecurseSubdirectories = recurseSubdirectories,
                IgnoreInaccessible = ignoreInaccessible,
                AttributesToSkip = FileAttributes.System | (includeHidden ? 0 : FileAttributes.Hidden)
            };
            var filePaths = Directory.EnumerateFiles(directory, searchPattern, opts);
            return includeHidden ? filePaths : filePaths.Where(path => !PathUtils.IsHidden(path));
        }

        /// <summary>
        /// Returns the files in the specified folder that match the provided glob include/exclude patterns.
        /// </summary>
        /// <param name="directory">The path to the directory to search.</param>
        /// <param name="includedPatterns">The glob patterns to include.</param>
        /// <param name="excludedPatterns">The glob patterns to exclude.</param>
        /// <remarks>
        /// Relative patterns are processed against <paramref name="directory"/>.
        /// Absolute patterns that start with <paramref name="directory"/> are converted to relative.
        /// Absolute patterns outside the root are ignored.
        /// </remarks>
        public static List<string> FindFiles(
            string directory,
            string[] includedPatterns,
            string[] excludedPatterns = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory, nameof(directory));
            ArgumentNullException.ThrowIfNull(includedPatterns, nameof(includedPatterns));
            if (!Directory.Exists(directory)) {
                return [];
            }
            var matcher = new Matcher();
            var relativeIncludes = PathUtils.GetRelativePaths(directory, includedPatterns);
            matcher.AddIncludePatterns(relativeIncludes);
            if (excludedPatterns is not null) {
                var relativeExcludes = PathUtils.GetRelativePaths(directory, excludedPatterns);
                matcher.AddExcludePatterns(relativeExcludes);
            }
            var directoryInfo = new DirectoryInfo(directory);
            var directoryInfoWrapper = new DirectoryInfoWrapper(directoryInfo);
            var result = matcher.Execute(directoryInfoWrapper);
            List<string> filePaths = [];
            foreach (var file in result.Files) {
                filePaths.Add(PathUtils.Normalize(Path.Combine(directory, file.Path)));
            }
            return filePaths;
        }

        /// <summary>
        /// Searches for a file or directory with the specified name starting at the
        /// specified or current directory and walking up its parent directories until
        /// the root directory is reached.
        /// </summary>
        /// <param name="name">The name of the file or directory to locate.</param>
        /// <param name="startingDirectory">Optional starting directory.</param>
        /// <param name="rootDirectory">Optional root directory.</param>
        /// <returns>The full path of the file or directory if found; otherwise, null.</returns>
        public static string FindFileOrDirectoryInAncestors(
            string name,
            string startingDirectory = null,
            string rootDirectory = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(name));
            var directory = string.IsNullOrWhiteSpace(startingDirectory)
                ? Directory.GetCurrentDirectory()
                : PathUtils.Normalize(startingDirectory);
            var rootPath = string.IsNullOrWhiteSpace(rootDirectory)
                ? null
                : PathUtils.Normalize(rootDirectory);
            while (!string.IsNullOrWhiteSpace(directory)) {
                var candidate = Path.Combine(directory, name);
                if (PathUtils.Exists(candidate)) {
                    return candidate;
                }
                // Check if we've reached the root directory.
                if (!string.IsNullOrWhiteSpace(rootPath)) {
                    var normalizedCurrent = PathUtils.Normalize(directory);
                    if (string.Equals(normalizedCurrent, rootPath, StringComparison.OrdinalIgnoreCase)) {
                        break;
                    }
                }
                var parent = Directory.GetParent(directory);
                directory = parent?.FullName;
            }
            return null;
        }

        /// <summary>
        /// Searches upward for a directory, then returns the path to a file inside it, if it exists.
        /// </summary>
        /// <param name="fileName">The name of the file to look for inside the directory.</param>
        /// <param name="directoryName">The directory name to search for.</param>
        /// <param name="startingDirectory">Optional starting directory.</param>
        /// <param name="rootDirectory">Optional root directory.</param>
        /// <returns>The full path to the file if found, otherwise null.</returns>
        public static string FindFileInAncestorDirectory(
            string fileName,
            string directoryName,
            string startingDirectory = null,
            string rootDirectory = null)
        {
            string directory = FindFileOrDirectoryInAncestors(directoryName, startingDirectory, rootDirectory);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)) {
                string filePath = Path.Combine(directory, fileName);
                if (File.Exists(filePath)) {
                    return filePath;
                }
            }
            return null;
        }

        /// <summary>
        /// Returns files that match the provided full absolute path patterns.
        /// </summary>
        /// <param name="includedPatterns">The patterns to match against absolute file paths.</param>
        /// <returns>A <see cref="FileSearchResult"/> containing the matching files.</returns>
        /// <remarks>
        /// Every pattern that is absolute and corresponds to an existing file is returned.
        /// </remarks>
        public static FileSearchResult FindExistingFilesFromAbsolutePaths(string[] includedPatterns)
        {
            ArgumentNullException.ThrowIfNull(includedPatterns, nameof(includedPatterns));
            var absoluteFiles = new List<string>();
            var nonExistingFiles = new List<string>();
            foreach (var pattern in includedPatterns) {
                if (Path.IsPathRooted(pattern)) {
                    if (pattern.Contains('*')) {
                        continue;
                    }
                    var normalizedPath = PathUtils.Normalize(pattern);
                    if (File.Exists(normalizedPath)) {
                        absoluteFiles.Add(normalizedPath);
                    }
                    else {
                        nonExistingFiles.Add(normalizedPath);
                    }
                }
            }
            return new FileSearchResult(absoluteFiles, nonExistingFiles);
        }

        /// <summary>
        /// Returns files that match the provided relative file patterns.
        /// </summary>
        /// <param name="root">The root directory to combine with relative patterns.</param>
        /// <param name="includedPatterns">The relative patterns to match against.</param>
        /// <returns>A <see cref="FileSearchResult"/> containing the matching files.</returns>
        /// <remarks>
        /// Every pattern, when combined with the specified root, that corresponds to an existing
        /// file is returned.
        /// </remarks>
        public static FileSearchResult FindExistingFilesFromRelativePaths(string root, string[] includedPatterns)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root, nameof(root));
            ArgumentNullException.ThrowIfNull(includedPatterns, nameof(includedPatterns));
            var matchedFiles = new List<string>();
            var nonExistingFiles = new List<string>();
            foreach (var pattern in includedPatterns) {
                var combinedPath = Path.Combine(root, pattern);
                if (combinedPath.Contains('*')) {
                    continue;
                }
                if (File.Exists(combinedPath)) {
                    matchedFiles.Add(PathUtils.Normalize(combinedPath));
                }
                else {
                    nonExistingFiles.Add(pattern);
                }
            }
            return new FileSearchResult(matchedFiles, nonExistingFiles);
        }

        /// <summary>
        /// Returns files matching the include (and optionally exclude) glob patterns
        /// across multiple root directories.
        /// </summary>
        /// <param name="rootPaths">A collection of root directories to search.</param>
        /// <param name="includedPatterns">Glob patterns to include.</param>
        /// <param name="excludedPatterns">Optional glob patterns to exclude.</param>
        /// <returns>A <see cref="FileSearchResult"/> containing the matching files.</returns>
        /// <remarks>
        /// Non-glob relative patterns are returned as-is if they exist.
        /// </remarks>
        public static FileSearchResult FindFilesForRelativeGlobs(IEnumerable<string> rootPaths,
            string[] includedPatterns, string[] excludedPatterns = null)
        {
            ArgumentNullException.ThrowIfNull(rootPaths, nameof(rootPaths));
            ArgumentNullException.ThrowIfNull(includedPatterns, nameof(includedPatterns));
            var combinedResults = new HashSet<string>();
            var nonExistentPaths = new HashSet<string>();
            foreach (var root in rootPaths) {
                if (!string.IsNullOrWhiteSpace(root)) {
                    var files = FindFiles(root, includedPatterns, excludedPatterns);
                    combinedResults.UnionWith(files);
                    var searchResult = FindExistingFilesFromRelativePaths(root, includedPatterns);
                    combinedResults.UnionWith(searchResult.MatchedFiles);
                    nonExistentPaths.UnionWith(searchResult.NonExistentAbsolutePaths);
                }
            }
            return new FileSearchResult([.. combinedResults], [.. nonExistentPaths]);
        }

        /// <summary>
        /// Returns files from absolute include and exclude patterns.
        /// </summary>
        /// <param name="includedPatterns">Absolute file paths or glob patterns of files to include.</param>
        /// <param name="excludedPatterns">Optional absolute file paths or glob patterns to exclude.</param>
        /// <returns>A <see cref="FileSearchResult"/> containing the matching files.</returns>
        /// <remarks>
        /// For include patterns containing glob wildcards, the directory part is used as the base,
        /// and matching files are returned as normalized absolute paths.
        /// Exclude patterns are processed similarly (for globs, they are converted to relative patterns
        /// against the base).
        /// Non-glob includes are returned as-is if they exist.
        /// </remarks>
        public static FileSearchResult FindFilesFromAbsoluteGlobs(
            string[] includedPatterns,
            string[] excludedPatterns = null)
        {
            ArgumentNullException.ThrowIfNull(includedPatterns, nameof(includedPatterns));
            // Process glob patterns, grouping by their base directory.
            var allMatches = new List<string>();
            var groupedGlobs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pattern in includedPatterns) {
                if (string.IsNullOrWhiteSpace(pattern)) {
                    continue;
                }
                string baseDir = "";
                string globPattern = pattern;
                var index = pattern.IndexOf('*');
                if (index != -1) {
                    baseDir = pattern[..index].TrimEnd(Path.DirectorySeparatorChar);
                    globPattern = pattern[index..];
                }
                if (!groupedGlobs.TryGetValue(baseDir, out var patterns)) {
                    patterns = [];
                    groupedGlobs[baseDir] = patterns;
                }
                patterns.Add(globPattern);
            }
            foreach (var (baseDir, globPatterns) in groupedGlobs) {
                if (!string.IsNullOrWhiteSpace(baseDir)) {
                    var files = FindFiles(baseDir, [.. globPatterns], excludedPatterns);
                    allMatches.AddRange(files);
                }
            }
            var searchResult = FindExistingFilesFromAbsolutePaths(includedPatterns);
            allMatches.AddRange(searchResult.MatchedFiles);
            return new FileSearchResult(allMatches, searchResult.NonExistentAbsolutePaths);
        }

        /// <summary>
        /// Deletes a directory tree, retrying transient file-lock and access-denied failures.
        /// </summary>
        /// <param name="directory">The directory to delete.</param>
        internal static void DeleteDirectoryWithRetry(string directory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory, nameof(directory));
            for (var attempt = 0; ; attempt++) {
                try {
                    Directory.Delete(directory, recursive: true);
                    return;
                }
                catch (Exception ex) when (attempt < DirectoryDeleteMaxAttempts - 1
                    && ex is IOException or UnauthorizedAccessException) {
                    Thread.Sleep(DirectoryDeleteRetryDelayMilliseconds * (attempt + 1));
                }
            }
        }

        /// <summary>
        /// Returns the document language for the specified file extension.
        /// </summary>
        /// <param name="extension">The file extension to check, such as ".cs".</param>
        /// <returns>The corresponding graph language, or null if not found.</returns>
        public static CodeParserLanguage GetLanguageFromFileExtension(string extension)
        {
            return CodeParserLanguage.ByExtension(extension);
        }

        /// <summary>
        /// Returns the language of the file based on its extension.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        public static string GetLanguageNameForFile(string filePath)
        {
            var extension = GetFileExtension(filePath).ToLowerInvariant();
            var lang = GetLanguageFromFileExtension(extension);
            return lang is not null
                ? lang.Identifier
                : ExtraLangNames.TryGetValue(extension, out var extraLangName) ? extraLangName : "";
        }

        /// <summary>
        /// Checks if the specified path is a header file.
        /// </summary>
        /// <param name="filePath">The file path to check.</param>
        /// <returns>True if the path is a header file, false otherwise.</returns>
        public static bool IsBlockHeaderFile(string filePath)
        {
            return filePath.EndsWith(".h", StringComparison.OrdinalIgnoreCase)
                || filePath.EndsWith(".hpp", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Checks if the specified path is a file with a supported language.
        /// </summary>
        /// <param name="filePath">The file path to check.</param>
        /// <returns>True if the path is a supported file, false otherwise.</returns>
        public static bool IsSupportedFile(string filePath)
        {
            try {
                if (string.IsNullOrWhiteSpace(filePath) ||
                    // Check for an empty path or invalid characters.
                    filePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                    // The file path must not end with directory separator.
                    filePath.EndsWith(Path.DirectorySeparatorChar) ||
                    filePath.EndsWith(Path.AltDirectorySeparatorChar)) {
                    return false;
                }
                // Check if the file path has a supported language extension.
                string extension = GetFileExtension(PathUtils.Normalize(filePath));
                var language = GetLanguageFromFileExtension(extension);
                return language != null;
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// Detects the encoding of a file by examining its byte-order-mark (BOM) and content.
        /// </summary>
        /// <param name="filePath">The path to the file to analyze.</param>
        /// <returns>The detected encoding: UTF-8, UTF-16 or Windows-1252.</returns>
        /// <remarks>Supports detection of UTF-8, UTF-16 and Windows-1252 encodings only.</remarks>
        public static Encoding DetectFileEncoding(string filePath)
        {
            if (File.Exists(filePath)) {
                // Register code pages for Windows-1252 support.
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                try {
                    byte[] bom = new byte[4];
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    int bomRead = fs.Read(bom, 0, 4);

                    if (bomRead >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
                        return new UTF8Encoding(true);
                    if (bomRead >= 2 && bom[0] == 0xFE && bom[1] == 0xFF)
                        return Encoding.BigEndianUnicode;
                    if (bomRead >= 2 && bom[0] == 0xFF && bom[1] == 0xFE)
                        return Encoding.Unicode;

                    // Windows-1252 has no BOM, only detected through content analysis.
                    // Using a size that covers most source files.
                    var sampleSize = 4096;
                    fs.Position = 0;
                    byte[] sample = new byte[Math.Min(sampleSize, fs.Length)];
                    int sampleRead = fs.Read(sample, 0, sample.Length);

                    if (sampleRead > 0) {
                        try {
                            var utf8Strict = new UTF8Encoding(false, true);
                            utf8Strict.GetString(sample);
                        }
                        catch (DecoderFallbackException) {
                            return Encoding.GetEncoding("windows-1252");
                        }
                    }
                }
                catch (Exception) {
                    // On error, default to UTF-8 without BOM.
                }
            }
            return UTF8WithoutBOM;
        }

        /// <summary>
        /// Returns the reserved sibling temp path used for atomic file replacement.
        /// </summary>
        private static string GetAtomicTempFilePath(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            return $"{filePath}.compose-tmp";
        }

        /// <summary>
        /// Returns true when an atomic-write failure may be caused by transient file sharing.
        /// </summary>
        private static bool IsRetryableAtomicWriteException(Exception ex)
        {
            return ex is IOException or UnauthorizedAccessException
                || ex.InnerException is IOException or UnauthorizedAccessException;
        }

        /// <summary>
        /// Best-effort cleanup for a stale atomic-write temp file.
        /// </summary>
        private static void CleanupAtomicTempFile(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            try {
                string tempPath = GetAtomicTempFilePath(filePath);
                if (File.Exists(tempPath)) {
                    File.Delete(tempPath);
                }
            }
            catch { }
        }

        /// <summary>
        /// Best-effort cleanup for multiple stale atomic-write temp files.
        /// </summary>
        internal static void CleanupAtomicTempFiles(IEnumerable<string> filePaths)
        {
            if (filePaths is null) {
                return;
            }
            foreach (var filePath in filePaths.Where(path => !string.IsNullOrWhiteSpace(path))) {
                CleanupAtomicTempFile(filePath);
            }
        }
    }
}