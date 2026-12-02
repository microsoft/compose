import { postActionJson, scopedApiPath } from "../infrastructure/api";
import { createDashboardAgentOptionsEditor } from "../agent_options";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { progressRoute } from "../routes";
import { activePageSession, state } from "../state";
import {
  confirmDashboardAction, dashboardAdvancedOptions, dashboardContextOption,
} from "../ui/dashboard";
import { el } from "../ui/dom";
import type { ReviewPage } from "./review";
import { dashboardOverlayField, type ToggleDropdownOption } from "./view_shared";

/** Returns the shared readiness and feedback blocker for refinement. */
export function reviewRefineActionDisabledReason(ready: boolean, busy: boolean, hasFeedback: boolean): string | null {
  if (busy) return "Wait until the current operation finishes";
  if (!ready) return "Wait until the review is ready";
  if (hasFeedback) return "Unable to refine review while feedback is pending";
  return null;
}

/** Projects page and editor state onto the refinement action. */
function refinementDisabledReason(snapshot: ReviewPage, ownDialog = false): string | null {
  const session = activePageSession();
  const ready = snapshot.decisionState.decisionsEnabled && snapshot.status !== "pending"
    && snapshot.rootGroupKeys.length + snapshot.findings.validations.length > 0;
  const busy = (!ownDialog && session.reviewRefining) || session.reviewIterationStarting || session.reviewContractCreating
    || session.reviewDecisionsClearing || transformIterationRunning(state.statusResource?.data);
  const hasFeedback = Boolean(snapshot.decisionState.decisions.length || session.reviewDecisions.size
      || session.reviewDecisionSavingKeys.size || session.reviewFeedbackEditorKeys.size
      || [...session.reviewFeedbackDrafts.values()].some(value => value.trim()));
  return reviewRefineActionDisabledReason(ready, busy, hasFeedback);
}

/** Provides the refinement menu entry and owns its shared configuration dialog. */
export function createReviewRefineOption(snapshot: ReviewPage, rerender: () => void): ToggleDropdownOption | null {
  if (transformIterationRunning(state.statusResource?.data)) return null;
  const session = activePageSession();
  const resource = state.activePage;
  const reason = refinementDisabledReason(snapshot);
  const tooltip = reason ?? "Refine review groups and observations";
  /** Confirms instructions and starts the existing semantic queue lifecycle. */
  async function refine(): Promise<void> {
    if (state.activePage !== resource || reason || refinementDisabledReason(snapshot)) return;
    session.reviewRefining = true;
    session.reviewActionError = null;
    rerender();
    const instructions = el("textarea", "iteration-guidance-textarea");
    instructions.rows = 3;
    instructions.placeholder = "Describe what to change in the grouping or observations.";
    instructions.setAttribute("aria-label", "Review instructions");
    let includeCurrentGrouping = true;
    let includeCurrentObservations = true;
    const context = el("div", "dashboard-overlay-option-grid");
    context.append(
      dashboardContextOption("Current review groups", "Optional", true,
        included => { includeCurrentGrouping = included; }),
      dashboardContextOption("Current review observations", "Optional", true,
        included => { includeCurrentObservations = included; }));
    const advanced = dashboardOverlayField("Included context", context);
    advanced.hidden = true;
    const agentOptions = createDashboardAgentOptionsEditor();
    const fields = el("div", "iteration-config-modal-content");
    fields.append(dashboardOverlayField("Instructions", instructions), agentOptions.element, advanced);
    const toggle = dashboardAdvancedOptions(visible => { advanced.hidden = !visible; });
    try {
      const confirmation = confirmDashboardAction({
        title: "Refine review interpretation",
        detail: "Refine the review groups and observations by describing what to focus on. Use advanced options to choose the context used for refinement. This action updates the review without editing source code or running validations.",
        confirmLabel: "Refine",
        confirmValue: "refine",
        iconName: "pencil",
        tone: "primary",
        variant: "divided",
        content: [fields],
        controls: [toggle],
        canConfirm: () => state.activePage === resource && agentOptions.canConfirm() && !refinementDisabledReason(snapshot, true),
        confirmDisabledReason: () => refinementDisabledReason(snapshot, true)
          ?? (!agentOptions.canConfirm() ? agentOptions.disabledReason() : "The review is no longer open"),
        submit: async () => {
          try {
            await postActionJson<{ started: boolean; iterationId: number }>(
              scopedApiPath("review/refine"), "refine-review", {
                ...agentOptions.selection(),
                sourceIterationId: snapshot.decisionState.sourceIterationId,
                reviewRevision: snapshot.reviewRevision,
                expectedDecisionRevision: snapshot.decisionState.decisionRevision,
                instructions: instructions.value.trim(),
                includeCurrentGrouping,
                includeCurrentObservations,
              });
          }
          catch (error) {
            const message = error instanceof Error ? error.message : "Could not refine the review.";
            throw new Error(`Could not start review refinement. ${message}`, { cause: error });
          }
        },
      });
      agentOptions.start();
      const confirmed = await confirmation;
      if (confirmed && state.activePage === resource) window.location.hash = progressRoute();
    }
    finally {
      agentOptions.dispose();
      session.reviewRefining = false;
      if (state.activePage === resource) rerender();
    }
  }
  return ["refine-review", "Refine review interpretation", false, () => { void refine(); }, reason ?? undefined, tooltip];
}
