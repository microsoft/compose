////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      test_scenarios.cs
//
//  Abstract:
//      Shared test scenario discovery and dispatch.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Compose.Tests
{
    /// <summary>
    /// Discovers and runs every registered test scenario.
    /// </summary>
    public sealed partial class TestScenarios : ComposeTest
    {
        /// <summary>
        /// Registered scenario domain executors.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, ScenarioDomain> domains =
            new Dictionary<string, ScenarioDomain>(StringComparer.OrdinalIgnoreCase) {
                ["change-analysis"] = Async(
                    "ChangeAnalysisScenarios",
                    static (host, testCase) =>
                        host.ExecuteChangeAnalysisScenarioAsync(testCase)),
                ["code-analysis-utilities"] = Sync(
                    "CodeAnalysisUtilityScenarios",
                    static (host, testCase) =>
                        host.ExecuteCodeAnalysisUtilityScenario(testCase)),
                ["code-analysis"] = Sync(
                    "CodeAnalysisScenarios",
                    static (_, testCase) =>
                        ExecuteCodeAnalysisScenario(testCase)),
                ["code-classification"] = Sync(
                    "CodeClassificationScenarios",
                    static (_, testCase) =>
                        ExecuteCodeClassificationScenario(testCase)),
                ["code-findings"] = Sync(
                    "CodeFindingsScenarios",
                    static (host, testCase) =>
                        host.ExecuteCodeFindingsScenario(testCase)),
                ["cli"] = Async(
                    "CliScenarios",
                    static (host, testCase) =>
                        host.ExecuteCliScenarioAsync(testCase)),
                ["copilot"] = Async(
                    "CopilotScenarios",
                    static (host, testCase) =>
                        host.ExecuteCopilotScenarioAsync(testCase)),
                ["dashboard"] = Async(
                    "DashboardScenarios",
                    static (host, testCase) =>
                        host.ExecuteDashboardScenarioAsync(testCase),
                    GetDashboardRequirements,
                    GetDashboardPreparation),
                ["execution-policy"] = Async(
                    "ExecutionPolicyScenarios",
                    static (host, testCase) =>
                        host.ExecutePolicyDefinitionAsync(
                            testCase.Deserialize<PolicyScenarioDefinition>())),
                ["settings"] = Sync(
                    "SettingsScenarios",
                    static (host, testCase) =>
                        host.ExecuteSettingsScenario(testCase)),
                ["targets"] = Sync(
                    "TargetScenarios",
                    static (host, testCase) =>
                        host.ExecuteTargetDefinition(
                            testCase,
                            testCase.Deserialize<TargetScenarioDefinition>())),
                ["transform-classification"] = Sync(
                    "TransformClassificationScenarios",
                    static (host, testCase) =>
                        host.ExecuteClassificationScenario(testCase)),
                ["transform-database"] = Async(
                    "TransformDatabaseScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformDatabaseScenarioAsync(testCase)),
                ["transform-execution"] = Async(
                    "TransformExecutionScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformExecutionScenarioAsync(testCase)),
                ["transform-evidence"] = Async(
                    "TransformEvidenceScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformEvidenceScenarioAsync(testCase)),
                ["transform-explain"] = Async(
                    "TransformExplainScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformExplainScenarioAsync(testCase)),
                ["transform-hooks"] = Async(
                    "TransformHookScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformHookScenarioAsync(testCase)),
                ["transform-issues"] = Sync(
                    "TransformIssueScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformIssueScenario(testCase)),
                ["transform-inspect"] = Async(
                    "TransformInspectScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformInspectScenarioAsync(testCase)),
                ["transform-patterns"] = Async(
                    "TransformPatternScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformPatternScenarioAsync(testCase)),
                ["transform-queue"] = Async(
                    "TransformQueueScenarios",
                    static (host, testCase) =>
                        host.ExecuteQueueScenarioAsync(testCase)),
                ["transform-review"] = Async(
                    "TransformReviewScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformReviewScenarioAsync(testCase)),
                ["transform-service"] = Async(
                    "TransformServiceScenarios",
                    static (host, testCase) =>
                        host.ExecuteTransformServiceScenarioAsync(testCase)),
                ["transform-status"] = Sync(
                    "TransformStatusScenarios",
                    static (host, testCase) =>
                        host.ExecuteStatusScenario(testCase)),
                ["utilities"] = Async(
                    "UtilityScenarios",
                    static (host, testCase) =>
                        host.ExecuteUtilityScenarioAsync(testCase))
            };

        /// <summary>
        /// Executes one registered authored scenario.
        /// </summary>
        /// <param name="scenario">Registered scenario case.</param>
        internal async Task ExecuteScenarioAsync(TestScenarioCase scenario)
        {
            ArgumentNullException.ThrowIfNull(scenario, nameof(scenario));
            if (!domains.TryGetValue(scenario.Suite, out var domain)) {
                throw new InvalidOperationException(
                    $"Unsupported authored scenario suite `{scenario.Suite}`.");
            }
            var actual = await domain.Execute(this, scenario.TestCase);
            scenario.TestCase.ExecutionCompleted = true;
            if (!TestUtils.AllowScenarioUpdates) {
                scenario.TestCase.VerifyAuthoredContentConsumed();
            }
            ScenarioDocument.AssertExpected(scenario.TestCase, actual);
        }

        /// <summary>
        /// Gets optional shared preparation for one authored scenario.
        /// </summary>
        internal static ScenarioPreparation GetScenarioPreparation(TestScenarioCase scenario)
        {
            ArgumentNullException.ThrowIfNull(scenario, nameof(scenario));
            return domains.TryGetValue(scenario.Suite, out var domain)
                ? domain.GetPreparation?.Invoke(scenario.TestCase)
                : null;
        }

        /// <summary>
        /// Discovers every registered authored scenario without executing it.
        /// </summary>
        internal static IReadOnlyList<ScenarioInvocation> DiscoverScenarios()
        {
            var scenarios = new List<ScenarioInvocation>();
            var scenarioDirectory = TestUtils.GetTestDirectoryPath();
            var discoveredDomains = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory
                .GetFiles(scenarioDirectory, "*.md", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)) {
                var id = Path.GetFileNameWithoutExtension(path)
                    .Replace('_', '-');
                if (!domains.TryGetValue(id, out var domain)) {
                    scenarios.Add(new ScenarioInvocation(
                        $"{CreateDisplayName(id)}.Discovery",
                        null,
                        null,
                        null,
                        new InvalidDataException(
                            $"Scenario document `{path}` has no registered domain executor.")));
                    continue;
                }
                discoveredDomains.Add(id);
                try {
                    scenarios.AddRange(
                        ScenarioDocument.Load(path).Select(testCase =>
                            new ScenarioInvocation(
                                $"{domain.DisplayName}.{testCase.TestName}",
                                new TestScenarioCase(id, testCase),
                                testCase.Requirements
                                    ?? domain.GetRequirements?.Invoke(testCase),
                                testCase.FixtureSeed)));
                }
                catch (Exception exception) {
                    scenarios.Add(new ScenarioInvocation(
                        $"{domain.DisplayName}.Discovery",
                        null,
                        null,
                        null,
                        exception));
                }
            }
            foreach (var missing in domains
                .Where(entry => !discoveredDomains.Contains(entry.Key))) {
                scenarios.Add(new ScenarioInvocation(
                    $"{missing.Value.DisplayName}.Discovery",
                    null,
                    null,
                    null,
                    new FileNotFoundException(
                        $"Scenario document for domain `{missing.Key}` was not found.")));
            }
            return scenarios;
        }

        /// <summary>
        /// Creates a fallback display name for an unsupported scenario domain.
        /// </summary>
        private static string CreateDisplayName(string id) =>
            string.Concat((id ?? string.Empty)
                .Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(token =>
                    $"{char.ToUpperInvariant(token[0])}{token[1..]}"))
            + "Scenarios";

        /// <summary>
        /// Creates one synchronous scenario domain.
        /// </summary>
        private static ScenarioDomain Sync(
            string DisplayName,
            Func<TestScenarios, MarkdownScenarioCase, string> execute,
            Func<MarkdownScenarioCase, ScenarioRequirements> getRequirements = null) =>
            new(
                DisplayName,
                (host, testCase) => ValueTask.FromResult(
                    execute(host, testCase)),
                getRequirements);

        /// <summary>
        /// Creates one asynchronous scenario domain.
        /// </summary>
        private static ScenarioDomain Async(
            string DisplayName,
            Func<TestScenarios, MarkdownScenarioCase, Task<string>> execute,
            Func<MarkdownScenarioCase, ScenarioRequirements> getRequirements = null,
            Func<MarkdownScenarioCase, ScenarioPreparation> getPreparation = null) =>
            new(
                DisplayName,
                (host, testCase) => new ValueTask<string>(
                    execute(host, testCase)),
                getRequirements,
                getPreparation);

        /// <summary>
        /// One registered scenario domain executor.
        /// </summary>
        /// <param name="DisplayName">The test-suite display name.</param>
        /// <param name="Execute">The scenario executor.</param>
        /// <param name="GetRequirements">The optional requirements provider.</param>
        /// <param name="GetPreparation">The optional shared preparation provider.</param>
        private sealed record ScenarioDomain(
            string DisplayName,
            Func<TestScenarios, MarkdownScenarioCase, ValueTask<string>> Execute,
            Func<MarkdownScenarioCase, ScenarioRequirements> GetRequirements,
            Func<MarkdownScenarioCase, ScenarioPreparation> GetPreparation = null);

        /// <summary>
        /// One process-local preparation shared by compatible authored scenarios.
        /// </summary>
        /// <param name="Key">Stable domain-local key used to execute preparation once.</param>
        /// <param name="Execute">Shared preparation action.</param>
        internal sealed record ScenarioPreparation(
            string Key,
            Func<Task> Execute);

        /// <summary>
        /// One directly executable authored scenario.
        /// </summary>
        /// <param name="TestName">Fully qualified scenario name.</param>
        /// <param name="Scenario">Registered scenario case.</param>
        /// <param name="Requirements">Optional prerequisites and skip metadata.</param>
        /// <param name="FixtureSeed">Optional immutable fixture seed name.</param>
        /// <param name="DiscoveryError">Suite-specific discovery failure.</param>
        internal sealed record ScenarioInvocation(
            string TestName,
            TestScenarioCase Scenario,
            ScenarioRequirements Requirements,
            string FixtureSeed,
            Exception DiscoveryError = null);

        /// <summary>
        /// One authored scenario paired with its registered suite.
        /// </summary>
        /// <param name="Suite">The registered scenario suite identifier.</param>
        /// <param name="TestCase">The authored Markdown scenario.</param>
        public sealed record TestScenarioCase(
            string Suite,
            MarkdownScenarioCase TestCase);
    }
}
