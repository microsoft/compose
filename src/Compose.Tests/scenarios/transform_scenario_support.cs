////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_scenario_support.cs
//
//  Abstract:
//      Shared fixtures and helpers for authored transform scenarios.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Transforms;
using Compose.Utils;
using GitHub.Copilot;
using Microsoft.Data.Sqlite;

namespace Compose.Tests
{
    /// <summary>
    /// Provides shared fixtures and helpers for authored transform scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Fixture definition prepared by the runner for the current scenario.
        /// </summary>
        private TransformFixtureDefinition preparedFixtureDefinition;

        /// <summary>
        /// Private fixture clone prepared by the runner for the current scenario.
        /// </summary>
        private TransformTestFixture preparedFixture;

        /// <summary>
        /// Process-local transform fixture seed that can be copied into a private temp directory per test.
        /// </summary>
        private sealed class TransformFixtureSeed
        {
            /// <summary>
            /// Lazily-created root directory for the generated seed.
            /// </summary>
            private readonly Lazy<string> seedRoot;

            /// <summary>
            /// Initializes a lazily-built transform fixture seed.
            /// </summary>
            private TransformFixtureSeed(Action<string> buildSeed)
            {
                ArgumentNullException.ThrowIfNull(buildSeed, nameof(buildSeed));
                seedRoot = new Lazy<string>(() => BuildAndRegisterSeed(buildSeed));
            }

            /// <summary>
            /// Creates a lazily-built transform fixture seed.
            /// </summary>
            internal static TransformFixtureSeed Create(Action<string> buildSeed) => new(buildSeed);

            /// <summary>
            /// Gets the generated seed root directory.
            /// </summary>
            internal string SeedRoot => seedRoot.Value;

            /// <summary>
            /// Builds the seed root and registers process-exit cleanup.
            /// </summary>
            private static string BuildAndRegisterSeed(Action<string> buildSeed)
            {
                var root = PathUtils.Normalize(CreateTransformFixtureSeedRoot());
                buildSeed(root);
                TestRunDiagnostics.ClearDatabasePools();
                AppDomain.CurrentDomain.ProcessExit += (_, _) => {
                    try {
                        if (Directory.Exists(root)) {
                            Directory.Delete(root, recursive: true);
                        }
                    }
                    catch {
                        // Best-effort cleanup for process-local test seeds.
                    }
                };
                return root;
            }
        }

        /// <summary>
        /// Immutable process-local fixture definition and its relocatable layout.
        /// </summary>
        /// <param name="Seed">The immutable fixture seed.</param>
        /// <param name="WorkspaceRelativePath">The workspace path relative to the seed root.</param>
        /// <param name="TargetRelativePaths">Target paths relative to the seed root.</param>
        /// <param name="StateRootRelativePath">The state root relative to the seed root.</param>
        /// <param name="PrimaryTargetId">The primary target identifier.</param>
        /// <param name="TargetCatalogRelativePath">The optional target catalog path.</param>
        /// <param name="RelocatePersistedPaths">Whether persisted paths require relocation.</param>
        private sealed record TransformFixtureDefinition(
            TransformFixtureSeed Seed,
            string WorkspaceRelativePath,
            IReadOnlyDictionary<string, string> TargetRelativePaths,
            string StateRootRelativePath,
            string PrimaryTargetId,
            string TargetCatalogRelativePath = null,
            bool RelocatePersistedPaths = false);

        /// <summary>
        /// Private clone of one catalog fixture owned by the current test.
        /// </summary>
        private sealed class TransformTestFixture
        {
            /// <summary>
            /// Initializes a typed fixture clone.
            /// </summary>
            /// <param name="rootDirectory">Private fixture root.</param>
            /// <param name="workspaceDirectory">Settings workspace directory.</param>
            /// <param name="stateRootDirectory">Transform state root.</param>
            /// <param name="targetCatalogPath">Optional relocated target catalog path.</param>
            /// <param name="targetDirectories">Target workspaces keyed by target id.</param>
            /// <param name="primaryTargetId">Primary target identifier.</param>
            /// <param name="transform">Relocated durable transform.</param>
            internal TransformTestFixture(
                string rootDirectory,
                string workspaceDirectory,
                string stateRootDirectory,
                string targetCatalogPath,
                IReadOnlyDictionary<string, string> targetDirectories,
                string primaryTargetId,
                Transform transform)
            {
                ArgumentNullException.ThrowIfNull(targetDirectories, nameof(targetDirectories));
                ArgumentException.ThrowIfNullOrWhiteSpace(primaryTargetId, nameof(primaryTargetId));
                if (!targetDirectories.ContainsKey(primaryTargetId)) {
                    throw new InvalidDataException(
                        $"Transform fixture does not contain primary target `{primaryTargetId}`.");
                }
                RootDirectory = rootDirectory;
                WorkspaceDirectory = workspaceDirectory;
                StateRootDirectory = stateRootDirectory;
                TargetCatalogPath = targetCatalogPath;
                TargetDirectories = targetDirectories;
                PrimaryTargetId = primaryTargetId;
                Transform = transform;
                Settings = new Settings {
                    WorkspaceDirectory = workspaceDirectory,
                    TargetCatalogPath = targetCatalogPath
                };
            }

            /// <summary>
            /// Gets the private fixture root.
            /// </summary>
            internal string RootDirectory { get; }

            /// <summary>
            /// Gets the settings workspace.
            /// </summary>
            internal string WorkspaceDirectory { get; }

            /// <summary>
            /// Gets the transform state root.
            /// </summary>
            internal string StateRootDirectory { get; }

            /// <summary>
            /// Gets the relocated target catalog path, when present.
            /// </summary>
            internal string TargetCatalogPath { get; }

            /// <summary>
            /// Gets target workspaces keyed by target id.
            /// </summary>
            internal IReadOnlyDictionary<string, string> TargetDirectories { get; }

            /// <summary>
            /// Gets the primary target identifier.
            /// </summary>
            internal string PrimaryTargetId { get; }

            /// <summary>
            /// Gets the primary target workspace.
            /// </summary>
            internal string TargetDirectory => TargetDirectories[PrimaryTargetId];

            /// <summary>
            /// Gets the relocated durable transform.
            /// </summary>
            internal Transform Transform { get; }

            /// <summary>
            /// Gets settings rooted at the cloned workspace.
            /// </summary>
            internal Settings Settings { get; }

            /// <summary>
            /// Gets the primary transform target.
            /// </summary>
            internal TransformTarget Target => GetTarget(PrimaryTargetId);

            /// <summary>
            /// Opens the fixture transform database.
            /// </summary>
            internal TransformDatabase Database => TransformDatabase.Open(Transform.DatabaseFilePath);

            /// <summary>
            /// Gets one transform target.
            /// </summary>
            /// <param name="targetId">Target identifier.</param>
            /// <returns>The requested transform target.</returns>
            internal TransformTarget GetTarget(string targetId)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
                return Transform.GetTarget(targetId);
            }

            /// <summary>
            /// Resolves one target-relative source file.
            /// </summary>
            /// <param name="relativePath">Target-relative file path.</param>
            /// <returns>The absolute cloned file path.</returns>
            internal string File(string relativePath)
            {
                return ResolveTargetFile(
                    TargetDirectory,
                    relativePath,
                    $"fixture target `{PrimaryTargetId}`");
            }

