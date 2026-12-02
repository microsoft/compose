////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_findings_scenarios.cs
//
//  Abstract:
//      Authored code finding scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored code finding test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored code finding scenario.
        /// </summary>
        private string ExecuteCodeFindingsScenario(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<CodeFindingsScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "import" => ExecuteFindingImport(definition),
                "source-windows" => ExecuteSourceWindows(testCase, definition),
                _ => throw new InvalidDataException(
                    $"Unsupported code finding operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Imports and serializes authored CSV findings.
        /// </summary>
        private string ExecuteFindingImport(CodeFindingsScenarioDefinition definition)
        {
            var workspace = CreateTempDirectory();
            var csvPath = Path.Combine(workspace, "findings.csv");
            FileUtils.WriteFile(csvPath, definition.Csv);
            var findings = CodeFindingImportService.ReadCsv(
                new CodeFindingCsvImport {
                    Id = definition.ImportId,
                    Columns = definition.Columns
                },
                csvPath,
                workspace);
            var results = new StringBuilder();
            if (definition.FullDetails) {
                results.AppendLine($"Count: {findings.Count}");
                foreach (var finding in findings.OrderBy(item => item.RowOrdinal)) {
                    results.AppendLine($"Row: {finding.RowOrdinal}");
                    results.AppendLine($"  Id: {finding.FindingId}");
                    results.AppendLine($"  Fingerprint: {finding.Fingerprint}");
                    results.AppendLine($"  Target: {finding.TargetId}");
                    results.AppendLine(
                        $"  Location: {finding.Range.FilePath}:" +
                        $"{finding.Range.StartLine}-{finding.Range.EndLine}");
                    results.AppendLine($"  Code: {finding.Code}");
                    results.AppendLine($"  Severity: {finding.Severity}");
                    results.AppendLine($"  Category: {finding.Category}");
                    results.AppendLine($"  Message: {finding.Message}");
                }
            }
            else {
                foreach (var finding in findings.OrderBy(item => item.RowOrdinal)) {
                    results.AppendLine(
                        $"Location: {finding.Range.FilePath}:" +
                        $"{finding.Range.StartLine}-{finding.Range.EndLine}");
                    results.AppendLine($"Code: {finding.Code ?? "(null)"}");
                    results.AppendLine($"Message: {finding.Message}");
                }
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Resolves and serializes authored source windows.
        /// </summary>
        private string ExecuteSourceWindows(
            MarkdownScenarioCase testCase,
            CodeFindingsScenarioDefinition definition)
        {
            var workspace = CreateTempDirectory();
            foreach (var file in definition.Files) {
                var relativePath = NormalizeScenarioFilePath(
                    file.Key,
                    testCase.Title);
                var path = Path.Combine(
                    workspace,
                    relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!PathUtils.IsUnderDirectory(path, workspace)) {
                    throw new InvalidDataException(
                        $"Source file path `{file.Key}` escapes its temporary directory.");
                }
                FileUtils.WriteFile(path, file.Value);
            }
            var results = new StringBuilder();
            foreach (var input in definition.Windows) {
                var relativePath = NormalizeScenarioFilePath(
                    input.Range.FilePath,
                    testCase.Title);
                var sourcePath = Path.Combine(
                    workspace,
                    relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!PathUtils.IsUnderDirectory(sourcePath, workspace)) {
                    throw new InvalidDataException(
                        $"Source window path `{input.Range.FilePath}` escapes its temporary directory.");
                }
                var window = CodeSourceWindowResolver.Resolve(
                    input.Range with { FilePath = relativePath },
                    workspace,
                    input.ContextLines);
                results.AppendLine($"# {input.Label}");
                results.AppendLine($"Status: {window.Status}");
                results.AppendLine(
                    $"Diagnostic: {window.DiagnosticCode ?? "(none)"}");
                results.AppendLine(
                    $"Requested: {window.Range.FilePath}:" +
                    $"{window.Range.StartLine}-{window.Range.EndLine}");
                results.AppendLine(
                    $"Window: {window.WindowStartLine?.ToString() ?? "(null)"}-" +
                    $"{window.WindowEndLine?.ToString() ?? "(null)"}");
                results.AppendLine(
                    $"Text: {FormatSourceWindowText(window.Text)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Formats source window text for compact output.
        /// </summary>
        private static string FormatSourceWindowText(string text) =>
            string.IsNullOrWhiteSpace(text)
                ? "(null)"
                : text.Replace("\n", " | ", StringComparison.Ordinal);

        /// <summary>
        /// Authored code finding scenario definition.
        /// </summary>
        private sealed record CodeFindingsScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets the finding import identifier.
            /// </summary>
            public string ImportId { get; init; }
            /// <summary>
            /// Gets authored CSV content.
            /// </summary>
            public string Csv { get; init; }
            /// <summary>
            /// Gets optional CSV column overrides.
            /// </summary>
            public CodeFindingColumns Columns { get; init; }
            /// <summary>
            /// Gets whether all finding fields are emitted.
            /// </summary>
            public bool FullDetails { get; init; }
            /// <summary>
            /// Gets authored workspace files.
            /// </summary>
            public Dictionary<string, string> Files { get; init; } = [];
            /// <summary>
            /// Gets source window requests.
            /// </summary>
            public List<CodeFindingWindowInput> Windows { get; init; } = [];
        }

        /// <summary>
        /// One authored source window request.
        /// </summary>
        private sealed record CodeFindingWindowInput
        {
            /// <summary>
            /// Gets the stable output label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets the requested source range.
            /// </summary>
            public CodeLocationRange Range { get; init; }
            /// <summary>
            /// Gets surrounding source context lines.
            /// </summary>
            public int ContextLines { get; init; } = 1;
        }
    }
}
