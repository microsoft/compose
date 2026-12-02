////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      test_common.cs
//
//  Abstract:
//      Common test utilities and helper methods shared across Compose tests.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.CodeAnalysis;
using Compose.Logging;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Tests
{
    /// <summary>
    /// Set of platforms for test filtering.
    /// </summary>
    [Flags]
    public enum TestPlatform
    {
        None = 0,
        Windows = 1,
        Linux = 2,
        MacOS = 4,
        AzureDevOps = 8,
    }

    /// <summary>
    /// Requirements and skip metadata for one authored scenario.
    /// </summary>
    public sealed class ScenarioRequirements
    {
        /// <summary>
        /// Optional reason for skipping the test.
        /// </summary>
        public string Skip { get; set; }

        /// <summary>
        /// Optional one or more platforms on which to skip the test.
        /// </summary>
        public TestPlatform[] SkipOnPlatforms { get; set; } = null;

        /// <summary>
        /// Optional command names required to run the test.
        /// </summary>
        public string[] RequiredCommands { get; set; } = null;

        /// <summary>
        /// Optional repository-relative working directory used when validating required command checks.
        /// </summary>
        public string RequiredWorkingDirectory { get; set; } = null;

        /// <summary>
        /// Optional command invocations that must run successfully before the test is executed.
        /// </summary>
        public string[] RequiredCommandChecks { get; set; } = null;

        /// <summary>
        /// Optional repository-relative files that must exist before the test is executed.
        /// </summary>
        public string[] RequiredFiles { get; set; } = null;

        /// <summary>
        /// Optional repository-relative directories that must exist before the test is executed.
        /// </summary>
        public string[] RequiredDirectories { get; set; } = null;

        /// <summary>
        /// Optional hint to append to dependency-related skip messages.
        /// </summary>
        public string RequiredSetupHint { get; set; } = null;

        /// <summary>
        /// Optional reason message when skipping based on platform.
        /// </summary>
        public string SkipReason { get; set; } = null;
    }

    /// <summary>
    /// Exception thrown when an assertion fails.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="AssertionException"/> class.
    /// </remarks>
    public sealed class AssertionException(string message) : Exception(message)
    {
    }

    /// <summary>
    /// Owns the lifecycle and lazily-created resources for one Compose test.
    /// </summary>
    public abstract class ComposeTest : IDisposable
    {
        /// <summary>
        /// Immutable bytes for one production-initialized empty transform database.
        /// </summary>
        private static readonly Lazy<byte[]> blankTransformDatabaseTemplate =
            new(CreateBlankTransformDatabaseTemplate);

        /// <summary>
        /// Lazily-created logger for writing test output.
        /// </summary>
        private TestOutputLogger testLogger;

        /// <summary>
        /// Temporary directories owned by this test.
        /// </summary>
        private List<string> tempDirs;

        /// <summary>
        /// Temporary environment variables owned by this test.
        /// </summary>
        private List<string> tempEnvVars;

        /// <summary>
        /// Initializes a new Compose test lifecycle.
        /// </summary>
        protected ComposeTest()
        {
        }

        /// <summary>
        /// Gets the test output logger.
        /// </summary>
        protected TestOutputLogger logger =>
            testLogger ??= new TestOutputLogger(Console.Out, VerbosityLevel.Debug);

        /// <summary>
        /// Creates a temporary directory that will be disposed after the test.
        /// </summary>
        protected string CreateTempDirectory()
        {
            var dirPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            logger.LogDebug("Creating temporary test directory `{DirPath}`", dirPath);
            Directory.CreateDirectory(dirPath);
            TestRunDiagnostics.RecordTempDirectory();
            (tempDirs ??= []).Add(dirPath);
            return dirPath;
        }

        /// <summary>
        /// Replaces a test temp root with a stable marker and normalizes path separators for digest output.
        /// </summary>
        /// <param name="tempDir">The test temp root to replace.</param>
        /// <param name="path">The path to normalize.</param>
        /// <param name="marker">The stable marker to emit in place of the temp root.</param>
        /// <returns>The normalized path, or <c>(null)</c> when <paramref name="path"/> is empty.</returns>
        protected static string NormalizeTempPath(string tempDir, string path, string marker = "<workspace>")
        {
            if (string.IsNullOrWhiteSpace(path)) return "(null)";
            var normalizedRoot = PathUtils.NormalizePathToUnixStyle(tempDir);
            var normalizedPath = PathUtils.NormalizePathToUnixStyle(path);
            return normalizedPath.Replace(normalizedRoot, marker);
        }

        /// <summary>
        /// Creates a contract-backed transform that is ready for execution.
        /// </summary>
        protected static Transform CreateContractTransform(
            string instructions,
            string artifactDir,
            TargetCatalog targetCatalog,
            FilterSettings filterSettings = null,
            string workspaceRoot = null,
            bool useBlankDatabaseTemplate = true)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(instructions, nameof(instructions));
            workspaceRoot ??= ResolveTestWorkspaceRoot(artifactDir);
            var workspaceMetadata = new TransformWorkspaceMetadata {
                WorkspaceRoot = workspaceRoot,
                WorkspaceKey = TransformDataPaths.CreateWorkspaceKey(workspaceRoot),
                ObservedAt = DateTime.UtcNow
            };
            var transform = useBlankDatabaseTemplate
                ? CreateTransformFromBlankDatabaseTemplate(
                    artifactDir,
                    targetCatalog,
                    workspaceMetadata,
                    filterSettings)
                : Transform.Create(
                    artifactDir,
                    targetCatalog,
                    workspaceMetadata,
                    filterSettings);
            transform.Name = StringUtils.ToKebabCase(instructions) is { Length: > 0 } normalized
                ? normalized[..Math.Min(normalized.Length, 36)].Trim('-')
                : transform.Id;
            transform.SaveTransformContract(new TransformContract {
                Name = transform.Name,
                Goal = instructions.Trim(),
                Scope = new TransformContractScope {
                    Authority = TransformScopeAuthority.Search,
                    Include = [.. filterSettings?.IncludedPatterns ?? []],
                    Exclude = [.. filterSettings?.ExcludedPatterns ?? []],
                    IncludeNestedRepos = filterSettings is not null && !filterSettings.ExcludeNestedRepos,
                    IncludeTemp = filterSettings is not null && !filterSettings.ExcludeTemp
                },
                ExpectedPatterns = [],
                Validations = [],
                Requirements = []
            });
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveRootState();
            return transform;
        }

        /// <summary>
        /// Creates a private transform over a byte-for-byte copy of the initialized blank database.
        /// </summary>
        private static Transform CreateTransformFromBlankDatabaseTemplate(
            string stateRoot,
            TargetCatalog targetCatalog,
            TransformWorkspaceMetadata workspaceMetadata,
            FilterSettings filterSettings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot, nameof(stateRoot));
            ArgumentNullException.ThrowIfNull(targetCatalog, nameof(targetCatalog));
            ArgumentNullException.ThrowIfNull(workspaceMetadata, nameof(workspaceMetadata));
            var id = Guid.CreateVersion7().ToString();
            var stateDirectory = TransformDataPaths.GetTransformStateDirectory(
                stateRoot,
                id);
            var databasePath = TransformDatabasePaths.GetDatabasePath(stateDirectory);
            Directory.CreateDirectory(stateDirectory);
            File.WriteAllBytes(databasePath, blankTransformDatabaseTemplate.Value);
            TestRunDiagnostics.RecordBlankDatabaseCopy(
                blankTransformDatabaseTemplate.Value.LongLength);
            var transform = new Transform(
                id,
                name: string.Empty,
                stateDirectory,
                databasePath,
                targetCatalog,
                workspaceMetadata,
                filterSettings: filterSettings);
            TransformDatabase.Open(databasePath).SaveState(transform);
            return transform;
        }

        /// <summary>
        /// Builds one empty database through the production schema initializer.
        /// </summary>
        private static byte[] CreateBlankTransformDatabaseTemplate()
        {
            var templateRoot = Path.Combine(
                Path.GetTempPath(),
                Path.GetRandomFileName());
            var databasePath = Path.Combine(
                templateRoot,
                TransformDatabasePaths.DatabaseFileName);
            try {
                TransformDatabase.Initialize(databasePath);
                TestRunDiagnostics.ClearDatabasePools();
                return File.ReadAllBytes(databasePath);
            }
            finally {
                TestRunDiagnostics.ClearDatabasePools();
                if (Directory.Exists(templateRoot)) {
                    try {
                        FileUtils.DeleteDirectoryWithRetry(templateRoot);
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException) {
                        Console.Error.WriteLine(
                            $"Warning: Could not remove blank transform database template `{templateRoot}`: {exception.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Resolves the workspace root represented by a test artifact directory.
        /// </summary>
        private static string ResolveTestWorkspaceRoot(string artifactDir)
        {
            var normalized = PathUtils.Normalize(artifactDir);
            var composeDir = new DirectoryInfo(normalized);
            if (string.Equals(composeDir.Name, Settings.ArtifactDirectoryName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(composeDir.Parent?.Name, Settings.ArtifactRootDirectoryName, StringComparison.OrdinalIgnoreCase)
                && composeDir.Parent.Parent is not null) {
                return PathUtils.Normalize(composeDir.Parent.Parent.FullName);
            }
            return normalized;
        }

        /// <summary>
        /// Sets a temporary environment variable with the specified name and value
        /// that will be unset after the test.
        /// </summary>
        protected void SetTempEnvironmentVariable(string name, string value)
        {
            logger.LogDebug("Setting temporary environment variable `{Name}` to `{Value}`", name, value);
            if (Environment.GetEnvironmentVariable(name) is not null) {
                throw new InvalidOperationException(
                    $"Environment variable `{name}` is already set; please use a unique name.");
            }
            Environment.SetEnvironmentVariable(name, value);
            (tempEnvVars ??= []).Add(name);
        }

        /// <summary>
        /// Copies the contents of the specified directory to a temporary directory
        /// that will be disposed after the test.
        /// </summary>
        protected string CopyToTempDirectory(string dirPath)
        {
            var stopwatch = TestRunDiagnostics.IsProfiling
                ? Stopwatch.StartNew()
                : null;
            var tempDir = CreateTempDirectory();
            try {
                logger.LogDebug("Copying contents from `{SourceDir}` to temporary test directory `{TempDir}`",
                    dirPath, tempDir);
                // Copy all files and subdirectories from the source directory.
                foreach (var dir in Directory.GetDirectories(dirPath, "*", SearchOption.AllDirectories)) {
                    Directory.CreateDirectory(dir.Replace(dirPath, tempDir));
                }
                var files = Directory.GetFiles(
                    dirPath,
                    "*",
                    SearchOption.AllDirectories);
                long copiedBytes = 0;
                foreach (var file in files) {
                    var targetFilePath = file.Replace(dirPath, tempDir);
                    File.Copy(file, targetFilePath, overwrite: true);
                    if (TestRunDiagnostics.IsProfiling) {
                        copiedBytes += new FileInfo(file).Length;
                    }
                }
                TestRunDiagnostics.RecordFixtureCopy(files.LongLength, copiedBytes);
                return tempDir;
            }
            finally {
                if (stopwatch is not null) {
                    stopwatch.Stop();
                    TestRunDiagnostics.RecordFixtureCopyDuration(
                        stopwatch.Elapsed);
                }
            }
        }

        /// <summary>
        /// Releases any resources held by the test.
        /// </summary>
        public void Dispose()
        {
            TestRunDiagnostics.RecordDirectoryTrees(tempDirs ?? []);
            if (tempDirs is { Count: > 0 }) {
                TestRunDiagnostics.ClearDatabasePools();
            }
            CleanupDirectories(tempDirs);
            CleanupTempEnvironmentVariables();
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Cleans up directories owned by the test.
        /// </summary>
        private void CleanupDirectories(IEnumerable<string> directories)
        {
            foreach (var directory in directories ?? []) {
                try {
                    if (Directory.Exists(directory)) {
                        logger.LogDebug("Deleting test directory `{DirPath}`", directory);
                        Directory.Delete(directory, recursive: true);
                    }
                }
                catch {
                    logger.LogWarning("Failed to delete test directory `{DirPath}`", directory);
                }
            }
        }

        /// <summary>
        /// Cleans up any temporary environment variables set during the test.
        /// </summary>
        private void CleanupTempEnvironmentVariables()
        {
            foreach (var envVar in tempEnvVars ?? []) {
                try {
                    logger.LogDebug("Unsetting temporary environment variable `{EnvVarName}`", envVar);
                    Environment.SetEnvironmentVariable(envVar, null);
                }
                catch {
                    logger.LogWarning("Failed to unset temporary environment variable `{EnvVarName}`", envVar);
                }
            }
        }
    }

    /// <summary>
    /// Utilities for operating on scenario tests.
    /// </summary>
    public static partial class TestUtils
    {
        /// <summary>
        /// Regex for finding runs of backticks in nested markdown digest content.
        /// </summary>
        [GeneratedRegex("`+", RegexOptions.None, "en-US")]
        private static partial Regex BacktickRunRegex();

        /// <summary>
        /// Checks whether scenario documents can be updated during test runs.
        /// </summary>
        internal static bool AllowScenarioUpdates = false;

        /// <summary>
        /// Lazily-resolved repository root.
        /// </summary>
        private static readonly Lazy<string> repositoryRootPath =
            new(FindRepositoryRootDirPath);

        /// <summary>
        /// Returns the path to the repository root directory.
        /// </summary>
        public static string GetRepositoryRootDirPath() =>
            repositoryRootPath.Value;

        /// <summary>
        /// Resolves the repository root from the executing test assembly.
        /// </summary>
        private static string FindRepositoryRootDirPath()
        {
            // Start from the currently executing assembly location.
            string assemblyLocation = typeof(TestUtils).Assembly.Location;
            DirectoryInfo currentDir = new(Path.GetDirectoryName(assemblyLocation));
            // Walk up the directory tree looking for the repository root marker.
            while (currentDir is not null) {
                var slnPath = Path.Combine(currentDir.FullName, "Compose.slnx");
                if (File.Exists(slnPath)) {
                    return currentDir.FullName;
                }
                currentDir = currentDir.Parent;
            }
            throw new DirectoryNotFoundException("Could not find the Compose repository root (Compose.slnx not found).");
        }

        /// <summary>
        /// Returns the path to the test directory.
        /// </summary>
        public static string GetTestDirPath()
        {
            // Get the repository root directory.
            string rootDir = GetRepositoryRootDirPath();
            // Navigate to the `tests` directory.
            string testsDir = Path.Combine(rootDir, "tests");
            if (!Directory.Exists(testsDir)) {
                throw new DirectoryNotFoundException($"Could not find the `tests` directory at `{testsDir}`.");
            }
            return testsDir;
        }

        /// <summary>
        /// Returns the path to the test directory.
        /// </summary>
        public static string GetTestDirectoryPath()
        {
            // Get the path to the test directory.
            string testsDirInfo = GetTestDirPath();
            // Construct the path to `.../tests/compose`.
            return Path.Combine(testsDirInfo, "compose");
        }

        /// <summary>
        /// Creates a Markdown fence that safely contains the supplied text.
        /// </summary>
        /// <param name="text">Fence content.</param>
        /// <param name="minimumFenceLength">Minimum backtick count.</param>
        /// <param name="language">Optional fence language.</param>
        /// <returns>The fenced Markdown block.</returns>
        internal static string CreateFencedBlock(
            string text,
            int minimumFenceLength,
            string language = null)
        {
            var maxRun = BacktickRunRegex().Matches(text ?? string.Empty)
                .Select(match => match.Value.Length)
                .DefaultIfEmpty(0)
                .Max();
            var fence = new string('`', Math.Max(minimumFenceLength, maxRun + 1));
            return $"{fence}{language ?? string.Empty}\n{text ?? string.Empty}\n{fence}";
        }

        /// <summary>
        /// Normalize the specified text for comparing across different environments.
        /// </summary>
        /// <param name="text">The text to normalize.</param>
        /// <returns>The normalized text.</returns>
        public static string NormalizeText(string text)
        {
            // Normalize line endings first for cross-platform consistency
            text = StringUtils.NormalizeLineEndings(text, Environment.NewLine);
            // Normalize all GUIDs to the empty GUID to make it deterministic.
            text = RegexUtils.GuidRegexPattern().Replace(text, Guid.Empty.ToString());
            // Normalize all paths within backtick-delimited paths.
            text = RegexUtils.FilePathRegexPattern().Replace(text, m => {
                return $"`{PathUtils.NormalizePathToUnixStyle(m.Groups[1].Value)}`";
            });
            // Normalize paths so that they can be compared across different environments.
            var testPathMarker = GetTestDirPath();
            var testDirName = Path.GetFileName(testPathMarker);
            var pathSegment = Path.DirectorySeparatorChar + testDirName + Path.DirectorySeparatorChar;
            var escPathSegment = Regex.Escape(pathSegment);
            var pattern = $@"\S*{escPathSegment}\S*";
            return Regex.Replace(text, pattern, m => {
                var tok = m.Value;
                char? delim = null;
                if (tok.Length > 1 && (tok[0] == '`' || tok[0] == '\'' || tok[0] == '"'))
                    delim = tok[0];
                var core = tok;
                if (delim.HasValue && core[^1] == delim.Value)
                    core = core[1..^1];
                var i = core.IndexOf(pathSegment, StringComparison.Ordinal);
                core = i >= 0 ? core[i..] : core;
                return delim.HasValue ? $"{delim}{core}{delim}" : core;
            });
        }

        /// <summary>
        /// Captures exception information when testing exception-throwing actions.
        /// </summary>
        /// <param name="action">The action that is expected to throw an exception.</param>
        /// <returns>
        /// A string in the format "ExceptionType:{typeName}" or "ExceptionType:None" if no exception is thrown.
        /// </returns>
        public static string CaptureExceptionInAction(Action action)
        {
            try {
                action();
                return "ExceptionType: None";
            }
            catch (Exception ex) {
                return $"ExceptionType: {ex.GetType().Name}";
            }
        }

        /// <summary>
        /// Captures exception information when testing asynchronous exception-throwing actions.
        /// </summary>
        /// <param name="action">The async action that is expected to throw an exception.</param>
        /// <returns>
        /// A task that returns a string in the format "ExceptionType:{typeName}" or "ExceptionType:None" if no exception is thrown.
        /// </returns>
        public static async Task<string> CaptureExceptionInActionAsync(Func<Task> action)
        {
            try {
                await action();
                return "ExceptionType:None";
            }
            catch (Exception ex) {
                return $"ExceptionType: {ex.GetType().Name}";
            }
        }
    }
}
