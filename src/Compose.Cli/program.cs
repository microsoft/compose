////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      program.cs
//
//  Abstract:
//      The Compose command-line interface (CLI).
//

using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// The entry point to the compose CLI tool.
    /// </summary>
    internal class Program
    {
        /// <summary>
        /// The main entry point for the `compose` application.
        /// </summary>
        static async Task<int> Main(string[] args)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                // Windows only: enable UTF-8 output so Unicode glyphs (e.g. ❯) render correctly.
                Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            static ILogger loggerFactory(bool debug) =>
                new ConsoleLogger(debug ? VerbosityLevel.Debug : VerbosityLevel.Info);
            var app = new CommandApp();
            app.Configure(configuration => {
                configuration.SetApplicationName("compose");
                configuration.SetLoggerFactory(loggerFactory);
                configuration.AddGroup("dashboard", "Starts and manages the Compose dashboard", groupConfiguration => {
                    groupConfiguration.AddCommand<DashboardListCommand>("list", "Lists registered dashboard workspaces and transforms");
                    groupConfiguration.AddCommand<DashboardStartCommand>("start", "Starts or reuses the machine-local dashboard");
                    groupConfiguration.AddCommand<DashboardStatusCommand>("status", "Shows whether the dashboard is running");
                    groupConfiguration.AddCommand<DashboardStopCommand>("stop", "Stops the machine-local dashboard");
                    groupConfiguration.AddCommand<DashboardServeCommand>("serve", "Runs the internal dashboard web server", isHidden: true);
                });
                configuration.AddCommand<InstallCommand>("install", "Installs configuration files for Compose");
                configuration.AddCommand<TransformReviewCommand>("review", "Analyzes existing changes or reads and decides a saved review");
                configuration.AddGroup("targets", "Lists and resolves Compose targets", groupConfiguration => {
                    groupConfiguration.AddCommand<TargetListCommand>("list", "Lists all catalog targets");
                    groupConfiguration.AddCommand<TargetResolveCommand>("resolve", "Resolves catalog targets matching a selector");
                    groupConfiguration.AddCommand<TargetValidateCommand>("validate", "Validates the target catalog");
                    groupConfiguration.AddCommand<TargetStatusCommand>("status", "Reports per-target status for a transform");
                });
                if (TestCommand.IsInComposeRepository()) {
                    configuration.AddCommand<TestCommand>("test", "Runs the Compose tests");
                }
                configuration.AddGroup("transform", "Inspects and operates transforms", groupConfiguration => {
                    groupConfiguration.AddCommand<TransformCreateCommand>("create", "Saves a new transform contract without running it");
                    groupConfiguration.AddCommand<TransformDeleteCommand>("delete", "Deletes saved transform state");
                    groupConfiguration.AddCommand<TransformExplainCommand>("explain", "Explains why evidence applies to a target");
                    groupConfiguration.AddCommand<TransformInspectCommand>("inspect", "Shows transform status, targets, and evidence");
                    groupConfiguration.AddCommand<TransformListCommand>("list", "Lists saved transforms");
                    groupConfiguration.AddCommand<TransformReviewCommand>("review", "Reviews a transform change set and records approvals or requested changes");
                    groupConfiguration.AddCommand<TransformReviseCommand>("revise", "Updates the saved contract without running it");
                    groupConfiguration.AddCommand<TransformRunCommand>("run", "Runs selected transform targets");
                    groupConfiguration.AddCommand<TransformSchemaCommand>("schema", "Shows the transform.contract.json schema");
                    groupConfiguration.AddCommand<TransformTraceCommand>("trace", "Exports durable transform events");
                    groupConfiguration.SetGroupHelpGuidance(TransformCommandSupport.PrintGroupHelpGuidance);
                });
                configuration.SetApplicationVersion(VersionUtils.GetComposeVersion());
            });
            return await app.RunAsync(args);
        }
    }
}
