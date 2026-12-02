////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      install_command.cs
//
//  Abstract:
//      Implements the `compose install` command that installs Compose configuration files.
//

using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// Represents the command to install configuration files.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="InstallCommand"/> class.
    /// </remarks>
    internal class InstallCommand(ILogger logger) : AsyncCommand<InstallCommand.Settings>
    {
        /// <summary>
        /// Logger for the command.
        /// </summary>
        public ILogger Logger { get; } = logger;

        /// <summary>
        /// Settings for the install command.
        /// </summary>
        public class Settings : CommandSettings
        {
            /// <summary>
            /// The path to the directory where configuration files will be installed.
            /// </summary>
            [CommandOption("-i|--install <INSTALL_DIR>")]
            [Description("The path to the directory where configuration files will be installed. " +
                "If not provided, defaults to the git repository root or current working directory.")]
            public DirectoryInfo InstallPath { get; set; }

            /// <summary>
            /// Validates the settings for the install command.
            /// </summary>
            internal override CommandError Validate(ILogger logger)
            {
                if (InstallPath is not null && !InstallPath.Exists) {
                    return new CommandError("invalid_install_directory",
                        $"Unable to find installation directory `{InstallPath.FullName}`.");
                }
                return null;
            }
        }

        /// <summary>
        /// Executes the install command.
        /// </summary>
        /// <param name="cmdSettings">The command settings.</param>
        /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
        public override async Task<int> ExecuteAsync(Settings cmdSettings, CancellationToken cancellationToken)
        {
            // Determine the installation path.
            string installPath = await DetermineInstallPathAsync(cmdSettings, Logger);
            Logger.LogInformation("Installing configuration files at `{InstallPath}`", cmdSettings.InstallPath.FullName);
            InstallSettingsFile(installPath);
            return 0;
        }

        /// <summary>
        /// Determines the installation path, defaulting to the git repository root,
        /// or the current working directory.
        /// </summary>
        /// <param name="settings">The command settings.</param>
        /// <param name="logger">The logger for output.</param>
        /// <returns>The resolved installation path.</returns>
        private static async Task<string> DetermineInstallPathAsync(Settings cmdSettings, ILogger logger)
        {
            if (cmdSettings.InstallPath is not null) {
                return cmdSettings.InstallPath.FullName;
            }
            // Try to find the git repository root first, if there is one.
            string gitRoot = await GitUtils.GetRepositoryRootAsync(logger);
            if (gitRoot is not null) {
                cmdSettings.InstallPath = new DirectoryInfo(gitRoot);
                return gitRoot;
            }
            // Fall back to the current working directory.
            string currentDir = Directory.GetCurrentDirectory();
            cmdSettings.InstallPath = new DirectoryInfo(currentDir);
            return currentDir;
        }

        /// <summary>
        /// Installs the settings file.
        /// </summary>
        /// <param name="installPath">The installation path.</param>
        private void InstallSettingsFile(string installPath)
        {
            string settingsPath = Path.Combine(installPath, Compose.Settings.DefaultFileName);
            if (!File.Exists(settingsPath)) {
                using var stream = File.Create(settingsPath);
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteEndObject();
                Logger.LogInformation("Installed settings file at `{FilePath}`", settingsPath);
            }
            else {
                Logger.LogInformation("[Skip] settings file already exists at `{FilePath}`", settingsPath);
            }
        }

    }
}
