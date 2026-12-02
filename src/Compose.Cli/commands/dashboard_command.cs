////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      dashboard_command.cs
//
//  Abstract:
//      Nested `compose dashboard` command group: one settings type and one leaf command per
//      verb (list, open, status, stop) plus a hidden serve worker. Leaf settings declare only
//      the options they consume; group and leaf help are generated from the command tree and
//      leaf settings, and the hidden serve worker is omitted from group help but supports its
//      own leaf help.
//

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Transforms;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// Common options shared by every `compose dashboard` leaf command.
    /// </summary>
    internal abstract class DashboardSettings : CommandSettings
    {
        /// <summary>
        /// Emits JSON output.
        /// </summary>
        [CommandOption("--json")]
        [Description("Emit JSON output.")]
        [DefaultValue(false)]
        public bool Json { get; set; }

        /// <summary>
        /// Returns a typed usage error when an explicit host is not a loopback address.
        /// </summary>
        /// <remarks>
        /// Accepts <c>localhost</c> and any <see cref="IPAddress.IsLoopback"/> form (for example
        /// <c>127.0.0.1</c> and <c>::1</c>); every other host is rejected so the dashboard only ever
        /// binds to the local machine.
        /// </remarks>
        protected static CommandError ValidateLoopbackHost(string host)
        {
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address))) {
                return null;
            }
            return new CommandError("invalid_dashboard_host",
                $"--host `{host}` must be a loopback host.",
                "Use localhost, 127.0.0.1, or ::1.");
        }
    }

    /// <summary>
    /// Settings for `compose dashboard list`.
    /// </summary>
    internal sealed class DashboardListSettings : DashboardSettings
    {
    }

    /// <summary>
    /// Settings for `compose dashboard status`.
    /// </summary>
    internal sealed class DashboardStatusSettings : DashboardSettings
    {
    }

    /// <summary>
    /// Settings for `compose dashboard stop`.
    /// </summary>
    internal sealed class DashboardStopSettings : DashboardSettings
    {
        /// <summary>
        /// Allows interruption of active dashboard-owned iterations.
        /// </summary>
        [CommandOption("--force")]
        [Description("Stop even if iterations are running. Interrupted work uses abandoned-worker recovery.")]
        [DefaultValue(false)]
        public bool Force { get; set; }
    }

    /// <summary>
    /// Settings for `compose dashboard start`.
    /// </summary>
    internal sealed class DashboardStartSettings : DashboardSettings
    {
        /// <summary>
        /// Dashboard view or hash route to focus.
        /// </summary>
        [CommandOption("--view <VIEW_OR_ROUTE>")]
        [Description("Dashboard view or hash route to focus, e.g. progress or 'progress?severity=debug%2B&page=3'.")]
        public string View { get; set; }

        /// <summary>
        /// Loopback dashboard host.
        /// </summary>
        [CommandOption("--host <HOST>")]
        [Description("Loopback dashboard host. Defaults to 127.0.0.1.")]
        [DefaultValue("127.0.0.1")]
        public string Host { get; set; } = "127.0.0.1";

        /// <summary>
        /// Dashboard TCP port.
        /// </summary>
        [CommandOption("--port <PORT>")]
        [Description("Dashboard port. Defaults to the stable local dashboard port. Use 0 to choose an ephemeral loopback port.")]
        [DefaultValue(62310)]
        public int Port { get; set; } = DashboardServerOptions.DefaultPort;

        /// <summary>
        /// Opens the dashboard URL in the system browser.
        /// </summary>
        [CommandOption("--browser")]
        [Description("Open the dashboard URL in the system browser.")]
        [DefaultValue(false)]
        public bool Browser { get; set; }

        /// <summary>
        /// Refuses to stop or replace a recorded dashboard server.
        /// </summary>
        [CommandOption("--no-replace")]
        [Description("Start if none is recorded; reuse a healthy, compatible server; otherwise fail without stopping or replacing it.")]
        [DefaultValue(false)]
        public bool NoReplace { get; set; }

        /// <summary>
        /// Allows replacing a server that owns active iterations.
        /// </summary>
        [CommandOption("--force")]
        [Description("Allow server replacement even if iterations are running. Interrupted work uses abandoned-worker recovery.")]
        [DefaultValue(false)]
        public bool Force { get; set; }

        /// <summary>
        /// Validates the dashboard host and port range.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (Port is < 0 or > 65535) {
                return new CommandError("invalid_dashboard_port", "--port must be between 0 and 65535.");
            }
            return ValidateLoopbackHost(Host) ?? base.Validate(logger);
        }
    }

    /// <summary>
    /// Settings for the internal `compose dashboard serve` worker.
    /// </summary>
    internal sealed class DashboardServeSettings : DashboardSettings
    {
        /// <summary>
        /// Loopback dashboard host.
        /// </summary>
        [CommandOption("--host <HOST>")]
        [Description("Loopback dashboard host. Defaults to 127.0.0.1.")]
        [DefaultValue("127.0.0.1")]
        public string Host { get; set; } = "127.0.0.1";

        /// <summary>
        /// Dashboard TCP port.
        /// </summary>
        [CommandOption("--port <PORT>")]
        [Description("Dashboard port. Defaults to the stable local dashboard port. Use 0 to choose an ephemeral loopback port.")]
        [DefaultValue(62310)]
        public int Port { get; set; } = DashboardServerOptions.DefaultPort;

        /// <summary>
        /// Internal dashboard server id.
        /// </summary>
        [CommandOption("--server-id <ID>")]
        [Description("Internal server id for dashboard serve.")]
        public string ServerId { get; set; }

        /// <summary>
        /// Internal dashboard authentication token.
        /// </summary>
        [CommandOption("--token <TOKEN>")]
        [Description("Internal dashboard token for dashboard serve.")]
        public string Token { get; set; }

        /// <summary>
        /// Validates the dashboard host and port range.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (Port is < 0 or > 65535) {
                return new CommandError("invalid_dashboard_port", "--port must be between 0 and 65535.");
            }
            return ValidateLoopbackHost(Host) ?? base.Validate(logger);
        }
    }

    /// <summary>
    /// Shared execution for dashboard leaf commands.
    /// </summary>
    internal abstract class DashboardCommandBase<TSettings> : AsyncCommand<TSettings>
        where TSettings : DashboardSettings, new()
    {
        /// <summary>
        /// JSON output options for dashboard responses.
        /// </summary>
        protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = {
                new JsonStringEnumConverter()
            }
        };

        /// <summary>
        /// Whether JSON output was requested.
        /// </summary>
        protected bool jsonOutput;

        /// <summary>
        /// Logger for the command.
        /// </summary>
        protected ILogger Logger { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="DashboardCommandBase{TSettings}"/> class.
        /// </summary>
        protected DashboardCommandBase(ILogger logger)
        {
            Logger = logger;
        }

        /// <inheritdoc/>
        public override async Task<int> ExecuteAsync(TSettings settings, CancellationToken cancellationToken)
        {
            jsonOutput = settings.Json;
            try {
                return await RunAsync(settings, cancellationToken);
            }
            catch (DashboardShutdownException ex) {
                return WriteError(ex.Code, ex.Message, CommandErrorCategory.Operational,
                    suggestion: ex.Code == "dashboard_restart_required"
                        ? "Restart the dashboard explicitly when it is safe to do so."
                        : "Wait for active iterations to finish or cancel them. Use --force only to permit interruption.",
                    exception: ex);
            }
            catch (Exception ex) {
                return WriteError("dashboard_error", ex.Message,
                    CommandErrorCategory.Operational, retryable: ex is IOException, exception: ex);
            }
        }

        /// <summary>
        /// Runs the leaf operation.
        /// </summary>
        protected abstract Task<int> RunAsync(TSettings settings, CancellationToken cancellationToken);

        /// <summary>
        /// Writes a dashboard command error through the shared error writer.
        /// </summary>
        protected int WriteError(string code, string message, CommandErrorCategory category,
            string suggestion = null, bool retryable = false, Exception exception = null) =>
            CommandErrorWriter.Write(Logger, jsonOutput,
                new CommandError(code, message, suggestion, retryable, category, exception),
                includeDiagnostics: Logger?.IsEnabled(LogLevel.Debug) == true);

        /// <summary>
        /// Resolves dashboard data-root settings before invoking hub operations.
        /// </summary>
        protected static void ResolveDashboardDataRoot()
        {
            var composeSettings = new Settings { WorkspaceDirectory = Directory.GetCurrentDirectory() };
            composeSettings.Load();
            DashboardManager.UseSettings(composeSettings);
        }

        /// <summary>
        /// Reports a dashboard usage error.
        /// </summary>
        protected int WriteUsageError(string code, string message, string suggestion) =>
            WriteError(code, message, CommandErrorCategory.Usage, suggestion);

        /// <summary>
        /// Writes JSON output.
        /// </summary>
        protected static void WriteJson<T>(T value) =>
            Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

        /// <summary>
        /// Logs a readable dashboard output line.
        /// </summary>
        protected void LogInfo(string message) =>
            Logger.LogInformation("{Message}", message);

        /// <summary>
        /// Returns the preferred display name for a transform summary.
        /// </summary>
        protected static string DisplayName(TransformCatalogSummary transform) =>
            string.IsNullOrWhiteSpace(transform.Name) ? transform.Id : transform.Name;

        /// <summary>
        /// Opens a URL in the system browser.
        /// </summary>
        protected static void OpenBrowser(string url)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
                Process.Start("open", url);
                return;
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                Process.Start(new ProcessStartInfo("cmd", $"/c start \"\" \"{url}\"") { CreateNoWindow = true });
                return;
            }
            Process.Start("xdg-open", url);
        }
    }

    /// <summary>
    /// Lists registered dashboard workspaces and discovered transforms.
    /// </summary>
    internal sealed class DashboardListCommand : DashboardCommandBase<DashboardListSettings>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="DashboardListCommand"/> class.
        /// </summary>
        public DashboardListCommand(ILogger logger) : base(logger)
        {
        }

        /// <inheritdoc/>
        protected override Task<int> RunAsync(DashboardListSettings settings, CancellationToken cancellationToken)
        {
            ResolveDashboardDataRoot();
            var result = DashboardManager.List();
            if (settings.Json) {
                WriteJson(result);
                return Task.FromResult(0);
            }
            if (result.Workspaces.Count == 0) {
                LogInfo("No Compose transforms registered.");
                return Task.FromResult(0);
            }
            foreach (var item in result.Workspaces) {
                LogInfo($"{item.Workspace.DisplayName}  {item.Workspace.WorkspaceDirectory}");
                foreach (var transform in item.Transforms.OrderByDescending(transform => transform.UpdatedAt)) {
                    LogInfo($"  {DisplayName(transform)}  {transform.StatusPresentation.Label}  "
                        + $"{transform.CompletedTargetCount}/{transform.TargetCount} done  id: {transform.Id}");
                }
            }
            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Starts or reuses the machine-local dashboard.
    /// </summary>
    internal sealed class DashboardStartCommand : DashboardCommandBase<DashboardStartSettings>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="DashboardStartCommand"/> class.
        /// </summary>
        public DashboardStartCommand(ILogger logger) : base(logger)
        {
        }

        /// <inheritdoc/>
        protected override async Task<int> RunAsync(DashboardStartSettings settings, CancellationToken cancellationToken)
        {
            ResolveDashboardDataRoot();
            var result = await DashboardManager.StartAsync(
                settings.View,
                new DashboardServerOptions {
                    Host = settings.Host,
                    Port = settings.Port,
                    AllowServerReplacement = !settings.NoReplace
                },
                settings.Force,
                cancellationToken);
            if (!settings.Json && !string.IsNullOrWhiteSpace(result.Warning)) {
                Logger.LogWarning("{Message}", result.Warning);
            }
            if (settings.Browser) {
                OpenBrowser(result.Url);
            }
            if (settings.Json) {
                WriteJson(result);
            }
            else {
                LogInfo(result.Url);
            }
            return 0;
        }
    }

    /// <summary>
    /// Shows whether the machine-local dashboard is running.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="DashboardStatusCommand"/> class.
    /// </remarks>
    internal sealed class DashboardStatusCommand(ILogger logger) : DashboardCommandBase<DashboardStatusSettings>(logger)
    {

        /// <inheritdoc/>
        protected override async Task<int> RunAsync(DashboardStatusSettings settings, CancellationToken cancellationToken)
        {
            ResolveDashboardDataRoot();
            var result = await DashboardManager.GetStatusAsync(cancellationToken);
            if (settings.Json) {
                WriteJson(result);
            }
            else if (result.Running) {
                LogInfo($"dashboard running on http://{result.Server.Host}:{result.Server.Port}");
                LogInfo($"  server id: {result.Server.ServerId}");
                LogInfo($"  workspaces: {result.Workspaces.Count}");
            }
            else {
                LogInfo("dashboard stopped");
                LogInfo($"  registered workspaces: {result.Workspaces.Count}");
            }
            return 0;
        }
    }

    /// <summary>
    /// Stops the machine-local dashboard if it is running.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="DashboardStopCommand"/> class.
    /// </remarks>
    internal sealed class DashboardStopCommand(ILogger logger) : DashboardCommandBase<DashboardStopSettings>(logger)
    {

        /// <inheritdoc/>
        protected override async Task<int> RunAsync(DashboardStopSettings settings, CancellationToken cancellationToken)
        {
            ResolveDashboardDataRoot();
            var result = await DashboardManager.StopAsync(settings.Force, cancellationToken);
            if (!settings.Json && !string.IsNullOrWhiteSpace(result.Warning)) {
                Logger.LogWarning("{Message}", result.Warning);
            }
            if (!result.Stopped && !result.MetadataDeleted && result.ServerId is not null) {
                return WriteError("dashboard_stop_failed", result.Message,
                    CommandErrorCategory.Operational);
            }
            if (settings.Json) {
                WriteJson(result);
            }
            else {
                LogInfo(result.Stopped ? "dashboard stopped" : "dashboard was not running");
            }
            return 0;
        }
    }

    /// <summary>
    /// Runs the internal dashboard web server process.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="DashboardServeCommand"/> class.
    /// </remarks>
    internal sealed class DashboardServeCommand(ILogger logger) : DashboardCommandBase<DashboardServeSettings>(logger)
    {
        /// <inheritdoc/>
        protected override async Task<int> RunAsync(DashboardServeSettings settings, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(settings.ServerId) || string.IsNullOrWhiteSpace(settings.Token)) {
                return WriteUsageError("missing_dashboard_serve_state", "`compose dashboard serve` requires `--server-id` and `--token`.",
                    "Start the dashboard with `compose dashboard start`.");
            }
            ResolveDashboardDataRoot();
            var server = new ComposeDashboardServer(
                new DashboardServerOptions {
                    Host = settings.Host,
                    Port = settings.Port,
                    ServerId = settings.ServerId,
                    Token = settings.Token
                },
                Logger);
            await server.RunAsync(cancellationToken);
            return 0;
        }
    }
}
