////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      code_classification_scenarios.cs
//
//  Abstract:
//      Authored code-shape scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Compose.CodeAnalysis;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored code classification test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Stable shape report serialization options.
        /// </summary>
        private static readonly JsonSerializerOptions codeClassificationJsonOptions =
            new(JsonSerializerDefaults.Web) {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Converters = {
                    new JsonStringEnumConverter()
                }
            };

        /// <summary>
        /// Executes one authored code classification scenario.
        /// </summary>
        private static string ExecuteCodeClassificationScenario(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<CodeClassificationScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "shape-report" => ExecuteShapeReport(definition),
                _ => throw new InvalidDataException(
                    $"Unsupported code classification operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Creates one stable shape extraction report.
        /// </summary>
        private static string ExecuteShapeReport(
            CodeClassificationScenarioDefinition definition)
        {
            var language = CodeParserLanguage.ByName(definition.Language);
            var results = definition.Inputs
                .Select(input => CodeShapeExtraction.CreateResult(
                    new CodeClassificationInput {
                        Id = input.SourceId,
                        Text = input.Text,
                        FilePath = input.FilePath
                    },
                    language))
                .ToList();
            var before = results.Single(result =>
                result.Id == definition.BeforeId).Shapes;
            var issue = results.Single(result =>
                result.Id == definition.IssueId).Shapes;
            var after = results.Single(result =>
                result.Id == definition.AfterId).Shapes;
            var beforeShape = before.Find(CodeShapeNames.Syntactic);
            var issueShape = issue.Find(CodeShapeNames.Syntactic);
            var afterShape = after.Find(CodeShapeNames.Syntactic);
            var report = new {
                Results = results,
                SameObservedKey = issueShape?.Key == beforeShape?.Key,
                DifferentAfterKey = beforeShape?.Key != afterShape?.Key,
                Edit = CodeShapeExtraction.CreateEditShape(
                    before,
                    after,
                    CodeShapeNames.Syntactic)
            };
            return JsonSerializer.Serialize(
                report,
                codeClassificationJsonOptions).TrimEnd();
        }

        /// <summary>
        /// Authored code classification scenario definition.
        /// </summary>
        private sealed record CodeClassificationScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets source or shape inputs.
            /// </summary>
            public List<CodeClassificationScenarioInput> Inputs { get; init; } = [];
            /// <summary>
            /// Gets the shape report parser language.
            /// </summary>
            public string Language { get; init; }
            /// <summary>
            /// Gets the observed issue input identifier.
            /// </summary>
            public string IssueId { get; init; }
            /// <summary>
            /// Gets the before input identifier.
            /// </summary>
            public string BeforeId { get; init; }
            /// <summary>
            /// Gets the after input identifier.
            /// </summary>
            public string AfterId { get; init; }
        }

        /// <summary>
        /// One authored code classification input.
        /// </summary>
        private sealed record CodeClassificationScenarioInput
        {
            /// <summary>
            /// Gets source text.
            /// </summary>
            public string Text { get; init; }
            /// <summary>
            /// Gets an optional source file path.
            /// </summary>
            public string FilePath { get; init; }
            /// <summary>
            /// Gets a source identifier.
            /// </summary>
            public string SourceId { get; init; }
        }
    }
}