            /// <summary>
            /// Resolves one source file relative to a selected target.
            /// </summary>
            /// <param name="targetId">Target identifier.</param>
            /// <param name="relativePath">Target-relative file path.</param>
            /// <returns>The absolute cloned file path.</returns>
            internal string File(string targetId, string relativePath)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
                if (!TargetDirectories.TryGetValue(targetId, out var targetDirectory)) {
                    throw new InvalidDataException(
                        $"Transform fixture does not contain target `{targetId}`.");
                }
                return ResolveTargetFile(
                    targetDirectory,
                    relativePath,
                    $"fixture target `{targetId}`");
            }

            /// <summary>
            /// Normalizes and contains one authored target-relative file path.
            /// </summary>
            /// <param name="targetDirectory">Selected target workspace.</param>
            /// <param name="relativePath">Authored target-relative path.</param>
            /// <param name="context">Path-validation context.</param>
            /// <returns>The contained absolute file path.</returns>
            private static string ResolveTargetFile(
                string targetDirectory,
                string relativePath,
                string context)
            {
                var normalized = NormalizeScenarioFilePath(relativePath, context);
                var targetRoot = Path.GetFullPath(targetDirectory);
                var path = Path.GetFullPath(Path.Combine(
                    targetRoot,
                    normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!PathUtils.IsUnderDirectory(path, targetRoot)) {
                    throw new InvalidDataException(
                        $"Scenario `{context}` contains file path outside its target workspace.");
                }
                return path;
            }
        }

        /// <summary>
        /// Shared process-local fixture definitions.
        /// </summary>
        private static class TransformFixtureCatalog
        {
            /// <summary>
            /// Root-target fixture whose transform state lives in the repository.
            /// </summary>
            internal static readonly TransformFixtureDefinition EngineWorkspace =
                CreateEngineFixtureDefinition(nestedWorkspace: false, externalState: false);

            /// <summary>
            /// Nested-target fixture whose transform state lives in the repository.
            /// </summary>
            internal static readonly TransformFixtureDefinition EngineNestedWorkspace =
                CreateEngineFixtureDefinition(nestedWorkspace: true, externalState: false);

            /// <summary>
            /// Root-target fixture whose transform state lives outside the repository.
            /// </summary>
            internal static readonly TransformFixtureDefinition EngineExternalState =
                CreateEngineFixtureDefinition(nestedWorkspace: false, externalState: true);

            /// <summary>
            /// Nested-target fixture whose transform state lives outside the repository.
            /// </summary>
            internal static readonly TransformFixtureDefinition EngineNestedExternalState =
                CreateEngineFixtureDefinition(nestedWorkspace: true, externalState: true);

            /// <summary>
            /// Single-target fixture for event sink persistence.
            /// </summary>
            internal static readonly TransformFixtureDefinition EventSink =
                CreateSingleTargetFixtureDefinition(
                    "Persist transform event sink records.",
                    "event-target",
                    "event.cs",
                    "public class EventTarget { }\n");

            /// <summary>
            /// Single-target fixture for evidence review.
            /// </summary>
            internal static readonly TransformFixtureDefinition EvidenceReview =
                CreateSingleTargetFixtureDefinition(
                    "Replace OldMethod with NewMethod and avoid NoWorkaround.",
                    "default",
                    "file1.cs",
                    "public class A { public void OldMethod() { } }\n");

            /// <summary>
            /// Flat two-file fixture for execution agent tests.
            /// </summary>
            internal static readonly TransformFixtureDefinition Execution =
                new(
                    TransformFixtureSeed.Create(BuildExecutionFixtureSeed),
                    "workspace",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                        ["default"] = "workspace"
                    },
                    "state",
                    "default");

            /// <summary>
            /// Three-target fixture for queue database projections.
            /// </summary>
            internal static readonly TransformFixtureDefinition Queue =
                new(
                    TransformFixtureSeed.Create(BuildQueueFixtureSeed),
                    "workspace",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                        ["alpha-api"] = Path.Combine("workspace", "alpha-api"),
                        ["beta-worker"] = Path.Combine("workspace", "beta-worker"),
                        ["gamma-api"] = Path.Combine("workspace", "gamma-api")
                    },
                    "state",
                    "alpha-api");

            /// <summary>
            /// Three-target blocked seed for service-contract scenarios.
            /// </summary>
            internal static readonly TransformFixtureDefinition ServiceContractBlocked =
                CreateServiceContractFixtureDefinition(includeBlockedProject: true);

            /// <summary>
            /// Three-target unblocked seed for service-contract scenarios.
            /// </summary>
            internal static readonly TransformFixtureDefinition ServiceContractUnblocked =
                CreateServiceContractFixtureDefinition(includeBlockedProject: false);

            /// <summary>
            /// Three-target seed for queue-service scenarios.
            /// </summary>
            internal static readonly TransformFixtureDefinition QueueService =
                CreateServiceFixtureDefinition(BuildQueueServiceFixtureSeed);
        }

        /// <summary>
        /// Builds one requested process-local immutable fixture seed.
        /// </summary>
        /// <param name="fixtureSeed">Registered fixture seed name.</param>
        internal static void PrepareFixtureSeed(string fixtureSeed)
        {
            if (string.IsNullOrWhiteSpace(fixtureSeed)) return;
            _ = ResolveFixtureDefinition(fixtureSeed).Seed.SeedRoot;
        }

        /// <summary>
        /// Clones one runner-requested fixture into this scenario's private temp area.
        /// </summary>
        /// <param name="fixtureSeed">Registered fixture seed name.</param>
        internal void PrepareScenarioFixture(string fixtureSeed)
        {
            if (string.IsNullOrWhiteSpace(fixtureSeed)) return;
            if (preparedFixture is not null) {
                throw new InvalidOperationException(
                    "A scenario fixture has already been prepared for this test.");
            }
            preparedFixtureDefinition = ResolveFixtureDefinition(fixtureSeed);
            preparedFixture = CloneTransformFixture(preparedFixtureDefinition);
        }

        /// <summary>
        /// Verifies that authored fixture metadata matched the scenario's fixture helper.
        /// </summary>
        /// <param name="fixtureSeed">Authored fixture seed name.</param>
        internal void VerifyScenarioFixtureConsumed(string fixtureSeed)
        {
            if (!string.IsNullOrWhiteSpace(fixtureSeed)
                && preparedFixture is not null) {
                throw new InvalidOperationException(
                    $"Scenario fixture seed `{fixtureSeed}` was prepared but not consumed.");
            }
        }

        /// <summary>
        /// Resolves one registered immutable fixture definition.
        /// </summary>
        private static TransformFixtureDefinition ResolveFixtureDefinition(
            string fixtureSeed) =>
            fixtureSeed.Trim().ToLowerInvariant() switch {
                "engine-workspace" => TransformFixtureCatalog.EngineWorkspace,
                "engine-nested-workspace" =>
                    TransformFixtureCatalog.EngineNestedWorkspace,
                "engine-external-state" =>
                    TransformFixtureCatalog.EngineExternalState,
                "engine-nested-external-state" =>
                    TransformFixtureCatalog.EngineNestedExternalState,
                "event-sink" => TransformFixtureCatalog.EventSink,
                "evidence-review" => TransformFixtureCatalog.EvidenceReview,
                "execution" => TransformFixtureCatalog.Execution,
                "queue" => TransformFixtureCatalog.Queue,
                "service-contract-blocked" =>
                    TransformFixtureCatalog.ServiceContractBlocked,
                "service-contract-unblocked" =>
                    TransformFixtureCatalog.ServiceContractUnblocked,
                "queue-service" => TransformFixtureCatalog.QueueService,
                "evidence-repository" => transformEvidenceRepositoryFixture,
                _ => throw new InvalidDataException(
                    $"Unknown scenario fixture seed `{fixtureSeed}`.")
            };

        /// <summary>
        /// Consumes a compatible runner-prepared fixture or clones the seed normally.
        /// </summary>
        private TransformTestFixture AcquireTransformFixture(
            TransformFixtureDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition, nameof(definition));
            if (preparedFixture is not null
                && ReferenceEquals(preparedFixtureDefinition, definition)) {
                var fixture = preparedFixture;
                preparedFixture = null;
                preparedFixtureDefinition = null;
                return fixture;
            }
            return CloneTransformFixture(definition);
        }

        /// <summary>
        /// Creates a process-local transform fixture seed root.
        /// </summary>
        private static string CreateTransformFixtureSeedRoot() =>
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

        /// <summary>
        /// Copies a transform fixture seed into this test's temp area.
        /// </summary>
        private string CopyTransformFixtureSeedRoot(TransformFixtureSeed seed)
        {
            ArgumentNullException.ThrowIfNull(seed, nameof(seed));
            return CopyToTempDirectory(seed.SeedRoot);
        }

        /// <summary>
        /// Builds a single-target durable transform fixture seed root.
        /// </summary>
        private static void BuildSingleTargetTransformSeed(
            string seedRoot,
            string instructions,
            string targetId,
            string fileName,
            string fileText) =>
            BuildSingleTargetTransformSeed(
                seedRoot,
                instructions,
                targetId,
                [(fileName, fileText)]);

        /// <summary>
        /// Builds a single-target durable transform fixture seed root with multiple source files.
        /// </summary>
        private static void BuildSingleTargetTransformSeed(
            string seedRoot,
            string instructions,
            string targetId,
            IReadOnlyList<(string FileName, string FileText)> files)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(seedRoot, nameof(seedRoot));
            ArgumentException.ThrowIfNullOrWhiteSpace(instructions, nameof(instructions));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentNullException.ThrowIfNull(files, nameof(files));
            var workspaceDir = Path.Combine(seedRoot, "workspace");
            var targetDir = Path.Combine(workspaceDir, targetId);
            Directory.CreateDirectory(targetDir);
            foreach (var (fileName, fileText) in files) {
                ArgumentException.ThrowIfNullOrWhiteSpace(fileName, nameof(fileName));
                FileUtils.WriteFile(Path.Combine(targetDir, fileName), fileText ?? string.Empty);
            }
            var targets = new TargetCatalog {
                Targets = [
                    new TargetEntry {
                        Id = targetId,
                        LocalPath = targetDir
                    }
                ]
            };
            CreateContractTransform(
                instructions,
                Path.Combine(seedRoot, "state"),
                targets,
                workspaceRoot: workspaceDir);
        }

        /// <summary>
        /// Rewrites copied fixture workspace and target paths so targets point at the private copy.
        /// </summary>
        private static void RelocateTransformFixtureTargets(
            string stateDir,
            string workspaceDir,
            string seedRoot,
            string fixtureRoot,
            bool relocatePersistedPaths,
            IReadOnlyList<(string TargetId, string TargetPath)> targets)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stateDir, nameof(stateDir));
            ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDir, nameof(workspaceDir));
            ArgumentException.ThrowIfNullOrWhiteSpace(seedRoot, nameof(seedRoot));
            ArgumentException.ThrowIfNullOrWhiteSpace(fixtureRoot, nameof(fixtureRoot));
            ArgumentNullException.ThrowIfNull(targets, nameof(targets));
            var databasePath = TransformDatabasePaths.GetDatabasePath(stateDir);
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            if (relocatePersistedPaths) {
                RelocatePersistedTransformFixturePaths(
                    connection,
                    PathUtils.Normalize(seedRoot),
                    PathUtils.Normalize(fixtureRoot));
            }
            ExecuteFixturePathUpdate(
                connection,
                """
                UPDATE transform_workspace
                SET workspace_key = $workspace_key,
                    workspace_root = $workspace_root,
                    git_root = NULL,
                    git_common_dir = NULL,
                    head_commit = NULL,
                    branch = NULL,
                    default_branch = NULL,
                    primary_remote_name = NULL,
                    primary_remote_url = NULL;
                """,
                workspaceDir,
                null);
            ExecuteFixturePathUpdate(
                connection,
                """
                UPDATE transform_workspace_observations
                SET workspace_key = $workspace_key,
                    workspace_root = $workspace_root,
                    git_root = NULL,
                    git_common_dir = NULL,
                    head_commit = NULL,
                    branch = NULL,
                    default_branch = NULL,
                    primary_remote_name = NULL,
                    primary_remote_url = NULL;
                """,
                workspaceDir,
                null);
            foreach (var (targetId, targetPath) in targets) {
                ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
                ArgumentException.ThrowIfNullOrWhiteSpace(targetPath, nameof(targetPath));
                ExecuteFixturePathUpdate(
                    connection,
                    """
                    UPDATE targets
                    SET path = $target_path
                    WHERE target_id = $target_id;
                    """,
                    workspaceDir,
                    targetId,
                    targetPath);
            }
        }

        /// <summary>
        /// Rewrites persisted absolute paths created while preparing a process-local seed.
        /// </summary>
        private static void RelocatePersistedTransformFixturePaths(
            SqliteConnection connection,
            string seedRoot,
            string fixtureRoot)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE changed_files
                SET path = replace(path, $seed_root, $fixture_root),
                    old_path = replace(old_path, $seed_root, $fixture_root);
                UPDATE file_evidence_changes
                SET path = replace(path, $seed_root, $fixture_root),
                    old_path = replace(old_path, $seed_root, $fixture_root);
                UPDATE edit_snapshots
                SET path = replace(path, $seed_root, $fixture_root);
                UPDATE validations
                SET working_directory = replace(working_directory, $seed_root, $fixture_root),
                    output_path = replace(output_path, $seed_root, $fixture_root);
                UPDATE target_validations
                SET output_path = replace(output_path, $seed_root, $fixture_root);
                UPDATE target_execution_history
                SET state_json = replace(state_json, $seed_root, $fixture_root);
                UPDATE events
                SET summary = replace(summary, $seed_root, $fixture_root),
                    reason = replace(reason, $seed_root, $fixture_root),
                    content = replace(content, $seed_root, $fixture_root),
                    attributes_json = replace(attributes_json, $seed_root, $fixture_root);
                """;
            command.Parameters.AddWithValue("$seed_root", seedRoot);
            command.Parameters.AddWithValue("$fixture_root", fixtureRoot);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Private service instance over one cloned transform fixture.
        /// </summary>
        private sealed class TransformServiceTestFixture
        {
            /// <summary>
            /// Default target executor for fresh service instances.
            /// </summary>
            private readonly TransformService.TransformTargetExecutor transformTargetExecutor;

            /// <summary>
            /// Default event sink factory for fresh service instances.
            /// </summary>
            private readonly Func<Transform, TransformEventSinkOptions, TransformEventSink> transformEventSinkFactory;

            /// <summary>
            /// Initializes a service fixture over private durable state.
            /// </summary>
            /// <param name="state">Cloned transform fixture.</param>
            /// <param name="parallelDegree">Configured service parallelism.</param>
            /// <param name="transformTargetExecutor">Optional target executor.</param>
            /// <param name="transformEventSinkFactory">Optional event sink factory.</param>
            internal TransformServiceTestFixture(
                TransformTestFixture state,
                int parallelDegree,
                TransformService.TransformTargetExecutor transformTargetExecutor = null,
                Func<Transform, TransformEventSinkOptions, TransformEventSink> transformEventSinkFactory = null)
            {
                ArgumentNullException.ThrowIfNull(state, nameof(state));
                State = state;
                ParallelDegree = parallelDegree;
                this.transformTargetExecutor = transformTargetExecutor;
                this.transformEventSinkFactory = transformEventSinkFactory;
                Settings = CreateSettings(parallelDegree);
                Service = new TransformService(
                    Settings,
                    state.StateRootDirectory,
                    transformTargetExecutor,
                    transformEventSinkFactory);
            }

            /// <summary>
            /// Gets the cloned durable state.
            /// </summary>
            internal TransformTestFixture State { get; }

            /// <summary>
            /// Gets the fixture transform.
            /// </summary>
            internal Transform Transform => State.Transform;

            /// <summary>
            /// Gets the primary service instance.
            /// </summary>
            internal TransformService Service { get; }

            /// <summary>
            /// Gets the primary service settings.
            /// </summary>
            internal Settings Settings { get; }

            /// <summary>
            /// Gets configured service parallelism.
            /// </summary>
            internal int ParallelDegree { get; }

            /// <summary>
            /// Creates another service instance over the same private state.
            /// </summary>
            /// <param name="parallelDegree">Optional parallelism override.</param>
            /// <returns>A fresh service instance.</returns>
            internal TransformService CreateService(int? parallelDegree = null) =>
                new(
                    CreateSettings(parallelDegree ?? ParallelDegree),
                    State.StateRootDirectory,
                    transformTargetExecutor,
                    transformEventSinkFactory);

            /// <summary>
            /// Creates settings for one service instance.
            /// </summary>
            private Settings CreateSettings(int parallelDegree) =>
                new() {
                    WorkspaceDirectory = State.WorkspaceDirectory,
                    TargetCatalogPath = State.TargetCatalogPath,
                    ParallelDegree = parallelDegree
                };
        }

        /// <summary>
        /// Executes one copied fixture path update statement.
        /// </summary>
        private static void ExecuteFixturePathUpdate(
            SqliteConnection connection,
            string commandText,
            string workspaceDir,
            string targetId,
            string targetPath = null)
        {
            using var command = connection.CreateCommand();
            command.CommandText = commandText;
            command.Parameters.AddWithValue(
                "$workspace_key",
                TransformDataPaths.CreateWorkspaceKey(workspaceDir));
            command.Parameters.AddWithValue("$workspace_root", workspaceDir);
            command.Parameters.AddWithValue("$target_id", targetId ?? string.Empty);
            command.Parameters.AddWithValue("$target_path", targetPath ?? workspaceDir);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Shared workspace layout for service-oriented transform fixtures.
        /// </summary>
        /// <param name="RootDirectory">The private fixture root.</param>
        /// <param name="WorkspaceDirectory">The settings workspace directory.</param>
        /// <param name="StateDirectory">The Compose state directory.</param>
        /// <param name="TargetCatalogPath">The target catalog path.</param>
        /// <param name="Targets">The target catalog.</param>
        private sealed record TransformServiceWorkspace(
            string RootDirectory,
            string WorkspaceDirectory,
            string StateDirectory,
            string TargetCatalogPath,
            TargetCatalog Targets);

        /// <summary>
        /// Creates the common multi-target service workspace.
        /// </summary>
        private TransformServiceWorkspace CreateTransformServiceWorkspace(
            int targetCount,
            bool completedSecondaryTargets) =>
            BuildTransformServiceWorkspace(
                CreateTempDirectory(),
                targetCount,
                completedSecondaryTargets);

        /// <summary>
        /// Builds the common multi-target service workspace under a selected root.
        /// </summary>
        private static TransformServiceWorkspace BuildTransformServiceWorkspace(
            string rootDirectory,
            int targetCount,
            bool completedSecondaryTargets)
        {
            var workspaceDirectory = Path.Combine(rootDirectory, "workspace");
            var targetEntries = new List<TargetEntry>();
            AddTarget("alpha-api", "alpha.cs", "Alpha", "OldCall();", ["canary"]);
            AddTarget("beta-worker", "beta.cs", "Beta", completedSecondaryTargets ? "NewCall();" : "OldCall();", ["canary"]);
            AddTarget("gamma-api", "gamma.cs", "Gamma", completedSecondaryTargets ? "NewCall();" : "OldCall();", []);
            for (int i = 4; i <= targetCount; i++) {
                AddTarget($"target-{i:00}", "target.cs", $"Target{i}", "OldCall();", []);
            }
            var targets = new TargetCatalog { Targets = [.. targetEntries] };
            var targetCatalogPath = Path.Combine(rootDirectory, TargetCatalog.DefaultFileName);
            FileUtils.WriteFile(targetCatalogPath, JsonSerializer.Serialize(targets, Settings.DefaultSerializerOptions));
            return new TransformServiceWorkspace(
                rootDirectory,
                workspaceDirectory,
                Path.Combine(rootDirectory, Settings.ArtifactDirectoryPath),
                targetCatalogPath,
                targets);
            void AddTarget(
                string targetId,
                string fileName,
                string className,
                string call,
                string[] labels)
            {
                var targetDirectory = Path.Combine(workspaceDirectory, targetId);
                Directory.CreateDirectory(targetDirectory);
                FileUtils.WriteFile(
                    Path.Combine(targetDirectory, fileName),
                    $"public class {className} {{ void M() {{ {call} }} }}\n");
                targetEntries.Add(new TargetEntry {
                    Id = targetId,
                    LocalPath = targetDirectory,
                    Labels = [.. labels]
                });
            }
        }

        /// <summary>
        /// Creates the initial service-contract transform.
        /// </summary>
        private static Transform CreateServiceContractTransform(TransformServiceWorkspace workspace)
        {
            var transform = CreateContractTransform(
                "Replace OldCall with NewCall across services.",
                workspace.StateDirectory,
                workspace.Targets);
            transform.Name = "service-contract";
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveTransformPatterns([
                RegexPattern(
                    "old-call",
                    "Replace OldCall invocations",
                    "Replace OldCall() with NewCall().",
                    "OldCall();",
                    "NewCall();",
                    @"OldCall\s*\(")
            ]);
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Validations = [
                    new TransformContractValidation {
                        Id = "build",
                        Description = "Builds the service contract workspace.",
                        Command = "dotnet build"
                    },
                    new TransformContractValidation {
                        Id = "test",
                        Description = "Runs the service contract test suite.",
                        Command = "dotnet test"
                    }
                ],
                Requirements = [
                    new TransformContractRequirement {
                        Id = "old-calls-replaced",
                        Description = "OldCall invocations are replaced with NewCall."
                    },
                    new TransformContractRequirement {
                        Id = "validations-pass",
                        Description = "Validation commands pass."
                    }
                ]
            });
            transform.SaveRootState();
            return transform;
        }

        /// <summary>
        /// Creates the initial queue-service transform.
        /// </summary>
        private static Transform CreateQueueServiceTransform(TransformServiceWorkspace workspace)
        {
            var transform = CreateContractTransform(
                "Replace OldCall with NewCall through coordinated queue.",
                workspace.StateDirectory,
                workspace.Targets);
            transform.Name = "queue-contract";
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveTransformPatterns([
                RegexPattern(
                    "old-call",
                    "Replace OldCall invocations",
                    "Replace OldCall() with NewCall().",
                    "OldCall();",
                    "NewCall();",
                    @"OldCall\s*\(")
            ]);
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Validations = [
                    new TransformContractValidation {
                        Id = "build",
                        Description = "Builds the service contract workspace.",
                        Command = "dotnet build"
                    }
                ],
                Requirements = [
                    new TransformContractRequirement {
                        Id = "old-calls-replaced",
                        Description = "OldCall invocations are replaced with NewCall."
                    }
                ]
            });
            transform.SaveRootState();
            return transform;
        }

        /// <summary>
        /// Creates a durable transform fixture for exercising the shared service contract.
        /// </summary>
        private TransformServiceTestFixture CreateTransformServiceContractFixture(
            bool includeBlockedProject,
            TransformService.TransformTargetExecutor transformTargetExecutor = null)
        {
            var definition = includeBlockedProject
                ? TransformFixtureCatalog.ServiceContractBlocked
                : TransformFixtureCatalog.ServiceContractUnblocked;
            var state = AcquireTransformFixture(definition);
            transformTargetExecutor ??= (target, resume, guidance, patternScope, model, queueClaim, logger, cancellationToken) => {
                var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
                database.RecordTargetPass(
                    target.Root,
                    target,
                    new TargetPassUpdate {
                        Claim = queueClaim,
                        ObservedAt = DateTime.UtcNow,
                        HadChanges = false,
                        PassSummary = "Scripted contract fixture pass completed."
                    });
                database.SetDecisionKind(
                    target.Root,
                    target,
                    new TargetExecutionDecisionUpdate {
                        Claim = queueClaim,
                        Decision = ExecutionDecisionKind.Done,
                        Reason = "Scripted contract fixture execution completed."
                    });
                return Task.CompletedTask;
            };
            return new TransformServiceTestFixture(
                state,
                parallelDegree: 1,
                transformTargetExecutor);
        }

        /// <summary>
        /// Creates a transform service fixture for Queue API protocol tests.
        /// </summary>
        private TransformServiceTestFixture CreateTransformServiceQueueFixture(
            TransformService.TransformTargetExecutor transformTargetExecutor = null,
            Func<Transform, TransformEventSinkOptions, TransformEventSink> transformEventSinkFactory = null,
            int parallelDegree = Settings.DefaultParallelDegree,
            int targetCount = 3)
        {
            TransformTestFixture state;
            if (targetCount == 3) {
                state = AcquireTransformFixture(
                    TransformFixtureCatalog.QueueService);
            }
            else {
                var workspace = CreateTransformServiceWorkspace(
                    targetCount,
                    completedSecondaryTargets: false);
                var transform = CreateQueueServiceTransform(workspace);
                var targetDirectories = transform.Targets.ToDictionary(
                    target => target.Id,
                    target => target.WorkspaceDirectory,
                    StringComparer.OrdinalIgnoreCase);
                state = new TransformTestFixture(
                    workspace.RootDirectory,
                    workspace.WorkspaceDirectory,
                    workspace.StateDirectory,
                    workspace.TargetCatalogPath,
                    targetDirectories,
                    "alpha-api",
                    transform);
            }
            return new TransformServiceTestFixture(
                state,
                parallelDegree,
                transformTargetExecutor,
                transformEventSinkFactory);
        }

        /// <summary>
        /// Configures one target in the service contract fixture.
        /// </summary>
        private static void ConfigureServiceContractProject(
            TransformTarget target,
            string fileName,
            ExecutionDecisionKind decision,
            string reason,
            IEnumerable<string> tags,
            bool validationPassed,
            string validationSummary)
        {
            var filePath = Path.Combine(target.WorkspaceDirectory, fileName);
            RecordTargetPass(
                target,
                new DateTime(2026, 04, 30, 12, 00, 00, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: $"Updated {target.Id}",
                hadValidation: true,
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)],
                validationResults: [
                new TransformValidationResult {
                    Name = "dotnet test",
                    Command = "dotnet test",
                    Passed = validationPassed,
                    ExitCode = validationPassed ? 0 : 1,
                    Output = validationSummary
                }
            ]);
            SetDecisionKind(target, decision, reason, tags);
        }

        /// <summary>
        /// Appends a stable transform service summary.
        /// </summary>
        private static void AppendServiceTransformSummary(StringBuilder results, TransformSummary summary)
        {
            results.AppendLine(
                $"{summary.Name}: IdIsGuid={Guid.TryParse(summary.Id, out _)}, " +
                $"CurrentStatus={summary.CurrentStatus}, Targets={summary.TargetCount}, Progress={summary.ProgressPercentage:0.##}, Planned={summary.TargetStatusCounts.Planned}, " +
                $"Completed={summary.TargetStatusCounts.Completed}, Blocked={summary.TargetStatusCounts.Blocked}, Readiness={summary.Readiness.State}, ReadyToRun={summary.Readiness.ReadyToRun}, " +
                $"TargetStatus={summary.TargetStatus.Counts.Total}, LatestQueue={summary.QueueState.Counts.Total}");
            foreach (var blocker in summary.Readiness.Blockers) {
                results.AppendLine($"  ReadinessBlocker {blocker.Code}");
            }
            foreach (var warning in summary.Readiness.Warnings) {
                results.AppendLine($"  ReadinessWarning {warning.Code}");
            }
        }

        /// <summary>
        /// Appends a stable criteria API summary.
        /// </summary>
        private static void AppendServiceCriteriaSummary(StringBuilder results, TransformCriteriaSummary criteria)
        {
            results.AppendLine(
                $"{criteria.TransformName}: " +
                $"Diagnostics={criteria.Diagnostics.Count}, " +
                $"Patterns={criteria.PatternCount}, Validations={criteria.ValidationCount}, Targets={criteria.TargetCount}");
            foreach (var diagnostic in criteria.Diagnostics) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}");
            }
            results.AppendLine($"Instructions: {FormatServiceText(criteria.Instructions)}");
            foreach (var pattern in criteria.Patterns.OrderBy(pattern => pattern.Id, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine($"  Pattern {pattern.Id}: {pattern.Title}");
            }
            foreach (var validation in criteria.Validations) {
                results.AppendLine($"  Validation {validation.Index}: {validation.Description} => {validation.Command}");
            }
            foreach (var target in criteria.Targets) {
                results.AppendLine(
                    $"  Target {target.TargetId}: Status={target.Status}, Decision={target.DecisionKind?.ToString() ?? "none"}");
            }
        }

        /// <summary>
        /// Appends a stable run API result summary.
        /// </summary>
        private static void AppendServiceIterationSummary(StringBuilder results, string label, TransformIterationResult result)
        {
            results.AppendLine($"# {label}");
            results.AppendLine(
                $"Ok={result.Ok}, DryRun={result.DryRun}, Selector={result.TargetSelector}, Pattern={result.PatternSelector}, " +
                $"Iteration={result.IterationId?.ToString() ?? "none"}, " +
                $"AcceptedCriteria={result.CriteriaAccepted}, Diagnostics={result.Diagnostics.Count}, " +
                $"Selected={result.SelectedTargetCount}, Accepted={result.AcceptedTargetCount}, Skipped={result.SkippedTargetCount}, " +
                $"Parallelism={result.MaxParallelism}, Guidance={result.GuidanceApplied}, ReviewFeedback={result.ReviewFeedbackCount}");
            foreach (var diagnostic in result.Diagnostics) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}");
            }
            foreach (var target in result.Targets) {
                results.AppendLine(
                    $"  {target.TargetId}: WouldRun={target.WouldRun}, Accepted={target.Accepted}, Started={target.Started}, Previous={target.PreviousStatus}, " +
                    $"Decision={target.PreviousDecision?.ToString() ?? "none"}, Reason={FormatServiceText(target.Reason)}");
            }
            foreach (var next in result.NextActions) {
                results.AppendLine($"  Next: {next}");
            }
        }

        /// <summary>
        /// Builds a queue response projection from the current persisted state. Used by tests as a
        /// read-only snapshot helper; production callers receive the projection from each queue command
        /// (init/claim/complete/fail) directly.
        /// </summary>
        private static TransformQueueResponse LoadQueueResponse(
            TransformService service, string idOrName, string operation) =>
            TransformService.CreateQueueResponse(service.GetTransform(idOrName), operation);

        /// <summary>
        /// Appends a stable Queue API result summary.
        /// </summary>
        private static void AppendServiceQueueSummary(StringBuilder results, string label, TransformQueueResponse response)
        {
            results.AppendLine($"# {label}");
            results.AppendLine(
                $"Ok={response.Ok}, Operation={response.Operation}, State={response.State}, Version={response.StateVersion}, " +
                $"Parallelism={response.Capacity.Parallelism}, Active={response.Capacity.Active}, Available={response.Capacity.Available}, " +
                $"Pending={response.Counts.Pending}, Claimed={response.Counts.Claimed}, Done={response.Counts.Done}, " +
                $"Failed={response.Counts.Failed}, Blocked={response.Counts.Blocked}");
            if (response.Claim is not null) {
                results.AppendLine(
                    $"  Claim: Target={response.Claim.TargetId}, ItemId={response.Claim.ItemId}, " +
                    $"HasToken={!string.IsNullOrWhiteSpace(response.Claim.ClaimToken)}, Attempt={response.Claim.Attempt}");
            }
            if (!string.IsNullOrWhiteSpace(response.ItemId)) {
                results.AppendLine($"  Target={response.TargetId}, ItemId={response.ItemId}, Submission={response.SubmissionId ?? "none"}");
            }
            foreach (var file in response.ChangedFiles ?? []) {
                results.AppendLine($"  Changed: {Path.GetFileName(file)}");
            }
            if (!string.IsNullOrWhiteSpace(response.Reason)) {
                results.AppendLine($"  Reason: {FormatServiceText(response.Reason)}");
            }
            foreach (var diagnostic in response.Diagnostics ?? []) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}");
            }
        }

        /// <summary>
        /// Appends a stable delete API result summary.
        /// </summary>
        private static void AppendServiceDeleteSummary(StringBuilder results, string label, TransformDeleteResult result)
        {
            results.AppendLine($"# {label}");
            results.AppendLine(
                $"DryRun={result.DryRun}, Deleted={result.Deleted}, WouldDelete={result.WouldDelete}, " +
                $"CurrentStatus={result.CurrentStatus}, Targets={result.TargetCount}, " +
                $"ChangedFiles={result.ChangedFileCount}, Warning={FormatServiceText(result.Warning)}");
            foreach (var next in result.NextActions) {
                results.AppendLine($"  Next: {next}");
            }
        }

        /// <summary>
        /// Appends a stable authoring API result summary.
        /// </summary>
        private static void AppendAuthoringResultSummary(StringBuilder results, TransformAuthoringResult result)
        {
            results.AppendLine(
                $"{result.Operation}: Name={result.TransformName}, IdIsGuid={Guid.TryParse(result.TransformId, out _)}, " +
                $"Ok={result.Ok}, DryRun={result.DryRun}, Target={FormatServiceText(result.Target)}, " +
                $"LastUsedContractRevision={result.LastUsedContractRevision?.ToString() ?? "none"}, " +
                $"HasContractDigest={!string.IsNullOrWhiteSpace(result.ContractDigest)}, " +
                $"Diagnostics={result.Diagnostics.Count}, " +
                $"Patterns={result.PatternCount}, Validations={result.ValidationCount}");
            foreach (var diagnostic in result.Diagnostics) {
                results.AppendLine($"  Diagnostic {diagnostic.Severity}: {diagnostic.Code}");
            }
            foreach (var next in result.NextActions) {
                var action = string.IsNullOrWhiteSpace(result.ContractDigest)
                    ? next : next.Replace(result.ContractDigest, "<digest>", StringComparison.Ordinal);
                results.AppendLine($"  Next: {action}");
            }
        }

        /// <summary>
        /// Appends a stable exception summary for an expected service contract failure.
        /// </summary>
        private static async Task AppendServiceExceptionSummary(
            StringBuilder results,
            string label,
            Func<Task> action)
        {
            results.Append($"# {label}\n");
            try {
                await action();
                results.Append("Result: success\n");
            }
            catch (Exception ex) when (ex is InvalidOperationException
                or ArgumentException
                or FileNotFoundException
                or InvalidDataException
                or UnauthorizedAccessException) {
                results.Append($"Exception: {ex.GetType().Name}\n");
                if (ex is TransformReviewRequestException reviewRequest) {
                    results.Append($"Code: {reviewRequest.Code}\n");
                }
                else if (ex is TransformReviewConflictException reviewConflict) {
                    results.Append($"Code: {reviewConflict.Code}\n");
                }
                results.Append($"Message: {FormatServiceText(ex.Message)}\n");
            }
        }

        /// <summary>
        /// Formats multi-line text for stable one-line service contract digests.
        /// </summary>
        private static string FormatServiceText(string text) =>
            string.IsNullOrWhiteSpace(text)
                ? "none"
                : RegexUtils.WhitespaceRegexPattern().Replace(text.Trim(), " ");

        /// <summary>
        /// Appends a stable digest summary of projected and raw validation evidence rows.
        /// </summary>
        private static void AppendValidationEvidenceSummary(
            StringBuilder results,
            string label,
            Transform transform,
            TransformTarget target)
        {
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var snapshot = database.LoadTargetExecutionSnapshot(transform, target.Id);
            results.AppendLine($"# {label}");
            results.AppendLine($"SourceRevision={snapshot.State.SourceRevision}");
            results.AppendLine($"ProjectionCount={snapshot.ValidationResults.Count}");
            foreach (var validation in snapshot.ValidationResults.OrderBy(row => row.ValidationId ?? row.Command, StringComparer.OrdinalIgnoreCase)) {
                results.AppendLine(
                    $"  Projection {validation.ValidationId ?? "none"}: SourceRevision={validation.SourceRevision}, Pass={validation.Pass?.ToString() ?? "none"}, Status={validation.Status ?? "null"}, Passed={validation.Passed}, Exit={validation.ExitCode?.ToString() ?? "none"}, Match={validation.MatchMethod ?? "null"}, Command={FormatServiceText(validation.Command)}");
            }
            using var connection = new SqliteConnection($"Data Source={transform.DatabaseFilePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT validation_id,
                    status,
                    exit_code,
                    match_method,
                    capture_source,
                    pass,
                    source_revision,
                    actual_command
                FROM validations
                WHERE target_id = $target_id COLLATE NOCASE
                ORDER BY created_at, observation_id;
                """;
            command.Parameters.AddWithValue("$target_id", target.Id);
            using var reader = command.ExecuteReader();
            var any = false;
            while (reader.Read()) {
                any = true;
                results.AppendLine(
                    $"  Raw {ReadNullableString(reader, 0) ?? "none"}: Status={reader.GetString(1)}, Exit={ReadNullableInt(reader, 2)}, Match={reader.GetString(3)}, Source={reader.GetString(4)}, Pass={ReadNullableInt(reader, 5)}, SourceRevision={ReadNullableInt(reader, 6)}, Command={FormatServiceText(ReadNullableString(reader, 7))}");
            }
            if (!any) {
                results.AppendLine("  Raw none");
            }
        }

        /// <summary>
        /// Normalizes evidence paths so digest output is stable across temporary workspaces.
        /// </summary>
        private static string NormalizeEvidencePath(string path, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(path)) {
                return "null";
            }
            var normalizedPath = PathUtils.Normalize(path);
            var normalizedRoot = PathUtils.Normalize(workspaceRoot);
            if (PathUtils.IsUnderDirectory(normalizedPath, normalizedRoot)) {
                return PathUtils.NormalizePathToUnixStyle(Path.GetRelativePath(normalizedRoot, normalizedPath));
            }
            return PathUtils.NormalizePathToUnixStyle(normalizedPath);
        }

        /// <summary>
        /// Normalizes event text so temporary workspace paths are stable in digests.
        /// </summary>
        private static string NormalizeEventText(string text, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(text)) {
                return "null";
            }
            var normalizedRoot = PathUtils.NormalizePathToUnixStyle(PathUtils.Normalize(workspaceRoot));
            return PathUtils.NormalizePathToUnixStyle(text).Replace(normalizedRoot, "<workspace>");
        }

        /// <summary>
        /// Formats tool event attributes into stable digest text.
        /// </summary>
        private static string FormatToolEventAttributes(string attributesJson, string workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(attributesJson)) {
                return "null";
            }
            using var document = JsonDocument.Parse(attributesJson);
            var root = document.RootElement;
            var parts = new List<string>();
            AppendStringAttribute(parts, root, "toolName");
            AppendStringAttribute(parts, root, "toolFamily");
            AppendStringAttribute(parts, root, "parserSource");
            AppendStringAttribute(parts, root, "confidence");
            AppendNumberAttribute(parts, root, "parsedFileCount");
            AppendNumberAttribute(parts, root, "ordinal");
            AppendStringAttribute(parts, root, "operation");
            AppendPathAttribute(parts, root, "originalPath", workspaceRoot);
            AppendPathAttribute(parts, root, "path", workspaceRoot);
            AppendPathAttribute(parts, root, "absolutePath", workspaceRoot);
            AppendStringAttribute(parts, root, "reason");
            AppendNumberAttribute(parts, root, "sizeBytes");
            AppendNumberAttribute(parts, root, "limitBytes");
            AppendBooleanAttribute(parts, root, "isInTargetScope");
            AppendNumberAttribute(parts, root, "commandLength");
            AppendStringAttribute(parts, root, "commandSummary");
            return string.Join(", ", parts);
        }

        /// <summary>
        /// Appends a string attribute when it is present in an event attribute object.
        /// </summary>
        private static void AppendStringAttribute(List<string> parts, JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String) {
                parts.Add($"{name}={value.GetString()}");
            }
        }

        /// <summary>
        /// Appends a path-like attribute with workspace normalization.
        /// </summary>
        private static void AppendPathAttribute(List<string> parts, JsonElement root, string name, string workspaceRoot)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind is not JsonValueKind.String) {
                return;
            }
            var text = value.GetString();
            if (string.IsNullOrWhiteSpace(text)) {
                parts.Add($"{name}=null");
                return;
            }
            parts.Add($"{name}={NormalizeMaybeRelativePath(text, workspaceRoot)}");
        }

        /// <summary>
        /// Appends a numeric attribute when it is present in an event attribute object.
        /// </summary>
        private static void AppendNumberAttribute(List<string> parts, JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Number) {
                parts.Add($"{name}={value.GetInt32()}");
            }
        }

        /// <summary>
        /// Appends a boolean attribute when it is present in an event attribute object.
        /// </summary>
        private static void AppendBooleanAttribute(List<string> parts, JsonElement root, string name)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False) {
                parts.Add($"{name}={value.GetBoolean()}");
            }
        }

        /// <summary>
        /// Normalizes either an absolute workspace path or an already-relative path.
        /// </summary>
        private static string NormalizeMaybeRelativePath(string path, string workspaceRoot) =>
            PathUtils.IsAbsolute(path)
                ? NormalizeEvidencePath(path, workspaceRoot)
                : PathUtils.NormalizePathToUnixStyle(path);

        /// <summary>
        /// Reads a nullable string from a SQLite result row.
        /// </summary>
        private static string ReadNullableString(SqliteDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

        /// <summary>
        /// Reads a nullable integer from a SQLite result row as stable digest text.
        /// </summary>
        private static string ReadNullableInt(SqliteDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? "null" : reader.GetInt32(ordinal).ToString();

        /// <summary>
        /// Counts rows in one SQLite table.
        /// </summary>
        private static long CountRows(SqliteConnection connection, string table)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            return (long)command.ExecuteScalar();
        }

        /// <summary>
        /// Clones a prepared transform fixture for engine simulation tests.
        /// </summary>
        private TransformTestFixture CreateEngineFixture(
            bool nestedWorkspace = false,
            bool externalState = false)
        {
            var definition = (nestedWorkspace, externalState) switch {
                (false, false) => TransformFixtureCatalog.EngineWorkspace,
                (true, false) => TransformFixtureCatalog.EngineNestedWorkspace,
                (false, true) => TransformFixtureCatalog.EngineExternalState,
                (true, true) => TransformFixtureCatalog.EngineNestedExternalState
            };
            return AcquireTransformFixture(definition);
        }

        /// <summary>
        /// Clones the event sink fixture.
        /// </summary>
        private TransformTestFixture CreateEventSinkFixture() =>
            AcquireTransformFixture(TransformFixtureCatalog.EventSink);

        /// <summary>
        /// Clones the evidence review fixture.
        /// </summary>
        private TransformTestFixture CreateEvidenceReviewFixture() =>
            AcquireTransformFixture(TransformFixtureCatalog.EvidenceReview);

        /// <summary>
        /// Clones the execution fixture.
        /// </summary>
        private TransformTestFixture CreateExecutionFixture() =>
            AcquireTransformFixture(TransformFixtureCatalog.Execution);

        /// <summary>
        /// Clones the queue projection fixture.
        /// </summary>
        private TransformTestFixture CreateQueueFixture() =>
            AcquireTransformFixture(TransformFixtureCatalog.Queue);

        /// <summary>
        /// Creates a three-target service fixture definition.
        /// </summary>
        private static TransformFixtureDefinition CreateServiceFixtureDefinition(
            Action<string> buildSeed) =>
            new(
                TransformFixtureSeed.Create(buildSeed),
                "workspace",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    ["alpha-api"] = Path.Combine("workspace", "alpha-api"),
                    ["beta-worker"] = Path.Combine("workspace", "beta-worker"),
                    ["gamma-api"] = Path.Combine("workspace", "gamma-api")
                },
                Settings.ArtifactDirectoryPath,
                "alpha-api",
                TargetCatalog.DefaultFileName);

        /// <summary>
        /// Creates one lazily prepared service-contract fixture variant.
        /// </summary>
        private static TransformFixtureDefinition CreateServiceContractFixtureDefinition(
            bool includeBlockedProject) =>
            CreateServiceFixtureDefinition(seedRoot =>
                BuildServiceContractFixtureSeed(seedRoot, includeBlockedProject)) with {
                    RelocatePersistedPaths = true
                };

        /// <summary>
        /// Builds and configures one service-contract fixture seed variant.
        /// </summary>
        private static void BuildServiceContractFixtureSeed(
            string seedRoot,
            bool includeBlockedProject)
        {
            var workspace = BuildTransformServiceWorkspace(
                seedRoot,
                targetCount: 3,
                completedSecondaryTargets: true);
            var transform = CreateServiceContractTransform(workspace);
            ConfigureServiceContractFixtureVariant(transform, includeBlockedProject);
        }

        /// <summary>
        /// Applies the blocked or unblocked state to a shared service-contract seed.
        /// </summary>
        private static void ConfigureServiceContractFixtureVariant(
            Transform transform,
            bool includeBlockedProject)
        {
            ConfigureServiceContractProject(
                transform.GetTarget("alpha-api"),
                "alpha.cs",
                includeBlockedProject ? ExecutionDecisionKind.Blocked : ExecutionDecisionKind.Done,
                includeBlockedProject ? "Need package mapping details." : "Execution drained cleanly.",
                includeBlockedProject ? ["package-map"] : [],
                validationPassed: false,
                validationSummary: "1 failed validation");
            ConfigureServiceContractProject(
                transform.GetTarget("beta-worker"),
                "beta.cs",
                ExecutionDecisionKind.Done,
                "Execution drained cleanly.",
                [],
                validationPassed: true,
                validationSummary: "All validations passed");
            ConfigureServiceContractProject(
                transform.GetTarget("gamma-api"),
                "gamma.cs",
                ExecutionDecisionKind.Done,
                "Execution drained cleanly.",
                [],
                validationPassed: true,
                validationSummary: "All validations passed");
        }

        /// <summary>
        /// Builds the queue-service fixture seed.
        /// </summary>
        private static void BuildQueueServiceFixtureSeed(string seedRoot)
        {
            var workspace = BuildTransformServiceWorkspace(
                seedRoot,
                targetCount: 3,
                completedSecondaryTargets: false);
            CreateQueueServiceTransform(workspace);
        }

        /// <summary>
        /// Creates one shared engine fixture definition.
        /// </summary>
        private static TransformFixtureDefinition CreateEngineFixtureDefinition(
            bool nestedWorkspace,
            bool externalState)
        {
            var repositoryRelativePath = externalState ? "repo" : string.Empty;
            var targetRelativePath = nestedWorkspace
                ? Path.Combine(repositoryRelativePath, "target")
                : repositoryRelativePath;
            var stateRootRelativePath = externalState
                ? Path.Combine("state", ".compose", "compose")
                : targetRelativePath;
            return new TransformFixtureDefinition(
                TransformFixtureSeed.Create(seedRoot =>
                    BuildEngineFixtureSeed(seedRoot, nestedWorkspace, externalState)),
                repositoryRelativePath,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    ["default"] = targetRelativePath
                },
                stateRootRelativePath,
                "default");
        }

        /// <summary>
        /// Builds one process-local engine fixture seed.
        /// </summary>
        private static void BuildEngineFixtureSeed(
            string seedRoot,
            bool nestedWorkspace,
            bool externalState)
        {
            var repositoryDirectory = externalState
                ? Path.Combine(seedRoot, "repo")
                : seedRoot;
            Directory.CreateDirectory(repositoryDirectory);
            RunGit(repositoryDirectory, "init");
            var targetDirectory = nestedWorkspace
                ? Path.Combine(repositoryDirectory, "target")
                : repositoryDirectory;
            Directory.CreateDirectory(targetDirectory);
            FileUtils.WriteFile(
                Path.Combine(targetDirectory, "file1.cs"),
                "public class A { public void OldMethod() { } }\n");
            FileUtils.WriteFile(
                Path.Combine(targetDirectory, "file2.cs"),
                "public class B { public void OldMethod() { } }\n");
            CommitAll(repositoryDirectory);
            if (nestedWorkspace) {
                var unrelatedDirectory = Path.Combine(repositoryDirectory, "unrelated");
                Directory.CreateDirectory(unrelatedDirectory);
                FileUtils.WriteFile(Path.Combine(unrelatedDirectory, "dirty.txt"), "unrelated change\n");
            }
            var stateRoot = externalState
                ? Path.Combine(seedRoot, "state", ".compose", "compose")
                : targetDirectory;
            CreateContractTransform(
                "Replace OldMethod with NewMethod.",
                stateRoot,
                new TargetCatalog {
                    Targets = [
                        new TargetEntry {
                            Id = "default",
                            LocalPath = targetDirectory
                        }
                    ]
                },
                workspaceRoot: repositoryDirectory);
        }

        /// <summary>
        /// Creates a single-target fixture definition.
        /// </summary>
        private static TransformFixtureDefinition CreateSingleTargetFixtureDefinition(
            string instructions,
            string targetId,
            string fileName,
            string fileText) =>
            new(
                TransformFixtureSeed.Create(seedRoot =>
                    BuildSingleTargetTransformSeed(
                        seedRoot,
                        instructions,
                        targetId,
                        fileName,
                        fileText)),
                "workspace",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    [targetId] = Path.Combine("workspace", targetId)
                },
                "state",
                targetId);

        /// <summary>
        /// Builds the flat execution fixture seed.
        /// </summary>
        private static void BuildExecutionFixtureSeed(string seedRoot)
        {
            var workspaceDirectory = Path.Combine(seedRoot, "workspace");
            Directory.CreateDirectory(workspaceDirectory);
            FileUtils.WriteFile(Path.Combine(workspaceDirectory, "file1.cs"), "public class A { public void OldMethod() { } }\n");
            FileUtils.WriteFile(Path.Combine(workspaceDirectory, "file2.cs"), "public class B { public void OldMethod() { } }\n");
            CreateContractTransform(
                "Replace OldMethod with NewMethod.",
                Path.Combine(seedRoot, "state"),
                new TargetCatalog {
                    Targets = [
                        new TargetEntry {
                            Id = "default",
                            LocalPath = workspaceDirectory
                        }
                    ]
                },
                workspaceRoot: workspaceDirectory);
        }

        /// <summary>
        /// Builds the queue projection fixture seed.
        /// </summary>
        private static void BuildQueueFixtureSeed(string seedRoot)
        {
            var workspaceDirectory = Path.Combine(seedRoot, "workspace");
            var alphaDirectory = Path.Combine(workspaceDirectory, "alpha-api");
            var betaDirectory = Path.Combine(workspaceDirectory, "beta-worker");
            var gammaDirectory = Path.Combine(workspaceDirectory, "gamma-api");
            Directory.CreateDirectory(alphaDirectory);
            Directory.CreateDirectory(betaDirectory);
            Directory.CreateDirectory(gammaDirectory);
            FileUtils.WriteFile(Path.Combine(alphaDirectory, "alpha.cs"), "public class Alpha { void M() { OldCall(); } }\n");
            FileUtils.WriteFile(Path.Combine(betaDirectory, "beta.cs"), "public class Beta { void M() { OldCall(); } }\n");
            FileUtils.WriteFile(Path.Combine(gammaDirectory, "gamma.cs"), "public class Gamma { void M() { OldCall(); } }\n");
            var transform = CreateContractTransform(
                "Replace OldCall with NewCall through coordinated queue.",
                Path.Combine(seedRoot, "state"),
                new TargetCatalog {
                    Targets = [
                        new TargetEntry {
                            Id = "alpha-api",
                            LocalPath = alphaDirectory,
                            Labels = ["canary"]
                        },
                        new TargetEntry {
                            Id = "beta-worker",
                            LocalPath = betaDirectory,
                            Labels = ["canary"]
                        },
                        new TargetEntry {
                            Id = "gamma-api",
                            LocalPath = gammaDirectory
                        }
                    ]
                });
            transform.Name = "queue-contract";
            transform.Status = TransformLifecycleStatus.Ready;
            transform.SaveTransformPatterns([
                RegexPattern(
                    "old-call",
                    "Replace OldCall invocations",
                    "Replace OldCall() with NewCall().",
                    "OldCall();",
                    "NewCall();",
                    @"OldCall\s*\(")
            ]);
            transform.SaveTransformContract(transform.LoadTransformContract() with {
                Validations = [
                    new TransformContractValidation {
                        Id = "build",
                        Description = "Builds the service contract workspace.",
                        Command = "dotnet build"
                    }
                ],
                Requirements = [
                    new TransformContractRequirement {
                        Id = "old-calls-replaced",
                        Description = "OldCall invocations are replaced with NewCall."
                    }
                ]
            });
            transform.SaveRootState();
        }

        /// <summary>
        /// Clones and relocates one process-local fixture definition.
        /// </summary>
        private TransformTestFixture CloneTransformFixture(TransformFixtureDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition, nameof(definition));
            var fixtureRoot = CopyTransformFixtureSeedRoot(definition.Seed);
            var workspaceDirectory = Path.Combine(fixtureRoot, definition.WorkspaceRelativePath);
            var targetDirectories = definition.TargetRelativePaths.ToDictionary(
                entry => entry.Key,
                entry => Path.Combine(fixtureRoot, entry.Value),
                StringComparer.OrdinalIgnoreCase);
            var stateRoot = Path.Combine(fixtureRoot, definition.StateRootRelativePath);
            var targetCatalogPath = RelocateTargetCatalog(
                fixtureRoot,
                definition,
                targetDirectories);
            var seedCopy = Transform.LoadLastEdited(stateRoot)
                ?? throw new InvalidDataException("Transform fixture seed did not contain a transform.");
            RelocateTransformFixtureTargets(
                seedCopy.StateDirectory,
                workspaceDirectory,
                definition.Seed.SeedRoot,
                fixtureRoot,
                definition.RelocatePersistedPaths,
                [.. targetDirectories.Select(entry => (entry.Key, entry.Value))]);
            var transform = Transform.Load(seedCopy.StateDirectory);
            return new TransformTestFixture(
                fixtureRoot,
                workspaceDirectory,
                stateRoot,
                targetCatalogPath,
                targetDirectories,
                definition.PrimaryTargetId,
                transform);
        }

        /// <summary>
        /// Rewrites one cloned target catalog to private target paths.
        /// </summary>
        private static string RelocateTargetCatalog(
            string fixtureRoot,
            TransformFixtureDefinition definition,
            IReadOnlyDictionary<string, string> targetDirectories)
        {
            if (string.IsNullOrWhiteSpace(definition.TargetCatalogRelativePath)) return null;
            var targetCatalogPath = Path.Combine(fixtureRoot, definition.TargetCatalogRelativePath);
            var catalog = JsonSerializer.Deserialize<TargetCatalog>(
                FileUtils.ReadFile(targetCatalogPath),
                Settings.DefaultSerializerOptions)
                ?? throw new InvalidDataException("Transform fixture target catalog is invalid.");
            catalog = catalog with {
                Targets = [
                    .. catalog.Targets.Select(entry => entry with {
                        LocalPath = targetDirectories[entry.Id],
                        Project = RelocateTargetProjectPath(
                            entry.Project,
                            Path.Combine(definition.Seed.SeedRoot, definition.TargetRelativePaths[entry.Id]),
                            targetDirectories[entry.Id])
                    })
                ]
            };
            FileUtils.WriteFile(
                targetCatalogPath,
                JsonSerializer.Serialize(catalog, Settings.DefaultSerializerOptions));
            return targetCatalogPath;
        }

        /// <summary>
        /// Relocates authored target paths into the private scenario workspace.
        /// </summary>
        private static TargetCatalog RelocateTargetCatalog(
            TargetCatalog catalog,
            string workspaceDirectory) =>
            catalog with {
                Targets = [
                    .. catalog.Targets.Select(target => target with {
                        LocalPath = RelocateTargetPath(
                            target.LocalPath,
                            workspaceDirectory)
                    })
                ]
            };

        /// <summary>
        /// Resolves one authored target path within the private scenario workspace.
        /// </summary>
        private static string RelocateTargetPath(
            string localPath,
            string workspaceDirectory)
        {
            var normalized = PathUtils.NormalizePathToUnixStyle(
                localPath?.Trim() ?? string.Empty);
            var hasDrivePrefix = normalized.Length >= 2
                && char.IsAsciiLetter(normalized[0])
                && normalized[1] == ':';
            if (normalized.Length == 0
                || Path.IsPathRooted(localPath)
                || Path.IsPathRooted(normalized)
                || normalized[0] == '/'
                || hasDrivePrefix
                || normalized.Split('/').Any(segment => segment == "..")) {
                throw new InvalidDataException(
                    $"Target catalog contains unsafe local path `{localPath}`.");
            }
            var workspaceRoot = Path.GetFullPath(workspaceDirectory);
            var relocated = Path.GetFullPath(Path.Combine(
                workspaceRoot,
                normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathUtils.IsUnderDirectory(relocated, workspaceRoot)) {
                throw new InvalidDataException(
                    $"Target catalog path `{localPath}` resolves outside the scenario workspace.");
            }
            return relocated;
        }

        /// <summary>
        /// Relocates an optional target project path.
        /// </summary>
        private static string RelocateTargetProjectPath(
            string projectPath,
            string seedTargetDirectory,
            string targetDirectory)
        {
            if (string.IsNullOrWhiteSpace(projectPath)
                || !PathUtils.IsUnderDirectory(projectPath, seedTargetDirectory)) {
                return projectPath;
            }
            return Path.Combine(
                targetDirectory,
                Path.GetRelativePath(seedTargetDirectory, projectPath));
        }

        /// <summary>
        /// Commits the current test repository contents so Git status reports only later edits.
        /// </summary>
        private static void CommitAll(string repoDir)
        {
            RunGit(repoDir, "add -A");
            RunGit(repoDir, "-c user.email=compose-tests@example.com -c user.name=ComposeTests commit -m baseline");
        }

        /// <summary>
        /// Runs a Git command in a test repository and fails fast on errors.
        /// </summary>
        private static void RunGit(string repoDir, string arguments)
        {
            using var measurement = TestRunDiagnostics.MeasureProcess("git");
            using var process = Process.Start(new ProcessStartInfo("git", arguments) {
                WorkingDirectory = repoDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("Could not start git.");
            process.WaitForExit();
            if (process.ExitCode != 0) {
                throw new InvalidOperationException(process.StandardError.ReadToEnd());
            }
        }

        /// <summary>
        /// Creates a shell permission request with an explicit write-redirection flag.
        /// </summary>
        private static PermissionRequestShell CreateShellPermissionRequest(string command, params string[] commandIdentifiers) =>
            CreateShellPermissionRequest(command, command?.Contains('>') == true, commandIdentifiers);

        /// <summary>
        /// Creates a shell permission request with command identifiers marked ambiguous.
        /// </summary>
        private static PermissionRequestShell CreateShellPermissionRequest(
            string command,
            bool hasWriteFileRedirection,
            params string[] commandIdentifiers) =>
            new() {
                CanOfferSessionApproval = false,
                FullCommandText = command,
                Commands = [.. commandIdentifiers.Select(identifier => new PermissionRequestShellCommand {
                    Identifier = identifier,
                    ReadOnly = false
                })],
                HasWriteFileRedirection = hasWriteFileRedirection,
                Intention = "Test shell command",
                PossiblePaths = [],
                PossibleUrls = []
            };

        /// <summary>
        /// Replaces the transform contract validations for execution-state tests.
        /// </summary>
        private static void SetContractValidations(
            TransformTarget target,
            params TransformContractValidation[] validations)
        {
            var root = target.Root ?? throw new InvalidOperationException("Project root is required.");
            root.SaveTransformContract(root.LoadTransformContract() with {
                Validations = [.. validations]
            });
        }

        /// <summary>
        /// Seeds a clean terminal execution state that should be considered completed.
        /// </summary>
        private static void SeedCompletedExecutionState(TransformTarget target, string filePath)
        {
            SetContractValidations(target, new TransformContractValidation {
                Id = "build",
                Description = "Builds the target workspace.",
                Command = "dotnet build"
            });
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Execution finished: Modified 1 file.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 1, DateTimeKind.Utc),
                hadChanges: false,
                passSummary: "Validation passed: dotnet build",
                hadValidation: true,
                validationResults: [
                new TransformValidationResult {
                    ValidationId = "build",
                    Name = "dotnet build",
                    ContractCommand = "dotnet build",
                    Command = "dotnet build",
                    Passed = true,
                    ExitCode = 0,
                    Output = "Build succeeded."
                }
            ]);
            SetExecutionTaskTimeline(
                target,
                startedAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                completedAt: new DateTime(2025, 1, 1, 0, 0, 1, DateTimeKind.Utc));
            SetDecisionKind(target, ExecutionDecisionKind.Done, "Execution drained cleanly.");
        }

        /// <summary>
        /// Seeds a completed-looking execution state where validation is now stale because more edits happened afterward.
        /// </summary>
        private static void SeedStaleValidationExecutionState(TransformTarget target, string filePath)
        {
            SeedCompletedExecutionState(target, filePath);
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 2, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Execution finished: Applied follow-up changes.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
        }

        /// <summary>
        /// Seeds a terminal execution state whose progress is fully drained but still has failed validations.
        /// </summary>
        private static void SeedFailedValidationExecutionState(TransformTarget target, string filePath)
        {
            SetContractValidations(target, new TransformContractValidation {
                Id = "build",
                Description = "Builds the target workspace after failed validation.",
                Command = "dotnet build"
            });
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Execution finished: Modified 1 file.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 1, DateTimeKind.Utc),
                hadChanges: false,
                passSummary: "Validation failed: dotnet build",
                hadValidation: true,
                validationResults: [
                new TransformValidationResult {
                    ValidationId = "build",
                    Name = "dotnet build",
                    ContractCommand = "dotnet build",
                    Command = "dotnet build",
                    Passed = false,
                    ExitCode = 1,
                    Output = "Build failed."
                }
            ]);
            SetExecutionTaskTimeline(
                target,
                startedAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                completedAt: new DateTime(2025, 1, 1, 0, 0, 1, DateTimeKind.Utc));
            SetDecisionKind(target, ExecutionDecisionKind.Resume, "Execution can resume to address validation failures.");
        }

        /// <summary>
        /// Seeds a state where validation is the next required agent pass.
        /// </summary>
        private static void SeedPendingValidationExecutionState(TransformTarget target, string filePath)
        {
            SetContractValidations(target, new TransformContractValidation {
                Id = "build",
                Description = "Builds the target workspace after pending edits.",
                Command = "dotnet build"
            });
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Execution finished: Modified 1 file.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
            SetDecisionKind(target, ExecutionDecisionKind.Resume, "Run validation before declaring completion.");
        }

        /// <summary>
        /// Seeds a state where execution is blocked waiting for input.
        /// </summary>
        private static void SeedBlockedExecutionState(TransformTarget target, string filePath)
        {
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Needs review: Need package mapping details.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
            SetExecutionTaskTimeline(
                target,
                startedAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                completedAt: null);
            SetDecisionKind(target, ExecutionDecisionKind.Blocked, "Need package mapping details.", ["package-map"]);
        }

        /// <summary>
        /// Seeds a state where execution can resume autonomous follow-up queue.
        /// </summary>
        private static void SeedResumeExecutionState(TransformTarget target, string filePath)
        {
            RecordTargetPass(
                target,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                hadChanges: true,
                passSummary: "Execution finished: Modified 1 file.",
                changedFiles: [new FileTransform(filePath, FileChangeKind.Modified)]);
            SetExecutionTaskTimeline(
                target,
                startedAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                completedAt: null);
            SetDecisionKind(target, ExecutionDecisionKind.Resume, "Execution can resume from persisted state.");
        }

        /// <summary>
        /// Records one compact observed execution pass in the target snapshot.
        /// </summary>
        private static void RecordTargetPass(
            TransformTarget target,
            DateTime observedAt,
            bool hadChanges,
            string passSummary,
            bool hadValidation = false,
            IReadOnlyList<FileTransform> changedFiles = null,
            IReadOnlyList<TransformValidationResult> validationResults = null)
        {
            var database = TransformDatabase.Open(target.Root.DatabaseFilePath);
            database.RecordTargetPass(
                target.Root,
                target,
                new TargetPassUpdate {
                    ObservedAt = observedAt,
                    ChangedFiles = changedFiles ?? [],
                    HadChanges = hadChanges,
                    PassSummary = passSummary
                });
            if (hadValidation && validationResults is { Count: > 0 }) {
                foreach (var result in validationResults) {
                    database.RecordValidationObservation(
                        target.Root,
                        target,
                        new TransformValidationObservation {
                            TargetId = target.Id,
                            ValidationId = result.ValidationId,
                            Name = result.Name ?? result.ValidationId,
                            ContractCommand = result.ContractCommand,
                            ActualCommand = result.Command ?? result.ContractCommand ?? "validation",
                            NormalizedCommand = result.Command ?? result.ContractCommand,
                            WorkingDirectory = target.WorkspaceDirectory,
                            MatchMethod = "exact",
                            Status = result.Passed ? "passed" : "failed",
                            ExitCode = result.ExitCode,
                            StartedAt = observedAt,
                            CompletedAt = observedAt,
                            DurationMs = 0,
                            Output = result.Output,
                            CaptureSource = "test"
                        });
                }
            }
        }

        /// <summary>
        /// Loads the current DB-backed execution snapshot for a test target.
        /// </summary>
        private static TargetExecutionSnapshot LoadTargetExecutionSnapshot(TransformTarget target) =>
            TransformDatabase.Open(target.Root.DatabaseFilePath)
                .LoadTargetExecutionSnapshot(target.Root, target.Id);

        /// <summary>
        /// Sets target execution timeline timestamps through the DB layer.
        /// </summary>
        private static void SetExecutionTaskTimeline(
            TransformTarget target,
            DateTime? startedAt = null,
            DateTime? completedAt = null)
        {
            TransformDatabase.Open(target.Root.DatabaseFilePath).SetExecutionTaskTimeline(
                target.Root,
                target,
                startedAt,
                completedAt);
        }

        /// <summary>
        /// Sets a target decision through the DB layer.
        /// </summary>
        private static void SetDecisionKind(
            TransformTarget target,
            ExecutionDecisionKind? decision,
            string reason,
            IEnumerable<string> tags = null)
        {
            TransformDatabase.Open(target.Root.DatabaseFilePath).SetDecisionKind(
                target.Root,
                target,
                new TargetExecutionDecisionUpdate {
                    Decision = decision,
                    Reason = reason,
                    Tags = StringUtils.ToKebabCase(tags)
                });
        }

        /// <summary>
        /// Builds the canonical internal file-evidence model from authored scenario JSON.
        /// </summary>
        private static TransformFileEvidenceCapture DeserializeAuthoredFileEvidenceCapture(
            MarkdownScenarioCase testCase,
            string inputName)
        {
            using var document = JsonDocument.Parse(testCase.RequireInput(inputName).Text);
            return BuildAuthoredFileEvidenceCapture(document.RootElement);
        }

        /// <summary>
        /// Builds the canonical internal file-evidence model from authored JSON.
        /// </summary>
        private static TransformFileEvidenceCapture BuildAuthoredFileEvidenceCapture(
            JsonElement element)
        {
            var defaults = new TransformFileEvidenceCapture();
            return defaults with {
                IterationId = GetOptionalInt64(element, "iterationId"),
                TargetId = GetOptionalString(element, "targetId"),
                Pass = GetOptionalInt32(element, "pass"),
                CaptureId = GetOptionalString(element, "captureId"),
                ExecutionRevision = GetOptionalInt32(element, "executionRevision") ?? 0,
                EventSequence = GetOptionalInt64(element, "eventSequence"),
                Source = GetOptionalString(element, "source") ?? defaults.Source,
                Status = GetOptionalString(element, "status") ?? defaults.Status,
                RequestedMode = GetOptionalString(element, "requestedMode"),
                ActualMode = GetOptionalString(element, "actualMode"),
                BaseBranch = GetOptionalString(element, "baseBranch"),
                ChangedFileCount = GetOptionalInt32(element, "changedFileCount") ?? 0,
                BaselineChangeCount = GetOptionalInt32(element, "baselineChangeCount") ?? 0,
                FinalChangeCount = GetOptionalInt32(element, "finalChangeCount") ?? 0,
                PreexistingUnchangedCount =
                    GetOptionalInt32(element, "preexistingUnchangedCount") ?? 0,
                HookProjectedFileCount =
                    GetOptionalInt32(element, "hookProjectedFileCount") ?? 0,
                WorkspaceDiffMissedHookFileCount =
                    GetOptionalInt32(element, "workspaceDiffMissedHookFileCount") ?? 0,
                SynthesizedDiffCount =
                    GetOptionalInt32(element, "synthesizedDiffCount") ?? 0,
                SkippedSnapshotCount =
                    GetOptionalInt32(element, "skippedSnapshotCount") ?? 0,
                UnchangedHookFileCount =
                    GetOptionalInt32(element, "unchangedHookFileCount") ?? 0,
                WorkspaceJson = GetOptionalString(element, "workspaceJson"),
                ErrorCode = GetOptionalString(element, "errorCode"),
                ErrorMessage = GetOptionalString(element, "errorMessage"),
                CapturedAt = GetOptionalDateTime(element, "capturedAt") ?? defaults.CapturedAt,
                Changes = element.TryGetProperty("changes", out var changes)
                    ? [.. changes.EnumerateArray().Select(BuildAuthoredFileEvidenceChange)]
                    : []
            };
        }

        /// <summary>
        /// Builds one canonical internal changed-file evidence row from authored JSON.
        /// </summary>
        private static TransformFileEvidenceChange BuildAuthoredFileEvidenceChange(
            JsonElement element)
        {
            var defaults = new TransformFileEvidenceChange();
            var changeType = GetOptionalString(element, "changeType");
            return defaults with {
                Ordinal = GetOptionalInt32(element, "ordinal") ?? 0,
                Path = GetOptionalString(element, "path"),
                OldPath = GetOptionalString(element, "oldPath"),
                ChangeType = string.IsNullOrWhiteSpace(changeType)
                    ? defaults.ChangeType
                    : Enum.Parse<FileChangeKind>(changeType, ignoreCase: true),
                Diff = GetOptionalString(element, "diff"),
                DiffDigest = GetOptionalString(element, "diffDigest"),
                HunksJson = GetOptionalString(element, "hunksJson"),
                AddedLineCount = GetOptionalInt32(element, "addedLineCount") ?? 0,
                DeletedLineCount = GetOptionalInt32(element, "deletedLineCount") ?? 0,
                FileSha256 = GetOptionalString(element, "fileSha256"),
                FileSize = GetOptionalInt64(element, "fileSize"),
                Language = GetOptionalString(element, "language"),
                Extension = GetOptionalString(element, "extension"),
                EvidenceStatus = GetOptionalString(element, "evidenceStatus"),
                ReasonCode = GetOptionalString(element, "reasonCode"),
                AttributesJson = GetOptionalString(element, "attributesJson")
            };
        }

        /// <summary>
        /// Reads an optional string property from authored JSON.
        /// </summary>
        private static string GetOptionalString(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var value)
            && value.ValueKind is JsonValueKind.String
                ? value.GetString()
                : null;

        /// <summary>
        /// Reads an optional 32-bit integer property from authored JSON.
        /// </summary>
        private static int? GetOptionalInt32(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var value)
            && value.ValueKind is JsonValueKind.Number
                ? value.GetInt32()
                : null;

        /// <summary>
        /// Reads an optional 64-bit integer property from authored JSON.
        /// </summary>
        private static long? GetOptionalInt64(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var value)
            && value.ValueKind is JsonValueKind.Number
                ? value.GetInt64()
                : null;

        /// <summary>
        /// Reads an optional round-trip timestamp property from authored JSON.
        /// </summary>
        private static DateTime? GetOptionalDateTime(
            JsonElement element,
            string propertyName) =>
            element.TryGetProperty(propertyName, out var value)
            && value.ValueKind is JsonValueKind.String
                ? DateTime.Parse(
                    value.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind)
                : null;

        /// <summary>
        /// Appends the current execution decision contract for digest comparison.
        /// </summary>
        private static void AppendDecisionKindSummary(StringBuilder results, string label, TransformTarget target)
        {
            var snapshot = LoadTargetExecutionSnapshot(target);
            results.AppendLine($"{label}:");
            results.AppendLine($"  Decision: {snapshot.State.DecisionKind?.ToString() ?? "none"}");
            results.AppendLine($"  Outcome: {snapshot.State.DecisionOutcome.TrimToNull() ?? "none"}");
            results.AppendLine($"  Tags: {FormatExecutionTags(snapshot.State.DecisionTags)}");
            results.AppendLine($"  InactiveStatus: {snapshot.TargetStatus.ToBackgroundTaskStatus()}");
            results.AppendLine($"  InactiveDescription: {GetInactiveTaskDescription(snapshot) ?? "none"}");
        }

        /// <summary>
        /// Formats decision issue tags for stable digest output.
        /// </summary>
        private static string FormatExecutionTags(IEnumerable<string> tags)
        {
            var normalized = StringUtils.ToKebabCase(tags);
            return normalized.Count == 0
                ? "none"
                : string.Join(", ", normalized.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Creates an empty workspace diff snapshot for transform-test baselines.
        /// </summary>
        private static WorkspaceDiffResult CreateEmptyWorkspaceDiff() =>
            new() {
                RequestedMode = WorkspaceDiffMode.Unstaged.ToString(),
                Mode = WorkspaceDiffMode.Unstaged.ToString(),
                BaseBranch = "main",
                Changes = []
            };

        /// <summary>
        /// Creates a deterministic workspace diff row for transform tests.
        /// </summary>
        private static WorkspaceDiffFileChange CreateWorkspaceDiffChange(
            string path,
            string oldLine,
            string newLine,
            string changeType = "modified",
            string oldPath = null) =>
            new() {
                Path = path,
                OldPath = oldPath,
                ChangeType = changeType,
                Diff = CreateWorkspaceDiff(path, oldPath, oldLine, newLine, changeType)
            };

        /// <summary>
        /// Creates a compact unified diff whose line counts match the requested change type.
        /// </summary>
        private static string CreateWorkspaceDiff(
            string path,
            string oldPath,
            string oldLine,
            string newLine,
            string changeType)
        {
            if (string.Equals(changeType, "added", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "created", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "new", StringComparison.OrdinalIgnoreCase)) {
                return $"diff --git a/{path} b/{path}\n--- /dev/null\n+++ b/{path}\n@@ -0,0 +1 @@\n+{newLine}\n";
            }
            if (string.Equals(changeType, "deleted", StringComparison.OrdinalIgnoreCase)
                || string.Equals(changeType, "removed", StringComparison.OrdinalIgnoreCase)) {
                return $"diff --git a/{path} b/{path}\n--- a/{path}\n+++ /dev/null\n@@ -1 +0,0 @@\n-{oldLine}\n";
            }
            var leftPath = oldPath ?? path;
            return $"diff --git a/{leftPath} b/{path}\n--- a/{leftPath}\n+++ b/{path}\n@@ -1 +1 @@\n-{oldLine}\n+{newLine}\n";
        }

        /// <summary>
        /// Creates a regex-backed pattern for tests.
        /// </summary>
        private static ChangePattern RegexPattern(
            string id,
            string title,
            string description,
            string fromExample,
            string toExample,
            string pattern,
            string kind = ChangePatternForm.Regex,
            List<string> fileGlobs = null)
        {
            return new ChangePattern {
                Id = id,
                Title = title,
                Description = description,
                Globs = fileGlobs,
                PatternRole = ChangePattern.RoleExpectedPattern,
                Operation = string.IsNullOrWhiteSpace(toExample)
                    ? ChangePattern.DeleteOperation
                    : ChangePattern.ReplaceOperation,
                Find = new ChangePatternForm {
                    Kind = kind,
                    Pattern = pattern,
                    Example = fromExample
                },
                Ensure = string.IsNullOrWhiteSpace(toExample)
                    ? null
                    : new ChangePatternForm {
                        Kind = ChangePatternForm.Exact,
                        Pattern = toExample,
                    }
            };
        }

        /// <summary>
        /// Builds the inactive task description from a DB-backed execution snapshot.
        /// </summary>
        private static string GetInactiveTaskDescription(TargetExecutionSnapshot snapshot)
        {
            if (snapshot.State.DecisionKind is ExecutionDecisionKind.Blocked) {
                var tags = StringUtils.ToKebabCase(snapshot.State.DecisionTags);
                if (tags.Count == 0) {
                    return "Waiting for input";
                }
                var label = HumanizeIssueTag(tags[0]);
                return tags.Count == 1
                    ? $"Waiting for {label}"
                    : $"Waiting for {label} +{tags.Count - 1}";
            }
            return snapshot.State.DecisionOutcome.TrimToNull()
                ?? snapshot.State.LastPassSummary
                ?? snapshot.State.LastValidationSummary;
        }

        /// <summary>
        /// Converts a canonical issue tag into a short user-facing phrase.
        /// </summary>
        private static string HumanizeIssueTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) {
                return "input";
            }
            static string formatWord(string word) => word.ToLowerInvariant() switch {
                "api" => "API",
                "cli" => "CLI",
                "http" => "HTTP",
                "https" => "HTTPS",
                "id" => "ID",
                "json" => "JSON",
                "nuget" => "NuGet",
                "sdk" => "SDK",
                "ui" => "UI",
                "url" => "URL",
                "xml" => "XML",
                _ => word.ToLowerInvariant()
            };
            return string.Join(' ', tag
                .Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(formatWord));
        }
    }
}
