////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      path_utils.cs
//
//  Abstract:
//      Path utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing path operations for Compose.
    /// </summary>
    public static class PathUtils
    {
        /// <summary>
        /// Path comparison used for normalized Compose path aliases.
        /// </summary>
        public static StringComparer PathComparison =>
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        /// <summary>
        /// String comparison used for normalized Compose path aliases.
        /// </summary>
        public static StringComparison PathStringComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Returns the name of the specified directory.
        /// </summary>
        /// <param name="path">The path to the directory.</param>
        /// <returns>The name of the directory, or null if the path is invalid.</returns>
        public static string GetDirectoryName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return null;
            }
            var trimmed = path.TrimEnd('/', '\\');
            var lastSeparatorIndex = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            return lastSeparatorIndex >= 0 ? trimmed[(lastSeparatorIndex + 1)..] : trimmed;
        }

        /// <summary>
        /// Returns the directory path of the specified file.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <returns>The directory path of the file.</returns>
        public static string GetDirectoryPath(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            return Path.GetDirectoryName(filePath) ??
                throw new ArgumentException("Invalid file path.", nameof(filePath));
        }

        /// <summary>
        /// Returns the parent directory path of the specified file or directory path.
        /// </summary>
        /// <param name="path">The path to the file or directory.</param>
        /// <returns>The parent directory path, or null if there is no parent.</returns>
        public static string GetParentDirectoryPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return null;
            }
            // Normalize path separators for consistent processing.
            var normalizedPath = NormalizePathSeparators(path);
            var parent = Path.GetDirectoryName(normalizedPath);
            return string.IsNullOrWhiteSpace(parent) ? null : parent;
        }

        /// <summary>
        /// Returns the leading literal directory portion of <paramref name="glob"/> — the
        /// path segments before the first wildcard character (<c>*</c>, <c>?</c>, <c>[</c>,
        /// or <c>{</c>). Returns empty if the glob starts with a wildcard or has no
        /// directory portion.
        /// </summary>
        public static string GetLeadingLiteralGlobPath(string glob)
        {
            if (string.IsNullOrWhiteSpace(glob)) return string.Empty;
            var normalized = glob.Replace('\\', '/').TrimStart('/');
            int wildcardIdx = normalized.IndexOfAny(['*', '?', '[', '{']);
            if (wildcardIdx < 0) {
                int lastSlash = normalized.LastIndexOf('/');
                return lastSlash > 0 ? normalized[..lastSlash] : string.Empty;
            }
            int lastSlashBefore = wildcardIdx == 0
                ? -1
                : normalized.LastIndexOf('/', wildcardIdx - 1);
            return lastSlashBefore > 0 ? normalized[..lastSlashBefore] : string.Empty;
        }

        /// <summary>
        /// Enumerates all paths under the specified root directory in post-order.
        /// </summary>
        /// <remarks>
        /// Files are yielded before their containing directory; a directory is
        /// yielded only after all of its descendants have been yielded. This is
        /// useful for bottom-up processing.
        /// </remarks>
        public static IEnumerable<string> GetPathsPostOrder(
            string root, bool includeFiles = true, bool skipReparsePoints = true)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root, nameof(root));
            if (!Directory.Exists(root)) {
                yield break;
            }
            var stack = new Stack<(string Path, bool Visited)>();
            stack.Push((Normalize(root), false));
            while (stack.Count > 0) {
                var (current, visited) = stack.Pop();
                if (visited) {
                    // Post-order point for a directory.
                    yield return current;
                    continue;
                }
                if (File.Exists(current)) {
                    // Files are leaf nodes, so yield immediately.
                    if (includeFiles) {
                        yield return current;
                    }
                    continue;
                }
                if (!Directory.Exists(current)) {
                    continue;
                }
                try {
                    var attrs = File.GetAttributes(current);
                    if (skipReparsePoints && (attrs & FileAttributes.ReparsePoint) != 0) {
                        // Skip reparse points (e.g., symlinks, junctions).
                        continue;
                    }
                }
                catch {
                    continue;
                }
                stack.Push((current, true));
                IEnumerable<string> entries;
                try {
                    var opts = new EnumerationOptions {
                        RecurseSubdirectories = false,
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.System
                    };
                    entries = Directory.EnumerateFileSystemEntries(current, "*", opts);
                }
                catch {
                    continue;
                }
                var childDirs = new List<string>();
                var childFiles = new List<string>();
                foreach (var e in entries) {
                    if (Directory.Exists(e)) {
                        childDirs.Add(Normalize(e));
                    }
                    else if (File.Exists(e)) {
                        childFiles.Add(Normalize(e));
                    }
                }
                childFiles.Sort(StringComparer.OrdinalIgnoreCase);
                childDirs.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = childFiles.Count - 1; i >= 0; i--) {
                    stack.Push((childFiles[i], false));
                }
                for (int i = childDirs.Count - 1; i >= 0; i--) {
                    stack.Push((childDirs[i], false));
                }
            }
        }

        /// <summary>
        /// Returns the path inside the specified target root that mirrors
        /// the input path relative to the mirror root.
        /// </summary>
        /// <remarks>
        /// Other volumes are mapped under <c>__external__</c> using their drive or UNC identity.
        /// A local path beginning with that reserved directory is placed under
        /// <c>__external__/local</c> to keep the mappings distinct.
        /// </remarks>
        /// <param name="inputPath">The input path to mirror.</param>
        /// <param name="targetRoot">The target root directory.</param>
        /// <param name="mirrorRoot">The mirror root directory.</param>
        /// <param name="keepMirrorRootLeafSegment">If true, keeps the leaf segment of the mirror root in the mirrored path.</param>
        /// <returns>The mirrored path inside the target root.</returns>
        public static string GetMirroredPath(
            string inputPath,
            string targetRoot,
            string mirrorRoot,
            bool keepMirrorRootLeafSegment = false)
        {
            const string externalDirectory = "__external__";
            ArgumentException.ThrowIfNullOrWhiteSpace(inputPath, nameof(inputPath));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot, nameof(targetRoot));
            ArgumentException.ThrowIfNullOrWhiteSpace(mirrorRoot, nameof(mirrorRoot));
            // Normalize all the paths.
            var normalizedInputPath = Normalize(inputPath);
            var normalizedTargetRoot = Normalize(targetRoot);
            var normalizedMirrorRoot = Normalize(mirrorRoot);
            // Compute the relative path from mirror root to the input path.
            var relative = GetRelativePath(normalizedMirrorRoot, normalizedInputPath);
            bool externalVolume = false;
            if (IsOutsideRoot(relative)) {
                // The input path is not directly under the mirror root. Try to find a common ancestor.
                var commonAncestor = FindCommonAncestor(normalizedInputPath, normalizedMirrorRoot);
                if (commonAncestor is not null) {
                    // Update the mirror root to the common ancestor and recompute the relative path.
                    normalizedMirrorRoot = commonAncestor;
                    relative = GetRelativePath(normalizedMirrorRoot, normalizedInputPath);
                }
                else {
                    relative = Path.Combine(externalDirectory, GetVolumeRelativePath(normalizedInputPath));
                    externalVolume = true;
                }
            }
            if (!externalVolume) {
                if (keepMirrorRootLeafSegment) {
                    var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(normalizedMirrorRoot));
                    relative = Path.Combine(leaf, relative);
                }
                // Escape local names deterministically, regardless of file processing order.
                if (relative.Equals(externalDirectory, StringComparison.OrdinalIgnoreCase)
                    || relative.StartsWith(externalDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) {
                    relative = Path.Combine(externalDirectory, "local", relative);
                }
            }
            var mirrored = Path.Combine(normalizedTargetRoot, relative);
            if (IsOutsideRoot(relative) || IsOutsideRoot(GetRelativePath(normalizedTargetRoot, mirrored))) {
                throw new InvalidOperationException($"`{normalizedInputPath}` cannot be mirrored inside `{normalizedTargetRoot}`.");
            }
            return mirrored;
        }

        /// <summary>
        /// Returns a volume-qualified relative path for an absolute input on another volume.
        /// </summary>
        /// <param name="path">The normalized absolute input path.</param>
        /// <returns>A drive, UNC, or filesystem-safe volume identity followed by the volume-relative path.</returns>
        private static string GetVolumeRelativePath(string path)
        {
            var root = Path.GetPathRoot(path);
            string volume;
            if (root.Length == 3 && root[1] == ':') {
                volume = $"drive-{char.ToUpperInvariant(root[0])}";
            }
            else if (root.StartsWith(@"\\", StringComparison.Ordinal)
                && !root.StartsWith(@"\\?\", StringComparison.Ordinal)
                && !root.StartsWith(@"\\.\", StringComparison.Ordinal)) {
                var parts = Split(root);
                volume = Path.Combine("unc", parts[0].ToLowerInvariant(), parts[1].ToLowerInvariant());
            }
            else {
                // Device and extended-length volume roots may contain invalid filename characters.
                volume = "volume-" + HashUtils.GetSha256Hex(root.ToUpperInvariant());
            }
            return Path.Combine(volume, GetRelativePath(root, path));
        }

        /// <summary>
        /// Checks whether a relative-path result points outside its base directory.
        /// </summary>
        /// <param name="path">The path returned by <see cref="Path.GetRelativePath(string, string)"/>.</param>
        /// <returns>True if the path is rooted or begins with a parent-directory segment.</returns>
        private static bool IsOutsideRoot(string path) =>
            Path.IsPathRooted(path) || path == ".."
            || path.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

        /// <summary>
        /// Returns a list of relative paths from the specified directory to the provided paths.
        /// </summary>
        /// <remarks>
        /// Absolute paths that start with the specified directory are converted to relative paths.
        /// Paths that do not start with the specified directory are returned as-is.
        /// </remarks>
        public static List<string> GetRelativePaths(string relativeTo, IEnumerable<string> paths)
        {
            var relativePaths = new List<string>();
            foreach (var pattern in paths) {
                if (Path.IsPathRooted(pattern)) {
                    var relative = GetRelativePath(relativeTo, pattern);
                    if (!relative.StartsWith("..")) {
                        relativePaths.Add(relative);
                    }
                }
                else {
                    relativePaths.Add(pattern);
                }
            }
            return relativePaths;
        }

        /// <summary>
        /// Returns the relative path from one path to another.
        /// </summary>
        /// <param name="relativeTo">The path to make <paramref name="path"/> relative to.</param>
        /// <param name="path">The path to make relative.</param>
        /// <returns>The relative path.</returns>
        public static string GetRelativePath(string relativeTo, string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativeTo, nameof(relativeTo));
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            return Path.GetRelativePath(relativeTo, path);
        }

        /// <summary>
        /// Finds the common ancestor directory between two paths.
        /// </summary>
        /// <param name="path1">The first path.</param>
        /// <param name="path2">The second path.</param>
        /// <returns>The common ancestor path, or null if no common ancestor exists.</returns>
        private static string FindCommonAncestor(string path1, string path2)
        {
            var root = Path.GetPathRoot(path1);
            var otherRoot = Path.GetPathRoot(path2);
            if (!string.Equals(root, otherRoot, PathStringComparison)) {
                return null;
            }
            // Roots (drive letters and UNC shares included) are not directory segments.
            var parts1 = Split(path1[root.Length..]);
            var parts2 = Split(path2[otherRoot.Length..]);
            var commonParts = new List<string>();
            int minLength = Math.Min(parts1.Length, parts2.Length);
            for (int i = 0; i < minLength; i++) {
                if (string.Equals(parts1[i], parts2[i], PathStringComparison)) {
                    commonParts.Add(parts1[i]);
                }
                else {
                    break;
                }
            }
            return Path.Combine(root, string.Join(Path.DirectorySeparatorChar, commonParts));
        }

        /// <summary>
        /// Replaces the file name in the specified path with a new file name.
        /// </summary>
        /// <param name="path">The original file path.</param>
        /// <param name="newFileName">The new file name.</param>
        /// <returns>The updated file path with the new file name.</returns>
        public static string ReplaceFileNameInPath(string path, string newFileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            ArgumentException.ThrowIfNullOrWhiteSpace(newFileName, nameof(newFileName));
            var directory = GetDirectoryPath(path);
            return Path.Combine(directory, newFileName);
        }

        /// <summary>
        /// Splits a path into its component parts.
        /// </summary>
        /// <param name="path">The path to split.</param>
        /// <returns>An array of path components.</returns>
        public static string[] Split(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return [];
            }
            // Normalize separators first, then split by the platform separator.
            var normalizedPath = NormalizePathSeparators(path);
            return normalizedPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Checks if the specified path exists, either as a file or directory.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <returns>True if the path exists, false otherwise.</returns>
        public static bool Exists(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return false;
            }
            return File.Exists(path) || Directory.Exists(path);
        }

        /// <summary>
        /// Checks if a relative path matches a glob pattern.
        /// </summary>
        /// <param name="relativePath">The relative file path to test.</param>
        /// <param name="pattern">The glob pattern.</param>
        /// <returns>True if the path matches the pattern.</returns>
        public static bool MatchesGlobPattern(string relativePath, string pattern)
        {
            var matcher = new Matcher();
            matcher.AddInclude(pattern);
            return matcher.Match(relativePath).HasMatches;
        }

        /// <summary>
        /// Converts an absolute path or glob to a relative matcher key without losing drive or share identity.
        /// </summary>
        public static string GetAbsoluteGlobMatchPath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            var normalized = NormalizePathToUnixStyle(path);
            if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':') {
                return $"drive/{normalized[0]}{normalized[2..]}";
            }
            if (normalized.StartsWith("//", StringComparison.Ordinal)) {
                return $"unc/{normalized[2..]}";
            }
            return $"root/{normalized.TrimStart('/')}".TrimEnd('/');
        }

        /// <summary>
        /// Checks if the specified path is absolute.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <returns>True if the path is absolute, false otherwise.</returns>
        public static bool IsAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return false;
            }
            return Path.IsPathRooted(path);
        }

        /// <summary>
        /// Checks if the specified path is hidden.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <returns>True if the path is hidden, false otherwise.</returns>
        public static bool IsHidden(string path)
        {
            try {
                if (string.IsNullOrWhiteSpace(path)) {
                    return false;
                }
                // Check for the hidden file attribute.
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Hidden) != 0) {
                    return true;
                }
                // NOTE: on windows, the hidden file attribute might not be set for files
                // that are considered hidden in other operating systems. For consistency,
                // check for path components that are prefixed with a dot '.' character.
                var dirInfo = new FileInfo(path).Directory;
                while (dirInfo is not null) {
                    if (dirInfo.Name.StartsWith('.')) {
                        return true;
                    }
                    dirInfo = dirInfo.Parent;
                }
                // Finally, check the file/directory name itself for the dot '.' prefix.
                var name = Path.GetFileName(path);
                return name.StartsWith('.');
            }
            catch (Exception) {
                // If the file or directory does not exist or is inaccessible,
                // assume it is not hidden.
                return false;
            }
        }

        /// <summary>
        /// Checks if the specified path is contained within the parent path.
        /// </summary>
        /// <param name="path">The path to check.</param>
        /// <param name="parentPath">The parent path.</param>
        /// <returns>True if the path is under the parent path, false otherwise.</returns>
        public static bool IsWithin(string path, string parentPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path, nameof(path));
            ArgumentException.ThrowIfNullOrWhiteSpace(parentPath, nameof(parentPath));
            var normalizedPath = Normalize(path);
            var normalizedParent = Normalize(parentPath);
            var relativePath = GetRelativePath(normalizedParent, normalizedPath);
            // If the original path is returned unchanged, they don't share the same root.
            if (relativePath.Equals(normalizedPath, StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            // Check if the relative path starts with ".." which means it's outside the parent.
            return !relativePath.StartsWith("..");
        }

        /// <summary>
        /// Normalizes the specified path.
        /// </summary>
        /// <param name="path">The path to normalize.</param>
        /// <returns>The normalized path.</returns>
        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            // Expand the home directory, if present.
            path = ExpandHome(path);
            // Expand environment variables, if present.
            path = Environment.ExpandEnvironmentVariables(path);
            // Normalize the path by converting it to a full absolute path.
            path = Path.GetFullPath(path);
            try {
                // NOTE: on case-insensitive file-systems like in macOS, `Path.GetFullPath()` normalizes
                // path syntactically and may lowercase path segments, so try use an alternative approach
                // to get the path with correct casing from the filesystem.
                if (Directory.Exists(path)) {
                    path = new DirectoryInfo(path).FullName;
                }
                else if (File.Exists(path)) {
                    path = new FileInfo(path).FullName;
                }
            }
            catch {
                // Catch any exceptions and fallback to the original path.
            }
            // Normalize any path separators for consistent comparisons.
            path = NormalizePathSeparators(path);
            // Return the normalized full path.
            return path.Trim();
        }

        /// <summary>
        /// Normalizes the specified path against a root directory.
        /// </summary>
        /// <param name="path">The path to normalize.</param>
        /// <param name="rootDir">The root directory.</param>
        /// <returns>The normalized path.</returns>
        public static string Normalize(string path, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                // If the path is null or empty, return an empty string.
                return string.Empty;
            }
            // Normalize the path to ensure consistent comparisons, especially
            // if it might contain relative parts or environment variables.
            string pathForNormalization;
            if (IsAbsolute(path)) {
                pathForNormalization = path;
            }
            else {
                // Interpret relative paths as relative to the root directory.
                pathForNormalization = Path.Combine(rootDir, path);
            }
            return Normalize(pathForNormalization);
        }

        /// <summary>
        /// Expands ~ to the user home directory in Unix and macOS.
        /// </summary>
        /// <param name="path">The path to expand.</param>
        /// <returns>The path with ~ expanded to the user home directory.</returns>
        public static string ExpandHome(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            if (path.StartsWith('~')) {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, path[1..].TrimStart(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            return path;
        }

        /// <summary>
        /// Shortens a path by replacing the user home directory with ~.
        /// </summary>
        /// <param name="path">The path to shorten.</param>
        /// <returns>The path with the home directory replaced by ~.</returns>
        public static string ShortenHome(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.OrdinalIgnoreCase)) {
                return "~" + path[home.Length..];
            }
            return path;
        }

        /// <summary>
        /// Normalizes the path separators to the platform-specific directory separator.
        /// </summary>
        /// <param name="path">The path to normalize.</param>
        /// <returns>The path with normalized separators.</returns>
        public static string NormalizePathSeparators(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            // Replace all slashes with the platform-specific directory separator.
            path = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            // Remove trailing separators without turning a volume root into a relative path.
            var root = Path.GetPathRoot(path);
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        /// <summary>
        /// Normalizes the path to use Unix-style forward slashes.
        /// </summary>
        /// <param name="path">The path to normalize.</param>
        /// <returns>The path with Unix-style separators.</returns>
        public static string NormalizePathToUnixStyle(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            // Replace all backslashes with forward slashes.
            path = path.Replace('\\', '/').Trim();
            while (path.StartsWith("./", StringComparison.Ordinal)) {
                path = path[2..];
            }
            // Remove trailing slashes for consistent comparisons.
            return path.TrimEnd('/');
        }

        /// <summary>
        /// Normalizes a path token for exact comparison without changing the root.
        /// </summary>
        public static string NormalizePathForComparison(string path) =>
            NormalizePathToUnixStyle(path).TrimToNull();

        /// <summary>
        /// Normalizes a relative path token for exact and prefix comparisons.
        /// </summary>
        public static string NormalizeRelativePathForComparison(string path) =>
            NormalizePathForComparison(path)?.Trim('/');

        /// <summary>
        /// Combines an optional relative prefix with a relative path using forward slashes.
        /// </summary>
        internal static string CombineRelativePaths(string prefix, string path)
        {
            path = NormalizeRelativePathForComparison(path);
            if (string.IsNullOrWhiteSpace(path)) {
                return null;
            }
            prefix = NormalizeRelativePathForComparison(prefix);
            return string.IsNullOrWhiteSpace(prefix) ? path : $"{prefix}/{path}";
        }

        /// <summary>
        /// Returns true when <paramref name="path"/> equals or is under <paramref name="ancestorPath"/>.
        /// </summary>
        public static bool IsSameOrUnderRelativePath(string path, string ancestorPath)
        {
            var normalizedPath = NormalizeRelativePathForComparison(path);
            var normalizedAncestor = NormalizeRelativePathForComparison(ancestorPath);
            return string.IsNullOrWhiteSpace(normalizedAncestor)
                || string.Equals(normalizedPath, normalizedAncestor, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(normalizedPath)
                    && normalizedPath.StartsWith(normalizedAncestor + "/", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns a Unix-style relative path when <paramref name="path"/> is equal to or under <paramref name="directory"/>.
        /// </summary>
        public static bool TryGetRelativePathUnderDirectory(string path, string directory, out string relativePath)
        {
            relativePath = null;
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) {
                return false;
            }
            var normalizedPath = Normalize(path);
            var normalizedDirectory = Normalize(directory);
            if (!IsUnderDirectory(normalizedPath, normalizedDirectory)) {
                return false;
            }
            relativePath = NormalizePathToUnixStyle(Path.GetRelativePath(normalizedDirectory, normalizedPath));
            return true;
        }

        /// <summary>
        /// Returns comparable aliases for a path, including normalized and known-root-relative forms.
        /// </summary>
        public static IReadOnlySet<string> GetEquivalentPathAliases(
            string path,
            IEnumerable<string> roots = null)
        {
            var aliases = new HashSet<string>(PathComparison);
            var normalized = NormalizePathToUnixStyle(path);
            if (string.IsNullOrWhiteSpace(normalized)) {
                return aliases;
            }
            aliases.Add(normalized);
            foreach (var root in roots ?? []) {
                var rootPath = NormalizePathToUnixStyle(root);
                if (string.IsNullOrWhiteSpace(rootPath)) {
                    continue;
                }
                var relative = TryGetUnixRelativePath(normalized, rootPath);
                if (!string.IsNullOrWhiteSpace(relative)) {
                    aliases.Add(relative);
                }
            }
            return aliases;
        }

        /// <summary>
        /// Returns whether two paths have any exact equivalent aliases.
        /// </summary>
        public static bool AreEquivalentPaths(
            string left,
            string right,
            IEnumerable<string> roots = null)
        {
            var leftAliases = GetEquivalentPathAliases(left, roots);
            if (leftAliases.Count == 0) {
                return false;
            }
            var rightAliases = GetEquivalentPathAliases(right, roots);
            return rightAliases.Count > 0 && leftAliases.Overlaps(rightAliases);
        }

        /// <summary>
        /// Returns a relative path when <paramref name="path"/> is under <paramref name="root"/>.
        /// </summary>
        private static string TryGetUnixRelativePath(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) {
                return null;
            }
            var prefix = root.TrimEnd('/') + "/";
            return path.StartsWith(prefix, PathStringComparison)
                ? path[prefix.Length..]
                : null;
        }

        /// <summary>
        /// Converts a local file path to a cross-platform file URI.
        /// </summary>
        public static string ToFileUri(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            var normalized = path.Replace('\\', '/');
            if (!normalized.StartsWith('/')) {
                normalized = "/" + normalized;
            }
            return $"file://{normalized}";
        }

        /// <summary>
        /// Returns true if <paramref name="path"/> is equal to or under <paramref name="directory"/>.
        /// </summary>
        public static bool IsUnderDirectory(string path, string directory)
        {
            if (string.IsNullOrWhiteSpace(path)
                || string.IsNullOrWhiteSpace(directory)) {
                return false;
            }
            if (string.Equals(path, directory, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
            var dirWithSep = directory.EndsWith(Path.DirectorySeparatorChar)
                ? directory
                : directory + Path.DirectorySeparatorChar;
            return path.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns true if <paramref name="path"/> is equal to or under any of <paramref name="directories"/>.
        /// </summary>
        public static bool IsUnderAnyDirectory(string path, IEnumerable<string> directories)
        {
            if (directories is null) {
                return false;
            }
            foreach (var directory in directories) {
                if (IsUnderDirectory(path, directory)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns true if <paramref name="path"/> is a direct child of <paramref name="directory"/>
        /// (i.e. not nested in a subdirectory).
        /// </summary>
        public static bool IsDirectChildOf(string path, string directory)
        {
            if (!IsUnderDirectory(path, directory)) {
                return false;
            }
            var relativePath = Path.GetRelativePath(directory, path);
            return !relativePath.Contains(Path.DirectorySeparatorChar) &&
                !relativePath.Contains(Path.AltDirectorySeparatorChar);
        }
    }
}