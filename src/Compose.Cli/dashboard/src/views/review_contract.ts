////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review_contract.ts
//
//  Abstract:
//      Shared contract creation for new transforms and completed existing-change reviews.
//

import { DashboardApiError, postActionJson, scopedApiPath } from "../infrastructure/api";
import { clearCurrentTransformResourceCache } from "../infrastructure/cache";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import { routeHash } from "../routes";
import { activePageSession, state } from "../state";
import type { TransformContractRequirement, TransformReviewCapabilities, TransformContractAuthoringRequest, TransformContractAuthoringResult, TransformReviewPatternPreview } from "../types";
import { confirmDashboardAction, dashboardAdvancedOptions, dashboardOverlayMessage, dashboardSwitch, setDashboardOverlayMessage, validateDashboardRequiredFields, type DashboardActionForm } from "../ui/dashboard";
import { el } from "../ui/dom";
import { toKebabCase } from "../ui/format";
import { createDashboardWorkspaceEditor } from "../ui/workspace_editor";
import { showReviewPatternEditor, type ReviewPatternDraft } from "./review_pattern";
import { showContractEntryEditor, type ContractEntryKind } from "./contract_entry_editor";
import { createGlobEditor } from "./glob_editor";
import { createContractCapabilitiesEditor } from "./capability_editor";
import { dashboardAddChip, dashboardOverlayField, dashboardOverlayPanel, selectedWorkspaceDirectory, type ToggleDropdownOption } from "./view_shared";

/** Notifies the shell to refresh its catalog after creating a contract from Review. */
export const reviewContractCreatedEventName = "dashboard-review-contract-created";

/** Provides optional contract creation as a direct menu action. */
export function createReviewContractOption(
  creation: TransformContractAuthoringRequest | null | undefined,
  rerender: () => void): ToggleDropdownOption | null {
  if (!creation || transformIterationRunning(state.statusResource?.data)) return null;
  const resource = state.activePage;
  const session = activePageSession();
  const disabledReason = session.reviewContractCreating || session.reviewRefining
    ? "Wait until the current operation finishes" : undefined;
  /** Creates the first contract, then refreshes or navigates without losing saved results. */
  async function createContract(): Promise<void> {
    if (state.activePage !== resource || disabledReason || session.reviewContractCreating
      || session.reviewRefining || transformIterationRunning(state.statusResource?.data)) return;
    session.reviewContractCreating = true;
    session.reviewActionError = null;
    rerender();
    let created = false;
    try {
      const result = await showTransformContractDialog(
        { operation: "create-from-review", defaults: creation }, () => state.activePage === resource);
      if (!result) return;
      created = true;
      document.dispatchEvent(new Event(reviewContractCreatedEventName));
      if (state.activePage !== resource) return;
      if (result.workspaceId !== state.selectedWorkspaceId || result.transformId !== state.selectedTransformId) {
        window.location.hash = `#transform?${new URLSearchParams({
          workspace: result.workspaceId, transform: result.transformId,
        })}`;
        return;
      }
      clearCurrentTransformResourceCache(["contract"]);
      state.statusResource?.invalidate();
      await state.statusResource?.load();
      if (state.activePage !== resource) return;
      window.location.hash = routeHash("transform");
    }
    catch (error) {
      const message = error instanceof Error ? error.message : "Could not complete the request.";
      session.reviewActionError = created
        ? `Contract created, but the dashboard could not refresh. Reload the page. ${message}`
        : message;
    }
    finally {
      session.reviewContractCreating = false;
      if (state.activePage === resource) rerender();
    }
  }
  return [
    "create-contract", "Create transform contract", false, () => { void createContract(); }, disabledReason,
    "Create a transform contract to systematically apply subsequent changes at scale",
  ];
}

