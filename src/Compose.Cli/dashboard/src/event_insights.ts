////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      event_insights.ts
//
//  Abstract:
//      Transform-wide Event Insights presentation helpers.
//

import type { TransformEventInsights } from "./types";
import { formatDurationMs } from "./ui/format";

/** One measured checkpoint phase in the Event Insights panel. */
export interface EventInsightPhase {
  key: string;
  label: string;
  durationMs: number;
  duration: string;
  share: number;
}

/** One headline metric in the Event Insights panel. */
export interface EventInsightMetric {
  label: string;
  value: string;
  detail: string;
}

/** One compact activity badge in the Event Insights panel. */
export interface EventInsightActivityItem {
  label: string;
  value: string;
  /** Optional leading, connector, and trailing value segments. */
  valueParts?: [string, string, string];
  added?: string;
  removed?: string;
}

/** One actual model's cumulative usage in the transform. */
export interface EventInsightModelUsage {
  model: string;
  reasoning?: string;
  calls: string;
  duration: string;
  tokens: string;
  aiCredits: string;
}

/** Filter-independent presentation model for the transform and latest iteration. */
export interface EventInsightsPresentation {
  alerts: Array<{ tone: "warning" | "error"; label: string }>;
  metrics: EventInsightMetric[];
  phases: EventInsightPhase[];
  modelMeta: Array<{ label: string; value: string; suffix?: string }>;
  models: EventInsightModelUsage[];
  activity: EventInsightActivityItem[];
  targetActivity: EventInsightActivityItem[];
}

/** Builds a stable Event Insights presentation from the cumulative materialized projection. */
export function eventInsightsPresentation(insights: TransformEventInsights): EventInsightsPresentation {
  const visiblePhases = [
    ["execution", "Execution", insightNumber(insights.executionMs)],
    ["review", "Review", insightNumber(insights.reviewMs)],
    ["other", "Other", insightNumber(insights.otherMs)],
  ] as const;
  const phaseTotal = visiblePhases.reduce((total, phase) => total + phase[2], 0);
  const modelDurationMs = insightNumber(insights.modelDurationMs);
  const latestIterationModelDurationMs = insightNumber(insights.latestIterationModelDurationMs);
  const warningCount = insightNumber(insights.warningCount);
  const errorCount = insightNumber(insights.errorCount);
  const rawModelUsage = (Array.isArray(insights.modelUsage) ? [...insights.modelUsage] : [])
    .sort((left, right) =>
      String(left.model ?? "").localeCompare(String(right.model ?? ""), undefined, { sensitivity: "base" })
      || String(left.reasoningEffort ?? "").localeCompare(
        String(right.reasoningEffort ?? ""),
        undefined,
        { sensitivity: "base" }));
  const requestedModel = String(insights.requestedModel ?? "auto").trim() || "auto";
  const requestedReasoning = eventInsightReasoning(insights.requestedReasoningEffort);
  const phases = visiblePhases.map(([key, label, durationMs]) => ({
    key,
    label,
    durationMs,
    duration: formatDurationMs(durationMs),
    share: phaseTotal ? (durationMs / phaseTotal) * 100 : 0,
  }));
  const trackedPhases = phases.filter(phase => phase.key !== "other");
  const hasTrackedPhaseTiming = trackedPhases.some(phase => phase.durationMs > 0);
  const slowest = trackedPhases.reduce(
    (result, phase) => phase.durationMs > result.durationMs ? phase : result,
    trackedPhases[0]);
  return {
    alerts: [
      ...(warningCount > 0 ? [{ tone: "warning" as const, label: eventInsightCountLabel(warningCount, "warning") }] : []),
      ...(errorCount > 0 ? [{ tone: "error" as const, label: eventInsightCountLabel(errorCount, "error") }] : []),
    ],
    metrics: ([
      {
        label: "Total runtime",
        value: formatDurationMs(insights.wallClockMs),
        detail: `${formatDurationMs(modelDurationMs)} model time`,
      },
      insightNumber(insights.iterationCount) > 1 ? {
        label: "Latest iteration",
        value: formatDurationMs(insights.latestIterationWallClockMs),
        detail: `${formatDurationMs(latestIterationModelDurationMs)} model time`,
      } : null,
      {
        label: "Slowest phase",
        value: hasTrackedPhaseTiming ? slowest.label : "N/A",
        detail: hasTrackedPhaseTiming ? slowest.duration : "No timing yet",
      },
    ] as Array<EventInsightMetric | null>).filter((metric): metric is EventInsightMetric => metric !== null),
    phases,
    modelMeta: [
      { label: "Requested", value: requestedModel, suffix: requestedReasoning },
      nonzeroEventInsightItem("Assistant turns", insights.assistantTurnCount),
      nonzeroEventInsightItem("Prompts sent", insights.promptCount),
      nonzeroEventInsightItem("Subagents launched", insights.subagentCount),
      nonzeroEventInsightItem("Skills invoked", insights.skillInvocationCount),
      nonzeroEventInsightItem("Tools called", insights.toolCallCount),
      nonzeroEventInsightItem("MCP tools called", insights.mcpToolCallCount),
    ].filter(isEventInsightItem),
    models: rawModelUsage.map(model => {
      const durationMs = insightNumber(model.durationMs);
      const callCount = insightNumber(model.callCount);
      const tokenCount = insightNumber(model.inputTokens) + insightNumber(model.outputTokens);
      const actualModel = String(model.model ?? "unknown");
      return {
        model: actualModel,
        reasoning: eventInsightReasoning(model.reasoningEffort),
        calls: eventInsightCount(callCount),
        duration: formatDurationMs(durationMs),
        tokens: eventInsightCount(tokenCount),
        aiCredits: eventInsightCredits(model.aiCredits),
      };
    }),
    activity: ([
      nonzeroEventInsightItem("Iterations", insights.iterationCount),
      projectionChangeInsightItem(insights),
    ] as Array<EventInsightActivityItem | null>).filter(isEventInsightItem),
    targetActivity: ([
      targetSelectionInsightItem(
        insights.latestSelectedTargetCount,
        insights.latestCatalogTargetCount),
      nonzeroEventInsightItem("Executions", insights.targetExecutionCount),
      nonzeroEventInsightItem("Passes", insights.passCount),
      nonzeroEventInsightItem("Validations", insights.validationCount),
    ] as Array<EventInsightActivityItem | null>).filter(isEventInsightItem),
  };
}

