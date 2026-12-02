////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      test_command.cs
//
//  Abstract:
//      Implements the `compose test` command that runs the Compose Compose tests.
//

using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// Represents the command to run the Compose tests.
    /// </summary>
    internal class TestCommand : AsyncCommand<TestCommand.Settings>
    {
        /// <summary>
        /// Settings for the test command.
        /// </summary>
        public class Settings : CommandSettings
        {
            /// <summary>
            /// Optional filter to run only tests matching this name pattern.
            /// </summary>
            [CommandOption("-f|--filter <TEST_NAME_PATTERN>")]
            [Description("Optional filter to run only tests matching this name pattern.")]
            public string Filter { get; set; }

            /// <summary>
            /// Include runner phase timing and slowest tests in the summary.
            /// </summary>
            [CommandOption("--profile")]
            [Description("Include runner phase timing and slowest tests in the summary.")]
            [DefaultValue(false)]
            public bool Profile { get; set; }

            /// <summary>
            /// Update expected scenario output when tests fail.
            /// </summary>
            [CommandOption("-u|--update")]
            [Description("Update expected scenario output when tests fail.")]
            [DefaultValue(false)]
            public bool UpdateExpectedOutput { get; set; }

            /// <summary>
            /// Disable capturing Console.Out while running tests.
            /// </summary>
            [CommandOption("--no-stdout-capture")]
            [Description("Disable capturing Console.Out while running tests.")]
            [DefaultValue(false)]
            public bool NoStdoutCapture { get; set; }

            /// <summary>
            /// Validates the settings for the test command.
            /// </summary>
            internal override CommandError Validate(ILogger logger)
            {
                if (!IsInComposeRepository()) {
                    return new CommandError("test_requires_repository",
                        "The test command can only be run from the Compose repository. " +
                        "Please navigate to the repository root directory and try again.");
                }
                return null;
            }
        }

        /// <summary>
        /// Executes the test command.
        /// </summary>
        /// <param name="cmdSettings">The command settings.</param>
        /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public override async Task<int> ExecuteAsync(Settings cmdSettings, CancellationToken cancellationToken)
        {
            // Build arguments array with any flags, if provided.
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(cmdSettings.Filter)) {
                args.Add("--filter");
                args.Add(cmdSettings.Filter);
            }
            if (cmdSettings.Profile) {
                args.Add("--profile");
            }
            if (cmdSettings.UpdateExpectedOutput) {
                args.Add("--update");
            }
            if (cmdSettings.NoStdoutCapture) {
                args.Add("--no-stdout-capture");
            }
            // Run the tests using the TestRunner API.
            return await Tests.TestRunner.RunTestsAsync([.. args], cancellationToken);
        }

        /// <summary>
        /// Checks if the current directory is within the Compose repository.
        /// </summary>
        internal static bool IsInComposeRepository()
        {
            var path = FileUtils.FindFileOrDirectoryInAncestors("Compose.slnx");
            return File.Exists(path);
        }
    }
}
