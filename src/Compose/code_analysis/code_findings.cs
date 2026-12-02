////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_findings.cs
//
//  Abstract:
//      Generic code finding import primitives for Compose code analysis.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Compose.Utils;
using CsvHelper;
using CsvHelper.Configuration;

namespace Compose.CodeAnalysis
{
    /// <summary>
    /// One normalized diagnostic or finding row.
    /// </summary>
    internal sealed record CodeFindingRecord
    {
        /// <summary>
        /// 1-based source row ordinal, excluding any header row.
        /// </summary>
        public int RowOrdinal { get; init; }

        /// <summary>
        /// Internal finding id derived from the normalized fingerprint.
        /// </summary>
        public string FindingId { get; init; }

        /// <summary>
        /// Deterministic finding fingerprint.
        /// </summary>
        public string Fingerprint { get; init; }

        /// <summary>
        /// Optional target id from the input row.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Source range associated with this finding.
        /// </summary>
        public CodeLocationRange Range { get; init; }

        /// <summary>
        /// Optional diagnostic code/rule.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// Optional diagnostic severity.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Optional finding category.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Optional diagnostic message.
        /// </summary>
        public string Message { get; init; }
    }

    /// <summary>
    /// Column mappings for generic code finding imports.
    /// </summary>
    internal sealed record CodeFindingColumns
    {
        /// <summary>
        /// CSV header containing file paths.
        /// </summary>
        public string File { get; init; }

        /// <summary>
        /// CSV header containing start lines.
        /// </summary>
        public string StartLine { get; init; }

        /// <summary>
        /// CSV header containing start columns.
        /// </summary>
        public string StartColumn { get; init; }

        /// <summary>
        /// CSV header containing end lines.
        /// </summary>
        public string EndLine { get; init; }

        /// <summary>
        /// CSV header containing end columns.
        /// </summary>
        public string EndColumn { get; init; }

        /// <summary>
        /// CSV header containing diagnostic codes or rules.
        /// </summary>
        public string Code { get; init; }

        /// <summary>
        /// CSV header containing severity values.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// CSV header containing finding categories.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// CSV header containing diagnostic messages.
        /// </summary>
        public string Message { get; init; }

        /// <summary>
        /// CSV header containing target ids.
        /// </summary>
        public string Target { get; init; }
    }

    /// <summary>
    /// CSV import options for code findings.
    /// </summary>
    internal sealed record CodeFindingCsvImport
    {
        /// <summary>
        /// Stable import id used for diagnostics and fingerprints.
        /// </summary>
        public string Id { get; init; }

        /// <summary>
        /// CSV input path.
        /// </summary>
        public string Path { get; init; }

        /// <summary>
        /// Optional explicit column mappings.
        /// </summary>
        public CodeFindingColumns Columns { get; init; }
    }

    /// <summary>
    /// Imports code findings from supported sources.
    /// </summary>
    internal static class CodeFindingImportService
    {
        /// <summary>
        /// Reads normalized code findings from a CSV input.
        /// </summary>
        internal static IReadOnlyList<CodeFindingRecord> ReadCsv(
            CodeFindingCsvImport input,
            string path,
            string workspaceDirectory) =>
            CodeFindingCsvImporter.Read(input, path, workspaceDirectory);
    }

    /// <summary>
    /// Imports normalized code findings from CSV files.
    /// </summary>
    internal static class CodeFindingCsvImporter
    {
        private static readonly string[] FileColumnAliases = ["file"];
        private static readonly string[] StartLineColumnAliases = ["start-line", "line"];
        private static readonly string[] StartColumnColumnAliases = ["start-column", "column"];
        private static readonly string[] EndLineColumnAliases = ["end-line"];
        private static readonly string[] EndColumnColumnAliases = ["end-column"];
        private static readonly string[] CodeColumnAliases = ["code"];
        private static readonly string[] MessageColumnAliases = ["message"];
        private static readonly string[] SeverityColumnAliases = ["severity"];
        private static readonly string[] CategoryColumnAliases = ["category"];
        private static readonly string[] TargetColumnAliases = ["target"];

