////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_command.cs
//
//  Abstract:
//      Nested `compose transform` command group: one settings type and one leaf command per
//      verb (create, delete, explain, inspect, list, review, revise, run,
//      schema, trace). Small shared bases carry the genuinely common semantics (workspace/json,
//      transform id, target selectors, and durable event queries). Shared behavior lives on
//      TransformCommandSupport and TransformCommandBase; group help is generated from the command
//      tree with retained transform workflow guidance, and leaf help is generated from each
//      leaf's settings.
//

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.Transforms;
using Compose.Utils;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Compose.Logging.ConsoleRenderer;

namespace Compose.Cli
{
    /// <summary>
    /// A typed transform usage failure that carries an explicit error code and is routed as a
    /// non-retryable usage error by the shared transform command envelope.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformUsageException"/> class.
    /// </remarks>
    internal sealed class TransformUsageException(string code, string message, string suggestion = null) : Exception(message)
    {
        /// <summary>
        /// Stable machine-readable error code.
        /// </summary>
        public string Code { get; } = code;

        /// <summary>
        /// Optional remediation suggestion.
        /// </summary>
        public string Suggestion { get; } = suggestion;
    }

    /// <summary>
    /// Supplies a transform contract source path for shared contract reading.
    /// </summary>
    internal interface ITransformContractSource
    {
        /// <summary>
        /// Gets the JSON transform contract path, or - for stdin.
        /// </summary>
        string ContractFile { get; }

        /// <summary>
        /// Validates the contract source, requiring a stdin marker or an existing file path.
        /// </summary>
        CommandError ValidateContractSource()
        {
            var contractFile = ContractFile.TrimToNull();
            if (contractFile is null) {
                return new CommandError("missing_contract_file",
                    "`--contract-file <PATH|->` is required.",
                    "Pass a JSON contract file path, or `-` to read the contract from stdin.");
            }
            if (!string.Equals(contractFile, "-", StringComparison.Ordinal) && !File.Exists(contractFile)) {
                return new CommandError("contract_file_not_found",
                    $"Contract file `{contractFile}` does not exist.",
                    "Pass an existing JSON contract file path, or `-` to read the contract from stdin.");
            }
            return null;
        }
    }

    /// <summary>
    /// Common output options shared by every `compose transform` leaf command.
    /// </summary>
    internal abstract class TransformCommonSettings : CommandSettings
    {
        /// <summary>
        /// Emits JSON output.
        /// </summary>
        [CommandOption("--json")]
        [Description("Emit JSON output.")]
        [DefaultValue(false)]
        public bool Json { get; set; }
    }

    /// <summary>
    /// Adds the shared workspace option to transform leaf commands.
    /// </summary>
    internal abstract class TransformWorkspaceSettings : TransformCommonSettings
    {
        /// <summary>
        /// Workspace directory used to load Compose settings and transform state.
        /// </summary>
        [CommandOption("--workspace <DIR>")]
        [Description("Workspace directory. Defaults to the current directory.")]
        public DirectoryInfo Workspace { get; set; }

