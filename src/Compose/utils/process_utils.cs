////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      process_utils.cs
//
//  Abstract:
//      Process utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing process operations for Compose.
    /// </summary>
    public static partial class ProcessUtils
    {
        /// <summary>
        /// Result of a process execution.
        /// </summary>
        public record ProcessResult
        {
            /// <summary>
            /// The exit code returned by the process.
            /// </summary>
            /// <remarks>
            /// This value is typically 0 for success and non-zero for errors.
            /// </remarks>
            public int ExitCode { get; init; }

            /// <summary>
            /// The standard output returned by the process, if any.
            /// </summary>
            public string Output { get; init; }

            /// <summary>
            /// The standard error output returned by the process, if any.
            /// </summary>
            public string ErrorOutput { get; init; }
        }

        /// <summary>
        /// Configuration options for how a process is started.
        /// </summary>
        public record ProcessOptions
        {
            /// <summary>
            /// The command or executable to run (e.g. "git", "dotnet").
            /// </summary>
            /// <remarks>
            /// Ignored if <see cref="ShellPath"/> is non-null.
            /// </remarks>
            public string CommandName { get; init; } = "";

            /// <summary>
            /// Arguments to pass to the command when invoking directly.
            /// </summary>
            /// <remarks>
            /// Ignored if <see cref="ShellPath"/> is non-null.
            /// </remarks>
            public string[] Arguments { get; init; } = [];

            /// <summary>
            /// Path to the shell executable (e.g. "/bin/bash", "cmd.exe", "pwsh").
            /// </summary>
            /// <remarks>
            /// If non-null, <see cref="ShellArgsFormat"/> will be used to build the arguments.
            /// </remarks>
            public string ShellPath { get; init; }

            /// <summary>
            /// Function that formats the raw command string for <see cref="ProcessStartInfo.Arguments"/>.
            /// </summary>
            /// <remarks>
            /// Only used when <see cref="ShellPath"/> is non-null and <see cref="ShellArguments"/> is empty.
            /// Use this for shells such as cmd.exe whose command payload cannot be represented safely through
            /// normal process argument quoting.
            /// </remarks>
            public Func<string, string> ShellArgsFormat { get; init; }

            /// <summary>
            /// Arguments to pass directly to the configured shell executable.
            /// </summary>
            /// <remarks>
            /// Preferred when the shell accepts normal process argument quoting, such as bash -lc.
            /// </remarks>
            public string[] ShellArguments { get; init; } = [];

            /// <summary>
            /// Working directory for the process.
            /// </summary>
            public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

            /// <summary>
            /// Replaces the inherited environment when specified.
            /// </summary>
            public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; }

            /// <summary>
            /// Maximum time to allow the process to run. Null for no timeout.
            /// </summary>
            public TimeSpan? Timeout { get; init; }

            /// <summary>
            /// Cancellation token for the process execution.
            /// </summary>
            public CancellationToken CancellationToken { get; init; }

            /// <summary>
            /// Captures stdout without changing line endings or whitespace; stdout logging is deferred until exit.
            /// </summary>
            public bool CaptureOutputVerbatim { get; init; }

            /// <summary>
            /// If true, a non-zero exit code will throw an <see cref="InvalidOperationException"/>.
            /// </summary>
            public bool FailOnNonZeroExit { get; init; } = false;

            /// <summary>
            /// Log level to use for streaming output to the logger during process execution.
            /// </summary>
            /// <remarks>
            /// Set to <see cref="LogLevel.None"/> to disable streaming output.
            /// </remarks>
            public LogLevel StreamLogLevel { get; init; } = LogLevel.None;

            /// <summary>
            /// If true, error output during process execution will be streamed to the logger.
            /// </summary>
            public bool StreamErrorOutput { get; init; } = false;
        }

        /// <summary>
        /// Matches quoted or unquoted tokens within one shell command segment.
        /// </summary>
        [GeneratedRegex(@"(?:""[^""]*""|'[^']*'|[^\s]+)")]
        private static partial Regex ShellSegmentTokenRegex();

        /// <summary>
        /// Runs a process according to the specified options, capturing its stdout and stderr output.
        /// </summary>
        /// <param name="options">Configuration options for the process execution.</param>
        /// <param name="logger">Logger for recording errors or timeouts.</param>
        /// <returns>A <see cref="ProcessResult"/> containing the exit code, stdout and any stderr.</returns>
        /// <remarks>
        /// Supports shell invocation if <see cref="ProcessOptions.ShellPath"/> is set, or direct executable
        /// invocation otherwise.
        /// </remarks>
        public static async Task<ProcessResult> RunAsync(ProcessOptions options, ILogger logger)
        {
            logger ??= NullLogger.Instance;
            var psi = new ProcessStartInfo {
                WorkingDirectory = options.WorkingDirectory,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (options.EnvironmentVariables is { } environment) {
                psi.Environment.Clear();
                foreach (var variable in environment) {
                    psi.Environment[variable.Key] = variable.Value;
                }
            }
            // Decide whether to invoke via shell or directly.
            string fileName;
            string arguments;
            if (!string.IsNullOrWhiteSpace(options.ShellPath)
                && (options.ShellArguments.Length > 0 || options.ShellArgsFormat is not null)) {
                // Use the configured shell to run the raw command.
                fileName = options.ShellPath;
                if (options.ShellArguments.Length > 0) {
                    arguments = string.Join(" ", options.ShellArguments);
                    foreach (var arg in options.ShellArguments) {
                        psi.ArgumentList.Add(arg);
                    }
                }
                else {
                    var rawCommand = options.Arguments.Length == 0
                        ? options.CommandName
                        : $"{options.CommandName} {string.Join(" ", options.Arguments)}";
                    arguments = options.ShellArgsFormat(rawCommand);
                    psi.Arguments = arguments;
                }
            }
            else {
                // Invoke the executable directly without a shell.
                fileName = options.CommandName;
                arguments = string.Join(" ", options.Arguments);
                foreach (var arg in options.Arguments) {
                    psi.ArgumentList.Add(arg);
                }
            }
            psi.FileName = fileName;
            using var timeoutCts = options.Timeout.HasValue
                ? new CancellationTokenSource(options.Timeout.Value)
                : null;
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(
                options.CancellationToken,
                timeoutCts?.Token ?? CancellationToken.None);
            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var outputBuffer = new StringBuilder();
            var errorBuffer = new StringBuilder();
            bool processStarted = false;
            // Capture stdout and stderr logs.
            proc.OutputDataReceived += (_, e) => {
                if (e.Data is not null) {
                    outputBuffer.AppendLine(e.Data);
                    if (options.StreamLogLevel is not LogLevel.None) {
                        logger.Log(options.StreamLogLevel, "{Message}", e.Data);
                    }
                }
            };
            proc.ErrorDataReceived += (_, e) => {
                if (e.Data is not null) {
                    errorBuffer.AppendLine(e.Data);
                    if (options.StreamErrorOutput) {
                        logger.LogError("{Message}", e.Data);
                    }
                }
            };
            ProcessResult result;
            try {
                // Start the process and begin reading output/error.
                processStarted = proc.Start();
                if (!processStarted) {
                    throw new InvalidOperationException(
                        $"Failed to start process `{fileName} {arguments}`.");
                }
                var outputTask = options.CaptureOutputVerbatim
                    ? proc.StandardOutput.ReadToEndAsync(waitCts.Token)
                    : null;
                if (outputTask is null) {
                    proc.BeginOutputReadLine();
                }
                proc.BeginErrorReadLine();
                // Wait for the process to exit or for a cancellation.
                await proc.WaitForExitAsync(waitCts.Token);
                // Retrieve output and exit code.
                var output = outputTask is not null
                    ? await outputTask
                    : outputBuffer.ToString().TrimEnd();
                if (outputTask is not null && options.StreamLogLevel is not LogLevel.None) {
                    logger.Log(options.StreamLogLevel, "{Message}", output);
                }
                var errorOutput = errorBuffer.ToString().TrimEnd();
                var exitCode = proc.ExitCode;
                result = new ProcessResult {
                    ExitCode = exitCode,
                    Output = output,
                    ErrorOutput = errorOutput
                };
            }
            catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true) {
                KillProcessTree(proc);
                // Handle a timeout scenario.
                const string errorMsg = "Process `{FileName} {Arguments}` timed out after `{Timeout}`.";
                logger.LogError(errorMsg, fileName, arguments, options.Timeout);
                throw new TimeoutException($"Process `{fileName} {arguments}` timed out after `{options.Timeout}`.");
            }
            catch (OperationCanceledException) when (options.CancellationToken.IsCancellationRequested) {
                KillProcessTree(proc);
                throw;
            }
            catch (Exception ex) {
                KillProcessTree(proc);
                var action = processStarted ? "Process failed" : "Failed to start process";
                const string errorMsg = "{Action} `{FileName} {Arguments}`: {Message}";
                logger.LogError(errorMsg, action, fileName, arguments, ex.Message);
                throw new InvalidOperationException(
                    $"{action} `{fileName} {arguments}`: {ex.Message}",
                    ex);
            }
            // A completed command with a non-zero exit is an expected policy result, not a process-lifecycle failure.
            if (result.ExitCode != 0 && options.FailOnNonZeroExit) {
                var combined = string.IsNullOrEmpty(result.ErrorOutput)
                    ? result.Output
                    : $"{result.Output}\n{result.ErrorOutput}";
                const string errorMsg = "Command `{FileName} {Arguments}` failed with exit code `{ExitCode}`: {Output}";
                logger.LogError(errorMsg, fileName, arguments, result.ExitCode, combined);
                throw new InvalidOperationException(
                    $"Command `{fileName} {arguments}` failed with exit code `{result.ExitCode}`: {combined}");
            }
            return result;
        }

        /// <summary>
        /// Best-effort cleanup for a process abandoned by cancellation.
        /// </summary>
        private static void KillProcessTree(Process process)
        {
            try {
                if (process is { HasExited: false }) {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) {
                // The process may have exited between the check and the kill attempt.
            }
            catch (System.ComponentModel.Win32Exception) {
                // The OS may already have torn down the process tree.
            }
        }

        /// <summary>
        /// Starts a Windows process outside the current process job.
        /// </summary>
        public static Process StartWindowsBreakawayFromCurrentJob(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory = null)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                throw new PlatformNotSupportedException("Windows job breakaway process launch is only supported on Windows.");
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName, nameof(fileName));
            ArgumentNullException.ThrowIfNull(arguments, nameof(arguments));
            return WindowsProcess.StartBreakawayFromCurrentJob(fileName, arguments, workingDirectory ?? Environment.CurrentDirectory);
        }

        /// <summary>
        /// Opens the system terminal in a directory.
        /// </summary>
        public static void OpenTerminal(string directory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory, nameof(directory));
            if (!Directory.Exists(directory)) {
                throw new DirectoryNotFoundException($"Terminal working directory `{directory}` was not found.");
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
                RunDetached("osascript", [
                    "-e",
                    "tell application \"Terminal\" to activate",
                    "-e",
                    $"tell application \"Terminal\" to do script \"cd {EscapeAppleScriptString(QuotePosixShellArgument(directory))}\""
                ]);
                return;
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                RunDetached("cmd.exe", ["/c", "start", "", "/D", directory, "cmd.exe"]);
                return;
            }
            if (FindLinuxTerminal() is not { } terminal) {
                throw new InvalidOperationException("No supported Linux terminal launcher was found.");
            }
            RunDetached(terminal.Path, terminal.Arguments(directory));
        }

        /// <summary>
        /// Opens the system terminal in a directory and runs a command.
        /// </summary>
        public static void OpenTerminalAndRun(string directory, string command)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory, nameof(directory));
            ArgumentException.ThrowIfNullOrWhiteSpace(command, nameof(command));
            if (!Directory.Exists(directory)) {
                throw new DirectoryNotFoundException($"Terminal working directory `{directory}` was not found.");
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
                RunDetached("osascript", [
                    "-e",
                    "tell application \"Terminal\" to activate",
                    "-e",
                    $"tell application \"Terminal\" to do script \"cd {EscapeAppleScriptString(QuotePosixShellArgument(directory))} && {EscapeAppleScriptString(command)}\""
                ]);
                return;
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                RunDetached("cmd.exe", ["/c", "start", "", "/D", directory, "cmd.exe", "/k", command]);
                return;
            }
            if (FindLinuxTerminal() is not { } terminal) {
                throw new InvalidOperationException("No supported Linux terminal launcher was found.");
            }
            RunDetached(terminal.Path, terminal.CommandArguments(directory, command));
        }

        /// <summary>
        /// Copies text to the system clipboard using platform tools.
        /// </summary>
        public static void CopyTextToClipboard(string text)
        {
            ArgumentNullException.ThrowIfNull(text, nameof(text));
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
                RunClipboardProcess("pbcopy", [], text);
                return;
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                RunClipboardProcess("clip.exe", [], text);
                return;
            }
            if (FindExecutable("wl-copy") is string wlCopy) {
                RunClipboardProcess(wlCopy, [], text);
                return;
            }
            if (FindExecutable("xclip") is string xclip) {
                RunClipboardProcess(xclip, ["-selection", "clipboard"], text);
                return;
            }
            if (FindExecutable("xsel") is string xsel) {
                RunClipboardProcess(xsel, ["--clipboard", "--input"], text);
                return;
            }
            throw new InvalidOperationException("No supported clipboard command was found.");
        }

        /// <summary>
        /// Runs a clipboard process and writes UTF-8 text to its standard input.
        /// </summary>
        private static void RunClipboardProcess(string fileName, IReadOnlyList<string> arguments, string input)
        {
            var startInfo = new ProcessStartInfo(fileName) {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Failed to start clipboard command `{fileName}`.");
            process.StandardInput.Write(input);
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) {
                throw new InvalidOperationException($"Clipboard command `{fileName}` failed with exit code `{process.ExitCode}`: {error.Trim()}");
            }
        }

        /// <summary>
        /// Starts a detached process with explicit arguments.
        /// </summary>
        private static void RunDetached(string fileName, IReadOnlyList<string> arguments)
        {
            var startInfo = new ProcessStartInfo(fileName) {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }
            Process.Start(startInfo);
        }

        /// <summary>
        /// Finds a supported Linux terminal launcher and its argument builders.
        /// </summary>
        private static (string Path, Func<string, string[]> Arguments, Func<string, string, string[]> CommandArguments)? FindLinuxTerminal()
        {
            if (FindExecutable("x-terminal-emulator") is string genericTerminal) {
                return (
                    genericTerminal,
                    directory => ["--working-directory", directory],
                    (directory, command) => ["-e", "bash", "-lc", ShellCommand(directory, command)]);
            }
            if (FindExecutable("gnome-terminal") is string gnomeTerminal) {
                return (
                    gnomeTerminal,
                    directory => ["--working-directory", directory],
                    (directory, command) => ["--working-directory", directory, "--", "bash", "-lc", $"{command}; exec bash"]);
            }
            if (FindExecutable("konsole") is string konsole) {
                return (
                    konsole,
                    directory => ["--workdir", directory],
                    (directory, command) => ["--workdir", directory, "-e", "bash", "-lc", $"{command}; exec bash"]);
            }
            if (FindExecutable("xfce4-terminal") is string xfceTerminal) {
                return (
                    xfceTerminal,
                    directory => ["--working-directory", directory],
                    (directory, command) => ["--working-directory", directory, "--command", $"bash -lc {QuotePosixShellArgument($"{command}; exec bash")}"]);
            }
            return null;
        }

        /// <summary>
        /// Finds an executable on PATH.
        /// </summary>
        internal static string FindExecutable(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(name));
            if (Path.IsPathFullyQualified(name)) return File.Exists(name) ? name : null;
            var paths = (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var path in paths) {
                var candidate = Path.Combine(path, name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        /// <summary>
        /// Quotes one argument for generated command snippets.
        /// </summary>
        public static string QuoteCommandArgument(string value) =>
            string.IsNullOrWhiteSpace(value)
                ? "\"\""
                : "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

        /// <summary>
        /// Normalizes Unix or Windows executable paths to a lowercase command name.
        /// </summary>
        internal static string NormalizeCommandName(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) {
                return null;
            }
            var normalized = token.Trim('"', '\'', '(', ')', '{', '}', '&').Replace('\\', '/');
            return Path.GetFileName(normalized).ToLowerInvariant();
        }

        /// <summary>
        /// Returns whether a token is a leading shell environment assignment.
        /// </summary>
        internal static bool IsEnvironmentAssignment(string token)
        {
            var equals = token?.IndexOf('=') ?? -1;
            return equals > 0
                && token[..equals].All(ch => char.IsLetterOrDigit(ch) || ch == '_');
        }

        /// <summary>
        /// Returns whether a grouped Unix short option contains the specified flag.
        /// </summary>
        internal static bool HasUnixShortOption(string token, char option) =>
            token.StartsWith('-')
                && !token.StartsWith("--")
                && token[1..].Contains(option);

        /// <summary>
        /// Tokenizes one shell segment while preserving quoted argument boundaries.
        /// </summary>
        internal static List<string> TokenizeShellSegment(string segment) =>
            string.IsNullOrWhiteSpace(segment)
                ? []
                : [.. ShellSegmentTokenRegex().Matches(segment.Trim())
                    .Select(match => match.Value.Trim().Trim('"', '\''))
                    .Where(token => !string.IsNullOrWhiteSpace(token))];

        /// <summary>
        /// Splits shell text on unquoted pipelines and optionally on sequence operators.
        /// </summary>
        internal static List<string> SplitShellSegments(
            string command,
            bool includeSequenceOperators = true)
        {
            var segments = new List<string>();
            if (string.IsNullOrWhiteSpace(command)) {
                return segments;
            }
            char quote = '\0';
            bool escaped = false;
            int segmentStart = 0;
            for (int i = 0; i < command.Length; i++) {
                var ch = command[i];
                if (escaped) {
                    escaped = false;
                    continue;
                }
                if (ch == '\\' && quote != '\'') {
                    escaped = true;
                    continue;
                }
                if (quote != '\0') {
                    if (ch == quote) {
                        quote = '\0';
                    }
                    continue;
                }
                if (ch is '"' or '\'') {
                    quote = ch;
                    continue;
                }
                var separatorLength = ch == '|'
                    ? i + 1 < command.Length && command[i + 1] == '|' ? 2 : 1
                    : includeSequenceOperators && (ch is '\r' or '\n')
                        ? ch == '\r' && i + 1 < command.Length && command[i + 1] == '\n' ? 2 : 1
                        : includeSequenceOperators && (ch is ';' or '&')
                            ? ch == '&' && i + 1 < command.Length && command[i + 1] == '&' ? 2 : 1
                            : 0;
                if (separatorLength == 0) {
                    continue;
                }
                AddShellSegment(segments, command, segmentStart, i);
                i += separatorLength - 1;
                segmentStart = i + 1;
            }
            AddShellSegment(segments, command, segmentStart, command.Length);
            return segments;
        }

        /// <summary>
        /// Adds one non-empty shell segment from the specified text range.
        /// </summary>
        private static void AddShellSegment(
            List<string> segments,
            string command,
            int start,
            int end)
        {
            var segment = command[start..end].Trim();
            if (!string.IsNullOrWhiteSpace(segment)) {
                segments.Add(segment);
            }
        }

        /// <summary>
        /// Quotes one value for POSIX shell usage.
        /// </summary>
        private static string QuotePosixShellArgument(string value) =>
            $"'{value.Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";

        /// <summary>
        /// Escapes one string literal for AppleScript.
        /// </summary>
        private static string EscapeAppleScriptString(string value) =>
            value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

        /// <summary>
        /// Builds a shell command that opens in a working directory.
        /// </summary>
        private static string ShellCommand(string directory, string command) =>
            $"cd {QuotePosixShellArgument(directory)} && {command}; exec bash";

        /// <summary>
        /// Checks whether the specified command is available on the current system.
        /// </summary>
        /// <param name="cmd">Name of the command or executable to check.</param>
        /// <param name="timeout">Optional timeout for the check. Null means no timeout.</param>
        /// <returns>A task that resolves to true if the command is available, false otherwise.</returns>
        /// <remarks>
        /// This method uses the system shell to check for command availability.
        /// On Unix-like systems, it uses "command -v CMD" to check if the command
        /// exists in the PATH. On Windows, it uses "where CMD" to achieve the same.
        /// </remarks>
        public static async Task<bool> IsCommandAvailableAsync(string cmd, TimeSpan? timeout = null)
        {
            // Determine which shell and arguments to use based on the OS.
            string shell, args;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                shell = "cmd.exe";
                args = $"/C where {cmd}";
            }
            else {
                shell = "/bin/bash";
                args = $"-c \"command -v {cmd}\"";
            }
            // Prepare to cancel if the operation exceeds the given timeout.
            using var cts = new CancellationTokenSource();
            if (timeout.HasValue) {
                cts.CancelAfter(timeout.Value);
            }
            // Configure the process start info with no UI and redirected output.
            var psi = new ProcessStartInfo {
                FileName = shell,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            try {
                // Start the process.
                using var proc = Process.Start(psi);
                if (proc is null) return false;
                // Wait asynchronously until the process exits or the token is cancelled.
                await proc.WaitForExitAsync(cts.Token);
                // Return true if exit code indicates the command was found.
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) {
                // Return false when the check times out.
                return false;
            }
            catch {
                // Return false on any other errors.
                return false;
            }
        }

        /// <summary>
        /// Resolves the full path of a command available on PATH.
        /// </summary>
        /// <param name="cmd">Name of the command or executable to resolve.</param>
        /// <param name="timeout">Optional timeout for the lookup.</param>
        /// <returns>The resolved path, or null if unavailable.</returns>
        public static async Task<string> FindCommandPathAsync(string cmd, TimeSpan? timeout = null)
        {
            var paths = await FindCommandPathsAsync(cmd, timeout);
            return paths.Count > 0 ? paths[0] : null;
        }

        /// <summary>
        /// Resolves an executable path through symbolic links when possible.
        /// </summary>
        internal static string ResolveExecutablePath(string path)
        {
            path = Path.GetFullPath(path);
            try {
                return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
            }
            catch (IOException) {
                return path;
            }
            catch (UnauthorizedAccessException) {
                return path;
            }
        }

        /// <summary>
        /// Resolves every full path reported for a command available on PATH.
        /// </summary>
        /// <param name="cmd">Name of the command or executable to resolve.</param>
        /// <param name="timeout">Optional timeout for the lookup.</param>
        /// <returns>The resolved paths in shell lookup order.</returns>
        public static async Task<IReadOnlyList<string>> FindCommandPathsAsync(string cmd, TimeSpan? timeout = null)
        {
            string shell, args;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                shell = "cmd.exe";
                args = $"/C where {cmd}";
            }
            else {
                shell = "/bin/bash";
                args = $"-c \"command -v {cmd}\"";
            }
            using var cts = new CancellationTokenSource();
            if (timeout.HasValue) {
                cts.CancelAfter(timeout.Value);
            }
            var psi = new ProcessStartInfo {
                FileName = shell,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            try {
                using var proc = Process.Start(psi);
                if (proc is null) return [];
                string output = await proc.StandardOutput.ReadToEndAsync(cts.Token);
                await proc.WaitForExitAsync(cts.Token);
                if (proc.ExitCode != 0) return [];
                return [.. StringUtils.SplitLines(output, StringSplitOptions.RemoveEmptyEntries)
                    .Select(path => path.Trim())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal)];
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) {
                return [];
            }
            catch {
                return [];
            }
        }

        /// <summary>
        /// Native Windows process launch helpers.
        /// </summary>
        private static class WindowsProcess
        {
            /// <summary>
            /// CreateProcess flag that lets the child leave the caller's job object.
            /// </summary>
            private const uint CreateBreakawayFromJob = 0x01000000;

            /// <summary>
            /// CreateProcess flag that gives the child a new console control group.
            /// </summary>
            private const uint CreateNewProcessGroup = 0x00000200;

            /// <summary>
            /// CreateProcess flag that suppresses console window creation.
            /// </summary>
            private const uint CreateNoWindow = 0x08000000;

            /// <summary>
            /// Win32 startup options passed to CreateProcess.
            /// </summary>
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct STARTUPINFO
            {
                /// <summary>
                /// Structure size in bytes.
                /// </summary>
                public uint cb;

                /// <summary>
                /// Reserved Win32 pointer, unused by Compose.
                /// </summary>
                public string lpReserved;

                /// <summary>
                /// Desktop name for the new process, unused by Compose.
                /// </summary>
                public string lpDesktop;

                /// <summary>
                /// Window title for the new process, unused by Compose.
                /// </summary>
                public string lpTitle;

                /// <summary>
                /// Initial window x-coordinate, unused by Compose.
                /// </summary>
                public uint dwX;

                /// <summary>
                /// Initial window y-coordinate, unused by Compose.
                /// </summary>
                public uint dwY;

                /// <summary>
                /// Initial window width, unused by Compose.
                /// </summary>
                public uint dwXSize;

                /// <summary>
                /// Initial window height, unused by Compose.
                /// </summary>
                public uint dwYSize;

                /// <summary>
                /// Console screen buffer width, unused by Compose.
                /// </summary>
                public uint dwXCountChars;

                /// <summary>
                /// Console screen buffer height, unused by Compose.
                /// </summary>
                public uint dwYCountChars;

                /// <summary>
                /// Console fill attributes, unused by Compose.
                /// </summary>
                public uint dwFillAttribute;

                /// <summary>
                /// Flags that indicate which startup fields are meaningful.
                /// </summary>
                public uint dwFlags;

                /// <summary>
                /// Initial show-window value, unused by Compose.
                /// </summary>
                public ushort wShowWindow;

                /// <summary>
                /// Reserved byte count, unused by Compose.
                /// </summary>
                public ushort cbReserved2;

                /// <summary>
                /// Reserved byte pointer, unused by Compose.
                /// </summary>
                public IntPtr lpReserved2;

                /// <summary>
                /// Standard input handle, unused by Compose.
                /// </summary>
                public IntPtr hStdInput;

                /// <summary>
                /// Standard output handle, unused by Compose.
                /// </summary>
                public IntPtr hStdOutput;

                /// <summary>
                /// Standard error handle, unused by Compose.
                /// </summary>
                public IntPtr hStdError;
            }

            /// <summary>
            /// Win32 process handles and ids returned by CreateProcess.
            /// </summary>
            [StructLayout(LayoutKind.Sequential)]
            private struct PROCESS_INFORMATION
            {
                /// <summary>
                /// Native process handle that must be closed by the caller.
                /// </summary>
                public IntPtr hProcess;

                /// <summary>
                /// Native primary thread handle that must be closed by the caller.
                /// </summary>
                public IntPtr hThread;

                /// <summary>
                /// Operating-system process id.
                /// </summary>
                public uint dwProcessId;

                /// <summary>
                /// Operating-system primary thread id.
                /// </summary>
                public uint dwThreadId;
            }

            /// <summary>
            /// Starts a native Windows process with explicit creation flags.
            /// </summary>
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool CreateProcess(
                string lpApplicationName,
                StringBuilder lpCommandLine,
                IntPtr lpProcessAttributes,
                IntPtr lpThreadAttributes,
                bool bInheritHandles,
                uint dwCreationFlags,
                IntPtr lpEnvironment,
                string lpCurrentDirectory,
                ref STARTUPINFO lpStartupInfo,
                out PROCESS_INFORMATION lpProcessInformation);

            /// <summary>
            /// Closes a native Windows handle returned by CreateProcess.
            /// </summary>
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool CloseHandle(IntPtr hObject);

            /// <summary>
            /// Starts a process that breaks away from the current Windows job object.
            /// </summary>
            internal static Process StartBreakawayFromCurrentJob(
                string fileName,
                IReadOnlyList<string> arguments,
                string workingDirectory)
            {
                var commandLine = new StringBuilder(BuildCommandLine(fileName, arguments));
                var startupInfo = new STARTUPINFO {
                    cb = (uint)Marshal.SizeOf<STARTUPINFO>()
                };
                if (!CreateProcess(
                    fileName,
                    commandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    bInheritHandles: false,
                    CreateBreakawayFromJob | CreateNewProcessGroup | CreateNoWindow,
                    IntPtr.Zero,
                    workingDirectory,
                    ref startupInfo,
                    out var processInformation)) {
                    throw new InvalidOperationException($"Failed to start process `{fileName}` outside the current job: {Marshal.GetLastWin32Error()}.");
                }
                try {
                    return Process.GetProcessById((int)processInformation.dwProcessId);
                }
                finally {
                    CloseHandle(processInformation.hThread);
                    CloseHandle(processInformation.hProcess);
                }
            }

            /// <summary>
            /// Builds the mutable Windows command-line string required by CreateProcess.
            /// </summary>
            private static string BuildCommandLine(string fileName, IReadOnlyList<string> arguments)
            {
                var builder = new StringBuilder(QuoteArgument(fileName));
                foreach (var argument in arguments) {
                    builder.Append(' ').Append(QuoteArgument(argument));
                }
                return builder.ToString();
            }

            /// <summary>
            /// Quotes one Windows command-line argument using CreateProcess parsing rules.
            /// </summary>
            private static string QuoteArgument(string value)
            {
                if (string.IsNullOrEmpty(value)) {
                    return "\"\"";
                }
                if (!value.Any(ch => char.IsWhiteSpace(ch) || ch == '"')) {
                    return value;
                }
                var builder = new StringBuilder();
                builder.Append('"');
                var backslashCount = 0;
                foreach (var ch in value) {
                    if (ch == '\\') {
                        backslashCount++;
                        continue;
                    }
                    if (ch == '"') {
                        builder.Append('\\', backslashCount * 2 + 1);
                        builder.Append('"');
                        backslashCount = 0;
                        continue;
                    }
                    builder.Append('\\', backslashCount);
                    builder.Append(ch);
                    backslashCount = 0;
                }
                builder.Append('\\', backslashCount * 2);
                builder.Append('"');
                return builder.ToString();
            }
        }
    }
}
