////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      utility_scenarios.cs
//
//  Abstract:
//      Authored common utility scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored common utility test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Matches the stable prefix of a dotnet SDK version.
        /// </summary>
        [GeneratedRegex(@"^\d+\.\d+\.\d+", RegexOptions.CultureInvariant)]
        private static partial Regex DotnetVersionRegex();

        /// <summary>
        /// Executes one authored common utility scenario.
        /// </summary>
        private async Task<string> ExecuteUtilityScenarioAsync(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<UtilityScenarioDefinition>();
            var fixture = testCase.DeserializeInput<UtilityFixture>("utility fixture");
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "binary-detection" => ExecuteBinaryDetection(definition),
                "file-name" => ExecuteFileNames(definition),
                "mirror-paths" => ExecuteMirrorPaths(testCase),
                "file-name-errors" => ExecutePathErrors(
                    path => FileUtils.GetFileName(path),
                    definition.Inputs),
                "file-extension" => FileUtils.GetFileExtension(definition.Path),
                "file-extension-errors" => ExecutePathErrors(FileUtils.GetFileExtension, definition.Inputs),
                "language-name" => FileUtils.GetLanguageNameForFile(definition.Path),
                "markdown-code-blocks" => ExecuteMarkdownCodeBlocks(testCase, definition),
                "read-source" => ExecuteReadSource(testCase, definition),
                "read-text" => await ExecuteReadTextAsync(testCase, definition, fixture),
                "read-invalid-utf8" => ExecuteReadInvalidUtf8(testCase, definition, fixture),
                "read-missing" => await ExecuteReadMissingAsync(testCase, definition, fixture),
                "write-text" => await ExecuteWriteTextAsync(testCase, definition, fixture),
                "detect-encoding" => ExecuteDetectEncoding(testCase, definition, fixture),
                "process-git-primitives" => ExecuteProcessGitPrimitives(testCase, definition),
                "run-dotnet" => await ExecuteRunDotnetAsync(definition, fixture),
                "run-output-verbatim" =>
                    await ExecuteRunOutputVerbatimAsync(testCase),
                "run-quoted-shell" => await ExecuteRunQuotedShellAsync(testCase),
                "run-timeout" => await ExecuteRunTimeoutAsync(testCase),
                "scenario-content-enforcement" =>
                    ExecuteScenarioContentEnforcement(),
                "scenario-files" => ExecuteScenarioFiles(
                    testCase,
                    definition),
                "scenario-files-unsafe" =>
                    TestUtils.CaptureExceptionInAction(() =>
                        MaterializeScenarioFiles(testCase)),
                "command-available" =>
                    await ExecuteCommandAvailableAsync(definition.Command),
                _ => throw new InvalidDataException(
                    $"Unsupported utility scenario operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Observes native System.IO mirroring and target containment without requiring source files.
        /// </summary>
        private string ExecuteMirrorPaths(MarkdownScenarioCase testCase)
        {
            var inputs = testCase.DeserializeInput<List<MirrorPathInput>>("mirror paths");
            var root = Path.GetPathRoot(CreateTempDirectory());
            var output = new StringBuilder();
            bool repeatable = true;
            foreach (var input in inputs) {
                string Resolve(string path) => path.Replace("$ROOT$", root, StringComparison.Ordinal);
                var target = Resolve(input.TargetRoot);
                var mirrored = PathUtils.GetMirroredPath(
                    Resolve(input.InputPath), target, Resolve(input.MirrorRoot), input.KeepLeaf);
                repeatable &= mirrored == PathUtils.GetMirroredPath(
                    Resolve(input.InputPath), target, Resolve(input.MirrorRoot), input.KeepLeaf);
                var relative = Path.GetRelativePath(target, mirrored);
                var contained = !Path.IsPathRooted(relative) && relative != ".."
                    && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
                output.AppendLine($"{input.Label}: {PathUtils.NormalizePathToUnixStyle(relative)}; contained={contained}");
            }
            output.AppendLine($"Repeatable={repeatable}");
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// One authored mirror-path operation, using $ROOT$ for the current platform's volume root.
        /// </summary>
        private sealed record MirrorPathInput(
            string Label, string InputPath, string TargetRoot, string MirrorRoot, bool KeepLeaf);

        /// <summary>
        /// Verifies stale metadata diagnostics and update-mode pruning on private Markdown copies.
        /// </summary>
        private string ExecuteScenarioContentEnforcement()
        {
            var directory = CreateTempDirectory();
            var unknownPath = Path.Combine(directory, "unknown.md");
            FileUtils.WriteFile(unknownPath, """
                # Unknown
                ## scenario
                ```json
                {
                  "mappedName": "known",
                  "fixtureSeed": "seed",
                  "requires": {},
                  "skip": {},
                  "stale": true
                }
                ```
                """);
            var unknown = ScenarioDocument.Load(unknownPath)[0];
            _ = unknown.Deserialize<ScenarioContentDefinition>();
            var unknownError = CaptureMessage(unknown.VerifyAuthoredContentConsumed);
            var unknownReportError = CaptureMessage(() =>
                unknown.ConsumeProperties(["missing"]));
            var duplicateReportError = CaptureMessage(() =>
                unknown.ConsumeProperties(["mappedName", "mappedName"]));
            var localPath = Path.Combine(directory, "local.md");
            FileUtils.WriteFile(localPath, """
                # Local
                ## scenario
                ```json
                {
                  "mappedName": "known"
                }
                ```
                ## stale local
                ```text
                remove me
                ```
                """);
            var local = ScenarioDocument.Load(localPath)[0];
            _ = local.Deserialize<ScenarioContentDefinition>();
            var localError = CaptureMessage(local.VerifyAuthoredContentConsumed);
            var updatePath = Path.Combine(directory, "update.md");
            FileUtils.WriteFile(updatePath, """
                # Shared files
                ## shared all
                ```text
                all
                ```
                ## shared promoted
                ```text
                promoted
                ```
                ## shared stale
                ```text
                stale
                ```
                # Alpha
                ## scenario
                ```json
                {
                  "mappedName": "alpha",
                  "staleProperty": true
                }
                ```
                ## local keep
                ```text
                keep
                ```
                ## local stale
                ```text
                stale
                ```
                ## expected
                ```text
                alpha
                ```
                # Beta
                ## scenario
                ```json
                {
                  "MAPPEDNAME": "beta"
                }
                ```
                ## expected
                ```text
                beta
                ```
                """);
            var updateCases = ScenarioDocument.Load(updatePath);
            var alpha = updateCases[0];
            var beta = updateCases[1];
            _ = alpha.Deserialize<ScenarioContentDefinition>();
            _ = beta.Deserialize<ScenarioContentDefinition>();
            _ = alpha.RequireInput("shared all");
            _ = beta.RequireInput("shared all");
            _ = alpha.RequireInput("shared promoted");
            _ = alpha.RequireInput("local keep");
            alpha.ExecutionCompleted = true;
            beta.ExecutionCompleted = true;
            ScenarioDocument.PruneUnusedContent(updateCases);
            var updated = FileUtils.ReadFile(updatePath);
            var alphaStart = updated.IndexOf("# Alpha", StringComparison.Ordinal);
            var betaStart = updated.IndexOf("# Beta", StringComparison.Ordinal);
            var alphaSection = updated[alphaStart..betaStart];
            var betaSection = updated[betaStart..];
            var partialPath = Path.Combine(directory, "partial.md");
            FileUtils.WriteFile(partialPath, """
                # Shared files
                ## shared partial
                ```text
                preserve for unexecuted beta
                ```
                # Alpha
                ## scenario
                ```json
                {
                  "mappedName": "alpha",
                  "staleProperty": true
                }
                ```
                ## local stale
                ```text
                remove me
                ```
                # Beta
                ## scenario
                ```json
                {
                  "mappedName": "beta",
                  "unexecutedProperty": true
                }
                ```
                ## unexecuted local
                ```text
                preserve me
                ```
                """);
            var partialCases = ScenarioDocument.Load(partialPath);
            var partialAlpha = partialCases[0];
            _ = partialAlpha.Deserialize<ScenarioContentDefinition>();
            partialAlpha.ExecutionCompleted = true;
            ScenarioDocument.PruneUnusedContent([partialAlpha]);
            var partial = FileUtils.ReadFile(partialPath);
            var partialAlphaStart = partial.IndexOf("# Alpha", StringComparison.Ordinal);
            var partialBetaStart = partial.IndexOf("# Beta", StringComparison.Ordinal);
            var partialAlphaSection = partial[partialAlphaStart..partialBetaStart];
            var partialBetaSection = partial[partialBetaStart..];
            var concurrentPath = Path.Combine(directory, "concurrent.md");
            FileUtils.WriteFile(concurrentPath, """
                # Alpha
                ## scenario
                ```json
                {
                  "mappedName": "alpha",
                  "alphaStale": true
                }
                ```
                # Beta
                ## scenario
                ```json
                {
                  "mappedName": "beta",
                  "betaStale": true
                }
                ```
                """);
            var concurrentAlpha = ScenarioDocument.Load(concurrentPath)[0];
            var concurrentBeta = ScenarioDocument.Load(concurrentPath)[1];
            _ = concurrentAlpha.Deserialize<ScenarioContentDefinition>();
            _ = concurrentBeta.Deserialize<ScenarioContentDefinition>();
            concurrentAlpha.ExecutionCompleted = true;
            concurrentBeta.ExecutionCompleted = true;
            Parallel.Invoke(
                () => ScenarioDocument.PruneUnusedContent([concurrentAlpha]),
                () => ScenarioDocument.PruneUnusedContent([concurrentBeta]));
            var concurrent = FileUtils.ReadFile(concurrentPath);
            var concurrentCases = ScenarioDocument.Load(concurrentPath);
            return $"""
                Unknown: {unknownError}
                UnknownReport: {unknownReportError}
                DuplicateReport: {duplicateReportError}
                Local: {localError}
                SharedAllRetained: {updated[..alphaStart].Contains("## shared all", StringComparison.Ordinal)}
                SharedPromotedToConsumer: {alphaSection.Contains("## shared promoted", StringComparison.Ordinal)}
                SharedNotPromotedToNonconsumer: {!betaSection.Contains("## shared promoted", StringComparison.Ordinal)}
                SharedStaleRemoved: {!updated.Contains("## shared stale", StringComparison.Ordinal)}
                LocalKeepRetained: {alphaSection.Contains("## local keep", StringComparison.Ordinal)}
                LocalStaleRemoved: {!updated.Contains("## local stale", StringComparison.Ordinal)}
                PropertyStaleRemoved: {!updated.Contains("staleProperty", StringComparison.Ordinal)}
                CaseInsensitiveMappedPropertyRetained: {betaSection.Contains("\"MAPPEDNAME\"", StringComparison.Ordinal)}
                PartialSharedRemovedFromExecutedNonconsumer: {!partialAlphaSection.Contains("## shared partial", StringComparison.Ordinal)}
                PartialSharedPreservedForUnexecutedCase: {partialBetaSection.Contains("## shared partial", StringComparison.Ordinal)}
                PartialLocalStaleRemoved: {!partialAlphaSection.Contains("## local stale", StringComparison.Ordinal)}
                PartialPropertyStaleRemoved: {!partialAlphaSection.Contains("staleProperty", StringComparison.Ordinal)}
                PartialUnexecutedLocalPreserved: {partialBetaSection.Contains("## unexecuted local", StringComparison.Ordinal)}
                PartialUnexecutedPropertyPreserved: {partialBetaSection.Contains("unexecutedProperty", StringComparison.Ordinal)}
                ConcurrentUpdatesRetained: {!concurrent.Contains("alphaStale", StringComparison.Ordinal) && !concurrent.Contains("betaStale", StringComparison.Ordinal)}
                ConcurrentDocumentValid: {concurrentCases.Count == 2}
                ConcurrentAtomicTempCleaned: {!File.Exists($"{concurrentPath}.compose-tmp")}
                """;
        }

        /// <summary>
        /// Captures one exception message for stable scenario-infrastructure assertions.
        /// </summary>
        private static string CaptureMessage(Action action)
        {
            try {
                action();
                return "<none>";
            }
            catch (Exception exception) {
                return exception.Message;
            }
        }

        /// <summary>
        /// Checks one command while recording its test-launched probe process.
        /// </summary>
        private static async Task<string> ExecuteCommandAvailableAsync(string command)
        {
            TestRunDiagnostics.RecordProcess("command-probe");
            return $"IsAvailable: {await ProcessUtils.IsCommandAvailableAsync(command)}";
        }

        /// <summary>
        /// Materializes and reads one collocated scenario file.
        /// </summary>
        private string ExecuteScenarioFiles(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition)
        {
            var root = MaterializeScenarioFiles(testCase);
            var path = GetScenarioFilePath(testCase, definition.Path);
            return $"""
                RootIsPrivate: {PathUtils.IsUnderDirectory(path, root)}
                Exists: {File.Exists(path)}
                Content: {FileUtils.ReadFile(path)}
                """;
        }

        /// <summary>
        /// Executes shell parsing and Git command classification primitives.
        /// </summary>
        private static string ExecuteProcessGitPrimitives(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition)
        {
            var input = testCase.DeserializeInput<ProcessGitPrimitivesInput>(
                "process inputs");
            var results = new StringBuilder();
            results.AppendLine(
                $"UnixCommand={ProcessUtils.NormalizeCommandName(input.UnixCommand)}");
            results.AppendLine(
                $"WindowsCommand={ProcessUtils.NormalizeCommandName(
                    input.WindowsCommand)}");
            results.AppendLine(
                $"GroupedCommand={ProcessUtils.NormalizeCommandName(input.GroupedCommand)}");
            results.AppendLine(
                $"EnvironmentAssignment=" +
                $"{ProcessUtils.IsEnvironmentAssignment(input.EnvironmentAssignment)}/" +
                $"{ProcessUtils.IsEnvironmentAssignment(input.NonEnvironmentAssignment)}");
            results.AppendLine(
                $"UnixShortOption={ProcessUtils.HasUnixShortOption(input.ShortOption, input.Option)}/" +
                $"{ProcessUtils.HasUnixShortOption(input.LongOption, input.Option)}");
            var tokens = ProcessUtils.TokenizeShellSegment(
                input.TokenizeCommand);
            results.AppendLine($"Tokens={string.Join("|", tokens)}");
            var segments = ProcessUtils.SplitShellSegments(
                input.SegmentedCommand);
            results.AppendLine($"Segments={string.Join(" || ", segments)}");
            var pipelineOnly = ProcessUtils.SplitShellSegments(
                input.PipelineCommand,
                includeSequenceOperators: false);
            results.AppendLine(
                $"PipelineOnly={string.Join(" || ", pipelineOnly)}");
            foreach (var command in definition.Commands) {
                var commandTokens = ProcessUtils.TokenizeShellSegment(command);
                var hasSubcommand = GitCommandClassifier.TryGetSubcommand(
                    commandTokens,
                    out _,
                    out var subcommand);
                results.AppendLine(
                    $"{command}: Subcommand={hasSubcommand}:" +
                    $"{subcommand ?? "none"},ReadOnly=" +
                    $"{GitCommandClassifier.IsReadOnlyCommand(commandTokens)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Runs dotnet directly or through the platform shell.
        /// </summary>
        private async Task<string> ExecuteRunDotnetAsync(
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            string shellPath = null;
            Func<string, string> shellArgsFormat = null;
            if (definition.Shell) {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                    shellPath = fixture.WindowsShell;
                    shellArgsFormat = command => fixture.WindowsCommandFormat.Replace(
                        "{command}",
                        command,
                        StringComparison.Ordinal);
                }
                else {
                    shellPath = fixture.UnixShell;
                    shellArgsFormat = command => fixture.UnixCommandFormat.Replace(
                        "{command}",
                        command,
                        StringComparison.Ordinal);
                }
            }
            var options = new ProcessUtils.ProcessOptions {
                CommandName = definition.Command,
                Arguments = [.. definition.Arguments],
                ShellPath = shellPath,
                ShellArgsFormat = shellArgsFormat,
                Timeout = TimeSpan.FromMilliseconds(definition.TimeoutMs),
                FailOnNonZeroExit = true
            };
            TestRunDiagnostics.RecordProcess(shellPath ?? "dotnet");
            var result = await ProcessUtils.RunAsync(options, logger);
            return $"""
                ExitCode: {result.ExitCode}
                HasOutput: {!string.IsNullOrWhiteSpace(result.Output)}
                HasErrorOutput: {!string.IsNullOrWhiteSpace(result.ErrorOutput)}
                VersionFormat: {DotnetVersionRegex().IsMatch(result.Output.Trim())}
                """;
        }

        /// <summary>
        /// Runs one quoted command through direct shell arguments.
        /// </summary>
        private async Task<string> ExecuteRunQuotedShellAsync(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ShellProcessInput>("shell process");
            string shell;
            string[] shellArguments;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                shell = input.WindowsShell;
                shellArguments = [.. input.WindowsArguments];
            }
            else {
                shell = input.UnixShell;
                shellArguments = [.. input.UnixArguments];
            }
            TestRunDiagnostics.RecordProcess(shell);
            var result = await ProcessUtils.RunAsync(
                new ProcessUtils.ProcessOptions {
                    ShellPath = shell,
                    ShellArguments = shellArguments,
                    Timeout = TimeSpan.FromMilliseconds(input.TimeoutMs),
                    FailOnNonZeroExit = true
                },
                logger);
            return $"""
                ExitCode: {result.ExitCode}
                ContainsQuotedText: {result.Output.Contains(
                    input.ExpectedText,
                    StringComparison.Ordinal)}
                HasShellQuoteError: {result.ErrorOutput.Contains(
                    input.ErrorText,
                    StringComparison.OrdinalIgnoreCase)}
                """;
        }

        /// <summary>
        /// Compares verbatim and default process output capture.
        /// </summary>
        private async Task<string> ExecuteRunOutputVerbatimAsync(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ShellProcessInput>("capture process");
            string shell;
            string[] shellArguments;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                shell = input.WindowsShell;
                shellArguments = [.. input.WindowsArguments];
            }
            else {
                shell = input.UnixShell;
                shellArguments = [.. input.UnixArguments];
            }
            var defaultOptions = new ProcessUtils.ProcessOptions {
                ShellPath = shell,
                ShellArguments = shellArguments,
                Timeout = TimeSpan.FromMilliseconds(input.TimeoutMs),
                FailOnNonZeroExit = true
            };
            TestRunDiagnostics.RecordProcess(shell);
            var verbatim = await ProcessUtils.RunAsync(
                defaultOptions with { CaptureOutputVerbatim = true },
                logger);
            TestRunDiagnostics.RecordProcess(shell);
            var trimmed = await ProcessUtils.RunAsync(defaultOptions, logger);
            return $"""
                VerbatimOutput: {JsonSerializer.Serialize(verbatim.Output)}
                DefaultOutput: {JsonSerializer.Serialize(trimmed.Output)}
                """;
        }

        /// <summary>
        /// Runs one command that must time out with a null logger.
        /// </summary>
        private static async Task<string> ExecuteRunTimeoutAsync(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<ShellProcessInput>("timeout process");
            string shell;
            string[] shellArguments;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                shell = input.WindowsShell;
                shellArguments = [.. input.WindowsArguments];
            }
            else {
                shell = input.UnixShell;
                shellArguments = [.. input.UnixArguments];
            }
            string exceptionType;
            string messageContainsLogger;
            try {
                TestRunDiagnostics.RecordProcess(shell);
                await ProcessUtils.RunAsync(
                    new ProcessUtils.ProcessOptions {
                        ShellPath = shell,
                        ShellArguments = shellArguments,
                        Timeout = TimeSpan.FromMilliseconds(input.TimeoutMs)
                    },
                    logger: null);
                exceptionType = "none";
                messageContainsLogger = "false";
            }
            catch (Exception exception) {
                exceptionType = exception.GetType().Name;
                messageContainsLogger = exception.Message.Contains(
                    input.ErrorText,
                    StringComparison.OrdinalIgnoreCase)
                    .ToString()
                    .ToLowerInvariant();
            }
            return $"""
                ExceptionType: {exceptionType}
                MessageContainsLogger: {messageContainsLogger}
                """;
        }

        /// <summary>
        /// Reads one checked-in source fixture.
        /// </summary>
        private string ExecuteReadSource(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition)
        {
            var path = GetScenarioFilePath(
                testCase,
                definition.SourcePath);
            return $"IsEmpty: {string.IsNullOrWhiteSpace(FileUtils.ReadFile(path))}";
        }

        /// <summary>
        /// Writes and reads text with one authored encoding.
        /// </summary>
        private async Task<string> ExecuteReadTextAsync(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            var directory = CreateTempDirectory();
            var relativePath = NormalizeScenarioFilePath(
                fixture.ReadTextFile,
                testCase.Title);
            var path = Path.Combine(
                directory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathUtils.IsUnderDirectory(path, directory)) {
                throw new InvalidDataException(
                    $"Read-text path `{fixture.ReadTextFile}` escapes its temporary directory.");
            }
            var encoding = CreateEncoding(definition.Encoding, definition.WithBom);
            if (definition.Async) {
                await File.WriteAllTextAsync(path, definition.Text, encoding);
                return await FileUtils.ReadFileAsync(path);
            }
            File.WriteAllText(path, definition.Text, encoding);
            return FileUtils.ReadFile(
                path,
                string.Equals(
                    definition.Encoding,
                    "utf8-bom",
                    StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        definition.Encoding,
                        "utf16",
                        StringComparison.OrdinalIgnoreCase)
                    ? null
                    : encoding);
        }

        /// <summary>
        /// Reads invalid strict UTF-8 and captures the failure.
        /// </summary>
        private string ExecuteReadInvalidUtf8(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            var directory = CreateTempDirectory();
            var relativePath = NormalizeScenarioFilePath(
                fixture.InvalidUtf8File,
                testCase.Title);
            var path = Path.Combine(
                directory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathUtils.IsUnderDirectory(path, directory)) {
                throw new InvalidDataException(
                    $"Invalid UTF-8 path `{fixture.InvalidUtf8File}` escapes its temporary directory.");
            }
            File.WriteAllBytes(path, [.. definition.Bytes]);
            return TestUtils.CaptureExceptionInAction(() =>
                FileUtils.ReadFile(path, utf8Strict: true));
        }

        /// <summary>
        /// Reads a missing file and captures the failure.
        /// </summary>
        private async Task<string> ExecuteReadMissingAsync(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            var directory = CreateTempDirectory();
            var relativePath = NormalizeScenarioFilePath(
                fixture.MissingFile,
                testCase.Title);
            var path = Path.Combine(
                directory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathUtils.IsUnderDirectory(path, directory)) {
                throw new InvalidDataException(
                    $"Missing-file path `{fixture.MissingFile}` escapes its temporary directory.");
            }
            return definition.Async
                ? await TestUtils.CaptureExceptionInActionAsync(async () =>
                    await FileUtils.ReadFileAsync(path))
                : TestUtils.CaptureExceptionInAction(() =>
                    FileUtils.ReadFile(path));
        }

        /// <summary>
        /// Writes and reads one authored text payload.
        /// </summary>
        private async Task<string> ExecuteWriteTextAsync(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            var directory = CreateTempDirectory();
            var relativeFile = NormalizeScenarioFilePath(
                fixture.WriteTextFile,
                testCase.Title);
            var relativePath = definition.CreateDirectory
                ? $"{NormalizeScenarioFilePath(fixture.NestedDirectory, testCase.Title)}/{relativeFile}"
                : relativeFile;
            var path = Path.Combine(
                directory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathUtils.IsUnderDirectory(path, directory)) {
                throw new InvalidDataException(
                    $"Write-text path `{relativePath}` escapes its temporary directory.");
            }
            if (definition.Async) {
                await FileUtils.WriteFileAsync(path, definition.Text);
            }
            else {
                FileUtils.WriteFile(path, definition.Text);
            }
            var content = definition.Async
                ? await FileUtils.ReadFileAsync(path)
                : FileUtils.ReadFile(path);
            if (!definition.ObservePaths) return content;
            return $"""
                DirExists: {Directory.Exists(Path.GetDirectoryName(path))}
                FileExists: {File.Exists(path)}
                Content: {content}
                """;
        }

        /// <summary>
        /// Detects one authored file encoding.
        /// </summary>
        private string ExecuteDetectEncoding(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition,
            UtilityFixture fixture)
        {
            var directory = CreateTempDirectory();
            var relativePath = NormalizeScenarioFilePath(
                fixture.DetectEncodingFile,
                testCase.Title);
            var path = Path.Combine(
                directory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!PathUtils.IsUnderDirectory(path, directory)) {
                throw new InvalidDataException(
                    $"Encoding path `{fixture.DetectEncodingFile}` escapes its temporary directory.");
            }
            if (definition.Bytes is { Count: > 0 }) {
                File.WriteAllBytes(path, [.. definition.Bytes]);
            }
            else {
                File.WriteAllText(
                    path,
                    definition.Text,
                    CreateEncoding(definition.Encoding, definition.WithBom));
            }
            var detected = FileUtils.DetectFileEncoding(path);
            if (!definition.ObserveBom) return detected.WebName;
            return $"""
                IsRightType: {detected.GetType() == typeof(UTF8Encoding)}
                IsBOMPresent: {detected.GetPreamble().Length > 0}
                """;
        }

        /// <summary>
        /// Creates one supported authored text encoding.
        /// </summary>
        private static Encoding CreateEncoding(string name, bool withBom)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return name?.Trim().ToLowerInvariant() switch {
                "utf8" or "utf8-bom" => new UTF8Encoding(withBom),
                "utf16" => Encoding.Unicode,
                "windows-1252" => Encoding.GetEncoding("Windows-1252"),
                "iso-8859-1" => Encoding.GetEncoding("ISO-8859-1"),
                _ => throw new InvalidDataException($"Unsupported authored encoding `{name}`.")
            };
        }

        /// <summary>
        /// Executes authored binary detection inputs.
        /// </summary>
        private static string ExecuteBinaryDetection(UtilityScenarioDefinition definition)
        {
            var results = new StringBuilder();
            foreach (var input in definition.Inputs) {
                var data = input.Bytes is not null
                    ? [.. input.Bytes]
                    : input.Text is not null
                        ? Encoding.UTF8.GetBytes(input.Text)
                        : null;
                results.AppendLine($"{input.Label}: {DataUtils.IsBinary(data)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes authored file-name projections.
        /// </summary>
        private static string ExecuteFileNames(UtilityScenarioDefinition definition)
        {
            var results = new StringBuilder();
            foreach (var input in definition.Inputs) {
                var path = input.Combine
                    ? Path.Combine([.. input.PathSegments])
                    : input.Value;
                results.AppendLine(
                    $"{input.Label}: {FileUtils.GetFileName(path, definition.IncludeExtension)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes authored invalid-path cases.
        /// </summary>
        private static string ExecutePathErrors(
            Func<string, string> operation,
            IReadOnlyList<UtilityScenarioInput> inputs)
        {
            var results = new StringBuilder();
            foreach (var input in inputs) {
                results.AppendLine($"{input.Label}:");
                results.AppendLine(
                    $"  {TestUtils.CaptureExceptionInAction(() => operation(input.Value))}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes authored Markdown code-block parsing.
        /// </summary>
        private static string ExecuteMarkdownCodeBlocks(
            MarkdownScenarioCase testCase,
            UtilityScenarioDefinition definition)
        {
            var input = testCase.RequireInput("markdown").Text;
            var blocks = StringUtils.ParseCodeBlocksFromMarkdownText(input);
            var results = new StringBuilder();
            results.AppendLine($"Count: {blocks.Count}");
            for (int index = 0; index < definition.Contains.Count; index++) {
                results.AppendLine(
                    $"Block{index}Contains: {blocks[index].Contains(
                        definition.Contains[index],
                        StringComparison.Ordinal)}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Typed definition used to verify exact top-level JSON member mapping.
        /// </summary>
        private sealed record ScenarioContentDefinition
        {
            /// <summary>
            /// Gets the authored name through its explicit JSON property contract.
            /// </summary>
            [JsonPropertyName("mappedName")]
            public string Name { get; init; }
        }

        /// <summary>
        /// Authored common utility scenario definition.
        /// </summary>
        private sealed record UtilityScenarioDefinition
        {
            /// <summary>
            /// Gets the operation name.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets ordered operation inputs.
            /// </summary>
            public List<UtilityScenarioInput> Inputs { get; init; } = [];
            /// <summary>
            /// Gets whether file extensions are included.
            /// </summary>
            public bool IncludeExtension { get; init; }
            /// <summary>
            /// Gets a single path input.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets an optional checked-in source fixture path.
            /// </summary>
            public string SourcePath { get; init; }
            /// <summary>
            /// Gets Markdown source text.
            /// </summary>
            public string Text { get; init; }
            /// <summary>
            /// Gets expected code-block fragments.
            /// </summary>
            public List<string> Contains { get; init; } = [];
            /// <summary>
            /// Gets a text encoding name.
            /// </summary>
            public string Encoding { get; init; }
            /// <summary>
            /// Gets optional raw file bytes.
            /// </summary>
            public List<byte> Bytes { get; init; } = [];
            /// <summary>
            /// Gets whether the operation uses asynchronous I/O.
            /// </summary>
            public bool Async { get; init; }
            /// <summary>
            /// Gets whether an encoded file includes a byte-order mark.
            /// </summary>
            public bool WithBom { get; init; }
            /// <summary>
            /// Gets whether write operations create a nested directory.
            /// </summary>
            public bool CreateDirectory { get; init; }
            /// <summary>
            /// Gets whether write-path observations are included.
            /// </summary>
            public bool ObservePaths { get; init; }
            /// <summary>
            /// Gets whether detected byte-order-mark details are included.
            /// </summary>
            public bool ObserveBom { get; init; }
            /// <summary>
            /// Gets authored shell commands.
            /// </summary>
            public List<string> Commands { get; init; } = [];
            /// <summary>
            /// Gets one command name.
            /// </summary>
            public string Command { get; init; }
            /// <summary>
            /// Gets whether a process runs through the platform shell.
            /// </summary>
            public bool Shell { get; init; }
            /// <summary>
            /// Gets authored process arguments.
            /// </summary>
            public List<string> Arguments { get; init; } = [];
            /// <summary>
            /// Gets an authored process timeout.
            /// </summary>
            public int TimeoutMs { get; init; }
        }

        /// <summary>
        /// One authored common utility input.
        /// </summary>
        private sealed record UtilityScenarioInput
        {
            /// <summary>
            /// Gets the stable output label.
            /// </summary>
            public string Label { get; init; }
            /// <summary>
            /// Gets a scalar input value.
            /// </summary>
            public string Value { get; init; }
            /// <summary>
            /// Gets optional text converted to UTF-8 bytes.
            /// </summary>
            public string Text { get; init; }
            /// <summary>
            /// Gets optional raw bytes.
            /// </summary>
            public List<byte> Bytes { get; init; }
            /// <summary>
            /// Gets whether path segments should be combined.
            /// </summary>
            public bool Combine { get; init; }
            /// <summary>
            /// Gets path segments to combine.
            /// </summary>
            public List<string> PathSegments { get; init; } = [];
        }

        /// <summary>
        /// Authored process parsing and Git command classification inputs.
        /// </summary>
        private sealed record ProcessGitPrimitivesInput
        {
            /// <summary>
            /// Gets a Unix command path.
            /// </summary>
            public string UnixCommand { get; init; }
            /// <summary>
            /// Gets a Windows command path.
            /// </summary>
            public string WindowsCommand { get; init; }
            /// <summary>
            /// Gets a grouped shell command.
            /// </summary>
            public string GroupedCommand { get; init; }
            /// <summary>
            /// Gets an environment assignment token.
            /// </summary>
            public string EnvironmentAssignment { get; init; }
            /// <summary>
            /// Gets a token that is not an environment assignment.
            /// </summary>
            public string NonEnvironmentAssignment { get; init; }
            /// <summary>
            /// Gets a short command option.
            /// </summary>
            public string ShortOption { get; init; }
            /// <summary>
            /// Gets a long command option.
            /// </summary>
            public string LongOption { get; init; }
            /// <summary>
            /// Gets the short option character to locate.
            /// </summary>
            public char Option { get; init; }
            /// <summary>
            /// Gets the command to tokenize.
            /// </summary>
            public string TokenizeCommand { get; init; }
            /// <summary>
            /// Gets the command containing shell segments.
            /// </summary>
            public string SegmentedCommand { get; init; }
            /// <summary>
            /// Gets the pipeline command to split.
            /// </summary>
            public string PipelineCommand { get; init; }
        }

        /// <summary>
        /// Authored platform-specific shell process inputs.
        /// </summary>
        private sealed record ShellProcessInput
        {
            /// <summary>
            /// Gets the Windows shell executable.
            /// </summary>
            public string WindowsShell { get; init; }
            /// <summary>
            /// Gets the Windows shell arguments.
            /// </summary>
            public List<string> WindowsArguments { get; init; } = [];
            /// <summary>
            /// Gets the Unix shell executable.
            /// </summary>
            public string UnixShell { get; init; }
            /// <summary>
            /// Gets the Unix shell arguments.
            /// </summary>
            public List<string> UnixArguments { get; init; } = [];
            /// <summary>
            /// Gets the process timeout in milliseconds.
            /// </summary>
            public int TimeoutMs { get; init; }
            /// <summary>
            /// Gets expected standard-output text.
            /// </summary>
            public string ExpectedText { get; init; }
            /// <summary>
            /// Gets text used to detect a shell error.
            /// </summary>
            public string ErrorText { get; init; }
        }

        /// <summary>
        /// Shared authored common utility fixture.
        /// </summary>
        /// <param name="ReadTextFile">The read-text fixture file name.</param>
        /// <param name="InvalidUtf8File">The invalid UTF-8 fixture file name.</param>
        /// <param name="MissingFile">The missing fixture file name.</param>
        /// <param name="WriteTextFile">The write-text fixture file name.</param>
        /// <param name="NestedDirectory">The nested fixture directory name.</param>
        /// <param name="DetectEncodingFile">The encoding detection fixture file name.</param>
        /// <param name="WindowsShell">The Windows shell executable.</param>
        /// <param name="UnixShell">The Unix shell executable.</param>
        /// <param name="WindowsCommandFormat">The Windows shell command format.</param>
        /// <param name="UnixCommandFormat">The Unix shell command format.</param>
        private sealed record UtilityFixture(
            string ReadTextFile,
            string InvalidUtf8File,
            string MissingFile,
            string WriteTextFile,
            string NestedDirectory,
            string DetectEncodingFile,
            string WindowsShell,
            string UnixShell,
            string WindowsCommandFormat,
            string UnixCommandFormat);
    }
}
