////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      dashboard.cs
//
//  Abstract:
//      Dashboard for Compose.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Logging;
using Compose.Storage;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Compose.Cli
{
    /// <summary>
    /// Settings for the local dashboard server.
    /// </summary>
    internal sealed record DashboardServerOptions
    {
        /// <summary>
        /// Loopback host to bind.
        /// </summary>
        public string Host { get; init; } = "127.0.0.1";

        /// <summary>
        /// Default TCP port for the local dashboard.
        /// </summary>
        public const int DefaultPort = 62310;

        /// <summary>
        /// TCP port to bind. Zero explicitly selects an ephemeral local port.
        /// </summary>
        public int Port { get; init; } = DefaultPort;

        /// <summary>
        /// Server id used by health checks.
        /// </summary>
        public string ServerId { get; init; }

        /// <summary>
        /// Internal control token required for side-effecting dashboard requests.
        /// </summary>
        public string Token { get; init; }

        /// <summary>
        /// Whether start may replace an incompatible or unresponsive recorded server.
        /// </summary>
        public bool AllowServerReplacement { get; init; } = true;

        /// <summary>
        /// How long the server may stay idle before exiting.
        /// </summary>
        public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(30);
    }

    /// <summary>
    /// One Copilot model exposed to reusable dashboard actions.
    /// </summary>
    /// <param name="Id">Copilot model id.</param>
    /// <param name="DisplayName">User-facing model name.</param>
    /// <param name="BillingMultiplier">Advertised premium-request multiplier.</param>
    /// <param name="SupportsReasoningEffort">Whether explicit reasoning is supported.</param>
    /// <param name="SupportedReasoningEfforts">Supported reasoning tokens.</param>
    /// <param name="DefaultReasoningEffort">Advertised default reasoning token.</param>
    internal sealed record DashboardAgentModel(
        string Id,
        string DisplayName,
        double? BillingMultiplier,
        bool SupportsReasoningEffort,
        IReadOnlyList<string> SupportedReasoningEfforts,
        string DefaultReasoningEffort);

    /// <summary>
    /// Available Copilot models and the current transform's execution defaults.
    /// </summary>
    /// <param name="Operation">Resource operation name.</param>
    /// <param name="Status">Model discovery status.</param>
    /// <param name="Message">Discovery error, if any.</param>
    /// <param name="Model">Default model for the next action.</param>
    /// <param name="ReasoningEffort">Default reasoning effort for the next action.</param>
    /// <param name="Models">Discovered models.</param>
    internal sealed record DashboardAgentOptions(
        string Operation,
        string Status,
        string Message,
        string Model,
        string ReasoningEffort,
        IReadOnlyList<DashboardAgentModel> Models);

    /// <summary>
    /// Requested Copilot execution preferences for one dashboard action.
    /// </summary>
    internal record DashboardAgentOptionsRequest
    {
        /// <summary>
        /// Copilot model id.
        /// </summary>
        public string Model { get; init; }

        /// <summary>
        /// Optional reasoning effort token.
        /// </summary>
        public string ReasoningEffort { get; init; }
    }

    /// <summary>
    /// Saved iteration identity and optional replacement agent settings.
    /// </summary>
    internal sealed record DashboardIterationRetryRequest : DashboardAgentOptionsRequest
    {
        /// <summary>
        /// Failed or canceled source identity expected when the retry is admitted.
        /// </summary>
        public long IterationId { get; init; }
    }

    /// <summary>
    /// Target selection, context, and Copilot preferences for one transform iteration.
    /// </summary>
    internal record DashboardIterationRequest
    {
        /// <summary>
        /// Copilot model id.
        /// </summary>
        public string Model { get; init; }

        /// <summary>
        /// Optional reasoning effort token.
        /// </summary>
        public string ReasoningEffort { get; init; }

        /// <summary>
        /// Optional run guidance applied to this iteration.
        /// </summary>
        public string Guidance { get; init; }

        /// <summary>
        /// Saved contract displayed when the Run dialog opened.
        /// </summary>
        public string ExpectedContractDigest { get; init; }

        /// <summary>
        /// Exact target ids selected from the current executable catalog.
        /// </summary>
        public IReadOnlyList<string> SelectedTargetIds { get; init; } = [];

        /// <summary>
        /// Optional execution-context sections selected for the new iteration.
        /// </summary>
        public IReadOnlyList<string> InitialContextKinds { get; init; } =
            TransformIterationContextKinds.All;
    }

    /// <summary>
    /// Revision-bound feedback packages selected for one review iteration.
    /// </summary>
    internal sealed record DashboardReviewIterationRequest : DashboardIterationRequest
    {
        /// <summary>
        /// Completed source iteration displayed by the submission dialog.
        /// </summary>
        public long SourceIterationId { get; init; }

        /// <summary>
        /// Review projection revision displayed by the submission dialog.
        /// </summary>
        public string ReviewRevision { get; init; }

        /// <summary>
        /// Validation finding projection revision displayed by the submission dialog.
        /// </summary>
        public string FindingsRevision { get; init; }

        /// <summary>
        /// Decision revision displayed by the submission dialog.
        /// </summary>
        public int ExpectedDecisionRevision { get; init; }

        /// <summary>
        /// Server-issued requested-feedback scope keys selected for submission.
        /// </summary>
        public IReadOnlyList<string> SelectedScopeKeys { get; init; } = [];
    }

    /// <summary>
    /// Inputs for a new review without a transform contract.
    /// </summary>
    internal sealed record DashboardReviewStartRequest : DashboardAgentOptionsRequest
    {
        /// <summary>
        /// Repository or multi-target workspace to analyze.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Comparison baseline; omitted means HEAD.
        /// </summary>
        public string FromCommit { get; init; }

        /// <summary>
        /// Committed endpoint; omitted means the working tree.
        /// </summary>
        public string ToCommit { get; init; }

        /// <summary>
        /// Optional context explaining the intended changes.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Exact workspace target ids selected in the review dialog.
        /// </summary>
        public IReadOnlyList<string> SelectedTargetIds { get; init; } = [];
    }

    /// <summary>
    /// Adds dashboard model preferences to the shared refinement request.
    /// </summary>
    internal sealed record DashboardReviewRefinementRequest : TransformReviewRefinementRequest
    {
        /// <summary>
        /// Copilot model id selected for this refinement.
        /// </summary>
        public string Model { get; init; }
        /// <summary>
        /// Optional reasoning effort token.
        /// </summary>
        public string ReasoningEffort { get; init; }
    }

    /// <summary>
    /// Server-lifetime Copilot model catalog and action validation.
    /// </summary>
    internal sealed class DashboardAgentDefaults
    {
        /// <summary>
        /// Models currently available to dashboard actions.
        /// </summary>
        private IReadOnlyList<ModelDescriptor> models = [ModelDescriptor.Auto];

        /// <summary>
        /// Current discovery status.
        /// </summary>
        private string status = "loading";

        /// <summary>
        /// Current discovery error, if any.
        /// </summary>
        private string message;

        /// <summary>
        /// Guards the mutable catalog and selected defaults.
        /// </summary>
        private readonly Lock stateLock = new();

        /// <summary>
        /// Logger for discovery failures.
        /// </summary>
        private readonly ILogger logger;

        /// <summary>
        /// Creates server-lifetime execution defaults.
        /// </summary>
        internal DashboardAgentDefaults(ILogger logger)
        {
            this.logger = logger;
        }

        /// <summary>
        /// Discovers Copilot models without blocking dashboard startup.
        /// </summary>
        internal async Task WarmAsync(CancellationToken cancellationToken)
        {
            try {
                var cliPath = await CopilotResolver.TryInstallCliIfNeededAsync(
                    dataRoot: StorageUtils.ResolveDataRoot(),
                    logger: logger,
                    cancellationToken: cancellationToken);
                if (string.IsNullOrWhiteSpace(cliPath)) {
                    throw new InvalidOperationException("GitHub Copilot CLI is not available.");
                }
                await using var client = new Copilot(
                    cliPath: cliPath,
                    workspaceDir: Directory.GetCurrentDirectory(),
                    logger: logger);
                var discovered = await client.ListModelsAsync(cancellationToken);
                lock (stateLock) {
                    models = [
                        ModelDescriptor.Auto,
                        .. discovered.Where(candidate =>
                            !ModelDescriptor.IsAuto(candidate))
                    ];
                    status = "ready";
                    message = null;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            }
            catch (Exception exception) {
                logger?.LogWarning(exception, "Dashboard Copilot model discovery failed.");
                lock (stateLock) {
                    status = "error";
                    message = exception.Message;
                    models = [ModelDescriptor.Auto];
                }
            }
        }

        /// <summary>
        /// Returns the current action defaults and discovered model catalog.
        /// </summary>
        internal DashboardAgentOptions Get(TransformRunAgentSelection selection = null)
        {
            lock (stateLock) {
                var model = models.Any(candidate => string.Equals(
                    candidate.Id,
                    selection?.Model,
                    StringComparison.OrdinalIgnoreCase))
                    ? selection.Model
                    : ModelDescriptor.AutoModelId;
                var descriptor = models.First(candidate => string.Equals(
                    candidate.Id,
                    model,
                    StringComparison.OrdinalIgnoreCase));
                var reasoningEffort = NormalizeReasoningEffort(selection?.ReasoningEffort);
                if (ModelDescriptor.IsAuto(descriptor)
                    || !descriptor.SupportsReasoningEffort
                    || (descriptor.SupportedReasoningEfforts.Count > 0
                        && !descriptor.SupportedReasoningEfforts.Contains(
                            reasoningEffort,
                            StringComparer.OrdinalIgnoreCase))) {
                    reasoningEffort = null;
                }
                return new DashboardAgentOptions(
                    "agent.options",
                    status,
                    message,
                    model,
                    reasoningEffort,
                    [.. models.Select(candidate => new DashboardAgentModel(
                        candidate.Id,
                        candidate.DisplayName,
                        candidate.BillingMultiplier,
                        candidate.SupportsReasoningEffort,
                        candidate.SupportedReasoningEfforts,
                        candidate.DefaultReasoningEffort))]);
            }
        }

        /// <summary>
        /// Validates preferences selected by a dashboard action.
        /// </summary>
        internal TransformRunAgentOptions Select(DashboardAgentOptionsRequest request)
        {
            request ??= new DashboardAgentOptionsRequest();
            lock (stateLock) {
                var selectedModel = request.Model.TrimToNull() ?? ModelDescriptor.AutoModelId;
                var descriptor = models.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, selectedModel, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Copilot model `{selectedModel}` is not available.");
                var selectedEffort = ParseReasoningEffort(request.ReasoningEffort);
                if (ModelDescriptor.IsAuto(descriptor)) {
                    selectedEffort = null;
                }
                else if (selectedEffort is not null) {
                    var token = ModelDescriptor.GetReasoningEffortToken(selectedEffort);
                    if (!descriptor.SupportsReasoningEffort
                        || (descriptor.SupportedReasoningEfforts.Count > 0
                            && !descriptor.SupportedReasoningEfforts.Contains(
                                token,
                                StringComparer.OrdinalIgnoreCase))) {
                        throw new ArgumentException(
                            $"Copilot model `{descriptor.DisplayName}` does not support reasoning effort `{token}`.");
                    }
                }
                return new TransformRunAgentOptions(descriptor.Id, selectedEffort);
            }
        }

        /// <summary>
        /// Normalizes persisted reasoning names to dashboard option tokens.
        /// </summary>
        private static string NormalizeReasoningEffort(string value) =>
            value?.Trim().ToLowerInvariant() switch {
                "extrahigh" => "xhigh",
                "none" or "low" or "medium" or "high" or "xhigh" => value.Trim().ToLowerInvariant(),
                _ => null
            };

        /// <summary>
        /// Parses one dashboard reasoning token.
        /// </summary>
        private static ReasoningEffort? ParseReasoningEffort(string value) =>
            value?.Trim().ToLowerInvariant() switch {
                null or "" or "default" => null,
                "none" => ReasoningEffort.None,
                "low" => ReasoningEffort.Low,
                "medium" => ReasoningEffort.Medium,
                "high" => ReasoningEffort.High,
                "xhigh" => ReasoningEffort.ExtraHigh,
                _ => throw new ArgumentException($"Unsupported reasoning effort `{value}`.")
            };
    }

    /// <summary>
    /// Coordinates the machine-local dashboard process.
    /// </summary>
    internal static class DashboardManager
    {
        /// <summary>
        /// User preference key controlling the global dashboard theme.
        /// </summary>
        private const string ThemePreferenceKey = "dashboard.theme";
        /// <summary>
        /// User preference key controlling horizontal dashboard navigation.
        /// </summary>
        private const string HorizontalNavigationPreferenceKey = "dashboard.horizontal_navigation";
        /// <summary>
        /// User preference key controlling review-page region context.
        /// </summary>
        private const string ShowReviewContextPreferenceKey = "dashboard.review.show_surrounding_context";
        /// <summary>
        /// User preference key controlling compact repeated review-page changes.
        /// </summary>
        private const string CompactReviewChangesPreferenceKey = "dashboard.review.compact_repeated_changes";
        /// <summary>
        /// User preference key controlling multiple compact review examples.
        /// </summary>
        private const string ShowMultipleCompactExamplesPreferenceKey = "dashboard.review.show_multiple_examples";
        /// <summary>
        /// User preference key controlling review occurrence grouping by changed file.
        /// </summary>
        private const string GroupReviewOccurrencesByFilePreferenceKey = "dashboard.review.group_occurrences_by_file";
        /// <summary>
        /// User preference key placing feedback buttons beside Review descriptions.
        /// </summary>
        private const string InlineReviewFeedbackButtonsPreferenceKey = "dashboard.review.inline_feedback_buttons";
        /// <summary>
        /// User preference key controlling Progress target outcomes.
        /// </summary>
        private const string ShowPerTargetOutcomesPreferenceKey = "dashboard.progress.show_per_target_outcomes";
        /// <summary>
        /// User preference key controlling the shared dashboard diff layout.
        /// </summary>
        private const string DiffLayoutPreferenceKey = "dashboard.diff.layout";
        /// <summary>
        /// User preference key controlling visible whitespace in Changes.
        /// </summary>
        private const string ShowDiffWhitespacePreferenceKey = "dashboard.changes.show_whitespace";
        /// <summary>
        /// User preference key controlling edit-region markers in Changes.
        /// </summary>
        private const string ShowDiffEditRegionsPreferenceKey = "dashboard.changes.show_edit_regions";
        /// <summary>
        /// User preference key controlling evidence markers in Changes.
        /// </summary>
        private const string ShowDiffEvidencePreferenceKey = "dashboard.changes.show_evidence";
        /// <summary>
        /// File name for persisted server metadata.
        /// </summary>
        private const string ServerFileName = "server.json";
        /// <summary>
        /// File name for the single-instance lock.
        /// </summary>
        private const string LockFileName = "dashboard.lock";
        /// <summary>
        /// Directory name for dashboard server logs.
        /// </summary>
        private const string LogsDirectoryName = "logs";
        /// <summary>
        /// File name for the latest dashboard server log.
        /// </summary>
        private const string CurrentLogFileName = "server.log";

        /// <summary>
        /// Guards the configured data root and transform service cache.
        /// </summary>
        private static readonly Lock transformServiceCacheLock = new();
        /// <summary>
        /// Serializes root database reads with destructive database replacement.
        /// </summary>
        private static readonly Lock rootDatabaseOperationLock = new();
        /// <summary>
        /// Serializes user-triggered runtime update actions.
        /// </summary>
        private static readonly SemaphoreSlim runtimeUpdateLock = new(1, 1);

        /// <summary>
        /// Reused transform services, with at most one entry per catalog transform.
        /// </summary>
        private static readonly Dictionary<string, DashboardTransformServiceCacheEntry> transformServices =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Timeout for dashboard health requests.
        /// </summary>
        private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(2);
        /// <summary>
        /// Timeout for dashboard server startup.
        /// </summary>
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);
        /// <summary>
        /// Timeout for confirming dashboard server shutdown.
        /// </summary>
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Current Compose transform user-data root for dashboard state and logs.
        /// </summary>
        private static string currentDataRoot;

        /// <summary>
        /// Gets the configured dashboard data root, resolving the OS default on first use.
        /// </summary>
        internal static string CurrentDataRoot
        {
            get {
                lock (transformServiceCacheLock) {
                    currentDataRoot ??= PathUtils.Normalize(StorageUtils.ResolveDataRoot());
                    return currentDataRoot;
                }
            }
        }

        /// <summary>
        /// Gets the dashboard user-local state directory.
        /// </summary>
        internal static string DashboardStateDirectory =>
            StorageUtils.GetDashboardDirectoryForDataRoot(CurrentDataRoot);

        /// <summary>
        /// Gets the persisted server metadata file path.
        /// </summary>
        internal static string ServerFilePath => Path.Combine(DashboardStateDirectory, ServerFileName);
        /// <summary>
        /// Gets the single-instance lock file path.
        /// </summary>
        internal static string LockFilePath => Path.Combine(DashboardStateDirectory, LockFileName);
        /// <summary>
        /// Gets the dashboard server log directory.
        /// </summary>
        internal static string LogsDirectoryPath => Path.Combine(DashboardStateDirectory, LogsDirectoryName);
        /// <summary>
        /// Gets the latest dashboard server log path.
        /// </summary>
        internal static string CurrentLogFilePath => Path.Combine(LogsDirectoryPath, CurrentLogFileName);

        /// <summary>
        /// Transform service creation boundary.
        /// </summary>
        private static Func<DashboardTransformServiceIdentity, TransformService> transformServiceFactory =
            CreateServiceFromIdentity;

        /// <summary>
        /// JSON serialization options for dashboard state and API payloads.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Converters = {
                new JsonStringEnumConverter()
            }
        };

        /// <summary>
        /// Ensures the hub is running, registers the workspace, and returns a focused URL.
        /// </summary>
        internal static async Task<DashboardStartResult> StartAsync(
            string route,
            DashboardServerOptions options,
            bool force,
            CancellationToken cancellationToken)
        {
            EnsureDataRootConfigured();
            Directory.CreateDirectory(DashboardStateDirectory);
            using var dashboardLock = AcquireLock();
            DashboardServerMetadata metadata = null;
            var started = false;
            string warning = null;
            var existing = LoadServerMetadata();
            if (existing is not null) {
                var healthy = await IsHealthyAsync(existing, cancellationToken);
                if (healthy
                    && IsCompatibleServer(existing)
                    && IsRequestedServer(existing, options)) {
                    metadata = existing;
                }
                else {
                    if (!options.AllowServerReplacement) {
                        throw new DashboardShutdownException("dashboard_restart_required",
                            "An existing dashboard server cannot be reused without replacement. "
                            + "Close or restart that server explicitly; --no-replace leaves it unchanged.");
                    }
                    warning = await StopExistingServerForStartAsync(
                        existing,
                        healthy,
                        GetReplacementReason(existing, healthy, options),
                        force,
                        cancellationToken);
                }
            }
            if (metadata is null) {
                metadata = await StartServerAsync(options, cancellationToken);
                started = true;
            }
            var url = BuildDashboardUrl(metadata, route);
            return new DashboardStartResult {
                Url = url,
                Started = started,
                ServerId = metadata.ServerId,
                Host = metadata.Host,
                Port = metadata.Port,
                Warning = warning
            };
        }

        /// <summary>
        /// Gets the current hub status.
        /// </summary>
        internal static async Task<DashboardStatusResult> GetStatusAsync(CancellationToken cancellationToken)
        {
            var metadata = LoadServerMetadata();
            var running = metadata is not null && await IsHealthyAsync(metadata, cancellationToken);
            IReadOnlyList<DashboardWorkspaceEntry> workspaces;
            try {
                workspaces = CreateDashboardWorkspaceEntries(OpenCatalogService().GetSnapshot().Workspaces);
            }
            catch (Exception ex) when (ex is IOException
                or InvalidDataException
                or InvalidOperationException
                or UnauthorizedAccessException) {
                workspaces = [];
            }
            return new DashboardStatusResult {
                Running = running,
                Server = running ? metadata : null,
                Workspaces = workspaces
            };
        }

        /// <summary>
        /// Stops the current dashboard, if one is running.
        /// </summary>
        internal static async Task<DashboardStopResult> StopAsync(bool force, CancellationToken cancellationToken)
        {
            using var dashboardLock = AcquireLock();
            var metadata = LoadServerMetadata();
            if (metadata is null) {
                return new DashboardStopResult { Stopped = false };
            }
            var healthy = await IsHealthyAsync(metadata, cancellationToken);
            var stopped = await StopRecordedServerAsync(metadata, healthy, force, cancellationToken);
            return new DashboardStopResult {
                Stopped = stopped.Stopped,
                ServerId = metadata.ServerId,
                Pid = metadata.Pid,
                MetadataDeleted = stopped.MetadataDeleted,
                Message = stopped.Message,
                Warning = stopped.Warning
            };
        }

        /// <summary>
        /// Reads catalog presence for the initial Home layout.
        /// </summary>
        internal static bool? GetInitialTransformPresence()
        {
            lock (rootDatabaseOperationLock) {
                try {
                    return RootDatabase.OpenForDataRoot(CurrentDataRoot).HasTransforms();
                }
                catch (Exception ex) when (ex is IOException
                    or InvalidDataException
                    or InvalidOperationException
                    or UnauthorizedAccessException) {
                    Trace.TraceWarning("Failed to read initial dashboard catalog state: {0}", ex.Message);
                    return null;
                }
            }
        }

        /// <summary>
        /// Lists registered workspaces and currently discovered transforms.
        /// </summary>
        internal static DashboardListResult List()
        {
            lock (rootDatabaseOperationLock) {
                var snapshot = OpenCatalogService().GetSnapshot();
                PruneServiceCache(snapshot.Workspaces);
                var workspaces = snapshot.Workspaces
                    .Select(CreateDashboardWorkspaceWithTransforms)
                    .ToList();
                return new DashboardListResult { Workspaces = workspaces };
            }
        }

        /// <summary>
        /// Loads raw root-catalog rows for recovery scheduling without probing transform databases.
        /// </summary>
        internal static DashboardListResult ListRecoveryCatalog(bool includeAllTransforms)
        {
            lock (rootDatabaseOperationLock) {
                var dataRoot = CurrentDataRoot;
                var snapshot = TransformCatalogService.ProjectSnapshot(
                    dataRoot,
                    RootDatabase.OpenForDataRoot(dataRoot)
                        .LoadRecoverySnapshot(includeAllTransforms),
                    probeCompatibility: false);
                return new DashboardListResult {
                    Workspaces = [.. snapshot.Workspaces
                        .Where(workspace => workspace.Transforms.Count > 0)
                        .Select(CreateDashboardWorkspaceWithTransforms)]
                };
            }
        }

        /// <summary>
        /// Builds transform-independent dashboard health.
        /// </summary>
        internal static async Task<DashboardRuntimeHealth> GetRuntimeHealthAsync()
        {
            var cliHealth = await CopilotResolver.GetHealthStatusAsync();
            var updateState = CreateRuntimeUpdateState(cliHealth);
            var rootDatabasePath = StorageUtils.GetRootDatabasePathForDataRoot(CurrentDataRoot);
            var health = new DashboardRuntimeHealth {
                LastEventSequence = 0,
                ComposeVersion = VersionUtils.GetSimpleComposeVersion(),
                ComposeHome = CurrentDataRoot,
                ComposeCliPath = VersionUtils.GetComposeCliPath(),
                CopilotSdkVersion = VersionUtils.GetCopilotSdkVersion(),
                CopilotCliPath = cliHealth.Path,
                CopilotCliVersion = cliHealth.Version,
                CopilotCliReady = cliHealth.Ready,
                CopilotCliError = cliHealth.Error,
                CopilotCliManaged = updateState.ManagedCliActive,
                CopilotCliUpdate = updateState.CopilotCli,
                StorageVersion = StorageUtils.Version,
                RootDatabasePath = rootDatabasePath,
            };
            try {
                lock (rootDatabaseOperationLock) {
                    OpenCatalogService().GetSnapshot();
                }
                return health with {
                    RootDatabaseState = "readable"
                };
            }
            catch (Exception ex) when (ex is IOException
                or InvalidDataException
                or InvalidOperationException
                or UnauthorizedAccessException) {
                return health with {
                    RootDatabaseState = "unavailable",
                    RootDatabaseError = ex.Message.TrimToNull() ?? ex.GetType().Name
                };
            }
        }

        /// <summary>
        /// Verifies or repairs the SDK-required Compose-managed Copilot CLI.
        /// </summary>
        internal static Task<DashboardRuntimeUpdateResult> UpdateManagedCopilotCliAsync(
            CancellationToken cancellationToken) =>
            RunRuntimeUpdateAsync(async token => {
                var managedCliPath = GetRequiredManagedCliPath();
                if (!File.Exists(managedCliPath)) {
                    throw new InvalidOperationException(CreateManagedCliMissingReason());
                }
                CopilotResolver.InstallStatus installStatus = null;
                var resolved = await CopilotResolver.TryInstallCliIfNeededAsync(
                    dataRoot: CurrentDataRoot,
                    onStatusChanged: status => installStatus = status,
                    allowPathFallback: false,
                    logger: Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                    cancellationToken: token);
                if (resolved is null) {
                    throw new InvalidOperationException(
                        installStatus?.ErrorMessage.TrimToNull()
                        ?? "The Compose-managed Copilot CLI update failed.");
                }
                if (!DashboardPathsEqual(resolved, managedCliPath)) {
                    throw new InvalidOperationException(
                        "Compose did not resolve the expected managed Copilot CLI path.");
                }
                CopilotResolver.InvalidateHealthStatus();
                var health = await CopilotResolver.GetHealthStatusAsync();
                return new DashboardRuntimeUpdateResult {
                    Succeeded = health.Ready is true,
                    Message = health.Ready is true
                        ? $"Compose-managed GitHub Copilot CLI {health.Version} is ready."
                        : health.Error ?? "The Compose-managed GitHub Copilot CLI is unavailable."
                };
            }, cancellationToken);

        /// <summary>
        /// Recreates the root Compose database from readable transform databases.
        /// </summary>
        internal static DashboardDatabaseRebuildResult RebuildDatabase()
        {
            lock (rootDatabaseOperationLock) {
                var rootDatabasePath = StorageUtils.GetRootDatabasePathForDataRoot(CurrentDataRoot);
                lock (transformServiceCacheLock) {
                    transformServices.Clear();
                }
                RootDatabase.ClearPoolForDataRoot(CurrentDataRoot);
                DeleteRootDatabaseFile(rootDatabasePath);
                DeleteRootDatabaseFile(rootDatabasePath + "-wal");
                DeleteRootDatabaseFile(rootDatabasePath + "-shm");
                try {
                    var rebuild = TransformCatalogService.RebuildForDataRoot(CurrentDataRoot);
                    return new DashboardDatabaseRebuildResult {
                        TransformCount = rebuild.TransformCount,
                        WorkspaceCount = rebuild.WorkspaceCount,
                        DeletedTransformCount = rebuild.DeletedTransformCount,
                        Errors = rebuild.Errors,
                    };
                }
                catch {
                    RootDatabase.ClearPoolForDataRoot(CurrentDataRoot);
                    DeleteRootDatabaseFile(rootDatabasePath);
                    DeleteRootDatabaseFile(rootDatabasePath + "-wal");
                    DeleteRootDatabaseFile(rootDatabasePath + "-shm");
                    throw;
                }
            }
        }

        /// <summary>
        /// Reads all saved preferences before the dashboard's first render.
        /// </summary>
        internal static DashboardUserPreferences GetInitialUserPreferences(out string error)
        {
            lock (rootDatabaseOperationLock) {
                try {
                    error = null;
                    return LoadUserPreferences(RootDatabase.OpenForDataRoot(CurrentDataRoot));
                }
                catch (Exception ex) when (ex is IOException
                    or InvalidDataException
                    or InvalidOperationException
                    or UnauthorizedAccessException) {
                    error = ex.Message;
                    Trace.TraceWarning("Failed to read initial dashboard preferences: {0}", error);
                    return null;
                }
            }
        }

        /// <summary>
        /// Loads user-owned dashboard preferences from the root Compose database.
        /// </summary>
        internal static DashboardUserPreferences GetUserPreferences()
        {
            lock (rootDatabaseOperationLock) {
                var rootDatabase = RootDatabase.OpenForDataRoot(CurrentDataRoot);
                return LoadUserPreferences(rootDatabase);
            }
        }

        /// <summary>
        /// Applies one partial user-preference update and returns the complete current state.
        /// </summary>
        internal static DashboardUserPreferences UpdateUserPreferences(
            DashboardUserPreferencesUpdate update)
        {
            ArgumentNullException.ThrowIfNull(update, nameof(update));
            if (update.Theme is null
                && update.HorizontalNavigation is null
                && update.ShowReviewContext is null
                && update.CompactReviewChanges is null
                && update.ShowMultipleCompactExamples is null
                && update.GroupReviewOccurrencesByFile is null
                && update.InlineReviewFeedbackButtons is null
                && update.ShowPerTargetOutcomes is null
                && update.DiffLayout is null
                && update.ShowDiffWhitespace is null
                && update.ShowDiffEditRegions is null
                && update.ShowDiffEvidence is null) {
                throw new ArgumentException("At least one dashboard preference is required.", nameof(update));
            }
            lock (rootDatabaseOperationLock) {
                var theme = update.Theme is null ? null : NormalizeTheme(update.Theme);
                var rootDatabase = RootDatabase.OpenForDataRoot(CurrentDataRoot);
                if (theme is not null) {
                    rootDatabase.UpsertUserPreference(
                        ThemePreferenceKey,
                        JsonSerializer.Serialize(theme, JsonOptions));
                }
                if (update.HorizontalNavigation is bool horizontalNavigation) {
                    rootDatabase.UpsertUserPreference(
                        HorizontalNavigationPreferenceKey,
                        JsonSerializer.Serialize(horizontalNavigation, JsonOptions));
                }
                if (update.ShowReviewContext is bool showReviewContext) {
                    rootDatabase.UpsertUserPreference(
                        ShowReviewContextPreferenceKey,
                        JsonSerializer.Serialize(showReviewContext, JsonOptions));
                }
                if (update.CompactReviewChanges is bool compactReviewChanges) {
                    rootDatabase.UpsertUserPreference(
                        CompactReviewChangesPreferenceKey,
                        JsonSerializer.Serialize(compactReviewChanges, JsonOptions));
                }
                if (update.ShowMultipleCompactExamples is bool showMultipleCompactExamples) {
                    rootDatabase.UpsertUserPreference(
                        ShowMultipleCompactExamplesPreferenceKey,
                        JsonSerializer.Serialize(showMultipleCompactExamples, JsonOptions));
                }
                if (update.GroupReviewOccurrencesByFile is bool groupReviewOccurrencesByFile) {
                    rootDatabase.UpsertUserPreference(
                        GroupReviewOccurrencesByFilePreferenceKey,
                        JsonSerializer.Serialize(groupReviewOccurrencesByFile, JsonOptions));
                }
                if (update.InlineReviewFeedbackButtons is bool inlineReviewFeedbackButtons) {
                    rootDatabase.UpsertUserPreference(
                        InlineReviewFeedbackButtonsPreferenceKey,
                        JsonSerializer.Serialize(inlineReviewFeedbackButtons, JsonOptions));
                }
                if (update.ShowPerTargetOutcomes is bool showPerTargetOutcomes) {
                    rootDatabase.UpsertUserPreference(
                        ShowPerTargetOutcomesPreferenceKey,
                        JsonSerializer.Serialize(showPerTargetOutcomes, JsonOptions));
                }
                if (update.DiffLayout is string diffLayout) {
                    rootDatabase.UpsertUserPreference(
                        DiffLayoutPreferenceKey,
                        JsonSerializer.Serialize(NormalizeDiffLayout(diffLayout), JsonOptions));
                }
                if (update.ShowDiffWhitespace is bool showDiffWhitespace) {
                    rootDatabase.UpsertUserPreference(
                        ShowDiffWhitespacePreferenceKey,
                        JsonSerializer.Serialize(showDiffWhitespace, JsonOptions));
                }
                if (update.ShowDiffEditRegions is bool showDiffEditRegions) {
                    rootDatabase.UpsertUserPreference(
                        ShowDiffEditRegionsPreferenceKey,
                        JsonSerializer.Serialize(showDiffEditRegions, JsonOptions));
                }
                if (update.ShowDiffEvidence is bool showDiffEvidence) {
                    rootDatabase.UpsertUserPreference(
                        ShowDiffEvidencePreferenceKey,
                        JsonSerializer.Serialize(showDiffEvidence, JsonOptions));
                }
                return LoadUserPreferences(rootDatabase);
            }
        }

        /// <summary>
        /// Loads the complete dashboard preference snapshot from one open root database.
        /// </summary>
        private static DashboardUserPreferences LoadUserPreferences(
            RootDatabase rootDatabase)
        {
            return new DashboardUserPreferences {
                Theme = LoadStringPreference(
                    rootDatabase,
                    ThemePreferenceKey,
                    defaultValue: "system",
                    NormalizeTheme),
                HorizontalNavigation = LoadBooleanPreference(
                    rootDatabase,
                    HorizontalNavigationPreferenceKey,
                    defaultValue: false),
                ShowReviewContext = LoadBooleanPreference(
                    rootDatabase,
                    ShowReviewContextPreferenceKey,
                    defaultValue: false),
                CompactReviewChanges = LoadBooleanPreference(
                    rootDatabase,
                    CompactReviewChangesPreferenceKey,
                    defaultValue: true),
                ShowMultipleCompactExamples = LoadBooleanPreference(
                    rootDatabase,
                    ShowMultipleCompactExamplesPreferenceKey,
                    defaultValue: true),
                GroupReviewOccurrencesByFile = LoadBooleanPreference(
                    rootDatabase,
                    GroupReviewOccurrencesByFilePreferenceKey,
                    defaultValue: true),
                InlineReviewFeedbackButtons = LoadBooleanPreference(
                    rootDatabase,
                    InlineReviewFeedbackButtonsPreferenceKey,
                    defaultValue: false),
                ShowPerTargetOutcomes = LoadBooleanPreference(
                    rootDatabase,
                    ShowPerTargetOutcomesPreferenceKey,
                    defaultValue: false),
                DiffLayout = LoadStringPreference(
                    rootDatabase,
                    DiffLayoutPreferenceKey,
                    defaultValue: "inline",
                    NormalizeDiffLayout),
                ShowDiffWhitespace = LoadBooleanPreference(
                    rootDatabase,
                    ShowDiffWhitespacePreferenceKey,
                    defaultValue: false),
                ShowDiffEditRegions = LoadBooleanPreference(
                    rootDatabase,
                    ShowDiffEditRegionsPreferenceKey,
                    defaultValue: false),
                ShowDiffEvidence = LoadBooleanPreference(
                    rootDatabase,
                    ShowDiffEvidencePreferenceKey,
                    defaultValue: true)
            };
        }

        /// <summary>
        /// Loads one optional boolean preference without accepting malformed stored JSON.
        /// </summary>
        private static bool LoadBooleanPreference(
            RootDatabase rootDatabase,
            string key,
            bool defaultValue)
        {
            var valueJson = rootDatabase.LoadUserPreference(key);
            if (valueJson is null) {
                return defaultValue;
            }
            try {
                return JsonSerializer.Deserialize<bool>(valueJson, JsonOptions);
            }
            catch (JsonException exception) {
                throw new InvalidDataException(
                    $"Dashboard user preference `{key}` is not a boolean JSON value.",
                    exception);
            }
        }

        /// <summary>
        /// Loads and validates one persisted string preference.
        /// </summary>
        private static string LoadStringPreference(
            RootDatabase rootDatabase,
            string key,
            string defaultValue,
            Func<string, string> normalize)
        {
            var valueJson = rootDatabase.LoadUserPreference(key);
            if (valueJson is null) {
                return defaultValue;
            }
            try {
                return normalize(JsonSerializer.Deserialize<string>(valueJson, JsonOptions));
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException) {
                throw new InvalidDataException(
                    $"Dashboard user preference `{key}` is not a supported JSON value.",
                    exception);
            }
        }

        /// <summary>
        /// Normalizes one supported dashboard theme token.
        /// </summary>
        private static string NormalizeTheme(string value)
        {
            return value?.Trim().ToLowerInvariant() switch {
                "system" => "system",
                "compose-light" => "compose-light",
                "compose-dark" => "compose-dark",
                _ => throw new ArgumentException($"Unsupported dashboard theme `{value}`.")
            };
        }

        /// <summary>
        /// Normalizes one supported dashboard diff layout token.
        /// </summary>
        private static string NormalizeDiffLayout(string value)
        {
            return value?.Trim().ToLowerInvariant() switch {
                "inline" => "inline",
                "side-by-side" => "side-by-side",
                _ => throw new ArgumentException($"Unsupported dashboard diff layout `{value}`.")
            };
        }

        /// <summary>
        /// Deletes one root database file created by a failed rebuild.
        /// </summary>
        private static void DeleteRootDatabaseFile(string path)
        {
            if (File.Exists(path)) {
                File.Delete(path);
            }
        }

        /// <summary>
        /// Configures the data root used by this dashboard process from Compose settings.
        /// </summary>
        internal static void UseSettings(Settings settings)
        {
            ArgumentNullException.ThrowIfNull(settings, nameof(settings));
            var dataRoot = PathUtils.Normalize(StorageUtils.ResolveDataRoot(settings));
            lock (transformServiceCacheLock) {
                if (!string.Equals(currentDataRoot, dataRoot, PathUtils.PathStringComparison)) {
                    transformServices.Clear();
                }
                currentDataRoot = dataRoot;
            }
            EnsureDataRootConfigured();
        }

        /// <summary>
        /// Creates a new dashboard server id.
        /// </summary>
        internal static string CreateServerId() => Guid.NewGuid().ToString("n");

        /// <summary>
        /// Creates a new dashboard authentication token.
        /// </summary>
        internal static string CreateToken() =>
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        /// <summary>
        /// Creates a coarse fingerprint for binaries that must match between launcher and server.
        /// </summary>
        internal static string CreateBinaryStamp()
        {
            var files = new[] {
                Environment.ProcessPath,
                typeof(DashboardManager).Assembly.Location,
                typeof(TransformService).Assembly.Location
            };
            return string.Join("|", files
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Select(path => {
                    var info = new FileInfo(path);
                    return $"{Path.GetFileName(path)}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
                }));
        }

        /// <summary>
        /// Returns whether the recorded server is running the same dashboard-capable binaries.
        /// </summary>
        private static bool IsCompatibleServer(DashboardServerMetadata metadata) =>
            !string.IsNullOrWhiteSpace(metadata?.BinaryStamp)
            && string.Equals(metadata.BinaryStamp, CreateBinaryStamp(), StringComparison.Ordinal);

        /// <summary>
        /// Describes why a recorded server should be replaced before opening the dashboard.
        /// </summary>
        private static string GetReplacementReason(DashboardServerMetadata metadata, bool healthy, DashboardServerOptions options)
        {
            if (healthy && !IsCompatibleServer(metadata)) {
                return "the existing Compose dashboard server was started by different dashboard binaries";
            }
            if (healthy && !IsRequestedServer(metadata, options)) {
                return "the existing Compose dashboard server does not match the requested dashboard endpoint";
            }
            if (!IsRecordedProcessRunning(metadata)) {
                return "the recorded Compose dashboard server is not responding and its process is gone";
            }
            if (IsRecordedProcessIdentity(metadata)) {
                return "the recorded Compose dashboard server process is not responding";
            }
            return "the recorded dashboard metadata points at a live process that cannot be verified as the Compose dashboard server";
        }

        /// <summary>
        /// Returns whether a running server matches the requested dashboard endpoint.
        /// </summary>
        private static bool IsRequestedServer(DashboardServerMetadata metadata, DashboardServerOptions options)
        {
            var requestedHost = NormalizeHost(options.Host);
            var requestedPort = options.Port == 0 ? metadata.Port : ValidatePort(options.Port);
            return string.Equals(metadata.Host, requestedHost, StringComparison.OrdinalIgnoreCase)
                && metadata.Port == requestedPort;
        }

        /// <summary>
        /// Gets a catalog workspace by dashboard workspace id.
        /// </summary>
        internal static DashboardWorkspaceEntry GetWorkspace(string workspaceId)
        {
            return CreateDashboardWorkspaceEntry(OpenCatalogService().GetWorkspace(workspaceId));
        }

        /// <summary>
        /// Gets the reusable service scoped to one exact catalog transform database.
        /// </summary>
        internal static TransformService CreateService(
            DashboardWorkspaceEntry workspace,
            TransformCatalogSummary transform)
        {
            var identity = CreateTransformServiceIdentity(workspace, transform);
            var cacheKey = CreateTransformServiceCacheKey(workspace.WorkspaceId, transform.Id);
            DashboardTransformServiceCacheEntry entry;
            lock (transformServiceCacheLock) {
                RemoveChangedWorkspaceEntries(identity);
                if (!transformServices.TryGetValue(cacheKey, out entry)
                    || !entry.Identity.Matches(identity)) {
                    entry = new DashboardTransformServiceCacheEntry(
                        identity,
                        new Lazy<TransformService>(
                            () => transformServiceFactory(identity),
                            LazyThreadSafetyMode.ExecutionAndPublication));
                    transformServices[cacheKey] = entry;
                }
            }
            try {
                return entry.Service.Value;
            }
            catch {
                lock (transformServiceCacheLock) {
                    if (transformServices.TryGetValue(cacheKey, out var cached)
                        && ReferenceEquals(cached, entry)) {
                        transformServices.Remove(cacheKey);
                    }
                }
                throw;
            }
        }

        /// <summary>
        /// Creates one uncached direct-database service for infrequent recovery checks.
        /// </summary>
        internal static TransformService CreateRecoveryService(
            DashboardWorkspaceEntry workspace,
            TransformCatalogSummary transform)
        {
            var identity = CreateTransformServiceIdentity(workspace, transform);
            return new TransformService(
                new Settings {
                    WorkspaceDirectory = identity.WorkspaceDirectory,
                    DataRoot = identity.DataRoot
                },
                databasePath: identity.DatabasePath);
        }

        /// <summary>
        /// Validates and normalizes one dashboard transform service identity.
        /// </summary>
        private static DashboardTransformServiceIdentity CreateTransformServiceIdentity(
            DashboardWorkspaceEntry workspace,
            TransformCatalogSummary transform)
        {
            ArgumentNullException.ThrowIfNull(workspace, nameof(workspace));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(workspace.WorkspaceId, nameof(workspace.WorkspaceId));
            ArgumentException.ThrowIfNullOrWhiteSpace(workspace.WorkspaceDirectory, nameof(workspace.WorkspaceDirectory));
            ArgumentException.ThrowIfNullOrWhiteSpace(transform.Id, nameof(transform.Id));
            ArgumentException.ThrowIfNullOrWhiteSpace(transform.DatabaseFilePath, nameof(transform.DatabaseFilePath));
            if (!string.Equals(workspace.WorkspaceId, transform.WorkspaceId, StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("Transform does not belong to the requested workspace.", nameof(transform));
            }
            return new DashboardTransformServiceIdentity(
                CurrentDataRoot,
                workspace.WorkspaceId,
                PathUtils.Normalize(workspace.WorkspaceDirectory),
                transform.Id,
                PathUtils.Normalize(transform.DatabaseFilePath));
        }

        /// <summary>
        /// Clears reusable workspace services and restores default creation.
        /// </summary>
        internal static void ResetServiceCache()
        {
            lock (transformServiceCacheLock) {
                transformServices.Clear();
                transformServiceFactory = CreateServiceFromIdentity;
            }
        }

        /// <summary>
        /// Replaces service creation and clears retained services.
        /// </summary>
        internal static void SetServiceFactory(Func<TransformService> factory)
        {
            ArgumentNullException.ThrowIfNull(factory, nameof(factory));
            lock (transformServiceCacheLock) {
                transformServices.Clear();
                transformServiceFactory = _ => factory();
            }
        }

        /// <summary>
        /// Gets the number of retained transform services.
        /// </summary>
        internal static int GetServiceCacheCount()
        {
            lock (transformServiceCacheLock) {
                return transformServices.Count;
            }
        }

        /// <summary>
        /// Loads workspace configuration and creates one direct-database service.
        /// </summary>
        private static TransformService CreateServiceFromIdentity(
            DashboardTransformServiceIdentity identity)
        {
            var settings = new Settings {
                WorkspaceDirectory = identity.WorkspaceDirectory, DataRoot = identity.DataRoot
            };
            settings.Load();
            settings.DataRoot = identity.DataRoot;
            _ = settings.TargetCatalog;
            return new TransformService(settings, databasePath: identity.DatabasePath);
        }

        /// <summary>
        /// Removes services made stale by a workspace identity change.
        /// </summary>
        private static void RemoveChangedWorkspaceEntries(DashboardTransformServiceIdentity identity)
        {
            var staleKeys = transformServices
                .Where(pair => string.Equals(
                    pair.Value.Identity.WorkspaceId,
                    identity.WorkspaceId,
                    StringComparison.OrdinalIgnoreCase)
                    && (!string.Equals(
                        pair.Value.Identity.DataRoot,
                        identity.DataRoot,
                        PathUtils.PathStringComparison)
                        || !string.Equals(
                            pair.Value.Identity.WorkspaceDirectory,
                            identity.WorkspaceDirectory,
                            PathUtils.PathStringComparison)))
                .Select(pair => pair.Key)
                .ToList();
            foreach (var key in staleKeys) transformServices.Remove(key);
        }

        /// <summary>
        /// Prunes services that no longer match the current catalog projection.
        /// </summary>
        private static void PruneServiceCache(IReadOnlyList<TransformCatalogWorkspace> workspaces)
        {
            var identities = workspaces
                .SelectMany(workspace => workspace.Transforms.Select(transform => new DashboardTransformServiceIdentity(
                    PathUtils.Normalize(workspace.DataRoot),
                    workspace.WorkspaceId,
                    PathUtils.Normalize(workspace.WorkspaceDirectory),
                    transform.Id,
                    PathUtils.Normalize(transform.DatabaseFilePath))))
                .ToDictionary(
                    identity => CreateTransformServiceCacheKey(identity.WorkspaceId, identity.TransformId),
                    StringComparer.OrdinalIgnoreCase);
            lock (transformServiceCacheLock) {
                var staleKeys = transformServices
                    .Where(pair => !identities.TryGetValue(pair.Key, out var identity)
                        || !pair.Value.Identity.Matches(identity))
                    .Select(pair => pair.Key)
                    .ToList();
                foreach (var key in staleKeys) transformServices.Remove(key);
            }
        }

        /// <summary>
        /// Prunes services for one refreshed workspace catalog projection.
        /// </summary>
        private static void PruneServiceCache(TransformCatalogWorkspace workspace)
        {
            var transforms = workspace.Transforms.ToDictionary(
                transform => transform.Id,
                StringComparer.OrdinalIgnoreCase);
            var dataRoot = PathUtils.Normalize(workspace.DataRoot);
            var workspaceDirectory = PathUtils.Normalize(workspace.WorkspaceDirectory);
            lock (transformServiceCacheLock) {
                var staleKeys = transformServices
                    .Where(pair => string.Equals(
                        pair.Value.Identity.WorkspaceId,
                        workspace.WorkspaceId,
                        StringComparison.OrdinalIgnoreCase)
                        && (!transforms.TryGetValue(pair.Value.Identity.TransformId, out var transform)
                            || !pair.Value.Identity.Matches(new DashboardTransformServiceIdentity(
                                dataRoot,
                                workspace.WorkspaceId,
                                workspaceDirectory,
                                transform.Id,
                                PathUtils.Normalize(transform.DatabaseFilePath)))))
                    .Select(pair => pair.Key)
                    .ToList();
                foreach (var key in staleKeys) transformServices.Remove(key);
            }
        }

        /// <summary>
        /// Removes one transform-specific service after successful deletion.
        /// </summary>
        private static void RemoveService(DashboardWorkspaceEntry workspace, string transformId)
        {
            lock (transformServiceCacheLock) {
                transformServices.Remove(CreateTransformServiceCacheKey(workspace.WorkspaceId, transformId));
            }
        }

        /// <summary>
        /// Creates a case-insensitive cache slot for one workspace transform.
        /// </summary>
        private static string CreateTransformServiceCacheKey(string workspaceId, string transformId) =>
            $"{workspaceId}\0{transformId}";

        /// <summary>
        /// Stable identity for one transform service within the dashboard process.
        /// </summary>
        private sealed record DashboardTransformServiceIdentity(
            string DataRoot,
            string WorkspaceId,
            string WorkspaceDirectory,
            string TransformId,
            string DatabasePath)
        {
            /// <summary>
            /// Returns whether two normalized transform identities are equivalent.
            /// </summary>
            internal bool Matches(DashboardTransformServiceIdentity other) =>
                other is not null
                && string.Equals(DataRoot, other.DataRoot, PathUtils.PathStringComparison)
                && string.Equals(WorkspaceId, other.WorkspaceId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(WorkspaceDirectory, other.WorkspaceDirectory, PathUtils.PathStringComparison)
                && string.Equals(TransformId, other.TransformId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(DatabasePath, other.DatabasePath, PathUtils.PathStringComparison);
        }

        /// <summary>
        /// Lazy service retained for one catalog transform identity.
        /// </summary>
        private sealed record DashboardTransformServiceCacheEntry(
            DashboardTransformServiceIdentity Identity,
            Lazy<TransformService> Service);

        /// <summary>
        /// Gets a registered workspace and its cached transforms.
        /// </summary>
        internal static DashboardWorkspaceWithTransforms GetWorkspaceWithTransforms(string workspaceId)
        {
            var workspace = OpenCatalogService().GetWorkspace(workspaceId);
            PruneServiceCache(workspace);
            return CreateDashboardWorkspaceWithTransforms(workspace);
        }

        /// <summary>
        /// Deletes a transform from live state and the dashboard catalog.
        /// </summary>
        internal static TransformDeleteResult DeleteTransform(
            DashboardWorkspaceEntry workspace,
            TransformCatalogSummary transform,
            string transformId)
        {
            ArgumentNullException.ThrowIfNull(workspace, nameof(workspace));
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            var catalog = OpenCatalogService();
            if (catalog.TryDeleteStaleTransform(workspace.WorkspaceId, transformId, out var staleResult)) {
                RemoveService(workspace, transformId);
                return staleResult;
            }
            if (transform is null) throw new FileNotFoundException($"Transform `{transformId}` is not registered.");
            var result = catalog.DeleteTransformState(
                workspace.WorkspaceId,
                transformId,
                confirmed: true);
            RemoveService(workspace, transformId);
            return result;
        }

        /// <summary>
        /// Opens the root transform catalog API for the dashboard data root.
        /// </summary>
        private static TransformCatalogService OpenCatalogService() =>
            TransformCatalogService.OpenForDataRoot(CurrentDataRoot);

        /// <summary>
        /// Creates dashboard workspace entries from catalog workspace projections.
        /// </summary>
        private static IReadOnlyList<DashboardWorkspaceEntry> CreateDashboardWorkspaceEntries(IReadOnlyList<TransformCatalogWorkspace> workspaces) =>
            [.. (workspaces ?? []).Select(CreateDashboardWorkspaceEntry)];

        /// <summary>
        /// Creates one dashboard workspace entry from a catalog workspace projection.
        /// </summary>
        private static DashboardWorkspaceEntry CreateDashboardWorkspaceEntry(TransformCatalogWorkspace workspace)
        {
            return new DashboardWorkspaceEntry {
                WorkspaceId = workspace.WorkspaceId,
                WorkspaceDirectory = workspace.WorkspaceDirectory,
                StateDirectory = workspace.DataRoot,
                DisplayName = workspace.DisplayName,
                PrimaryRemoteName = workspace.PrimaryRemoteName,
                PrimaryRemoteUrl = workspace.PrimaryRemoteUrl,
                LastOpenedAt = workspace.LastOpenedAt
            };
        }

        /// <summary>
        /// Creates one dashboard workspace and transform catalog entry.
        /// </summary>
        private static DashboardWorkspaceWithTransforms CreateDashboardWorkspaceWithTransforms(TransformCatalogWorkspace workspace) =>
            new() {
                Workspace = CreateDashboardWorkspaceEntry(workspace),
                Transforms = workspace.Transforms
            };

        /// <summary>
        /// Acquires the dashboard single-instance file lock.
        /// </summary>
        private static FileStream AcquireLock()
        {
            EnsureDashboardStateDirectory();
            return new FileStream(LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        /// <summary>
        /// Ensures the dashboard state directory exists with owner-only permissions when supported.
        /// </summary>
        private static void EnsureDashboardStateDirectory()
        {
            Directory.CreateDirectory(DashboardStateDirectory);
            TrySetOwnerOnlyPermissions(DashboardStateDirectory, isDirectory: true);
        }

        /// <summary>
        /// Ensures the configured dashboard data root exists.
        /// </summary>
        private static void EnsureDataRootConfigured() =>
            TransformDataPaths.EnsureDataRoot(CurrentDataRoot);

        /// <summary>
        /// Ensures the dashboard log directory exists.
        /// </summary>
        private static void EnsureDashboardLogsDirectory()
        {
            EnsureDashboardStateDirectory();
            Directory.CreateDirectory(LogsDirectoryPath);
            TrySetOwnerOnlyPermissions(LogsDirectoryPath, isDirectory: true);
        }

        /// <summary>
        /// Loads persisted dashboard server metadata, if present.
        /// </summary>
        private static DashboardServerMetadata LoadServerMetadata()
        {
            if (!File.Exists(ServerFilePath)) {
                return null;
            }
            return JsonSerializer.Deserialize<DashboardServerMetadata>(
                File.ReadAllText(ServerFilePath),
                JsonOptions);
        }

        /// <summary>
        /// Saves dashboard server metadata for later reuse and shutdown.
        /// </summary>
        private static void SaveServerMetadata(DashboardServerMetadata metadata)
        {
            EnsureDashboardStateDirectory();
            File.WriteAllText(ServerFilePath, JsonSerializer.Serialize(metadata, JsonOptions));
        }

        /// <summary>
        /// Applies owner-only permissions to dashboard secrets on platforms that support Unix file modes.
        /// </summary>
        private static void TrySetOwnerOnlyPermissions(string path, bool isDirectory)
        {
            if (OperatingSystem.IsWindows()) {
                return;
            }
            try {
                var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                if (isDirectory) {
                    mode |= UnixFileMode.UserExecute;
                }
                File.SetUnixFileMode(path, mode);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) {
                Trace.TraceWarning("Failed to set owner-only permissions for `{0}`: {1}", path, ex.Message);
            }
        }

        /// <summary>
        /// Deletes stale dashboard server metadata.
        /// </summary>
        private static void DeleteServerMetadata()
        {
            if (File.Exists(ServerFilePath)) {
                File.Delete(ServerFilePath);
            }
        }

        /// <summary>
        /// Deletes server metadata only when it still belongs to the exiting server.
        /// </summary>
        internal static void DeleteServerMetadataIfOwned(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId) || !File.Exists(ServerFilePath)) {
                return;
            }
            var metadata = LoadServerMetadata();
            if (string.Equals(metadata?.ServerId, serverId, StringComparison.Ordinal)) {
                DeleteServerMetadata();
            }
        }

        /// <summary>
        /// Creates a path for the next dashboard server log.
        /// </summary>
        private static string CreateServerLogPath(string serverId)
        {
            EnsureDashboardLogsDirectory();
            PruneDashboardLogs(CurrentLogFilePath);
            DashboardDiagnostics.AppendToLog(
                CurrentLogFilePath,
                $"Initialized latest Compose dashboard server log for {serverId ?? "unknown"}; older dashboard server logs were pruned.");
            TrySetOwnerOnlyPermissions(CurrentLogFilePath, isDirectory: false);
            return CurrentLogFilePath;
        }

        /// <summary>
        /// Removes stale dashboard server logs so diagnostics do not accumulate in user-local state.
        /// </summary>
        private static void PruneDashboardLogs(string keepPath)
        {
            try {
                foreach (var path in Directory.EnumerateFiles(LogsDirectoryPath, "server*.log")) {
                    if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(keepPath), StringComparison.OrdinalIgnoreCase)) {
                        File.Delete(path);
                    }
                }
                if (File.Exists(keepPath)) {
                    File.Delete(keepPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException) {
                Trace.TraceWarning("Failed to prune dashboard server logs in `{0}`: {1}", LogsDirectoryPath, ex.Message);
            }
        }

        /// <summary>
        /// Starts an internal dashboard server process and waits for health.
        /// </summary>
        private static async Task<DashboardServerMetadata> StartServerAsync(
            DashboardServerOptions options,
            CancellationToken cancellationToken)
        {
            var host = NormalizeHost(options.Host);
            var port = options.Port == 0 ? FindAvailablePort() : ValidatePort(options.Port);
            if (options.Port != 0 && !IsTcpPortAvailable(host, port)) {
                throw new InvalidOperationException($"dashboard_port_in_use: {host}:{port} is already used by another process and is not the recorded Compose dashboard.");
            }
            var metadata = new DashboardServerMetadata {
                ServerId = string.IsNullOrWhiteSpace(options.ServerId) ? CreateServerId() : options.ServerId,
                Host = host,
                Port = port,
                Token = string.IsNullOrWhiteSpace(options.Token) ? CreateToken() : options.Token,
                StartedAt = DateTimeOffset.UtcNow,
                Version = VersionUtils.GetComposeVersion(),
                BinaryStamp = CreateBinaryStamp(),
                ProcessPath = Environment.ProcessPath
            };
            metadata = metadata with { LogPath = CreateServerLogPath(metadata.ServerId) };
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Unable to resolve compose executable path.");
            var args = new List<string> {
                "dashboard",
                "serve",
                "--host",
                host,
                "--port",
                port.ToString(),
                "--server-id",
                metadata.ServerId,
                "--token",
                metadata.Token
            };
            DashboardDiagnostics.AppendToLog(metadata.LogPath, $"Starting Compose dashboard server {metadata.ServerId} on {host}:{port}.");
            var process = DashboardServerProcess.Start(processPath, args, metadata.LogPath);
            metadata = metadata with { Pid = process?.Id ?? 0 };
            SaveServerMetadata(metadata);
            var deadline = DateTimeOffset.UtcNow + StartTimeout;
            while (DateTimeOffset.UtcNow < deadline) {
                cancellationToken.ThrowIfCancellationRequested();
                if (process?.HasExited == true) {
                    DeleteServerMetadata();
                    throw new InvalidOperationException($"Compose dashboard exited during startup with code {process.ExitCode}. See `{metadata.LogPath}`.");
                }
                if (await IsHealthyAsync(metadata, cancellationToken)) {
                    return metadata;
                }
                await Task.Delay(250, cancellationToken);
            }
            DeleteServerMetadata();
            throw new TimeoutException($"Timed out waiting for the Compose dashboard to start. See `{metadata.LogPath}`.");
        }

        /// <summary>
        /// Checks whether the recorded server responds with the expected server id.
        /// </summary>
        private static async Task<bool> IsHealthyAsync(DashboardServerMetadata metadata, CancellationToken cancellationToken)
        {
            try {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(HealthTimeout);
                using var client = new HttpClient();
                using var request = new HttpRequestMessage(HttpMethod.Get, BuildApiUrl(metadata, "/api/health"));
                AddControlToken(request, metadata);
                var response = await client.SendAsync(request, timeout.Token);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(timeout.Token);
                var health = JsonSerializer.Deserialize<DashboardHealthResult>(json, JsonOptions);
                return string.Equals(health?.ServerId, metadata.ServerId, StringComparison.Ordinal);
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// Requests graceful shutdown from the recorded dashboard server.
        /// </summary>
        private static async Task<DashboardShutdownResponse> RequestShutdownAsync(
            DashboardServerMetadata metadata,
            bool force,
            CancellationToken cancellationToken)
        {
            try {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(HealthTimeout);
                using var client = new HttpClient();
                using var healthRequest = new HttpRequestMessage(HttpMethod.Get, BuildApiUrl(metadata, "/api/health"));
                AddControlToken(healthRequest, metadata);
                using var healthResponse = await client.SendAsync(healthRequest, timeout.Token);
                healthResponse.EnsureSuccessStatusCode();
                var health = JsonSerializer.Deserialize<DashboardHealthResult>(
                    await healthResponse.Content.ReadAsStringAsync(timeout.Token), JsonOptions);
                if (!string.Equals(health?.ServerId, metadata.ServerId, StringComparison.Ordinal)) {
                    throw new DashboardShutdownException("dashboard_shutdown_identity_mismatch",
                        "Dashboard shutdown was refused because the responding server does not match the recorded server.");
                }
                if (!force && health?.SupportsProtectedShutdown != true) {
                    throw new DashboardShutdownException("dashboard_shutdown_protection_unavailable",
                        "This running dashboard cannot verify active iterations before stopping. "
                        + "Use --force only if interrupting its work is acceptable.");
                }
                var warning = force && health.SupportsProtectedShutdown != true
                    ? "Forced shutdown of this older dashboard may interrupt active iterations. "
                        + "Interrupted work uses abandoned-worker recovery, not graceful cancellation."
                    : null;
                using var request = new HttpRequestMessage(HttpMethod.Post, BuildApiUrl(metadata, "/api/shutdown")) {
                    Content = new StringContent(JsonSerializer.Serialize(new DashboardShutdownRequest { Force = force }, JsonOptions),
                        Encoding.UTF8, "application/json")
                };
                AddControlToken(request, metadata);
                using var response = await client.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) {
                    var failure = JsonSerializer.Deserialize<DashboardShutdownResponse>(
                        await response.Content.ReadAsStringAsync(timeout.Token), JsonOptions);
                    throw new DashboardShutdownException(
                        failure?.Error ?? "dashboard_shutdown_refused",
                        failure?.Message ?? $"Dashboard shutdown was refused with HTTP {(int)response.StatusCode}.");
                }
                var result = JsonSerializer.Deserialize<DashboardShutdownResponse>(
                    await response.Content.ReadAsStringAsync(timeout.Token), JsonOptions)
                    ?? throw new InvalidDataException("Dashboard shutdown returned an empty response.");
                return result with { Warning = result.Warning ?? warning };
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException) {
                cancellationToken.ThrowIfCancellationRequested();
                Trace.TraceWarning("Could not request dashboard shutdown: {0}", ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Stops the recorded dashboard server and deletes metadata only when it is stale or safely stopped.
        /// </summary>
        private static async Task<DashboardStopAttempt> StopRecordedServerAsync(
            DashboardServerMetadata metadata,
            bool healthy,
            bool force,
            CancellationToken cancellationToken)
        {
            if (metadata is null) {
                return new DashboardStopAttempt(false, false, "dashboard metadata is missing");
            }
            var stopped = false;
            var shutdownAccepted = false;
            string warning = null;
            if (healthy) {
                var shutdownResponse = await RequestShutdownAsync(metadata, force, cancellationToken);
                shutdownAccepted = shutdownResponse?.Stopped == true;
                warning = shutdownResponse?.Warning;
                if (shutdownAccepted) {
                    stopped = await WaitUntilUnhealthyAsync(metadata, cancellationToken);
                }
            }
            if (!shutdownAccepted && !force && IsRecordedProcessRunning(metadata)) {
                throw new DashboardShutdownException("dashboard_shutdown_state_unavailable",
                    "The dashboard did not confirm a safe shutdown. It was left running because active work could not be checked.");
            }
            if (!stopped && IsRecordedProcessIdentity(metadata)) {
                if (force) warning ??= "Forced dashboard shutdown can interrupt active iterations. "
                    + "Interrupted work uses abandoned-worker recovery, not graceful cancellation.";
                stopped = TryKillRecordedProcess(metadata);
                if (stopped) {
                    await WaitForRecordedProcessExitAsync(metadata, cancellationToken);
                }
            }
            if (stopped) {
                await WaitForRecordedProcessExitAsync(metadata, cancellationToken);
                if (IsRecordedProcessIdentity(metadata)) {
                    if (!TryKillRecordedProcess(metadata)) {
                        return new DashboardStopAttempt(false, false, "dashboard server could not be stopped safely");
                    }
                    await WaitForRecordedProcessExitAsync(metadata, cancellationToken);
                }
                if (IsRecordedProcessRunning(metadata)) {
                    return new DashboardStopAttempt(false, false, "dashboard server is still running");
                }
                DeleteServerMetadata();
                return new DashboardStopAttempt(true, true, "dashboard stopped", warning);
            }
            if (!healthy && !IsRecordedProcessRunning(metadata)) {
                DeleteServerMetadata();
                return new DashboardStopAttempt(false, true, "removed stale dashboard metadata");
            }
            return new DashboardStopAttempt(false, false, "dashboard server could not be stopped safely");
        }

        /// <summary>
        /// Stops or removes a recorded server before a new dashboard server is started.
        /// </summary>
        private static async Task<string> StopExistingServerForStartAsync(
            DashboardServerMetadata metadata,
            bool healthy,
            string reason,
            bool force,
            CancellationToken cancellationToken)
        {
            var stopped = await StopRecordedServerAsync(metadata, healthy, force, cancellationToken);
            if (stopped.MetadataDeleted) {
                return stopped.Warning;
            }
            var detail = string.IsNullOrWhiteSpace(stopped.Message)
                ? "dashboard server could not be stopped safely"
                : stopped.Message;
            var recovery = IsRecordedProcessRunning(metadata) && !IsRecordedProcessIdentity(metadata)
                ? $"Compose will not stop or overwrite the live process recorded in dashboard metadata. Verify process {metadata.Pid} and `{ServerFilePath}` manually before retrying."
                : "Run `compose dashboard stop --json` and retry.";
            throw new DashboardShutdownException("dashboard_restart_failed",
                $"dashboard_restart_failed: {reason}, but {detail}. {recovery}");
        }

        /// <summary>
        /// Waits until the recorded server no longer answers health checks.
        /// </summary>
        private static async Task<bool> WaitUntilUnhealthyAsync(DashboardServerMetadata metadata, CancellationToken cancellationToken)
        {
            var deadline = DateTimeOffset.UtcNow + StopTimeout;
            while (DateTimeOffset.UtcNow < deadline) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await IsHealthyAsync(metadata, cancellationToken)) {
                    return true;
                }
                await Task.Delay(100, cancellationToken);
            }
            return false;
        }

        /// <summary>
        /// Waits briefly for the recorded process to exit.
        /// </summary>
        private static async Task WaitForRecordedProcessExitAsync(DashboardServerMetadata metadata, CancellationToken cancellationToken)
        {
            var deadline = DateTimeOffset.UtcNow + StopTimeout;
            while (DateTimeOffset.UtcNow < deadline) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsRecordedProcessRunning(metadata)) {
                    return;
                }
                await Task.Delay(100, cancellationToken);
            }
        }

        /// <summary>
        /// Checks whether the recorded process is still running.
        /// </summary>
        private static bool IsRecordedProcessRunning(DashboardServerMetadata metadata)
        {
            if (metadata is null || metadata.Pid <= 0) {
                return false;
            }
            try {
                using var process = Process.GetProcessById(metadata.Pid);
                return !process.HasExited;
            }
            catch (ArgumentException) {
                return false;
            }
            catch (InvalidOperationException) {
                return false;
            }
        }

        /// <summary>
        /// Verifies the recorded PID still refers to the dashboard process we started.
        /// </summary>
        private static bool IsRecordedProcessIdentity(DashboardServerMetadata metadata)
        {
            if (metadata is null || metadata.Pid <= 0 || string.IsNullOrWhiteSpace(metadata.ProcessPath)) {
                return false;
            }
            try {
                using var process = Process.GetProcessById(metadata.Pid);
                if (process.HasExited) {
                    return false;
                }
                var processPath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(processPath)
                    || !string.Equals(PathUtils.Normalize(processPath), PathUtils.Normalize(metadata.ProcessPath), StringComparison.OrdinalIgnoreCase)) {
                    return false;
                }
                var startedAt = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                return Math.Abs((startedAt - metadata.StartedAt).TotalSeconds) < 120;
            }
            catch (ArgumentException) {
                return false;
            }
            catch (InvalidOperationException) {
                return false;
            }
            catch (System.ComponentModel.Win32Exception) {
                return false;
            }
        }

        /// <summary>
        /// Kills the recorded dashboard process when graceful shutdown is unavailable.
        /// </summary>
        private static bool TryKillRecordedProcess(DashboardServerMetadata metadata)
        {
            if (!IsRecordedProcessIdentity(metadata)) {
                return false;
            }
            try {
                using var process = Process.GetProcessById(metadata.Pid);
                process.Kill(entireProcessTree: true);
                return true;
            }
            catch (ArgumentException) {
                return false;
            }
            catch (InvalidOperationException) {
                return false;
            }
            catch (System.ComponentModel.Win32Exception) {
                return false;
            }
        }

        /// <summary>
        /// Builds the default dashboard URL.
        /// </summary>
        private static string BuildDashboardUrl(DashboardServerMetadata metadata, string route)
        {
            var routeText = NormalizeDashboardRoute(route);
            return string.IsNullOrWhiteSpace(routeText)
                ? $"http://{metadata.Host}:{metadata.Port}/"
                : $"http://{metadata.Host}:{metadata.Port}/#{routeText.TrimStart('#')}";
        }

        /// <summary>
        /// Builds a focused dashboard URL for an opened database.
        /// </summary>
        private static string BuildDashboardUrl(DashboardServerMetadata metadata, string databaseId, string route)
        {
            return $"http://{metadata.Host}:{metadata.Port}/" + BuildDashboardHash(databaseId, route);
        }

        /// <summary>
        /// Builds a focused dashboard hash route for an opened database.
        /// </summary>
        private static string BuildDashboardHash(string databaseId, string route)
        {
            var routeText = NormalizeDashboardRoute(route);
            var view = string.Empty;
            var query = string.Empty;
            if (!string.IsNullOrWhiteSpace(routeText)) {
                var queryIndex = routeText.IndexOf('?');
                if (queryIndex >= 0) {
                    view = routeText[..queryIndex].Trim();
                    query = routeText[(queryIndex + 1)..];
                }
                else if (routeText.Contains('=', StringComparison.Ordinal) || routeText.Contains('&', StringComparison.Ordinal)) {
                    query = routeText;
                }
                else {
                    view = routeText.Trim();
                }
            }
            var queryParts = FilterDashboardRouteQuery(query);
            if (!string.IsNullOrWhiteSpace(databaseId)) {
                queryParts.Add($"db={Uri.EscapeDataString(databaseId)}");
            }
            if (!string.IsNullOrWhiteSpace(view)) {
                return queryParts.Count > 0 ? $"#{view}?{string.Join('&', queryParts)}" : $"#{view}";
            }
            return queryParts.Count > 0 ? $"#{string.Join('&', queryParts)}" : string.Empty;
        }

        /// <summary>
        /// Normalizes a dashboard route or copied dashboard URL into a hash route.
        /// </summary>
        private static string NormalizeDashboardRoute(string route)
        {
            route = route?.Trim();
            if (string.IsNullOrWhiteSpace(route)) {
                return string.Empty;
            }
            var hashIndex = route.IndexOf('#');
            if (hashIndex >= 0) {
                route = route[(hashIndex + 1)..];
            }
            return route.Trim().TrimStart('#').TrimStart('/');
        }

        /// <summary>
        /// Removes the database focus parameter supplied by the dashboard start command.
        /// </summary>
        private static List<string> FilterDashboardRouteQuery(string query)
        {
            var parts = new List<string>();
            foreach (var part in (query ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                var keyText = part.Split('=', 2)[0];
                var key = Uri.UnescapeDataString(keyText);
                if (string.Equals(key, "db", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                parts.Add(NormalizeDashboardRouteQueryPart(part));
            }
            return parts;
        }

        /// <summary>
        /// Normalizes one dashboard hash query part so literal plus signs remain literal after browser parsing.
        /// </summary>
        private static string NormalizeDashboardRouteQueryPart(string part)
        {
            var tokens = part.Split('=', 2);
            var key = Uri.EscapeDataString(Uri.UnescapeDataString(tokens[0]));
            if (tokens.Length == 1) {
                return key;
            }
            return $"{key}={Uri.EscapeDataString(Uri.UnescapeDataString(tokens[1]))}";
        }

        /// <summary>
        /// Builds a dashboard API URL for internal control requests.
        /// </summary>
        private static string BuildApiUrl(DashboardServerMetadata metadata, string path)
        {
            return $"http://{metadata.Host}:{metadata.Port}{path}";
        }

        /// <summary>
        /// Adds the internal dashboard control token header.
        /// </summary>
        private static void AddControlToken(HttpRequestMessage request, DashboardServerMetadata metadata)
        {
            request.Headers.TryAddWithoutValidation(ComposeDashboardServer.ControlTokenHeader, metadata.Token);
        }

        /// <summary>
        /// Normalizes and validates a dashboard loopback host.
        /// </summary>
        internal static string NormalizeHost(string value)
        {
            value = string.IsNullOrWhiteSpace(value) ? "127.0.0.1" : value.Trim();
            if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase)) {
                return "localhost";
            }
            if (IPAddress.TryParse(value, out var address)
                && address.AddressFamily == AddressFamily.InterNetwork
                && IPAddress.IsLoopback(address)) {
                return address.ToString();
            }
            throw new InvalidOperationException("--host must be a loopback IPv4 address or localhost.");
        }

        /// <summary>
        /// Validates a dashboard TCP port.
        /// </summary>
        internal static int ValidatePort(int value)
        {
            if (value < 0 || value > 65535) {
                throw new InvalidOperationException("--port must be between 0 and 65535.");
            }
            return value;
        }

        /// <summary>
        /// Runs one serialized Health update and returns a structured outcome.
        /// </summary>
        private static async Task<DashboardRuntimeUpdateResult> RunRuntimeUpdateAsync(
            Func<CancellationToken, Task<DashboardRuntimeUpdateResult>> update,
            CancellationToken cancellationToken)
        {
            if (!await runtimeUpdateLock.WaitAsync(0, cancellationToken)) {
                return new DashboardRuntimeUpdateResult {
                    Succeeded = false,
                    Message = "Another runtime update is already in progress."
                };
            }
            try {
                return await update(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            }
            catch (Exception ex) {
                return new DashboardRuntimeUpdateResult {
                    Succeeded = false,
                    Message = ex.GetBaseException().Message.TrimToNull() ?? "The runtime update failed."
                };
            }
            finally {
                runtimeUpdateLock.Release();
            }
        }

        /// <summary>
        /// Computes Health update availability without mutating runtime installations.
        /// </summary>
        private static DashboardRuntimeUpdateState CreateRuntimeUpdateState(
            CopilotResolver.CliHealthStatus cliHealth)
        {
            var managedCliPath = GetRequiredManagedCliPath();
            var managedCliExists = File.Exists(managedCliPath);
            var managedCliActive = managedCliExists
                && DashboardPathsEqual(cliHealth.Path, managedCliPath);
            var missingManagedCliReason = !managedCliActive
                && !string.IsNullOrWhiteSpace(cliHealth.Path)
                    ? "The Copilot CLI comes from PATH and must be updated manually"
                    : CreateManagedCliMissingReason();
            return new DashboardRuntimeUpdateState(
                ManagedCliActive: managedCliActive,
                CopilotCli: managedCliExists
                    ? DashboardRuntimeActionAvailability.Enabled()
                    : DashboardRuntimeActionAvailability.Disabled(missingManagedCliReason));
        }

        /// <summary>
        /// Returns the SDK-required managed Copilot CLI executable path.
        /// </summary>
        private static string GetRequiredManagedCliPath() =>
            CopilotResolver.GetCachedCliPath(dataRoot: CurrentDataRoot);

        /// <summary>
        /// Builds the stable reason used when dashboard update actions cannot use a managed CLI.
        /// </summary>
        private static string CreateManagedCliMissingReason() =>
            $"The Compose-managed Copilot CLI {CopilotResolver.GetCliVersion()} is not installed at {GetRequiredManagedCliPath()}.";

        /// <summary>
        /// Compares two absolute dashboard-owned executable paths.
        /// </summary>
        private static bool DashboardPathsEqual(string left, string right) =>
            !string.IsNullOrWhiteSpace(left)
            && !string.IsNullOrWhiteSpace(right)
            && string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                PathUtils.PathStringComparison);

        /// <summary>
        /// Finds an available loopback TCP port.
        /// </summary>
        private static int FindAvailablePort()
        {
            using var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            return ((IPEndPoint)tcp.LocalEndpoint).Port;
        }

        /// <summary>
        /// Returns whether a TCP port can be bound for the configured loopback host.
        /// </summary>
        private static bool IsTcpPortAvailable(string host, int port)
        {
            try {
                var address = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                    ? IPAddress.Loopback
                    : IPAddress.Parse(host);
                using var tcp = new TcpListener(address, port);
                tcp.Start();
                return true;
            }
            catch (SocketException) {
                return false;
            }
        }
    }

    /// <summary>
    /// Prepares negotiated dashboard response bytes.
    /// </summary>
    internal static class DashboardResponseCompression
    {
        /// <summary>
        /// Minimum uncompressed UTF-8 response size eligible for gzip compression.
        /// </summary>
        internal const int MinimumBodySize = 4096;

        /// <summary>
        /// Compresses an eligible response when the accepted encodings permit gzip.
        /// </summary>
        internal static DashboardResponseBody Prepare(byte[] bytes, string acceptEncoding)
        {
            if (bytes.Length < MinimumBodySize || !AcceptsGzip(acceptEncoding)) {
                return new DashboardResponseBody(bytes, null, "Accept-Encoding");
            }
            return new DashboardResponseBody(
                CompressionUtils.CompressWithGzip(bytes, CompressionLevel.Fastest),
                "gzip",
                "Accept-Encoding");
        }

        /// <summary>
        /// Returns whether an Accept-Encoding value permits gzip.
        /// </summary>
        internal static bool AcceptsGzip(string acceptEncoding)
        {
            if (string.IsNullOrWhiteSpace(acceptEncoding)) return false;
            double? gzipQuality = null;
            double? wildcardQuality = null;
            foreach (var entry in acceptEncoding.Split(',')) {
                var parts = entry.Split(';', StringSplitOptions.TrimEntries);
                if (parts.Length == 0) continue;
                var coding = parts[0];
                if (!string.Equals(coding, "gzip", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(coding, "*", StringComparison.Ordinal)) {
                    continue;
                }
                var quality = 1d;
                foreach (var parameter in parts.Skip(1)) {
                    var assignment = parameter.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (assignment.Length != 2 || !string.Equals(assignment[0], "q", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!double.TryParse(assignment[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quality)
                        || quality < 0d
                        || quality > 1d) {
                        quality = 0d;
                    }
                    break;
                }
                if (string.Equals(coding, "gzip", StringComparison.OrdinalIgnoreCase)) {
                    gzipQuality = quality;
                }
                else {
                    wildcardQuality = quality;
                }
            }
            return gzipQuality.HasValue
                ? gzipQuality.Value > 0d
                : wildcardQuality.GetValueOrDefault() > 0d;
        }
    }

    /// <summary>
    /// Negotiated bytes and headers for a dashboard response body.
    /// </summary>
    internal sealed record DashboardResponseBody(ReadOnlyMemory<byte> Bytes, string ContentEncoding, string Vary)
    {
        /// <summary>
        /// Exact wire length for the negotiated response.
        /// </summary>
        internal long ContentLength => Bytes.Length;
    }

    /// <summary>
    /// Local dashboard web server.
    /// </summary>
    internal sealed class ComposeDashboardServer
    {
        /// <summary>
        /// Header required for browser-originating dashboard mutations.
        /// </summary>
        private const string BrowserActionHeader = "X-Compose-Dashboard-Action";
        /// <summary>
        /// Stable error code for browser mutation requests missing their action header.
        /// </summary>
        private const string MissingBrowserActionError = "missing_dashboard_action";
        /// <summary>
        /// Header used by side-effecting dashboard control requests.
        /// </summary>
        internal const string ControlTokenHeader = "X-Compose-Dashboard-Token";
        /// <summary>
        /// Default number of target outcomes returned by dashboard reads.
        /// </summary>
        private const int DefaultTargetLimit = 25;
        /// <summary>
        /// Default number of events returned by dashboard event reads.
        /// </summary>
        private const int DefaultEventLimit = 250;
        /// <summary>
        /// Interval for discovering newly active transforms from the root catalog.
        /// </summary>
        private static readonly TimeSpan AbandonedIterationDiscoveryInterval =
            TimeSpan.FromSeconds(30);
        /// <summary>
        /// Interval for checking every transform when root-catalog publication was interrupted.
        /// </summary>
        private static readonly TimeSpan AbandonedIterationSafetySweepInterval =
            TransformQueueStateSemantics.ClaimLeaseDuration;
        /// <summary>
        /// Prevents an early timer from spinning at an expiry boundary.
        /// </summary>
        private static readonly TimeSpan AbandonedIterationMinimumDelay =
            TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// JSON serialization options for dashboard API responses.
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = {
                new JsonStringEnumConverter()
            }
        };

        /// <summary>
        /// Server options supplied by the launcher.
        /// </summary>
        private readonly DashboardServerOptions options;

        /// <summary>
        /// Reusable server-lifetime defaults for Copilot-backed dashboard actions.
        /// </summary>
        private readonly DashboardAgentDefaults agentDefaults;

        /// <summary>
        /// Logger used for server diagnostics.
        /// </summary>
        private readonly ILogger logger;

        /// <summary>
        /// Cancellation source for explicit dashboard shutdown.
        /// </summary>
        private readonly CancellationTokenSource shutdown = new();

        /// <summary>
        /// Required internal control token.
        /// </summary>
        private readonly string token;

        /// <summary>
        /// Server id returned by health checks.
        /// </summary>
        private readonly string serverId;

        /// <summary>
        /// Shared cross-process transform event watchers for all SSE clients.
        /// </summary>
        private readonly TransformDashboardEventWatchHub eventWatchers = new();

        /// <summary>
        /// Guards dashboard-started transform iteration tasks.
        /// </summary>
        private readonly Lock iterationTasksLock = new();

        /// <summary>
        /// Active dashboard-started transform iterations keyed by transform id.
        /// </summary>
        private readonly Dictionary<string, Task> iterationTasks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Blocks new iterations once shutdown is accepted under the task lock.
        /// </summary>
        private bool iterationShutdownRequested;

        /// <summary>
        /// HTTP listener for the loopback dashboard server.
        /// </summary>
        private HttpListener listener;

        /// <summary>
        /// Normalized host bound by the listener.
        /// </summary>
        private string host;

        /// <summary>
        /// TCP port bound by the listener.
        /// </summary>
        private int port;

        /// <summary>
        /// Number of active SSE clients.
        /// </summary>
        private int sseClientCount;

        /// <summary>
        /// Last API or page request time used for idle shutdown.
        /// </summary>
        private long lastActivityUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>
        /// Number of active request handlers.
        /// </summary>
        private int activeRequestCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="ComposeDashboardServer"/> class.
        /// </summary>
        internal ComposeDashboardServer(DashboardServerOptions options, ILogger logger)
        {
            this.options = options ?? new DashboardServerOptions();
            this.logger = logger;
            token = this.options.Token ?? throw new ArgumentException("Dashboard token is required.", nameof(options));
            serverId = this.options.ServerId ?? throw new ArgumentException("Dashboard server id is required.", nameof(options));
            agentDefaults = new DashboardAgentDefaults(logger);
        }

        /// <summary>
        /// Starts the dashboard server and serves requests until cancellation, shutdown, or idle timeout.
        /// </summary>
        internal async Task RunAsync(CancellationToken cancellationToken)
        {
            host = DashboardManager.NormalizeHost(options.Host);
            port = DashboardManager.ValidatePort(options.Port);
            DashboardDiagnostics.RegisterProcessHandlers();
            DashboardDiagnostics.Append($"Server bootstrap: {DashboardDiagnostics.CreateProcessSnapshot(serverId, host, port)}");
            CopilotResolver.StartHealthProbe();
            DashboardServerProcess.DetachFromCurrentUnixSession(logger);
            DashboardDiagnostics.Append($"Server after detach: {DashboardDiagnostics.CreateProcessSnapshot(serverId, host, port)}");
            listener = new HttpListener();
            listener.Prefixes.Add($"http://{host}:{port}/");
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
            var signalRegistrations = DashboardDiagnostics.RegisterPosixSignalHandlers(signal => {
                logger?.LogWarning("Dashboard server received {Signal}; starting graceful shutdown.", signal);
                linkedCts.Cancel();
            });
            void cancelHandler(object _, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                DashboardDiagnostics.Append("Console cancel signal received; starting graceful shutdown.");
                linkedCts.Cancel();
            }
            Console.CancelKeyPress += cancelHandler;
            var abandonedIterationMonitor = Task.CompletedTask;
            try {
                logger?.LogInformation("Starting Compose dashboard server {ServerId} on {Host}:{Port}.", serverId, host, port);
                listener.Start();
                DashboardDiagnostics.Append($"Listener started: {DashboardDiagnostics.CreateProcessSnapshot(serverId, host, port)}");
                TrackBackgroundTask(
                    Task.Run(async () => await StopWhenIdleSafelyAsync(linkedCts.Token), CancellationToken.None),
                    "idle monitor");
                TrackBackgroundTask(
                    Task.Run(async () => await agentDefaults.WarmAsync(linkedCts.Token), CancellationToken.None),
                    "Copilot model discovery");
                abandonedIterationMonitor = Task.Run(
                    () => MonitorAbandonedIterationsSafelyAsync(linkedCts.Token),
                    CancellationToken.None);
                await ServeLoopAsync(linkedCts.Token);
            }
            catch (Exception ex) {
                DashboardDiagnostics.Append("Dashboard server run failed.", ex);
                throw;
            }
            finally {
                linkedCts.Cancel();
                await abandonedIterationMonitor;
                DashboardDiagnostics.Append($"Server stopping: {CreateRuntimeSnapshot()}");
                logger?.LogInformation("Stopping Compose dashboard server {ServerId}.", serverId);
                Console.CancelKeyPress -= cancelHandler;
                foreach (var registration in signalRegistrations) {
                    registration.Dispose();
                }
                try {
                    if (listener?.IsListening == true) {
                        listener.Stop();
                    }
                    listener?.Close();
                }
                catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException or InvalidOperationException) {
                    DashboardDiagnostics.Append("Dashboard listener cleanup failed.", ex);
                }
                try {
                    DashboardManager.DeleteServerMetadataIfOwned(serverId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
                    DashboardDiagnostics.Append("Dashboard metadata cleanup failed.", ex);
                }
                eventWatchers.Dispose();
                DashboardDiagnostics.Append($"Server stopped: {CreateRuntimeSnapshot()}");
            }
        }

        /// <summary>
        /// Accepts dashboard HTTP requests until cancellation or shutdown.
        /// </summary>
        private async Task ServeLoopAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => {
                if (listener.IsListening) {
                    listener.Stop();
                }
            });
            while (!cancellationToken.IsCancellationRequested) {
                HttpListenerContext context;
                try {
                    context = await listener.GetContextAsync();
                }
                catch (HttpListenerException) when (cancellationToken.IsCancellationRequested || shutdown.IsCancellationRequested) {
                    break;
                }
                catch (HttpListenerException ex) {
                    logger?.LogWarning(ex, "Dashboard listener accept failed.");
                    if (listener?.IsListening != true) {
                        break;
                    }
                    await Task.Delay(250, cancellationToken);
                    continue;
                }
                catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested || shutdown.IsCancellationRequested) {
                    break;
                }
                catch (ObjectDisposedException ex) {
                    logger?.LogWarning(ex, "Dashboard listener was disposed while accepting requests.");
                    break;
                }
                TrackBackgroundTask(
                    Task.Run(async () => await HandleRequestSafelyAsync(context, cancellationToken), CancellationToken.None),
                    "request handler");
            }
        }

        /// <summary>
        /// Runs the abandoned-iteration monitor and terminates the server after unexpected failure.
        /// </summary>
        private async Task MonitorAbandonedIterationsSafelyAsync(CancellationToken cancellationToken)
        {
            try {
                await MonitorAbandonedIterationsAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            }
            catch (Exception ex) {
                logger?.LogError(ex, "Dashboard abandoned iteration monitor failed.");
                DashboardDiagnostics.Append("Dashboard abandoned iteration monitor failed.", ex);
                shutdown.Cancel();
                if (listener?.IsListening == true) {
                    listener.Stop();
                }
            }
        }

        /// <summary>
        /// Reconciles abandoned ownership at startup, calculated deadlines, and infrequent safety sweeps.
        /// </summary>
        private async Task MonitorAbandonedIterationsAsync(CancellationToken cancellationToken)
        {
            var candidates = new Dictionary<string, AbandonedIterationMonitorCandidate>(
                StringComparer.OrdinalIgnoreCase);
            var incompatibleTransformIds = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var nextDiscoveryAt = DateTime.MinValue;
            var nextSafetySweepAt = DateTime.MinValue;
            while (!cancellationToken.IsCancellationRequested) {
                var now = DateTime.UtcNow;
                var discoveryDue = nextDiscoveryAt <= now;
                var safetySweepDue = nextSafetySweepAt <= now;
                DashboardListResult catalog = null;
                if (discoveryDue || safetySweepDue) {
                    try {
                        catalog = DashboardManager.ListRecoveryCatalog(safetySweepDue);
                        nextDiscoveryAt = now.Add(AbandonedIterationDiscoveryInterval);
                        if (safetySweepDue) {
                            nextSafetySweepAt = now.Add(AbandonedIterationSafetySweepInterval);
                        }
                    }
                    catch (Exception ex) when (ex is IOException
                        or InvalidDataException
                        or InvalidOperationException
                        or SqliteException
                        or TransformDatabaseSchemaIncompatibleException
                        or TransformStateIncompatibleException
                        or UnauthorizedAccessException) {
                        logger?.LogWarning(ex, "Abandoned iteration monitor could not read the transform catalog.");
                        nextDiscoveryAt = now.Add(AbandonedIterationDiscoveryInterval);
                        if (safetySweepDue) {
                            nextSafetySweepAt = nextDiscoveryAt;
                        }
                    }
                }
                var due = new Dictionary<string, AbandonedIterationMonitorCandidate>(
                    StringComparer.OrdinalIgnoreCase);
                if (catalog is not null) {
                    var knownTransformIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var workspace in catalog.Workspaces ?? []) {
                        foreach (var transform in workspace.Transforms ?? []) {
                            if (transform is null || transform.IsIncompatible || transform.IsUnavailable) continue;
                            knownTransformIds.Add(transform.Id);
                            var key = transform.Id;
                            if (!safetySweepDue
                                && incompatibleTransformIds.Contains(key)) {
                                continue;
                            }
                            if (safetySweepDue) {
                                incompatibleTransformIds.Remove(key);
                            }
                            if (candidates.TryGetValue(key, out var existing)) {
                                candidates[key] = existing with {
                                    Workspace = workspace.Workspace,
                                    Transform = transform
                                };
                            }
                            else if (IsAbandonedIterationMonitorCandidate(transform)) {
                                candidates[key] = new AbandonedIterationMonitorCandidate(
                                    workspace.Workspace,
                                    transform,
                                    now);
                            }
                            if (safetySweepDue) {
                                due[key] = new AbandonedIterationMonitorCandidate(
                                    workspace.Workspace,
                                    transform,
                                    now);
                            }
                        }
                    }
                    if (safetySweepDue) {
                        foreach (var missingKey in candidates
                            .Where(pair => !knownTransformIds.Contains(pair.Value.Transform.Id))
                            .Select(pair => pair.Key)
                            .ToList()) {
                            candidates.Remove(missingKey);
                            incompatibleTransformIds.Remove(missingKey);
                        }
                        incompatibleTransformIds.RemoveWhere(transformId =>
                            !knownTransformIds.Contains(transformId));
                    }
                }
                foreach (var pair in candidates.Where(pair => pair.Value.NextCheckAt <= now)) {
                    due[pair.Key] = pair.Value;
                }
                foreach (var pair in due.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)) {
                    var candidate = pair.Value;
                    var retainAfterFailure = candidates.ContainsKey(pair.Key)
                        || IsAbandonedIterationMonitorCandidate(candidate.Transform);
                    try {
                        var service = DashboardManager.CreateRecoveryService(
                            candidate.Workspace,
                            candidate.Transform);
                        var checkTime = DateTime.UtcNow;
                        var recovery = service.ReconcileAbandonedIteration(
                            candidate.Transform.Id,
                            checkTime);
                        if (recovery.NextCheckAt is DateTime nextCheckAt) {
                            candidates[pair.Key] = candidate with {
                                NextCheckAt = nextCheckAt
                            };
                        }
                        else {
                            candidates.Remove(pair.Key);
                            if (IsAbandonedIterationMonitorCandidate(candidate.Transform)
                                && !recovery.Recovered
                                && !recovery.RequiresFinalization
                                && recovery.IterationId is not null) {
                                service.FinalizeTransformIteration(candidate.Transform.Id);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is TransformDatabaseSchemaIncompatibleException
                        or TransformStateIncompatibleException) {
                        logger?.LogWarning(
                            ex,
                            "Abandoned iteration monitor skipped incompatible transform {TransformId}.",
                            candidate.Transform.Id);
                        candidates.Remove(pair.Key);
                        incompatibleTransformIds.Add(pair.Key);
                    }
                    catch (Exception ex) when (ex is IOException
                        or InvalidDataException
                        or InvalidOperationException
                        or SqliteException
                        or UnauthorizedAccessException) {
                        logger?.LogWarning(
                            ex,
                            "Abandoned iteration monitor could not reconcile transform {TransformId}.",
                            candidate.Transform.Id);
                        if (retainAfterFailure) {
                            candidates[pair.Key] = candidate with {
                                NextCheckAt = DateTime.UtcNow.Add(
                                    AbandonedIterationDiscoveryInterval)
                            };
                        }
                        else {
                            candidates.Remove(pair.Key);
                        }
                    }
                }
                var delayStart = DateTime.UtcNow;
                var delay = CalculateAbandonedIterationMonitorDelay(
                    delayStart,
                    nextDiscoveryAt,
                    nextSafetySweepAt,
                    candidates.Values.Select(candidate => candidate.NextCheckAt));
                await Task.Delay(delay, cancellationToken);
            }
        }

        /// <summary>
        /// Returns whether cached catalog status indicates unfinished transform execution.
        /// </summary>
        private static bool IsAbandonedIterationMonitorCandidate(TransformCatalogSummary transform)
        {
            return transform is not null
                && Enum.TryParse<BackgroundTaskStatus>(
                    transform.CurrentStatus,
                    ignoreCase: true,
                    out var status)
                && status is BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running;
        }

        /// <summary>
        /// Calculates the next discovery, safety, or transform-specific monitor wake-up.
        /// </summary>
        private static TimeSpan CalculateAbandonedIterationMonitorDelay(
            DateTime now,
            DateTime nextDiscoveryAt,
            DateTime nextSafetySweepAt,
            IEnumerable<DateTime> candidateChecks)
        {
            var nextCheckAt = (candidateChecks ?? [])
                .Append(nextDiscoveryAt)
                .Append(nextSafetySweepAt)
                .Min();
            var delay = nextCheckAt - now;
            return delay < AbandonedIterationMinimumDelay
                ? AbandonedIterationMinimumDelay
                : delay;
        }

        /// <summary>
        /// One active or safety-discovered transform awaiting a calculated recovery check.
        /// </summary>
        /// <param name="Workspace">Owning catalog workspace.</param>
        /// <param name="Transform">Catalog transform identity.</param>
        /// <param name="NextCheckAt">Next UTC recovery check.</param>
        private sealed record AbandonedIterationMonitorCandidate(
            DashboardWorkspaceEntry Workspace,
            TransformCatalogSummary Transform,
            DateTime NextCheckAt);

        /// <summary>
        /// Observes fire-and-forget task failures so they are visible in the dashboard log.
        /// </summary>
        private void TrackBackgroundTask(Task task, string taskName)
        {
            _ = task.ContinueWith(
                completed => {
                    var exception = completed.Exception?.Flatten();
                    logger?.LogError(exception, "Dashboard background task {TaskName} failed.", taskName);
                    DashboardDiagnostics.Append($"Dashboard background task `{taskName}` failed.", exception);
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Runs the idle monitor and logs unexpected failures.
        /// </summary>
        private async Task StopWhenIdleSafelyAsync(CancellationToken cancellationToken)
        {
            try {
                await StopWhenIdleAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            }
            catch (Exception ex) {
                logger?.LogError(ex, "Dashboard idle monitor failed.");
                shutdown.Cancel();
                if (listener?.IsListening == true) {
                    listener.Stop();
                }
            }
        }

        /// <summary>
        /// Stops the dashboard server after the configured idle timeout.
        /// </summary>
        private async Task StopWhenIdleAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested) {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (Volatile.Read(ref sseClientCount) == 0 && GetIdleDuration() > options.IdleTimeout) {
                    if (!TryBeginIterationShutdown(force: false, out _)) continue;
                    logger?.LogInformation("Stopping Compose dashboard server {ServerId} after {IdleTimeout} idle timeout.", serverId, options.IdleTimeout);
                    DashboardDiagnostics.Append($"Idle timeout reached: {CreateRuntimeSnapshot()}");
                    shutdown.Cancel();
                    if (listener?.IsListening == true) {
                        listener.Stop();
                    }
                    return;
                }
            }
        }

        /// <summary>
        /// Atomically protects active work and closes admission for new iterations.
        /// </summary>
        private bool TryBeginIterationShutdown(bool force, out string[] activeTransformIds)
        {
            lock (iterationTasksLock) {
                var active = new List<string>();
                foreach (var (transformId, task) in iterationTasks) {
                    if (!task.IsCompleted) active.Add(transformId);
                }
                activeTransformIds = active.ToArray();
                if (active.Count > 0 && !force) return false;
                iterationShutdownRequested = true;
                return true;
            }
        }

        /// <summary>
        /// Records current request activity for idle shutdown.
        /// </summary>
        private void TouchActivity()
        {
            Volatile.Write(ref lastActivityUnixMilliseconds, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        /// <summary>
        /// Gets how long the dashboard server has been idle.
        /// </summary>
        private TimeSpan GetIdleDuration()
        {
            var idleMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                - Volatile.Read(ref lastActivityUnixMilliseconds);
            return TimeSpan.FromMilliseconds(Math.Max(0, idleMilliseconds));
        }

        /// <summary>
        /// Creates a compact runtime snapshot for lifecycle diagnostics.
        /// </summary>
        private string CreateRuntimeSnapshot() =>
            $"{DashboardDiagnostics.CreateProcessSnapshot(serverId, host, port)} "
            + $"idleFor={GetIdleDuration()} sseClients={Volatile.Read(ref sseClientCount)} "
            + $"activeRequests={Volatile.Read(ref activeRequestCount)} shutdown={shutdown.IsCancellationRequested}";

        /// <summary>
        /// Handles one request and converts unexpected failures to HTTP errors.
        /// </summary>
        private async Task HandleRequestSafelyAsync(HttpListenerContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref activeRequestCount);
            TouchActivity();
            try {
                await HandleRequestAsync(context, cancellationToken);
            }
            catch (FileNotFoundException ex) {
                logger?.LogDebug(ex, "Dashboard resource was not found.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "not_found",
                        message = ex.Message
                    }, 404, cancellationToken);
                }
            }
            catch (KeyNotFoundException ex) {
                logger?.LogDebug(ex, "Dashboard resource was not found.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "not_found",
                        message = ex.Message
                    }, 404, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException) {
                logger?.LogDebug(ex, "Dashboard client disconnected.");
            }
            catch (TransformDatabaseSchemaIncompatibleException ex) {
                logger?.LogWarning(ex, "Dashboard request hit an incompatible transform database.");
                DashboardDiagnostics.Append($"Dashboard request hit incompatible transform database for `{context.Request.HttpMethod} {context.Request.RawUrl}`.", ex);
                try {
                    if (context.Response.OutputStream.CanWrite) {
                        await WriteJsonAsync(context, new {
                            error = "incompatible_transform_database",
                            message = ex.Message,
                            databasePath = ex.DatabasePath,
                            detail = ex.Detail
                        }, 409, cancellationToken);
                    }
                }
                catch (Exception writeEx) when (writeEx is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException) {
                    logger?.LogDebug(writeEx, "Dashboard failed to write incompatible database response.");
                    DashboardDiagnostics.Append("Dashboard failed to write incompatible database response.", writeEx);
                }
            }
            catch (TransformStateIncompatibleException ex) {
                logger?.LogWarning(ex, "Dashboard request hit incompatible transform state.");
                DashboardDiagnostics.Append($"Dashboard request hit incompatible transform state for `{context.Request.HttpMethod} {context.Request.RawUrl}`.", ex);
                try {
                    if (context.Response.OutputStream.CanWrite) {
                        await WriteJsonAsync(context, new {
                            error = "incompatible_transform_state",
                            message = ex.Message
                        }, 409, cancellationToken);
                    }
                }
                catch (Exception writeEx) when (writeEx is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException) {
                    logger?.LogDebug(writeEx, "Dashboard failed to write incompatible transform response.");
                    DashboardDiagnostics.Append("Dashboard failed to write incompatible transform response.", writeEx);
                }
            }
            catch (TransformReviewRequestException ex) {
                logger?.LogDebug(ex, "Dashboard review request was invalid.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = ex.Code,
                        message = ex.Message
                    }, 400, cancellationToken);
                }
            }
            catch (TransformReviewConflictException ex) {
                logger?.LogDebug(ex, "Dashboard review request conflicted with current state.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = ex.Code,
                        message = ex.Message
                    }, 409, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException) {
                logger?.LogDebug(ex, "Dashboard request was invalid.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "invalid_request",
                        message = ex.Message
                    }, 400, cancellationToken);
                }
            }
            catch (TransformNameConflictException ex) {
                logger?.LogDebug(ex, "Dashboard transform identifier is already in use.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "transform_name_conflict",
                        message = ex.Message
                    }, 409, cancellationToken);
                }
            }
            catch (InvalidOperationException ex) {
                logger?.LogDebug(ex, "Dashboard request conflicted with current state.");
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "conflict",
                        message = ex.Message
                    }, 409, cancellationToken);
                }
            }
            catch (SqliteException ex) {
                logger?.LogError(ex, "Dashboard request failed while saving transform state.");
                DashboardDiagnostics.Append(
                    $"Dashboard storage request failed for `{context.Request.HttpMethod} {context.Request.RawUrl}`.",
                    ex);
                if (context.Response.OutputStream.CanWrite) {
                    await WriteJsonAsync(context, new {
                        error = "storage_error",
                        message = "Unable to start next iteration because of an internal state failure."
                    }, 500, cancellationToken);
                }
            }
            catch (Exception ex) {
                logger?.LogError(ex, "Dashboard request failed.");
                DashboardDiagnostics.Append($"Dashboard request failed for `{context.Request.HttpMethod} {context.Request.RawUrl}`.", ex);
                try {
                    if (context.Response.OutputStream.CanWrite) {
                        await WriteTextAsync(context, 500, "text/plain; charset=utf-8", "dashboard request failed", cancellationToken);
                    }
                }
                catch (Exception writeEx) when (writeEx is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException) {
                    logger?.LogDebug(writeEx, "Dashboard failed to write request failure response.");
                    DashboardDiagnostics.Append("Dashboard failed to write request failure response.", writeEx);
                }
            }
            finally {
                Interlocked.Decrement(ref activeRequestCount);
            }
        }

        /// <summary>
        /// Routes one authenticated dashboard request.
        /// </summary>
        private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
        {
            var request = context.Request;
            var response = context.Response;
            ApplySecurityHeaders(response);
            if (!IsAllowedHost(request)) {
                await WriteTextAsync(context, 403, "text/plain; charset=utf-8", "host not allowed", cancellationToken);
                return;
            }
            var path = request.Url?.AbsolutePath ?? "/";
            var hasControlToken = HasValidControlToken(request);
            if (path == "/api/shutdown") {
                if (!hasControlToken) {
                    await WriteTextAsync(context, 403, "text/plain; charset=utf-8", "invalid compose dashboard control token", cancellationToken);
                    return;
                }
                if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                var shutdownRequest = await ReadJsonAsync<DashboardShutdownRequest>(request, cancellationToken);
                if (!TryBeginIterationShutdown(shutdownRequest.Force, out var activeTransformIds)) {
                    await WriteJsonAsync(context, new DashboardShutdownResponse {
                        ServerId = serverId,
                        Error = "dashboard_iterations_active",
                        Message = $"Dashboard owns active iterations for transform(s): {string.Join(", ", activeTransformIds)}. "
                            + "The server was left running.",
                        ActiveTransformIds = activeTransformIds
                    }, 409, cancellationToken);
                    return;
                }
                var warning = shutdownRequest.Force && activeTransformIds.Length > 0
                    ? $"Forced dashboard shutdown will interrupt active iterations for transform(s): {string.Join(", ", activeTransformIds)}. "
                        + "Interrupted work uses abandoned-worker recovery, not graceful cancellation."
                    : null;
                if (warning is not null) logger?.LogWarning("{Message}", warning);
                try {
                    await WriteJsonAsync(context, new DashboardShutdownResponse {
                        Stopped = true,
                        ServerId = serverId,
                        ActiveTransformIds = activeTransformIds,
                        Warning = warning
                    }, cancellationToken);
                }
                finally {
                    logger?.LogInformation("Stopping Compose dashboard server {ServerId} after authenticated shutdown request.", serverId);
                    shutdown.Cancel();
                }
                return;
            }
            if (path == "/api/database/rebuild") {
                if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                if (!HasValidBrowserAction(request, "rebuild-database")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Database rebuild requests must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                var rebuild = DashboardManager.RebuildDatabase();
                await WriteJsonAsync(context, rebuild, cancellationToken);
                return;
            }
            if (path == "/api/preferences") {
                if (string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(
                        context,
                        DashboardManager.GetUserPreferences(),
                        cancellationToken);
                    return;
                }
                if (!string.Equals(request.HttpMethod, "PUT", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(
                        context,
                        405,
                        "text/plain; charset=utf-8",
                        "method not allowed",
                        cancellationToken);
                    return;
                }
                if (!HasValidBrowserAction(request, "save-dashboard-preferences")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Dashboard preference updates must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                var update = await ReadJsonAsync<DashboardUserPreferencesUpdate>(
                    request,
                    cancellationToken);
                await WriteJsonAsync(
                    context,
                    DashboardManager.UpdateUserPreferences(update),
                    cancellationToken);
                return;
            }
            if (path == "/api/path/open") {
                if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                if (!HasValidBrowserAction(request, "open-path")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Open requests must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                string pathKind = request.QueryString["kind"];
                string absolutePath = pathKind?.ToLowerInvariant() switch {
                    "compose-home" => DashboardManager.CurrentDataRoot,
                    "compose-cli" => VersionUtils.GetComposeCliPath(),
                    _ => null
                };
                if (absolutePath is null) {
                    await WriteInvalidQueryAsync(context, "kind must be compose-home or compose-cli", cancellationToken);
                    return;
                }
                OpenDashboardPath(absolutePath);
                await WriteJsonAsync(context, new {
                    opened = true,
                    kind = pathKind,
                    absolutePath
                }, cancellationToken);
                return;
            }
            if (path == "/api/dashboard-health") {
                if (!string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                await WriteJsonAsync(
                    context,
                    await DashboardManager.GetRuntimeHealthAsync(),
                    cancellationToken);
                return;
            }
            if (path == "/api/runtime/update/copilot-cli") {
                if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                if (!HasValidBrowserAction(request, "update-copilot-cli")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Runtime update requests must include the matching dashboard action header.",
                        cancellationToken);
                    return;
                }
                var update = await DashboardManager.UpdateManagedCopilotCliAsync(cancellationToken);
                await WriteJsonAsync(context, update, cancellationToken);
                return;
            }
            if (path == "/api/workspaces") {
                if (string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(context, BuildWorkspaceList(), cancellationToken);
                    return;
                }
            }
            if (path == "/api/agent-options") {
                if (string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(context, agentDefaults.Get(), cancellationToken);
                    return;
                }
            }
            if (path.StartsWith("/api/workspaces/", StringComparison.OrdinalIgnoreCase)) {
                await HandleWorkspaceRouteAsync(context, cancellationToken);
                return;
            }
            if (path.StartsWith("/api/contract-authoring/", StringComparison.OrdinalIgnoreCase)) {
                await HandleContractAuthoringRouteAsync(
                    context, path["/api/contract-authoring/".Length..].ToLowerInvariant(), cancellationToken);
                return;
            }
            if (path == "/api/review/workspace") {
                await HandleReviewWorkspaceResolutionAsync(context, null, null, cancellationToken);
                return;
            }
            if (path == "/api/review/start") {
                await HandleReviewStartAsync(context, cancellationToken);
                return;
            }
            if (path == "/api/review/targets") {
                await HandleReviewWorkspaceTargetsAsync(context, cancellationToken);
                return;
            }
            if (path is "/api/review/commits" or "/api/review/commits/count") {
                await HandleReviewCommitsAsync(context, path.EndsWith("/count", StringComparison.Ordinal), cancellationToken);
                return;
            }
            if (!string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (path == "/api/health") {
                await WriteJsonAsync(context, new DashboardHealthResult {
                    ServerId = serverId,
                    Pid = Environment.ProcessId,
                    Version = VersionUtils.GetComposeVersion(),
                    BinaryStamp = DashboardManager.CreateBinaryStamp(),
                    SupportsProtectedShutdown = true
                }, cancellationToken);
                return;
            }
            if (path == "/") {
                var content = await ReadDashboardAssetAsync("dashboard.index.html");
                var preferences = DashboardManager.GetInitialUserPreferences(out var preferenceError);
                content = content.Replace(
                    "{{ASSET_VERSION}}",
                    WebUtility.UrlEncode(DashboardManager.CreateBinaryStamp()),
                    StringComparison.Ordinal);
                content = content.Replace(
                    "{{HAS_TRANSFORMS}}",
                    DashboardManager.GetInitialTransformPresence() switch {
                        true => "true",
                        false => "false",
                        null => "unavailable"
                    },
                    StringComparison.Ordinal);
                content = content.Replace(
                    "{{HORIZONTAL_NAVIGATION}}",
                    preferences?.HorizontalNavigation == true ? "true" : "false",
                    StringComparison.Ordinal);
                content = content.Replace(
                    "{{PREFERENCES_BOOTSTRAP}}",
                    WebUtility.HtmlEncode(JsonSerializer.Serialize(new { preferences, error = preferenceError }, JsonOptions)),
                    StringComparison.Ordinal);
                response.Headers["Cache-Control"] = "no-cache";
                await WriteTextAsync(context, 200, "text/html; charset=utf-8", content, cancellationToken);
                return;
            }
            if (path == "/assets/styles.css") {
                await WriteAssetAsync(context, "styles.css", "dashboard.styles.css", "text/css; charset=utf-8", cancellationToken);
                return;
            }
            if (path == "/assets/app.js") {
                await WriteAssetAsync(context, "app.js", "dashboard.app.js", "text/javascript; charset=utf-8", cancellationToken);
                return;
            }
            if (path == "/assets/bootstrap.js") {
                await WriteAssetAsync(context, "bootstrap.js", "dashboard.bootstrap.js", "text/javascript; charset=utf-8", cancellationToken);
                return;
            }
            await WriteTextAsync(context, 404, "text/plain; charset=utf-8", "not found", cancellationToken);
        }

        /// <summary>
        /// Routes workspace/transform-scoped dashboard API requests.
        /// </summary>
        private async Task HandleWorkspaceRouteAsync(HttpListenerContext context, CancellationToken cancellationToken)
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3 || !string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(segments[1], "workspaces", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 404, "text/plain; charset=utf-8", "not found", cancellationToken);
                return;
            }
            var workspaceId = Uri.UnescapeDataString(segments[2]);
            if (segments.Length == 4 && string.Equals(segments[3], "transforms", StringComparison.OrdinalIgnoreCase)) {
                await WriteJsonAsync(context, DashboardManager.GetWorkspaceWithTransforms(workspaceId).Transforms, cancellationToken);
                return;
            }
            if (segments.Length < 5 || !string.Equals(segments[3], "transforms", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 404, "text/plain; charset=utf-8", "not found", cancellationToken);
                return;
            }
            var workspace = DashboardManager.GetWorkspaceWithTransforms(workspaceId);
            var transformId = Uri.UnescapeDataString(segments[4]);
            var transform = workspace.Transforms.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, transformId, StringComparison.OrdinalIgnoreCase));
            if (segments.Length == 5) {
                if (!string.Equals(context.Request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    return;
                }
                if (!HasValidBrowserAction(context.Request, "delete-transform")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Delete requests must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                await WriteJsonAsync(
                    context,
                    DashboardManager.DeleteTransform(workspace.Workspace, transform, transformId),
                    cancellationToken);
                return;
            }
            var resourceSegments = segments.Skip(5).ToArray();
            bool contentOpenRequest =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "content", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "open", StringComparison.OrdinalIgnoreCase);
            bool targetOpenRequest =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 3
                && string.Equals(resourceSegments[0], "targets", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[2], "open", StringComparison.OrdinalIgnoreCase);
            bool pathOpenRequest =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "path", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "open", StringComparison.OrdinalIgnoreCase);
            bool reviewDecisionMutation =
                (string.Equals(context.Request.HttpMethod, "PUT", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(context.Request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase))
                && resourceSegments.Length == 3
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "decisions", StringComparison.OrdinalIgnoreCase);
            bool reviewDecisionClearAll =
                string.Equals(context.Request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "decisions", StringComparison.OrdinalIgnoreCase);
            bool reviewGenerationMutation =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(resourceSegments[1], "iteration", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(resourceSegments[1], "refine", StringComparison.OrdinalIgnoreCase));
            bool transformIterationMutation =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 1
                && (string.Equals(resourceSegments[0], "iteration", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(resourceSegments[0], "retry", StringComparison.OrdinalIgnoreCase));
            bool transformCancellationMutation =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 1
                && string.Equals(resourceSegments[0], "cancel", StringComparison.OrdinalIgnoreCase);
            bool transformTargetSelectorResolution =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 3
                && string.Equals(resourceSegments[0], "iteration", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "targets", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[2], "resolve", StringComparison.OrdinalIgnoreCase);
            bool contractAuthoringMutation =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && ((resourceSegments.Length == 1
                    && string.Equals(resourceSegments[0], "contract", StringComparison.OrdinalIgnoreCase))
                    || (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(resourceSegments[1], "contract", StringComparison.OrdinalIgnoreCase)));
            bool reviewTargetSelectorResolution =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 3
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "targets", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[2], "resolve", StringComparison.OrdinalIgnoreCase);
            bool reviewWorkspaceResolution =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "workspace", StringComparison.OrdinalIgnoreCase);
            bool reviewPatternValidation =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "pattern", StringComparison.OrdinalIgnoreCase);
            bool reviewPatternPreview =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "pattern-preview", StringComparison.OrdinalIgnoreCase);
            bool reviewEntryDefinition =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(resourceSegments[1], "requirement", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(resourceSegments[1], "validation", StringComparison.OrdinalIgnoreCase));
            bool reviewCapabilityDiscovery =
                string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)
                && resourceSegments.Length == 2
                && string.Equals(resourceSegments[0], "review", StringComparison.OrdinalIgnoreCase)
                && string.Equals(resourceSegments[1], "capabilities", StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)
                && !contentOpenRequest
                && !targetOpenRequest
                && !pathOpenRequest
                && !reviewDecisionMutation
                && !reviewDecisionClearAll
                && !reviewGenerationMutation
                && !transformIterationMutation
                && !transformCancellationMutation
                && !transformTargetSelectorResolution
                && !contractAuthoringMutation
                && !reviewWorkspaceResolution
                && !reviewPatternValidation
                && !reviewPatternPreview
                && !reviewEntryDefinition
                && !reviewCapabilityDiscovery
                && !reviewTargetSelectorResolution) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (transform is null) {
                await WriteJsonAsync(context, new {
                    error = "transform_not_registered",
                    message = $"Transform `{transformId}` is not registered."
                }, 404, cancellationToken);
                return;
            }
            if (transform.IsUnavailable) {
                await WriteJsonAsync(context, new {
                    error = "unavailable_transform",
                    message = transform.UnavailabilityReason
                }, 409, cancellationToken);
                return;
            }
            var service = DashboardManager.CreateService(workspace.Workspace, transform);
            await HandleTransformResourceRouteAsync(
                context,
                service,
                transformId,
                resourceSegments,
                cancellationToken);
        }

        /// <summary>
        /// Routes dashboard transform resources for a scoped service.
        /// </summary>
        private async Task HandleTransformResourceRouteAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            string[] resourceSegments,
            CancellationToken cancellationToken)
        {
            if (resourceSegments.Length == 0) {
                await WriteTextAsync(context, 404, "text/plain; charset=utf-8", "not found", cancellationToken);
                return;
            }
            var resource = resourceSegments[0].ToLowerInvariant();
            switch (resource) {
            case "iteration" when resourceSegments.Length == 1:
                await HandleTransformIterationStartAsync(context, service, transformId, cancellationToken);
                break;
            case "retry" when resourceSegments.Length == 1:
                await HandleIterationRetryAsync(context, service, transformId, cancellationToken);
                break;
            case "cancel" when resourceSegments.Length == 1:
                if (string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(context, service.GetCancellationContext(transformId), cancellationToken);
                }
                else if (string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    if (!HasValidBrowserAction(context.Request, "cancel")) {
                        await WriteMissingBrowserActionAsync(context, "Cancellation requires the dashboard action header.", cancellationToken);
                        break;
                    }
                    var request = await ReadJsonAsync<TransformCancellationRequest>(context.Request, cancellationToken);
                    await WriteJsonAsync(context, service.RequestCancellation(transformId, request), 202, cancellationToken);
                }
                else {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                }
                break;
            case "iteration" when resourceSegments.Length == 3 && resourceSegments[1] == "targets"
                && resourceSegments[2] == "catalog":
                await WriteJsonAsync(context, service.GetTransformIterationTargetCatalog(transformId), cancellationToken);
                break;
            case "iteration" when resourceSegments.Length == 3 && resourceSegments[1] == "targets"
                && resourceSegments[2] == "resolve":
                await HandleIterationTargetSelectorResolveAsync(context, service, transformId, cancellationToken);
                break;
            case "status" when resourceSegments.Length == 1:
                await WriteJsonAsync(context, service.GetTransformStatus(transformId), cancellationToken);
                break;
            case "agent-options" when resourceSegments.Length == 1:
                await WriteJsonAsync(
                    context,
                    agentDefaults.Get(service.GetLatestTransformRunAgentSelection(transformId)),
                    cancellationToken);
                break;
            case "contract" when resourceSegments.Length == 1:
                if (string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await HandleDashboardContractSaveAsync(
                        context, "edit-transform",
                        request => service.EditDashboardTransformAsync(transformId, request, cancellationToken),
                        cancellationToken);
                }
                else {
                    await WriteJsonAsync(
                        context,
                        await service.GetTransformDashboardContractAsync(transformId, cancellationToken),
                        cancellationToken);
                }
                break;
            case "target-progress" when resourceSegments.Length == 1:
                await WriteJsonAsync(context, service.GetTransformDashboardTargetProgress(transformId), cancellationToken);
                break;
            case "review":
                if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "refine", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewRefinementAsync(context, service, transformId, cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "contract", StringComparison.OrdinalIgnoreCase)) {
                    await HandleDashboardContractSaveAsync(
                        context, "create-review-contract",
                        request => service.CreateDashboardContractFromReviewAsync(transformId, request, cancellationToken),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "pattern", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewPatternValidationAsync(context, cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "requirement", StringComparison.OrdinalIgnoreCase)) {
                    await HandleContractEntryDefinitionAsync<TransformContractRequirement>(
                        context, "requirement", request => request.Normalize(1), cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "validation", StringComparison.OrdinalIgnoreCase)) {
                    await HandleContractEntryDefinitionAsync<TransformContractValidation>(
                        context, "validation", request => request.Normalize(1), cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "capabilities", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewCapabilityDiscoveryAsync(context, service, transformId, cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "pattern-preview", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewPatternPreviewAsync(context, cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "workspace", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewWorkspaceResolutionAsync(context, service, transformId, cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "page", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(context, service.GetTransformReviewPage(transformId), cancellationToken);
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "decisions", StringComparison.OrdinalIgnoreCase)) {
                    if (string.Equals(context.Request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase)) {
                        await HandleReviewDecisionClearAllAsync(
                            context,
                            service,
                            transformId,
                            cancellationToken);
                    }
                    else {
                        await WriteJsonAsync(
                            context,
                            service.GetTransformReviewDecisions(transformId),
                            cancellationToken);
                    }
                }
                else if (resourceSegments.Length == 2
                    && string.Equals(resourceSegments[1], "iteration", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewIterationStartAsync(
                        context,
                        service,
                        transformId,
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "targets", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(resourceSegments[2], "resolve", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewTargetSelectorResolveAsync(
                        context,
                        service,
                        transformId,
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "targets", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(resourceSegments[2], "catalog", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(
                        context,
                        service.GetTransformIterationTargetCatalog(transformId),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "children", StringComparison.OrdinalIgnoreCase)) {
                    var limit = ParsePositiveReviewQueryValue(
                        context.Request,
                        "limit",
                        defaultValue: 100,
                        maximum: 1000);
                    await WriteJsonAsync(
                        context,
                        service.GetTransformReviewChildren(
                            transformId,
                            Uri.UnescapeDataString(resourceSegments[2]),
                            context.Request.QueryString["target"]?.TrimToNull(),
                            context.Request.QueryString["cursor"],
                            limit,
                            context.Request.QueryString["revision"].TrimToNull(),
                            context.Request.QueryString["projection"].TrimToNull()),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "nodes", StringComparison.OrdinalIgnoreCase)) {
                    await WriteJsonAsync(
                        context,
                        service.GetTransformReviewNode(
                            transformId,
                            Uri.UnescapeDataString(resourceSegments[2]),
                            ParseReviewContextLines(context.Request),
                            context.Request.QueryString["findingsRevision"].TrimToNull(),
                            context.Request.QueryString["contentRevision"].TrimToNull()),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "decisions", StringComparison.OrdinalIgnoreCase)) {
                    await HandleReviewDecisionMutationAsync(
                        context,
                        service,
                        transformId,
                        Uri.UnescapeDataString(resourceSegments[2]),
                        cancellationToken);
                }
                else {
                    await WriteNotFoundAsync(context, cancellationToken);
                }
                break;
            case "evidence":
                if (resourceSegments.Length == 1) {
                    await WriteJsonAsync(context, service.GetTransformEvidenceCatalog(transformId), cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "validation-output", StringComparison.OrdinalIgnoreCase)) {
                    var validationId = context.Request.QueryString["key"];
                    if (string.IsNullOrWhiteSpace(validationId)) {
                        await WriteInvalidQueryAsync(context, "key is required", cancellationToken);
                        break;
                    }
                    await WriteJsonAsync(
                        context,
                        service.GetTransformDashboardValidationOutputPreview(
                            transformId,
                            Uri.UnescapeDataString(resourceSegments[2]),
                            validationId),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3) {
                    if (!TryParseEvidenceEntryBatchQuery(
                        context.Request,
                        out var batch,
                        out var batchSize,
                        out var evidenceError)) {
                        await WriteInvalidQueryAsync(context, evidenceError, cancellationToken);
                        break;
                    }
                    var evidenceKind = Uri.UnescapeDataString(resourceSegments[1]);
                    var evidenceKey = Uri.UnescapeDataString(resourceSegments[2]);
                    var evidenceProjection = context.Request.QueryString["projection"].TrimToNull();
                    if (string.Equals(evidenceProjection, "files", StringComparison.OrdinalIgnoreCase)) {
                        if (!string.Equals(
                            evidenceKind,
                            TransformEvidenceKinds.Pattern,
                            StringComparison.OrdinalIgnoreCase)) {
                            await WriteInvalidQueryAsync(
                                context,
                                "The files projection is supported only for pattern evidence.",
                                cancellationToken);
                            break;
                        }
                        await WriteJsonAsync(
                            context,
                            service.GetTransformEvidencePatternFiles(
                                transformId,
                                evidenceKey,
                                batch,
                                batchSize,
                                context.Request.QueryString["targetId"],
                                context.Request.QueryString["status"],
                                context.Request.QueryString["q"]),
                            cancellationToken);
                        break;
                    }
                    if (evidenceProjection is not null) {
                        await WriteInvalidQueryAsync(
                            context,
                            $"Evidence projection `{evidenceProjection}` is not supported.",
                            cancellationToken);
                        break;
                    }
                    await WriteJsonAsync(
                        context,
                        service.GetTransformEvidenceEntryBatch(
                            transformId,
                            evidenceKind,
                            evidenceKey,
                            batch,
                            batchSize,
                            context.Request.QueryString["targetId"],
                            context.Request.QueryString["status"],
                            context.Request.QueryString["q"]),
                        cancellationToken);
                }
                else {
                    await WriteNotFoundAsync(context, cancellationToken);
                }
                break;
            case "changes":
                if (resourceSegments.Length == 1) {
                    await WriteJsonAsync(context, service.GetTransformDashboardChanges(transformId), cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[1], "files", StringComparison.OrdinalIgnoreCase)) {
                    var filePath = context.Request.QueryString["path"];
                    if (string.IsNullOrWhiteSpace(filePath)) {
                        await WriteInvalidQueryAsync(context, "path is required", cancellationToken);
                        break;
                    }
                    await WriteJsonAsync(
                        context,
                        service.GetTransformDashboardChangedFile(
                            transformId,
                            Uri.UnescapeDataString(resourceSegments[2]),
                            filePath),
                        cancellationToken);
                }
                else {
                    await WriteNotFoundAsync(context, cancellationToken);
                }
                break;
            case "targets":
                if (resourceSegments.Length == 1) {
                    if (!TryParseTargetQuery(context.Request, out var targetQuery, out var targetError)) {
                        await WriteInvalidQueryAsync(context, targetError, cancellationToken);
                        break;
                    }
                    await WriteJsonAsync(
                        context,
                        service.GetTransformDashboardTargetPage(transformId, targetQuery),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 2) {
                    await WriteJsonAsync(
                        context,
                        service.GetTransformDashboardTargetDetail(transformId, Uri.UnescapeDataString(resourceSegments[1])),
                        cancellationToken);
                }
                else if (resourceSegments.Length == 3
                    && string.Equals(resourceSegments[2], "open", StringComparison.OrdinalIgnoreCase)) {
                    if (!HasValidBrowserAction(context.Request, "open-target")) {
                        await WriteMissingBrowserActionAsync(
                            context,
                            "Open requests must include the dashboard action header.",
                            cancellationToken);
                        break;
                    }
                    var targetId = Uri.UnescapeDataString(resourceSegments[1]);
                    var targetPath = service.GetTransformDashboardTargetLocation(transformId, targetId);
                    OpenDashboardPath(targetPath);
                    await WriteJsonAsync(context, new {
                        opened = true,
                        targetId,
                        absolutePath = targetPath
                    }, cancellationToken);
                }
                else {
                    await WriteNotFoundAsync(context, cancellationToken);
                }
                break;
            case "events" when resourceSegments.Length == 1:
                if (!TryParseEventQuery(context.Request, out var eventQuery, out var eventError)) {
                    await WriteInvalidQueryAsync(context, eventError, cancellationToken);
                    break;
                }
                await WriteJsonAsync(context, service.GetTransformDashboardEventPage(transformId, eventQuery), cancellationToken);
                break;
            case "event-facets" when resourceSegments.Length == 1:
                await WriteJsonAsync(context, service.GetTransformDashboardEventFacets(transformId), cancellationToken);
                break;
            case "event-insights" when resourceSegments.Length == 1:
                await WriteJsonAsync(context, service.GetTransformDashboardEventInsights(transformId), cancellationToken);
                break;
            case "path" when resourceSegments.Length == 2
                && string.Equals(resourceSegments[1], "open", StringComparison.OrdinalIgnoreCase):
                if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    break;
                }
                if (!HasValidBrowserAction(context.Request, "open-path")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Open requests must include the dashboard action header.",
                        cancellationToken);
                    break;
                }
                string pathKind = context.Request.QueryString["kind"];
                if (string.IsNullOrWhiteSpace(pathKind)) {
                    await WriteInvalidQueryAsync(context, "kind is required", cancellationToken);
                    break;
                }
                string selectorId = context.Request.QueryString["selector"];
                var openLocation = service.GetTransformDashboardOpenLocation(
                    transformId,
                    pathKind,
                    selectorId);
                OpenDashboardPath(openLocation);
                await WriteJsonAsync(context, new {
                    opened = true,
                    kind = pathKind,
                    path = openLocation
                }, cancellationToken);
                break;
            case "content" when resourceSegments.Length == 2
                && string.Equals(resourceSegments[1], "read", StringComparison.OrdinalIgnoreCase):
                if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    break;
                }
                string readContentPath = context.Request.QueryString["path"];
                if (string.IsNullOrWhiteSpace(readContentPath)) {
                    await WriteInvalidQueryAsync(context, "path is required", cancellationToken);
                    break;
                }
                var readContentKind = context.Request.QueryString["kind"].TrimToNull();
                var content = readContentKind switch {
                    null => service.GetTransformDashboardContentArtifactText(
                        transformId,
                        readContentPath),
                    "validation-output" =>
                        service.GetTransformDashboardValidationOutputText(
                            transformId,
                            readContentPath),
                    _ => throw new ArgumentException(
                        "Unsupported dashboard content kind.",
                        "kind")
                };
                await WriteJsonAsync(
                    context,
                    content,
                    cancellationToken);
                break;
            case "content" when resourceSegments.Length == 2
                && string.Equals(resourceSegments[1], "open", StringComparison.OrdinalIgnoreCase):
                if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    break;
                }
                if (!HasValidBrowserAction(context.Request, "open-content")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Open requests must include the dashboard action header.",
                        cancellationToken);
                    break;
                }
                string contentPath = context.Request.QueryString["path"];
                if (string.IsNullOrWhiteSpace(contentPath)) {
                    await WriteInvalidQueryAsync(context, "path is required", cancellationToken);
                    break;
                }
                var artifact = service.GetTransformDashboardContentArtifact(
                    transformId,
                    contentPath);
                OpenDashboardPath(artifact.AbsolutePath);
                await WriteJsonAsync(context, new {
                    opened = true,
                    relativePath = artifact.RelativePath,
                    absolutePath = artifact.AbsolutePath
                }, cancellationToken);
                break;
            case "tool-path" when resourceSegments.Length == 2
                && string.Equals(resourceSegments[1], "read", StringComparison.OrdinalIgnoreCase):
                if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    break;
                }
                if (!TryParseOptionalPositiveLong(
                    context.Request.QueryString["sequence"],
                    "sequence",
                    out var readToolPathSequence,
                    out var readToolPathError)
                    || readToolPathSequence is null) {
                    await WriteInvalidQueryAsync(
                        context,
                        readToolPathError ?? "sequence is required",
                        cancellationToken);
                    break;
                }
                await WriteJsonAsync(
                    context,
                    service.GetTransformDashboardToolPathText(
                        transformId,
                        readToolPathSequence.Value),
                    cancellationToken);
                break;
            case "tool-path" when resourceSegments.Length == 2
                && string.Equals(resourceSegments[1], "open", StringComparison.OrdinalIgnoreCase):
                if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                    await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                    break;
                }
                if (!HasValidBrowserAction(context.Request, "open-tool-path")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Tool-path open requests must include the dashboard action header.",
                        cancellationToken);
                    break;
                }
                if (!TryParseOptionalPositiveLong(
                    context.Request.QueryString["sequence"],
                    "sequence",
                    out var openToolPathSequence,
                    out var openToolPathError)
                    || openToolPathSequence is null) {
                    await WriteInvalidQueryAsync(
                        context,
                        openToolPathError ?? "sequence is required",
                        cancellationToken);
                    break;
                }
                var toolPath = service.GetTransformDashboardToolPath(
                    transformId,
                    openToolPathSequence.Value);
                OpenDashboardPath(toolPath);
                await WriteJsonAsync(context, new {
                    opened = true,
                    path = toolPath
                }, cancellationToken);
                break;
            case "stream" when resourceSegments.Length == 1:
                await StreamTransformInvalidationsAsync(context, service, transformId, cancellationToken);
                break;
            default:
                await WriteNotFoundAsync(context, cancellationToken);
                break;
            }
        }

        /// <summary>
        /// Parses bounded canonical context requested around review region diffs.
        /// </summary>
        private static int ParseReviewContextLines(HttpListenerRequest request)
        {
            var value = request?.QueryString["context"];
            if (string.IsNullOrWhiteSpace(value)) {
                return 0;
            }
            if (!int.TryParse(value, out var contextLines) || contextLines is < 0 or > 3) {
                throw new ArgumentException("Review context must be between 0 and 3 lines.");
            }
            return contextLines;
        }

        /// <summary>
        /// Parses one positive bounded review query value.
        /// </summary>
        private static int ParsePositiveReviewQueryValue(
            HttpListenerRequest request,
            string name,
            int defaultValue,
            int maximum)
        {
            var value = request?.QueryString[name];
            if (string.IsNullOrWhiteSpace(value)) {
                return defaultValue;
            }
            if (!int.TryParse(value, out var parsed) || parsed < 1 || parsed > maximum) {
                throw new ArgumentException(
                    $"Review {name} must be between 1 and {maximum}.");
            }
            return parsed;
        }

        /// <summary>
        /// Routes contract authoring without requiring an existing workspace or transform.
        /// </summary>
        private static async Task HandleContractAuthoringRouteAsync(
            HttpListenerContext context, string resource, CancellationToken cancellationToken)
        {
            switch (resource) {
            case "contract":
                await HandleDashboardContractSaveAsync(
                    context, "create-transform",
                    request => TransformService.CreateDashboardTransformAsync(
                        request, DashboardManager.CurrentDataRoot, cancellationToken),
                    cancellationToken);
                break;
            case "workspace":
                await HandleReviewWorkspaceResolutionAsync(context, null, null, cancellationToken);
                break;
            case "capabilities":
                await HandleReviewCapabilityDiscoveryAsync(context, null, null, cancellationToken);
                break;
            case "pattern":
                await HandleReviewPatternValidationAsync(context, cancellationToken);
                break;
            case "pattern-preview":
                await HandleReviewPatternPreviewAsync(context, cancellationToken);
                break;
            case "requirement":
                await HandleContractEntryDefinitionAsync<TransformContractRequirement>(
                    context, "requirement", request => request.Normalize(1), cancellationToken);
                break;
            case "validation":
                await HandleContractEntryDefinitionAsync<TransformContractValidation>(
                    context, "validation", request => request.Normalize(1), cancellationToken);
                break;
            default:
                await WriteNotFoundAsync(context, cancellationToken);
                break;
            }
        }

        /// <summary>
        /// Reads a confirmed authoring request and invokes the route's contract save operation.
        /// </summary>
        private static async Task HandleDashboardContractSaveAsync(
            HttpListenerContext context,
            string action,
            Func<TransformContractAuthoringRequest, Task<TransformContractAuthoringResult>> saveContract,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, action)) {
                await WriteMissingBrowserActionAsync(
                    context, "Contract authoring requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformContractAuthoringRequest>(context.Request, cancellationToken);
            TransformContractAuthoringResult contract;
            try {
                contract = await saveContract(request);
            }
            catch (InvalidDataException ex) {
                throw new ArgumentException(ex.Message, nameof(request), ex);
            }
            await WriteJsonAsync(context, contract, cancellationToken);
        }

        /// <summary>
        /// Returns read-only snippet and placeholder highlighting for the pattern editor.
        /// </summary>
        private static async Task HandleReviewPatternPreviewAsync(
            HttpListenerContext context, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "preview-review-pattern")) {
                await WriteMissingBrowserActionAsync(
                    context, "Pattern preview requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewPatternPreviewRequest>(context.Request, cancellationToken);
            ChangePatternDiffPreview preview;
            try {
                preview = TransformService.PreviewReviewContractPattern(request);
            }
            catch (InvalidDataException ex) {
                throw new ArgumentException(ex.Message, nameof(request), ex);
            }
            await WriteJsonAsync(context, preview, cancellationToken);
        }

        /// <summary>
        /// Validates one authored pattern without saving a contract.
        /// </summary>
        private static async Task HandleReviewPatternValidationAsync(
            HttpListenerContext context, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "validate-review-pattern")) {
                await WriteMissingBrowserActionAsync(
                    context, "Pattern validation requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewPatternRequest>(context.Request, cancellationToken);
            try {
                TransformService.ValidateReviewContractPattern(request);
            }
            catch (InvalidDataException ex) {
                throw new ArgumentException(ex.Message, nameof(request), ex);
            }
            await WriteJsonAsync(context, new { valid = true }, cancellationToken);
        }

        /// <summary>
        /// Normalizes an authored contract entry without saving it or executing commands.
        /// </summary>
        private static async Task HandleContractEntryDefinitionAsync<T>(
            HttpListenerContext context, string kind, Func<T, T> normalize, CancellationToken cancellationToken)
            where T : class
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, $"validate-review-{kind}")) {
                await WriteMissingBrowserActionAsync(
                    context, $"Contract {kind} authoring requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<T>(context.Request, cancellationToken);
            ArgumentNullException.ThrowIfNull(request);
            try {
                request = normalize(request);
            }
            catch (InvalidDataException ex) {
                throw new ArgumentException(ex.Message, nameof(request), ex);
            }
            await WriteJsonAsync(context, request, cancellationToken);
        }

        /// <summary>
        /// Lists capabilities available to authoring in the selected workspace.
        /// </summary>
        private static async Task HandleReviewCapabilityDiscoveryAsync(
            HttpListenerContext context, TransformService service, string transformId, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "discover-review-capabilities")) {
                await WriteMissingBrowserActionAsync(
                    context, "Capability discovery requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewWorkspaceRequest>(context.Request, cancellationToken);
            ArgumentNullException.ThrowIfNull(request);
            var capabilities = service is null
                ? await TransformService.GetContractCapabilitiesAsync(
                    request.Directory, DashboardManager.CurrentDataRoot, cancellationToken)
                : await service.GetReviewCapabilitiesAsync(transformId, request.Directory, cancellationToken);
            await WriteJsonAsync(
                context, capabilities, cancellationToken);
        }

        /// <summary>
        /// Validates or browses the selected authoring workspace.
        /// </summary>
        private static async Task HandleReviewWorkspaceResolutionAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "resolve-review-workspace")) {
                await WriteMissingBrowserActionAsync(
                    context, "Workspace selection requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewWorkspaceRequest>(context.Request, cancellationToken);
            ArgumentNullException.ThrowIfNull(request);
            await WriteJsonAsync(
                context,
                service is null
                    ? TransformService.ResolveContractWorkspace(request.Directory, browse: request.Browse)
                    : service.ResolveReviewWorkspace(transformId, request.Directory, request.Browse),
                cancellationToken);
        }

        /// <summary>
        /// Resolves a Run target filter without requiring review feedback.
        /// </summary>
        private static async Task HandleIterationTargetSelectorResolveAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "resolve-transform-targets")) {
                await WriteMissingBrowserActionAsync(
                    context,
                    "Target selector requests must include the dashboard action header.",
                    cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformIterationTargetSelectorRequest>(
                context.Request,
                cancellationToken);
            await WriteJsonAsync(
                context,
                service.ResolveTransformIterationTargetSelector(transformId, request.TargetSelector),
                cancellationToken);
        }

        /// <summary>
        /// Resolves a review target filter after validating its revision-bound feedback selection.
        /// </summary>
        private static async Task HandleReviewTargetSelectorResolveAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(
                    context,
                    405,
                    "text/plain; charset=utf-8",
                    "method not allowed",
                    cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "resolve-review-targets")) {
                await WriteMissingBrowserActionAsync(
                    context,
                    "Target selector requests must include the dashboard action header.",
                    cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewTargetSelectorRequest>(
                context.Request,
                cancellationToken);
            await WriteJsonAsync(
                context,
                service.ResolveTransformReviewTargetSelector(transformId, request),
                cancellationToken);
        }

        /// <summary>
        /// Saves or clears one revision-bound review decision.
        /// </summary>
        private static async Task HandleReviewDecisionMutationAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            string scopeKey,
            CancellationToken cancellationToken)
        {
            if (string.Equals(context.Request.HttpMethod, "PUT", StringComparison.OrdinalIgnoreCase)) {
                if (!HasValidBrowserAction(context.Request, "save-review-decision")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Review decision requests must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                var request = await ReadJsonAsync<TransformReviewDecisionRequest>(
                    context.Request,
                    cancellationToken);
                service.SaveTransformReviewDecision(
                    transformId,
                    request with {
                        ScopeKey = scopeKey
                    });
            }
            else if (string.Equals(context.Request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase)) {
                if (!HasValidBrowserAction(context.Request, "clear-review-decision")) {
                    await WriteMissingBrowserActionAsync(
                        context,
                        "Review decision requests must include the dashboard action header.",
                        cancellationToken);
                    return;
                }
                var request = await ReadJsonAsync<TransformReviewDecisionClearRequest>(
                    context.Request,
                    cancellationToken);
                service.ClearTransformReviewDecision(
                    transformId,
                    request with {
                        ScopeKey = scopeKey
                    });
            }
            else {
                await WriteTextAsync(
                    context,
                    405,
                    "text/plain; charset=utf-8",
                    "method not allowed",
                    cancellationToken);
                return;
            }
            await WriteJsonAsync(
                context,
                service.GetTransformReviewDecisions(transformId),
                cancellationToken);
        }

        /// <summary>
        /// Clears every revision-bound decision from the active review.
        /// </summary>
        private static async Task HandleReviewDecisionClearAllAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!HasValidBrowserAction(context.Request, "clear-review-decisions")) {
                await WriteMissingBrowserActionAsync(
                    context,
                    "Clear review feedback requests must include the dashboard action header.",
                    cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewDecisionClearRequest>(
                context.Request,
                cancellationToken);
            service.ClearAllTransformReviewDecisions(transformId, request);
            await WriteJsonAsync(
                context,
                service.GetTransformReviewDecisions(transformId),
                cancellationToken);
        }

        /// <summary>
        /// Lists or filters targets in the selected workspace without creating a review.
        /// </summary>
        private static async Task HandleReviewWorkspaceTargetsAsync(
            HttpListenerContext context, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "resolve-review-targets")) {
                await WriteMissingBrowserActionAsync(
                    context, "Target discovery requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewWorkspaceTargetsRequest>(context.Request, cancellationToken);
            ArgumentNullException.ThrowIfNull(request);
            await WriteJsonAsync(context, TransformService.GetReviewWorkspaceTargets(
                request.Directory, DashboardManager.CurrentDataRoot, request.TargetSelector), cancellationToken);
        }

        /// <summary>
        /// Discovers local history only when selected targets share a repository.
        /// </summary>
        private static async Task HandleReviewCommitsAsync(
            HttpListenerContext context, bool countOnly, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "discover-review-commits")) {
                await WriteMissingBrowserActionAsync(
                    context, "Commit discovery requires the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<TransformReviewCommitsRequest>(context.Request, cancellationToken);
            if (countOnly) {
                await WriteJsonAsync(context, await TransformService.GetReviewCommitCountAsync(
                    request, DashboardManager.CurrentDataRoot, cancellationToken), cancellationToken);
                return;
            }
            await WriteJsonAsync(context, await TransformService.GetReviewCommitsAsync(
                request, DashboardManager.CurrentDataRoot, cancellationToken), cancellationToken);
        }

        /// <summary>
        /// Starts existing-change analysis through the shared iteration and Progress lifecycle.
        /// </summary>
        private async Task HandleReviewStartAsync(
            HttpListenerContext context, CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "start-review")) {
                await WriteMissingBrowserActionAsync(
                    context, "Start requests must include the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<DashboardReviewStartRequest>(context.Request, cancellationToken);
            ArgumentNullException.ThrowIfNull(request);
            var agentOptions = agentDefaults.Select(request);
            InputValidation.ValidateMultilineTextArgument(request.Description, "Review description");
            if (request.FromCommit is not null) ArgumentException.ThrowIfNullOrWhiteSpace(request.FromCommit);
            if (request.ToCommit is not null) ArgumentException.ThrowIfNullOrWhiteSpace(request.ToCommit);
            if (request.SelectedTargetIds is not { Count: > 0 }) {
                throw new ArgumentException("Select at least one target to start a review.");
            }
            var workspace = TransformService.ResolveContractWorkspace(request.WorkspaceDirectory);
            var settings = TransformService.LoadDashboardWorkspaceSettings(
                workspace.WorkspaceDirectory, DashboardManager.CurrentDataRoot);
            var repositories = await TransformService.GetReviewWorkspaceRepositoriesAsync(
                workspace.WorkspaceDirectory, DashboardManager.CurrentDataRoot,
                request.SelectedTargetIds, stopAtMultipleRepositories: false, cancellationToken);
            TransformService.ValidateExistingChangeRepositories(
                repositories, request.FromCommit, request.ToCommit);
            var service = new TransformService(settings);
            cancellationToken.ThrowIfCancellationRequested();
            var transform = service.CreateExistingChangeReview();
            var iterationId = await StartDashboardIterationAsync(transform.Id, onStarted =>
                service.AnalyzeChangesAsync(
                    idOrName: transform.Id,
                    description: request.Description,
                    fromCommit: request.FromCommit,
                    toCommit: request.ToCommit,
                    targetIds: request.SelectedTargetIds,
                    agentOptions: agentOptions,
                    onIterationStarted: onStarted,
                    logger: logger,
                    cancellationToken: CancellationToken.None));
            await WriteJsonAsync(context, new {
                started = true,
                workspaceId = transform.WorkspaceMetadata.WorkspaceKey,
                transformId = transform.Id,
                iterationId,
                model = agentOptions.Model,
                reasoningEffort = agentOptions.ReasoningEffort?.ToString()
            }, 202, cancellationToken);
        }

        /// <summary>
        /// Starts one background transform iteration from active requested review changes.
        /// </summary>
        private async Task HandleReviewIterationStartAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(
                    context,
                    405,
                    "text/plain; charset=utf-8",
                    "method not allowed",
                    cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "start-review-iteration")) {
                await WriteMissingBrowserActionAsync(
                    context,
                    "Start requests must include the dashboard action header.",
                    cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<DashboardReviewIterationRequest>(
                context.Request,
                cancellationToken);
            var agentOptions = agentDefaults.Select(new DashboardAgentOptionsRequest {
                Model = request.Model,
                ReasoningEffort = request.ReasoningEffort
            });
            var reviewRequest = new TransformReviewIterationRequest {
                SourceIterationId = request.SourceIterationId,
                ReviewRevision = request.ReviewRevision,
                FindingsRevision = request.FindingsRevision,
                ExpectedDecisionRevision = request.ExpectedDecisionRevision,
                SelectedScopeKeys = request.SelectedScopeKeys,
                SelectedTargetIds = request.SelectedTargetIds,
                InitialContextKinds = request.InitialContextKinds
            };
            var selection = service.GetTransformReviewIterationSelection(transformId, reviewRequest);
            var iterationId = await StartDashboardIterationAsync(transformId, onStarted =>
                service.RunTransformReviewIterationAsync(
                    idOrName: transformId,
                    request: reviewRequest,
                    guidance: request.Guidance,
                    agentOptions: agentOptions,
                    onIterationStarted: onStarted,
                    logger: logger,
                    cancellationToken: CancellationToken.None));
            await WriteJsonAsync(context, new {
                started = true,
                iterationId,
                selection.TransformId,
                selection.TransformName,
                selection.RequestedChangesCount,
                selection.RequestedLocationCount,
                targetIds = selection.TargetIds,
                model = agentOptions.Model,
                reasoningEffort = agentOptions.ReasoningEffort?.ToString()
            }, 202, cancellationToken);
        }

        /// <summary>
        /// Starts semantic-only refinement through the shared queue lifecycle.
        /// </summary>
        private async Task HandleReviewRefinementAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "refine-review")) {
                await WriteMissingBrowserActionAsync(context,
                    "Refine requests must include the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<DashboardReviewRefinementRequest>(context.Request, cancellationToken);
            var agentOptions = agentDefaults.Select(new DashboardAgentOptionsRequest {
                Model = request.Model,
                ReasoningEffort = request.ReasoningEffort
            });
            var iterationId = await StartDashboardIterationAsync(transformId, onStarted =>
                service.RefineReviewAsync(
                    transformId, request,
                    agentOptions: agentOptions,
                    onIterationStarted: onStarted,
                    logger: logger,
                    cancellationToken: CancellationToken.None));
            await WriteJsonAsync(context, new {
                started = true, transformId, iterationId,
                model = agentOptions.Model,
                reasoningEffort = agentOptions.ReasoningEffort?.ToString()
            }, 202, cancellationToken);
        }

        /// <summary>
        /// Starts an explicitly confirmed Run without applying or consuming review feedback.
        /// </summary>
        private async Task HandleTransformIterationStartAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "start-transform-iteration")) {
                await WriteMissingBrowserActionAsync(context,
                    "Start requests must include the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<DashboardIterationRequest>(context.Request, cancellationToken);
            if (string.IsNullOrWhiteSpace(request.ExpectedContractDigest)) {
                throw new ArgumentException("Reopen Run to load the current saved contract before starting.");
            }
            if (request.SelectedTargetIds is not { Count: > 0 }) {
                throw new ArgumentException("Select at least one target to start an iteration.");
            }
            var status = service.GetTransformStatus(transformId);
            if (status.Content.Review) {
                throw new InvalidOperationException(
                    "Review is available. Start the next iteration from the review page.");
            }
            if (status.CurrentStatus is BackgroundTaskStatus.Running) {
                throw new InvalidOperationException("Wait until the transform's queues are idle.");
            }
            var agentOptions = agentDefaults.Select(new DashboardAgentOptionsRequest {
                Model = request.Model,
                ReasoningEffort = request.ReasoningEffort
            });
            var iterationId = await StartDashboardIterationAsync(transformId, onStarted =>
                service.RunTransformTargetsAsync(
                    idOrName: transformId,
                    targetIds: request.SelectedTargetIds,
                    guidance: request.Guidance,
                    acceptCriteria: true,
                    agentOptions: agentOptions,
                    onIterationStarted: onStarted,
                    includeReviewFeedback: false,
                    initialContextKinds: request.InitialContextKinds,
                    expectedContractDigest: request.ExpectedContractDigest,
                    logger: logger,
                    cancellationToken: CancellationToken.None));
            await WriteJsonAsync(context, new {
                started = true,
                iterationId,
                transformId,
                targetIds = request.SelectedTargetIds,
                model = agentOptions.Model,
                reasoningEffort = agentOptions.ReasoningEffort?.ToString()
            }, 202, cancellationToken);
        }

        /// <summary>
        /// Retries the saved operation without accepting replacement scope or instructions.
        /// </summary>
        private async Task HandleIterationRetryAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
                await WriteTextAsync(context, 405, "text/plain; charset=utf-8", "method not allowed", cancellationToken);
                return;
            }
            if (!HasValidBrowserAction(context.Request, "retry-iteration")) {
                await WriteMissingBrowserActionAsync(context,
                    "Retry requests must include the dashboard action header.", cancellationToken);
                return;
            }
            var request = await ReadJsonAsync<DashboardIterationRetryRequest>(context.Request, cancellationToken);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.IterationId);
            if (request.Model is null) {
                var previous = service.GetLatestTransformRunAgentSelection(transformId);
                request = request with {
                    Model = previous?.Model,
                    ReasoningEffort = request.ReasoningEffort ?? previous?.ReasoningEffort
                };
            }
            var agentOptions = agentDefaults.Select(request);
            var iterationId = await StartDashboardIterationAsync(transformId, onStarted =>
                service.RetryTransformIterationAsync(
                    idOrName: transformId,
                    iterationId: request.IterationId,
                    agentOptions: agentOptions,
                    onIterationStarted: onStarted,
                    logger: logger, cancellationToken: CancellationToken.None));
            await WriteJsonAsync(context, new { started = true, transformId, iterationId }, 202, cancellationToken);
        }

        /// <summary>
        /// Shares duplicate-start protection and durable acknowledgement across iteration actions.
        /// </summary>
        private async Task<long> StartDashboardIterationAsync(
            string transformId,
            Func<Action<long>, Task<TransformIterationResult>> run)
        {
            var iterationStarted = new TaskCompletionSource<long>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Task<TransformIterationResult> task;
            lock (iterationTasksLock) {
                if (iterationShutdownRequested || shutdown.IsCancellationRequested) {
                    throw new InvalidOperationException("The dashboard is stopping and cannot start a new iteration.");
                }
                if (iterationTasks.TryGetValue(transformId, out var running)
                    && !running.IsCompleted) {
                    throw new InvalidOperationException(
                        "A transform iteration is already starting or running.");
                }
                task = Task.Run(() => run(iterationId => iterationStarted.TrySetResult(iterationId)));
                iterationTasks[transformId] = task;
            }
            long iterationId;
            try {
                await Task.WhenAny(task, iterationStarted.Task);
                if (iterationStarted.Task.IsCompletedSuccessfully) {
                    iterationId = await iterationStarted.Task;
                }
                else {
                    var result = await task;
                    if (!result.Ok) {
                        var failure = result.Diagnostics.FirstOrDefault(diagnostic =>
                            string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
                        throw new InvalidOperationException(
                            $"Transform iteration did not start: {failure?.Message ?? "the request was rejected"}");
                    }
                    iterationId = result.IterationId
                        ?? throw new InvalidOperationException(
                            "Transform iteration completed without allocating a durable iteration.");
                }
            }
            catch {
                ReleaseIterationTask(transformId, task);
                throw;
            }
            _ = ObserveIterationAsync(transformId, task);
            return iterationId;
        }

        /// <summary>
        /// Observes and releases one dashboard-started transform iteration.
        /// </summary>
        private async Task ObserveIterationAsync(
            string transformId,
            Task<TransformIterationResult> task)
        {
            try {
                var result = await task;
                if (!result.Ok) {
                    var failure = result.Diagnostics.FirstOrDefault(diagnostic =>
                        string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase));
                    DashboardDiagnostics.Append(
                        $"Dashboard-started transform iteration failed for `{transformId}`: "
                        + (failure?.Message ?? "the iteration request was rejected."));
                }
            }
            catch (Exception exception) {
                logger?.LogError(
                    exception,
                    "Dashboard-started transform iteration failed for {TransformId}.",
                    transformId);
                DashboardDiagnostics.Append(
                    $"Dashboard-started transform iteration failed for `{transformId}`.",
                    exception);
            }
            finally {
                ReleaseIterationTask(transformId, task);
            }
        }

        /// <summary>
        /// Releases a completed or rejected dashboard-started iteration task.
        /// </summary>
        private void ReleaseIterationTask(string transformId, Task task)
        {
            lock (iterationTasksLock) {
                if (iterationTasks.TryGetValue(transformId, out var current)
                    && ReferenceEquals(current, task)) {
                    iterationTasks.Remove(transformId);
                }
            }
        }

        /// <summary>
        /// Opens one validated path with the operating system's associated application.
        /// </summary>
        private static void OpenDashboardPath(string absolutePath)
        {
            var process = Process.Start(new ProcessStartInfo {
                FileName = absolutePath,
                UseShellExecute = true
            });
            if (process is null) {
                throw new InvalidOperationException($"The default application could not open `{absolutePath}`.");
            }
            process.Dispose();
        }

        /// <summary>
        /// Streams compact transform resource invalidations.
        /// </summary>
        private async Task StreamTransformInvalidationsAsync(
            HttpListenerContext context,
            TransformService service,
            string transformId,
            CancellationToken cancellationToken)
        {
            if (!TryParseAfterSequence(context.Request.QueryString["after"], out var afterSequence)) {
                await WriteInvalidQueryAsync(context, "after must be a non-negative integer", cancellationToken);
                return;
            }
            if (!TryParseAfterSequence(context.Request.Headers["Last-Event-ID"], out var reconnectSequence)) {
                await WriteInvalidQueryAsync(context, "Last-Event-ID must be a non-negative integer", cancellationToken);
                return;
            }
            afterSequence = Math.Max(afterSequence, reconnectSequence);
            var response = context.Response;
            response.StatusCode = 200;
            response.ContentType = "text/event-stream; charset=utf-8";
            response.Headers["Cache-Control"] = "no-cache";
            Interlocked.Increment(ref sseClientCount);
            var transform = service.GetTransform(transformId);
            using var subscription = eventWatchers.Subscribe(
                transform.Id,
                transform.DatabaseFilePath,
                afterSequence,
                (sequence, limit) => service.ReadTransformDashboardInvalidationsAfter(transform.Id, sequence, limit));
            try {
                await foreach (var invalidation in subscription.Reader.ReadAllAsync(cancellationToken)) {
                    if (invalidation.Sequence < afterSequence) continue;
                    afterSequence = Math.Max(afterSequence, invalidation.Sequence);
                    await WriteSseAsync(response, "invalidate", invalidation.Sequence, invalidation, cancellationToken);
                }
            }
            finally {
                Interlocked.Decrement(ref sseClientCount);
                response.Close();
            }
        }

        /// <summary>
        /// Writes the standard route-level 404 response.
        /// </summary>
        private static Task WriteNotFoundAsync(HttpListenerContext context, CancellationToken cancellationToken) =>
            WriteTextAsync(context, 404, "text/plain; charset=utf-8", "not found", cancellationToken);

        /// <summary>
        /// Writes the standard invalid-query response.
        /// </summary>
        private static Task WriteInvalidQueryAsync(
            HttpListenerContext context,
            string message,
            CancellationToken cancellationToken) =>
            WriteJsonAsync(context, new {
                error = "invalid_query",
                message
            }, 400, cancellationToken);

        /// <summary>
        /// Builds the workspace list DTO for the frontend picker.
        /// </summary>
        internal static DashboardWorkspaceListResult BuildWorkspaceList()
        {
            var workspaces = DashboardManager.List().Workspaces
                .Select(workspace => new DashboardWorkspaceWithTransforms {
                    Workspace = workspace.Workspace,
                    Transforms = workspace.Transforms
                })
                .ToList();
            return new DashboardWorkspaceListResult {
                Workspaces = workspaces,
                ObservedAt = DateTimeOffset.UtcNow
            };
        }

        /// <summary>
        /// Applies defensive headers to dashboard responses.
        /// </summary>
        private static void ApplySecurityHeaders(HttpListenerResponse response)
        {
            response.Headers["Content-Security-Policy"] =
                "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; object-src 'none'";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
        }

        /// <summary>
        /// Writes one named SSE event.
        /// </summary>
        private static async Task WriteSseAsync(
            HttpListenerResponse response,
            string eventName,
            long eventId,
            object value,
            CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            await WriteRawAsync(response, $"id: {eventId}\nevent: {eventName}\ndata: {json}\n\n", cancellationToken);
        }

        /// <summary>
        /// Writes raw UTF-8 text to a streaming response.
        /// </summary>
        private static async Task WriteRawAsync(HttpListenerResponse response, string text, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await response.OutputStream.WriteAsync(bytes, cancellationToken);
            await response.OutputStream.FlushAsync(cancellationToken);
        }

        /// <summary>
        /// Reads one JSON request body.
        /// </summary>
        private static async Task<T> ReadJsonAsync<T>(
            HttpListenerRequest request,
            CancellationToken cancellationToken)
            where T : class
        {
            try {
                using var reader = new StreamReader(
                    request.InputStream,
                    request.ContentEncoding ?? Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true,
                    leaveOpen: true);
                var json = await reader.ReadToEndAsync(cancellationToken);
                return JsonSerializer.Deserialize<T>(json, JsonOptions)
                    ?? throw new ArgumentException("Request body is required.");
            }
            catch (JsonException exception) {
                throw new ArgumentException("Request body must be valid JSON.", exception);
            }
        }

        /// <summary>
        /// Writes a JSON response and closes the response stream.
        /// </summary>
        private static Task WriteJsonAsync(HttpListenerContext context, object value, CancellationToken cancellationToken) =>
            WriteJsonAsync(context, value, 200, cancellationToken);

        /// <summary>
        /// Writes a JSON response with the specified status code and closes the response stream.
        /// </summary>
        private static Task WriteJsonAsync(HttpListenerContext context, object value, int statusCode, CancellationToken cancellationToken)
        {
            byte[] bytes;
            bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            if (value is TransformReviewPage) {
                var body = PrepareResponseBody(context, bytes);
                return WritePreparedBodyAsync(
                    context,
                    statusCode,
                    "application/json; charset=utf-8",
                    body,
                    cancellationToken);
            }
            return WriteBodyAsync(context, statusCode, "application/json; charset=utf-8", bytes, cancellationToken);
        }

        /// <summary>
        /// Writes a dashboard static asset response.
        /// </summary>
        private async Task WriteAssetAsync(HttpListenerContext context, string assetFileName, string resourceSuffix, string contentType, CancellationToken cancellationToken)
        {
            var content = await ReadDashboardAssetAsync(resourceSuffix);
            context.Response.Headers["Cache-Control"] = "no-cache";
            await WriteTextAsync(context, 200, contentType, content, cancellationToken);
        }

        /// <summary>
        /// Reads a dashboard asset from embedded resources.
        /// </summary>
        private static Task<string> ReadDashboardAssetAsync(string resourceSuffix)
        {
            return Task.FromResult(ReadEmbeddedResource(resourceSuffix));
        }

        /// <summary>
        /// Writes a text response and closes the response stream.
        /// </summary>
        private static Task WriteTextAsync(HttpListenerContext context, int statusCode, string contentType, string content, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            return WriteBodyAsync(context, statusCode, contentType, bytes, cancellationToken);
        }

        /// <summary>
        /// Writes negotiated dashboard response bytes and closes the response stream.
        /// </summary>
        private static async Task WriteBodyAsync(HttpListenerContext context, int statusCode, string contentType, byte[] bytes, CancellationToken cancellationToken)
        {
            var body = PrepareResponseBody(context, bytes);
            await WritePreparedBodyAsync(context, statusCode, contentType, body, cancellationToken);
        }

        /// <summary>
        /// Prepares negotiated response compression.
        /// </summary>
        private static DashboardResponseBody PrepareResponseBody(HttpListenerContext context, byte[] bytes)
        {
            DashboardResponseBody body;
            body = DashboardResponseCompression.Prepare(
                bytes,
                context.Request.Headers["Accept-Encoding"]);
            return body;
        }

        /// <summary>
        /// Writes one prepared response body and closes the response stream.
        /// </summary>
        private static async Task WritePreparedBodyAsync(
            HttpListenerContext context,
            int statusCode,
            string contentType,
            DashboardResponseBody body,
            CancellationToken cancellationToken)
        {
            var response = context.Response;
            response.StatusCode = statusCode;
            response.ContentType = contentType;
            response.Headers["Vary"] = body.Vary;
            if (body.ContentEncoding != null) response.Headers["Content-Encoding"] = body.ContentEncoding;
            response.ContentLength64 = body.ContentLength;
            await response.OutputStream.WriteAsync(body.Bytes, cancellationToken);
            response.Close();
        }

        /// <summary>
        /// Reads an embedded dashboard resource.
        /// </summary>
        private static string ReadEmbeddedResource(string resourceSuffix)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Dashboard asset `{resourceSuffix}` was not embedded.");
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"Dashboard asset `{resourceSuffix}` could not be opened.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        /// <summary>
        /// Checks whether the request host is allowed for the configured loopback binding.
        /// </summary>
        private bool IsAllowedHost(HttpListenerRequest request)
        {
            var requestHost = NormalizeRequestHost(request.UserHostName);
            if (string.IsNullOrWhiteSpace(requestHost)) {
                return false;
            }
            if (string.Equals(requestHost, host, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
            return IsLoopbackHost(requestHost) && IsLoopbackHost(host);
        }

        /// <summary>
        /// Normalizes an HTTP host header value.
        /// </summary>
        private static string NormalizeRequestHost(string value)
        {
            value = value?.Trim();
            if (string.IsNullOrWhiteSpace(value)) {
                return null;
            }
            if (value.StartsWith("[", StringComparison.Ordinal)) {
                var end = value.IndexOf(']', StringComparison.Ordinal);
                return end > 0 ? value[1..end] : value.Trim('[', ']');
            }
            var colon = value.LastIndexOf(':');
            if (colon > 0 && value.IndexOf(':') == colon) {
                return value[..colon];
            }
            return value;
        }

        /// <summary>
        /// Checks whether the request carries the internal dashboard control token.
        /// </summary>
        private bool HasValidControlToken(HttpListenerRequest request) =>
            string.Equals(request.Headers[ControlTokenHeader], token, StringComparison.Ordinal);

        /// <summary>
        /// Checks whether a browser-originating mutation names the expected action.
        /// </summary>
        private static bool HasValidBrowserAction(HttpListenerRequest request, string action) =>
            string.Equals(request.Headers[BrowserActionHeader], action, StringComparison.Ordinal);

        /// <summary>
        /// Writes the canonical rejection for a browser mutation missing its action header.
        /// </summary>
        private static Task WriteMissingBrowserActionAsync(
            HttpListenerContext context,
            string message,
            CancellationToken cancellationToken) =>
            WriteJsonAsync(
                context,
                new {
                    error = MissingBrowserActionError,
                    message
                },
                403,
                cancellationToken);

        /// <summary>
        /// Checks whether a host value is loopback.
        /// </summary>
        private static bool IsLoopbackHost(string value) =>
            string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(value, out var address) && IPAddress.IsLoopback(address));

        /// <summary>
        /// Parses a non-negative stream cursor.
        /// </summary>
        private static bool TryParseAfterSequence(string value, out long sequence)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                sequence = 0;
                return true;
            }
            return long.TryParse(value, out sequence) && sequence >= 0;
        }

        /// <summary>
        /// Parses dashboard event query parameters.
        /// </summary>
        private static bool TryParseEventQuery(
            HttpListenerRequest request,
            out TransformEventQuery eventQuery,
            out string error)
        {
            var query = request.QueryString;
            eventQuery = null;
            error = null;
            if (!TryParseOptionalNonNegativeLong(query["after"], "after", out var after, out error)
                || !TryParseOptionalPositiveLong(query["before"], "before", out var before, out error)
                || !TryParseOptionalPositiveLong(query["event"], "event", out var eventSequence, out error)
                || !TryParseOptionalPositiveLong(query["iterationId"], "iterationId", out var iterationId, out error)
                || !TryParseOptionalPositiveInt(query["page"], "page", out var page, out error)
                || !TryParseEventLimit(query["limit"], out var limit, out error)) {
                return false;
            }
            if (after is not null && before is not null) {
                error = "after and before cannot be combined";
                return false;
            }
            if (page is not null && (after is not null || before is not null)) {
                error = "page cannot be combined with after or before";
                return false;
            }
            eventQuery = new TransformEventQuery {
                AfterSequence = after,
                BeforeSequence = before,
                Limit = limit,
                PageIndex = page,
                EventSequence = eventSequence,
                IterationId = iterationId,
                TargetId = query["targetId"],
                Severity = query["severity"],
                Kind = query["kind"],
                Category = query["category"],
                Search = query["q"]
            };
            return true;
        }

        /// <summary>
        /// Parses dashboard target page query parameters.
        /// </summary>
        private static bool TryParseTargetQuery(
            HttpListenerRequest request,
            out TransformDashboardTargetQuery targetQuery,
            out string error)
        {
            var query = request.QueryString;
            targetQuery = null;
            error = null;
            if (!TryParseOptionalPositiveInt(query["page"], "page", out var page, out error)
                || !TryParseTargetLimit(query["limit"], out var limit, out error)) {
                return false;
            }
            var status = query["status"]?.Trim().ToLowerInvariant();
            if (status is not null
                && status is not ("all" or "failed" or "canceled" or "review" or "running" or "queued" or "completed" or "pending")) {
                error = "status must be all, failed, canceled, review, running, queued, completed, or pending";
                return false;
            }
            targetQuery = new TransformDashboardTargetQuery {
                PageIndex = page ?? 1,
                Limit = limit,
                Status = status ?? "all",
                Search = query["q"]
            };
            return true;
        }

        /// <summary>
        /// Parses generic Evidence entry continuation batch parameters.
        /// </summary>
        private static bool TryParseEvidenceEntryBatchQuery(
            HttpListenerRequest request,
            out int batch,
            out int batchSize,
            out string error)
        {
            var query = request.QueryString;
            batch = 1;
            batchSize = TransformEvidenceEntryBatchPolicy.DefaultSize;
            error = null;
            if (!TryParseOptionalPositiveInt(query["batch"], "batch", out var parsedBatch, out error)
                || !TryParseEvidenceBatchSize(query["batchSize"], out batchSize, out error)) {
                return false;
            }
            batch = parsedBatch ?? 1;
            return true;
        }

        /// <summary>
        /// Parses an optional non-negative long query value.
        /// </summary>
        private static bool TryParseOptionalNonNegativeLong(
            string value,
            string name,
            out long? parsed,
            out string error)
        {
            parsed = null;
            error = null;
            if (value is null) {
                return true;
            }
            if (!long.TryParse(value, out var number) || number < 0) {
                error = $"{name} must be a non-negative integer";
                return false;
            }
            parsed = number;
            return true;
        }

        /// <summary>
        /// Parses an optional positive long query value.
        /// </summary>
        private static bool TryParseOptionalPositiveLong(
            string value,
            string name,
            out long? parsed,
            out string error)
        {
            parsed = null;
            error = null;
            if (value is null) {
                return true;
            }
            if (!long.TryParse(value, out var number) || number <= 0) {
                error = $"{name} must be a positive integer";
                return false;
            }
            parsed = number;
            return true;
        }

        /// <summary>
        /// Parses an optional positive integer query value.
        /// </summary>
        private static bool TryParseOptionalPositiveInt(
            string value,
            string name,
            out int? parsed,
            out string error)
        {
            parsed = null;
            error = null;
            if (value is null) {
                return true;
            }
            if (!int.TryParse(value, out var number) || number <= 0) {
                error = $"{name} must be a positive integer";
                return false;
            }
            parsed = number;
            return true;
        }

        /// <summary>
        /// Parses a bounded event page limit.
        /// </summary>
        private static bool TryParseEventLimit(string value, out int limit, out string error)
        {
            limit = DefaultEventLimit;
            error = null;
            if (value is null) {
                return true;
            }
            if (!int.TryParse(value, out limit) || limit is < 1 or > 1000) {
                error = "limit must be between 1 and 1000";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Parses an allowed target page size.
        /// </summary>
        private static bool TryParseTargetLimit(string value, out int limit, out string error)
        {
            limit = DefaultTargetLimit;
            error = null;
            if (value is null) {
                return true;
            }
            if (!int.TryParse(value, out limit) || limit is not (10 or 25 or 50 or 100)) {
                error = "limit must be 10, 25, 50, or 100";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Parses a bounded Evidence entry continuation batch size.
        /// </summary>
        private static bool TryParseEvidenceBatchSize(string value, out int batchSize, out string error)
        {
            batchSize = TransformEvidenceEntryBatchPolicy.DefaultSize;
            error = null;
            if (value is null) {
                return true;
            }
            if (!int.TryParse(value, out batchSize)
                || batchSize is < 1 or > TransformEvidenceEntryBatchPolicy.MaximumSize) {
                error = $"batchSize must be between 1 and {TransformEvidenceEntryBatchPolicy.MaximumSize}";
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Writes compact dashboard lifecycle diagnostics to the current user-local log.
    /// </summary>
    internal static class DashboardDiagnostics
    {
        /// <summary>
        /// Maximum exception text retained in one diagnostic entry.
        /// </summary>
        private const int MaxExceptionChars = 8192;

        /// <summary>
        /// Atomic marker preventing duplicate process handler registration.
        /// </summary>
        private static int processHandlersRegistered;

        /// <summary>
        /// Appends a diagnostic message to the current dashboard log.
        /// </summary>
        internal static void Append(string message, Exception exception = null)
        {
            AppendToLog(Environment.GetEnvironmentVariable(DashboardServerProcess.LogEnvironmentVariable), message, exception);
        }

        /// <summary>
        /// Appends a diagnostic message to an explicit dashboard log file.
        /// </summary>
        internal static void AppendToLog(string logPath, string message, Exception exception = null)
        {
            if (string.IsNullOrWhiteSpace(logPath)) {
                return;
            }
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                var builder = new StringBuilder()
                    .Append('[')
                    .Append(DateTimeOffset.UtcNow.ToString("O"))
                    .Append("] ")
                    .Append(message);
                if (exception is not null) {
                    builder.AppendLine()
                        .Append(TrimException(exception));
                }
                builder.AppendLine();
                File.AppendAllText(logPath, builder.ToString());
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or DirectoryNotFoundException
                or PathTooLongException
                or NotSupportedException
                or ArgumentException) {
                Trace.TraceWarning("Failed to write dashboard diagnostics to `{0}`: {1}", logPath, ex.Message);
            }
        }

        /// <summary>
        /// Registers process-wide lifecycle diagnostics.
        /// </summary>
        internal static void RegisterProcessHandlers()
        {
            if (Interlocked.Exchange(ref processHandlersRegistered, 1) != 0) {
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += (_, args) => {
                Append(
                    $"Unhandled exception. terminating={args.IsTerminating}",
                    args.ExceptionObject as Exception);
            };
            TaskScheduler.UnobservedTaskException += (_, args) => {
                Append("Unobserved task exception.", args.Exception);
                args.SetObserved();
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => {
                Append($"ProcessExit: {CreateProcessSnapshot(null, null, null)}");
            };
        }

        /// <summary>
        /// Registers Unix signal diagnostics and graceful shutdown hooks.
        /// </summary>
        internal static IReadOnlyList<IDisposable> RegisterPosixSignalHandlers(Action<string> onSignal)
        {
            if (OperatingSystem.IsWindows()) {
                return [];
            }
            var registrations = new List<IDisposable>();
            foreach (var signal in new[] { PosixSignal.SIGHUP, PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGTERM }) {
                try {
                    registrations.Add(PosixSignalRegistration.Create(signal, context => {
                        context.Cancel = true;
                        var name = signal.ToString();
                        Append($"Received {name}; starting graceful shutdown. {CreateProcessSnapshot(null, null, null)}");
                        onSignal?.Invoke(name);
                    }));
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException) {
                    Append($"Could not register {signal} handler.", ex);
                }
            }
            return registrations;
        }

        /// <summary>
        /// Creates a compact process snapshot for lifecycle logs.
        /// </summary>
        internal static string CreateProcessSnapshot(string serverId, string host, int? port)
        {
            var fields = new List<string> {
                $"pid={Environment.ProcessId}",
                $"ppid={FormatNullable(DashboardServerProcess.GetParentProcessId())}",
                $"pgid={FormatNullable(DashboardServerProcess.GetProcessGroupId())}",
                $"sid={FormatNullable(DashboardServerProcess.GetSessionId())}",
                $"cwd={Directory.GetCurrentDirectory()}",
                $"runtime={RuntimeInformation.FrameworkDescription}",
                $"os={RuntimeInformation.OSDescription.Trim()}"
            };
            if (!string.IsNullOrWhiteSpace(serverId)) {
                fields.Add($"serverId={serverId}");
            }
            if (!string.IsNullOrWhiteSpace(host) && port.HasValue) {
                fields.Add($"endpoint={host}:{port}");
            }
            return string.Join(' ', fields);
        }

        /// <summary>
        /// Truncates exception details to the dashboard log entry limit.
        /// </summary>
        private static string TrimException(Exception exception)
        {
            var text = exception.ToString();
            if (text.Length <= MaxExceptionChars) {
                return text;
            }
            return text[..MaxExceptionChars] + Environment.NewLine + "... truncated";
        }

        private static string FormatNullable(int? value) => value?.ToString() ?? "unknown";
    }

    /// <summary>
    /// Starts the dashboard server process with platform-appropriate detachment.
    /// </summary>
    internal static class DashboardServerProcess
    {
        /// <summary>
        /// Environment variable carrying the dashboard server log path.
        /// </summary>
        internal const string LogEnvironmentVariable = "COMPOSE_DASHBOARD_LOG";

        /// <summary>
        /// Starts the dashboard server process.
        /// </summary>
        internal static Process Start(string processPath, IReadOnlyList<string> args, string logPath)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return ProcessUtils.StartWindowsBreakawayFromCurrentJob(processPath, args);
            }
            var startInfo = new ProcessStartInfo {
                FileName = "/bin/sh",
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { }
            };
            startInfo.ArgumentList.Add("-c");
            // Preserve nohup behavior without requiring it on PATH.
            startInfo.ArgumentList.Add("trap '' HUP; exec \"$0\" \"$@\" </dev/null >>\"$COMPOSE_DASHBOARD_LOG\" 2>&1");
            startInfo.ArgumentList.Add(processPath);
            startInfo.Environment[LogEnvironmentVariable] = logPath;
            foreach (var arg in args) {
                startInfo.ArgumentList.Add(arg);
            }
            return Process.Start(startInfo);
        }

        /// <summary>
        /// Detaches the current Unix process from the launching terminal/session.
        /// </summary>
        internal static void DetachFromCurrentUnixSession(ILogger logger)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }
            try {
                var sessionId = SetSid();
                if (sessionId < 0) {
                    logger?.LogDebug("Compose dashboard setsid failed with errno {Errno}.", Marshal.GetLastWin32Error());
                    DashboardDiagnostics.Append($"setsid failed errno={Marshal.GetLastWin32Error()}.");
                    return;
                }
                logger?.LogInformation("Detached Compose dashboard server into Unix session {SessionId}.", sessionId);
                DashboardDiagnostics.Append($"setsid succeeded sessionId={sessionId}.");
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
                logger?.LogDebug(ex, "Compose dashboard could not detach from the Unix session.");
                DashboardDiagnostics.Append("Could not detach from Unix session.", ex);
            }
        }

        /// <summary>
        /// Gets the parent process id on Unix platforms.
        /// </summary>
        internal static int? GetParentProcessId() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? null : GetParentProcessIdNative();

        /// <summary>
        /// Gets the current process group id on Unix platforms.
        /// </summary>
        internal static int? GetProcessGroupId() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? null : GetProcessGroupIdNative();

        /// <summary>
        /// Gets the current session id on Unix platforms.
        /// </summary>
        internal static int? GetSessionId()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return null;
            }
            var sessionId = GetSessionIdNative(0);
            return sessionId >= 0 ? sessionId : null;
        }

        /// <summary>
        /// Creates a new Unix session for the current process.
        /// </summary>
        [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
        private static extern int SetSid();

        [DllImport("libc", EntryPoint = "getppid")]
        private static extern int GetParentProcessIdNative();

        [DllImport("libc", EntryPoint = "getpgrp")]
        private static extern int GetProcessGroupIdNative();

        [DllImport("libc", EntryPoint = "getsid", SetLastError = true)]
        private static extern int GetSessionIdNative(int pid);
    }

    /// <summary>
    /// One registered dashboard workspace.
    /// </summary>
    internal sealed record DashboardWorkspaceEntry
    {
        /// <summary>
        /// Stable dashboard workspace id.
        /// </summary>
        public string WorkspaceId { get; init; }

        /// <summary>
        /// Absolute workspace root directory.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Absolute Compose state directory for the workspace.
        /// </summary>
        public string StateDirectory { get; init; }

        /// <summary>
        /// Human-readable workspace display name.
        /// </summary>
        public string DisplayName { get; init; }

        /// <summary>
        /// Primary git remote name, when available.
        /// </summary>
        public string PrimaryRemoteName { get; init; }

        /// <summary>
        /// Primary git remote URL, when available.
        /// </summary>
        public string PrimaryRemoteUrl { get; init; }

        /// <summary>
        /// Last time the workspace was opened through the dashboard.
        /// </summary>
        public DateTimeOffset LastOpenedAt { get; init; }
    }

    /// <summary>
    /// Registered workspace plus discovered transforms for the frontend.
    /// </summary>
    internal sealed record DashboardWorkspaceWithTransforms
    {
        /// <summary>
        /// Registered workspace metadata.
        /// </summary>
        public DashboardWorkspaceEntry Workspace { get; init; }

        /// <summary>
        /// Saved transforms discovered in the workspace.
        /// </summary>
        public IReadOnlyList<TransformCatalogSummary> Transforms { get; init; }
    }

    /// <summary>
    /// Persisted metadata for the running dashboard server.
    /// </summary>
    internal sealed record DashboardServerMetadata
    {
        /// <summary>
        /// Unique server id used by health checks.
        /// </summary>
        public string ServerId { get; init; }

        /// <summary>
        /// Loopback host the server is bound to.
        /// </summary>
        public string Host { get; init; }

        /// <summary>
        /// TCP port the server is bound to.
        /// </summary>
        public int Port { get; init; }

        /// <summary>
        /// Internal control token required for side-effecting dashboard requests.
        /// </summary>
        public string Token { get; init; }

        /// <summary>
        /// Server process id.
        /// </summary>
        public int Pid { get; init; }

        /// <summary>
        /// UTC time when the server was started.
        /// </summary>
        public DateTimeOffset StartedAt { get; init; }

        /// <summary>
        /// Compose version information for diagnostics.
        /// </summary>
        public string Version { get; init; }

        /// <summary>
        /// Fingerprint for the binaries used by this server.
        /// </summary>
        public string BinaryStamp { get; init; }

        /// <summary>
        /// Executable path used to start the server process.
        /// </summary>
        public string ProcessPath { get; init; }

        /// <summary>
        /// File that receives detached server diagnostics.
        /// </summary>
        public string LogPath { get; init; }
    }

    /// <summary>
    /// Result returned by <c>compose dashboard start</c>.
    /// </summary>
    internal sealed record DashboardStartResult
    {
        /// <summary>
        /// Dashboard URL without authentication query parameters.
        /// </summary>
        public string Url { get; init; }

        /// <summary>
        /// Whether this open call started a new server.
        /// </summary>
        public bool Started { get; init; }

        /// <summary>
        /// Dashboard server id.
        /// </summary>
        public string ServerId { get; init; }

        /// <summary>
        /// Dashboard server host.
        /// </summary>
        public string Host { get; init; }

        /// <summary>
        /// Dashboard server port.
        /// </summary>
        public int Port { get; init; }

        /// <summary>
        /// Warning when server replacement deliberately interrupts active work.
        /// </summary>
        public string Warning { get; init; }
    }

    /// <summary>
    /// Result returned by <c>compose dashboard status</c>.
    /// </summary>
    internal sealed record DashboardStatusResult
    {
        /// <summary>
        /// Whether the dashboard server is currently healthy.
        /// </summary>
        public bool Running { get; init; }

        /// <summary>
        /// Running server metadata when healthy.
        /// </summary>
        public DashboardServerMetadata Server { get; init; }

        /// <summary>
        /// Registered dashboard workspaces.
        /// </summary>
        public IReadOnlyList<DashboardWorkspaceEntry> Workspaces { get; init; }

    }

    /// <summary>
    /// Result returned by <c>compose dashboard stop</c>.
    /// </summary>
    internal sealed record DashboardStopResult
    {
        /// <summary>
        /// Whether a dashboard server was stopped.
        /// </summary>
        public bool Stopped { get; init; }
        /// <summary>
        /// Stopped server id, when known.
        /// </summary>
        public string ServerId { get; init; }
        /// <summary>
        /// Stopped process id, when known.
        /// </summary>
        public int Pid { get; init; }
        /// <summary>
        /// Whether persisted server metadata was removed.
        /// </summary>
        public bool MetadataDeleted { get; init; }
        /// <summary>
        /// Stop outcome message.
        /// </summary>
        public string Message { get; init; }
        /// <summary>
        /// Warning when a forced stop deliberately interrupts active work.
        /// </summary>
        public string Warning { get; init; }
    }

    /// <summary>
    /// Result returned by <c>compose dashboard list</c>.
    /// </summary>
    internal sealed record DashboardListResult
    {
        /// <summary>
        /// Registered workspaces with discovered transforms.
        /// </summary>
        public IReadOnlyList<DashboardWorkspaceWithTransforms> Workspaces { get; init; }
    }

    /// <summary>
    /// Frontend workspace picker response.
    /// </summary>
    internal sealed record DashboardWorkspaceListResult
    {
        /// <summary>
        /// Registered workspaces with discovered transforms.
        /// </summary>
        public IReadOnlyList<DashboardWorkspaceWithTransforms> Workspaces { get; init; }

        /// <summary>
        /// UTC time when the workspace registry snapshot was produced.
        /// </summary>
        public DateTimeOffset ObservedAt { get; init; }
    }

    /// <summary>
    /// Internal stop operation outcome.
    /// </summary>
    /// <param name="Stopped">Whether the recorded process stopped.</param>
    /// <param name="MetadataDeleted">Whether persisted server metadata was removed.</param>
    /// <param name="Message">Human-readable stop outcome.</param>
    /// <param name="Warning">Warning about deliberately interrupted work.</param>
    internal sealed record DashboardStopAttempt(bool Stopped, bool MetadataDeleted, string Message, string Warning = null);

    /// <summary>
    /// Authenticated request to stop the dashboard with optional work interruption.
    /// </summary>
    internal sealed record DashboardShutdownRequest
    {
        /// <summary>
        /// Whether active iterations may be interrupted.
        /// </summary>
        public bool Force { get; init; }
    }

    /// <summary>
    /// Shutdown acceptance or refusal, including the active transform identifiers.
    /// </summary>
    internal sealed record DashboardShutdownResponse
    {
        /// <summary>
        /// Whether shutdown was accepted.
        /// </summary>
        public bool Stopped { get; init; }
        /// <summary>
        /// Identity of the server that handled the request.
        /// </summary>
        public string ServerId { get; init; }
        /// <summary>
        /// Stable refusal code.
        /// </summary>
        public string Error { get; init; }
        /// <summary>
        /// Reason shutdown was refused.
        /// </summary>
        public string Message { get; init; }
        /// <summary>
        /// Transforms with active dashboard-owned iteration tasks.
        /// </summary>
        public string[] ActiveTransformIds { get; init; } = [];
        /// <summary>
        /// Warning about deliberately interrupted work.
        /// </summary>
        public string Warning { get; init; }
    }

    /// <summary>
    /// Prevents a refused or unverified shutdown from falling back to a process kill.
    /// </summary>
    internal sealed class DashboardShutdownException(string code, string message) : InvalidOperationException(message)
    {
        /// <summary>
        /// Stable command error code for the shutdown refusal.
        /// </summary>
        public string Code { get; } = code;
    }

    /// <summary>
    /// Internal capability state for runtime update actions.
    /// </summary>
    internal sealed record DashboardRuntimeUpdateState(
        bool ManagedCliActive,
        DashboardRuntimeActionAvailability CopilotCli);

    /// <summary>
    /// Whether one Health update action is currently available.
    /// </summary>
    internal sealed record DashboardRuntimeActionAvailability
    {
        public bool Available { get; init; }
        public string DisabledReason { get; init; }

        internal static DashboardRuntimeActionAvailability Enabled() =>
            new() { Available = true };

        internal static DashboardRuntimeActionAvailability Disabled(string reason) =>
            new() { DisabledReason = reason };
    }

    /// <summary>
    /// Structured result of one Health runtime update action.
    /// </summary>
    internal sealed record DashboardRuntimeUpdateResult
    {
        public bool Succeeded { get; init; }
        public string Message { get; init; }
    }

    /// <summary>
    /// Transform-independent dashboard health page response.
    /// </summary>
    internal sealed record DashboardRuntimeHealth
    {
        /// <summary>
        /// Dashboard resource operation name.
        /// </summary>
        public string Operation { get; init; } = "health";

        /// <summary>
        /// Transform event sequence associated with this global resource.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Running Compose CLI version.
        /// </summary>
        public string ComposeVersion { get; init; }

        /// <summary>
        /// Active Compose data root.
        /// </summary>
        public string ComposeHome { get; init; }

        /// <summary>
        /// Running Compose CLI executable path.
        /// </summary>
        public string ComposeCliPath { get; init; }

        /// <summary>
        /// GitHub Copilot SDK version.
        /// </summary>
        public string CopilotSdkVersion { get; init; }

        /// <summary>
        /// Active GitHub Copilot CLI executable path.
        /// </summary>
        public string CopilotCliPath { get; init; }

        /// <summary>
        /// Discovered GitHub Copilot CLI version.
        /// </summary>
        public string CopilotCliVersion { get; init; }

        /// <summary>
        /// Whether the GitHub Copilot CLI readiness probe succeeded.
        /// </summary>
        public bool? CopilotCliReady { get; init; }

        /// <summary>
        /// GitHub Copilot CLI readiness error, when unavailable.
        /// </summary>
        public string CopilotCliError { get; init; }

        /// <summary>
        /// Whether the active GitHub Copilot CLI is the SDK-required Compose-managed executable.
        /// </summary>
        public bool CopilotCliManaged { get; init; }

        /// <summary>
        /// Availability of the Compose-managed Copilot CLI update action.
        /// </summary>
        public DashboardRuntimeActionAvailability CopilotCliUpdate { get; init; }

        /// <summary>
        /// Expected Compose storage schema version.
        /// </summary>
        public int? StorageVersion { get; init; }

        /// <summary>
        /// Root Compose database availability state.
        /// </summary>
        public string RootDatabaseState { get; init; }

        /// <summary>
        /// Root Compose database path.
        /// </summary>
        public string RootDatabasePath { get; init; }

        /// <summary>
        /// Root Compose database error, when unavailable.
        /// </summary>
        public string RootDatabaseError { get; init; }
    }

    /// <summary>
    /// Result of rebuilding the root Compose database.
    /// </summary>
    internal sealed record DashboardDatabaseRebuildResult
    {
        public int TransformCount { get; init; }
        public int WorkspaceCount { get; init; }
        public int DeletedTransformCount { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = [];
    }

    /// <summary>
    /// User-owned dashboard and runtime preferences.
    /// </summary>
    internal sealed record DashboardUserPreferences
    {
        /// <summary>
        /// Global dashboard theme.
        /// </summary>
        public string Theme { get; init; } = "system";
        /// <summary>
        /// Whether navigation uses the horizontal header.
        /// </summary>
        public bool HorizontalNavigation { get; init; }
        /// <summary>
        /// Whether review-page region diffs include bounded unchanged context.
        /// </summary>
        public bool ShowReviewContext { get; init; }
        /// <summary>
        /// Whether semantic review-page leaves show compact repeated-change previews.
        /// </summary>
        public bool CompactReviewChanges { get; init; } = true;
        /// <summary>
        /// Whether compact repeated changes show up to three representative examples.
        /// </summary>
        public bool ShowMultipleCompactExamples { get; init; } = true;
        /// <summary>
        /// Whether full review occurrence lists group locations by changed file.
        /// </summary>
        public bool GroupReviewOccurrencesByFile { get; init; } = true;
        /// <summary>
        /// Whether Review feedback buttons follow row descriptions.
        /// </summary>
        public bool InlineReviewFeedbackButtons { get; init; }
        /// <summary>
        /// Whether Progress shows per-target outcomes and progress.
        /// </summary>
        public bool ShowPerTargetOutcomes { get; init; }
        /// <summary>
        /// Layout applied to every dashboard diff renderer.
        /// </summary>
        public string DiffLayout { get; init; } = "inline";
        /// <summary>
        /// Whether changes-page displays whitespace glyphs.
        /// </summary>
        public bool ShowDiffWhitespace { get; init; }
        /// <summary>
        /// Whether changes-page displays edit-region markers.
        /// </summary>
        public bool ShowDiffEditRegions { get; init; }
        /// <summary>
        /// Whether changes-page displays issue and pattern evidence.
        /// </summary>
        public bool ShowDiffEvidence { get; init; } = true;
    }

    /// <summary>
    /// Partial dashboard user-preference update.
    /// </summary>
    internal sealed record DashboardUserPreferencesUpdate
    {
        /// <summary>
        /// Optional replacement for the global dashboard theme.
        /// </summary>
        public string Theme { get; init; }
        /// <summary>
        /// Optional replacement for the navigation layout.
        /// </summary>
        public bool? HorizontalNavigation { get; init; }
        /// <summary>
        /// Optional replacement for review-page region context.
        /// </summary>
        public bool? ShowReviewContext { get; init; }
        /// <summary>
        /// Optional replacement for compact repeated review-page changes.
        /// </summary>
        public bool? CompactReviewChanges { get; init; }
        /// <summary>
        /// Optional replacement for multiple compact review examples.
        /// </summary>
        public bool? ShowMultipleCompactExamples { get; init; }
        /// <summary>
        /// Optional replacement for grouping review occurrences by changed file.
        /// </summary>
        public bool? GroupReviewOccurrencesByFile { get; init; }
        /// <summary>
        /// Optional replacement for inline Review feedback buttons.
        /// </summary>
        public bool? InlineReviewFeedbackButtons { get; init; }
        /// <summary>
        /// Optional replacement for Progress target outcome visibility.
        /// </summary>
        public bool? ShowPerTargetOutcomes { get; init; }
        /// <summary>
        /// Optional replacement for the shared dashboard diff layout.
        /// </summary>
        public string DiffLayout { get; init; }
        /// <summary>
        /// Optional replacement for changes-page whitespace visibility.
        /// </summary>
        public bool? ShowDiffWhitespace { get; init; }
        /// <summary>
        /// Optional replacement for changes-page edit-region visibility.
        /// </summary>
        public bool? ShowDiffEditRegions { get; init; }
        /// <summary>
        /// Optional replacement for changes-page evidence visibility.
        /// </summary>
        public bool? ShowDiffEvidence { get; init; }
    }

    /// <summary>
    /// Dashboard server health response.
    /// </summary>
    internal sealed record DashboardHealthResult
    {
        /// <summary>
        /// Server id for health verification.
        /// </summary>
        public string ServerId { get; init; }

        /// <summary>
        /// Current server process id.
        /// </summary>
        public int Pid { get; init; }

        /// <summary>
        /// Compose version information for diagnostics.
        /// </summary>
        public string Version { get; init; }

        /// <summary>
        /// Fingerprint for the binaries used by this server.
        /// </summary>
        public string BinaryStamp { get; init; }

        /// <summary>
        /// Whether authenticated shutdown can protect active iteration tasks.
        /// </summary>
        public bool SupportsProtectedShutdown { get; init; }
    }
}
