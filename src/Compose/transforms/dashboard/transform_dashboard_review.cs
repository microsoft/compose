////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_review.cs
//
//  Abstract:
//      Dashboard-only review wire projections and validation-detail read models.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Compose.ChangeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Revision-consistent review page payload.
    /// </summary>
    internal sealed record TransformReviewPage
    {
        /// <summary>
        /// Resource operation name.
        /// </summary>
        public string Operation { get; init; } = "review.page";
        /// <summary>
        /// Stable transform identity.
        /// </summary>
        public string TransformId { get; init; }
        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }
        /// <summary>
        /// Last event sequence included in every page projection.
        /// </summary>
        public long LastEventSequence { get; init; }
        /// <summary>
        /// Stable validation finding projection revision.
        /// </summary>
        public string FindingsRevision { get; init; }
        /// <summary>
        /// Canonical code-change review index.
        /// </summary>
        public TransformReviewPageIndex Review { get; init; }
        /// <summary>
        /// Current generated summary for the represented Review.
        /// </summary>
        public TransformReviewSummary Summary { get; init; }
        /// <summary>
        /// Prefilled authoring fields, present only when this review can receive its first contract.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformContractAuthoringRequest ContractCreationDefaults { get; init; }
        /// <summary>
        /// Mutable decisions loaded with the review index.
        /// </summary>
        public TransformReviewDecisionList DecisionState { get; init; }
        /// <summary>
        /// Validation findings loaded with the review index.
        /// </summary>
        public TransformReviewFindingTree Findings { get; init; }
    }

    /// <summary>
    /// Dashboard-only compact review index with lazy change details omitted.
    /// </summary>
    /// <param name="Operation">Resource operation name.</param>
    /// <param name="TransformId">Stable transform identity.</param>
    /// <param name="TransformName">Human-readable transform name.</param>
    /// <param name="LastEventSequence">Last represented event sequence.</param>
    /// <param name="SourceIterationId">Latest represented transform iteration.</param>
    /// <param name="ReviewRevision">Stable review content identity.</param>
    /// <param name="Status">Review group readiness status.</param>
    /// <param name="Reason">Optional non-ready reason.</param>
    /// <param name="RootGroupKeys">Ordered root group keys.</param>
    /// <param name="Groups">Recursive groups keyed by canonical identity.</param>
    /// <param name="Changes">Changes keyed by canonical identity.</param>
    /// <param name="ChangeCount">Total mechanical change-group count.</param>
    /// <param name="EditCount">Total concrete edit count.</param>
    /// <param name="FileCount">Total distinct changed-file count.</param>
    /// <param name="DiffSummary">Transform-wide diff totals.</param>
    internal sealed record TransformReviewPageIndex(
        string Operation,
        string TransformId,
        string TransformName,
        long LastEventSequence,
        long? SourceIterationId,
        string ReviewRevision,
        string Status,
        string Reason,
        IReadOnlyList<string> RootGroupKeys,
        IReadOnlyDictionary<string, TransformReviewPageGroup> Groups,
        IReadOnlyDictionary<string, TransformReviewPageChange> Changes,
        int ChangeCount,
        int EditCount,
        int FileCount,
        TransformReviewDiffSummary DiffSummary);

    /// <summary>
    /// Dashboard review group whose canonical key is supplied by its containing dictionary.
    /// </summary>
    /// <param name="GroupId">Stable semantic, built-in, or system group identity.</param>
    /// <param name="ParentKey">Parent group key.</param>
    /// <param name="ChildGroupKeys">Ordered child group keys.</param>
    /// <param name="Label">Human-readable group label.</param>
    /// <param name="Description">Optional group description.</param>
    /// <param name="Kind">Group classification kind.</param>
    /// <param name="ChangeKeys">Ordered canonical change keys.</param>
    /// <param name="EditCount">Total represented mechanical edits.</param>
    /// <param name="Stats">Canonical aggregate facts for the complete group subtree.</param>
    internal sealed record TransformReviewPageGroup(
        string GroupId,
        string ParentKey,
        IReadOnlyList<string> ChildGroupKeys,
        string Label,
        string Description,
        string Kind,
        IReadOnlyList<string> ChangeKeys,
        int EditCount,
        TransformReviewPageStats Stats);

    /// <summary>
    /// Compact dashboard review change with aggregate facts for lazy detail loading.
    /// </summary>
    /// <param name="EditGroupId">Persisted edit-group identity.</param>
    /// <param name="Label">Semantic change label.</param>
    /// <param name="FileKeys">Distinct target/file identities represented by the change.</param>
    /// <param name="FileScopeKeys">Canonical review file scopes aligned with file identities.</param>
    /// <param name="TargetIds">Distinct target identities represented by the change.</param>
    /// <param name="Stats">Transform-wide aggregate facts for the change.</param>
    /// <param name="TargetLocationCounts">Location counts aligned with target identities.</param>
    /// <param name="TargetFileCounts">File counts aligned with target identities.</param>
    /// <param name="TargetAddedLineCounts">Added-line counts aligned with target identities.</param>
    /// <param name="TargetDeletedLineCounts">Deleted-line counts aligned with target identities.</param>
    /// <param name="IsUnclassified">Whether the change lacks a reliable semantic classification.</param>
    /// <param name="SearchText">Normalized text covering lazy location and evidence fields.</param>
    internal sealed record TransformReviewPageChange(
        string EditGroupId,
        string Label,
        IReadOnlyList<string> FileKeys,
        IReadOnlyList<string> FileScopeKeys,
        IReadOnlyList<string> TargetIds,
        TransformReviewPageStats Stats,
        IReadOnlyList<int> TargetLocationCounts,
        IReadOnlyList<int> TargetFileCounts,
        IReadOnlyList<int> TargetAddedLineCounts,
        IReadOnlyList<int> TargetDeletedLineCounts,
        bool IsUnclassified,
        string SearchText);

    /// <summary>
    /// Aggregate review facts retained without eager location hydration.
    /// </summary>
    /// <param name="LocationCount">Number of represented locations.</param>
    /// <param name="FileCount">Number of represented files.</param>
    /// <param name="AddedLineCount">Number of represented added lines.</param>
    /// <param name="DeletedLineCount">Number of represented deleted lines.</param>
    internal sealed record TransformReviewPageStats(
        int LocationCount,
        int FileCount,
        int AddedLineCount,
        int DeletedLineCount);

    /// <summary>
    /// One cursor-paged child collection for any review parent scope.
    /// </summary>
    internal sealed record TransformReviewChildPage
    {
        /// <summary>
        /// Resource operation name.
        /// </summary>
        public string Operation { get; init; } = "review.children";
        /// <summary>
        /// Stable transform identity.
        /// </summary>
        public string TransformId { get; init; }
        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }
        /// <summary>
        /// Last represented event sequence.
        /// </summary>
        public long LastEventSequence { get; init; }
        /// <summary>
        /// Stable code-change review revision.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReviewRevision { get; init; }
        /// <summary>
        /// Stable validation finding revision.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FindingsRevision { get; init; }
        /// <summary>
        /// Parent scope kind.
        /// </summary>
        public string ParentKind { get; init; }
        /// <summary>
        /// Parent scope key.
        /// </summary>
        public string ParentKey { get; init; }
        /// <summary>
        /// Optional exact target filter.
        /// </summary>
        public string TargetId { get; init; }
        /// <summary>
        /// Child representation selected for code-review parents.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Projection { get; init; }
        /// <summary>
        /// Cursor supplied for this page.
        /// </summary>
        public string Cursor { get; init; }
        /// <summary>
        /// Cursor for the next page.
        /// </summary>
        public string NextCursor { get; init; }
        /// <summary>
        /// Maximum requested rows.
        /// </summary>
        public int PageSize { get; init; }
        /// <summary>
        /// Total matching children.
        /// </summary>
        public int TotalCount { get; init; }
        /// <summary>
        /// Whether another page remains.
        /// </summary>
        public bool HasNext => NextCursor is not null;
        /// <summary>
        /// Ordered child summaries.
        /// </summary>
        public IReadOnlyList<TransformReviewChildItem> Items { get; init; } = [];
    }

    /// <summary>
    /// One discriminated child summary within a review collection.
    /// </summary>
    internal sealed record TransformReviewChildItem
    {
        /// <summary>
        /// Child scope kind.
        /// </summary>
        public string Kind { get; init; }
        /// <summary>
        /// Canonical child scope key.
        /// </summary>
        public string ScopeKey { get; init; }
        /// <summary>
        /// Owning change key when the child is a location.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ChangeKey { get; init; }
        /// <summary>
        /// Location summary when this is a code child.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewLocation Location { get; init; }
        /// <summary>
        /// Changed-file summary when this is a grouped code child.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewFileSummary File { get; init; }
        /// <summary>
        /// Validation-target summary when this is an evidence child.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewValidationTargetSummary ValidationTarget { get; init; }

        /// <summary>
        /// Validation result group when this is a structural evidence child.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewValidationGroup ValidationGroup { get; init; }
    }

    /// <summary>
    /// Lightweight validation target summary used by paged review collections.
    /// </summary>
    internal sealed record TransformReviewValidationTargetSummary(
        string ScopeKey,
        string TargetId,
        string Status,
        string ContractCommand,
        string ExecutedCommand,
        int? ExitCode,
        string ContentRevision);

    /// <summary>
    /// One edit group's exact occurrence coverage within a changed file.
    /// </summary>
    internal sealed record TransformReviewFileSummary(
        string TargetId,
        string File,
        TransformReviewPageStats Stats);

    /// <summary>
    /// Exact detail for one discriminated review node.
    /// </summary>
    internal sealed record TransformReviewNodeDetail
    {
        /// <summary>
        /// Resource operation name.
        /// </summary>
        public string Operation { get; init; } = "review.node";
        /// <summary>
        /// Stable transform identity.
        /// </summary>
        public string TransformId { get; init; }
        /// <summary>
        /// Human-readable transform name.
        /// </summary>
        public string TransformName { get; init; }
        /// <summary>
        /// Last represented event sequence.
        /// </summary>
        public long LastEventSequence { get; init; }
        /// <summary>
        /// Stable code-change review revision.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ReviewRevision { get; init; }
        /// <summary>
        /// Stable validation finding revision.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FindingsRevision { get; init; }
        /// <summary>
        /// Exact scope kind.
        /// </summary>
        public string ScopeKind { get; init; }
        /// <summary>
        /// Exact scope key.
        /// </summary>
        public string ScopeKey { get; init; }
        /// <summary>
        /// Change metadata and aggregate evidence for a change node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewChange Change { get; init; }
        /// <summary>
        /// Issue summaries for a change node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewIssueSummary> Issues { get; init; }
        /// <summary>
        /// Pattern summaries for a change node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewPatternSummary> Patterns { get; init; }
        /// <summary>
        /// Region summaries for a change node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyDictionary<string, TransformReviewRegionFact> Regions { get; init; }
        /// <summary>
        /// Selected location for a location node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewLocation Location { get; init; }
        /// <summary>
        /// Selected locations represented by a grouped changed-file node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TransformReviewLocation> Locations { get; init; }
        /// <summary>
        /// Canonical changed-file patch represented by a grouped file node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformCurrentFileDiff File { get; init; }
        /// <summary>
        /// Unified diff for a location node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Diff { get; init; }
        /// <summary>
        /// Exact facts for a location node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ChangeFactRecord> ChangeFacts { get; init; }
        /// <summary>
        /// Selected validation target for an evidence node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformReviewValidationTargetSummary ValidationTarget { get; init; }
        /// <summary>
        /// Validated complete-output artifact path.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string OutputPath { get; init; }
        /// <summary>
        /// Whether an expected validation output artifact is unavailable.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OutputUnavailable { get; init; }
        /// <summary>
        /// Bounded validation output preview.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TransformDashboardValidationOutputPreview OutputPreview { get; init; }
    }

    /// <summary>
    /// Provides dashboard-only review wire-page and validation-detail reads.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Default review child representation for concrete edit locations.
        /// </summary>
        private const string ReviewLocationProjection = "locations";
        /// <summary>
        /// Review child representation grouping one edit change by affected file.
        /// </summary>
        private const string ReviewFileProjection = "files";
        /// <summary>
        /// Bounded diverse location sample for compact repeated changes.
        /// </summary>
        private const string ReviewRepresentativeProjection = "representatives";
        /// <summary>
        /// Maximum compact representatives returned for one change.
        /// </summary>
        private const int MaximumReviewRepresentativeCount = 3;

        /// <summary>
        /// Loads the complete review page from one database read snapshot.
        /// </summary>
        internal TransformReviewPage GetTransformReviewPage(string idOrName)
        {
            ValidateTransformReviewSelector(idOrName);
            if (TryLoadCachedTransformReviewPage(idOrName, out var cachedPage)) {
                return cachedPage;
            }
            var context = GetTransformReadContext(idOrName);
            var key = CreateTransformReviewIndexCacheKey(context);
            var slot = GetTransformReviewIndexCacheSlot(key);
            var database = TransformDatabase.OpenReadOnly(context.DatabaseFilePath);
            lock (slot.SyncRoot) {
                var buildStamp = TransformStorageStamp.Read(key.DatabasePath);
                TransformReviewIndex compactReview = null;
                var page = database.ExecuteReadSnapshot(() => {
                    TransformReviewTransformLoadObserver?.Invoke(databasePath);
                    var transform = database.LoadTransformSnapshot(context.StateDirectory, context.Id);
                    compactReview = BuildTransformReviewIndex(transform, database);
                    return BuildTransformReviewPage(transform, database, compactReview);
                });
                var completedStamp = TransformStorageStamp.Read(key.DatabasePath);
                if (buildStamp.IsCacheable && completedStamp == buildStamp) {
                    CacheTransformReviewIndex(
                        key,
                        slot,
                        buildStamp,
                        compactReview,
                        page.Findings);
                }
                return page;
            }
        }

        /// <summary>
        /// Reuses one storage-stable compact index while loading mutable review page state.
        /// </summary>
        private bool TryLoadCachedTransformReviewPage(
            string exactTransformId,
            out TransformReviewPage page)
        {
            page = null;
            if (databasePath is null) {
                return false;
            }
            var initialStamp = TransformStorageStamp.Read(databasePath);
            if (!initialStamp.IsCacheable
                || !TryLoadCachedTransformReviewIndex(exactTransformId, out var compactReview)) {
                return false;
            }
            var verifiedStamp = TransformStorageStamp.Read(databasePath);
            if (verifiedStamp != initialStamp) {
                return false;
            }
            var context = GetTransformReadContext(compactReview.TransformId);
            TryLoadCachedTransformReviewFindings(context, out var cachedFindings);
            var database = TransformDatabase.OpenReadOnly(context.DatabaseFilePath);
            var candidate = database.ExecuteReadSnapshot(() => {
                var transform = database.LoadTransformSnapshot(context.StateDirectory, context.Id);
                return BuildTransformReviewPage(
                    transform,
                    database,
                    compactReview,
                    cachedFindings);
            });
            if (TransformStorageStamp.Read(databasePath) != verifiedStamp) {
                return false;
            }
            var key = CreateTransformReviewIndexCacheKey(context);
            if (transformReviewIndexCache.TryGetSlot(key, out var slot)) {
                CacheTransformReviewFindings(
                    key,
                    slot,
                    verifiedStamp,
                    candidate.Findings);
            }
            page = candidate;
            return true;
        }

        /// <summary>
        /// Loads storage-current findings from the shared snapshot cache or builds one page snapshot.
        /// </summary>
        private TransformReviewFindingTree GetTransformReviewFindingsSnapshot(
            string idOrName)
        {
            if (TryLoadCachedTransformReviewFindings(idOrName, out var findings)) {
                return findings;
            }
            var context = GetTransformReadContext(idOrName);
            if (TryLoadCachedTransformReviewFindings(context, out findings)) {
                return findings;
            }
            var transform = GetTransform(context.Id);
            if (TransformQueueStateSemantics.IsRunning(transform.QueueState)) {
                var retainedDatabase = TransformDatabase.OpenReadOnly(context.DatabaseFilePath);
                var retained = retainedDatabase.ExecuteReadSnapshot(() => {
                    transform = retainedDatabase.LoadTransformSnapshot(
                        context.StateDirectory,
                        context.Id);
                    var published = retainedDatabase.LoadPublishedReviewFindings(transform);
                    return published is null
                        ? null
                        : published with {
                            LastEventSequence = retainedDatabase.LoadLastEventSequence(transform.Id)
                        };
                });
                if (retained is not null) {
                    return retained;
                }
                return CreateTransformReviewFindingTree(
                    transform,
                    retainedDatabase.LoadLastEventSequence(transform.Id),
                    []) with {
                        SourceIterationId = transform.QueueState.IterationId
                    };
            }
            var initialStamp = TransformStorageStamp.Read(context.DatabaseFilePath);
            var built = ReadTransformReviewValidationProjection(
                context.Id,
                (_, transform, lastEventSequence, rows) =>
                    CreateTransformReviewFindingTree(
                        transform,
                        lastEventSequence,
                        rows),
                validationId: null,
                targetIds: null);
            var completedStamp = TransformStorageStamp.Read(context.DatabaseFilePath);
            if (initialStamp.IsCacheable && completedStamp == initialStamp) {
                RefreshTransformReviewFindingsSnapshot(
                    context.Id,
                    built,
                    completedStamp);
            }
            return built;
        }

        /// <summary>
        /// Refreshes findings in an existing storage-current shared review cache entry.
        /// </summary>
        private void RefreshTransformReviewFindingsSnapshot(
            string idOrName,
            TransformReviewFindingTree findings,
            TransformStorageStamp storageStamp)
        {
            var context = GetTransformReadContext(idOrName);
            var key = CreateTransformReviewIndexCacheKey(context);
            if (!transformReviewIndexCache.TryGetSlot(key, out var slot)) {
                return;
            }
            CacheTransformReviewFindings(
                key,
                slot,
                storageStamp,
                findings);
        }

        /// <summary>
        /// Attaches mutable decisions and findings to one immutable compact review index.
        /// </summary>
        private TransformReviewPage BuildTransformReviewPage(
            Transform transform,
            TransformDatabase database,
            TransformReviewIndex compactReview,
            TransformReviewFindingTree cachedFindings = null)
        {
            var review = compactReview;
            if (review.SourceIterationId is long sourceIterationId) {
                review = review with {
                    DecisionState = database.LoadReviewState(transform, sourceIterationId)
                };
            }
            var iterationRunning = TransformQueueStateSemantics.IsRunning(transform.QueueState);
            var retainingPublishedReview = iterationRunning
                && review.SourceIterationId is long reviewIterationId
                && IsPublishedReviewSource(transform, reviewIterationId);
            var retainedFindings = retainingPublishedReview
                ? cachedFindings ?? database.LoadPublishedReviewFindings(transform)
                : null;
            var findings = (retainedFindings ?? CreateTransformReviewFindingTree(
                    transform,
                    review.LastEventSequence,
                    iterationRunning
                        ? []
                        : LoadTransformReviewValidationFindings(
                            database,
                            transform,
                            validationId: null,
                            targetIds: null))) with {
                            LastEventSequence = review.LastEventSequence,
                            SourceIterationId = review.SourceIterationId
                        };
            var summary = (retainingPublishedReview
                    ? database.LoadPublishedReviewSummary(transform)
                    : null)
                ?? database.LoadReviewSummary(transform);
            if (!retainingPublishedReview
                && transform.QueueState.Cancellation is TransformCancellation.SkipReview) {
                summary = null;
            }
            if (!TransformReviewSummaryMatchesRevisions(
                summary,
                review.SourceIterationId,
                review.ReviewRevision,
                findings.FindingsRevision)) {
                summary = null;
            }
            var decisions = CreateTransformReviewDecisionList(
                review,
                findings,
                scopeKind: null,
                scopeKey: null);
            return new TransformReviewPage {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = review.LastEventSequence,
                FindingsRevision = findings.FindingsRevision,
                Review = CreateTransformReviewPageIndex(review),
                Summary = summary,
                ContractCreationDefaults = GetReviewContractCreationDefaults(transform, database),
                DecisionState = decisions,
                Findings = findings
            };
        }

        /// <summary>
        /// Creates the normalized wire projection without changing the canonical cached index.
        /// </summary>
        internal static TransformReviewPageIndex CreateTransformReviewPageIndex(
            TransformReviewIndex review)
        {
            var changes = new Dictionary<string, TransformReviewPageChange>(StringComparer.Ordinal);
            foreach (var item in review.Changes.OrderBy(item => item.Key, StringComparer.Ordinal)) {
                var locations = item.Value.LocationKeys
                    .Select(key => review.Locations[key])
                    .ToList();
                var issues = item.Value.IssueKeys
                    .Select(key => review.Issues[key])
                    .ToList();
                var patterns = item.Value.PatternKeys
                    .Select(key => review.Patterns[key])
                    .ToList();
                var files = locations
                    .GroupBy(
                        location => CreateReviewFileKey(location.TargetId, location.File),
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group => (
                        Key: group.Key,
                        Location: group.First()))
                    .OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var aggregateAddedLineCount = locations.Sum(location =>
                    Math.Max(0, location.NewCount));
                var aggregateDeletedLineCount = locations.Sum(location =>
                    Math.Max(0, location.OldCount));
                var targetStats = locations
                    .GroupBy(location => location.TargetId, StringComparer.OrdinalIgnoreCase)
                    .Select(group => (
                        TargetId: group.Key,
                        Stats: CreateReviewPageStats(
                            group,
                            item.Value,
                            allowAddedFallback: aggregateAddedLineCount == 0,
                            allowDeletedFallback: aggregateDeletedLineCount == 0)))
                    .OrderBy(item => item.TargetId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                changes.Add(item.Key, new TransformReviewPageChange(
                    item.Value.EditGroupId,
                    item.Value.Label,
                    [.. files.Select(file => file.Key)],
                    [.. files.Select(file => TransformReviewKeys.EncodeChangeFile(
                        item.Key,
                        file.Location.TargetId,
                        file.Location.File))],
                    [.. targetStats.Select(item => item.TargetId)],
                    CreateReviewPageStats(locations, item.Value),
                    [.. targetStats.Select(item => item.Stats.LocationCount)],
                    [.. targetStats.Select(item => item.Stats.FileCount)],
                    [.. targetStats.Select(item => item.Stats.AddedLineCount)],
                    [.. targetStats.Select(item => item.Stats.DeletedLineCount)],
                    item.Value.IsUnclassified,
                    CreateReviewSearchText(item.Value, locations, issues, patterns)));
            }
            var groups = review.Groups
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .ToDictionary(
                    item => item.Key,
                    item => new TransformReviewPageGroup(
                        item.Value.GroupId,
                        item.Value.ParentKey,
                        item.Value.ChildGroupKeys,
                        item.Value.Label,
                        item.Value.Description,
                        item.Value.Kind,
                        item.Value.ChangeKeys,
                        item.Value.EditCount,
                        new TransformReviewPageStats(
                            item.Value.LocationCount,
                            item.Value.FileCount,
                            item.Value.AddedLineCount,
                            item.Value.DeletedLineCount)),
                    StringComparer.Ordinal);
            return new TransformReviewPageIndex(
                review.Operation,
                review.TransformId,
                review.TransformName,
                review.LastEventSequence,
                review.SourceIterationId,
                review.ReviewRevision,
                review.Status,
                review.Reason,
                review.RootGroupKeys,
                groups,
                changes,
                review.ChangeCount,
                review.EditCount,
                review.FileCount,
                review.DiffSummary);
        }

        /// <summary>
        /// Loads one cursor-bounded child collection for any review parent scope.
        /// </summary>
        internal TransformReviewChildPage GetTransformReviewChildren(
            string idOrName,
            string parentKey,
            string targetId,
            string cursor,
            int limit,
            string expectedRevision = null,
            string projection = null)
        {
            ValidateTransformReviewSelector(idOrName);
            var parentKind = TransformReviewKeys.Decode(parentKey).Kind;
            if (limit is < 1 or > 1000) {
                throw new ArgumentOutOfRangeException(
                    nameof(limit),
                    "Review child page size must be between 1 and 1000.");
            }
            if (parentKind is TransformReviewKeys.GroupKind
                or TransformReviewKeys.ChangeKind) {
                projection = NormalizeReviewCodeChildProjection(projection);
                var index = GetTransformReviewIndex(idOrName);
                ValidateTransformReviewChildRevision(
                    expectedRevision,
                    index.ReviewRevision,
                    revisionKind: "review");
                return CreateTransformReviewCodeChildrenPage(
                        index,
                        parentKind,
                        parentKey,
                        targetId,
                        cursor,
                        limit,
                        projection);
            }
            if (parentKind is TransformReviewKeys.ValidationKind
                or TransformReviewKeys.ValidationGroupKind) {
                projection = NormalizeReviewCodeChildProjection(projection);
                if (projection is not ReviewLocationProjection) {
                    throw new ArgumentException(
                        "Validation review children only support the locations projection.",
                        nameof(projection));
                }
                var findings = GetTransformReviewFindingsSnapshot(idOrName);
                ValidateTransformReviewChildRevision(
                    expectedRevision,
                    findings.FindingsRevision,
                    revisionKind: "findings");
                return CreateTransformReviewValidationChildrenPage(
                        findings,
                        parentKind,
                        parentKey,
                        targetId,
                        cursor,
                        limit);
            }
            throw new TransformReviewRequestException(
                TransformReviewErrorCodes.ChildCursorInvalid,
                $"Review scope `{parentKind}` does not expose children.",
                nameof(parentKey));
        }

        /// <summary>
        /// Normalizes one supported code-review child representation.
        /// </summary>
        private static string NormalizeReviewCodeChildProjection(string projection)
        {
            projection = projection.TrimToNull() ?? ReviewLocationProjection;
            if (projection is ReviewLocationProjection
                or ReviewFileProjection
                or ReviewRepresentativeProjection) {
                return projection;
            }
            throw new ArgumentException(
                $"Review child projection `{projection}` is not supported.",
                nameof(projection));
        }

        /// <summary>
        /// Rejects an initial child request bound to an older review projection.
        /// </summary>
        private static void ValidateTransformReviewChildRevision(
            string expectedRevision,
            string currentRevision,
            string revisionKind)
        {
            if (string.IsNullOrWhiteSpace(expectedRevision)
                || string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal)) {
                return;
            }
            throw new TransformReviewConflictException(
                revisionKind is "findings"
                    ? TransformReviewErrorCodes.FindingsProjectionChanged
                    : TransformReviewErrorCodes.ProjectionChanged,
                "Review projection changed while loading children.");
        }

        /// <summary>
        /// Creates one cursor page of location summaries for a group or change.
        /// </summary>
        internal static TransformReviewChildPage CreateTransformReviewCodeChildrenPage(
            TransformReviewIndex index,
            string parentKind,
            string parentKey,
            string targetId,
            string cursor,
            int limit,
            string projection = ReviewLocationProjection)
        {
            ArgumentNullException.ThrowIfNull(index);
            projection = NormalizeReviewCodeChildProjection(projection);
            var expectedKeyKind = parentKind is TransformReviewKeys.GroupKind
                ? TransformReviewKeys.GroupKind
                : TransformReviewKeys.ChangeKind;
            _ = DecodeReviewKey(
                parentKey,
                expectedKeyKind,
                parentKind is TransformReviewKeys.GroupKind ? 1 : 2);
            if (projection is ReviewRepresentativeProjection) {
                return CreateTransformReviewRepresentativeChildrenPage(
                    index,
                    parentKind,
                    parentKey,
                    targetId,
                    cursor,
                    limit);
            }
            IReadOnlyList<string> changeKeys;
            int totalCount;
            if (parentKind is TransformReviewKeys.GroupKind) {
                if (!index.Groups.TryGetValue(parentKey, out var group)) {
                    throw new FileNotFoundException($"review group `{parentKey}` was not found.");
                }
                var groupKeys = TraverseReviewGroupKeys(
                    [parentKey],
                    index.Groups);
                changeKeys = [.. groupKeys.SelectMany(key => index.Groups[key].ChangeKeys)];
                if (changeKeys.Count != changeKeys.Distinct(StringComparer.Ordinal).Count()) {
                    throw new InvalidDataException(
                        $"Review group `{parentKey}` contains duplicate change references.");
                }
                totalCount = projection is ReviewFileProjection
                    ? changeKeys.Sum(changeKey =>
                        CountReviewFiles(index, changeKey, targetId))
                    : targetId is null
                        ? group.LocationCount
                        : changeKeys.Sum(changeKey =>
                            index.Changes[changeKey].LocationKeys.Count(locationKey =>
                                string.Equals(
                                    index.Locations[locationKey].TargetId,
                                    targetId,
                                    StringComparison.OrdinalIgnoreCase)));
            }
            else {
                if (!index.Changes.TryGetValue(parentKey, out var change)) {
                    throw new FileNotFoundException($"review change `{parentKey}` was not found.");
                }
                changeKeys = [parentKey];
                totalCount = projection is ReviewFileProjection
                    ? CountReviewFiles(index, parentKey, targetId)
                    : targetId is null
                        ? change.LocationKeys.Count
                        : change.LocationKeys.Count(locationKey =>
                            string.Equals(
                                index.Locations[locationKey].TargetId,
                                targetId,
                                StringComparison.OrdinalIgnoreCase));
            }
            var cursorRevisionKind = projection is ReviewFileProjection
                ? "review-files"
                : "review";
            var position = DecodeTransformReviewChildCursor(
                cursor,
                parentKind,
                parentKey,
                cursorRevisionKind,
                index.ReviewRevision,
                targetId);
            var rows = new List<TransformReviewChildItem>(limit);
            var changeOrdinal = position.PrimaryOrdinal;
            var locationOrdinal = position.SecondaryOrdinal;
            if (changeOrdinal > changeKeys.Count
                || changeOrdinal == changeKeys.Count && locationOrdinal != 0) {
                throw InvalidReviewChildCursor();
            }
            while (changeOrdinal < changeKeys.Count && rows.Count < limit) {
                var changeKey = changeKeys[changeOrdinal];
                if (!index.Changes.TryGetValue(changeKey, out var change)) {
                    throw new InvalidDataException(
                        $"Review parent `{parentKey}` references missing change `{changeKey}`.");
                }
                int childCount;
                if (projection is ReviewFileProjection) {
                    var files = CreateReviewFileSummaries(index, changeKey, targetId);
                    childCount = files.Count;
                    if (locationOrdinal < 0 || locationOrdinal > files.Count) {
                        throw InvalidReviewChildCursor();
                    }
                    while (locationOrdinal < files.Count && rows.Count < limit) {
                        var file = files[locationOrdinal++];
                        var scopeKey = TransformReviewKeys.EncodeChangeFile(
                            changeKey,
                            file.TargetId,
                            file.File);
                        rows.Add(new TransformReviewChildItem {
                            Kind = TransformReviewKeys.ChangeFileKind,
                            ScopeKey = scopeKey,
                            ChangeKey = changeKey,
                            File = file
                        });
                    }
                }
                else {
                    var locationKeys = targetId is null
                        ? change.LocationKeys
                        : [.. change.LocationKeys.Where(locationKey =>
                            string.Equals(
                                index.Locations[locationKey].TargetId,
                                targetId,
                                StringComparison.OrdinalIgnoreCase))];
                    childCount = locationKeys.Count;
                    if (locationOrdinal < 0 || locationOrdinal > locationKeys.Count) {
                        throw InvalidReviewChildCursor();
                    }
                    while (locationOrdinal < locationKeys.Count && rows.Count < limit) {
                        var locationKey = locationKeys[locationOrdinal++];
                        if (!index.Locations.TryGetValue(locationKey, out var location)) {
                            throw new InvalidDataException(
                                $"Review change `{changeKey}` references missing location `{locationKey}`.");
                        }
                        rows.Add(new TransformReviewChildItem {
                            Kind = TransformReviewKeys.LocationKind,
                            ScopeKey = locationKey,
                            ChangeKey = changeKey,
                            Location = location with { Diff = null }
                        });
                    }
                }
                if (locationOrdinal >= childCount) {
                    changeOrdinal++;
                    locationOrdinal = 0;
                }
            }
            var nextCursor = changeOrdinal < changeKeys.Count
                ? TransformReviewKeys.EncodeChildCursor(
                    parentKind,
                    parentKey,
                    cursorRevisionKind,
                    index.ReviewRevision ?? string.Empty,
                    targetId ?? string.Empty,
                    changeOrdinal,
                    locationOrdinal)
                : null;
            return new TransformReviewChildPage {
                TransformId = index.TransformId,
                TransformName = index.TransformName,
                LastEventSequence = index.LastEventSequence,
                ReviewRevision = index.ReviewRevision,
                ParentKind = parentKind,
                ParentKey = parentKey,
                TargetId = targetId,
                Projection = projection,
                Cursor = cursor,
                NextCursor = nextCursor,
                PageSize = limit,
                TotalCount = totalCount,
                Items = rows
            };
        }

        /// <summary>
        /// Creates one non-paged target, file, and line-span-diverse sample for a change.
        /// </summary>
        private static TransformReviewChildPage CreateTransformReviewRepresentativeChildrenPage(
            TransformReviewIndex index,
            string parentKind,
            string parentKey,
            string targetId,
            string cursor,
            int limit)
        {
            if (parentKind is not TransformReviewKeys.ChangeKind) {
                throw new ArgumentException(
                    "Representative Review children require a change parent.",
                    nameof(parentKey));
            }
            if (!string.IsNullOrWhiteSpace(cursor)) {
                throw InvalidReviewChildCursor();
            }
            if (limit is < 1 or > MaximumReviewRepresentativeCount) {
                throw new ArgumentOutOfRangeException(
                    nameof(limit),
                    limit,
                    $"Representative Review child page size must be between 1 and {MaximumReviewRepresentativeCount}.");
            }
            if (!index.Changes.TryGetValue(parentKey, out var change)) {
                throw new FileNotFoundException($"review change `{parentKey}` was not found.");
            }
            var locationKeys = change.LocationKeys
                .Where(locationKey => targetId is null
                    || string.Equals(
                        index.Locations[locationKey].TargetId,
                        targetId,
                        StringComparison.OrdinalIgnoreCase))
                .ToList();
            var representatives = SelectTransformReviewRepresentatives(
                index,
                locationKeys,
                limit);
            return new TransformReviewChildPage {
                TransformId = index.TransformId,
                TransformName = index.TransformName,
                LastEventSequence = index.LastEventSequence,
                ReviewRevision = index.ReviewRevision,
                ParentKind = parentKind,
                ParentKey = parentKey,
                TargetId = targetId,
                Projection = ReviewRepresentativeProjection,
                PageSize = limit,
                TotalCount = locationKeys.Count,
                Items = [.. representatives.Select(locationKey =>
                    new TransformReviewChildItem {
                        Kind = TransformReviewKeys.LocationKind,
                        ScopeKey = locationKey,
                        ChangeKey = parentKey,
                        Location = index.Locations[locationKey] with { Diff = null }
                    })]
            };
        }

        /// <summary>
        /// Selects a stable bounded sample favoring new targets, files, then line-span shapes.
        /// </summary>
        private static IReadOnlyList<string> SelectTransformReviewRepresentatives(
            TransformReviewIndex index,
            IReadOnlyList<string> locationKeys,
            int limit)
        {
            var remaining = locationKeys
                .Select((key, ordinal) => {
                    if (!index.Locations.TryGetValue(key, out var location)) {
                        throw new InvalidDataException(
                            $"Review change references missing location `{key}`.");
                    }
                    return (Key: key, Location: location, Ordinal: ordinal);
                })
                .ToList();
            var selected = new List<string>(Math.Min(limit, remaining.Count));
            var selectedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selectedSpans = new HashSet<(int OldCount, int NewCount)>();
            while (selected.Count < limit && remaining.Count > 0) {
                var bestIndex = 0;
                var bestRank = RepresentativeRank(remaining[0]);
                for (var indexValue = 1; indexValue < remaining.Count; indexValue++) {
                    var rank = RepresentativeRank(remaining[indexValue]);
                    if (rank.CompareTo(bestRank) < 0) {
                        bestIndex = indexValue;
                        bestRank = rank;
                    }
                }
                var (Key, Location, Ordinal) = remaining[bestIndex];
                remaining.RemoveAt(bestIndex);
                selected.Add(Key);
                selectedTargets.Add(Location.TargetId ?? string.Empty);
                selectedFiles.Add(RepresentativeFileKey(Location));
                selectedSpans.Add((Location.OldCount, Location.NewCount));
            }
            return selected;
            (int Target, int File, int Span, int Ordinal) RepresentativeRank(
                (string Key, TransformReviewLocation Location, int Ordinal) candidate) =>
                (
                    selectedTargets.Contains(candidate.Location.TargetId ?? string.Empty) ? 1 : 0,
                    selectedFiles.Contains(RepresentativeFileKey(candidate.Location)) ? 1 : 0,
                    selectedSpans.Contains((candidate.Location.OldCount, candidate.Location.NewCount)) ? 1 : 0,
                    candidate.Ordinal);
        }

        /// <summary>
        /// Creates one target-qualified file identity for representative diversity.
        /// </summary>
        private static string RepresentativeFileKey(TransformReviewLocation location) =>
            string.Join('\u001f', location.TargetId ?? string.Empty, location.File ?? string.Empty);

        /// <summary>
        /// Counts distinct target/file children without materializing their aggregate summaries.
        /// </summary>
        private static int CountReviewFiles(
            TransformReviewIndex index,
            string changeKey,
            string targetId)
        {
            if (!index.Changes.TryGetValue(changeKey, out var change)) {
                throw new KeyNotFoundException($"Review change `{changeKey}` was not found.");
            }
            return change.LocationKeys
                .Select(locationKey => index.Locations.TryGetValue(locationKey, out var location)
                    ? location
                    : throw new InvalidDataException(
                        $"Review change `{changeKey}` references missing location `{locationKey}`."))
                .Where(location => targetId is null || string.Equals(
                    location.TargetId,
                    targetId,
                    StringComparison.OrdinalIgnoreCase))
                .Select(location => CreateReviewFileKey(location.TargetId, location.File))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        }

        /// <summary>
        /// Groups one change's ordered locations into exact target/file summaries.
        /// </summary>
        private static IReadOnlyList<TransformReviewFileSummary> CreateReviewFileSummaries(
            TransformReviewIndex index,
            string changeKey,
            string targetId)
        {
            if (!index.Changes.TryGetValue(changeKey, out var change)) {
                throw new KeyNotFoundException($"Review change `{changeKey}` was not found.");
            }
            return [.. change.LocationKeys
                .Select(locationKey => index.Locations.TryGetValue(locationKey, out var location)
                    ? location
                    : throw new InvalidDataException(
                        $"Review change `{changeKey}` references missing location `{locationKey}`."))
                .Where(location => targetId is null || string.Equals(
                    location.TargetId,
                    targetId,
                    StringComparison.OrdinalIgnoreCase))
                .GroupBy(
                    location => CreateReviewFileKey(location.TargetId, location.File),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => {
                    var locations = group.ToList();
                    var representative = locations[0];
                    return new TransformReviewFileSummary(
                        representative.TargetId,
                        representative.File,
                        CreateReviewPageStats(locations, change));
                })];
        }

        /// <summary>
        /// Creates one cursor page of validation groups or target summaries.
        /// </summary>
        private static TransformReviewChildPage CreateTransformReviewValidationChildrenPage(
            TransformReviewFindingTree findings,
            string parentKind,
            string parentKey,
            string targetId,
            string cursor,
            int limit)
        {
            ArgumentNullException.ThrowIfNull(findings);
            var decoded = DecodeReviewKey(
                parentKey,
                parentKind is TransformReviewKeys.ValidationKind
                    ? TransformReviewKeys.ValidationKind
                    : TransformReviewKeys.ValidationGroupKind,
                parentKind is TransformReviewKeys.ValidationKind ? 1 : 2);
            var validation = findings.Validations.SingleOrDefault(candidate =>
                string.Equals(candidate.ValidationId, decoded.Components[0], StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"review validation `{parentKey}` was not found.");
            IReadOnlyList<TransformReviewValidationGroup> groups = null;
            IReadOnlyList<TransformReviewValidationFindingTarget> targets = null;
            if (parentKind is TransformReviewKeys.ValidationKind) {
                if (!string.Equals(validation.ScopeKey, parentKey, StringComparison.Ordinal)) {
                    throw new FileNotFoundException($"review validation `{parentKey}` was not found.");
                }
                if (validation.Groups.Count > 0) {
                    groups = [.. validation.Groups
                        .Where(group => targetId is null || group.TargetIds.Contains(
                            targetId,
                            StringComparer.OrdinalIgnoreCase))];
                }
                else {
                    targets = [.. validation.Targets
                        .Where(target => targetId is null || string.Equals(
                            target.TargetId,
                            targetId,
                            StringComparison.OrdinalIgnoreCase))
                        .OrderBy(target => target.TargetId, StringComparer.OrdinalIgnoreCase)];
                }
            }
            else {
                var group = validation.Groups.SingleOrDefault(candidate =>
                    string.Equals(candidate.ScopeKey, parentKey, StringComparison.Ordinal))
                    ?? throw new FileNotFoundException($"review validation group `{parentKey}` was not found.");
                targets = [.. group.Targets
                    .Where(target => targetId is null || string.Equals(
                        target.TargetId,
                        targetId,
                        StringComparison.OrdinalIgnoreCase))];
            }
            var totalCount = groups?.Count ?? targets?.Count ?? 0;
            var position = DecodeTransformReviewChildCursor(
                cursor,
                parentKind,
                parentKey,
                "findings",
                findings.FindingsRevision,
                targetId);
            if (position.SecondaryOrdinal != 0
                || position.PrimaryOrdinal < 0
                || position.PrimaryOrdinal > totalCount) {
                throw InvalidReviewChildCursor();
            }
            var items = groups is not null
                ? groups
                    .Skip(position.PrimaryOrdinal)
                    .Take(limit)
                    .Select(group => new TransformReviewChildItem {
                        Kind = TransformReviewKeys.ValidationGroupKind,
                        ScopeKey = group.ScopeKey,
                        ValidationGroup = group
                    })
                    .ToList()
                : [.. targets
                    .Skip(position.PrimaryOrdinal)
                    .Take(limit)
                    .Select(target => new TransformReviewChildItem {
                        Kind = TransformReviewKeys.ValidationTargetKind,
                        ScopeKey = target.ScopeKey,
                        ValidationTarget = CreateTransformReviewValidationTargetSummary(target)
                    })];
            var nextOrdinal = position.PrimaryOrdinal + items.Count;
            var nextCursor = nextOrdinal < totalCount
                ? TransformReviewKeys.EncodeChildCursor(
                    parentKind,
                    parentKey,
                    "findings",
                    findings.FindingsRevision,
                    targetId ?? string.Empty,
                    nextOrdinal,
                    0)
                : null;
            return new TransformReviewChildPage {
                TransformId = findings.TransformId,
                TransformName = findings.TransformName,
                LastEventSequence = findings.LastEventSequence,
                FindingsRevision = findings.FindingsRevision,
                ParentKind = parentKind,
                ParentKey = parentKey,
                TargetId = targetId,
                Projection = ReviewLocationProjection,
                Cursor = cursor,
                NextCursor = nextCursor,
                PageSize = limit,
                TotalCount = totalCount,
                Items = items
            };
        }

        /// <summary>
        /// Creates one wire-safe validation target summary.
        /// </summary>
        private static TransformReviewValidationTargetSummary CreateTransformReviewValidationTargetSummary(
            TransformReviewValidationFindingTarget target) =>
            new(
                target.ScopeKey,
                target.TargetId,
                target.Status,
                target.ContractCommand,
                target.ExecutedCommand,
                target.ExitCode,
                target.ContentRevision);

        /// <summary>
        /// Decodes and validates one generic review child cursor.
        /// </summary>
        private static TransformReviewChildCursor DecodeTransformReviewChildCursor(
            string cursor,
            string parentKind,
            string parentKey,
            string revisionKind,
            string revision,
            string targetId)
        {
            if (string.IsNullOrWhiteSpace(cursor)) {
                return new TransformReviewChildCursor(0, 0);
            }
            TransformReviewDecodedKey decoded;
            try {
                decoded = TransformReviewKeys.Decode(
                    cursor,
                    TransformReviewKeys.ChildCursorKind);
            }
            catch (FormatException) {
                throw InvalidReviewChildCursor();
            }
            if (decoded.Components.Count != 7
                || !string.Equals(decoded.Components[0], parentKind, StringComparison.Ordinal)
                || !string.Equals(decoded.Components[1], parentKey, StringComparison.Ordinal)
                || !string.Equals(decoded.Components[2], revisionKind, StringComparison.Ordinal)
                || !string.Equals(
                    decoded.Components[4],
                    targetId ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(
                    decoded.Components[5],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var primaryOrdinal)
                || !int.TryParse(
                    decoded.Components[6],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var secondaryOrdinal)
                || primaryOrdinal < 0
                || secondaryOrdinal < 0) {
                throw InvalidReviewChildCursor();
            }
            if (!string.Equals(decoded.Components[3], revision ?? string.Empty, StringComparison.Ordinal)) {
                throw new TransformReviewConflictException(
                    revisionKind is "findings"
                        ? TransformReviewErrorCodes.FindingsProjectionChanged
                        : TransformReviewErrorCodes.ProjectionChanged,
                    "Review projection changed while loading children.");
            }
            return new TransformReviewChildCursor(primaryOrdinal, secondaryOrdinal);
        }

        /// <summary>
        /// Creates one consistent invalid-child-cursor exception.
        /// </summary>
        private static TransformReviewRequestException InvalidReviewChildCursor() =>
            new(
                TransformReviewErrorCodes.ChildCursorInvalid,
                "Review child cursor is invalid.",
                "cursor");

        /// <summary>
        /// Ordered position within one review child traversal.
        /// </summary>
        private sealed record TransformReviewChildCursor(
            int PrimaryOrdinal,
            int SecondaryOrdinal);

        /// <summary>
        /// Traverses one recursive review group subtree in stable display order.
        /// </summary>
        private static IReadOnlyList<string> TraverseReviewGroupKeys(
            IReadOnlyList<string> rootKeys,
            IReadOnlyDictionary<string, TransformReviewGroup> groups)
        {
            var ordered = new List<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            void Visit(string key)
            {
                if (!visited.Add(key)) {
                    throw new InvalidDataException($"Review group cycle includes `{key}`.");
                }
                var group = groups.TryGetValue(key, out var value)
                    ? value
                    : throw new InvalidDataException($"Review group `{key}` was not found.");
                ordered.Add(key);
                foreach (var childKey in group.ChildGroupKeys) Visit(childKey);
            }
            foreach (var rootKey in rootKeys) Visit(rootKey);
            return ordered;
        }

        /// <summary>
        /// Creates aggregate facts for one complete or target-filtered location set.
        /// </summary>
        private static TransformReviewPageStats CreateReviewPageStats(
            IEnumerable<TransformReviewLocation> locations,
            TransformReviewChange change,
            bool allowAddedFallback = true,
            bool allowDeletedFallback = true)
        {
            var rows = locations.ToList();
            var added = rows.Sum(location => Math.Max(0, location.NewCount));
            var deleted = rows.Sum(location => Math.Max(0, location.OldCount));
            if (added == 0 && allowAddedFallback) {
                added = CountReviewDeltaLines(change.Added) * rows.Count;
            }
            if (deleted == 0 && allowDeletedFallback) {
                deleted = CountReviewDeltaLines(change.Removed) * rows.Count;
            }
            return new TransformReviewPageStats(
                rows.Count,
                rows.Select(location => CreateReviewFileKey(location.TargetId, location.File))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count(),
                added,
                deleted);
        }

        /// <summary>
        /// Builds one stable target/file identity used only for aggregate de-duplication.
        /// </summary>
        private static string CreateReviewFileKey(string targetId, string file) =>
            $"{targetId}\u001f{file}";

        /// <summary>
        /// Counts meaningful lines in one edit-group delta snippet.
        /// </summary>
        private static int CountReviewDeltaLines(string value) =>
            string.IsNullOrWhiteSpace(value)
                ? 0
                : StringUtils.NormalizeLineEndings(value).Trim().Split('\n').Length;

        /// <summary>
        /// Flattens lazy review fields into compact normalized search text.
        /// </summary>
        private static string CreateReviewSearchText(
            TransformReviewChange change,
            IReadOnlyList<TransformReviewLocation> locations,
            IReadOnlyList<TransformReviewIssueSummary> issues,
            IReadOnlyList<TransformReviewPatternSummary> patterns) =>
            string.Join(
                '\u001f',
                new[] {
                    change.EditGroupId,
                    change.ShapeName,
                    change.Label,
                    change.Rationale,
                    change.IsUnclassified ? "unclassified" : null
                }
                .Concat(locations.SelectMany(location => new[] {
                    location.File,
                    location.TargetId,
                    location.NewStart.ToString(CultureInfo.InvariantCulture)
                }))
                .Concat(issues.SelectMany(issue => new[] {
                    issue.IssueId,
                    issue.Code,
                    issue.Status
                }))
                .Concat(patterns.SelectMany(pattern => new[] {
                    pattern.PatternId,
                    pattern.Role,
                    pattern.Status
                }))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal));

        /// <summary>
        /// Loads exact detail for one discriminated review node.
        /// </summary>
        internal TransformReviewNodeDetail GetTransformReviewNode(
            string idOrName,
            string scopeKey,
            int contextLines = 0,
            string expectedFindingsRevision = null,
            string expectedContentRevision = null)
        {
            var decoded = TransformReviewKeys.Decode(scopeKey);
            return decoded.Kind switch {
                TransformReviewKeys.ChangeKind =>
                    CreateTransformReviewChangeNodeDetail(
                        GetTransformReviewIndex(idOrName),
                        scopeKey),
                TransformReviewKeys.LocationKind =>
                    GetTransformReviewLocationNode(idOrName, scopeKey, contextLines),
                TransformReviewKeys.ChangeFileKind =>
                    GetTransformReviewFileNode(idOrName, scopeKey, decoded),
                TransformReviewKeys.ValidationTargetKind =>
                    CreateTransformReviewValidationTargetNodeDetail(
                        idOrName,
                        scopeKey,
                        decoded,
                        expectedFindingsRevision,
                        expectedContentRevision),
                _ => throw new TransformReviewRequestException(
                    TransformReviewErrorCodes.GroupKeyInvalid,
                    $"Review scope `{decoded.Kind}` does not expose detail.",
                    nameof(scopeKey))
            };
        }

        /// <summary>
        /// Loads one canonical changed file and only the locations owned by its change scope.
        /// </summary>
        private TransformReviewNodeDetail GetTransformReviewFileNode(
            string idOrName,
            string scopeKey,
            TransformReviewDecodedKey decoded)
        {
            if (decoded.Components.Count != 3) {
                throw new FileNotFoundException($"review file `{scopeKey}` was not found.");
            }
            return ReadConsistentTransformReviewDetail(
                idOrName,
                "file",
                (transformId, reviewRevision) => LoadTransformReviewFileNode(
                    transformId,
                    scopeKey,
                    decoded.Components[0],
                    decoded.Components[1],
                    decoded.Components[2],
                    reviewRevision));
        }

        /// <summary>
        /// Loads one grouped file node with the supplied compact-index revision.
        /// </summary>
        private TransformReviewNodeDetail LoadTransformReviewFileNode(
            string idOrName,
            string scopeKey,
            string changeKey,
            string targetId,
            string file,
            string reviewRevision)
        {
            var index = GetTransformReviewIndex(idOrName);
            if (!index.Changes.TryGetValue(changeKey, out var change)) {
                throw new FileNotFoundException($"review change `{changeKey}` was not found.");
            }
            var locations = change.LocationKeys
                .Select(locationKey => index.Locations[locationKey])
                .Where(location =>
                    string.Equals(
                        location.TargetId,
                        targetId,
                        StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        location.File,
                        file,
                        StringComparison.OrdinalIgnoreCase))
                .Select(location => location with { Diff = null })
                .ToList();
            if (locations.Count == 0) {
                throw new FileNotFoundException($"review file `{scopeKey}` was not found.");
            }
            var detail = GetTransformDashboardChangedFile(idOrName, targetId, file);
            return new TransformReviewNodeDetail {
                TransformId = index.TransformId,
                TransformName = index.TransformName,
                LastEventSequence = detail.LastEventSequence,
                ReviewRevision = reviewRevision,
                ScopeKind = TransformReviewKeys.ChangeFileKind,
                ScopeKey = scopeKey,
                Locations = locations,
                File = detail.File
            };
        }

        /// <summary>
        /// Creates metadata and one canonical representative for a change node.
        /// </summary>
        private static TransformReviewNodeDetail CreateTransformReviewChangeNodeDetail(
            TransformReviewIndex index,
            string changeKey)
        {
            if (!index.Changes.TryGetValue(changeKey, out var change)) {
                throw new FileNotFoundException($"review change `{changeKey}` was not found.");
            }
            var issues = change.IssueKeys
                .Select(key => index.Issues[key])
                .GroupBy(issue => (
                    TargetId: index.Locations[issue.LocationKey].TargetId,
                    issue.IssueId,
                    issue.Code,
                    issue.Status))
                .ToDictionary(
                    group => string.Join(
                        '\u001f',
                        group.Key.TargetId,
                        group.Key.IssueId,
                        group.Key.Code,
                        group.Key.Status),
                    group => group.First() with {
                        LocationKey = null,
                        TargetId = group.Key.TargetId,
                        Count = group.Count()
                    },
                    StringComparer.Ordinal);
            var patterns = change.PatternKeys
                .Select(key => index.Patterns[key])
                .GroupBy(pattern => (
                    TargetId: index.Locations[pattern.LocationKey].TargetId,
                    pattern.PatternId,
                    pattern.Title,
                    pattern.Description,
                    pattern.Role,
                    pattern.Status))
                .ToDictionary(
                    group => string.Join(
                        '\u001f',
                        group.Key.TargetId,
                        group.Key.PatternId,
                        group.Key.Role,
                        group.Key.Status),
                    group => group.First() with {
                        LocationKey = null,
                        TargetId = group.Key.TargetId,
                        Count = group.Count()
                    },
                    StringComparer.Ordinal);
            return new TransformReviewNodeDetail {
                TransformId = index.TransformId,
                TransformName = index.TransformName,
                LastEventSequence = index.LastEventSequence,
                ReviewRevision = index.ReviewRevision,
                ScopeKind = TransformReviewKeys.ChangeKind,
                ScopeKey = changeKey,
                Change = change with {
                    LocationKeys = [],
                    IssueKeys = [.. issues.Keys],
                    PatternKeys = [.. patterns.Keys],
                    RegionKeys = []
                },
                Issues = issues,
                Patterns = patterns,
                Regions = new Dictionary<string, TransformReviewRegionFact>(StringComparer.Ordinal)
            };
        }

        /// <summary>
        /// Loads one validation target and its bounded output preview.
        /// </summary>
        private TransformReviewNodeDetail CreateTransformReviewValidationTargetNodeDetail(
            string idOrName,
            string scopeKey,
            TransformReviewDecodedKey decoded,
            string expectedFindingsRevision,
            string expectedContentRevision)
        {
            if (decoded.Components.Count != 2) {
                throw new FileNotFoundException($"review validation target `{scopeKey}` was not found.");
            }
            TransformReviewFindingTree findingsSnapshot = null;
            if (string.IsNullOrWhiteSpace(expectedFindingsRevision)
                || string.IsNullOrWhiteSpace(expectedContentRevision)) {
                findingsSnapshot = GetTransformReviewFindingsSnapshot(idOrName);
                var snapshotTarget = findingsSnapshot.Validations
                    .SingleOrDefault(candidate => string.Equals(
                        candidate.ValidationId,
                        decoded.Components[0],
                        StringComparison.OrdinalIgnoreCase))
                    ?.Targets.SingleOrDefault(candidate =>
                        string.Equals(candidate.ScopeKey, scopeKey, StringComparison.Ordinal));
                expectedFindingsRevision ??= findingsSnapshot.FindingsRevision;
                expectedContentRevision ??= snapshotTarget?.ContentRevision;
            }
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var lastEventSequence = database.LoadLastEventSequence(transform.Id);
                var iterationRunning = TransformQueueStateSemantics.IsRunning(transform.QueueState);
                var tree = iterationRunning
                    ? database.LoadPublishedReviewFindings(transform)
                    : null;
                if (tree is null && iterationRunning) {
                    throw new FileNotFoundException(
                        $"review validation target `{scopeKey}` was not found.");
                }
                tree = tree is null
                    ? CreateTransformReviewFindingTree(
                        transform,
                        lastEventSequence,
                        LoadTransformReviewValidationFindings(
                            database,
                            transform,
                            validationId: decoded.Components[0],
                            targetIds: [decoded.Components[1]]))
                    : tree with { LastEventSequence = lastEventSequence };
                var validation = tree.Validations.SingleOrDefault(candidate =>
                    string.Equals(
                        candidate.ValidationId,
                        decoded.Components[0],
                        StringComparison.OrdinalIgnoreCase));
                var target = validation?.Targets.SingleOrDefault(candidate =>
                    string.Equals(candidate.ScopeKey, scopeKey, StringComparison.Ordinal))
                    ?? throw new FileNotFoundException(
                        $"review validation target `{scopeKey}` was not found.");
                if (!string.Equals(
                    expectedContentRevision,
                    target.ContentRevision,
                    StringComparison.Ordinal)) {
                    throw new TransformReviewConflictException(
                        TransformReviewErrorCodes.FindingsProjectionChanged,
                        "Validation findings changed. Reload review before reading detail.");
                }
                TransformDashboardValidationOutputPreview preview = null;
                if (!target.OutputUnavailable && !string.IsNullOrWhiteSpace(target.OutputPath)) {
                    preview = CreateDashboardValidationOutputPreview(
                        transform,
                        lastEventSequence,
                        target.TargetId,
                        validation.ValidationId,
                        target.OutputPath);
                }
                return new TransformReviewNodeDetail {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = lastEventSequence,
                    FindingsRevision = expectedFindingsRevision,
                    ScopeKind = TransformReviewKeys.ValidationTargetKind,
                    ScopeKey = scopeKey,
                    ValidationTarget = CreateTransformReviewValidationTargetSummary(target),
                    OutputPath = target.OutputPath,
                    OutputUnavailable = target.OutputUnavailable,
                    OutputPreview = preview
                };
            });
        }
    }
}
