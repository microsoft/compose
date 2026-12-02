////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      targets.cs
//
//  Abstract:
//      Target entry and collection types for single and multi-target planning.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Compose.Utils;

namespace Compose.Targets
{
    /// <summary>
    /// Represents a target entry.
    /// </summary>
    /// <remarks>
    /// Each entry can be a single repository or a target within a larger repository.
    /// </remarks>
    public sealed record TargetEntry
    {
        /// <summary>
        /// The default Compose project file name.
        /// </summary>
        internal const string DefaultProjectFileName = ".compose.project.json";

        /// <summary>
        /// The id of the target, used as a key for artifact directories.
        /// </summary>
        [JsonPropertyName("id")]
        public required string Id { get; init; }
        /// <summary>
        /// The path to the local target directory.
        /// </summary>
        [JsonPropertyName("path")]
        public string LocalPath { get; init; }
        /// <summary>
        /// Optional path to the Compose project file.
        /// </summary>
        [JsonPropertyName("project")]
        public string Project { get; init; }
        /// <summary>
        /// Optional human/debug target kind such as repo, folder, or package.
        /// </summary>
        [JsonPropertyName("kind")]
        public string Kind { get; init; }
        /// <summary>
        /// Optional labels used by target selectors.
        /// </summary>
        [JsonPropertyName("labels")]
        public List<string> Labels { get; init; } = [];
        /// <summary>
        /// Optional concurrency boundary override.
        /// </summary>
        [JsonPropertyName("writeBoundary")]
        public string WriteBoundary { get; init; }

        /// <summary>
        /// Returns the resolved Compose project file path: explicit value if set,
        /// otherwise scans the target root directory for the default project file,
        /// otherwise null.
        /// </summary>
        [JsonIgnore]
        public string ResolvedProject
        {
            get {
                if (!string.IsNullOrWhiteSpace(Project)) {
                    return Project;
                }
                if (!string.IsNullOrWhiteSpace(LocalPath)) {
                    var candidate = Path.Combine(LocalPath, DefaultProjectFileName);
                    if (File.Exists(candidate)) {
                        return candidate;
                    }
                }
                return null;
            }
        }
    }

    /// <summary>
    /// Resolved target metadata shared by workflows that analyze a concrete workspace.
    /// </summary>
    public record ResolvedTarget
    {
        /// <summary>
        /// Stable target identifier.
        /// </summary>
        public required string Id { get; init; }
        /// <summary>
        /// Optional human/debug target kind such as repo, folder, or package.
        /// </summary>
        public string Kind { get; init; }
        /// <summary>
        /// Labels used by target selectors.
        /// </summary>
        public IReadOnlyList<string> Labels { get; init; } = [];
        /// <summary>
        /// Optional concurrency boundary override.
        /// </summary>
        public string WriteBoundary { get; init; }
        /// <summary>
        /// Resolved target workspace directory.
        /// </summary>
        public string WorkspaceDirectory { get; init; }
        /// <summary>
        /// Resolved containing workspace root.
        /// </summary>
        public string WorkspaceRoot { get; init; }
        /// <summary>
        /// Resolved Compose project path for the target.
        /// </summary>
        public string ProjectPath { get; init; }
    }

    /// <summary>
    /// Represents a collection of target entries.
    /// </summary>
    public sealed record TargetCatalog
    {
        /// <summary>
        /// The workspace-derived default target id.
        /// </summary>
        internal const string DefaultTargetId = "default";
        /// <summary>
        /// The default file name to look for when searching for the target entries.
        /// </summary>
        internal const string DefaultFileName = ".compose.targets.json";
        /// <summary>
        /// The list of target entries.
        /// </summary>
        [JsonPropertyName("targets")]
        public List<TargetEntry> Targets { get; init; } = [];
        /// <summary>
        /// Whether Settings synthesized this catalog from the workspace fallback.
        /// </summary>
        [JsonIgnore]
        internal bool IsImplicit { get; init; }
        /// <summary>
        /// Deserializes the target entries from JSON text.
        /// </summary>
        public static TargetCatalog FromJson(string text) =>
            JsonSerializer.Deserialize<TargetCatalog>(text, Settings.DefaultSerializerOptions);
    }

    /// <summary>
    /// Records how the exact iteration target set was selected.
    /// </summary>
    internal static class TargetSelectionModes
    {
        /// <summary>
        /// The caller supplied a target selector.
        /// </summary>
        internal const string Selector = "selector";
        /// <summary>
        /// Compose inferred the only available target.
        /// </summary>
        internal const string Implicit = "implicit";
        /// <summary>
        /// The caller supplied exact target ids.
        /// </summary>
        internal const string Exact = "exact";

        /// <summary>
        /// Normalizes persisted selection modes to the supported values.
        /// </summary>
        internal static string Normalize(string value)
        {
            if (string.Equals(value, Implicit, StringComparison.OrdinalIgnoreCase)) return Implicit;
            if (string.Equals(value, Exact, StringComparison.OrdinalIgnoreCase)) return Exact;
            return Selector;
        }
    }

