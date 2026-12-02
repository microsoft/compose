////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_explain_scenarios.cs
//
//  Abstract:
//      Tests for transform evidence explanations.
//

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform explanation test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform explanation scenario.
        /// </summary>
        private async Task<string> ExecuteTransformExplainScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation");
            return operation?.Trim().ToLowerInvariant() switch {
                "pattern-glob-decision" =>
                    await ExecuteTransformExplainPatternGlobDecision(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform explain operation `{operation}`.")
            };
        }

        /// <summary>
        /// Executes effective glob decisions for forbidden diff evidence.
        /// </summary>
        private Task<string> ExecuteTransformExplainPatternGlobDecision(
            MarkdownScenarioCase testCase)
        {
            var definition = testCase.DeserializeInput<TransformExplainScenarioInput>("explain input");
            var workspaceDir = MaterializeScenarioFiles(testCase);
            var projectDir = ResolveAuthoredScenarioPath(
                workspaceDir,
                definition.TargetId,
                "Explain target id");
            var authoredEvidence = testCase.DeserializeInput<ExplainFileEvidence>("file evidence");
            var evidence = new TransformFileEvidenceCapture {
                CaptureId = authoredEvidence.CaptureId,
                TargetId = definition.TargetId,
                Source = authoredEvidence.Source,
                Status = authoredEvidence.Status,
                Changes = [.. authoredEvidence.Changes.Select(change =>
                    new TransformFileEvidenceChange {
                        Ordinal = change.Ordinal,
                        Path = ResolveAuthoredScenarioPath(
                            projectDir,
                            change.Path,
                            "Explain evidence change path"),
                        ChangeType = change.ChangeType,
                        Diff = testCase.RequireInput("diff appsettings").Text
                    })]
            };
            var transform = CreateContractTransform(
                definition.Goal,
                workspaceDir,
                new TargetCatalog {
                    Targets = [
                        new TargetEntry { Id = definition.TargetId, LocalPath = projectDir }
                    ]
                });
            transform.SaveTransformPatterns(
                testCase.DeserializeInput<System.Collections.Generic.List<ChangePattern>>(
                    "forbidden patterns"));
            var target = transform.GetFirstTarget();
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            database.RecordTargetPass(
                transform,
                target,
                testCase.DeserializeInput<TargetPassUpdate>("explain pass") with {
                    ChangedFiles = [.. evidence.Changes.Select(change =>
                        new FileTransform(change.Path, change.ChangeType))],
                    FileEvidenceCapture = evidence,
                    CurrentFileEvidenceCapture = evidence
                });
            database.MaterializeTargetEditGroups(transform, target);
            var service = new TransformService(new Settings {
                WorkspaceDirectory = workspaceDir
            }, workspaceDir);
            var authoredRequest = testCase.DeserializeInput<TransformExplainRequest>("explain request");
            var request = authoredRequest with {
                Transform = transform.Name,
                TargetSelector = $"name:{definition.TargetId}",
                FilePath = ResolveAuthoredScenarioPath(
                    projectDir,
                    authoredRequest.FilePath,
                    "Explain request file path")
            };
            var explanation = service.ExplainTransform(request);
            var results = new StringBuilder();
            AppendExplainPatternSummary(results, explanation, projectDir);
            return Task.FromResult(results.ToString().TrimEnd());
        }

        /// <summary>
        /// Authored transform explanation fixture metadata.
        /// </summary>
        private sealed record TransformExplainScenarioInput
        {
            /// <summary>
            /// Gets the accepted transform goal.
            /// </summary>
            public string Goal { get; init; }
            /// <summary>
            /// Gets the target identifier.
            /// </summary>
            public string TargetId { get; init; }
        }

        /// <summary>
        /// Authored explanation file evidence whose production DTO exposes internal members.
        /// </summary>
        /// <param name="CaptureId">The evidence capture identifier.</param>
        /// <param name="Source">The evidence source.</param>
        /// <param name="Status">The evidence status.</param>
        /// <param name="Changes">The captured file changes.</param>
        private sealed record ExplainFileEvidence(
            string CaptureId,
            string Source,
            string Status,
            System.Collections.Generic.IReadOnlyList<ExplainFileEvidenceChange> Changes);

        /// <summary>
        /// Authored changed-file portion of explanation evidence.
        /// </summary>
        /// <param name="Ordinal">The stable change ordinal.</param>
        /// <param name="Path">The changed file path.</param>
        /// <param name="ChangeType">The file change type.</param>
        private sealed record ExplainFileEvidenceChange(
            int Ordinal,
            string Path,
            FileChangeKind ChangeType);

        /// <summary>
        /// Appends a stable transform explain summary.
        /// </summary>
        private static void AppendExplainPatternSummary(
            StringBuilder results,
            TransformExplainResult explanation,
            string targetRoot)
        {
            results.AppendLine($"Ok={explanation.Ok}, Operation={explanation.Operation}, Targets={explanation.Targets.Count}, Diagnostics={string.Join(",", explanation.Diagnostics.Select(diagnostic => diagnostic.Code).OrderBy(code => code, StringComparer.OrdinalIgnoreCase))}");
            foreach (var target in explanation.Targets.OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"# {target.TargetId}");
                results.AppendLine($"Pattern={target.Pattern?.Id ?? "none"}:{target.Pattern?.PatternRole ?? "none"}");
                results.AppendLine($"  Globs={string.Join(";", target.Pattern?.Globs ?? [])}");
                if (target.FileDecision is not null) {
                    results.AppendLine(
                        $"File={PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(targetRoot, target.FileDecision.NormalizedPath))}, " +
                        $"UnderTarget={target.FileDecision.IsUnderTarget}, Applies={target.FileDecision.AppliesToPattern}, Reason={target.FileDecision.Reason}");
                    results.AppendLine($"  Considered={string.Join(";", target.FileDecision.ConsideredRelativePaths)}");
                    results.AppendLine($"  MatchedGlobs={string.Join(";", target.FileDecision.MatchedGlobs)}");
                }
                results.AppendLine($"FileCapture={target.FileCapture?.CaptureId ?? "none"}:{target.FileCapture?.Source ?? "none"}:{target.FileCapture?.Status ?? "none"}");
                foreach (var form in target.Forms.OrderBy(form => form.Form, StringComparer.OrdinalIgnoreCase)) {
                    results.AppendLine($"Form={form.Form}:{form.FormRole}:{form.Kind}");
                }
                results.AppendLine($"PatternInstances={target.PatternInstances.Count}");
                foreach (var instance in target.PatternInstances
                    .OrderBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                    results.AppendLine(
                        $"  Instance={instance.InstanceId}:{instance.PatternId}:{instance.Status}:{instance.Reason}:" +
                        $"{NormalizePath(instance.FilePath, targetRoot)}:{instance.EditKey ?? "none"}:{instance.Occurrences.Count}");
                    foreach (var occurrence in instance.Occurrences
                        .OrderBy(occurrence => occurrence.Side, StringComparer.Ordinal)
                        .ThenBy(occurrence => occurrence.StartLine)
                        .ThenBy(occurrence => occurrence.StartColumn)) {
                        results.AppendLine(
                            $"    Occurrence={occurrence.OccurrenceId}:{occurrence.FormName}:{occurrence.FormRole}:{occurrence.Side}:" +
                            $"{NormalizePath(occurrence.FilePath, targetRoot)}:" +
                            $"{occurrence.StartLine}:{occurrence.StartColumn}-{occurrence.EndLine}:{occurrence.EndColumn}");
                    }
                }
            }
        }

        /// <summary>
        /// Normalizes an evidence path for stable scenario output.
        /// </summary>
        private static string NormalizePath(string path, string targetRoot)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return "none";
            }
            return PathUtils.NormalizePathToUnixStyle(
                Path.IsPathRooted(path)
                    ? Path.GetRelativePath(targetRoot, path)
                    : path);
        }
    }
}
