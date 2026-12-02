////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      program.cs
//
//  Abstract:
//      Main entry point for the Compose test runner.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Compose.Logging;
using Compose.Utils;
using static Compose.Logging.ConsoleRenderer;

namespace Compose.Tests
{
    /// <summary>
    /// Infrastructure for running tests in Compose.
    /// </summary>
    public class TestRunner
    {
        /// <summary>
        /// Duration above which a test is classified as slow.
        /// </summary>
        private static readonly TimeSpan SlowTestThreshold =
            TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// Duration above which a test is classified as very slow.
        /// </summary>
        private static readonly TimeSpan VerySlowTestThreshold =
            TimeSpan.FromSeconds(1);

        /// <summary>
        /// Parsed settings for the test run.
        /// </summary>
        internal sealed class RunSettings
        {
            /// <summary>
            /// Optional test-name filter.
            /// </summary>
            public string Filter { get; set; }

            /// <summary>
            /// Whether detailed runner timing is included in the summary.
            /// </summary>
            public bool Profile { get; set; }

            /// <summary>
            /// Whether scenario ordering and expected output may be updated.
            /// </summary>
            public bool UpdateScenarios { get; set; }

            /// <summary>
            /// Whether standard output is captured per test.
            /// </summary>
            public bool CaptureStdout { get; set; } = true;
        }

        /// <summary>
        /// Test result information.
        /// </summary>
        internal sealed class TestResult
        {
            /// <summary>
            /// Fully qualified test name.
            /// </summary>
            public string TestName { get; set; }

            /// <summary>
            /// Whether the test passed.
            /// </summary>
            public bool Passed { get; set; }

            /// <summary>
            /// Whether the test was skipped.
            /// </summary>
            public bool Skipped { get; set; }

            /// <summary>
            /// Failure or skip message.
            /// </summary>
            public string ErrorMessage { get; set; }

            /// <summary>
            /// Failure stack trace, when available.
            /// </summary>
            public string StackTrace { get; set; }

            /// <summary>
            /// Test execution duration.
            /// </summary>
            public TimeSpan Duration { get; set; }

            /// <summary>
            /// Time spent preparing the test invocation.
            /// </summary>
            public TimeSpan SetupDuration { get; set; }

            /// <summary>
            /// Time spent executing and awaiting the test method.
            /// </summary>
            public TimeSpan BodyDuration { get; set; }

            /// <summary>
            /// Time spent disposing test-owned resources.
            /// </summary>
            public TimeSpan TeardownDuration { get; set; }

            /// <summary>
            /// Runner-measured setup, body, and teardown duration.
            /// </summary>
            public TimeSpan MeasuredDuration =>
                SetupDuration + BodyDuration + TeardownDuration;

            /// <summary>
            /// Standard output captured during execution.
            /// </summary>
            public string CapturedOutput { get; set; }
        }