    /// <summary>
    /// Shared target catalog selector helpers.
    /// </summary>
    internal static class TargetCatalogSelectors
    {
        /// <summary>
        /// Resolves a target selector over a target catalog.
        /// </summary>
        internal static IReadOnlyList<TargetEntry> Resolve(TargetCatalog catalog, string selector)
        {
            ArgumentNullException.ThrowIfNull(catalog, nameof(catalog));
            selector = selector?.Trim();
            InputValidation.ValidateTextArgument(selector, "Target selector");
            if (string.IsNullOrWhiteSpace(selector)
                || string.Equals(selector, "all", StringComparison.OrdinalIgnoreCase)) {
                return [.. catalog.Targets.OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)];
            }
            if (selector.StartsWith("status:", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException("Target catalog selectors cannot use execution-state selectors.");
            }
            if (selector.StartsWith("name:", StringComparison.OrdinalIgnoreCase)) {
                return [ResolveId(catalog, selector["name:".Length..])];
            }
            if (selector.StartsWith("label:", StringComparison.OrdinalIgnoreCase)) {
                return ResolveLabel(catalog, selector["label:".Length..]);
            }
            if (selector.StartsWith("regex:", StringComparison.OrdinalIgnoreCase)) {
                return ResolveRegex(catalog, selector["regex:".Length..]);
            }
            throw new InvalidOperationException(
                $"Target selector `{selector}` is invalid. Use `all`, `name:<id>`, `label:<label>`, or `regex:<pattern>`.");
        }

        /// <summary>
        /// Resolves an exact target id.
        /// </summary>
        private static TargetEntry ResolveId(TargetCatalog catalog, string targetId)
        {
            targetId = targetId?.Trim();
            InputValidation.ValidateResourceToken(targetId, "Target id");
            var target = catalog.Targets.FirstOrDefault(target =>
                string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase));
            return target ?? throw new FileNotFoundException(
                $"Target `{targetId}` was not found in the configured target catalog.");
        }