/** Selects the authoring operation independently of its prefilled fields. */
type TransformContractDialogRequest =
  | { operation: "create"; defaults?: TransformContractAuthoringRequest }
  | { operation: "create-from-review"; defaults: TransformContractAuthoringRequest }
  | { operation: "edit"; defaults: TransformContractAuthoringRequest & { expectedDigest: string } };

/** Creates or edits a contract using persistent form controls without starting execution. */
export async function showTransformContractDialog(
  request: TransformContractDialogRequest,
  isCurrent: () => boolean = () => true): Promise<TransformContractAuthoringResult | null> {
  const form = createDashboardTransformContractForm(request, isCurrent);
  try {
    const confirmation = confirmDashboardAction(form.options);
    form.start();
    return await confirmation && isCurrent() ? form.result() : null;
  }
  finally {
    form.dispose();
  }
}

/** Builds contract inputs for either the start page or the shared dialog. */
export function createDashboardTransformContractForm(
  request: TransformContractDialogRequest,
  isCurrent: () => boolean = () => true): DashboardActionForm<TransformContractAuthoringResult> {
  const editing = request.operation === "edit";
  const defaults = request.defaults;
  const baseRoute = request.operation === "create" ? "/api/contract-authoring" : scopedApiPath("review");
  const saveRoute = editing ? scopedApiPath("contract") : `${baseRoute}/contract`;
  const description = "Select the workspace root for this transform and define its goal. "
    + (request.operation === "create-from-review" && defaults.goal?.trim() ? "The goal is prefilled from the review and can be edited. " : "")
    + "Use advanced options to further customize it with additional requirements, patterns, validations, and capabilities.";
  const goal = el("textarea", "iteration-guidance-textarea review-contract-goal");
  goal.rows = 2;
  goal.value = defaults?.goal ?? "";
  goal.placeholder = "Describe the intended transform outcome and behavior.";
  goal.setAttribute("aria-label", "Goal");
  const goalField = dashboardOverlayField("", goal);
  const identifier = el("input", "iteration-guidance-textarea review-contract-identifier");
  identifier.type = "text";
  identifier.spellcheck = false;
  identifier.autocomplete = "off";
  identifier.value = defaults?.name ?? "";
  identifier.placeholder = "Add a unique kebab-case identifier for this transform";
  identifier.setAttribute("aria-label", "Identifier");
  const identifierField = dashboardOverlayField("Identifier", identifier);
  /** Normalizes the identifier after editing without interrupting typing. */
  function normalizeIdentifier(): void {
    identifier.value = toKebabCase(identifier.value);
  }
  identifier.addEventListener("blur", normalizeIdentifier);
  const requirementsEditor = createReviewContractEntriesEditor(
    "requirement", defaults?.requirements ?? [], baseRoute, () => ({ id: "", description: "" }));
  const patternsEditor = createReviewContractPatternsEditor(
    defaults?.expectedPatterns ?? [], defaults?.forbiddenPatterns ?? [], baseRoute);
  const validationsEditor = createReviewContractEntriesEditor(
    "validation", defaults?.validationCommands ?? [], baseRoute, () => ({ id: "", description: "", command: "" }));
  const capabilitiesEditor = createContractCapabilitiesEditor(
    defaults?.execution,
    (directory, signal) => postActionJson<TransformReviewCapabilities>(
      `${baseRoute}/capabilities`, "discover-review-capabilities", { directory }, signal));
  const workspaceDescription = "Select the root workspace directory for this transform. This may be any source code directory, "
    + "a cloned Git repository, or a directory containing a `.compose.targets.json` file to transform multiple repositories at a time.";
  const workspaceDirectory = defaults?.workspaceDirectory ?? (request.operation === "create" ? "" : selectedWorkspaceDirectory() ?? "");
  const workspaceEditor = createDashboardWorkspaceEditor({
    directory: workspaceDirectory,
    originalDirectory: workspaceDirectory,
    route: `${baseRoute}/workspace`,
    title: "Select transform workspace",
    description: workspaceDescription,
    onChange: capabilitiesEditor.setWorkspace,
  });
  const workspaceField = dashboardOverlayField("", workspaceEditor.element);
  const scopeEditor = createReviewContractScopeEditor(defaults?.scope ?? {
    authority: "search", include: [], exclude: [], includeNestedRepos: false, includeTemp: false,
  }, defaults?.access ?? { allowExternalReads: true, deny: [] });
  const fields = el("div", "iteration-config-modal-content");
  const advanced = el("div", "iteration-config-modal-content");
  const scopeOptions = el("div", "review-contract-scope-options");
  scopeOptions.append(
    dashboardSwitch("Allow external reads", scopeEditor.access.allowExternalReads, checked => {
      scopeEditor.access.allowExternalReads = checked;
    }, () => "Allow reading outside the workspace for context; write boundaries and denied paths still apply"),
    dashboardSwitch("Include nested repositories", scopeEditor.scope.includeNestedRepos, checked => {
      scopeEditor.scope.includeNestedRepos = checked;
    }, checked => checked
      ? "Prevent the transform from considering files in nested Git repositories and submodules"
      : "Allow the transform to consider files in nested Git repositories and submodules"),
    dashboardSwitch("Include temporary OS files", scopeEditor.scope.includeTemp, checked => {
      scopeEditor.scope.includeTemp = checked;
    }, checked => checked
      ? "Prevent the transform from considering files under the system's temporary directory"
      : "Allow the transform to consider files under the system's temporary directory"));
  advanced.append(
    identifierField,
    dashboardOverlayField("", scopeEditor.element),
    dashboardOverlayField("", scopeOptions),
    dashboardOverlayField("", requirementsEditor.element),
    dashboardOverlayField("", patternsEditor.element),
    dashboardOverlayField("", validationsEditor.element),
    dashboardOverlayField("", capabilitiesEditor.element));
  advanced.hidden = true;
  let identifierConflictWorkspace: string | null = null;
  /** Clears duplicate-name feedback when the identifier or destination changes. */
  function clearIdentifierConflict(): void {
    identifier.setCustomValidity("");
    validateDashboardRequiredFields([identifier]);
    identifierConflictWorkspace = null;
  }
  identifier.addEventListener("input", clearIdentifierConflict);
  workspaceEditor.element.addEventListener("change", () => {
    if (identifierConflictWorkspace !== null && workspaceEditor.value() !== identifierConflictWorkspace) {
      clearIdentifierConflict();
    }
  });
  fields.append(workspaceField, goalField, advanced);
  const toggle = dashboardAdvancedOptions(visible => {
    advanced.hidden = !visible;
  });
  /** Reveals and focuses a conflicting identifier even when Advanced is collapsed. */
  function validateIdentifier(): boolean {
    normalizeIdentifier();
    if (!identifier.validity.valid && advanced.hidden) {
      toggle.click();
      requestAnimationFrame(() => validateDashboardRequiredFields([identifier], true));
      return false;
    }
    return validateDashboardRequiredFields([identifier], true);
  }
  let result: TransformContractAuthoringResult | null = null;
  return {
    options: {
      title: editing ? "Edit transform contract" : "Create new transform contract",
      detail: description,
      confirmLabel: editing ? "Save changes" : request.operation === "create" ? "Create transform" : "Create contract",
      confirmValue: editing ? "save" : "create",
      iconName: editing ? "pencil" : "plus",
      tone: "primary",
      variant: "divided",
      content: [fields],
      controls: [toggle],
      validateConfirm: validateIdentifier,
      canConfirm: () => isCurrent() && (!editing || !transformIterationRunning(state.statusResource?.data))
        && goal.value.trim().length > 0
        && workspaceEditor.canConfirm() && requirementsEditor.canConfirm()
        && patternsEditor.canConfirm() && validationsEditor.canConfirm()
        && capabilitiesEditor.canConfirm() && !scopeEditor.hasPendingInput(),
      confirmDisabledReason: () => editing && transformIterationRunning(state.statusResource?.data)
        ? "Wait until the transform's queues are idle before editing the contract."
        : !goal.value.trim()
        ? `Enter a goal before ${editing ? "saving" : "creating"} the contract.`
        : !workspaceEditor.canConfirm()
          ? workspaceEditor.disabledReason()
          : !requirementsEditor.canConfirm()
            ? "Accept or cancel the requirement editor."
            : !patternsEditor.canConfirm()
              ? "Accept or cancel the pattern editor."
              : !validationsEditor.canConfirm()
                ? "Accept or cancel the validation editor."
                : !capabilitiesEditor.canConfirm()
                  ? capabilitiesEditor.disabledReason()
                  : `Add or cancel the pending glob before ${editing ? "saving" : "creating"} the contract.`,
      submit: async () => {
        try {
          result = await postActionJson<TransformContractAuthoringResult>(
            saveRoute, editing ? "edit-transform" : request.operation === "create-from-review" ? "create-review-contract" : "create-transform", {
              expectedDigest: request.operation === "edit" ? request.defaults.expectedDigest : undefined,
              name: identifier.value || undefined,
              goal: goal.value.trim(),
              requirements: requirementsEditor.value(),
              ...patternsEditor.value(),
              validationCommands: validationsEditor.value(),
              execution: capabilitiesEditor.value(),
              access: scopeEditor.access,
              scope: scopeEditor.scope,
              workspaceDirectory: workspaceEditor.value(),
            });
        }
        catch (error) {
          if (error instanceof DashboardApiError && error.code === "transform_name_conflict") {
            identifier.setCustomValidity(error.message);
            identifierConflictWorkspace = workspaceEditor.value();
            validateIdentifier();
          }
          throw error;
        }
      },
    },
    start: () => workspaceEditor.start(),
    result: () => result,
    dispose: () => {
      workspaceEditor.dispose();
      requirementsEditor.dispose();
      patternsEditor.dispose();
      validationsEditor.dispose();
      capabilitiesEditor.dispose();
    },
  };
}