        /// <summary>
        /// Reads normalized code findings from one CSV file.
        /// </summary>
        internal static IReadOnlyList<CodeFindingRecord> Read(
            CodeFindingCsvImport input,
            string path,
            string workspaceDirectory)
        {
            using var reader = new StreamReader(path);
            using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) {
                BadDataFound = null,
                MissingFieldFound = null,
                HeaderValidated = null,
                TrimOptions = TrimOptions.Trim
            });
            if (!csv.Read() || !csv.ReadHeader()) {
                throw new InvalidDataException($"Code finding CSV `{input?.Id ?? path}` does not contain a header row.");
            }
            var headers = csv.HeaderRecord ?? [];
            var columns = ResolveColumns(input ?? new CodeFindingCsvImport(), headers);
            var records = new List<CodeFindingRecord>();
            var rowOrdinal = 0;
            while (csv.Read()) {
                rowOrdinal++;
                var fileValue = GetField(csv, columns, "file");
                if (string.IsNullOrWhiteSpace(fileValue)) {
                    continue;
                }
                var filePath = NormalizeWorkspacePath(fileValue, workspaceDirectory);
                var startLine = TryParsePositiveInt(GetField(csv, columns, "startLine"));
                var endLine = TryParsePositiveInt(GetField(csv, columns, "endLine")) ?? startLine;
                var code = GetField(csv, columns, "code");
                var severity = GetField(csv, columns, "severity");
                var category = GetField(csv, columns, "category");
                var message = GetField(csv, columns, "message");
                var fingerprint = ComputeFingerprint(input?.Id, filePath, startLine, endLine, code, category, message);
                records.Add(new CodeFindingRecord {
                    RowOrdinal = rowOrdinal,
                    FindingId = CreateFindingId(fingerprint),
                    Fingerprint = fingerprint,
                    TargetId = GetField(csv, columns, "target"),
                    Range = new CodeLocationRange {
                        FilePath = filePath,
                        StartLine = startLine,
                        StartColumn = TryParsePositiveInt(GetField(csv, columns, "startColumn")),
                        EndLine = endLine,
                        EndColumn = TryParsePositiveInt(GetField(csv, columns, "endColumn"))
                    },
                    Code = code,
                    Severity = severity,
                    Category = category,
                    Message = message
                });
            }
            return records;
        }

        /// <summary>
        /// Resolves logical column names to concrete CSV headers.
        /// </summary>
        internal static Dictionary<string, string> ResolveColumns(CodeFindingCsvImport input, IReadOnlyList<string> headers)
        {
            var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (logicalName, headerName) in GetConfiguredColumns(input?.Columns)) {
                if (!headers.Any(header => string.Equals(header, headerName, StringComparison.OrdinalIgnoreCase))) {
                    throw new InvalidDataException(
                        $"Code finding input `{input?.Id ?? "(unknown)"}` column `{logicalName}` maps to missing CSV header `{headerName}`.");
                }
                columns[logicalName] = headerName;
            }
            AddInferredColumn(columns, "file", headers, FileColumnAliases, input?.Id, required: true);
            AddInferredColumn(columns, "startLine", headers, StartLineColumnAliases, input?.Id);
            AddInferredColumn(columns, "startColumn", headers, StartColumnColumnAliases, input?.Id);
            AddInferredColumn(columns, "endLine", headers, EndLineColumnAliases, input?.Id);
            AddInferredColumn(columns, "endColumn", headers, EndColumnColumnAliases, input?.Id);
            AddInferredColumn(columns, "code", headers, CodeColumnAliases, input?.Id);
            AddInferredColumn(columns, "message", headers, MessageColumnAliases, input?.Id);
            AddInferredColumn(columns, "severity", headers, SeverityColumnAliases, input?.Id);
            AddInferredColumn(columns, "category", headers, CategoryColumnAliases, input?.Id);
            AddInferredColumn(columns, "target", headers, TargetColumnAliases, input?.Id);
            return columns;
        }

        /// <summary>
        /// Normalizes a finding path to workspace-relative form.
        /// </summary>
        internal static string NormalizeWorkspacePath(string value, string workspaceDirectory)
        {
            var normalizedWorkspace = PathUtils.Normalize(workspaceDirectory);
            var candidate = value.Trim();
            if (Path.IsPathRooted(candidate)) {
                var relative = Path.GetRelativePath(normalizedWorkspace, PathUtils.Normalize(candidate));
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) {
                    throw new InvalidDataException($"Finding file path `{value}` is outside workspace `{workspaceDirectory}`.");
                }
                candidate = relative;
            }
            InputValidation.ValidateRelativePathLikeToken(candidate, "finding file path");
            return candidate.Replace('\\', '/');
        }

        /// <summary>
        /// Computes a stable finding fingerprint from normalized identity fields.
        /// </summary>
        internal static string ComputeFingerprint(
            string sourceId,
            string filePath,
            int? startLine,
            int? endLine,
            string code,
            string category,
            string message)
        {
            var messageHash = HashUtils.GetSha256Hex(message)[..12];
            var payload = string.Join('\u001f', "v1", sourceId ?? string.Empty, filePath ?? string.Empty, startLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, endLine?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, code ?? string.Empty, category ?? string.Empty, messageHash);
            return HashUtils.GetSha256Hex(payload)[..20];
        }

        /// <summary>
        /// Creates an internal finding id from the finding fingerprint.
        /// </summary>
        internal static string CreateFindingId(string fingerprint) =>
            $"finding-{fingerprint}";

        /// <summary>
        /// Returns explicitly configured logical CSV columns.
        /// </summary>
        private static IEnumerable<KeyValuePair<string, string>> GetConfiguredColumns(CodeFindingColumns columns)
        {
            columns ??= new CodeFindingColumns();
            if (!string.IsNullOrWhiteSpace(columns.File)) yield return new("file", columns.File);
            if (!string.IsNullOrWhiteSpace(columns.StartLine)) yield return new("startLine", columns.StartLine);
            if (!string.IsNullOrWhiteSpace(columns.StartColumn)) yield return new("startColumn", columns.StartColumn);
            if (!string.IsNullOrWhiteSpace(columns.EndLine)) yield return new("endLine", columns.EndLine);
            if (!string.IsNullOrWhiteSpace(columns.EndColumn)) yield return new("endColumn", columns.EndColumn);
            if (!string.IsNullOrWhiteSpace(columns.Code)) yield return new("code", columns.Code);
            if (!string.IsNullOrWhiteSpace(columns.Message)) yield return new("message", columns.Message);
            if (!string.IsNullOrWhiteSpace(columns.Severity)) yield return new("severity", columns.Severity);
            if (!string.IsNullOrWhiteSpace(columns.Category)) yield return new("category", columns.Category);
            if (!string.IsNullOrWhiteSpace(columns.Target)) yield return new("target", columns.Target);
        }

        /// <summary>
        /// Adds an inferred logical column when the CSV has one unambiguous alias.
        /// </summary>
        private static void AddInferredColumn(
            Dictionary<string, string> columns,
            string logicalName,
            IReadOnlyList<string> headers,
            IReadOnlyList<string> aliases,
            string inputId,
            bool required = false)
        {
            if (columns.ContainsKey(logicalName)) {
                return;
            }
            var matches = headers
                .Where(header => aliases.Contains(StringUtils.ToKebabCase(header), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 1) {
                columns[logicalName] = matches[0];
                return;
            }
            if (required) {
                throw new InvalidDataException(
                    matches.Count == 0
                        ? $"Code finding input `{inputId ?? "(unknown)"}` CSV must include a file column or set `columns.file`."
                        : $"Code finding input `{inputId ?? "(unknown)"}` CSV has ambiguous file columns; set `columns.file` explicitly.");
            }
        }

        /// <summary>
        /// Gets one field value from the current CSV row.
        /// </summary>
        private static string GetField(CsvReader csv, IReadOnlyDictionary<string, string> columns, string logicalName) =>
            columns.TryGetValue(logicalName, out var header) ? csv.GetField(header)?.Trim() : null;

        /// <summary>
        /// Parses a positive integer field.
        /// </summary>
        private static int? TryParsePositiveInt(string value) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? parsed
                : null;
    }
}
