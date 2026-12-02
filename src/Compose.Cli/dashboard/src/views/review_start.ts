////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review_start.ts
//
//  Abstract:
//      Starts existing-change analysis using the shared dashboard dialog and iteration lifecycle.
//

import { DashboardApiError, postActionJson } from "../infrastructure/api";
import { createDashboardAgentOptionsEditor } from "../agent_options";
import { confirmDashboardAction, dashboardAdvancedOptions, dashboardOverlayMessage, dashboardSegmentedControl, setDashboardOverlayMessage, type DashboardActionForm } from "../ui/dashboard";
import { el } from "../ui/dom";
import { createDashboardCommitInput, type DashboardCommitCount, type DashboardCommitListing } from "../ui/commit_picker";
import { createDashboardWorkspaceEditor } from "../ui/workspace_editor";
import { createTargetSelectionEditor, type TargetSelectorResolution } from "./target_selection";
import { dashboardOverlayField, dashboardOverlayPanel, selectedWorkspaceDirectory } from "./view_shared";

/** Workspace discovery also distinguishes a configured catalog from the implicit repository. */
interface ReviewWorkspaceTargets extends TargetSelectorResolution {
  implicitTarget: boolean;
}

/** Durable identity acknowledged by the existing iteration startup path. */
export interface DashboardReviewStartResult {
  started: boolean;
  workspaceId: string;
  transformId: string;
  iterationId: number;
}

/** Collects review inputs without inheriting a contract or editing source. */
export async function showReviewStartDialog(): Promise<DashboardReviewStartResult | null> {
  const form = createDashboardReviewStartForm();
  try {
    const confirmation = confirmDashboardAction(form.options);
    form.start();
    return await confirmation ? form.result() : null;
  }
  finally {
    form.dispose();
  }
}