/** Returns one meaningful reasoning token without presenting an unresolved SDK default. */
function eventInsightReasoning(value: unknown): string | undefined {
  const reasoning = String(value ?? "").trim().toLowerCase();
  return reasoning && reasoning !== "default" ? reasoning : undefined;
}

/** Builds latest-iteration target membership metadata for target activity. */
function targetSelectionInsightItem(
  selectedValue: unknown,
  catalogValue: unknown): EventInsightActivityItem | null {
  const selected = insightNumber(selectedValue);
  const catalog = insightNumber(catalogValue);
  return selected > 0 && catalog >= selected
    ? {
      label: "Selected",
      value: `${eventInsightCount(selected)} of ${eventInsightCount(catalog)}`,
      valueParts: [eventInsightCount(selected), "of", eventInsightCount(catalog)],
    }
    : null;
}

/** Builds latest-projection changed-file counts with line deltas. */
function projectionChangeInsightItem(insights: TransformEventInsights): EventInsightActivityItem | null {
  const count = insightNumber(insights.classifiedFileCount);
  const added = insightNumber(insights.addedLineCount);
  const removed = insightNumber(insights.deletedLineCount);
  if (count <= 0 && added <= 0 && removed <= 0) return null;
  return {
    label: "Files changed",
    value: eventInsightCount(count),
    added: `+${eventInsightCount(added)}`,
    removed: `\u2212${eventInsightCount(removed)}`,
  };
}

/** Builds a count badge only when the value is nonzero. */
function nonzeroEventInsightItem(label: string, value: unknown): EventInsightActivityItem | null {
  const count = insightNumber(value);
  return count > 0 ? { label, value: eventInsightCount(count) } : null;
}

/** Narrows optional count badges after zero values are removed. */
function isEventInsightItem(
  item: EventInsightActivityItem | null,
): item is EventInsightActivityItem {
  return item !== null;
}

/** Normalizes a numeric insights value. */
function insightNumber(value: unknown): number {
  const number = Number(value);
  return Number.isFinite(number) ? Math.max(0, number) : 0;
}

/** Formats a count for compact insights presentation. */
function eventInsightCount(value: unknown): string {
  const number = insightNumber(value);
  return new Intl.NumberFormat("en-US", {
    notation: number >= 10000 ? "compact" : "standard",
    maximumFractionDigits: 1,
  }).format(number);
}

/** Formats a compact count followed by a pluralized noun. */
function eventInsightCountLabel(value: unknown, noun: string): string {
  const number = insightNumber(value);
  return `${eventInsightCount(number)} ${noun}${number === 1 ? "" : "s"}`;
}

/** Formats AI credits for model usage. */
function eventInsightCredits(value: unknown): string {
  return new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 }).format(insightNumber(value));
}
