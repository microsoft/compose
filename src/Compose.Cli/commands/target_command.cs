////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      target_command.cs
//
//  Abstract:
//      Nested `compose targets` command group: one settings type and one leaf command per
//      verb (list, resolve, validate, status). Shared workspace/catalog/json options live on a
//      common base; group and leaf help are generated from the command tree and leaf settings.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Targets;
using Compose.Transforms;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// Common options shared by every `compose targets` leaf command.
    /// </summary>
    internal abstract class TargetCommandSettings : CommandSettings
    {
        /// <summary>
        /// Workspace directory used to load Compose settings and target catalogs.
        /// </summary>
        [CommandOption("--workspace <DIR>")]
        [Description("Workspace directory. Defaults to the current directory.")]
        public DirectoryInfo Workspace { get; set; }

        /// <summary>
        /// Optional target catalog file override.
        /// </summary>
        [CommandOption("--catalog <PATH>")]
        [Description("Path to .compose.targets.json.")]
        public FileInfo Catalog { get; set; }

        /// <summary>
        /// Whether to emit JSON instead of readable output.
        /// </summary>
        [CommandOption("--json")]
        [Description("Emit JSON output.")]
        [DefaultValue(false)]
        public bool Json { get; set; }

        /// <summary>
        /// Validates explicitly configured workspace and catalog input paths.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (Workspace is not null && !Workspace.Exists) {
                return new CommandError("invalid_workspace",
                    $"Workspace directory `{Workspace.FullName}` does not exist.");
            }
            if (Catalog is not null && !Catalog.Exists) {
                return new CommandError("invalid_catalog",
                    $"Target catalog `{Catalog.FullName}` was not found.");
            }
            return base.Validate(logger);
        }
    }

    /// <summary>
    /// Settings for `compose targets list`.
    /// </summary>
    internal sealed class TargetListSettings : TargetCommandSettings
    {
    }

    /// <summary>
    /// Settings for `compose targets resolve`.
    /// </summary>
    internal sealed class TargetResolveSettings : TargetCommandSettings
    {
        /// <summary>
        /// Explicit selector for resolving catalog targets.
        /// </summary>
        [CommandOption("--selector <SELECTOR>")]
        [Description("Target selector for resolve: all, name:<id>, label:<label>, or regex:<pattern>.")]
        public string Selector { get; set; }

        /// <summary>
        /// Positional selector for resolving catalog targets.
        /// </summary>
        [CommandArgument(0, "[SELECTOR]")]
        [Description("Target selector to resolve.")]
        public string SelectorArgument { get; set; }
    }

    /// <summary>
    /// Settings for `compose targets validate`.
    /// </summary>
    internal sealed class TargetValidateSettings : TargetCommandSettings
    {
    }

    /// <summary>
    /// Settings for `compose targets status`.
    /// </summary>
    internal sealed class TargetStatusSettings : TargetCommandSettings
    {
        /// <summary>
        /// Positional transform id or name to report per-target status for.
        /// </summary>
        [CommandArgument(0, "[TRANSFORM_ID_OR_NAME]")]
        [Description("Transform id or name.")]
        public string Transform { get; set; }

        /// <summary>
        /// Validates that a transform identifier was supplied.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(Transform)) {
                return new CommandError("missing_transform",
                    "Transform id or name is required for `compose targets status`.",
                    "Pass the transform id or name, for example: compose targets status TRANSFORM_ID --json.");
            }
            return base.Validate(logger);
        }
    }


    /// <summary>
    /// Shared execution for targets leaf commands.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TargetCommandBase{TSettings}"/> class.
    /// </remarks>
    internal abstract class TargetCommandBase<TSettings>(ILogger logger) : AsyncCommand<TSettings>
        where TSettings : TargetCommandSettings, new()
    {
        /// <summary>
        /// JSON output options for target command responses.
        /// </summary>
        protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true
        };

        /// <summary>
        /// Logger for readable command output.
        /// </summary>
        protected ILogger Logger { get; } = logger;

        /// <inheritdoc/>
        public override Task<int> ExecuteAsync(TSettings settings, CancellationToken cancellationToken)
        {
            try {
                var composeSettings = new Settings {
                    WorkspaceDirectory = settings.Workspace?.FullName ?? Directory.GetCurrentDirectory(),
                    TargetCatalogPath = settings.Catalog?.FullName
                };
                composeSettings.Load();
                return Task.FromResult(Run(settings, composeSettings));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or FormatException) {
                // Invalid supplied catalog or workspace content is a usage error.
                return Task.FromResult(WriteFailure(settings, "invalid_target_catalog", ex.Message,
                    CommandErrorCategory.Usage, ex, retryable: false));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) {
                // A valid catalog whose backing resource is unavailable is an operational failure.
                return Task.FromResult(WriteFailure(settings, "target_catalog_error", ex.Message,
                    CommandErrorCategory.Operational, ex, retryable: ex is IOException));
            }
        }

        /// <summary>
        /// Routes a target command failure through the shared error writer.
        /// </summary>
        protected int WriteFailure(TSettings settings, string code, string message,
            CommandErrorCategory category, Exception exception = null, bool retryable = false) =>
            CommandErrorWriter.Write(Logger, settings.Json,
                new CommandError(code, message, Retryable: retryable, Category: category, Exception: exception),
                includeDiagnostics: Logger?.IsEnabled(LogLevel.Debug) == true);

        /// <summary>
        /// Runs the leaf operation against a loaded workspace configuration.
        /// </summary>
        protected abstract int Run(TSettings settings, Settings composeSettings);

        /// <summary>
        /// Writes target catalog entries in JSON or readable form.
        /// </summary>
        protected void WriteTargets(IReadOnlyList<TargetEntry> targets, bool json)
        {
            if (json) {
                WriteJson(new {
                    targetCount = targets.Count,
                    targets
                });
                return;
            }
            if (targets.Count == 0) {
                Logger.LogInformation("No targets found.");
                return;
            }
            foreach (var target in targets) {
                var labels = target.Labels.Count == 0 ? "" : $"  labels={string.Join(",", target.Labels)}";
                Logger.LogInformation("{Id}  {Path}{Labels}", target.Id, target.LocalPath, labels);
            }
        }

        /// <summary>
        /// Writes per-target execution status for one transform.
        /// </summary>
        protected void WriteTargetStatus(IReadOnlyList<TransformTargetSummary> targets, bool json)
        {
            if (json) {
                WriteJson(targets);
                return;
            }
            if (targets.Count == 0) {
                Logger.LogInformation("No targets found.");
                return;
            }
            foreach (var target in targets) {
                Logger.LogInformation("{TargetId}  {Status}  {Progress}%  {Passes} target pass(es), {Changes} changed file(s)",
                    target.TargetId,
                    target.CurrentStatus,
                    Math.Floor(target.ProgressPercentage),
                    target.CompletedPassCount,
                    target.ChangedFileCount);
                if (!string.IsNullOrWhiteSpace(target.DecisionOutcome)) {
                    Logger.LogInformation("  {Outcome}", target.DecisionOutcome);
                }
                if (!string.IsNullOrWhiteSpace(target.Activity?.Summary)) {
                    Logger.LogInformation("  activity: {Activity}", target.Activity.Summary);
                }
            }
        }

        /// <summary>
        /// Writes a target command JSON response.
        /// </summary>
        protected static void WriteJson(object value) =>
            Console.Out.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
    }

    /// <summary>
    /// Lists all catalog targets.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TargetListCommand"/> class.
    /// </remarks>
    internal sealed class TargetListCommand(ILogger logger) : TargetCommandBase<TargetListSettings>(logger)
    {
        /// <inheritdoc/>
        protected override int Run(TargetListSettings settings, Settings composeSettings)
        {
            WriteTargets(new TargetService(composeSettings).ListTargets(), settings.Json);
            return 0;
        }
    }

    /// <summary>
    /// Resolves catalog targets matching a selector.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TargetResolveCommand"/> class.
    /// </remarks>
    internal sealed class TargetResolveCommand(ILogger logger) : TargetCommandBase<TargetResolveSettings>(logger)
    {
        /// <inheritdoc/>
        protected override int Run(TargetResolveSettings settings, Settings composeSettings)
        {
            var selector = settings.Selector ?? settings.SelectorArgument;
            IReadOnlyList<TargetEntry> resolved;
            try {
                resolved = new TargetService(composeSettings).ResolveTargets(selector);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException) {
                // A malformed or unmatched selector is a non-retryable usage error, not a retryable
                // operational failure.
                return WriteFailure(settings, "invalid_target_selector", ex.Message,
                    CommandErrorCategory.Usage, ex, retryable: false);
            }
            WriteTargets(resolved, settings.Json);
            return 0;
        }
    }

    /// <summary>
    /// Validates the target catalog.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TargetValidateCommand"/> class.
    /// </remarks>
    internal sealed class TargetValidateCommand(ILogger logger) : TargetCommandBase<TargetValidateSettings>(logger)
    {
        /// <inheritdoc/>
        protected override int Run(TargetValidateSettings settings, Settings composeSettings)
        {
            var validation = new TargetService(composeSettings).ValidateTargets();
            if (validation.Valid) {
                if (settings.Json) {
                    WriteJson(validation);
                }
                else {
                    Logger.LogInformation("Target catalog is valid ({Count} target(s)).", validation.TargetCount);
                }
                return 0;
            }
            var message = validation.Diagnostics.Count > 0
                ? $"Target catalog is invalid: {string.Join("; ", validation.Diagnostics)}"
                : "Target catalog is invalid.";
            return WriteFailure(settings, "invalid_target_catalog", message, CommandErrorCategory.Usage);
        }
    }

    /// <summary>
    /// Reports per-target execution status for one transform.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TargetStatusCommand"/> class.
    /// </remarks>
    internal sealed class TargetStatusCommand(ILogger logger) : TargetCommandBase<TargetStatusSettings>(logger)
    {
        /// <inheritdoc/>
        protected override int Run(TargetStatusSettings settings, Settings composeSettings)
        {
            WriteTargetStatus(
                new TransformService(composeSettings).ListTransformTargets(settings.Transform),
                settings.Json);
            return 0;
        }
    }
}
