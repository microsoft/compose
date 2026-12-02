////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      dashboard_scenarios.cs
//
//  Abstract:
//      Expected-output tests for dashboard TypeScript scenarios.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Storage;
using Compose.Transforms;
using Compose.Utils;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored dashboard backend and TypeScript test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Stable dashboard TypeScript result serialization options.
        /// </summary>
        private static readonly JsonSerializerOptions dashboardResultJsonOptions =
            new() {
                PropertyNameCaseInsensitive = true
            };

        /// <summary>
        /// Process-local dashboard TypeScript result cache.
        /// </summary>
        private static readonly Lazy<Task<IReadOnlyDictionary<string, DashboardTypeScriptCase>>>
            dashboardTypeScriptCases =
                new(LoadDashboardTypeScriptCasesAsync);

        /// <summary>
        /// Shared prerequisites for every TypeScript dashboard scenario.
        /// </summary>
        private static readonly ScenarioRequirements dashboardTypeScriptRequirements =
            new() {
                RequiredCommands = ["node", "npm"],
                RequiredCommandChecks = ["node --version", "npm --version"],
                RequiredWorkingDirectory = "src/Compose.Cli/dashboard",
                RequiredFiles = [
                    "src/Compose.Cli/dashboard/node_modules/typescript/lib/tsc.js",
                    "src/Compose.Cli/dashboard/node_modules/esbuild/bin/esbuild"
                ],
                RequiredDirectories = [
                    "src/Compose.Cli/dashboard/node_modules/@types/node"
                ],
                RequiredSetupHint =
                    "Run `npm ci` in `src/Compose.Cli/dashboard` to enable this optional local test.",
                SkipOnPlatforms = [TestPlatform.AzureDevOps],
                SkipReason =
                    "Compose dashboard TypeScript tests are local-only for now."
            };

        /// <summary>
        /// Runs one authored dashboard backend scenario.
        /// </summary>
        private async Task<string> ExecuteDashboardScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var operation = testCase.RequireString("operation")?.Trim().ToLowerInvariant();
            if (!IsDashboardBackendOperation(operation)) {
                return await RunTypeScriptScenarioAsync(testCase);
            }
            return operation switch {
                "transport-compression" =>
                    ExecuteDashboardTransportCompression(testCase),
                "service-reuse" =>
                    ExecuteDashboardTransformServiceReuse(testCase),
                "catalog-projection" =>
                    ExecuteDashboardWorkspaceCatalogProjection(testCase),
                "abandoned-monitor-schedule" =>
                    ExecuteDashboardAbandonedIterationMonitorSchedule(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported dashboard operation `{operation}`.")
            };
        }

        /// <summary>
        /// Gets runner requirements for one dashboard scenario.
        /// </summary>
        private static ScenarioRequirements GetDashboardRequirements(
            MarkdownScenarioCase testCase)
        {
            if (IsDashboardBackendOperation(testCase.RequireString("operation"))) return null;
            return dashboardTypeScriptRequirements;
        }

        /// <summary>
        /// Gets shared TypeScript batch preparation for one dashboard scenario.
        /// </summary>
        private static ScenarioPreparation GetDashboardPreparation(
            MarkdownScenarioCase testCase)
        {
            if (IsDashboardBackendOperation(testCase.RequireString("operation"))) return null;
            return new ScenarioPreparation(
                "dashboard-typescript",
                PrepareDashboardTypeScriptCasesAsync);
        }

        /// <summary>
        /// Identifies operations executed by the native dashboard scenario host.
        /// </summary>
        private static bool IsDashboardBackendOperation(string operation) =>
            operation?.Trim().ToLowerInvariant() is
                "transport-compression"
                or "service-reuse"
                or "catalog-projection"
                or "abandoned-monitor-schedule";

        /// <summary>
        /// Builds and executes the shared TypeScript batch before individual case timing begins.
        /// </summary>
        private static async Task PrepareDashboardTypeScriptCasesAsync()
        {
            _ = await dashboardTypeScriptCases.Value;
        }

        /// <summary>
        /// Runs one authored dashboard TypeScript scenario from the cached batch.
        /// </summary>
        private static async Task<string> RunTypeScriptScenarioAsync(
            MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var cases = await dashboardTypeScriptCases.Value;
            if (!cases.TryGetValue(testCase.TestName, out var result)) {
                throw new InvalidDataException(
                    $"Dashboard TypeScript scenario `{testCase.TestName}` was not returned by the runner.");
            }
            testCase.ConsumeProperties(result.ConsumedPropertyNames);
            testCase.ConsumeInputs(result.ConsumedInputNames);
            if (!string.IsNullOrWhiteSpace(result.Stdout)) {
                Console.WriteLine(result.Stdout.TrimEnd());
            }
            if (!result.Ok) {
                throw new DashboardTypeScriptException(
                    result.Error?.Name,
                    result.Error?.Message,
                    result.Error?.Stack);
            }
            return result.Output?.TrimEnd() ?? string.Empty;
        }

        /// <summary>
        /// Tests dashboard response compression negotiation and payload bytes.
        /// </summary>
        private static string ExecuteDashboardTransportCompression(
            MarkdownScenarioCase testCase)
        {
            var matrix = ParseDashboardInput(testCase, "transport matrix");
            var large = matrix.GetProperty("largePayload");
            var smallPayload = matrix.GetProperty("smallPayload");
            var encodings = matrix.GetProperty("acceptEncoding");
            var largeBytes = Encoding.UTF8.GetBytes(new string(
                large.GetProperty("character").GetString()[0],
                large.GetProperty("length").GetInt32()));
            var compressed = PrepareResponseBody(largeBytes, encodings.GetProperty("gzip").GetString());
            var compressedBytes = GetResponseBytes(compressed);
            var compressedEncoding = GetResponseProperty<string>(compressed, "ContentEncoding");
            var plain = PrepareResponseBody(largeBytes, encodings.GetProperty("plain").GetString());
            var plainBytes = GetResponseBytes(plain);
            var disabled = PrepareResponseBody(largeBytes, encodings.GetProperty("disabled").GetString());
            var disabledBytes = GetResponseBytes(disabled);
            var wildcard = PrepareResponseBody(largeBytes, encodings.GetProperty("wildcard").GetString());
            var wildcardOverride = PrepareResponseBody(largeBytes, encodings.GetProperty("wildcardOverride").GetString());
            var identityDisabled = PrepareResponseBody(largeBytes, encodings.GetProperty("identityDisabled").GetString());
            var invalidOverride = PrepareResponseBody(largeBytes, encodings.GetProperty("invalidOverride").GetString());
            var smallBytes = Encoding.UTF8.GetBytes(new string(
                smallPayload.GetProperty("character").GetString()[0],
                smallPayload.GetProperty("length").GetInt32()));
            var small = PrepareResponseBody(smallBytes, encodings.GetProperty("small").GetString());
            var smallWireBytes = GetResponseBytes(small);
            var output = string.Join("\n", new[] {
                $"large-gzip compressed={Bool(compressedEncoding == "gzip")} roundTrip={Bool(Decompress(compressedBytes).SequenceEqual(largeBytes))} smaller={Bool(compressedBytes.Length < largeBytes.Length)}",
                $"large-plain compressed={Bool(GetResponseProperty<string>(plain, "ContentEncoding") != null)} unchanged={Bool(plainBytes.SequenceEqual(largeBytes))}",
                $"q0 compressed={Bool(GetResponseProperty<string>(disabled, "ContentEncoding") != null)} unchanged={Bool(disabledBytes.SequenceEqual(largeBytes))}",
                $"wildcard compressed={Bool(GetResponseProperty<string>(wildcard, "ContentEncoding") == "gzip")}",
                $"gzip-override compressed={Bool(GetResponseProperty<string>(wildcardOverride, "ContentEncoding") != null)}",
                $"identity-q0 compressed={Bool(GetResponseProperty<string>(identityDisabled, "ContentEncoding") == "gzip")}",
                $"invalid-gzip-override compressed={Bool(GetResponseProperty<string>(invalidOverride, "ContentEncoding") != null)}",
                $"small compressed={Bool(GetResponseProperty<string>(small, "ContentEncoding") != null)} unchanged={Bool(smallWireBytes.SequenceEqual(smallBytes))}",
                $"vary={GetResponseProperty<string>(compressed, "Vary")} contentLength={Bool(GetResponseProperty<long>(compressed, "ContentLength") == compressedBytes.Length)}"
            });
            return output;
        }

        /// <summary>
        /// Tests candidate filtering and exact wake-up calculations for abandoned-iteration monitoring.
        /// </summary>
        private static string ExecuteDashboardAbandonedIterationMonitorSchedule(
            MarkdownScenarioCase testCase)
        {
            var schedule = ParseDashboardInput(testCase, "monitor schedule");
            var serverType = GetDashboardAssembly().GetType(
                "Compose.Cli.ComposeDashboardServer",
                throwOnError: true);
            var candidateMethod = serverType.GetMethod(
                "IsAbandonedIterationMonitorCandidate",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException(
                    "Dashboard abandoned-iteration candidate method was not found.");
            var delayMethod = serverType.GetMethod(
                "CalculateAbandonedIterationMonitorDelay",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException(
                    "Dashboard abandoned-iteration delay method was not found.");
            var now = schedule.GetProperty("now").GetDateTime();
            var nextDiscoveryAt = schedule.GetProperty("nextDiscoveryAt").GetDateTime();
            var nextSafetySweepAt = schedule.GetProperty("nextSafetySweepAt").GetDateTime();
            var statuses = schedule.GetProperty("statuses")
                .EnumerateArray()
                .Select(status => status.GetString())
                .ToList();
            var candidates = statuses.Where(status =>
                (bool)candidateMethod.Invoke(
                    null,
                    [new TransformCatalogSummary { CurrentStatus = status }]))
                .ToList();
            var candidateChecks = schedule.GetProperty("candidateChecks")
                .EnumerateArray()
                .Select(value => value.GetDateTime())
                .ToArray();
            var pastCheck = schedule.GetProperty("pastCheck").GetDateTime();
            var earliest = (TimeSpan)delayMethod.Invoke(
                null,
                [now, nextDiscoveryAt, nextSafetySweepAt, candidateChecks]);
            var minimum = (TimeSpan)delayMethod.Invoke(
                null,
                [now, nextDiscoveryAt, nextSafetySweepAt, new[] { pastCheck }]);
            var discovery = (TimeSpan)delayMethod.Invoke(
                null,
                [now, nextDiscoveryAt, nextSafetySweepAt, Array.Empty<DateTime>()]);
            var sourceGuards = schedule.GetProperty("sourceGuards");
            var dashboardSource = File.ReadAllText(Path.Combine(
                TestUtils.GetRepositoryRootDirPath(),
                "src",
                "Compose.Cli",
                "dashboard.cs"));
            var monitorSource = ExtractMethodSource(
                dashboardSource,
                sourceGuards.GetProperty("monitorMethod").GetString());
            var runSource = ExtractMethodSource(
                dashboardSource,
                sourceGuards.GetProperty("runMethod").GetString());
            var lightweightDiscovery =
                SourceContainsAll(monitorSource, sourceGuards.GetProperty("monitorRequired"))
                && SourceContainsNone(monitorSource, sourceGuards.GetProperty("monitorForbidden"));
            var lifecycleOwned =
                SourceContainsAll(runSource, sourceGuards.GetProperty("runRequired"));
            return string.Join(
                Environment.NewLine,
                $"Candidates={string.Join(",", candidates)}",
                $"EarliestDelayMs={earliest.TotalMilliseconds:0}",
                $"MinimumDelayMs={minimum.TotalMilliseconds:0}",
                $"DiscoveryDelayMs={discovery.TotalMilliseconds:0}",
                $"LightweightDiscovery={lightweightDiscovery}",
                $"LifecycleOwned={lifecycleOwned}");
        }

        /// <summary>
        /// Tests direct-database dashboard service reuse and cache invalidation boundaries.
        /// </summary>
        private string ExecuteDashboardTransformServiceReuse(
            MarkdownScenarioCase testCase)
        {
            var authored = ParseDashboardInput(testCase, "service catalog");
            var root = CreateTempDirectory();
            var paths = authored.GetProperty("paths");
            var transformIds = authored.GetProperty("transformIds");
            var primaryTransformId = RequireSafeLeafId(
                transformIds.GetProperty("primary").GetString(), "primary transform");
            var secondaryTransformId = RequireSafeLeafId(
                transformIds.GetProperty("secondary").GetString(), "secondary transform");
            var betaTransformId = RequireSafeLeafId(
                transformIds.GetProperty("beta").GetString(), "beta transform");
            var retryTransformId = RequireSafeLeafId(
                transformIds.GetProperty("retry").GetString(), "retry transform");
            var firstDataRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("firstDataRoot").GetString());
            var secondDataRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("secondDataRoot").GetString());
            var alphaRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("alphaWorkspace").GetString());
            var betaRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("betaWorkspace").GetString());
            var movedAlphaRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("movedAlphaWorkspace").GetString());
            var retryRoot = ResolveAuthoredRelativePath(
                root, paths.GetProperty("retryWorkspace").GetString());
            Directory.CreateDirectory(alphaRoot);
            Directory.CreateDirectory(betaRoot);
            Directory.CreateDirectory(movedAlphaRoot);
            Directory.CreateDirectory(retryRoot);
            var observedAt = DateTime.Parse(
                authored.GetProperty("observedAt").GetString(),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind);
            var alphaId = TransformDataPaths.CreateWorkspaceKey(alphaRoot);
            var betaId = TransformDataPaths.CreateWorkspaceKey(betaRoot);
            var retryId = TransformDataPaths.CreateWorkspaceKey(retryRoot);
            var alphaState = Path.Combine(firstDataRoot, "transforms", alphaId);
            var betaState = Path.Combine(firstDataRoot, "transforms", betaId);
            var retryState = Path.Combine(firstDataRoot, "transforms", retryId);
            var alphaOnePath = ResolveTransformDatabasePath(alphaState, primaryTransformId);
            var alphaTwoPath = ResolveTransformDatabasePath(alphaState, secondaryTransformId);
            var betaOnePath = ResolveTransformDatabasePath(betaState, betaTransformId);
            var retryPath = ResolveTransformDatabasePath(retryState, retryTransformId);
            var firstRootDatabase = RootDatabase.OpenForDataRoot(firstDataRoot);
            var workspaceValues = new Dictionary<string, (string Id, string Root, string State, string DatabasePath)>(
                StringComparer.Ordinal) {
                ["alpha"] = (alphaId, alphaRoot, alphaState, alphaOnePath),
                ["beta"] = (betaId, betaRoot, betaState, betaOnePath),
                ["retry"] = (retryId, retryRoot, retryState, retryPath)
            };
            foreach (var workspace in authored.GetProperty("workspaces").EnumerateArray()) {
                var key = workspace.GetProperty("key").GetString();
                var (Id, Root, State, DatabasePath) = workspaceValues[key];
                firstRootDatabase.UpsertWorkspace(CreateCatalogWorkspace(
                    Id,
                    Root,
                    workspace.GetProperty("displayName").GetString(),
                    observedAt));
            }
            foreach (var transform in authored.GetProperty("transforms").EnumerateArray()) {
                var (Id, Root, State, DatabasePath) = workspaceValues[transform.GetProperty("workspace").GetString()];
                var id = RequireSafeLeafId(
                    transform.GetProperty("id").GetString(), "transform catalog");
                var databasePath = ResolveTransformDatabasePath(State, id);
                firstRootDatabase.UpsertTransform(CreateCatalogTransform(
                    transform, Id, State, databasePath,
                    observedAt, observedAt, observedAt));
            }
            var alphaOneAuthored = authored.GetProperty("transforms")
                .EnumerateArray()
                .Single(item => item.GetProperty("id").GetString() == primaryTransformId);
            var alphaDisplayName = authored.GetProperty("workspaces")
                .EnumerateArray()
                .Single(item => item.GetProperty("key").GetString() == "alpha")
                .GetProperty("displayName")
                .GetString();
            ResetDashboardServiceCache();
            try {
                ConfigureDashboardDataRoot(firstDataRoot, alphaRoot);
                var alpha = GetDashboardWorkspace(alphaId);
                var alphaOne = GetCatalogTransform(firstDataRoot, alphaId, primaryTransformId);
                var alphaTwo = GetCatalogTransform(firstDataRoot, alphaId, secondaryTransformId);
                var concurrent = Enumerable.Range(
                        0,
                        authored.GetProperty("concurrentRequests").GetInt32())
                    .Select(_ => Task.Run(() => CreateDashboardService(alpha, alphaOne)))
                    .ToArray();
                var concurrentServices = Task.WhenAll(concurrent).GetAwaiter().GetResult();
                var firstAlphaService = concurrentServices[0];
                var sameAlphaService = CreateDashboardService(alpha, alphaOne);
                var secondAlphaService = CreateDashboardService(alpha, alphaTwo);
                var betaService = CreateDashboardService(
                    GetDashboardWorkspace(betaId),
                    GetCatalogTransform(firstDataRoot, betaId, betaTransformId));
                var retryFactoryCalls = 0;
                SetDashboardServiceFactory(() => {
                    retryFactoryCalls++;
                    if (retryFactoryCalls == 1) {
                        throw new InvalidOperationException(
                            authored.GetProperty("firstFactoryFailure").GetString());
                    }
                    return new TransformService(
                        new Settings { DataRoot = firstDataRoot, WorkspaceDirectory = retryRoot },
                        databasePath: retryPath);
                });
                var firstFactoryFailed = false;
                try {
                    _ = CreateDashboardService(
                        GetDashboardWorkspace(retryId),
                        GetCatalogTransform(firstDataRoot, retryId, retryTransformId));
                }
                catch {
                    firstFactoryFailed = true;
                }
                var retriedService = CreateDashboardService(
                    GetDashboardWorkspace(retryId),
                    GetCatalogTransform(firstDataRoot, retryId, retryTransformId));
                ResetDashboardServiceCache();
                var movedAlphaOnePath = ResolveAuthoredRelativePath(
                    alphaState,
                    authored.GetProperty("movedDatabaseFile").GetString());
                firstRootDatabase.UpsertTransform(CreateCatalogTransform(
                    alphaOneAuthored, alphaId, alphaState, movedAlphaOnePath,
                    observedAt, observedAt.AddMinutes(1), observedAt.AddMinutes(1)));
                var movedPathService = CreateDashboardService(
                    alpha,
                    GetCatalogTransform(firstDataRoot, alphaId, primaryTransformId));
                var secondRootDatabase = RootDatabase.OpenForDataRoot(secondDataRoot);
                secondRootDatabase.UpsertWorkspace(CreateCatalogWorkspace(
                    alphaId, alphaRoot, alphaDisplayName, observedAt));
                var secondRootState = Path.Combine(secondDataRoot, "transforms", alphaId);
                var secondRootPath = ResolveTransformDatabasePath(
                    secondRootState, primaryTransformId);
                secondRootDatabase.UpsertTransform(CreateCatalogTransform(
                    alphaOneAuthored, alphaId, Path.GetDirectoryName(secondRootPath), secondRootPath,
                    observedAt, observedAt, observedAt));
                ConfigureDashboardDataRoot(secondDataRoot, alphaRoot);
                var secondRootTransform = GetCatalogTransform(
                    secondDataRoot, alphaId, primaryTransformId);
                var secondRootService = CreateDashboardService(GetDashboardWorkspace(alphaId), secondRootTransform);
                var movedWorkspaceService = CreateDashboardService(
                    CreateDashboardWorkspace(alphaId, movedAlphaRoot),
                    secondRootTransform);
                ResetDashboardServiceCache();
                ConfigureDashboardDataRoot(firstDataRoot, alphaRoot);
                alpha = GetDashboardWorkspace(alphaId);
                alphaOne = GetCatalogTransform(firstDataRoot, alphaId, primaryTransformId);
                _ = CreateDashboardService(alpha, alphaOne);
                var cachedBeforeDelete = GetDashboardServiceCacheCount();
                DeleteDashboardTransform(alpha, alphaOne, primaryTransformId);
                var cachedAfterDelete = GetDashboardServiceCacheCount();
                var deletedFromCatalog = !TransformCatalogService.OpenForDataRoot(firstDataRoot)
                    .GetWorkspace(alphaId)
                    .Transforms
                    .Any(transform => transform.Id == primaryTransformId);
                var dashboardSource = FileUtils.ReadFile(Path.Combine(
                    TestUtils.GetRepositoryRootDirPath(),
                    "src",
                    "Compose.Cli",
                    "dashboard.cs"));
                var sourceGuards = authored.GetProperty("sourceGuards");
                var routeSource = ExtractMethodSource(
                    dashboardSource,
                    sourceGuards.GetProperty("routeMethod").GetString());
                var serviceSource = ExtractMethodSource(
                    dashboardSource,
                    sourceGuards.GetProperty("serviceMethod").GetString());
                var serviceFactorySource = ExtractMethodSource(
                    dashboardSource,
                    sourceGuards.GetProperty("serviceFactoryMethod").GetString());
                var output = string.Join("\n", new[] {
                    $"sameTransform={Bool(ReferenceEquals(firstAlphaService, sameAlphaService))}",
                    $"concurrentSingleLazy={Bool(concurrentServices.All(service => ReferenceEquals(firstAlphaService, service)))}",
                    $"directDatabasePath={Bool(GetTransformServiceDatabasePath(firstAlphaService) == PathUtils.Normalize(alphaOnePath) && SourceContainsAll(serviceFactorySource, sourceGuards.GetProperty("directDatabasePath")))}",
                    $"differentTransforms={Bool(!ReferenceEquals(firstAlphaService, secondAlphaService) && !ReferenceEquals(firstAlphaService, betaService))}",
                    $"factoryFailureRetry={Bool(firstFactoryFailed && retriedService is not null)}",
                    $"databasePathChange={Bool(!ReferenceEquals(firstAlphaService, movedPathService) && GetTransformServiceDatabasePath(movedPathService) == PathUtils.Normalize(movedAlphaOnePath))}",
                    $"dataRootChange={Bool(!ReferenceEquals(firstAlphaService, secondRootService))}",
                    $"workspaceIdentityChange={Bool(!ReferenceEquals(secondRootService, movedWorkspaceService))}",
                    $"deletionPrunes={Bool(cachedBeforeDelete == 1 && cachedAfterDelete == 0 && deletedFromCatalog && !File.Exists(movedAlphaOnePath))}",
                    $"resourceRouteDirect={Bool(SourceContainsAll(routeSource, sourceGuards.GetProperty("resourceRouteRequired")) && SourceContainsNone(routeSource, sourceGuards.GetProperty("resourceRouteForbidden")))}",
                    $"catalogListNoServices={Bool(SourceContainsAll(routeSource, sourceGuards.GetProperty("catalogListRequired")))}",
                    $"threadSafeLazy={Bool(SourceContainsAll(serviceSource, sourceGuards.GetProperty("threadSafeServiceRequired")) && SourceContainsAll(serviceFactorySource, sourceGuards.GetProperty("threadSafeFactoryRequired")))}"
                });
                return output;
            }
            finally {
                ResetDashboardServiceCache();
            }
        }

        /// <summary>
        /// Tests the workspace route projects ordered cached catalog rows without opening workspace settings or transform databases.
        /// </summary>
        private string ExecuteDashboardWorkspaceCatalogProjection(
            MarkdownScenarioCase testCase)
        {
            var authored = ParseDashboardInput(testCase, "workspace catalog");
            var root = CreateTempDirectory();
            var dataRoot = ResolveAuthoredRelativePath(
                root, authored.GetProperty("dataRoot").GetString());
            var alphaRoot = ResolveAuthoredRelativePath(
                root, authored.GetProperty("alphaWorkspace").GetString());
            var zuluRoot = ResolveAuthoredRelativePath(
                root, authored.GetProperty("zuluWorkspace").GetString());
            Directory.CreateDirectory(alphaRoot);
            Directory.CreateDirectory(zuluRoot);
            FileUtils.WriteFile(
                Path.Combine(alphaRoot, Settings.DefaultFileName),
                testCase.RequireInput("malformed workspace settings").Text);
            var alphaState = Path.Combine(dataRoot, "transforms", "alpha");
            var zuluState = Path.Combine(dataRoot, "transforms", "zulu");
            Directory.CreateDirectory(alphaState);
            Directory.CreateDirectory(zuluState);
            var invalidDatabase = Path.Combine(alphaState, "invalid-transform.db");
            FileUtils.WriteFile(
                invalidDatabase,
                testCase.RequireInput("malformed transform database").Text);
            var rootDatabase = RootDatabase.OpenForDataRoot(dataRoot);
            var workspaceCreated = DateTime.Parse(
                authored.GetProperty("createdAt").GetString(),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind);
            var workspaceRows = authored.GetProperty("workspaces").EnumerateArray().ToArray();
            var alphaWorkspaceId = workspaceRows
                .Single(item => item.GetProperty("role").GetString() == "alpha")
                .GetProperty("id")
                .GetString();
            var zuluWorkspaceId = workspaceRows
                .Single(item => item.GetProperty("role").GetString() == "zulu")
                .GetProperty("id")
                .GetString();
            var workspacePaths = new Dictionary<string, (string Root, string State)>(
                StringComparer.Ordinal) {
                [alphaWorkspaceId] = (alphaRoot, alphaState),
                [zuluWorkspaceId] = (zuluRoot, zuluState)
            };
            foreach (var workspace in workspaceRows) {
                var id = workspace.GetProperty("id").GetString();
                rootDatabase.UpsertWorkspace(CreateCatalogWorkspace(
                    id,
                    workspacePaths[id].Root,
                    workspace.GetProperty("displayName").GetString(),
                    workspaceCreated.AddHours(workspace.GetProperty("lastSeenHourOffset").GetInt32())));
            }
            foreach (var transform in authored.GetProperty("transforms").EnumerateArray()) {
                var workspaceId = transform.GetProperty("workspaceId").GetString();
                var stateDirectory = workspacePaths[workspaceId].State;
                var databasePath = transform.GetProperty("database").GetString() switch {
                    "invalid" => invalidDatabase,
                    var fileName => ResolveAuthoredRelativePath(stateDirectory, fileName)
                };
                rootDatabase.UpsertTransform(CreateCatalogTransform(
                    transform.GetProperty("id").GetString(),
                    workspaceId,
                    transform.GetProperty("name").GetString(),
                    stateDirectory,
                    databasePath,
                    transform.GetProperty("currentStatus").GetString(),
                    transform.GetProperty("statusLabel").GetString(),
                    transform.GetProperty("statusTone").GetString(),
                    transform.GetProperty("targetCount").GetInt32(),
                    transform.GetProperty("completedTargetCount").GetInt32(),
                    transform.GetProperty("changedFileCount").GetInt32(),
                    workspaceCreated.AddHours(transform.GetProperty("createdHourOffset").GetInt32()),
                    workspaceCreated.AddHours(transform.GetProperty("updatedHourOffset").GetInt32()),
                    workspaceCreated.AddMinutes(transform.GetProperty("lastOpenedMinuteOffset").GetInt32())));
            }
            ConfigureDashboardDataRoot(dataRoot, alphaRoot);
            using var document = JsonDocument.Parse(SerializeWorkspaceRouteResult());
            var activeRecoveryIds = ListDashboardRecoveryTransformIds(
                includeAllTransforms: false);
            var safetyRecoveryIds = ListDashboardRecoveryTransformIds(
                includeAllTransforms: true);
            var workspaces = document.RootElement.GetProperty("workspaces").EnumerateArray().ToArray();
            var transforms = workspaces
                .SelectMany(item => item.GetProperty("transforms").EnumerateArray().ToArray())
                .ToArray();
            var dashboardSource = FileUtils.ReadFile(Path.Combine(
                TestUtils.GetRepositoryRootDirPath(),
                "src",
                "Compose.Cli",
                "dashboard.cs"));
            var sourceGuards = authored.GetProperty("sourceGuards");
            var routeSource = ExtractMethodSource(
                dashboardSource,
                sourceGuards.GetProperty("routeMethod").GetString());
            var catalogSource = ExtractMethodSource(
                dashboardSource,
                sourceGuards.GetProperty("catalogMethod").GetString());
            var results = new StringBuilder();
            results.AppendLine("# Route projection");
            results.AppendLine($"WorkspaceOrder={string.Join(",", workspaces.Select(item => item.GetProperty("workspace").GetProperty("displayName").GetString()))}");
            results.AppendLine($"PoisonedWorkspaceSettingsIgnored={Bool(File.Exists(Path.Combine(alphaRoot, Settings.DefaultFileName)))}");
            results.AppendLine($"InvalidDatabaseVisible={Bool(transforms.Any(item => item.GetProperty("databaseFilePath").GetString() == invalidDatabase) && File.Exists(invalidDatabase))}");
            results.AppendLine($"MissingDatabaseVisible={Bool(transforms.Any(item => !File.Exists(item.GetProperty("databaseFilePath").GetString())))}");
            results.AppendLine($"TransformCount={transforms.Length}");
            results.AppendLine(
                $"RecoveryCatalog=active:{string.Join(",", activeRecoveryIds)}"
                + $" safety:{string.Join(",", safetyRecoveryIds)}");
            foreach (var item in workspaces) {
                var workspace = item.GetProperty("workspace");
                results.AppendLine($"# {workspace.GetProperty("workspaceId").GetString()}");
                results.AppendLine($"Workspace={workspace.GetProperty("displayName").GetString()}|{NormalizeCatalogPath(root, workspace.GetProperty("workspaceDirectory").GetString())}|{workspace.GetProperty("lastOpenedAt").GetString()}");
                foreach (var transform in item.GetProperty("transforms").EnumerateArray()) {
                    var status = transform.GetProperty("statusPresentation");
                    results.AppendLine(
                        $"Transform={transform.GetProperty("id").GetString()}|workspace={transform.GetProperty("workspaceId").GetString()}|name={transform.GetProperty("name").GetString()}"
                        + $"|status={transform.GetProperty("currentStatus").GetString()}"
                        + $"|presentation={status.GetProperty("state").GetString()}/{status.GetProperty("label").GetString()}/{status.GetProperty("tone").GetString()}/{status.GetProperty("rawStatus").GetString()}"
                        + $"|compatibility={transform.GetProperty("isIncompatible").GetBoolean()}/{transform.TryGetProperty("incompatibilityReason", out var reason) && !string.IsNullOrWhiteSpace(reason.GetString())}"
                        + $"|availability={transform.GetProperty("isUnavailable").GetBoolean()}/{transform.TryGetProperty("unavailabilityReason", out var unavailableReason) && !string.IsNullOrWhiteSpace(unavailableReason.GetString())}"
                        + $"|counts={transform.GetProperty("completedTargetCount").GetInt32()}/{transform.GetProperty("targetCount").GetInt32()}/{transform.GetProperty("changedFileCount").GetInt32()}"
                        + $"|state={NormalizeCatalogPath(root, transform.GetProperty("stateDirectory").GetString())}"
                        + $"|db={NormalizeCatalogPath(root, transform.GetProperty("databaseFilePath").GetString())}"
                        + $"|times={transform.GetProperty("createdAt").GetString()}/{transform.GetProperty("updatedAt").GetString()}/{transform.GetProperty("lastOpenedAt").GetString()}");
                }
            }
            results.AppendLine("# Source guard");
            results.AppendLine(
                $"CatalogOnly={SourceContainsAll(routeSource, sourceGuards.GetProperty("catalogOnlyRouteRequired")) && SourceContainsAll(catalogSource, sourceGuards.GetProperty("catalogOnlyCatalogRequired"))}");
            results.AppendLine(
                $"NoTransformServices={SourceContainsNone(routeSource, sourceGuards.GetProperty("noTransformServicesRouteForbidden")) && SourceContainsNone(catalogSource, sourceGuards.GetProperty("noTransformServicesCatalogForbidden"))}");
            results.AppendLine(
                $"NoFullReadModels={SourceContainsNone(routeSource, sourceGuards.GetProperty("noFullReadModelsRouteForbidden")) && SourceContainsNone(catalogSource, sourceGuards.GetProperty("noFullReadModelsCatalogForbidden"))}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Builds and executes the dashboard TypeScript test batch once for native test expansion.
        /// </summary>
        private static async Task<IReadOnlyDictionary<string, DashboardTypeScriptCase>>
            LoadDashboardTypeScriptCasesAsync()
        {
            var cancellationToken = CancellationToken.None;
            var root = TestUtils.GetRepositoryRootDirPath();
            var dashboardDirectory = Path.Combine(root, "src", "Compose.Cli", "dashboard");
            var npmCommand = OperatingSystem.IsWindows() ? "npm.cmd" : "npm";
            using var npmMeasurement = TestRunDiagnostics.MeasureProcess("npm");
            var build = await ProcessUtils.RunAsync(
                new ProcessUtils.ProcessOptions {
                    CommandName = ProcessUtils.FindExecutable(npmCommand) ?? npmCommand,
                    Arguments = ["run", "test:build", "--silent"],
                    WorkingDirectory = dashboardDirectory,
                    CancellationToken = cancellationToken,
                    Timeout = TimeSpan.FromMinutes(2)
                },
                logger: null);
            if (build.ExitCode != 0) {
                throw new InvalidOperationException($"""
                    Dashboard TypeScript test build failed with exit code {build.ExitCode}.
                    stdout:
                    {build.Output.TrimEnd()}
                    stderr:
                    {build.ErrorOutput.TrimEnd()}
                    """);
            }
            var runnerPath = Path.Combine(
                dashboardDirectory,
                "node_modules",
                ".cache",
                "compose-dashboard-tests.mjs");
            var requestPath = Path.Combine(
                dashboardDirectory,
                "node_modules",
                ".cache",
                $"compose-dashboard-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.json");
            var requestCases = new List<object>();
            foreach (var testCase in ScenarioDocument.Load(
                "tests/compose/dashboard.md")) {
                if (IsDashboardBackendOperation(testCase.RequireString("operation"))) continue;
                requestCases.Add(new {
                    testName = testCase.TestName,
                    input = testCase.Scenario,
                    inputs = testCase.Inputs.Select(input => new {
                        name = input.Name,
                        language = input.Language,
                        text = input.Text
                    })
                });
            }
            FileUtils.WriteFile(
                requestPath,
                JsonSerializer.Serialize(
                    new { cases = requestCases },
                    ScenarioDocument.JsonOptions));
            try {
                using var nodeMeasurement =
                    TestRunDiagnostics.MeasureProcess("node");
                var run = await ProcessUtils.RunAsync(
                    new ProcessUtils.ProcessOptions {
                        CommandName = "node",
                        Arguments = [
                            runnerPath,
                            $"--request={requestPath}",
                            $"--parent-pid={Environment.ProcessId}"
                        ],
                        WorkingDirectory = dashboardDirectory,
                        CancellationToken = cancellationToken,
                        Timeout = TimeSpan.FromMinutes(2)
                    },
                    logger: null);
                if (run.ExitCode != 0) {
                    throw new InvalidOperationException($"""
                        Dashboard TypeScript test runner failed with exit code {run.ExitCode}.
                        stdout:
                        {run.Output.TrimEnd()}
                        stderr:
                        {run.ErrorOutput.TrimEnd()}
                        """);
                }
                var cases = JsonSerializer.Deserialize<List<DashboardTypeScriptCase>>(
                    run.Output,
                    dashboardResultJsonOptions)
                    ?? throw new InvalidDataException(
                        "Dashboard TypeScript test runner returned no result array.");
                return cases.ToDictionary(
                    testCase => testCase.TestName,
                    StringComparer.Ordinal);
            }
            finally {
                File.Delete(requestPath);
            }
        }

        /// <summary>
        /// One structured TypeScript dashboard test result.
        /// </summary>
        public sealed record DashboardTypeScriptCase
        {
            /// <summary>
            /// Stable native test and digest name.
            /// </summary>
            public string TestName { get; init; }
            /// <summary>
            /// Whether the TypeScript case completed successfully.
            /// </summary>
            public bool Ok { get; init; }
            /// <summary>
            /// Exact authored top-level scenario properties consumed by the TypeScript case.
            /// </summary>
            public IReadOnlyList<string> ConsumedPropertyNames { get; init; } = [];
            /// <summary>
            /// Exact authored named inputs consumed by the TypeScript case.
            /// </summary>
            public IReadOnlyList<string> ConsumedInputNames { get; init; } = [];
            /// <summary>
            /// Digest payload produced by the case.
            /// </summary>
            public string Output { get; init; }
            /// <summary>
            /// Console output captured while running the case.
            /// </summary>
            public string Stdout { get; init; }
            /// <summary>
            /// Structured exception details when the case fails.
            /// </summary>
            public DashboardTypeScriptError Error { get; init; }
        }

        /// <summary>
        /// Structured remote TypeScript exception details.
        /// </summary>
        public sealed record DashboardTypeScriptError
        {
            /// <summary>
            /// Remote exception type name.
            /// </summary>
            public string Name { get; init; }
            /// <summary>
            /// Remote exception message.
            /// </summary>
            public string Message { get; init; }
            /// <summary>
            /// Remote exception stack trace.
            /// </summary>
            public string Stack { get; init; }
        }

        /// <summary>
        /// Preserves a TypeScript stack in the native test failure section.
        /// </summary>
        private sealed class DashboardTypeScriptException : Exception
        {
            /// <summary>
            /// TypeScript stack trace preserved for native failure output.
            /// </summary>
            private readonly string remoteStack;

            /// <summary>
            /// Initializes an exception from structured TypeScript failure details.
            /// </summary>
            /// <param name="name">Remote exception type name.</param>
            /// <param name="message">Remote exception message.</param>
            /// <param name="remoteStack">Remote exception stack trace.</param>
            internal DashboardTypeScriptException(
                string name,
                string message,
                string remoteStack)
                : base($"{name?.Trim() ?? "Error"}: {message?.Trim() ?? "Dashboard TypeScript case failed."}")
            {
                this.remoteStack = remoteStack?.Trim();
            }

            /// <inheritdoc />
            public override string StackTrace => remoteStack ?? base.StackTrace;
        }

        /// <summary>
        /// Invokes the executable's focused response compression helper.
        /// </summary>
        private static object PrepareResponseBody(byte[] bytes, string acceptEncoding)
        {
            var assembly = GetDashboardAssembly();
            var type = assembly.GetType("Compose.Cli.DashboardResponseCompression", throwOnError: true);
            var method = type.GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard response compression helper was not found.");
            return method.Invoke(null, new object[] { bytes, acceptEncoding })
                ?? throw new InvalidOperationException("Dashboard response compression helper returned no result.");
        }

        /// <summary>
        /// Reads prepared response bytes without exposing the cached backing array.
        /// </summary>
        private static byte[] GetResponseBytes(object response) =>
            GetResponseProperty<ReadOnlyMemory<byte>>(response, "Bytes").ToArray();

        /// <summary>
        /// Reads one prepared response property.
        /// </summary>
        private static T GetResponseProperty<T>(object response, string name)
        {
            var property = response.GetType().GetProperty(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"Dashboard response property `{name}` was not found.");
            return (T)property.GetValue(response);
        }

        /// <summary>
        /// Decompresses a gzip response body.
        /// </summary>
        private static byte[] Decompress(byte[] bytes)
        {
            using var input = new MemoryStream(bytes);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }

        /// <summary>
        /// Formats a Boolean for stable digest output.
        /// </summary>
        private static string Bool(bool value) => value ? "true" : "false";

        /// <summary>
        /// Parses one authored dashboard JSON input without introducing a mirrored test DTO.
        /// </summary>
        private static JsonElement ParseDashboardInput(
            MarkdownScenarioCase testCase,
            string name) =>
            JsonDocument.Parse(testCase.RequireInput(name).Text).RootElement.Clone();

        /// <summary>
        /// Resolves one authored relative path while containing it beneath its temporary root.
        /// </summary>
        private static string ResolveAuthoredRelativePath(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)) {
                throw new InvalidDataException("Dashboard scenario paths must be nonempty and relative.");
            }
            var normalizedRoot = Path.GetFullPath(root);
            var normalizedPath = Path.GetFullPath(relativePath, normalizedRoot);
            if (!TransformDataPaths.IsPathUnderDirectory(normalizedPath, normalizedRoot)) {
                throw new InvalidDataException("Dashboard scenario path escapes its temporary root.");
            }
            return normalizedPath;
        }

        /// <summary>
        /// Requires an authored transform identifier to be a safe filesystem leaf.
        /// </summary>
        private static string RequireSafeLeafId(string id, string label)
        {
            if (string.IsNullOrWhiteSpace(id)
                || id is "." or ".."
                || Path.IsPathRooted(id)
                || id.Contains('/')
                || id.Contains('\\')
                || id.Any(character =>
                    !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_')) {
                throw new InvalidDataException(
                    $"Dashboard scenario {label} id must be a safe filesystem leaf.");
            }
            return id;
        }

        /// <summary>
        /// Resolves a validated transform database filename beneath its workspace state directory.
        /// </summary>
        private static string ResolveTransformDatabasePath(string workspaceState, string transformId)
        {
            var safeTransformId = RequireSafeLeafId(transformId, "transform");
            return ResolveAuthoredRelativePath(workspaceState, $"{safeTransformId}.db");
        }

        /// <summary>
        /// Creates one deterministic workspace catalog row.
        /// </summary>
        private static WorkspaceRecord CreateCatalogWorkspace(
            string id,
            string workspaceRoot,
            string displayName,
            DateTime lastSeenAt) =>
            new() {
                Id = id,
                WorkspaceRoot = workspaceRoot,
                DisplayName = displayName,
                PrimaryRemoteName = "origin",
                PrimaryRemoteUrl = $"https://example.test/{id}.git",
                CreatedAt = lastSeenAt.AddDays(-1),
                UpdatedAt = lastSeenAt,
                LastSeenAt = lastSeenAt
            };

        /// <summary>
        /// Creates one deterministic transform catalog row.
        /// </summary>
        private static TransformRecord CreateCatalogTransform(
            string id,
            string workspaceId,
            string name,
            string stateDirectory,
            string databasePath,
            string currentStatus,
            string statusLabel,
            string statusTone,
            int targetCount,
            int completedTargetCount,
            int changedFileCount,
            DateTime createdAt,
            DateTime updatedAt,
            DateTime lastOpenedAt) =>
            new() {
                Id = id,
                WorkspaceId = workspaceId,
                Name = name,
                StateDirectory = stateDirectory,
                DatabasePath = databasePath,
                CurrentStatus = currentStatus,
                StatusLabel = statusLabel,
                StatusTone = statusTone,
                TargetCount = targetCount,
                CompletedTargetCount = completedTargetCount,
                ChangedFileCount = changedFileCount,
                CreatedAt = createdAt,
                UpdatedAt = updatedAt,
                LastOpenedAt = lastOpenedAt
            };

        /// <summary>
        /// Creates one catalog transform from authored row values and test-owned paths.
        /// </summary>
        private static TransformRecord CreateCatalogTransform(
            JsonElement transform,
            string workspaceId,
            string stateDirectory,
            string databasePath,
            DateTime createdAt,
            DateTime updatedAt,
            DateTime lastOpenedAt) =>
            CreateCatalogTransform(
                transform.GetProperty("id").GetString(),
                workspaceId,
                transform.GetProperty("name").GetString(),
                stateDirectory,
                databasePath,
                transform.GetProperty("currentStatus").GetString(),
                transform.GetProperty("statusLabel").GetString(),
                transform.GetProperty("statusTone").GetString(),
                transform.GetProperty("targetCount").GetInt32(),
                0,
                0,
                createdAt,
                updatedAt,
                lastOpenedAt);

        /// <summary>
        /// Configures the executable dashboard manager for an isolated catalog.
        /// </summary>
        private static void ConfigureDashboardDataRoot(string dataRoot, string workspaceRoot)
        {
            var managerType = GetDashboardManagerType();
            var method = managerType.GetMethod("UseSettings", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard settings method was not found.");
            method.Invoke(null, new object[] { new Settings { DataRoot = dataRoot, WorkspaceDirectory = workspaceRoot } });
        }

        /// <summary>
        /// Gets one workspace through the executable dashboard manager.
        /// </summary>
        private static object GetDashboardWorkspace(string workspaceId)
        {
            var method = GetDashboardManagerType().GetMethod("GetWorkspace", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard workspace method was not found.");
            return method.Invoke(null, new object[] { workspaceId })
                ?? throw new InvalidOperationException("Dashboard workspace method returned no result.");
        }

        /// <summary>
        /// Creates one dashboard workspace value for identity-change coverage.
        /// </summary>
        private static object CreateDashboardWorkspace(string workspaceId, string workspaceDirectory)
        {
            var type = GetDashboardManagerType().Assembly.GetType("Compose.Cli.DashboardWorkspaceEntry", throwOnError: true);
            var workspace = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("Dashboard workspace value could not be created.");
            type.GetProperty("WorkspaceId")?.SetValue(workspace, workspaceId);
            type.GetProperty("WorkspaceDirectory")?.SetValue(workspace, workspaceDirectory);
            return workspace;
        }

        /// <summary>
        /// Gets one transform-specific service through the executable dashboard manager.
        /// </summary>
        private static object CreateDashboardService(object workspace, TransformCatalogSummary transform)
        {
            var method = GetDashboardManagerType().GetMethod("CreateService", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard service method was not found.");
            try {
                return method.Invoke(null, new object[] { workspace, transform })
                    ?? throw new InvalidOperationException("Dashboard service method returned no result.");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Deletes one transform through the executable dashboard manager.
        /// </summary>
        private static void DeleteDashboardTransform(
            object workspace,
            TransformCatalogSummary transform,
            string transformId)
        {
            var method = GetDashboardManagerType().GetMethod("DeleteTransform", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard delete method was not found.");
            try {
                _ = method.Invoke(null, new object[] { workspace, transform, transformId })
                    ?? throw new InvalidOperationException("Dashboard delete method returned no result.");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }
        }

        /// <summary>
        /// Reads one direct service's normalized database path.
        /// </summary>
        private static string GetTransformServiceDatabasePath(object service)
        {
            var field = service.GetType().GetField("databasePath", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Transform service database path was not found.");
            return (string)field.GetValue(service);
        }

        /// <summary>
        /// Gets one transform summary from the root catalog.
        /// </summary>
        private static TransformCatalogSummary GetCatalogTransform(
            string dataRoot,
            string workspaceId,
            string transformId) =>
            TransformCatalogService.OpenForDataRoot(dataRoot)
                .GetWorkspace(workspaceId)
                .Transforms
                .Single(transform => string.Equals(transform.Id, transformId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Gets the number of retained executable dashboard services.
        /// </summary>
        private static int GetDashboardServiceCacheCount()
        {
            var method = GetDashboardManagerType().GetMethod(
                "GetServiceCacheCount",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard service cache count method was not found.");
            return (int)method.Invoke(null, null);
        }

        /// <summary>
        /// Clears executable dashboard services between isolated tests.
        /// </summary>
        private static void ResetDashboardServiceCache()
        {
            var method = GetDashboardManagerType().GetMethod("ResetServiceCache", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard service reset method was not found.");
            method.Invoke(null, null);
        }

        /// <summary>
        /// Replaces executable dashboard service creation for an isolated test.
        /// </summary>
        private static void SetDashboardServiceFactory(Func<TransformService> factory)
        {
            var method = GetDashboardManagerType().GetMethod("SetServiceFactory", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard service factory method was not found.");
            method.Invoke(null, new object[] { factory });
        }

        /// <summary>
        /// Gets the executable dashboard manager type.
        /// </summary>
        private static Type GetDashboardManagerType()
        {
            return GetDashboardAssembly().GetType("Compose.Cli.DashboardManager", throwOnError: true);
        }

        /// <summary>
        /// Loads the raw dashboard recovery catalog through the executable assembly.
        /// </summary>
        private static IReadOnlyList<string> ListDashboardRecoveryTransformIds(
            bool includeAllTransforms)
        {
            var method = GetDashboardManagerType().GetMethod(
                "ListRecoveryCatalog",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException(
                    "Dashboard recovery catalog method was not found.");
            var value = method.Invoke(null, [includeAllTransforms])
                ?? throw new InvalidOperationException(
                    "Dashboard recovery catalog method returned no result.");
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(
                value,
                value.GetType(),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return [.. document.RootElement
                .GetProperty("workspaces")
                .EnumerateArray()
                .SelectMany(workspace => workspace
                    .GetProperty("transforms")
                    .EnumerateArray()
                    .Select(transform => transform.GetProperty("id").GetString()))
                .OrderBy(id => id, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Gets the loaded Compose executable assembly.
        /// </summary>
        private static Assembly GetDashboardAssembly() =>
            AppDomain.CurrentDomain.GetAssemblies()
                .Single(candidate => candidate.GetName().Name == "Compose.Cli");

        /// <summary>
        /// Serializes the exact DTO used by the workspace route.
        /// </summary>
        private static string SerializeWorkspaceRouteResult()
        {
            var assembly = GetDashboardAssembly();
            var serverType = assembly.GetType("Compose.Cli.ComposeDashboardServer", throwOnError: true);
            var method = serverType.GetMethod("BuildWorkspaceList", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Dashboard workspace route builder was not found.");
            var value = method.Invoke(null, null)
                ?? throw new InvalidOperationException("Dashboard workspace route builder returned no result.");
            return JsonSerializer.Serialize(value, value.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        /// <summary>
        /// Extracts one method body for a cheap dashboard fast-path source guard.
        /// </summary>
        private static string ExtractMethodSource(string source, string signature)
        {
            var start = source.IndexOf(signature, StringComparison.Ordinal);
            var openBrace = start < 0 ? -1 : source.IndexOf('{', start);
            if (openBrace < 0) return string.Empty;
            var depth = 0;
            for (var index = openBrace; index < source.Length; index++) {
                if (source[index] == '{') depth++;
                else if (source[index] == '}' && --depth == 0) return source[start..(index + 1)];
            }
            return string.Empty;
        }

        /// <summary>
        /// Tests whether source contains every authored selector.
        /// </summary>
        private static bool SourceContainsAll(string source, JsonElement selectors) =>
            selectors.EnumerateArray().All(selector =>
                source.Contains(selector.GetString(), StringComparison.Ordinal));

        /// <summary>
        /// Tests whether source excludes every authored selector.
        /// </summary>
        private static bool SourceContainsNone(string source, JsonElement selectors) =>
            selectors.EnumerateArray().All(selector =>
                !source.Contains(selector.GetString(), StringComparison.Ordinal));

        /// <summary>
        /// Normalizes one catalog path for stable digest output.
        /// </summary>
        private static string NormalizeCatalogPath(string root, string path) =>
            "<root>/" + PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(root, path));
    }
}
