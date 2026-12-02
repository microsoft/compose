////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      cli_scenario_support.cs
//
//  Abstract:
//      Shared process helpers for authored Compose CLI scenarios.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Provides isolated process execution for authored CLI scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Captured CLI process result.
        /// </summary>
        /// <param name="ExitCode">The process exit code.</param>
        /// <param name="Stdout">The captured standard output.</param>
        /// <param name="Stderr">The captured standard error.</param>
        private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

        /// <summary>
        /// Runs the current Compose entry assembly as an isolated CLI process.
        /// </summary>
        private static async Task<CliResult> RunComposeAsync(params string[] arguments)
        {
            var entryAssembly = Assembly.GetEntryAssembly()?.Location;
            if (!string.Equals(Path.GetFileNameWithoutExtension(entryAssembly), "Compose.Cli", StringComparison.OrdinalIgnoreCase)) {
                var repositoryEntryAssembly = Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "bin",
                    "Debug",
                    "net10.0",
                    "Compose.Cli.dll");
                if (File.Exists(repositoryEntryAssembly)) {
                    entryAssembly = repositoryEntryAssembly;
                }
            }
            if (string.IsNullOrWhiteSpace(entryAssembly)) {
                throw new InvalidOperationException("The Compose entry assembly was not found.");
            }
            return await RunDotnetCliAsync(entryAssembly, Directory.GetCurrentDirectory(), arguments);
        }

        /// <summary>
        /// Runs the specified entry assembly as an isolated dotnet CLI process with the given arguments.
        /// </summary>
        private static async Task<CliResult> RunDotnetCliAsync(
            string entryAssembly, string workingDirectory, params string[] arguments)
        {
            var startInfo = new ProcessStartInfo {
                FileName = "dotnet",
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(entryAssembly);
            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }
            using var measurement = TestRunDiagnostics.MeasureProcess("dotnet");
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("The Compose CLI process failed to start.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new CliResult(process.ExitCode, await stdout, await stderr);
        }
    }
}
