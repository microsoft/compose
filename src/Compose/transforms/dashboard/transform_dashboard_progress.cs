////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_progress.cs
//
//  Abstract:
//      Progress page target read models for the Compose dashboard.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Compose.ChangeAnalysis;

namespace Compose.Transforms
{
    /// <summary>
    /// Lightweight cumulative target progress for the dashboard.
    /// </summary>
    internal sealed record TransformDashboardTargetProgress
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "target-progress";
        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Total number of persisted target states.
        /// </summary>
        public int TargetCount { get; init; }

        /// <summary>
        /// Persisted cumulative target-state counts.
        /// </summary>
        public TransformTargetStatusCounts TargetStatusCounts { get; init; }
    }

    /// <summary>
    /// Server-paged target outcomes for the dashboard.
    /// </summary>
    internal sealed record TransformDashboardTargetPage
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "targets";
        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Target rows hydrated for this page.
        /// </summary>
        public IReadOnlyList<TransformTargetSummary> Targets { get; init; } = [];
        /// <summary>
        /// Accepted one-based page index.
        /// </summary>
        public int PageIndex { get; init; }

        /// <summary>
        /// Accepted page size.
        /// </summary>
        public int PageSize { get; init; }

        /// <summary>
        /// Number of targets matching the current filters.
        /// </summary>
        public int TotalCount { get; init; }

        /// <summary>
        /// Number of pages matching the current filters.
        /// </summary>
        public int PageCount { get; init; }

        /// <summary>
        /// Whether an earlier page is available.
        /// </summary>
        public bool HasPrevious { get; init; }

        /// <summary>
        /// Whether a later page is available.
        /// </summary>
        public bool HasNext { get; init; }
    }

    /// <summary>
    /// Bounded target outcome query accepted by the dashboard.
    /// </summary>
    internal sealed record TransformDashboardTargetQuery
    {
        /// <summary>
        /// One-based page index.
        /// </summary>
        public int PageIndex { get; init; } = 1;
        /// <summary>
        /// Maximum target rows returned.
        /// </summary>
        public int Limit { get; init; } = 25;
        /// <summary>
        /// Canonical target status bucket.
        /// </summary>
        public string Status { get; init; } = "all";
        /// <summary>
        /// Case-insensitive target identity search.
        /// </summary>
        public string Search { get; init; }
    }

    /// <summary>
    /// Target-scoped dashboard detail for Progress drilldown.
    /// </summary>
    internal sealed record TransformDashboardTargetDetail
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "targets.detail";
        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Stable identifier of the owning target.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Summary for the requested target.
        /// </summary>
        public TransformTargetSummary Target { get; init; }

        /// <summary>
        /// Execution detail for the requested target.
        /// </summary>
        public TransformDashboardTargetExecutionDetail Execution { get; init; }
    }

    /// <summary>
    /// Compact execution metadata for one target.
    /// </summary>
    internal sealed record TransformDashboardTargetExecutionDetail
    {
        /// <summary>
        /// Target execution revision that produced this data.
        /// </summary>
        public int ExecutionRevision { get; init; }

        /// <summary>
        /// Current durable status for the target.
        /// </summary>
        public TransformTargetStatusEntry TargetStatus { get; init; }

        /// <summary>
        /// Number of files changed by the selected execution.
        /// </summary>
        public int ChangedFileCount { get; init; }

        /// <summary>
        /// Number of validation results recorded for the target.
        /// </summary>
        public int ValidationCount { get; init; }

        /// <summary>
        /// Number of failing validation results.
        /// </summary>
        public int FailedValidationCount { get; init; }

        /// <summary>
        /// Completeness state of captured changed-file evidence.
        /// </summary>
        public TransformFileEvidenceHealth FileEvidenceHealth { get; init; }

        /// <summary>
        /// Number of resolved current pattern instances.
        /// </summary>
        public int ResolvedPatternCount { get; init; }

        /// <summary>
        /// Number of unresolved current pattern instances.
        /// </summary>
        public int UnresolvedPatternCount { get; init; }

        /// <summary>
        /// Number of unverified current pattern instances.
        /// </summary>
        public int UnverifiedPatternCount { get; init; }

        /// <summary>
        /// Number of captured issue evidence rows.
        /// </summary>
        public int IssueEvidenceCount { get; init; }
    }

    /// <summary>
    /// Dashboard target progress and outcome reads.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads cumulative target progress without hydrating target execution snapshots.
        /// </summary>
        internal TransformDashboardTargetProgress GetTransformDashboardTargetProgress(string idOrName)
        {
            return ReadTransformContext(idOrName, (context, database) => {
                var targetStatus = database.LoadTargetStatusIndex();
                var counts = CountTargetStatuses(targetStatus);
                return new TransformDashboardTargetProgress {
                    TransformId = context.Id,
                    TransformName = context.Name,
                    LastEventSequence = database.LoadLastEventSequence(context.Id),
                    TargetCount = counts.Total,
                    TargetStatusCounts = counts
                };
            });
        }

        /// <summary>
        /// Loads one canonically ordered target page and hydrates only its selected rows.
        /// </summary>
        internal TransformDashboardTargetPage GetTransformDashboardTargetPage(
            string idOrName,
            TransformDashboardTargetQuery query)
        {
            ArgumentNullException.ThrowIfNull(query, nameof(query));
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var targetStatus = transform.TargetStatus?.Normalize() ?? new TransformTargetStatusIndex();
                var statusByTarget = targetStatus.Targets.ToDictionary(
                    status => status.TargetId,
                    StringComparer.OrdinalIgnoreCase);
                var activities = database.LoadLatestTargetActivities(
                    transform,
                    transform.Targets.Select(target => target.Id));
                var statusFilter = NormalizeDashboardTargetStatusFilter(query.Status);
                var search = query.Search?.Trim();
                var candidates = transform.Targets
                    .Select(target => {
                        var status = statusByTarget.GetValueOrDefault(target.Id)
                            ?? TransformTargetStatusEntry.FromTarget(target);
                        return new DashboardTargetCandidate {
                            Target = target,
                            Status = status,
                            Activity = activities.GetValueOrDefault(target.Id),
                            UpdatedAt = DashboardTargetUpdatedAt(
                                activities.GetValueOrDefault(target.Id),
                                status,
                                transform.UpdatedAt)
                        };
                    })
                    .Where(candidate => DashboardTargetMatchesStatus(candidate.Status, statusFilter))
                    .Where(candidate => DashboardTargetMatchesSearch(candidate.Target, search))
                    .OrderBy(candidate => DashboardTargetStatusRank(candidate.Status.ToBackgroundTaskStatus()))
                    .ThenByDescending(candidate => candidate.UpdatedAt)
                    .ThenBy(candidate => candidate.Target.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var pageSize = NormalizeDashboardTargetPageSize(query.Limit);
                var pageCount = Math.Max(1, (int)Math.Ceiling((double)candidates.Count / pageSize));
                var pageIndex = Math.Clamp(query.PageIndex, 1, pageCount);
                var selected = candidates
                    .Skip((pageIndex - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();
                var outcomes = database.LoadTargetOutcomeFacts(
                        transform,
                        selected.Select(candidate => candidate.Target.Id))
                    .ToDictionary(facts => facts.TargetId, StringComparer.OrdinalIgnoreCase);
                var targets = selected
                    .Select(candidate => CreateTargetSummary(
                        transform,
                        candidate.Target,
                        outcomes[candidate.Target.Id],
                        candidate.Activity))
                    .ToList();
                return new TransformDashboardTargetPage {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = database.LoadLastEventSequence(transform.Id),
                    Targets = targets,
                    PageIndex = pageIndex,
                    PageSize = pageSize,
                    TotalCount = candidates.Count,
                    PageCount = pageCount,
                    HasPrevious = pageIndex > 1,
                    HasNext = pageIndex < pageCount
                };
            });
        }

        /// <summary>
        /// Resolves one persisted target location for an operating-system open action.
        /// </summary>
        internal string GetTransformDashboardTargetLocation(string idOrName, string targetId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            return ReadTransformSnapshot(idOrName, (transform, _) => {
                var target = transform.GetTarget(targetId)
                    ?? throw new FileNotFoundException($"Target `{targetId}` was not found in transform `{transform.Name}`.");
                var path = Path.GetFullPath(target.WorkspaceDirectory);
                if (!Directory.Exists(path) && !File.Exists(path)) {
                    throw new DirectoryNotFoundException($"Target location `{path}` does not exist.");
                }
                return path;
            });
        }

        /// <summary>
        /// Loads only the requested target's execution projection.
        /// </summary>
        internal TransformDashboardTargetDetail GetTransformDashboardTargetDetail(
            string idOrName,
            string targetId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var target = transform.GetTarget(targetId)
                    ?? throw new FileNotFoundException($"Target `{targetId}` was not found in transform `{transform.Name}`.");
                var outcome = database.LoadTargetOutcomeFacts(
                        transform,
                        [target.Id])
                    .Single();
                var activities = database.LoadLatestTargetActivities(transform, [target.Id]);
                activities.TryGetValue(target.Id, out var activity);
                var summary = CreateTargetSummary(transform, target, outcome, activity);
                return new TransformDashboardTargetDetail {
                    TransformId = transform.Id,
                    TransformName = transform.Name,
                    LastEventSequence = database.LoadLastEventSequence(transform.Id),
                    TargetId = target.Id,
                    Target = summary,
                    Execution = new TransformDashboardTargetExecutionDetail {
                        ExecutionRevision = outcome.ExecutionRevision,
                        TargetStatus = outcome.TargetStatus,
                        ChangedFileCount = outcome.ChangedFileCount,
                        ValidationCount = outcome.ValidationResults.Count,
                        FailedValidationCount = outcome.ValidationResults.Count(result => !result.Passed),
                        FileEvidenceHealth = outcome.FileEvidenceHealth,
                        ResolvedPatternCount = outcome.PatternInstances.Count(instance =>
                            string.Equals(instance.Status, ChangePatternInstanceStatuses.Resolved, StringComparison.Ordinal)),
                        UnresolvedPatternCount = outcome.PatternInstances.Count(instance =>
                            string.Equals(instance.Status, ChangePatternInstanceStatuses.Unresolved, StringComparison.Ordinal)),
                        UnverifiedPatternCount = outcome.PatternInstances.Count(instance =>
                            string.Equals(instance.Status, ChangePatternInstanceStatuses.Unverified, StringComparison.Ordinal)),
                        IssueEvidenceCount = outcome.ResolvedIssueCount
                            + outcome.UnresolvedIssueCount
                            + outcome.UnverifiedIssueCount
                    }
                };
            });
        }

        /// <summary>
        /// Normalizes a target status filter accepted by the dashboard.
        /// </summary>
        private static string NormalizeDashboardTargetStatusFilter(string status) =>
            status?.Trim().ToLowerInvariant() switch {
                "failed" => "failed",
                "canceled" => "canceled",
                "review" => "review",
                "running" => "running",
                "queued" => "queued",
                "completed" => "completed",
                "pending" => "pending",
                _ => "all"
            };

        /// <summary>
        /// Normalizes a target page size accepted by the dashboard.
        /// </summary>
        private static int NormalizeDashboardTargetPageSize(int limit) =>
            limit is 10 or 25 or 50 or 100 ? limit : 25;

        /// <summary>
        /// Reports whether a persisted target state belongs to a requested status bucket.
        /// </summary>
        private static bool DashboardTargetMatchesStatus(
            TransformTargetStatusEntry status,
            string filter)
        {
            if (filter == "all") return true;
            var current = status.ToBackgroundTaskStatus();
            return filter switch {
                "failed" => current == BackgroundTaskStatus.Failed,
                "canceled" => current == BackgroundTaskStatus.Canceled,
                "review" => current == BackgroundTaskStatus.Blocked,
                "running" => current == BackgroundTaskStatus.Running,
                "queued" => current == BackgroundTaskStatus.Queued,
                "completed" => current == BackgroundTaskStatus.Completed,
                "pending" => current is BackgroundTaskStatus.Planned or BackgroundTaskStatus.Idle,
                _ => true
            };
        }

        /// <summary>
        /// Reports whether target identity fields contain a requested search value.
        /// </summary>
        private static bool DashboardTargetMatchesSearch(TransformTarget target, string search)
        {
            if (string.IsNullOrWhiteSpace(search)) return true;
            return (target.Id?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (target.WorkspaceDirectory?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (target.ProjectPath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        /// <summary>
        /// Returns the canonical target outcome ordering used before pagination.
        /// </summary>
        private static int DashboardTargetStatusRank(BackgroundTaskStatus status) =>
            status switch {
                BackgroundTaskStatus.Failed => 0,
                BackgroundTaskStatus.Canceled => 1,
                BackgroundTaskStatus.Blocked => 2,
                BackgroundTaskStatus.Running => 3,
                BackgroundTaskStatus.Queued => 4,
                BackgroundTaskStatus.Completed => 5,
                BackgroundTaskStatus.Planned or BackgroundTaskStatus.Idle => 6,
                _ => 7
            };

        /// <summary>
        /// Returns the compact persisted activity timestamp used for stable page ordering.
        /// </summary>
        private static DateTimeOffset DashboardTargetUpdatedAt(
            TransformTargetActivity activity,
            TransformTargetStatusEntry status,
            DateTime transformUpdatedAt)
        {
            if (activity is not null) return activity.UpdatedAt;
            if (status.UpdatedAt is DateTime updatedAt) return new DateTimeOffset(updatedAt);
            return new DateTimeOffset(transformUpdatedAt);
        }

        /// <summary>
        /// Compact target row used to order and page before snapshot hydration.
        /// </summary>
        private sealed record DashboardTargetCandidate
        {
            public TransformTarget Target { get; init; }
            public TransformTargetStatusEntry Status { get; init; }
            public TransformTargetActivity Activity { get; init; }
            public DateTimeOffset UpdatedAt { get; init; }
        }
    }
}
