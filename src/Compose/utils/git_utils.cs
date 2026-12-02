////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      git_utils.cs
//
//  Abstract:
//      Git utilities for Compose.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Compose.Utils
{
    /// <summary>
    /// One changed path discovered from git name-status output.
    /// </summary>
    internal sealed record GitChangedPath(
        string Status,
        string Path,
        string OldPath,
        string GitPath,
        string OldGitPath,
        bool IsUntracked = false);

    /// <summary>
    /// One scoped git status snapshot captured around a write-capable operation.
    /// </summary>
    /// <param name="GitRoot">Owning repository root.</param>
    /// <param name="ScopePath">Repository-relative scope included by the snapshot.</param>
    /// <param name="Paths">Dirty paths keyed by repository-relative identity.</param>
    /// <param name="IgnoreCase">Whether the repository treats path identity as case-insensitive.</param>
    internal sealed record GitStatusSnapshot(
        string GitRoot,
        string ScopePath,
        IReadOnlyDictionary<string, GitStatusPath> Paths,
        bool IgnoreCase)
    {
        /// <summary>
        /// Comparer matching this repository's configured path identity.
        /// </summary>
        internal StringComparer Comparer =>
            IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }

    /// <summary>
    /// Status and optional content fingerprint for one dirty git path.
    /// </summary>
    /// <param name="Change">Git change metadata.</param>
    /// <param name="Fingerprint">Content fingerprint when requested.</param>
    internal sealed record GitStatusPath(
        GitChangedPath Change,
        string Fingerprint);

    /// <summary>
    /// One git repository participating in a target-scoped workspace capture.
    /// </summary>
    /// <param name="GitRoot">Repository root.</param>
    /// <param name="ScopePath">Repository-relative scope to inspect.</param>
    /// <param name="OutputPrefix">Target-relative prefix applied to repository paths.</param>
    /// <param name="ParentGitRoot">Parent repository root for a submodule.</param>
    /// <param name="ParentGitPath">Parent-repository gitlink path for a submodule.</param>
    internal sealed record GitRepositoryScope(
        string GitRoot,
        string ScopePath,
        string OutputPrefix,
        string ParentGitRoot = null,
        string ParentGitPath = null);

    /// <summary>
    /// One dirty path associated with its owning repository scope.
    /// </summary>
    /// <param name="Repository">Owning repository scope.</param>
    /// <param name="Change">Repository-local change metadata.</param>
    /// <param name="Path">Target-relative current path.</param>
    /// <param name="OldPath">Target-relative prior path for a rename.</param>
    internal sealed record GitRepositoryChange(
        GitRepositoryScope Repository,
        GitChangedPath Change,
        string Path,
        string OldPath);

    /// <summary>
    /// Repository root and relative scope resolved for one working directory.
    /// </summary>
    /// <param name="GitRoot">Normalized containing repository root.</param>
    /// <param name="ScopePath">Normalized repository-relative working-directory scope.</param>
    internal sealed record GitRepositoryLocation(
        string GitRoot,
        string ScopePath);

    /// <summary>
    /// Commit identity and subject for a local-history picker row.
    /// </summary>
    internal sealed record GitCommitSummary(string Commit, string Subject);

    /// <summary>
    /// Bounded history results and whether another page is available.
    /// </summary>
    internal sealed record GitCommitPage(IReadOnlyList<GitCommitSummary> Commits, bool HasMore);

    /// <summary>
    /// Cheap repository identity and remote metadata for one working directory.
    /// </summary>
    /// <param name="GitRoot">Containing repository root.</param>
    /// <param name="GitCommonDirectory">Common Git directory shared by linked worktrees.</param>
    /// <param name="HeadCommit">Current HEAD commit.</param>
    /// <param name="Branch">Current branch, or null for detached HEAD.</param>
    /// <param name="DefaultBranch">Default branch inferred from the primary remote.</param>
    /// <param name="PrimaryRemoteName">Preferred remote name.</param>
    /// <param name="PrimaryRemoteUrl">Preferred remote URL.</param>
    internal sealed record GitRepositoryMetadata(
        string GitRoot,
        string GitCommonDirectory,
        string HeadCommit,
        string Branch,
        string DefaultBranch,
        string PrimaryRemoteName,
        string PrimaryRemoteUrl);

    /// <summary>
    /// Successful Git metadata lookups shared by one workspace evidence capture.
    /// </summary>
    internal sealed class GitDiscoveryContext
    {
        /// <summary>
        /// Repository roots keyed by normalized working directory.
        /// </summary>
        private readonly ConcurrentDictionary<string, string> repositoryRoots =
            new(PathUtils.PathComparison);
        /// <summary>
        /// Repository-relative scopes keyed by normalized working directory.
        /// </summary>
        private readonly ConcurrentDictionary<string, string> scopePaths =
            new(PathUtils.PathComparison);
        /// <summary>
        /// Path comparers keyed by normalized repository root.
        /// </summary>
        private readonly ConcurrentDictionary<string, StringComparer> pathComparers =
            new(PathUtils.PathComparison);

        /// <summary>
        /// Returns a previously resolved repository root.
        /// </summary>
        /// <param name="workingDirectory">Directory whose containing repository was resolved.</param>
        /// <param name="gitRoot">Previously resolved repository root.</param>
        /// <returns>Whether a repository root was retained for the directory.</returns>
        internal bool TryGetRepositoryRoot(string workingDirectory, out string gitRoot) =>
            repositoryRoots.TryGetValue(
                PathUtils.Normalize(workingDirectory),
                out gitRoot);

        /// <summary>
        /// Retains a successfully resolved repository root.
        /// </summary>
        /// <param name="workingDirectory">Directory whose containing repository was resolved.</param>
        /// <param name="gitRoot">Successfully resolved repository root.</param>
        internal void SetRepositoryRoot(string workingDirectory, string gitRoot) =>
            repositoryRoots[PathUtils.Normalize(workingDirectory)] =
                PathUtils.Normalize(gitRoot);

        /// <summary>
        /// Returns a previously resolved repository-relative scope path.
        /// </summary>
        /// <param name="workingDirectory">Directory whose repository-relative scope was resolved.</param>
        /// <param name="scopePath">Previously resolved repository-relative scope.</param>
        /// <returns>Whether a scope was retained for the directory.</returns>
        internal bool TryGetScopePath(string workingDirectory, out string scopePath) =>
            scopePaths.TryGetValue(
                PathUtils.Normalize(workingDirectory),
                out scopePath);

        /// <summary>
        /// Retains a successfully resolved repository-relative scope path.
        /// </summary>
        /// <param name="workingDirectory">Directory whose repository-relative scope was resolved.</param>
        /// <param name="scopePath">Successfully resolved repository-relative scope.</param>
        internal void SetScopePath(string workingDirectory, string scopePath) =>
            scopePaths[PathUtils.Normalize(workingDirectory)] = scopePath;

        /// <summary>
        /// Returns a previously resolved repository path comparer.
        /// </summary>
        /// <param name="gitRoot">Repository root whose path comparer was resolved.</param>
        /// <param name="comparer">Previously resolved path comparer.</param>
        /// <returns>Whether a path comparer was retained for the repository.</returns>
        internal bool TryGetPathComparer(string gitRoot, out StringComparer comparer) =>
            pathComparers.TryGetValue(PathUtils.Normalize(gitRoot), out comparer);

        /// <summary>
        /// Retains a successfully resolved repository path comparer.
        /// </summary>
        /// <param name="gitRoot">Repository root whose path comparer was resolved.</param>
        /// <param name="comparer">Successfully resolved path comparer.</param>
        internal void SetPathComparer(string gitRoot, StringComparer comparer) =>
            pathComparers[PathUtils.Normalize(gitRoot)] = comparer;
    }

    /// <summary>
    /// Classifies tokenized Git commands for execution policy enforcement.
    /// </summary>
    internal static class GitCommandClassifier
    {
        /// <summary>
        /// Set of git subcommands that are explicitly recognized as read-only.
        /// </summary>
        private static readonly HashSet<string> readOnlyCommands = new(StringComparer.OrdinalIgnoreCase) {
            "blame", "cat-file", "count-objects", "describe", "diff", "diff-index", "diff-tree",
            "for-each-ref", "grep", "help", "log", "ls-files", "ls-remote", "ls-tree", "merge-base",
            "name-rev", "rev-list", "rev-parse", "shortlog", "show", "show-ref", "status", "version"
        };

        /// <summary>
        /// Returns whether one tokenized git invocation is explicitly recognized as read-only.
        /// </summary>
        internal static bool IsReadOnlyCommand(IReadOnlyList<string> tokens)
        {
            if (!TryGetSubcommand(tokens, out var subcommandIndex, out var subcommand)) {
                return false;
            }
            var args = tokens.Skip(subcommandIndex + 1).ToList();
            if (readOnlyCommands.Contains(subcommand)) {
                return true;
            }
            return subcommand switch {
                "branch" => IsReadOnlyBranch(args),
                "config" => IsReadOnlyConfig(args),
                "reflog" => args.Count == 0 || args[0] is "show" or "exists",
                "remote" => IsReadOnlyRemote(args),
                "stash" => args.Count > 0 && args[0] is "list" or "show",
                "submodule" => args.Count > 0 && args[0] is "status" or "summary",
                "tag" => IsReadOnlyTag(args),
                "worktree" => args.Count > 0 && args[0] is "list",
                _ => false
            };
        }

        /// <summary>
        /// Finds the first git subcommand after global options.
        /// </summary>
        internal static bool TryGetSubcommand(
            IReadOnlyList<string> tokens,
            out int index,
            out string subcommand)
        {
            for (int i = 1; i < (tokens?.Count ?? 0); i++) {
                var token = tokens[i];
                if (token is "-C" or "-c" or "--git-dir" or "--work-tree" or "--namespace"
                    or "--super-prefix" or "--config-env") {
                    i++;
                    continue;
                }
                if (token.StartsWith('-')) {
                    continue;
                }
                index = i;
                subcommand = token.ToLowerInvariant();
                return true;
            }
            index = -1;
            subcommand = null;
            return false;
        }

        /// <summary>
        /// Returns whether branch arguments only list or filter existing refs.
        /// </summary>
        private static bool IsReadOnlyBranch(IReadOnlyList<string> args)
        {
            if (args.Count == 0) {
                return true;
            }
            var valueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--points-at", "--format", "--sort", "--column", "--color"
            };
            var flagOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "-a", "--all", "-r", "--remotes", "-v", "-vv", "--show-current",
                "--no-column", "--no-color", "-i", "--ignore-case"
            };
            var optionalValueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--merged", "--no-merged", "--contains", "--no-contains"
            };
            bool listMode = false;
            for (int i = 0; i < args.Count; i++) {
                var token = args[i].ToLowerInvariant();
                if (token is "-l" or "--list") {
                    listMode = true;
                    continue;
                }
                if (flagOptions.Contains(token)
                    || valueOptions.Any(option => token.StartsWith(option + "=", StringComparison.Ordinal))
                    || optionalValueOptions.Any(option => token.StartsWith(option + "=", StringComparison.Ordinal))
                    || IsReadOnlyBranchShortOption(token)) {
                    continue;
                }
                if (valueOptions.Contains(token)) {
                    if (++i >= args.Count) {
                        return false;
                    }
                    continue;
                }
                if (optionalValueOptions.Contains(token)) {
                    listMode = true;
                    if (i + 1 < args.Count && !args[i + 1].StartsWith('-')) {
                        i++;
                    }
                    continue;
                }
                if (listMode && !token.StartsWith('-')) {
                    continue;
                }
                return false;
            }
            return true;
        }

        /// <summary>
        /// Returns whether a grouped branch short option contains listing flags only.
        /// </summary>
        private static bool IsReadOnlyBranchShortOption(string token) =>
            token.Length > 1
                && token[0] == '-'
                && token[1] != '-'
                && token[1..].All(ch => ch is 'a' or 'r' or 'v');

        /// <summary>
        /// Returns whether config arguments only query existing values.
        /// </summary>
        private static bool IsReadOnlyConfig(IReadOnlyList<string> args)
        {
            if (args.Count == 0) {
                return false;
            }
            var writeOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--add", "--replace-all", "--unset", "--unset-all", "--rename-section",
                "--remove-section", "--edit", "-e"
            };
            var readActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--list", "-l", "--get", "--get-all", "--get-regexp", "--get-urlmatch",
                "--get-color", "--get-colorbool"
            };
            var valueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--file", "--blob", "--type", "--default"
            };
            bool hasReadAction = false;
            int positionalCount = 0;
            for (int i = 0; i < args.Count; i++) {
                var token = args[i];
                if (writeOptions.Contains(token)) {
                    return false;
                }
                if (readActions.Contains(token)) {
                    hasReadAction = true;
                    continue;
                }
                if (valueOptions.Contains(token)) {
                    if (++i >= args.Count) {
                        return false;
                    }
                    continue;
                }
                if (token.StartsWith('-')) {
                    if (token is "--global" or "--system" or "--local" or "--worktree"
                        or "--show-origin" or "--show-scope" or "--name-only" or "--fixed-value"
                        or "--includes" or "--no-includes" or "--null" or "-z"
                        or "--bool" or "--int" or "--bool-or-int" or "--bool-or-str"
                        or "--path" or "--expiry-date" or "--color"
                        || token.StartsWith("--type=", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    return false;
                }
                positionalCount++;
            }
            return hasReadAction || positionalCount == 1;
        }

        /// <summary>
        /// Returns whether remote arguments only list or inspect configured remotes.
        /// </summary>
        private static bool IsReadOnlyRemote(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || args.All(token =>
                string.Equals(token, "-v", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "--verbose", StringComparison.OrdinalIgnoreCase))) {
                return true;
            }
            var subcommand = args.FirstOrDefault(token => !token.StartsWith('-'))?.ToLowerInvariant();
            return subcommand is "show" or "get-url";
        }

        /// <summary>
        /// Returns whether tag arguments only list or filter existing tags.
        /// </summary>
        private static bool IsReadOnlyTag(IReadOnlyList<string> args)
        {
            if (args.Count == 0) {
                return true;
            }
            var valueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--points-at", "--sort", "--format", "--column", "--color"
            };
            var flagOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--no-column", "--no-color", "-i", "--ignore-case"
            };
            var optionalValueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "--contains", "--no-contains", "--merged", "--no-merged"
            };
            bool allowPatterns = false;
            bool listMode = false;
            for (int i = 0; i < args.Count; i++) {
                var token = args[i].ToLowerInvariant();
                if (token is "-l" or "--list") {
                    listMode = true;
                    allowPatterns = true;
                    continue;
                }
                if (flagOptions.Contains(token)
                    || valueOptions.Any(option => token.StartsWith(option + "=", StringComparison.Ordinal))) {
                    listMode = true;
                    continue;
                }
                if (optionalValueOptions.Any(option => token.StartsWith(option + "=", StringComparison.Ordinal))) {
                    listMode = true;
                    allowPatterns = true;
                    continue;
                }
                if (token == "-n") {
                    listMode = true;
                    if (i + 1 < args.Count && args[i + 1].All(char.IsDigit)) {
                        i++;
                    }
                    continue;
                }
                if (TryClassifyReadOnlyTagShortOption(token, out var allowsPatterns)) {
                    listMode = true;
                    allowPatterns |= allowsPatterns;
                    continue;
                }
                if (valueOptions.Contains(token)) {
                    listMode = true;
                    if (++i >= args.Count) {
                        return false;
                    }
                    continue;
                }
                if (optionalValueOptions.Contains(token)) {
                    listMode = true;
                    allowPatterns = true;
                    if (i + 1 < args.Count && !args[i + 1].StartsWith('-')) {
                        i++;
                    }
                    continue;
                }
                if (allowPatterns && !token.StartsWith('-')) {
                    continue;
                }
                return false;
            }
            return listMode;
        }

        /// <summary>
        /// Classifies grouped tag short options and reports whether patterns may follow.
        /// </summary>
        private static bool TryClassifyReadOnlyTagShortOption(string token, out bool allowsPatterns)
        {
            allowsPatterns = false;
            if (token.Length <= 1 || token[0] != '-' || token[1] == '-') {
                return false;
            }
            bool sawListOption = false;
            for (int i = 1; i < token.Length; i++) {
                var ch = token[i];
                if (ch == 'l') {
                    sawListOption = true;
                    allowsPatterns = true;
                    continue;
                }
                if (ch == 'n') {
                    sawListOption = true;
                    while (i + 1 < token.Length && char.IsDigit(token[i + 1])) {
                        i++;
                    }
                    continue;
                }
                if (ch == 'i') {
                    continue;
                }
                return false;
            }
            return sawListOption;
        }
    }

    /// <summary>
    /// Utility class providing git operations for Compose.
    /// </summary>
    public static class GitUtils
    {
        /// <summary>
        /// Captures cheap repository identity and remote metadata through read-only Git commands.
        /// </summary>
        internal static GitRepositoryMetadata CaptureRepositoryMetadata(
            string workingDirectory)
        {
            workingDirectory ??= Directory.GetCurrentDirectory();
            var repositoryPaths = TryRunGitLines(
                workingDirectory,
                "rev-parse",
                "--path-format=absolute",
                "--show-toplevel",
                "--git-common-dir");
            var headState = TryRunGitLines(
                workingDirectory,
                "rev-parse",
                "HEAD",
                "--abbrev-ref",
                "HEAD");
            var primaryRemote = ResolvePrimaryRemote(workingDirectory);
            return new GitRepositoryMetadata(
                repositoryPaths.Count > 0 ? repositoryPaths[0] : null,
                repositoryPaths.Count > 1 ? repositoryPaths[1] : null,
                headState.Count > 0 ? headState[0] : null,
                NormalizeBranch(headState.Count > 1 ? headState[1] : null),
                ResolveDefaultBranch(workingDirectory, primaryRemote),
                primaryRemote,
                string.IsNullOrWhiteSpace(primaryRemote)
                    ? null
                    : TryRunGitText(
                        workingDirectory,
                        "config",
                        "--get",
                        $"remote.{primaryRemote}.url"));
        }

        /// <summary>
        /// Resolves the preferred remote, favoring origin.
        /// </summary>
        private static string ResolvePrimaryRemote(string workingDirectory)
        {
            var names = TryRunGitLines(workingDirectory, "remote");
            return names.FirstOrDefault(name =>
                    string.Equals(name, "origin", StringComparison.OrdinalIgnoreCase))
                ?? (names.Count > 0 ? names[0] : null);
        }

        /// <summary>
        /// Resolves the primary remote HEAD, with local main as a fallback.
        /// </summary>
        private static string ResolveDefaultBranch(
            string workingDirectory,
            string primaryRemote)
        {
            if (!string.IsNullOrWhiteSpace(primaryRemote)) {
                var remoteHead = TryRunGitText(
                    workingDirectory,
                    "symbolic-ref",
                    "--quiet",
                    "--short",
                    $"refs/remotes/{primaryRemote}/HEAD");
                if (!string.IsNullOrWhiteSpace(remoteHead)) {
                    var prefix = primaryRemote + "/";
                    return remoteHead.StartsWith(
                        prefix,
                        StringComparison.OrdinalIgnoreCase)
                            ? remoteHead[prefix.Length..]
                            : remoteHead;
                }
            }
            return TryRunGitText(
                workingDirectory,
                "rev-parse",
                "--verify",
                "--quiet",
                "refs/heads/main") is null
                    ? null
                    : "main";
        }

        /// <summary>
        /// Converts Git's detached-HEAD marker to an absent branch.
        /// </summary>
        private static string NormalizeBranch(string branch) =>
            string.Equals(branch, "HEAD", StringComparison.OrdinalIgnoreCase)
                ? null
                : branch;

        /// <summary>
        /// Runs one best-effort read-only Git metadata command.
        /// </summary>
        private static string TryRunGitText(
            string workingDirectory,
            params string[] arguments)
        {
            try {
                var result = ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["--no-optional-locks", .. arguments],
                    WorkingDirectory = workingDirectory,
                    Timeout = TimeSpan.FromMilliseconds(5000)
                }, logger: null).GetAwaiter().GetResult();
                return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output)
                    ? result.Output.Trim()
                    : null;
            }
            catch {
                return null;
            }
        }

        /// <summary>
        /// Runs one best-effort Git metadata command and returns non-empty output lines.
        /// </summary>
        private static IReadOnlyList<string> TryRunGitLines(
            string workingDirectory,
            params string[] arguments) =>
            (TryRunGitText(workingDirectory, arguments) ?? string.Empty)
                .Split(
                    ['\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries
                    | StringSplitOptions.TrimEntries);

        /// <summary>
        /// Returns the root directory of the current git repository, if one exists.
        /// </summary>
        /// <param name="logger">Logger for recording errors or timeouts.</param>
        /// <param name="workingDirectory">Optional directory to check for the git repository.</param>
        /// <returns>
        /// The absolute path to the repository root, or null if not in a git repository,
        /// or git is not available.
        /// </returns>
        public static async Task<string> GetRepositoryRootAsync(ILogger logger, string workingDirectory = null)
        {
            try {
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["rev-parse", "--show-toplevel"],
                    WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                    Timeout = TimeSpan.FromMilliseconds(5000)
                };
                var result = await ProcessUtils.RunAsync(options, logger);
                if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output)) {
                    return result.Output.Trim();
                }
            }
            catch {
                // Git not installed or not in a git repository.
            }
            return null;
        }

        /// <summary>
        /// Gets the current branch name.
        /// </summary>
        /// <param name="workingDirectory">Optional directory to check; defaults to current directory.</param>
        /// <returns>The branch name, or null if not in a git repository or git is not available.</returns>
        public static async Task<string> GetCurrentBranchAsync(string workingDirectory = null)
        {
            try {
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["rev-parse", "--abbrev-ref", "HEAD"],
                    WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                    Timeout = TimeSpan.FromMilliseconds(5000)
                };
                var result = await ProcessUtils.RunAsync(options, logger: null);
                if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output)) {
                    return result.Output.Trim();
                }
            }
            catch {
                // Git not installed or not in a git repository.
            }
            return null;
        }

        /// <summary>
        /// Checks if git is available and the specified directory is inside a git work tree.
        /// </summary>
        /// <param name="workingDirectory">Optional directory to check; defaults to current directory.</param>
        /// <returns>True if git is available and the directory is inside a git work tree; otherwise false.</returns>
        public static async Task<bool> IsInsideWorkTreeAsync(
            string workingDirectory = null)
        {
            try {
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["rev-parse", "--is-inside-work-tree"],
                    WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                    Timeout = TimeSpan.FromMilliseconds(5000)
                };
                var result = await ProcessUtils.RunAsync(options, logger: null);
                return result.ExitCode == 0 &&
                    result.Output?.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// Checks if there are uncommitted changes in the working directory.
        /// </summary>
        /// <param name="workingDirectory">Optional directory to check; defaults to current directory.</param>
        /// <returns>True if there are uncommitted changes; otherwise false.</returns>
        public static async Task<bool> HasUncommittedChangesAsync(string workingDirectory = null)
        {
            try {
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["status", "--porcelain"],
                    WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                    Timeout = TimeSpan.FromMilliseconds(5000)
                };
                var result = await ProcessUtils.RunAsync(options, logger: null);
                return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output);
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// Gets the list of all changed files in the repository.
        /// </summary>
        /// <param name="workingDirectory">Optional directory to check; defaults to current directory.</param>
        /// <returns>A list of changed file paths relative to the working directory, or empty if not in a git repo.</returns>
        public static Task<List<string>> GetChangedFilesAsync(string workingDirectory = null) =>
            GetChangedFilesInPathAsync(path: null, workingDirectory);

        /// <summary>
        /// Resolves the containing repository root and working-directory scope.
        /// </summary>
        /// <param name="workingDirectory">Directory whose repository location is resolved.</param>
        /// <param name="discoveryContext">Optional metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>The normalized repository root and relative scope.</returns>
        internal static async Task<GitRepositoryLocation> GetRequiredRepositoryLocationAsync(
            string workingDirectory,
            GitDiscoveryContext discoveryContext = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            workingDirectory ??= Directory.GetCurrentDirectory();
            if (discoveryContext?.TryGetRepositoryRoot(
                    workingDirectory,
                    out var cachedRoot) == true
                && discoveryContext.TryGetScopePath(
                    workingDirectory,
                    out var cachedScopePath)) {
                return new GitRepositoryLocation(cachedRoot, cachedScopePath);
            }
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["rev-parse", "--show-toplevel", "--show-prefix"],
                WorkingDirectory = workingDirectory,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            using var output = new StringReader(
                StringUtils.NormalizeLineEndings(result.Output ?? string.Empty));
            var gitRoot = output.ReadLine().TrimToNull();
            if (result.ExitCode != 0 || gitRoot is null) {
                throw new InvalidOperationException(
                    "Directory is not inside a git work tree.");
            }
            gitRoot = PathUtils.Normalize(gitRoot);
            var prefix = PathUtils.NormalizePathToUnixStyle(
                output.ReadLine()?.Trim() ?? string.Empty).Trim('/');
            var scopePath = string.IsNullOrWhiteSpace(prefix) ? "." : prefix;
            discoveryContext?.SetRepositoryRoot(workingDirectory, gitRoot);
            discoveryContext?.SetScopePath(workingDirectory, scopePath);
            return new GitRepositoryLocation(gitRoot, scopePath);
        }

        /// <summary>
        /// Returns the containing git repository root or throws.
        /// </summary>
        /// <param name="workingDirectory">Directory whose containing repository is resolved.</param>
        /// <param name="discoveryContext">Optional metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>The normalized containing repository root.</returns>
        internal static async Task<string> GetRequiredRepositoryRootAsync(
            string workingDirectory,
            GitDiscoveryContext discoveryContext = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            workingDirectory ??= Directory.GetCurrentDirectory();
            if (discoveryContext?.TryGetRepositoryRoot(
                workingDirectory,
                out var cachedRoot) == true) {
                return cachedRoot;
            }
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["rev-parse", "--show-toplevel"],
                WorkingDirectory = workingDirectory,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output)) {
                throw new InvalidOperationException("Directory is not inside a git work tree.");
            }
            var gitRoot = PathUtils.Normalize(result.Output.Trim());
            discoveryContext?.SetRepositoryRoot(workingDirectory, gitRoot);
            return gitRoot;
        }

        /// <summary>
        /// Returns the comparer matching the repository's read-only core.ignorecase setting.
        /// </summary>
        /// <param name="gitRoot">Repository root whose path behavior is resolved.</param>
        /// <param name="discoveryContext">Optional metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>The repository's path comparer.</returns>
        internal static async Task<StringComparer> GetPathComparerAsync(
            string gitRoot,
            GitDiscoveryContext discoveryContext = null,
            CancellationToken cancellationToken = default)
        {
            gitRoot = PathUtils.Normalize(gitRoot);
            cancellationToken.ThrowIfCancellationRequested();
            if (discoveryContext?.TryGetPathComparer(
                gitRoot,
                out var cachedComparer) == true) {
                return cachedComparer;
            }
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["--no-optional-locks", "config", "--bool", "core.ignorecase"],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            bool ignoreCase;
            if (result.ExitCode == 1 || string.IsNullOrWhiteSpace(result.Output)) {
                ignoreCase = false;
            }
            else if (result.ExitCode == 0 && bool.TryParse(result.Output.Trim(), out var configured)) {
                ignoreCase = configured;
            }
            else {
                throw new InvalidOperationException(
                    $"Git core.ignorecase discovery failed: {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            var comparer = ignoreCase
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            discoveryContext?.SetPathComparer(gitRoot, comparer);
            return comparer;
        }

        /// <summary>
        /// Returns whether a supported repository path comparer ignores case.
        /// </summary>
        internal static bool IsCaseInsensitive(StringComparer comparer) =>
            (comparer ?? throw new ArgumentNullException(nameof(comparer))).Equals("a", "A");

        /// <summary>
        /// Gets changed tracked and untracked paths under a scope without materializing detailed diffs.
        /// </summary>
        internal static async Task<IReadOnlyList<GitChangedPath>> GetChangedPathsAgainstHeadAsync(
            string gitRoot,
            string scopePath,
            string baseCommit = null,
            string headCommit = null,
            IReadOnlyList<string> excludedRootPaths = null,
            StringComparer pathComparer = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pathComparer ??= await GetPathComparerAsync(
                gitRoot,
                cancellationToken: cancellationToken);
            var arguments = new List<string> {
                "-c",
                "core.quotepath=false",
                "--no-optional-locks",
                "diff",
                "--name-status",
                "-z",
                "--no-ext-diff",
                "-M",
                baseCommit ?? "HEAD",
                "--",
                scopePath
            };
            if (headCommit is not null) {
                arguments.Insert(arguments.IndexOf("--"), headCommit);
            }
            AddExcludedPathSpecs(arguments, excludedRootPaths);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) {
                throw new InvalidOperationException($"Git changed-path discovery failed: {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            var changedPaths = ParseChangedPaths(result.Output, scopePath, pathComparer);
            if (headCommit is not null) {
                return changedPaths;
            }
            var untrackedPaths = await GetUntrackedPathsAsync(
                gitRoot,
                scopePath,
                excludedRootPaths,
                pathComparer,
                cancellationToken);
            return MergeChangedPaths(changedPaths, untrackedPaths, pathComparer);
        }

        /// <summary>
        /// Gets changed tracked and untracked paths matching a set of repository-root-relative path-specs.
        /// </summary>
        /// <param name="gitRoot">Repository root to inspect.</param>
        /// <param name="scopePath">Repository-relative scope used for returned paths.</param>
        /// <param name="baseCommit">Comparison baseline; null uses HEAD.</param>
        /// <param name="rootPathSpecs">Repository-root-relative path-specs to include.</param>
        /// <param name="excludedRootPaths">Repository-root-relative paths to exclude.</param>
        /// <param name="pathComparer">Path comparison rules; null discovers the repository configuration.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        internal static async Task<IReadOnlyList<GitChangedPath>> GetChangedPathsAgainstHeadAsync(
            string gitRoot,
            string scopePath,
            string baseCommit,
            IReadOnlyList<string> rootPathSpecs,
            IReadOnlyList<string> excludedRootPaths = null,
            StringComparer pathComparer = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pathComparer ??= await GetPathComparerAsync(
                gitRoot,
                cancellationToken: cancellationToken);
            var pathSpecs = NormalizeGitRootPathSpecs(rootPathSpecs, pathComparer);
            if (pathSpecs.Count == 0) {
                return [];
            }
            var arguments = new List<string> {
                "-c",
                "core.quotepath=false",
                "--no-optional-locks",
                "diff",
                "--name-status",
                "-z",
                "--no-ext-diff",
                "-M",
                baseCommit ?? "HEAD",
                "--"
            };
            arguments.AddRange(pathSpecs);
            AddExcludedPathSpecs(arguments, excludedRootPaths);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) {
                throw new InvalidOperationException($"Git changed-path discovery failed: {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            var changedPaths = ParseChangedPaths(result.Output, scopePath, pathComparer);
            var untrackedPaths = await GetUntrackedPathsAsync(
                gitRoot,
                scopePath,
                pathSpecs,
                excludedRootPaths,
                pathComparer,
                cancellationToken: cancellationToken);
            return MergeChangedPaths(changedPaths, untrackedPaths, pathComparer);
        }

        /// <summary>
        /// Adds untracked paths not already represented by tracked changes.
        /// </summary>
        private static IReadOnlyList<GitChangedPath> MergeChangedPaths(
            IReadOnlyList<GitChangedPath> changedPaths,
            IReadOnlyList<GitChangedPath> untrackedPaths,
            StringComparer pathComparer)
        {
            if (untrackedPaths.Count == 0) {
                return changedPaths;
            }
            var seenPaths = new HashSet<string>(
                changedPaths.Select(path => path.GitPath),
                pathComparer);
            var merged = new List<GitChangedPath>(changedPaths);
            foreach (var untrackedPath in untrackedPaths) {
                if (seenPaths.Add(untrackedPath.GitPath)) {
                    merged.Add(untrackedPath);
                }
            }
            return merged;
        }

        /// <summary>
        /// Captures scoped dirty path names and fingerprints selected dirty paths.
        /// </summary>
        /// <param name="gitRoot">Repository root to inspect.</param>
        /// <param name="scopePath">Repository-relative scope to inspect.</param>
        /// <param name="excludedRootPaths">Repository-root-relative paths excluded from discovery.</param>
        /// <param name="fingerprintGitPaths">Dirty paths whose content should be fingerprinted.</param>
        /// <param name="discoveryContext">Optional metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>The scoped Git status snapshot.</returns>
        internal static async Task<GitStatusSnapshot> CaptureStatusSnapshotAsync(
            string gitRoot,
            string scopePath,
            IReadOnlyList<string> excludedRootPaths = null,
            IReadOnlySet<string> fingerprintGitPaths = null,
            GitDiscoveryContext discoveryContext = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pathComparer = await GetPathComparerAsync(
                gitRoot,
                discoveryContext: discoveryContext,
                cancellationToken: cancellationToken);
            var changedPaths = await GetChangedPathsAgainstHeadAsync(
                gitRoot,
                scopePath,
                excludedRootPaths: excludedRootPaths,
                pathComparer: pathComparer,
                cancellationToken: cancellationToken);
            var states = new Dictionary<string, GitStatusPath>(pathComparer);
            foreach (var change in changedPaths) {
                cancellationToken.ThrowIfCancellationRequested();
                string fingerprint = null;
                if (fingerprintGitPaths is null || fingerprintGitPaths.Contains(change.GitPath)) {
                    fingerprint = await GetPathFingerprintAsync(
                        gitRoot,
                        scopePath,
                        change,
                        cancellationToken);
                }
                states[change.GitPath] = new GitStatusPath(change, fingerprint);
            }
            return new GitStatusSnapshot(
                gitRoot,
                scopePath,
                states,
                IsCaseInsensitive(pathComparer));
        }

        /// <summary>
        /// Returns final dirty paths that appeared or changed since a prior status snapshot.
        /// </summary>
        internal static IReadOnlyList<string> GetPathsChangedSince(
            GitStatusSnapshot baseline,
            GitStatusSnapshot final)
        {
            ArgumentNullException.ThrowIfNull(final, nameof(final));
            var pathComparer = final.Comparer;
            if (baseline is null) {
                return [.. final.Paths.Values
                    .SelectMany(path => new[] { path.Change.Path, path.Change.OldPath })
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(pathComparer)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
            }
            if (!string.Equals(baseline.GitRoot, final.GitRoot, PathUtils.PathStringComparison)
                || !string.Equals(baseline.ScopePath, final.ScopePath, PathUtils.PathStringComparison)
                || baseline.IgnoreCase != final.IgnoreCase) {
                throw new InvalidOperationException("Git status scope changed between snapshots.");
            }
            var changedPaths = new HashSet<string>(pathComparer);
            foreach (var (gitPath, finalPath) in final.Paths) {
                if (!baseline.Paths.TryGetValue(gitPath, out var baselinePath)
                    || !HasSameStatus(baselinePath, finalPath, pathComparer)) {
                    changedPaths.Add(finalPath.Change.Path);
                    if (!string.IsNullOrWhiteSpace(finalPath.Change.OldPath)) {
                        changedPaths.Add(finalPath.Change.OldPath);
                    }
                }
            }
            return [.. changedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns initialized declared submodules beneath a repository scope, including recursive children.
        /// </summary>
        /// <param name="gitRoot">Parent repository root.</param>
        /// <param name="scopePath">Repository-relative scope containing eligible submodules.</param>
        /// <param name="discoveryContext">Optional metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        /// <returns>Initialized recursive submodule scopes.</returns>
        internal static async Task<IReadOnlyList<GitRepositoryScope>> GetInitializedSubmoduleScopesAsync(
            string gitRoot,
            string scopePath,
            GitDiscoveryContext discoveryContext = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetRoot = string.IsNullOrWhiteSpace(scopePath) || scopePath is "."
                ? PathUtils.Normalize(gitRoot)
                : PathUtils.Normalize(Path.Combine(
                    gitRoot,
                    scopePath.Replace('/', Path.DirectorySeparatorChar)));
            var scopes = new List<GitRepositoryScope>();
            var visited = new HashSet<string>(StringComparer.Ordinal) {
                PathUtils.Normalize(gitRoot)
            };
            await AddInitializedSubmoduleScopesAsync(
                PathUtils.Normalize(gitRoot),
                targetRoot,
                outputPrefix: string.Empty,
                scopes,
                visited,
                discoveryContext: discoveryContext,
                cancellationToken: cancellationToken);
            return [.. scopes.OrderBy(scope => scope.OutputPrefix, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns whether a submodule's checked-out commit differs from the parent repository gitlink.
        /// </summary>
        internal static async Task<bool> HasSubmoduleCommitChangedAsync(
            GitRepositoryScope scope,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(scope, nameof(scope));
            if (string.IsNullOrWhiteSpace(scope.ParentGitRoot)
                || string.IsNullOrWhiteSpace(scope.ParentGitPath)) {
                return false;
            }
            try {
                var recorded = await RunGitTextAsync(
                    scope.ParentGitRoot,
                    ["rev-parse", $"HEAD:{scope.ParentGitPath}"],
                    cancellationToken);
                var current = await RunGitTextAsync(
                    scope.GitRoot,
                    ["rev-parse", "HEAD"],
                    cancellationToken);
                return !string.Equals(recorded, current, StringComparison.OrdinalIgnoreCase);
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch (InvalidOperationException) {
                // Preserve an indeterminate boundary rather than dropping other nested evidence.
                return true;
            }
        }

        /// <summary>
        /// Prefixes one repository-relative change for target-level identity.
        /// </summary>
        internal static GitRepositoryChange PrefixChange(
            GitRepositoryScope repository,
            GitChangedPath change)
        {
            ArgumentNullException.ThrowIfNull(repository, nameof(repository));
            ArgumentNullException.ThrowIfNull(change, nameof(change));
            return new GitRepositoryChange(
                repository,
                change,
                PathUtils.CombineRelativePaths(repository.OutputPrefix, change.Path),
                PathUtils.CombineRelativePaths(repository.OutputPrefix, change.OldPath));
        }

        /// <summary>
        /// Recursively adds initialized submodule scopes declared by one repository.
        /// </summary>
        /// <param name="parentGitRoot">Repository whose declared submodules are inspected.</param>
        /// <param name="targetRoot">Absolute target boundary containing eligible submodules.</param>
        /// <param name="outputPrefix">Target-relative prefix inherited by child scopes.</param>
        /// <param name="scopes">Destination for discovered scopes.</param>
        /// <param name="visited">Normalized repository roots already visited.</param>
        /// <param name="discoveryContext">Metadata retained for the current evidence capture.</param>
        /// <param name="cancellationToken">Cancellation token for Git discovery.</param>
        private static async Task AddInitializedSubmoduleScopesAsync(
            string parentGitRoot,
            string targetRoot,
            string outputPrefix,
            List<GitRepositoryScope> scopes,
            HashSet<string> visited,
            GitDiscoveryContext discoveryContext,
            CancellationToken cancellationToken)
        {
            var gitModulesPath = Path.Combine(parentGitRoot, ".gitmodules");
            if (!File.Exists(gitModulesPath)) {
                return;
            }
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [
                    "--no-optional-locks",
                    "config",
                    "-z",
                    "--file",
                    ".gitmodules",
                    "--get-regexp",
                    "^submodule\\..*\\.path$"
                ],
                WorkingDirectory = parentGitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode is not (0 or 1)) {
                throw new InvalidOperationException(
                    $"Git submodule discovery failed: {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            foreach (var record in (result.Output ?? string.Empty).Split('\0', StringSplitOptions.RemoveEmptyEntries)) {
                int separator = record.IndexOf('\n');
                if (separator < 0 || separator + 1 >= record.Length) {
                    continue;
                }
                var relativePath = NormalizeOutputPath(record[(separator + 1)..]).Trim('/');
                if (string.IsNullOrWhiteSpace(relativePath)
                    || Path.IsPathRooted(relativePath)
                    || relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or "..")) {
                    throw new InvalidDataException($"Git submodule path `{relativePath}` is unsafe.");
                }
                var absolutePath = PathUtils.Normalize(Path.Combine(
                    parentGitRoot,
                    relativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!PathUtils.IsUnderDirectory(absolutePath, targetRoot)
                    || (!File.Exists(Path.Combine(absolutePath, ".git"))
                        && !Directory.Exists(Path.Combine(absolutePath, ".git")))) {
                    continue;
                }
                string childGitRoot;
                try {
                    childGitRoot = await GetRequiredRepositoryRootAsync(
                        absolutePath,
                        discoveryContext: discoveryContext,
                        cancellationToken: cancellationToken);
                }
                catch (InvalidOperationException) {
                    continue;
                }
                if (!visited.Add(childGitRoot)) {
                    continue;
                }
                var childPrefix = string.IsNullOrWhiteSpace(outputPrefix)
                    ? PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(targetRoot, childGitRoot))
                    : PathUtils.CombineRelativePaths(outputPrefix, relativePath);
                var scope = new GitRepositoryScope(
                    childGitRoot,
                    ".",
                    childPrefix,
                    parentGitRoot,
                    relativePath);
                scopes.Add(scope);
                await AddInitializedSubmoduleScopesAsync(
                    childGitRoot,
                    targetRoot,
                    childPrefix,
                    scopes,
                    visited,
                    discoveryContext: discoveryContext,
                    cancellationToken: cancellationToken);
            }
        }

        /// <summary>
        /// Runs one git command and returns trimmed text output.
        /// </summary>
        private static async Task<string> RunGitTextAsync(
            string gitRoot,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["--no-optional-locks", .. arguments],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output)) {
                throw new InvalidOperationException(
                    $"Git command failed: {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            return result.Output.Trim();
        }

        /// <summary>
        /// Computes a stable fingerprint for one dirty path without traversing clean files.
        /// </summary>
        private static async Task<string> GetPathFingerprintAsync(
            string gitRoot,
            string scopePath,
            GitChangedPath change,
            CancellationToken cancellationToken)
        {
            var absolutePath = PathUtils.Normalize(Path.Combine(
                gitRoot,
                change.GitPath.Replace('/', Path.DirectorySeparatorChar)));
            var fileDigest = HashUtils.GetFileSha256DigestOrNull(absolutePath);
            if (fileDigest is not null) {
                return $"file:{fileDigest}";
            }
            var diff = await GetDiffAgainstHeadAsync(
                gitRoot,
                scopePath,
                change.GitPath,
                isUntracked: change.IsUntracked,
                cancellationToken: cancellationToken);
            return $"diff:{HashUtils.GetSha256Digest(diff ?? string.Empty)}";
        }

        /// <summary>
        /// Returns whether a dirty path retained the same status, identity, and content.
        /// </summary>
        private static bool HasSameStatus(
            GitStatusPath baseline,
            GitStatusPath final,
            StringComparer pathComparer) =>
            string.Equals(baseline.Change.Status, final.Change.Status, StringComparison.Ordinal)
            && pathComparer.Equals(baseline.Change.OldGitPath, final.Change.OldGitPath)
            && baseline.Change.IsUntracked == final.Change.IsUntracked
            && string.Equals(baseline.Fingerprint, final.Fingerprint, StringComparison.Ordinal);

        /// <summary>
        /// Gets a path's unified diff against the selected baseline, defaulting to HEAD.
        /// </summary>
        /// <param name="gitRoot">Repository root to inspect.</param>
        /// <param name="scopePath">Repository-relative scope used for paths in the returned diff.</param>
        /// <param name="gitPath">Repository-root-relative changed-file path; the destination for a rename or copy.</param>
        /// <param name="oldGitPath">Original repository-root-relative path for a rename or copy; null otherwise.</param>
        /// <param name="baseCommit">Comparison baseline; null uses HEAD.</param>
        /// <param name="headCommit">Committed comparison endpoint; null uses the working tree.</param>
        /// <param name="isUntracked">Whether to diff a new untracked file against an empty file instead of a commit.</param>
        /// <param name="cancellationToken">Cancellation token for Git diff capture.</param>
        internal static async Task<string> GetDiffAgainstHeadAsync(
            string gitRoot,
            string scopePath,
            string gitPath,
            string oldGitPath = null,
            string baseCommit = null,
            string headCommit = null,
            bool isUntracked = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var arguments = new List<string>(isUntracked
                ? [
                    "-c",
                    "core.quotepath=false",
                    "--no-optional-locks",
                    "diff",
                    "--no-color",
                    "--no-index",
                    "--",
                    "/dev/null",
                    gitPath
                ]
                : [
                    "-c",
                    "core.quotepath=false",
                    "--no-optional-locks",
                    "diff",
                    "--no-color",
                    "--no-ext-diff",
                    "-M",
                    baseCommit ?? "HEAD"
                ]);
            if (!isUntracked) {
                if (baseCommit is not null) {
                    arguments.Add("--no-textconv");
                }
                if (headCommit is not null) {
                    arguments.Add(headCommit);
                }
                AddRelativeArgument(arguments, scopePath);
                arguments.Add("--");
                arguments.Add(gitPath);
                if (oldGitPath is not null) {
                    arguments.Add(oldGitPath);
                }
            }
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = gitRoot,
                CaptureOutputVerbatim = true,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (isUntracked ? result.ExitCode is not (0 or 1) : result.ExitCode != 0) {
                throw new InvalidOperationException($"Git detailed diff failed for '{gitPath}': {result.ErrorOutput.TrimToNull() ?? result.Output.TrimToNull() ?? "unknown error"}");
            }
            return result.Output;
        }

        /// <summary>
        /// Reads a bounded page of local history without fetching or changing the checkout.
        /// </summary>
        internal static async Task<GitCommitPage> GetCommitPageAsync(
            string gitRoot, int offset, int limit, string search, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit), "Choose between 1 and 1000 commits per page.");
            var selection = await GetCommitHistorySelectionAsync(gitRoot, search, cancellationToken);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [
                    "--no-optional-locks", "log", "--no-color", "--no-decorate", "--no-show-signature",
                    $"--skip={offset}", $"--max-count={limit + 1}", "-z", "--format=%H%x00%s",
                    .. selection
                ],
                WorkingDirectory = gitRoot,
                Timeout = TimeSpan.FromSeconds(5),
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) {
                throw new InvalidOperationException($"Could not read Git history: {result.ErrorOutput.Trim()}");
            }
            var fields = result.Output.Split('\0');
            if (fields.Length % 2 != 1 || fields[^1].Length != 0) {
                throw new InvalidOperationException("Git returned an invalid commit history listing.");
            }
            var commits = new List<GitCommitSummary>();
            for (int index = 0; index + 1 < fields.Length; index += 2) {
                commits.Add(new GitCommitSummary(fields[index], fields[index + 1]));
            }
            var hasMore = commits.Count > limit;
            if (hasMore) commits.RemoveAt(commits.Count - 1);
            return new GitCommitPage(commits, hasMore);
        }

        /// <summary>
        /// Counts the same local history as the picker without loading commit details.
        /// </summary>
        internal static async Task<long> GetCommitCountAsync(
            string gitRoot, string search, CancellationToken cancellationToken)
        {
            var selection = await GetCommitHistorySelectionAsync(gitRoot, search, cancellationToken);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["--no-optional-locks", "rev-list", "--count", .. selection],
                WorkingDirectory = gitRoot,
                Timeout = TimeSpan.FromSeconds(5),
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) {
                throw new InvalidOperationException($"Could not count Git history: {result.ErrorOutput.Trim()}");
            }
            if (!long.TryParse(result.Output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count)) {
                throw new InvalidOperationException("Git returned an invalid commit count.");
            }
            return count;
        }

        /// <summary>
        /// Shares ref and search selection between history pages and counts.
        /// </summary>
        private static async Task<IReadOnlyList<string>> GetCommitHistorySelectionAsync(
            string gitRoot, string search, CancellationToken cancellationToken)
        {
            try {
                InputValidation.ValidateTextArgument(search, "Commit search");
            }
            catch (InvalidDataException ex) {
                throw new ArgumentException(ex.Message, nameof(search), ex);
            }
            search = search.TrimToNull();
            if (search?.Length > 256) throw new ArgumentException("Commit search must be at most 256 characters.");
            string selectedCommit = null;
            if (search is not null) {
                var isHash = search.Length is >= 4 and <= 64;
                foreach (var character in search) isHash &= char.IsAsciiHexDigit(character);
                if (isHash) {
                    var resolution = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                        CommandName = "git",
                        Arguments = ["rev-parse", "--verify", "--quiet", "--end-of-options", $"{search}^{{commit}}"],
                        WorkingDirectory = gitRoot,
                        Timeout = TimeSpan.FromSeconds(5),
                        CancellationToken = cancellationToken
                    }, logger: null);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (resolution.ExitCode == 0) selectedCommit = resolution.Output.Trim();
                    else if (resolution.ExitCode != 1) {
                        throw new InvalidOperationException($"Could not search Git commits: {resolution.ErrorOutput.Trim()}");
                    }
                }
            }
            var arguments = new List<string>();
            if (selectedCommit is not null) {
                arguments.AddRange(["--no-walk", selectedCommit]);
            }
            else {
                if (search is not null) {
                    arguments.AddRange(["--fixed-strings", "--regexp-ignore-case", $"--grep={search}"]);
                }
                arguments.AddRange(["--branches", "--tags", "--remotes", "HEAD"]);
            }
            arguments.Add("--");
            return arguments;
        }

        /// <summary>
        /// Pins a user-supplied revision to a commit before it is used in diff commands.
        /// </summary>
        internal static async Task<string> ResolveCommitAsync(
            string gitRoot,
            string revision,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(revision);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["rev-parse", "--verify", "--end-of-options", $"{revision}^{{commit}}"],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) {
                throw new InvalidOperationException($"Could not resolve Git commit `{revision}`: {result.ErrorOutput.Trim()}");
            }
            return result.Output.Trim();
        }

        /// <summary>
        /// Returns a pinned commit's first parent, or the repository-format empty tree for a root commit.
        /// </summary>
        internal static async Task<string> GetCommitParentOrEmptyTreeAsync(
            string gitRoot,
            string commit,
            CancellationToken cancellationToken)
        {
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["cat-file", "-p", commit],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken,
                FailOnNonZeroExit = true
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var line in result.Output.Split('\n')) {
                if (string.IsNullOrWhiteSpace(line)) break;
                if (line.StartsWith("parent ", StringComparison.Ordinal)) return line[7..].Trim();
            }
            // Hash the empty tree without writing to the repository, including SHA-256 repositories.
            return Convert.ToHexStringLower(commit.Length == 64
                ? System.Security.Cryptography.SHA256.HashData("tree 0\0"u8)
                : System.Security.Cryptography.SHA1.HashData("tree 0\0"u8));
        }

        /// <summary>
        /// Reads source from a pinned commit rather than from the working tree.
        /// </summary>
        internal static async Task<byte[]> ReadCommitFileBytesAsync(
            string gitRoot,
            string commit,
            string gitPath,
            long maxBytes,
            CancellationToken cancellationToken)
        {
            var size = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["cat-file", "-s", $"{commit}:{gitPath}"],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken,
                FailOnNonZeroExit = true
            }, logger: null);
            if (!int.TryParse(size.Output.Trim(), out var length) || length < 0 || length > maxBytes) {
                throw new InvalidOperationException($"Source `{gitPath}` exceeds the supported snapshot size.");
            }
            using var process = new System.Diagnostics.Process {
                StartInfo = new System.Diagnostics.ProcessStartInfo {
                    FileName = "git",
                    ArgumentList = { "cat-file", "blob", $"{commit}:{gitPath}" },
                    WorkingDirectory = gitRoot,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            process.Start();
            try {
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                var bytes = new byte[length];
                await process.StandardOutput.BaseStream.ReadExactlyAsync(bytes, cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                var error = await errorTask;
                if (process.ExitCode != 0) {
                    throw new InvalidOperationException($"Could not read `{gitPath}` at `{commit}`: {error.Trim()}");
                }
                return bytes;
            }
            finally {
                if (!process.HasExited) {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }

        /// <summary>
        /// Adds a git --relative argument for non-root target workspaces.
        /// </summary>
        private static void AddRelativeArgument(List<string> arguments, string scopePath)
        {
            if (!string.IsNullOrWhiteSpace(scopePath) && !string.Equals(scopePath, ".", StringComparison.Ordinal)) {
                arguments.Add($"--relative={scopePath}");
            }
        }

        /// <summary>
        /// Parses nul-delimited git name-status output.
        /// </summary>
        private static IReadOnlyList<GitChangedPath> ParseChangedPaths(
            string output,
            string scopePath,
            StringComparer pathComparer)
        {
            if (string.IsNullOrEmpty(output)) {
                return [];
            }
            var tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var changes = new List<GitChangedPath>();
            for (int index = 0; index < tokens.Length;) {
                var status = tokens[index++].TrimToNull();
                if (status is null) {
                    continue;
                }
                var statusKind = char.ToUpperInvariant(status[0]);
                if (statusKind is 'R' or 'C') {
                    if (index + 1 >= tokens.Length) {
                        throw new InvalidOperationException("Git rename/copy name-status output was incomplete.");
                    }
                    var oldPath = ToScopeRelativePath(scopePath, tokens[index++], pathComparer);
                    var path = ToScopeRelativePath(scopePath, tokens[index++], pathComparer);
                    changes.Add(new GitChangedPath(
                        status,
                        path,
                        oldPath,
                        ToRootRelativePath(scopePath, path),
                        ToRootRelativePath(scopePath, oldPath)));
                    continue;
                }
                if (index >= tokens.Length) {
                    throw new InvalidOperationException("Git name-status output was incomplete.");
                }
                var changedPath = ToScopeRelativePath(scopePath, tokens[index++], pathComparer);
                changes.Add(new GitChangedPath(
                    status,
                    changedPath,
                    null,
                    ToRootRelativePath(scopePath, changedPath),
                    null));
            }
            return changes;
        }

        /// <summary>
        /// Gets untracked paths under a scope as added-file changes.
        /// </summary>
        private static async Task<IReadOnlyList<GitChangedPath>> GetUntrackedPathsAsync(
            string gitRoot,
            string scopePath,
            IReadOnlyList<string> excludedRootPaths,
            StringComparer pathComparer,
            CancellationToken cancellationToken)
        {
            var arguments = new List<string> {
                "-c",
                "core.quotepath=false",
                "--no-optional-locks",
                "ls-files",
                "--others",
                "--exclude-standard",
                "-z",
                "--",
                scopePath
            };
            AddExcludedPathSpecs(arguments, excludedRootPaths);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0 || string.IsNullOrEmpty(result.Output)) {
                return [];
            }
            return ProjectUntrackedPaths(result.Output, scopePath, pathComparer);
        }

        /// <summary>
        /// Gets untracked paths matching repository-root-relative path-specs.
        /// </summary>
        private static async Task<IReadOnlyList<GitChangedPath>> GetUntrackedPathsAsync(
            string gitRoot,
            string scopePath,
            IReadOnlyList<string> rootPathSpecs,
            IReadOnlyList<string> excludedRootPaths,
            StringComparer pathComparer,
            CancellationToken cancellationToken)
        {
            var pathSpecs = NormalizeGitRootPathSpecs(rootPathSpecs, pathComparer);
            if (pathSpecs.Count == 0) {
                return [];
            }
            var arguments = new List<string> {
                "-c",
                "core.quotepath=false",
                "--no-optional-locks",
                "ls-files",
                "--others",
                "--exclude-standard",
                "-z",
                "--"
            };
            arguments.AddRange(pathSpecs);
            AddExcludedPathSpecs(arguments, excludedRootPaths);
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = gitRoot,
                CancellationToken = cancellationToken
            }, logger: null);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0 || string.IsNullOrEmpty(result.Output)) {
                return [];
            }
            return ProjectUntrackedPaths(result.Output, scopePath, pathComparer);
        }

        /// <summary>
        /// Projects nul-delimited untracked Git paths into canonical change rows.
        /// </summary>
        private static IReadOnlyList<GitChangedPath> ProjectUntrackedPaths(
            string output,
            string scopePath,
            StringComparer pathComparer) =>
            [.. output
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeOutputPath)
                .Where(rootPath => !string.IsNullOrWhiteSpace(rootPath))
                .Select(rootPath => new GitChangedPath(
                    "A",
                    ToScopeRelativePath(scopePath, rootPath, pathComparer),
                    null,
                    rootPath,
                    null,
                    IsUntracked: true))];

        /// <summary>
        /// Converts a repository-root-relative path to the scoped relative path returned by git diff --relative.
        /// </summary>
        private static string ToScopeRelativePath(
            string scopePath,
            string rootPath,
            StringComparer pathComparer)
        {
            rootPath = NormalizeOutputPath(rootPath);
            scopePath = NormalizeOutputPath(scopePath);
            if (string.IsNullOrWhiteSpace(scopePath) || string.Equals(scopePath, ".", StringComparison.Ordinal)) {
                return rootPath;
            }
            if (pathComparer.Equals(rootPath, scopePath)) {
                return ".";
            }
            var comparison = pathComparer.Equals("a", "A")
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return rootPath.StartsWith(scopePath.TrimEnd('/') + "/", comparison)
                ? rootPath[(scopePath.TrimEnd('/').Length + 1)..]
                : rootPath;
        }

        /// <summary>
        /// Converts a path returned under the git relative scope to a repository-root-relative path-spec.
        /// </summary>
        private static string ToRootRelativePath(string scopePath, string path)
        {
            path = NormalizeOutputPath(path);
            if (string.IsNullOrWhiteSpace(scopePath) || string.Equals(scopePath, ".", StringComparison.Ordinal)) {
                return path;
            }
            return $"{scopePath.TrimEnd('/')}/{path}".TrimStart('/');
        }

        /// <summary>
        /// Normalizes a path emitted by git to slash-separated relative form.
        /// </summary>
        private static string NormalizeOutputPath(string path) =>
            PathUtils.NormalizePathToUnixStyle(path?.Trim() ?? string.Empty).TrimStart('/');

        /// <summary>
        /// Normalizes root-relative git path-specs.
        /// </summary>
        private static IReadOnlyList<string> NormalizeGitRootPathSpecs(
            IReadOnlyList<string> pathSpecs,
            StringComparer pathComparer) =>
            [.. (pathSpecs ?? [])
                .Select(path => NormalizeOutputPath(path).TrimEnd('/'))
                .Where(path => !string.IsNullOrWhiteSpace(path) && path is not ".")
                .Distinct(pathComparer)];

        /// <summary>
        /// Adds git path-spec excludes for repository- or working-directory-relative paths.
        /// </summary>
        private static void AddExcludedPathSpecs(List<string> arguments, IReadOnlyList<string> excludedPaths)
        {
            foreach (var excludedPath in excludedPaths ?? []) {
                var normalizedPath = NormalizeOutputPath(excludedPath).TrimEnd('/');
                if (string.IsNullOrWhiteSpace(normalizedPath) || normalizedPath is ".") {
                    continue;
                }
                arguments.Add($":(exclude){normalizedPath}");
            }
        }

        /// <summary>
        /// Gets the list of changed files under a specific path in the repository.
        /// </summary>
        /// <param name="path">Optional path to filter changes; if null, returns all changes in the repo.</param>
        /// <param name="workingDirectory">Optional directory to run git from; defaults to current directory or path's directory.</param>
        /// <param name="excludedPaths">Optional git path-spec excludes relative to the working directory.</param>
        /// <returns>A list of changed file paths relative to the working directory, or empty if not in a git repo.</returns>
        public static async Task<List<string>> GetChangedFilesInPathAsync(
            string path = null,
            string workingDirectory = null,
            IReadOnlyList<string> excludedPaths = null)
        {
            try {
                // Determine working directory.
                var effectiveWorkingDir = workingDirectory
                    ?? (path is not null && Directory.Exists(path) ? path : null)
                    ?? (path is not null ? Path.GetDirectoryName(path) : null)
                    ?? Directory.GetCurrentDirectory();
                string workingDirPrefix = null;
                var repositoryRoot = await GetRepositoryRootAsync(logger: null, workingDirectory: effectiveWorkingDir);
                if (!string.IsNullOrWhiteSpace(repositoryRoot)) {
                    var relativePrefix = Path.GetRelativePath(repositoryRoot, effectiveWorkingDir);
                    if (!string.IsNullOrWhiteSpace(relativePrefix) &&
                        !string.Equals(relativePrefix, ".", StringComparison.Ordinal)) {
                        workingDirPrefix = relativePrefix
                            .Replace(Path.DirectorySeparatorChar, '/')
                            .Replace(Path.AltDirectorySeparatorChar, '/')
                            .TrimEnd('/');
                    }
                }
                // Build git arguments.
                var arguments = new List<string> { "status", "--porcelain", "--", path ?? "." };
                AddExcludedPathSpecs(arguments, excludedPaths);
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = [.. arguments],
                    WorkingDirectory = effectiveWorkingDir,
                    Timeout = TimeSpan.FromMilliseconds(10000)
                };
                var result = await ProcessUtils.RunAsync(options, logger: null);
                if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output)) {
                    return [];
                }
                // Parse the porcelain output: first 2 chars are status, then space, then path.
                var changedFiles = new List<string>();
                foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
                    if (line.Length > 3) {
                        var filePath = line[3..].Trim();
                        // Handle renamed files (old -> new).
                        var arrowIndex = filePath.IndexOf(" -> ", StringComparison.Ordinal);
                        if (arrowIndex >= 0) {
                            filePath = filePath[(arrowIndex + 4)..];
                        }
                        if (!string.IsNullOrWhiteSpace(workingDirPrefix)) {
                            var normalizedPath = filePath
                                .Replace(Path.DirectorySeparatorChar, '/')
                                .Replace(Path.AltDirectorySeparatorChar, '/');
                            if (string.Equals(normalizedPath, workingDirPrefix, StringComparison.OrdinalIgnoreCase)) {
                                filePath = ".";
                            }
                            else if (normalizedPath.StartsWith(workingDirPrefix + "/", StringComparison.OrdinalIgnoreCase)) {
                                filePath = normalizedPath[(workingDirPrefix.Length + 1)..];
                            }
                        }
                        changedFiles.Add(filePath);
                    }
                }
                return changedFiles;
            }
            catch {
                return [];
            }
        }

        /// <summary>
        /// Lists tracked and untracked repository files within the specified path scope.
        /// Returned paths are relative to the working directory.
        /// </summary>
        /// <param name="path">Optional path scope; defaults to the working directory.</param>
        /// <param name="workingDirectory">Optional directory to run git from; defaults to current directory.</param>
        /// <returns>Tracked and untracked file sets relative to the working directory.</returns>
        public static async Task<(HashSet<string> TrackedFiles, HashSet<string> UntrackedFiles)> GetRepositoryFilesInPathAsync(
            string path = null, string workingDirectory = null)
        {
            try {
                var effectiveWorkingDir = workingDirectory
                    ?? (path is not null && Directory.Exists(path) ? path : null)
                    ?? (path is not null ? Path.GetDirectoryName(path) : null)
                    ?? Directory.GetCurrentDirectory();
                var scopedPath = NormalizeGitPathSpec(path, effectiveWorkingDir);
                var trackedFiles = await RunGitPathListAsync(
                    ["ls-files", "--cached", "-z", "--", scopedPath],
                    effectiveWorkingDir);
                var untrackedFiles = await RunGitPathListAsync(
                    ["ls-files", "--others", "--exclude-standard", "-z", "--", scopedPath],
                    effectiveWorkingDir);
                return (trackedFiles, untrackedFiles);
            }
            catch {
                return ([], []);
            }
        }

        /// <summary>
        /// Normalizes a git path spec to be relative to the working directory.
        /// </summary>
        private static string NormalizeGitPathSpec(string path, string workingDirectory)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return ".";
            }
            if (!Path.IsPathRooted(path)) {
                return path;
            }
            var relativePath = Path.GetRelativePath(workingDirectory, path);
            return string.IsNullOrWhiteSpace(relativePath) || string.Equals(relativePath, ".", StringComparison.Ordinal)
                ? "."
                : relativePath.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        }

        /// <summary>
        /// Runs a git path-listing command and returns normalized paths relative to the working directory.
        /// </summary>
        private static async Task<HashSet<string>> RunGitPathListAsync(
            IEnumerable<string> arguments,
            string workingDirectory)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var options = new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = [.. arguments],
                WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                Timeout = TimeSpan.FromMilliseconds(10000)
            };
            var commandResult = await ProcessUtils.RunAsync(options, logger: null);
            if (commandResult.ExitCode != 0 || string.IsNullOrEmpty(commandResult.Output)) {
                return result;
            }
            foreach (var path in commandResult.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)) {
                var normalizedPath = path
                    .Replace(Path.DirectorySeparatorChar, '/')
                    .Replace(Path.AltDirectorySeparatorChar, '/');
                result.Add(normalizedPath);
            }
            return result;
        }

        /// <summary>
        /// Gets the git object hash for a file using `git hash-object`.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <returns>The git hash of the file, or null if not in a git repo or file not found.</returns>
        public static async Task<string> GetFileHashAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return null;
            }
            try {
                var workingDirectory = Path.GetDirectoryName(filePath);
                var options = new ProcessUtils.ProcessOptions {
                    CommandName = "git",
                    Arguments = ["hash-object", filePath],
                    WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
                    Timeout = TimeSpan.FromMilliseconds(5000)
                };
                var result = await ProcessUtils.RunAsync(options, logger: null);
                if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output)) {
                    return result.Output.Trim();
                }
            }
            catch {
                // Git not available or not in a git repository.
            }
            return null;
        }

        /// <summary>
        /// Checks whether a file is tracked by git.
        /// </summary>
        /// <param name="filePath">The absolute path of the file.</param>
        /// <param name="workingDirectory">The git working directory.</param>
        /// <returns>True if the file is tracked, false otherwise.</returns>
        public static async Task<bool> IsFileTrackedAsync(string filePath, string workingDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) {
                return false;
            }
            var effectiveDir = workingDirectory ?? Path.GetDirectoryName(filePath)
                ?? Directory.GetCurrentDirectory();
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["ls-files", "--error-unmatch", filePath],
                WorkingDirectory = effectiveDir,
                Timeout = TimeSpan.FromMilliseconds(10000)
            }, logger: null);
            return result.ExitCode == 0;
        }

        /// <summary>
        /// Gets the unified diff of a tracked file against its last committed version.
        /// </summary>
        /// <param name="filePath">The absolute path of the file to diff.</param>
        /// <param name="workingDirectory">The git working directory.</param>
        /// <returns>The diff output if there are changes, empty string if unchanged, or null on error.</returns>
        public static async Task<string> GetFileDiffAsync(string filePath, string workingDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) {
                return null;
            }
            var effectiveDir = workingDirectory ?? Path.GetDirectoryName(filePath)
                ?? Directory.GetCurrentDirectory();
            var result = await ProcessUtils.RunAsync(new ProcessUtils.ProcessOptions {
                CommandName = "git",
                Arguments = ["diff", "HEAD", "--", filePath],
                WorkingDirectory = effectiveDir,
                Timeout = TimeSpan.FromMilliseconds(10000)
            }, logger: null);
            if (result.ExitCode != 0) {
                return null;
            }
            return string.IsNullOrWhiteSpace(result.Output) ? string.Empty : result.Output.TrimEnd();
        }

        /// <summary>
        /// Finds subdirectories that are roots of nested git repositories.
        /// </summary>
        /// <param name="rootPath">The root directory to scan.</param>
        /// <returns>A list of relative paths to nested repository roots.</returns>
        /// <remarks>
        /// A nested repository is detected by the presence of a <c>.git</c> directory or file
        /// (submodules use a <c>.git</c> file pointing to the parent's <c>.git/modules/</c>).
        /// The root directory's own <c>.git</c> is not considered a nested repository.
        /// </remarks>
        public static List<string> FindNestedRepositoryRoots(string rootPath)
        {
            var nestedRoots = new List<string>();
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) {
                return nestedRoots;
            }
            FindNestedRepositoryRootsRecursive(rootPath, rootPath, nestedRoots);
            return nestedRoots;
        }

        /// <summary>
        /// Recursively scans directories for nested git repository roots.
        /// </summary>
        private static void FindNestedRepositoryRootsRecursive(
            string rootPath, string currentPath, List<string> results)
        {
            string[] subDirs;
            try {
                subDirs = Directory.GetDirectories(currentPath);
            }
            catch (UnauthorizedAccessException) {
                return;
            }
            catch (DirectoryNotFoundException) {
                return;
            }
            foreach (var subDir in subDirs) {
                var dirName = Path.GetFileName(subDir);
                // Skip hidden directories (including .git itself).
                if (dirName.StartsWith('.')) {
                    continue;
                }
                // Check if this subdirectory is a nested repo root.
                var gitPath = Path.Combine(subDir, ".git");
                if (Directory.Exists(gitPath) || File.Exists(gitPath)) {
                    // Found a nested repo — record relative path and don't recurse into it.
                    var relativePath = Path.GetRelativePath(rootPath, subDir);
                    results.Add(relativePath);
                    continue;
                }
                // Not a nested repo, keep searching deeper.
                FindNestedRepositoryRootsRecursive(rootPath, subDir, results);
            }
        }
    }
}