        /// <summary>
        /// Validates that an explicitly configured workspace directory exists.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (Workspace is not null && !Workspace.Exists) {
                return new CommandError("invalid_workspace",
                    $"Workspace directory `{Workspace.FullName}` does not exist.");
            }
            return base.Validate(logger);
        }
    }

    /// <summary>
    /// Adds the positional transform id to transform leaf commands.
    /// </summary>
    internal abstract class TransformIdSettings : TransformWorkspaceSettings
    {
        /// <summary>
        /// Positional transform id, id prefix, or name.
        /// </summary>
        [CommandArgument(0, "[TRANSFORM_ID_OR_NAME]")]
        [Description("Transform id, id prefix, or name.")]
        public string Transform { get; set; }
    }

    /// <summary>
    /// Model options shared by transform execution and existing-change analysis.
    /// </summary>
    internal abstract class TransformAgentSettings : TransformIdSettings
    {
        /// <summary>
        /// Copilot model override for this iteration.
        /// </summary>
        [CommandOption("--model <MODEL>")]
        [Description("Copilot model for this run or review. Overrides `" + Settings.DefaultFileName + "`; use `auto` for Copilot routing.")]
        public string Model { get; set; }

        /// <summary>
        /// Reasoning effort override for this iteration.
        /// </summary>
        [CommandOption("--reasoning-effort <EFFORT>")]
        [Description("Reasoning effort for this run or review: low, medium, high, xhigh, or default. Overrides `" + Settings.DefaultFileName + "`.")]
        public string ReasoningEffort { get; set; }

        /// <inheritdoc/>
        internal override CommandError Validate(ILogger logger)
        {
            if (!string.IsNullOrWhiteSpace(ReasoningEffort)
                && !TransformCommandSupport.IsDefaultReasoningEffort(ReasoningEffort)
                && !TransformCommandSupport.TryParseReasoningEffort(ReasoningEffort, out _)) {
                return new CommandError("invalid_reasoning_effort",
                    $"Unknown reasoning effort `{ReasoningEffort}`. Use low, medium, high, xhigh, or default.");
            }
            return base.Validate(logger);
        }
    }

    /// <summary>
    /// Adds the shared durable event query options to transform leaf commands.
    /// </summary>
    internal abstract class TransformEventQuerySettings : TransformIdSettings
    {
        /// <summary>
        /// Target id for target-scoped event queries.
        /// </summary>
        public abstract string Target { get; set; }

        /// <summary>
        /// Event iteration selector.
        /// </summary>
        public abstract string Iteration { get; set; }

        /// <summary>
        /// Exact numeric event iteration id filter.
        /// </summary>
        public abstract string IterationId { get; set; }

        /// <summary>
        /// Inspect section kind, or event kind/group for trace.
        /// </summary>
        [CommandOption("--kind <KIND>")]
        [Description("Inspect section kind, or event kind/group for `trace`.")]
        public string Kind { get; set; }

        /// <summary>
        /// Event category filter.
        /// </summary>
        [CommandOption("--category <CATEGORY>")]
        [Description("Event category for `trace`.")]
        public string Category { get; set; }

        /// <summary>
        /// Event severity filter.
        /// </summary>
        [CommandOption("--severity <SEVERITY>")]
        [Description("Event severity for `trace`: error, warning, warning+, info, info+, debug, or debug+.")]
        public string Severity { get; set; }

        /// <summary>
        /// Event search text.
        /// </summary>
        [CommandOption("--search <TEXT>")]
        [Description("Search text for `trace`.")]
        public string Search { get; set; }

        /// <summary>
        /// Event search text alias.
        /// </summary>
        [CommandOption("--query <TEXT>")]
        [Description("Search text alias for `trace`.")]
        public string Query { get; set; }

        /// <summary>
        /// Returns events after this durable event sequence.
        /// </summary>
        [CommandOption("--after-sequence <N>")]
        [Description("Return events after this durable event sequence.")]
        public long? AfterSequence { get; set; }

        /// <summary>
        /// Returns events before this durable event sequence.
        /// </summary>
        [CommandOption("--before-sequence <N>")]
        [Description("Return events before this durable event sequence.")]
        public long? BeforeSequence { get; set; }

        /// <summary>
        /// Maximum events to return.
        /// </summary>
        [CommandOption("--limit <N>")]
        [Description("Maximum events to return. The database clamps this to 1000.")]
        [DefaultValue(250)]
        public int Limit { get; set; } = 250;
    }

    /// <summary>
    /// Settings for `compose transform create`.
    /// </summary>
    internal sealed class TransformCreateSettings : TransformWorkspaceSettings, ITransformContractSource
    {
        /// <summary>
        /// JSON transform contract path, or - for stdin.
        /// </summary>
        [CommandOption("--contract-file <PATH>")]
        [Description("JSON transform contract for `create` or `revise`; use - for stdin.")]
        public string ContractFile { get; set; }

        /// <summary>
        /// Previews creation without writing transform files.
        /// </summary>
        [CommandOption("--dry-run")]
        [Description("Preview and validate side effects without writing transform files or running execution.")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        /// <inheritdoc/>
        internal override CommandError Validate(ILogger logger) =>
            base.Validate(logger) ?? ((ITransformContractSource)this).ValidateContractSource();
    }

    /// <summary>
    /// Settings for `compose transform delete`.
    /// </summary>
    internal sealed class TransformDeleteSettings : TransformIdSettings
    {
        /// <summary>
        /// Previews deletion without removing saved state.
        /// </summary>
        [CommandOption("--dry-run")]
        [Description("Preview and validate side effects without writing transform files or running execution.")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        /// <summary>
        /// Confirms the destructive delete.
        /// </summary>
        [CommandOption("--yes")]
        [Description("Confirm destructive or state-changing actions such as delete.")]
        [DefaultValue(false)]
        public bool Yes { get; set; }
    }

    /// <summary>
    /// Settings for `compose transform explain`.
    /// </summary>
    internal sealed class TransformExplainSettings : TransformIdSettings
    {
        /// <summary>
        /// Target id for target-scoped explanations.
        /// </summary>
        [CommandOption("--target <TARGET>")]
        [Description("Target id for target-scoped commands.")]
        public string Target { get; set; }

        /// <summary>
        /// Target selector for selector-scoped explanations.
        /// </summary>
        [CommandOption("--targets <SELECTOR>")]
        [Description("Target selector: all, name:<id>, label:<label>, status:<status[,status]>, regex:<pattern>.")]
        public string Targets { get; set; }

        /// <summary>
        /// Pattern id for pattern-scoped explanations.
        /// </summary>
        [CommandOption("--pattern <PATTERN_ID>")]
        [Description("Pattern id for pattern-scoped explanations.")]
        public string Pattern { get; set; }

        /// <summary>
        /// File path for explain diagnostics.
        /// </summary>
        [CommandOption("--file <PATH>")]
        [Description("File path for explain diagnostics.")]
        public string File { get; set; }
    }

    /// <summary>
    /// Settings for `compose transform inspect`.
    /// </summary>
    internal sealed class TransformInspectSettings : TransformIdSettings
    {
        /// <summary>
        /// Inspect section.
        /// </summary>
        [CommandOption("--section <SECTION>")]
        [Description("Evidence section: all, contract, targets, patterns, validations, or changes. Omit for lifecycle and readiness.")]
        public string Section { get; set; }

        /// <summary>
        /// Target id for target-scoped inspection.
        /// </summary>
        [CommandOption("--target <TARGET>")]
        [Description("Target id for target-scoped commands.")]
        public string Target { get; set; }

        /// <summary>
        /// Target selector for selector-scoped inspection.
        /// </summary>
        [CommandOption("--targets <SELECTOR>")]
        [Description("Target selector for inspection: all, name:<id>, label:<label>, status:<status[,status]>, regex:<pattern>.")]
        public string Targets { get; set; }

        /// <summary>
        /// Pattern id for pattern-scoped inspection.
        /// </summary>
        [CommandOption("--pattern <PATTERN_ID>")]
        [Description("Pattern id for pattern-scoped inspection.")]
        public string Pattern { get; set; }

        /// <summary>
        /// Validation id for validation-scoped inspection.
        /// </summary>
        [CommandOption("--validation <VALIDATION_ID>")]
        [Description("Validation id for validation-scoped inspection.")]
        public string Validation { get; set; }

        /// <summary>
        /// Shows grouped attention items.
        /// </summary>
        [CommandOption("--target-groups")]
        [Description("Show grouped attention items for `inspect`.")]
        [DefaultValue(false)]
        public bool TargetGroups { get; set; }

        /// <summary>
        /// Target-group evidence cluster detail.
        /// </summary>
        [CommandOption("--evidence-clusters <MODE>")]
        [Description("Target-group evidence cluster detail: compact or all. Defaults to compact.")]
        public string EvidenceClusters { get; set; }

        /// <summary>
        /// Maximum evidence clusters returned in compact mode.
        /// </summary>
        [CommandOption("--evidence-cluster-limit <N>")]
        [Description("Maximum evidence clusters returned in compact mode. Defaults to 8.")]
        public int EvidenceClusterLimit { get; set; }
    }

    /// <summary>
    /// Settings for `compose transform list`.
    /// </summary>
    internal sealed class TransformListSettings : TransformWorkspaceSettings
    {
    }

    /// <summary>
    /// Shared settings for `compose review` and `compose transform review`.
    /// </summary>
    internal sealed class TransformReviewSettings : TransformAgentSettings
    {
        /// <summary>
        /// Recaptures changes instead of reading saved review results.
        /// </summary>
        [CommandOption("--refresh")]
        [Description("Recapture changes and update the saved review. Requires an id; never edits source.")]
        public bool Refresh { get; set; }

        /// <summary>
        /// Optional baseline commit for the comparison.
        /// </summary>
        [CommandOption("--from <COMMIT>")]
        [Description("Comparison baseline. Defaults to HEAD for a new review.")]
        public string FromCommit { get; set; }

        /// <summary>
        /// Optional committed endpoint; omitted to include working-tree changes.
        /// </summary>
        [CommandOption("--to <COMMIT>")]
        [Description("Committed endpoint. Omit for the working tree, including staged, unstaged and untracked changes.")]
        public string ToCommit { get; set; }

        /// <summary>
        /// Optional transform name for a newly created review.
        /// </summary>
        [CommandOption("--name <NAME>")]
        [Description("Optional name for a new review. Normalized to kebab-case; cannot rename a saved review.")]
        public string Name { get; set; }

        /// <summary>
        /// Optional user-supplied intent for a review without a contract.
        /// </summary>
        [CommandOption("--description <TEXT>")]
        [Description("Optional intended changes and their purpose for a review without a contract.")]
        public string Description { get; set; }

        /// <summary>
        /// Target scope selected for new or refreshed analysis.
        /// </summary>
        [CommandOption("--targets <SELECTOR>")]
        [Description("Target selector when creating or refreshing a review.")]
        public string Targets { get; set; }

        /// <summary>
        /// Streams durable analysis events while review capture runs.
        /// </summary>
        [CommandOption("--events")]
        [Description("Stream analysis events on stderr when creating or refreshing a review. Requires --json.")]
        public bool Events { get; set; }

        /// <summary>
        /// Whether the command captures changes rather than reading saved results.
        /// </summary>
        internal bool AnalyzeChanges => string.IsNullOrWhiteSpace(Transform) || Refresh;

        /// <summary>
        /// Backend-issued review scope key.
        /// </summary>
        [CommandOption("--scope <REVIEW_SCOPE_KEY>")]
        [Description("Backend-issued review scope key.")]
        public string Scope { get; set; }

        /// <summary>
        /// Optional target filter for one finding read.
        /// </summary>
        [CommandOption("--target <TARGET_ID>")]
        [Description("Filter a finding scope read to one target id.")]
        public string Target { get; set; }

        /// <summary>
        /// One-based review detail page.
        /// </summary>
        [CommandOption("--page <N>")]
        [Description("Review detail page number. Defaults to 1.")]
        public int? Page { get; set; }

        /// <summary>
        /// Maximum review items returned per page.
        /// </summary>
        [CommandOption("--limit <N>")]
        [Description("Maximum review items per page. Defaults to 50.")]
        public int Limit
        {
            get => limit;
            set {
                limit = value;
                LimitSpecified = true;
            }
        }

        /// <summary>
        /// True when the caller explicitly supplied a review limit.
        /// </summary>
        internal bool LimitSpecified { get; private set; }

        /// <summary>
        /// Backing value for the requested review page size.
        /// </summary>
        private int limit = 50;

        /// <summary>
        /// Optional generic review traversal depth.
        /// </summary>
        [CommandOption("--expand-to <LEVEL>")]
        [Description("Expand through all paged children, or through exact leaf details: children or details.")]
        public string ExpandTo { get; set; }

        /// <summary>
        /// Includes recorded decisions and requested feedback.
        /// </summary>
        [CommandOption("--decisions")]
        [Description("Show recorded decisions and feedback, optionally under the exact selected scope.")]
        public bool Decisions { get; set; }

        /// <summary>
        /// Approves the selected review scope.
        /// </summary>
        [CommandOption("--approve")]
        [Description("Approve the selected change-group, change, or location review scope.")]
        public bool Approve { get; set; }

        /// <summary>
        /// Requests changes for the selected review scope.
        /// </summary>
        [CommandOption("--request-changes <FEEDBACK>")]
        [Description("Request changes for the exact selected scope, replacing any feedback saved for that item.")]
        public string RequestChanges { get; set; }

        /// <summary>
        /// Clears the recorded decision for the selected review scope.
        /// </summary>
        [CommandOption("--clear")]
        [Description("Clear only the exact selected review scope's recorded decision.")]
        public bool Clear { get; set; }

        /// <summary>
        /// Validates the review selector and action combination.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (Refresh && string.IsNullOrWhiteSpace(Transform)) {
                return new CommandError("review_refresh_requires_id", "`--refresh` requires a saved review id or name.");
            }
            if (!AnalyzeChanges && (FromCommit is not null || ToCommit is not null
                || Description is not null || Targets is not null || Events
                || Model is not null || ReasoningEffort is not null)) {
                return new CommandError("review_refresh_required",
                    "Analysis options on a saved review require `--refresh`. An id alone reads saved results.");
            }
            if (Name is not null) {
                if (!string.IsNullOrWhiteSpace(Transform)) {
                    return new CommandError("review_name_creation_only",
                        "`--name` is only supported when creating a new review. Saved reviews retain their name.");
                }
                if (string.IsNullOrWhiteSpace(Name)) {
                    return new CommandError("review_name_required",
                        "`--name` must not be empty when supplied.");
                }
            }
            if (AnalyzeChanges) {
                if (Scope is not null || Target is not null || Page is not null || LimitSpecified
                    || ExpandTo is not null || Decisions || Approve || RequestChanges is not null || Clear) {
                    return new CommandError("conflicting_review_actions",
                        "Creating or refreshing a review cannot be combined with inspection or decision options.");
                }
                if ((FromCommit is not null && string.IsNullOrWhiteSpace(FromCommit))
                    || (ToCommit is not null && string.IsNullOrWhiteSpace(ToCommit))) {
                    return new CommandError("review_commit_required", "`--from` and `--to` require non-empty commits.");
                }
                if (Description is not null && string.IsNullOrWhiteSpace(Description)) {
                    return new CommandError("review_description_required",
                        "`--description` must not be empty when supplied.");
                }
                return TransformCommandSupport.ValidateEventsRequireJson(Events, Json) ?? base.Validate(logger);
            }
            var actionCount = (Approve ? 1 : 0)
                + (RequestChanges is null ? 0 : 1)
                + (Clear ? 1 : 0);
            if (actionCount > 1) {
                return new CommandError("conflicting_review_actions",
                    "Use at most one of `--approve`, `--request-changes`, or `--clear`.");
            }
            var scopeKey = Scope.TrimToNull();
            if (actionCount > 0 && scopeKey is null) {
                return new CommandError("review_action_requires_scope",
                    "Review actions require `--scope <REVIEW_SCOPE_KEY>`.");
            }
            if (actionCount > 0 && Decisions) {
                return new CommandError("invalid_review_decision_query",
                    "`--decisions` cannot be combined with a review action.");
            }
            if (RequestChanges is not null && string.IsNullOrWhiteSpace(RequestChanges)) {
                return new CommandError("review_feedback_required",
                    "`--request-changes` requires non-empty feedback.");
            }
            var expansion = ExpandTo?.Trim().ToLowerInvariant();
            if (expansion is not null and not ("children" or "details")) {
                return new CommandError(
                    "invalid_review_expansion",
                    "`--expand-to` must be `children` or `details`.");
            }
            if (expansion is not null && (actionCount > 0 || Decisions)) {
                return new CommandError(
                    "invalid_review_expansion",
                    "`--expand-to` cannot be combined with review decisions or mutations.");
            }
            if (expansion is not null && Page is not null) {
                return new CommandError(
                    "invalid_review_expansion_page",
                    "`--page` cannot be combined with `--expand-to`; expansion traverses every child page.");
            }
            if (Page is <= 0) {
                return new CommandError("invalid_review_page", "`--page` must be greater than zero.");
            }
            if (Limit is < 1 or > 1000) {
                return new CommandError(
                    "invalid_review_limit",
                    "`--limit` must be between 1 and 1000.");
            }
            TransformReviewDecodedKey decoded = null;
            if (scopeKey is not null) {
                try {
                    decoded = TransformReviewKeys.Decode(scopeKey);
                }
                catch (Exception exception) when (exception is ArgumentException or FormatException) {
                    return new CommandError("invalid_review_scope",
                        $"Review scope key `{scopeKey}` is invalid.");
                }
            }
            var scopeKind = decoded?.Kind;
            var validationParent = scopeKind is TransformReviewKeys.ValidationKind
                or TransformReviewKeys.ValidationGroupKind;
            var validationScope = validationParent
                || scopeKind is TransformReviewKeys.ValidationTargetKind;
            var codeScope = scopeKind is TransformReviewKeys.GroupKind
                or TransformReviewKeys.ChangeKind
                or TransformReviewKeys.LocationKind;
            if (scopeKind is not null && !validationScope && !codeScope) {
                return new CommandError("invalid_review_scope",
                    $"Review scope kind `{scopeKind}` is not supported.");
            }
            if (Approve && validationScope) {
                return new CommandError("invalid_review_approval",
                    "Validation review scopes do not support `--approve`.");
            }
            if (!string.IsNullOrWhiteSpace(Target)
                && (!(validationParent || expansion is not null)
                    || actionCount > 0
                    || Decisions)) {
                return new CommandError("invalid_review_finding_options",
                    "`--target` applies to validation reads or generic review expansion.");
            }
            var pagingOptions = Page is not null || LimitSpecified && expansion is null;
            var pageableScope = validationParent || scopeKind is TransformReviewKeys.ChangeKind;
            if (pagingOptions && (!pageableScope || actionCount > 0 || Decisions)) {
                return new CommandError("invalid_review_paging_options",
                    "`--page` and `--limit` apply only to change, validation, and validation result-group reads.");
            }
            return base.Validate(logger);
        }
    }

    /// <summary>
    /// Settings for `compose transform revise`.
    /// </summary>
    internal sealed class TransformReviseSettings : TransformIdSettings, ITransformContractSource
    {
        /// <summary>
        /// Expected current contract digest for optimistic editing.
        /// </summary>
        [CommandOption("--expected-digest <SHA256>")]
        [Description("Expected current contract digest. Reload and reconcile if another edit has changed it.")]
        public string ExpectedDigest { get; set; }

        /// <summary>
        /// JSON transform contract path, or - for stdin.
        /// </summary>
        [CommandOption("--contract-file <PATH>")]
        [Description("JSON transform contract for `create` or `revise`; use - for stdin.")]
        public string ContractFile { get; set; }

        /// <summary>
        /// Previews revision without changing the saved transform.
        /// </summary>
        [CommandOption("--dry-run")]
        [Description("Preview and validate side effects without writing transform files or running execution.")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        /// <inheritdoc/>
        internal override CommandError Validate(ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(ExpectedDigest)) {
                return new CommandError("missing_expected_digest",
                    "`--expected-digest` is required.",
                    "Pass contractDigest from the current contract inspection.");
            }
            return base.Validate(logger) ?? ((ITransformContractSource)this).ValidateContractSource();
        }
    }

    /// <summary>
    /// Settings for `compose transform run`.
    /// </summary>
    internal sealed class TransformRunSettings : TransformAgentSettings
    {
        /// <summary>
        /// Target selector for this iteration.
        /// </summary>
        [CommandOption("--targets <SELECTOR>")]
        [Description("Target selector: all, name:<id>, label:<label>, status:<status[,status]>, regex:<pattern>.")]
        public string Targets { get; set; }

        /// <summary>
        /// Pattern id for a pattern-scoped iteration.
        /// </summary>
        [CommandOption("--pattern <PATTERN_ID>")]
        [Description("Pattern id for this iteration.")]
        public string Pattern { get; set; }

        /// <summary>
        /// Guidance for this run.
        /// </summary>
        [CommandOption("--guidance <TEXT>")]
        [Description("Guidance for this run. It may clarify, but never override, the saved contract.")]
        public string Guidance { get; set; }

        /// <summary>
        /// Accepts the current criteria as the contract for this iteration.
        /// </summary>
        [CommandOption("--accept-criteria")]
        [Description("Accept the current criteria as the contract for this iteration.")]
        [DefaultValue(false)]
        public bool AcceptCriteria { get; set; }

        /// <summary>
        /// Previews the iteration without invoking agents or editing files.
        /// </summary>
        [CommandOption("--dry-run")]
        [Description("Preview and validate side effects without writing transform files or running execution.")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        /// <summary>
        /// Parallel worker count for the iteration.
        /// </summary>
        [CommandOption("-p|--parallel <N>")]
        [Description("The number of parallel workers for transform iterations (0 = auto, 1 = sequential). Overrides `" + Settings.DefaultFileName + "`.")]
        public int ParallelDegree { get; set; } = -1;

        /// <summary>
        /// Consecutive no-progress decisions before resume is blocked.
        /// </summary>
        [CommandOption("--no-progress-limit <N>")]
        [Description("Consecutive no-progress decisions allowed before autonomous transform resume is blocked. Overrides `" + Settings.DefaultFileName + "`.")]
        public int? NoProgressLimit { get; set; }

        /// <summary>
        /// Per-iteration target pass ceiling before resume is blocked.
        /// </summary>
        [CommandOption("--pass-limit <N>")]
        [Description("Per-iteration target pass ceiling before autonomous transform resume is blocked. Overrides `" + Settings.DefaultFileName + "`.")]
        public int? PassLimit { get; set; }

        /// <summary>
        /// Streams durable transform events as JSONL on stderr while the iteration executes.
        /// </summary>
        /// <remarks>
        /// Presence-only live mirror of the durable <see cref="TransformEvent"/> records as they
        /// are persisted. Requires <c>--json</c> so events stream as JSONL on stderr while the
        /// final result prints as one JSON document on stdout.
        /// </remarks>
        [CommandOption("--events")]
        [Description("Stream durable transform events as JSONL on stderr while running. Requires --json.")]
        [DefaultValue(false)]
        public bool Events { get; set; }

        /// <summary>
        /// Persists compact transform events only.
        /// </summary>
        [CommandOption("--compact-events")]
        [Description("Persist compact transform events only. By default, run persists detailed local agent events.")]
        [DefaultValue(false)]
        public bool CompactEvents { get; set; }

        /// <summary>
        /// Validates iteration-scoped parallelism, limits, and reasoning effort.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            if (ParallelDegree < -1) {
                return new CommandError("invalid_parallel_degree", "Parallel degree must be 0 or greater.");
            }
            if (NoProgressLimit is <= 0) {
                return new CommandError("invalid_no_progress_limit", "No-progress limit must be greater than zero.");
            }
            if (PassLimit is <= 0) {
                return new CommandError("invalid_pass_limit", "Pass limit must be greater than zero.");
            }
            return TransformCommandSupport.ValidateEventsRequireJson(Events, Json) ?? base.Validate(logger);
        }
    }

    /// <summary>
    /// Settings for `compose transform schema`.
    /// </summary>
    internal sealed class TransformSchemaSettings : TransformCommonSettings
    {
    }

    /// <summary>
    /// Settings for `compose transform trace`.
    /// </summary>
    internal sealed class TransformTraceSettings : TransformEventQuerySettings
    {
        /// <summary>
        /// Target id for target-scoped event queries.
        /// </summary>
        [CommandOption("--target <TARGET>")]
        [Description("Target id for target-scoped commands.")]
        public override string Target { get; set; }

        /// <summary>
        /// Event iteration selector: latest or a numeric iteration id.
        /// </summary>
        [CommandOption("--iteration <ITERATION|latest>")]
        [Description("Event iteration selector: latest or an exact numeric iteration id.")]
        public override string Iteration { get; set; }

        /// <summary>
        /// Exact numeric event iteration id filter.
        /// </summary>
        [CommandOption("--iteration-id <N>")]
        [Description("Exact numeric event iteration id filter.")]
        public override string IterationId { get; set; }

        /// <summary>
        /// Trace export format.
        /// </summary>
        [CommandOption("--format <FORMAT>")]
        [Description("Trace format: jsonl for export or json for a window.")]
        public string Format { get; set; }

        /// <summary>
        /// Follows transform events until interrupted.
        /// </summary>
        [CommandOption("--follow")]
        [Description("Follow transform events for `trace` until interrupted.")]
        [DefaultValue(false)]
        public bool Follow { get; set; }

        /// <summary>
        /// Validates that only supported trace formats and follow combinations are requested.
        /// </summary>
        internal override CommandError Validate(ILogger logger)
        {
            var format = Format.TrimToNull()?.ToLowerInvariant();
            if (format is not null && format is not "json" and not "jsonl") {
                return new CommandError("invalid_trace_format",
                    "Only `--format jsonl` and `--format json` are supported.");
            }
            if (Follow && (Json || format == "json")) {
                // Follow streams many event windows; a JSON document mode would concatenate multiple
                // top-level JSON documents into one non-parseable stream.
                return new CommandError("json_follow_conflict",
                    "`--json --follow` and `--format json --follow` would concatenate multiple JSON documents.",
                    "Use `--format jsonl --follow` (without --json) to stream one event per line.");
            }
            if (Follow && BeforeSequence.HasValue) {
                // A bounded upper cursor is incompatible with unbounded forward follow.
                return new CommandError("before_sequence_follow_conflict",
                    "`--before-sequence` cannot be combined with `--follow`.",
                    "Drop `--before-sequence` to follow forward, or drop `--follow` to read a bounded window.");
            }
            return base.Validate(logger);
        }
    }

    /// <summary>
    /// Shared transform group behavior.
    /// </summary>
    internal static class TransformCommandSupport
    {
        /// <summary>
        /// Exit code used for command-line usage errors.
        /// </summary>
        internal const int UsageErrorExitCode = 2;

        /// <summary>
        /// Maximum evidence rollups to print in readable output.
        /// </summary>
        internal const int ReadableEvidenceRollupLimit = 5;

        /// <summary>
        /// Maximum evidence rollup signals to print in readable output.
        /// </summary>
        internal const int ReadableEvidenceRollupSignalLimit = 5;

        /// <summary>
        /// Indented JSON output options for transform command responses.
        /// </summary>
        internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            Converters = {
                new JsonStringEnumConverter()
            }
        };

        /// <summary>
        /// Single-line JSON output options for durable event export.
        /// </summary>
        internal static readonly JsonSerializerOptions JsonLineOptions = new(JsonOptions) {
            WriteIndented = false
        };

        /// <summary>
        /// Returns whether an invocation explicitly requests the SDK default reasoning effort.
        /// </summary>
        internal static bool IsDefaultReasoningEffort(string value) =>
            string.Equals(value?.Trim(), "default", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns a typed usage error when live event streaming is requested without <c>--json</c>.
        /// </summary>
        /// <remarks>
        /// Live streaming mirrors durable events as JSONL on stderr while the final result prints
        /// as one JSON document on stdout, so it is only meaningful in JSON mode.
        /// </remarks>
        internal static CommandError ValidateEventsRequireJson(bool events, bool json) =>
            events && !json
                ? new CommandError("events_require_json",
                    "`--events` requires `--json`.",
                    "Add `--json` to stream durable transform events as JSONL on stderr.")
                : null;

        /// <summary>
        /// Parses one supported reasoning effort CLI value.
        /// </summary>
        internal static ReasoningEffort ParseReasoningEffort(string value)
        {
            if (TryParseReasoningEffort(value, out var effort)) {
                return effort;
            }
            throw new ArgumentException($"Unknown reasoning effort `{value}`.", nameof(value));
        }

        /// <summary>
        /// Tries to parse one supported reasoning effort CLI value.
        /// </summary>
        internal static bool TryParseReasoningEffort(string value, out ReasoningEffort effort)
        {
            effort = value?.Trim().ToLowerInvariant() switch {
                "low" => ReasoningEffort.Low,
                "medium" => ReasoningEffort.Medium,
                "high" => ReasoningEffort.High,
                "xhigh" => ReasoningEffort.ExtraHigh,
                _ => default
            };
            return value?.Trim().ToLowerInvariant() is "low" or "medium" or "high" or "xhigh";
        }

        /// <summary>
        /// Loads a bounded durable event window for one transform.
        /// </summary>
        internal static TransformEventWindow LoadEventWindow(
            TransformService service,
            string transformId,
            TransformEventQuerySettings settings)
        {
            long? iterationId = null;
            var iterationIdValue = settings.IterationId.TrimToNull();
            var iterationSelector = settings.Iteration.TrimToNull();
            var selectorCount = new[] {
                iterationIdValue is not null,
                iterationSelector is not null
            }.Count(value => value);
            if (selectorCount > 1) {
                throw new ArgumentException("Specify only one iteration selector. Use either --iteration latest, --iteration N, or --iteration-id N.");
            }
            if (string.Equals(iterationIdValue, "current", StringComparison.OrdinalIgnoreCase)
                || string.Equals(iterationSelector, "current", StringComparison.OrdinalIgnoreCase)) {
                throw new ArgumentException("`current` is not an iteration id or selector. Use `--iteration latest` or an exact numeric iteration id such as `--iteration-id 7`.");
            }
            var latestWithoutIterations = false;
            if (iterationIdValue is not null && !TryParseIterationId(iterationIdValue, out iterationId)) {
                throw new ArgumentException("`--iteration-id` must be a positive integer. Use `--iteration-id 7` or `--iteration latest`.");
            }
            if (iterationSelector is not null) {
                if (string.Equals(iterationSelector, "latest", StringComparison.OrdinalIgnoreCase)) {
                    var latest = service.GetTransform(transformId).QueueState;
                    iterationId = latest?.IterationId;
                    latestWithoutIterations = iterationId is null;
                }
                else if (!TryParseIterationId(iterationSelector, out iterationId)) {
                    throw new ArgumentException("`--iteration` must be `latest` or a positive integer. Use `--iteration latest`, `--iteration 7`, or `--iteration-id 7`.");
                }
            }
            var query = new TransformEventQuery {
                AfterSequence = settings.AfterSequence,
                BeforeSequence = settings.BeforeSequence,
                Limit = settings.Limit,
                IterationId = iterationId,
                TargetId = settings.Target,
                Kind = settings.Kind,
                Category = settings.Category,
                Severity = settings.Severity,
                Search = settings.Search.TrimToNull() ?? settings.Query.TrimToNull()
            };
            if (latestWithoutIterations) {
                return new TransformEventWindow([], false, false);
            }
            return service.ListTransformEvents(transformId, query);
        }

        /// <summary>
        /// Writes one bounded event window as chronological JSONL.
        /// </summary>
        internal static void WriteEventWindowJsonLines(TransformEventWindow window)
        {
            foreach (var evt in window.Events.OrderBy(evt => evt.Sequence ?? 0)) {
                Console.Out.WriteLine(JsonSerializer.Serialize(evt, JsonLineOptions));
            }
        }

        /// <summary>
        /// Resolves the iteration id for trace follow mode.
        /// </summary>
        internal static long? TryResolveFollowIterationId(
            TransformService service,
            string transformId,
            TransformEventQuerySettings settings)
        {
            if (settings.IterationId.TrimToNull() is { } iterationIdValue && TryParseIterationId(iterationIdValue, out var iterationId)) {
                return iterationId;
            }
            if (settings.Iteration.TrimToNull() is { } iterationSelector) {
                if (string.Equals(iterationSelector, "latest", StringComparison.OrdinalIgnoreCase)) {
                    return service.GetTransform(transformId).QueueState?.IterationId;
                }
                if (TryParseIterationId(iterationSelector, out var parsedIterationId)) {
                    return parsedIterationId;
                }
            }
            return null;
        }

        /// <summary>
        /// Parses a positive numeric transform iteration id.
        /// </summary>
        internal static bool TryParseIterationId(string value, out long? iterationId)
        {
            iterationId = null;
            if (!long.TryParse(value?.Trim(), out var parsed) || parsed <= 0) {
                return false;
            }
            iterationId = parsed;
            return true;
        }

        /// <summary>
        /// Appends transform group help guidance sections after the generated group help.
        /// </summary>
        internal static void PrintGroupHelpGuidance()
        {
            Console.WriteLine();
            Console.WriteLine(Style("AGENT WORKFLOW:", Yellow));
            Console.WriteLine("    1. Inspect the repo and create transform.contract.json in memory.");
            Console.WriteLine("    2. Show a Markdown review view and ask for explicit user confirmation.");
            Console.WriteLine("    3. Validate without writing: compose transform create --contract-file - --dry-run --json");
            Console.WriteLine("    4. Save without running: compose transform create --contract-file - --json");
            Console.WriteLine("    5. Inspect readiness: compose transform inspect <id-or-name> --json");
            Console.WriteLine("    6. Preview execution: compose transform run <id-or-name> --targets <selector> --dry-run --json");
            Console.WriteLine("    7. Run only after confirmation: compose transform run <id-or-name> --targets <selector> --accept-criteria --json");
            Console.WriteLine("    8. Monitor execution: compose dashboard start --browser");
            Console.WriteLine("    9. Review the completed change set: compose transform review <id-or-name> --json");
            Console.WriteLine("   10. Inspect or explain evidence only when deeper evidence diagnosis is needed.");
            Console.WriteLine();
            Console.WriteLine(Style("MONITORING:", Yellow));
            Console.WriteLine("    compose review [--name <name>] --description <text> [--from <commit>] [--to <commit>] --events --json");
            Console.WriteLine("    compose review <id-or-name> --refresh --events --json");
            Console.WriteLine("    compose dashboard start --browser");
            Console.WriteLine("    compose dashboard start --json");
            Console.WriteLine("    compose transform run <id-or-name> --targets <selector> --accept-criteria --events --json");
            Console.WriteLine();
            Console.WriteLine(Style("DATA EXPORT:", Yellow));
            Console.WriteLine("    compose transform trace <id-or-name> --format jsonl");
            Console.WriteLine();
            Console.WriteLine(Style("SAFETY RULES:", Yellow));
            Console.WriteLine("    - Use --json for automation; success JSON is stdout and structured errors are stderr.");
            Console.WriteLine("    - Do not call create/revise/run before explicit user confirmation.");
            Console.WriteLine("    - Do not run when inspect readiness is blocked or run dry-run diagnostics include errors.");
            Console.WriteLine("    - Do not run editing without --accept-criteria; creating or refreshing a review only captures and analyzes.");
            Console.WriteLine("    - Do not edit transform state directly.");
            Console.WriteLine();
            Console.WriteLine(Style("SCHEMA:", Yellow));
            Console.WriteLine("    compose transform schema --json");
            Console.WriteLine("    compose transform create --help");
        }
    }

    /// <summary>
    /// Shared execution and rendering for `compose transform` leaf commands.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformCommandBase{TSettings}"/> class.
    /// </remarks>
    internal abstract class TransformCommandBase<TSettings>(ILogger logger) : AsyncCommand<TSettings>
        where TSettings : TransformCommonSettings, new()
    {
        /// <summary>
        /// Whether JSON output was requested.
        /// </summary>
        protected bool jsonOutput;

        /// <summary>
        /// Whether the opt-in live event stream was requested.
        /// </summary>
        /// <remarks>
        /// When set, the final error is written as one JSONL record so it joins the durable
        /// event stream that already printed to stderr during execution.
        /// </remarks>
        protected bool eventStreamOutput;

        /// <summary>
        /// Logger for readable command output.
        /// </summary>
        protected ILogger Logger { get; } = logger;

        /// <inheritdoc/>
        public override async Task<int> ExecuteAsync(TSettings settings, CancellationToken cancellationToken)
        {
            jsonOutput = settings.Json;
            eventStreamOutput = CommandParser.WantsEventStream(settings);
            try {
                return await RunCoreAsync(settings, cancellationToken);
            }
            catch (TransformUsageException ex) {
                // A typed contract or input usage failure carries its own stable error code.
                WriteError(ex.Code, ex.Message, ex.Suggestion, retryable: false, exception: ex);
                return TransformCommandSupport.UsageErrorExitCode;
            }
            catch (FileNotFoundException ex) {
                // A valid transform or resource that is not present is an operational failure.
                WriteError("not_found", ex.Message, retryable: false, exception: ex);
                return 1;
            }
            catch (DirectoryNotFoundException ex) {
                WriteError("not_found", ex.Message, retryable: false, exception: ex);
                return 1;
            }
            catch (InvalidDataException ex) {
                // Invalid supplied contract or data content is a usage error.
                WriteError("invalid_data", ex.Message,
                    "Run `compose transform schema --json` for the contract schema, enum values, and safe next actions.",
                    retryable: false, exception: ex);
                return TransformCommandSupport.UsageErrorExitCode;
            }
            catch (JsonException ex) {
                WriteError("invalid_json", ex.Message, retryable: false, exception: ex);
                return TransformCommandSupport.UsageErrorExitCode;
            }
            catch (ArgumentException ex) {
                WriteError("invalid_argument", ex.Message, retryable: false, exception: ex);
                return TransformCommandSupport.UsageErrorExitCode;
            }
            catch (InvalidOperationException ex) {
                // Incompatible persisted state or service setup is an operational failure.
                WriteError("invalid_operation", ex.Message, retryable: false, exception: ex);
                return 1;
            }
            catch (UnauthorizedAccessException ex) {
                WriteError("access_denied", ex.Message, retryable: false, exception: ex);
                return 1;
            }
            catch (IOException ex) {
                WriteError("io_error", ex.Message, retryable: true, exception: ex);
                return 1;
            }
            catch (Exception ex) {
                WriteError("unexpected_error", ex.Message, retryable: false, exception: ex);
                return 1;
            }
        }

        /// <summary>
        /// Runs the leaf operation inside the shared exception envelope.
        /// </summary>
        protected abstract Task<int> RunCoreAsync(TSettings settings, CancellationToken cancellationToken);

        /// <summary>
        /// Loads Compose settings for the requested workspace.
        /// </summary>
        protected static Settings LoadComposeSettings(DirectoryInfo workspace)
        {
            var composeSettings = workspace is not null
                ? new Settings { WorkspaceDirectory = workspace.FullName }
                : new Settings();
            composeSettings.Load();
            return composeSettings;
        }

        /// <summary>
        /// Applies and validates the shared per-iteration model overrides without changing workspace settings.
        /// </summary>
        protected static Settings CreateAgentComposeSettings(TransformAgentSettings settings)
        {
            var composeSettings = LoadComposeSettings(settings.Workspace);
            var modelOverride = settings.Model.TrimToNull();
            if (modelOverride is not null) {
                composeSettings.LanguageModel = modelOverride;
                if (ModelDescriptor.IsAutoModelId(modelOverride)
                    && string.IsNullOrWhiteSpace(settings.ReasoningEffort)) {
                    composeSettings.ReasoningEffort = null;
                }
            }
            var reasoningEffortOverride = settings.ReasoningEffort.TrimToNull();
            if (reasoningEffortOverride is not null) {
                composeSettings.ReasoningEffort = TransformCommandSupport.IsDefaultReasoningEffort(reasoningEffortOverride)
                    ? null
                    : TransformCommandSupport.ParseReasoningEffort(reasoningEffortOverride);
            }
            if (reasoningEffortOverride is not null
                && !TransformCommandSupport.IsDefaultReasoningEffort(reasoningEffortOverride)
                && (string.IsNullOrWhiteSpace(composeSettings.LanguageModel)
                    || ModelDescriptor.IsAutoModelId(composeSettings.LanguageModel))) {
                throw new TransformUsageException(
                    "reasoning_effort_requires_model",
                    "A non-default reasoning effort requires an explicit model.",
                    $"Pass `--model <model-id>` or set `language_model` in `{Settings.DefaultFileName}`.");
            }
            return composeSettings;
        }

        /// <summary>
        /// Creates the transform service, streaming durable events to stderr when requested.
        /// </summary>
        protected static TransformService CreateService(Settings composeSettings, bool streamEvents) =>
            new(
                composeSettings,
                transformEventSinkFactory: (transform, options) => new TransformEventSink(
                    transform,
                    streamEvents ? Console.Error : null,
                    options));

        /// <summary>
        /// Reports a usage error using structured JSON when requested.
        /// </summary>
        protected int ReportUsageError(string code, string message, string suggestion)
        {
            WriteError(code, message, suggestion, retryable: false);
            return TransformCommandSupport.UsageErrorExitCode;
        }

        /// <summary>
        /// Writes a structured machine-readable error or a readable error.
        /// </summary>
        /// <remarks>
        /// Routed through the shared <see cref="CommandErrorWriter"/> so transform, dashboard,
        /// classify, and targets failures share one envelope and one redaction policy.
        /// </remarks>
        protected void WriteError(
            string code,
            string message,
            string suggestion = null,
            bool retryable = false,
            Exception exception = null) =>
            CommandErrorWriter.Write(Logger, jsonOutput,
                new CommandError(code, message, suggestion, retryable, Exception: exception),
                includeDiagnostics: Logger?.IsEnabled(LogLevel.Debug) == true,
                compact: eventStreamOutput);

        /// <summary>
        /// Validates that a transform identifier was provided.
        /// </summary>
        protected bool RequireTransform(string transform, out string transformId)
        {
            transformId = transform;
            if (!string.IsNullOrWhiteSpace(transformId)) {
                return true;
            }
            WriteError("missing_transform", "Transform id or name is required.",
                "Pass the transform id or name after the command, for example: compose transform inspect TRANSFORM_ID --json.");
            return false;
        }

        /// <summary>
        /// Resolves an optional inspect target selector.
        /// </summary>
        protected bool TryGetOptionalTargetSelector(string target, string targets, out string targetSelector)
        {
            if (!string.IsNullOrWhiteSpace(targets) && !string.IsNullOrWhiteSpace(target)) {
                WriteError("conflicting_target_selectors",
                    "Use either --targets SELECTOR or --target TARGET, not both.",
                    "--targets is preferred for agent workflows.");
                targetSelector = null;
                return false;
            }
            if (!string.IsNullOrWhiteSpace(targets)) {
                targetSelector = targets;
                return true;
            }
            if (!string.IsNullOrWhiteSpace(target)) {
                targetSelector = string.Equals(target, "all", StringComparison.OrdinalIgnoreCase)
                    ? "all"
                    : $"name:{target}";
                return true;
            }
            targetSelector = "all";
            return true;
        }

        /// <summary>
        /// Reads and parses a transform contract from a contract source.
        /// </summary>
        protected static TransformContract ReadContract(ITransformContractSource settings)
        {
            if (string.IsNullOrWhiteSpace(settings.ContractFile)) {
                throw new InvalidOperationException("--contract-file <PATH|-> is required.");
            }
            var contractFile = settings.ContractFile.Trim();
            InputValidation.ValidateTextArgument(contractFile, "--contract-file");
            var json = string.Equals(contractFile, "-", StringComparison.Ordinal)
                ? Console.In.ReadToEnd()
                : File.ReadAllText(contractFile);
            if (string.IsNullOrWhiteSpace(json)) {
                throw new TransformUsageException("invalid_contract",
                    "The transform contract is empty.",
                    "Provide a non-empty JSON contract via --contract-file <path>, or pipe it to stdin with `-`.");
            }
            return TransformContract.Parse(json);
        }

        /// <summary>
        /// Writes a transform authoring result.
        /// </summary>
        protected void WriteAuthoringResult(TransformAuthoringResult result, bool json)
        {
            if (json) {
                WriteJson(result);
                return;
            }
            var suffix = result.DryRun ? " preview" : "";
            LogInfo($"{result.TransformName}: {result.Operation}{suffix}");
            LogInfo($"  id: {result.TransformId}");
            if (!string.IsNullOrWhiteSpace(result.StateDirectory)) {
                LogInfo($"  state directory: {result.StateDirectory}");
            }
            LogInfo($"  patterns: {result.PatternCount}");
            LogInfo($"  validations: {result.ValidationCount}");
            if (!string.IsNullOrWhiteSpace(result.Target)) {
                LogInfo($"  target: {result.Target}");
            }
            foreach (var next in result.NextActions ?? []) {
                LogInfo($"  next: {next}");
            }
        }

        /// <summary>
        /// Writes machine-readable JSON directly to stdout without logger formatting.
        /// </summary>
        protected static void WriteJson<T>(T value) =>
            Console.WriteLine(JsonSerializer.Serialize(value, TransformCommandSupport.JsonOptions));

        /// <summary>
        /// Logs a readable command output line.
        /// </summary>
        protected void LogInfo(string message) =>
            Logger.LogInformation("{Message}", message);

        /// <summary>
        /// Returns the preferred display name for a transform summary.
        /// </summary>
        protected static string DisplayName(TransformSummary transform) =>
            string.IsNullOrWhiteSpace(transform.Name) ? transform.Id : transform.Name;

        /// <summary>
        /// Formats a compact comma-separated list for readable output.
        /// </summary>
        protected static string FormatList(IEnumerable<string> values)
        {
            var list = (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToList();
            return list.Count == 0 ? "none" : string.Join(", ", list);
        }
    }

    /// <summary>
    /// Base for transform leaf commands that operate against a loaded transform service.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformServiceCommand{TSettings}"/> class.
    /// </remarks>
    internal abstract class TransformServiceCommand<TSettings>(ILogger logger) : TransformCommandBase<TSettings>(logger)
        where TSettings : TransformWorkspaceSettings, new()
    {
        /// <inheritdoc/>
        protected override Task<int> RunCoreAsync(TSettings settings, CancellationToken cancellationToken)
        {
            var composeSettings = LoadComposeSettings(settings.Workspace);
            var service = CreateService(composeSettings, streamEvents: false);
            return RunAsync(service, settings, cancellationToken);
        }

        /// <summary>
        /// Runs the leaf operation against a constructed transform service.
        /// </summary>
        protected abstract Task<int> RunAsync(TransformService service, TSettings settings, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Creates a new transform from a transform contract.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformCreateCommand"/> class.
    /// </remarks>
    internal sealed class TransformCreateCommand(ILogger logger) : TransformServiceCommand<TransformCreateSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformCreateSettings settings, CancellationToken cancellationToken)
        {
            var contract = ReadContract(settings);
            var result = service.CreateTransformFromContract(contract, settings.DryRun);
            WriteAuthoringResult(result, settings.Json);
            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Deletes saved transform state after explicit confirmation.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformDeleteCommand"/> class.
    /// </remarks>
    internal sealed class TransformDeleteCommand(ILogger logger) : TransformServiceCommand<TransformDeleteSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformDeleteSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            var result = service.DeleteTransform(transformId, dryRun: settings.DryRun, confirmed: settings.Yes);
            if (settings.Json) {
                WriteJson(result);
                return Task.FromResult(0);
            }
            var verb = result.DryRun ? "would delete" : "deleted";
            LogInfo($"{result.TransformName}: {verb} transform state");
            LogInfo($"  id: {result.TransformId}");
            LogInfo($"  state directory: {result.StateDirectory}");
            LogInfo($"  targets: {result.TargetCount}");
            LogInfo($"  changed files: {result.ChangedFileCount}");
            LogInfo($"  warning: {result.Warning}");
            foreach (var next in result.NextActions ?? []) {
                LogInfo($"  next: {next}");
            }
            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Explains one persisted transform evidence question.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformExplainCommand"/> class.
    /// </remarks>
    internal sealed class TransformExplainCommand(ILogger logger) : TransformServiceCommand<TransformExplainSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformExplainSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            if (!TryGetOptionalTargetSelector(settings.Target, settings.Targets, out var targetSelector)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            var result = service.ExplainTransform(new TransformExplainRequest {
                Transform = transformId,
                TargetSelector = targetSelector,
                PatternSelector = settings.Pattern,
                FilePath = settings.File
            });
            if (settings.Json) {
                WriteJson(result);
                return Task.FromResult(result.Ok ? 0 : 1);
            }
            LogInfo($"{result.TransformName}: explain");
            LogInfo($"  id: {result.TransformId}");
            LogInfo($"  selector: {result.TargetSelector}");
            if (!string.IsNullOrWhiteSpace(result.PatternSelector)) {
                LogInfo($"  pattern: {result.PatternSelector}");
            }
            if (!string.IsNullOrWhiteSpace(result.FilePath)) {
                LogInfo($"  file: {result.FilePath}");
            }
            foreach (var diagnostic in result.Diagnostics ?? []) {
                LogInfo($"  diagnostic {diagnostic.Severity}: {diagnostic.Code} - {diagnostic.Message}");
                if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion)) {
                    LogInfo($"    {diagnostic.Suggestion}");
                }
            }
            foreach (var target in result.Targets ?? []) {
                LogInfo($"  target {target.TargetId}:");
                if (target.Pattern?.Globs?.Count > 0) {
                    LogInfo($"    pattern globs: {FormatList(target.Pattern.Globs)}");
                }
                if (target.FileDecision is not null) {
                    LogInfo($"    file decision: {target.FileDecision.Reason}");
                    LogInfo($"    relative target path: {target.FileDecision.RelativeToTarget ?? "n/a"}");
                    LogInfo($"    applies to pattern: {target.FileDecision.AppliesToPattern}");
                    if (target.FileDecision.MatchedGlobs.Count > 0) {
                        LogInfo($"    matched globs: {FormatList(target.FileDecision.MatchedGlobs)}");
                    }
                }
                foreach (var form in target.Forms ?? []) {
                    LogInfo($"    form {form.Form}: role={form.FormRole}, kind={form.Kind}");
                }
                foreach (var instance in target.PatternInstances ?? []) {
                    LogInfo($"    instance {instance.InstanceId}: status={instance.Status}, reason={instance.Reason}, edit={instance.EditKey ?? "none"}, occurrences={instance.Occurrences.Count}");
                }
            }
            foreach (var next in result.NextActions ?? []) {
                LogInfo($"  next action: {next}");
            }
            return Task.FromResult(result.Ok ? 0 : 1);
        }
    }

    /// <summary>
    /// Lists saved transforms.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformListCommand"/> class.
    /// </remarks>
    internal sealed class TransformListCommand(ILogger logger) : TransformServiceCommand<TransformListSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformListSettings settings, CancellationToken cancellationToken)
        {
            var transforms = service.ListTransforms();
            if (settings.Json) {
                WriteJson(transforms);
                return Task.FromResult(0);
            }
            if (transforms.Count == 0) {
                LogInfo($"No transforms found in {service.StateDirectory}.");
                return Task.FromResult(0);
            }
            foreach (var transform in transforms.OrderByDescending(transform => transform.UpdatedAt)) {
                var counts = transform.TargetStatusCounts;
                LogInfo($"{DisplayName(transform)}  {transform.StatusPresentation.Label}  " +
                    $"{counts.Completed}/{transform.TargetCount} done, {counts.Blocked} needs review, {counts.Failed} failed, {counts.Canceled} canceled");
                LogInfo($"  id: {transform.Id}");
            }
            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Revises proposed transform criteria from a transform contract.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformReviseCommand"/> class.
    /// </remarks>
    internal sealed class TransformReviseCommand(ILogger logger) : TransformServiceCommand<TransformReviseSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformReviseSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            var contract = ReadContract(settings);
            var result = service.ReviseTransformContract(transformId, contract, settings.ExpectedDigest, settings.DryRun);
            WriteAuthoringResult(result, settings.Json);
            return Task.FromResult(result.Ok ? 0 : 1);
        }
    }

    /// <summary>
    /// Shows machine-readable transform contract schema guidance.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformSchemaCommand"/> class.
    /// </remarks>
    internal sealed class TransformSchemaCommand(ILogger logger) : TransformCommandBase<TransformSchemaSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunCoreAsync(TransformSchemaSettings settings, CancellationToken cancellationToken)
        {
            var schema = TransformService.GetContractSchema();
            if (settings.Json) {
                WriteJson(schema);
                return Task.FromResult(0);
            }
            LogInfo("transform.contract.json schema");
            LogInfo($"  required: {string.Join(", ", schema.RequiredFields)}");
            LogInfo($"  execution fields: {string.Join(", ", schema.ExecutionFields)}");
            LogInfo("  use --json for field notes, enum values, example JSON, and nextActions.");
            return Task.FromResult(0);
        }
    }

    /// <summary>
    /// Exports durable transform events from the transform database.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformTraceCommand"/> class.
    /// </remarks>
    internal sealed class TransformTraceCommand(ILogger logger) : TransformServiceCommand<TransformTraceSettings>(logger)
    {
        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformTraceSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            var format = settings.Json
                ? "json"
                : settings.Format.TrimToNull()?.ToLowerInvariant() ?? "jsonl";
            var window = TransformCommandSupport.LoadEventWindow(service, transformId, settings);
            if (settings.Follow) {
                // Emit the initial JSONL window, then stream forward. Preserve an explicit
                // --after-sequence cursor when the initial window is empty so follow does not
                // rewind to the beginning of the event log.
                TransformCommandSupport.WriteEventWindowJsonLines(window);
                var cursor = window.Events.Count > 0 ? window.LastSequence : settings.AfterSequence ?? 0;
                return FollowTransformTraceAsync(
                    service,
                    transformId,
                    cursor,
                    settings,
                    cancellationToken);
            }
            if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)) {
                WriteJson(window);
                return Task.FromResult(0);
            }
            TransformCommandSupport.WriteEventWindowJsonLines(window);
            return Task.FromResult(0);
        }

        /// <summary>
        /// Follows durable transform events as JSONL until interrupted.
        /// </summary>
        private static async Task<int> FollowTransformTraceAsync(
            TransformService service,
            string transformId,
            long afterSequence,
            TransformTraceSettings settings,
            CancellationToken cancellationToken)
        {
            var nextSequence = afterSequence;
            using var follow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            void handler(object _, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                follow.Cancel();
            }
            Console.CancelKeyPress += handler;
            try {
                while (!follow.IsCancellationRequested) {
                    var window = service.ListTransformEvents(transformId, new TransformEventQuery {
                        AfterSequence = nextSequence,
                        Limit = settings.Limit,
                        IterationId = TransformCommandSupport.TryResolveFollowIterationId(service, transformId, settings),
                        TargetId = settings.Target,
                        Kind = settings.Kind,
                        Category = settings.Category,
                        Severity = settings.Severity,
                        Search = settings.Search.TrimToNull() ?? settings.Query.TrimToNull()
                    });
                    if (window.Events.Count > 0) {
                        TransformCommandSupport.WriteEventWindowJsonLines(window);
                        nextSequence = window.LastSequence;
                    }
                    try {
                        await Task.Delay(TimeSpan.FromSeconds(2), follow.Token);
                    }
                    catch (OperationCanceledException) when (follow.IsCancellationRequested) {
                        break;
                    }
                }
            }
            finally {
                Console.CancelKeyPress -= handler;
            }
            return 0;
        }
    }

    /// <summary>
    /// Runs selected transform targets from their durable execution state.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformRunCommand"/> class.
    /// </remarks>
    internal sealed class TransformRunCommand(ILogger logger) : TransformCommandBase<TransformRunSettings>(logger)
    {
        /// <inheritdoc/>
        protected override async Task<int> RunCoreAsync(TransformRunSettings settings, CancellationToken cancellationToken)
        {
            var composeSettings = CreateRunComposeSettings(settings);
            var service = CreateService(composeSettings, streamEvents: eventStreamOutput);
            if (!RequireTransform(settings.Transform, out var transformId)) return TransformCommandSupport.UsageErrorExitCode;
            var result = await service.RunTransformAsync(
                idOrName: transformId,
                targetSelector: settings.Targets,
                patternSelector: settings.Pattern,
                guidance: settings.Guidance,
                acceptCriteria: settings.AcceptCriteria,
                dryRun: settings.DryRun,
                compactEvents: settings.CompactEvents,
                logger: settings.Json ? NullLogger.Instance : Logger,
                cancellationToken: cancellationToken);
            if (settings.Json) {
                WriteJson(result);
            }
            else if (settings.DryRun || result.AcceptedTargetCount == 0) {
                var patternSuffix = string.Equals(result.PatternSelector, "all", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : $" for pattern {result.PatternSelector}";
                var verb = result.DryRun ? "run preview" : "run accepted";
                LogInfo($"{result.TransformName}: {verb}{patternSuffix} for {result.AcceptedTargetCount} target(s), " +
                    $"skipped {result.SkippedTargetCount}, parallelism {result.MaxParallelism}.");
                if (result.DryRun) {
                    foreach (var diagnostic in result.Diagnostics ?? []) {
                        LogInfo($"    {diagnostic.Severity}: {diagnostic.Code} - {diagnostic.Message}");
                        if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion)) {
                            LogInfo($"      {diagnostic.Suggestion}");
                        }
                    }
                }
                else if (!result.Ok) {
                    foreach (var diagnostic in result.Diagnostics ?? []) {
                        LogInfo($"    {diagnostic.Severity}: {diagnostic.Code} - {diagnostic.Message}");
                        if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion)) {
                            LogInfo($"      {diagnostic.Suggestion}");
                        }
                    }
                }
                foreach (var target in result.Targets) {
                    if (!target.Accepted) {
                        LogInfo($"  SKIP {target.TargetId}: {target.Reason}");
                        continue;
                    }
                    if (result.DryRun) {
                        LogInfo($"  WOULD RUN {target.TargetId}: {target.PreviousStatus}");
                        if (!string.IsNullOrWhiteSpace(target.Reason)) {
                            LogInfo($"       {target.Reason}");
                        }
                        continue;
                    }
                    var final = target.FinalStatus?.ToString() ?? "unknown";
                    LogInfo($"  RUN  {target.TargetId}: {target.PreviousStatus} -> {final}");
                    if (!string.IsNullOrWhiteSpace(target.Reason)) {
                        LogInfo($"       {target.Reason}");
                    }
                    if (!string.IsNullOrWhiteSpace(target.Error)) {
                        LogInfo($"       error: {target.Error}");
                    }
                }
            }
            return result.Ok && !result.Targets.Any(target => !string.IsNullOrWhiteSpace(target.Error)) ? 0 : 1;
        }

        /// <summary>
        /// Creates the transform service settings using the requested workspace and run overrides.
        /// </summary>
        private static Settings CreateRunComposeSettings(TransformRunSettings settings)
        {
            var composeSettings = CreateAgentComposeSettings(settings);
            if (settings.ParallelDegree >= 0) {
                composeSettings.ParallelDegree = settings.ParallelDegree;
            }
            if (settings.NoProgressLimit is > 0) {
                composeSettings.TransformNoProgressLimit = settings.NoProgressLimit.Value;
            }
            if (settings.PassLimit is > 0) {
                composeSettings.TransformPassLimit = settings.PassLimit.Value;
            }
            return composeSettings;
        }
    }

    /// <summary>
    /// Inspects persisted transform state and evidence without mutating Compose state.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformInspectCommand"/> class.
    /// </remarks>
    internal sealed class TransformInspectCommand(ILogger logger) : TransformServiceCommand<TransformInspectSettings>(logger)
    {
        /// <summary>
        /// Read-only transform inspection result.
        /// </summary>
        private sealed record TransformInspectCommandResult
        {
            /// <summary>
            /// Gets the command operation.
            /// </summary>
            public string Operation { get; init; } = "inspect";

            /// <summary>
            /// Gets the selected inspection section.
            /// </summary>
            public string Section { get; init; }

            /// <summary>
            /// Gets the transform lifecycle summary.
            /// </summary>
            public TransformSummary Lifecycle { get; init; }

            /// <summary>
            /// Gets grouped targets that share an execution or evidence state.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public IReadOnlyList<TransformTargetGroupSummary> TargetGroups { get; init; }
        }

        /// <summary>
        /// Flat read-only transform evidence inspection result.
        /// </summary>
        private sealed record TransformInspectEvidenceCommandResult : TransformInspectResult
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="TransformInspectEvidenceCommandResult"/> record.
            /// </summary>
            internal TransformInspectEvidenceCommandResult(TransformInspectResult result)
                : base(result)
            {
            }

            /// <summary>
            /// Gets the selected inspection section.
            /// </summary>
            public string Section { get; init; }

            /// <summary>
            /// Gets the transform lifecycle summary.
            /// </summary>
            public TransformSummary Lifecycle { get; init; }

            /// <summary>
            /// Gets grouped targets that share an execution or evidence state.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public IReadOnlyList<TransformTargetGroupSummary> TargetGroups { get; init; }
        }

        /// <inheritdoc/>
        protected override async Task<int> RunAsync(TransformService service, TransformInspectSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return TransformCommandSupport.UsageErrorExitCode;
            if (!TryGetOptionalTargetSelector(settings.Target, settings.Targets, out var targetSelector)) return TransformCommandSupport.UsageErrorExitCode;
            var requestedSection = settings.Section.TrimToNull();
            var section = requestedSection is null ? "status" : NormalizeInspectSection(requestedSection);
            var status = service.GetTransformSummary(transformId);
            var targetGroups = settings.TargetGroups ? service.ListTargetGroups(transformId) : null;
            if (section is "status") {
                if (settings.Json) {
                    WriteJson(new TransformInspectCommandResult {
                        Section = section,
                        Lifecycle = status,
                        TargetGroups = targetGroups
                    });
                    return 0;
                }
                LogStatus(status, targetGroups);
                return 0;
            }
            var evidence = await service.InspectTransformAsync(new TransformInspectRequest {
                Transform = transformId,
                TargetSelector = targetSelector,
                PatternSelector = settings.Pattern,
                ValidationSelector = settings.Validation,
                Kind = MapInspectSectionToCheckKind(section),
                EvidenceClusters = settings.EvidenceClusters,
                EvidenceClusterLimit = settings.EvidenceClusterLimit > 0 ? settings.EvidenceClusterLimit : null
            }, settings.Json ? NullLogger.Instance : Logger, cancellationToken);
            if (settings.Json) {
                WriteJson(new TransformInspectEvidenceCommandResult(evidence) {
                    Section = section,
                    Lifecycle = status,
                    TargetGroups = targetGroups
                });
                return evidence.Ok ? 0 : 1;
            }
            LogInspectResult(evidence, "inspect");
            return evidence.Ok ? 0 : 1;
        }

        /// <summary>
        /// Normalizes an inspection section.
        /// </summary>
        private static string NormalizeInspectSection(string section)
        {
            section = section.TrimToNull()?.ToLowerInvariant() ?? "status";
            return section switch {
                "all" or "contract" or "targets" or "patterns" or "validations" or "changes" => section,
                _ => throw new ArgumentException($"Unknown transform inspect section `{section}`.")
            };
        }

        /// <summary>
        /// Maps an inspection section to the persisted evidence-state selector.
        /// </summary>
        private static string MapInspectSectionToCheckKind(string section) =>
            section switch {
                "contract" => TransformInspectKinds.Criteria,
                "targets" => TransformInspectKinds.Scope,
                _ => section
            };

        /// <summary>
        /// Logs transform status.
        /// </summary>
        private void LogStatus(
            TransformSummary transform,
            IReadOnlyList<TransformTargetGroupSummary> targetGroups)
        {
            var counts = transform.TargetStatusCounts;
            LogInfo($"{DisplayName(transform)}");
            LogInfo($"  id: {transform.Id}");
            LogInfo($"  status: {transform.StatusPresentation.Label}");
            LogInfo($"  current status: {transform.CurrentStatus}");
            LogInfo($"  status summary: {transform.StatusPresentation.Summary}");
            LogInfo($"  readiness: {transform.Readiness.State}");
            LogInfo($"  state directory: {transform.StateDirectory}");
            LogInfo("  target state:");
            LogInfo($"    total: {transform.TargetCount}");
            LogInfo($"    completed: {counts.Completed}");
            LogInfo($"    blocked: {counts.Blocked}");
            LogInfo($"    failed: {counts.Failed}");
            LogInfo($"    canceled: {counts.Canceled}");
            LogInfo($"    queued: {counts.Queued}");
            LogInfo($"    running: {counts.Running}");
            if (transform.QueueState?.Counts?.Total > 0) {
                LogInfo("  latest queue:");
                LogInfo($"    selector: {transform.QueueState.TargetSelector ?? "all"}");
                LogInfo($"    state: {transform.QueueState.Presentation?.Label ?? transform.QueueState.State}");
                LogInfo($"    raw state: {transform.QueueState.State}");
                foreach (var count in transform.QueueState.Presentation?.Counts ?? []) {
                    LogInfo($"    {count.Label.ToLowerInvariant()}: {count.Count}");
                }
                LogClaimHealth(transform.QueueState.ClaimHealth, indent: "    ");
            }
            if (transform.TargetActivities is { Count: > 0 }) {
                LogInfo("  latest activity:");
                foreach (var activity in transform.TargetActivities
                    .Where(activity => !string.IsNullOrWhiteSpace(activity.Summary))
                    .OrderBy(activity => activity.TargetId, StringComparer.OrdinalIgnoreCase)) {
                    LogInfo($"    {activity.TargetId}: {activity.Summary}");
                }
            }
            foreach (var blocker in transform.Readiness.Blockers ?? []) {
                LogInfo($"  blocker: {blocker.Code} - {blocker.Message}");
            }
            foreach (var warning in transform.Readiness.Warnings ?? []) {
                LogInfo($"  warning: {warning.Code} - {warning.Message}");
            }
            if (targetGroups is null) return;
            if (targetGroups.Count == 0) {
                LogInfo("  target groups: none");
                return;
            }
            LogInfo("  target groups:");
            foreach (var targetGroup in targetGroups) {
                LogInfo($"    {targetGroup.DisplayIndex}. {targetGroup.Title}  {targetGroup.TargetCount} target(s)");
                LogInfo($"       basis: {targetGroup.Basis}");
                LogInfo($"       selector: {targetGroup.TargetSelector}");
            }
        }

        /// <summary>
        /// Logs queue claim-health counters.
        /// </summary>
        private void LogClaimHealth(TransformQueueClaimHealth claimHealth, string indent)
        {
            if (claimHealth is null || claimHealth.PersistedClaimCount == 0) {
                return;
            }
            LogInfo($"{indent}claim health: active {claimHealth.ActiveClaimCount}, " +
                $"stale {claimHealth.StaleClaimCount}, persisted {claimHealth.PersistedClaimCount}");
        }

        /// <summary>
        /// Logs an evidence inspection result.
        /// </summary>
        private void LogInspectResult(TransformInspectResult result, string operation)
        {
            LogInfo($"{result.TransformName}: {operation} {result.Summary.Status}");
            LogInfo($"  id: {result.TransformId}");
            LogInfo($"  targets: {result.Summary.TargetCount}");
            LogInfo($"  selector: {result.TargetSelector}");
            LogInfo($"  validations: {result.Summary.FailedValidationCount} failed, {result.Summary.MissingValidationCount} missing");
            LogInfo($"  pattern instances: {result.Summary.ResolvedPatternCount} resolved, {result.Summary.UnresolvedPatternCount} unresolved, {result.Summary.UnverifiedPatternCount} unverified");
            LogInfo($"  changed files: {result.Summary.ChangedFileCount}");
            LogInspectTargetGroup(result.TargetGroup);
            foreach (var diagnostic in result.Diagnostics ?? []) {
                LogInfo($"  diagnostic {diagnostic.Severity}: {diagnostic.Code} - {diagnostic.Message}");
                if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion)) {
                    LogInfo($"    {diagnostic.Suggestion}");
                }
            }
            foreach (var target in result.Targets) {
                var changedFiles = target.ChangedFileCount?.ToString() ?? "not loaded";
                var validations = target.ValidationCount is null
                    ? "not loaded"
                    : $"{target.FailedValidationCount ?? 0}/{target.ValidationCount.Value} failed";
                var patterns = target.PatternCount is null
                    ? "not loaded"
                    : $"{target.ResolvedPatternCount ?? 0} resolved, {target.UnresolvedPatternCount ?? 0} unresolved, {target.UnverifiedPatternCount ?? 0} unverified";
                LogInfo($"  target {target.TargetId}: {target.Status}");
                LogInfo($"    changed files: {changedFiles}");
                LogInfo($"    validations: {validations}");
                LogInfo($"    patterns: {patterns}");
            }
            foreach (var next in result.NextActions ?? []) {
                LogInfo($"  next action: {next}");
            }
        }

        /// <summary>
        /// Logs target-group inspection details.
        /// </summary>
        private void LogInspectTargetGroup(TransformInspectTargetGroup targetGroup)
        {
            if (targetGroup is null) return;
            var shownCount = targetGroup.EvidenceClusters?.Count ?? 0;
            var clusterSuffix = targetGroup.EvidenceClustersTruncated
                ? $"showing {shownCount} of {targetGroup.EvidenceClusterCount}"
                : $"{targetGroup.EvidenceClusterCount}";
            LogInfo($"  target group: {targetGroup.Title} ({targetGroup.Id})");
            LogInfo($"    coverage: {targetGroup.Coverage} ({targetGroup.ResolvedTargetCount}/{targetGroup.TargetCount} resolved)");
            if (targetGroup.UnresolvedTargetIds.Count > 0) {
                LogInfo($"    unresolved targets: {FormatList(targetGroup.UnresolvedTargetIds)}");
            }
            LogInfo($"    homogeneity: {targetGroup.Homogeneity.Classification}, dominant {targetGroup.Homogeneity.DominantTargetCount}");
            if (targetGroup.Homogeneity.MixedSignals.Count > 0) {
                LogInfo($"    mixed evidence: {FormatList(targetGroup.Homogeneity.MixedSignals)}");
            }
            LogInfo($"    evidence clusters: {clusterSuffix} ({targetGroup.EvidenceClusterMembership})");
            LogInspectTargetGroupEvidenceRollups(targetGroup.EvidenceRollups);
            LogInspectTargetGroupEvidenceClusterCoverage(targetGroup);
            foreach (var cluster in targetGroup.EvidenceClusters ?? []) {
                LogInfo($"      evidence {cluster.Kind}: {cluster.Title} ({cluster.TargetCount} target(s), {cluster.Specificity}, rank {cluster.ExplanatoryRank})");
                LogInfo($"        sample-targets: {FormatList(cluster.RepresentativeTargets)}");
                LogInfo($"        trust: {FormatEvidenceClusterTrust(cluster)}");
                if (!string.IsNullOrWhiteSpace(cluster.SharedSignal)) {
                    LogInfo($"        shared evidence: {cluster.SharedSignal}");
                }
                if (cluster.EvidenceSignature is not null) {
                    LogInfo($"        signature: {cluster.EvidenceSignature.Category}/{cluster.EvidenceSignature.ReasonCode} ({cluster.EvidenceSignature.Recognizer}, {cluster.EvidenceSignature.Confidence})");
                }
                if (cluster.Explanation is not null) {
                    LogInfo($"        why shown: {cluster.Explanation.WhyShown}");
                    LogInfo($"        coverage: {cluster.Explanation.Coverage}");
                    LogInfo($"        overlap: {cluster.Explanation.Overlap}");
                    LogInfo($"        interpretation: {cluster.Explanation.Interpretation}");
                }
                else if (cluster.Overlap is not null) {
                    var overlapKinds = cluster.Overlap.OverlapKinds.Count > 0
                        ? $", also {FormatList(cluster.Overlap.OverlapKinds)}"
                        : string.Empty;
                    LogInfo($"        overlap: {cluster.Overlap.TargetsNotCoveredByStrongerClusters} target(s) not covered by stronger evidence, {cluster.Overlap.TargetsCoveredByStrongerClusters} covered by stronger evidence{overlapKinds}");
                }
                if (!string.IsNullOrWhiteSpace(cluster.ValidationId)) {
                    LogInfo($"        validation: {cluster.ValidationId}/{cluster.ValidationStatus}, exit {cluster.ExitCode?.ToString() ?? "none"}");
                }
                if (!string.IsNullOrWhiteSpace(cluster.PatternId)) {
                    LogInfo($"        pattern: {cluster.PatternId}/{cluster.PatternForm}/{cluster.PatternInstanceStatus}");
                }
                LogInfo($"        basis: {cluster.Basis}");
                if (!string.IsNullOrWhiteSpace(cluster.RecoveryClass)) {
                    LogInfo($"        recovery: {cluster.RecoveryClass}");
                }
                foreach (var action in cluster.SuggestedActions ?? []) {
                    LogInfo($"        action: {action.Title}");
                    if (!string.IsNullOrWhiteSpace(action.Command)) {
                        LogInfo($"          command: {action.Command}");
                    }
                }
            }
        }

        /// <summary>
        /// Logs deterministic evidence rollups for target-group output.
        /// </summary>
        private void LogInspectTargetGroupEvidenceRollups(IReadOnlyList<TransformInspectTargetGroupEvidenceRollup> rollups)
        {
            if (rollups is null || rollups.Count == 0) return;
            LogInfo("    evidence rollups:");
            foreach (var rollup in rollups.Take(TransformCommandSupport.ReadableEvidenceRollupLimit)) {
                LogInfo($"      {rollup.Kind}: {rollup.Title} ({rollup.TargetCount} target(s), {rollup.ClusterCount} cluster(s), {rollup.Specificity})");
                LogInfo($"        sample-targets: {FormatList(rollup.RepresentativeTargets)}");
                LogInfo($"        trust: {FormatEvidenceRollupTrust(rollup)}");
                if (rollup.Signals.Count > 0) {
                    LogInfo($"        evidence summaries: {FormatEvidenceRollupSignals(rollup.Signals)}");
                }
            }
            if (rollups.Count > TransformCommandSupport.ReadableEvidenceRollupLimit) {
                LogInfo($"      ... {rollups.Count - TransformCommandSupport.ReadableEvidenceRollupLimit} more rollup(s) in JSON");
            }
        }

        /// <summary>
        /// Formats a deterministic trust label for an evidence rollup.
        /// </summary>
        private static string FormatEvidenceRollupTrust(TransformInspectTargetGroupEvidenceRollup rollup)
        {
            if (rollup is null) return "unknown match confidence";
            if (string.Equals(rollup.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                || string.Equals(rollup.Kind, TransformEvidenceObservationKinds.NoEvidence, StringComparison.OrdinalIgnoreCase)) {
                return "evidence gap";
            }
            if (string.Equals(rollup.Specificity, "strong", StringComparison.OrdinalIgnoreCase)) {
                return "strong match evidence";
            }
            if (string.Equals(rollup.Specificity, "medium", StringComparison.OrdinalIgnoreCase)) {
                return "broad match evidence";
            }
            return "weak match evidence";
        }

        /// <summary>
        /// Formats rollup evidence summaries for readable output.
        /// </summary>
        private static string FormatEvidenceRollupSignals(IReadOnlyList<TransformInspectTargetGroupEvidenceRollupSignal> signals)
        {
            var formatted = (signals ?? [])
                .Take(TransformCommandSupport.ReadableEvidenceRollupSignalLimit)
                .Select(signal => $"{signal.Label} ({signal.TargetCount} target(s), {signal.ClusterCount} cluster(s))")
                .ToList();
            var suffix = signals is not null && signals.Count > formatted.Count
                ? $", +{signals.Count - formatted.Count} more"
                : string.Empty;
            return formatted.Count == 0 ? "none" : string.Join("; ", formatted) + suffix;
        }

        /// <summary>
        /// Formats a deterministic trust label for an evidence cluster.
        /// </summary>
        private static string FormatEvidenceClusterTrust(TransformInspectTargetGroupEvidenceCluster cluster)
        {
            if (cluster is null) return "unknown match confidence";
            if (string.Equals(cluster.Kind, TransformEvidenceObservationKinds.ValidationMissing, StringComparison.OrdinalIgnoreCase)
                || string.Equals(cluster.Kind, TransformEvidenceObservationKinds.NoEvidence, StringComparison.OrdinalIgnoreCase)) {
                return "evidence gap";
            }
            if (string.Equals(cluster.Specificity, "strong", StringComparison.OrdinalIgnoreCase)) {
                return "strong match evidence";
            }
            if (string.Equals(cluster.Specificity, "medium", StringComparison.OrdinalIgnoreCase)) {
                return "broad match evidence";
            }
            return "weak match evidence";
        }

        /// <summary>
        /// Logs target-group evidence-cluster coverage and hidden summary details.
        /// </summary>
        private void LogInspectTargetGroupEvidenceClusterCoverage(TransformInspectTargetGroup targetGroup)
        {
            var coverage = targetGroup.EvidenceClusterCoverage;
            if (coverage is null) return;
            var hiddenOnlyText = coverage.HiddenOnlyTargetCount == 0
                ? "no targets appear only in hidden clusters"
                : $"{coverage.HiddenOnlyTargetCount} target(s) appear only in hidden clusters";
            LogInfo($"    cluster coverage: shown clusters cover {coverage.ShownClusterCoveredTargetCount}/{coverage.ClusteredTargetCount} target(s); {hiddenOnlyText}");
            if (coverage.HiddenClusterCount == 0) {
                LogInfo("    hidden clusters: none");
            }
            else {
                var summary = targetGroup.HiddenClustersSummary;
                var rankSuffix = summary?.HiddenRankRange is null
                    ? string.Empty
                    : $"; ranks {summary.HiddenRankRange.Min}-{summary.HiddenRankRange.Max}";
                LogInfo($"    hidden clusters: {coverage.HiddenClusterCount} hidden; by kind {FormatHiddenKindCounts(summary?.ByKind)}; by specificity {FormatHiddenSpecificityCounts(summary?.BySpecificity)}{rankSuffix}");
            }
            if (!string.IsNullOrWhiteSpace(coverage.SelectionNote)) {
                LogInfo($"    selection: {coverage.SelectionNote}");
            }
            foreach (var action in targetGroup.EvidenceClusterNextActions ?? []) {
                LogInfo($"    next evidence-cluster action: {action.Kind}");
                LogInfo($"      rationale: {action.Rationale}");
                LogInfo($"      command: {action.Command}");
            }
        }

        /// <summary>
        /// Formats hidden evidence-cluster counts by kind.
        /// </summary>
        private static string FormatHiddenKindCounts(IEnumerable<TransformInspectTargetGroupHiddenClusterKindCount> counts)
        {
            var list = (counts ?? [])
                .Where(count => count is not null && !string.IsNullOrWhiteSpace(count.Kind))
                .Select(count => $"{count.Kind} {count.Count}")
                .ToList();
            return list.Count == 0 ? "none" : string.Join(", ", list);
        }

        /// <summary>
        /// Formats hidden evidence-cluster counts by specificity.
        /// </summary>
        private static string FormatHiddenSpecificityCounts(IEnumerable<TransformInspectTargetGroupHiddenClusterSpecificityCount> counts)
        {
            var list = (counts ?? [])
                .Where(count => count is not null && !string.IsNullOrWhiteSpace(count.Specificity))
                .Select(count => $"{count.Specificity} {count.Count}")
                .ToList();
            return list.Count == 0 ? "none" : string.Join(", ", list);
        }
    }

    /// <summary>
    /// Reads the normalized review hierarchy and records review decisions.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="TransformReviewCommand"/> class.
    /// </remarks>
    internal sealed class TransformReviewCommand(ILogger logger) : TransformServiceCommand<TransformReviewSettings>(logger)
    {
        /// <summary>
        /// Analyzes requested existing changes or dispatches the saved-review action.
        /// </summary>
        protected override async Task<int> RunCoreAsync(TransformReviewSettings settings, CancellationToken cancellationToken)
        {
            if (!settings.AnalyzeChanges) {
                return await base.RunCoreAsync(settings, cancellationToken);
            }
            var service = CreateService(CreateAgentComposeSettings(settings), eventStreamOutput);
            InputValidation.ValidateMultilineTextArgument(settings.Description, "Review description");
            cancellationToken.ThrowIfCancellationRequested();
            var idOrName = settings.Transform;
            if (string.IsNullOrWhiteSpace(idOrName)) {
                idOrName = service.CreateExistingChangeReview(settings.Name).Id;
            }
            var result = await service.AnalyzeChangesAsync(
                idOrName: idOrName,
                description: settings.Description,
                fromCommit: settings.FromCommit,
                toCommit: settings.ToCommit,
                targetSelector: settings.Targets,
                logger: settings.Json ? NullLogger.Instance : Logger,
                cancellationToken: cancellationToken);
            if (settings.Json) WriteJson(result);
            else LogInfo($"{result.TransformName}: existing-change analysis {(result.Ok ? "completed" : "failed")}. No source edits were run.");
            return result.Ok ? 0 : 1;
        }

        /// <inheritdoc/>
        protected override Task<int> RunAsync(TransformService service, TransformReviewSettings settings, CancellationToken cancellationToken)
        {
            if (!RequireTransform(settings.Transform, out var transformId)) return Task.FromResult(TransformCommandSupport.UsageErrorExitCode);
            if (settings.Approve || settings.RequestChanges is not null || settings.Clear) {
                ApplyReviewDecision(
                    service,
                    transformId,
                    settings);
                return Task.FromResult(0);
            }
            if (settings.Decisions) {
                OutputReviewDecisions(service, transformId, settings);
                return Task.FromResult(0);
            }
            var scopeKey = settings.Scope.TrimToNull();
            var page = service.GetTransformReviewPage(transformId);
            var decoded = scopeKey is null ? null : DecodeReviewScope(scopeKey);
            var expansion = settings.ExpandTo?.Trim().ToLowerInvariant();
            if (expansion is not null) {
                var expanded = ExpandReview(
                    service,
                    transformId,
                    page,
                    decoded?.Kind,
                    scopeKey,
                    settings.Target.TrimToNull(),
                    settings.Limit,
                    expansion is "details",
                    cancellationToken);
                if (settings.Json) WriteJson(expanded);
                else LogReviewExpansion(expanded);
                return Task.FromResult(0);
            }
            if (scopeKey is null) {
                if (settings.Json) {
                    WriteJson(page);
                }
                else {
                    LogReview(page.Review);
                    LogReviewFindings(page.Findings);
                }
                return Task.FromResult(0);
            }
            try {
                switch (decoded.Kind) {
                case TransformReviewKeys.GroupKind:
                    var group = page.Review.Groups.GetValueOrDefault(scopeKey)
                        ?? throw new KeyNotFoundException($"Review group `{scopeKey}` was not found.");
                    if (settings.Json) WriteJson(new {
                        operation = "review.node",
                        scopeKind = decoded.Kind,
                        scopeKey,
                        group
                    });
                    else LogReviewGroup(page.Review, scopeKey, "");
                    break;
                case TransformReviewKeys.ChangeKind:
                    var change = service.GetTransformReviewNode(
                        transformId,
                        scopeKey);
                    var changeChildren = GetReviewChildrenPage(
                        service,
                        transformId,
                        decoded.Kind,
                        scopeKey,
                        settings.Page ?? 1,
                        settings.Limit);
                    if (settings.Json) WriteJson(new {
                        operation = "review.scope",
                        node = change,
                        children = changeChildren
                    });
                    else LogReviewScope(change, changeChildren);
                    break;
                case TransformReviewKeys.LocationKind:
                case TransformReviewKeys.ValidationTargetKind:
                    var node = service.GetTransformReviewNode(transformId, scopeKey);
                    if (settings.Json) WriteJson(node);
                    else LogReviewNode(node);
                    break;
                case TransformReviewKeys.ValidationKind:
                case TransformReviewKeys.ValidationGroupKind:
                    var finding = GetReviewChildrenPage(
                        service,
                        transformId,
                        decoded.Kind,
                        scopeKey,
                        settings.Page ?? 1,
                        settings.Limit,
                        settings.Target.TrimToNull());
                    if (settings.Json) WriteJson(finding);
                    else LogReviewChildren(finding);
                    break;
                }
            }
            catch (KeyNotFoundException exception) {
                throw new FileNotFoundException(exception.Message, exception);
            }
            return Task.FromResult(0);
        }

        /// <summary>
        /// Outputs recorded decisions and feedback, optionally filtered to one review subtree.
        /// </summary>
        private void OutputReviewDecisions(
            TransformService service,
            string transformId,
            TransformReviewSettings settings)
        {
            var scopeKey = settings.Scope.TrimToNull();
            TransformReviewDecisionList result;
            try {
                result = service.GetTransformReviewDecisions(
                    transformId,
                    scopeKey);
            }
            catch (KeyNotFoundException exception) {
                throw new FileNotFoundException(exception.Message, exception);
            }
            if (settings.Json) {
                WriteJson(result);
                return;
            }
            if (result.Decisions.Count == 0) {
                LogInfo("No recorded review decisions.");
                return;
            }
            LogReviewDecisions(result);
        }

        /// <summary>
        /// Applies one decision to the current review.
        /// </summary>
        private void ApplyReviewDecision(
            TransformService service,
            string transformId,
            TransformReviewSettings settings)
        {
            var scopeKey = settings.Scope.Trim();
            var scopeKind = DecodeReviewScope(scopeKey).Kind;
            TransformReviewState updated;
            try {
                if (settings.Clear) {
                    updated = service.ClearCurrentTransformReviewDecision(
                        transformId,
                        new TransformReviewScope(scopeKey));
                }
                else {
                    updated = service.SaveCurrentTransformReviewDecision(
                        transformId,
                        new TransformReviewDecisionInput(
                            scopeKey,
                            settings.Approve
                                ? TransformReviewDecisionKinds.Approved
                                : TransformReviewDecisionKinds.ChangesRequested,
                            settings.RequestChanges));
                }
            }
            catch (KeyNotFoundException exception) {
                throw new FileNotFoundException(exception.Message, exception);
            }
            if (settings.Json) {
                WriteJson(updated);
                return;
            }
            var summary = service.GetTransformReviewScopeSummary(
                transformId,
                scopeKey);
            if (settings.Clear) {
                LogInfo($"Cleared the recorded decision for `{summary.Label}`.");
                return;
            }
            if (scopeKind is TransformReviewKeys.ValidationKind
                or TransformReviewKeys.ValidationTargetKind) {
                LogInfo($"Changes requested for `{summary.Label}`.");
                LogInfo("Feedback for this exact item will be provided to the next transform iteration.");
                return;
            }
            var locations = summary.LocationCount == 1 ? "1 location" : $"{summary.LocationCount} locations";
            if (settings.Approve) {
                LogInfo($"Approved `{summary.Label}` ({locations}).");
                return;
            }
            LogInfo($"Changes requested for `{summary.Label}` ({locations}).");
            LogInfo("Feedback will be provided to the next transform iteration.");
        }

        /// <summary>
        /// Decodes one exact server-issued review scope key.
        /// </summary>
        private static TransformReviewDecodedKey DecodeReviewScope(string scopeKey)
        {
            try {
                return TransformReviewKeys.Decode(scopeKey);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException) {
                throw new FileNotFoundException(
                    $"Review scope `{scopeKey}` was not found.",
                    exception);
            }
        }

        /// <summary>
        /// Explicit CLI-only recursive expansion over the generic review APIs.
        /// </summary>
        private sealed record ReviewCliExpansion
        {
            /// <summary>
            /// Stable operation name.
            /// </summary>
            public string Operation { get; init; } = "review.expansion";
            /// <summary>
            /// Children or details expansion level.
            /// </summary>
            public string Level { get; init; }
            /// <summary>
            /// Selected scope kind, or null for the complete review page.
            /// </summary>
            public string ScopeKind { get; init; }
            /// <summary>
            /// Selected scope key, or null for the complete review page.
            /// </summary>
            public string ScopeKey { get; init; }
            /// <summary>
            /// Canonical review page supplying every structural summary.
            /// </summary>
            public TransformReviewPage Page { get; init; }
            /// <summary>
            /// Fully traversed paged children keyed by their parent scope.
            /// </summary>
            public IReadOnlyDictionary<string, ReviewCliChildren> Children { get; init; }
                = new Dictionary<string, ReviewCliChildren>(StringComparer.Ordinal);
            /// <summary>
            /// Exact change or leaf details keyed by canonical scope.
            /// </summary>
            public IReadOnlyDictionary<string, TransformReviewNodeDetail> Nodes { get; init; }
                = new Dictionary<string, TransformReviewNodeDetail>(StringComparer.Ordinal);
        }

        /// <summary>
        /// One fully traversed child collection in a CLI expansion.
        /// </summary>
        private sealed record ReviewCliChildren(
            string ParentKind,
            string ParentKey,
            int TotalCount,
            IReadOnlyList<TransformReviewChildItem> Items);

        /// <summary>
        /// Traverses selected review children and optionally exact leaf details.
        /// </summary>
        private static ReviewCliExpansion ExpandReview(
            TransformService service,
            string transformId,
            TransformReviewPage page,
            string scopeKind,
            string scopeKey,
            string targetId,
            int pageSize,
            bool includeLeafDetails,
            CancellationToken cancellationToken)
        {
            var changeKeys = new HashSet<string>(StringComparer.Ordinal);
            var visitedGroupKeys = new HashSet<string>(StringComparer.Ordinal);
            var validationGroups = new Dictionary<string, TransformReviewValidationGroup>(
                StringComparer.Ordinal);
            var directValidations = new Dictionary<string, TransformReviewValidationFinding>(
                StringComparer.Ordinal);
            var exactNodeKeys = new HashSet<string>(StringComparer.Ordinal);
            void AddGroupChanges(string groupKey)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!visitedGroupKeys.Add(groupKey)) {
                    throw new InvalidDataException(
                        $"Review change-group hierarchy repeats `{groupKey}`.");
                }
                var group = page.Review.Groups.GetValueOrDefault(groupKey)
                    ?? throw new FileNotFoundException($"review group `{groupKey}` was not found.");
                foreach (var changeKey in group.ChangeKeys) {
                    if (targetId is null
                        || page.Review.Changes[changeKey].TargetIds.Contains(
                            targetId,
                            StringComparer.OrdinalIgnoreCase)) {
                        changeKeys.Add(changeKey);
                    }
                }
                foreach (var childKey in group.ChildGroupKeys) AddGroupChanges(childKey);
            }
            void AddValidationChildren(TransformReviewValidationFinding validation)
            {
                if (validation.Groups.Count == 0) {
                    if (targetId is null
                        || validation.DirectTargetIds.Contains(
                            targetId,
                            StringComparer.OrdinalIgnoreCase)) {
                        directValidations[validation.ScopeKey] = validation;
                    }
                    return;
                }
                foreach (var group in validation.Groups) {
                    if (targetId is not null
                        && !group.TargetIds.Contains(targetId, StringComparer.OrdinalIgnoreCase)) {
                        continue;
                    }
                    validationGroups[group.ScopeKey] = group;
                }
            }
            if (scopeKind is null) {
                foreach (var changeKey in page.Review.Changes.Keys) {
                    if (targetId is null
                        || page.Review.Changes[changeKey].TargetIds.Contains(
                            targetId,
                            StringComparer.OrdinalIgnoreCase)) {
                        changeKeys.Add(changeKey);
                    }
                }
                foreach (var validation in page.Findings.Validations) {
                    AddValidationChildren(validation);
                }
            }
            else if (scopeKind is TransformReviewKeys.GroupKind) {
                AddGroupChanges(scopeKey);
            }
            else if (scopeKind is TransformReviewKeys.ChangeKind) {
                if (!page.Review.Changes.ContainsKey(scopeKey)) {
                    throw new FileNotFoundException($"review change `{scopeKey}` was not found.");
                }
                changeKeys.Add(scopeKey);
            }
            else if (scopeKind is TransformReviewKeys.ValidationKind) {
                var validation = page.Findings.Validations.SingleOrDefault(item =>
                    string.Equals(item.ScopeKey, scopeKey, StringComparison.Ordinal))
                    ?? throw new FileNotFoundException($"review validation `{scopeKey}` was not found.");
                AddValidationChildren(validation);
            }
            else if (scopeKind is TransformReviewKeys.ValidationGroupKind) {
                var group = page.Findings.Validations
                    .SelectMany(validation => validation.Groups)
                    .SingleOrDefault(item =>
                        string.Equals(item.ScopeKey, scopeKey, StringComparison.Ordinal))
                    ?? throw new FileNotFoundException($"review validation group `{scopeKey}` was not found.");
                if (targetId is null
                    || group.TargetIds.Contains(targetId, StringComparer.OrdinalIgnoreCase)) {
                    validationGroups[group.ScopeKey] = group;
                }
            }
            else if (scopeKind is TransformReviewKeys.LocationKind
                or TransformReviewKeys.ValidationTargetKind) {
                exactNodeKeys.Add(scopeKey);
            }
            else {
                throw new FileNotFoundException($"Review scope `{scopeKey}` was not found.");
            }
            var children = new Dictionary<string, ReviewCliChildren>(StringComparer.Ordinal);
            var nodes = new Dictionary<string, TransformReviewNodeDetail>(StringComparer.Ordinal);
            foreach (var changeKey in changeKeys.OrderBy(key => key, StringComparer.Ordinal)) {
                cancellationToken.ThrowIfCancellationRequested();
                nodes[changeKey] = service.GetTransformReviewNode(transformId, changeKey);
                var expanded = ReadAllReviewChildren(
                    service,
                    transformId,
                    TransformReviewKeys.ChangeKind,
                    changeKey,
                    targetId,
                    pageSize,
                    cancellationToken);
                children[changeKey] = expanded;
                if (includeLeafDetails) {
                    foreach (var item in expanded.Items) exactNodeKeys.Add(item.ScopeKey);
                }
            }
            foreach (var validation in directValidations.Values.OrderBy(
                item => item.ScopeKey,
                StringComparer.Ordinal)) {
                cancellationToken.ThrowIfCancellationRequested();
                var expanded = ReadAllReviewChildren(
                    service,
                    transformId,
                    TransformReviewKeys.ValidationKind,
                    validation.ScopeKey,
                    targetId,
                    pageSize,
                    cancellationToken);
                children[validation.ScopeKey] = expanded;
                if (includeLeafDetails) {
                    foreach (var item in expanded.Items) exactNodeKeys.Add(item.ScopeKey);
                }
            }
            foreach (var group in validationGroups.Values.OrderBy(
                item => item.ScopeKey,
                StringComparer.Ordinal)) {
                cancellationToken.ThrowIfCancellationRequested();
                var expanded = ReadAllReviewChildren(
                    service,
                    transformId,
                    TransformReviewKeys.ValidationGroupKind,
                    group.ScopeKey,
                    targetId,
                    pageSize,
                    cancellationToken);
                children[group.ScopeKey] = expanded;
                if (includeLeafDetails) {
                    foreach (var item in expanded.Items) exactNodeKeys.Add(item.ScopeKey);
                }
            }
            foreach (var nodeKey in exactNodeKeys.OrderBy(key => key, StringComparer.Ordinal)) {
                cancellationToken.ThrowIfCancellationRequested();
                nodes[nodeKey] = service.GetTransformReviewNode(transformId, nodeKey);
            }
            return new ReviewCliExpansion {
                Level = includeLeafDetails ? "details" : "children",
                ScopeKind = scopeKind,
                ScopeKey = scopeKey,
                Page = page,
                Children = children,
                Nodes = nodes
            };
        }

        /// <summary>
        /// Reads every cursor page for one explicit CLI expansion.
        /// </summary>
        private static ReviewCliChildren ReadAllReviewChildren(
            TransformService service,
            string transformId,
            string parentKind,
            string parentKey,
            string targetId,
            int pageSize,
            CancellationToken cancellationToken)
        {
            var items = new List<TransformReviewChildItem>();
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string cursor = null;
            int totalCount = 0;
            do {
                cancellationToken.ThrowIfCancellationRequested();
                var page = service.GetTransformReviewChildren(
                    transformId,
                    parentKey,
                    targetId,
                    cursor,
                    pageSize);
                if (page.ParentKind != parentKind || page.ParentKey != parentKey) {
                    throw new InvalidDataException(
                        $"Review child page for `{parentKey}` returned mismatched ownership.");
                }
                totalCount = page.TotalCount;
                items.AddRange(page.Items);
                cursor = page.NextCursor;
                if (cursor is not null && !cursors.Add(cursor)) {
                    throw new InvalidDataException(
                        $"Review child pages for `{parentKey}` contain a cursor cycle.");
                }
            } while (cursor is not null);
            if (items.Count != totalCount) {
                throw new InvalidDataException(
                    $"Review child expansion for `{parentKey}` returned {items.Count} of {totalCount} items.");
            }
            return new ReviewCliChildren(parentKind, parentKey, totalCount, items);
        }

        /// <summary>
        /// Selects one cursor page while preserving the CLI page option.
        /// </summary>
        private static TransformReviewChildPage GetReviewChildrenPage(
            TransformService service,
            string transformId,
            string parentKind,
            string parentKey,
            int page,
            int? limit,
            string targetId = null)
        {
            var selectedPage = Math.Max(1, page);
            var pageSize = limit ?? 50;
            string cursor = null;
            TransformReviewChildPage result = null;
            for (var current = 1; current <= selectedPage; current++) {
                result = service.GetTransformReviewChildren(
                    transformId,
                    parentKey,
                    targetId,
                    cursor,
                    pageSize);
                if (current == selectedPage || result.NextCursor is null) return result;
                cursor = result.NextCursor;
            }
            return result;
        }

        /// <summary>
        /// Logs the compact canonical review page.
        /// </summary>
        private void LogReview(TransformReviewPageIndex review)
        {
            LogInfo($"{review.TransformName}: review");
            LogInfo($"  id: {review.TransformId}");
            LogInfo($"  changed files: {review.DiffSummary.ChangedFileCount}");
            LogInfo($"  lines: +{review.DiffSummary.AddedLineCount}/-{review.DiffSummary.DeletedLineCount}");
            LogInfo($"  groups: status={review.Status}, roots={review.RootGroupKeys.Count}, " +
                $"changes={review.ChangeCount}, edits={review.EditCount}, files={review.FileCount}");
            if (!string.IsNullOrWhiteSpace(review.Reason)) LogInfo($"    reason: {review.Reason}");
            foreach (var rootKey in review.RootGroupKeys) {
                LogReviewGroup(review, rootKey, "    ");
            }
        }

        /// <summary>
        /// Logs one explicit generic review expansion.
        /// </summary>
        private void LogReviewExpansion(ReviewCliExpansion expansion)
        {
            LogReview(expansion.Page.Review);
            LogReviewFindings(expansion.Page.Findings);
            LogInfo($"  expansion: {expansion.Level}");
            LogInfo($"  child collections: {expansion.Children.Count}");
            LogInfo($"  child items: {expansion.Children.Values.Sum(children => children.Items.Count)}");
            LogInfo($"  exact nodes: {expansion.Nodes.Count}");
        }

        /// <summary>
        /// Logs one recursive review group and its expanded descendants.
        /// </summary>
        private void LogReviewGroup(
            TransformReviewPageIndex review,
            string groupKey,
            string indent)
        {
            var group = review.Groups[groupKey];
            LogInfo($"{indent}group {group.Label}: children={group.ChildGroupKeys.Count}, " +
                $"changes={group.ChangeKeys.Count}, edits={group.EditCount}, key={groupKey}");
            foreach (var childKey in group.ChildGroupKeys) {
                LogReviewGroup(review, childKey, indent + "  ");
            }
            foreach (var changeKey in group.ChangeKeys) {
                var change = review.Changes[changeKey];
                LogInfo($"{indent}  change {change.Label}: locations={change.Stats.LocationCount}, " +
                    $"files={change.Stats.FileCount}, key={changeKey}");
            }
        }

        /// <summary>
        /// Logs current recorded decisions and requested feedback.
        /// </summary>
        private void LogReviewDecisions(TransformReviewDecisionList result)
        {
            LogInfo("Review decisions:");
            foreach (var decision in result.Decisions) {
                var decisionLabel = decision.Decision is TransformReviewDecisionKinds.ChangesRequested
                    ? "changes requested"
                    : "approved";
                LogInfo($"    {decisionLabel}: {decision.Label}");
                if (!string.IsNullOrWhiteSpace(decision.Feedback)) {
                    foreach (var line in StringUtils.NormalizeLineEndings(decision.Feedback).Trim().Split('\n')) {
                        LogInfo($"      {line}");
                    }
                }
            }
        }

        /// <summary>
        /// Logs validation findings and deterministic result groups.
        /// </summary>
        private void LogReviewFindings(TransformReviewFindingTree findings)
        {
            LogInfo($"  findings: {findings.Validations.Count}");
            foreach (var validation in findings.Validations) {
                LogInfo($"    validation {validation.ValidationId}: failed={validation.FailedTargetCount}, " +
                    $"missing={validation.MissingTargetCount}, key={validation.ScopeKey}");
                foreach (var group in validation.Groups) {
                    LogInfo($"      group {group.Label}: targets={group.TargetCount}, key={group.ScopeKey}");
                }
            }
        }

        /// <summary>
        /// Logs one cursor-paged review child collection.
        /// </summary>
        private void LogReviewChildren(TransformReviewChildPage page)
        {
            LogInfo($"{page.TransformName}: review children");
            LogInfo($"  id: {page.TransformId}");
            LogInfo($"  parent: {page.ParentKind} {page.ParentKey}");
            LogInfo($"  children: {page.Items.Count} of {page.TotalCount}");
            foreach (var item in page.Items) {
                if (item.Location is not null) {
                    LogInfo($"    location {item.Location.File}:{item.Location.Line}, key={item.ScopeKey}");
                }
                else if (item.ValidationGroup is not null) {
                    LogInfo($"    validation-group {item.ValidationGroup.Label}: " +
                        $"targets={item.ValidationGroup.TargetCount}, key={item.ScopeKey}");
                }
                else if (item.ValidationTarget is not null) {
                    var target = item.ValidationTarget;
                    var exitCode = target.ExitCode is null ? "" : $", exit={target.ExitCode}";
                    LogInfo($"    validation-target {target.TargetId}: status={target.Status}{exitCode}, key={item.ScopeKey}");
                    if (!string.IsNullOrWhiteSpace(target.ExecutedCommand ?? target.ContractCommand)) {
                        LogInfo($"      command: {target.ExecutedCommand ?? target.ContractCommand}");
                    }
                }
            }
        }

        /// <summary>
        /// Logs one review node with a selected child page.
        /// </summary>
        private void LogReviewScope(
            TransformReviewNodeDetail node,
            TransformReviewChildPage children)
        {
            LogReviewNode(node);
            LogReviewChildren(children);
        }

        /// <summary>
        /// Logs one exact review node.
        /// </summary>
        private void LogReviewNode(TransformReviewNodeDetail detail)
        {
            LogInfo($"{detail.TransformName}: review {detail.ScopeKind}");
            LogInfo($"  id: {detail.TransformId}");
            LogInfo($"  key: {detail.ScopeKey}");
            if (detail.Change is not null) {
                LogInfo($"  change: {detail.Change.Label}");
            }
            if (detail.Location is not null) {
                LogInfo($"  location: {detail.Location.File}:{detail.Location.Line}");
            }
            if (detail.ValidationTarget is not null) {
                LogInfo($"  target: {detail.ValidationTarget.TargetId}");
                LogInfo($"  status: {detail.ValidationTarget.Status}");
                if (detail.ValidationTarget.ExitCode is int exitCode) {
                    LogInfo($"  exit code: {exitCode}");
                }
                if (!string.IsNullOrWhiteSpace(detail.OutputPath)) {
                    LogInfo($"  output: {detail.OutputPath}");
                }
                else if (detail.OutputUnavailable) {
                    LogInfo("  output: unavailable");
                }
            }
        }
    }
}
