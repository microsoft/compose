////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      events.ts
//
//  Abstract:
//      Event taxonomy and presentation helpers for the Compose dashboard.
//

import { defaultEventWindowLimit,eventWindowOptions } from "./constants";
import { norm,titleLabel } from "./ui/format";
import type { LooseRecord,TransformEvent } from "./types";

/**
 * Durable transform event taxonomy.
 *
 * This module owns mapping backend event kind/category/severity values to
 * dashboard filters, labels, icons, and visual tones. Rendering code should
 * call these helpers instead of duplicating string-prefix rules.
 */

export const eventKinds = {
  iteration: {
    prefix: "iteration.",
    started: "iteration.started",
    completed: "iteration.completed",
    failed: "iteration.failed",
    canceled: "iteration.canceled",
    cancelRequested: "iteration.cancel.requested",
  },
  queue: {
    prefix: "queue.",
  },
  target: {
    prefix: "target.",
    started: "target.started",
    completed: "target.completed",
    blocked: "target.blocked",
    failed: "target.failed",
    canceled: "target.canceled",
    cancelRequested: "target.cancel.requested",
    passCompleted: "target.pass.completed",
  },
  validation: {
    prefix: "evidence.validation.",
    started: "evidence.validation.started",
    completed: "evidence.validation.completed",
  },
  evidence: {
    diffReconcileCompleted: "evidence.diff.reconcile.completed",
    workspaceDiffPrefix: "evidence.workspace.diff.",
  },
  review: {
    prefix: "review.",
    analysisStarted: "review.analysis.started",
  },
  classification: {
    prefix: "classification.",
    mechanicalPrefix: "classification.mechanical.",
    mechanicalCompleted: "classification.mechanical.completed",
    semanticPrefix: "classification.semantic.",
    semanticCompleted: "classification.semantic.completed",
  },
  agent: {
    activityChanged: "agent.activity.changed",
    assistantPrefix: "agent.assistant.",
    assistantUsage: "agent.assistant.usage",
    environmentPrefix: "agent.environment.",
    skillPrefix: "agent.skill.",
    externalPrefix: "agent.external.",
    externalMcpPrefix: "agent.external.mcp.",
    hookPrefix: "agent.hook.",
    inputPrefix: "agent.input.",
    modelPrefix: "agent.model.",
    permissionPrefix: "agent.permission.",
    sessionPrefix: "agent.session.",
    sessionHealth: "agent.session.health",
    subagentPrefix: "agent.subagent.",
    toolPrefix: "agent.tool.",
    toolEditPrefix: "agent.tool.edit.",
    toolSkillPrefix: "agent.tool.skill.",
    toolMcpPrefix: "agent.tool.mcp.",
    toolSubagentPrefix: "agent.tool.subagent.",
    workspacePrefix: "agent.workspace.",
    policyPrefix: "agent.policy.",
    policyFiltered: "agent.policy.filtered",
    promptPrefix: "agent.prompt.",
    promptSent: "agent.prompt.sent",
  },
  decision: {
    prefix: "decision.",
    started: "decision.started",
    evidence: "decision.evidence",
    evaluated: "decision.evaluated",
    proposed: "decision.proposed",
    constrained: "decision.constrained",
    decided: "decision.decided",
    failed: "decision.failed",
  },
  contract: {
    prefix: "contract.",
  },
  transform: {
    created: "transform.created",
    revised: "transform.revised",
  },
  health: {
    prefix: "health.",
  },
} as const;