        /// <summary>
        /// Resolves a regex target selector.
        /// </summary>
        private static IReadOnlyList<TargetEntry> ResolveRegex(TargetCatalog catalog, string pattern)
        {
            pattern = pattern?.Trim();
            if (string.IsNullOrWhiteSpace(pattern)) {
                throw new InvalidOperationException("Target regex selector cannot be empty.");
            }
            Regex regex;
            try {
                regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException ex) {
                throw new InvalidOperationException($"Target regex selector is invalid: {ex.Message}", ex);
            }
            var matches = catalog.Targets
                .Where(target => regex.IsMatch(target.Id))
                .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matches.Count == 0) {
                throw new FileNotFoundException($"Target regex selector `{pattern}` did not match any configured targets.");
            }
            return matches;
        }

        /// <summary>
        /// Resolves a label target selector.
        /// </summary>
        private static IReadOnlyList<TargetEntry> ResolveLabel(TargetCatalog catalog, string label)
        {
            label = label?.Trim();
            InputValidation.ValidateResourceToken(label, "Target label selector");
            if (string.IsNullOrWhiteSpace(label)) {
                throw new InvalidOperationException("Target label selector cannot be empty.");
            }
            var matches = catalog.Targets
                .Where(target => target.Labels.Any(candidate => string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(target => target.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matches.Count == 0) {
                throw new FileNotFoundException($"Target label selector `{label}` did not match any configured targets.");
            }
            return matches;
        }
    }

    /// <summary>
    /// Shared workspace-relative target path resolution helpers.
    /// </summary>
    internal static class TargetPathResolver
    {
        /// <summary>
        /// Resolves target catalog path fields against the configured workspace for direct target API callers.
        /// </summary>
        internal static IReadOnlyList<TargetEntry> ResolveCatalogEntries(
            IEnumerable<TargetEntry> targets,
            string workspaceRoot) =>
            [.. (targets ?? []).Select(target => ResolveCatalogEntry(target, workspaceRoot))];

        /// <summary>
        /// Resolves one target catalog entry's path fields against the configured workspace.
        /// </summary>
        internal static TargetEntry ResolveCatalogEntry(TargetEntry target, string workspaceRoot)
        {
            var localPath = ResolveWorkspacePath(target.LocalPath, workspaceRoot);
            var project = ResolveExplicitProjectPath(target, workspaceRoot);
            return target with {
                LocalPath = localPath,
                Project = project
            };
        }

        /// <summary>
        /// Resolves a target local path against the transform workspace root.
        /// </summary>
        internal static string ResolveTargetLocalPath(string localPath, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(localPath)
                || string.IsNullOrWhiteSpace(workspaceRoot)
                || Path.IsPathRooted(localPath)) {
                return localPath;
            }
            var resolved = PathUtils.Normalize(localPath, workspaceRoot);
            if (PathUtils.Exists(resolved)) {
                return resolved;
            }
            var normalizedWorkspaceRoot = PathUtils.Normalize(workspaceRoot);
            var relativePath = PathUtils.NormalizePathSeparators(localPath);
            if (!string.IsNullOrWhiteSpace(relativePath)
                && normalizedWorkspaceRoot.EndsWith(
                    Path.DirectorySeparatorChar + relativePath,
                    StringComparison.OrdinalIgnoreCase)) {
                return normalizedWorkspaceRoot;
            }
            return resolved;
        }

        /// <summary>
        /// Resolves an explicit target project path against the workspace root.
        /// </summary>
        internal static string ResolveExplicitProjectPath(TargetEntry target, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(target.Project)) {
                return target.Project;
            }
            if (PathUtils.IsAbsolute(target.Project)) {
                return PathUtils.Normalize(target.Project);
            }
            if (string.IsNullOrWhiteSpace(workspaceRoot)) {
                throw new InvalidOperationException(
                    $"Target `{target.Id}` project path `{target.Project}` is relative, but the workspace root could not be resolved.");
            }
            return PathUtils.Normalize(target.Project, workspaceRoot);
        }

        /// <summary>
        /// Resolves the executable transform project path for a target.
        /// </summary>
        internal static string ResolveTransformProjectPath(TargetEntry target, string localPath, string workspaceRoot) =>
            !string.IsNullOrWhiteSpace(target.Project)
                ? ResolveExplicitProjectPath(target, workspaceRoot)
                : !string.IsNullOrWhiteSpace(localPath)
                    ? Path.Combine(localPath, TargetEntry.DefaultProjectFileName)
                    : null;

        /// <summary>
        /// Resolves an absolute path as-is or a relative path under the workspace root.
        /// </summary>
        internal static string ResolveWorkspacePath(string path, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return path;
            }
            if (PathUtils.IsAbsolute(path)) {
                return PathUtils.Normalize(path);
            }
            if (string.IsNullOrWhiteSpace(workspaceRoot)) {
                throw new InvalidOperationException(
                    $"Path `{path}` is relative, but the workspace root could not be resolved.");
            }
            return PathUtils.Normalize(path, workspaceRoot);
        }
    }

    /// <summary>
    /// Result of validating the shared target catalog.
    /// </summary>
    internal sealed record TargetCatalogValidationResult
    {
        /// <summary>
        /// Number of targets in the catalog.
        /// </summary>
        public int TargetCount { get; init; }
        /// <summary>
        /// Validation diagnostics found in the catalog.
        /// </summary>
        public IReadOnlyList<string> Diagnostics { get; init; } = [];
        /// <summary>
        /// Whether the target catalog is valid.
        /// </summary>
        public bool Valid => Diagnostics.Count == 0;
    }

    /// <summary>
    /// Shared target catalog API used by CLI commands and future Compose subsystems.
    /// </summary>
    internal sealed class TargetService
    {
        /// <summary>
        /// The settings used to resolve the target catalog and workspace.
        /// </summary>
        private readonly Settings settings;

        /// <summary>
        /// Initializes a new instance of the <see cref="TargetService"/> class.
        /// </summary>
        internal TargetService(Settings settings = null)
        {
            this.settings = settings ?? new Settings();
        }

        /// <summary>
        /// Returns targets from the configured target catalog.
        /// </summary>
        internal IReadOnlyList<TargetEntry> ListTargets() =>
            TargetPathResolver.ResolveCatalogEntries(settings.TargetCatalog.Targets, settings.WorkspaceDirectory);

        /// <summary>
        /// Resolves a selector against the configured target catalog.
        /// </summary>
        internal IReadOnlyList<TargetEntry> ResolveTargets(string selector)
        {
            selector = string.IsNullOrWhiteSpace(selector) ? "all" : selector;
            return TargetPathResolver.ResolveCatalogEntries(
                TargetCatalogSelectors.Resolve(settings.TargetCatalog, selector),
                settings.WorkspaceDirectory);
        }

        /// <summary>
        /// Validates the configured target catalog.
        /// </summary>
        internal TargetCatalogValidationResult ValidateTargets()
        {
            var diagnostics = new List<string>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in settings.TargetCatalog.Targets) {
                if (string.IsNullOrWhiteSpace(target.Id)) {
                    diagnostics.Add("Target id is required.");
                }
                else if (!ids.Add(target.Id)) {
                    diagnostics.Add($"Duplicate target id `{target.Id}`.");
                }
                if (string.IsNullOrWhiteSpace(target.LocalPath)) {
                    diagnostics.Add($"Target `{target.Id}` must specify `path`.");
                }
            }
            return new TargetCatalogValidationResult {
                TargetCount = settings.TargetCatalog.Targets.Count,
                Diagnostics = diagnostics
            };
        }

    }
}
