////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_contract.cs
//
//  Abstract:
//      Contract authoring and page read model for the Compose dashboard.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.ChangeAnalysis;
using Compose.Targets;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// User-authored fields for creating a transform or editing its saved contract.
    /// </summary>
    internal sealed record TransformContractAuthoringRequest(
        string Goal, TransformContractAccess Access = null, TransformContractScope Scope = null, string WorkspaceDirectory = null,
        List<TransformContractRequirement> Requirements = null,
        List<TransformContractPattern> ExpectedPatterns = null,
        List<TransformContractForbiddenPattern> ForbiddenPatterns = null,
        List<TransformContractValidation> ValidationCommands = null,
        TransformContractExecution Execution = null,
        string ExpectedDigest = null,
        string Name = null);

    /// <summary>
    /// Identifies the workspace and transform receiving a confirmed contract.
    /// </summary>
    internal sealed record TransformContractAuthoringResult(string WorkspaceId, string TransformId);

    /// <summary>
    /// Supplies one expected or forbidden pattern for authoring validation.
    /// </summary>
    internal sealed record TransformReviewPatternRequest(
        TransformContractPattern Expected = null, TransformContractForbiddenPattern Forbidden = null);

    /// <summary>
    /// Supplies editor snippets and selections for read-only pattern highlighting.
    /// </summary>
    internal sealed record TransformReviewPatternPreviewRequest(
        string Before = "", string After = "",
        List<string> BeforePlaceholders = null, List<string> AfterPlaceholders = null,
        string BeforeSelection = null, string AfterSelection = null, List<string> Globs = null);

    /// <summary>
    /// Selects a workspace directory and optionally requests its child directories.
    /// </summary>
    internal sealed record TransformReviewWorkspaceRequest(string Directory, bool Browse = false);

    /// <summary>
    /// Selects a workspace catalog and optionally filters its targets.
    /// </summary>
    internal sealed record TransformReviewWorkspaceTargetsRequest(string Directory, string TargetSelector = null);

    /// <summary>
    /// Targets available before a review has a saved transform.
    /// </summary>
    internal sealed record TransformReviewWorkspaceTargets(
        bool ImplicitTarget, string TargetSelector, int AvailableTargetCount, IReadOnlyList<string> TargetIds);

    /// <summary>
    /// Selected workspace targets, pagination, and optional local-history search.
    /// </summary>
    internal sealed record TransformReviewCommitsRequest(
        string Directory, IReadOnlyList<string> SelectedTargetIds, int Offset = 0, int Limit = 25, string Search = null);

    /// <summary>
    /// A history page with up to two roots distinguishing single- from multi-repository selection.
    /// </summary>
    internal sealed record TransformReviewCommits(
        IReadOnlyList<string> Repositories, IReadOnlyList<GitCommitSummary> Commits, int Offset, int Limit, bool HasMore);

    /// <summary>
    /// A filtered history count bound to its resolved repository.
    /// </summary>
    internal sealed record TransformReviewCommitCount(IReadOnlyList<string> Repositories, long Count);

    /// <summary>
    /// Lists selectable capability names and discovery warnings for a workspace.
    /// </summary>
    internal sealed record TransformReviewCapabilities(
        IReadOnlyList<string> Skills,
        IReadOnlyList<string> Subagents,
        IReadOnlyList<string> McpServers,
        IReadOnlyList<string> Warnings);

    /// <summary>
    /// Describes a validated workspace and its optional directory listing.
    /// </summary>
    internal sealed record TransformReviewWorkspace(
        string WorkspaceDirectory,
        bool IsCurrentWorkspace,
        string ParentDirectory,
        IReadOnlyList<string> Directories);

    /// <summary>
    /// Saved contract detail for the dashboard Contract page.
    /// </summary>
    internal sealed record TransformDashboardContractDetail
    {
        /// <summary>
        /// Operation name for JSON responses.
        /// </summary>
        public string Operation { get; init; } = "contract";

        /// <summary>
        /// Stable transform id.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence observed by this read.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Most recent snapshot used by an operation.
        /// </summary>
        public int? LastUsedRevision { get; init; }

        /// <summary>
        /// Saved contract content digest.
        /// </summary>
        public string Digest { get; init; }

        /// <summary>
        /// Persisted workspace used to prefill contract authoring.
        /// </summary>
        public string WorkspaceDirectory { get; init; }

        /// <summary>
        /// Whether the current queues allow dashboard editing.
        /// </summary>
        public bool CanEdit { get; init; }

        /// <summary>
        /// Saved transform contract.
        /// </summary>
        public TransformContract Contract { get; init; }

        /// <summary>
        /// Persisted structural analysis for the contract's pattern definitions.
        /// </summary>
        public IReadOnlyList<ChangePatternDefinitionAnalysis> PatternDefinitionAnalyses { get; init; } = [];

        /// <summary>
        /// Latest issue captures, when present.
        /// </summary>
        public IReadOnlyList<TransformIssueCapture> IssueCaptures { get; init; } = [];

        /// <summary>
        /// Derived contract summary.
        /// </summary>
        public TransformDashboardContractSummary Summary { get; init; }

        /// <summary>
        /// Discoverability of contract-authorized skills, subagents, and MCP servers.
        /// </summary>
        public TransformDashboardContractExecutionCapabilities ExecutionCapabilities { get; init; }
    }

    /// <summary>
    /// Compact contract summary for visual presentation.
    /// </summary>
    internal sealed record TransformDashboardContractSummary
    {
        /// <summary>
        /// Whether the contract declares issue imports.
        /// </summary>
        public bool HasIssues { get; init; }

        /// <summary>
        /// Number of requirements.
        /// </summary>
        public int RequirementCount { get; init; }

        /// <summary>
        /// Number of expected patterns.
        /// </summary>
        public int PatternCount { get; init; }

        /// <summary>
        /// Number of validation commands.
        /// </summary>
        public int ValidationCount { get; init; }
    }

    /// <summary>
    /// Contract-authorized capabilities joined with current host discovery.
    /// </summary>
    internal sealed record TransformDashboardContractExecutionCapabilities
    {
        public IReadOnlyList<TransformDashboardContractExecutionCapability> Skills { get; init; } = [];
        public IReadOnlyList<TransformDashboardContractExecutionCapability> Subagents { get; init; } = [];
        public IReadOnlyList<TransformDashboardContractExecutionCapability> McpServers { get; init; } = [];
        public bool DiscoverySucceeded { get; init; }
        public IReadOnlyList<string> DiscoveryErrors { get; init; } = [];
    }

    /// <summary>
    /// One contract-authorized host capability and its current discoverability.
    /// </summary>
    internal sealed record TransformDashboardContractExecutionCapability
    {
        public string Name { get; init; }
        public bool? Discoverable { get; init; }
    }

    /// <summary>
    /// Dashboard contract read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Previews snippet changes and placeholders without persisting a pattern.
        /// </summary>
        internal static ChangePatternDiffPreview PreviewReviewContractPattern(TransformReviewPatternPreviewRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var globs = ChangePatternRules.NormalizePatternGlobs("(preview)", request.Globs);
            var filePath = globs is { Count: > 0 } ? globs[0] : null;
            return ChangePatternDefinitionAnalyzer.PreviewChanges(
                request.Before ?? "", request.After ?? "", request.BeforePlaceholders, request.AfterPlaceholders,
                request.BeforeSelection, request.AfterSelection, filePath);
        }

        /// <summary>
        /// Checks one pattern against the shared contract authoring rules.
        /// </summary>
        internal static void ValidateReviewContractPattern(TransformReviewPatternRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if ((request.Expected is null) == (request.Forbidden is null)) {
                throw new ArgumentException("Specify one expected or forbidden pattern.", nameof(request));
            }
            request.Expected?.Normalize(1);
            request.Forbidden?.Normalize(1);
        }

        /// <summary>
        /// Supplies first-contract authoring defaults for an eligible completed, contract-free review.
        /// </summary>
        private static TransformContractAuthoringRequest GetReviewContractCreationDefaults(
            Transform transform, TransformDatabase database)
        {
            if (!CanCreateContractFromReview(transform, database)) return null;
            var context = database.LoadExistingChangeReviewContext(transform.Id, transform.QueueState.IterationId);
            return new TransformContractAuthoringRequest(
                context.Description, Scope: CreateReviewContractScope(transform),
                WorkspaceDirectory: transform.WorkspaceMetadata.WorkspaceRoot, Name: transform.Name);
        }

        /// <summary>
        /// Checks first-contract eligibility from persisted lifecycle state, independently of dashboard projections.
        /// </summary>
        private static bool CanCreateContractFromReview(Transform transform, TransformDatabase database) =>
            !TransformQueueStateSemantics.IsRunning(transform.QueueState)
            && transform.QueueState?.IterationId is long iterationId
            && database.LoadContractMetadataOrDefault() is null
            && database.ReviewSourceIterationAllowsDecisions(transform, iterationId);

        /// <summary>
        /// Preserves the reviewed file scope when authoring its first contract.
        /// </summary>
        private static TransformContractScope CreateReviewContractScope(Transform transform) =>
            new() {
                Authority = TransformScopeAuthority.Search,
                Include = [.. transform.FilterSettings.IncludedPatterns],
                Exclude = [.. transform.FilterSettings.ExcludedPatterns],
                IncludeNestedRepos = !transform.FilterSettings.ExcludeNestedRepos,
                IncludeTemp = !transform.FilterSettings.ExcludeTemp
            };

        /// <summary>
        /// Validates a selected workspace without changing or registering it.
        /// </summary>
        internal TransformReviewWorkspace ResolveReviewWorkspace(
            string idOrName, string directory, bool browse = false)
        {
            return ResolveContractWorkspace(directory, GetTransform(idOrName).WorkspaceMetadata.WorkspaceRoot, browse);
        }

        /// <summary>
        /// Validates and optionally browses a workspace without registering it.
        /// </summary>
        internal static TransformReviewWorkspace ResolveContractWorkspace(
            string directory, string originalDirectory = null, bool browse = false)
        {
            if (string.IsNullOrWhiteSpace(directory)) {
                throw new ArgumentException("Enter a workspace directory.", nameof(directory));
            }
            var expanded = PathUtils.ExpandHome(Environment.ExpandEnvironmentVariables(directory.Trim()));
            if (!Path.IsPathFullyQualified(expanded)) {
                throw new ArgumentException("Enter an absolute workspace directory.", nameof(directory));
            }
            var normalized = TransformDataPaths.CanonicalizeDirectory(expanded);
            if (!Directory.Exists(normalized)) {
                throw new ArgumentException($"Workspace directory `{normalized}` does not exist or is not accessible.", nameof(directory));
            }
            string[] directories = [];
            if (browse) {
                try {
                    directories = Directory.GetDirectories(normalized);
                    Array.Sort(directories, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    throw new ArgumentException($"Could not browse workspace directory: {ex.Message}", nameof(directory), ex);
                }
            }
            return new TransformReviewWorkspace(
                normalized,
                originalDirectory is not null
                    && string.Equals(normalized, TransformDataPaths.CanonicalizeDirectory(originalDirectory), PathUtils.PathStringComparison),
                Directory.GetParent(normalized)?.FullName,
                directories);
        }

        /// <summary>
        /// Discovers configured targets or the implicit repository without creating a saved review.
        /// </summary>
        internal static TransformReviewWorkspaceTargets GetReviewWorkspaceTargets(
            string directory, string dataRoot, string targetSelector = null)
        {
            var workspaceSettings = LoadReviewWorkspaceSettings(directory, dataRoot);
            var catalog = workspaceSettings.TargetCatalog;
            var selector = targetSelector?.Trim() ?? "all";
            IReadOnlyList<TargetEntry> targets;
            try {
                ArgumentException.ThrowIfNullOrWhiteSpace(selector);
                targets = TargetCatalogSelectors.Resolve(catalog, selector);
            }
            catch (FileNotFoundException) {
                targets = [];
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                throw new TransformReviewRequestException(
                    selector.StartsWith("regex:", StringComparison.OrdinalIgnoreCase)
                        ? TransformReviewErrorCodes.TargetSelectorInvalidRegex
                        : TransformReviewErrorCodes.TargetSelectorInvalid,
                    ex.Message, nameof(targetSelector));
            }
            return new TransformReviewWorkspaceTargets(
                catalog.IsImplicit, selector, catalog.Targets.Count,
                [.. targets.Select(target => target.Id)]);
        }

        /// <summary>
        /// Loads and validates the catalog used by review discovery and startup.
        /// </summary>
        private static Settings LoadReviewWorkspaceSettings(string directory, string dataRoot)
        {
            var workspace = ResolveContractWorkspace(directory);
            var workspaceSettings = LoadDashboardWorkspaceSettings(workspace.WorkspaceDirectory, dataRoot);
            TargetCatalog catalog;
            try {
                catalog = workspaceSettings.TargetCatalog;
            }
            catch (JsonException ex) {
                throw new ArgumentException($"Could not read {TargetCatalog.DefaultFileName}: {ex.Message}", ex);
            }
            if (catalog?.Targets is null || catalog.Targets.Any(target => target is null)) {
                throw new ArgumentException("The target catalog must contain a valid targets array.");
            }
            var validation = new TargetService(workspaceSettings).ValidateTargets();
            if (!validation.Valid) {
                throw new ArgumentException(string.Join(Environment.NewLine, validation.Diagnostics));
            }
            return workspaceSettings;
        }

        /// <summary>
        /// Resolves exact selected targets before discovery or review creation.
        /// </summary>
        internal static async Task<IReadOnlyList<string>> GetReviewWorkspaceRepositoriesAsync(
            string directory, string dataRoot, IReadOnlyList<string> targetIds,
            bool stopAtMultipleRepositories, CancellationToken cancellationToken)
        {
            if (targetIds is not { Count: > 0 }) {
                throw new ArgumentException("Select at least one target to start a review.");
            }
            var workspaceSettings = LoadReviewWorkspaceSettings(directory, dataRoot);
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in targetIds) {
                ArgumentException.ThrowIfNullOrWhiteSpace(id);
                selected.Add(id.Trim());
            }
            var paths = new List<string>();
            foreach (var target in workspaceSettings.TargetCatalog.Targets) {
                if (selected.Remove(target.Id)) {
                    paths.Add(TargetPathResolver.ResolveTargetLocalPath(target.LocalPath, workspaceSettings.WorkspaceDirectory));
                }
            }
            if (selected.Count > 0) {
                throw new ArgumentException($"Selected targets are no longer available: {string.Join(", ", selected)}. Reload the targets.");
            }
            return await GetExistingChangeRepositoriesAsync(paths, stopAtMultipleRepositories, cancellationToken);
        }

        /// <summary>
        /// Lists commits only when the exact target selection shares a repository.
        /// </summary>
        internal static async Task<TransformReviewCommits> GetReviewCommitsAsync(
            TransformReviewCommitsRequest request, string dataRoot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Offset < 0 || request.Limit is < 1 or > 1000) {
                throw new ArgumentException("Choose a nonnegative commit offset and between 1 and 1000 commits per page.");
            }
            var repositories = await GetReviewWorkspaceRepositoriesAsync(
                request.Directory, dataRoot, request.SelectedTargetIds, stopAtMultipleRepositories: true, cancellationToken);
            var page = repositories.Count == 1
                ? await GitUtils.GetCommitPageAsync(
                    repositories[0], request.Offset, request.Limit, request.Search, cancellationToken)
                : new GitCommitPage([], false);
            return new TransformReviewCommits(repositories, page.Commits, request.Offset, request.Limit, page.HasMore);
        }

        /// <summary>
        /// Counts matching local commits independently of page loading.
        /// </summary>
        internal static async Task<TransformReviewCommitCount> GetReviewCommitCountAsync(
            TransformReviewCommitsRequest request, string dataRoot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var repositories = await GetReviewWorkspaceRepositoriesAsync(
                request.Directory, dataRoot, request.SelectedTargetIds, stopAtMultipleRepositories: true, cancellationToken);
            if (repositories.Count != 1) {
                throw new ArgumentException("Select targets from one repository to count Git history.");
            }
            var count = await GitUtils.GetCommitCountAsync(repositories[0], request.Search, cancellationToken);
            return new TransformReviewCommitCount(repositories, count);
        }

        /// <summary>
        /// Creates a saved transform in the selected workspace without starting execution.
        /// </summary>
        internal static async Task<TransformContractAuthoringResult> CreateDashboardTransformAsync(
            TransformContractAuthoringRequest request, string dataRoot, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var workspace = ResolveContractWorkspace(request.WorkspaceDirectory);
            var workspaceSettings = LoadDashboardWorkspaceSettings(workspace.WorkspaceDirectory, dataRoot);
            var contract = CreateDashboardContract(
                request, request.Name ?? $"transform-{Guid.NewGuid().ToString("N")[^12..]}",
                request.Scope ?? new TransformContractScope { Authority = TransformScopeAuthority.Search });
            await ValidateDashboardContractExecutionAsync(contract, workspaceSettings, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var destination = new TransformService(workspaceSettings);
            var created = destination.CreateTransformFromContract(contract);
            return new TransformContractAuthoringResult(destination.workspaceMetadata.WorkspaceKey, created.TransformId);
        }

        /// <summary>
        /// Creates the first contract from a completed review, preserving the captured review evidence.
        /// </summary>
        internal async Task<TransformContractAuthoringResult> CreateDashboardContractFromReviewAsync(
            string idOrName, TransformContractAuthoringRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var transform = ReadTransformSnapshot(idOrName, (current, database) => {
                if (!CanCreateContractFromReview(current, database)) {
                    throw new InvalidOperationException("Contract creation requires a completed review without a contract.");
                }
                return current;
            });
            var workspace = ResolveContractWorkspace(
                request.WorkspaceDirectory ?? transform.WorkspaceMetadata.WorkspaceRoot,
                originalDirectory: transform.WorkspaceMetadata.WorkspaceRoot);
            var contract = CreateDashboardContract(
                request, request.Name ?? transform.Name, request.Scope ?? CreateReviewContractScope(transform));
            if (contract.Execution is not null) {
                await ValidateDashboardContractExecutionAsync(
                    contract, GetReviewWorkspaceSettings(workspace), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReadTransformSnapshot(transform.Id, CanCreateContractFromReview)) {
                    throw new InvalidOperationException(
                        "The review changed while checking capabilities. Reload the review before creating its contract.");
                }
            }
            if (!workspace.IsCurrentWorkspace) {
                return CreateDashboardTransformInWorkspace(workspace, contract with {
                    Name = request.Name is null ? $"transform-{Guid.NewGuid().ToString("N")[^12..]}" : contract.Name
                });
            }
            if (!string.Equals(contract.Name, transform.Name, StringComparison.OrdinalIgnoreCase)) {
                EnsureTransformNameAvailable(contract.Name);
                transform.Name = contract.Name;
            }
            TransformDatabase.Open(transform.DatabaseFilePath).SaveContract(transform, contract, createOnly: true);
            UpsertCatalogTransform(transform);
            return new TransformContractAuthoringResult(transform.WorkspaceMetadata.WorkspaceKey, transform.Id);
        }

        /// <summary>
        /// Edits an idle transform using its expected digest, or creates a copy in a different workspace.
        /// </summary>
        internal async Task<TransformContractAuthoringResult> EditDashboardTransformAsync(
            string idOrName, TransformContractAuthoringRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var transform = GetTransform(idOrName, useCurrentContract: true);
            var database = TransformDatabase.Open(transform.DatabaseFilePath);
            var original = transform.LoadTransformContract();
            database.VerifyContractDigest(request.ExpectedDigest, requireIdle: true);
            var workspace = ResolveContractWorkspace(
                request.WorkspaceDirectory ?? transform.WorkspaceMetadata.WorkspaceRoot,
                originalDirectory: transform.WorkspaceMetadata.WorkspaceRoot);
            var contract = CreateDashboardContract(
                request, request.Name ?? transform.Name, request.Scope ?? original.Scope, original);
            if (contract.Execution is not null) {
                await ValidateDashboardContractExecutionAsync(
                    contract, GetReviewWorkspaceSettings(workspace), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            database.VerifyContractDigest(request.ExpectedDigest, requireIdle: true);
            if (!workspace.IsCurrentWorkspace) {
                return CreateDashboardTransformInWorkspace(workspace, contract with {
                    Name = request.Name is null ? $"transform-{Guid.NewGuid().ToString("N")[^12..]}" : contract.Name
                });
            }
            ReviseTransformContract(transform.Id, contract, request.ExpectedDigest, requireIdle: true);
            return new TransformContractAuthoringResult(transform.WorkspaceMetadata.WorkspaceKey, transform.Id);
        }

        /// <summary>
        /// Creates a separate transform in the selected workspace while preserving data-root ownership.
        /// </summary>
        private TransformContractAuthoringResult CreateDashboardTransformInWorkspace(
            TransformReviewWorkspace workspace, TransformContract contract)
        {
            var destination = new TransformService(
                GetReviewWorkspaceSettings(workspace), stateDirectory: usesExplicitStateRoot ? sharedDataRoot : null);
            var created = destination.CreateTransformFromContract(contract);
            return new TransformContractAuthoringResult(destination.workspaceMetadata.WorkspaceKey, created.TransformId);
        }

        /// <summary>
        /// Builds and validates a contract from the dashboard's authored fields.
        /// </summary>
        private static TransformContract CreateDashboardContract(
            TransformContractAuthoringRequest request, string name, TransformContractScope scope,
            TransformContract original = null)
        {
            if (original is null && !scope.HasSearchAuthority) {
                throw new ArgumentException("Dashboard contract creation uses file scope, not issue imports.");
            }
            foreach (var requirement in request.Requirements ?? []) {
                if (requirement is null) {
                    throw new ArgumentException("Each requirement must have a description.", nameof(request));
                }
            }
            foreach (var pattern in request.ExpectedPatterns ?? []) {
                if (pattern is null) {
                    throw new ArgumentException("Each expected pattern must have a definition.", nameof(request));
                }
            }
            foreach (var pattern in request.ForbiddenPatterns ?? []) {
                if (pattern is null) {
                    throw new ArgumentException("Each forbidden pattern must have a definition.", nameof(request));
                }
            }
            foreach (var validation in request.ValidationCommands ?? []) {
                if (validation is null) {
                    throw new ArgumentException("Each validation must have a description and command.", nameof(request));
                }
            }
            return ((original ?? CreateContractSkeleton()) with {
                Name = name,
                Goal = request.Goal,
                Access = request.Access ?? original?.Access ?? new(),
                Scope = scope,
                Requirements = request.Requirements ?? [],
                ExpectedPatterns = request.ExpectedPatterns ?? [],
                ForbiddenPatterns = request.ForbiddenPatterns ?? [],
                Validations = request.ValidationCommands ?? [],
                Execution = request.Execution
            }).NormalizeAndValidate();
        }

        /// <summary>
        /// Checks selected execution capabilities against the destination workspace.
        /// </summary>
        private static async Task ValidateDashboardContractExecutionAsync(
            TransformContract contract, Settings workspaceSettings, CancellationToken cancellationToken)
        {
            if (contract.Execution is null) return;
            var discovery = await DiscoverContractCapabilitiesAsync(workspaceSettings, cancellationToken);
            var resolution = ResolveExecutionCapabilities(contract.Execution, discovery);
            if (resolution.Diagnostics.Count > 0) {
                throw new InvalidDataException(string.Join(" ", resolution.Diagnostics.Select(item => item.Message)));
            }
        }

        /// <summary>
        /// Lists selectable execution names without exposing host configurations or agent prompts.
        /// </summary>
        internal Task<TransformReviewCapabilities> GetReviewCapabilitiesAsync(
            string idOrName, string directory, CancellationToken cancellationToken = default)
        {
            var workspace = ResolveReviewWorkspace(idOrName, directory);
            return GetContractCapabilitiesAsync(GetReviewWorkspaceSettings(workspace), cancellationToken);
        }

        /// <summary>
        /// Discovers selectable capabilities using the selected workspace's settings.
        /// </summary>
        internal static Task<TransformReviewCapabilities> GetContractCapabilitiesAsync(
            string directory, string dataRoot, CancellationToken cancellationToken = default)
        {
            var workspace = ResolveContractWorkspace(directory);
            return GetContractCapabilitiesAsync(
                LoadDashboardWorkspaceSettings(workspace.WorkspaceDirectory, dataRoot), cancellationToken);
        }

        /// <summary>
        /// Filters discovered capabilities through the shared execution authorization rules.
        /// </summary>
        private static async Task<TransformReviewCapabilities> GetContractCapabilitiesAsync(
            Settings workspaceSettings, CancellationToken cancellationToken)
        {
            var discovery = await DiscoverContractCapabilitiesAsync(workspaceSettings, cancellationToken);
            var warnings = new HashSet<string>(discovery.DiscoveryErrors, StringComparer.Ordinal);
            // Retain uniquely invocable names and report unavailable selections.
            List<string> SelectableNames(
                IReadOnlyList<CopilotHostCapability> capabilities,
                Func<string, TransformContractExecution> select)
            {
                var names = new List<string>();
                foreach (var capability in capabilities.DistinctBy(item => item.InvocationName, StringComparer.OrdinalIgnoreCase)) {
                    var name = capability.InvocationName.Contains(':', StringComparison.Ordinal)
                        ? capability.InvocationName : capability.Name;
                    var resolution = ResolveExecutionCapabilities(select(name), discovery);
                    if (resolution.Diagnostics.Count == 0) {
                        names.Add(name);
                    }
                    foreach (var diagnostic in resolution.Diagnostics) warnings.Add(diagnostic.Message);
                }
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names;
            }
            var skills = SelectableNames(discovery.Skills, name => new() { Skills = [name] });
            var subagents = SelectableNames(discovery.Subagents, name => new() { Subagents = [name] });
            var servers = SelectableNames(discovery.McpServers, name => new() { McpServers = [name] });
            return new TransformReviewCapabilities(skills, subagents, servers, [.. warnings]);
        }

        /// <summary>
        /// Refreshes workspace capability discovery and reports incomplete discovery explicitly.
        /// </summary>
        private static async Task<CopilotHostCapabilitySnapshot> DiscoverContractCapabilitiesAsync(
            Settings workspaceSettings, CancellationToken cancellationToken)
        {
            var discovery = await CopilotHostCapabilityDiscovery.DiscoverAsync(
                workspaceSettings.WorkspaceDirectory, workspaceSettings.Copilot,
                refresh: true, cancellationToken: cancellationToken);
            if (!discovery.Succeeded) {
                throw new InvalidOperationException(
                    "Could not discover capabilities for the selected workspace. "
                    + string.Join(" ", discovery.DiscoveryErrors));
            }
            return discovery;
        }

        /// <summary>
        /// Reuses current settings or loads settings for the selected destination workspace.
        /// </summary>
        private Settings GetReviewWorkspaceSettings(TransformReviewWorkspace workspace)
        {
            if (workspace.IsCurrentWorkspace) return settings;
            return LoadDashboardWorkspaceSettings(workspace.WorkspaceDirectory, sharedDataRoot);
        }

        /// <summary>
        /// Loads workspace configuration while preserving the caller's data root.
        /// </summary>
        internal static Settings LoadDashboardWorkspaceSettings(string directory, string dataRoot)
        {
            var workspaceSettings = new Settings {
                WorkspaceDirectory = directory, DataRoot = dataRoot
            };
            workspaceSettings.Load();
            workspaceSettings.DataRoot = dataRoot;
            return workspaceSettings;
        }

        /// <summary>
        /// Loads the saved transform contract for dashboard visualization.
        /// </summary>
        internal TransformDashboardContractDetail GetTransformDashboardContract(string idOrName)
        {
            return ReadTransformContext(idOrName, (context, database) => {
                var contractMetadata = database.LoadContractMetadataOrDefault();
                var contract = contractMetadata is not null ? TransformContract.Parse(contractMetadata.Json) : null;
                IReadOnlyList<TransformIssueCapture> issueCaptures = contract?.Scope.HasIssueAuthority == true
                ? [.. database.LoadLatestScopeIssueCaptures(context.Id)
                    .Select(TransformIssueImportService.NormalizeCapture)]
                : [];
                var summary = new TransformDashboardContractSummary {
                    HasIssues = contract?.Scope.HasIssueAuthority == true,
                    RequirementCount = contract?.Requirements?.Count ?? 0,
                    PatternCount = (contract?.ExpectedPatterns?.Count ?? 0) + (contract?.ForbiddenPatterns?.Count ?? 0),
                    ValidationCount = contract?.Validations?.Count ?? 0
                };
                var patternDefinitionAnalyses = database.LoadPatternDefinitionAnalyses(
                    context.Id,
                    contract?.ToChangePatterns() ?? []);
                return new TransformDashboardContractDetail {
                    TransformId = context.Id,
                    TransformName = context.Name,
                    LastEventSequence = database.LoadLastEventSequence(context.Id),
                    LastUsedRevision = contractMetadata?.Revision,
                    Digest = contractMetadata?.Digest,
                    WorkspaceDirectory = database.LoadWorkspaceMetadata().WorkspaceRoot,
                    CanEdit = contract is not null && !TransformQueueStateSemantics.IsRunning(database.LoadQueueState(context.Id)),
                    Contract = contract,
                    IssueCaptures = issueCaptures,
                    Summary = summary,
                    PatternDefinitionAnalyses = patternDefinitionAnalyses
                };
            });
        }

        /// <summary>
        /// Loads the saved contract and joins execution allowlists with current host discovery.
        /// </summary>
        internal async Task<TransformDashboardContractDetail> GetTransformDashboardContractAsync(
            string idOrName,
            CancellationToken cancellationToken = default)
        {
            var detail = GetTransformDashboardContract(idOrName);
            var execution = detail.Contract?.Execution;
            if (execution is null) {
                return detail with {
                    ExecutionCapabilities = new TransformDashboardContractExecutionCapabilities()
                };
            }
            var discovery = await CopilotHostCapabilityDiscovery.DiscoverAsync(
                settings.WorkspaceDirectory,
                settings.Copilot,
                refresh: false,
                cancellationToken: cancellationToken);
            return detail with {
                ExecutionCapabilities = new TransformDashboardContractExecutionCapabilities {
                    Skills = ProjectExecutionCapabilities(execution.Skills, discovery.Skills, discovery.Succeeded),
                    Subagents = ProjectExecutionCapabilities(execution.Subagents, discovery.Subagents, discovery.Succeeded),
                    McpServers = ProjectExecutionCapabilities(execution.McpServers, discovery.McpServers, discovery.Succeeded),
                    DiscoverySucceeded = discovery.Succeeded,
                    DiscoveryErrors = discovery.DiscoveryErrors
                }
            };
        }

        /// <summary>
        /// Projects authorized names without claiming unavailable when discovery itself failed.
        /// </summary>
        internal static IReadOnlyList<TransformDashboardContractExecutionCapability> ProjectExecutionCapabilities(
            IEnumerable<string> names,
            IReadOnlyList<CopilotHostCapability> discovered,
            bool discoverySucceeded) =>
            [.. (names ?? []).Select(name => new TransformDashboardContractExecutionCapability {
                Name = name,
                Discoverable = discoverySucceeded
                    ? (discovered ?? []).Any(capability =>
                        string.Equals(capability.Name, name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(capability.InvocationName, name, StringComparison.OrdinalIgnoreCase))
                    : null
            })];

        /// <summary>
        /// Returns a changed-file copy with persisted regions, shapes, and normalized facts.
        /// </summary>
        private static TransformCurrentFileDiff AddPersistedDiffMetadata(
            TransformDatabase database,
            Transform transform,
            TransformCurrentFileDiff file)
        {
            if (file is null) return null;
            var patch = file.RawPatch.TrimToNull();
            var patchFile = patch is null
                ? null
                : UnifiedDiff.Parse(patch).SingleOrDefault();
            var diffStructure = patchFile is null
                ? null
                : database.LoadDiffStructure(
                    transform,
                    file.TargetId,
                    file.FilePath,
                    patchFile.Path);
            var changeFacts = database.LoadChangeFactsForFile(
                transform,
                file.TargetId,
                file.FilePath,
                patchFile?.Path);
            return file with {
                DiffStructure = diffStructure,
                ChangeFacts = changeFacts.Count == 0 ? null : changeFacts
            };
        }
    }
}