/** Returns event kind filter value for the active Events view. */
export function eventKindFilterValue(event: TransformEvent): string {
  const kind = norm(event.kind);
  if (isAgentPolicyEventKind(kind)) return "policy";
  if (isReviewEventKind(kind)) return "review";
  if (isDecisionEventKind(kind)) return "decision";
  if (isValidationEventKind(kind)) return "validation";
  if (kind.startsWith(eventKinds.classification.prefix)) return "classification";
  if (kind === eventKinds.evidence.diffReconcileCompleted) return "diff";
  if (kind.startsWith(eventKinds.evidence.workspaceDiffPrefix)) return "diff";
  if (kind.startsWith(eventKinds.queue.prefix)) return "queue";
  if (kind === eventKinds.agent.activityChanged) return "activity";
  if (kind === eventKinds.target.started) return "execution";
  if (kind === eventKinds.target.passCompleted) return "pass";
  if (kind.startsWith(eventKinds.target.prefix)) return "target";
  if (kind.startsWith(eventKinds.iteration.prefix)) return "iteration";
  if (kind.startsWith(eventKinds.health.prefix)) return "health";
  if (isPromptEventKind(kind)) return "prompt";
  if (isEditToolEventKind(kind)) return "edit";
  if (isSkillEventKind(kind)) return "skill";
  if (isMcpEventKind(kind)) return "mcp";
  if (isSubagentEventKind(kind)) return "subagent";
  if (isToolEventKind(kind)) return "tool";
  if (isAssistantEventKind(kind)) return "assistant";
  if (isInputEventKind(kind)) return "input";
  if (isPermissionEventKind(kind)) return "permission";
  if (isHookEventKind(kind)) return "hook";
  if (isModelEventKind(kind)) return "model";
  if (isSessionEventKind(kind)) return "session";
  if (isEnvironmentEventKind(kind)) return "environment";
  if (isWorkspaceEventKind(kind)) return "workspace";
  if (isContractEventKind(kind)) return "contract";
  return "unknown";
}

/** Returns event search text for the active Events view. */
export function eventSearchText(event: TransformEvent): string {
  return [
    event.kind,
    event.category,
    event.iterationId,
    event.targetId,
    event.queueItemId,
    event.summary,
    event.reason,
    event.content,
    event.status,
    event.decision,
    event.severity,
    event.attributesJson,
  ].join(" ").toLowerCase();
}

/** Returns event category for the active Events view. */
export function eventCategory(event: TransformEvent): string {
  return norm(event.category) || "unknown";
}

/** Returns event rail tone for the active Events view. */
export function eventRailTone(event: TransformEvent): string {
  const severity = norm(event.severity);
  if (severity === "error" || severity === "warning" || severity === "info") return severity;
  return "none";
}

/** Returns event icon class for the active Events view. */
export function eventIconClass(event: TransformEvent, extraClass = ""): string {
  return ["event-kind-icon", `event-icon-tone-${eventIconTone(event)}`, extraClass]
    .filter(Boolean)
    .join(" ");
}

/** Returns event icon tone for the active Events view. */
export function eventIconTone(event: TransformEvent): string {
  const railTone = eventRailTone(event);
  return ["error", "warning", "success", "info", "insight"].includes(railTone) ? railTone : "none";
}

/** Reports whether is agent policy event kind. */
export function isAgentPolicyEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.policyPrefix);
}

/** Reports whether is decision event kind. */
export function isDecisionEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.decision.prefix);
}

/** Reports whether is validation event kind. */
export function isValidationEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.validation.prefix);
}

/** Reports whether is review event kind. */
export function isReviewEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.review.prefix);
}

/** Reports whether is tool event kind. */
export function isToolEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.toolPrefix);
}

/** Reports whether is prompt event kind. */
export function isPromptEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.promptPrefix);
}

/** Reports whether is edit tool event kind. */
export function isEditToolEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.toolEditPrefix);
}

/** Reports whether an event represents a skill invocation. */
export function isSkillEventKind(kind: unknown): boolean {
  const normalized = norm(kind);
  return normalized.startsWith(eventKinds.agent.skillPrefix)
    || normalized.startsWith(eventKinds.agent.toolSkillPrefix);
}

/** Reports whether an event represents MCP server or tool activity. */
export function isMcpEventKind(kind: unknown): boolean {
  const normalized = norm(kind);
  return normalized.startsWith(eventKinds.agent.externalMcpPrefix)
    || normalized.startsWith(eventKinds.agent.toolMcpPrefix);
}

