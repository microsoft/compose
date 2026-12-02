////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      execution_policy.cs
//
//  Abstract:
//      Execution policy model types and enforcement helpers for Copilot sessions.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.CodeAnalysis;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.Logging;

namespace Compose.Agents
{
    /// <summary>
    /// Declarative policy defining the permissions and boundaries for an agent session.
    /// </summary>
    public sealed record ExecutionPolicy
    {
        /// <summary>
        /// The allowed working directory.
        /// </summary>
        /// <remarks>
        /// Paths outside this boundary are rejected.
        /// When null, path boundary enforcement is disabled.
        /// </remarks>
        public string WorkspaceBoundary { get; init; }

        /// <summary>
        /// The root workspace boundary.
        /// </summary>
        /// <remarks>
        /// Only used when the root workspace differs from <see cref="WorkspaceBoundary"/>.
        /// </remarks>
        public string RootWorkspaceBoundary { get; init; }

        /// <summary>
        /// The state directory for the active operation.
        /// </summary>
        /// <remarks>
        /// Files under this directory are blocked except for explicit context and scratch paths.
        /// When null, state checks are disabled.
        /// </remarks>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Model-readable transform context directory.
        /// </summary>
        /// <remarks>
        /// Writes remain denied.
        /// </remarks>
        public string ContextDirectory { get; init; }

        /// <summary>
        /// Model-readable and writable scratch directory for the current session.
        /// </summary>
        public string ScratchDirectory { get; init; }

        /// <summary>
        /// Sensitive roots denied even when general reads outside the workspace are allowed.
        /// </summary>
        public IReadOnlyList<string> ProtectedDirectories { get; init; } = [];

        /// <summary>
        /// Workspace-relative or absolute globs denying all file access.
        /// </summary>
        public IReadOnlyList<string> DeniedPaths { get; init; } = [];

        /// <summary>
        /// Filter settings for applying fine-grained allow/deny rules on the workspace.
        /// </summary>
        public FilterSettings Filters { get; init; }

        /// <summary>
        /// Filter settings for applying fine-grained allow/deny rules on the root workspace.
        /// </summary>
        /// <remarks>
        /// Only used when the root workspace differs from <see cref="WorkspaceBoundary"/>.
        /// </remarks>
        public FilterSettings RootFilters { get; init; }

        /// <summary>
        /// When true, all write operations are blocked regardless of path.
        /// </summary>
        public bool ReadOnly { get; init; }

        /// <summary>
        /// When false, Git commands that can modify repository state are blocked.
        /// </summary>
        public bool AllowGitWrites { get; init; }

        /// <summary>
        /// When true, read operations are allowed outside the workspace boundary.
        /// </summary>
        public bool AllowReadsOutsideBoundary { get; init; } = true;

        /// <summary>
        /// When false, read and search operations into nested repositories are blocked.
        /// </summary>
        public bool AllowReadsInNestedRepos { get; init; } = true;

        /// <summary>
        /// When false, write operations into nested repositories are blocked.
        /// </summary>
        public bool AllowWritesInNestedRepos { get; init; }

        /// <summary>
        /// Absolute directory paths that must not be treated as nested repositories even
        /// when their on-disk layout makes them look like one (i.e., they contain a
        /// <c>.git</c> entry). Used at the root level so that target workspaces nested
        /// inside an outer workspace repository are still accessible; the nested-repo
        /// exclusion is intended for repositories inside each target, not for the
        /// targets themselves.
        /// </summary>
        public HashSet<string> NestedRepoExceptions { get; init; }
    }

    /// <summary>
    /// Summary observation emitted by execution policy hooks.
    /// </summary>
    public sealed record AgentPolicyEvent
    {
        /// <summary>
        /// Event kind, such as <c>agent.policy.denied</c> or <c>agent.policy.filtered</c>.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Tool name associated with the policy event.
        /// </summary>
        public string ToolName { get; init; }

        /// <summary>
        /// Human-readable policy reason or summary.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Number of result lines removed by post-tool filtering.
        /// </summary>
        public int RemovedCount { get; init; }

        /// <summary>
        /// Number of result lines left after post-tool filtering.
        /// </summary>
        public int RemainingCount { get; init; }

        /// <summary>
        /// Search result paths removed by post-tool filtering.
        /// </summary>
        public IReadOnlyList<string> RemovedPaths { get; init; }
    }

    /// <summary>
    /// Enforces <see cref="ExecutionPolicy"/> rules during an agent session.
    /// </summary>
    public static class PolicyEnforcer
    {
        /// <summary>
        /// Precomputed execution policy state shared by hook handlers.
        /// </summary>
        private sealed class HookContext
        {
            /// <summary>
            /// Execution policy currently being enforced.
            /// </summary>
            public ExecutionPolicy Policy { get; init; }

            /// <summary>
            /// Logger used for policy diagnostics.
            /// </summary>
            public ILogger Logger { get; init; }

            /// <summary>
            /// Optional observer for policy-hook events.
            /// </summary>
            public Action<AgentPolicyEvent> OnPolicyEvent { get; init; }

            /// <summary>
            /// Workspace contract scope matcher where a hit means the path is in scope.
            /// </summary>
            public Matcher ScopeMatcher { get; init; }

            /// <summary>
            /// Root-workspace contract scope matcher where a hit means the path is in scope.
            /// </summary>
            public Matcher RootScopeMatcher { get; init; }

            /// <summary>
            /// Absolute-path matcher where a hit denies reads, writes, and search results.
            /// </summary>
            public Matcher AccessDenyMatcher { get; init; }

            /// <summary>
            /// Normalized workspace boundary path.
            /// </summary>
            public string NormalizedWorkspace { get; init; }

            /// <summary>
            /// Normalized root workspace boundary path.
            /// </summary>
            public string NormalizedRootWorkspace { get; init; }

            /// <summary>
            /// Normalized state directory path.
            /// </summary>
            public string NormalizedStateDir { get; init; }

            /// <summary>
            /// Normalized transform context directory path.
            /// </summary>
            public string NormalizedContextDir { get; init; }

            /// <summary>
            /// Normalized current-session scratch directory path.
            /// </summary>
            public string NormalizedScratchDir { get; init; }

            /// <summary>
            /// Normalized sensitive roots denied outside explicit exceptions.
            /// </summary>
            public IReadOnlyList<string> NormalizedProtectedDirs { get; init; } = [];

            /// <summary>
            /// Normalized temporary directory path when reads are allowed.
            /// </summary>
            public string NormalizedTempDir { get; init; }

            /// <summary>
            /// Whether nested repository exclusions should be checked for individual paths.
            /// </summary>
            public bool ExcludeNestedRepos { get; init; }

            /// <summary>
            /// Normalized nested repository roots that should not be treated as nested repositories.
            /// </summary>
            public HashSet<string> NestedRepoExceptions { get; init; }

            /// <summary>
            /// Path-local nested repository checks cached for this session.
            /// </summary>
            public ConcurrentDictionary<string, bool> NestedRepoPathCache { get; init; }

            /// <summary>
            /// Known directory prefixes used to parse search results.
            /// </summary>
            public List<string> KnownDirPrefixes { get; init; }

            /// <summary>
            /// String comparison used for normalized path checks.
            /// </summary>
            public StringComparison PathComparison { get; init; }
        }

