////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/cancellation.ts
//
//  Abstract:
//      Current-iteration cancellation using shared dashboard overlay components.
//

import { getJson,postActionJson,scopedApiPath } from "../infrastructure/api";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { activePageSession,state } from "../state";
import { confirmDashboardAction,dashboardSwitch,showDashboardActionError } from "../ui/dashboard";
import { createTargetSelectionEditor,type TargetSelectorResolution } from "./target_selection";
import { dashboardSummaryTextPill,shouldHideSingleTarget } from "./view_shared";

/** Server-owned current iteration and its cancellable targets. */
interface CancellationContext {
  /** Current iteration identity. */
  iterationId: number | null;
  /** Queued or running targets eligible to cancel. */
  targetIds: string[];
  /** Whether iteration work is still active. */
  running: boolean;
}

/** Creates the contextual action using the existing aggregate lifecycle status. */
export function cancellationAction(rerender: () => void): HTMLElement | null {
  const snapshot = state.statusResource?.data;
  if (state.activePage?.key !== "progress" || !transformIterationRunning(snapshot)) return null;
  const session = activePageSession();
  const pending = session.cancellationSending || snapshot?.cancellationPending;
  const button = dashboardSummaryTextPill(
    "ban", "cancel", "error",
    pending ? "Cancellation in progress" : shouldHideSingleTarget(snapshot?.implicitTarget)
      ? "Cancel the current iteration" : "Cancel the current iteration or selected targets",
    null, () => { void showCancellation(rerender); });
  (button as HTMLButtonElement).disabled = Boolean(pending || session.cancellationOpen);
  return button;
}

/** Confirms against the originally selected workspace, transform, and iteration. */
async function showCancellation(rerender: () => void): Promise<void> {
  const page = state.activePage;
  if (page?.key !== "progress") return;
  const session = activePageSession(page);
  const workspaceId = state.selectedWorkspaceId;
  const transformId = state.selectedTransformId;
  /** Keeps reads and mutations bound to the original page and selection. */
  const isCurrent = () => state.activePage === page && state.selectedWorkspaceId === workspaceId
    && state.selectedTransformId === transformId;
  const route = scopedApiPath("cancel");
  const resolveRoute = scopedApiPath("iteration/targets/resolve");
  session.cancellationOpen = true;
  rerender();
  try {
    const context = await getJson<CancellationContext>(route);
    if (!isCurrent()) return;
    if (!context.running || !context.iterationId) throw new Error("The iteration is no longer running.");
    let skipReview = false;
    const targets = shouldHideSingleTarget() ? null : createTargetSelectionEditor({
      title: "Targets to cancel",
      targetIds: context.targetIds,
      selectedTargetIds: context.targetIds,
      resolveSelector: selector => getJson<TargetSelectorResolution>(
        `${resolveRoute}?selector=${encodeURIComponent(selector)}`),
    });
    const toggle = dashboardSwitch("Skip review", false, value => {
      skipReview = value;
      toggle.dispatchEvent(new Event("change", { bubbles: true }));
    });
    let confirmed: boolean;
    let selectedTargets: string[] | null;
    try {
      confirmed = await confirmDashboardAction({
        title: "Cancel the iteration",
        detail: `Cancel the iteration${targets ? " or selected targets" : ""} without undoing changes. Changes will still be reviewed after cancellation unless you enable skip review.`,
        confirmLabel: "Cancel",
        confirmValue: "confirm",
        cancelLabel: "Back",
        iconName: "ban",
        tone: "danger",
        variant: "divided",
        content: targets ? [targets.element] : [],
        controls: [toggle],
        canConfirm: () => isCurrent() && transformIterationRunning(state.statusResource?.data)
          && (context.targetIds.length > 0 ? !targets || targets.selectedTargetIds().length > 0 : skipReview),
        confirmDisabledReason: () => !isCurrent() ? "The selection changed. Reopen cancellation."
          : !transformIterationRunning(state.statusResource?.data) ? "The iteration is no longer running."
          : context.targetIds.length > 0 ? "Select at least one target."
          : "No targets are still running; enable Skip review to cancel analysis and review.",
      });
      selectedTargets = targets?.selectedTargetIds() ?? null;
    }
    finally {
      targets?.dispose();
    }
    if (!confirmed || !isCurrent()) return;
    session.cancellationSending = true;
    rerender();
    await postActionJson(route, "cancel", {
      iterationId: context.iterationId,
      targetIds: !selectedTargets || selectedTargets.length === context.targetIds.length ? null : selectedTargets,
      skipReview,
    });
    if (!isCurrent()) return;
    state.statusResource?.invalidate();
    await state.statusResource?.load();
  }
  catch (error) {
    if (isCurrent()) {
      showDashboardActionError(
        "Couldn't cancel execution",
        error instanceof Error ? error.message : "Could not cancel execution.");
    }
  }
  finally {
    session.cancellationOpen = false;
    session.cancellationSending = false;
    if (isCurrent()) rerender();
  }
}