/** Reports whether is assistant event kind. */
export function isAssistantEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.assistantPrefix);
}

/** Reports whether is input event kind. */
export function isInputEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.inputPrefix);
}

/** Reports whether is permission event kind. */
export function isPermissionEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.permissionPrefix);
}

/** Reports whether is hook event kind. */
export function isHookEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.hookPrefix);
}

/** Reports whether is model event kind. */
export function isModelEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.modelPrefix);
}

/** Reports whether is session event kind. */
export function isSessionEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.sessionPrefix);
}

/** Reports whether is subagent event kind. */
export function isSubagentEventKind(kind: unknown): boolean {
  const normalized = norm(kind);
  return normalized.startsWith(eventKinds.agent.subagentPrefix)
    || normalized.startsWith(eventKinds.agent.toolSubagentPrefix);
}

/** Reports whether is environment event kind. */
export function isEnvironmentEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.environmentPrefix);
}

/** Reports whether is workspace event kind. */
export function isWorkspaceEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.workspacePrefix);
}

/** Reports whether is external mcp event kind. */
export function isExternalMcpEventKind(kind: unknown): boolean {
  return norm(kind).startsWith(eventKinds.agent.externalMcpPrefix);
}

/** Reports whether is contract event kind. */
export function isContractEventKind(kind: unknown): boolean {
  const normalized = norm(kind);
  return normalized.startsWith(eventKinds.contract.prefix)
    || normalized === eventKinds.transform.created
    || normalized === eventKinds.transform.revised;
}

/** Returns event severity tone for the active Events view. */
export function eventSeverityTone(event: TransformEvent): string {
  const severity = norm(event.severity);
  if (severity === "error" || severity === "warning" || severity === "info") return severity;
  return "neutral";
}

/** Returns event icon for the active Events view. */
export function eventIcon(event: TransformEvent): string {
  const kind = norm(event.kind);
  if (isAgentPolicyEventKind(kind)) return "lock";
  if (isReviewEventKind(kind)) return "check-circle";
  const category = eventCategory(event);
  if (category === "contract") return "shield-check";
  if (category === "governance") return "decision-diamond";
  if (kind.startsWith(eventKinds.iteration.prefix)) return "iteration";
  if (kind.startsWith(eventKinds.queue.prefix)) return "list";
  if (kind === eventKinds.agent.activityChanged) return "pulse";
  if (kind.startsWith(eventKinds.target.prefix)) return "target";
  if (kind.startsWith(eventKinds.classification.prefix)) return "lens";
  if (isPromptEventKind(kind)) return "prompt-message";
  if (isEditToolEventKind(kind)) return "pencil";
  if (isSkillEventKind(kind)) return "sparkles";
  if (isMcpEventKind(kind)) return "mcp";
  if (isSubagentEventKind(kind)) return "bot";
  if (isToolEventKind(kind)) return "wrench";
  if (isAssistantEventKind(kind)) return "bot";
  if (isInputEventKind(kind)) return "prompt-message";
  if (isPermissionEventKind(kind)) return "lock";
  if (isHookEventKind(kind)) return "hook";
  if (isModelEventKind(kind)) return "bot";
  if (isSessionEventKind(kind)) return "runner-ring";
  if (isEnvironmentEventKind(kind)) return "checklist";
  if (isWorkspaceEventKind(kind)) return "file-code";
  if (isValidationEventKind(kind)) return "terminal";
  if (category === "review") return "check-circle";
  if (category === "evidence") return "file-diff";
  if (category === "agents") return "bot";
  if (category === "execution") return "play-circle";
  if (category === "unknown") return "metric-alert";
  return "play-circle";
}

/** Returns event attributes for the active Events view. */
export function eventAttributes(event: TransformEvent): unknown {
  if (!event.attributesJson) return null;
  try {
    return JSON.parse(event.attributesJson);
  } catch {
    return event.attributesJson;
  }
}