        /// <summary>
        /// Runs all tests and returns exit code (0 for success, 1 for failure).
        /// </summary>
        /// <param name="args">Command line arguments.</param>
        /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
        /// <returns>The exit code.</returns>
        public static async Task<int> RunTestsAsync(string[] args, CancellationToken cancellationToken = default)
        {
            var settings = ParseArguments(args);
            TestRunDiagnostics.Begin(settings.Profile);
            var runStopwatch = settings.Profile ? Stopwatch.StartNew() : null;
            string filter = settings.Filter;
            TestUtils.AllowScenarioUpdates = settings.UpdateScenarios;
            var results = new List<TestResult>();
            var profile = settings.Profile ? new TestRunProfile() : null;
            int termWidth = SafeTerminalWidth();
            if (!string.IsNullOrWhiteSpace(filter)) {
                Console.WriteLine(Style($"Filter: {filter}", Dim));
            }
            // Discover all authored scenarios.
            var discoveryStopwatch = settings.Profile ? Stopwatch.StartNew() : null;
            var allTests = new List<TestScenarios.ScenarioInvocation>();
            try {
                var scenarios = TestScenarios.DiscoverScenarios();
                if (scenarios.Count == 0) {
                    throw new InvalidOperationException(
                        "Authored scenario discovery returned no cases.");
                }
                var duplicateName = scenarios
                    .GroupBy(scenario => scenario.TestName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(group => group.Count() > 1)
                    ?.Key;
                if (duplicateName is not null) {
                    throw new InvalidOperationException(
                        $"Authored scenario discovery returned duplicate case `{duplicateName}`.");
                }
                foreach (var scenario in scenarios) {
                    if (!MatchesFilter(scenario.TestName, filter)) continue;
                    allTests.Add(scenario);
                }
            }
            catch (Exception ex) {
                allTests.Add(new TestScenarios.ScenarioInvocation(
                    "Discovery",
                    null,
                    null,
                    null,
                    ex));
            }
            allTests = [
                .. allTests
                    .OrderBy(test => test.TestName, StringComparer.Ordinal)
            ];
            discoveryStopwatch?.Stop();
            if (profile is not null) {
                profile.DiscoveryDuration = discoveryStopwatch?.Elapsed ?? TimeSpan.Zero;
            }
            if (allTests.Count == 0) {
                Console.WriteLine();
                Console.WriteLine(Style(
                    string.IsNullOrWhiteSpace(filter)
                        ? "No tests were discovered."
                        : $"No tests matched filter `{filter}`.",
                    Red));
                return 1;
            }
            var fixtureSeedErrors =
                new Dictionary<string, Exception>(
                    StringComparer.OrdinalIgnoreCase);
            var fixturePreparationStopwatch =
                settings.Profile ? Stopwatch.StartNew() : null;
            foreach (var fixtureSeed in allTests
                .Select(test => test.FixtureSeed)
                .Where(fixtureSeed => !string.IsNullOrWhiteSpace(fixtureSeed))
                .Distinct(StringComparer.OrdinalIgnoreCase)) {
                try {
                    TestScenarios.PrepareFixtureSeed(fixtureSeed);
                }
                catch (Exception exception) {
                    fixtureSeedErrors[fixtureSeed] = exception;
                }
            }
            fixturePreparationStopwatch?.Stop();
            if (profile is not null) {
                profile.FixturePreparationDuration =
                    fixturePreparationStopwatch?.Elapsed ?? TimeSpan.Zero;
            }
            Console.WriteLine();
            Console.WriteLine(MakeRule($"Discovered {allTests.Count} tests", Cyan, termWidth));
            Console.WriteLine();
            // Run tests with progress display.
            int completed = 0;
            var requirementResults =
                new Dictionary<
                    ScenarioRequirements,
                    (bool ShouldSkip, string SkipReason)>();
            var completedPreparations =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var preparationErrors =
                new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
            foreach (var test in allTests) {
                if (cancellationToken.IsCancellationRequested) {
                    Console.Write($"\r{ClearLine}");
                    Console.WriteLine(Style("Test run cancelled.", Yellow));
                    break;
                }
                // Show progress before running the test.
                int percent = allTests.Count > 0 ? (int)(completed * 100.0 / allTests.Count) : 0;
                Console.Write($"\r{Style($"{percent,3}%", Green)} {Style("Running test", Cyan)} {Style(test.TestName, Yellow)}{ClearLine}");
                var requirementResult = (ShouldSkip: false, SkipReason: (string)null);
                if (test.Requirements is not null
                    && !requirementResults.TryGetValue(
                        test.Requirements,
                        out requirementResult)) {
                    requirementResult =
                        await ShouldSkipTestAsync(test.Requirements);
                    requirementResults[test.Requirements] = requirementResult;
                }
                var (shouldSkip, skipReason) = requirementResult;
                Exception fixtureSeedError = null;
                if (test.FixtureSeed is not null) {
                    fixtureSeedErrors.TryGetValue(
                        test.FixtureSeed,
                        out fixtureSeedError);
                }
                var preparation = !shouldSkip
                    && test.DiscoveryError is null
                    && fixtureSeedError is null
                    && test.Scenario is not null
                        ? TestScenarios.GetScenarioPreparation(test.Scenario)
                        : null;
                var preparationKey = preparation is null
                    ? null
                    : $"{test.Scenario.Suite}:{preparation.Key}";
                if (preparation is not null
                    && completedPreparations.Add(preparationKey)) {
                    var preparationStopwatch =
                        settings.Profile ? Stopwatch.StartNew() : null;
                    try {
                        await preparation.Execute();
                    }
                    catch (Exception exception) {
                        preparationErrors[preparationKey] = exception;
                    }
                    finally {
                        preparationStopwatch?.Stop();
                        if (profile is not null) {
                            profile.FixturePreparationDuration +=
                                preparationStopwatch?.Elapsed ?? TimeSpan.Zero;
                        }
                    }
                }
                TestResult result;
                if (shouldSkip) {
                    result = new TestResult {
                        TestName = test.TestName,
                        Skipped = true,
                        ErrorMessage = skipReason,
                        Passed = false
                    };
                }
                else if (test.DiscoveryError is not null) {
                    result = new TestResult {
                        TestName = test.TestName,
                        Passed = false,
                        ErrorMessage = test.DiscoveryError.Message,
                        StackTrace = test.DiscoveryError.StackTrace,
                        Duration = TimeSpan.Zero
                    };
                }
                else if (fixtureSeedError is not null) {
                    result = new TestResult {
                        TestName = test.TestName,
                        Passed = false,
                        ErrorMessage = fixtureSeedError.Message,
                        StackTrace = fixtureSeedError.StackTrace,
                        Duration = TimeSpan.Zero
                    };
                }
                else if (preparation is not null
                    && preparationErrors.TryGetValue(
                        preparationKey,
                        out var preparationError)) {
                    result = new TestResult {
                        TestName = test.TestName,
                        Passed = false,
                        ErrorMessage = preparationError.Message,
                        StackTrace = preparationError.StackTrace,
                        Duration = TimeSpan.Zero
                    };
                }
                else {
                    result = await RunTestAsync(
                        test.Scenario,
                        test.FixtureSeed,
                        test.TestName,
                        settings.CaptureStdout,
                        settings.Profile,
                        cancellationToken);
                }
                results.Add(result);
                completed++;
                // Clear progress line, then print result on its own line.
                Console.Write($"\r{ClearLine}");
                PrintTestResult(result);
            }
            if (settings.UpdateScenarios) {
                ScenarioDocument.PruneUnusedContent(allTests
                    .Select(test => test.Scenario?.TestCase));
            }
            Console.WriteLine();
            TestRunDiagnostics.Complete(profile);
            runStopwatch?.Stop();
            if (profile is not null) {
                profile.WallDuration = runStopwatch?.Elapsed ?? TimeSpan.Zero;
            }
            PrintSummary(results, profile);
            return results.All(r => r.Passed || r.Skipped) ? 0 : 1;
        }

        /// <summary>
        /// Applies the ordinary test-name filter consistently to every discovered case.
        /// </summary>
        private static bool MatchesFilter(string testName, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            return testName.Contains(
                filter,
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parses test runner arguments.
        /// </summary>
        /// <param name="args">Command line arguments.</param>
        /// <returns>The parsed settings.</returns>
        internal static RunSettings ParseArguments(string[] args)
        {
            var settings = new RunSettings();
            for (int i = 0; i < args.Length; i++) {
                if ((args[i] == "--filter" || args[i] == "-f") && i + 1 < args.Length) {
                    settings.Filter = args[i + 1];
                    i++; // Skip the next argument as it's the value
                }
                else if (args[i] == "--profile") {
                    settings.Profile = true;
                }
                else if (args[i] == "--update" || args[i] == "-u") {
                    settings.UpdateScenarios = true;
                }
                else if (args[i] == "--no-stdout-capture" || args[i] == "-no-stdout-capture") {
                    settings.CaptureStdout = false;
                }
            }
            return settings;
        }

        /// <summary>
        /// Runs one authored scenario.
        /// </summary>
        /// <param name="scenario">Registered authored scenario.</param>
        /// <param name="testName">Fully qualified test name.</param>
        /// <param name="captureStdout">Whether standard output is captured.</param>
        /// <param name="profile">Whether setup, body, and teardown timing is captured.</param>
        /// <param name="cancellationToken">Token that cancels test execution.</param>
        /// <returns>The completed test result.</returns>
        internal static async Task<TestResult> RunTestAsync(
            TestScenarios.TestScenarioCase scenario,
            string fixtureSeed,
            string testName,
            bool captureStdout,
            bool profile, CancellationToken cancellationToken)
        {
            var result = new TestResult { TestName = testName };
            var stopwatch = Stopwatch.StartNew();
            var setupStopwatch = profile ? Stopwatch.StartNew() : null;
            var bodyStopwatch = profile ? new Stopwatch() : null;
            var teardownStopwatch = profile ? new Stopwatch() : null;
            // Capture console output for this test.
            var originalOut = Console.Out;
            StringWriter captureWriter = null;
            TestScenarios testInstance = null;
            TestRunDiagnostics.RecordScenario();
            try {
                captureWriter = captureStdout ? new StringWriter() : null;
                if (captureStdout) {
                    Console.SetOut(captureWriter);
                }
                // Create one isolated scenario host.
                testInstance = new TestScenarios();
                testInstance.PrepareScenarioFixture(fixtureSeed);
                setupStopwatch?.Stop();
                // Execute and verify the authored scenario.
                bodyStopwatch?.Start();
                await testInstance
                    .ExecuteScenarioAsync(scenario)
                    .WaitAsync(cancellationToken);
                testInstance.VerifyScenarioFixtureConsumed(fixtureSeed);
                bodyStopwatch?.Stop();
                result.Passed = true;
            }
            catch (Exception ex) {
                result.Passed = false;
                result.ErrorMessage = ex.Message;
                result.StackTrace = ex.StackTrace;
            }
            finally {
                setupStopwatch?.Stop();
                bodyStopwatch?.Stop();
                teardownStopwatch?.Start();
                try {
                    testInstance?.Dispose();
                }
                finally {
                    Console.SetOut(originalOut);
                    result.CapturedOutput = captureWriter?.ToString();
                    captureWriter?.Dispose();
                    teardownStopwatch?.Stop();
                    stopwatch.Stop();
                    result.Duration = stopwatch.Elapsed;
                    result.SetupDuration = setupStopwatch?.Elapsed ?? TimeSpan.Zero;
                    result.BodyDuration = bodyStopwatch?.Elapsed ?? TimeSpan.Zero;
                    result.TeardownDuration = teardownStopwatch?.Elapsed ?? TimeSpan.Zero;
                }
            }
            return result;
        }

        /// <summary>
        /// Prints the result of a single test.
        /// </summary>
        private static void PrintTestResult(TestResult result)
        {
            if (result.Skipped) {
                var reason = string.IsNullOrWhiteSpace(result.ErrorMessage) ? string.Empty : $": {result.ErrorMessage}";
                Console.WriteLine($"  {Style("⊘", Yellow)} {Style(result.TestName, Dim)} {Style($"(skipped{reason})", Dim, Grey)}");
            }
            else if (result.Passed) {
                Console.WriteLine($"  {Style("✓", Green)} {Style(result.TestName, Dim)} {Style($"({result.Duration.TotalMilliseconds:F0}ms)", Dim, Grey)}");
            }
            else {
                Console.WriteLine($"  {Style("✗", Red)} {Style(result.TestName, Yellow)} {Style($"({result.Duration.TotalMilliseconds:F0}ms)", Dim, Grey)}");
            }
        }

        /// <summary>
        /// Prints the test summary.
        /// </summary>
        private static void PrintSummary(
            List<TestResult> results,
            TestRunProfile profile)
        {
            var passed = results.Count(r => r.Passed);
            var failed = results.Count(r => !r.Passed && !r.Skipped);
            var skipped = results.Count(r => r.Skipped);
            var totalTime = TimeSpan.FromMilliseconds(results.Sum(r => r.Duration.TotalMilliseconds));
            int termWidth = SafeTerminalWidth();
            // Print detailed failure information, if there is any.
            var failedResults = results.Where(r => !r.Passed && !r.Skipped).ToList();
            if (failedResults.Count > 0) {
                // Section 1: Detailed stacks and errors.
                Console.WriteLine(MakeRule("Failed Test Stacks", Red, termWidth));
                Console.WriteLine();
                foreach (var result in failedResults) {
                    Console.WriteLine($"{Style($"✗ {result.TestName}", Red, Bold)} {Style($"({result.Duration.TotalMilliseconds:F0}ms)", Dim, Grey)}");
                    Console.WriteLine();
                    // Print error message.
                    Console.WriteLine($"  {Style("Error:", Red)} {result.ErrorMessage}");
                    Console.WriteLine();
                    // Print stack trace (first 5 lines).
                    if (!string.IsNullOrWhiteSpace(result.StackTrace)) {
                        Console.WriteLine(Style("  Stack trace:", Dim));
                        var stackLines = result.StackTrace.Split('\n').Take(5);
                        foreach (var line in stackLines) {
                            Console.WriteLine(Style($"    {line.Trim()}", Dim, Grey));
                        }
                        Console.WriteLine();
                    }
                    // Print captured output if available.
                    if (!string.IsNullOrWhiteSpace(result.CapturedOutput)) {
                        RenderPanel("Captured output", Grey, result.CapturedOutput.TrimEnd());
                        Console.WriteLine();
                    }
                }
                // Section 2: Quick list of failed test names.
                Console.WriteLine(MakeRule("Failed Tests", Red, termWidth));
                Console.WriteLine();
                foreach (var result in failedResults) {
                    Console.WriteLine($"  {Style("✗", Red)} {result.TestName}");
                }
                Console.WriteLine();
            }
            // Print summary.
            Console.WriteLine(MakeRule("Test Summary", Dim, termWidth));
            Console.WriteLine();
            int labelWidth = 14; // fixed column width for labels
            Console.WriteLine($"  {Style("Total Tests".PadRight(labelWidth), Bold)}{results.Count}");
            Console.WriteLine($"  {Style("Passed".PadRight(labelWidth), Green)}{Style($"{passed}", Green)}");
            Console.WriteLine($"  {Style("Failed".PadRight(labelWidth), Red)}{Style($"{failed}", Red)}");
            Console.WriteLine($"  {Style("Skipped".PadRight(labelWidth), Yellow)}{Style($"{skipped}", Yellow)}");
            Console.WriteLine($"  {"Total Time".PadRight(labelWidth)}{totalTime.TotalSeconds:F2}s");
            if (profile is not null) {
                PrintTimingProfile(results, profile, termWidth);
            }
            Console.WriteLine();
            if (failed > 0) {
                Console.WriteLine(Style("TESTS FAILED", Red, Bold));
            }
            else {
                Console.WriteLine(Style("ALL TESTS PASSED ✓", Green, Bold));
            }
        }

        /// <summary>
        /// Prints aggregate phase timing and detailed performance sections.
        /// </summary>
        private static void PrintTimingProfile(
            IReadOnlyList<TestResult> results,
            TestRunProfile profile,
            int termWidth)
        {
            var setupDuration = SumDuration(results, result => result.SetupDuration);
            var bodyDuration = SumDuration(results, result => result.BodyDuration);
            var teardownDuration = SumDuration(results, result => result.TeardownDuration);
            var measuredDuration = setupDuration + bodyDuration + teardownDuration;
            var runnerDuration = profile.WallDuration
                - profile.DiscoveryDuration
                - profile.FixturePreparationDuration
                - measuredDuration;
            if (runnerDuration < TimeSpan.Zero) {
                runnerDuration = TimeSpan.Zero;
            }
            Console.WriteLine();
            Console.WriteLine(MakeRule("Timing Profile", Dim, termWidth));
            Console.WriteLine();
            const int labelWidth = 24;
            const int durationWidth = 10;
            Console.WriteLine(
                $"  {Style("Phase".PadRight(labelWidth), Bold)}"
                + Style("Time".PadLeft(durationWidth), Bold));
            PrintProfileDuration("Discovery", profile.DiscoveryDuration, labelWidth, durationWidth);
            PrintProfileDuration(
                "Shared preparation",
                profile.FixturePreparationDuration,
                labelWidth,
                durationWidth);
            PrintProfileDuration("Execution", measuredDuration, labelWidth, durationWidth);
            PrintProfileDuration("  Setup", setupDuration, labelWidth, durationWidth);
            PrintProfileDuration("  Bodies", bodyDuration, labelWidth, durationWidth);
            PrintProfileDuration("  Teardown", teardownDuration, labelWidth, durationWidth);
            PrintProfileDuration("Runner overhead", runnerDuration, labelWidth, durationWidth);
            PrintProfileDuration("Wall time", profile.WallDuration, labelWidth, durationWidth);
            PrintIoProfile(profile, termWidth);
            PrintSlowestCategories(results, termWidth);
            PrintSlowestTests(results, termWidth);
        }

        /// <summary>
        /// Prints the slowest individual tests and their measured phases.
        /// </summary>
        private static void PrintSlowestTests(
            IReadOnlyList<TestResult> results,
            int termWidth)
        {
            var slowest = results
                .Where(result => !result.Skipped)
                .OrderByDescending(result => result.MeasuredDuration)
                .Take(10)
                .ToList();
            if (slowest.Count == 0) return;
            Console.WriteLine();
            Console.WriteLine(MakeRule("Slowest Tests", Dim, termWidth));
            Console.WriteLine();
            var verySlowCount = results.Count(result =>
                !result.Skipped
                && result.MeasuredDuration > VerySlowTestThreshold);
            var slowCount = results.Count(result =>
                !result.Skipped
                && result.MeasuredDuration > SlowTestThreshold
                && result.MeasuredDuration <= VerySlowTestThreshold);
            PrintDurationLegend(verySlowCount, slowCount);
            for (int i = 0; i < slowest.Count; i++) {
                var result = slowest[i];
                var durationColor = GetDurationColor(result.MeasuredDuration);
                var title = $"  {i + 1,2}. {result.TestName}";
                var details =
                    $"      Total {FormatProfileDuration(result.MeasuredDuration)}"
                    + $"  · Setup {FormatProfileDuration(result.SetupDuration)}"
                    + $"  · Body {FormatProfileDuration(result.BodyDuration)}"
                    + $"  · Teardown {FormatProfileDuration(result.TeardownDuration)}";
                if (durationColor is null) {
                    Console.WriteLine(
                        $"  {Style($"{i + 1,2}.", Dim)} {Style(result.TestName, Bold)}");
                    Console.WriteLine(
                        $"      {Style("Total", Dim)} {FormatProfileDuration(result.MeasuredDuration)}"
                        + $"  {Style("· Setup", Dim)} {FormatProfileDuration(result.SetupDuration)}"
                        + $"  {Style("· Body", Dim)} {FormatProfileDuration(result.BodyDuration)}"
                        + $"  {Style("· Teardown", Dim)} {FormatProfileDuration(result.TeardownDuration)}");
                }
                else {
                    Console.WriteLine(Style(title, durationColor, Bold));
                    Console.WriteLine(Style(details, durationColor));
                }
            }
        }

        /// <summary>
        /// Prints the slowest aggregate scenario categories.
        /// </summary>
        private static void PrintSlowestCategories(
            IReadOnlyList<TestResult> results,
            int termWidth)
        {
            var categories = results
                .Where(result => !result.Skipped)
                .GroupBy(
                    result => result.TestName.Split('.', 2)[0],
                    StringComparer.Ordinal)
                .Select(group => (
                    Name: group.Key,
                    Count: group.Count(),
                    SetupDuration: SumDuration(
                        group,
                        result => result.SetupDuration),
                    BodyDuration: SumDuration(
                        group,
                        result => result.BodyDuration),
                    TeardownDuration: SumDuration(
                        group,
                        result => result.TeardownDuration),
                    Duration: SumDuration(
                        group,
                        result => result.MeasuredDuration)))
                .OrderByDescending(category => category.Duration)
                .ThenBy(category => category.Name, StringComparer.Ordinal)
                .ToList();
            if (categories.Count == 0) return;
            Console.WriteLine();
            Console.WriteLine(MakeRule("Slowest Categories", Dim, termWidth));
            Console.WriteLine();
            var verySlowCount = categories.Count(category =>
                category.Duration > VerySlowTestThreshold);
            var slowCount = categories.Count(category =>
                category.Duration > SlowTestThreshold
                && category.Duration <= VerySlowTestThreshold);
            PrintDurationLegend(verySlowCount, slowCount);
            foreach (var (category, index) in categories
                .Take(10)
                .Select((category, index) => (category, index))) {
                var durationColor = GetDurationColor(category.Duration);
                var title = $"  {index + 1,2}. {category.Name}";
                var details =
                    $"      Tests {category.Count}"
                    + $"  · Total {FormatProfileDuration(category.Duration)}"
                    + $"  · Setup {FormatProfileDuration(category.SetupDuration)}"
                    + $"  · Body {FormatProfileDuration(category.BodyDuration)}"
                    + $"  · Teardown {FormatProfileDuration(category.TeardownDuration)}";
                if (durationColor is null) {
                    Console.WriteLine(
                        $"  {Style($"{index + 1,2}.", Dim)} {Style(category.Name, Bold)}");
                    Console.WriteLine(
                        $"      {Style("Tests", Dim)} {category.Count}"
                        + $"  {Style("· Total", Dim)} {FormatProfileDuration(category.Duration)}"
                        + $"  {Style("· Setup", Dim)} {FormatProfileDuration(category.SetupDuration)}"
                        + $"  {Style("· Body", Dim)} {FormatProfileDuration(category.BodyDuration)}"
                        + $"  {Style("· Teardown", Dim)} {FormatProfileDuration(category.TeardownDuration)}");
                }
                else {
                    Console.WriteLine(Style(title, durationColor, Bold));
                    Console.WriteLine(Style(details, durationColor));
                }
            }
        }

        /// <summary>
        /// Prints counts for the very-slow and slow duration bands.
        /// </summary>
        /// <param name="verySlowCount">Number of measurements above one second.</param>
        /// <param name="slowCount">Number of measurements between 100 milliseconds and one second.</param>
        private static void PrintDurationLegend(int verySlowCount, int slowCount)
        {
            Console.WriteLine(
                $"  {Style($"● {verySlowCount} very slow (>1s)", Red, Bold)}"
                + $"  {Style("·", Dim)}  "
                + Style($"● {slowCount} slow (100ms–1s)", Yellow, Bold));
            Console.WriteLine();
        }

        /// <summary>
        /// Prints test-only filesystem, database, and process diagnostics for one run.
        /// </summary>
        private static void PrintIoProfile(
            TestRunProfile profile,
            int termWidth)
        {
            if (profile is null) return;
            Console.WriteLine();
            Console.WriteLine(MakeRule("I/O Profile", Dim, termWidth));
            Console.WriteLine();
            const int labelWidth = 28;
            Console.WriteLine($"  {"Scenarios executed".PadRight(labelWidth)}{profile.ScenarioCount}");
            Console.WriteLine($"  {"Temporary directories".PadRight(labelWidth)}{profile.TempDirectoryCount}");
            Console.WriteLine($"  {"Directories cleaned".PadRight(labelWidth)}{profile.CleanedDirectoryCount}");
            Console.WriteLine($"  {"Files cleaned".PadRight(labelWidth)}{profile.CleanedFileCount}");
            Console.WriteLine($"  {"Data cleaned".PadRight(labelWidth)}{FormatBytes(profile.CleanedBytes)}");
            Console.WriteLine($"  {"Database files cleaned".PadRight(labelWidth)}{profile.DatabaseFileCount}");
            Console.WriteLine($"  {"Blank database copies".PadRight(labelWidth)}{profile.BlankDatabaseCopyCount}");
            Console.WriteLine($"  {"Blank database bytes".PadRight(labelWidth)}{FormatBytes(profile.BlankDatabaseCopiedBytes)}");
            Console.WriteLine($"  {"Fixture tree copies".PadRight(labelWidth)}{profile.FixtureCopyCount}");
            Console.WriteLine($"  {"Fixture files copied".PadRight(labelWidth)}{profile.FixtureCopiedFileCount}");
            Console.WriteLine($"  {"Fixture bytes copied".PadRight(labelWidth)}{FormatBytes(profile.FixtureCopiedBytes)}");
            Console.WriteLine($"  {"Fixture copy time".PadRight(labelWidth)}{FormatProfileDuration(profile.FixtureCopyDuration)}");
            Console.WriteLine($"  {"SQLite pool clears".PadRight(labelWidth)}{profile.PoolClearCount}");
            Console.WriteLine($"  {"SQLite pool clear time".PadRight(labelWidth)}{FormatProfileDuration(profile.PoolClearDuration)}");
            Console.WriteLine($"  {"Collection overhead".PadRight(labelWidth)}{FormatProfileDuration(profile.CollectionDuration)}");
            Console.WriteLine($"  {"Test-launched processes".PadRight(labelWidth)}{profile.ProcessCounts.Values.Sum()}");
            foreach (var process in profile.ProcessCounts) {
                var duration = profile.ProcessDurations.TryGetValue(
                    process.Key,
                    out var elapsed)
                        ? $" ({FormatProfileDuration(elapsed)})"
                        : string.Empty;
                Console.WriteLine(
                    $"    {$"{process.Key} processes".PadRight(labelWidth - 2)}" +
                    $"{process.Value}{duration}");
            }
        }

        /// <summary>
        /// Selects the display color for one test duration band.
        /// </summary>
        private static string GetDurationColor(TimeSpan duration)
        {
            if (duration > VerySlowTestThreshold) return Red;
            if (duration > SlowTestThreshold) return Yellow;
            return null;
        }

        /// <summary>
        /// Sums one timing phase across completed tests.
        /// </summary>
        private static TimeSpan SumDuration(
            IEnumerable<TestResult> results,
            Func<TestResult, TimeSpan> selector) =>
            TimeSpan.FromTicks(results.Sum(result => selector(result).Ticks));

        /// <summary>
        /// Prints one aligned profile duration.
        /// </summary>
        private static void PrintProfileDuration(
            string label,
            TimeSpan duration,
            int labelWidth,
            int durationWidth) =>
            Console.WriteLine(
                $"  {label.PadRight(labelWidth)}"
                + FormatProfileDuration(duration).PadLeft(durationWidth));

        /// <summary>
        /// Formats a profile duration with useful sub-second precision.
        /// </summary>
        private static string FormatProfileDuration(TimeSpan duration) =>
            duration.TotalSeconds >= 1
                ? $"{duration.TotalSeconds:F2}s"
                : $"{duration.TotalMilliseconds:F1}ms";

        /// <summary>
        /// Formats one byte count for compact profile output.
        /// </summary>
        private static string FormatBytes(long bytes)
        {
            string[] units = ["B", "KB", "MB", "GB"];
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? $"{bytes} {units[unit]}"
                : $"{value:F1} {units[unit]}";
        }

        /// <summary>
        /// Creates a full-width horizontal rule with a centered title.
        /// </summary>
        private static string MakeRule(string title, string color, int width)
        {
            int padding = 3; // "── " prefix
            int textLen = title.Length + 2; // " title "
            int remaining = Math.Max(0, width - padding - textLen);
            return Style($"── {title} {new string('─', remaining)}", color, Bold);
        }

        /// <summary>
        /// Determines if a test should be skipped based on its attributes.
        /// </summary>
        private static async Task<(bool ShouldSkip, string SkipReason)>
            ShouldSkipTestAsync(
            ScenarioRequirements testAttribute)
        {
            if (testAttribute == null) {
                return (false, null);
            }
            // Check for an explicit Skip property.
            if (!string.IsNullOrWhiteSpace(testAttribute.Skip)) {
                return (true, testAttribute.Skip);
            }
            // Check command dependency skip conditions.
            if (testAttribute.RequiredCommands is not null && testAttribute.RequiredCommands.Length > 0) {
                var missingCommands = new List<string>();
                foreach (var command in testAttribute.RequiredCommands) {
                    TestRunDiagnostics.RecordProcess("command-probe");
                    if (!await ProcessUtils.IsCommandAvailableAsync(
                        command,
                        TimeSpan.FromSeconds(5))) {
                        missingCommands.Add(command);
                    }
                }
                if (missingCommands.Count > 0) {
                    return (true, AppendSetupHint(
                        $"Missing required command(s): {string.Join(", ", missingCommands)}",
                        testAttribute.RequiredSetupHint));
                }
            }
            // Check command validation skip conditions.
            if (testAttribute.RequiredCommandChecks is not null && testAttribute.RequiredCommandChecks.Length > 0) {
                var workingDirectory = ResolveRequiredPath(testAttribute.RequiredWorkingDirectory);
                var failedCommandChecks = testAttribute.RequiredCommandChecks
                    .Select(commandCheck => RunRequiredCommandCheck(commandCheck, workingDirectory))
                    .Where(result => !result.Succeeded)
                    .Select(result => result.Reason)
                    .ToList();
                if (failedCommandChecks.Count > 0) {
                    return (true, AppendSetupHint(
                        $"Required command check failed: {string.Join("; ", failedCommandChecks)}",
                        testAttribute.RequiredSetupHint));
                }
            }
            // Check file dependency skip conditions.
            if (testAttribute.RequiredFiles is not null && testAttribute.RequiredFiles.Length > 0) {
                var missingFiles = testAttribute.RequiredFiles
                    .Where(path => !File.Exists(ResolveRequiredPath(path)))
                    .ToList();
                if (missingFiles.Count > 0) {
                    return (true, AppendSetupHint(
                        $"Missing required file(s): {string.Join(", ", missingFiles)}",
                        testAttribute.RequiredSetupHint));
                }
            }
            // Check directory dependency skip conditions.
            if (testAttribute.RequiredDirectories is not null && testAttribute.RequiredDirectories.Length > 0) {
                var missingDirectories = testAttribute.RequiredDirectories
                    .Where(path => !Directory.Exists(ResolveRequiredPath(path)))
                    .ToList();
                if (missingDirectories.Count > 0) {
                    return (true, AppendSetupHint(
                        $"Missing required directories: {string.Join(", ", missingDirectories)}",
                        testAttribute.RequiredSetupHint));
                }
            }
            // Check platform-specific skip conditions.
            if (testAttribute.SkipOnPlatforms is not null && testAttribute.SkipOnPlatforms.Length > 0) {
                var currentPlatform = GetCurrentPlatform();
                // Check each platform combination (OR logic between combinations).
                foreach (var platformCombo in testAttribute.SkipOnPlatforms) {
                    // Skip if the current platform contains all the flags in this combination (AND logic).
                    if (platformCombo != TestPlatform.None && (currentPlatform & platformCombo) == platformCombo) {
                        var reason = !string.IsNullOrWhiteSpace(testAttribute.SkipReason)
                            ? testAttribute.SkipReason
                            : $"Skipped on {platformCombo}";
                        return (true, reason);
                    }
                }
            }
            return (false, null);
        }

        /// <summary>
        /// Runs a command check required before a test can execute.
        /// </summary>
        private static (bool Succeeded, string Reason) RunRequiredCommandCheck(string commandCheck, string workingDirectory)
        {
            if (string.IsNullOrWhiteSpace(commandCheck)) {
                return (false, "empty command check");
            }
            var parts = commandCheck.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var commandName = GetPlatformCommandName(parts[0]);
            var command = ProcessUtils.FindExecutable(commandName) ?? commandName;
            var arguments = parts.Length > 1 ? parts[1] : string.Empty;
            var startInfo = new ProcessStartInfo {
                FileName = command,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            try {
                TestRunDiagnostics.RecordProcess(command);
                using var process = Process.Start(startInfo);
                if (process is null) {
                    return (false, $"{commandCheck}: failed to start process");
                }
                if (!process.WaitForExit(5000)) {
                    process.Kill(entireProcessTree: true);
                    return (false, $"{commandCheck}: command timed out");
                }
                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                if (process.ExitCode != 0) {
                    var details = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    return (false, $"{commandCheck}: {details.Trim()}");
                }
                return (true, null);
            }
            catch (Win32Exception ex) {
                return (false, $"{commandCheck}: {ex.Message}");
            }
            catch (InvalidOperationException ex) {
                return (false, $"{commandCheck}: {ex.Message}");
            }
        }

        /// <summary>
        /// Returns the platform-specific command name for direct process invocation.
        /// </summary>
        private static string GetPlatformCommandName(string command)
        {
            if (OperatingSystem.IsWindows() && string.Equals(command, "npm", StringComparison.OrdinalIgnoreCase)) {
                return "npm.cmd";
            }
            return command;
        }

        /// <summary>
        /// Resolves a repository-relative required dependency path.
        /// </summary>
        private static string ResolveRequiredPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return TestUtils.GetRepositoryRootDirPath();
            }
            return Path.IsPathFullyQualified(path)
                ? path
                : Path.Combine(TestUtils.GetRepositoryRootDirPath(), path);
        }

        /// <summary>
        /// Appends a setup hint to a skip reason.
        /// </summary>
        private static string AppendSetupHint(string reason, string hint) =>
            string.IsNullOrWhiteSpace(hint) ? reason : $"{reason}. {hint}";

        /// <summary>
        /// Gets the current platform.
        /// </summary>
        private static TestPlatform GetCurrentPlatform()
        {
            var platform = TestPlatform.None;
            // Detect operating system.
            if (OperatingSystem.IsWindows()) {
                platform |= TestPlatform.Windows;
            }
            else if (OperatingSystem.IsLinux()) {
                platform |= TestPlatform.Linux;
            }
            else if (OperatingSystem.IsMacOS()) {
                platform |= TestPlatform.MacOS;
            }
            // Detect if running on Azure DevOps.
            var isADO = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TF_BUILD")) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AGENT_ID"));
            if (isADO) {
                platform |= TestPlatform.AzureDevOps;
            }
            return platform;
        }

        /// <summary>
        /// Returns the terminal width, or 80 if the console handle is not available.
        /// </summary>
        private static int SafeTerminalWidth()
        {
            try { return Console.WindowWidth > 0 ? Console.WindowWidth : 80; }
            catch { return 80; }
        }
    }
}