/** Builds review inputs for either the start page or the shared dialog. */
export function createDashboardReviewStartForm(): DashboardActionForm<DashboardReviewStartResult> {
  const workspaceText = "Select the root workspace for this review. This may be a cloned Git repository "
    + "or a directory containing a `.compose.targets.json` file to review multiple repositories at a time.";
  const workspace = createDashboardWorkspaceEditor({
    directory: selectedWorkspaceDirectory() ?? "",
    route: "/api/review/workspace",
    title: "Select review workspace",
    description: workspaceText,
    onChange: directory => { void loadTargets(directory); },
  });
  const workspaceField = dashboardOverlayField("", workspace.element);
  const comparisonHost = el("div");
  const comparisonField = dashboardOverlayField("", comparisonHost);
  const showError = (error: unknown) => {
    setDashboardOverlayMessage(errorMessage,
      error instanceof Error ? error.message : "Could not open the commit picker.", "error");
  };
  const commitEditor = createDashboardCommitInput("Commit", "Commit", "HEAD", showError);
  const fromEditor = createDashboardCommitInput("From", "From commit", "", showError);
  const toEditor = createDashboardCommitInput("To", "To commit", "HEAD", showError);
  const commit = commitEditor.input;
  const from = fromEditor.input;
  const to = toEditor.input;
  const commitRow = el("div", "review-commit-fields");
  commitRow.append(commitEditor.element, fromEditor.element, toEditor.element);
  const commitFields = dashboardOverlayField("", commitRow);
  const comparisonMessage = dashboardOverlayMessage("", "warning");
  comparisonMessage.id = "review-comparison-message";
  const retryCommits = el("button", "dashboard-button", "Retry Git history");
  retryCommits.type = "button";
  retryCommits.hidden = true;
  retryCommits.addEventListener("click", () => { commitsKey = null; void loadCommits(); });
  const description = el("textarea", "iteration-guidance-textarea review-contract-goal");
  description.rows = 2;
  description.placeholder = "Optionally describe what changed and why.";
  description.setAttribute("aria-label", "Description of changes");
  const descriptionField = dashboardOverlayField("Description of changes", description);
  const targetHost = el("div");
  const targetField = dashboardOverlayField("", targetHost);
  const targetMessage = dashboardOverlayMessage("", "warning");
  const errorMessage = dashboardOverlayMessage("", "error");
  const agentOptions = createDashboardAgentOptionsEditor("/api/agent-options");
  const modelField = dashboardOverlayField("", agentOptions.element);
  const fields = el("div", "iteration-config-modal-content");
  fields.append(
    workspaceField, targetField, comparisonField, commitFields, comparisonMessage, retryCommits,
    descriptionField, modelField, errorMessage);
  let mode = "working-tree";
  let advanced = false;
  let targetsDirectory: string | null = null;
  let targetCatalog: ReviewWorkspaceTargets | null = null;
  let targetEditor: ReturnType<typeof createTargetSelectionEditor> | undefined;
  let targetsLoading = false;
  let targetsError = "";
  let targetsGeneration = 0;
  let commitsGeneration = 0;
  let commitsRequest: AbortController | null = null;
  let commitsKey: string | null = null;
  let commitsError = "";
  let commitListing: DashboardCommitListing | null = null;
  let disposed = false;
  function selectedReviewTargetIds(): string[] {
    return targetEditor?.selectedTargetIds() ?? targetCatalog?.targetIds ?? [];
  }
  function targetDisabledReason(): string {
    if (targetsLoading) return "Loading workspace targets...";
    if (targetsError) return targetsError;
    if (!targetCatalog) return "Choose a valid workspace directory.";
    if (!targetCatalog.targetIds.length) return "No targets are configured in `.compose.targets.json`.";
    return selectedReviewTargetIds().length ? "" : "Select at least one target to start a review.";
  }
  function comparisonDisabledReason(): string {
    // History is optional; submission revalidates repository scope on the server.
    const customBaseline = Boolean(from.value.trim() && from.value.trim() !== "HEAD");
    if (commitListing && commitListing.repositories.length > 1 && (mode !== "working-tree" || customBaseline)) {
      return "These targets span multiple repositories. Use advanced options to select targets from one repository, or use Working Tree from HEAD.";
    }
    return "";
  }
  function updateComparison(): void {
    const reason = comparisonDisabledReason();
    setDashboardOverlayMessage(comparisonMessage, targetDisabledReason() ? "" : reason || commitsError,
      !reason && commitsError ? "error" : "warning");
    retryCommits.hidden = !commitsError || Boolean(targetDisabledReason());
    for (const input of [commit, from, to]) {
      if (!comparisonMessage.hidden) input.setAttribute("aria-describedby", comparisonMessage.id);
      else input.removeAttribute("aria-describedby");
    }
    fields.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  async function loadCommits(): Promise<void> {
    const ids = selectedReviewTargetIds();
    const key = targetCatalog && targetsDirectory && ids.length
      ? JSON.stringify([targetsDirectory, ids]) : null;
    if (key === commitsKey) return;
    commitsRequest?.abort();
    commitsKey = key;
    const generation = ++commitsGeneration;
    const request = new AbortController();
    commitsRequest = request;
    commitListing = null;
    commitsError = "";
    for (const editor of [commitEditor, fromEditor, toEditor]) {
      editor.setListing(null, key ? "Loading Git history..." : "Select targets to load Git history.");
    }
    updateComparison();
    if (!key) return;
    try {
      const directory = targetsDirectory;
      const result = await postActionJson<DashboardCommitListing>(
        "/api/review/commits", "discover-review-commits",
        { directory, selectedTargetIds: ids }, request.signal);
      if (disposed || generation !== commitsGeneration) return;
      commitListing = result;
      for (const editor of [commitEditor, fromEditor, toEditor]) {
        editor.setListing(result, "Select targets from one repository to browse commits.",
          (offset, limit, search, signal) => postActionJson<DashboardCommitListing>(
            "/api/review/commits", "discover-review-commits",
            { directory, selectedTargetIds: ids, offset, limit, search }, signal),
          (search, signal) => postActionJson<DashboardCommitCount>(
            "/api/review/commits/count", "discover-review-commits",
            { directory, selectedTargetIds: ids, search }, signal));
      }
    }
    catch (error) {
      if (disposed || generation !== commitsGeneration) return;
      commitsError = error instanceof Error ? error.message : "Could not load Git history.";
      for (const editor of [commitEditor, fromEditor, toEditor]) {
        editor.setListing(null, commitsError);
      }
    }
    finally {
      if (!disposed && generation === commitsGeneration) {
        updateComparison();
      }
    }
  }
  function renderTargets(): void {
    targetEditor?.dispose();
    targetEditor = undefined;
    const directory = targetsDirectory;
    if (targetCatalog?.implicitTarget) {
      targetHost.replaceChildren();
    }
    else if (targetCatalog?.targetIds.length) {
      targetEditor = createTargetSelectionEditor({
        title: "Targets to review",
        targetIds: targetCatalog.targetIds,
        resolveSelector: selector => postActionJson<ReviewWorkspaceTargets>(
          "/api/review/targets", "resolve-review-targets", { directory, targetSelector: selector }),
      });
      targetHost.replaceChildren(targetEditor.element);
      targetEditor.element.addEventListener("change", () => { void loadCommits(); });
    }
    else if (targetsError) {
      const badge = el("span", "count-badge error", "unable to load");
      badge.tabIndex = 0;
      badge.dataset.dashboardControlTooltip = "";
      badge.dataset.tooltip = targetsError;
      badge.dataset.tooltipPlacement = "below";
      const panel = dashboardOverlayPanel("Targets to review", el("div"), badge, "", false);
      const summary = panel.querySelector("summary")!;
      summary.setAttribute("aria-disabled", "true");
      summary.tabIndex = -1;
      summary.addEventListener("click", event => event.preventDefault());
      targetHost.replaceChildren(panel);
    }
    else {
      setDashboardOverlayMessage(targetMessage, targetDisabledReason(),
        targetsLoading ? "neutral" : "warning");
      const body = el("div", "dashboard-overlay-results");
      body.append(targetMessage);
      const panel = dashboardOverlayPanel("Targets to review", body, null, "", true);
      panel.setAttribute("aria-busy", String(targetsLoading));
      targetHost.replaceChildren(panel);
    }
    void loadCommits();
    updateFields();
    fields.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  /** Replaces the selection on workspace changes, never accepting a stale discovery response. */
  async function loadTargets(directory: string | null): Promise<void> {
    if (disposed || directory === targetsDirectory) return;
    const generation = ++targetsGeneration;
    targetsDirectory = directory;
    targetCatalog = null;
    targetsError = "";
    targetsLoading = directory !== null;
    renderTargets();
    if (!directory) return;
    try {
      const result = await postActionJson<ReviewWorkspaceTargets>(
        "/api/review/targets", "resolve-review-targets", { directory });
      if (disposed || generation !== targetsGeneration) return;
      targetCatalog = result;
    }
    catch (error) {
      if (disposed || generation !== targetsGeneration) return;
      const message = error instanceof Error ? error.message : "Could not load workspace targets";
      targetsError = (error instanceof DashboardApiError ? message.replace(/^\d{3}\b[^:]*:\s*/, "") : message)
        .trim().replace(/\.+$/, "").replace(/`?\.compose\.targets\.json`?/g, "`.compose.targets.json`");
    }
    finally {
      if (!disposed && generation === targetsGeneration) {
        targetsLoading = false;
        renderTargets();
      }
    }
  }
  /** Shows only the selected comparison's fields without discarding entered values. */
  function updateFields(): void {
    const committed = mode === "committed";
    commitEditor.element.hidden = mode !== "commit";
    fromEditor.element.hidden = !committed && !(mode === "working-tree" && advanced);
    toEditor.element.hidden = !committed;
    commitFields.hidden = mode === "working-tree" && !advanced;
    descriptionField.hidden = !advanced;
    targetField.hidden = targetCatalog?.implicitTarget === true
      || (!advanced && !targetsError) || (!targetsDirectory && !targetsError);
    updateComparison();
  }
  from.addEventListener("input", updateComparison);
  const toggle = dashboardAdvancedOptions(visible => {
    advanced = visible;
    updateFields();
  });
  updateFields();
  renderTargets();
  const comparison = dashboardSegmentedControl("review-change-source", "Changes to review", [
    {
      value: "working-tree", label: "Working Tree",
      tooltip: "Compare the starting commit to your current files, including staged, unstaged, and untracked changes.",
    },
    {
      value: "commit", label: "Commit",
      tooltip: "Review the changes introduced by a single commit. Local changes are excluded.",
    },
    {
      value: "committed", label: "Commit Range",
      tooltip: "Compare two commits. Local changes are excluded.",
    },
  ], mode, value => {
    mode = value;
    updateFields();
  });
  comparisonHost.replaceChildren(comparison);
  let result: DashboardReviewStartResult | null = null;
  return {
    options: {
      title: "Review existing changes",
      failureTitle: "Unable to start the review",
      detail: "Select the workspace root and choose the changes to review. Use advanced options to add context and choose which targets to review when multiple are available.",
      confirmLabel: "Start review",
      confirmValue: "review",
      iconName: "lens-check",
      tone: "primary",
      variant: "divided",
      content: [fields],
      controls: [toggle],
      canConfirm: () => agentOptions.canConfirm() && workspace.canConfirm() && !targetDisabledReason() && !comparisonDisabledReason()
        && (mode !== "committed" || Boolean(to.value.trim()))
        && (mode !== "commit" || Boolean(commit.value.trim())),
      confirmDisabledReason: () => !agentOptions.canConfirm() ? agentOptions.disabledReason()
        : !workspace.canConfirm() ? workspace.disabledReason() : targetDisabledReason() || comparisonDisabledReason()
          || (mode === "commit" ? "Enter the commit to review." : "Enter the committed endpoint to review."),
      submit: async () => {
        result = await postActionJson<DashboardReviewStartResult>("/api/review/start", "start-review", {
          ...agentOptions.selection(),
          workspaceDirectory: workspace.value(),
          fromCommit: mode === "commit" ? `${commit.value.trim()}^` : from.value.trim() || undefined,
          toCommit: mode === "commit" ? commit.value.trim() : mode === "committed" ? to.value.trim() : undefined,
          description: description.value.trim() || undefined,
          selectedTargetIds: selectedReviewTargetIds(),
        });
        if (!result?.started) throw new Error("The review request was not accepted.");
      },
    },
    start: () => {
      workspace.start();
      agentOptions.start();
    },
    result: () => result?.started ? result : null,
    dispose: () => {
      disposed = true;
      targetsGeneration++;
      commitsGeneration++;
      commitsRequest?.abort();
      for (const editor of [commitEditor, fromEditor, toEditor]) editor.dispose();
      targetEditor?.dispose();
      workspace.dispose();
      agentOptions.dispose();
    },
  };
}