        /// <summary>
        /// Tools that create or modify files.
        /// </summary>
        internal static readonly HashSet<string> WriteTools = [
            CopilotTools.ApplyPatch,
            CopilotTools.Edit
        ];

        /// <summary>
        /// Tools that read specific file paths and must respect sandbox boundaries
        /// and filter patterns.
        /// </summary>
        internal static readonly HashSet<string> ReadTools = [
            CopilotTools.View
        ];

        /// <summary>
        /// Creates session hooks that enforce the specified execution policy.
        /// Each check returns a denial with a contextual reason on failure.
        /// </summary>
        public static SessionHooks CreateHooks(
            ExecutionPolicy policy,
            ILogger logger = null,
            Action<AgentPolicyEvent> onPolicyEvent = null)
        {
            ArgumentNullException.ThrowIfNull(policy);
            var context = BuildHookContext(policy, logger, onPolicyEvent);
            return new SessionHooks {
                OnPreToolUse = CreatePreToolCallHandler(context),
                OnPostToolUse = CreatePostToolCallHandler(context)
            };
        }

        /// <summary>
        /// Builds precomputed execution policy state shared by hook handlers.
        /// </summary>
        private static HookContext BuildHookContext(
            ExecutionPolicy policy,
            ILogger logger,
            Action<AgentPolicyEvent> onPolicyEvent)
        {
            // Normalize the main policy boundaries once up front.
            var normalizedWorkspace = !string.IsNullOrWhiteSpace(policy.WorkspaceBoundary)
                ? PathUtils.Normalize(policy.WorkspaceBoundary)
                : null;
            var normalizedRootWorkspace = !string.IsNullOrWhiteSpace(policy.RootWorkspaceBoundary)
                ? PathUtils.Normalize(policy.RootWorkspaceBoundary)
                : null;
            var normalizedStateDir = !string.IsNullOrWhiteSpace(policy.StateDirectory)
                ? PathUtils.Normalize(policy.StateDirectory)
                : null;
            var normalizedContextDir = !string.IsNullOrWhiteSpace(policy.ContextDirectory)
                ? PathUtils.Normalize(policy.ContextDirectory)
                : null;
            var normalizedScratchDir = !string.IsNullOrWhiteSpace(policy.ScratchDirectory)
                ? PathUtils.Normalize(policy.ScratchDirectory)
                : null;
            var normalizedProtectedDirs = (policy.ProtectedDirectories ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(PathUtils.Normalize)
                .Distinct(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
                .OrderByDescending(path => path.Length)
                .ToList();
            // Optionally allow reads under the OS temp directory.
            bool excludeTempDir = (policy.RootFilters?.ExcludeTemp ?? policy.Filters?.ExcludeTemp) == true;
            var normalizedTempDir = !excludeTempDir ? PathUtils.Normalize(Path.GetTempPath()) : null;
            bool excludeNestedRepos = (policy.Filters?.ExcludeNestedRepos ?? false) ||
                (policy.RootFilters?.ExcludeNestedRepos ?? false);
            // Normalize opt-in exceptions once so target workspaces that happen to be
            // nested inside an outer root workspace are preserved as accessible paths.
            HashSet<string> normalizedNestedRepoExceptions = null;
            if (excludeNestedRepos && policy.NestedRepoExceptions is { Count: > 0 }) {
                normalizedNestedRepoExceptions = new HashSet<string>(
                    OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal);
                foreach (var exception in policy.NestedRepoExceptions) {
                    if (!string.IsNullOrWhiteSpace(exception)) {
                        normalizedNestedRepoExceptions.Add(PathUtils.Normalize(exception));
                    }
                }
            }
            // Order known directory prefixes longest-first for search result parsing.
            var knownDirPrefixes = new List<string>();
            foreach (var dir in new[] {
                normalizedWorkspace,
                normalizedRootWorkspace,
                normalizedStateDir,
                normalizedContextDir,
                normalizedScratchDir,
                normalizedTempDir
            }.Concat(normalizedProtectedDirs)) {
                if (dir is not null) {
                    knownDirPrefixes.Add(
                        dir.EndsWith(Path.DirectorySeparatorChar)
                            ? dir
                            : dir + Path.DirectorySeparatorChar);
                }
            }
            knownDirPrefixes.Sort((a, b) => b.Length.CompareTo(a.Length));
            // Freeze the precomputed values into the shared hook context.
            return new HookContext {
                Policy = policy,
                Logger = logger,
                OnPolicyEvent = onPolicyEvent,
                ScopeMatcher = BuildFilterMatcher(policy.Filters),
                RootScopeMatcher = BuildFilterMatcher(policy.RootFilters),
                AccessDenyMatcher = BuildAccessDenyMatcher(policy.DeniedPaths, normalizedRootWorkspace ?? normalizedWorkspace),
                NormalizedWorkspace = normalizedWorkspace,
                NormalizedRootWorkspace = normalizedRootWorkspace,
                NormalizedStateDir = normalizedStateDir,
                NormalizedContextDir = normalizedContextDir,
                NormalizedScratchDir = normalizedScratchDir,
                NormalizedProtectedDirs = normalizedProtectedDirs,
                NormalizedTempDir = normalizedTempDir,
                ExcludeNestedRepos = excludeNestedRepos && normalizedWorkspace is not null,
                NestedRepoExceptions = normalizedNestedRepoExceptions,
                NestedRepoPathCache = new ConcurrentDictionary<string, bool>(
                    OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal),
                KnownDirPrefixes = knownDirPrefixes,
                PathComparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal
            };
        }

        /// <summary>
        /// Creates the pre-tool-call execution policy handler.
        /// </summary>
        private static Func<PreToolUseHookInput, HookInvocation, Task<PreToolUseHookOutput>> CreatePreToolCallHandler(HookContext context) =>
            (input, _) => {
                var result = HandlePreToolCall(context, input);
                if (IsDenied(result)) {
                    context.OnPolicyEvent?.Invoke(new AgentPolicyEvent {
                        Kind = "agent.policy.denied",
                        ToolName = input.ToolName,
                        Reason = result.PermissionDecisionReason
                    });
                }
                return Task.FromResult(result);
            };

        /// <summary>
        /// Creates the post-tool-call execution policy handler.
        /// </summary>
        private static Func<PostToolUseHookInput, HookInvocation, Task<PostToolUseHookOutput>> CreatePostToolCallHandler(HookContext context) =>
            (input, _) => Task.FromResult(HandlePostToolCall(context, input));

        /// <summary>
        /// Applies pre-tool-call execution policy checks to a single tool invocation.
        /// </summary>
        private static PreToolUseHookOutput HandlePreToolCall(HookContext context, PreToolUseHookInput input)
        {
            var terminalDenialReason = GetTerminalDenialReason(context, input);
            if (terminalDenialReason is not null) {
                return Deny(terminalDenialReason);
            }
            bool isWriteTool = WriteTools.Contains(input.ToolName);
            bool isSearchTool = input.ToolName is CopilotTools.Rg or CopilotTools.Glob;
            // Collect candidate paths and apply the generic path-based checks first.
            bool isPathTool = isWriteTool || ReadTools.Contains(input.ToolName);
            var paths = CollectCandidatePaths(context, input, isWriteTool);
            if (paths.Count == 0) {
                return HandleMissingTargetPath(context, input, isPathTool);
            }
            var validationResult = ValidateTargetPaths(context, input, paths, isWriteTool, isSearchTool);
            if (validationResult is not null) {
                return validationResult;
            }
            // Apply the rg-specific glob scope check after path validation succeeds.
            var rgScopeDenialReason = GetRgScopeDenialReason(context, input);
            return rgScopeDenialReason is not null ? Deny(rgScopeDenialReason) : Allow();
        }

        /// <summary>
        /// Enforces command-level terminal restrictions that cannot be expressed as path boundaries.
        /// </summary>
        private static string GetTerminalDenialReason(HookContext context, PreToolUseHookInput input)
        {
            if (!context.Policy.ReadOnly && context.Policy.AllowGitWrites) {
                return null;
            }
            if (input.ToolName is CopilotTools.WriteBash or CopilotTools.WritePowerShell) {
                return "Git read-only policy denied interactive terminal input because subsequent commands cannot be inspected.";
            }
            if (input.ToolName is not (CopilotTools.Bash or CopilotTools.PowerShell)) {
                return null;
            }
            var command = ToolCallParser.TryGetCommandArg(input.ToolArgs).TrimToNull();
            if (command is null) {
                return "Git read-only policy denied the terminal call because its command could not be inspected.";
            }
            if (GitCommandPolicy.HasNonInspectableShellInput(command)) {
                return "Git read-only policy denied an interactive nested shell because subsequent commands cannot be inspected.";
            }
            if (GitCommandPolicy.TryFindDisallowedGitCommand(command, out var gitCommand)) {
                return $"Git read-only policy denied `{gitCommand}` because it may modify Git state.";
            }
            return null;
        }

        /// <summary>
        /// Applies post-tool-call result filtering to <c>rg</c> and <c>glob</c> output.
        /// </summary>
        private static PostToolUseHookOutput HandlePostToolCall(HookContext context, PostToolUseHookInput input)
        {
            // Ignore tools that do not return searchable path-based output.
            if (input.ToolName is not (CopilotTools.Rg or CopilotTools.Glob)) {
                return null;
            }
            // Extract the text payload that is surfaced back to the model.
            var text = ToolCallParser.TryGetTextResultForModel(input.ToolResult);
            if (text is null) {
                return null;
            }
            // Filter each returned line against the current execution policy.
            bool isRg = input.ToolName is CopilotTools.Rg;
            var searchPath = ToolCallParser.TryGetPathArg(input.ToolArgs);
            var searchRoot = string.IsNullOrWhiteSpace(searchPath)
                ? context.NormalizedWorkspace
                : PathUtils.Normalize(searchPath, context.NormalizedWorkspace);
            var lines = text.Split('\n');
            var filtered = new List<string>(lines.Length);
            var removedPaths = new List<string>();
            bool anyRemoved = false;
            foreach (var line in lines) {
                if (string.IsNullOrWhiteSpace(line)) {
                    filtered.Add(line);
                    continue;
                }
                var normalizedFilePath = TryResolveSearchResultPath(context, line, isRg, searchRoot);
                if (normalizedFilePath is null) {
                    filtered.Add(line);
                    continue;
                }
                if (!IsSearchResultAllowed(context, normalizedFilePath)) {
                    anyRemoved = true;
                    removedPaths.Add(PathUtils.NormalizePathToUnixStyle(normalizedFilePath));
                    continue;
                }
                filtered.Add(line);
            }
            // Leave the tool result untouched when every line is still allowed.
            if (!anyRemoved) {
                return null;
            }
            // Replace a fully filtered result with a clear policy message.
            var filteredText = string.Join("\n", filtered);
            if (string.IsNullOrWhiteSpace(filteredText)) {
                filteredText = "No results after applying policy rules.";
            }
            context.OnPolicyEvent?.Invoke(new AgentPolicyEvent {
                Kind = "agent.policy.filtered",
                ToolName = input.ToolName,
                Reason = "Tool result filtered by policy rules.",
                RemovedCount = Math.Max(0, lines.Length - filtered.Count),
                RemainingCount = filtered.Count,
                RemovedPaths = [.. removedPaths.Distinct(StringComparer.OrdinalIgnoreCase)]
            });
            context.Logger?.LogDebug(
                "Filtered `{ToolName}`: `{Before}` lines → `{After}` lines",
                input.ToolName, lines.Length, filtered.Count);
            return new PostToolUseHookOutput {
                ModifiedResult = filteredText
            };
        }

        /// <summary>
        /// Collects candidate file paths from a tool invocation for policy validation.
        /// </summary>
        private static IReadOnlyList<string> CollectCandidatePaths(
            HookContext context, PreToolUseHookInput input, bool isWriteTool)
        {
            // Prefer explicit write targets for multi-file tools such as apply_patch.
            IReadOnlyList<ToolWriteTarget> writeTargets = isWriteTool
                ? ToolCallParser.TryGetWriteTargets(input.ToolName, input.ToolArgs)
                : [];
            var paths = new List<string>();
            foreach (var target in writeTargets) {
                if (!string.IsNullOrWhiteSpace(target.Path)) {
                    paths.Add(target.Path);
                }
            }
            // Fall back to a direct path argument when no write targets were extracted.
            if (paths.Count == 0) {
                var path = ToolCallParser.TryGetPathArg(input.ToolArgs);
                if (!string.IsNullOrWhiteSpace(path)) {
                    paths.Add(path);
                }
            }
            // Derive a static search root from glob patterns when the tool does not expose a path.
            if (paths.Count == 0) {
                if (input.ToolName is CopilotTools.Glob) {
                    var path = ToolCallParser.TryGetStaticPrefixFromGlobPattern(
                        input.ToolArgs, context.NormalizedWorkspace);
                    if (!string.IsNullOrWhiteSpace(path)) {
                        paths.Add(path);
                    }
                }
                else if (input.ToolName is CopilotTools.Rg) {
                    var path = ToolCallParser.TryGetStaticPrefixFromGlobPattern(
                        input.ToolArgs, context.NormalizedWorkspace, propertyName: "glob");
                    if (!string.IsNullOrWhiteSpace(path)) {
                        paths.Add(path);
                    }
                }
            }
            // Deduplicate once every extraction path has been considered.
            return [.. paths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Returns the standard fail-closed result for path tools without an identifiable target path.
        /// </summary>
        private static PreToolUseHookOutput HandleMissingTargetPath(
            HookContext context, PreToolUseHookInput input, bool isPathTool)
        {
            // Only fail closed when a path-based tool should have identified a concrete target.
            if (!isPathTool || context.NormalizedWorkspace is null) {
                return Allow();
            }
            // Capture a short argument preview to keep the denial diagnostic useful.
            var argsPreview = ToolCallParser.TryGetRawToolText(input.ToolArgs);
            if (string.IsNullOrEmpty(argsPreview)) {
                argsPreview = input.ToolArgs?.GetType().FullName ?? "null";
            }
            else {
                argsPreview = argsPreview[..Math.Min(argsPreview.Length, 200)];
            }
            context.Logger?.LogDebug(
                "Policy denied `{ToolName}` because could not extract path from args: {Args}",
                input.ToolName, argsPreview);
            // Deny because the call could not be mapped to a file within policy boundaries.
            return Deny(
                $"Access denied: could not determine the file path for '{input.ToolName}'. " +
                $"Ensure the tool arguments identify the target path.");
        }

        /// <summary>
        /// Validates collected target paths and aggregates <c>apply_patch</c> denials when needed.
        /// </summary>
        private static PreToolUseHookOutput ValidateTargetPaths(
            HookContext context,
            PreToolUseHookInput input,
            IReadOnlyList<string> paths,
            bool isWriteTool,
            bool isSearchTool)
        {
            // Aggregate apply_patch denials so one response can list every blocked target.
            List<(string Path, string Reason)> applyPatchDeniedPaths =
                input.ToolName is CopilotTools.ApplyPatch ? [] : null;
            foreach (var path in paths) {
                var denialReason = GetPathDenialReason(
                    context, input.ToolName, path, isWriteTool, isSearchTool);
                if (denialReason is null) {
                    continue;
                }
                // apply_patch keeps collecting denied paths; other tools fail on the first denial.
                if (applyPatchDeniedPaths is not null) {
                    applyPatchDeniedPaths.Add((path, denialReason));
                    continue;
                }
                return Deny(denialReason);
            }
            // Surface the grouped patch denial after every target has been checked.
            if (applyPatchDeniedPaths is { Count: > 0 }) {
                return Deny(BuildApplyPatchDeniedMessage(applyPatchDeniedPaths));
            }
            return null;
        }

        /// <summary>
        /// Returns the denial reason for a single path-based tool target, or null when allowed.
        /// </summary>
        private static string GetPathDenialReason(
            HookContext context, string toolName, string path, bool isWriteTool, bool isSearchTool)
        {
            // Normalize relative paths against the active workspace before checking policy rules.
            var normalizedPath = context.NormalizedWorkspace is not null && !PathUtils.IsAbsolute(path)
                ? PathUtils.Normalize(path, context.NormalizedWorkspace)
                : PathUtils.Normalize(path);
            if (IsAccessDenied(context, normalizedPath)) {
                return $"Access denied: the path '{path}' matches an access.deny pattern.";
            }
            bool contextPathAllowed = PathUtils.IsUnderDirectory(
                normalizedPath,
                context.NormalizedContextDir);
            bool scratchPathAllowed = PathUtils.IsUnderDirectory(
                normalizedPath,
                context.NormalizedScratchDir);
            bool scratchWriteAllowed = isWriteTool && scratchPathAllowed;
            if (PathUtils.IsUnderAnyDirectory(normalizedPath, context.NormalizedProtectedDirs)
                && !contextPathAllowed
                && !scratchPathAllowed) {
                context.Logger?.LogDebug(
                    "Policy denied `{ToolName}` because path is inside a protected root (path=`{Path}`)",
                    toolName,
                    path);
                return $"Access denied: the path '{path}' is inside protected application state.";
            }
            if (context.Policy.ReadOnly && isWriteTool && !scratchWriteAllowed) {
                context.Logger?.LogDebug("Policy denied `{ToolName}` because of read-only write", toolName);
                return
                    "Access denied: this is a read-only session. " +
                    $"The tool '{toolName}' is not permitted.";
            }
            // Enforce the workspace boundary with explicit exceptions for artifacts, temp, and reads.
            if (context.NormalizedWorkspace is not null &&
                !PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedWorkspace)) {
                if (context.NormalizedStateDir is not null &&
                    PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedStateDir) &&
                    (contextPathAllowed || scratchPathAllowed)) {
                    // Allowed transform context or current-session scratch access.
                }
                else if (context.NormalizedTempDir is not null &&
                    (isWriteTool || context.Policy.AllowReadsOutsideBoundary) &&
                    PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedTempDir)) {
                    return null;
                }
                else if (!isWriteTool &&
                    context.NormalizedRootWorkspace is not null &&
                    PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedRootWorkspace)) {
                    // Allowed root-level read — fall through to remaining checks.
                }
                else if (!isWriteTool && context.Policy.AllowReadsOutsideBoundary) {
                    // Allowed unrestricted read — fall through to remaining checks.
                }
                else {
                    context.Logger?.LogDebug(
                        "Policy denied `{ToolName}` because of path boundary (path=`{Path}`; workspace=`{Workspace}`)",
                        toolName, path, context.Policy.WorkspaceBoundary);
                    return
                        $"Access denied: the path '{path}' is outside the allowed " +
                        $"working directory '{context.Policy.WorkspaceBoundary}'. You can only " +
                        $"access files in the working directory or any subdirectories.";
                }
            }
            // Block writes and/or reads into nested repositories per policy. This is checked
            // lazily per requested path so session startup does not recursively scan huge repos.
            bool blockNestedWrite = isWriteTool && !context.Policy.AllowWritesInNestedRepos;
            bool blockNestedRead = !isWriteTool && !context.Policy.AllowReadsInNestedRepos;
            if ((blockNestedWrite || blockNestedRead) && IsNestedRepositoryPath(context, normalizedPath)) {
                context.Logger?.LogDebug(
                    "Policy denied `{ToolName}` because path is inside a nested repository (path=`{Path}`)",
                    toolName, path);
                return blockNestedWrite
                    ? $"Access denied: the path '{path}' is inside a nested repository. " +
                      $"Modifications to nested repositories (submodules) are not permitted."
                    : $"Access denied: the path '{path}' is inside a nested repository. " +
                      $"Nested repositories (submodules) are out of scope for this agent.";
            }
            // Enforce Compose-state write and read permissions inside the state tree.
            if (context.NormalizedStateDir is not null &&
                PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedStateDir)) {
                if (isWriteTool) {
                    if (!scratchWriteAllowed) {
                        context.Logger?.LogDebug(
                            "Policy denied `{ToolName}` because of state write (path=`{Path}`)",
                            toolName, path);
                        return
                            $"Access denied: you may not directly modify files under the " +
                            $"state directory '{context.Policy.StateDirectory}'.";
                    }
                }
                if (!contextPathAllowed && !scratchPathAllowed) {
                    context.Logger?.LogDebug(
                        "Policy denied `{ToolName}` because of state read (path=`{Path}`)",
                        toolName, path);
                    return
                        $"Access denied: the state file '{Path.GetFileName(path)}' is " +
                        $"not available to this agent.";
                }
            }
            // Scope filters constrain writes only; diagnostic reads use the access policy.
            if (isWriteTool) {
                if (context.NormalizedRootWorkspace is not null) {
                    var rootRelative = Path.GetRelativePath(context.NormalizedRootWorkspace, normalizedPath);
                    if (context.RootScopeMatcher is not null &&
                        !context.RootScopeMatcher.Match(rootRelative).HasMatches) {
                        context.Logger?.LogDebug(
                            "Policy denied `{ToolName}` because of root filter (path=`{Path}`; relative=`{RelPath}`)",
                            toolName, path, rootRelative);
                        return $"Access denied: the path '{path}' is not allowed by the root filter patterns.";
                    }
                }
                if (context.NormalizedWorkspace is not null) {
                    var relativePath = Path.GetRelativePath(context.NormalizedWorkspace, normalizedPath);
                    if (context.ScopeMatcher is not null &&
                        !context.ScopeMatcher.Match(relativePath).HasMatches) {
                        context.Logger?.LogDebug(
                            "Policy denied `{ToolName}` because of filter pattern (path=`{Path}`; relative=`{RelPath}`)",
                            toolName, path, relativePath);
                        return $"Access denied: the path '{path}' is not allowed by the configured filter patterns. " +
                            "Only files matching the inclusion filters (and not excluded) may be accessed.";
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Returns the denial reason for an <c>rg</c> glob scope restriction, or null when allowed.
        /// </summary>
        private static string GetRgScopeDenialReason(HookContext context, PreToolUseHookInput input)
        {
            // Only rg has an extra glob-scope restriction to validate here.
            if (input.ToolName is not CopilotTools.Rg) {
                return null;
            }
            // Resolve the static glob prefix so it can be checked like any other path.
            var searchPath = ToolCallParser.TryGetPathArg(input.ToolArgs);
            var searchRoot = string.IsNullOrWhiteSpace(searchPath)
                ? context.NormalizedWorkspace
                : PathUtils.Normalize(searchPath, context.NormalizedWorkspace);
            var rgGlobPath = ToolCallParser.TryGetStaticPrefixFromGlobPattern(
                input.ToolArgs, searchRoot, propertyName: "glob");
            if (rgGlobPath is null) {
                return null;
            }
            var normalizedGlobPath = PathUtils.Normalize(rgGlobPath);
            return GetPathDenialReason(context, input.ToolName, normalizedGlobPath, isWriteTool: false, isSearchTool: true);
        }

        /// <summary>
        /// Resolves a search result line to a normalized file path when possible.
        /// </summary>
        private static string TryResolveSearchResultPath(HookContext context, string line, bool isRg, string searchRoot)
        {
            // Extract the raw file path from the tool-specific output line.
            var filePath = TryExtractSearchResultPath(context, line, isRg);
            if (filePath is null) {
                return null;
            }
            // Resolve relative hits against the actual search root, including external searches.
            if (!Path.IsPathRooted(filePath)) {
                if (searchRoot is null) {
                    return null;
                }
                filePath = Path.Combine(searchRoot, filePath);
            }
            return PathUtils.Normalize(filePath);
        }

        /// <summary>
        /// Extracts the file path from an <c>rg</c> or <c>glob</c> output line.
        /// </summary>
        private static string TryExtractSearchResultPath(HookContext context, string line, bool isRg)
        {
            // glob already returns plain paths, while rg prefixes content with file metadata.
            if (!isRg) {
                return line.Trim();
            }
            string filePath = null;
            var trimmed = line.Trim();
            // Prefer known directory prefixes so colon-delimited rg output is split correctly.
            foreach (var prefix in context.KnownDirPrefixes) {
                if (trimmed.StartsWith(prefix, context.PathComparison)) {
                    int colonIdx = trimmed.IndexOf(':', prefix.Length);
                    filePath = colonIdx >= 0 ? trimmed[..colonIdx] : trimmed;
                    break;
                }
            }
            // Fall back to rooted-path parsing when no known prefix matched.
            if (filePath is null && Path.IsPathRooted(trimmed)) {
                int searchStart = trimmed.Length > 2 && trimmed[1] == ':' ? 2 : 0;
                int colonIdx = trimmed.IndexOf(':', searchStart);
                filePath = colonIdx > 0 ? trimmed[..colonIdx] : trimmed;
            }
            if (filePath is null) {
                var separator = trimmed.IndexOf(':');
                if (separator > 0) {
                    filePath = trimmed[..separator];
                }
                else if (trimmed.Contains('/') || Path.HasExtension(trimmed)) {
                    filePath = trimmed;
                }
            }
            return filePath;
        }

        /// <summary>
        /// Returns true when a search result path survives post-hook policy filtering.
        /// </summary>
        private static bool IsSearchResultAllowed(HookContext context, string normalizedFilePath)
        {
            if (IsAccessDenied(context, normalizedFilePath)) return false;
            bool contextPathAllowed = PathUtils.IsUnderDirectory(
                normalizedFilePath,
                context.NormalizedContextDir);
            bool scratchPathAllowed = PathUtils.IsUnderDirectory(
                normalizedFilePath,
                context.NormalizedScratchDir);
            // Reuse the boundary exceptions for transform context, scratch, temp files, and root-level reads.
            if (context.NormalizedWorkspace is not null &&
                !PathUtils.IsUnderDirectory(normalizedFilePath, context.NormalizedWorkspace)) {
                bool allowed = false;
                if (context.NormalizedStateDir is not null &&
                    PathUtils.IsUnderDirectory(normalizedFilePath, context.NormalizedStateDir) &&
                    (contextPathAllowed || scratchPathAllowed)) {
                    allowed = true;
                }
                else if (context.NormalizedTempDir is not null && context.Policy.AllowReadsOutsideBoundary &&
                    PathUtils.IsUnderDirectory(normalizedFilePath, context.NormalizedTempDir)) {
                    allowed = true;
                }
                else if (context.NormalizedRootWorkspace is not null &&
                    PathUtils.IsUnderDirectory(normalizedFilePath, context.NormalizedRootWorkspace)) {
                    allowed = true;
                }
                else if (context.Policy.AllowReadsOutsideBoundary) {
                    allowed = true;
                }
                if (!allowed) {
                    return false;
                }
            }
            // Compose-state hits still need to satisfy session isolation.
            if (context.NormalizedStateDir is not null &&
                PathUtils.IsUnderDirectory(normalizedFilePath, context.NormalizedStateDir) &&
                !contextPathAllowed
                && !scratchPathAllowed) {
                return false;
            }
            if (PathUtils.IsUnderAnyDirectory(
                    normalizedFilePath,
                    context.NormalizedProtectedDirs)
                && !contextPathAllowed
                && !scratchPathAllowed) {
                return false;
            }
            // Drop search results inside excluded nested repositories when the active policy
            // opts out of submodule reads (e.g. pattern discovery / location).
            if (!context.Policy.AllowReadsInNestedRepos && IsNestedRepositoryPath(context, normalizedFilePath)) {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Merges multiple <see cref="SessionHooks"/> instances into one that chains all.
        /// Pre-tool-call hooks are chained with first-deny-wins semantics.
        /// Post-tool-call hooks are chained sequentially.
        /// </summary>
        public static SessionHooks MergeHooks(params SessionHooks[] hooks)
        {
            // Collect non-null hook delegates in invocation order.
            var preHooks = new List<Func<PreToolUseHookInput, HookInvocation, Task<PreToolUseHookOutput>>>();
            var postHooks = new List<Func<PostToolUseHookInput, HookInvocation, Task<PostToolUseHookOutput>>>();
            var failureHooks = new List<Func<PostToolUseFailureHookInput, HookInvocation, Task<PostToolUseFailureHookOutput>>>();
            foreach (var h in hooks) {
                if (h?.OnPreToolUse is not null) preHooks.Add(h.OnPreToolUse);
                if (h?.OnPostToolUse is not null) postHooks.Add(h.OnPostToolUse);
                if (h?.OnPostToolUseFailure is not null) failureHooks.Add(h.OnPostToolUseFailure);
            }
            // Chain pre hooks with first-deny-wins semantics and post hooks by last modification.
            return new SessionHooks {
                OnPreToolUse = preHooks.Count switch {
                    0 => null,
                    1 => preHooks[0],
                    _ => async (input, invocation) => {
                        foreach (var hook in preHooks) {
                            var result = await hook(input, invocation);
                            if (IsDenied(result)) return result;
                        }
                        return Allow();
                    }
                },
                OnPostToolUse = postHooks.Count switch {
                    0 => null,
                    1 => postHooks[0],
                    _ => async (input, invocation) => {
                        PostToolUseHookOutput last = null;
                        foreach (var hook in postHooks) {
                            var result = await hook(input, invocation);
                            if (result?.ModifiedResult is not null) last = result;
                        }
                        return last;
                    }
                },
                OnPostToolUseFailure = failureHooks.Count switch {
                    0 => null,
                    1 => failureHooks[0],
                    _ => async (input, invocation) => {
                        PostToolUseFailureHookOutput last = null;
                        foreach (var hook in failureHooks) {
                            var result = await hook(input, invocation);
                            if (!string.IsNullOrWhiteSpace(result?.AdditionalContext)) last = result;
                        }
                        return last;
                    }
                }
            };
        }

        /// <summary>
        /// Builds a <see cref="Matcher"/> from include/exclude patterns, or returns null
        /// when no patterns are specified.
        /// </summary>
        private static Matcher BuildFilterMatcher(FilterSettings filters)
        {
            // Skip matcher construction when no include or exclude patterns are configured.
            if (filters is null) return null;
            var includedPatterns = filters.IncludedPatterns;
            var excludedPatterns = filters.ExcludedPatterns;
            bool hasIncludes = includedPatterns is { Length: > 0 };
            bool hasExcludes = excludedPatterns is { Length: > 0 };
            if (!hasIncludes && !hasExcludes) {
                return null;
            }
            // Build a matcher that mirrors the configured include/exclude semantics.
            var matcher = new Matcher();
            if (hasIncludes) {
                matcher.AddIncludePatterns(includedPatterns);
            }
            else {
                // No includes — match everything, then subtract excludes.
                matcher.AddInclude("**");
            }
            if (hasExcludes) {
                matcher.AddExcludePatterns(excludedPatterns);
            }
            return matcher;
        }

        /// <summary>
        /// Builds one absolute-path matcher for workspace-relative and absolute deny globs.
        /// </summary>
        internal static Matcher BuildAccessDenyMatcher(IReadOnlyList<string> patterns, string workspace)
        {
            if (patterns is not { Count: > 0 }) return null;
            var matcher = new Matcher();
            foreach (var pattern in patterns) {
                if (string.IsNullOrWhiteSpace(pattern)) {
                    throw new InvalidDataException("Access denial patterns must not be empty.");
                }
                InputValidation.ValidateTextArgument(pattern, "access.deny");
                if (pattern.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Contains("..")) {
                    throw new InvalidDataException("access.deny must not contain `..` path traversal segments.");
                }
                var absolute = PathUtils.IsAbsolute(pattern)
                    ? pattern
                    : workspace is not null ? Path.Combine(workspace, pattern)
                    : throw new InvalidDataException("Relative access denial patterns require a workspace.");
                var normalized = PathUtils.GetAbsoluteGlobMatchPath(PathUtils.Normalize(absolute));
                matcher.AddInclude(normalized);
                if (normalized.EndsWith("/**", StringComparison.Ordinal)) {
                    matcher.AddInclude(normalized[..^3]);
                }
            }
            return matcher;
        }

        /// <summary>
        /// Checks deny globs without weakening built-in protected-state boundaries.
        /// </summary>
        private static bool IsAccessDenied(HookContext context, string path) =>
            IsAccessDenied(context.AccessDenyMatcher, path);

        /// <summary>
        /// Shares canonical deny matching with captured file evidence.
        /// </summary>
        internal static bool IsAccessDenied(Matcher matcher, string path) =>
            matcher?.Match(PathUtils.GetAbsoluteGlobMatchPath(path)).HasMatches == true;

        /// <summary>
        /// Creates a <see cref="PreToolUseHookOutput"/> that allows the tool call.
        /// </summary>
        private static PreToolUseHookOutput Allow() => new();

        /// <summary>
        /// Creates a <see cref="PreToolUseHookOutput"/> that denies the tool call with a reason.
        /// </summary>
        private static PreToolUseHookOutput Deny(string reason) => new() {
            PermissionDecision = "deny",
            PermissionDecisionReason = reason
        };

        /// <summary>
        /// Returns whether a pre-tool hook denied the tool call.
        /// </summary>
        private static bool IsDenied(PreToolUseHookOutput result) =>
            string.Equals(result?.PermissionDecision, "deny", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Builds a user-friendly denial message for denied <c>apply_patch</c> targets.
        /// </summary>
        private static string BuildApplyPatchDeniedMessage(List<(string Path, string Reason)> deniedPaths)
        {
            // Keep a compact fallback for malformed or empty denial input.
            if (deniedPaths is not { Count: > 0 }) {
                return "Access denied: apply_patch targets disallowed files.";
            }
            // Group paths by shared denial reason so repeated explanations appear once.
            var groupedPaths = new List<(string Reason, List<string> Paths)>();
            foreach (var (path, reasonText) in deniedPaths) {
                var reason = NormalizeApplyPatchDeniedReason(path, reasonText);
                bool added = false;
                foreach (var (Reason, Paths) in groupedPaths) {
                    if (string.Equals(Reason, reason, StringComparison.Ordinal)) {
                        Paths.Add(path);
                        added = true;
                        break;
                    }
                }
                if (!added) {
                    groupedPaths.Add((reason, [path]));
                }
            }
            // Prefer a tighter message when every denied path failed for the same reason.
            if (groupedPaths.Count == 1) {
                var (reason, paths) = groupedPaths[0];
                var singleGroupLines = new List<string>(paths.Count + 1) {
                    $"Access denied: apply_patch cannot touch these files. {FormatApplyPatchDeniedReason(reason)}"
                };
                foreach (var path in paths) {
                    singleGroupLines.Add($"- '{path}'");
                }
                return string.Join(Environment.NewLine, singleGroupLines);
            }
            // Otherwise emit grouped sections for each distinct denial reason.
            var lines = new List<string>(deniedPaths.Count + groupedPaths.Count * 2 + 1) {
                "Access denied: apply_patch cannot touch these files:"
            };
            for (int i = 0; i < groupedPaths.Count; i++) {
                if (i > 0) {
                    lines.Add(string.Empty);
                }
                lines.Add(FormatApplyPatchDeniedReason(groupedPaths[i].Reason));
                foreach (var path in groupedPaths[i].Paths) {
                    lines.Add($"- '{path}'");
                }
            }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Normalizes denial reasons by stripping per-path prefixes from patch targets.
        /// </summary>
        private static string NormalizeApplyPatchDeniedReason(string path, string reasonText)
        {
            // Strip standard access-denied framing and any per-path prefix before grouping.
            var reason = reasonText.StartsWith("Access denied: ", StringComparison.Ordinal)
                ? reasonText["Access denied: ".Length..]
                : reasonText;
            var pathPrefix = $"the path '{path}' is ";
            if (reason.StartsWith(pathPrefix, StringComparison.Ordinal)) {
                return reason[pathPrefix.Length..];
            }
            var artifactPrefix = $"the artifact '{Path.GetFileName(path)}' is ";
            if (reason.StartsWith(artifactPrefix, StringComparison.Ordinal)) {
                return reason[artifactPrefix.Length..];
            }
            return reason;
        }

        /// <summary>
        /// Formats a normalized denial reason for display in patch-specific errors.
        /// </summary>
        private static string FormatApplyPatchDeniedReason(string reason)
        {
            // Prefer compact shared phrasing when the normalized reason reads naturally.
            if (string.IsNullOrWhiteSpace(reason)) {
                return "These files are not allowed.";
            }
            if (reason.StartsWith("outside ", StringComparison.Ordinal) ||
                reason.StartsWith("inside ", StringComparison.Ordinal) ||
                reason.StartsWith("not ", StringComparison.Ordinal)) {
                return $"They are {reason}";
            }
            return char.IsLower(reason[0])
                ? char.ToUpperInvariant(reason[0]) + reason[1..]
                : reason;
        }

        /// <summary>
        /// Returns whether a path is inside a nested repository without scanning the workspace tree.
        /// </summary>
        private static bool IsNestedRepositoryPath(HookContext context, string normalizedPath)
        {
            if (!context.ExcludeNestedRepos ||
                string.IsNullOrWhiteSpace(normalizedPath) ||
                string.IsNullOrWhiteSpace(context.NormalizedWorkspace)) {
                return false;
            }
            return context.NestedRepoPathCache.GetOrAdd(
                normalizedPath,
                path => CheckNestedRepositoryPath(context, path));
        }

        /// <summary>
        /// Performs the path-local nested repository root check.
        /// </summary>
        private static bool CheckNestedRepositoryPath(
            HookContext context,
            string normalizedPath)
        {
            if (!string.Equals(normalizedPath, context.NormalizedWorkspace, context.PathComparison) &&
                !PathUtils.IsUnderDirectory(normalizedPath, context.NormalizedWorkspace)) {
                return false;
            }
            var current = Directory.Exists(normalizedPath)
                ? normalizedPath
                : Path.GetDirectoryName(normalizedPath);
            while (!string.IsNullOrWhiteSpace(current)) {
                current = PathUtils.Normalize(current);
                if (string.Equals(current, context.NormalizedWorkspace, context.PathComparison)) {
                    return false;
                }
                if (context.NestedRepoExceptions?.Contains(current) == true) {
                    return false;
                }
                var gitPath = Path.Combine(current, ".git");
                if (Directory.Exists(gitPath) || File.Exists(gitPath)) {
                    return true;
                }
                current = Path.GetDirectoryName(current);
            }
            return false;
        }

        /// <summary>
        /// Parses terminal command text and classifies direct Git invocations.
        /// </summary>
        private static class GitCommandPolicy
        {
            /// <summary>
            /// Finds the first direct Git invocation not explicitly recognized as read-only.
            /// </summary>
            internal static bool TryFindDisallowedGitCommand(string command, out string gitCommand)
            {
                gitCommand = null;
                if (string.IsNullOrWhiteSpace(command)) {
                    return false;
                }
                foreach (var segment in ProcessUtils.SplitShellSegments(command)) {
                    if (TryFindDisallowedGitCommandInSegment(segment, out gitCommand)) {
                        return true;
                    }
                }
                return false;
            }

            /// <summary>
            /// Returns whether command text opens a shell whose later input cannot be inspected.
            /// </summary>
            internal static bool HasNonInspectableShellInput(string command)
            {
                if (string.IsNullOrWhiteSpace(command)) {
                    return false;
                }
                foreach (var segment in ProcessUtils.SplitShellSegments(command)) {
                    var tokens = ProcessUtils.TokenizeShellSegment(TrimGrouping(segment));
                    var commandIndex = FindCommandTokenIndex(tokens);
                    if (commandIndex < 0) {
                        continue;
                    }
                    var executable = ProcessUtils.NormalizeCommandName(tokens[commandIndex]);
                    if (executable is "bash" or "sh" or "zsh") {
                        if (tokens.Skip(commandIndex + 1).Any(token =>
                            ProcessUtils.HasUnixShortOption(token, 'i')
                            || ProcessUtils.HasUnixShortOption(token, 's')
                            || token.StartsWith('<'))) {
                            return true;
                        }
                        if (!TryGetNestedShellCommand(executable, tokens, commandIndex + 1, out _)
                            && !tokens.Skip(commandIndex + 1).Any(token => !token.StartsWith('-'))) {
                            return true;
                        }
                    }
                    else if (executable is "pwsh" or "powershell" or "powershell.exe") {
                        if (tokens.Skip(commandIndex + 1).Any(token =>
                            string.Equals(token, "-noexit", StringComparison.OrdinalIgnoreCase))) {
                            return true;
                        }
                        if (!TryGetNestedShellCommand(executable, tokens, commandIndex + 1, out _)
                            && !tokens.Skip(commandIndex + 1).Any(token => !token.StartsWith('-'))) {
                            return true;
                        }
                    }
                    else if (executable is "cmd" or "cmd.exe") {
                        if (tokens.Skip(commandIndex + 1).Any(token =>
                            string.Equals(token, "/k", StringComparison.OrdinalIgnoreCase))
                            || !TryGetNestedShellCommand(executable, tokens, commandIndex + 1, out _)) {
                            return true;
                        }
                    }
                }
                return false;
            }

            /// <summary>
            /// Finds a disallowed Git invocation in one separated shell segment.
            /// </summary>
            private static bool TryFindDisallowedGitCommandInSegment(string segment, out string gitCommand)
            {
                gitCommand = null;
                var tokens = ProcessUtils.TokenizeShellSegment(TrimGrouping(segment));
                var commandIndex = FindCommandTokenIndex(tokens);
                if (commandIndex < 0) {
                    return false;
                }
                var command = ProcessUtils.NormalizeCommandName(tokens[commandIndex]);
                if (command is "git" or "git.exe") {
                    return ClassifyGitTokens([.. tokens.Skip(commandIndex)], out gitCommand);
                }
                if (TryGetNestedShellCommand(command, tokens, commandIndex + 1, out var nestedCommand)) {
                    return TryFindDisallowedGitCommand(nestedCommand, out gitCommand);
                }
                if (IsOpaqueEncodedShellCommand(command, tokens, commandIndex + 1)) {
                    gitCommand = "opaque encoded shell command";
                    return true;
                }
                if (command is "eval" or "iex" or "invoke-expression") {
                    var evaluatedCommand = JoinNestedCommand(tokens, commandIndex + 1);
                    if (evaluatedCommand.Contains('$') || evaluatedCommand.Contains('`')) {
                        gitCommand = command == "eval" ? "opaque eval command" : "opaque PowerShell expression";
                        return true;
                    }
                    return TryFindDisallowedGitCommand(evaluatedCommand, out gitCommand);
                }
                if (command is "start-process") {
                    return TryFindDisallowedStartProcess(tokens, commandIndex + 1, out gitCommand);
                }
                if (command is "xargs" or "parallel" or "find" or "start") {
                    for (int i = commandIndex + 1; i < tokens.Count; i++) {
                        if (ProcessUtils.NormalizeCommandName(tokens[i]) is not ("git" or "git.exe")) {
                            continue;
                        }
                        return ClassifyGitTokens(
                            [.. tokens.Skip(i).TakeWhile(token => token is not "\\;" and not "{}")],
                            out gitCommand);
                    }
                }
                if ((segment.Contains("$(", StringComparison.Ordinal) || segment.Contains('`'))
                    && Regex.IsMatch(segment, @"(?:^|[^\w])(?:[^\s""']*[\\/])?git(?:\.exe)?(?:\s|$)",
                        RegexOptions.IgnoreCase)) {
                    gitCommand = "dynamic git";
                    return true;
                }
                return false;
            }

            /// <summary>
            /// Classifies tokenized Git command text and returns its readable command family.
            /// </summary>
            private static bool ClassifyGitTokens(IReadOnlyList<string> tokens, out string gitCommand)
            {
                gitCommand = GitCommandClassifier.TryGetSubcommand(tokens, out _, out var subcommand)
                    ? $"git {subcommand}"
                    : "git";
                return !GitCommandClassifier.IsReadOnlyCommand(tokens);
            }

            /// <summary>
            /// Finds the effective executable after transparent shell wrappers and options.
            /// </summary>
            private static int FindCommandTokenIndex(IReadOnlyList<string> tokens)
            {
                int index = 0;
                while (index < tokens.Count) {
                    while (index < tokens.Count && ProcessUtils.IsEnvironmentAssignment(tokens[index])) {
                        index++;
                    }
                    if (index >= tokens.Count) {
                        return -1;
                    }
                    var command = ProcessUtils.NormalizeCommandName(tokens[index]);
                    if (command is "env") {
                        index++;
                        index = SkipOptions(tokens, index, ["-u", "--unset", "-C", "--chdir"]);
                        continue;
                    }
                    if (command is "!" or "builtin" or "call" or "command" or "do" or "elif" or "else"
                        or "exec" or "if" or "nohup" or "then" or "until" or "while") {
                        index++;
                        index = SkipOptions(tokens, index, []);
                        continue;
                    }
                    if (command is "nice" or "time") {
                        index++;
                        index = SkipOptions(
                            tokens,
                            index,
                            ["-n", "--adjustment", "-f", "--format", "-o", "--output"]);
                        continue;
                    }
                    if (command is "timeout") {
                        index++;
                        index = SkipOptions(tokens, index, ["-s", "--signal", "-k", "--kill-after"]);
                        if (index < tokens.Count) {
                            index++;
                        }
                        continue;
                    }
                    if (command is "sudo") {
                        index++;
                        index = SkipOptions(
                            tokens,
                            index,
                            ["-u", "--user", "-g", "--group", "-h", "--host", "-p", "--prompt", "-C", "--chdir"]);
                        continue;
                    }
                    break;
                }
                return index < tokens.Count ? index : -1;
            }

            /// <summary>
            /// Skips wrapper options and their declared value arguments.
            /// </summary>
            private static int SkipOptions(
                IReadOnlyList<string> tokens,
                int index,
                string[] optionsWithValues)
            {
                while (index < tokens.Count && tokens[index].StartsWith('-')) {
                    if (optionsWithValues.Contains(tokens[index])) {
                        index++;
                    }
                    index++;
                }
                return index;
            }

            /// <summary>
            /// Extracts inspectable command text passed to a nested shell launcher.
            /// </summary>
            private static bool TryGetNestedShellCommand(
                string command,
                IReadOnlyList<string> tokens,
                int startIndex,
                out string nestedCommand)
            {
                nestedCommand = null;
                if (command is "bash" or "sh" or "zsh") {
                    for (int i = startIndex; i < tokens.Count - 1; i++) {
                        if (tokens[i].StartsWith('-') && tokens[i][1..].Contains('c')) {
                            nestedCommand = JoinNestedCommand(tokens, i + 1);
                            return !string.IsNullOrWhiteSpace(nestedCommand);
                        }
                    }
                    return false;
                }
                if (command is "pwsh" or "powershell" or "powershell.exe") {
                    for (int i = startIndex; i < tokens.Count - 1; i++) {
                        if (string.Equals(tokens[i], "-c", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(tokens[i], "-command", StringComparison.OrdinalIgnoreCase)) {
                            nestedCommand = JoinNestedCommand(tokens, i + 1);
                            return !string.IsNullOrWhiteSpace(nestedCommand);
                        }
                    }
                    return false;
                }
                if (command is "cmd" or "cmd.exe") {
                    for (int i = startIndex; i < tokens.Count - 1; i++) {
                        if (string.Equals(tokens[i], "/c", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(tokens[i], "/k", StringComparison.OrdinalIgnoreCase)) {
                            nestedCommand = JoinNestedCommand(tokens, i + 1);
                            return !string.IsNullOrWhiteSpace(nestedCommand);
                        }
                    }
                }
                return false;
            }

            /// <summary>
            /// Returns whether a PowerShell launcher uses opaque encoded command text.
            /// </summary>
            private static bool IsOpaqueEncodedShellCommand(
                string command,
                IReadOnlyList<string> tokens,
                int startIndex) =>
                command is "pwsh" or "powershell" or "powershell.exe"
                    && tokens.Skip(startIndex).Select(token => token.ToLowerInvariant()).Any(token =>
                        token is "-e" or "-ec" or "-en" or "-enc" or "-enco" or "-encod" or "-encodedcommand");

            /// <summary>
            /// Classifies a direct PowerShell Start-Process invocation of Git.
            /// </summary>
            private static bool TryFindDisallowedStartProcess(
                IReadOnlyList<string> tokens,
                int startIndex,
                out string gitCommand)
            {
                gitCommand = null;
                int fileIndex = startIndex;
                for (int i = startIndex; i < tokens.Count - 1; i++) {
                    if (string.Equals(tokens[i], "-filepath", StringComparison.OrdinalIgnoreCase)) {
                        fileIndex = i + 1;
                        break;
                    }
                    if (!tokens[i].StartsWith('-')) {
                        fileIndex = i;
                        break;
                    }
                }
                if (fileIndex >= tokens.Count
                    || ProcessUtils.NormalizeCommandName(tokens[fileIndex]) is not ("git" or "git.exe")) {
                    return false;
                }
                var gitTokens = new List<string> { tokens[fileIndex] };
                for (int i = fileIndex + 1; i < tokens.Count; i++) {
                    if (string.Equals(tokens[i], "-argumentlist", StringComparison.OrdinalIgnoreCase)
                        && i + 1 < tokens.Count) {
                        gitTokens.AddRange(ProcessUtils.TokenizeShellSegment(tokens[i + 1]));
                        break;
                    }
                }
                return ClassifyGitTokens(gitTokens, out gitCommand);
            }

            /// <summary>
            /// Reconstructs nested command text without losing quoted executable paths.
            /// </summary>
            private static string JoinNestedCommand(IReadOnlyList<string> tokens, int commandIndex)
            {
                var first = tokens[commandIndex];
                if (first.Any(char.IsWhiteSpace)
                    && ProcessUtils.NormalizeCommandName(first) is not ("git" or "git.exe")) {
                    return first;
                }
                return string.Join(' ', tokens.Skip(commandIndex).Select(token =>
                    token.Any(char.IsWhiteSpace) ? $"\"{token.Replace("\"", "\\\"")}\"" : token));
            }

            /// <summary>
            /// Removes outer shell grouping punctuation from one segment.
            /// </summary>
            private static string TrimGrouping(string segment) =>
                segment.Trim().Trim('(', ')', '{', '}');
        }
    }
}
