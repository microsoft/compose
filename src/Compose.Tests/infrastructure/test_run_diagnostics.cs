////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      test_run_diagnostics.cs
//
//  Abstract:
//      Run-scoped I/O diagnostics for Compose tests.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Aggregates test-only filesystem, database, and process diagnostics for one test run.
    /// </summary>
    internal static class TestRunDiagnostics
    {
        /// <summary>
        /// Direct test-infrastructure process counts keyed by normalized command name.
        /// </summary>
        private static readonly ConcurrentDictionary<string, long> processCounts =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Process duration ticks keyed by normalized command name.
        /// </summary>
        private static readonly ConcurrentDictionary<string, long> processTicks =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether expensive filesystem inspection is enabled for the current run.
        /// </summary>
        private static bool profileEnabled;

        /// <summary>
        /// Number of scenario bodies executed in the current run.
        /// </summary>
        private static int scenarioCount;

        /// <summary>
        /// Number of private temporary directories created in the current run.
        /// </summary>
        private static int tempDirectoryCount;

        /// <summary>
        /// Number of immutable fixture trees copied in the current run.
        /// </summary>
        private static int fixtureCopyCount;

        /// <summary>
        /// Number of files copied from immutable fixture trees.
        /// </summary>
        private static long fixtureCopiedFileCount;

        /// <summary>
        /// Bytes copied from immutable fixture trees.
        /// </summary>
        private static long fixtureCopiedBytes;

        /// <summary>
        /// TimeSpan ticks spent copying immutable fixture trees.
        /// </summary>
        private static long fixtureCopyTicks;

        /// <summary>
        /// Number of private blank transform database copies.
        /// </summary>
        private static int blankDatabaseCopyCount;

        /// <summary>
        /// Bytes written for private blank transform database copies.
        /// </summary>
        private static long blankDatabaseCopiedBytes;

        /// <summary>
        /// Number of SQLite pool clears requested by test infrastructure.
        /// </summary>
        private static int poolClearCount;

        /// <summary>
        /// TimeSpan ticks spent clearing SQLite pools.
        /// </summary>
        private static long poolClearTicks;

        /// <summary>
        /// Number of private directories observed immediately before cleanup.
        /// </summary>
        private static long cleanedDirectoryCount;

        /// <summary>
        /// Number of private files observed immediately before cleanup.
        /// </summary>
        private static long cleanedFileCount;

        /// <summary>
        /// Private file bytes observed immediately before cleanup.
        /// </summary>
        private static long cleanedBytes;

        /// <summary>
        /// Number of transform database files observed immediately before cleanup.
        /// </summary>
        private static long databaseFileCount;

        /// <summary>
        /// TimeSpan ticks spent collecting filesystem profile metadata.
        /// </summary>
        private static long collectionTicks;

        /// <summary>
        /// Gets whether expensive diagnostic collection is enabled for this run.
        /// </summary>
        internal static bool IsProfiling => profileEnabled;

        /// <summary>
        /// Begins one diagnostic collection scope.
        /// </summary>
        /// <param name="profile">Whether expensive filesystem profile collection is enabled.</param>
        internal static void Begin(bool profile)
        {
            profileEnabled = profile;
            scenarioCount = 0;
            tempDirectoryCount = 0;
            fixtureCopyCount = 0;
            fixtureCopiedFileCount = 0;
            fixtureCopiedBytes = 0;
            fixtureCopyTicks = 0;
            blankDatabaseCopyCount = 0;
            blankDatabaseCopiedBytes = 0;
            poolClearCount = 0;
            poolClearTicks = 0;
            cleanedDirectoryCount = 0;
            cleanedFileCount = 0;
            cleanedBytes = 0;
            databaseFileCount = 0;
            collectionTicks = 0;
            processCounts.Clear();
            processTicks.Clear();
        }

        /// <summary>
        /// Records one executed scenario.
        /// </summary>
        internal static void RecordScenario() =>
            Interlocked.Increment(ref scenarioCount);

        /// <summary>
        /// Records one private temporary directory.
        /// </summary>
        internal static void RecordTempDirectory() =>
            Interlocked.Increment(ref tempDirectoryCount);

        /// <summary>
        /// Records files and directories immediately before ordinary scenario cleanup.
        /// </summary>
        /// <param name="directories">Potentially nested private directory roots to inspect.</param>
        internal static void RecordDirectoryTrees(IEnumerable<string> directories)
        {
            if (!profileEnabled) return;
            var stopwatch = Stopwatch.StartNew();
            try {
                var candidates = (directories ?? [])
                    .Where(directory => !string.IsNullOrWhiteSpace(directory))
                    .Select(PathUtils.Normalize)
                    .Distinct(PathUtils.PathComparison)
                    .OrderBy(directory => directory.Length)
                    .ToList();
                var roots = candidates
                    .Where(directory => !candidates.Any(parent =>
                        !PathUtils.PathComparison.Equals(parent, directory)
                        && PathUtils.IsUnderDirectory(directory, parent)))
                    .ToList();
                foreach (var root in roots) {
                    if (!Directory.Exists(root)) continue;
                    long directoriesObserved = 1;
                    long filesObserved = 0;
                    long bytesObserved = 0;
                    long databasesObserved = 0;
                    foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos(
                        "*",
                        new EnumerationOptions {
                            RecurseSubdirectories = true,
                            AttributesToSkip = 0
                        })) {
                        if (entry is DirectoryInfo) {
                            directoriesObserved++;
                            continue;
                        }
                        if (entry is not FileInfo file) continue;
                        filesObserved++;
                        bytesObserved += file.Length;
                        if (string.Equals(
                            file.Name,
                            TransformDatabasePaths.DatabaseFileName,
                            StringComparison.OrdinalIgnoreCase)) {
                            databasesObserved++;
                        }
                    }
                    Interlocked.Add(ref cleanedDirectoryCount, directoriesObserved);
                    Interlocked.Add(ref cleanedFileCount, filesObserved);
                    Interlocked.Add(ref cleanedBytes, bytesObserved);
                    Interlocked.Add(ref databaseFileCount, databasesObserved);
                }
            }
            finally {
                stopwatch.Stop();
                Interlocked.Add(ref collectionTicks, stopwatch.Elapsed.Ticks);
            }
        }

        /// <summary>
        /// Records one copied fixture tree.
        /// </summary>
        /// <param name="fileCount">Number of files copied from the fixture tree.</param>
        /// <param name="bytes">Number of fixture bytes copied when profiling is enabled.</param>
        internal static void RecordFixtureCopy(long fileCount, long bytes)
        {
            Interlocked.Increment(ref fixtureCopyCount);
            Interlocked.Add(ref fixtureCopiedFileCount, fileCount);
            Interlocked.Add(ref fixtureCopiedBytes, bytes);
        }

        /// <summary>
        /// Records elapsed time spent copying one immutable fixture tree.
        /// </summary>
        internal static void RecordFixtureCopyDuration(TimeSpan duration) =>
            Interlocked.Add(ref fixtureCopyTicks, duration.Ticks);

        /// <summary>
        /// Records one private blank database copy.
        /// </summary>
        /// <param name="bytes">Number of bytes written for the copied database.</param>
        internal static void RecordBlankDatabaseCopy(long bytes)
        {
            Interlocked.Increment(ref blankDatabaseCopyCount);
            Interlocked.Add(ref blankDatabaseCopiedBytes, bytes);
        }

        /// <summary>
        /// Records one process launched directly by test infrastructure.
        /// </summary>
        /// <param name="commandName">Command name or executable path.</param>
        internal static void RecordProcess(string commandName)
        {
            commandName = NormalizeProcessName(commandName);
            processCounts.AddOrUpdate(commandName, 1, static (_, count) => count + 1);
        }

        /// <summary>
        /// Records one process launch and optionally measures its duration.
        /// </summary>
        internal static IDisposable MeasureProcess(string commandName)
        {
            RecordProcess(commandName);
            return profileEnabled
                ? new ProcessMeasurement(commandName)
                : null;
        }

        /// <summary>
        /// Records elapsed time for one test-infrastructure process.
        /// </summary>
        internal static void RecordProcessDuration(
            string commandName,
            TimeSpan duration)
        {
            commandName = NormalizeProcessName(commandName);
            processTicks.AddOrUpdate(
                commandName,
                duration.Ticks,
                (_, ticks) => ticks + duration.Ticks);
        }

        /// <summary>
        /// Normalizes one process name for profile aggregation.
        /// </summary>
        private static string NormalizeProcessName(string commandName) =>
            string.IsNullOrWhiteSpace(commandName)
                ? "unknown"
                : Path.GetFileName(commandName).Trim().ToLowerInvariant();

        /// <summary>
        /// Profile-only duration scope for one launched process.
        /// </summary>
        private sealed class ProcessMeasurement : IDisposable
        {
            private readonly string commandName;
            private readonly Stopwatch stopwatch = Stopwatch.StartNew();

            internal ProcessMeasurement(string commandName)
            {
                this.commandName = commandName;
            }

            public void Dispose()
            {
                stopwatch.Stop();
                RecordProcessDuration(commandName, stopwatch.Elapsed);
            }
        }

        /// <summary>
        /// Clears SQLite pools and records the test-infrastructure operation.
        /// </summary>
        internal static void ClearDatabasePools()
        {
            var stopwatch = profileEnabled ? Stopwatch.StartNew() : null;
            try {
                TransformDatabase.ClearConnectionPools();
                Interlocked.Increment(ref poolClearCount);
            }
            finally {
                if (stopwatch is not null) {
                    stopwatch.Stop();
                    Interlocked.Add(ref poolClearTicks, stopwatch.Elapsed.Ticks);
                }
            }
        }

        /// <summary>
        /// Completes the run by populating I/O fields on the shared run profile.
        /// </summary>
        /// <param name="profile">Shared timing and I/O profile to populate, or null when profiling is disabled.</param>
        internal static void Complete(TestRunProfile profile)
        {
            if (profile is null) return;
            profile.ScenarioCount = scenarioCount;
            profile.TempDirectoryCount = tempDirectoryCount;
            profile.CleanedDirectoryCount = cleanedDirectoryCount;
            profile.CleanedFileCount = cleanedFileCount;
            profile.CleanedBytes = cleanedBytes;
            profile.DatabaseFileCount = databaseFileCount;
            profile.FixtureCopyCount = fixtureCopyCount;
            profile.FixtureCopiedFileCount = fixtureCopiedFileCount;
            profile.FixtureCopiedBytes = fixtureCopiedBytes;
            profile.FixtureCopyDuration = TimeSpan.FromTicks(fixtureCopyTicks);
            profile.BlankDatabaseCopyCount = blankDatabaseCopyCount;
            profile.BlankDatabaseCopiedBytes = blankDatabaseCopiedBytes;
            profile.PoolClearCount = poolClearCount;
            profile.PoolClearDuration = TimeSpan.FromTicks(poolClearTicks);
            profile.CollectionDuration = TimeSpan.FromTicks(collectionTicks);
            profile.ProcessCounts = processCounts
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(entry => entry.Key, entry => entry.Value);
            profile.ProcessDurations = processTicks
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    entry => entry.Key,
                    entry => TimeSpan.FromTicks(entry.Value));
        }
    }

    /// <summary>
    /// Aggregate timing and test-only I/O diagnostics captured for one run.
    /// </summary>
    internal sealed class TestRunProfile
    {
        /// <summary>
        /// Gets or sets total authored scenario discovery duration.
        /// </summary>
        internal TimeSpan DiscoveryDuration { get; set; }

        /// <summary>
        /// Gets or sets time spent building immutable fixture seeds and shared domain batches.
        /// </summary>
        internal TimeSpan FixturePreparationDuration { get; set; }

        /// <summary>
        /// Gets or sets wall-clock duration before summary rendering.
        /// </summary>
        internal TimeSpan WallDuration { get; set; }

        /// <summary>
        /// Gets the number of executed scenarios.
        /// </summary>
        internal int ScenarioCount { get; set; }

        /// <summary>
        /// Gets the number of private temporary directories created.
        /// </summary>
        internal int TempDirectoryCount { get; set; }

        /// <summary>
        /// Gets the number of private directories observed before cleanup.
        /// </summary>
        internal long CleanedDirectoryCount { get; set; }

        /// <summary>
        /// Gets the number of private files observed before cleanup.
        /// </summary>
        internal long CleanedFileCount { get; set; }

        /// <summary>
        /// Gets the private file bytes observed before cleanup.
        /// </summary>
        internal long CleanedBytes { get; set; }

        /// <summary>
        /// Gets the number of transform database files observed before cleanup.
        /// </summary>
        internal long DatabaseFileCount { get; set; }

        /// <summary>
        /// Gets the number of immutable fixture tree copies.
        /// </summary>
        internal int FixtureCopyCount { get; set; }

        /// <summary>
        /// Gets the number of files copied from immutable fixture trees.
        /// </summary>
        internal long FixtureCopiedFileCount { get; set; }

        /// <summary>
        /// Gets the bytes copied from immutable fixture trees.
        /// </summary>
        internal long FixtureCopiedBytes { get; set; }

        /// <summary>
        /// Gets time spent copying immutable fixture trees.
        /// </summary>
        internal TimeSpan FixtureCopyDuration { get; set; }

        /// <summary>
        /// Gets the number of private blank database copies.
        /// </summary>
        internal int BlankDatabaseCopyCount { get; set; }

        /// <summary>
        /// Gets the bytes written for blank database copies.
        /// </summary>
        internal long BlankDatabaseCopiedBytes { get; set; }

        /// <summary>
        /// Gets the number of test-requested SQLite pool clears.
        /// </summary>
        internal int PoolClearCount { get; set; }

        /// <summary>
        /// Gets time spent clearing SQLite connection pools.
        /// </summary>
        internal TimeSpan PoolClearDuration { get; set; }

        /// <summary>
        /// Gets time added by test-only filesystem profile collection.
        /// </summary>
        internal TimeSpan CollectionDuration { get; set; }

        /// <summary>
        /// Gets direct test-infrastructure process counts by command.
        /// </summary>
        internal IReadOnlyDictionary<string, long> ProcessCounts { get; set; } =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets direct test-infrastructure process duration by command.
        /// </summary>
        internal IReadOnlyDictionary<string, TimeSpan> ProcessDurations { get; set; } =
            new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
    }
}
