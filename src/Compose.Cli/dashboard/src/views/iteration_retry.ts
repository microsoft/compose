////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/iteration_retry.ts
//
//  Abstract:
//      Retry the last failed or canceled operation with saved inputs and selected agent options.
//

import { createDashboardAgentOptionsEditor } from "../agent_options";
import { postActionJson,scopedApiPath } from "../infrastructure/api";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { activePageSession,state } from "../state";
import { confirmDashboardAction,showDashboardActionError } from "../ui/dashboard";
import { dashboardSummaryTextPill } from "./view_shared";

/** Renders the last iteration's retry action independently of review availability. */
export function iterationRetryAction(rerender: () => void): HTMLElement | null {
  const snapshot = state.statusResource?.data;
  if (state.activePage?.key !== "progress" || !snapshot?.retry || transformIterationRunning(snapshot)) return null;
  const session = activePageSession();
  const reason = snapshot.retry.unavailableReason;
  const button = dashboardSummaryTextPill(
    "restart", "retry", "warning",
    reason || "Retry the last iteration",
    null, () => { void showIterationRetry(rerender); });
  (button as HTMLButtonElement).disabled = Boolean(reason || session.iterationRetrying);
  return button;
}

/** Binds saved-input retry and model overrides to the original page and iteration. */
async function showIterationRetry(rerender: () => void): Promise<void> {
  const page = state.activePage;
  const context = state.statusResource?.data?.retry;
  if (page?.key !== "progress" || !context || context.unavailableReason) return;
  const session = activePageSession(page);
  if (session.iterationRetrying) return;
  const workspaceId = state.selectedWorkspaceId;
  const transformId = state.selectedTransformId;
  const isCurrent = () => state.activePage === page && state.selectedWorkspaceId === workspaceId
    && state.selectedTransformId === transformId;
  const unavailableReason = () => !isCurrent() ? "The selection changed. Reopen Retry."
    : state.statusResource?.data?.retry?.iterationId !== context.iterationId
      ? "The iteration changed. Reopen Retry."
      : transformIterationRunning(state.statusResource?.data) ? "Wait until the iteration's queues are idle."
      : state.statusResource?.data?.retry?.unavailableReason;
  const route = scopedApiPath("retry");
  const editor = createDashboardAgentOptionsEditor();
  session.iterationRetrying = true;
  rerender();
  editor.start();
  try {
    await confirmDashboardAction({
      title: "Retry the last iteration",
      detail: "Retry the last iteration using any saved context. Existing edits will not be undone.",
      confirmLabel: "Retry",
      confirmValue: "retry",
      cancelLabel: "Back",
      iconName: "restart",
      tone: "primary",
      variant: "divided",
      content: [editor.element],
      canConfirm: () => !unavailableReason() && editor.canConfirm(),
      confirmDisabledReason: () => unavailableReason() || editor.disabledReason(),
      submit: async () => {
        await postActionJson(route, "retry-iteration", {
          iterationId: context.iterationId,
          ...editor.selection(),
        });
        if (!isCurrent()) return;
        state.statusResource?.invalidate();
        await state.statusResource?.load();
      },
    });
  }
  catch (error) {
    if (isCurrent()) {
      showDashboardActionError(
        "Couldn't retry the iteration",
        error instanceof Error ? error.message : "The iteration could not be retried.");
    }
  }
  finally {
    editor.dispose();
    session.iterationRetrying = false;
    if (isCurrent()) rerender();
  }
}
