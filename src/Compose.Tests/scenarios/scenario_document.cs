////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      scenario_document.cs
//
//  Abstract:
//      Authored Markdown scenario discovery and expected-output verification.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// One authored Markdown scenario.
    /// </summary>
    public sealed record MarkdownScenarioCase
    {
        /// <summary>
        /// Synchronizes authored-content consumption tracking.
        /// </summary>
        private readonly Lock consumptionLock = new();
        /// <summary>
        /// Authored input names consumed by the scenario runner.
        /// </summary>
        private readonly HashSet<string> consumedInputNames =
            new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Authored top-level scenario property names consumed by the scenario runner.
        /// </summary>
        private readonly HashSet<string> consumedPropertyNames =
            new(StringComparer.Ordinal);
        /// <summary>
        /// Gets the authored scenario title.
        /// </summary>
        public string Title { get; init; }
        /// <summary>
        /// Gets the stable native test name.
        /// </summary>
        public string TestName { get; init; }
        /// <summary>
        /// Gets the scenario document path.
        /// </summary>
        public string FilePath { get; init; }
        /// <summary>
        /// Gets the authored scenario JSON.
        /// </summary>
        public string ScenarioJson { get; init; }
        /// <summary>
        /// Gets the parsed authored scenario metadata.
        /// </summary>
        internal JsonElement Scenario { get; init; }
        /// <summary>
        /// Gets every case loaded from the same authored document.
        /// </summary>
        internal IReadOnlyList<MarkdownScenarioCase> DocumentCases { get; set; } = [];
        /// <summary>
        /// Gets whether the domain executor completed and reported all of its accesses.
        /// </summary>
        internal bool ExecutionCompleted { get; set; }
        /// <summary>
        /// Gets the optional immutable fixture seed requested by this scenario.
        /// </summary>
        internal string FixtureSeed =>
            Scenario.TryGetProperty("fixtureSeed", out var value)
            && value.ValueKind is JsonValueKind.String
                ? value.GetString()?.Trim()
                : null;
        /// <summary>
        /// Gets the current expected output, when authored.
        /// </summary>
        public string Expected { get; init; }
        /// <summary>
        /// Gets per-case runner metadata.
        /// </summary>
        internal ScenarioRequirements Requirements { get; init; }
        /// <summary>
        /// Gets authored fenced inputs other than scenario metadata and expected output.
        /// </summary>
        internal IReadOnlyList<MarkdownScenarioInput> Inputs { get; init; } = [];

        /// <summary>
        /// Deserializes authored scenario metadata into one typed definition.
        /// </summary>
        internal T Deserialize<T>()
        {
            var value = Scenario.Deserialize<T>(ScenarioDocument.JsonOptions)
                ?? throw new InvalidDataException(
                    $"Scenario `{Title}` is invalid for `{typeof(T).Name}`.");
            var serializableNames = ScenarioDocument.JsonOptions
                .GetTypeInfo(typeof(T))
                .Properties
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (consumptionLock) {
                foreach (var property in Scenario.EnumerateObject()) {
                    if (serializableNames.Contains(property.Name)) {
                        consumedPropertyNames.Add(property.Name);
                    }
                }
            }
            return value;
        }

        /// <summary>
        /// Deserializes one required authored fenced input.
        /// </summary>
        /// <typeparam name="T">Expected authored input type.</typeparam>
        /// <param name="name">Second-level input heading.</param>
        /// <returns>The deserialized authored input.</returns>
        internal T DeserializeInput<T>(string name)
        {
            var input = RequireInput(name);
            try {
                return JsonSerializer.Deserialize<T>(
                    input.Text,
                    ScenarioDocument.JsonOptions)
                    ?? throw new InvalidDataException(
                        $"Scenario `{Title}` input `## {input.Name}` is invalid for `{typeof(T).Name}`.");
            }
            catch (JsonException exception) {
                throw new InvalidDataException(
                    $"Scenario `{Title}` input `## {input.Name}` is invalid for `{typeof(T).Name}`.",
                    exception);
            }
        }

        /// <summary>
        /// Gets one required authored scenario string property.
        /// </summary>
        internal string RequireString(string propertyName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                propertyName,
                nameof(propertyName));
            var property = RequireProperty(propertyName);
            if (property.Value.ValueKind is JsonValueKind.String
                && !string.IsNullOrWhiteSpace(property.Value.GetString())) {
                return property.Value.GetString();
            }
            throw new InvalidDataException(
                $"Scenario `{Title}` requires string property `{propertyName}`.");
        }

        /// <summary>
        /// Gets one required authored scenario integer property.
        /// </summary>
        internal int RequireInt32(string propertyName)
        {
            var property = RequireProperty(propertyName);
            if (property.Value.TryGetInt32(out var value)) return value;
            throw new InvalidDataException(
                $"Scenario `{Title}` requires integer property `{propertyName}`.");
        }

        /// <summary>
        /// Gets one required authored scenario Boolean property.
        /// </summary>
        internal bool RequireBoolean(string propertyName)
        {
            var property = RequireProperty(propertyName);
            if (property.Value.ValueKind is JsonValueKind.True) return true;
            if (property.Value.ValueKind is JsonValueKind.False) return false;
            throw new InvalidDataException(
                $"Scenario `{Title}` requires Boolean property `{propertyName}`.");
        }

        /// <summary>
        /// Gets and tracks one exact top-level authored scenario property.
        /// </summary>
        private JsonProperty RequireProperty(string propertyName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyName, nameof(propertyName));
            var matches = Scenario
                .EnumerateObject()
                .Where(property => string.Equals(
                    property.Name,
                    propertyName,
                    StringComparison.Ordinal))
                .Take(2)
                .ToList();
            if (matches.Count != 1) {
                throw new InvalidDataException(
                    $"Scenario `{Title}` requires property `{propertyName}`.");
            }
            lock (consumptionLock) consumedPropertyNames.Add(matches[0].Name);
            return matches[0];
        }

        /// <summary>
        /// Gets one required authored fenced input.
        /// </summary>
        internal MarkdownScenarioInput RequireInput(string name)
        {
            var input = Inputs.SingleOrDefault(input =>
                string.Equals(input.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(
                    $"Scenario `{Title}` is missing required `## {name}` input.");
            lock (consumptionLock) consumedInputNames.Add(input.Name);
            return input;
        }

        /// <summary>
        /// Gets authored inputs of one kind in document order.
        /// </summary>
        internal IReadOnlyList<MarkdownScenarioInput> InputsOfKind(string kind)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind, nameof(kind));
            IReadOnlyList<MarkdownScenarioInput> inputs = [
                .. Inputs.Where(input =>
                    string.Equals(input.Name, kind, StringComparison.OrdinalIgnoreCase)
                    || input.Name.StartsWith($"{kind} ", StringComparison.OrdinalIgnoreCase))
            ];
            lock (consumptionLock) {
                foreach (var input in inputs) consumedInputNames.Add(input.Name);
            }
            return inputs;
        }

        /// <summary>
        /// Marks infrastructure-owned top-level scenario properties consumed.
        /// </summary>
        /// <param name="names">Exact authored property names handled during discovery.</param>
        internal void ConsumeInfrastructureProperties(IEnumerable<string> names)
        {
            ArgumentNullException.ThrowIfNull(names, nameof(names));
            lock (consumptionLock) {
                foreach (var name in names) consumedPropertyNames.Add(name);
            }
        }

        /// <summary>
        /// Marks exact top-level scenario properties consumed by an external runner.
        /// </summary>
        /// <param name="names">Exact authored property names reported by the runner.</param>
        internal void ConsumeProperties(IEnumerable<string> names)
        {
            ArgumentNullException.ThrowIfNull(names, nameof(names));
            lock (consumptionLock) {
                var reported = new HashSet<string>(StringComparer.Ordinal);
                foreach (var name in names) {
                    if (!reported.Add(name)) {
                        throw new InvalidDataException(
                            $"Scenario `{Title}` cannot consume duplicate scenario property `{name}`.");
                    }
                    if (!Scenario.EnumerateObject().Any(property =>
                        string.Equals(property.Name, name, StringComparison.Ordinal))) {
                        throw new InvalidDataException(
                            $"Scenario `{Title}` cannot consume unknown scenario property `{name}`.");
                    }
                }
                foreach (var name in reported) consumedPropertyNames.Add(name);
            }
        }

        /// <summary>
        /// Marks the specified authored inputs consumed by an external runner.
        /// </summary>
        /// <param name="names">Exact second-level input headings reported by the runner.</param>
        internal void ConsumeInputs(IEnumerable<string> names)
        {
            ArgumentNullException.ThrowIfNull(names, nameof(names));
            lock (consumptionLock) {
                var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in names) {
                    var matches = Inputs
                        .Where(input => string.Equals(
                            input.Name,
                            name,
                            StringComparison.OrdinalIgnoreCase))
                        .Take(2)
                        .ToList();
                    if (matches.Count == 0) {
                        throw new InvalidDataException(
                            $"Scenario `{Title}` cannot consume unknown named input `## {name}`.");
                    }
                    if (matches.Count > 1 || !consumed.Add(matches[0].Name)) {
                        throw new InvalidDataException(
                            $"Scenario `{Title}` cannot consume ambiguous duplicate named input `## {name}`.");
                    }
                }
                foreach (var name in consumed) consumedInputNames.Add(name);
            }
        }

        /// <summary>
        /// Verifies that the runner consumed every authored property and named input.
        /// </summary>
        internal void VerifyAuthoredContentConsumed()
        {
            List<string> unusedProperties;
            List<string> unusedInputs;
            lock (consumptionLock) {
                unusedProperties = [
                    .. Scenario
                        .EnumerateObject()
                        .Where(property => !consumedPropertyNames.Contains(property.Name))
                        .Select(property => $"`{property.Name}`")
                ];
                unusedInputs = [
                    .. Inputs
                        .Where(input => !consumedInputNames.Contains(input.Name))
                        .Select(input => $"`## {input.Name}`")
                ];
            }
            if (unusedProperties.Count == 0 && unusedInputs.Count == 0) return;
            var details = new List<string>();
            if (unusedProperties.Count > 0) {
                details.Add(
                    $"unused scenario properties: {string.Join(", ", unusedProperties)}");
            }
            if (unusedInputs.Count > 0) {
                details.Add($"unused named inputs: {string.Join(", ", unusedInputs)}");
            }
            throw new InvalidDataException(
                $"Scenario `{Title}` contains {string.Join("; ", details)}.");
        }

        /// <summary>
        /// Gets the exact unconsumed top-level scenario property names.
        /// </summary>
        internal IReadOnlySet<string> GetUnusedPropertyNames()
        {
            lock (consumptionLock) {
                return Scenario
                    .EnumerateObject()
                    .Where(property => !consumedPropertyNames.Contains(property.Name))
                    .Select(property => property.Name)
                    .ToHashSet(StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// Tests whether one exact authored input was consumed by this case.
        /// </summary>
        internal bool IsInputConsumed(string name)
        {
            lock (consumptionLock) return consumedInputNames.Contains(name);
        }
    }

    /// <summary>
    /// One named fenced input collocated with an authored scenario.
    /// </summary>
    /// <param name="Name">Second-level input heading.</param>
    /// <param name="Language">Optional Markdown fence language.</param>
    /// <param name="Text">Input body.</param>
    /// <param name="IsShared">Whether the input is authored in the document-shared section.</param>
    internal sealed record MarkdownScenarioInput(
        string Name,
        string Language,
        string Text,
        bool IsShared);

    /// <summary>
    /// Loads and verifies authored Markdown scenario documents.
    /// </summary>
    internal static partial class ScenarioDocument
    {
        /// <summary>
        /// Matches fenced content under any second-level heading.
        /// </summary>
        [GeneratedRegex(
            @"(?m)^## (?<heading>[^\r\n]+)\r?\n(?<fence>`{3,})(?<language>[^\r\n]*)\r?\n(?<body>[\s\S]*?)\r?\n\k<fence>[ \t]*(?=\r?\n(?:[ \t]*\r?\n)*(?:#{1,2} |\z)|\z)",
            RegexOptions.CultureInvariant)]
        private static partial Regex FencedSectionRegex();

        /// <summary>
        /// Matches alphanumeric test-name tokens.
        /// </summary>
        [GeneratedRegex("[A-Za-z0-9]+", RegexOptions.CultureInvariant)]
        private static partial Regex TestNameTokenRegex();

        /// <summary>
        /// Maximum time one scenario document update waits for another process.
        /// </summary>
        private static readonly TimeSpan updateLockTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Gets the shared authored-scenario JSON options.
        /// </summary>
        internal static JsonSerializerOptions JsonOptions { get; } =
            new(JsonSerializerDefaults.Web) {
                PropertyNameCaseInsensitive = true
            };

        /// <summary>
        /// Loads authored cases without requiring expected output.
        /// </summary>
        /// <param name="filePath">Repository-relative or absolute Markdown path.</param>
        /// <returns>The authored cases.</returns>
        internal static IReadOnlyList<MarkdownScenarioCase> Load(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            var absolutePath = Path.IsPathRooted(filePath)
                ? PathUtils.Normalize(filePath)
                : Path.Combine(TestUtils.GetRepositoryRootDirPath(), filePath);
            var source = FileUtils.ReadFile(absolutePath);
            var headings = FindScenarioHeadings(source);
            IReadOnlyList<MarkdownScenarioInput> sharedInputs = [];
            if (headings.Count > 0
                && string.Equals(
                    headings[0].Title,
                    "Shared files",
                    StringComparison.Ordinal)) {
                var sharedEnd = headings.Count > 1
                    ? headings[1].Index
                    : source.Length;
                sharedInputs = ReadInputs(
                    source[headings[0].Index..sharedEnd],
                    $"{Path.GetFileName(absolutePath)} shared files",
                    isShared: true);
                headings.RemoveAt(0);
            }
            if (headings.Any(heading => string.Equals(
                heading.Title,
                "Shared files",
                StringComparison.Ordinal))) {
                throw new InvalidDataException(
                    $"Scenario document `{absolutePath}` must place `# Shared files` before every case.");
            }
            var cases = new List<MarkdownScenarioCase>();
            for (int index = 0; index < headings.Count; index++) {
                var heading = headings[index];
                var sectionEnd = index + 1 < headings.Count
                    ? headings[index + 1].Index
                    : source.Length;
                var section = source[heading.Index..sectionEnd];
                var title = heading.Title;
                var scenarioJson = ReadRequiredSection(section, "scenario", title);
                var expected = ReadOptionalSection(section, "expected");
                var inputs = MergeInputs(
                    sharedInputs,
                    ReadInputs(section, title, isShared: false),
                    title);
                using var document = JsonDocument.Parse(scenarioJson);
                var duplicateProperty = document.RootElement
                    .EnumerateObject()
                    .GroupBy(property => property.Name, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(group => group.Count() > 1);
                if (duplicateProperty is not null) {
                    throw new InvalidDataException(
                        $"Scenario `{title}` contains duplicate scenario property `{duplicateProperty.Key}`.");
                }
                var testCase = new MarkdownScenarioCase {
                    Title = title,
                    TestName = CreateTestName(title),
                    FilePath = absolutePath,
                    ScenarioJson = scenarioJson,
                    Scenario = document.RootElement.Clone(),
                    Expected = expected,
                    Requirements = ReadRequirements(document.RootElement),
                    Inputs = inputs
                };
                testCase.ConsumeInfrastructureProperties(document.RootElement
                    .EnumerateObject()
                    .Where(property => property.Name is "skip" or "requires" or "fixtureSeed")
                    .Select(property => property.Name));
                cases.Add(testCase);
            }
            if (cases.Count == 0) {
                throw new InvalidDataException($"Scenario document `{absolutePath}` contains no cases.");
            }
            var duplicate = cases
                .GroupBy(item => item.TestName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null) {
                throw new InvalidDataException(
                    $"Scenario document `{absolutePath}` contains duplicate test name `{duplicate.Key}`.");
            }
            foreach (var testCase in cases) testCase.DocumentCases = cases;
            var orderedCases = cases
                .OrderBy(testCase => testCase.TestName, StringComparer.Ordinal)
                .ToList();
            for (int index = 0; index < cases.Count; index++) {
                if (ReferenceEquals(cases[index], orderedCases[index])) continue;
                if (TestUtils.AllowScenarioUpdates) {
                    UpdateCaseOrder(absolutePath);
                    return Load(absolutePath);
                }
                throw new InvalidDataException(
                    $"Scenario document `{absolutePath}` must order cases by test name. "
                    + $"Expected `{orderedCases[index].TestName}` before `{cases[index].TestName}`.");
            }
            return cases;
        }

        /// <summary>
        /// Merges document-shared and case-local inputs without ambiguous names.
        /// </summary>
        private static IReadOnlyList<MarkdownScenarioInput> MergeInputs(
            IReadOnlyList<MarkdownScenarioInput> shared,
            IReadOnlyList<MarkdownScenarioInput> local,
            string title)
        {
            var inputs = shared.Concat(local).ToList();
            var duplicate = inputs
                .GroupBy(input => input.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null) {
                throw new InvalidDataException(
                    $"Scenario `{title}` contains shared and local `## {duplicate.Key}` inputs.");
            }
            return inputs;
        }

        /// <summary>
        /// Verifies collocated expected output for one authored scenario.
        /// </summary>
        /// <param name="testCase">Authored scenario case.</param>
        /// <param name="actual">Actual scenario output.</param>
        internal static void AssertExpected(
            MarkdownScenarioCase testCase,
            string actual)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            actual = StringUtils.NormalizeLineEndings(actual ?? string.Empty).TrimEnd();
            if (TestUtils.AllowScenarioUpdates) {
                UpdateExpected(testCase, actual);
            }
            if (testCase.Expected is null) {
                var message = TestUtils.AllowScenarioUpdates
                    ? $"Expected output was created for scenario `{testCase.Title}`; review it and re-run the test."
                    : $"Expected output is missing for scenario `{testCase.Title}`; run with `compose test --update` to create it.";
                throw new AssertionException(message);
            }
            AssertEqualText(
                StringUtils.NormalizeLineEndings(testCase.Expected).TrimEnd(),
                actual);
        }

        /// <summary>
        /// Removes unconsumed authored properties and inputs after completed update-mode cases run.
        /// </summary>
        /// <param name="executedCases">
        /// Cases selected by the current full or filtered test run. Unexecuted case-local
        /// content is preserved, while shared inputs are retained or promoted to cases that
        /// may still consume them.
        /// </param>
        internal static void PruneUnusedContent(
            IEnumerable<MarkdownScenarioCase> executedCases)
        {
            ArgumentNullException.ThrowIfNull(executedCases, nameof(executedCases));
            foreach (var group in executedCases
                .Where(testCase => testCase is not null)
                .Distinct()
                .GroupBy(testCase => testCase.FilePath, PathUtils.PathComparison)) {
                var documentCases = group.First().DocumentCases;
                if (documentCases.Count == 0
                    || !documentCases.Any(testCase => testCase.ExecutionCompleted)) continue;
                PruneDocument(group.Key, documentCases);
            }
        }

        /// <summary>
        /// Prunes completed cases in one scenario document with a coordinated atomic write.
        /// </summary>
        private static void PruneDocument(
            string filePath,
            IReadOnlyList<MarkdownScenarioCase> cases)
        {
            UpdateDocument(filePath, source => {
                var headings = FindScenarioHeadings(source);
                var sections = headings
                    .Select((heading, index) => (
                        Heading: heading,
                        Text: source[heading.Index..(
                            index + 1 < headings.Count
                                ? headings[index + 1].Index
                                : source.Length)]))
                    .ToList();
                var sharedIndex = sections.FindIndex(section => string.Equals(
                    section.Heading.Title,
                    "Shared files",
                    StringComparison.Ordinal));
                var promotions = cases.ToDictionary(
                    testCase => testCase.Title,
                    _ => new List<MarkdownScenarioInput>(),
                    StringComparer.Ordinal);
                if (sharedIndex >= 0) {
                    var sharedInputs = cases[0].Inputs
                        .Where(input => input.IsShared)
                        .ToList();
                    foreach (var input in sharedInputs) {
                        var consumers = cases
                            .Where(testCase =>
                                !testCase.ExecutionCompleted
                                || testCase.IsInputConsumed(input.Name))
                            .ToList();
                        if (consumers.Count == cases.Count) continue;
                        sections[sharedIndex] = (
                            sections[sharedIndex].Heading,
                            RemoveFencedSection(sections[sharedIndex].Text, input.Name));
                        foreach (var consumer in consumers) {
                            promotions[consumer.Title].Add(input);
                        }
                    }
                    if (string.IsNullOrWhiteSpace(
                        RemoveTopLevelHeading(sections[sharedIndex].Text))) {
                        sections.RemoveAt(sharedIndex);
                    }
                }
                for (var index = 0; index < sections.Count; index++) {
                    if (!cases.Any(testCase => string.Equals(
                        testCase.Title,
                        sections[index].Heading.Title,
                        StringComparison.Ordinal))) {
                        continue;
                    }
                    var testCase = cases.Single(candidate => string.Equals(
                        candidate.Title,
                        sections[index].Heading.Title,
                        StringComparison.Ordinal));
                    if (!testCase.ExecutionCompleted) {
                        var unchanged = InsertPromotedInputs(
                            sections[index].Text,
                            promotions[testCase.Title]);
                        sections[index] = (sections[index].Heading, unchanged);
                        continue;
                    }
                    var section = PruneScenarioProperties(
                        sections[index].Text,
                        testCase.GetUnusedPropertyNames());
                    foreach (var input in testCase.Inputs.Where(input =>
                        !input.IsShared && !testCase.IsInputConsumed(input.Name))) {
                        section = RemoveFencedSection(section, input.Name);
                    }
                    section = InsertPromotedInputs(section, promotions[testCase.Title]);
                    sections[index] = (sections[index].Heading, section);
                }
                var updated = source[..headings[0].Index]
                    + string.Concat(sections.Select(section => section.Text));
                return StringUtils.NormalizeLineEndings(updated, Environment.NewLine);
            });
        }

        /// <summary>
        /// Removes unconsumed top-level properties from one scenario JSON fence.
        /// </summary>
        private static string PruneScenarioProperties(
            string section,
            IReadOnlySet<string> unusedNames)
        {
            if (unusedNames.Count == 0) return section;
            var scenario = FindFencedSection(section, "scenario")
                ?? throw new InvalidDataException(
                    "Scenario content disappeared while pruning authored metadata.");
            var root = JsonNode.Parse(scenario.Groups["body"].Value) as JsonObject
                ?? throw new InvalidDataException(
                    "Scenario metadata must be a JSON object while pruning authored metadata.");
            foreach (var name in unusedNames) root.Remove(name);
            var body = root.ToJsonString(new JsonSerializerOptions {
                WriteIndented = true
            });
            var bodyGroup = scenario.Groups["body"];
            return string.Concat(
                section.AsSpan(0, bodyGroup.Index),
                body,
                section.AsSpan(bodyGroup.Index + bodyGroup.Length));
        }

        /// <summary>
        /// Removes one exact named fenced section and its following line break.
        /// </summary>
        private static string RemoveFencedSection(string section, string heading)
        {
            var match = FindFencedSection(section, heading)
                ?? throw new InvalidDataException(
                    $"Authored `## {heading}` content disappeared while pruning.");
            var length = match.Length;
            if (match.Index + length < section.Length
                && section[match.Index + length] == '\r') {
                length++;
            }
            if (match.Index + length < section.Length
                && section[match.Index + length] == '\n') {
                length++;
            }
            return section.Remove(match.Index, length);
        }

        /// <summary>
        /// Removes the first top-level heading from one section for emptiness checks.
        /// </summary>
        private static string RemoveTopLevelHeading(string section)
        {
            var lineEnd = section.IndexOf('\n');
            return lineEnd < 0 ? string.Empty : section[(lineEnd + 1)..];
        }

        /// <summary>
        /// Collocates promoted shared inputs immediately before expected output.
        /// </summary>
        private static string InsertPromotedInputs(
            string section,
            IReadOnlyList<MarkdownScenarioInput> inputs)
        {
            if (inputs.Count == 0) return section;
            var expected = FindFencedSection(section, "expected");
            var insertionIndex = expected?.Index ?? section.Length;
            var authored = string.Concat(inputs.Select(input =>
                $"## {input.Name}\n"
                + TestUtils.CreateFencedBlock(
                    input.Text.TrimEnd(),
                    minimumFenceLength: 3,
                    language: input.Language)
                + "\n"));
            return section.Insert(insertionIndex, authored);
        }

        /// <summary>
        /// Reports the first differing line when scenario output does not match.
        /// </summary>
        private static void AssertEqualText(string expected, string actual)
        {
            if (string.Equals(expected, actual, StringComparison.Ordinal)) return;
            var expectedLines = StringUtils.SplitLines(expected);
            var actualLines = StringUtils.SplitLines(actual);
            int maxLines = Math.Max(expectedLines.Length, actualLines.Length);
            for (int index = 0; index < maxLines; index++) {
                var expectedLine = index < expectedLines.Length
                    ? expectedLines[index]
                    : "<missing>";
                var actualLine = index < actualLines.Length
                    ? actualLines[index]
                    : "<missing>";
                if (string.Equals(expectedLine, actualLine, StringComparison.Ordinal)) {
                    continue;
                }
                int line = index + 1;
                throw new AssertionException(
                    $"Strings start to differ at line {line}:\n" +
                    "---\n" +
                    $"Expected({line}): {expectedLine}\n" +
                    $"Actual({line}):   {actualLine}\n" +
                    "---\n" +
                    $"Expected:\n{expected}\n" +
                    $"Actual:\n{actual}");
            }
            throw new AssertionException($"Expected:\n{expected}\nActual:\n{actual}");
        }

        /// <summary>
        /// Reads one required fenced section.
        /// </summary>
        private static string ReadRequiredSection(
            string section,
            string heading,
            string title) =>
            ReadOptionalSection(section, heading)
            ?? throw new InvalidDataException(
                $"Scenario `{title}` is missing required `## {heading}` content.");

        /// <summary>
        /// Reads one optional fenced section.
        /// </summary>
        private static string ReadOptionalSection(
            string section,
            string heading)
        {
            var match = FindFencedSection(section, heading);
            return match is not null
                ? StringUtils.NormalizeLineEndings(match.Groups["body"].Value).TrimEnd()
                : null;
        }

        /// <summary>
        /// Finds one fenced section by its second-level heading.
        /// </summary>
        private static Match FindFencedSection(string section, string heading) =>
            FencedSectionRegex()
                .Matches(section)
                .Cast<Match>()
                .FirstOrDefault(match => string.Equals(
                    match.Groups["heading"].Value,
                    heading,
                    StringComparison.Ordinal));

        /// <summary>
        /// Reads named fenced inputs and rejects ambiguous headings.
        /// </summary>
        private static IReadOnlyList<MarkdownScenarioInput> ReadInputs(
            string section,
            string title,
            bool isShared)
        {
            var matches = FencedSectionRegex()
                .Matches(section)
                .Cast<Match>()
                .ToList();
            var headings = FindHeadings(section, "## ");
            if (matches.Count != headings.Count) {
                throw new InvalidDataException(
                    $"Scenario `{title}` contains an unterminated or unfenced second-level section.");
            }
            var duplicate = matches
                .GroupBy(
                    match => match.Groups["heading"].Value,
                    StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null) {
                throw new InvalidDataException(
                    $"Scenario `{title}` contains duplicate `## {duplicate.Key}` sections.");
            }
            return [
                .. matches
                    .Where(match =>
                        !string.Equals(
                            match.Groups["heading"].Value,
                            "scenario",
                            StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(
                            match.Groups["heading"].Value,
                            "expected",
                            StringComparison.OrdinalIgnoreCase))
                    .Select(match => new MarkdownScenarioInput(
                        match.Groups["heading"].Value,
                        match.Groups["language"].Value.Trim(),
                        StringUtils.NormalizeLineEndings(
                            match.Groups["body"].Value),
                        isShared))
            ];
        }

        /// <summary>
        /// Finds top-level headings outside fenced blocks.
        /// </summary>
        private static List<ScenarioHeading> FindScenarioHeadings(string source)
            => FindHeadings(source, "# ");

        /// <summary>
        /// Finds headings with one exact prefix outside fenced blocks.
        /// </summary>
        private static List<ScenarioHeading> FindHeadings(
            string source,
            string prefix)
        {
            var headings = new List<ScenarioHeading>();
            string activeFence = null;
            int position = 0;
            while (position < source.Length) {
                var lineEnd = source.IndexOf('\n', position);
                if (lineEnd < 0) lineEnd = source.Length;
                var line = source[position..lineEnd].TrimEnd('\r');
                var fence = ReadFence(line);
                if (activeFence is null && fence is not null) {
                    activeFence = fence;
                }
                else if (activeFence is not null
                    && line.StartsWith(activeFence, StringComparison.Ordinal)
                    && string.IsNullOrWhiteSpace(line[activeFence.Length..])) {
                    activeFence = null;
                }
                else if (activeFence is null
                    && line.StartsWith(prefix, StringComparison.Ordinal)) {
                    headings.Add(new ScenarioHeading(
                        position,
                        line[prefix.Length..].Trim()));
                }
                position = lineEnd < source.Length ? lineEnd + 1 : source.Length;
            }
            if (activeFence is not null) {
                throw new InvalidDataException(
                    $"Markdown scenario document contains an unterminated `{activeFence}` fence.");
            }
            return headings;
        }

        /// <summary>
        /// Reads an opening backtick fence.
        /// </summary>
        private static string ReadFence(string line)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '`') return null;
            int length = 0;
            while (length < line.Length && line[length] == '`') length++;
            return length >= 3 ? line[..length] : null;
        }

        /// <summary>
        /// Converts an authored title into a stable native test name.
        /// </summary>
        private static string CreateTestName(string title)
        {
            var tokens = TestNameTokenRegex()
                .Matches(title ?? string.Empty)
                .Select(match => match.Value)
                .ToList();
            var value = string.Concat(tokens.Select(token =>
                $"{char.ToUpperInvariant(token[0])}{token[1..]}"));
            if (value.Length == 0) {
                throw new InvalidDataException($"Scenario title `{title}` has no test-name characters.");
            }
            return char.IsDigit(value[0]) ? $"Case{value}" : value;
        }

        /// <summary>
        /// Reads optional runner metadata from one scenario.
        /// </summary>
        private static ScenarioRequirements ReadRequirements(JsonElement root)
        {
            var metadata = new ScenarioRequirements();
            bool any = false;
            if (root.TryGetProperty("skip", out var skip)) {
                any = true;
                if (skip.TryGetProperty("reason", out var reason)) {
                    metadata.SkipReason = reason.GetString();
                }
                if (skip.TryGetProperty("always", out var always)
                    && always.ValueKind is JsonValueKind.True) {
                    metadata.Skip = metadata.SkipReason ?? "Skipped by scenario metadata.";
                }
                if (skip.TryGetProperty("platforms", out var platforms)) {
                    metadata.SkipOnPlatforms = [
                        .. platforms.EnumerateArray().Select(item => ParsePlatform(item.GetString()))
                    ];
                }
            }
            if (root.TryGetProperty("requires", out var requires)) {
                any = true;
                metadata.RequiredCommands = ReadStrings(requires, "commands");
                metadata.RequiredCommandChecks = ReadStrings(requires, "commandChecks");
                metadata.RequiredFiles = ReadStrings(requires, "files");
                metadata.RequiredDirectories = ReadStrings(requires, "directories");
                metadata.RequiredWorkingDirectory = ReadString(requires, "workingDirectory");
                metadata.RequiredSetupHint = ReadString(requires, "setupHint");
            }
            return any ? metadata : null;
        }

        /// <summary>
        /// Reads one optional string property.
        /// </summary>
        private static string ReadString(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var value)
                ? value.GetString()
                : null;

        /// <summary>
        /// Reads one optional string array.
        /// </summary>
        private static string[] ReadStrings(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var values)
                ? [.. values.EnumerateArray().Select(value => value.GetString())]
                : null;

        /// <summary>
        /// Parses one scenario platform name.
        /// </summary>
        private static TestPlatform ParsePlatform(string value) =>
            value?.Trim().ToLowerInvariant() switch {
                "windows" => TestPlatform.Windows,
                "linux" => TestPlatform.Linux,
                "macos" or "mac" or "osx" => TestPlatform.MacOS,
                "azure-devops" or "ado" => TestPlatform.AzureDevOps,
                _ => throw new InvalidDataException($"Unknown scenario platform `{value}`.")
            };

        /// <summary>
        /// Reorders top-level case sections by generated test name.
        /// </summary>
        private static void UpdateCaseOrder(string filePath)
        {
            UpdateDocument(filePath, source => {
                var headings = FindScenarioHeadings(source);
                if (headings.Count > 0
                    && string.Equals(
                        headings[0].Title,
                        "Shared files",
                        StringComparison.Ordinal)) {
                    headings.RemoveAt(0);
                }
                if (headings.Count == 0) {
                    throw new InvalidDataException(
                        $"Scenario document `{filePath}` contains no cases while ordering.");
                }
                var sections = headings
                    .Select((heading, index) => (
                        TestName: CreateTestName(heading.Title),
                        Text: source[heading.Index..(
                            index + 1 < headings.Count
                                ? headings[index + 1].Index
                                : source.Length)]))
                    .OrderBy(section => section.TestName, StringComparer.Ordinal)
                    .Select(section => section.Text);
                return source[..headings[0].Index] + string.Concat(sections);
            });
        }

        /// <summary>
        /// Replaces or inserts one expected section.
        /// </summary>
        private static void UpdateExpected(
            MarkdownScenarioCase testCase,
            string actual)
        {
            UpdateDocument(testCase.FilePath, source => {
                var headings = FindScenarioHeadings(source);
                var heading = headings
                    .SingleOrDefault(item =>
                        string.Equals(
                            item.Title,
                            testCase.Title,
                            StringComparison.Ordinal))
                    ?? throw new InvalidDataException(
                        $"Scenario `{testCase.Title}` was not found while updating expected output.");
                var nextHeading = headings
                    .FirstOrDefault(item => item.Index > heading.Index);
                var sectionEnd = nextHeading?.Index ?? source.Length;
                var section = source[heading.Index..sectionEnd];
                var expectedBlock = $"## expected\n{CreateFence(actual)}";
                var expected = FindFencedSection(section, "expected");
                if (expected is not null) {
                    section = string.Concat(
                        section.AsSpan(0, expected.Index),
                        expectedBlock,
                        section.AsSpan(expected.Index + expected.Length));
                }
                else {
                    section = section.TrimEnd() + "\n" + expectedBlock + "\n";
                }
                source = source[..heading.Index] + section + source[sectionEnd..];
                return StringUtils.NormalizeLineEndings(source, Environment.NewLine);
            });
        }

        /// <summary>
        /// Re-reads and atomically updates one scenario document under a cross-process lock.
        /// </summary>
        /// <param name="filePath">Scenario document path.</param>
        /// <param name="update">Transformation applied to content read while holding the lock.</param>
        private static void UpdateDocument(
            string filePath,
            Func<string, string> update)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            var normalizedPath = PathUtils.Normalize(Path.GetFullPath(filePath));
            var lockKey = OperatingSystem.IsWindows()
                ? normalizedPath.ToUpperInvariant()
                : normalizedPath;
            var mutexName =
                $"Compose.Tests.ScenarioDocument.{HashUtils.GetSha256Hex(lockKey)}";
            using var mutex = new Mutex(initiallyOwned: false, mutexName);
            bool lockAcquired = false;
            try {
                try {
                    lockAcquired = mutex.WaitOne(updateLockTimeout);
                }
                catch (AbandonedMutexException) {
                    lockAcquired = true;
                }
                if (!lockAcquired) {
                    throw new TimeoutException(
                        $"Timed out waiting to update scenario document `{normalizedPath}`.");
                }
                var source = FileUtils.ReadFile(normalizedPath);
                var updated = update(source);
                FileUtils.WriteFileAtomic(normalizedPath, updated);
            }
            finally {
                if (lockAcquired) mutex.ReleaseMutex();
            }
        }

        /// <summary>
        /// Creates a fenced block that safely contains the supplied text.
        /// </summary>
        private static string CreateFence(string text)
            => TestUtils.CreateFencedBlock(text, minimumFenceLength: 3, language: "text");

        /// <summary>
        /// One top-level scenario heading.
        /// </summary>
        /// <param name="Index">The zero-based heading index.</param>
        /// <param name="Title">The authored scenario title.</param>
        private sealed record ScenarioHeading(int Index, string Title);
    }
}