/** Returns the human-facing queue work type for one queue item event. */
export function queueWorkItemKind(event: TransformEvent): "classification" | "review" | "transform" {
  const attributes = eventAttributes(event);
  const itemKind = attributes && typeof attributes === "object" && !Array.isArray(attributes)
    ? norm((attributes as LooseRecord).itemKind)
    : "";
  if (itemKind === "classification" || norm(event.queueItemId) === "classification") return "classification";
  if (itemKind === "review" || norm(event.queueItemId) === "review") return "review";
  return "transform";
}

/** Returns the user-facing item identity for one queue item event. */
export function queueWorkItemDetailValue(event: TransformEvent): string | null {
  if (!norm(event.kind).startsWith("queue.item.")) return null;
  if (queueWorkItemKind(event) === "classification") return "evidence-classifier";
  if (queueWorkItemKind(event) === "review") return "review";
  return String(event.targetId ?? event.queueItemId ?? "").trim() || null;
}

/** Returns event display label for the active Events view. */
export function eventDisplayLabel(event: TransformEvent): string {
  const kind = norm(event.kind);
  if (isAgentPolicyEventKind(kind)) return "Policy";
  if (isReviewEventKind(kind)) return "Review";
  if (isDecisionEventKind(kind)) return "Decision";
  if (isValidationEventKind(kind)) return "Validation";
  if (kind.startsWith(eventKinds.classification.prefix)) return "Classification";
  if (kind === eventKinds.evidence.diffReconcileCompleted) return "Diff";
  if (kind.startsWith(eventKinds.evidence.workspaceDiffPrefix)) return "Diff";
  if (kind.startsWith(eventKinds.queue.prefix)) return "Queue";
  if (kind === eventKinds.agent.activityChanged) return "Activity";
  if (kind.startsWith(eventKinds.target.prefix)) return "Target";
  if (kind.startsWith(eventKinds.iteration.prefix)) return "Iteration";
  if (kind.startsWith(eventKinds.health.prefix)) return "Health";
  if (isPromptEventKind(kind)) return "Prompt";
  if (isEditToolEventKind(kind)) return "Edit";
  if (isSkillEventKind(kind)) return "Skill";
  if (isMcpEventKind(kind)) return "MCP";
  if (isSubagentEventKind(kind)) return "Subagent";
  if (isToolEventKind(kind)) return "Tool";
  if (isAssistantEventKind(kind)) return "Assistant";
  if (isInputEventKind(kind)) return "Input";
  if (isPermissionEventKind(kind)) return "Permission";
  if (isHookEventKind(kind)) return "Hook";
  if (isModelEventKind(kind)) return "Model";
  if (isSessionEventKind(kind)) return "Session";
  if (isEnvironmentEventKind(kind)) return "Environment";
  if (isWorkspaceEventKind(kind)) return "Workspace";
  if (isContractEventKind(kind)) return "Contract";
  return "Unknown";
}

/** Returns event filter label for the active Events view. */
export function eventFilterLabel(value: unknown): string {
  const text = String(value ?? "");
  if (text === "debug+") return "Debug+";
  if (text === "info+") return "Info+";
  if (text === "warning+") return "Warning+";
  if (text.includes("-")) return titleLabel(text.replace(/-/g, " "));
  return titleLabel(text);
}

/** Returns event severity matches filter for the active Events view. */
export function eventSeverityMatchesFilter(eventSeverity: unknown, filter: unknown): boolean {
  const severity = norm(eventSeverity) || "info";
  const selected = norm(filter) || "info+";
  if (selected === "all" || selected === "debug+") return true;
  if (selected.endsWith("+")) return severityRank(severity) >= severityRank(selected.slice(0, -1));
  return severity === selected;
}

/** Returns severity rank for the active Events view. */
function severityRank(severity: string): number {
  if (severity === "error") return 3;
  if (severity === "warning") return 2;
  if (severity === "info") return 1;
  return 0;
}

/** Parses event window limit from its serialized representation. */
export function parseEventWindowLimit(value: unknown): number {
  const parsed = Number(value);
  return eventWindowOptions.includes(parsed) ? parsed : defaultEventWindowLimit;
}
