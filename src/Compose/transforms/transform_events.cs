////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_events.cs
//
//  Abstract:
//      Control-plane and live stream events for Compose transforms.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using Compose.Agents;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// A single transform observability event.
    /// </summary>
    internal sealed record TransformEvent
    {
        /// <summary>
        /// Stable event identifier.
        /// </summary>
        [JsonPropertyName("eventId")]
        public string EventId { get; init; }

        /// <summary>
        /// Monotonic sequence for durable transform events.
        /// </summary>
        [JsonPropertyName("sequence")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? Sequence { get; init; }

        /// <summary>
        /// The transform id.
        /// </summary>
        [JsonPropertyName("transformId")]
        public string TransformId { get; init; }

        /// <summary>
        /// The transform name.
        /// </summary>
        [JsonPropertyName("transformName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TransformName { get; init; }

        /// <summary>
        /// Optional monotonic transform iteration id associated with the event.
        /// </summary>
        [JsonPropertyName("iterationId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? IterationId { get; init; }

        /// <summary>
        /// Optional target id.
        /// </summary>
        [JsonPropertyName("targetId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TargetId { get; init; }

        /// <summary>
        /// Optional queue item id.
        /// </summary>
        [JsonPropertyName("queueItemId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string QueueItemId { get; init; }

        /// <summary>
        /// Optional queue attempt number.
        /// </summary>
        [JsonPropertyName("queueAttempt")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? QueueAttempt { get; init; }

        /// <summary>
        /// Optional target execution pass number.
        /// </summary>
        [JsonPropertyName("pass")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pass { get; init; }

        /// <summary>
        /// Optional subagent instance id. Null identifies root-agent.
        /// </summary>
        [JsonPropertyName("agentId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string AgentId { get; init; }

        /// <summary>
        /// Copilot session that emitted this event.
        /// </summary>
        [JsonPropertyName("sessionId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SessionId { get; init; }

        /// <summary>
        /// The event kind.
        /// </summary>
        [JsonPropertyName("kind")]
        public string Kind { get; init; }

        /// <summary>
        /// Coarse event domain used for durable filtering and dashboard grouping.
        /// </summary>
        [JsonPropertyName("category")]
        public string Category { get; init; }

        /// <summary>
        /// Event severity.
        /// </summary>
        [JsonPropertyName("severity")]
        public string Severity { get; init; } = "info";

        /// <summary>
        /// UTC timestamp when the event was emitted.
        /// </summary>
        [JsonPropertyName("timestamp")]
        public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// Optional status.
        /// </summary>
        [JsonPropertyName("status")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; init; }

        /// <summary>
        /// Optional decision.
        /// </summary>
        [JsonPropertyName("decision")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Decision { get; init; }

        /// <summary>
        /// Optional short summary.
        /// </summary>
        [JsonPropertyName("summary")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Summary { get; init; }

        /// <summary>
        /// Optional short reason.
        /// </summary>
        [JsonPropertyName("reason")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Reason { get; init; }

        /// <summary>
        /// Optional full event content for durable detail views.
        /// </summary>
        [JsonPropertyName("content")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Content { get; init; }

        /// <summary>
        /// Whether <see cref="Content"/> was capped before persistence.
        /// </summary>
        [JsonPropertyName("contentTruncated")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ContentTruncated { get; init; }

        /// <summary>
        /// Optional compact structured attributes.
        /// </summary>
        [JsonPropertyName("attributesJson")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string AttributesJson { get; init; }
    }

    /// <summary>
    /// One completed wall-clock interval assigned to an Event Insights phase.
    /// </summary>
    /// <param name="Phase">Stable phase identifier.</param>
    /// <param name="StartedAt">UTC interval start.</param>
    /// <param name="CompletedAt">UTC interval completion.</param>
    internal sealed record TransformEventInsightInterval(
        string Phase,
        DateTimeOffset StartedAt,
        DateTimeOffset CompletedAt)
    {
        /// <summary>
        /// Source-edit execution phase.
        /// </summary>
        internal const string ExecutionPhase = "execution";
        /// <summary>
        /// Mechanical and semantic classification phase.
        /// </summary>
        internal const string ClassificationPhase = "classification";
        /// <summary>
        /// Pattern, issue, and summary review phase.
        /// </summary>
        internal const string ReviewPhase = "review";

        /// <summary>
        /// Returns whether the interval is a supported, positive completed phase span.
        /// </summary>
        internal bool IsValid =>
            Phase is ExecutionPhase or ClassificationPhase or ReviewPhase
            && CompletedAt > StartedAt;
    }

    /// <summary>
    /// Transform iteration-level event insights that can be folded into one transform-wide projection.
    /// </summary>
    internal sealed record TransformEventInsights
    {
        /// <summary>
        /// Transform identifier owning the projection.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Latest transform iteration represented by this projection.
        /// </summary>
        public long IterationId { get; init; }

        /// <summary>
        /// Number of persisted transform iteration contributions represented by this projection.
        /// </summary>
        public long IterationCount { get; init; }

        /// <summary>
        /// Targets selected by the latest iteration.
        /// </summary>
        public int LatestSelectedTargetCount { get; init; }

        /// <summary>
        /// Targets available in the catalog when the latest iteration started.
        /// </summary>
        public int LatestCatalogTargetCount { get; init; }

        /// <summary>
        /// Target executions started across the represented runs.
        /// </summary>
        public long TargetExecutionCount { get; init; }

        /// <summary>
        /// Completed target passes across the represented runs.
        /// </summary>
        public long PassCount { get; init; }

        /// <summary>
        /// Highest durable event sequence included.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Model requested for the iteration, or auto when routing was delegated.
        /// </summary>
        public string RequestedModel { get; init; }

        /// <summary>
        /// Requested reasoning effort, or null for the SDK default.
        /// </summary>
        public string RequestedReasoningEffort { get; init; }

        /// <summary>
        /// Actual per-model usage accumulated across the represented runs.
        /// </summary>
        public IReadOnlyList<TransformEventInsightModelUsage> ModelUsage { get; init; } = [];

        /// <summary>
        /// UTC start time of the latest represented transform iteration.
        /// </summary>
        public DateTimeOffset? IterationStartedAt { get; init; }

        /// <summary>
        /// UTC completion time of the latest represented transform iteration.
        /// </summary>
        public DateTimeOffset? IterationCompletedAt { get; init; }

        /// <summary>
        /// UTC revision time of the latest projection update.
        /// </summary>
        public DateTimeOffset UpdatedAt { get; init; }

        /// <summary>
        /// Wall-clock runtime across the represented runs in milliseconds.
        /// </summary>
        public long WallClockMs { get; init; }

        /// <summary>
        /// Wall-clock duration of the latest transform iteration in milliseconds.
        /// </summary>
        public long LatestIterationWallClockMs { get; init; }

        /// <summary>
        /// Accumulated model duration in the latest transform iteration in milliseconds.
        /// </summary>
        public long LatestIterationModelDurationMs { get; init; }

        /// <summary>
        /// Measured execution time in milliseconds.
        /// </summary>
        public long ExecutionMs { get; init; }

        /// <summary>
        /// Measured classification and review time in milliseconds, without overlapping intervals counted twice.
        /// </summary>
        public long ReviewMs { get; init; }

        /// <summary>
        /// Wall-clock runtime outside the measured categories.
        /// </summary>
        public long OtherMs { get; init; }

        /// <summary>
        /// Total reduced durable events.
        /// </summary>
        public long EventCount { get; init; }

        /// <summary>
        /// Reduced execution-category events.
        /// </summary>
        public long ExecutionEventCount { get; init; }

        /// <summary>
        /// Reduced agent-category events.
        /// </summary>
        public long AgentEventCount { get; init; }

        /// <summary>
        /// Reduced evidence-category events.
        /// </summary>
        public long EvidenceEventCount { get; init; }

        /// <summary>
        /// Reduced classification-category events.
        /// </summary>
        public long ClassificationEventCount { get; init; }

        /// <summary>
        /// Reduced review-category events.
        /// </summary>
        public long ReviewEventCount { get; init; }

        /// <summary>
        /// Reduced governance-category events.
        /// </summary>
        public long GovernanceEventCount { get; init; }

        /// <summary>
        /// Reduced contract-category events.
        /// </summary>
        public long ContractEventCount { get; init; }

        /// <summary>
        /// Reduced system-category events.
        /// </summary>
        public long SystemEventCount { get; init; }

        /// <summary>
        /// Warning-severity event count.
        /// </summary>
        public long WarningCount { get; init; }

        /// <summary>
        /// Error-severity event count.
        /// </summary>
        public long ErrorCount { get; init; }

        /// <summary>
        /// Completed assistant turn count.
        /// </summary>
        public long AssistantTurnCount { get; init; }

        /// <summary>
        /// Compose-authored prompt count.
        /// </summary>
        public long PromptCount { get; init; }

        /// <summary>
        /// Model usage event count.
        /// </summary>
        public long ModelCallCount { get; init; }

        /// <summary>
        /// Accumulated model duration in milliseconds.
        /// </summary>
        public long ModelDurationMs { get; init; }

        /// <summary>
        /// Accumulated model input tokens.
        /// </summary>
        public long InputTokens { get; init; }

        /// <summary>
        /// Accumulated model output tokens.
        /// </summary>
        public long OutputTokens { get; init; }

        /// <summary>
        /// Started tool call count.
        /// </summary>
        public long ToolCallCount { get; init; }

        /// <summary>
        /// Started subagent count.
        /// </summary>
        public long SubagentCount { get; init; }

        /// <summary>
        /// Skill invocation count.
        /// </summary>
        public long SkillInvocationCount { get; init; }

        /// <summary>
        /// Started MCP tool call count.
        /// </summary>
        public long McpToolCallCount { get; init; }

        /// <summary>
        /// File edit count.
        /// </summary>
        public long EditCount { get; init; }

        /// <summary>
        /// Completed validation count.
        /// </summary>
        public long ValidationCount { get; init; }

        /// <summary>
        /// Files represented by the current transform projection.
        /// </summary>
        public int ClassifiedFileCount { get; init; }

        /// <summary>
        /// Diffs represented by the current transform projection.
        /// </summary>
        public int DiffCount { get; init; }

        /// <summary>
        /// Added lines represented by the current transform projection.
        /// </summary>
        public int AddedLineCount { get; init; }

        /// <summary>
        /// Deleted lines represented by the current transform projection.
        /// </summary>
        public int DeletedLineCount { get; init; }

        /// <summary>
        /// Edit groups represented by the current transform projection.
        /// </summary>
        public int EditGroupCount { get; init; }

        /// <summary>
        /// Exact correlation edges in the current transform projection.
        /// </summary>
        public int CorrelationEdgeCount { get; init; }

        /// <summary>
        /// Issues matched by exact correlation.
        /// </summary>
        public int MatchedIssueCount { get; init; }

        /// <summary>
        /// Issues not matched by exact correlation.
        /// </summary>
        public int UnmatchedIssueCount { get; init; }

        /// <summary>
        /// Semantically resolved issues in the current transform projection.
        /// </summary>
        public int ResolvedIssueCount { get; init; }

        /// <summary>
        /// Semantically unresolved issues in the current transform projection.
        /// </summary>
        public int UnresolvedIssueCount { get; init; }

        /// <summary>
        /// Semantically unverified issues in the current transform projection.
        /// </summary>
        public int UnverifiedIssueCount { get; init; }
    }

    /// <summary>
    /// Actual usage accumulated for one model across transform iterations.
    /// </summary>
    internal sealed record TransformEventInsightModelUsage
    {
        /// <summary>
        /// Actual model id reported by the Copilot SDK.
        /// </summary>
        public string Model { get; init; }

        /// <summary>
        /// Observed reasoning effort for this model usage group.
        /// </summary>
        public string ReasoningEffort { get; init; }

        /// <summary>
        /// Model call count.
        /// </summary>
        public long CallCount { get; init; }

        /// <summary>
        /// Accumulated model duration in milliseconds.
        /// </summary>
        public long DurationMs { get; init; }

        /// <summary>
        /// Accumulated input tokens.
        /// </summary>
        public long InputTokens { get; init; }

        /// <summary>
        /// Accumulated output tokens.
        /// </summary>
        public long OutputTokens { get; init; }

        /// <summary>
        /// Accumulated AI credits.
        /// </summary>
        public double AiCredits { get; init; }
    }

    /// <summary>
    /// Incrementally reduces durable events into one transform iteration-level insights projection.
    /// </summary>
    internal static class TransformEventInsightsReducer
    {
        /// <summary>
        /// Applies newly persisted events to one transform iteration-level scalar projection.
        /// </summary>
        internal static TransformEventInsights Apply(
            TransformEventInsights current,
            string transformId,
            long iterationId,
            IReadOnlyList<TransformEvent> events)
        {
            if (current is not null && iterationId < current.IterationId) {
                return current;
            }
            var next = current is null
                || current.IterationId != iterationId
                    ? new TransformEventInsights {
                        TransformId = transformId,
                        IterationId = iterationId
                    }
                    : current;
            foreach (var evt in (events ?? []).OrderBy(evt => evt.Sequence ?? long.MaxValue)) {
                next = ApplyEvent(next, evt);
            }
            next = next with { UpdatedAt = DateTimeOffset.UtcNow };
            var observedAt = next.IterationCompletedAt ?? next.UpdatedAt;
            var wallClockMs = next.IterationStartedAt is null || observedAt == default
                ? 0
                : Math.Max(0, (long)(observedAt - next.IterationStartedAt.Value).TotalMilliseconds);
            return next with { WallClockMs = wallClockMs };
        }

        /// <summary>
        /// Applies one durable event to the scalar insights projection.
        /// </summary>
        private static TransformEventInsights ApplyEvent(TransformEventInsights current, TransformEvent evt)
        {
            var attributes = string.IsNullOrWhiteSpace(evt.AttributesJson)
                ? default
                : JsonUtils.ParseElement(evt.AttributesJson);
            var iterationStartedAt = evt.Kind == TransformEventKinds.Iteration.Started ? evt.Timestamp : current.IterationStartedAt;
            var iterationCompletedAt = evt.Kind is TransformEventKinds.Iteration.Completed or TransformEventKinds.Iteration.Failed
                or TransformEventKinds.Iteration.Canceled
                ? evt.Timestamp
                : current.IterationCompletedAt;
            var next = current with {
                TargetExecutionCount = current.TargetExecutionCount + (evt.Kind == TransformEventKinds.Target.Started ? 1 : 0),
                PassCount = current.PassCount + (evt.Kind == TransformEventKinds.Target.Pass.Completed ? 1 : 0),
                LastEventSequence = Math.Max(current.LastEventSequence, evt.Sequence ?? 0),
                IterationStartedAt = iterationStartedAt,
                IterationCompletedAt = iterationCompletedAt,
                UpdatedAt = evt.Timestamp,
                EventCount = current.EventCount + 1,
                ExecutionEventCount = current.ExecutionEventCount + (evt.Category == TransformEventTaxonomy.Execution ? 1 : 0),
                AgentEventCount = current.AgentEventCount + (evt.Category == TransformEventTaxonomy.Agents ? 1 : 0),
                EvidenceEventCount = current.EvidenceEventCount + (evt.Category == TransformEventTaxonomy.Evidence ? 1 : 0),
                ClassificationEventCount = current.ClassificationEventCount + (evt.Category == TransformEventTaxonomy.Classification ? 1 : 0),
                ReviewEventCount = current.ReviewEventCount + (evt.Category == TransformEventTaxonomy.Review ? 1 : 0),
                GovernanceEventCount = current.GovernanceEventCount + (evt.Category == TransformEventTaxonomy.Governance ? 1 : 0),
                ContractEventCount = current.ContractEventCount + (evt.Category == TransformEventTaxonomy.Contract ? 1 : 0),
                SystemEventCount = current.SystemEventCount + (evt.Category == TransformEventTaxonomy.System ? 1 : 0),
                WarningCount = current.WarningCount + (string.Equals(evt.Severity, "warning", StringComparison.OrdinalIgnoreCase) ? 1 : 0),
                ErrorCount = current.ErrorCount + (string.Equals(evt.Severity, "error", StringComparison.OrdinalIgnoreCase) ? 1 : 0),
                AssistantTurnCount = current.AssistantTurnCount + (evt.Kind == TransformEventKinds.Agent.Assistant.TurnCompleted ? 1 : 0),
                PromptCount = current.PromptCount + (evt.Kind == TransformEventKinds.AgentPrompt.Sent ? 1 : 0),
                ModelCallCount = current.ModelCallCount + (evt.Kind == TransformEventKinds.Agent.Assistant.Usage ? 1 : 0),
                ModelDurationMs = current.ModelDurationMs + (
                    evt.Kind == TransformEventKinds.Agent.Assistant.Usage
                        ? JsonUtils.TryGetInt64(attributes, "durationMs") ?? 0
                        : 0),
                InputTokens = current.InputTokens + (
                    evt.Kind == TransformEventKinds.Agent.Assistant.Usage
                        ? JsonUtils.TryGetInt64(attributes, "inputTokens") ?? 0
                        : 0),
                OutputTokens = current.OutputTokens + (
                    evt.Kind == TransformEventKinds.Agent.Assistant.Usage
                        ? JsonUtils.TryGetInt64(attributes, "outputTokens") ?? 0
                        : 0),
                ToolCallCount = current.ToolCallCount + (IsToolStartedEvent(evt.Kind) ? 1 : 0),
                SubagentCount = current.SubagentCount + (evt.Kind == TransformEventKinds.Agent.Subagent.Started ? 1 : 0),
                SkillInvocationCount = current.SkillInvocationCount + (evt.Kind == TransformEventKinds.Agent.Skill.Invoked ? 1 : 0),
                McpToolCallCount = current.McpToolCallCount + (evt.Kind == TransformEventKinds.Agent.Tool.Mcp.Started ? 1 : 0),
                EditCount = current.EditCount + (evt.Kind == TransformEventKinds.Agent.Tool.Edit.File ? 1 : 0),
                ValidationCount = current.ValidationCount + (evt.Kind == TransformEventKinds.Evidence.Validation.Completed ? 1 : 0)
            };
            if (evt.Kind == TransformEventKinds.Classification.Mechanical.Completed
                && string.Equals(evt.Status, "completed", StringComparison.OrdinalIgnoreCase)) {
                next = next with {
                    ClassifiedFileCount = JsonUtils.TryGetInt32(attributes, "fileCount") ?? 0,
                    DiffCount = JsonUtils.TryGetInt32(attributes, "diffCount") ?? 0,
                    AddedLineCount = JsonUtils.TryGetInt32(attributes, "addedLineCount") ?? 0,
                    DeletedLineCount = JsonUtils.TryGetInt32(attributes, "deletedLineCount") ?? 0,
                    EditGroupCount = JsonUtils.TryGetInt32(attributes, "editGroupCount") ?? 0,
                    CorrelationEdgeCount = JsonUtils.TryGetInt32(attributes, "edgeCount") ?? 0,
                    MatchedIssueCount = JsonUtils.TryGetInt32(attributes, "matchedIssueCount") ?? 0,
                    UnmatchedIssueCount = JsonUtils.TryGetInt32(attributes, "unmatchedIssueCount") ?? 0
                };
            }
            if (evt.Kind == TransformEventKinds.Review.Completed) {
                next = next with {
                    ResolvedIssueCount = JsonUtils.TryGetInt32(attributes, "resolvedIssueCount") ?? 0,
                    UnresolvedIssueCount = JsonUtils.TryGetInt32(attributes, "unresolvedIssueCount") ?? 0,
                    UnverifiedIssueCount = JsonUtils.TryGetInt32(attributes, "unverifiedIssueCount") ?? 0
                };
            }
            return ApplyRequestedModel(next, evt, attributes);
        }

        /// <summary>
        /// Captures the first target prompt's requested model and reasoning effort.
        /// </summary>
        private static TransformEventInsights ApplyRequestedModel(
            TransformEventInsights current,
            TransformEvent evt,
            JsonElement attributes)
        {
            if (current.RequestedModel is not null
                || evt.Kind != TransformEventKinds.AgentPrompt.Sent
                || !string.Equals(
                    JsonUtils.TryGetStringValue(attributes, "promptKind"),
                    "target",
                    StringComparison.OrdinalIgnoreCase)) {
                return current;
            }
            return current with {
                RequestedModel = JsonUtils.TryGetStringValue(attributes, "model"),
                RequestedReasoningEffort = JsonUtils.TryGetStringValue(attributes, "reasoningEffort")
            };
        }

        /// <summary>
        /// Returns whether an event starts any generic or specialized tool invocation.
        /// </summary>
        private static bool IsToolStartedEvent(string kind) =>
            kind?.StartsWith(TransformEventKinds.Agent.Tool.Prefix, StringComparison.Ordinal) == true
            && kind.EndsWith(".started", StringComparison.Ordinal);
    }

    /// <summary>
    /// Derives exclusive phase and Other durations from persisted completed interval unions.
    /// </summary>
    internal static class TransformEventInsightTimeline
    {
        /// <summary>
        /// Applies interval-union durations to one scalar Event Insights projection.
        /// </summary>
        internal static TransformEventInsights Apply(
            TransformEventInsights insights,
            IReadOnlyList<TransformEventInsightInterval> intervals)
        {
            if (insights is null) {
                return null;
            }
            var windowStart = insights.IterationStartedAt;
            var windowEnd = insights.IterationCompletedAt ?? insights.UpdatedAt;
            if (windowStart is null || windowEnd <= windowStart) {
                return insights with {
                    ExecutionMs = 0,
                    ReviewMs = 0,
                    OtherMs = insights.WallClockMs
                };
            }
            var normalized = (intervals ?? [])
                .Where(interval => interval?.IsValid == true)
                .Select(interval => new PhaseSpan(
                    interval.Phase,
                    interval.StartedAt < windowStart.Value ? windowStart.Value : interval.StartedAt,
                    interval.CompletedAt > windowEnd ? windowEnd : interval.CompletedAt))
                .Where(interval => interval.CompletedAt > interval.StartedAt)
                .ToList();
            var executionMs = UnionDuration(normalized.Where(interval =>
                interval.Phase == TransformEventInsightInterval.ExecutionPhase));
            var reviewMs = UnionDuration(normalized.Where(interval =>
                interval.Phase is TransformEventInsightInterval.ClassificationPhase
                    or TransformEventInsightInterval.ReviewPhase));
            var trackedMs = UnionDuration(normalized);
            return insights with {
                ExecutionMs = executionMs,
                ReviewMs = reviewMs,
                OtherMs = Math.Max(0, insights.WallClockMs - trackedMs)
            };
        }

        /// <summary>
        /// Computes the duration of a set-theoretic union of wall-clock spans.
        /// </summary>
        private static long UnionDuration(IEnumerable<PhaseSpan> intervals)
        {
            var ordered = intervals
                .OrderBy(interval => interval.StartedAt)
                .ThenBy(interval => interval.CompletedAt)
                .ToList();
            if (ordered.Count == 0) {
                return 0;
            }
            var start = ordered[0].StartedAt;
            var end = ordered[0].CompletedAt;
            long ticks = 0;
            foreach (var interval in ordered.Skip(1)) {
                if (interval.StartedAt <= end) {
                    if (interval.CompletedAt > end) {
                        end = interval.CompletedAt;
                    }
                    continue;
                }
                ticks += (end - start).Ticks;
                start = interval.StartedAt;
                end = interval.CompletedAt;
            }
            ticks += (end - start).Ticks;
            return Math.Max(0, (long)TimeSpan.FromTicks(ticks).TotalMilliseconds);
        }

        /// <summary>
        /// Normalized phase span clipped to the current transform iteration wall-clock window.
        /// </summary>
        private sealed record PhaseSpan(
            string Phase,
            DateTimeOffset StartedAt,
            DateTimeOffset CompletedAt);
    }

    /// <summary>
    /// Durable transform event kind constants shared by event producers and query projections.
    /// </summary>
    internal static class TransformEventKinds
    {
        /// <summary>
        /// Transform iteration lifecycle events for a transform execution.
        /// </summary>
        internal static class Iteration
        {
            /// <summary>
            /// Common prefix for iteration lifecycle events.
            /// </summary>
            internal const string Prefix = "iteration.";
            /// <summary>
            /// Iteration execution started.
            /// </summary>
            internal const string Started = Prefix + "started";
            /// <summary>
            /// Iteration execution finished.
            /// </summary>
            internal const string Completed = Prefix + "completed";
            /// <summary>
            /// Iteration execution failed.
            /// </summary>
            internal const string Failed = Prefix + "failed";
            /// <summary>
            /// Iteration execution was intentionally stopped.
            /// </summary>
            internal const string Canceled = Prefix + "canceled";
            /// <summary>
            /// The user requested cancellation of the entire iteration.
            /// </summary>
            internal const string CancelRequested = Prefix + "cancel.requested";

            /// <summary>
            /// Transform iteration-level issue workset materialization events.
            /// </summary>
            internal static class Issue
            {
                /// <summary>
                /// Common prefix for iteration issue-workset events.
                /// </summary>
                internal const string Prefix = Iteration.Prefix + "issue.";
                /// <summary>
                /// Iteration issue-workset materialization started.
                /// </summary>
                internal const string WorksetStarted = Prefix + "workset.started";
                /// <summary>
                /// Iteration issue-workset materialization completed.
                /// </summary>
                internal const string WorksetCompleted = Prefix + "workset.completed";
                /// <summary>
                /// An existing iteration issue workset was reused.
                /// </summary>
                internal const string WorksetReused = Prefix + "workset.reused";
                /// <summary>
                /// Iteration issue-workset materialization failed.
                /// </summary>
                internal const string WorksetFailed = Prefix + "workset.failed";
            }
        }

        /// <summary>
        /// Queue lifecycle events for distributed target execution.
        /// </summary>
        internal static class Queue
        {
            /// <summary>
            /// Common prefix for queue lifecycle events.
            /// </summary>
            internal const string Prefix = "queue.";
            /// <summary>
            /// The iteration queue was initialized.
            /// </summary>
            internal const string Initialized = Prefix + "initialized";

            /// <summary>
            /// Queue item ownership and terminal state events.
            /// </summary>
            internal static class Item
            {
                /// <summary>
                /// Common prefix for queue-item events.
                /// </summary>
                internal const string Prefix = Queue.Prefix + "item.";
                /// <summary>
                /// A review publication requested a newer semantic classification generation.
                /// </summary>
                internal const string Requested = Prefix + "requested";
                /// <summary>
                /// A worker claimed the queue item.
                /// </summary>
                internal const string Claimed = Prefix + "claimed";
                /// <summary>
                /// Queue-item work completed.
                /// </summary>
                internal const string Completed = Prefix + "completed";
                /// <summary>
                /// Queue-item work failed.
                /// </summary>
                internal const string Failed = Prefix + "failed";
                /// <summary>
                /// Owned queue work was intentionally stopped.
                /// </summary>
                internal const string Canceled = Prefix + "canceled";
                /// <summary>
                /// Queue-item work requires external guidance.
                /// </summary>
                internal const string Blocked = Prefix + "blocked";
                /// <summary>
                /// Queue-item ownership expired.
                /// </summary>
                internal const string LeaseExpired = Prefix + "lease.expired";
            }
        }

        /// <summary>
        /// Target lifecycle and target-local execution events.
        /// </summary>
        internal static class Target
        {
            /// <summary>
            /// Common prefix for target lifecycle events.
            /// </summary>
            internal const string Prefix = "target.";
            /// <summary>
            /// Target execution started.
            /// </summary>
            internal const string Started = Prefix + "started";
            /// <summary>
            /// Target execution completed.
            /// </summary>
            internal const string Completed = Prefix + "completed";
            /// <summary>
            /// Target execution requires external guidance.
            /// </summary>
            internal const string Blocked = Prefix + "blocked";
            /// <summary>
            /// Target execution failed.
            /// </summary>
            internal const string Failed = Prefix + "failed";
            /// <summary>
            /// Target execution was intentionally stopped.
            /// </summary>
            internal const string Canceled = Prefix + "canceled";

            /// <summary>
            /// The user requested cancellation of this target.
            /// </summary>
            internal const string CancelRequested = Prefix + "cancel.requested";

            /// <summary>
            /// Target execution pass completion events.
            /// </summary>
            internal static class Pass
            {
                /// <summary>
                /// A target execution pass completed.
                /// </summary>
                internal const string Completed = Prefix + "pass.completed";
            }

            /// <summary>
            /// Target issue workset materialization events.
            /// </summary>
            internal static class Issue
            {
                /// <summary>
                /// Common prefix for target issue-workset events.
                /// </summary>
                internal const string Prefix = Target.Prefix + "issue.";
                /// <summary>
                /// Target issue-workset materialization completed.
                /// </summary>
                internal const string WorksetCompleted = Prefix + "workset.completed";
                /// <summary>
                /// Target issue-workset materialization failed.
                /// </summary>
                internal const string WorksetFailed = Prefix + "workset.failed";
            }
        }

        /// <summary>
        /// Evidence capture events projected into the timeline.
        /// </summary>
        internal static class Evidence
        {
            /// <summary>
            /// Common prefix for evidence capture events.
            /// </summary>
            internal const string Prefix = "evidence.";

            /// <summary>
            /// Validation command lifecycle and result events.
            /// </summary>
            internal static class Validation
            {
                /// <summary>
                /// Common prefix for validation events.
                /// </summary>
                internal const string Prefix = Evidence.Prefix + "validation.";
                /// <summary>
                /// Validation command execution started.
                /// </summary>
                internal const string Started = Prefix + "started";
                /// <summary>
                /// Validation command execution finished.
                /// </summary>
                internal const string Completed = Prefix + "completed";
                /// <summary>
                /// A validation request was rejected.
                /// </summary>
                internal const string Rejected = Prefix + "rejected";
                /// <summary>
                /// Validation execution or assessment failed.
                /// </summary>
                internal const string Failed = Prefix + "failed";
            }

            /// <summary>
            /// Diff evidence reconciliation events.
            /// </summary>
            internal static class Diff
            {
                /// <summary>
                /// Common prefix for diff reconciliation events.
                /// </summary>
                internal const string Prefix = Evidence.Prefix + "diff.";
                /// <summary>
                /// A diff evidence snapshot was skipped.
                /// </summary>
                internal const string SnapshotSkipped = Prefix + "snapshot.skipped";
                /// <summary>
                /// Diff evidence reconciliation completed.
                /// </summary>
                internal const string ReconcileCompleted = Prefix + "reconcile.completed";
            }

            /// <summary>
            /// Workspace diff evidence capture lifecycle events.
            /// </summary>
            internal static class Workspace
            {
                /// <summary>
                /// Common prefix for workspace evidence events.
                /// </summary>
                internal const string Prefix = Evidence.Prefix + "workspace.";

                /// <summary>
                /// Workspace diff evidence events.
                /// </summary>
                internal static class Diff
                {
                    /// <summary>
                    /// Common prefix for workspace diff capture events.
                    /// </summary>
                    internal const string Prefix = Workspace.Prefix + "diff.";
                    /// <summary>
                    /// Workspace diff capture completed.
                    /// </summary>
                    internal const string Completed = Prefix + "completed";
                    /// <summary>
                    /// Workspace diff capture failed.
                    /// </summary>
                    internal const string Failed = Prefix + "failed";
                }
            }
        }

        /// <summary>
        /// Mechanical and semantic transform classification events.
        /// </summary>
        internal static class Classification
        {
            /// <summary>
            /// Prefix shared by classification lifecycle events.
            /// </summary>
            internal const string Prefix = "classification.";

            /// <summary>
            /// Deterministic edit-group and evidence classification events.
            /// </summary>
            internal static class Mechanical
            {
                /// <summary>
                /// Mechanical classification event prefix.
                /// </summary>
                internal const string Prefix = Classification.Prefix + "mechanical.";
                /// <summary>
                /// Mechanical classification completed.
                /// </summary>
                internal const string Completed = Prefix + "completed";
                /// <summary>
                /// Mechanical classification failed.
                /// </summary>
                internal const string Failed = Prefix + "failed";
            }

            /// <summary>
            /// Transform-wide semantic classification events.
            /// </summary>
            internal static class Semantic
            {
                /// <summary>
                /// Semantic classification event prefix.
                /// </summary>
                internal const string Prefix = Classification.Prefix + "semantic.";
                /// <summary>
                /// Semantic classification completed.
                /// </summary>
                internal const string Completed = Prefix + "completed";
                /// <summary>
                /// Semantic classification failed.
                /// </summary>
                internal const string Failed = Prefix + "failed";
            }
        }

        /// <summary>
        /// Agent observability events emitted around Copilot activity.
        /// </summary>
        internal static class Agent
        {
            /// <summary>
            /// Common prefix for Copilot agent events.
            /// </summary>
            internal const string Prefix = CopilotSessionEventKinds.Prefix;
            /// <summary>
            /// The agent's current activity changed.
            /// </summary>
            internal const string ActivityChanged = Prefix + "activity.changed";

            /// <summary>
            /// Agent permission request and completion events.
            /// </summary>
            internal static class Permission
            {
                /// <summary>
                /// Common prefix for agent permission events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Permission.Prefix;
                /// <summary>
                /// The agent requested a permission decision.
                /// </summary>
                internal const string Requested = CopilotSessionEventKinds.Permission.Requested;
                /// <summary>
                /// An agent permission decision completed.
                /// </summary>
                internal const string Completed = CopilotSessionEventKinds.Permission.Completed;
            }

            /// <summary>
            /// Agent assistant turn and intent events.
            /// </summary>
            internal static class Assistant
            {
                /// <summary>
                /// Common prefix for assistant events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Assistant.Prefix;
                /// <summary>
                /// An assistant turn started.
                /// </summary>
                internal const string TurnStarted = CopilotSessionEventKinds.Assistant.TurnStarted;
                /// <summary>
                /// An assistant turn completed.
                /// </summary>
                internal const string TurnCompleted = CopilotSessionEventKinds.Assistant.TurnCompleted;
                /// <summary>
                /// An assistant turn was retried.
                /// </summary>
                internal const string TurnRetried = CopilotSessionEventKinds.Assistant.TurnRetried;
                /// <summary>
                /// An assistant turn was aborted.
                /// </summary>
                internal const string TurnAborted = CopilotSessionEventKinds.Assistant.TurnAborted;
                /// <summary>
                /// The assistant reported its current intent.
                /// </summary>
                internal const string Intent = CopilotSessionEventKinds.Assistant.Intent;
                /// <summary>
                /// Assistant model usage was reported.
                /// </summary>
                internal const string Usage = CopilotSessionEventKinds.Assistant.Usage;
                /// <summary>
                /// Progress from an assistant server tool was reported.
                /// </summary>
                internal const string ServerToolProgress = CopilotSessionEventKinds.Assistant.ServerToolProgress;
            }

            /// <summary>
            /// Agent-mediated interactive input events.
            /// </summary>
            internal static class Input
            {
                /// <summary>
                /// Common prefix for interactive input events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Input.Prefix;
                /// <summary>
                /// The agent requested user input.
                /// </summary>
                internal const string UserRequested = CopilotSessionEventKinds.Input.UserRequested;
                /// <summary>
                /// A user-input request completed.
                /// </summary>
                internal const string UserCompleted = CopilotSessionEventKinds.Input.UserCompleted;
                /// <summary>
                /// The agent requested structured input.
                /// </summary>
                internal const string ElicitationRequested = CopilotSessionEventKinds.Input.ElicitationRequested;
                /// <summary>
                /// A structured-input request completed.
                /// </summary>
                internal const string ElicitationCompleted = CopilotSessionEventKinds.Input.ElicitationCompleted;
            }

            /// <summary>
            /// Agent environment drift and resolved capability events.
            /// </summary>
            internal static class Environment
            {
                /// <summary>
                /// Common prefix for agent environment events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Environment.Prefix;
                /// <summary>
                /// The agent's available tools changed.
                /// </summary>
                internal const string ToolsUpdated = CopilotSessionEventKinds.Environment.ToolsUpdated;
                /// <summary>
                /// The agent's permission mode changed.
                /// </summary>
                internal const string PermissionsChanged = CopilotSessionEventKinds.Environment.PermissionsChanged;
                /// <summary>
                /// Agent skills were loaded.
                /// </summary>
                internal const string SkillsLoaded = CopilotSessionEventKinds.Environment.SkillsLoaded;
                /// <summary>
                /// Agent extensions were loaded.
                /// </summary>
                internal const string ExtensionsLoaded = CopilotSessionEventKinds.Environment.ExtensionsLoaded;
            }

            /// <summary>
            /// Agent skill invocation events.
            /// </summary>
            internal static class Skill
            {
                /// <summary>
                /// Common prefix for agent skill events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Skill.Prefix;
                /// <summary>
                /// The agent invoked a skill.
                /// </summary>
                internal const string Invoked = CopilotSessionEventKinds.Skill.Invoked;
            }

            /// <summary>
            /// Agent workspace file notifications emitted by the SDK session.
            /// </summary>
            internal static class Workspace
            {
                /// <summary>
                /// Common prefix for agent workspace notifications.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Workspace.Prefix;
                /// <summary>
                /// The agent reported a workspace file change.
                /// </summary>
                internal const string FileChanged = CopilotSessionEventKinds.Workspace.FileChanged;
            }

            /// <summary>
            /// Agent SDK hook lifecycle events.
            /// </summary>
            internal static class Hook
            {
                /// <summary>
                /// Common prefix for agent hook events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Hook.Prefix;
                /// <summary>
                /// An agent hook started.
                /// </summary>
                internal const string Started = CopilotSessionEventKinds.Hook.Started;
                /// <summary>
                /// An agent hook reported progress.
                /// </summary>
                internal const string Progress = CopilotSessionEventKinds.Hook.Progress;
                /// <summary>
                /// An agent hook completed.
                /// </summary>
                internal const string Completed = CopilotSessionEventKinds.Hook.Completed;
            }

            /// <summary>
            /// Agent model-provider events.
            /// </summary>
            internal static class Model
            {
                /// <summary>
                /// Common prefix for agent model-provider events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Model.Prefix;
                /// <summary>
                /// Agent model startup began.
                /// </summary>
                internal const string Started = CopilotSessionEventKinds.Model.Started;
                /// <summary>
                /// The agent's model selection changed.
                /// </summary>
                internal const string Changed = CopilotSessionEventKinds.Model.Changed;
                /// <summary>
                /// The agent's model selection was resolved.
                /// </summary>
                internal const string Resolved = CopilotSessionEventKinds.Model.Resolved;
                /// <summary>
                /// The agent's model provider reported a failure.
                /// </summary>
                internal const string Failure = CopilotSessionEventKinds.Model.Failure;
            }

            /// <summary>
            /// Agent session health and runtime events.
            /// </summary>
            internal static class Session
            {
                /// <summary>
                /// Common prefix for agent session events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Session.Prefix;
                /// <summary>
                /// Agent session startup began.
                /// </summary>
                internal const string Started = Prefix + "started";
                /// <summary>
                /// The agent session became ready.
                /// </summary>
                internal const string Ready = Prefix + "ready";
                /// <summary>
                /// The agent session or host reported a warning.
                /// </summary>
                internal const string Warning = CopilotSessionEventKinds.Session.Warning;
                /// <summary>
                /// Persisted session or host failures.
                /// </summary>
                internal const string Error = CopilotSessionEventKinds.Session.Error;
                /// <summary>
                /// The agent session reported an informational diagnostic.
                /// </summary>
                internal const string Info = CopilotSessionEventKinds.Session.Info;
                /// <summary>
                /// Agent session health was reported.
                /// </summary>
                internal const string Health = CopilotSessionEventKinds.Session.Health;
                /// <summary>
                /// The agent session rewound its snapshot.
                /// </summary>
                internal const string SnapshotRewound = CopilotSessionEventKinds.Session.SnapshotRewound;
                /// <summary>
                /// An agent session usage checkpoint was recorded.
                /// </summary>
                internal const string UsageCheckpoint = CopilotSessionEventKinds.Session.UsageCheckpoint;
                /// <summary>
                /// The agent session context changed.
                /// </summary>
                internal const string ContextChanged = CopilotSessionEventKinds.Session.ContextChanged;
                /// <summary>
                /// An agent session task completed.
                /// </summary>
                internal const string TaskCompleted = CopilotSessionEventKinds.Session.TaskCompleted;
            }

            /// <summary>
            /// Agent subagent lifecycle events.
            /// </summary>
            internal static class Subagent
            {
                /// <summary>
                /// Common prefix for subagent lifecycle events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Subagent.Prefix;
                /// <summary>
                /// A subagent was selected.
                /// </summary>
                internal const string Selected = CopilotSessionEventKinds.Subagent.Selected;
                /// <summary>
                /// A subagent was deselected.
                /// </summary>
                internal const string Deselected = CopilotSessionEventKinds.Subagent.Deselected;
                /// <summary>
                /// Subagent execution started.
                /// </summary>
                internal const string Started = CopilotSessionEventKinds.Subagent.Started;
                /// <summary>
                /// Subagent execution completed.
                /// </summary>
                internal const string Completed = CopilotSessionEventKinds.Subagent.Completed;
                /// <summary>
                /// Subagent execution failed.
                /// </summary>
                internal const string Failed = CopilotSessionEventKinds.Subagent.Failed;
            }

            /// <summary>
            /// Agent tool lifecycle, progress, and request events.
            /// </summary>
            internal static class Tool
            {
                /// <summary>
                /// Common prefix for agent tool events.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.Tool.Prefix;
                /// <summary>
                /// Agent tool execution started.
                /// </summary>
                internal const string Started = CopilotSessionEventKinds.Tool.Started;
                /// <summary>
                /// Agent tool execution completed.
                /// </summary>
                internal const string Completed = CopilotSessionEventKinds.Tool.Completed;
                /// <summary>
                /// An agent tool reported progress.
                /// </summary>
                internal const string Progress = CopilotSessionEventKinds.Tool.Progress;
                /// <summary>
                /// A tool request was submitted by the user.
                /// </summary>
                internal const string UserRequested = CopilotSessionEventKinds.Tool.UserRequested;
                /// <summary>
                /// Agent tool search activated additional tools.
                /// </summary>
                internal const string SearchActivated = CopilotSessionEventKinds.Tool.SearchActivated;

                /// <summary>
                /// Agent edit-tool events.
                /// </summary>
                internal static class Edit
                {
                    /// <summary>
                    /// Common prefix for agent edit-tool events.
                    /// </summary>
                    internal const string Prefix = CopilotSessionEventKinds.Tool.Edit.Prefix;
                    /// <summary>
                    /// Agent edit-tool execution started.
                    /// </summary>
                    internal const string Started = CopilotSessionEventKinds.Tool.Edit.Started;
                    /// <summary>
                    /// Agent edit-tool execution completed.
                    /// </summary>
                    internal const string Completed = CopilotSessionEventKinds.Tool.Edit.Completed;
                    /// <summary>
                    /// An edit tool reported a parsing issue.
                    /// </summary>
                    internal const string ParseIssue = CopilotSessionEventKinds.Tool.Edit.ParseIssue;
                    /// <summary>
                    /// An edit tool reported file details.
                    /// </summary>
                    internal const string File = CopilotSessionEventKinds.Tool.Edit.File;
                }

                /// <summary>
                /// Agent skill tool events.
                /// </summary>
                internal static class Skill
                {
                    /// <summary>
                    /// Common prefix for skill-tool events.
                    /// </summary>
                    internal const string Prefix = CopilotSessionEventKinds.Tool.Skill.Prefix;
                    /// <summary>
                    /// Skill-tool execution started.
                    /// </summary>
                    internal const string Started = CopilotSessionEventKinds.Tool.Skill.Started;
                    /// <summary>
                    /// Skill-tool execution completed.
                    /// </summary>
                    internal const string Completed = CopilotSessionEventKinds.Tool.Skill.Completed;
                }

                /// <summary>
                /// Agent MCP tool events.
                /// </summary>
                internal static class Mcp
                {
                    /// <summary>
                    /// Common prefix for MCP tool events.
                    /// </summary>
                    internal const string Prefix = CopilotSessionEventKinds.Tool.Mcp.Prefix;
                    /// <summary>
                    /// MCP tool execution started.
                    /// </summary>
                    internal const string Started = CopilotSessionEventKinds.Tool.Mcp.Started;
                    /// <summary>
                    /// MCP tool execution completed.
                    /// </summary>
                    internal const string Completed = CopilotSessionEventKinds.Tool.Mcp.Completed;
                }

                /// <summary>
                /// Agent subagent launch tool events.
                /// </summary>
                internal static class Subagent
                {
                    /// <summary>
                    /// Common prefix for subagent launch-tool events.
                    /// </summary>
                    internal const string Prefix = CopilotSessionEventKinds.Tool.Subagent.Prefix;
                    /// <summary>
                    /// Subagent launch-tool execution started.
                    /// </summary>
                    internal const string Started = CopilotSessionEventKinds.Tool.Subagent.Started;
                    /// <summary>
                    /// Subagent launch-tool execution completed.
                    /// </summary>
                    internal const string Completed = CopilotSessionEventKinds.Tool.Subagent.Completed;
                }
            }

            /// <summary>
            /// Agent policy events.
            /// </summary>
            internal static class Policy
            {
                /// <summary>
                /// Common prefix for agent policy events.
                /// </summary>
                internal const string Prefix = Agent.Prefix + "policy.";
                /// <summary>
                /// An agent action was filtered by policy.
                /// </summary>
                internal const string Filtered = Prefix + "filtered";
            }

            /// <summary>
            /// Agent external MCP observability events.
            /// </summary>
            internal static class External
            {
                /// <summary>
                /// Common prefix for external MCP notifications.
                /// </summary>
                internal const string Prefix = CopilotSessionEventKinds.External.Prefix;
                /// <summary>
                /// An external MCP tool completed.
                /// </summary>
                internal const string McpToolCompleted = CopilotSessionEventKinds.External.McpToolCompleted;
                /// <summary>
                /// An MCP OAuth notification was received.
                /// </summary>
                internal const string McpOauth = CopilotSessionEventKinds.External.McpOauth;
                /// <summary>
                /// MCP server configuration was loaded.
                /// </summary>
                internal const string McpServersLoaded = CopilotSessionEventKinds.External.McpServersLoaded;
                /// <summary>
                /// An MCP server reported its status.
                /// </summary>
                internal const string McpServerStatus = CopilotSessionEventKinds.External.McpServerStatus;
            }
        }

        /// <summary>
        /// Event kinds emitted for Copilot agent prompt sends.
        /// </summary>
        internal static class AgentPrompt
        {
            /// <summary>
            /// Common prefix for agent prompt events.
            /// </summary>
            internal const string Prefix = "agent.prompt.";
            /// <summary>
            /// A prompt was sent to an agent.
            /// </summary>
            internal const string Sent = Prefix + "sent";
        }

        /// <summary>
        /// Target decision governance events.
        /// </summary>
        internal static class Decision
        {
            /// <summary>
            /// Common prefix for execution decision event kinds.
            /// </summary>
            internal const string Prefix = "decision.";
            /// <summary>
            /// Event emitted when decision evaluation starts.
            /// </summary>
            internal const string Started = Prefix + "started";
            /// <summary>
            /// Event emitted after decision evidence is collected.
            /// </summary>
            internal const string Evidence = Prefix + "evidence";
            /// <summary>
            /// Event emitted after the deterministic envelope is evaluated.
            /// </summary>
            internal const string Evaluated = Prefix + "evaluated";
            /// <summary>
            /// Event emitted when the decision agent proposes an outcome.
            /// </summary>
            internal const string Proposed = Prefix + "proposed";
            /// <summary>
            /// Event emitted when deterministic evidence constrains a proposal.
            /// </summary>
            internal const string Constrained = Prefix + "constrained";
            /// <summary>
            /// Event emitted after the accepted decision is persisted.
            /// </summary>
            internal const string Decided = Prefix + "decided";
            /// <summary>
            /// Event emitted when decision evaluation fails.
            /// </summary>
            internal const string Failed = Prefix + "failed";
        }

        /// <summary>
        /// Semantic review pipeline events.
        /// </summary>
        internal static class Review
        {
            /// <summary>
            /// Common prefix for review pipeline events.
            /// </summary>
            internal const string Prefix = "review.";
            /// <summary>
            /// Existing-change capture and analysis have started.
            /// </summary>
            internal const string AnalysisStarted = Prefix + "analysis.started";
            /// <summary>
            /// Review planning completed.
            /// </summary>
            internal const string PlanCompleted = Prefix + "plan.completed";
            /// <summary>
            /// A review batch completed.
            /// </summary>
            internal const string BatchCompleted = Prefix + "batch.completed";
            /// <summary>
            /// Review processing completed.
            /// </summary>
            internal const string Completed = Prefix + "completed";

            /// <summary>
            /// Transform-wide generated review summary events.
            /// </summary>
            internal static class Summary
            {
                /// <summary>
                /// Prefix shared by generated review summary events.
                /// </summary>
                internal const string Prefix = Review.Prefix + "summary.";
                /// <summary>
                /// Review summary generation started.
                /// </summary>
                internal const string Started = Prefix + "started";
                /// <summary>
                /// Review summary generation completed.
                /// </summary>
                internal const string Completed = Prefix + "completed";
                /// <summary>
                /// Review summary generation failed.
                /// </summary>
                internal const string Failed = Prefix + "failed";
            }

            /// <summary>
            /// Terminal review claim outcomes.
            /// </summary>
            internal static class Claim
            {
                /// <summary>
                /// Common prefix for review claim outcomes.
                /// </summary>
                internal const string Prefix = Review.Prefix + "claim.";
                /// <summary>
                /// A review claim was rejected.
                /// </summary>
                internal const string Rejected = Prefix + "rejected";
                /// <summary>
                /// A review claim was contradicted by evidence.
                /// </summary>
                internal const string Contradicted = Prefix + "contradicted";
            }
        }

        /// <summary>
        /// Contract authoring and revision events.
        /// </summary>
        internal static class Contract
        {
            /// <summary>
            /// Common prefix for contract authoring events.
            /// </summary>
            internal const string Prefix = "contract.";
        }

        /// <summary>
        /// Transform creation and revision events.
        /// </summary>
        internal static class Transform
        {
            /// <summary>
            /// A transform was created.
            /// </summary>
            internal const string Created = "transform.created";
            /// <summary>
            /// A transform was revised.
            /// </summary>
            internal const string Revised = "transform.revised";
        }

        /// <summary>
        /// System-level infrastructure events.
        /// </summary>
        internal static class System
        {
            /// <summary>
            /// Common prefix for system infrastructure events.
            /// </summary>
            internal const string Prefix = "system.";
        }

        /// <summary>
        /// Runtime host events.
        /// </summary>
        internal static class Runtime
        {
            /// <summary>
            /// Common prefix for runtime host events.
            /// </summary>
            internal const string Prefix = "runtime.";
            /// <summary>
            /// A runtime coordination service reported degraded availability.
            /// </summary>
            internal const string Warning = Prefix + "warning";
        }

        /// <summary>
        /// Dashboard client events.
        /// </summary>
        internal static class Dashboard
        {
            /// <summary>
            /// Common prefix for dashboard client events.
            /// </summary>
            internal const string Prefix = "dashboard.";
        }

        /// <summary>
        /// Health probe events.
        /// </summary>
        internal static class Health
        {
            /// <summary>
            /// Common prefix for health probe events.
            /// </summary>
            internal const string Prefix = "health.";
        }
    }

    /// <summary>
    /// Prompt-kind attribute values for <see cref="TransformEventKinds.AgentPrompt.Sent"/> events.
    /// </summary>
    internal static class TransformAgentPromptKinds
    {
        /// <summary>
        /// Prompt sent to the target execution agent.
        /// </summary>
        internal const string Target = "target";
        /// <summary>
        /// Prompt sent to the decision agent.
        /// </summary>
        internal const string Decision = "decision";
        /// <summary>
        /// Prompt sent to the pattern-review agent.
        /// </summary>
        internal const string Reviewer = "reviewer";
        /// <summary>
        /// Prompt sent to the transform-wide semantic group classifier.
        /// </summary>
        internal const string SemanticGroupClassifier = "semantic-group-classifier";
        /// <summary>
        /// Prompt sent to the transform-wide semantic hierarchy classifier.
        /// </summary>
        internal const string SemanticHierarchyClassifier = "semantic-hierarchy-classifier";
        /// <summary>
        /// Prompt sent to transform-wide review.
        /// </summary>
        internal const string Review = "review";
    }

    /// <summary>
    /// Central taxonomy for durable transform event categories.
    /// </summary>
    internal static class TransformEventTaxonomy
    {
        /// <summary>
        /// Agent activity and observability events.
        /// </summary>
        internal const string Agents = "agents";
        /// <summary>
        /// Mechanical and semantic classification events.
        /// </summary>
        internal const string Classification = "classification";
        /// <summary>
        /// Iteration, queue, and target execution events.
        /// </summary>
        internal const string Execution = "execution";
        /// <summary>
        /// Evidence capture and validation events.
        /// </summary>
        internal const string Evidence = "evidence";
        /// <summary>
        /// Execution decision and policy events.
        /// </summary>
        internal const string Governance = "governance";
        /// <summary>
        /// Contract authoring and transform definition events.
        /// </summary>
        internal const string Contract = "contract";
        /// <summary>
        /// Review planning, assessment, and summary events.
        /// </summary>
        internal const string Review = "review";
        /// <summary>
        /// Infrastructure, runtime, dashboard, and health events.
        /// </summary>
        internal const string System = "system";
        /// <summary>
        /// Events without a recognized category.
        /// </summary>
        internal const string Unknown = "unknown";

        /// <summary>
        /// Resolves the durable category for a raw event kind.
        /// </summary>
        internal static string GetCategory(string kind)
        {
            kind = kind.TrimToNull()?.ToLowerInvariant();
            if (kind is null) return Unknown;
            if (kind.StartsWith(TransformEventKinds.Iteration.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Queue.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Target.Prefix, StringComparison.Ordinal)) {
                return Execution;
            }
            if (kind.StartsWith(TransformEventKinds.Review.Prefix, StringComparison.Ordinal)) {
                return Review;
            }
            if (kind.StartsWith(TransformEventKinds.Classification.Prefix, StringComparison.Ordinal)) {
                return Classification;
            }
            if (kind.StartsWith(TransformEventKinds.Evidence.Prefix, StringComparison.Ordinal)) {
                return Evidence;
            }
            if (kind.StartsWith(TransformEventKinds.Decision.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Policy.Prefix, StringComparison.Ordinal)) {
                return Governance;
            }
            if (kind.StartsWith(TransformEventKinds.AgentPrompt.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Tool.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Permission.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Assistant.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Input.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Skill.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Environment.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Workspace.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Hook.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Model.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Session.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Subagent.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.External.Prefix, StringComparison.Ordinal)
                || kind is TransformEventKinds.Agent.ActivityChanged) {
                return Agents;
            }
            if (kind.StartsWith(TransformEventKinds.Contract.Prefix, StringComparison.Ordinal)
                || kind is TransformEventKinds.Transform.Created or TransformEventKinds.Transform.Revised) {
                return Contract;
            }
            if (kind.StartsWith(TransformEventKinds.System.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Runtime.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Dashboard.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Health.Prefix, StringComparison.Ordinal)) {
                return System;
            }
            return Unknown;
        }

        /// <summary>
        /// Normalizes a supplied category value to the durable taxonomy.
        /// </summary>
        internal static string NormalizeCategory(string category, string kind = null)
        {
            category = category.TrimToNull()?.ToLowerInvariant();
            return category is Execution or Agents or Evidence or Classification or Review or Governance or Contract or System or Unknown
                ? category
                : GetCategory(kind);
        }
    }

    /// <summary>
    /// Bounded durable event query options.
    /// </summary>
    internal sealed record TransformEventQuery
    {
        /// <summary>
        /// Exclusive lower event-sequence bound.
        /// </summary>
        public long? AfterSequence { get; init; }

        /// <summary>
        /// Exclusive upper event-sequence bound.
        /// </summary>
        public long? BeforeSequence { get; init; }

        /// <summary>
        /// Maximum number of events to return.
        /// </summary>
        public int Limit { get; init; } = 250;
        /// <summary>
        /// One-based index of the current event page.
        /// </summary>
        public int? PageIndex { get; init; }

        /// <summary>
        /// Exact event sequence to center in the window.
        /// </summary>
        public long? EventSequence { get; init; }

        /// <summary>
        /// Optional transform iteration identifier filter.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Optional target identifier filter.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Optional normalized severity filter.
        /// </summary>
        public string Severity { get; init; }

        /// <summary>
        /// Optional event kind filter.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Optional event category filter.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Optional case-insensitive event text filter.
        /// </summary>
        public string Search { get; init; }
    }

    /// <summary>
    /// A bounded durable event window and directional paging hints.
    /// </summary>
    /// <param name="Events">Events ordered by durable sequence.</param>
    /// <param name="HasOlder">Whether an older matching page exists.</param>
    /// <param name="HasNewer">Whether a newer matching page exists.</param>
    /// <param name="TotalCount">Total matching event count.</param>
    /// <param name="PageIndex">One-based page index.</param>
    internal sealed record TransformEventWindow(
        IReadOnlyList<TransformEvent> Events,
        bool HasOlder,
        bool HasNewer,
        long TotalCount = 0,
        int PageIndex = 1)
    {
        /// <summary>
        /// Lowest sequence included in the window.
        /// </summary>
        public long FirstSequence => Events.Select(evt => evt.Sequence ?? 0).DefaultIfEmpty(0).Min();
        /// <summary>
        /// Highest sequence included in the window.
        /// </summary>
        public long LastSequence => Events.Select(evt => evt.Sequence ?? 0).DefaultIfEmpty(0).Max();
    }

    /// <summary>
    /// Optional context and payload values for emitting one transform event.
    /// </summary>
    internal sealed record TransformEventEmitOptions
    {
        /// <summary>
        /// Optional monotonic transform iteration id associated with the event.
        /// </summary>
        public long? IterationId { get; init; }

        /// <summary>
        /// Optional target id associated with the event.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// Optional queue item id associated with the event.
        /// </summary>
        public string QueueItemId { get; init; }

        /// <summary>
        /// Optional queue attempt number.
        /// </summary>
        public int? QueueAttempt { get; init; }

        /// <summary>
        /// Optional target execution pass number.
        /// </summary>
        public int? Pass { get; init; }

        /// <summary>
        /// Optional subagent instance id.
        /// </summary>
        public string AgentId { get; init; }

        /// <summary>
        /// Optional Copilot session id.
        /// </summary>
        public string SessionId { get; init; }

        /// <summary>
        /// Event severity.
        /// </summary>
        public string Severity { get; init; } = "info";

        /// <summary>
        /// Optional decision.
        /// </summary>
        public string Decision { get; init; }

        /// <summary>
        /// Optional status value.
        /// </summary>
        public string Status { get; init; }

        /// <summary>
        /// Optional concise readable event summary.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Optional concise reason or failure detail.
        /// </summary>
        public string Reason { get; init; }

        /// <summary>
        /// Optional full event content for detail views.
        /// </summary>
        public string Content { get; init; }

        /// <summary>
        /// Optional compact structured attributes.
        /// </summary>
        public object Attributes { get; init; }
    }

    /// <summary>
    /// Durable transform event sink persistence options.
    /// </summary>
    internal sealed record TransformEventSinkOptions
    {
        /// <summary>
        /// Gets whether detailed local agent events should be omitted from durable storage.
        /// </summary>
        public bool CompactEvents { get; init; }
    }

    /// <summary>
    /// Observes OS activity for a transform database and its SQLite journals.
    /// </summary>
    internal sealed class TransformDatabaseActivityWatcher : IDisposable
    {
        /// <summary>
        /// Default interval for coalescing database activity.
        /// </summary>
        internal static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(75);

        /// <summary>
        /// Database filename used to filter journal activity.
        /// </summary>
        private readonly string databaseFileName;

        /// <summary>
        /// Lightweight wake callback; database reads belong to the subscriber.
        /// </summary>
        private readonly Action onActivity;

        /// <summary>
        /// Reports watcher failures to the owning subscriber.
        /// </summary>
        private readonly Action<Exception> onError;

        /// <summary>
        /// Owned filesystem notification registration.
        /// </summary>
        private readonly FileSystemWatcher watcher;

        /// <summary>
        /// Registers callbacks before enabling filesystem notifications.
        /// </summary>
        internal TransformDatabaseActivityWatcher(string databasePath, Action onActivity, Action<Exception> onError)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
            ArgumentNullException.ThrowIfNull(onActivity);
            ArgumentNullException.ThrowIfNull(onError);
            databaseFileName = Path.GetFileName(databasePath);
            this.onActivity = onActivity;
            this.onError = onError;
            watcher = new FileSystemWatcher(Path.GetDirectoryName(Path.GetFullPath(databasePath)), $"{databaseFileName}*") {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.Attributes | NotifyFilters.FileName | NotifyFilters.LastWrite
                    | NotifyFilters.CreationTime | NotifyFilters.Size
            };
            try {
                watcher.Changed += OnActivity;
                watcher.Created += OnActivity;
                watcher.Deleted += OnActivity;
                watcher.Renamed += OnActivity;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;
            }
            catch {
                watcher.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Ignores similarly named files that are not SQLite journals.
        /// </summary>
        private void OnActivity(object sender, FileSystemEventArgs args)
        {
            var name = args.Name ?? Path.GetFileName(args.FullPath) ?? string.Empty;
            if (string.Equals(name, databaseFileName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith($"{databaseFileName}-", StringComparison.OrdinalIgnoreCase)) {
                onActivity();
            }
        }

        /// <summary>
        /// Reports OS notification failures without treating them as cancellation.
        /// </summary>
        private void OnError(object sender, ErrorEventArgs args) => onError(args.GetException());

        /// <inheritdoc/>
        public void Dispose() => watcher.Dispose();
    }

    /// <summary>
    /// Bounded in-process fan-out for newly committed transform events.
    /// </summary>
    internal static class TransformEventNotifications
    {
        /// <summary>
        /// Maximum pending commit notifications retained per subscriber.
        /// </summary>
        private const int SubscriberCapacity = 256;

        /// <summary>
        /// Active subscribers grouped by transform identifier.
        /// </summary>
        private static readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Channel<Notification>>> Subscribers =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Compact same-process signal for a committed event or projection refresh.
        /// </summary>
        /// <param name="TransformId">Transform owning the notification.</param>
        /// <param name="Sequence">Durable sequence covered by the notification.</param>
        /// <param name="Event">Committed event, or null for a projection refresh.</param>
        /// <param name="ProjectionRefresh">Whether only an event-derived projection changed.</param>
        internal sealed record Notification(
            string TransformId,
            long Sequence,
            TransformEvent Event,
            bool ProjectionRefresh);

        /// <summary>
        /// Creates a bounded subscription for one transform's committed events.
        /// </summary>
        internal static Subscription Subscribe(string transformId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            var id = Guid.NewGuid();
            var channel = Channel.CreateBounded<Notification>(new BoundedChannelOptions(SubscriberCapacity) {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
            Subscribers.GetOrAdd(transformId, _ => new ConcurrentDictionary<Guid, Channel<Notification>>())[id] = channel;
            return new Subscription(transformId, id, channel.Reader);
        }

        /// <summary>
        /// Publishes a newly committed durable event to active same-process subscribers.
        /// </summary>
        internal static void Publish(TransformEvent evt)
        {
            if (evt is null || string.IsNullOrWhiteSpace(evt.TransformId)) {
                return;
            }
            if (!Subscribers.TryGetValue(evt.TransformId, out var subscribers)) {
                return;
            }
            foreach (var (id, channel) in subscribers) {
                if (channel.Writer.TryWrite(new Notification(evt.TransformId, evt.Sequence ?? 0, evt, false))) continue;
                if (subscribers.TryRemove(id, out var overflowed)) {
                    overflowed.Writer.TryComplete();
                }
            }
            if (subscribers.IsEmpty) {
                Subscribers.TryRemove(evt.TransformId, out _);
            }
        }

        /// <summary>
        /// Publishes a same-sequence refresh after an event-derived projection commits.
        /// </summary>
        internal static void PublishProjectionRefresh(string transformId, long sequence)
        {
            if (string.IsNullOrWhiteSpace(transformId) || sequence <= 0
                || !Subscribers.TryGetValue(transformId, out var subscribers)) {
                return;
            }
            var notification = new Notification(transformId, sequence, null, true);
            foreach (var (id, channel) in subscribers) {
                if (channel.Writer.TryWrite(notification)) continue;
                if (subscribers.TryRemove(id, out var overflowed)) {
                    overflowed.Writer.TryComplete();
                }
            }
            if (subscribers.IsEmpty) {
                Subscribers.TryRemove(transformId, out _);
            }
        }

        /// <summary>
        /// Owns one transform notification channel registration.
        /// </summary>
        internal sealed class Subscription : IDisposable
        {
            /// <summary>
            /// Transform whose notification registration is owned.
            /// </summary>
            private readonly string transformId;

            /// <summary>
            /// Unique registration identity.
            /// </summary>
            private readonly Guid id;

            /// <summary>
            /// Whether this registration has been removed.
            /// </summary>
            private bool disposed;

            /// <summary>
            /// Creates an owned registration over a bounded notification reader.
            /// </summary>
            internal Subscription(string transformId, Guid id, ChannelReader<Notification> reader)
            {
                this.transformId = transformId;
                this.id = id;
                Reader = reader;
            }

            /// <summary>
            /// Reader for notifications owned by this subscription.
            /// </summary>
            internal ChannelReader<Notification> Reader { get; }

            /// <inheritdoc />
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (!Subscribers.TryGetValue(transformId, out var subscribers)) return;
                if (subscribers.TryRemove(id, out var channel)) {
                    channel.Writer.TryComplete();
                }
                if (subscribers.IsEmpty) {
                    Subscribers.TryRemove(transformId, out _);
                }
            }
        }
    }

    /// <summary>
    /// Writes durable transform events and optional live event stream records.
    /// </summary>
    internal sealed class TransformEventSink
    {
        /// <summary>
        /// Maximum length for event summaries mirrored to durable and live streams.
        /// </summary>
        private const int MaxSummaryLength = 240;

        /// <summary>
        /// Maximum length for durable full-detail event text.
        /// </summary>
        private const int MaxDetailLength = 8192;

        /// <summary>
        /// JSON options used for compact event records.
        /// </summary>
        private static readonly JsonSerializerOptions EventJsonOptions = new(Settings.DefaultSerializerOptions) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Transform that owns the durable event records.
        /// </summary>
        private readonly Transform transform;

        /// <summary>
        /// Optional writer for live JSONL mirroring, normally stderr in --json mode.
        /// </summary>
        private readonly TextWriter liveWriter;

        /// <summary>
        /// Persistence options for this sink.
        /// </summary>
        private readonly TransformEventSinkOptions options;

        /// <summary>
        /// Serializes live writes for this sink.
        /// </summary>
        private readonly Lock gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="TransformEventSink"/> class.
        /// </summary>
        /// <param name="transform">The transform whose database should receive durable events.</param>
        /// <param name="liveWriter">Optional live event writer; null disables live mirroring.</param>
        /// <param name="options">Optional durable persistence options.</param>
        internal TransformEventSink(
            Transform transform,
            TextWriter liveWriter = null,
            TransformEventSinkOptions options = null)
        {
            this.transform = transform ?? throw new ArgumentNullException(nameof(transform));
            this.liveWriter = liveWriter;
            this.options = options ?? new TransformEventSinkOptions();
        }

        /// <summary>
        /// Emits one durable transform event.
        /// </summary>
        /// <param name="kind">The transform event kind.</param>
        /// <param name="options">Optional event context and payload values.</param>
        /// <returns>The emitted event record.</returns>
        internal TransformEvent Emit(
            string kind,
            TransformEventEmitOptions options = null) =>
            EmitEvent(eventId: null, kind, options);

        /// <summary>
        /// Emits one durable transform event at most once for a stable event identity.
        /// </summary>
        internal TransformEvent EmitOnce(
            string eventId,
            string kind,
            TransformEventEmitOptions options = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(eventId, nameof(eventId));
            return EmitEvent(eventId.Trim(), kind, options);
        }

        /// <summary>
        /// Builds and emits one ordinary or idempotent durable transform event.
        /// </summary>
        private TransformEvent EmitEvent(
            string eventId,
            string kind,
            TransformEventEmitOptions options)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind, nameof(kind));
            options ??= new TransformEventEmitOptions();
            var normalizedReason = NormalizeContent(options.Reason);
            var explicitContent = NormalizeContent(options.Content);
            var contentSource = explicitContent ?? (normalizedReason?.Length > MaxSummaryLength ? normalizedReason : null);
            var (reasonValue, _) = TruncateDetail(normalizedReason);
            var (contentValue, contentTruncated) = TruncateDetail(contentSource);
            var evt = new TransformEvent {
                EventId = eventId ?? CreateEventId(),
                Kind = kind.Trim(),
                TransformId = transform.Id,
                TransformName = transform.Name,
                Timestamp = DateTimeOffset.UtcNow,
                IterationId = options.IterationId,
                TargetId = options.TargetId.TrimToNull(),
                QueueItemId = options.QueueItemId.TrimToNull(),
                QueueAttempt = options.QueueAttempt,
                Pass = options.Pass,
                AgentId = options.AgentId.TrimToNull(),
                SessionId = options.SessionId.TrimToNull(),
                Severity = NormalizeSeverity(options.Severity),
                Decision = options.Decision.TrimToNull(),
                Status = options.Status.TrimToNull(),
                Summary = NormalizeSummary(options.Summary),
                Reason = reasonValue,
                Content = contentValue,
                ContentTruncated = contentTruncated,
                AttributesJson = SerializeAttributes(options.Attributes)
            };
            if (!ShouldPersist(evt)) {
                return null;
            }
            if (eventId is null) {
                evt = TransformDatabase.Open(transform.DatabaseFilePath).AppendEvent(transform, evt);
                lock (gate) {
                    WriteLiveEvent(evt);
                }
                return evt;
            }
            var (Event, Inserted) = TransformDatabase.Open(transform.DatabaseFilePath)
                .AppendEventIfMissing(transform, evt);
            if (Inserted) {
                lock (gate) {
                    WriteLiveEvent(Event);
                }
            }
            return Event;
        }

        /// <summary>
        /// Returns whether an event should be durably persisted for this sink.
        /// </summary>
        private bool ShouldPersist(TransformEvent evt)
        {
            if (evt is null || string.IsNullOrWhiteSpace(evt.Kind)) {
                return false;
            }
            if (!options.CompactEvents || IsAttentionSeverity(evt.Severity)) {
                return true;
            }
            var kind = evt.Kind;
            if (kind.StartsWith(TransformEventKinds.Agent.Permission.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Hook.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Assistant.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Environment.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Workspace.Prefix, StringComparison.Ordinal)
                || kind.StartsWith(TransformEventKinds.Agent.Model.Prefix, StringComparison.Ordinal)
                || kind is TransformEventKinds.Agent.Session.Info
                || kind is TransformEventKinds.Agent.Session.Health
                || kind is TransformEventKinds.Agent.Session.UsageCheckpoint
                || kind is TransformEventKinds.Agent.Session.ContextChanged
                || kind is TransformEventKinds.Agent.Tool.Progress
                || kind is TransformEventKinds.Agent.Tool.SearchActivated
                || kind is TransformEventKinds.Agent.External.McpOauth
                || kind is TransformEventKinds.Agent.External.McpServersLoaded
                || kind is TransformEventKinds.Agent.External.McpServerStatus) {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Returns whether an event severity should always be persisted.
        /// </summary>
        private static bool IsAttentionSeverity(string severity) =>
            string.Equals(severity, "warning", StringComparison.OrdinalIgnoreCase)
            || string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Writes one event to the live stream when live mirroring is enabled.
        /// </summary>
        /// <param name="evt">The event record to write.</param>
        private void WriteLiveEvent(TransformEvent evt)
        {
            if (liveWriter is null) {
                return;
            }
            try {
                liveWriter.WriteLine(JsonSerializer.Serialize(evt, EventJsonOptions));
                liveWriter.Flush();
            }
            catch {
                // Durable events remain authoritative when live mirroring is unavailable.
            }
        }

        /// <summary>
        /// Creates a stable event id prefix.
        /// </summary>
        private static string CreateEventId() => $"evt_{Guid.NewGuid():N}";

        /// <summary>
        /// Serializes compact event attributes into deterministic JSON when possible.
        /// </summary>
        /// <param name="attributes">The raw attribute payload.</param>
        /// <returns>A normalized attribute payload, or null when no attributes are present.</returns>
        private static string SerializeAttributes(object attributes)
        {
            if (attributes is null) {
                return null;
            }
            if (attributes is string json) {
                return json.TrimToNull();
            }
            if (attributes is IDictionary<string, int> intAttributes) {
                var normalized = intAttributes.Count == 0
                    ? null
                    : intAttributes
                        .Where(kvp => !string.IsNullOrWhiteSpace(kvp.Key))
                        .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
                return normalized is null
                    ? null
                    : JsonSerializer.Serialize(normalized, EventJsonOptions);
            }
            return JsonSerializer.Serialize(attributes, EventJsonOptions);
        }

        /// <summary>
        /// Normalizes event severity to the small queryable set supported by the event table.
        /// </summary>
        /// <param name="severity">The supplied severity value.</param>
        /// <returns>A supported severity value.</returns>
        private static string NormalizeSeverity(string severity)
        {
            severity = severity.TrimToNull()?.ToLowerInvariant() ?? "info";
            return severity is "debug" or "info" or "warning" or "error"
                ? severity
                : "info";
        }

        /// <summary>
        /// Normalizes and truncates a compact summary before it is written to an event stream.
        /// </summary>
        /// <param name="value">The text value to normalize.</param>
        /// <returns>The normalized text, or null when the value is empty.</returns>
        private static string NormalizeSummary(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                return null;
            }
            value = value.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\n', ' ')
                .Trim();
            return value.Length <= MaxSummaryLength ? value : value[..MaxSummaryLength] + "...";
        }

        /// <summary>
        /// Normalizes detail text while preserving line breaks.
        /// </summary>
        private static string NormalizeContent(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                return null;
            }
            value = value.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>
        /// Caps detail text to the durable event safety limit.
        /// </summary>
        private static (string Value, bool Truncated) TruncateDetail(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) {
                return (null, false);
            }
            return value.Length <= MaxDetailLength
                ? (value, false)
                : (value[..MaxDetailLength], true);
        }
    }

    /// <summary>
    /// Transform event query methods shared by CLI and dashboard read models.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads one bounded event window without introducing dashboard DTO dependencies.
        /// </summary>
        internal TransformEventWindow ListTransformEvents(string idOrName, TransformEventQuery query)
            => ReadTransformContext(
                idOrName,
                (context, database) =>
                    database.LoadEventWindow(context.Id, context.Name, query));
    }
}
