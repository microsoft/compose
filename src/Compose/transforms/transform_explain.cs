////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_explain.cs
//
//  Abstract:
//      Focused transform evidence explanation surface.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Request options for explaining why transform evidence applies to a target, pattern, or file.
    /// </summary>
    internal sealed record TransformExplainRequest
    {
        /// <summary>
        /// Gets the transform id or name to explain.
        /// </summary>
        public string Transform { get; init; }

        /// <summary>
        /// Gets the target selector to explain.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Gets the pattern id to explain.
        /// </summary>
        public string PatternSelector { get; init; }

        /// <summary>
        /// Gets the file path to explain.
        /// </summary>
        public string FilePath { get; init; }
    }

    /// <summary>
    /// Read-only explanation for a transform evidence question.
    /// </summary>
    internal sealed record TransformExplainResult
    {
        /// <summary>
        /// Gets a value indicating whether the explanation completed without errors.
        /// </summary>
        public bool Ok { get; init; }

        /// <summary>
        /// Gets the command operation.
        /// </summary>
        public string Operation { get; init; } = "explain";

        /// <summary>
        /// Gets the transform identifier.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Gets the transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Gets the normalized target selector.
        /// </summary>
        public string TargetSelector { get; init; }

        /// <summary>
        /// Gets the normalized pattern selector.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PatternSelector { get; init; }

        /// <summary>
        /// Gets the requested file path.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FilePath { get; init; }

        /// <summary>
        /// Gets target explanations.
        /// </summary>
        public IReadOnlyList<TransformExplainTarget> Targets { get; init; } = [];

        /// <summary>
        /// Gets diagnostics emitted by the explanation.
        /// </summary>
        public IReadOnlyList<TransformDiagnostic> Diagnostics { get; init; } = [];

        /// <summary>
        /// Gets recommended follow-up actions.
        /// </summary>
        public IReadOnlyList<string> NextActions { get; init; } = [];
    }

    /// <summary>
    /// Target-scoped explanation payload.
    /// </summary>
    internal sealed record TransformExplainTarget
    {
        /// <summary>
        /// Gets the explained target identifier.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Gets the target workspace directory.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Gets metadata for the explained pattern.
        /// </summary>
        public TransformExplainPattern Pattern { get; init; }

        /// <summary>
        /// Gets the requested file scope decision.
        /// </summary>
        public TransformExplainFileDecision FileDecision { get; init; }

        /// <summary>
        /// Gets provenance for the file evidence capture.
        /// </summary>
        public TransformExplainCapture FileCapture { get; init; }

        /// <summary>
        /// Gets the pattern form explanations.
        /// </summary>
        public IReadOnlyList<TransformExplainPatternForm> Forms { get; init; } = [];

        /// <summary>
        /// Gets the matching pattern instances.
        /// </summary>
        public IReadOnlyList<ChangePatternInstance> PatternInstances { get; init; } = [];
    }

    /// <summary>
    /// Pattern metadata included in an explanation.
    /// </summary>
    internal sealed record TransformExplainPattern
    {
        /// <summary>
        /// Gets the pattern identifier.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// Gets the pattern title.
        /// </summary>
        public string Title { get; init; }

        /// <summary>
        /// Gets the pattern role.
        /// </summary>
        public string PatternRole { get; init; }

        /// <summary>
        /// Gets the pattern description.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// File globs shared by all forms of this pattern.
        /// </summary>
        public IReadOnlyList<string> Globs { get; init; } = [];
    }

    /// <summary>
    /// Scope decision for one requested file.
    /// </summary>
    internal sealed record TransformExplainFileDecision
    {
        /// <summary>
        /// Gets the resolved requested file path.
        /// </summary>
        public string RequestedPath { get; init; }

        /// <summary>
        /// Gets the normalized requested file path.
        /// </summary>
        public string NormalizedPath { get; init; }

        /// <summary>
        /// Gets the path relative to the target directory.
        /// </summary>
        public string RelativeToTarget { get; init; }

        /// <summary>
        /// Gets the path relative to the workspace root.
        /// </summary>
        public string RelativeToWorkspace { get; init; }

        /// <summary>
        /// Gets a value indicating whether the file is within the target directory.
        /// </summary>
        public bool IsUnderTarget { get; init; }

        /// <summary>
        /// Gets a value indicating whether the pattern applies to the file.
        /// </summary>
        public bool AppliesToPattern { get; init; }

        /// <summary>
        /// Gets the pattern globs that matched the file.
        /// </summary>
        public IReadOnlyList<string> MatchedGlobs { get; init; } = [];

        /// <summary>
        /// Gets the relative file paths considered during glob matching.
        /// </summary>
        public IReadOnlyList<string> ConsideredRelativePaths { get; init; } = [];

        /// <summary>
        /// Gets the file scope decision reason.
        /// </summary>
        public string Reason { get; init; }
    }

    /// <summary>
    /// Capture provenance for an explanation.
    /// </summary>
    internal sealed record TransformExplainCapture
    {
        /// <summary>
        /// Gets the capture identifier.
        /// </summary>
        public string CaptureId { get; init; }

        /// <summary>
        /// Gets the transform iteration identifier.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Gets the execution pass number.
        /// </summary>
        public int? Pass { get; init; }

        /// <summary>
        /// Gets the execution revision.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Gets the source event sequence.
        /// </summary>
        public long? EventSequence { get; init; }

        /// <summary>
        /// Gets the capture source.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Gets the capture status.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Gets the capture timestamp.
        /// </summary>
        public DateTime? CapturedAt { get; init; }
    }

    /// <summary>
    /// Form-scoped explanation for one pattern side.
    /// </summary>
    internal sealed record TransformExplainPatternForm
    {
        /// <summary>
        /// Gets the pattern form name.
        /// </summary>
        public string Form { get; init; }

        /// <summary>
        /// Gets the pattern form role.
        /// </summary>
        public string FormRole { get; init; }

        /// <summary>
        /// Gets the pattern form kind.
        /// </summary>
        public string Kind { get; init; }
    }

    /// <summary>
    /// Provides focused transform evidence explanation operations.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Explains why transform evidence applies to a pattern/file question.
        /// </summary>
        internal TransformExplainResult ExplainTransform(TransformExplainRequest request)
        {
            ArgumentNullException.ThrowIfNull(request, nameof(request));
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Transform, nameof(request.Transform));
            var transform = GetTransform(request.Transform);
            var targetSelector = request.TargetSelector.TrimToNull() ?? TransformInspectKinds.All;
            var patternSelector = request.PatternSelector.TrimToNull();
            var diagnostics = new List<TransformDiagnostic>();
            var targetResolution = ResolveHistoricalTargetsWithDiagnostics(transform, targetSelector);
            diagnostics.AddRange(targetResolution.Diagnostics);
            if (string.IsNullOrWhiteSpace(patternSelector)) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "explain_pattern_required",
                    Message = "Pattern explanations require --pattern.",
                    Suggestion = "Run `compose transform inspect <id> --section patterns --json` to list pattern ids, then rerun explain with `--pattern <id>`."
                });
            }
            var patterns = transform.LoadTransformPatterns();
            var pattern = patternSelector is null
                ? null
                : patterns.FirstOrDefault(pattern => string.Equals(pattern.Id, StringUtils.ToKebabCase(patternSelector), StringComparison.OrdinalIgnoreCase));
            if (patternSelector is not null && pattern is null) {
                diagnostics.Add(new TransformDiagnostic {
                    Severity = "error",
                    Code = "explain_pattern_not_found",
                    Message = $"Pattern `{patternSelector}` was not found in transform `{transform.Name}`.",
                    Suggestion = "Run `compose transform inspect <id> --section patterns --json` to list pattern ids."
                });
            }
            if (!targetResolution.Ok || pattern is null) {
                return new TransformExplainResult {
                    Ok = false,
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    TargetSelector = targetResolution.TargetSelector,
                    PatternSelector = patternSelector,
                    FilePath = request.FilePath,
                    Diagnostics = diagnostics,
                    NextActions = BuildExplainNextActions(transform.Name, diagnostics)
                };
            }
            var snapshots = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadTargetExecutionSnapshots(transform, targetResolution.Targets.Select(target => target.Id))
                .ToDictionary(snapshot => snapshot.TargetId, StringComparer.OrdinalIgnoreCase);
            var targets = targetResolution.Targets
                .Select(target => CreateExplainTarget(target, snapshots[target.Id], pattern, request.FilePath))
                .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new TransformExplainResult {
                Ok = !diagnostics.Any(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase)),
                TransformId = transform.Id,
                TransformName = transform.Name,
                TargetSelector = targetResolution.TargetSelector,
                PatternSelector = pattern.Id,
                FilePath = request.FilePath,
                Targets = targets,
                Diagnostics = diagnostics,
                NextActions = BuildExplainNextActions(transform.Name, diagnostics)
            };
        }

        /// <summary>
        /// Creates one target-scoped pattern explanation.
        /// </summary>
        private static TransformExplainTarget CreateExplainTarget(
            TransformTarget target,
            TargetExecutionSnapshot snapshot,
            ChangePattern pattern,
            string requestedFile)
        {
            var resolvedPath = ResolveExplainFilePath(target, requestedFile);
            var formExplanations = pattern.EnumerateForms()
                .Select(form => CreateExplainPatternForm(pattern, form.Name, form.Form))
                .ToList();
            var patternInstances = (snapshot.PatternInstances ?? [])
                .Where(instance => string.Equals(instance.PatternId, pattern.Id, StringComparison.OrdinalIgnoreCase))
                .Where(instance => string.IsNullOrWhiteSpace(resolvedPath)
                    || ExplainEvidencePathMatches(target, resolvedPath, instance.FilePath)
                    || (instance.Occurrences ?? []).Any(occurrence =>
                        ExplainEvidencePathMatches(target, resolvedPath, occurrence.FilePath)))
                .ToList();
            return new TransformExplainTarget {
                TargetId = target.Id,
                WorkspaceDirectory = target.WorkspaceDirectory,
                Pattern = new TransformExplainPattern {
                    Id = pattern.Id,
                    Title = pattern.Title,
                    Description = pattern.Description,
                    PatternRole = ChangePatternRules.GetPatternRole(pattern),
                    Globs = pattern.Globs ?? []
                },
                FileDecision = CreateExplainFileDecision(target, resolvedPath, pattern),
                FileCapture = CreateExplainCapture(snapshot.FileEvidenceCapture),
                Forms = formExplanations,
                PatternInstances = patternInstances
            };
        }

        /// <summary>
        /// Creates one form's matcher explanation.
        /// </summary>
        private static TransformExplainPatternForm CreateExplainPatternForm(
            ChangePattern pattern,
            string formName,
            ChangePatternForm form)
        {
            return new TransformExplainPatternForm {
                Form = formName,
                FormRole = ChangePatternRules.GetFormRole(pattern, formName),
                Kind = form?.Kind
            };
        }

        /// <summary>
        /// Creates the pattern's file-level scope decision.
        /// </summary>
        private static TransformExplainFileDecision CreateExplainFileDecision(
            TransformTarget target,
            string resolvedPath,
            ChangePattern pattern)
        {
            var relativePaths = GetExplainRelativePaths(target, resolvedPath).ToList();
            var (applies, matchedGlobs) = ExplainPatternScope(target, resolvedPath, pattern);
            var isUnderTarget = IsExplainPathUnderTarget(target, resolvedPath, out var relativeToTarget);
            var relativeToWorkspace = TryGetExplainWorkspaceRelativePath(target, resolvedPath);
            var reason = !isUnderTarget
                ? "outside-target"
                : applies
                    ? "included-by-pattern-scope"
                    : "excluded-by-pattern-scope";
            return new TransformExplainFileDecision {
                RequestedPath = resolvedPath,
                NormalizedPath = PathUtils.NormalizePathToUnixStyle(resolvedPath),
                RelativeToTarget = relativeToTarget,
                RelativeToWorkspace = relativeToWorkspace,
                IsUnderTarget = isUnderTarget,
                AppliesToPattern = applies,
                MatchedGlobs = matchedGlobs,
                ConsideredRelativePaths = relativePaths,
                Reason = reason
            };
        }

        /// <summary>
        /// Resolves an explanation file path against the target workspace.
        /// </summary>
        private static string ResolveExplainFilePath(TransformTarget target, string requestedFile)
        {
            if (string.IsNullOrWhiteSpace(requestedFile)) {
                return null;
            }
            var path = requestedFile.Trim();
            if (Path.IsPathRooted(path)) {
                return PathUtils.Normalize(path);
            }
            return PathUtils.Normalize(Path.Combine(target.WorkspaceDirectory, path));
        }

        /// <summary>
        /// Explains whether the pattern applies to one file path.
        /// </summary>
        private static (bool Applies, IReadOnlyList<string> MatchedGlobs) ExplainPatternScope(
            TransformTarget target,
            string resolvedPath,
            ChangePattern pattern)
        {
            var globs = pattern.Globs?
                .Where(glob => !string.IsNullOrWhiteSpace(glob))
                .ToList() ?? [];
            if (string.IsNullOrWhiteSpace(resolvedPath)) {
                return (globs.Count == 0, []);
            }
            if (!IsExplainPathUnderTarget(target, resolvedPath, out _)) {
                return (false, []);
            }
            if (globs.Count == 0) {
                return (true, []);
            }
            var relativePaths = GetExplainRelativePaths(target, resolvedPath).ToList();
            var matched = globs
                .Where(glob => relativePaths.Any(path => PathUtils.MatchesGlobPattern(path, glob)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(glob => glob, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return (matched.Count > 0, matched);
        }

        /// <summary>
        /// Enumerates relative paths used for target-root and workspace-root glob matching.
        /// </summary>
        private static IEnumerable<string> GetExplainRelativePaths(TransformTarget target, string resolvedPath)
        {
            if (string.IsNullOrWhiteSpace(resolvedPath)) {
                yield break;
            }
            if (IsExplainPathUnderTarget(target, resolvedPath, out var relativeToTarget)) {
                yield return relativeToTarget;
            }
            var relativeToWorkspace = TryGetExplainWorkspaceRelativePath(target, resolvedPath);
            if (!string.IsNullOrWhiteSpace(relativeToWorkspace)) {
                yield return relativeToWorkspace;
            }
        }

        /// <summary>
        /// Returns whether a path is within the target workspace.
        /// </summary>
        private static bool IsExplainPathUnderTarget(
            TransformTarget target,
            string resolvedPath,
            out string relativeToTarget)
        {
            return PathUtils.TryGetRelativePathUnderDirectory(resolvedPath, target?.WorkspaceDirectory, out relativeToTarget);
        }

        /// <summary>
        /// Returns the workspace-relative path when the requested file is inside the selected target.
        /// </summary>
        private static string TryGetExplainWorkspaceRelativePath(TransformTarget target, string resolvedPath)
        {
            if (!IsExplainPathUnderTarget(target, resolvedPath, out _)) {
                return null;
            }
            var workspaceRoot = target?.Root?.WorkspaceMetadata?.WorkspaceRoot;
            if (string.IsNullOrWhiteSpace(workspaceRoot)) {
                return null;
            }
            var normalizedWorkspaceRoot = PathUtils.Normalize(workspaceRoot);
            if (!PathUtils.IsUnderDirectory(resolvedPath, normalizedWorkspaceRoot)) {
                return null;
            }
            var relativePath = Path.GetRelativePath(normalizedWorkspaceRoot, resolvedPath);
            if (Path.IsPathRooted(relativePath)
                || relativePath.Equals("..", StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)) {
                return null;
            }
            return PathUtils.NormalizePathToUnixStyle(relativePath);
        }

        /// <summary>
        /// Returns whether an evidence path identifies the requested file.
        /// </summary>
        private static bool ExplainEvidencePathMatches(
            TransformTarget target,
            string resolvedPath,
            string evidencePath)
        {
            if (string.IsNullOrWhiteSpace(resolvedPath) || string.IsNullOrWhiteSpace(evidencePath)) {
                return false;
            }
            var normalizedEvidence = PathUtils.Normalize(evidencePath);
            if (Path.IsPathRooted(evidencePath)) {
                return string.Equals(normalizedEvidence, resolvedPath, StringComparison.OrdinalIgnoreCase);
            }
            return GetExplainRelativePaths(target, resolvedPath)
                .Any(path => string.Equals(path, PathUtils.NormalizePathToUnixStyle(evidencePath), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Creates compact file capture provenance.
        /// </summary>
        private static TransformExplainCapture CreateExplainCapture(TransformFileEvidenceSnapshot capture) =>
            capture is null ? null : new TransformExplainCapture {
                CaptureId = capture.CaptureId,
                IterationId = capture.IterationId,
                Pass = capture.Pass,
                ExecutionRevision = capture.ExecutionRevision,
                EventSequence = capture.EventSequence,
                Source = capture.Source,
                Status = capture.Status,
                CapturedAt = capture.CapturedAt
            };

        /// <summary>
        /// Builds next actions for explain output.
        /// </summary>
        private static IReadOnlyList<string> BuildExplainNextActions(
            string transformName,
            IReadOnlyList<TransformDiagnostic> diagnostics)
        {
            if (diagnostics.Any(diagnostic => string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))) {
                return [$"compose transform inspect {transformName} --section patterns --json"];
            }
            return [$"compose transform inspect {transformName} --section all --json"];
        }
    }
}