/** Edits identified requirement and validation chips through the shared entry dialog. */
function createReviewContractEntriesEditor<T extends TransformContractRequirement & { command?: string }>(
  kind: ContractEntryKind, entries: readonly T[], baseRoute: string, createDraft: () => T) {
  const items = entries.map(entry => ({ ...entry }));
  const badge = el("span", "count-badge info");
  const body = el("div", "dashboard-overlay-panel-body");
  const results = el("div", `dashboard-overlay-results review-contract-${kind}s`);
  const chips = el("div", "scope-chips");
  const error = dashboardOverlayMessage("", "error");
  results.append(chips, error);
  body.append(results);
  if (kind === "validation") {
    const legend = el("div", "dashboard-overlay-legend");
    legend.append(el("p", "dashboard-overlay-message",
      "Validation commands the transform agent may run. Adding or editing them does not run them."));
    body.append(legend);
  }
  const panel = dashboardOverlayPanel(kind === "requirement" ? "Requirements" : "Validations", body, badge, "", false);
  const add = dashboardAddChip(`Add ${kind}`);
  add.setAttribute("aria-haspopup", "dialog");
  const abort = new AbortController();
  const route = `${baseRoute}/${kind}`;
  let editing = false;
  /** Refreshes draft entry chips and the parent dialog's readiness. */
  function render(): void {
    badge.textContent = `${items.length} ${kind}${items.length === 1 ? "" : "s"}`;
    badge.hidden = items.length === 0;
    chips.replaceChildren(add);
    for (const item of items) {
      const chip = el("button", "scope-chip info review-contract-item-chip");
      chip.type = "button";
      chip.title = `Edit ${kind}`;
      chip.setAttribute("aria-label", `${chip.title}: ${item.id}`);
      chip.setAttribute("aria-haspopup", "dialog");
      chip.append(el("span", "review-contract-item-text", item.id));
      chip.disabled = editing;
      chip.addEventListener("click", () => { void edit(item, true); });
      chips.append(chip);
    }
    add.disabled = editing;
    body.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  /** Validates one draft entry and rejects duplicate identifiers before applying it. */
  async function edit(item: T, existing: boolean): Promise<void> {
    if (editing || abort.signal.aborted) return;
    editing = true;
    error.hidden = true;
    render();
    try {
      const result = await showContractEntryEditor(kind, item, existing, async entry => {
        const normalized = await postActionJson<T>(route, `validate-review-${kind}`, entry, abort.signal);
        if (items.some(other => other !== item && other.id?.toLowerCase() === normalized.id?.toLowerCase())) {
          throw new Error(`A ${kind} with identifier "${normalized.id}" already exists.`);
        }
        return normalized;
      }, abort.signal);
      if (abort.signal.aborted) return;
      if (result === "remove") items.splice(items.indexOf(item), 1);
      else if (result) {
        if (existing) items[items.indexOf(item)] = result;
        else items.push(result);
      }
    }
    catch (reason) {
      if (abort.signal.aborted) return;
      setDashboardOverlayMessage(error,
        reason instanceof Error ? reason.message : `Could not open the ${kind} editor.`, "error");
    }
    finally {
      editing = false;
      if (!abort.signal.aborted) {
        render();
        add.focus({ preventScroll: true });
      }
    }
  }
  add.addEventListener("click", () => { void edit(createDraft(), false); });
  render();
  return {
    element: panel,
    canConfirm: () => !editing,
    value: () => items.map(item => ({ ...item })),
    dispose: () => abort.abort(),
  };
}

/** Edits expected and forbidden patterns without persisting unfinished changes. */
function createReviewContractPatternsEditor(
  expected: NonNullable<TransformContractAuthoringRequest["expectedPatterns"]>,
  forbidden: NonNullable<TransformContractAuthoringRequest["forbiddenPatterns"]>,
  baseRoute: string) {
  const items: ReviewPatternDraft[] = [
    ...expected.map(pattern => ({ role: "expected" as const, pattern: structuredClone(pattern) })),
    ...forbidden.map(pattern => ({ role: "forbidden" as const, pattern: structuredClone(pattern) })),
  ];
  const badges = el("span", "dashboard-overlay-panel-badges");
  const expectedBadge = el("span", "count-badge info");
  const forbiddenBadge = el("span", "count-badge warning");
  badges.append(expectedBadge, forbiddenBadge);
  const body = el("div", "dashboard-overlay-panel-body");
  const results = el("div", "dashboard-overlay-results review-contract-patterns");
  const chips = el("div", "scope-chips");
  const legend = el("div", "dashboard-overlay-legend");
  legend.append(
    el("span", "dashboard-overlay-legend-key info", "Expected"),
    el("span", "dashboard-overlay-legend-key warning", "Forbidden"));
  const error = dashboardOverlayMessage("", "error");
  results.append(chips, error);
  body.append(results, legend);
  const panel = dashboardOverlayPanel("Patterns", body, badges, "", false);
  const addExpected = dashboardAddChip("Add expected pattern");
  const addForbidden = dashboardAddChip("Add forbidden pattern", "warning");
  const abort = new AbortController();
  const validationRoute = `${baseRoute}/pattern`;
  const previewRoute = `${baseRoute}/pattern-preview`;
  let editing = false;
  /** Refreshes expected/forbidden chips, counts, and authoring readiness. */
  function render(): void {
    let expectedCount = 0;
    let forbiddenCount = 0;
    chips.replaceChildren(addExpected, addForbidden);
    for (const item of items) {
      const isForbidden = item.role === "forbidden";
      if (isForbidden) forbiddenCount++;
      else expectedCount++;
      const chip = el("button", `scope-chip review-contract-item-chip ${isForbidden ? "warning" : "info"}`);
      chip.type = "button";
      chip.title = `Edit ${item.role} pattern`;
      chip.setAttribute("aria-label", `${chip.title}: ${item.pattern.title}`);
      chip.setAttribute("aria-haspopup", "dialog");
      chip.append(el("span", "review-contract-item-text", item.pattern.title));
      chip.disabled = editing;
      chip.addEventListener("click", () => { void edit(item); });
      chips.append(chip);
    }
    expectedBadge.textContent = `${expectedCount} expected`;
    forbiddenBadge.textContent = `${forbiddenCount} forbidden`;
    expectedBadge.hidden = expectedCount === 0;
    forbiddenBadge.hidden = forbiddenCount === 0;
    badges.hidden = expectedCount === 0 && forbiddenCount === 0;
    addExpected.disabled = editing;
    addForbidden.disabled = editing;
    body.dispatchEvent(new Event("change", { bubbles: true }));
    window.dispatchEvent(new Event("resize"));
  }
  /** Applies only confirmed, validated changes to the draft pattern collection. */
  async function edit(item: ReviewPatternDraft, existing = true): Promise<void> {
    if (editing || abort.signal.aborted) return;
    editing = true;
    error.hidden = true;
    render();
    try {
      const result = await showReviewPatternEditor(item, existing, async draft => {
        await postActionJson(validationRoute, "validate-review-pattern",
          draft.role === "expected" ? { expected: draft.pattern } : { forbidden: draft.pattern });
      }, (request, signal) => postActionJson<TransformReviewPatternPreview>(
        previewRoute, "preview-review-pattern", request, signal), abort.signal);
      if (abort.signal.aborted) return;
      if (result === "remove") items.splice(items.indexOf(item), 1);
      else if (result) {
        if (existing) items[items.indexOf(item)] = result;
        else items.push(result);
      }
    }
    catch (reason) {
      if (abort.signal.aborted) return;
      setDashboardOverlayMessage(error,
        reason instanceof Error ? reason.message : "Could not open the pattern editor.", "error");
    }
    finally {
      editing = false;
      if (!abort.signal.aborted) {
        render();
        (item.role === "expected" ? addExpected : addForbidden).focus({ preventScroll: true });
      }
    }
  }
  addExpected.setAttribute("aria-haspopup", "dialog");
  addForbidden.setAttribute("aria-haspopup", "dialog");
  addExpected.addEventListener("click", () => {
    void edit({ role: "expected", pattern: { title: "", description: "" } }, false);
  });
  addForbidden.addEventListener("click", () => {
    void edit({ role: "forbidden", pattern: { title: "", description: "", forbid: { snippet: "" } } }, false);
  });
  render();
  return {
    element: panel,
    canConfirm: () => !editing,
    value: () => ({
      expectedPatterns: items.flatMap(item => item.role === "expected" ? [item.pattern] : []),
      forbiddenPatterns: items.flatMap(item => item.role === "forbidden" ? [item.pattern] : []),
    }),
    dispose: () => abort.abort(),
  };
}

/** Builds file-scope controls shared by standalone and review-based contract creation. */
function createReviewContractScopeEditor(
  scope: TransformContractAuthoringRequest["scope"],
  access: NonNullable<TransformContractAuthoringRequest["access"]>) {
  const editedScope = { ...scope, include: [...scope.include], exclude: [...scope.exclude] };
  const editedAccess = { ...access, deny: [...access.deny] };
  const editor = createGlobEditor({
    id: "review-contract-glob",
    label: "File access and scope",
    help: "Counts show glob patterns, not files. Included and excluded patterns control writes. Denied patterns block reads and writes. No included patterns means all writable files within selected targets.",
    groups: [
      { patterns: editedScope.include, label: "Included", tone: "info" },
      { patterns: editedScope.exclude, label: "Excluded", tone: "warning" },
      { patterns: editedAccess.deny, label: "Denied", tone: "error" },
    ],
  });
  return { ...editor, access: editedAccess, scope: editedScope };
}
